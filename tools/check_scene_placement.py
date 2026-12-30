"""Read-only ISC placement audit. JSON includes local names and coordinates. Keep it in output/."""
import argparse
from collections import Counter, deque
from contextlib import ExitStack
import json
import math
from pathlib import Path
import struct
import zlib

from archive_index import index, key
from check_mesh import MARGIN_RANGE, MAX_MESH_SIZE, UnsupportedMesh, actor_fields, read_mesh
from check_scene_links import MAX_XML, actor_link, parse_xml, payload, read_name, vector3

MAX_ACTOR_SIZE = 16 * 1024 * 1024
MAX_INFLATED_SIZE = 16 * 1024 * 1024


def word(data, offset=0):
    if offset + 4 > len(data):
        raise ValueError('truncated word')
    return struct.unpack_from('<I', data, offset)[0]


def floats(data, offset, count):
    if offset + 4 * count > len(data):
        raise ValueError('truncated floats')
    values = struct.unpack_from(f'<{count}f', data, offset)
    if not all(map(math.isfinite, values)):
        raise ValueError('non-finite actor field')
    return values


def compressed_block(data, offset):
    size = word(data, offset)
    end = offset + 4 + size
    if end > len(data):
        raise ValueError('truncated compressed block')
    decoder = zlib.decompressobj()
    try:
        raw = decoder.decompress(data[offset + 4:end], MAX_INFLATED_SIZE + 1)
    except zlib.error as error:
        raise ValueError('bad compressed block') from error
    if not decoder.eof or decoder.unused_data or len(raw) > MAX_INFLATED_SIZE:
        raise ValueError('invalid or oversized compressed block')
    return raw, end


def bounds(points):
    low = [math.inf] * 3
    high = [-math.inf] * 3
    for point in points:
        for i, value in enumerate(point):
            if not math.isfinite(value):
                raise ValueError('non-finite vertex')
            low[i] = min(low[i], value)
            high[i] = max(high[i], value)
    if not math.isfinite(low[0]):
        raise ValueError('no vertices')
    return low, high


def surface_pair(data, offset):
    # Only the first block is interpreted. The second has a separate internal structure.
    surface, offset = compressed_block(data, offset)
    _, offset = compressed_block(data, offset)
    vertex_count = word(surface)
    end = 4 + 12 * vertex_count
    triangle_count = word(surface, end)
    if end + 4 + 7 * triangle_count != len(surface):
        raise ValueError('invalid surface length')
    for triangle in struct.iter_unpack('<3Hx', surface[end + 4:]):
        if max(triangle) >= vertex_count:
            raise ValueError('surface index out of range')
    low, high = bounds(struct.iter_unpack('<3f', surface[4:end]))
    return {'vertex_count': vertex_count, 'triangle_count': triangle_count,
            'low': low, 'high': high}, offset


def static_fields(record):
    fields = actor_fields(record)
    if not fields or not actor_link(record):
        raise ValueError('invalid static actor key')
    floats(record, 4, 9)
    if min(fields['extent']) <= 0:
        raise ValueError('invalid half extents')
    offset = 41 + record[40]
    if offset + 2 > len(record) or max(record[offset:offset + 2]) > 1:
        raise ValueError('invalid static actor flags')
    fields['flags'] = list(record[offset:offset + 2])
    offset += 2
    if not fields['flags'][1]:
        fields['surface'], offset = surface_pair(record, offset)
        tag = word(record, offset)
        fields['surface_tag'] = tag
        offset += 4
        if tag == 0:
            if offset >= len(record) or record[offset] > 1:
                raise ValueError('invalid second surface flag')
            offset += 1
            if not record[offset - 1]:
                fields['second_surface'], offset = surface_pair(record, offset)
        elif tag != 5:
            raise ValueError('unsupported surface tag')
    if offset != len(record):
        raise ValueError('unexpected static actor trailer')
    return fields


def placement(fields, groups):
    center = fields['center']
    low, high = bounds(p for group in groups for p in group['positions'])

    def margins(translation):
        return [e - max(c - a - t, b + t - c)
                for a, b, c, e, t in zip(low, high, center, fields['extent'], translation)]

    def fits(values):
        return all(MARGIN_RANGE[0] <= m <= MARGIN_RANGE[1] for m in values)

    stored = margins((0, 0, 0))
    origins = [group['origin'] for group in groups if group['quantized']]
    # Compare the stored bits, including the sign of zero.
    matches = all(struct.pack('<3f', *o) == struct.pack('<3f', *center) for o in origins)
    return {'low': low, 'high': high, 'margins': stored, 'fits': fits(stored),
            'fits_after_adding_center': fits(margins(center)),
            'fits_after_adding_third': fits(margins(fields['third'])),
            'origin_matches': matches if origins else None,
            'origins': sorted(set(origins)),
            'third_inside': all(a <= x <= b for a, b, x in zip(low, high, fields['third'])),
            'third_equals_center': fields['third'] == center}


