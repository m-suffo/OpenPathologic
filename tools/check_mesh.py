"""Independent second reader for static objects, levels and name tables (ENG-10/10c/10d, ENG-21,
ENG-22, ENG-24). Read-only.

Decodes the observed static subset from the bytes alone, compares named meshes with the
C# CLI's mesh-inspect output (name tables with its mesh-audit fields), and measures the layout
hypotheses over the whole archive.
It shares the layout hypothesis with the C# parser, so agreement checks the implementation,
not the format. Reports contain counts plus only the geometry names given as arguments and
the mesh names that name tables reference.
"""
import argparse
from collections import Counter
import json
import math
from pathlib import Path
import struct
import subprocess
import zlib

from archive_index import CLI, index, key

MAX_MESH_SIZE = 16 * 1024 * 1024
MAX_COMPRESSION_RATIO = 64
TRAILER_COUNT_OFFSET = 196
# Observed spread between an actor's +16 half extents and the decoded vertex extents.
MARGIN_RANGE = (0.095, 0.205)


class UnsupportedMesh(ValueError):
    """A variant outside the observed static subset."""


class MalformedMesh(ValueError):
    """Truncated or internally inconsistent data under the layout hypothesis."""


class _Cursor:
    def __init__(self, buf):
        self.buf = buf
        self.offset = 0

    def take(self, size):
        end = self.offset + size
        if size < 0 or end > len(self.buf):
            raise MalformedMesh('truncated')
        chunk = self.buf[self.offset:end]
        self.offset = end
        return chunk

    def unpack(self, fmt):
        return struct.unpack(fmt, self.take(struct.calcsize(fmt)))

    def byte(self):
        return self.take(1)[0]

    def word(self):
        return self.unpack('<I')[0]


def _require_below(values, limit, what):
    if values and max(values) >= limit:
        raise MalformedMesh(what + ' index out of range')


def decode_normal(packed):
    def component(bits):
        bits &= 0x3ff
        return (bits - 1024 if bits >= 512 else bits) / 511
    return component(packed), component(packed >> 10), component(packed >> 20)


def _texture(cur, extension=".tex"):
    raw = cur.take(cur.byte())
    if not raw or any(b < 0x20 or b > 0x7e for b in raw):
        raise MalformedMesh('texture name')
    texture = raw.decode('ascii')
    if not texture.lower().endswith(extension) or any(c in texture for c in '/\\:'):
        raise UnsupportedMesh('texture key')
    return texture


def _read_header(cur, *, compact=False):
    group_id, layout = cur.unpack('<2I')
    if layout not in ((0, 1, 17) if compact else (0, 1, 3, 5, 17, 33, 64)):
        raise UnsupportedMesh('group layout %d' % layout)
    extra = cur.byte() if layout in (0, 1, 17) else 0
    if extra and (extra != 1 or compact or layout == 17):
        raise UnsupportedMesh('extra per-vertex data')
    texture = None
    if layout == 0:
        cur.take(24)
    else:
        if layout == 5 and cur.buf[cur.offset:cur.offset + 1] == bytes(1):
            raise UnsupportedMesh('group layout 5 with zero prefix')
        texture = _texture(cur)
        if layout not in (17, 64):
            cur.take(1)
        if layout == 5:
            cur.take(16)
        elif layout == 3:
            _texture(cur, '.bump')
    vertex_count, triangle_count = cur.unpack('<2I')
    if not vertex_count or not triangle_count:
        raise MalformedMesh('empty group')
    if vertex_count > 65536:
        raise UnsupportedMesh('vertex count')
    cur.take(76)
    aux_count = 0
    blocks = 0 if compact or layout in (33, 64) else cur.word()
    for _ in range(blocks):
        cur.take(64)
        layers = cur.word()
        for _ in range(layers):
            cur.take(8)
            cur.take(cur.word())
            cur.take(cur.word())
            record_count, face_count = cur.unpack('<2I')
            if face_count > triangle_count:
                raise MalformedMesh('layer face count')
            if layout == 3:
                if blocks != 1 or layers != 1 or record_count != face_count * 3:
                    raise MalformedMesh('bump layer counts')
            else:
                corners = cur.unpack('<%dH' % (face_count * 3))
                _require_below(corners, record_count, 'layer record')
                _require_below(cur.unpack('<%dH' % face_count), triangle_count, 'layer triangle')
            cur.take(4)
            aux_count += record_count
    return {'group_id': group_id, 'layout': layout, 'texture': texture, 'vertex_count': vertex_count,
            'triangle_count': triangle_count, 'aux_count': aux_count, 'extra': extra}


