"""Build the installable demo in output/demo/OpenPathologic from the committed sources and local tools (ENG-90).

Nothing is downloaded and no game data is read: the sources are copied without output/, so no import can get in.

With --notebook-test, the test that measures the game on another computer (ENG-139), in output/prueba-notebook, and its zip. It carries the
same program as the demo and nothing original.
"""
import argparse
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import sys
import zipfile

from check_demo_package import PLACEHOLDER, problems

ROOT = Path(__file__).resolve().parent.parent
ASSEMBLIES = Path('.godot/mono/temp/bin/Debug')


def run(arguments, **options):
    result = subprocess.run([str(each) for each in arguments], stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True,
                            encoding='utf-8', errors='replace', **options)
    if result.returncode:
        sys.exit(f'{result.stdout}\n{arguments[0]} failed with {result.returncode}.')
    return result.stdout


def copy(source, destination, *patterns):
    destination.mkdir(parents=True, exist_ok=True)
    for pattern in patterns:
        matches = [path for path in source.glob(pattern) if path.is_file()]
        if not matches:
            sys.exit(f'{source / pattern} is missing.')
        for path in matches:
            shutil.copy2(path, destination / path.name)


def build(sources, dotnet):
    files = run(['git', '-C', ROOT, 'ls-files', '-z', 'src', 'Directory.Build.props', '.editorconfig', 'global.json']).split('\0')
    for name in filter(None, files):
        (sources / name).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / name, sources / name)
    environment = os.environ | {'DOTNET_ROOT': str(dotnet), 'PATH': f'{dotnet}{os.pathsep}{os.environ["PATH"]}'}
    # Line numbers inside the assemblies, without the paths of this PC.
    options = ['-v', 'q', '-nologo', '-p:Optimize=true', '-p:DebugType=embedded', f'-p:PathMap={sources}=/_', '-p:UseSharedCompilation=false', '-nodeReuse:false']
    run([dotnet / 'dotnet.exe', 'publish', sources / 'src/OpenPathologic.Demo', '-o', sources / 'publish', *options], env=environment, cwd=sources)
    run([dotnet / 'dotnet.exe', 'build', sources / 'src/OpenPathologic.Cli', *options], env=environment, cwd=sources)
    run([dotnet / 'dotnet.exe', 'build', sources / 'src/OpenPathologic.Godot', '-p:UseImportedAssembly=true', *options], env=environment, cwd=sources)


def assemble(sources, package, dotnet, godot):
    copy(sources / 'publish', package, 'OpenPathologic.exe', 'OpenPathologic.dll', 'OpenPathologic.*.json')
    copy(sources / 'publish', package, 'scripts.txt')
    copy(sources / 'src/OpenPathologic.Cli/bin/Debug/net10.0', package / 'importer', 'OpenPathologic.*.dll', 'OpenPathologic.*.json')
    sdk = max((dotnet / 'sdk').iterdir(), key=lambda path: path.stat().st_mtime)
    copy(sdk / 'Roslyn/bincore', package / 'compiler', 'csc.dll', 'csc.*.json', 'Microsoft.CodeAnalysis.dll', 'Microsoft.CodeAnalysis.CSharp.dll')
    copy(dotnet, package / 'runtime', 'dotnet.exe')
    for folder in ('host/fxr', 'shared/Microsoft.NETCore.App'):
        shutil.copytree(dotnet / folder, package / 'runtime' / folder)

    copy(godot.parent / 'GodotSharp/Api/Debug', package / 'engine/GodotSharp/Api/Debug', 'Godot*.dll', 'GodotPlugins.runtimeconfig.json')
    shutil.copy2(godot, package / 'engine/Godot.exe')

    project = sources / 'src/OpenPathologic.Godot'
    copy(project, package / 'game', 'project.godot', 'RoomView.tscn', 'TownView.tscn')
    for source in project.glob('*.cs'):
        # Godot wants the file of a script to exist; the class is in the assembly.
        (package / 'game' / source.name).write_bytes(PLACEHOLDER)
    copy(project / ASSEMBLIES, package / 'game' / ASSEMBLIES, 'OpenPathologic.*.dll', 'OpenPathologic.Godot.*.json', 'GodotSharp*.dll')
    # The empty stand-in the game was built against: the player's PC makes the real one.
    (package / 'game' / ASSEMBLIES / 'OpenPathologic.Imported.dll').unlink()


