import math
import struct
import unittest
import zlib

from check_mesh import (MAX_COMPRESSION_RATIO, MAX_MESH_SIZE, MalformedMesh, UnsupportedMesh, actor_fields, compare,
                        compare_collision, compare_name_tables, decode_normal, extent_margins, name_table_summary,
                        read_mesh, read_mesh_with_collision, read_name_table, winding_agreement)


def synthetic_mesh(layout=1, mode=1, last_index=2, leading_word=0, extra_flag=0, trailer_records=0,
                   with_layer=False, layer_record_index=2, zero_prefix=True):
    """One made-up triangle; no original names or geometry."""
    out = struct.pack('<3I', leading_word, 1, 4) + struct.pack('<I', layout)
    # The CLI negative fixture uses a zero-prefixed layout 5. The supported
    # layout starts directly with a non-empty key.
    if layout not in (33, 64) and (layout != 5 or zero_prefix):
        out += bytes([extra_flag])
    if layout == 0:
        out += bytes(24)
    else:
        out += bytes([7]) + b'abc.tex' + (b'' if layout in (17, 64) else b'\x00')
        if layout == 5 and not zero_prefix:
            out += bytes(16)
    out += struct.pack('<2I', 3, 1) + bytes(76)
    if layout not in (33, 64):
        out += struct.pack('<I', 1 if with_layer else 0)
        if with_layer:
            out += bytes(64) + struct.pack('<I', 1) + bytes(8) + struct.pack('<I', 0) + struct.pack('<I', 1) + b'z'
            out += struct.pack('<2I', 3, 1) + struct.pack('<3H', 0, 1, layer_record_index) + struct.pack('<H', 0)
            out += bytes(4)
    out += bytes([mode])
    if mode == 1:
        out += struct.pack('<3f', 10.0, 0.0, -5.0)
    for x, y, normal, u, v in ((0, 0, 511 << 20, 0.0, 0.0), (1, 0, 511 << 20, 1.0, 0.0), (0, 1, 0x201, 0.0, 2.5)):
        out += struct.pack('<3h', x * 10, y * 10, 0) if mode == 1 else struct.pack('<3f', x, y, 0)
        if layout != 33:
            out += struct.pack('<I', normal)
        if layout != 0:
            out += struct.pack('<2f', u, v)
        if extra_flag == 1:
            out += b'rgba'
    out += struct.pack('<3H', 0, 1, last_index)
    if with_layer:
        for i in range(3):
            out += struct.pack('<H2f', i, 0.5, 0.5)
            if extra_flag == 1:
                out += b'aux!'
    return out + bytes(196) + struct.pack('<I', trailer_records) + b'\x00'


def raw_mesh(textured, height=2):
    out = struct.pack('<I', 3)
    for i in range(3):
        out += struct.pack('<3f', i, height, i * i)
        if textured:
            out += struct.pack('<2f', 0.25, i)
    out += struct.pack('<I3H', 1, 2, 1, 0)
    return out + (bytes([7]) + b'abc.tex' + bytes(36) if textured else bytes(61))


def terrain(sections=2):
    section = struct.pack('<4f', 1, 2, 3, 4) + synthetic_mesh(mode=0)[4:-201]
    return struct.pack('<I', sections) + section * sections


def bump_mesh(origin=1):
    out = struct.pack('<4I', 0, 1, 0, 3) + bytes([7]) + b'abc.tex' + bytes([0, 6]) + b'd.bump'
    out += struct.pack('<II76xI64xI16xIII', 3, 1, 1, 1, 3, 1, 0)
    out += struct.pack('<B3f', 1, origin, 2, 3)
    for i in range(3):
        out += struct.pack('<3h2f32x', i, i, i * i, 0.1, i)
    out += struct.pack('<3I3H', 511, 511, 511, 2, 1, 0)
    out += b''.join(struct.pack('<H48x', i) for i in range(3))
    return out + struct.pack('<12x3H201x', 0, 1, 2)