def _read_geometry(cur, header, *, indexed=True):
    mode = cur.byte()
    if mode > 1:
        raise UnsupportedMesh('vertex mode %d' % mode)
    origin = cur.unpack('<3f') if mode else (0.0, 0.0, 0.0)
    layout = header['layout']
    if layout == 3:
        return _read_bump(cur, header, mode, origin)
    padding = '4x' if header.get('extra') else ''
    fmt = '<' + ('3h' if mode else '3f') + ('I' if layout != 33 else '') + ('2f' if layout != 0 else '')
    fmt += padding
    raw = cur.take(struct.calcsize(fmt) * header['vertex_count'])
    positions, normals, uvs = [], [], []
    for record in struct.iter_unpack(fmt, raw):
        if mode:
            positions.append(tuple(o + q / 10 for o, q in zip(origin, record[:3])))
        else:
            positions.append(record[:3])
        rest = record[3:]
        if layout != 33:
            normals.append(decode_normal(rest[0]))
            rest = rest[1:]
        if layout != 0:
            uvs.append(rest)
    if not all(math.isfinite(c) for p in positions + [origin] for c in p):
        raise MalformedMesh('non-finite position')
    indices = cur.unpack('<%dH' % (3 * header['triangle_count'])) if indexed else range(header['vertex_count'])
    _require_below(indices, header['vertex_count'], 'triangle')
    aux_fmt = '<H8x' + padding
    aux = cur.take(struct.calcsize(aux_fmt) * header['aux_count'])
    _require_below([v for (v,) in struct.iter_unpack(aux_fmt, aux)], header['vertex_count'], 'auxiliary vertex')
    return {'group_id': header['group_id'], 'layout': layout, 'texture': header['texture'],
            'quantized': bool(mode), 'origin': origin, 'positions': positions, 'normals': normals,
            'uvs': uvs, 'indices': list(indices)}


def _read_bump(cur, header, mode, origin):
    n, records = header['vertex_count'], header['aux_count']
    if not mode:
        raise UnsupportedMesh('float bump geometry')
    if n != 3 * header['triangle_count'] or not records or not all(map(math.isfinite, origin)):
        raise MalformedMesh('bump geometry')
    vertices = list(struct.iter_unpack('<3h2f32x', cur.take(46 * n)))
    positions = [tuple(o + q / 10 for o, q in zip(origin, row[:3])) for row in vertices]
    normals = [decode_normal(v) for v, in struct.iter_unpack('<I', cur.take(4 * n))]
    indices = list(cur.unpack('<%dH' % n))
    _require_below(indices, n, 'triangle')
    refs = [v for v, in struct.iter_unpack('<H48x', cur.take(50 * records))]
    _require_below(refs, n, 'auxiliary vertex')
    cur.take(records * 4)
    _require_below(cur.unpack('<%dH' % records), records, 'auxiliary record')
    return dict(group_id=header['group_id'], layout=3, texture=header['texture'], quantized=True,
                origin=origin, positions=positions, normals=normals, uvs=[v[3:] for v in vertices],
                indices=indices)


