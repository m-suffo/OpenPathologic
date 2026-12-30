from pathlib import Path
import tempfile
import unittest

from package_demo import wrap_test


class NotebookTestPackageTests(unittest.TestCase):
    def test_only_what_is_opened_or_read_is_in_sight(self):
        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder)
            (output / 'PruebaNotebook/old').mkdir(parents=True)
            program = output / 'OpenPathologic'
            program.mkdir()
            for name in ('LEEME.txt', 'OpenPathologic.exe'):
                (program / name).write_bytes(b'x')
            test = wrap_test(output, program)
            self.assertEqual(sorted(path.name for path in test.iterdir()), ['LEEME.txt', 'PROBAR.cmd', 'programa'])
            self.assertEqual([path.name for path in (test / 'programa').iterdir()], ['OpenPathologic.exe'])
            self.assertLessEqual(len((test / 'LEEME.txt').read_text(encoding='utf-8-sig').splitlines()), 25)
            command = (test / 'PROBAR.cmd').read_bytes()
            self.assertTrue(command.startswith(b'@echo off\r\n') and b'\r\r' not in command)


if __name__ == '__main__':
    unittest.main()
