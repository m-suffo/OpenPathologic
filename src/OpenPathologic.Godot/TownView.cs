using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace OpenPathologic.Godot;

public sealed partial class TownView : Node3D
{
    private readonly TownCollisions _collisions = new();
    private RoomPlayer? _player;
    private readonly GameClock _clock = GameClock.NewGame();
    private PlayerSession? _session;

    public override void _Process(double delta)
    {
        // With a full import RoomView owns the clock and player instead.
        if (_player != null) Advance(_clock.FrameDuration(delta));
    }

    // The stats follow the clock, as in RoomView (ENG-33 D1-P).
    private void Advance(TimeSpan duration)
    {
        _clock.Advance(duration);
        _session?.Advance(duration);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_player != null && @event is InputEventKey { PhysicalKeycode: Key.F11, Pressed: true, Echo: false } && DevTools.AreOn && KeyMap.IsFree(Key.F11))
            Advance(TimeSpan.FromHours(1));
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_player != null) _collisions.Update(this, _player.Position);
    }

    public override async void _Ready()
    {
        ResourceReport.Start();
        try
        {
            string[] args = OS.GetCmdlineUserArgs();
#if IMPORTED_SCENE
            if (args is ["town-quests-check", _, ..] && args[2..].All(a => a is "--butcher" or "--fixed-fps" || double.TryParse(a, out _)))
            {
                await TownQuestsCheck.Run(this, args[1], args.Contains("--butcher"));
                GetTree().Quit();
                return;
            }
            if (args is ["brawl-check", _, var scenario])
            {
                await BrawlCheck.Run(this, args[1], scenario);
                GetTree().Quit();
                return;
            }
#endif
            bool run = args is ["town-stairs-check", _, "--run"];
            if (run) args = args[..^1];
            // --track runs only the railway part of the stairs check.
            bool trackOnly = args is ["town-stairs-check", _, "--track"];
            if (trackOnly) args = args[..^1];
            bool rainyDawn = args is ["town-shot", .., "--rain"];
            if (rainyDawn) args = args[..^1];
            TimeOnly shotTime = GameClock.NewGameTime;
            if (args is ["town-shot", _, _, .., "--time", var time])
            {
                if (!TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out shotTime))
                    throw new ArgumentException("Expected --time HH:mm.");
                args = args[..^2];
            }
            string? path = null;
            Transform3D? pose = null;
            if (args is ["town-shot", _, var output, ..])
            {
                path = ScreenshotPath(output);
                if (args.Length > 3) pose = ShotPose(args[3..]);
                if (DisplayServer.GetName() == "headless")
                    throw new UnsupportedFormatException("Town screenshots require a graphical display.");
            }
            else if (args is not ["town" or "town-check" or "town-walk-check" or "town-stairs-check", _])
                throw new ArgumentException("Use town|town-check|town-walk-check <data>, town-stairs-check <data> [--run|--track] or town-shot <data> <output.png> [--eye x y z --yaw radians --pitch radians] [--time HH:mm] [--rain].");

#if IMPORTED_SCENE
            // Standalone play shares the room entry's world and door handling when the import is present.
            if (args[0] == "town" && Imported.World(Protagonist.Bachelor) != null &&
                Imported.Objects.ContainsKey("outdoor_door.bin") &&
                Imported.Objects.ContainsKey("outdoor_door_npc.bin"))
            {
                AddChild(new RoomView());
                return;
            }
#endif
            var timer = Stopwatch.StartNew();
            List<ScenePoint>? checkPoints = args[0] == "town-stairs-check" ? [] : null;
            WorldStart? checkWorld = null;
#if IMPORTED_SCENE
            if (args[0] is "town-check" or "town-shot" && Imported.World(Protagonist.Bachelor) is { } script)
                checkWorld = RoomScriptServices.StartWorld(args[1], script, _clock, Imported.Quests).World;
#endif
            if (path != null)
            {
                if (checkWorld?.Quests?.Weather == null) throw new UnsupportedFormatException("Import weather.bin for town-shot.");
                _clock.Set(1, shotTime);
                SetProcess(false);
                GD.Print($"weather_time={shotTime:HH:mm} target={checkWorld.Quests.Weather.Current.To.Sky[0]} force_rain={rainyDawn}");
            }
            Transform3D marker = TownBuilder.Build(this, args[1], rainyDawn, _collisions, checkPoints, checkWorld: checkWorld);
            if (args[0] == "town-check") await CheckSubsets(args[1], checkWorld);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            RoomPlayer player = TownBuilder.SpawnPlayer(this, marker);
            _player = player;
            TownAmbience.Attach(this, args[1], player, _clock);
            // A solid silhouette against the sky would reveal geometry beyond full fog.
            Camera3D camera = GetViewport().GetCamera3D();
            camera.Far = TownEnvironment.DrawMeters;
            timer.Stop();
            using (var process = Process.GetCurrentProcess())
                GD.Print($"load_ms={timer.ElapsedMilliseconds} working_set_bytes={process.WorkingSet64} peak_working_set_bytes={process.PeakWorkingSet64}");

            if (args[0] == "town")
            {
                player.EnableControls();
                // Standalone town without the world import: the same HUD, lantern, crouch and sleep window as in the rooms.
                _session = PlayerSession.Create(this, args[1], _clock, Advance, manual: false);
                return;
            }
            if (checkPoints != null) await CheckStairs(player, checkPoints, run, trackOnly);
            if (args[0] == "town-walk-check")
            {
                int initialCount = _collisions.ActiveCount;
                await CheckWalk(player);
                if (_collisions.CreatedCount <= initialCount || _collisions.ActiveCount >= _collisions.CreatedCount)
                    throw new InvalidOperationException("Expected static collisions to enter and leave along the walk.");
            }
            if (path != null)
            {
                if (pose.HasValue)
                {
                    camera.TopLevel = true;
                    camera.GlobalTransform = pose.Value;
                }
                for (int i = 0; i < 3; i++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                SaveScreenshot(path);
            }
            GD.Print($"static_shapes={_collisions.ActiveCount} created={_collisions.CreatedCount}");
            GetTree().Quit();
        }
        catch (Exception exception)
        {
            string message = exception.Message;
            if (exception is PathologicDataException error)
            {
                if (error.ResourcePath != null) message += $" path={error.ResourcePath}";
                if (error.Offset.HasValue) message += $" offset={error.Offset}";
            }
            GD.PrintErr(JsonSerializer.Serialize(message));
            GetTree().Quit(exception switch
            {
                ArgumentException => 2,
                MalformedDataException => 3,
                UnsupportedFormatException => 4,
                KeyNotFoundException or FileNotFoundException or DirectoryNotFoundException => 5,
                IOException or UnauthorizedAccessException => 6,
                _ => 1
            });
        }
    }

    private async Task CheckSubsets(string directory, WorldStart? world)
    {
        var view = GetChildren().OfType<TownSubsetView>().Single();
        if (_clock.Day != 1 || _clock.Elapsed != TimeSpan.FromHours(6))
            throw new InvalidOperationException("Expected day one at 06:00.");
        for (int district = 0; district <= TownSubsets.DistrictCount; district++)
        {
            var surfaces = view.Surfaces.Where(s => (s.District ?? 0) == district).ToArray();
            GD.Print($"district={district} windows={surfaces.Count(s => s.Subset == 100)} " +
                $"disease={surfaces.Count(s => s.Subset == 200)} textures={JsonSerializer.Serialize(surfaces.Select(s => s.Texture).Distinct())}");
        }
        var houses = view.Surfaces.GroupBy(s => s.Actor).ToArray();
        if (houses.Length != 174 || houses.Any(h => h.Count(s => s.Subset == 100) != 1 || h.Count(s => s.Subset == 200) != 1) ||
            view.Surfaces.Any(s => s.Node.IsVisibleInTree() != (s.Subset == 100) ||
                s.District is < 1 or > TownSubsets.DistrictCount || (s.District == null) != (s.Actor == "dt_house_1_07")))
            throw new InvalidOperationException("Unexpected outdoor subsets at dawn.");
        GD.Print($"day=1 hour=6 visible_windows=174 visible_disease=0 world_import={world != null}");
        if (world?.Quests == null) return;

        var points = world.Quests.OutdoorPoints;
        // Let the real hourly schedule switch the lights. Only the infection is injected.
        world.Quests.Host.Advance(TimeSpan.FromHours(1));
        world.Method("EnableSubsets", WorldStart.OutdoorScene, [4, 200, true, false]);
        world.Method("EnableSubset", world.FindActor("dt_house_1_07"), [200, true]);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (view.Surfaces.Count(s => s.Subset == 200 && s.Node.IsVisibleInTree()) != 18 ||
            view.Surfaces.Any(s => s.Subset == 200 && s.Node.IsVisibleInTree() != (s.District is 4 or null) ||
                s.Subset == 100 && (s.Node.MaterialOverride != null) != (s.District is >= 1 and <= 14)))
            throw new InvalidOperationException("A live subset switch affected the wrong houses.");
        // city.map stores the districts in their order: the centre of each lies in its own polygons and in no other.
        var map = TownMapView.LoadMap(directory);
        var centers = points.Where(p => p.Name.StartsWith("pt_region", StringComparison.Ordinal) &&
            p.Name.EndsWith("_center01", StringComparison.Ordinal)).ToArray();
        string found = string.Join(' ', centers.Select(point => point.Name[9..11] + ":" + string.Join('+', Enumerable.Range(0, map.Districts.Count).Where(i =>
            map.Districts[i].Any(polygon => Geometry2D.IsPointInPolygon(new Vector2(point.Position.X, point.Position.Z), [.. polygon.Select(p => new Vector2(p.X, p.Y))]))))));
        GD.Print($"map_districts {found}");
        if (centers.Length != 15) throw new InvalidOperationException("Expected 15 district centers.");
        GD.Print("Live subset and district map check passed.");
    }

    private async Task CheckStairs(RoomPlayer player, List<ScenePoint> points, bool run, bool trackOnly)
    {
        if (trackOnly)
        {
            await CheckTrack(player, run);
            return;
        }
        int doors = 0, tested = 0, straight = 0, reached = 0;
        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pt_house7_02@door2", "pt_house7_03@door2", "pt_r3_house3_01@door4",
            "pt_r3_house3_02@door4", "pt_r3_house4_05@door3", "pt_r3_house4_05_i2@door4",
            "pt_cot_georg@door1", "pt_cot_maria@door1", "pt_cot_viktor@door1", "pt_cot_viktor@door2",
            "pt_cot_eva@door1", "pt_vagon_mishka@door1", "pt_vagon_army@door1"
        };
        foreach (ScenePoint point in points)
        {
            if (!point.Name.StartsWith("pt_", StringComparison.OrdinalIgnoreCase) ||
                !point.Name.Contains("@door", StringComparison.OrdinalIgnoreCase)) continue;
            doors++;
            string name = JsonSerializer.Serialize(point.Name);
            Vector3 door = RoomGeometry.PositionMeters(point.Position);
            Vector3 outward = RoomGeometry.ConvertVector(point.Direction) with { Y = 0 };
            if (outward.IsZeroApprox())
            {
                GD.Print($"door={name} skipped=invalid_direction");
                continue;
            }
            outward = outward.Normalized();
            Vector3 outside = door + outward * 6;
            player.Position = outside;
            _collisions.Update(this, outside);
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            if ((Ground(outside) ?? Ground(outside + Vector3.Up * 3)) is not { } ground)
            {
                GD.Print($"door={name} skipped=no_ground");
                continue;
            }
            float rise = door.Y - ground.Y;
            if (rise < 0.3f) continue;
            tested++;
            if (Ground(door) is not { } floor)
            {
                GD.Print($"door={name} reached=False reason=no_landing");
                continue;
            }

            bool direct = await WalkFrom(player, ground, floor, floor, run);
            Vector3 directEnd = player.Position;
            if (direct) straight++;
            // Some back doors face a retaining wall across a narrow lane. Also test
            // starting 6 m away along the lane and turning onto the final 2 m.
            string? route = direct ? "straight" : null;
            if (!direct)
            {
                Vector3 corner = door + outward * 2;
                Vector3 lateral = outward.Cross(Vector3.Up) * Mathf.Sqrt(6 * 6 - 2 * 2);
                if (Ground(corner + lateral) is { } left && await WalkFrom(player, left, corner, floor, run))
                    route = "left";
                else if (Ground(corner - lateral) is { } right && await WalkFrom(player, right, corner, floor, run))
                    route = "right";
            }
            if (route != null)
            {
                reached++;
                // The Kain entrances and Eva must also work head-on.
                if (direct || !point.Name.StartsWith("pt_cot_", StringComparison.OrdinalIgnoreCase))
                    required.Remove(point.Name);
            }
            GD.Print($"door={name} reached={route != null} direct={direct} route={route ?? "none"} rise_m={rise} " +
                $"straight_end={directEnd} end={player.Position} landing={floor}");
        }
        GD.Print($"doors={doors} tested={tested} straight={straight} reached={reached} missed={tested - reached}");
        if (required.Count != 0)
            throw new InvalidOperationException($"Unreached regression doors {JsonSerializer.Serialize(required)}.");
        await CheckTrack(player, run);
    }

    // The player could not get up onto the railway by the warehouses: the sleepers start 0.5 m above the yard (a 47 degree bank under
    // them). Walk onto the track from both sides at two places clear of the parked wagons (railing segments, day-one town).
    private async Task CheckTrack(RoomPlayer player, bool run)
    {
        Vector3 along = new Vector3(5, 0, -2).Normalized();
        Vector3 across = new(along.Z, 0, -along.X);
        Vector3[] tops = [new(128, 12, 60), new(113, 12, 64.5f)];
        var failed = new List<string>();
        foreach (Vector3 top in tops)
            foreach (float side in new[] { -1f, 1f })
            {
                Vector3 start = top + across * side * 3;
                player.Position = start + Vector3.Up * 0.5f;
                _collisions.Update(this, start);
                await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                if (Ground(start) is not { } ground || Ground(top) is not { } landing)
                    throw new InvalidOperationException($"No ground at the track near {top}.");
                bool reached = await WalkFrom(player, ground, landing, landing, run);
                GD.Print($"track top={top} side={side} reached={reached} ground_y={ground.Y} landing_y={landing.Y} rise_m={landing.Y - ground.Y} end={player.Position}");
                if (!reached) failed.Add($"{top}@{side}");
            }
        if (failed.Count != 0)
            throw new InvalidOperationException($"Could not climb onto the railway track: {JsonSerializer.Serialize(failed)}.");
    }

    private Vector3? Ground(Vector3 point)
    {
        using var ray = PhysicsRayQueryParameters3D.Create(point + Vector3.Up * 0.15f,
            point + Vector3.Down * 100, RoomGeometry.SolidLayers);
        using var hit = GetWorld3D().DirectSpaceState.IntersectRay(ray);
        return hit.Count == 0 ? null : hit["position"].AsVector3();
    }

    private async Task<bool> WalkFrom(RoomPlayer player, Vector3 ground, Vector3 corner, Vector3 floor, bool run)
    {
        player.Position = ground + Vector3.Up * 0.05f;
        player.Velocity = Vector3.Zero;
        Vector3 target = corner;
        for (int tick = 0; tick < Engine.PhysicsTicksPerSecond * 6; tick++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            Vector3 delta = (target - player.Position) with { Y = 0 };
            if (target != floor && delta.Length() < 0.06f)
            {
                target = floor;
                delta = (floor - player.Position) with { Y = 0 };
            }
            if (!delta.IsZeroApprox()) player.Basis = Basis.LookingAt(delta.Normalized(), Vector3.Up);
            player.Walk(Vector2.Up, (float)player.GetPhysicsProcessDeltaTime(), run);
            Vector3 offset = player.Position - floor;
            if (player.IsOnFloor() && new Vector2(offset.X, offset.Z).Length() <= 0.3f && Math.Abs(offset.Y) < 0.1f)
                return true;
        }
        return false;
    }

    private static async Task CheckWalk(RoomPlayer player)
    {
        Vector3 start = player.Position;
        float distance = 0;
        int ticks = 0;
        while (distance < 20 && ticks < Engine.PhysicsTicksPerSecond * 12)
        {
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(Vector2.Up, (float)player.GetPhysicsProcessDeltaTime());
            ticks++;
            if (!player.IsOnFloor())
                throw new InvalidOperationException($"Lost the floor on tick {ticks} at {player.Position}.");
            distance = (player.Position - start).Dot(-player.Basis.Z);
        }
        if (distance < 20) throw new InvalidOperationException("Could not walk 20 metres from Eva's door.");
        // A grounded capsule on the porch proves static contact only. Check the terrain at the street too.
        using var ray = PhysicsRayQueryParameters3D.Create(player.Position + Vector3.Up * 0.1f,
            player.Position + Vector3.Down * 0.1f, RoomGeometry.LevelLayer);
        using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0) throw new InvalidOperationException("No terrain at the end of the walk.");
        GD.Print($"ticks={ticks} grounded={ticks} forward_m={distance} end={player.Position} terrain_m={hit["position"].AsVector3().Y}");

        // ENG-35: walk back up the porch steps (about 0.2 m risers) to the door.
        player.Rotate(Vector3.Up, Mathf.Pi);
        int back = 0;
        while (back < Engine.PhysicsTicksPerSecond * 12 && new Vector2(player.Position.X - start.X, player.Position.Z - start.Z).Length() > 0.3f)
        {
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(Vector2.Up, (float)player.GetPhysicsProcessDeltaTime());
            back++;
        }
        if (Math.Abs(player.Position.Y - start.Y) > 0.05f)
            throw new InvalidOperationException($"Could not climb back up the porch: stopped at {player.Position}, door at {start}.");
        GD.Print($"back_ticks={back} back_end={player.Position} rise_m={player.Position.Y - hit["position"].AsVector3().Y}");

        // ENG-35b: the same porch from the north, across its leaning curved risers, which the straight walk does not meet.
        Vector3 street = start + Vector3.Forward * 7;
        using var down = PhysicsRayQueryParameters3D.Create(street + Vector3.Up * 3, street + Vector3.Down * 6, RoomGeometry.SolidLayers);
        using var ground = player.GetWorld3D().DirectSpaceState.IntersectRay(down);
        if (ground.Count == 0) throw new InvalidOperationException("No ground north of the porch.");
        player.GlobalTransform = new Transform3D(Basis.FromEuler(new Vector3(0, Mathf.Pi, 0)), ground["position"].AsVector3() + Vector3.Up * 0.05f);
        player.Velocity = Vector3.Zero;
        int side = 0;
        while (side < Engine.PhysicsTicksPerSecond * 8 && new Vector2(player.Position.X - start.X, player.Position.Z - start.Z).Length() > 0.6f)
        {
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(Vector2.Up, (float)player.GetPhysicsProcessDeltaTime());
            side++;
        }
        if (player.Position.Y < start.Y - 0.25f)
            throw new InvalidOperationException($"Could not climb the porch from the north: stopped at {player.Position}, door at {start}.");
        GD.Print($"north_ticks={side} north_end={player.Position}");
    }

    private static Transform3D ShotPose(string[] args)
    {
        if (args is not ["--eye", _, _, _, "--yaw", _, "--pitch", _])
            throw new ArgumentException("Expected --eye <x> <y> <z> --yaw <radians> --pitch <radians>.");
        return new Transform3D(Basis.FromEuler(new Vector3(Value(7), Value(5), 0)), new Vector3(Value(1), Value(2), Value(3)));

        float Value(int index) =>
            float.TryParse(args[index], NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
            float.IsFinite(value) ? value : throw new ArgumentException("Expected finite camera coordinates.");
    }

    private static string ScreenshotPath(string output)
    {
        string root = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), "..", ".."));
        string directory = Path.Combine(root, "output", "eng41u");
        string path = Path.GetFullPath(output, Path.GetFileName(output) == output ? directory : root);
        if (Path.GetDirectoryName(path) != directory || !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(path).Contains(':'))
            throw new ArgumentException("Choose a PNG filename under output/eng41u/.");
        foreach (string folder in new[] { Path.Combine(root, "output"), directory })
            if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Linked output directories are unsupported.");
        return path;
    }

    private void SaveScreenshot(string path)
    {
        GD.Print($"visible_primitives={GetViewport().GetRenderInfo(Viewport.RenderInfoType.Visible, Viewport.RenderInfo.PrimitivesInFrame)}");
        using Image image = GetViewport().GetTexture().GetImage();
        if (image == null || image.IsEmpty())
            throw new UnsupportedFormatException("The renderer returned no image.");
        byte[] png = image.SavePngToBuffer();
        if (png.Length == 0) throw new IOException("Could not encode the screenshot.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write);
        file.Write(png);
        GD.Print($"Saved PNG {image.GetWidth()}x{image.GetHeight()}.");
    }
}
