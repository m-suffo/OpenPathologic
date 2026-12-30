"""Read-only local VFS probe. Reports aggregate metadata; never copies original assets.
Supports the observed flat and single-child LP1C layouts; unsupported archives are reported.
"""
import argparse
from collections import Counter
import json
import hashlib
from pathlib import Path, PurePosixPath
import struct

MAX_ENTRIES = 1_000_000


def read_exact(f, n):
    value = f.read(n)
    if len(value) != n:
        raise ValueError('truncated index')
    return value


def texture_kind(prefix):
    if prefix.startswith(b'DDS '):
        if len(prefix) < 128:
            return 'DDS:truncated-header'
        if struct.unpack_from('<I', prefix, 4)[0] != 124 or struct.unpack_from('<I', prefix, 76)[0] != 32:
            return 'DDS:invalid-header'
        flags = struct.unpack_from('<I', prefix, 80)[0]
        fourcc = prefix[84:88]
        return 'DDS:' + (fourcc.decode('ascii', errors='replace') if flags & 4 and all(32 <= b < 127 for b in fourcc) else 'other')
    if prefix.startswith(b'\x89PNG\r\n\x1a\n'):
        return 'PNG'
    return 'unknown'


def update_index_digest(digest, name, size, offset, meta1, meta2):
    # Canonical index in archive order; no filenames are included in the report.
    encoded = name.encode('utf-8')
    digest.update(struct.pack('<I', len(encoded)))
    digest.update(encoded)
    digest.update(struct.pack('<IIII', size, offset, meta1, meta2))


def read_name(f, encoding):
    raw = read_exact(f, read_exact(f, 1)[0])
    name = raw.decode(encoding).replace('\\', '/')
    if (any(ord(c) < 32 or 127 <= ord(c) <= 159 or c == ':' for c in name)
            or any(part in ('', '.', '..') for part in name.split('/'))):
        raise ValueError('unsafe path')
    return name


def probe_archive(path, texture_limit=256, *, use_cp1251=False):
    encoding = 'cp1251' if use_cp1251 else 'utf-8'
    row = {'name': path.name, 'size': path.stat().st_size, 'name_encoding': encoding}
    try:
        with path.open('rb') as f:
            header = f.read(12)
            row['header_hex'] = header.hex()
            if len(header) != 12:
                raise ValueError('truncated header')
            magic, root, count = struct.unpack('<4sII', header)
            row.update(magic=magic.decode('ascii', errors='replace'), field_04=root, field_08=count)
            if magic != b'LP1C' or root > 1:
                row['status'] = 'unsupported_layout'
                return row
            entries, seen, extensions = [], set(), Counter()
            digest = hashlib.sha256()
            prefix = ''
            for group in range(root + 1):
                if group:
                    directory = read_name(f, encoding)
                    if '/' in directory or directory.casefold() in seen:
                        raise ValueError('invalid child directory')
                    children, count = struct.unpack('<II', read_exact(f, 8))
                    if children:
                        row['status'] = 'unsupported_layout'
                        return row
                    prefix = directory + '/'
                if count > MAX_ENTRIES - len(entries) or count > (row['size'] - f.tell()) // 18:
                    raise ValueError('invalid entry count')
                for _ in range(count):
                    name = prefix + read_name(f, encoding)
                    key = name.casefold()
                    if key in seen:
                        raise ValueError('duplicate path')
                    seen.add(key)
                    size, offset, meta1, meta2 = struct.unpack('<IIII', read_exact(f, 16))
                    if offset > row['size'] or size > row['size'] - offset:
                        raise ValueError('payload outside archive')
                    ext = PurePosixPath(name).suffix.lower() or '(none)'
                    extensions[ext] += 1
                    entries.append((ext, size, offset))
                    update_index_digest(digest, name, size, offset, meta1, meta2)
            index_end = f.tell()
            if any(size and offset < index_end for _, size, offset in entries):
                raise ValueError('payload overlaps index')
            types = Counter()
            textures = [(size, offset) for ext, size, offset in entries if ext == '.tex']
            # Evenly spaced deterministic sample (including first and last when possible).
            n = min(texture_limit, len(textures))
            for i in range(n):
                index = i * (len(textures) - 1) // max(1, n - 1)
                size, offset = textures[index]
                f.seek(offset)
                types[texture_kind(f.read(min(size, 128)))] += 1
            row.update(status='ok_single_child' if root else 'ok_flat', entry_count=len(entries), index_end=index_end,
                       extensions=dict(sorted(extensions.items())), index_sha256=digest.hexdigest(), tex_total=len(textures),
                       tex_sampled=n, tex_signatures=dict(sorted(types.items())))
    except (OSError, ValueError, UnicodeError, struct.error) as exc:
        row.update(status='error', error=type(exc).__name__ if isinstance(exc, OSError) else str(exc))
    return row


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('data', type=Path)
    p.add_argument('--cp1251', action='store_true', help='read all VFS names as Windows-1251')
    p.add_argument('--texture-limit', type=int, default=256, help='maximum .tex headers sampled per archive')
    a = p.parse_args()
    if not a.data.is_dir() or not 0 <= a.texture_limit <= 100_000:
        p.error('provide existing data directory and a texture limit between 0 and 100000')
    rows = [probe_archive(path, a.texture_limit, use_cp1251=a.cp1251) for path in sorted(a.data.iterdir(), key=lambda x: x.name.casefold())
            if not path.is_symlink() and path.is_file() and path.suffix.lower() == '.vfs']
    print(json.dumps({'schema_version': 3, 'archives': rows}, indent=2, ensure_ascii=False))


if __name__ == '__main__':
    main()