def _level_tree(cur, leaf_count):
    leaves = []
    slots = 1
    while slots:
        first = cur.offset == 4
        tag = cur.byte()
        if tag in (2, 3):
            x, y, z, distance = cur.unpack('<4f')
            if not abs(math.hypot(x, y, z) - 1) <= 0.001:
                if first:
                    raise UnsupportedMesh('non-level family')
                raise MalformedMesh('plane normal')
            if not math.isfinite(distance):
                raise MalformedMesh('plane distance')
            slots += tag - 2
        elif tag == 0 and not first:
            slots -= 1
            if cur.word() != len(leaves) or len(leaves) >= leaf_count:
                raise MalformedMesh('leaf ordinal')
            references = list(struct.iter_unpack('<II', cur.take(8 * cur.word())))
            center = cur.unpack('<3f')
            if not all(map(math.isfinite, center)):
                raise MalformedMesh('leaf center')
            blob = cur.take(cur.word())
            ids = [i for i, in struct.iter_unpack('<I', cur.take(4 * cur.word()))]
            count = cur.word()
            faces = struct.iter_unpack('<9f', cur.take(36 * count))
            flags = cur.take(count)
            triangles = []
            for xyz, flag in zip(faces, flags):
                if not all(map(math.isfinite, xyz)):
                    raise MalformedMesh('leaf position')
                triangles.append((xyz[:3], xyz[3:6], xyz[6:], flag))
            leaves.append(dict(references=references, center=center, blob=blob,
                               object_ids=ids, triangles=triangles))
        else:
            raise UnsupportedMesh('non-level family' if first else 'plane tag')
    if len(leaves) != leaf_count:
        raise MalformedMesh('leaf count')
    return leaves


def _level_layers(cur, count):
    layers = []
    for _ in range(cur.word()):
        cur.take(8)
        cur.take(cur.word())
        cur.take(cur.word())
        faces = cur.word()
        corners = [i for i, in struct.iter_unpack('<H16x', cur.take(54 * faces))]
        _require_below(corners, 3 * count, 'layer vertex')
        layers.append(corners)
        cur.take(4)
    if layers:
        for i, (layer, face) in enumerate(struct.iter_unpack('<II', cur.take(8 * count))):
            if layer == face == 0xffffffff:
                continue
            if layer >= len(layers) or face >= len(layers[layer]) // 3:
                raise MalformedMesh('layer map')
            if layers[layer][3 * face:3 * face + 3] != [3 * i, 3 * i + 1, 3 * i + 2]:
                raise MalformedMesh('layer vertex order')


def _read_level(cur, leaf_count):
    leaves = _level_tree(cur, leaf_count)
    block_count = cur.word()
    cur.take(4 * block_count)
    groups = []
    for group in range(cur.word()):
        first_count, layout = cur.unpack('<II')
        if layout not in (1, 33):
            raise UnsupportedMesh('level layout')
        texture = _texture(cur)
        count = cur.word()
        if not 0 < first_count <= count:
            raise MalformedMesh('level counts')
        if 3 * count > 65536:
            raise UnsupportedMesh('vertex count')
        header = dict(group_id=group, layout=layout, texture=texture, vertex_count=3 * count,
                      triangle_count=count, aux_count=0)
        groups.append(_read_geometry(cur, header, indexed=False))
        if layout == 1:
            for _ in range(block_count):
                _level_layers(cur, count)
    for leaf in leaves:
        for group, face in leaf['references']:
            if group >= len(groups) or 3 * face >= len(groups[group]['positions']):
                raise MalformedMesh('leaf reference')
    if cur.offset != len(cur.buf):
        raise MalformedMesh('bytes after level')
    return groups, leaves


def read_mesh(buf):
    return read_mesh_with_collision(buf)[0]


def _read_groups(cur, count, *, compact=False):
    if not count:
        raise MalformedMesh('no groups')
    if count > 256:
        raise UnsupportedMesh('group count')
    headers = [_read_header(cur, compact=compact) for _ in range(count)]
    return [_read_geometry(cur, h) for h in headers]


def _trailer(cur):
    cur.take(TRAILER_COUNT_OFFSET)
    for _ in range(cur.word()):
        points = cur.word()
        cur.take(12 * points)
        planes = cur.word()
        cur.take(16 * planes)
        for a, b, p, q in struct.iter_unpack('<4I', cur.take(16 * cur.word())):
            _require_below((a, b), points, 'trailer point')
            _require_below((p, q), planes, 'trailer plane')
        cur.take(76)
    cur.take(1)


