# VFS — R02 experimental specification

Updated 2026-12-16. Scope covers flat LP1C and the single child observed in the GOG build. This specification is based on the observable file layout in the public MIT-licensed [Go extractor](https://github.com/valsaven/pathologic-vfs-unpacker/blob/master/vfs.go), not on proprietary leaked code. The implementation is original C#; no third-party source is bundled.

| Offset | Type | Meaning |
|---|---|---|
| 0 | 4 bytes | ASCII LP1C |
| 4 | u32 LE | observed root child count (0 or 1) |
| 8 | u32 LE | number of root files |
| 12 | variable | entry index |

The root file records come first. For one child, read a length-prefixed directory name (one component), two little-endian u32 fields (zero children, file count), then that many file records. Prefix child paths with the directory and slash. Validate all nonempty payloads against the end of the entire index. Record order is root files then child files. No inference about deeper trees.

Each entry: `u8 nameByteLength`, name bytes, `u32 size`, `u32 absoluteOffset`, `u32 unknown1`, `u32 unknown2`. The unknown metadata words are preserved without interpretation. Payload is treated as opaque bytes; compression is not decoded. No assumption about payload alignment or contiguity. Actual game variants may differ.

Policy: read-only archive handle, bounded entry count (1M), strict UTF-8 names by default (explicit Windows-1251 for the entire archive via --cp1251), slash normalization, case-insensitive lookup (provisional), reject duplicates, absolute/traversal paths and control characters, validate bounds and nonempty payload overlap with index, copy a single payload in chunks. CLI never derives an output filesystem path from an archive name and refuses overwrites. A failed write can leave a partial explicitly requested output. The reader is not thread-safe. LP2C, multiple children and deeper layouts are intentionally rejected.

Independent evidence of unsupported LP2C: https://github.com/valsaven/pathologic-vfs-unpacker/issues/1 . The child layout was established by reading the local GOG archive. It is independent of LP2C.

## Acceptance

1. Compile and run the included synthetic test executable with .NET 10.
2. Run inventory on a legitimate installation, classify magic and header fields by archive.
3. Inspect small flat archives; compare entry count, names, sizes and SHA-256 of at least three extracted resources with an independent extractor. Compare `Textures.vfs` separately.
4. Record exact game edition, archive SHA-256, tool version and discrepancies; no original assets in the repository.
5. Only then mark R02 compatible with the tested variant.
