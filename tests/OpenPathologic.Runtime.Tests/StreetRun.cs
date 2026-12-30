using System.Globalization;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Strings;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

// ENG-41a: the street citizens of day 1. Starts the real world, hands the quest world the town's street map and walk graph, puts the
// player in the town and checks what the world script's region table makes appear: how many citizens, where, which of them
// walk when their own scripts run, and why a script stops. Real-data run; the host advances along the graph at a fixed speed.
internal static class StreetRun
{
    private const float WalkSpeed = 120; // scene units per second, the host's stride estimate
    private const double Step = 0.25;

    // ENG-41g: the first line of the dialogue each day-1 citizen script opens (the message id its generic dialogue routine sets
    // before the first reply, read from the imported scripts' bytes). citizen_dog only stops its walk.
    private static readonly Dictionary<string, int> Opening = new(StringComparer.Ordinal)
    {
        ["citizen_alkash.bin"] = 536636,
        ["citizen_worker.bin"] = 538207,
        ["citizen_woman.bin"] = 538167,
        ["citizen_unosha.bin"] = 537969,
        ["citizen_wasted_girl.bin"] = 538136,
        ["citizen_wasted_male.bin"] = 538128
    };

    private sealed record TalkResult(bool Opened, int MessageId, int Replies, string Text, int Requests, int Sounds, bool Resumed, int Files);

    // Rebuild the pre-41n candidates in graph order, using exactly the same district centres and radii.
    private static Dictionary<int, List<Vector3>> PreviousSpots(StreetMap map, PathFindingData graph)
    {
        var spots = map.Regions.ToDictionary(r => r.Index, _ => new List<Vector3>());
        bool[] wide = StreetMap.StreetCells(graph);
        bool[] level = StreetMap.LevelCells(graph);
        int paved = 0, widePaved = 0;
        for (int i = 0; i < graph.Cells.Count; i++)
        {
            WalkCell cell = graph.Cells[i];
            Vector3 point = cell.Vertices.Aggregate(Vector3.Zero, (sum, v) => sum + v) / cell.Vertices.Count;
            if (map.IsPaved(point))
            {
                paved++;
                if (wide[i]) widePaved++;
            }
            if (!wide[i] || !level[i]) continue;
            float Distance(StreetRegion region) => ((point - region.Center) with { Y = 0 }).Length();
            StreetRegion nearest = map.Regions.MinBy(Distance)!;
            if (Distance(nearest) <= nearest.Radius) spots[nearest.Index].Add(point);
        }
        Console.WriteLine($"terrain cells={graph.Cells.Count} paved={paved} wide={wide.Count(x => x)} wide_paved={widePaved} previous_spots={spots.Values.Sum(list => list.Count)}");
        foreach ((int index, List<Vector3> list) in spots)
        {
            Vector3[] yards = [.. list.Where(p => !map.IsPaved(p))];
            // Examples of open ground reachable from the street before the change, not hand-labelled polygons.
            Console.WriteLine($"previous_yards region={index} unpaved={yards.Length}/{list.Count} xz=" +
                string.Join(' ', yards.Take(3).Select(p => FormattableString.Invariant($"({p.X:0},{p.Z:0})"))));
        }
        return spots;
    }

