"""List the demo package and fail if it holds anything original, generated or unexpected (ENG-90)."""
import argparse
from fnmatch import fnmatch
import hashlib
from pathlib import Path
import sys

# In sight in the demo, which has all the rest in "files". The test has no such folder.
IN_SIGHT = ('README.txt', 'OpenPathologic.exe')
# Every other file of the package matches one of these; anything new has to be added here on purpose.
ALLOWED = (
    'LEEME.txt', 'version.txt', 'scripts.txt', 'licences/*.txt',
    'OpenPathologic.exe', 'OpenPathologic.dll', 'OpenPathologic.deps.json', 'OpenPathologic.runtimeconfig.json',
    'importer/OpenPathologic.*.dll', 'importer/OpenPathologic.*.json',
    'compiler/csc.dll', 'compiler/csc.*.json', 'compiler/Microsoft.CodeAnalysis.dll', 'compiler/Microsoft.CodeAnalysis.CSharp.dll',
    'engine/Godot.exe', 'engine/GodotSharp/Api/Debug/Godot*.dll', 'engine/GodotSharp/Api/Debug/GodotPlugins.runtimeconfig.json',
    'runtime/dotnet.exe', 'runtime/host/fxr/*/hostfxr.dll', 'runtime/shared/Microsoft.NETCore.App/*',
    'game/project.godot', 'game/RoomView.tscn', 'game/TownView.tscn', 'game/*.cs',
    'game/.godot/mono/temp/bin/Debug/OpenPathologic.*.dll', 'game/.godot/mono/temp/bin/Debug/OpenPathologic.Godot.*.json',
    'game/.godot/mono/temp/bin/Debug/GodotSharp*.dll',
)
# All that a source file of the game may say here.
PLACEHOLDER = b'// Compiled into OpenPathologic.Godot.dll.\n'
RUNTIME_SUFFIXES = ('.dll', '.exe', '.json', '.version')
# What the game's own archives and files begin with.
ORIGINAL_MAGICS = (b'LP1C', b'LP2C', b'DDS ', b'MMLF', b'OggS', b'RIFF', b'\x89PNG', b'\xff\xd8\xff')
# The import writes this method in every generated file; a reference to the generated class does not carry it.
GENERATED = (b'CreateWorld', 'CreateWorld'.encode('utf-16-le'))


def allowed(name):
    if name in IN_SIGHT:
        return True
    name = name.removeprefix('files/')
    if not any(fnmatch(name, pattern) for pattern in ALLOWED):
        return False
    return not name.startswith('runtime/shared/') or name.endswith(RUNTIME_SUFFIXES)


def original_hashes(data, sizes):
    """SHA-256 of each original resource, loose or in an archive, as large as some file of the package."""
    from archive_index import index
    hashes = {}
    for path in sorted(data.rglob('*')):
        if not path.is_file():
            continue
        if path.stat().st_size in sizes:
            hashes[hashlib.sha256(path.read_bytes()).digest()] = path.name
        if path.suffix.lower() != '.vfs':
            continue
        with path.open('rb') as stream:
            for entry in index(path, cp1251=True).values():
                if entry['Size'] in sizes:
                    stream.seek(entry['Offset'])
                    hashes[hashlib.sha256(stream.read(entry['Size'])).digest()] = f"{path.name}:{entry['Path']}"
    return hashes


def problems(package, data=None):
    files = {path.relative_to(package).as_posix(): path for path in sorted(package.rglob('*')) if path.is_file()}
    found = [] if files else ['the package is empty']
    originals = original_hashes(data, {path.stat().st_size for path in files.values()} - {0}) if data else {}
    for name, path in files.items():
        content = path.read_bytes()
        if not allowed(name):
            found.append(f'{name}: not expected in the package')
        if path.name.startswith('OpenPathologic.Imported') or path.name.endswith('.g.cs'):
            found.append(f'{name}: generated from the original')
        if name.endswith('.cs') and content != PLACEHOLDER:
            found.append(f'{name}: source code')
        if content.startswith(ORIGINAL_MAGICS):
            found.append(f'{name}: an asset')
        # The importer holds the text it writes.
        if name.removeprefix('files/') != 'importer/OpenPathologic.Cli.dll' and path.name.startswith('OpenPathologic') and any(mark in content for mark in GENERATED):
            found.append(f'{name}: has generated scripts inside')
        original = originals.get(hashlib.sha256(content).digest())
        if original:
            found.append(f'{name}: the same as {original}')
    return files, found


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('package', type=Path)
    parser.add_argument('--data', type=Path, help='data folder of the original, to compare each file with its resources')
    options = parser.parse_args()
    files, found = problems(options.package, options.data)
    for name, path in files.items():
        print(f'{path.stat().st_size:>12,} {name}')
    print(f'{len(files)} files, {sum(path.stat().st_size for path in files.values()) / 1e6:.0f} MB'
          + ('' if options.data else ' (not compared with the original: no --data)'))
    for problem in found:
        print(f'FAIL {problem}')
    print('FAIL' if found else 'OK')
    return 1 if found else 0


if __name__ == '__main__':
    sys.exit(main())
