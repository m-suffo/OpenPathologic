"""End-to-end tests for the built CLI against synthetic inputs only.

Does not build anything: run `dotnet build src/OpenPathologic.Cli` first. Skips when the Debug
DLL or `dotnet` (on PATH or under DOTNET_ROOT) is missing; set `OPENPATHOLOGIC_CLI_DLL` to test
another DLL and fail instead of skipping if it or `dotnet` is missing.
"""
import json
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import unittest

from make_fixtures import archive
from test_check_mesh import compressed, name_table, synthetic_mesh

REPO = Path(__file__).resolve().parents[1]
FIXTURES = REPO / 'fixtures'
CLI_DLL = os.environ.get('OPENPATHOLOGIC_CLI_DLL')
DLL = (Path(CLI_DLL).resolve() if CLI_DLL else
       REPO / 'src' / 'OpenPathologic.Cli' / 'bin' / 'Debug' / 'net10.0' / 'OpenPathologic.Cli.dll')
ERROR_PREFIXES = {2: 'error (invalid argument): ', 3: 'error (malformed data): ', 4: 'error (unsupported format): ',
                  5: 'error (resource not found): ', 6: 'error (I/O error): '}
ENTRY_KEYS = {'Path', 'Size', 'Offset', 'Metadata1', 'Metadata2'}


def find_dotnet():
    found = shutil.which('dotnet')
    if found:
        return found
    root = os.environ.get('DOTNET_ROOT')
    for name in ('dotnet.exe', 'dotnet'):
        if root and (Path(root) / name).is_file():
            return str(Path(root) / name)
    return None


DOTNET = find_dotnet()
if CLI_DLL:
    MISSING = (f'dotnet not found on PATH or DOTNET_ROOT (cannot run {DLL})' if DOTNET is None
               else f'OPENPATHOLOGIC_CLI_DLL points to a missing file: {DLL}' if not DLL.is_file()
               else None)
    SKIP_REASON = None
else:
    MISSING = None
    SKIP_REASON = ('dotnet not found on PATH or DOTNET_ROOT' if DOTNET is None
                   else f'CLI not built: {DLL} missing (run dotnet build src/OpenPathologic.Cli)' if not DLL.is_file()
                   else None)


def synthetic_skinned():
    """A compressed two-bone, three-vertex skinned mesh in the basic (non-extended) layout."""
    runs = (struct.pack('<I', 1) + struct.pack('<If', 0, 1) + struct.pack('<I', 2) + struct.pack('<IfIf', 0, .5, 1, .5)
            + struct.pack('<I', 1) + struct.pack('<If', 1, 1))
    data = struct.pack('<3I', 2, 3, len(runs)) + runs + struct.pack('<IB', 9, 9) + b'skin1.tex'
    data += struct.pack('<BIB3f', 0, 3, 1, 10, 0, -5)
    data += b''.join(struct.pack('<3h', x, y, 0) for x, y in ((-10, 0), (10, 0), (0, 20)))
    data += struct.pack('<3I', 0x201, 0x1FF00000, 0x7FC00) + struct.pack('<6f', 0, 0, 1, 0, .5, 1)
    data += struct.pack('<I3H', 1, 0, 1, 2)
    box = struct.pack('<15f', 0, 0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 2, 3)
    data += struct.pack('<iiiiB', -1, 2, 1, -1, 1) + box + struct.pack('<iiiB', 0, 1, -1, 1) + box
    return compressed(data)


def dds(code=b'DXT1', width=4, height=4, payload=8):
    """A 128-byte legacy DDS header plus a payload; DXT1 4x4 with one level needs 8 bytes."""
    header = bytearray(128)
    struct.pack_into('<4sI', header, 0, b'DDS ', 124)
    struct.pack_into('<II', header, 12, height, width)
    struct.pack_into('<II4s', header, 76, 32, 4, code)
    return bytes(header) + bytes(payload)


