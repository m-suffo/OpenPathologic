import tempfile
import unittest
import struct
from pathlib import Path
from probe_game import probe_archive, texture_kind

FIXTURES = Path(__file__).resolve().parents[1] / 'fixtures'

class TestProbe(unittest.TestCase):
    def test_valid(self):
        row = probe_archive(FIXTURES / 'valid.vfs')
        self.assertEqual(row['status'], 'ok_flat')
        self.assertEqual(row['entry_count'], 3)
        self.assertEqual(sum(row['extensions'].values()), 3)
    def test_empty(self):
        self.assertEqual(probe_archive(FIXTURES / 'empty.vfs')['entry_count'], 0)
    def test_layout(self):
        for name in ('lp2c', 'child-deeper', 'child-many', 'bad-magic'):
            self.assertEqual(probe_archive(FIXTURES / (name+'.vfs'))['status'], 'unsupported_layout')
    def test_corruption(self):
        for name in ('nested', 'child-truncated', 'child-overlap', 'child-duplicate', 'child-unsafe',
                     'legacy', 'truncated', 'truncated-index', 'unsafe', 'duplicate', 'bad-encoding', 'bad-offset', 'index-overlap', 'huge-count', 'empty-name'):
            with self.subTest(name=name):
                self.assertEqual(probe_archive(FIXTURES / (name+'.vfs'))['status'], 'error')
    def test_single_child(self):
        row = probe_archive(FIXTURES / 'child.vfs')
        self.assertEqual(row['status'], 'ok_single_child')
        self.assertEqual((row['field_08'], row['entry_count'], row['index_end']), (1, 2, 60))

    def test_legacy_names(self):
        row = probe_archive(FIXTURES / 'legacy.vfs', use_cp1251=True)
        self.assertEqual((row['status'], row['name_encoding']), ('ok_flat', 'cp1251'))
        bad = probe_archive(FIXTURES / 'legacy-undefined.vfs', use_cp1251=True)
        self.assertEqual(bad['status'], 'error')

    def test_texture_sample(self):
        dds = bytearray(136)
        dds[:4] = b'DDS '
        for offset, value in [(4,124),(76,32),(80,4)]:
            struct.pack_into('<I', dds, offset, value)
        dds[84:88] = b'DXT1'
        name = b'synthetic.tex'
        index = bytes([len(name)]) + name + struct.pack('<IIII', len(dds), 12+1+len(name)+16, 0, 0)
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / 'test.vfs'
            path.write_bytes(struct.pack('<4sII', b'LP1C', 0, 1) + index + dds)
            row = probe_archive(path)
            self.assertEqual(row['tex_signatures'], {'DDS:DXT1':1})
            self.assertEqual(probe_archive(path, 0)['tex_sampled'], 0)
    def test_signatures(self):
        self.assertEqual(texture_kind(b'DDS '), 'DDS:truncated-header')
        self.assertEqual(texture_kind(b'DDS ' + bytes(124)), 'DDS:invalid-header')
        self.assertEqual(texture_kind(b'\x89PNG\r\n\x1a\n'), 'PNG')
        self.assertEqual(texture_kind(b'other'), 'unknown')

if __name__ == '__main__': unittest.main()
