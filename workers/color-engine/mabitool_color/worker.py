"""本机染色 Worker：控制读取与计算独立，心跳不依赖算法完成。"""
import json
import os
from pathlib import Path
import queue
import re
import sys
import threading
import time

from . import protocol as wire


def opencv_unavailable():
    """启动时导入 OpenCV；失败时返回原因码，Windows N/KN 缺媒体组件单独区分。"""
    try:
        import cv2  # noqa: F401
        return None
    except (ImportError, OSError):
        if os.name == 'nt':
            import ctypes
            try:
                ctypes.WinDLL('mfplat.dll')
            except OSError:
                return 'color.mediaFeaturesMissing'
        return 'component.missing'


# 发给宿主的一局结果字段：宿主读取的字段（ColorWorkerResults.ReadResult）与几项小的判定、实测色码和输入次数。
# 完整结果另写入运行目录（精准为 native-result.json）；规划轮次、逐步记录与观察帧随运行变长，
# 正常长度的一局整体发送就会超过 1 MiB 单帧上限，在收尾时中断运行。
RESULT_FIELDS = ('stop_reason', 'outcome', 'region_count', 'measurements', 'unavailable_reason', 'interruption_reason',
                 'stop_detail', 'preparation_stage', 'best_current', 'verified', 'accepted', 'target_exact',
                 'actual_colors', 'actual_deltas', 'actual_input_attempts', 'no_game_memory')


def wire_result(result):
    """寻色一局结果发给宿主的部分：只带宿主读取的字段。"""
    if not isinstance(result, dict): return result
    sent = {key: result[key] for key in RESULT_FIELDS if key in result}
    if sent.get('unavailable_reason') in ('palette_position', 'preparation'):
        sent['unavailable_reason'] = read_failure_code(sent['unavailable_reason'], result.get('error'))
    return sent


def read_failure_code(reason, error):
    """概括性的失败原因后面附上具体是哪项核对没有通过，如 palette_position.invalid-hierarchy-capacity-131072，供诊断记录查明原因。

    只取引擎自己的英文错误文字，并限为原因码字符（宿主只收 64 个以内）；可能含本机路径的文字不附。
    """
    message = re.sub(r'^\w+: ', '', error) if isinstance(error, str) else ''
    if not re.fullmatch(r'[A-Za-z0-9 ,;/.:()\[\]-]+', message) or re.search(r'(?<![A-Za-z0-9])/|:(?! )', message): return reason
    words = [word.lower() for word in re.split(r'[^A-Za-z0-9]+', message) if re.fullmatch(r'[A-Za-z]+|[0-9]+', word)]
    return (reason + '.' + '-'.join(words))[:64].rstrip('.-')


def wire_event(row):
    """引擎事件发给宿主的部分：结束事件里的一局结果同样只带宿主读取的字段。"""
    data = row.get('data')
    if row.get('kind') == 'finished' and isinstance(data, dict) and 'result' in data:
        return dict(row, data=dict(data, result=wire_result(data['result'])))
    return row


