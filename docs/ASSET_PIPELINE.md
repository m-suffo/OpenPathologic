# Asset pipeline

How original data reaches the game. The archive format is in [VFS.md](VFS.md).

| Data | Path |
|---|---|
| Textures | `.tex` files are DDS bytes, recognized by signature and not by extension. `Formats` validates the header and Godot loads the compressed bytes from memory |
| Meshes | `Formats` returns neutral arrays; the Godot adapter converts coordinates once, reflecting Z |
| Heads | LifeStudio HEAD 2.5 data is read by our own code, apart from the bodies; its middleware is not used |
| Scenes | `.isc` interiors and `.osc` town, read into declarations that the adapter builds |
| Scripts | Translated to C# before playing, with native functions as our own C# services. No script VM |

## Rules

- Everything derived from original data is produced on the user's machine, in ignored folders, and is never committed. Only the converters are versioned, and their tests use synthetic data.
- pathologic_re and ScriptSources are excluded. GorkhonScriptEditor (MIT) needs a provenance review before any use.
- Comparing with another tool needs its provenance and licence checked first. No code is copied from [pathologic-mesh-viewer](https://github.com/koshkokoshka/pathologic-mesh-viewer), which has no licence.

## Sources

- [DDS header](https://learn.microsoft.com/en-us/windows/win32/direct3ddds/dds-header) and [layout](https://learn.microsoft.com/en-us/windows/win32/direct3ddds/dx-graphics-dds-pguide)
- [Community note on `.tex` files](https://www.nexusmods.com/pathologicclassichd/mods/30)
- [Actor XML references](https://pathologic.wiki.gg/wiki/Console_Commands)
