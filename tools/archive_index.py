"""Read a validated archive index using the local debug CLI."""
import json
from pathlib import Path
import stat
import subprocess

CLI = Path(__file__).resolve().parents[1] / 'src/OpenPathologic.Cli/bin/Debug/net10.0/OpenPathologic.Cli.dll'


def key(name):
    return name.replace('\\', '/').casefold()


def is_link(path):
    info = path.lstat()
    return path.is_symlink() or bool(getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT)


def index(path, *, cp1251=False):
    if is_link(path):
        raise ValueError('unsupported archive link')
    options = ['--cp1251'] if cp1251 else []
    entries = json.loads(subprocess.check_output(['dotnet', CLI, *options, 'inspect', path]))
    result = {key(e['Path']): e for e in entries}
    if len(result) != len(entries):
        raise ValueError('ambiguous archive path')
    return result