def compact_mesh():
    base = synthetic_mesh()
    return struct.pack('<II', 1, 2) + base[12:110] + base[114:-201] + bytes(60)


def with_records():
    record = struct.pack('<I24xI32x5I76x', 2, 2, 1, 0, 1, 0, 1)
    return synthetic_mesh(trailer_records=2)[:-1] + 2 * record + bytes(1)


def synthetic_level(layout=1, mode=1, group=0, face=0, corner=2, layer=0, mapped=0, leaf_x=-0.5):
    out = struct.pack('<IB4f', 1, 2, 1, 0, 0, 0)
    out += struct.pack('<B4I3f', 0, 0, 1, group, face, 3, 2, -1)
    out += struct.pack('<IB4I', 1, 1, 2, 47, 12, 2)
    for z in (0, 1):
        out += struct.pack('<9f', leaf_x, 0, z, 1, 0, z, 0, 1, z)
    out += bytes([0, 255])
    out += struct.pack('<5I', 1, 8, 1, 1, layout) + b'\x07abc.tex' + struct.pack('<IB', 1, mode)
    if mode == 1:
        out += struct.pack('<3f', 0, -10, 5)
    for i in range(3):
        out += struct.pack('<3h' if mode else '<3f', i, -i, i * i)
        if layout != 33:
            out += struct.pack('<I', 511 << 10)
        out += struct.pack('<2f', 1.5, i)
    if layout != 33:
        out += struct.pack('<6I', 1, 8, 8, 0, 0, 1)
        out += b''.join(struct.pack('<H16x', i) for i in (0, 1, corner))
        out += struct.pack('<fII', 1, layer, mapped)
    return out


class LevelReader(unittest.TestCase):
    def test_collision(self):
        groups, (leaf,) = read_mesh_with_collision(synthetic_level())
        self.assertEqual(groups, read_mesh(synthetic_level()))
        self.assertEqual(leaf['center'], (3, 2, -1))
        self.assertEqual(leaf['references'], [(0, 0)])
        self.assertEqual(leaf['object_ids'], [47, 12])
        self.assertEqual(leaf['blob'], bytes([1]))
        self.assertEqual(leaf['triangles'], [((-0.5, 0, z), (1, 0, z), (0, 1, z), flag)
                                             for z, flag in enumerate((0, 255))])
        self.assertEqual(read_mesh_with_collision(synthetic_mesh())[1], [])

    def test_invalid_leaf_position(self):
        with self.assertRaises(MalformedMesh):
            read_mesh_with_collision(synthetic_level(leaf_x=math.inf))

    def test_triangle_list(self):
        (group,) = read_mesh(synthetic_level())
        self.assertEqual(group['positions'][2], (0.2, -10.2, 5.4))
        self.assertEqual(group['normals'][0], (0, 1, 0))
        self.assertEqual(group['uvs'][1], (1.5, 1))
        self.assertEqual(group['indices'], [0, 1, 2])
        self.assertEqual(group['texture'], 'abc.tex')

    def test_float_without_normals(self):
        (group,) = read_mesh(synthetic_level(layout=33, mode=0))
        self.assertEqual(group['normals'], [])
        self.assertEqual(group['positions'][1], (1, -1, 1))

    def test_length(self):
        buf = synthetic_level()
        for length in range(len(buf)):
            with self.assertRaises(MalformedMesh):
                read_mesh(buf[:length])
        with self.assertRaises(MalformedMesh):
            read_mesh(buf + bytes(1))

    def test_indices(self):
        for options in (dict(group=1), dict(face=1), dict(corner=3), dict(layer=1), dict(mapped=1)):
            with self.assertRaises(MalformedMesh):
                read_mesh(synthetic_level(**options))

    def test_variants(self):
        for data in (synthetic_level(layout=17), synthetic_level(mode=2), struct.pack('<II13x', 1, 2)):
            with self.assertRaises(UnsupportedMesh):
                read_mesh(data)


