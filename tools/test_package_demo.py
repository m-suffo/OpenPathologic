from pathlib import Path
import tempfile
import unittest

from package_demo import tidy, wrap_test


class NotebookTestPackageTests(unittest.TestCase):
    def test_only_what_is_opened_or_read_is_in_sight(self):
        with tempfile.TemporaryDirectory() as folder:
            output = Path(folder)
            (output / 'PruebaNotebook/old').mkdir(parents=True)
            program = output / 'OpenPathologic'
            program.mkdir()
            (program / 'OpenPathologic.exe').write_bytes(b'x')
            test = wrap_test(output, program)
            self.assertEqual(sorted(path.name for path in test.iterdir()), ['LEEME.txt', 'PROBAR.cmd', 'programa'])
            self.assertEqual([path.name for path in (test / 'programa').iterdir()], ['OpenPathologic.exe'])
            self.assertLessEqual(len((test / 'LEEME.txt').read_text(encoding='utf-8-sig').splitlines()), 25)
            command = (test / 'PROBAR.cmd').read_bytes()
            self.assertTrue(command.startswith(b'@echo off\r\n') and b'\r\r' not in command)

    def test_the_demo_shows_the_program_and_the_text_alone(self):
        with tempfile.TemporaryDirectory() as folder:
            package, host = Path(folder) / 'OpenPathologic', Path(folder) / 'host.exe'
            package.mkdir()
            for name in ('OpenPathologic.exe', 'OpenPathologic.dll'):
                (package / name).write_bytes(b'flat')
            host.write_bytes(b'tidy')
            tidy(package, host)
            self.assertEqual(sorted(path.name for path in package.iterdir()), ['OpenPathologic.exe', 'README.txt', 'files'])
            self.assertEqual((package / 'OpenPathologic.exe').read_bytes(), b'tidy')
            self.assertEqual([path.name for path in (package / 'files').iterdir()], ['OpenPathologic.dll'])


if __name__ == '__main__':
    unittest.main()
