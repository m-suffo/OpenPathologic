import json
import tempfile
from unittest.mock import Mock
import unittest
from pathlib import Path
from types import SimpleNamespace
from probe_game import probe_archive
from compare_readers import compare, cli_index_digest

ROOT = Path(__file__).resolve().parents[1] / 'fixtures'


class TestCompare(unittest.TestCase):
    def test_unsafe_and_missing_archives_never_invoke_cli(self):
        names = ['../a.vfs', '..\\b.vfs', '/c.vfs', 'missing.vfs']
        probe = {'archives': [dict(name=name, status='ok_flat') for name in names]}
        runner = Mock()
        with tempfile.TemporaryDirectory() as folder:
            report = compare(Path(folder), probe, ['mock-cli'], runner)
        runner.assert_not_called()
        self.assertEqual([row['status'] for row in report['archives']],
                         ['invalid_archive_name'] * 3 + ['archive_unavailable'])
        self.assertEqual(report['failures'], 4)

    def test_empty_digest(self):
        self.assertEqual(cli_index_digest([]), probe_archive(ROOT/'empty.vfs')['index_sha256'])

    def test_match_and_skip(self):
        probe = {'archives': [probe_archive(ROOT/'empty.vfs'), probe_archive(ROOT/'lp2c.vfs')]}
        def runner(cmd, **kwargs):
            self.assertEqual(cmd[-2], 'inspect')
            self.assertEqual(Path(cmd[-1]).name, 'empty.vfs')
            return SimpleNamespace(returncode=0, stdout='[]')
        report = compare(ROOT, probe, ['mock-cli'], runner)
        self.assertEqual((report['matches'], report['skipped'], report['failures']), (1, 1, 0))
        self.assertEqual(report['status'], 'matched')

    def test_nonempty_fixture(self):
        entries = [
            {'Path':'Example/test.txt','Size':25,'Offset':343,'Metadata1':4660,'Metadata2':0},
            {'Path':'empty.bin','Size':0,'Offset':368,'Metadata1':4660,'Metadata2':0},
            {'Path':'long/'+'x'*250,'Size':3,'Offset':368,'Metadata1':4660,'Metadata2':0},
        ]
        probe = {'archives': [probe_archive(ROOT/'valid.vfs')]}
        report = compare(ROOT, probe, ['mock-cli'], lambda *a, **kw: SimpleNamespace(returncode=0, stdout=json.dumps(entries)))
        self.assertEqual(report['status'], 'matched')

    def test_explicit_encoding(self):
        probe = {'archives': [probe_archive(ROOT/'legacy.vfs', use_cp1251=True)]}
        def runner(cmd, **kwargs):
            self.assertEqual(cmd[1:3], ['--cp1251', 'inspect'])
            entry = dict(Path='\u0434.bin', Size=6, Offset=34, Metadata1=4660, Metadata2=0)
            return SimpleNamespace(returncode=0, stdout=json.dumps([entry]))
        self.assertEqual(compare(ROOT, probe, ['mock-cli'], runner)['matches'], 1)

    def test_mismatch(self):
        probe = {'archives': [probe_archive(ROOT/'valid.vfs')]}
        report = compare(ROOT, probe, ['mock-cli'], lambda *a, **kw: SimpleNamespace(returncode=0, stdout='[]'))
        self.assertEqual(report['archives'][0]['status'], 'mismatch')
        self.assertEqual(report['failures'], 1)

    def test_cli_error(self):
        probe = {'archives': [probe_archive(ROOT/'empty.vfs')]}
        report = compare(ROOT, probe, ['mock-cli'], lambda *a, **kw: SimpleNamespace(returncode=1, stdout=''))
        self.assertEqual(report['archives'][0]['status'], 'cli_error')

    def test_invalid_json(self):
        probe = {'archives': [probe_archive(ROOT/'empty.vfs')]}
        report = compare(ROOT, probe, ['mock-cli'], lambda *a, **kw: SimpleNamespace(returncode=0, stdout='not json'))
        self.assertEqual(report['archives'][0]['status'], 'comparison_error')

    def test_no_comparable(self):
        report = compare(ROOT, {'archives': [probe_archive(ROOT/'lp2c.vfs')]}, ['mock-cli'])
        self.assertEqual(report['status'], 'no_comparable_archives')

    def test_metadata_order_matters(self):
        first = {'Path':'a', 'Size':1, 'Offset':50, 'Metadata1':0, 'Metadata2':0}
        second = dict(first, Path='b')
        self.assertNotEqual(cli_index_digest([first, second]), cli_index_digest([second, first]))
        self.assertNotEqual(cli_index_digest([first]), cli_index_digest([dict(first, Metadata2=1)]))