def licences(package, dotnet, godot):
    folder = package / 'licences'
    folder.mkdir()
    shutil.copy2(dotnet / 'LICENSE.txt', folder / 'dotnet-and-compiler.txt')
    shutil.copy2(dotnet / 'ThirdPartyNotices.txt', folder / 'dotnet-third-parties.txt')
    run([godot, '--headless', '--path', ROOT / 'tools/demo', '--script', ROOT / 'tools/demo/godot_licences.gd', '--', folder / 'godot-and-third-parties.txt'],
        # Without a .NET it finds, this Godot opens a dialog and waits.
        env=os.environ | {'DOTNET_ROOT': str(dotnet)}, timeout=60)


def tidy(package, host):
    """Leave in sight only the program and the text to read; all the rest goes to "files", where that program looks for it."""
    files = package.with_name('files')
    if files.exists():
        shutil.rmtree(files)
    package.rename(files)
    package.mkdir()
    files.rename(package / 'files')
    (package / 'files/OpenPathologic.exe').unlink()
    host.rename(package / 'OpenPathologic.exe')
    # The Notepad of an old Windows wants these ends of line.
    (package / 'README.txt').write_text((ROOT / 'tools/demo/README.txt').read_text(encoding='utf-8'), encoding='ascii', newline='\r\n')


def wrap_test(output, program):
    """Leave in sight only what somebody has to open or read; the program is in a folder of its own."""
    test = output / 'PruebaNotebook'
    if test.exists():
        shutil.rmtree(test)
    copy(ROOT / 'tools/notebook', test, 'LEEME.txt', 'PROBAR.cmd')
    program.rename(test / 'programa')
    for name in ('LEEME.txt', 'PROBAR.cmd'):
        # The Notepad and the command window of an old Windows want these.
        lines = (test / name).read_text(encoding='utf-8')
        (test / name).write_text(lines, encoding='utf-8-sig' if name.endswith('.txt') else 'ascii', newline='\r\n')
    return test


def compress(package, archive):
    with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as writer:
        for path in sorted(package.rglob('*')):
            if path.is_file():
                writer.write(path, path.relative_to(package.parent))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--dotnet', type=Path, required=True, help='folder of the .NET SDK for win-x64, with dotnet.exe')
    parser.add_argument('--godot', type=Path, required=True, help='Godot editor with .NET, with GodotSharp next to it')
    parser.add_argument('--notebook-test', action='store_true', help='make the test that measures the game on another computer')
    options = parser.parse_args()
    if options.godot.stat().st_size < 50_000_000:
        sys.exit('--godot is the small console starter; give the editor itself.')
    output = ROOT / ('output/prueba-notebook' if options.notebook_test else 'output/demo')
    sources, package = output / 'build', output / 'OpenPathologic'
    for folder in (sources, package):
        if folder.exists():
            shutil.rmtree(folder)
    build(sources, options.dotnet.resolve())
    package.mkdir()
    assemble(sources, package, options.dotnet.resolve(), options.godot.resolve())
    licences(package, options.dotnet.resolve(), options.godot.resolve())
    commit = run(['git', '-C', ROOT, 'describe', '--always', '--dirty', '--abbrev=10']).strip()
    # The import is made again when this changes, so two packages of the same commit must differ if the game does.
    game = hashlib.sha256((package / 'game' / ASSEMBLIES / 'OpenPathologic.Godot.dll').read_bytes()).hexdigest()[:10]
    (package / 'version.txt').write_text(f'{commit} {game}\n', encoding='ascii')
    if not options.notebook_test:
        tidy(package, sources / 'publish/tidy/OpenPathologic.exe')
    shutil.rmtree(sources)
    files, found = problems(package)
    print(f'{package}: {len(files)} files, {sum(path.stat().st_size for path in files.values()) / 1e6:.0f} MB, {commit}')
    for problem in found:
        print(f'FAIL {problem}')
    if options.notebook_test and not found:
        test, archive = wrap_test(output, package), output / 'PruebaNotebook.zip'
        compress(test, archive)
        print(f'{test}: {archive.name} {archive.stat().st_size / 1e6:.0f} MB')
    if not options.notebook_test and not found:
        archive = output / 'OpenPathologic-demo.zip'
        compress(package, archive)
        print(f'{archive}: {archive.stat().st_size / 1e6:.0f} MB')
    return 1 if found else 0


if __name__ == '__main__':
    sys.exit(main())
