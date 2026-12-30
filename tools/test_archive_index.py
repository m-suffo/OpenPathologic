import json
from pathlib import Path
import stat
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import archive_index


class ArchiveIndexTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.archive = Path(folder.name) / 'test.vfs'
        self.archive.touch()
        self.inspect = self.enterContext(patch('archive_index.subprocess.check_output'))

    def test_normalized_lookup_preserves_original_entry(self):
        entry = {'Path': 'Art\\A.TeX', 'Offset': 42, 'Size': 10}
        self.inspect.return_value = json.dumps([entry]).encode()
        self.assertEqual(archive_index.index(self.archive), {'art/a.tex': entry})
        self.inspect.assert_called_once_with(['dotnet', archive_index.CLI, 'inspect', self.archive])

    def test_empty_index_with_explicit_encoding(self):
        self.inspect.return_value = b'[]'
        self.assertEqual(archive_index.index(self.archive, cp1251=True), {})
        self.inspect.assert_called_once_with(['dotnet', archive_index.CLI, '--cp1251', 'inspect', self.archive])

    def test_ambiguous_normalized_paths(self):
        self.inspect.return_value = json.dumps([{'Path': 'A\\b'}, {'Path': 'a/B'}]).encode()
        with self.assertRaisesRegex(ValueError, 'ambiguous archive path'):
            archive_index.index(self.archive)

    def test_missing_archive(self):
        with self.assertRaises(FileNotFoundError):
            archive_index.index(self.archive.with_name('missing.vfs'))
        self.inspect.assert_not_called()

    def test_links_rejected_before_inspection(self):
        for symlink, attributes in [(True, 0), (False, stat.FILE_ATTRIBUTE_REPARSE_POINT)]:
            with self.subTest(symlink=symlink), patch.object(Path, 'lstat') as info, \
                    patch.object(Path, 'is_symlink', return_value=symlink):
                info.return_value.st_file_attributes = attributes
                with self.assertRaisesRegex(ValueError, 'unsupported archive link'):
                    archive_index.index(self.archive)
                self.inspect.assert_not_called()

    def test_truncated_cli_json(self):
        self.inspect.return_value = b'[{"Path":'
        with self.assertRaises(json.JSONDecodeError):
            archive_index.index(self.archive)

    def test_cli_failure_propagates(self):
        self.inspect.side_effect = subprocess.CalledProcessError(2, 'dotnet')
        with self.assertRaises(subprocess.CalledProcessError):
            archive_index.index(self.archive)