def compressed(payload, level=9, size_delta=0):
    """A stored stream length, then a zlib stream."""
    stream = zlib.compress(payload, level)
    return struct.pack('<i', len(stream) + size_delta) + stream


class CompressedReader(unittest.TestCase):
    def test_inflated_content_parses(self):
        for level in (1, 9):
            data = compressed(synthetic_mesh(with_layer=True), level)
            self.assertEqual(data[4:6], b'\x78\x01' if level == 1 else b'\x78\xda')
            self.assertEqual(read_mesh(data), read_mesh(synthetic_mesh(with_layer=True)))
        self.assertEqual(read_mesh_with_collision(compressed(synthetic_level())),
                         read_mesh_with_collision(synthetic_level()))

    def test_truncated_stream(self):
        data = compressed(synthetic_mesh())
        for length in range(6, len(data)):
            with self.assertRaises(MalformedMesh):
                read_mesh(data[:length])
        for cut in range(1, len(data) - 12):
            shortened = bytearray(data[:-cut])
            struct.pack_into('<I', shortened, 0, len(shortened) - 4)
            with self.assertRaises(MalformedMesh):
                read_mesh(bytes(shortened))

    def test_wrong_stored_length_and_trailing_data(self):
        payload = synthetic_mesh()
        for data in (compressed(payload, size_delta=-1), compressed(payload, size_delta=1),
                     compressed(payload, size_delta=1) + b'\x00', compressed(payload) + b'\x00',
                     compressed(payload, size_delta=-10 ** 6)):
            with self.assertRaises(MalformedMesh):
                read_mesh(data)

    def test_corrupt_stream(self):
        data = bytearray(compressed(synthetic_mesh()))
        data[-2] ^= 1
        with self.assertRaises(MalformedMesh):
            read_mesh(bytes(data))

    def test_bomb_rejected(self):
        with self.assertRaises(UnsupportedMesh):
            read_mesh(compressed(bytes(MAX_COMPRESSION_RATIO * 1024)))
        sparse = bytearray(MAX_MESH_SIZE + 1)
        for i in range(0, len(sparse), 16):
            sparse[i] = (i * 2654435761 >> 24) & 0xff
        data = compressed(bytes(sparse), 1)
        self.assertGreater((len(data) - 4) * MAX_COMPRESSION_RATIO, MAX_MESH_SIZE)
        with self.assertRaises(UnsupportedMesh):
            read_mesh(data)

    def test_unrecognized_and_nested(self):
        for data in (compressed(synthetic_mesh(leading_word=5)), compressed(compressed(synthetic_mesh())),
                     struct.pack('<I', 1) + b'\x78\xbb', struct.pack('<I', 1) + b'\x78\x00'):
            with self.assertRaises(UnsupportedMesh):
                read_mesh(data)


def name_table(oriented=False, first_flag=0, name_count=2, name_index=1, reference_index=0, instances=3,
               colours=0, name=b'plant_a'):
    """Invented names on a 2 x 1 grid: two instances in the first cell, one in the second."""
    data = struct.pack('<I', name_count) + b''.join(bytes([len(n)]) + n for n in (name, b'plant_b'))
    data += struct.pack('<2f2I4fBI4I', 100, -50, 2, 1, 200, 150, 10, 2, 1, 77, 1, instances, colours, 2)

    def instance(off_x, y, off_z, index, pairs):
        out = struct.pack('<BfBBB', off_x, y, off_z, index, len(pairs)) + b''.join(bytes(p) for p in pairs)
        return out + (struct.pack('<4f', .6, 0, 0, .8) if oriented else b'')
    data += struct.pack('<H', 2) + instance(5, 8, 7, 0, []) + instance(199, 12, 0, name_index, [(reference_index, 9)])
    data += bytes([first_flag]) + (struct.pack('<2I', 0xff102030, 0xff405060) if first_flag == 1 else b'')
    return data + struct.pack('<H', 1) + instance(0, 10, 149, 1, []) + b'\x00'


