"""Sample real DDS top levels with an installed FFmpeg. Optionally compare Godot."""
import argparse
from collections import Counter
import json
from pathlib import Path
import struct
import subprocess
import tempfile

from archive_index import CLI, index

ROOT = Path(__file__).resolve().parents[1]
FORMATS = ('DXT1', 'DXT3', 'DXT5', 'BGR8', 'BGRA8')


def candidates(archive):
    """Pick one moderate-size 2D example of each format, in archive order."""
    selected = {}
    entries = index(archive)
    with archive.open('rb') as stream:
        for entry in entries.values():
            if not entry['Path'].lower().endswith('.tex') or not 128 <= entry['Size'] <= 8*1024*1024:
                continue
            stream.seek(entry['Offset'])
            header = stream.read(128)
            if len(header) != 128 or header[:4] != b'DDS ':
                continue
            height, width = struct.unpack_from('<II', header, 12)
            if not (32 <= width <= 1024 and 32 <= height <= 1024) or header[112:116] != bytes(4):
                continue
            fmt = header[84:88].decode('ascii', 'replace')
            if fmt == '\0'*4:
                fmt = {24: 'BGR8', 32: 'BGRA8'}.get(header[88])
            if fmt in FORMATS:
                selected.setdefault(fmt, entry)
    return selected


def compare_pixels(reference, decoded):
    if not reference or len(reference) % 4 or len(decoded) != len(reference):
        raise ValueError('RGBA byte count mismatch')
    errors = Counter(abs(a-b) for a, b in zip(reference, decoded))
    return {'max_delta': max(errors), 'channels_over_2': sum(n for delta, n in errors.items() if delta > 2)}


def check(archive, folder, godot, ffmpeg):
    results = {}
    selected = candidates(archive)
    for fmt, entry in selected.items():
        path = folder / (fmt+'.dds')
        subprocess.run(['dotnet', CLI, 'extract', archive, entry['Path'], path],
                       stdout=subprocess.DEVNULL, check=True)
        info = json.loads(subprocess.check_output(['dotnet', CLI, 'texture-inspect', path]))
        if info['PixelFormat'] != fmt or info['FaceCount'] != 1 or info['TrailingSize']:
            raise ValueError('unexpected sample metadata')
        rgba = subprocess.check_output([ffmpeg, '-nostdin', '-v', 'error', '-c:v', 'dds', '-i', path,
                                        '-frames:v', '1', '-pix_fmt', 'rgba', '-f', 'rawvideo', 'pipe:1'],
                                       timeout=30)
        if len(rgba) != info['Width'] * info['Height'] * 4:
            raise ValueError('unexpected decoded length')
        row = {'width': info['Width'], 'height': info['Height'], 'ffmpeg_rgba': True}
        if godot:
            out = folder / (fmt+'.rgba')
            subprocess.run([godot, '--headless', '--path', ROOT/'tools/GodotTextureCheck',
                            '--quit-after', '2', '--', 'sample', path, out],
                           check=True, timeout=60, stdout=subprocess.DEVNULL)
            row['godot'] = compare_pixels(rgba, out.read_bytes())
        results[fmt] = row
    return results


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('archive', type=Path)
    parser.add_argument('--godot', type=Path, help='optional path to a Godot 4 console executable')
    parser.add_argument('--ffmpeg', default='ffmpeg')
    args = parser.parse_args()
    output = ROOT / 'output'
    output.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output) as temp:
        results = check(args.archive.resolve(), Path(temp), args.godot, args.ffmpeg)
    print(json.dumps(results, indent=2, sort_keys=True))
    failed = any(row.get('godot', {}).get('channels_over_2', 0) for row in results.values())
    return 1 if failed or set(results) != set(FORMATS) else 0


if __name__ == '__main__':
    raise SystemExit(main())
