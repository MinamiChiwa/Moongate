"""精准寻色读取色板位置时画面瞬时变动：重新读取，不重发输入。"""
from pathlib import Path
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mabitool_color._vendor.native_live import read_toucharea_geometry as geometry
from mabitool_color._vendor.native_live.read_native_transform import TransformChanged

ARGS = dict(gameassembly_sha256='a', metadata_sha256='b', unityplayer_sha256='c')


class TransformRetryTests(unittest.TestCase):
    def run_read(self, outcomes, **kwargs):
        """用预设结果替换单次读取；返回（结果或异常、调用记录、等待记录）。"""
        calls, pauses = [], []

        def once(reader, slot_address, **options):
            calls.append((reader, slot_address, options))
            outcome = outcomes[len(calls) - 1]
            if isinstance(outcome, Exception):
                raise outcome
            return outcome

        with mock.patch.object(geometry, '_read_toucharea_geometry_cache_once', once), \
                mock.patch.object(geometry.time, 'sleep', pauses.append):
            try:
                result = geometry.read_toucharea_geometry_cache('reader', 0x1000, **ARGS, **kwargs)
            except Exception as error:
                result = error
        return result, calls, pauses

    def test_moved_snapshot_is_read_again_with_the_same_arguments(self):
        expected, checks = dict(corners='ok'), []
        result, calls, pauses = self.run_read([TransformChanged('moved'), TransformChanged('moved'), expected],
                                              expected_touch_area=0x2000, check=lambda: checks.append(1), adapter='adapter')
        self.assertIs(result, expected)
        self.assertEqual(len(calls), 3)
        self.assertTrue(all(call == calls[0] for call in calls))
        self.assertEqual((calls[0][2]['expected_touch_area'], calls[0][2]['adapter']), (0x2000, 'adapter'))
        self.assertEqual([round(pause, 6) for pause in pauses], [0.04, 0.08])
        # 每次读取前、每次等待前后都执行调用方的时限与停止检查。
        self.assertEqual(len(checks), 3 + 2 * 2)

    def test_snapshot_that_keeps_moving_still_ends_the_read(self):
        result, calls, pauses = self.run_read([TransformChanged('moved')] * 3)
        self.assertIsInstance(result, TransformChanged)
        self.assertEqual((len(calls), len(pauses)), (3, 2))

    def test_other_read_failures_are_not_retried(self):
        result, calls, pauses = self.run_read([ValueError('Rect and Transform native object disagree')])
        self.assertIs(type(result), ValueError)
        self.assertEqual((len(calls), pauses), (1, []))

    def test_deadline_or_stop_during_the_wait_ends_the_retry(self):
        seen = []

        def check():
            seen.append(1)
            if len(seen) == 2:  # 第一次读取失败后的那次检查
                raise TimeoutError('Motion observation deadline expired')

        result, calls, pauses = self.run_read([TransformChanged('moved'), dict(corners='late')], check=check)
        self.assertIsInstance(result, TimeoutError)
        self.assertEqual((len(calls), pauses), (1, []))

    def test_moved_hierarchy_keeps_its_message_and_stays_a_value_error(self):
        self.assertTrue(issubclass(TransformChanged, ValueError))


if __name__ == '__main__':
    unittest.main()