def _raw_group(cur, count, textured):
    fmt = '<5f' if textured else '<3f'
    raw = cur.take(count * struct.calcsize(fmt))
    if count > 65536:
        raise UnsupportedMesh('vertex count')
    rows = list(struct.iter_unpack(fmt, raw))
    positions = [row[:3] for row in rows]
    if not all(math.isfinite(x) for p in positions for x in p):
        raise MalformedMesh('position')
    if not textured and len({p[1] for p in positions}) != 1:
        raise UnsupportedMesh('non-horizontal array')
    faces = cur.word()
    if not faces:
        raise MalformedMesh('no faces')
    indices = list(cur.unpack('<%dH' % (3 * faces)))
    _require_below(indices, count, 'triangle')
    texture = _texture(cur) if textured else None
    cur.take(36 if textured else 61)
    return dict(group_id=0, layout=0xffffffff, texture=texture, quantized=False, origin=(0, 0, 0),
                positions=positions, normals=[], uvs=[row[3:] for row in rows] if textured else [],
                indices=indices)


def _has_raw_texture(buf, count):
    if buf[-40:-36] == b'.tex':
        return True
    offset = 4 + 20 * count
    if offset + 4 > len(buf):
        return False
    key = offset + 4 + struct.unpack_from('<I', buf, offset)[0] * 6
    return (key < len(buf) and key + buf[key] < len(buf)
            and buf[key + 1:key + 1 + buf[key]].endswith(b'.tex'))


def _is_zlib_header(buf):
    return len(buf) >= 6 and buf[4] == 0x78 and not buf[5] & 0x20 and (0x7800 | buf[5]) % 31 == 0


def _inflate(buf, size, nested):
    """A u32 stream length, then one zlib stream; zlib itself finds the stream end."""
    if nested:
        raise UnsupportedMesh('nested compression')
    if size < 8 or 4 + size > len(buf):
        raise MalformedMesh('compressed length')
    limit = min(MAX_MESH_SIZE, size * MAX_COMPRESSION_RATIO)
    inflater = zlib.decompressobj()
    try:
        inflated = inflater.decompress(buf[4:4 + size], limit + 1)
    except zlib.error as error:
        raise MalformedMesh('compressed stream') from error
    if len(inflated) > limit:
        raise UnsupportedMesh('compressed size')
    if not inflater.eof or inflater.unused_data:
        raise MalformedMesh('compressed stream length')
    return inflated


def _read_compressed(buf, size, nested):
    inflated = _inflate(buf, size, nested)
    try:
        result = read_mesh_with_collision(inflated, nested=True)
    except UnsupportedMesh as error:
        raise UnsupportedMesh('compressed ' + str(error)) from error
    except MalformedMesh as error:
        raise MalformedMesh('compressed ' + str(error)) from error
    if 4 + size != len(buf):
        raise MalformedMesh('bytes after compressed stream')
    return result


def read_mesh_with_collision(buf, nested=False):
    """Return render groups and plane-tree leaves in file order."""
    if len(buf) > MAX_MESH_SIZE:
        raise UnsupportedMesh('size')
    cur = _Cursor(buf)
    n = cur.word()
    if not n:
        groups = _read_groups(cur, cur.word())
        _trailer(cur)
    elif (len(buf) >= 17 and buf[4] in (2, 3)
          and abs(math.hypot(*struct.unpack_from('<3f', buf, 5)) - 1) <= 0.001):
        return _read_level(cur, n)
    elif _has_raw_texture(buf, n):
        groups = [_raw_group(cur, n, True)]
    elif 3 <= n <= 65536 and len(buf) >= 68 + 12 * n and buf[8:12] == buf[20:24] == buf[32:36]:
        groups = [_raw_group(cur, n, False)]
    elif (len(buf) >= 14 and n in (1, 2, 4) and struct.unpack_from('<I', buf, 4)[0] <= 2
          and not buf[12] and ((n == 4 and buf[8:12] == bytes(4))
                                or (buf[8:12] == struct.pack('<I', 1) and buf[13]))):
        groups = _read_groups(cur, n, compact=True)
        cur.take(60)
    elif (len(buf) >= 34 and 0 < struct.unpack_from('<I', buf, 20)[0] <= 256
          and buf[28:33] == struct.pack('<IB', 1, 0) and buf[33]
          and all(v > 0 for v in struct.unpack_from('<2f', buf, 12))):
        groups = []
        for _ in range(n):
            cur.take(16)
            groups.extend(_read_groups(cur, cur.word()))
            if len(groups) > 256:
                raise UnsupportedMesh('terrain group count')
    elif _is_zlib_header(buf):
        return _read_compressed(buf, n, nested)
    else:
        return _read_level(cur, n)
    if cur.offset != len(buf):
        raise MalformedMesh('bytes after trailer')
    return groups, []


