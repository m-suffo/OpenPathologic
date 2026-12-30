from collections import Counter
from io import BytesIO
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch

from check_precedence import audit, compare_texture, from_log, references


class TestPrecedence(unittest.TestCase):
    def test_compare_beyond_first_chunk(self):
        data = bytes(128 + 65536) + b'x'
        entry = dict(Size=len(data), Offset=1)
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'sample.tex'
            path.write_bytes(data)
            self.assertEqual(compare_texture(BytesIO(b'!' + data), entry, path), ('identical', False))
            self.assertEqual(compare_texture(BytesIO(b'!' + data[:-1] + b'y'), entry, path),
                             ('different', False))
            with self.assertRaisesRegex(ValueError, 'truncated archive payload'):
                compare_texture(BytesIO(b'!' + data[:-1]), entry, path)

    def test_created_only(self):
        lines = [b'time Renderer: Created texture 4 Art\\A.TEX\r\n',
                 b'Renderer: Created texture 5 art/a.tex\n',
                 b'Renderer: Releasing texture 4 (refcount 0) art/a.tex\n',
                 b'Renderer: Attempt to cache texture b.tex']
        self.assertEqual(from_log(lines), Counter({'art/a.tex': 2}))

    def test_literal_image_paths(self):
        xml = b'<a>UI\\A.PnG</a><a>ui/a.png</a><a>unrelated.bin</a>'
        self.assertEqual(references(xml), {'ui/a.png'})

    def test_aggregate_evidence(self):
        def dds(n):
            return b'DDS ' + bytes(8) + struct.pack('<II', n, n) + bytes(108)
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            textures, ui = root/'Textures', root/'UI'
            textures.mkdir()
            ui.mkdir()
            (textures/'first.TEX').write_bytes(dds(8))
            (textures/'only.png').write_bytes(b'image')
            (textures/'shared.png').write_bytes(b'image')
            (ui/'menu.xml').write_bytes(b'<a>only.png</a><a>shared.png</a>')
            original = b'<a>old.tex</a>'
            extra = b'<a>shared.png</a>'
            (root/'UI.vfs').write_bytes(original + extra)
            (root/'Textures.vfs').write_bytes(dds(4) + dds(2))
            entries = [{'first.tex': dict(Offset=0, Size=128), 'old.tex': dict(Offset=128, Size=128)},
                       {'menu.xml': dict(Offset=0, Size=len(original)),
                        'other.xml': dict(Offset=len(original), Size=len(extra))}]
            with patch('check_precedence.index', side_effect=entries):
                r = audit(root, Counter({'only.png': 3, 'shared.png': 2, 'missing.tex': 1}))
            self.assertEqual(r['tex'], {'archive_only': 1, 'different': 1})
            self.assertEqual(r['loose_tex_more_pixels'], 1)
            self.assertEqual(r['changed_ui_xml'], 1)
            self.assertEqual(r['logged_loose_only_exclusive_refs'], 1)
            self.assertEqual(r['exclusive_creation_events'], 3)
            self.assertEqual(r['unresolved_logged'], 1)
            self.assertNotIn('only.png', str(r))
