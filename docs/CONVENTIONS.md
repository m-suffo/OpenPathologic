# Code and architecture conventions

Applies to all C# in `src/`, `tests/` and `tools/GodotTextureCheck/`. Read this before writing or reviewing code. [ENGINEERING.md](ENGINEERING.md) holds the broader engineering principles; this document turns them into concrete rules. If a rule does not fit a case, stop and ask in an issue instead of inventing a local variant. Record deliberate exceptions next to the code with a reason.

Rules marked **[build]** are enforced by the compiler, analyzers or `dotnet format`. The rest are checked in review.

## 1. Architecture

### Modules and dependency direction

Projects exist only when there is code for them. Today: `OpenPathologic.Formats` (library), `OpenPathologic.Cli` (executable), `tests/OpenPathologic.Formats.Tests` (executable test runner), `src/OpenPathologic.Runtime` (game clock, script host and native service contracts, since ENG-30), `tests/OpenPathologic.Runtime.Tests` (its test runner), `src/OpenPathologic.Godot` (the Godot adapter, since ENG-12a), `src/OpenPathologic.Imported` (stands in for the generated scripts, which replace it on the player's PC), `src/OpenPathologic.Demo` (starts the demo package and imports the player's files) and `tools/GodotTextureCheck` (isolated Godot diagnostic).

Planned direction. An arrow means "may reference":

```
Cli, Tests ──► any library below except the Godot adapter
Godot adapter ──► Runtime, Assets, Formats
Runtime ──► Gameplay, Scripting, Assets, Formats
Gameplay, Scripting ──► Formats (and Core types)
Assets ──► Formats
Formats ──► .NET base library only
```

- No library references Godot, Unity or any engine API. Only the Godot adapter does. **[build]** once the adapter exists, by project references.
- Nothing references a module above it. No cycles.
- Do not create a project for a planned module until code needs it. A folder inside an existing project comes first.

### What lives where

| Kind of code | Location |
|---|---|
| Knowledge of an original format: layouts, offsets, validation | `OpenPathologic.Formats/<Format>/` |
| Turning parsed data into usable assets (decode, resolve, transform) | `Assets` when it exists; until then `Formats` |
| Engine objects: Nodes, Resources, Images, Meshes | Godot adapter only |
| Command-line parsing, output formatting, audits that combine library calls | `OpenPathologic.Cli` |
| Synthetic tests of a library | `tests/<Library>.Tests/` |
| Independent cross-check readers and real-file validation scripts | `tools/*.py`, writing reports to `output/` |

The CLI never contains format knowledge. If an audit needs an offset or a layout rule, that rule moves to `Formats` and gets a test. Python tools are independent second readers: C# never calls them, and they never replace a C# test.

### Folders, namespaces and files

- One folder per format or concern inside a project: `Vfs/`, `Textures/`, `Meshes/`. Namespace = project name + folder: `OpenPathologic.Formats.Meshes`. **[build]** (IDE0130)
- File-scoped namespaces. **[build]**
- One public type per file, named like the type. A small record or enum that exists only as input or output of that type may share its file (`VfsEntry` in `VfsArchive.cs`).
- Test files mirror the library folder: tests for `Formats/Meshes` go in `MeshTests.cs`.

### One pattern per kind of piece

Use the existing pattern for the kind of piece you are writing. Do not introduce a second way of doing the same thing.

| Piece | Pattern | Example |
|---|---|---|
| Reader of a container that keeps a file open | `public sealed class` with a `static Open(path, …)` factory, private constructor, `IDisposable`, owns its stream, read-only, documented as not thread-safe | `VfsArchive` |
| Parser of a self-contained block already in memory | `public static class` with a pure `Inspect` or `Parse(ReadOnlySpan<byte> …)` method, no I/O, returning a record | `DdsHeader.Inspect` |
| Parsed data and results | `public sealed record`, immutable; collections exposed as `IReadOnlyList<T>` / `IReadOnlyDictionary<K,V>` | `DdsInfo`, `VfsEntry` |
| View or policy over objects owned by someone else | `public sealed class` taking them in the constructor; does not dispose them; says so in its summary | `ResourceMount` |
| Fixed choices | `enum`, validated with `Enum.IsDefined` at public entry points | `ResourceSource` |

Not used unless the maintainer approves a concrete need:

- Interfaces or abstract classes with a single implementation. Exception: the error hierarchy in §3.
- Dependency-injection containers, service locators, singletons, static mutable state. One exception, approved on 2026-12-24 with its gain measured: the archive indexes that `VfsArchive` keeps (ENG-93).
- Generic framework abstractions (`IParser<T>`, repositories, factories of factories, plugin systems).
- Events or observers in libraries, reflection, `dynamic`.
- `async` in parsers. File reads are synchronous until profiling shows a need.
- ECS, custom collections, caches, pooling, parallelism. Measure first (ENGINEERING.md).
- New NuGet packages. Each needs the maintainer's OK and a recorded reason.

### Ownership and documentation

- Every public type that holds a stream or another disposable says in its `<summary>` who owns and disposes it, and whether it is thread-safe.
- Whoever opens a stream disposes it, with `using`. A method that receives a stream never disposes it unless its name says so.
- Public types and members of library projects have an XML `<summary>`.

## 2. Code rules

### Tooling **[build]**