def read_name_table(buf):
    """A compressed name table (ENG-24): names, a grid header, then per cell a u16 instance count,
    the instances, a flag byte and, when the flag is 1, one u32 colour per instance."""
    if len(buf) > MAX_MESH_SIZE:
        raise UnsupportedMesh('size')
    size = _Cursor(buf).word()
    if not size or not _is_zlib_header(buf):
        raise UnsupportedMesh('not compressed')
    cur = _Cursor(_inflate(buf, size, False))
    count = cur.word()
    if not 1 <= count <= 256:
        raise UnsupportedMesh('not a name table')
    names = []
    for _ in range(count):
        raw = cur.take(cur.byte())
        if not raw or any(b < 0x20 or b > 0x7e for b in raw) or any(c in raw for c in b'/\\:'):
            raise UnsupportedMesh('not a name table')
        names.append(raw.decode('ascii'))
    x0, z0, columns, rows, cell_x, cell_z, height_center, height_half = cur.unpack('<2f2I4f')
    if not all(math.isfinite(v) for v in (x0, z0, cell_x, cell_z)) or cell_x <= 0 or cell_z <= 0:
        raise MalformedMesh('grid')
    if not columns or not rows:
        raise UnsupportedMesh('empty grid')
    ids = list(cur.unpack('<%dI' % cur.byte()))
    pair_total, instance_total, colour_total, _ = cur.unpack('<4I')
    variable = len(cur.buf) - cur.offset - 3 * columns * rows - 2 * pair_total - 4 * colour_total
    if variable not in (8 * instance_total, 24 * instance_total):
        raise MalformedMesh('table size')
    oriented = variable != 8 * instance_total
    instances = []
    for cell in range(columns * rows):
        row, column = divmod(cell, columns)
        first = len(instances)
        for _ in range(cur.unpack('<H')[0]):
            off_x, y, off_z, name, pair_count = cur.unpack('<BfBBB')
            if name >= len(names) or not math.isfinite(y):
                raise MalformedMesh('instance')
            pairs = [tuple(cur.take(2)) for _ in range(pair_count)]
            _require_below([p[0] for p in pairs], len(ids), 'reference')
            orientation = cur.unpack('<4f') if oriented else None
            if orientation and not all(map(math.isfinite, orientation)):
                raise MalformedMesh('orientation')
            instances.append({'name': name, 'position': (x0 + column * cell_x + off_x, y, z0 + row * cell_z + off_z),
                              'references': pairs, 'orientation': orientation, 'colour': None})
        flag = cur.byte()
        if flag > 1:
            raise UnsupportedMesh('cell flag')
        for instance in instances[first:] if flag else ():
            instance['colour'] = cur.word()
    if (len(instances) != instance_total or sum(len(i['references']) for i in instances) != pair_total
            or sum(i['colour'] is not None for i in instances) != colour_total or cur.offset != len(cur.buf)):
        raise MalformedMesh('table totals')
    if 4 + size != len(buf):
        raise MalformedMesh('bytes after compressed stream')
    return {'names': names, 'origin': (x0, z0), 'columns': columns, 'rows': rows, 'cell': (cell_x, cell_z),
            'height': (height_center, height_half), 'ids': ids, 'instances': instances}