class Worker:
    def __init__(self, stream, token, asset_root, *, heartbeat_timeout=5.):
        self.stream, self.token, self.asset_root = stream, token, asset_root
        self.timeout = heartbeat_timeout
        self.last_contact = time.monotonic()
        self.stopped = threading.Event()
        self.outgoing = queue.Queue(maxsize=64)
        self.lock = threading.RLock()
        self.incoming_id = self.outgoing_id = 0
        self.active = None
        self.seen = set()
        self.port_sequence = 0
        self.port_pending = None
        self.current_context = None
        self.command_sequence = 0
        self.startup_failure = None
        self.dependencies_checked = threading.Event()
        self.dependencies_started = False

    def command(self, frame):
        with self.lock:
            active = self.active
            if active is None:
                return  # 终态已发送，宿主依据终态结束命令等待。
            if any(active[0][key] != frame[key] for key in ('requestId', 'runId', 'bindingRevision', 'fencingToken')):
                raise wire.ProtocolError('worker.requestIdentityInvalid')
            payload = frame['payload']
            action = payload.get('action')
            required = {'commandId', 'action', 'revision'}
            if action == 'select': required |= {'batchId', 'candidateId'}
            if (action not in ('select', 'retry') or set(payload) != required or
                    payload.get('commandId') != str(self.command_sequence + 1) or
                    not wire.uint64(payload.get('revision')) or
                    any(not isinstance(payload[key], str) or not 1 <= len(payload[key]) <= 256
                        for key in ('batchId', 'candidateId') if key in required)):
                raise wire.ProtocolError('worker.commandInvalid')
            self.command_sequence += 1
            context = self.current_context
        # 不持有传输锁调用上下文，事件回调使用相反的锁顺序。
        result = (context.interact(action, payload['revision'], batch_id=payload.get('batchId'),
                  candidate_id=payload.get('candidateId')) if context is not None and not active[1].is_set()
                  else dict(accepted=False, code='color.runInactive', interaction=None))
        with self.lock:
            if self.active is active:
                self.send('commandResult', dict(commandId=payload['commandId'], **result), frame)

    def invoke_port(self, frame, cancel, method, arguments):
        with self.lock:
            if cancel.is_set(): raise InterruptedError()
            if self.port_pending is not None: raise wire.ProtocolError('worker.portInvalid')
            self.port_sequence += 1
            pending = dict(call_id=str(self.port_sequence), ready=threading.Event(), response=None, frame=frame)
            self.port_pending = pending
            self.send('portRequest', dict(callId=pending['call_id'], method=method, arguments=arguments), frame)
        try:
            while not pending['ready'].wait(.05):
                if cancel.is_set() or self.stopped.is_set(): raise InterruptedError()
            response = pending['response']
            if response['kind'] == 'portError': raise wire.ProtocolError(response['payload']['code'])
            return response['payload']['result']
        finally:
            with self.lock:
                if self.port_pending is pending: self.port_pending = None

    def send(self, kind, payload=None, scope=None):
        with self.lock:
            next_id = self.outgoing_id + 1
            frame = dict(protocolVersion=1, messageId=str(next_id), kind=kind,
                         payload=payload or {}, **{key: scope[key] if scope else None
                         for key in ('requestId', 'runId', 'bindingRevision', 'fencingToken')})
            data = wire.encode(frame)
            try: self.outgoing.put_nowait(data)
            except queue.Full: raise wire.ProtocolError('worker.outputBackpressure')
            self.outgoing_id = next_id

    def write_loop(self):
        try:
            while not self.stopped.is_set():
                try: data = self.outgoing.get(timeout=.1)
                except queue.Empty: continue
                while data:
                    count = self.stream.write(data)
                    if not count: raise EOFError()
                    data = data[count:]
                self.stream.flush()
                self.outgoing.task_done()
        except BaseException:
            self.stopped.set()
            os._exit(3)

    def watch_loop(self):
        while not self.stopped.wait(.1):
            if time.monotonic() - self.last_contact > self.timeout:
                if self.active: self.active[1].set()
                os._exit(4)

    def execute(self, frame, cancel):
        from ._vendor.platform_win import Interrupted
        context = None
        try:
            args = frame['payload']
            if set(args) not in ({'method', 'arguments'}, {'method', 'argumentsAsset'}):
                raise wire.ProtocolError('worker.requestInvalid')
            values = args.get('arguments')
            if 'argumentsAsset' in args:
                values = json.loads(wire.read_asset(self.asset_root, args['argumentsAsset'], frame['runId']).decode('utf-8'),
                                    object_pairs_hook=wire.unique, parse_constant=wire.invalid_constant)
            method = args['method']
            if method not in ('color.evaluate', 'color.screenshot', 'color.native', 'color.palette'):
                raise wire.ProtocolError('worker.methodUnavailable')
            self.probe_dependencies()
            while not self.dependencies_checked.wait(.05):
                if cancel.is_set() or self.stopped.is_set(): raise InterruptedError()
            if self.startup_failure is not None:
                # 握手时已确定计算依赖不可用：每个请求都以同一原因结束，不在运行中途崩溃。
                raise wire.ProtocolError(self.startup_failure)
            if method == 'color.palette':
                # 目标色集合只做纯计算，不创建运行上下文，也不请求游戏端口。
                from .palette_render import render
                import cv2
                cv2.setNumThreads(int(os.environ.get('MABITOOL_COLOR_THREADS', '1')))
                if cancel.is_set(): raise InterruptedError()
                result = render(self.asset_root, frame['runId'], values, cancel)
                if cancel.is_set(): raise InterruptedError()
                with self.lock:
                    self.send('result', result, frame)
                    self.active = None
                return
            fields = set(values) if isinstance(values, dict) else set()
            if (not isinstance(values, dict) or
                    (fields != {'profile', 'colors'} if method == 'color.evaluate' else fields not in ({'profile'}, {'profile', 'interactive'})) or
                    ('interactive' in values and type(values['interactive']) is not bool)):
                raise wire.ProtocolError('worker.requestInvalid')
            if cancel.is_set(): raise InterruptedError()
            import cv2
            cv2.setNumThreads(int(os.environ.get('MABITOOL_COLOR_THREADS', '1')))
            from .context import ColorEngineContext
            from ._vendor.dye_regions import bind_region_rules
            from ._vendor.screenshot_search import actual_result
            context = ColorEngineContext(values['profile'], {}, Path(self.asset_root) / frame['runId'],
                                         lambda row: self.send('event', wire_event(row), frame),
                                         run_id=frame['runId'])
            with self.lock:
                self.current_context = context
                if cancel.is_set(): context.request_stop('host_cancel')
            if method == 'color.evaluate':
                colors = values['colors']
                if not isinstance(colors, list) or len(colors) not in (2, 3):
                    raise wire.ProtocolError('worker.requestInvalid')
                self.send('event', dict(phase='evaluate', rules=context.rules), frame)
                rules = bind_region_rules(context.rules, len(colors))
                result = dict(result=actual_result(colors, rules), rules=rules, regionCount=len(colors))
                result['result'].pop('rank', None)
            else:
                strategy = 'native' if method == 'color.native' else 'screenshot'
                if context.profile['search_strategy'] != strategy: raise wire.ProtocolError('worker.requestInvalid')
                from .game_proxy import ProxyGame
                factory = lambda stop, target=None: ProxyGame(
                    stop, lambda name, arguments: self.invoke_port(frame, cancel, name, arguments),
                    self.asset_root, frame['runId'])
                if method == 'color.native':
                    from .native_runtime import ProxyNativeRuntime
                    result = wire_result(context.run(native_runtime=ProxyNativeRuntime(factory(context.stop))))
                else:
                    result = wire_result(context.run(screenshot_game_factory=factory, wait_for_retry=values.get('interactive', False)))
            if cancel.is_set(): raise InterruptedError()
            with self.lock:
                self.send('result', result, frame)
                self.active = None
        except InterruptedError:
            with self.lock:
                self.send('cancelled', {}, frame)
                self.active = None
        except Interrupted as exc:
            code = {'binding_changed': 'input.bindingChanged', 'focus_lost': 'input.focusChanged',
                    'deadline_exceeded': 'input.deadlineExceeded', 'user_stop': 'input.runStopped'}.get(
                        exc.reason, 'worker.portFailed')
            with self.lock:
                self.send('error', dict(code=code), frame)
                self.active = None
        except (ValueError, TypeError, KeyError, OSError) as exc:
            code = str(exc) if isinstance(exc, wire.ProtocolError) else 'worker.requestInvalid'
            with self.lock:
                try: self.send('error', dict(code=code), frame)
                except BaseException: os._exit(5)
                self.active = None
        except BaseException:
            # 终态无法发送时退出，让宿主依据断连清理运行权限。
            os._exit(5)
        finally:
            with self.lock:
                if self.current_context is context: self.current_context = None

    def probe_dependencies(self, *, background=False):
        """导入一次计算依赖；后台启动或在首个请求里同步执行，只执行一次。"""
        with self.lock:
            if self.dependencies_started: return
            self.dependencies_started = True
        if background:
            threading.Thread(target=self._probe_dependencies, daemon=True).start()
        else:
            self._probe_dependencies()

    def _probe_dependencies(self):
        try: self.startup_failure = opencv_unavailable()
        finally: self.dependencies_checked.set()

    def run(self):
        threading.Thread(target=self.write_loop, daemon=True).start()
        threading.Thread(target=self.watch_loop, daemon=True).start()
        self.send('hello', dict(workerId='color-engine', minimumVersion=1, maximumVersion=1,
                                token=self.token, pid=os.getpid()))
        ready = False
        try:
            while not self.stopped.is_set():
                frame = wire.read(self.stream)
                if int(frame['messageId']) != self.incoming_id + 1:
                    raise wire.ProtocolError('worker.sequenceInvalid')
                self.incoming_id += 1
                kind = frame['kind']
                if not ready:
                    if kind != 'ready' or frame['payload'] != {'workerId': 'color-engine'}:
                        raise wire.ProtocolError('worker.handshakeInvalid')
                    ready = True
                    self.last_contact = time.monotonic()
                    # 握手后立即在后台导入计算依赖，不拖慢握手；请求等它结束再判定。
                    self.probe_dependencies(background=True)
                    continue
                if kind == 'ping':
                    if frame['payload']: raise wire.ProtocolError('worker.frameInvalid')
                    self.last_contact = time.monotonic()
                    self.send('pong')
                elif kind == 'request':
                    with self.lock:
                        if self.active is not None:
                            self.send('error', dict(code='worker.busy'), frame)
                            continue
                        if frame['requestId'] in self.seen: raise wire.ProtocolError('worker.requestReplayed')
                        if len(self.seen) >= 4096: raise wire.ProtocolError('worker.sessionLimit')
                        self.seen.add(frame['requestId'])
                        self.port_sequence = 0
                        self.command_sequence = 0
                        cancel = threading.Event()
                        self.active = (frame, cancel)
                        self.send('accepted', {}, frame)
                        threading.Thread(target=self.execute, args=(frame, cancel), daemon=True).start()
                elif kind == 'cancel':
                    context = None
                    with self.lock:
                        if self.active:
                            if any(self.active[0][k] != frame[k] for k in ('requestId', 'runId', 'bindingRevision', 'fencingToken')):
                                raise wire.ProtocolError('worker.requestIdentityInvalid')
                            self.active[1].set()
                            context = self.current_context
                    if context is not None: context.request_stop('host_cancel')
                elif kind == 'command':
                    self.command(frame)
                elif kind in ('portResult', 'portError'):
                    with self.lock:
                        pending = self.port_pending
                        if pending is None:
                            # 取消已结束本次端口等待，迟到回复不能恢复它。
                            if self.active is None or self.active[1].is_set(): continue
                            raise wire.ProtocolError('worker.portInvalid')
                        expected = pending['frame']
                        if any(expected[k] != frame[k] for k in ('requestId', 'runId', 'bindingRevision', 'fencingToken')):
                            raise wire.ProtocolError('worker.requestIdentityInvalid')
                        payload = frame['payload']
                        if (set(payload) != {'callId', 'result' if kind == 'portResult' else 'code'} or
                                payload['callId'] != pending['call_id'] or pending['ready'].is_set()):
                            raise wire.ProtocolError('worker.portInvalid')
                        pending['response'] = frame
                        pending['ready'].set()
                elif kind == 'shutdown':
                    if self.active: self.active[1].set()
                    self.send('bye')
                    self.outgoing.join()
                    return
                else: raise wire.ProtocolError('worker.frameInvalid')
        finally:
            if self.active: self.active[1].set()
            self.stopped.set()


def main():
    pipe = os.environ.pop('MABITOOL_WORKER_PIPE', '')
    token = os.environ.pop('MABITOOL_WORKER_TOKEN', '')
    root = os.environ.pop('MABITOOL_WORKER_ASSET_ROOT', '')
    prefix = next((item for item in ('mabitool-worker-', 'mabitool-color-') if pipe.startswith(item)), '')
    if not prefix or not wire.identifier(pipe[len(prefix):]) or len(token) != 64 or not Path(root).is_absolute():
        return 2
    try:
        with wire.PipeStream(pipe) as stream:
            Worker(stream, token, root).run()
        return 0
    except (OSError, EOFError, ValueError): return 3


if __name__ == '__main__':
    sys.exit(main())
