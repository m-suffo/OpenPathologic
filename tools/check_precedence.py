"""Compare original UI references, texture variants and optional historical log evidence.

Run after building the debug CLI. Only aggregate counts go to stdout.
"""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import struct

from archive_index import index, is_link, key

CREATED = re.compile(rb'Renderer: Created texture \d+ (.+)$')
REFERENCE = re.compile(rb'>([^<> \t\n\r]+\.(?:png|tex|tga|jpg))<', re.I)
MAX_XML = 4 * 1024 * 1024


def from_log(lines):
    return Counter(key(m[1].decode('utf-8', 'replace')) for line in lines
                   if (m := CREATED.search(line.rstrip())))


def references(xml):
    # Count literal image paths only. Do not interpret scripts or load XML entities.
    return {key(token.decode('utf-8', 'replace')) for token in REFERENCE.findall(xml)}


def loose_files(folder):
    files = {}

    def visit(current):
        if is_link(current):
            raise ValueError('unsupported link in input')
        for path in current.iterdir():
            if is_link(path):
                raise ValueError('unsupported link in input')
            if path.is_dir():
                visit(path)
            elif path.is_file():
                name = key(path.relative_to(folder).as_posix())
                if name in files:
                    raise ValueError('ambiguous loose path')
                files[name] = path
    visit(folder)
    return files


def pixels(header):
    if len(header) < 128 or header[:4] != b'DDS ':
        return None
    height, width = struct.unpack_from('<II', header, 12)
    return width * height


def compare_texture(stream, entry, path):
    stream.seek(entry['Offset'])
    size = entry['Size']
    header = stream.read(min(size, 128))
    with path.open('rb') as loose:
        other = loose.read(128)
        a, b = pixels(header), pixels(other)
        larger = a is not None and b is not None and b > a
        if size != path.stat().st_size or header != other:
            return 'different', larger
        remaining = size - len(header)
        while remaining:
            chunk = stream.read(min(remaining, 65536))
            if not chunk:
                raise ValueError('truncated archive payload')
            if chunk != loose.read(len(chunk)):
                return 'different', larger
            remaining -= len(chunk)
    return 'identical', False


def audit(data, created):
    textures = index(data / 'Textures.vfs')
    loose = loose_files(data / 'Textures')
    counts, logged = Counter(), Counter()
    larger = 0
    with (data / 'Textures.vfs').open('rb') as stream:
        for name in textures.keys() | loose.keys():
            if name not in loose:
                status = 'archive_only'
            elif name not in textures:
                status = 'loose_only'
            else:
                status, bigger = compare_texture(stream, textures[name], loose[name])
                if name.endswith('.tex') and bigger:
                    larger += 1
            if name.endswith('.tex'):
                counts[status] += 1
            if name in created:
                logged[status] += 1

    ui = index(data / 'UI.vfs')
    xml = loose_files(data / 'UI')
    packed_refs, override_refs = set(), set()
    changed = 0
    with (data / 'UI.vfs').open('rb') as stream:
        for name, entry in ui.items():
            if not name.endswith('.xml'):
                continue
            if entry['Size'] > MAX_XML:
                raise ValueError('oversized packed XML')
            stream.seek(entry['Offset'])
            raw = stream.read(entry['Size'])
            if len(raw) != entry['Size']:
                raise ValueError('truncated XML')
            packed_refs.update(references(raw))
            if name in xml:
                with xml[name].open('rb') as source:
                    other = source.read(MAX_XML + 1)
                if len(other) > MAX_XML:
                    raise ValueError('oversized loose XML')
                if other != raw:
                    changed += 1
                    override_refs.update(references(other))
    exclusive = override_refs - packed_refs
    evidence = exclusive & created.keys() & (loose.keys() - textures.keys())
    return dict(tex=dict(counts), loose_tex_more_pixels=larger, changed_ui_xml=changed,
                exclusive_override_references=len(exclusive), creation_events=sum(created.values()),
                unique_logged=len(created), logged_sources=dict(logged),
                unresolved_logged=len(created.keys() - textures.keys() - loose.keys()),
                logged_loose_only_exclusive_refs=len(evidence),
                exclusive_creation_events=sum(created[n] for n in evidence))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data', type=Path)
    parser.add_argument('--log', type=Path, help='optional original engine.log')
    args = parser.parse_args()
    created = Counter()
    if args.log:
        with args.log.open('rb') as stream:
            created = from_log(stream)
    print(json.dumps(audit(args.data, created), indent=2, sort_keys=True))


if __name__ == '__main__':
    main()
