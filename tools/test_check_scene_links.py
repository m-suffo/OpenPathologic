from io import BytesIO
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
from types import SimpleNamespace

from check_scene_links import actor_link, inspect_scene, parse_xml, payload, texture_candidates, vector3


class SceneChecks(unittest.TestCase):
    def test_no_dtd_or_nul(self):
        for xml in (b'<!DOCTYPE Scene><Scene/>', b'<\0Scene/>'):
            with self.assertRaises(ValueError):
                parse_xml(xml)

    def test_truncation_and_limit(self):
        entry = {'Offset': 1, 'Size': 3}
        with self.assertRaises(ValueError):
            payload(BytesIO(b'ab'), entry, 3)
        with self.assertRaises(ValueError):
            payload(BytesIO(b'abcd'), entry, 2)
        self.assertEqual(payload(BytesIO(b'abcd'), entry, 2, prefix=True), b'bc')

    def test_vector_checks(self):
        vector3('1 -5.2 3e-3')
        for vector in ['0 0', '0 0 1 2', 'nan 1 1', '0 inf 0']:
            with self.assertRaises(ValueError):
                vector3(vector)

    def test_link_requires_a_complete_type_zero_record(self):
        self.assertEqual(actor_link(bytes(40) + b'\x06A.mesh'), 'a.mesh')
        self.assertIsNone(actor_link(bytes(40) + b'\x06A.mes'))
        self.assertIsNone(actor_link(b'\x02' + bytes(39) + b'\x06A.mesh'))

    def test_only_indexed_and_length_prefixed_candidates(self):
        buf = b'\x05a.tex\x05B.TEX\x05c.tex\x07d.tex'
        self.assertEqual(texture_candidates(buf, {'a.tex', 'b.tex', 'd.tex'}), {'a.tex', 'b.tex'})

    def test_cycle_alias_and_unresolved_name(self):
        docs = {
            'Scenes': {
                'one.isc': b'<Scene><reference filename="Two.isc" node="Scene"/><Level>hall</Level></Scene>',
                'two.isc': (b'<Scene><reference filename="one.isc" node="Scene"/>'
                            b'<Actor Name="crate"/><Actor Name="missing"/><Actor Type="other"/>'
                            b'<Point Position="1 2 3" Direction="0 0 1"/><Script>test.bin</Script></Scene>')},
            'Actors': {'hall': b'\x06x.mesh', 'crate': bytes(40) + b'\x06y.mesh'},
            'Geometries': {'x.mesh': b'', 'y.mesh': b'\x05a.tex'},
            'Scripts': {'test.bin': b''}, 'Textures': {'a.tex': b''}}
        with tempfile.TemporaryDirectory() as tmp:
            indices = {}
            for group, files in docs.items():
                indices[group] = {}
                with (Path(tmp)/(group+'.vfs')).open('wb') as stream:
                    for name, data in files.items():
                        indices[group][name] = {'Offset': stream.tell(), 'Size': len(data)}
                        stream.write(data)
            with patch('check_scene_links.index', side_effect=lambda p, **kw: indices[p.stem]):
                report = inspect_scene(Path(tmp), 'ONE.isc')
            with patch('check_scene_links.index', side_effect=lambda p, **kw: indices[p.stem]), \
                    patch('check_scene_links.subprocess.run') as run:
                run.return_value = SimpleNamespace(
                    returncode=0, stdout='{"MeshCount":1,"AcceptedCount":1,"ErrorExamples":{"x":"y.mesh"}}')
                checked = inspect_scene(Path(tmp), 'ONE.isc', check_meshes=True)
                self.assertEqual(checked['mesh_audit'], {'MeshCount': 1, 'AcceptedCount': 1})
                self.assertEqual(run.call_args.kwargs['input'], 'y.mesh\n')
                run.return_value = SimpleNamespace(returncode=1, stdout='{"MeshCount":0}')
                with self.assertRaises(ValueError):
                    inspect_scene(Path(tmp), 'ONE.isc', check_meshes=True)
            self.assertEqual(report['isc'], 2)
            self.assertEqual(report['references'], 2)
            self.assertEqual(report['renamed_levels'], 1)
            self.assertEqual(report['renamed_type_zero'], 1)
            self.assertEqual(report['unresolved_actors'], 1)
            self.assertEqual(report['unnamed_actors'], 1)
            self.assertEqual(report['unique_texture_candidates'], 1)
            self.assertNotIn('crate', str(report))
