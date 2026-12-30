import json
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

from check_dds import candidates, check, compare_pixels


class PixelChecks(unittest.TestCase):
    def test_size_mismatch(self):
        for size in (0, 3, 8):
            with self.assertRaises(ValueError):
                compare_pixels(bytes(4), bytes(size))

    def test_color_and_alpha(self):
        self.assertEqual(compare_pixels(bytes(4), bytes([0, 1, 2, 4])),
                         {'max_delta': 4, 'channels_over_2': 1})

    def test_invalid_reference_length(self):
        for size in (0, 3, 5):
            with self.assertRaisesRegex(ValueError, 'RGBA byte count mismatch'):
                compare_pixels(bytes(size), bytes(size))

    def test_absolute_deltas_across_pixels(self):
        self.assertEqual(compare_pixels(bytes([255, 0, 0, 0, 0, 2, 3, 4]), bytes(8)),
                         {'max_delta': 255, 'channels_over_2': 3})


class CandidateChecks(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.archive = Path(folder.name) / 'textures.vfs'
        self.archive.write_bytes(b'prefix')
        self.entries = {}
        self.enterContext(patch('check_dds.index', return_value=self.entries))

    def add(self, name, code=b'DXT1', bits=0, width=32, height=32, caps=0, magic=b'DDS '):
        header = bytearray(128)
        struct.pack_into('<4sI', header, 0, magic, 124)
        struct.pack_into('<II', header, 12, height, width)
        struct.pack_into('<II4sI', header, 76, 32, 4 if code else 64, code, bits)
        struct.pack_into('<I', header, 112, caps)
        with self.archive.open('ab') as stream:
            self.entries[name] = dict(Path=name, Offset=stream.tell(), Size=128)
            stream.write(header)

    def test_first_per_format_and_inclusive_dimensions(self):
        self.add('first.TEX', width=1024)
        self.add('second.tex')
        self.add('three.tex', b'DXT3')
        self.add('five.tex', b'DXT5')
        self.add('rgb.tex', b'', 24)
        self.add('rgba.tex', b'', 32)
        selected = candidates(self.archive)
        self.assertEqual({fmt: entry['Path'] for fmt, entry in selected.items()},
                         {'DXT1': 'first.TEX', 'DXT3': 'three.tex', 'DXT5': 'five.tex',
                          'BGR8': 'rgb.tex', 'BGRA8': 'rgba.tex'})

    def test_unsupported_entries(self):
        self.add('other.bin')
        self.add('tiny.tex', height=31)
        self.add('wide.tex', width=1025)
        self.add('cube.tex', caps=512)
        self.add('unknown.tex', b'DX10')
        self.add('sixteen.tex', b'', 16)
        self.add('short.tex')
        self.entries['short.tex']['Size'] = 127
        self.add('large.tex')
        self.entries['large.tex']['Size'] = 8*1024*1024 + 1
        self.assertEqual(candidates(self.archive), {})

    def test_wrong_magic_does_not_displace_valid_sample(self):
        self.add('fake.tex', magic=b'BAD!')
        self.add('real.tex')
        self.assertEqual(candidates(self.archive)['DXT1']['Path'], 'real.tex')

    def test_truncated_header(self):
        self.add('short.tex')
        self.archive.write_bytes(self.archive.read_bytes()[:-1])
        self.assertEqual(candidates(self.archive), {})

    def test_offset_beyond_eof(self):
        self.add('short.tex')
        self.entries['short.tex']['Offset'] = 999
        self.assertEqual(candidates(self.archive), {})


class DecoderChecks(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.archive = self.root / 'test.vfs'
        self.enterContext(patch('check_dds.candidates', return_value={'DXT1': {'Path': 'a.tex'}}))
        self.enterContext(patch('check_dds.subprocess.run'))
        self.output = self.enterContext(patch('check_dds.subprocess.check_output'))
        self.info = dict(PixelFormat='DXT1', FaceCount=1, TrailingSize=0, Width=2, Height=1)

    def test_unexpected_metadata_stops_before_decode(self):
        for change in [dict(PixelFormat='DXT5'), dict(FaceCount=6), dict(TrailingSize=1)]:
            with self.subTest(change=change):
                self.output.return_value = json.dumps(self.info | change)
                with self.assertRaisesRegex(ValueError, 'unexpected sample metadata'):
                    check(self.archive, self.root, None, 'ffmpeg')
                self.output.assert_called_once()
                self.output.reset_mock()

    def test_incomplete_frame(self):
        self.output.side_effect = [json.dumps(self.info), bytes(7)]
        with self.assertRaisesRegex(ValueError, 'unexpected decoded length'):
            check(self.archive, self.root, None, 'ffmpeg')

    def test_godot_comparison(self):
        self.output.side_effect = [json.dumps(self.info), bytes(8)]
        (self.root / 'DXT1.rgba').write_bytes(bytes(7) + b'\x03')
        self.assertEqual(check(self.archive, self.root, 'godot', 'ffmpeg'),
                         {'DXT1': {'width': 2, 'height': 1, 'ffmpeg_rgba': True,
                                   'godot': {'max_delta': 3, 'channels_over_2': 1}}})