def light_fields(record):
    kind = word(record)
    position = floats(record, 8, 3)
    result = {'packed_color': word(record, 4), 'position': position,
              'parameters': floats(record, 20, 3), 'block_id': word(record, 32)}
    extras = word(record, 36)
    end = 40 + 31 * extras
    if extras > 4096 or end > len(record):
        return {**result, 'unsupported': 'invalid light extras'}
    for tag, length, name, size, *point in struct.iter_unpack('<IB10s4f', record[40:end]):
        if (tag, length, name) != (0, 10, b'corona.tex') or not all(map(math.isfinite, [size, *point])) or size <= 0:
            raise ValueError('unexpected corona record')
    if kind == 1:
        if len(record) != end:
            raise ValueError('unexpected light trailer')
        return result
    count = word(record, end)
    if not count or count > 4096 or extras not in (0, count) or len(record) != end + 4 + 24 * count:
        raise ValueError('invalid light group size')
    result['members'] = [floats(record, end + 4 + 24 * i, 6) for i in range(count)]
    mean = [sum(row[i] for row in result['members']) / count for i in range(3)]
    result['mean_error'] = max(abs(a - b) for a, b in zip(mean, position))
    return result


def door_fields(record, mesh):
    name = read_name(record, 172)
    if not name or len(record) != 173 + record[172] or len(mesh) < 60:
        raise ValueError('invalid door link or mesh')
    center = floats(record, 4, 3)
    matrix = floats(record, 64, 16)
    local = floats(mesh, len(mesh) - 60, 3)
    mapped = [matrix[12 + j] + sum(local[i] * matrix[4 * i + j] for i in range(3))
              for j in range(3)]
    return {'link': name, 'center': center, 'matrix': matrix, 'local_center': local,
            'center_error': max(abs(a - b) for a, b in zip(center, mapped)),
            'candidate_hinge': floats(record, 128, 3), 'angle_candidates': floats(record, 164, 2)}


def other_fields(record, meshes):
    kind = word(record)
    if kind == 20:
        surface, end = surface_pair(record, 28)
        if end != len(record) or min(floats(record, 16, 3)) <= 0:
            raise ValueError('invalid surface actor')
        return {'center': floats(record, 4, 3), 'extent': floats(record, 16, 3), 'surface': surface}
    if kind == 11:
        count = word(record, 20)
        if not 0 < count <= 256 or len(record) != 24 + 16 * count or floats(record, 16, 1)[0] <= 0:
            raise ValueError('invalid plane volume')
        for i in range(count):
            normal = floats(record, 24 + 16 * i, 4)[:3]
            if abs(sum(x * x for x in normal) - 1) > 0.001:
                raise ValueError('invalid plane normal')
        return {'center': floats(record, 4, 3), 'plane_count': count}

    offset = {4: 13, 5: 13, 7: 4, 8: 64, 15: 5, 16: 4, 17: 4}.get(kind)
    if offset is None:
        return {'unsupported': 'other actor type'}
    link = read_name(record, offset)
    if not link or link not in meshes:
        raise ValueError('missing actor mesh')
    result = {'link': link}
    offset += 1 + record[offset]
    if kind in (4, 5):
        count = word(record, offset)
        if min(floats(record, 4, 2)) <= 0 or record[12] > 1 or count > 2:
            raise ValueError('invalid character header')
        offset += 4
        if kind == 4:
            for label in ('walk', 'run')[:count]:
                if read_name(record, offset) != label or floats(record, offset + len(label) + 1, 1)[0] <= 0:
                    raise ValueError('invalid movement')
                offset += len(label) + 5
        elif record[12] or count:
            raise ValueError('unexpected type-5 header')
    if kind in (7, 15):
        x, y, a, b, c, d, u, v = floats(record, offset, 8)
        if ((kind == 15 and record[4] > 1) or (c, d) != (-b, a)
                or abs(a * a + b * b - 1) > 0.001 or min(u, v) <= 0):
            raise ValueError('invalid planar bounds')
        result.update(planar_center=(x, y), axes=((a, b), (c, d)), extent=(u, v))
        offset += 32
    if kind == 8:
        axes = [floats(record, i, 3) for i in (16, 28, 40)]
        for i, axis in enumerate(axes):
            for j, other in enumerate(axes):
                if abs(sum(x * y for x, y in zip(axis, other)) - int(i == j)) > 0.001:
                    raise ValueError('invalid box axes')
        result.update(center=floats(record, 4, 3), axes=axes, extent=floats(record, 52, 3))
        if min(result['extent']) <= 0:
            raise ValueError('invalid box')
    if kind in (16, 17):
        tracks = word(record, offset)
        offset += 4
    if kind in (5, 17):
        header = floats(record, offset, 17)
        if header[3::4] != (0, 0, 0, 1) or header[-1] <= 0:
            raise ValueError('invalid actor matrix')
        offset += 68
    if kind in (16, 17):
        if not 0 < tracks <= 256:
            raise ValueError('invalid track count')
        if kind == 17:
            offset += 4
        for i in range(tracks + 1):
            count = word(record, offset)
            if not 0 < count <= 65536:
                raise ValueError('invalid track size')
            if i == 0:
                result['first_sample_position'] = floats(record, offset + 24, 3)
            offset += 4 + 32 * count
            if i == 0:
                floats(record, offset, 3)
                offset += 12
    if offset != len(record):
        raise ValueError('unexpected actor size')
    return result


