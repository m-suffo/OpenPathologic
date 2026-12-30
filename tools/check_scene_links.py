"""Read-only evidence for ISC links. Emit counts, never original paths or content."""
import argparse
from collections import Counter
from contextlib import ExitStack
import json
import math
from pathlib import Path
import re
import subprocess
from xml.etree import ElementTree

from archive_index import CLI, index, key

MAX_XML = 1024 * 1024
MAX_MESH = 16 * 1024 * 1024


def payload(stream, entry, limit, *, prefix=False):
    size = entry['Size']
    if size > limit and not prefix:
        raise ValueError('entry over diagnostic limit')
    stream.seek(entry['Offset'])
    data = stream.read(min(size, limit))
    if len(data) != min(size, limit):
        raise ValueError('truncated entry')
    return data


def parse_xml(raw):
    # The observed XML is ASCII-compatible. Never expand a document type.
    if b'\0' in raw or b'<!DOCTYPE' in raw.upper():
        raise ValueError('unsupported XML')
    return ElementTree.fromstring(raw)


def read_name(buf, offset):
    if len(buf) <= offset:
        return None
    length = buf[offset]
    raw = buf[offset+1:offset+1+length]
    if not length or len(raw) != length or not all(32 <= b < 127 for b in raw):
        return None
    return key(raw.decode('ascii'))


def actor_link(buf):
    # Observed only on type-zero records. Do not guess from the actor basename.
    if buf[:4] == bytes(4):
        return read_name(buf, 40)
    return None


def texture_candidates(buf, textures):
    # Only count length-prefixed ASCII strings found in the actual texture index.
    # This is not a geometry decoder and cannot identify material slots.
    names = set()
    for match in re.finditer(rb'\.tex', buf, re.I):
        end = match.end()
        for pos in range(max(0, end-256), end-4):
            if buf[pos] == end-pos-1:
                name = read_name(buf, pos)
                if name and name in textures:
                    names.add(name)
    return names


def vector3(value):
    parts = value.split()
    if len(parts) != 3 or not all(math.isfinite(float(v)) for v in parts):
        raise ValueError('expected finite three-component vector')


def inspect_scene(data, target=None, *, check_meshes=False):
    groups = ('Scenes', 'Actors', 'Geometries', 'Scripts', 'Textures')
    paths = {g: data / (g + '.vfs') for g in groups}
    catalogs = {g: index(path, cp1251=g == 'Geometries') for g, path in paths.items()}
    scenes, actors, meshes, scripts, textures = (catalogs[g] for g in groups)
    totals = Counter()
    pending = [key(target)] if target else sorted(n for n in scenes if n.endswith('.isc'))
    if not pending or any(n not in scenes or not n.endswith('.isc') for n in pending):
        raise ValueError('expected an indexed ISC entry')
    visited, mesh_names, images = set(), set(), set()
    with ExitStack() as stack:
        source, objects, geometry = (stack.enter_context(paths[g].open('rb'))
                                     for g in ('Scenes', 'Actors', 'Geometries'))
        roots = {}
        while pending:
            name = pending.pop()
            if name in visited:
                continue
            visited.add(name)
            scene = parse_xml(payload(source, scenes[name], MAX_XML))
            if scene.tag != 'Scene':
                raise ValueError('expected Scene root')
            totals['isc'] += 1
            for ref in scene.iter('reference'):
                entry = key(ref.attrib['filename'])
                totals['references'] += 1
                if entry not in scenes or not entry.endswith(('.isc', '.xml')):
                    totals['unresolved_references'] += 1
                    continue
                if entry not in roots:
                    roots[entry] = parse_xml(payload(source, scenes[entry], MAX_XML)).tag
                if roots[entry] != ref.attrib['node']:
                    totals['wrong_reference_root'] += 1
                elif entry.endswith('.isc'):
                    pending.append(entry)
            for el in scene.iter('Point'):
                vector3(el.attrib['Position'])
                vector3(el.attrib['Direction'])
                totals['point_pairs'] += 1
            for el in scene.iter('Script'):
                totals['scripts'] += 1
                if key((el.text or '').strip()) not in scripts:
                    totals['unresolved_scripts'] += 1
            for el in scene.iter('Level'):
                totals['levels'] += 1
                level = key((el.text or '').strip())
                if level not in actors:
                    totals['unresolved_levels'] += 1
                    continue
                record = payload(objects, actors[level], 256, prefix=True)
                link = read_name(record, 0)
                if not link or len(link) + 1 != actors[level]['Size'] or link not in meshes:
                    totals['unresolved_levels'] += 1
                else:
                    totals['level_links'] += 1
                    if level + '.mesh' != link:
                        totals['renamed_levels'] += 1
            for el in scene.iter('Actor'):
                if not el.get('Name'):
                    totals['unnamed_actors'] += 1
                    continue
                totals['named_actors'] += 1
                actor = key(el.attrib['Name'])
                if actor not in actors:
                    totals['unresolved_actors'] += 1
                    continue
                record = payload(objects, actors[actor], 296, prefix=True)
                if record[:4] != bytes(4):
                    totals['other_actor_records'] += 1
                    continue
                link = actor_link(record)
                if link not in meshes:
                    totals['unresolved_type_zero'] += 1
                    continue
                totals['type_zero_links'] += 1
                if link != actor + '.mesh':
                    totals['renamed_type_zero'] += 1
                mesh_names.add(link)
        totals['unique_actor_geometries'] = len(mesh_names)
        for name in sorted(mesh_names):
            candidates = texture_candidates(payload(geometry, meshes[name], MAX_MESH), textures)
            if candidates:
                totals['geometries_with_tex_candidates'] += 1
                images.update(candidates)
    totals['unique_texture_candidates'] = len(images)
    report = dict(totals)
    if check_meshes and mesh_names:
        # Only logical names obtained through validated VFS indexes go to stdin.
        proc = subprocess.run(['dotnet', CLI, '--cp1251', 'mesh-audit', data, '--stdin'],
                              input=''.join(n+'\n' for n in sorted(mesh_names)), text=True,
                              stdout=subprocess.PIPE, encoding='utf-8', timeout=180)
        if proc.returncode not in (0, 1) or not proc.stdout:
            raise RuntimeError('mesh audit failed to produce a report')
        audit = json.loads(proc.stdout)
        if audit['MeshCount'] != len(mesh_names):
            raise ValueError('mesh selection count mismatch')
        # This report emits counts only; the CLI's example paths stay out of it.
        audit.pop('ErrorExamples', None)
        report['mesh_audit'] = audit
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    parser.add_argument('--scene', help='one ISC logical path plus its reachable ISC references')
    parser.add_argument('--mesh-audit', action='store_true', help='parse the linked type-zero actor geometries with the C# CLI')
    args = parser.parse_args()
    report = inspect_scene(args.data, args.scene, check_meshes=args.mesh_audit)
    print(json.dumps(report, indent=2, sort_keys=True))
    # Report incomplete mesh coverage to callers without discarding the JSON.
    if args.mesh_audit:
        audit = report.get('mesh_audit')
        if not audit or audit['AcceptedCount'] != audit['MeshCount'] or audit['MissingTextureCount']:
            return 1
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
