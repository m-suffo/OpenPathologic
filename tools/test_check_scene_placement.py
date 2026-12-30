import math
from pathlib import Path
import struct
import tempfile
import unittest
from unittest.mock import patch
import zlib

from check_mesh import read_mesh
import check_scene_placement as placement
from test_check_mesh import synthetic_mesh


def actor(trailer=b'\x01\x01', center=(10, 0, -5)):
    return (struct.pack('<I9f', 0, *center, 1.15, 1.15, 0.15, 10, 1, -5)
            + b'\x09Tile.mesh' + trailer)


def block(data):
    raw = zlib.compress(data)
    return struct.pack('<I', len(raw)) + raw


def pair(index=2):
    surface = struct.pack('<I9fI3HB', 3, 0, 0, 0, 1, 0, 0, 0, 1, 0, 1, 0, 1, index, 255)
    return block(surface) + block(b'opaque')


class PlacementTests(unittest.TestCase):
    def test_identity_and_shifted_alias(self):
        mesh = read_mesh(synthetic_mesh())
        fields = placement.static_fields(actor())
        self.assertEqual(fields['link'], 'tile.mesh')
        result = placement.placement(fields, mesh)
        self.assertTrue(result['origin_matches'] and result['fits'] and result['third_inside'])
        self.assertFalse(result['fits_after_adding_center'])
        self.assertFalse(result['fits_after_adding_third'])
        shifted = placement.static_fields(actor(center=(20, 0, -5)))
        result = placement.placement(shifted, mesh)
        self.assertFalse(result['fits'])
        self.assertFalse(result['origin_matches'])

    def test_float_positions_have_no_origin(self):
        fields = placement.static_fields(actor(center=(0, 0, 0)))
        result = placement.placement(fields, read_mesh(synthetic_mesh(mode=0)))
        self.assertIsNone(result['origin_matches'])
        self.assertTrue(result['fits'])

    def test_surface_variants(self):
        for end in (struct.pack('<I', 5), bytes(4) + b'\x01', bytes(5) + pair()):
            fields = placement.static_fields(actor(bytes(2) + pair() + end))
            self.assertEqual(fields['surface']['high'], [1, 1, 0])
            self.assertEqual('second_surface' in fields, len(end) > 5)
        self.assertNotIn('surface', placement.static_fields(actor(b'\x00\x01')))

    def test_malformed_static_actor(self):
        data = actor(bytes(2) + pair() + bytes(5) + pair())
        for length in range(len(data)):
            with self.assertRaises(ValueError):
                placement.static_fields(data[:length])
        for bad in (data + b'x', actor(center=(math.inf, 0, 0)), actor(b'\x01\x02'),
                    actor(bytes(2) + pair(3) + bytes(5)), actor(bytes(2) + b'\xff' * 4),
                    actor(bytes(2) + pair() + struct.pack('<I', 8))):
            with self.assertRaises(ValueError):
                placement.static_fields(bad)

    def test_compression_limits_and_framing(self):
        with patch.object(placement, 'MAX_INFLATED_SIZE', 16):
            with self.assertRaises(ValueError):
                placement.compressed_block(block(bytes(17)), 0)
        for bad in (b'\x01\0\0\0x', block(b'abc')[:-1], b'\x03\0\0\0bad'):
            with self.assertRaises(ValueError):
                placement.compressed_block(bad, 0)

    def test_door_row_matrix(self):
        matrix = (0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 10, 11, 12, 1)
        record = struct.pack('<I3f48x16f44x', 6, 7, 13, 16, *matrix) + b'\x04gate'
        result = placement.door_fields(record, struct.pack('<3f48x', 2, 3, 4))
        self.assertEqual(result['center_error'], 0)
        self.assertEqual(result['link'], 'gate')
        with self.assertRaises(ValueError):
            placement.door_fields(record[:-1], bytes(60))

    def test_light_group(self):
        header = struct.pack('<II6fII', 2, 255, 2, 3, 4, 0, 0, 0, 7, 0)
        group = header + struct.pack('<I6f6f', 2, 1, 2, 3, 0, 0, 0, 3, 4, 5, 0, 0, 0)
        fields = placement.light_fields(group)
        self.assertEqual(fields['mean_error'], 0)
        self.assertEqual(len(fields['members']), 2)
        self.assertEqual(fields['block_id'], 7)
        with self.assertRaises(ValueError):
            placement.light_fields(group[:-1])
        self.assertIn('unsupported', placement.light_fields(header[:-4] + b'\x01\0\0\0'))

    def test_chain_keeps_occurrences_and_breaks_cycles(self):
        files = {
            'Scenes': {
                'base.isc': (b'<Scene><reference filename="child.isc" node="Scene"/>'
                             b'<Actor Name="A" StaticID="7"/><Level>level</Level>'
                             b'<Point Name="Spot" Position="1 2 3" Direction="0 0 1"/></Scene>'),
                'child.isc': (b'<Scene><reference filename="Base.isc" node="Scene"/>'
                              b'<Actor Name="a"/><Actor Type="scripted" Location="spot"/>'
                              b'<Actor Name="missing"/></Scene>')},
            'Actors': {'a': actor(), 'level': b'\x05shell'},
            'Geometries': {'tile.mesh': synthetic_mesh(), 'shell': b''}}
        catalogs = {}
        with tempfile.TemporaryDirectory() as directory:
            for group, entries in files.items():
                catalog = catalogs[group] = {}
                with (Path(directory) / (group + '.vfs')).open('wb') as stream:
                    for name, data in entries.items():
                        catalog[name] = {'Offset': stream.tell(), 'Size': len(data)}
                        stream.write(data)
            with patch.object(placement, 'index', side_effect=lambda path, **kw: catalogs[path.stem]):
                report = placement.inspect(Path(directory), 'child.isc')
        self.assertEqual(report['files'], ['child.isc', 'base.isc'])
        self.assertEqual(report['types'][0], 2)
        self.assertEqual(report['unique_static_links'], 1)
        self.assertEqual(report['checks']['fits'], 1)
        self.assertEqual(report['checks']['duplicate_names'], 1)
        self.assertEqual(report['levels'][0]['link'], 'shell')
        self.assertEqual(report['location_match_counts'], {1: 1})
        self.assertEqual(len(report['objects']), 4)
        self.assertEqual(len(report['missing']), 1)
        self.assertEqual(report['unnamed']['scripted'], 1)

    def test_invalid_references_are_not_followed(self):
        for xml in (b'<Other/>', b'<Scene><reference filename="absent.isc" node="Scene"/></Scene>',
                    b'<Scene><reference filename="base.isc" node="Music"/></Scene>'):
            with self.assertRaises(ValueError):
                list(placement.scene_chain({'base.isc'}, lambda name: xml, 'base.isc'))