def scene_chain(scenes, read, target):
    if target and not key(target).endswith('.isc'):
        raise ValueError('expected an ISC root')
    pending = deque([key(target)] if target else sorted(n for n in scenes if n.endswith('.isc')))
    visited = set()
    while pending:
        name = pending.popleft()
        if name in visited:
            continue
        if name not in scenes or (target and len(visited) >= 128):
            raise ValueError('missing scene or excessive references')
        visited.add(name)
        root = parse_xml(read(name))
        if root.tag != 'Scene':
            raise ValueError('expected Scene')
        bases = []
        for ref in root.findall('reference'):
            link = key(ref.attrib['filename'])
            if link not in scenes:
                raise ValueError('missing scene reference')
            plain_xml = (link.endswith('.xml') and '/' not in link and len(ref.attrib) == 2
                         and not len(ref) and not (ref.text or '').strip())
            if (link.endswith('.isc') or plain_xml) and ref.get('node') == 'Scene':
                bases.append(link)
            elif ref.get('node') != 'Music' or not link.endswith('.xml') or parse_xml(read(link)).tag != 'Music':
                raise ValueError('unexpected scene reference')
        pending.extend(bases)
        yield name, root, bases


def location_matches(files, points, references, objects):
    """Resolve Location in the declaring ISC and its reachable bases, counting each file once."""
    names = {name: Counter() for name in files}
    for point in points:
        names[point['scene']][key(point['name'])] += 1
    counts = Counter()
    for item in objects:
        location = item['attributes'].get('Location')
        if not location:
            continue
        visited = set()
        pending = [item['scene']]
        while pending:
            name = pending.pop()
            if name not in visited:
                visited.add(name)
                pending.extend(references[name])
        matches = sum(names[name][key(location)] for name in visited)
        item['location_matches'] = matches
        counts[matches] += 1
    return counts