class NameTableReader(unittest.TestCase):
    def test_placements(self):
        table = read_name_table(compressed(name_table()))
        self.assertEqual((table['names'], table['origin'], table['columns'], table['rows'], table['cell'],
                          table['height'], table['ids']),
                         (['plant_a', 'plant_b'], (100, -50), 2, 1, (200, 150), (10, 2), [77]))
        self.assertEqual([i['position'] for i in table['instances']], [(105, 8, -43), (299, 12, -50), (300, 10, 99)])
        self.assertEqual([i['name'] for i in table['instances']], [0, 1, 1])
        self.assertEqual([i['references'] for i in table['instances']], [[], [(0, 9)], []])
        self.assertTrue(all(i['orientation'] is None and i['colour'] is None for i in table['instances']))

    def test_variants(self):
        oriented = read_name_table(compressed(name_table(oriented=True)))
        self.assertEqual({tuple(round(x, 6) for x in i['orientation']) for i in oriented['instances']},
                         {(.6, 0, 0, .8)})
        coloured = read_name_table(compressed(name_table(first_flag=1, colours=2), 1))
        self.assertEqual([i['colour'] for i in coloured['instances']], [0xff102030, 0xff405060, None])

    def test_unsupported(self):
        with self.assertRaises(UnsupportedMesh):
            read_mesh(compressed(name_table()))
        for data in (name_table(), compressed(synthetic_mesh()), compressed(synthetic_mesh(leading_word=3)),
                     compressed(name_table(name_count=0)), compressed(name_table(name_count=300)),
                     compressed(name_table(name_count=3)), compressed(name_table(name=b'dir/plant')),
                     compressed(name_table(name=b'pl\x01nt')), compressed(name_table(first_flag=2))):
            with self.assertRaises(UnsupportedMesh):
                read_name_table(data)

    def test_truncation(self):
        for oriented in (False, True):
            payload = name_table(oriented, first_flag=1, colours=2)
            for length in range(len(payload)):
                with self.assertRaises(MalformedMesh):
                    read_name_table(compressed(payload[:length]))
        data = compressed(name_table())
        for length in range(6, len(data)):
            with self.assertRaises(MalformedMesh):
                read_name_table(data[:length])

    def test_bad_counts(self):
        for data in (compressed(name_table(instances=2)), compressed(name_table(instances=4)),
                     compressed(name_table(colours=2)), compressed(name_table(first_flag=1)),
                     compressed(name_table(name_index=2)), compressed(name_table(reference_index=1)),
                     compressed(name_table() + b'\x00'), compressed(name_table()) + b'\x00'):
            with self.assertRaises(MalformedMesh):
                read_name_table(data)

    def test_summary_comparison(self):
        mine = name_table_summary([read_name_table(compressed(name_table(first_flag=1, colours=2)))])
        self.assertEqual((mine['NameTableInstanceCount'], mine['NameTableReferenceCount'],
                          mine['NameTableColorCount'], mine['NameTableInstanceCounts']),
                         (3, 1, 2, {'plant_a': 1, 'plant_b': 2}))
        self.assertEqual((mine['NameTableMinPosition'], mine['NameTableMaxPosition']), ([105, 8, -50], [300, 12, 99]))
        audit = dict(mine, NameTableMaxPosition=[300.004, 12, 99])
        self.assertEqual(compare_name_tables(mine, audit), [])
        audit.update(NameTableColorCount=1, NameTableMinPosition=[105, 9, -50])
        self.assertEqual(compare_name_tables(mine, audit), ['NameTableColorCount', 'NameTableMinPosition'])


