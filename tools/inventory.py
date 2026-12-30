"""Read-only inventory: no original payloads copied, just headers and metadata."""
import argparse
from pathlib import Path
import json
import struct
import hashlib
p = argparse.ArgumentParser()
p.add_argument('data', type=Path, help='Path to game data directory')
p.add_argument('--sha256', action='store_true', help='Also hash full archives (may take longer)')
a = p.parse_args()
if not a.data.is_dir(): p.error('data directory does not exist')
rows = []
for path in sorted(a.data.iterdir(), key=lambda p:p.name.casefold()):
    if not path.is_file() or path.suffix.lower() != '.vfs': continue
    with path.open('rb') as stream:
        header = stream.read(12)
        row = {'name':path.name,'size':path.stat().st_size,'header_hex':header.hex(), 'magic':header[:4].decode('ascii',errors='replace')}
        if len(header)==12:
            row['field_04'], row['field_08'] = struct.unpack('<II', header[4:])
        if a.sha256:
            stream.seek(0)
            row['sha256'] = hashlib.file_digest(stream, 'sha256').hexdigest()
    rows.append(row)
print(json.dumps(rows, indent=2, ensure_ascii=False))
