"""Run local read-only game inventory and optional .NET checks; no uploads."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
from compare_readers import compare

ROOT = Path(__file__).resolve().parents[1]


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('data', type=Path)
    p.add_argument('--cp1251', action='store_true', help='read all VFS names as Windows-1251')
    p.add_argument('--report', type=Path, default=ROOT / 'output' / 'game-probe.json')
    a = p.parse_args()
    data, report = a.data.resolve(), a.report.resolve()
    if not data.is_dir(): p.error('game data folder not found')
    if report.is_relative_to(data): p.error('report must be outside original game data')
    comparison = report.with_name(report.stem + '-comparison.json')
    if report.exists() or comparison.exists(): p.error('report already exists; choose a new output filename')
    command = [sys.executable, str(ROOT/'tools/probe_game.py'), str(data)]
    if a.cp1251:
        command.append('--cp1251')
    result = subprocess.run(command, capture_output=True, text=True, encoding='utf-8', errors='replace')
    if result.returncode:
        print(result.stderr, file=sys.stderr); return 1
    # Validate JSON before writing; no game payloads are copied.
    obj = json.loads(result.stdout)
    report.parent.mkdir(parents=True, exist_ok=True)
    with report.open('x', encoding='utf-8') as f:
        json.dump(obj, f, indent=2, ensure_ascii=False)
        f.write('\n')
    print(f'Probe written: {report}')
    for row in obj['archives']:
        print(f"{row['name']}: {row['status']}")
    if not shutil.which('dotnet'):
        print('SKIP .NET: SDK not found. Game probe completed.'); return 0
    commands = [['dotnet','--info'], ['dotnet','build','src/OpenPathologic.Cli'],
                ['dotnet','run','--project','tests/OpenPathologic.Formats.Tests','--','fixtures']]
    for cmd in commands:
        print('+', ' '.join(cmd), flush=True)
        rc = subprocess.run(cmd, cwd=ROOT).returncode
        if rc:
            print(f'FAILED ({rc}); preserve probe and report console output.'); return rc
    print('Synthetic .NET checks completed. Comparing archive indices...')
    dll = ROOT / 'src/OpenPathologic.Cli/bin/Debug/net10.0/OpenPathologic.Cli.dll'
    result = compare(data, obj, ['dotnet', str(dll)])
    with comparison.open('x', encoding='utf-8') as f:
        json.dump(result, f, indent=2, ensure_ascii=False)
        f.write('\n')
    print(f'Comparison written: {comparison}')
    print(f"{result['matches']} matched, {result['skipped']} skipped, {result['failures']} failed.")
    print('Index agreement does not validate payload extraction or unsupported formats.')
    return 1 if result['failures'] or not result['matches'] else 0


if __name__ == '__main__': raise SystemExit(main())