def inspect(data, target=None):
    """With no target, count ISC occurrences once and check every type-zero archive record."""
    with ExitStack() as stack:
        def archive(group, limit):
            path = data / (group + '.vfs')
            entries = index(path, cp1251=True)
            stream = stack.enter_context(path.open('rb'))
            return entries, lambda name: payload(stream, entries[name], limit)

        scenes, scene = archive('Scenes', MAX_XML)
        actors, actor = archive('Actors', MAX_ACTOR_SIZE)
        meshes, mesh = archive('Geometries', MAX_MESH_SIZE)
        files, levels, points, objects = [], [], [], []
        types, unnamed, attributes = Counter(), Counter(), Counter()
        references = {}
        static_names, links, missing = set(), set(), []
        for name, root, bases in scene_chain(scenes, scene, target):
            files.append(name)
            references[name] = bases
            for level in root.iter('Level'):
                level_name = key((level.text or '').strip())
                record = actor(level_name)
                link = read_name(record, 0)
                if link not in meshes or len(record) != 1 + record[0]:
                    raise ValueError('invalid level link')
                levels.append({'scene': name, 'name': level_name, 'link': link})
            for point in root.iter('Point'):
                item = {'scene': name, 'name': point.attrib['Name']}
                for field in ('Position', 'Direction'):
                    value = point.attrib[field]
                    vector3(value)
                    item[field.lower()] = list(map(float, value.split()))
                points.append(item)
            for element in root.iter('Actor'):
                attributes[' '.join(sorted(element.attrib))] += 1
                item = {'scene': name, 'attributes': element.attrib}
                objects.append(item)
                actor_name = key(element.get('Name', ''))
                if not actor_name:
                    unnamed[element.get('Type', '')] += 1
                    continue
                if actor_name not in actors:
                    missing.append(item)
                    continue
                record = actor(actor_name)
                kind = word(record)
                types[kind] += 1
                item['type'] = kind
                if kind == 0:
                    static_names.add(actor_name)
                    links.add(actor_link(record))
                elif kind in (1, 2):
                    item.update(light_fields(record))
                elif kind == 6:
                    link = read_name(record, 172)
                    if link not in meshes:
                        raise ValueError('missing door mesh')
                    item.update(door_fields(record, mesh(link)))
                else:
                    item.update(other_fields(record, meshes))

        locations = location_matches(files, points, references, objects)
        checks, flags, unsupported = Counter(), Counter(), Counter()
        checks['unique_static_actors'] = len(static_names)
        checks['unsupported_actor_occurrences'] = sum('unsupported' in item for item in objects)
        if target:
            for field, label in (('Name', 'duplicate_names'), ('StaticID', 'duplicate_static_ids')):
                values = [key(item['attributes'][field]) for item in objects if field in item['attributes']]
                checks[label] = len(values) - len(set(values))
        checks['static_locations'] = sum('Location' in item['attributes'] for item in objects
                                         if item.get('type') == 0)
        checks['door_centers_matched'] = sum(item.get('center_error', math.inf) <= 0.001
                                             for item in objects)
        checks['light_group_means_matched'] = sum(item.get('mean_error', math.inf) <= 0.002
                                                  for item in objects)
        checks['unit_horizontal_directions'] = sum(
            p['direction'][1] == 0 and abs(math.hypot(*p['direction']) - 1) <= 0.001 for p in points)
        exceptions = []
        selected = static_names if target else (n for n in actors if word(actor(n)) == 0)
        details = {}
        for name in sorted(selected):
            fields = static_fields(actor(name))
            link = fields['link']
            flags[''.join(map(str, fields['flags']))] += 1
            checks['static_records'] += 1
            checks['second_surfaces'] += 'second_surface' in fields
            checks['third_at_bottom'] += abs(fields['third'][1] - fields['center'][1]
                                              + fields['extent'][1] - 0.1) <= 0.005
            checks['renamed'] += link != name + '.mesh'
            if target:
                details[name] = fields
            if link not in meshes:
                raise ValueError('missing static mesh')
            try:
                groups = read_mesh(mesh(link))
            except UnsupportedMesh as error:
                fields['unsupported'] = str(error)
                unsupported[str(error)] += 1
                continue
            check = placement(fields, groups)
            fields.update(check)
            checks['decoded'] += 1
            checks['quantized'] += check['origin_matches'] is not None
            checks['matching_origins'] += check['origin_matches'] is True
            for field in ('fits', 'fits_after_adding_center', 'fits_after_adding_third',
                          'third_inside', 'third_equals_center'):
                checks[field] += check[field]
            if not check['fits'] or check['origin_matches'] is False:
                exceptions.append({'name': name, **fields})
        report = {'isc_count': sum(n.endswith('.isc') for n in files), 'types': types, 'attributes': attributes,
                  'unnamed': unnamed, 'missing': missing, 'point_count': len(points),
                  'location_match_counts': locations,
                  'level_count': len(levels), 'unique_static_links': len(links),
                  'checks': checks, 'flags': flags, 'unsupported_meshes': unsupported,
                  'exceptions': exceptions}
        if target:
            for item in objects:
                if item.get('type') == 0:
                    item.update(details[key(item['attributes']['Name'])])
            report.update(files=files, levels=levels, points=points, objects=objects)
        return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    parser.add_argument('--scene', help='ISC key and reachable scenes. Omit for archive survey.')
    args = parser.parse_args()
    report = inspect(args.data, args.scene)
    print(json.dumps(report, indent=2, allow_nan=False))
    incomplete = (report['missing'] or report['unsupported_meshes'] or report['exceptions']
                  or any(count != 1 for count in report['location_match_counts'])
                  or report['checks']['door_centers_matched'] != report['types'][6]
                  or report['checks']['unsupported_actor_occurrences']
                  or report['checks']['light_group_means_matched'] != report['types'][2])
    return int(bool(incomplete))


if __name__ == '__main__':
    raise SystemExit(main())