def described(groups):
    """The CLI's mesh-inspect JSON shape, from this reader's groups."""
    return [{'GroupId': g['group_id'], 'Layout': g['layout'], 'TextureName': g['texture'],
             'HasQuantizedPositions': g['quantized'], 'Indices': list(g['indices']),
             'Positions': [list(p) for p in g['positions']], 'Normals': [list(n) for n in g['normals']],
             'UVs': [list(uv) for uv in g['uvs']]} for g in groups]


class MeshReader(unittest.TestCase):
    def test_quantized_triangle(self):
        (group,) = read_mesh(synthetic_mesh())
        self.assertEqual(group['texture'], 'abc.tex')
        self.assertEqual(group['positions'], [(10.0, 0.0, -5.0), (11.0, 0.0, -5.0), (10.0, 1.0, -5.0)])
        self.assertEqual(group['normals'][0], (0.0, 0.0, 1.0))
        self.assertEqual(group['normals'][2], (-1.0, 0.0, 0.0))
        self.assertEqual(group['uvs'][2], (0.0, 2.5))
        self.assertEqual(group['indices'], [0, 1, 2])

    def test_layouts_select_fields(self):
        self.assertEqual(read_mesh(synthetic_mesh(layout=0))[0]['uvs'], [])
        self.assertEqual(read_mesh(synthetic_mesh(layout=33))[0]['normals'], [])
        self.assertFalse(read_mesh(synthetic_mesh(layout=17, mode=0))[0]['quantized'])
        self.assertEqual(len(read_mesh(synthetic_mesh(with_layer=True))[0]['positions']), 3)

    def test_every_truncation_is_malformed(self):
        data = synthetic_mesh(with_layer=True)
        for length in range(len(data)):
            with self.assertRaises(MalformedMesh):
                read_mesh(data[:length])

    def test_malformed_cases(self):
        for data in (synthetic_mesh(last_index=3), synthetic_mesh(with_layer=True, layer_record_index=3),
                     synthetic_mesh() + b'\x00'):
            with self.assertRaises(MalformedMesh):
                read_mesh(data)

    def test_unsupported_variants(self):
        for data in (synthetic_mesh(leading_word=5), synthetic_mesh(layout=65), synthetic_mesh(extra_flag=2),
                     synthetic_mesh(mode=2), synthetic_mesh(layout=5)):
            with self.assertRaises(UnsupportedMesh):
                read_mesh(data)

    def test_extended_variants(self):
        for data, count_offset, layout in (
                (raw_mesh(True), 64, 0xffffffff), (raw_mesh(False), 40, 0xffffffff),
                (terrain(), 42, 1), (compact_mesh(), 22, 1), (with_records(), -325, 1),
                (synthetic_mesh(extra_flag=1, with_layer=True), 26, 1),
                (synthetic_mesh(layout=5, zero_prefix=False), 41, 5),
                (synthetic_mesh(layout=64), 24, 64), (bump_mesh(), 32, 3)):
            with self.subTest(layout=layout, count_offset=count_offset):
                groups = read_mesh(data)
                self.assertEqual(groups[0]['layout'], layout)
                self.assertEqual(sorted(groups[0]['indices']), [0, 1, 2])
                self.assertEqual(len(groups[0]['positions']), 3)
                with self.assertRaises(MalformedMesh):
                    read_mesh(data[:-1])
                bad = bytearray(data)
                struct.pack_into('<I', bad, count_offset, 0)
                with self.assertRaises(MalformedMesh):
                    read_mesh(bad)

    def test_raw_and_bump_attributes(self):
        self.assertEqual(read_mesh(raw_mesh(False))[0]['uvs'], [])
        self.assertEqual(read_mesh(raw_mesh(True))[0]['uvs'][2], (0.25, 2))
        self.assertEqual(read_mesh(bump_mesh())[0]['normals'][0], (1, 0, 0))
        self.assertEqual(read_mesh(bump_mesh())[0]['positions'][2], (1.2, 2.2, 3.4))
        self.assertEqual(len(read_mesh(terrain())), 2)
        self.assertEqual(read_mesh(compact_mesh())[0]['group_id'], 2)
        self.assertEqual(read_mesh(synthetic_mesh(extra_flag=1, layout=0))[0]['uvs'], [])

    def test_trailer_references(self):
        bad = bytearray(with_records())
        struct.pack_into('<I', bad, len(bad) - 81, 2)
        with self.assertRaises(MalformedMesh):
            read_mesh(bad)

    def test_normal_sign_extension(self):
        self.assertEqual(decode_normal(0x200), (-512 / 511, 0.0, 0.0))
        self.assertEqual(decode_normal(0x1ff << 10), (0.0, 1.0, 0.0))