def name_table_summary(tables):
    """The CLI mesh-audit name-table fields, from this reader's tables."""
    positions = [i['position'] for t in tables for i in t['instances']]
    counts = Counter(t['names'][i['name']] for t in tables for i in t['instances'])
    return {'NameTableCount': len(tables), 'NameTableInstanceCount': len(positions),
            'NameTableReferenceCount': sum(len(i['references']) for t in tables for i in t['instances']),
            'NameTableOrientationCount': sum(i['orientation'] is not None for t in tables for i in t['instances']),
            'NameTableColorCount': sum(i['colour'] is not None for t in tables for i in t['instances']),
            'NameTableInstanceCounts': dict(counts),
            'NameTableMinPosition': [min(p[k] for p in positions) for k in range(3)] if positions else None,
            'NameTableMaxPosition': [max(p[k] for p in positions) for k in range(3)] if positions else None}


def compare_name_tables(mine, audit, tolerance=0.01):
    """Compare a name_table_summary with mesh-audit JSON. Positions are float32 in the CLI."""
    problems = [key for key, value in mine.items() if not key.endswith('Position') and audit.get(key) != value]
    for key in ('NameTableMinPosition', 'NameTableMaxPosition'):
        if (mine[key] is None) != (audit.get(key) is None) or (
                mine[key] and any(abs(a - b) > tolerance for a, b in zip(mine[key], audit[key]))):
            problems.append(key)
    return problems


def _f32(value):
    return struct.unpack('<f', struct.pack('<f', value))[0]


def _same_float(a, b):
    return (math.isnan(a) and math.isnan(b)) or a == b


def compare(groups, described, position_tolerance=1e-3, normal_tolerance=1e-6):
    """Compare this reader's groups with mesh-inspect JSON. Returns (problems, max position delta)."""
    problems, max_delta = [], 0.0
    if len(groups) != len(described):
        return ['group count %d != %d' % (len(groups), len(described))], max_delta
    for i, (mine, theirs) in enumerate(zip(groups, described)):
        for field, other in (('group_id', 'GroupId'), ('layout', 'Layout'), ('texture', 'TextureName'),
                             ('quantized', 'HasQuantizedPositions'), ('indices', 'Indices')):
            if mine[field] != theirs[other]:
                problems.append('group %d %s differs' % (i, field))
        for field, other in (('positions', 'Positions'), ('normals', 'Normals'), ('uvs', 'UVs')):
            if len(mine[field]) != len(theirs[other]):
                problems.append('group %d %s count differs' % (i, field))
        group_delta = 0.0
        for a, b in zip(mine['positions'], theirs['Positions']):
            for x, y, origin in zip(a, b, mine['origin']):
                # Keep the double-precision survey. For comparison only, reproduce
                # binary32 division and addition, then round-trip the JSON number.
                expected = x
                if mine['quantized']:
                    expected = _f32(origin + _f32(x - origin))
                group_delta = max(group_delta, abs(expected - _f32(y)))
        max_delta = max(max_delta, group_delta)
        if group_delta > position_tolerance:
            problems.append('group %d positions differ by %g' % (i, group_delta))
        if any(abs(x - y) > normal_tolerance for a, b in zip(mine['normals'], theirs['Normals']) for x, y in zip(a, b)):
            problems.append('group %d normals differ' % i)
        # The CLI writes float32 values with round-trip precision; compare them as float32.
        if not all(_same_float(x, _f32(y)) for a, b in zip(mine['uvs'], theirs['UVs']) for x, y in zip(a, b)):
            problems.append('group %d UVs differ' % i)
    return problems, max_delta


def compare_collision(leaves, described):
    """Compare every leaf in order, rounding JSON coordinates back to binary32."""
    if len(leaves) != len(described):
        return ['leaf count differs']
    problems = []
    for i, (mine, theirs) in enumerate(zip(leaves, described)):
        if mine['references'] != list(map(tuple, theirs['References'])):
            problems.append('leaf %d references differ' % i)
        if mine['center'] != tuple(map(_f32, theirs['Center'])):
            problems.append('leaf %d center differs' % i)
        if len(mine['blob']) != theirs['DataLength'] or mine['object_ids'] != theirs['ObjectIds']:
            problems.append('leaf %d data length or object ids differ' % i)
        if len(mine['triangles']) != len(theirs['Triangles']):
            problems.append('leaf %d triangle count differs' % i)
        for j, (face, other) in enumerate(zip(mine['triangles'], theirs['Triangles'])):
            points = tuple(tuple(map(_f32, other[k])) for k in ('A', 'B', 'C'))
            if face != (*points, other['Flag']):
                problems.append('leaf %d triangle %d or flag differs' % (i, j))
                break
    return problems


