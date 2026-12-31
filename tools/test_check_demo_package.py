from pathlib import Path
import tempfile
import unittest

from check_demo_package import PLACEHOLDER, problems

FIXTURES = Path(__file__).resolve().parent.parent / 'fixtures'


class DemoPackageTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.package = Path(folder.name)
        self.add('LEEME.txt', b'text')
        self.add('game/RoomView.cs', PLACEHOLDER)
        self.add('game/.godot/mono/temp/bin/Debug/OpenPathologic.Godot.dll', b'MZ ImportedScene')

    def add(self, name, content):
        path = self.package / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)

    def found(self, data=None):
        return problems(self.package, data)[1]

    def test_clean_package(self):
        self.assertEqual(self.found(), [])

    def test_empty_folder_is_not_a_package(self):
        self.assertTrue(problems(self.package / 'nothing')[1])

    def test_tidy_package(self):
        assembly = 'files/game/.godot/mono/temp/bin/Debug/OpenPathologic.Runtime.dll'
        for name in ('README.txt', 'OpenPathologic.exe', 'files/version.txt', 'files/importer/OpenPathologic.Cli.dll'):
            self.add(name, b'x')
        self.assertEqual(self.found(), [])
        self.add(assembly, b'MZ CreateWorld')
        self.add('files/notes.txt', b'x')
        self.assertEqual(self.found(), [f'{assembly}: has generated scripts inside', 'files/notes.txt: not expected in the package'])

    def test_generated_scripts(self):
        assemblies = 'game/.godot/mono/temp/bin/Debug/'
        for name, content in (('import/ImportedScene.g.cs', b'x'), (assemblies + 'OpenPathologic.Imported.dll', b'MZ'),
                              (assemblies + 'OpenPathologic.Runtime.dll', b'MZ CreateWorld'), ('game/Other.cs', b'class Other;')):
            with self.subTest(name):
                self.add(name, content)
                self.assertTrue(any(problem.startswith(name) for problem in self.found()))

    def test_unexpected_and_original_files(self):
        self.add('runtime/shared/Microsoft.NETCore.App/10.0.0/picture.png', b'x')
        self.add('licences/sound.txt', b'OggS')
        self.assertEqual(self.found(), ['licences/sound.txt: an asset',
                                        'runtime/shared/Microsoft.NETCore.App/10.0.0/picture.png: not expected in the package'])

    def test_same_bytes_as_a_resource_of_an_archive(self):
        from archive_index import index
        archive = FIXTURES / 'valid.vfs'
        entry = next(each for each in index(archive, cp1251=True).values() if each['Size'] > 0)
        self.add('version.txt', archive.read_bytes()[entry['Offset']:entry['Offset'] + entry['Size']])
        self.assertTrue(any('the same as' in problem for problem in self.found(only_valid_archive(self))))


def only_valid_archive(test):
    folder = tempfile.TemporaryDirectory()
    test.addCleanup(folder.cleanup)
    (Path(folder.name) / 'valid.vfs').write_bytes((FIXTURES / 'valid.vfs').read_bytes())
    return Path(folder.name)


if __name__ == '__main__':
    unittest.main()
