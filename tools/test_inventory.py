import hashlib
import json
from pathlib import Path
import struct
import subprocess
import sys
import tempfile
import unittest


class InventoryTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.data = Path(folder.name)

    def inventory(self, *args, check=True):
        return subprocess.run([sys.executable, '-X', 'utf8', str(Path(__file__).with_name('inventory.py')),
                               self.data, *args], capture_output=True, encoding='utf-8', check=check)

    def test_empty_directory(self):
        self.assertEqual(json.loads(self.inventory().stdout), [])

    def test_only_top_level_archives_in_casefold_order(self):
        header = struct.pack('<4sII', b'LP1C', 257, 0xffffffff)
        (self.data / 'Z.VFS').touch()
        (self.data / 'a.vfs').write_bytes(header + b'body')
        (self.data / 'other.bin').touch()
        nested = self.data / 'nested.vfs'
        nested.mkdir()
        (nested / 'hidden.vfs').touch()
        self.assertEqual(json.loads(self.inventory().stdout), [
            {'name': 'a.vfs', 'size': 16, 'header_hex': header.hex(), 'magic': 'LP1C',
             'field_04': 257, 'field_08': 0xffffffff},
            {'name': 'Z.VFS', 'size': 0, 'header_hex': '', 'magic': ''}])

    def test_short_and_unknown_headers_are_reported_verbatim(self):
        (self.data / 'a.vfs').write_bytes(b'LP1C' + bytes(7))
        (self.data / 'b.vfs').write_bytes(b'\xffBAD' + bytes(8))
        short, unknown = json.loads(self.inventory().stdout)
        self.assertEqual(short['header_hex'], (b'LP1C' + bytes(7)).hex())
        self.assertNotIn('field_04', short)
        self.assertNotIn('field_08', short)
        self.assertEqual(unknown['magic'], '\ufffdBAD')
        self.assertEqual(unknown['field_08'], 0)

    def test_hash_includes_header_and_body(self):
        data = b'LP1C' + bytes(8) + b'payload'
        (self.data / 'a.vfs').write_bytes(data)
        row, = json.loads(self.inventory('--sha256').stdout)
        self.assertEqual(row['sha256'], hashlib.sha256(data).hexdigest())

    def test_missing_directory(self):
        self.data = self.data / 'missing'
        result = self.inventory(check=False)
        self.assertEqual(result.returncode, 2)
        self.assertIn('data directory does not exist', result.stderr)