def actor_fields(record):
    """Float triples at +4, +16 and +28 and the geometry key at +40 of a type-zero actor record."""
    if len(record) < 41 or record[:4] != bytes(4):
        return None
    link = record[41:41 + record[40]]
    if len(link) != record[40]:
        return None
    return {'center': struct.unpack_from('<3f', record, 4), 'extent': struct.unpack_from('<3f', record, 16),
            'third': struct.unpack_from('<3f', record, 28), 'link': key(link.decode('latin-1'))}


def extent_margins(groups, center):
    """Per axis: largest distance of a vertex from center."""
    return [max(abs(p[axis] - center[axis]) for g in groups for p in g['positions']) for axis in range(3)]


def winding_agreement(groups, order=(0, 1, 2)):
    """(testable, aligned) triangles: (b-a)x(c-a) against the sum of normals, components in order."""
    testable = aligned = 0
    for g in groups:
        if not g['normals']:
            continue
        pos, nrm = g['positions'], g['normals']
        for t in range(0, len(g['indices']), 3):
            a, b, c = g['indices'][t:t + 3]
            u = [pos[b][k] - pos[a][k] for k in range(3)]
            v = [pos[c][k] - pos[a][k] for k in range(3)]
            cross = (u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0])
            total = [nrm[a][order[k]] + nrm[b][order[k]] + nrm[c][order[k]] for k in range(3)]
            dot = sum(x * y for x, y in zip(cross, total))
            if any(cross) and any(total):
                testable += 1
                aligned += dot > 0
    return testable, aligned


class _Archive:
    def __init__(self, path, cp1251):
        self.entries = index(path, cp1251=cp1251)
        self.stream = path.open('rb')

    def read(self, name):
        entry = self.entries[key(name)]
        self.stream.seek(entry['Offset'])
        data = self.stream.read(entry['Size'])
        if len(data) != entry['Size']:
            raise ValueError('truncated entry')
        return data


def _actor_for(actors, name):
    actor = key(name)[:-5] if key(name).endswith('.mesh') else None
    if actor not in actors.entries:
        return None
    fields = actor_fields(actors.read(actor)[:296])
    return fields if fields and fields['link'] == key(name) else None


