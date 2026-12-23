"""精准寻色读取色板位置：同一根节点下的界面节点再多也能读，读错的数据仍被拒绝。"""
from pathlib import Path
import struct
import sys
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from mabitool_color._vendor.native_live import read_native_transform as transform
from mabitool_color._vendor.native_live.build_adapters import NATIVE_OFFSETS


class Hierarchy:
    """只存放选中节点祖先链（从子到根）的稀疏内存，层级可以任意大。"""

    def __init__(self, capacity, indices, stored_capacity=None):
        self.memory = {}
        self.managed, data, trs, parents, natives = 0x10000, 0x20000, 0x100000000, 0x200000000, 0x300000000
        native = lambda position: 0x40000 + position * 0x1000
        self.put(self.managed, '<Q', 0x9000)
        self.put(self.managed + NATIVE_OFFSETS.managed_native, '<Q', native(0))
        self.put(data, '<Qi', 0, 0)
        self.put(data + 0x10, '<i', capacity if stored_capacity is None else stored_capacity)
        self.put(data + NATIVE_OFFSETS.hierarchy_local_trs, '<Q', trs)
        self.put(data + 0x20, '<Q', parents)
        self.put(data + 0x30, '<Q', natives)
        for position, index in enumerate(indices):
            last = position == len(indices) - 1
            self.put(native(position) + NATIVE_OFFSETS.transform_access, '<Qi', data, index)
            self.put(native(position) + NATIVE_OFFSETS.transform_parent, '<Q', 0 if last else native(position + 1))
            self.put(natives + index * 8, '<Q', native(position))
            self.put(parents + index * 4, '<i', -1 if last else indices[position + 1])
            self.put(trs + index * NATIVE_OFFSETS.trs_stride, '<12f', 10 * (position + 1), 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 0)

    def put(self, address, layout, *values):
        self.memory[address] = struct.pack(layout, *values)

    def read(self, address, size):
        return self.memory[address][:size]

    def class_name(self, address):
        return 'UnityEngine.RectTransform'


class TransformHierarchyTests(unittest.TestCase):
    def read(self, hierarchy):
        with mock.patch.object(transform, 'supported_unityplayer', lambda sha256: True):
            return transform.read_native_transform_matrix(hierarchy, hierarchy.managed, unityplayer_sha256='c')

    def test_the_ancestry_is_read_in_a_hierarchy_of_any_size(self):
        for capacity in (64, 65536, 65538, 131072, 1 << 20):
            with self.subTest(capacity=capacity):
                result = self.read(Hierarchy(capacity, [capacity - 1, capacity // 2, 0]))
                self.assertEqual((result['capacity_slots'], result['selected_index']), (capacity, capacity - 1))
                self.assertEqual([row['index'] for row in result['ancestry']], [capacity - 1, capacity // 2, 0])
                self.assertEqual([row[3] for row in result['local_to_world_matrix']][:3], [60, 0, 0])

    def test_implausible_sizes_are_still_refused_with_the_value_read(self):
        for stored, message in ((0, 'Invalid hierarchy capacity: 0'), (-5, 'Invalid hierarchy capacity: -5'),
                                (0x7f7f7f7f, 'Invalid hierarchy capacity: 2139062143'),
                                (32, 'Invalid hierarchy selected index: 63 of 32')):
            with self.subTest(stored=stored), self.assertRaises(ValueError) as raised:
                self.read(Hierarchy(64, [63, 0], stored_capacity=stored))
            self.assertEqual(str(raised.exception), message)

    def test_a_large_hierarchy_keeps_the_backlink_checks(self):
        hierarchy = Hierarchy(131072, [100000, 0])
        hierarchy.put(0x300000000 + 100000 * 8, '<Q', 0x41000)
        with self.assertRaisesRegex(ValueError, 'backlink mismatch'):
            self.read(hierarchy)


if __name__ == '__main__': unittest.main()