@unittest.skipIf(SKIP_REASON, SKIP_REASON)
class CliEndToEnd(unittest.TestCase):
    def test_cli_dll(self):
        if MISSING:
            self.fail(MISSING)

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.temp = Path(folder.name)

    def run_cli(self, *args, stdin=''):
        result = subprocess.run([DOTNET, str(DLL), *map(str, args)], input=stdin, capture_output=True,
                                text=True, encoding='utf-8', errors='replace', timeout=120, cwd=self.temp)
        return result.returncode, result.stdout, result.stderr

    def ok_json(self, *args, stdin='', code=0):
        exit_code, out, err = self.run_cli(*args, stdin=stdin)
        self.assertEqual((exit_code, err), (code, ''), out)
        return json.loads(out)

    def fails(self, code, *args, stdin='', message=None, resource=None):
        exit_code, out, err = self.run_cli(*args, stdin=stdin)
        self.assertEqual(exit_code, code, err)
        self.assertEqual(out, '')
        lines = err.splitlines()
        self.assertTrue(lines[0].startswith(ERROR_PREFIXES[code]), err)
        for line in lines[1:]:
            self.assertRegex(line, r'^  (resource: .+|offset: \d+ \(0x[0-9A-F]+\))$')
        if message:
            self.assertIn(message, lines[0])
        if resource:
            self.assertIn(f'  resource: {resource}', lines)
        return lines

    def write(self, name, data):
        path = self.temp / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
        return path

    def files(self):
        return sorted(p.relative_to(self.temp).as_posix() for p in self.temp.rglob('*'))

    # Usage (2)

    def test_usage(self):
        for args in ((), ('help',), ('inspect',), ('inspect', 'a', 'b'), ('extract', 'a', 'b'),
                     ('--cp1251', 'texture-inspect', 'x'), ('mesh-audit', 'd', '--other'), ('resolve', 'a')):
            with self.subTest(args=args):
                exit_code, out, err = self.run_cli(*args)
                self.assertEqual((exit_code, out), (2, ''))
                self.assertTrue(err.startswith('Usage: '), err)

    # inspect

    def test_inspect_valid(self):
        entries = self.ok_json('inspect', FIXTURES / 'valid.vfs')
        manifest = json.loads((FIXTURES / 'manifest.json').read_text())['valid_entries']
        self.assertEqual([set(e) for e in entries], [ENTRY_KEYS] * 3)
        self.assertEqual([(e['Path'], e['Size']) for e in entries], [(m['path'], m['size']) for m in manifest])
        self.assertEqual(self.ok_json('inspect', FIXTURES / 'empty.vfs'), [])

    def test_inspect_legacy_encoding(self):
        self.fails(3, 'inspect', FIXTURES / 'legacy.vfs')
        entries = self.ok_json('--cp1251', 'inspect', FIXTURES / 'legacy.vfs')
        self.assertEqual([e['Path'] for e in entries], ['\u0434.bin'])

    def test_inspect_malformed(self):
        for name in ('bad-magic', 'nested', 'truncated', 'truncated-index', 'unsafe', 'duplicate', 'bad-encoding',
                     'bad-offset', 'index-overlap', 'huge-count', 'empty-name', 'child-overlap',
                     'child-duplicate', 'child-unsafe', 'child-truncated'):
            with self.subTest(name=name):
                self.fails(3, 'inspect', FIXTURES / f'{name}.vfs')
        self.fails(3, 'inspect', FIXTURES / 'duplicate.vfs', resource='A')

    def test_inspect_unsupported(self):
        for name in ('lp2c', 'child-deeper', 'child-many'):
            with self.subTest(name=name):
                self.fails(4, 'inspect', FIXTURES / f'{name}.vfs')

    def test_inspect_io(self):
        self.fails(6, 'inspect', self.temp / 'missing.vfs')
        self.fails(6, 'inspect', self.temp)

    # extract

    def test_extract_writes_only_the_given_path(self):
        out = self.temp / 'out' / 'test.txt'
        out.parent.mkdir()
        exit_code, stdout, err = self.run_cli('extract', FIXTURES / 'valid.vfs', 'example/TEST.txt', out)
        self.assertEqual((exit_code, err), (0, ''))
        self.assertEqual(stdout.strip(), f'Extracted 25 bytes to {out}')
        self.assertEqual(out.read_bytes(), b'OpenPathologic synthetic\n')
        self.assertEqual(self.files(), ['out', 'out/test.txt'])
        # The archive path has directories; a relative output still lands only in the working directory.
        exit_code, _, err = self.run_cli('extract', FIXTURES / 'valid.vfs', 'long/' + 'x' * 250, 'plain.bin')
        self.assertEqual((exit_code, err), (0, ''))
        self.assertEqual((self.temp / 'plain.bin').read_bytes(), b'xyz')
        self.assertEqual(self.files(), ['out', 'out/test.txt', 'plain.bin'])

    def test_extract_empty_entry(self):
        out = self.temp / 'empty.bin'
        exit_code, _, _ = self.run_cli('extract', FIXTURES / 'valid.vfs', 'empty.bin', out)
        self.assertEqual(exit_code, 0)
        self.assertEqual(out.read_bytes(), b'')

    def test_extract_refuses_existing_output(self):
        out = self.write('existing.bin', b'keep me')
        self.fails(6, 'extract', FIXTURES / 'valid.vfs', 'Example/test.txt', out)
        self.assertEqual(out.read_bytes(), b'keep me')
        self.assertEqual(self.files(), ['existing.bin'])

    def test_extract_failures_write_nothing(self):
        valid = FIXTURES / 'valid.vfs'
        self.fails(5, 'extract', valid, 'missing', self.temp / 'a', message='missing')
        self.fails(2, 'extract', valid, '../a', self.temp / 'b')
        self.fails(2, 'extract', valid, 'C:/a', self.temp / 'c')
        self.fails(3, 'extract', FIXTURES / 'unsafe.vfs', 'x', self.temp / 'd')
        self.fails(4, 'extract', FIXTURES / 'lp2c.vfs', 'a', self.temp / 'e')
        self.fails(6, 'extract', valid, 'Example/test.txt', self.temp / 'no-such-dir' / 'f')
        self.fails(6, 'extract', self.temp / 'missing.vfs', 'a', self.temp / 'g')
        self.assertEqual(self.files(), [])

    # resolve

    def test_resolve(self):
        loose = self.write('loose/example/TEST.TXT', b'loose copy')
        self.write('loose/only.txt', b'only loose')
        directory = loose.parent.parent
        expected_keys = {'Path', 'Size', 'Source', 'HasBoth', 'Sha256'}
        result = self.ok_json('resolve', 'archive-first', FIXTURES / 'valid.vfs', directory, 'Example/test.txt')
        self.assertEqual(set(result), expected_keys)
        manifest = json.loads((FIXTURES / 'manifest.json').read_text())['valid_entries'][0]
        self.assertEqual((result['Source'], result['HasBoth'], result['Size'], result['Sha256'].lower()),
                         ('Archive', True, 25, manifest['sha256']))
        result = self.ok_json('resolve', 'loose-first', FIXTURES / 'valid.vfs', directory, 'Example/test.txt')
        self.assertEqual((result['Path'], result['Source'], result['HasBoth'], result['Size']),
                         ('example/TEST.TXT', 'Loose', True, 10))
        result = self.ok_json('resolve', 'archive-first', FIXTURES / 'valid.vfs', directory, 'only.txt')
        self.assertEqual((result['Source'], result['HasBoth']), ('Loose', False))
        self.assertEqual(self.files(), ['loose', 'loose/example', 'loose/example/TEST.TXT', 'loose/only.txt'])

    def test_resolve_failures(self):
        directory = self.temp / 'loose'
        directory.mkdir()
        valid = FIXTURES / 'valid.vfs'
        self.fails(2, 'resolve', 'sideways', valid, directory, 'a', message='loose-first or archive-first')
        self.fails(2, 'resolve', 'loose-first', valid, directory, '../a')
        self.fails(5, 'resolve', 'loose-first', valid, directory, 'missing')
        self.fails(3, 'resolve', 'loose-first', FIXTURES / 'duplicate.vfs', directory, 'a')
        self.fails(4, 'resolve', 'loose-first', FIXTURES / 'lp2c.vfs', directory, 'a')
        self.fails(6, 'resolve', 'loose-first', valid, self.temp / 'missing-dir', 'a')

    # texture-inspect

    def test_texture_inspect(self):
        info = self.ok_json('texture-inspect', self.write('ok.tex', dds(payload=12)))
        self.assertEqual(set(info), {'Width', 'Height', 'MipLevelCount', 'FourCC', 'RequiredSize', 'TrailingSize',
                                     'PixelFormat', 'FaceCount', 'TopLevelSize', 'HasPartialMipChain'})
        self.assertEqual((info['PixelFormat'], info['RequiredSize'], info['TrailingSize'], info['TopLevelSize']),
                         ('DXT1', 136, 4, 8))

    def test_texture_inspect_failures(self):
        self.fails(3, 'texture-inspect', self.write('short.tex', b'DDS '), message='Missing or truncated DDS header')
        self.fails(3, 'texture-inspect', self.write('empty.tex', b''))
        self.fails(3, 'texture-inspect', self.write('cut.tex', dds(payload=7)), message='Truncated DDS payload')
        self.fails(4, 'texture-inspect', self.write('dx10.tex', dds(b'DX10')), message='DX10')
        self.fails(4, 'texture-inspect', self.write('ctl.tex', dds(b'\x1b[0m')), message='0x6D305B1B')
        self.fails(6, 'texture-inspect', self.temp / 'missing.tex')
        self.fails(6, 'texture-inspect', self.temp)

    # texture-audit

    def test_texture_audit(self):
        keys = {'TextureCount', 'RejectedCount', 'PartialMipChainCount', 'CubemapCount', 'WithTrailingBytesCount',
                'FormatCounts', 'ErrorCounts'}
        textures = self.write('Textures.vfs', archive([(b'a.tex', dds()), (b'b.TEX', dds(width=8, height=8,
                                                                                         payload=32)),
                                                       (b'note.txt', b'not a texture')]))
        report = self.ok_json('texture-audit', textures)
        self.assertEqual(set(report), keys)
        self.assertEqual((report['TextureCount'], report['RejectedCount'], report['PartialMipChainCount'],
                          report['CubemapCount'], report['WithTrailingBytesCount'], report['FormatCounts'],
                          report['ErrorCounts']), (2, 0, 0, 0, 0, {'DXT1': 2}, {}))
        self.write('dir/sub/a.tex', dds())
        self.write('dir/b.tex', dds(b'DX10'))
        self.write('dir/c.tex', b'DDS ')
        report = self.ok_json('texture-audit', self.temp / 'dir', code=1)
        self.assertEqual((report['TextureCount'], report['RejectedCount'], report['PartialMipChainCount'],
                          report['CubemapCount'], report['WithTrailingBytesCount'], report['FormatCounts']),
                         (3, 2, 0, 0, 0, {'DXT1': 1}))
        self.assertEqual(report['ErrorCounts'], {'Missing or truncated DDS header.': 1, 'Unsupported DDS FourCC': 1})
        report = self.ok_json('texture-audit', FIXTURES / 'valid.vfs', code=1)
        self.assertEqual((report['TextureCount'], report['RejectedCount'], report['PartialMipChainCount'],
                          report['CubemapCount'], report['WithTrailingBytesCount'], report['FormatCounts'],
                          report['ErrorCounts']), (0, 0, 0, 0, 0, {}, {}))

    def test_texture_audit_failures(self):
        self.fails(3, 'texture-audit', FIXTURES / 'duplicate.vfs')
        self.fails(4, 'texture-audit', FIXTURES / 'lp2c.vfs')
        self.fails(6, 'texture-audit', self.temp / 'missing.vfs')

    # mesh-audit and mesh-inspect

    def mesh_data(self, meshes, textures=((b'abc.tex', b''),)):
        directory = self.temp / 'data'
        self.write('data/Geometries.vfs', archive(meshes))
        self.write('data/Textures.vfs', archive(list(textures)))
        return directory

    def test_scene_audit(self):
        self.write('Actors.vfs', archive([(b'level', b'\x04good'), (b'other', b'\x03bad'),
                                          (b'missing', b'\x04gone'),
                                          (b'light', struct.pack('<II6fII', 1, 0, 0, 0, 0, 1, .5, 2, 0, 0))]))
        self.write('Geometries.vfs', archive([(b'good', synthetic_mesh()), (b'bad', synthetic_mesh(layout=5))]))
        scenes = [(b'base.ISC', b'<Scene><Level>level</Level><Ambient>1 2 3</Ambient><Actor Name="light"/></Scene>'),
                  (b'room.isc', b'<Scene><reference node="Scene" filename="base.ISC"/></Scene>'),
                  (b'ignore.xml', b'junk')]
        self.write('Scenes.vfs', archive(scenes))
        report = self.ok_json('scene-audit', self.temp)
        self.assertCountEqual(report['AcceptedScenes'], ['base.ISC', 'room.isc'])
        self.assertEqual((report['LevelCount'], report['AmbientSceneCount'], report['LightCount'],
                          report['ActorCounts']), (2, 2, 2, {'1': 2}))
        scenes.extend([(b'odd.isc', b'<Scene><Level>other</Level></Scene>'),
                       (b'mixed.isc', b'<Scene><Level>other</Level><Level>missing</Level></Scene>'),
                       (b'broken.isc', b'<Scene>')])
        self.write('Scenes.vfs', archive(scenes))
        report = self.ok_json('--cp1251', 'scene-audit', self.temp, code=1)
        self.assertEqual((report['SceneCount'], report['AcceptedCount'], report['UnsupportedCount'],
                          report['MalformedCount']), (5, 2, 1, 2))
        self.assertEqual(sorted(report['ErrorCounts'].values()), [1, 1, 2])
        self.assertEqual(report['ErrorCounts'].keys(), report['ErrorExamples'].keys())
        self.assertEqual({f['Scene']: f['Status'] for f in report['Failures']},
                         {'odd.isc': 'unsupported', 'mixed.isc': 'malformed', 'broken.isc': 'malformed'})

    def test_mesh_audit(self):
        directory = self.mesh_data([(b'obj/one.mesh', synthetic_mesh()), (b'obj/bad.mesh', b'junk'),
                                    (b'odd.MESH', synthetic_mesh(layout=5)), (b'readme.txt', b'not a mesh')])
        report = self.ok_json('mesh-audit', directory, code=1)
        self.assertTrue({'MeshCount', 'AcceptedCount', 'UnsupportedCount', 'MalformedCount', 'TriangleCount',
                         'MissingTextureCount', 'LayoutCounts', 'ErrorCounts', 'ErrorExamples'} <= set(report))
        self.assertEqual((report['MeshCount'], report['AcceptedCount'], report['MalformedCount'],
                          report['UnsupportedCount'], report['TriangleCount'], report['MissingTextureCount'],
                          report['TextureNameCount']), (3, 1, 1, 1, 1, 0, 1))
        self.assertEqual(report['LayoutCounts'], {'1': 1})
        self.assertEqual(report['ErrorCounts'], {
            'MalformedDataException: Mesh data is truncated.': 1,
            'UnsupportedFormatException: Group layout 5 with a zero prefix is not supported.': 1})
        self.assertEqual(report['ErrorExamples'], {
            'MalformedDataException: Mesh data is truncated.': 'obj/bad.mesh',
            'UnsupportedFormatException: Group layout 5 with a zero prefix is not supported.': 'odd.MESH'})
        report = self.ok_json('mesh-audit', directory, '--stdin', stdin='OBJ/ONE.MESH\n\nobj/one.mesh\n')
        self.assertEqual((report['MeshCount'], report['AcceptedCount'], report['TextureNameCount'],
                          report['LayoutCounts'], report['ErrorCounts'], report['ErrorExamples']),
                         (1, 1, 1, {'1': 1}, {}, {}))
        report = self.ok_json('mesh-audit', self.mesh_data([(b'one.mesh', synthetic_mesh())], textures=()), code=1)
        self.assertEqual((report['TextureNameCount'], report['MissingTextureCount'], report['LayoutCounts'],
                          report['ErrorCounts'], report['ErrorExamples']), (1, 1, {'1': 1}, {}, {}))

    def test_mesh_audit_skinned_and_name_tables(self):
        textures = ((b'abc.tex', b''), (b'skin1.tex', b''))
        meshes = [(b'one.mesh', synthetic_mesh()), (b'npc.mesh', synthetic_skinned()),
                  (b'table.mesh', compressed(name_table()))]
        report = self.ok_json('mesh-audit', self.mesh_data(meshes, textures))
        self.assertEqual((report['MeshCount'], report['AcceptedCount'], report['StaticCount'], report['SkinnedCount'],
                          report['NameTableCount'], report['KnownNonMeshCount'], report['UnsupportedCount'],
                          report['MalformedCount'], report['Passed']), (3, 2, 1, 1, 1, 1, 0, 0, True))
        self.assertEqual(report['KnownNonMeshReasons'],
                         {'name table: lists mesh instances by name, holds no geometry': 1})
        self.assertEqual((report['LayoutCounts'], report['ErrorCounts'], report['ErrorExamples'],
                          report['TextureNameCount'], report['SkinnedTextureNameCount']),
                         ({'1': 1}, {}, {}, 1, 1))
        # Unknown and malformed files still fail, next to known categories.
        meshes.append((b'bad.mesh', b'junk'))
        report = self.ok_json('mesh-audit', self.mesh_data(meshes, textures), code=1)
        self.assertEqual((report['MeshCount'], report['AcceptedCount'], report['KnownNonMeshCount'],
                          report['MalformedCount'], report['Passed'], report['LayoutCounts'],
                          report['ErrorCounts'], report['ErrorExamples']),
                         (4, 2, 1, 1, False, {'1': 1},
                          {'MalformedDataException: Mesh data is truncated.': 1},
                          {'MalformedDataException: Mesh data is truncated.': 'bad.mesh'}))
        meshes[-1] = (b'odd.mesh', synthetic_mesh(layout=5))
        report = self.ok_json('mesh-audit', self.mesh_data(meshes, textures), code=1)
        self.assertEqual((report['UnsupportedCount'], report['Passed'], report['LayoutCounts'],
                          report['ErrorCounts'], report['ErrorExamples']),
                         (1, False, {'1': 1},
                          {'UnsupportedFormatException: Group layout 5 with a zero prefix is not supported.': 1},
                          {'UnsupportedFormatException: Group layout 5 with a zero prefix is not supported.': 'odd.mesh'}))
        # A missing skinned texture still fails.
        report = self.ok_json('mesh-audit', self.mesh_data(meshes[1:2], textures=((b'abc.tex', b''),)), code=1)
        self.assertEqual((report['MeshCount'], report['AcceptedCount'], report['SkinnedCount'],
                          report['SkinnedTextureNameCount'], report['SkinnedMissingTextureCount'],
                          report['LayoutCounts'], report['ErrorCounts']), (1, 1, 1, 1, 1, {}, {}))

    def test_mesh_audit_failures(self):
        directory = self.mesh_data([(b'one.mesh', synthetic_mesh())])
        self.fails(5, 'mesh-audit', directory, '--stdin', stdin='missing.mesh\n')
        self.fails(2, 'mesh-audit', directory, '--stdin', stdin='../one.mesh\n')
        self.fails(6, 'mesh-audit', self.temp / 'missing')
        (directory / 'Textures.vfs').unlink()
        self.fails(6, 'mesh-audit', directory)
        self.write('data/Textures.vfs', (FIXTURES / 'lp2c.vfs').read_bytes())
        self.fails(4, 'mesh-audit', directory)
        self.write('data/Textures.vfs', (FIXTURES / 'duplicate.vfs').read_bytes())
        self.fails(3, 'mesh-audit', directory)

    def test_mesh_inspect(self):
        geometries = self.mesh_data([(b'obj/one.mesh', synthetic_mesh()), (b'bad.mesh', b'junk'),
                                     (b'odd.mesh', synthetic_mesh(layout=5))]) / 'Geometries.vfs'
        groups = self.ok_json('mesh-inspect', geometries, 'OBJ/one.mesh')
        self.assertEqual(len(groups), 1)
        self.assertEqual(set(groups[0]), {'GroupId', 'Layout', 'TextureName', 'HasQuantizedPositions', 'Positions',
                                          'Normals', 'UVs', 'Indices'})
        self.assertEqual((groups[0]['TextureName'], groups[0]['Indices']), ('abc.tex', [0, 1, 2]))
        self.fails(3, 'mesh-inspect', geometries, 'bad.mesh', resource='bad.mesh')
        self.fails(4, 'mesh-inspect', geometries, 'odd.mesh', message='layout 5', resource='odd.mesh')
        self.fails(5, 'mesh-inspect', geometries, 'missing.mesh')
        self.fails(2, 'mesh-inspect', geometries, '../one.mesh')
        self.fails(4, 'mesh-inspect', FIXTURES / 'lp2c.vfs', 'a')
        self.fails(6, 'mesh-inspect', self.temp / 'missing.vfs', 'a')


if __name__ == '__main__':
    unittest.main()