def check_named(data, names):
    geometries, actors = _Archive(data / 'Geometries.vfs', True), _Archive(data / 'Actors.vfs', False)
    report = {}
    for name in names:
        groups, leaves = read_mesh_with_collision(geometries.read(name))
        out = subprocess.run(['dotnet', CLI, '--cp1251', 'mesh-inspect', data / 'Geometries.vfs', name, '--collision'],
                             check=True, stdout=subprocess.PIPE, text=True, encoding='utf-8', timeout=120).stdout
        described = json.loads(out)
        problems, delta = compare(groups, described['Groups'])
        problems.extend(compare_collision(leaves, described['Collision']))
        result = {'groups': len(groups), 'vertices': sum(len(g['positions']) for g in groups),
                  'leaves': len(leaves), 'leaf_triangles': sum(len(leaf['triangles']) for leaf in leaves),
                  'triangles': sum(len(g['indices']) // 3 for g in groups),
                  'textures': sorted({g['texture'] for g in groups if g['texture']}),
                  'max_position_delta': delta, 'discrepancies': problems}
        fields = _actor_for(actors, name)
        if fields:
            result['actor_margins'] = [e - m for e, m in zip(fields['extent'], extent_margins(groups, fields['center']))]
            result['origin_equals_actor_center'] = all(
                g['origin'] == fields['center'] for g in groups if g['quantized'])
        report[name] = result
    return report


def survey(data):
    """Whole-archive counts for the hypotheses; names are not reported."""
    geometries, actors = _Archive(data / 'Geometries.vfs', True), _Archive(data / 'Actors.vfs', False)
    totals, outcomes = Counter(), Counter()
    tables = []
    for name in sorted(n for n in geometries.entries if n.endswith('.mesh')):
        buf = geometries.read(name)
        try:
            groups = read_mesh(buf)
        except (UnsupportedMesh, MalformedMesh) as error:
            try:
                if isinstance(error, UnsupportedMesh):
                    tables.append(read_name_table(buf))
                    outcomes['name table'] += 1
                    continue
            except UnsupportedMesh:
                pass
            except MalformedMesh as table_error:
                error = table_error
            outcomes['%s: %s' % (type(error).__name__, error)] += 1
            continue
        outcomes['accepted'] += 1
        for g in groups:
            totals['groups'] += 1
            totals['vertices'] += len(g['positions'])
            totals['triangles'] += len(g['indices']) // 3
            totals['groups_with_unreferenced_vertices'] += len(set(g['indices'])) != len(g['positions'])
            totals['normals'] += len(g['normals'])
            totals['near_unit_normals'] += sum(abs(math.hypot(*n) - 1) <= 0.005 for n in g['normals'])
        for label, order in (('', (0, 1, 2)), ('_swapped_xz', (2, 1, 0))):
            testable, aligned = winding_agreement(groups, order)
            totals['testable_triangles' + label] += testable
            totals['aligned_triangles' + label] += aligned
        fields = _actor_for(actors, name)
        if not fields:
            continue
        totals['same_name_actor_links'] += 1
        margins = [e - m for e, m in zip(fields['extent'], extent_margins(groups, fields['center']))]
        totals['margins_in_range'] += all(MARGIN_RANGE[0] <= m <= MARGIN_RANGE[1] for m in margins)
        totals['margins_nonnegative'] += all(m >= 0 for m in margins)
        quantized = [g for g in groups if g['quantized']]
        totals['actors_with_quantized_groups'] += bool(quantized)
        totals['origin_equals_actor_center'] += bool(quantized) and all(g['origin'] == fields['center'] for g in quantized)
        low = [min(p[k] for g in groups for p in g['positions']) for k in range(3)]
        high = [max(p[k] for g in groups for p in g['positions']) for k in range(3)]
        totals['third_inside_vertex_box'] += all(low[k] <= fields['third'][k] <= high[k] for k in range(3))
        totals['third_equals_center'] += fields['third'] == fields['center']
    table_mesh_names = {n for t in tables for n in t['names']}
    totals['name_table_missing_meshes'] = sum(key(n + '.mesh') not in geometries.entries for n in table_mesh_names)
    return {'outcomes': dict(outcomes), 'totals': dict(totals), 'name_tables': name_table_summary(tables)}


def check_name_tables(data, names):
    """Per named table: this reader's summary against mesh-audit --stdin on that table alone."""
    geometries = _Archive(data / 'Geometries.vfs', True)
    report = {}
    for name in names:
        mine = name_table_summary([read_name_table(geometries.read(name))])
        out = subprocess.run(['dotnet', CLI, '--cp1251', 'mesh-audit', data, '--stdin'], input=name + '\n',
                             stdout=subprocess.PIPE, text=True, encoding='utf-8', timeout=120).stdout
        mine['discrepancies'] = compare_name_tables(mine, json.loads(out))
        report[name] = mine
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    parser.add_argument('names', nargs='*', help='geometry keys to compare with the C# CLI')
    parser.add_argument('--survey', action='store_true', help='measure the hypotheses over all .mesh entries')
    parser.add_argument('--name-tables', action='store_true', help='the names are compressed name tables')
    args = parser.parse_args()
    if bool(args.names) == args.survey:
        parser.error('give geometry names or --survey')
    if args.survey:
        report = survey(args.data)
    else:
        report = (check_name_tables if args.name_tables else check_named)(args.data, args.names)
    print(json.dumps(report, indent=2, sort_keys=True))
    if not args.survey and any(r['discrepancies'] for r in report.values()):
        return 1
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