- SDK pinned by `global.json` (10.0.405, roll forward within 10.0). A machine without a compatible SDK fails with a clear message.
- `Directory.Build.props`: `Nullable` enabled, `TreatWarningsAsErrors`, `AnalysisLevel` `latest-recommended`, `EnforceCodeStyleInBuild`.
- `OpenPathologic.Formats` compiles with `CheckForOverflowUnderflow`. Validate ranges before converting or multiplying, so an `OverflowException` means a bug, not bad data. Use `unchecked(…)` only where wraparound is intended (hashes, checksums), with a comment.
- `.editorconfig` defines formatting, naming and code-style severities. `dotnet format --verify-no-changes` must pass.
- Suppress an analyzer only with `[SuppressMessage(…, Justification = "…")]` or a commented `.editorconfig` entry. No bare `#pragma warning disable`.

### Binary reading

- Explicit little-endian reads (`BinaryPrimitives` or `BinaryReader`). Exact reads (`ReadExactly`) or a checked returned length.
- Validate every count, length and offset from the file against the remaining bytes before allocating or seeking. Cap counts with a named constant.
- Never pass untrusted bytes or names into a message unescaped (see ENG-04 F1/F3).

### Style

- `var` when the type is obvious from the right-hand side; otherwise the explicit type.
- `sealed` by default. Records for data. Expression-bodied members for one-line logic.
- `ArgumentNullException.ThrowIfNull` and `ArgumentOutOfRangeException.ThrowIf…` for argument checks.
- Comments explain why, not what. English only.

## 3. Errors

Library code distinguishes three situations. Callers and audits must be able to tell them apart by type, not by message text.

| Situation | Type |
|---|---|
| The caller passed an invalid argument (null, unsafe lookup path, bad option) | `ArgumentException` and its standard subclasses |
| The data is corrupt, truncated or internally inconsistent | `MalformedDataException` |
| The data is well formed but uses a variant or feature we do not support yet | `UnsupportedFormatException` |
| The operating system failed, or a file changed under us | `IOException` and subclasses, as thrown or with a clear message |

Project types, in namespace `OpenPathologic.Formats`:

```
PathologicDataException          abstract, derives from Exception
├── MalformedDataException       sealed
└── UnsupportedFormatException   sealed
```

- The base type carries optional context: `ResourcePath` (`string?`, the logical path inside the archive or file) and `Offset` (`long?`, byte offset from the start of the containing file or stream). Set them when known. A parser of an in-memory block (`DdsHeader.Inspect`) cannot know where the block sits in its file and leaves both null.
- Our messages are one English sentence ending with a period; framework exceptions are shown as thrown. They do not repeat the context properties; the CLI prints both.
- Truncation is malformed data. Do not throw `EndOfStreamException` or `InvalidDataException` for file content.
- A missing resource keeps its current contract in `ResourceMount`. Add a type only when a caller needs it.
- Library code does not catch `Exception`. The CLI catches at the top level and maps exceptions to exit codes.

## 4. Naming

Casing of the first letter, prefixes and namespaces are **[build]**. Acronym casing and word choice are review.

| Element | Rule | Example |
|---|---|---|
| Types, methods, properties, events, constants, enum members | `PascalCase` | `VfsArchive`, `MaxEntries` |
| Private and internal instance fields | `_camelCase` | `_stream`, `_index` |
| Private static fields | `PascalCase` if `readonly` or `const`; avoid mutable static fields | `StrictUtf8` |
| Parameters, locals | `camelCase` | `filePath`, `entryCount` |
| Interfaces | `I` + `PascalCase` | `IDisposable` |
| Acronyms | Two letters upper case; three or more, only the first | `UV`, `IO`, `Vfs`, `Dds`, `Isc` |

### Word order: qualifier first, kind last

The last word says what kind of value it is; the words before say which one.

| Kind | Use | Avoid |
|---|---|---|
| Identifier | `actorId`, `TextureId` | `idActor`, `actorID` |
| Count of elements | `entryCount`, `VertexCount` | `numEntries`, `nVerts`, `cnt` |
| Size or length in bytes | `headerSize`, `payloadLength` | `hdrSz`, `len` |
| Byte offset | `payloadOffset` | `off`, `pos` |
| Name or path | `textureName`, `archivePath` | `texName`, `pathArchive` |

### Units and meaning

- `Offset`: bytes from the start of the containing file or stream. Relative to anything else, the name says so: `offsetInEntry`, `offsetFromIndex`.
- `Size` and `Length`: bytes. `Count`: number of elements. Never mix them.
- Other units go in the name: `durationMs`, `scaleFactor`, `angleRadians`.

### Booleans

Read as a yes/no question, affirmative: `Is…`, `Has…`, `Can…`, `Should…`. Options that switch behavior use `Use…`.

| Use | Avoid |
|---|---|
| `isTruncated`, `HasBoth`, `canSeek`, `HasPartialMipChain`, `useCp1251` | `truncated`, `PartialMipChain`, `isNotValid`, `disableCheck` |

### Words

- English identifiers. Full words; allowed abbreviations: `i`/`j` in short loops, `Id`, `IO`, `UV`, format names (`Vfs`, `Dds`, `Cp1251`).
- Names of things from the game (files, actors, levels) stay exactly as they appear in the data, inside strings or test data, not as identifiers.

## 5. Python tools

`tools/*.py` follow PEP 8 naming, the same `Count`/`Size`/`Offset` meanings as §4, standard library only, and `unittest` tests with synthetic data.

## 6. Review checklist

1. Right module and folder; dependency direction respected; no engine types outside the adapter.
2. Uses the existing pattern for its kind of piece; no new abstraction or dependency without approval.
3. Errors use the §3 types; untrusted text escaped; ownership and thread-safety documented.
4. Names follow §4, especially word order, units and booleans.
5. Build, format check and tests pass with real commands; results and limits reported.
