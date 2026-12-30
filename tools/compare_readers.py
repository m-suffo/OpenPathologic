"""Compare the Python probe and C# CLI index without exporting game assets."""
import hashlib
import json
from pathlib import Path
import subprocess
import struct
from probe_game import update_index_digest


def cli_index_digest(entries):
    if not isinstance(entries, list):
        raise ValueError('expected list of entries')
    digest = hashlib.sha256()
    for entry in entries:
        update_index_digest(digest, entry['Path'], entry['Size'], entry['Offset'],
                            entry['Metadata1'], entry['Metadata2'])
    return digest.hexdigest()


def compare(data, probe, command, runner=subprocess.run):
    rows = []
    for archive in probe['archives']:
        name = archive['name']
        row = {'name': name, 'probe_status': archive['status']}
        rows.append(row)
        if archive['status'] not in ('ok_flat', 'ok_single_child'):
            row['status'] = 'skipped_probe_not_ok'
            continue
        if Path(name).name != name or '/' in name or '\\' in name:
            row['status'] = 'invalid_archive_name'
            continue
        path = data / name
        if path.is_symlink() or not path.is_file():
            row['status'] = 'archive_unavailable'
            continue
        try:
            options = ['--cp1251'] if archive.get('name_encoding') == 'cp1251' else []
            result = runner([*command, *options, 'inspect', str(path)], capture_output=True,
                            text=True, encoding='utf-8', errors='strict', timeout=120)
            if result.returncode:
                row.update(status='cli_error', exit_code=result.returncode)
                continue
            entries = json.loads(result.stdout)
            digest = cli_index_digest(entries)
            row.update(python_count=archive['entry_count'], csharp_count=len(entries),
                       python_sha256=archive['index_sha256'], csharp_sha256=digest)
            row['status'] = ('match' if len(entries) == archive['entry_count'] and
                             digest == archive['index_sha256'] else 'mismatch')
        except (OSError, ValueError, TypeError, KeyError, OverflowError, struct.error, subprocess.SubprocessError) as exc:
            row.update(status='comparison_error', error_type=type(exc).__name__)
    matches = sum(r['status'] == 'match' for r in rows)
    skipped = sum(r['status'] == 'skipped_probe_not_ok' for r in rows)
    failures = len(rows) - matches - skipped
    return {'schema_version': 1, 'archives': rows, 'matches': matches, 'skipped': skipped,
            'failures': failures, 'status': ('failed' if failures else 'matched' if matches else 'no_comparable_archives')}