    // ENG-41m: from a spawn spot of every region, many seeds, the walk a citizen takes (a random street point within the wander radius,
    // the route of FindPath, as the host walks it: straight between crossings). Every sampled point of the walk must be street.
    private static int WalkSweep(StreetMap map, SceneNavigation navigation)
    {
        const int seeds = 300, walkSeeds = 12;
        var previous = PreviousSpots(map, navigation.Graph);
        var oldNavigation = new SceneNavigation(navigation.Graph);
        double before = 0, beforeOff = 0, after = 0, afterOff = 0;
        int beforeTrips = 0, afterTrips = 0;
        // Prior level spawn centres on texture 3, among groups of houses (report ENG-41n).
        foreach (int cell in new[] { 2542, 13596, 10606, 6718, 10702, 22928, 10861, 737 })
        {
            if (cell >= navigation.Graph.Cells.Count) return 1;
            IReadOnlyList<Vector3> vertices = navigation.Graph.Cells[cell].Vertices;
            Vector3 yard = vertices.Aggregate(Vector3.Zero, (sum, v) => sum + v) / vertices.Count;
            bool reachable = previous.Values.Any(list => list.Contains(yard));
            Console.WriteLine(FormattableString.Invariant($"courtyard cell={cell} xz=({yard.X:0},{yard.Z:0}) before={reachable} after={navigation.IsStreet(yard)}"));
            if (!reachable || navigation.IsStreet(yard)) return 1;
        }
        int lowered = 0, loweredNoRoute = 0, trips = 0, offDestinations = 0, offWalkPoints = 0, noRoute = 0, noPoint = 0;
        var samples = new List<string>();
        foreach (StreetRegion region in map.Regions)
        {
            if (region.Spots.Count == 0 || previous[region.Index].Count == 0) return 1;
            int regionOff = 0;
            for (int seed = 0; seed < walkSeeds; seed++)
            {
                var random = new Random(seed * 31 + region.Index);
                List<Vector3> spots = previous[region.Index];
                Vector3 here = spots[random.Next(spots.Count)];
                for (int leg = 0; leg < 3; leg++)
                {
                    if (oldNavigation.RandomPoint(here, 4000, random, streetOnly: true) is not { } goal) break;
                    IReadOnlyList<Vector3> route = oldNavigation.FindPath(here, goal);
                    if (route.Count == 0) break;
                    Measure(here, route, ref before, ref beforeOff);
                    beforeTrips++;
                    here = goal;
                }
            }
            for (int seed = 0; seed < seeds; seed++)
            {
                var random = new Random(seed * 31 + region.Index);
                Vector3 here = region.Spots[random.Next(region.Spots.Count)];
                // The host stands a walker on the collision floor, up to a metre and a half under the walk polygon on ramps and stairs
                // (a citizen at the foot of the Kains' steps was 1.1 m under it): that must not take it off the street.
                if (!map.IsPaved(here) || !navigation.IsStreet(here)) { offDestinations++; regionOff++; Note("spawn", region.Index, here, here, here); }
                if (!navigation.IsStreet(here - Vector3.UnitY * 110)) lowered++;
                for (int leg = 0; leg < 3; leg++)
                {
                    Vector3? goal = navigation.RandomPoint(here, 4000, random, streetOnly: true);
                    if (goal == null) { noPoint++; break; }
                    trips++;
                    if (!navigation.IsStreet(goal.Value - Vector3.UnitY * 110)) lowered++;
                    if (!map.IsPaved(goal.Value) || !navigation.IsStreet(goal.Value)) { offDestinations++; regionOff++; Note($"destination raw={navigation.IsStreet(goal.Value)} y={goal.Value.Y:0}", region.Index, here, goal.Value, goal.Value); }
                    if (seed >= walkSeeds) { here = goal.Value; continue; }
                    IReadOnlyList<Vector3> route = navigation.FindPath(here, goal.Value);
                    if (route.Count == 0) { noRoute++; break; }
                    if (navigation.FindPath(here - Vector3.UnitY * 110, goal.Value).Count == 0) loweredNoRoute++;
                    Measure(here, route, ref after, ref afterOff);
                    afterTrips++;
                    Vector3 prev = here;
                    foreach (Vector3 point in route)
                    {
                        float length = MathF.Max(Vector3.Distance(prev with { Y = 0 }, point with { Y = 0 }), 1);
                        for (float along = 0; along <= length; along += 20)
                        {
                            Vector3 at = Vector3.Lerp(prev, point, along / length);
                            if (navigation.IsStreet(at)) continue;
                            offWalkPoints++;
                            regionOff++;
                            Note("walk", region.Index, prev, point, at);
                            along = length;
                        }
                        prev = point;
                    }
                    here = goal.Value;
                }
            }
            Console.WriteLine($"walk_sweep region={region.Index} off={regionOff}");
        }
        Console.WriteLine($"walk_sweep seeds={seeds} trips={trips} off_destinations={offDestinations} off_walk_points={offWalkPoints} lowered_not_street={lowered} lowered_no_route={loweredNoRoute} no_route={noRoute} no_point={noPoint}");
        foreach (string sample in samples) Console.WriteLine($"   {sample}");
        Console.WriteLine(FormattableString.Invariant($"route_length before_trips={beforeTrips} unpaved_m={beforeOff / 100:F2}/{before / 100:F2} ({100 * beforeOff / before:F4}%) after_trips={afterTrips} unpaved_m={afterOff / 100:F2}/{after / 100:F2} ({100 * afterOff / after:F4}%)"));
        return offDestinations + offWalkPoints + noRoute + noPoint == 0 && after > 0 && afterOff == 0 && beforeTrips == afterTrips ? 0 : 1;

        void Measure(Vector3 start, IReadOnlyList<Vector3> route, ref double total, ref double off)
        {
            foreach (Vector3 end in route)
            {
                float length = ((end - start) with { Y = 0 }).Length();
                int count = Math.Max(1, (int)MathF.Ceiling(length / 10));
                for (int i = 0; i < count; i++)
                    if (!map.IsPaved(Vector3.Lerp(start, end, (i + 0.5f) / count))) off += length / count;
                total += length;
                start = end;
            }
        }

        void Note(string kind, int region, Vector3 a, Vector3 b, Vector3 at)
        {
            if (samples.Count < 12)
                samples.Add(string.Create(CultureInfo.InvariantCulture, $"{kind} region={region} leg=({a.X:0},{a.Z:0})->({b.X:0},{b.Z:0}) off=({at.X:0},{at.Z:0})"));
        }
    }