class Comparison(unittest.TestCase):
    def test_collision_comparison(self):
        _, leaves = read_mesh_with_collision(synthetic_level())
        faces = [dict(A=[-0.5, 0, z], B=[1, 0, z], C=[0, 1, z], Flag=flag)
                 for z, flag in enumerate((0, 255))]
        other = [dict(References=[[0, 0]], Center=[3, 2, -1], DataLength=1, ObjectIds=[47, 12], Triangles=faces)]
        self.assertEqual(compare_collision(leaves, other), [])
        faces[1]['Flag'] = 5
        self.assertTrue(compare_collision(leaves, other))
        faces[1]['Flag'] = 255
        faces[0]['A'][2] = 1
        self.assertTrue(compare_collision(leaves, other))
        self.assertTrue(compare_collision(leaves, []))

    def test_identical_and_float32_round_trip(self):
        groups = read_mesh(synthetic_mesh())
        other = described(groups)
        other[0]['UVs'][2] = [0.0, float('2.5')]
        self.assertEqual(compare(groups, other), ([], 0.0))

    def test_reports_each_kind_of_difference(self):
        groups = read_mesh(synthetic_mesh())
        other = described(groups)
        other[0]['Indices'][0] = 2
        other[0]['Positions'][1][0] += 0.01
        other[0]['UVs'][0][0] = 0.1
        problems, delta = compare(groups, other)
        self.assertEqual(len(problems), 3)
        self.assertAlmostEqual(delta, 0.01, places=6)

    def test_distant_quantized_position_rounding(self):
        groups = read_mesh(synthetic_mesh())
        groups[0]['origin'] = (40000.0, 0.0, -5.0)
        groups[0]['positions'] = [(40000.1, 0, -5), (40001, 0, -5), (40000, 1, -5)]
        other = described(groups)
        other[0]['Positions'][0][0] = 40000.1015625
        self.assertEqual(compare(groups, other), ([], 0.0))
        other[0]['Positions'][0][0] += 0.01
        self.assertTrue(compare(groups, other)[0])

    def test_nan_uvs_match(self):
        groups = read_mesh(synthetic_mesh())
        groups[0]['uvs'][0] = (math.nan, 0.0)
        other = described(groups)
        self.assertEqual(compare(groups, other)[0], [])


class Hypotheses(unittest.TestCase):
    def test_actor_fields(self):
        record = bytes(4) + struct.pack('<9f', *range(9)) + bytes([6]) + b'A.mesh'
        fields = actor_fields(record)
        self.assertEqual(fields['center'], (0.0, 1.0, 2.0))
        self.assertEqual(fields['third'], (6.0, 7.0, 8.0))
        self.assertEqual(fields['link'], 'a.mesh')
        self.assertIsNone(actor_fields(b'\x01' + record[1:]))
        self.assertIsNone(actor_fields(record[:-1]))

    def test_margins_and_winding(self):
        groups = read_mesh(synthetic_mesh())
        self.assertEqual(extent_margins(groups, (10.0, 0.0, -5.0)), [1.0, 1.0, 0.0])
        self.assertEqual(winding_agreement(groups), (1, 1))
        groups[0]['indices'] = [0, 2, 1]
        self.assertEqual(winding_agreement(groups), (1, 0))


if __name__ == '__main__':
    unittest.main()
