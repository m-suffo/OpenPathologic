"""Synthetic fixtures only; no proprietary game data."""
from pathlib import Path
import struct
import hashlib
import json

ROOT = Path(__file__).resolve().parents[1] / 'fixtures'

def archive(items):
    start = 12 + sum(17 + len(name) for name, data in items)
    index = bytearray(b'LP1C' + struct.pack('<II', 0, len(items)))
    payload = bytearray()
    for name, data in items:
        index += bytes([len(name)]) + name + struct.pack('<IIII', len(data), start+len(payload), 0x1234, 0)
        payload += data
    return bytes(index+payload)

def single_child(directory=b'Art', child_name=b'b', root_name=b'a'):
    start = 12 + 17 + len(root_name) + 1 + len(directory) + 8 + 17 + len(child_name)
    def named(value):
        return bytes([len(value)]) + value
    return (struct.pack('<4sII', b'LP1C', 1, 1)
            + named(root_name) + struct.pack('<IIII', 1, start, 1, 2)
            + named(directory) + struct.pack('<II', 0, 1)
            + named(child_name) + struct.pack('<IIII', 2, start+1, 3, 4)
            + b'XYZ')


def main():
    """Writes every fixture and the manifest into ROOT."""
    ROOT.mkdir(exist_ok=True)
    child = single_child()
    items = [(b'Example\\test.txt', b'OpenPathologic synthetic\n'), (b'empty.bin', b''), (b'long/' + b'x'*250, b'xyz')]
    good = archive(items)
    short = archive([(b'a', b'abc')])
    fixtures = {
        'valid.vfs': good,
        'empty.vfs': archive([]),
        'child.vfs': child,
        'child-overlap.vfs': child[:18] + struct.pack('<I', 30) + child[22:],
        'child-duplicate.vfs': single_child(root_name=b'art/B'),
        'child-unsafe.vfs': single_child(directory=b'..'),
        'child-deeper.vfs': child[:34] + struct.pack('<I', 1) + child[38:],
        'child-many.vfs': child[:4] + struct.pack('<I', 2) + child[8:],
        'child-truncated.vfs': child[:36],
        'legacy.vfs': archive([(b'\xe4.bin', b'legacy')]),
        'legacy-undefined.vfs': archive([(b'\x98.bin', b'invalid')]),
        'bad-magic.vfs': b'NOPE'+good[4:],
        'lp2c.vfs': b'LP2C'+good[4:],
        'nested.vfs': good[:4]+struct.pack('<I',1)+good[8:],
        'truncated.vfs': short[:-2],
        'truncated-index.vfs': short[:30]+b'\0', # complete index, payload shorter than declared
        'unsafe.vfs': archive([(b'../x', b'!')]),
        'duplicate.vfs': archive([(b'a',b'a'),(b'A',b'b')]),
        'bad-encoding.vfs': archive([(b'\xff',b'a')]),
        'bad-offset.vfs': short[:18]+struct.pack('<I',0xffffffff)+short[22:],
        'index-overlap.vfs': short[:18]+struct.pack('<I',12)+short[22:],
        'huge-count.vfs': short[:8]+struct.pack('<I',0xffffffff)+short[12:],
        'empty-name.vfs': archive([(b'',b'ab')]),
    }
    # Actual truncated metadata, with header/count passing minimum-size check (long name).
    fixtures['truncated-index.vfs'] = good[:12+18*3]
    for name, data in fixtures.items():
        (ROOT/name).write_bytes(data)
    manifest = {'synthetic':True, 'files': {n: {'length':len(d), 'sha256':hashlib.sha256(d).hexdigest()} for n,d in fixtures.items()},
                'valid_entries': [{'path':n.decode().replace('\\','/'), 'size':len(d), 'sha256':hashlib.sha256(d).hexdigest()} for n,d in items]}
    (ROOT/'manifest.json').write_text(json.dumps(manifest,indent=2)+'\n')
    print(f'Generated {len(fixtures)} synthetic archives.')


if __name__ == '__main__':
    main()