    internal static int Run(string directory)
    {
#if IMPORTED_SCENE
        WorldScript script = Generated.ImportedScene.World ?? throw new InvalidOperationException("Import world start first.");
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var strings = VfsArchive.Open(Path.Combine(directory, "Strings.vfs"), useCp1251: true);
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        using var soundArchive = VfsArchive.Open(Path.Combine(directory, "Sounds.vfs"), useCp1251: true);
        var sounds = new SoundResolver(soundArchive, []);
        var reader = new SceneReader(scenes, actors);
        var host = new ScriptHost(GameClock.NewGame(), _ => { }, MainStringsReader.Read(strings));
        var world = new WorldStart(WorldReader.Read(worlds, scenes, script.Path), key => reader.Read(key).Points, _ => { });
        var quests = new QuestWorld(world, host, Generated.ImportedScene.Quests,
            extras => SceneObjectReader.ReadCharacter(actors, "x", extras).Script,
            () => reader.Read("city_danko.osc").Points, _ => { });
        world.Quests = quests;
        PlayerState player = PlayerState.FromExtras(ExtrasText("player_danko.xml"));
        world.Inventory = new Inventory(ItemCatalog.Read(worlds), player, player.StartingItems);
        var clips = new Dictionary<string, IReadOnlyCollection<string>?>(StringComparer.OrdinalIgnoreCase);
        quests.ClipsOf = actor => clips.TryGetValue(actor.Name, out var known) ? known : clips[actor.Name] = ReadClips(actor.Name);
        host.Run(script.Create(host, world));

        SceneNavigation navigation = SceneNavigation.Read(scenes, "city_danko.osc") ?? throw new InvalidOperationException("No walk graph.");
        StreetMap map = StreetMap.Read(scenes, actors, "city_danko.osc", quests.OutdoorPoints, navigation.Graph);
        Console.WriteLine($"locators total={quests.OutdoorPoints.Count} residents={quests.OutdoorPoints.Count(p => p.Name.StartsWith("pt_man", StringComparison.OrdinalIgnoreCase) || p.Name.StartsWith("pt_woman", StringComparison.OrdinalIgnoreCase))} region={quests.OutdoorPoints.Count(p => p.Name.StartsWith("pt_region", StringComparison.OrdinalIgnoreCase))}");
        quests.Navigation = navigation;
        quests.Streets = map;
        world.PlayerScene = WorldStart.OutdoorScene;
        int failures = 0;
        // ENG-41m: every spawn spot, and the randomly picked destinations of many seeds, must lie on the street.
        foreach (StreetRegion region in map.Regions)
        {
            int off = region.Spots.Count(spot => !map.IsPaved(spot) || !navigation.IsStreet(spot));
            Console.WriteLine($"spot_check region={region.Index} spots={region.Spots.Count} off_street={off}");
            foreach (Vector3 spot in region.Spots.Where(spot => !map.IsPaved(spot) || !navigation.IsStreet(spot)).Take(3))
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"   off_spot region={region.Index} at=({spot.X:0},{spot.Z:0})"));
            // ENG-168: nobody appears in the grounds of the Saburovs nor of Eva.
            int fenced = region.Spots.Count(spot => spot is { X: > 6400 and < 9600, Z: > 21500 and < 24300 } or { X: > -15700 and < -14700, Z: > -700 and < 300 });
            if (fenced != 0) Console.WriteLine($"   fenced_spots region={region.Index} count={fenced}");
            failures += off != 0 || fenced != 0 ? 1 : 0;
        }

        failures += WalkSweep(map, navigation);

        Console.WriteLine($"regions={map.Regions.Count} day={host.Clock.Day} time={host.Clock.TimeOfDay:HH:mm}");
        foreach (StreetRegion region in map.Regions)
        {
            int asked = world.Regions.GetValueOrDefault(region.Index)?.Sum(r => r.Count) ?? 0;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"region {region.Index} centre=({region.Center.X:0},{region.Center.Z:0}) radius={region.Radius:0} spots={region.Spots.Count} asked={asked}"));
            if (region.Radius <= 0 || region.Spots.Count == 0) failures++;
        }
        Console.WriteLine($"asked_total={world.Regions.Values.Sum(list => list.Sum(r => r.Count))} no_centre={string.Join(',', world.Regions.Keys.Where(k => map.Find(k) == null))}");

        // The player stands at each district centre in turn; the street fills in, a few citizens per step.
        var spawned = new HashSet<int>();
        var walked = new HashSet<int>();
        var start = new Dictionary<int, Vector3>();
        int peak = 0;
        // ENG-41h: every destination a street citizen picks and every crossing of its route must lie on the street.
        var paths = new Dictionary<int, (Vector3 Goal, Queue<Vector3> Points)>();
        int destinations = 0, yardDestinations = 0, yardCrossings = 0, kainDestinations = 0;
        var yardSamples = new List<string>();
        var talked = new Dictionary<string, TalkResult>(StringComparer.Ordinal);
        foreach (StreetRegion visit in map.Regions)
        {
            quests.PlayerPosition = visit.Center;
            for (int i = 0; i < 240; i++)
            {
                quests.Advance(Step);
                foreach (QuestActor actor in quests.StreetActors.ToArray())
                {
                    if (spawned.Add(actor.Handle))
                    {
                        start[actor.Handle] = actor.Position!.Value;
                        if (!navigation.IsStreet(start[actor.Handle]) || !map.IsPaved(start[actor.Handle])) failures++;
                    }
                    if (actor.MovementTarget is { } goal && actor.Position is { } from &&
                        (!paths.TryGetValue(actor.Handle, out var trip) || trip.Points.Count == 0 || trip.Goal != goal))
                    {
                        destinations++;
                        bool yard = !map.IsPaved(goal) || !navigation.IsStreet(goal);
                        var path = new Queue<Vector3>(navigation.FindPath(from, goal));
                        paths[actor.Handle] = (goal, path);
                        if (path.Count == 0) failures++;
                        int crossings = path.Count(point => !navigation.IsStreet(point));
                        yardDestinations += yard ? 1 : 0;
                        // The pocket of the Kains' grounds (houses, fences and three gates), by the extent of its walk polygons.
                        if (yard && goal.X is > -21500 and < -15424 && goal.Z is > 5775 and < 11831) kainDestinations++;
                        yardCrossings += crossings;
                        if ((yard || crossings > 0) && yardSamples.Count < 8)
                            yardSamples.Add(string.Create(CultureInfo.InvariantCulture, $"{actor.Name} region={actor.Region} from=({from.X:0},{from.Z:0}) to=({goal.X:0},{goal.Z:0}) yard_destination={yard} yard_crossings={crossings}"));
                    }
                    float remaining = WalkSpeed * (float)Step;
                    while (remaining > 0 && actor.MovementTarget != null && actor.Position is { } at &&
                        paths[actor.Handle].Points.TryPeek(out Vector3 target))
                    {
                        Vector3 toward = target - at;
                        float length = (toward with { Y = 0 }).Length();
                        Vector3 next = length <= remaining ? paths[actor.Handle].Points.Dequeue() : at + toward * (remaining / length);
                        actor.UpdatePose(next, Vector3.Normalize(toward with { Y = 0 } + Vector3.UnitX * 0.0001f));
                        remaining -= length;
                    }
                    if (start.TryGetValue(actor.Handle, out Vector3 origin) && Vector3.Distance(origin, actor.Position!.Value) > 300) walked.Add(actor.Handle);
                }
                peak = Math.Max(peak, quests.StreetActors.Count());
            }
            foreach (QuestActor actor in quests.StreetActors.ToArray())
                if (actor.ScriptName != null && !talked.ContainsKey(actor.ScriptName) && !actor.IsRemoved) talked[actor.ScriptName] = Talk(actor);
            Console.WriteLine($"visit region={visit.Index} live={quests.StreetActors.Count()} spawned={spawned.Count} walked={walked.Count}");
        }
        foreach ((string name, TalkResult result) in talked.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            Console.WriteLine($"talk {name} opened={result.Opened} message={result.MessageId} replies={result.Replies} requests={result.Requests} sounds={result.Sounds} resumed={result.Resumed} death_sounds={result.Files}");
        foreach ((string key, int message) in Opening)
        {
            if (!talked.TryGetValue(key, out TalkResult? result)) continue;
            bool good = result.Opened && result.MessageId == message && result.Text.Length > 0 && result.Sounds == 0 && result.Resumed && result.Files > 0;
            Console.WriteLine($"talk_check {key} message={message} ok={good} text={System.Text.Json.JsonSerializer.Serialize(result.Text)}");
            if (!good) failures++;
        }
        // The scripts' own message, from their bytes, for the citizens that spawn at day 1: at least three must have been talked to.
        if (Opening.Keys.Count(talked.ContainsKey) < 3) failures++;
        if (!talked.TryGetValue("citizen_alkash.bin", out TalkResult? drunk) || drunk.Replies != 3 ||
            quests.Requests.Any(line => line.StartsWith("pers_alkash: script stopped", StringComparison.Ordinal))) failures++;
        foreach (var group in quests.StreetActors.GroupBy(a => a.ScriptName).OrderBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine($"live {group.Key} x{group.Count()} walking={group.Count(a => walked.Contains(a.Handle))}");
        var stops = quests.Requests.Where(line => line.Contains("script stopped", StringComparison.Ordinal))
            .Select(line => line[(line.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim()).GroupBy(line => line).OrderByDescending(g => g.Count());
        foreach (var stop in stops.Take(20)) Console.WriteLine($"stopped x{stop.Count()} {stop.Key}");
        // No street citizen asked for a sound or speech while it walked and talked (a request it makes would be recorded or unknown).
        if (quests.UnknownNatives.Keys.Any(key => key.Contains("Sound", StringComparison.Ordinal) || key.Contains("Speak", StringComparison.Ordinal))) failures++;
        foreach (var unknown in quests.UnknownNatives) Console.WriteLine($"unknown_native {unknown.Key} count={unknown.Value}");
        foreach (var kind in quests.Requests.GroupBy(r => r.Split(' ')[0]).OrderByDescending(g => g.Count()).Take(6)) Console.WriteLine($"requests {kind.Key} x{kind.Count()}");
        Console.WriteLine($"street_bounds destinations={destinations} yard_destinations={yardDestinations} yard_crossings={yardCrossings} kain_ground_destinations={kainDestinations}");
        foreach (string sample in yardSamples) Console.WriteLine($"   yard {sample}");
        // ENG-41m: the two places characters-check found citizens off the street. They stood at the foot of the steps, on the collision
        // floor 1.1 m under the walk polygon (y 1384 against 1431 to 1494), and were neither street nor able to find a route.
        foreach (Vector3 foot in new[] { new Vector3(-19471, 1384, 5438), new Vector3(-19493, 1384, 5653) })
            if (!navigation.IsStreet(foot) || navigation.FindPath(foot, new Vector3(-19835, 1494, 5456)).Count == 0) failures++;
        // The Kains' yards (one point in front of each house) are not street; a point of the street outside their fence is.
        foreach (Vector3 yard in new[] { new Vector3(-20000, 1431, 8800), new Vector3(-18500, 1431, 10000), new Vector3(-18500, 1431, 7500) })
            if (navigation.IsStreet(yard)) failures++;
        if (!navigation.IsStreet(new Vector3(-17500, 1431, 5400))) failures++;
        if (destinations == 0 || yardDestinations != 0 || yardCrossings != 0) failures++;
        Console.WriteLine($"street summary peak={peak} spawned={spawned.Count} walked={walked.Count} cap={QuestWorld.MaxStreetActors} requests={quests.Requests.Count}");
        if (spawned.Count == 0 || walked.Count == 0 || peak > QuestWorld.MaxStreetActors) failures++;
        // ENG-41s: a street citizen that senses the player looks at his eyes while he is near and lets go after the script's five seconds
        // once he is away. Include the reputation check in woman and wasted_girl (ENG-41v).
        var checkedLooks = new HashSet<string>(StringComparer.Ordinal);
        foreach (StreetRegion visit in map.Regions)
        {
            quests.PlayerPosition = visit.Center;
            for (int i = 0; i < 40; i++) quests.Advance(Step);
            // Moving the player between probes can unload the very actors being measured. Keep this population
            // fixed while the scripts run, and let any previous look and its ten-second cooldown expire.
            quests.Streets = null;
            foreach (QuestActor actor in quests.StreetActors.Where(a => a.SensesPlayer).ToArray())
            {
                if (actor.ScriptName == null || !checkedLooks.Add(actor.ScriptName)) continue;
                Vector3 away = actor.Position!.Value + new Vector3(8000, 0, 0);
                quests.PlayerPosition = away;
                for (int i = 0; i < 68; i++) quests.Advance(Step);
                if (actor.Look != null) failures++;
                quests.PlayerPosition = actor.Position.Value + new Vector3(300, 0, 0);
                for (int i = 0; i < 12 && actor.Look == null; i++) quests.Advance(Step);
                ActorLook? look = actor.Look;
                bool looks = look != null && look.Target == world.FindActor("player") && look.Offset.Y > 0 && look.Offset.X == 0 && look.Offset.Z == 0;
                quests.PlayerPosition = away;
                for (int i = 0; i < 60 && actor.Look != null; i++) quests.Advance(Step);
                bool released = actor.Look == null;
                Console.WriteLine($"look_check {actor.Name} script={actor.ScriptName} looks={looks} eyes={look?.Offset.Y:0} released={released}");
                if (actor.IsRemoved || !looks || !released) failures++;
            }
            quests.Streets = map;
            if (Opening.Keys.All(checkedLooks.Contains)) break;
        }
        if (!checkedLooks.Contains("citizen_woman.bin") || !checkedLooks.Contains("citizen_wasted_girl.bin")) failures++;
        // The night population uses grabitel.bin. Only group 8 (corpse) has handler 0, with no dialogue.
        host.Advance(TimeSpan.FromHours(24.5) - host.Clock.Elapsed);
        StreetRegion? district = map.Regions.FirstOrDefault(r => world.Regions.TryGetValue(r.Index, out var requests) &&
            requests.Any(request => request.Name == "pers_grabitel" && request.Count > 0));
        if (district == null)
        {
            Console.WriteLine("night_check missing pers_grabitel in the region table");
            return 1;
        }
        quests.PlayerPosition = district.Center;
        for (int i = 0; i < 40; i++) quests.Advance(Step);
        QuestActor? robber = quests.StreetActors.FirstOrDefault(actor => actor.ScriptName == "grabitel.bin");
        bool used = robber != null && quests.Use(robber.Handle, world.FindActor("player"));
        quests.Advance(1);
        string? stopReason = quests.Requests.FirstOrDefault(line => line.StartsWith("pers_grabitel: script stopped", StringComparison.Ordinal));
        Console.WriteLine($"night_check day={host.Clock.Day} actor={robber?.Name} walking={robber?.MovementTarget != null} used={used} dialogue={quests.Dialogue.IsOpen} stopped={stopReason != null}");
        if (stopReason != null) Console.WriteLine(stopReason);
        if (robber?.MovementTarget == null || used || quests.Dialogue.IsOpen || stopReason != null) failures++;
        return failures == 0 ? 0 : 1;

        // Uses one citizen like the use key: opens the dialogue (or not), answers the last reply until it ends, then lets the script go
        // on and checks that it walks again. Counts the sound requests of the whole exchange.
        // Finish the current trip first. Godot checks using a citizen mid-walk.
        TalkResult Talk(QuestActor actor)
        {
            for (int i = 0; i < 400 && actor.MovementTarget == null; i++) quests.Advance(Step);
            if (actor.MovementTarget is { } goal)
            {
                actor.UpdatePose(goal, Vector3.UnitX);
                quests.Advance(Step);
            }
            int before = quests.Requests.Count;
            bool used = quests.Use(actor.Handle, world.FindActor("player"));
            bool opened = quests.Dialogue.IsOpen;
            int message = quests.Dialogue.MessageId, replies = quests.Dialogue.Replies.Count;
            string text = opened ? quests.Dialogue.Message : "";
            // On day 1 the <= 6 branch offers 536638. Equality alone would offer 536644 instead.
            if (actor.ScriptName == "citizen_alkash.bin" && quests.Dialogue.Replies is not [{ TextId: 536638 }, ..]) failures++;
            for (int turns = 0; quests.Dialogue.IsOpen && turns < 50; turns++) quests.Dialogue.Choose(quests.Dialogue.Replies.Count - 1);
            bool moved = false;
            for (int i = 0; i < 160 && !moved; i++)
            {
                quests.Advance(Step);
                if (actor.MovementTarget is { } target)
                {
                    moved = true;
                    actor.UpdatePose(target, Vector3.UnitX);
                }
            }
            // Only this citizen's own requests count; other actors (the bull's sound queries) share the log, as in NpcTalkCheck.
            int sounds = quests.Requests.Skip(before).Where(line => line.StartsWith($"{actor.Name}:", StringComparison.Ordinal))
                .Count(line => line.Contains("Sound", StringComparison.Ordinal) || line.Contains("Music", StringComparison.Ordinal) || line.Contains("Speak", StringComparison.Ordinal));
            foreach (string line in quests.Requests.Skip(before).Where(l => l.Contains("script stopped", StringComparison.Ordinal))) Console.WriteLine($"   {line}");
            return new TalkResult(used && opened, message, replies, text, quests.Requests.Count - before, sounds, moved || !opened, DeathSounds(actor));
        }

        // The sound files the citizen's own Extras name for its death (Sounds3D of the common Extras), resolved in Sounds.vfs.
        int DeathSounds(QuestActor actor)
        {
            if (actor.Extras == null) return 0;
            string? common = Combat.CommonFile(ExtrasText(actor.Extras));
            if (common == null) return 0;
            int count = 0;
            foreach (System.Xml.Linq.XElement tag in System.Xml.Linq.XElement.Parse(ExtrasText(common)).Elements("Sounds3D").SelectMany(group => group.Elements())
                .Where(e => e.Name != "reference" && e.Value.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)))
            {
                if (sounds.Resolve(Path.GetFileNameWithoutExtension(tag.Value)) is null) return 0;
                count++;
            }
            return count;
        }

        string ExtrasText(string name)
        {
            VfsEntry entry = actors.GetEntry(name);
            byte[] bytes = new byte[entry.Size];
            actors.ReadPrefix(entry.Path, bytes);
            return System.Text.Encoding.UTF8.GetString(bytes);
        }

        IReadOnlyCollection<string>? ReadClips(string name)
        {
            try
            {
                VfsEntry entry = actors.GetEntry(name);
                byte[] bytes = new byte[entry.Size];
                actors.ReadPrefix(entry.Path, bytes);
                if (SceneActorParser.Parse(bytes).GeometryName is not { } key) return null;
                VfsEntry mesh = geometries.GetEntry(key);
                byte[] data = new byte[mesh.Size];
                geometries.ReadPrefix(mesh.Path, data);
                SkinnedMesh body = StaticMeshParser.ParseSkinned(data, mesh.Path, mesh.Offset);
                return [.. SkeletalMotion.ParseClips(data.AsSpan(data.Length - body.TrailingDataLength), body.Bones.Count, "all").Keys];
            }
            catch (Exception error) when (error is KeyNotFoundException or PathologicDataException)
            {
                return null;
            }
        }
#else
        Console.WriteLine("Import the world start first.");
        return 1;
#endif
    }
}
