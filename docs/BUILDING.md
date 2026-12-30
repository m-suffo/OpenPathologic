# Building, tests and checks

```powershell
$godot = '<folder of Godot>\Godot_v4.8-stable_mono_win64_console.exe'
$data = 'C:\Program Files (x86)\GOG Galaxy\Games\Pathologic Classic HD\data'
```

## Without the game

The commands are in the [README](../README.md#test). Build the CLI first: without it the end-to-end tests of Python are skipped. Formatting has to pass too, for each project:

```powershell
dotnet format src/OpenPathologic.Godot --verify-no-changes
```

CI runs these, except for the Godot project: that one is built and checked by hand.

## With the game

The scripts have to be imported in `output/generated-scripts/` first, as the README says.

```powershell
dotnet build src/OpenPathologic.Godot
& $godot --headless --fixed-fps 60 --path src/OpenPathologic.Godot -- exit-check $data
& $godot --headless --fixed-fps 60 --path src/OpenPathologic.Godot res://TownView.tscn -- town-check $data
```

- `src/OpenPathologic.Godot/RoomView.Checks.cs` lists most checks; `RoomView.cs` and `TownView.cs` choose the rest.
- Exit code 0 means it passed. Each one takes a lot of memory: run three at a time at most.
- `pace-check` measures real time, with a window. Run it with nothing else open.
- `-- room $data --scene <name>.isc` opens one interior, and `res://TownView.tscn -- town $data` opens the town.

`python tools/validate_local.py "<data>" --cp1251 --report output/<name>.json` compares the indexes of the archives with two independent readers.
