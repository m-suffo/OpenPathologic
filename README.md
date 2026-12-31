# OpenPathologic

A reimplementation of the engine of *Pathologic Classic HD* in C#, with Godot 4.8. It is a fan project in development, not a product of Ice-Pick Lodge or of the game's publishers, and it is not endorsed by them. The names and trademarks belong to their owners.

**You need your own copy of the game.** This repository holds none of its files. The game folder is only read, and everything made from it stays on your computer.

## What works

- The Bachelor's first day can be played from the intro to the night at the Theatre: quests, talks, trade, combat, the people of the street, saving.
- The Haruspex and the Changeling are partial. Later days are not done.
- Tested only with the GOG edition (1.0.3) on Windows. Steam and Linux are untested.

## Play the demo

A test version of the Bachelor's first day, for 64-bit Windows 10 or 11.

1. Install your own copy of *Pathologic Classic HD*. Only the GOG edition (1.0.3) is tested. The download has none of the game's files.
2. Get the zip from [Releases](https://github.com/m-suffo/OpenPathologic/releases) and extract all of it.
3. Open `OpenPathologic.exe`. Windows may warn that it does not know the author, because the program is not signed.
4. The first time it looks for your game, or asks for its folder, and prepares the scripts, which takes a minute or more. After that it opens at once.

Optional: at 1080p the original windows look small. The mod [1080p remastered HUD](https://www.nexusmods.com/pathologicclassichd/mods/6) makes them bigger, and the demo uses it if it is installed in your copy.

Nothing else has to be installed, and the folder of the game is only read. You only open `OpenPathologic.exe`; the `files` folder has the engine and the tools it needs. `README.txt` has the keys, how to remove it, and which files to send if it fails.

## Build it yourself: requirements

- .NET 10 SDK (the version is in `global.json`) and Godot 4.8 with .NET.
- Python 3.11 or later, for the tools and their tests.
- A graphics card with Vulkan or Direct3D 12.

## Play from the source

The original scripts are translated to C# on your computer, from your copy, into `output/generated-scripts/`, which git ignores. The output folder must be empty or absent.

```powershell
$data = 'C:\Program Files (x86)\GOG Galaxy\Games\Pathologic Classic HD\data'
$godot = '<folder of Godot>\Godot_v4.8-stable_mono_win64_console.exe'
$lists = Get-Content src/OpenPathologic.Demo/scripts.txt | Where-Object { $_ } | ForEach-Object { $_ -split ' ', 2 }
dotnet run --project src/OpenPathologic.Cli -- --cp1251 script-transpile $data output/generated-scripts --script scene_eva_danko.bin --target runtime --world-start world_danko.xml @lists
dotnet build src/OpenPathologic.Godot
& $godot --path src/OpenPathologic.Godot -- play $data
```

`tools/package_demo.py` makes a folder that does all this by itself on another computer.

## Test

```powershell
dotnet build src/OpenPathologic.Cli
dotnet run --project tests/OpenPathologic.Formats.Tests -- fixtures
dotnet run --project tests/OpenPathologic.Runtime.Tests
python -m unittest discover -s tools -p "test_*.py"
```

These use synthetic data only. The checks that need the game are in [BUILDING.md](docs/BUILDING.md).

## Look inside the game's files

```powershell
dotnet run --project src/OpenPathologic.Cli -- --cp1251 inspect "$data\Geometries.vfs"
dotnet run --project src/OpenPathologic.Cli -- --cp1251 mesh-inspect "$data\Geometries.vfs" icot_eva.mesh
dotnet run --project src/OpenPathologic.Cli -- --cp1251 script-inspect "$data\Scripts.vfs" <path>
```

GOG archives need `--cp1251`. The program never writes to them.

## How it was made

File formats and behaviour come from reading the files of a legitimate installation, script bytecode included, and from watching the game. Comments in the code name the script a rule comes from, and say *hypothesis* or *ours* where it is a guess or our own choice. `ENG-n` is the number of a task of the project. No leaked code was used, and none is accepted.

## Documents

[Building and checks](docs/BUILDING.md) · [Conventions](docs/CONVENTIONS.md) · [Principles](docs/ENGINEERING.md) · [VFS format](docs/VFS.md) · [How data reaches the game](docs/ASSET_PIPELINE.md) · [Contributing](CONTRIBUTING.md)

## Licence

[MIT](LICENSE). It covers the code and documents of this repository, not *Pathologic Classic HD*: the game, its files and anything made from them belong to their owners.
