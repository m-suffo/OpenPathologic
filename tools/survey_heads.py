"""Read-only ENG-28 actor and facial file inventory. Redirect JSON to ignored output/."""
import argparse
import json
from pathlib import Path
import struct
import xml.etree.ElementTree as ET

from archive_index import index, key

MAX_ENTRY_SIZE = 4 * 1024 * 1024


def entries(path, suffixes):
    archive = index(path, cp1251=True)
    with path.open('rb') as stream:
        for name, entry in archive.items():
            if not name.endswith(suffixes):
                continue
            size = entry['Size']
            if not 0 <= size <= MAX_ENTRY_SIZE:
                raise ValueError('entry exceeds survey limit')
            stream.seek(entry['Offset'])
            data = stream.read(size)
            if len(data) != size:
                raise ValueError('truncated archive entry')
            yield entry['Path'], data


def actor_links(xml_files):
    """Follow Extras inclusions only. Do not infer heads from actor or voice names."""
    links = {}
    targets = {}
    references = set()
    for name, data in xml_files:
        root = ET.fromstring(data.decode('cp1251'))
        for node in root.iter():
            if node.text and node.text.strip().lower().endswith(('.mms', '.mma', '.lsh')):
                references.add(key(node.text.strip()))
        if root.tag != 'Extras':
            continue
        if root.findtext('LSH'):
            links[name] = {tag: root.findtext(tag) for tag in ('LSH', 'MMA', 'MMS', 'EyesHeight')}
        targets[name] = [key(node.attrib['filename']) for node in root.findall('reference')
                         if node.get('node') == 'Extras']

    # A fixed point also terminates for cycles with no head declaration.
    resolved = {key(name): name for name in links}
    while True:
        previous = len(resolved)
        for name, parents in targets.items():
            for parent in parents:
                if parent in resolved and resolved.setdefault(key(name), resolved[parent]) != resolved[parent]:
                    raise ValueError('conflicting Extras references')
        if len(resolved) == previous:
            break
    for name in links:
        links[name]['included_by'] = sorted(child for child in targets
                                            if child != name and resolved.get(key(child)) == name)
    return links, references


def companion(data):
    """Check MMSF/MMLF framing only. Channel names are literal byte hits."""
    result = {}
    offset = 0
    if data.startswith(b'MMSF'):
        if len(data) < 32:
            raise ValueError('short MMSF header')
        version, size, duration, field16, field20, library, field28 = struct.unpack_from('<7I', data, 4)
        offset = 32 + size
        if offset > len(data) or library != (offset if offset < len(data) else 0):
            raise ValueError('inconsistent MMSF size or library offset')
        result.update(version=version, candidate_duration_ms=duration, field16=field16,
                      field20=field20, field28=field28, has_wave=b'.wav' in data.lower(),
                      has_phn_cons=b'PhnCons' in data)
    versions = []
    while offset < len(data):
        if len(data) - offset < 32 or data[offset:offset + 4] != b'MMLF':
            raise ValueError('invalid MMLF header')
        versions.append(struct.unpack_from('<I', data, offset + 4)[0])
        offset += 32 + struct.unpack_from('<I', data, offset + 28)[0]
    if offset != len(data) or not data:
        raise ValueError('invalid MMLF size')
    result['library_versions'] = versions
    return result


def survey(data_dir):
    actors, references = actor_links(entries(data_dir / 'Actors.vfs', '.xml'))
    files = {}
    for name, data in entries(data_dir / 'Geometries.vfs', ('.lsh', '.mma', '.mms')):
        row = {'size': len(data)}
        if not name.lower().endswith('.lsh'):
            row.update(companion(data))
        files[name] = row
    names = {key(name) for name in files}
    return {'actors': actors, 'files': files, 'missing': sorted(references - names),
            'unreferenced_in_xml': sorted(names - references)}


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('data_dir', type=Path)
    print(json.dumps(survey(parser.parse_args().data_dir), indent=2, sort_keys=True))
