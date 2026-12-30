from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

import validate_local


class LocalValidationTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        root = Path(folder.name).resolve()
        self.data = root / 'data'
        self.data.mkdir()
        self.report = root / 'report.json'
        self.comparison = root / 'report-comparison.json'
        self.enterContext(patch('sys.argv', ['validate_local.py', str(self.data), '--report',
                                             str(self.report), '--cp1251']))
        self.stdout = self.enterContext(redirect_stdout(StringIO()))
        self.stderr = self.enterContext(redirect_stderr(StringIO()))
        self.which = self.enterContext(patch('validate_local.shutil.which', return_value=None))
        self.run_command = self.enterContext(patch('validate_local.subprocess.run'))
        self.compare = self.enterContext(patch('validate_local.compare'))
        self.run_command.return_value = subprocess.CompletedProcess([], 0, '{"archives": []}')

    def test_report_outside_data_without_sdk(self):
        self.assertEqual(validate_local.main(), 0)
        self.assertEqual(self.run_command.call_args.args[0][-2:], [str(self.data), '--cp1251'])
        self.assertEqual(json.loads(self.report.read_text()), {'archives': []})
        self.assertIn('SKIP .NET', self.stdout.getvalue())
        self.assertFalse(self.comparison.exists())
        self.compare.assert_not_called()

    def test_report_inside_data_rejected(self):
        with patch('sys.argv', ['validate_local.py', str(self.data), '--report', str(self.data / 'x.json')]):
            with self.assertRaises(SystemExit) as error:
                validate_local.main()
        self.assertEqual(error.exception.code, 2)
        self.assertIn('outside original game data', self.stderr.getvalue())
        self.run_command.assert_not_called()
        self.assertEqual(list(self.data.iterdir()), [])

    def test_existing_reports_preserved(self):
        for existing in (self.comparison, self.report):
            with self.subTest(existing=existing):
                existing.write_bytes(b'original')
                with self.assertRaises(SystemExit) as error:
                    validate_local.main()
                self.assertEqual(error.exception.code, 2)
                self.assertEqual(existing.read_bytes(), b'original')
                existing.unlink()
        self.run_command.assert_not_called()

    def test_probe_failure_writes_nothing(self):
        self.run_command.return_value = subprocess.CompletedProcess([], 2, '', 'probe failed')
        self.assertEqual(validate_local.main(), 1)
        self.assertIn('probe failed', self.stderr.getvalue())
        self.assertFalse(self.report.exists())

    def test_invalid_probe_json_writes_nothing(self):
        self.run_command.return_value.stdout = '{'
        with self.assertRaises(json.JSONDecodeError):
            validate_local.main()
        self.assertFalse(self.report.exists())

    def test_build_failure_preserves_probe(self):
        self.which.return_value = 'dotnet'
        self.run_command.side_effect = [self.run_command.return_value, subprocess.CompletedProcess([], 0),
                                        subprocess.CompletedProcess([], 7)]
        self.assertEqual(validate_local.main(), 7)
        self.assertEqual(json.loads(self.report.read_text()), {'archives': []})
        self.compare.assert_not_called()
        self.assertFalse(self.comparison.exists())

    def test_comparison_requires_matches_and_no_failures(self):
        self.which.return_value = 'dotnet'
        for matches, failures, expected in [(1, 0, 0), (0, 0, 1), (1, 1, 1)]:
            with self.subTest(matches=matches, failures=failures):
                result = dict(matches=matches, failures=failures, skipped=0)
                self.compare.return_value = result
                self.assertEqual(validate_local.main(), expected)
                self.assertEqual(json.loads(self.comparison.read_text()), result)
                self.report.unlink()
                self.comparison.unlink()
