"""协议边界和资产授权验证；无需数值库或 GUI。"""
import hashlib
import io
import json
from pathlib import Path
import struct
import sys
import tempfile
import time
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mabitool_color import protocol as p


class Fragmented(io.BytesIO):
    def read(self, n=-1): return super().read(min(n, 3))


class ProtocolTests(unittest.TestCase):
    def frame(self):
        return dict(protocolVersion=1, messageId='1', requestId=None, runId=None,
                    bindingRevision=None, fencingToken=None, kind='ping', payload={})

    def test_fragmented_round_trip(self):
        self.assertEqual(p.read(Fragmented(p.encode(self.frame()))), self.frame())

    def test_oversized_zero_truncated_and_duplicate_frames_rejected(self):
        for content in (struct.pack('<I', p.MAX_FRAME + 1), bytes(4), b'\x05\0', struct.pack('<I', 5) + b'{}'):
            with self.subTest(content=content), self.assertRaises((p.ProtocolError, EOFError)):
                p.read(io.BytesIO(content))
        raw = json.dumps(self.frame()).replace('"payload": {}', '"payload": {"a":1,"a":2}').encode()
        with self.assertRaises(p.ProtocolError): p.read(io.BytesIO(struct.pack('<I', len(raw)) + raw))

    def test_unknown_fields_noncanonical_ids_and_scope_mismatch_rejected(self):
        for key, value in [('extra', 1), ('messageId', '01'), ('messageId', '18446744073709551616'),
                           ('protocolVersion', True), ('requestId', 'a' * 32), ('kind', 'unknown')]:
            with self.subTest(key=key, value=value), self.assertRaises(p.ProtocolError):
                p.encode(dict(self.frame(), **{key: value}))

    def test_deep_and_nonfinite_payloads_rejected(self):
        frame = self.frame()
        data = frame['payload']
        for i in range(25): data['x'] = {}; data = data['x']
        with self.assertRaises(p.ProtocolError): p.encode(frame)
        with self.assertRaises(ValueError): p.encode(dict(self.frame(), payload=dict(value=float('nan'))))

    def test_run_scoped_asset_size_hash_expiration_and_links(self):
        with tempfile.TemporaryDirectory() as area:
            root = Path(area)
            run = 'a' * 32
            folder = root / run
            folder.mkdir()
            asset = 'b' * 32
            data = b'{"synthetic":true}'
            target = folder / (asset + '.blob')
            target.write_bytes(data)
            reference = dict(assetId=asset, runId=run, sizeBytes=len(data), sha256=hashlib.sha256(data).hexdigest(),
                             expiresAtUnixMs=int(time.time() * 1000) + 60_000)
            self.assertEqual(p.read_asset(root, reference, run), data)
            for key, value in [('runId', 'c' * 32), ('assetId', '../outside'), ('sizeBytes', len(data) + 1),
                               ('sha256', '0' * 64), ('expiresAtUnixMs', 1), ('extra', 1)]:
                with self.subTest(key=key), self.assertRaises(p.ProtocolError):
                    p.read_asset(root, dict(reference, **{key: value}), run)
            with self.assertRaises(p.ProtocolError): p.read_asset(root, reference, run, maximum=1)
            link = root / 'link'
            try: link.symlink_to(folder, target_is_directory=True)
            except OSError: return
            with self.assertRaises(p.ProtocolError): p.reject_links(link)


    def test_long_run_result_fits_one_frame(self):
        # 精准寻色一局的完整结果随规划轮次与逐步记录变长；结果帧与结束事件只带宿主读取的字段，长局收尾不超过单帧上限。
        from mabitool_color.worker import wire_event, wire_result
        measured = dict(colors=['#112233', '#445566'], deltas=[0.4, 1.2], accepted=True, targetExact=False,
                        observedAt='2026-12-06T00:00:00+00:00', regionStates=['matched', 'near'])
        full = dict(stop_reason='target_observed', outcome='matched', region_count=2, best_current=True, verified=True,
                    accepted=True, target_exact=False, stop_detail=None, preparation_stage=None,
                    measurements=dict(bestMeasured=measured, lastMeasured=measured, currentVerified=measured),
                    planning_rounds=[dict(poses=['x' * 1000] * 140)] * 6, steps=[dict(frames=['y' * 1000] * 11)] * 40,
                    error_traceback='z' * 4000)
        scope = dict(protocolVersion=1, messageId='9', requestId='a' * 32, runId='b' * 32,
                     bindingRevision='1', fencingToken='1')
        with self.assertRaises(p.ProtocolError): p.encode(dict(scope, kind='result', payload=full))
        sent = wire_result(full)
        self.assertEqual(set(sent) - {'stop_detail', 'preparation_stage'},
                         {'stop_reason', 'outcome', 'region_count', 'best_current', 'verified', 'accepted', 'target_exact', 'measurements'})
        self.assertEqual(sent['measurements'], full['measurements'])
        p.encode(dict(scope, kind='result', payload=sent))
        row = dict(run_id='b' * 32, sequence=7, at_monotonic=1.0, kind='finished', data=dict(state='completed', result=full))
        event = wire_event(row)
        self.assertEqual(event['data'], dict(state='completed', result=sent))
        p.encode(dict(scope, kind='event', payload=event))
        progress = dict(row, kind='native_progress', data=dict(stage='verify'))
        self.assertIs(wire_event(progress), progress)

    def test_general_read_failures_name_the_failed_check_without_local_paths(self):
        from mabitool_color.worker import wire_result
        sent = lambda reason, error: wire_result(dict(stop_reason='read_failure_limit', unavailable_reason=reason, error=error))
        named = sent('palette_position', 'ValueError: Invalid hierarchy capacity: 131072')
        self.assertEqual(named, dict(stop_reason='read_failure_limit', unavailable_reason='palette_position.invalid-hierarchy-capacity-131072'))
        self.assertEqual(sent('preparation', 'OSError: [Errno 299] ReadProcessMemory 1a2b3c')['unavailable_reason'],
                         'preparation.errno-299-readprocessmemory')
        self.assertEqual(sent('window_context', 'ValueError: Window/Unity screen context changed')['unavailable_reason'], 'window_context')
        for error in (None, '', r"[WinError 2] x: 'C:\Users\someone\a.json'", 'No such file: C:/Users/someone/a.json',
                      'No such file: /Users/someone/a.json', '系统找不到指定的文件。'):
            with self.subTest(error=error):
                self.assertEqual(sent('preparation', error)['unavailable_reason'], 'preparation')
        long = sent('preparation', 'Observed value ' * 20)['unavailable_reason']
        self.assertRegex(long, r'^[A-Za-z0-9._-]{1,64}$')


if __name__ == '__main__': unittest.main()
