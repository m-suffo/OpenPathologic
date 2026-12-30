using System.IO.Compression;
using System.Numerics;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

internal static class NavigationTests
{
    internal static void References()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("a.isc", "<Scene><reference filename='b.isc' node='Scene'/></Scene>"u8.ToArray()),
                ("b.isc", "<Scene><reference filename='a.isc' node='Scene'/><reference filename='bad.isc' node='Cache'/></Scene>"u8.ToArray()),
                ("start.isc", "<Scene><reference filename='bad.isc' node='Scene'/></Scene>"u8.ToArray()),
                ("bad.isc", "<Scene><PathFinding DataFile='../unsafe.pfd'/></Scene>"u8.ToArray()));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            if (SceneNavigation.Read(scenes, "a.isc") != null) throw new InvalidOperationException("Unexpected navigation.");
            try { SceneNavigation.Read(scenes, "start.isc"); }
            catch (MalformedDataException) { return; }
            throw new InvalidOperationException("Unsafe pathfinding reference accepted.");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void Corner()
    {
        var navigation = new SceneNavigation(new PathFindingData(
            [Square(0, 0, 0, [0]), Square(100, 0, 0, [1, 2]), Square(100, 0, 100, [3])],
            [
                new(new(100, 0, 0), new(100, 0, 100), 1, [new(2, 71)]),
                new(new(100, 0, 100), new(100, 0, 0), 0, []),
                new(new(100, 0, 100), new(200, 0, 100), 2, []),
                new(new(200, 0, 100), new(100, 0, 100), 1, [new(1, 71)])
            ]));
        var start = new Vector3(10, 5, 75);
        var goal = new Vector3(125, 0, 190);
        IReadOnlyList<Vector3> path = navigation.FindPath(start, goal);
        if (path.Count != 3 || path[0].X != 100 || path[0].Z >= 100 ||
            path[1].Z != 100 || path[1].X <= 100 || path[^1] != goal)
            throw new InvalidOperationException("Route cut across the missing square.");
    }

    internal static void Floors()
    {
        var navigation = new SceneNavigation(new PathFindingData([Square(0, 0, 0, []), Square(0, 300, 0, [])], []));
        var start = new Vector3(20, 300, 20);
        var end = new Vector3(90, 310, 90);
        if (navigation.FindPath(start, end).Single() != end ||
            navigation.FindPath(start, end with { Y = 0 }).Count != 0 ||
            navigation.FindPath(start, end with { X = 500 }).Count != 0)
            throw new InvalidOperationException("Unexpected movement between disconnected floors.");
    }

    // ENG-41h: a yard behind a gap narrower than the street width is not street, and a route between two street points avoids it.
    internal static void Streets()
    {
        // Street cells 0 and 1 (200 wide crossing), a yard 2 behind a 100 wide gate.
        var navigation = new SceneNavigation(Graph(
            [Block(0, 0, 0), Block(200, 0, 0), Block(400, 0, 0)],
            [(0, 1, new(200, 0, 0), new(200, 0, 200)), (1, 2, new(400, 0, 50), new(400, 0, 150))]));
        bool[] cells = StreetMap.StreetCells(navigation.Graph);
        if (!cells.SequenceEqual([true, true, false])) throw new InvalidOperationException($"Street cells: {string.Join(',', cells)}.");
        if (!navigation.IsStreet(new(100, 0, 100)) || !navigation.IsStreet(new(300, 0, 100)) || navigation.IsStreet(new(500, 0, 100)))
            throw new InvalidOperationException("IsStreet disagrees with the cells.");
        var random = new Random(7);
        for (int i = 0; i < 200; i++)
        {
            if (navigation.RandomPoint(new(300, 0, 100), 400, random, streetOnly: true) is not { } street || street.X > 400)
                throw new InvalidOperationException("A street point lies in the yard.");
        }
        bool inside = false;
        for (int i = 0; i < 200; i++) inside |= navigation.RandomPoint(new(300, 0, 100), 400, random)?.X > 400;
        if (!inside) throw new InvalidOperationException("The unrestricted point never reaches the yard.");
        if (navigation.FindPath(new(100, 0, 100), new(500, 0, 100)).Count == 0) throw new InvalidOperationException("The yard became unreachable.");

        // Cells 0 and 1 touch through a 100 wide gap, and also through cells 2 and 3 with wide crossings: the route takes the long way.
        var ring = new SceneNavigation(Graph(
            [Block(0, 0, 0), Block(200, 0, 0), Block(0, 0, 200), Block(200, 0, 200)],
            [(0, 1, new(200, 0, 50), new(200, 0, 150)), (0, 2, new(0, 0, 200), new(200, 0, 200)), (2, 3, new(200, 0, 200), new(200, 0, 400)),
             (3, 1, new(200, 0, 200), new(400, 0, 200))]));
        IReadOnlyList<Vector3> route = ring.FindPath(new(100, 0, 100), new(300, 0, 100));
        if (route.Count != 4 || route.Max(point => point.Z) <= 200) throw new InvalidOperationException("The route went through the narrow gap.");
        if (ring.FindPath(new(100, 0, 100), new(300, 0, 100), direct: true).Any(point => point.Z > 200))
            throw new InvalidOperationException("The direct route went around.");
    }

    // A street of forty wide cells, 80 m long.
    internal static void Fright()
    {
        var navigation = new SceneNavigation(Graph([.. Enumerable.Range(0, 40).Select(i => Block(i * 200, 0, 0))],
            [.. Enumerable.Range(1, 39).Select(i => (i - 1, i, new Vector3(i * 200, 0, 0), new Vector3(i * 200, 0, 200)))]));
        var host = new ScriptHost(GameClock.NewGame(), _ => { });
        var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace) { PlayerScene = WorldStart.OutdoorScene };
        var heard = new List<string>();
        int steps = 0;
        Func<ScriptHost, QuestNatives, QuestScript> citizen = (_, n) => new QuestScript(() =>
            {
                n.Call("SensePlayerOnly", [true]);
                n.Run(Live());
            }, EntryGroup: 3,
            Dispatch: (group, id, args) =>
            {
                if ((group, id) == (3, 42)) heard.Add($"{n.Actor.ScriptName} {args[1]}");
                return true;
            });
        var quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
        {
            ["citizen_woman.bin"] = citizen,
            ["citizen_worker.bin"] = citizen
        }, extras => extras, () => [], host.Trace)
        {
            Navigation = navigation,
            Streets = new StreetMap([new StreetRegion(0, new Vector3(3000, 0, 100), 1000, [new Vector3(3100, 0, 100)])]),
            PlayerPosition = new Vector3(2500, 0, 100)
        };
        world.Quests = quests;
        foreach (string script in new[] { "citizen_woman.bin", "citizen_worker.bin" })
            world.Method("SetRegionActorCount", WorldStart.OutdoorScene, [0, script, script, 1]);
        for (int i = 0; i < 5; i++) quests.Advance(0.1);
        QuestActor woman = quests.StreetActors.Single(actor => actor.ScriptName == "citizen_woman.bin");

        // A drawn weapon needs eyes, a shot this near does not.
        quests.Frighten(QuestWorld.WeaponDrawn, quests.PlayerPosition.Value);
        Require(!woman.IsFleeing, "She ran from a weapon she cannot see.");
        quests.Frighten(QuestWorld.PlayerShot, quests.PlayerPosition.Value);
        quests.Advance(0.1);
        int before = steps;
        quests.Advance(1);
        Require(woman.IsFleeing && !woman.CanUse && woman.MovementTarget is { X: > 4000 } && steps < before + 15, "The woman did not run away from the shot.");
        Require(heard.SequenceEqual(["citizen_worker.bin player_shot"]), "The man did not hear the shot.");

        // Leg after leg to the end of the street, and then back to her own business.
        for (int i = 0; i < 10 && woman.IsFleeing; i++)
        {
            if (woman.MovementTarget is { } goal) woman.UpdatePose(goal, Vector3.UnitX);
            woman.CancelMovement();
            quests.Advance(0.1);
        }
        Require(!woman.IsFleeing && woman.Position!.Value.X > 6500, $"She stopped at {woman.Position}.");
        before = steps;
        quests.Advance(1);
        Require(steps >= before + 15, "Her routine did not go on.");

        // Whoever comes near with a weapon out scares her too, if she sees it.
        quests.Advance(0.3);
        quests.CanSeePlayer = actor => actor == woman;
        quests.IsWeaponOut = () => true;
        quests.PlayerPosition = woman.Position!.Value + new Vector3(200, 0, 0);
        quests.Advance(0.3);
        Require(woman.IsFleeing && woman.MovementTarget!.Value.X < woman.Position!.Value.X, "She let an armed man come near.");

        IEnumerable<QuestWait> Live()
        {
            while (true)
            {
                steps++;
                yield return new QuestWait(0.1);
            }
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    // Six wide cells. The middle of the short row is grass, the other row is a continuous sidewalk.
    internal static void Pavement()
    {
        WalkCell[] blocks = [.. Enumerable.Range(0, 6).Select(i => Block(i % 3 * 200, 0, i / 3 * 200))];
        var navigation = new SceneNavigation(Graph(blocks,
            [(0, 1, new(200, 0, 0), new(200, 0, 200)), (1, 2, new(400, 0, 0), new(400, 0, 200)),
             (0, 3, new(0, 0, 200), new(200, 0, 200)), (3, 4, new(200, 0, 200), new(200, 0, 400)),
             (4, 5, new(400, 0, 200), new(400, 0, 400)), (5, 2, new(400, 0, 200), new(600, 0, 200))]));
        var start = new Vector3(100, 0, 100);
        var grass = new Vector3(300, 0, 100);
        var goal = new Vector3(500, 0, 100);
        if (!navigation.IsStreet(grass)) throw new InvalidOperationException("Expected a wide opening.");
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            TranspilerTests.Archive(folder, "Scenes.vfs",
                ("town.osc", "<Scene><Land>ground</Land></Scene>"u8.ToArray()),
                ("split.osc", "<Scene><Land>split</Land></Scene>"u8.ToArray()));
            TranspilerTests.Archive(folder, "Actors.vfs", ("ground", Land(false)), ("split", Land(true)));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            using var actors = VfsArchive.Open(Path.Combine(folder.FullName, "Actors.vfs"));
            var host = new ScriptHost(GameClock.NewGame(), _ => { });
            var world = new WorldStart(new WorldDefinition("w.bin", new Dictionary<string, string>()), _ => [], host.Trace);
            var quests = new QuestWorld(world, host, new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>(),
                _ => null, () => [], host.Trace)
            {
                Streets = StreetMap.Read(scenes, actors, "town.osc", [], navigation.Graph),
                Navigation = navigation
            };
            if (navigation.IsStreet(grass) || !navigation.IsStreet(start) || !navigation.IsStreet(goal))
                throw new InvalidOperationException("Unexpected pavement mask.");
            var random = new Random(3);
            for (int i = 0; i < 100; i++)
                if (navigation.RandomPoint(start, 600, random, streetOnly: true) is not { } target ||
                    !quests.Streets.IsPaved(target) || target == start)
                    throw new InvalidOperationException("Invalid street destination.");
            if (navigation.FindPath(start, goal).Count != 5 || navigation.FindPath(start, grass).Count == 0)
                throw new InvalidOperationException("Expected the paved detour and an unrestricted route into the yard.");

            // A second grass cell cuts the sidewalk. A quest can still cross it, a wander goal stays on this side.
            quests.Streets = StreetMap.Read(scenes, actors, "split.osc", [], navigation.Graph);
            if (navigation.FindPath(start, goal).Count == 0 || navigation.RandomPoint(start, 150, random, streetOnly: true) != null)
                throw new InvalidOperationException("Unexpected routing across separated pavement.");
            for (int i = 0; i < 100; i++)
                if (navigation.RandomPoint(start, 600, random, streetOnly: true) != new Vector3(100, 0, 300))
                    throw new InvalidOperationException("A wander goal would force a walk over grass.");
        }
        finally { folder.Delete(recursive: true); }

        byte[] Land(bool split)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(new ZLibStream(stream, CompressionMode.Compress, leaveOpen: true)))
            {
                writer.Write(blocks.Length * 4);
                foreach (Vector3 v in blocks.SelectMany(c => c.Vertices))
                {
                    writer.Write(v.X);
                    writer.Write(v.Y);
                    writer.Write(v.Z);
                }
                writer.Write(blocks.Length * 2);
                for (int i = 0; i < blocks.Length; i++)
                {
                    for (int j = 1; j <= 2; j++)
                    {
                        writer.Write((ushort)(4 * i));
                        writer.Write((ushort)(4 * i + j));
                        writer.Write((ushort)(4 * i + j + 1));
                        writer.Write((byte)(i == 1 ? 3 : split && i == 4 ? 4 : 0));
                    }
                }
            }
            using var record = new MemoryStream();
            using var output = new BinaryWriter(record);
            output.Write("terrain.mesh");
            output.Write((int)stream.Length);
            output.Write(stream.ToArray());
            output.Write(1);
            output.Write((byte)0);
            return record.ToArray();
        }
    }

    private static WalkCell Block(float x, float y, float z) =>
        new([new(x, y, z), new(x + 200, y, z), new(x + 200, y, z + 200), new(x, y, z + 200)], []);

    // Each crossing (from, to, a, b) is two portals: 2k into cell "to" (an exit of "from") and 2k+1 back, with onward links to the
    // other exits of the cell it enters.
    private static PathFindingData Graph(WalkCell[] blocks, (int From, int To, Vector3 A, Vector3 B)[] crossings)
    {
        var exits = blocks.Select(_ => new List<int>()).ToArray();
        for (int k = 0; k < crossings.Length; k++)
        {
            exits[crossings[k].From].Add(2 * k);
            exits[crossings[k].To].Add(2 * k + 1);
        }
        var portals = new List<WalkPortal>();
        for (int k = 0; k < crossings.Length; k++)
        {
            (int from, int to, Vector3 a, Vector3 b) = crossings[k];
            portals.Add(new WalkPortal(a, b, to, Links(2 * k, to, a, b)));
            portals.Add(new WalkPortal(b, a, from, Links(2 * k + 1, from, a, b)));
        }
        return new PathFindingData([.. blocks.Select((block, i) => new WalkCell(block.Vertices, exits[i]))], portals);

        List<WalkLink> Links(int portal, int cell, Vector3 a, Vector3 b) =>
            [.. exits[cell].Where(exit => exit != (portal ^ 1)).Select(exit => new WalkLink(exit, 1 + Vector3.Distance((a + b) / 2, Middle(crossings[exit / 2]))))];

        static Vector3 Middle((int From, int To, Vector3 A, Vector3 B) crossing) => (crossing.A + crossing.B) / 2;
    }

    private static WalkCell Square(float x, float y, float z, int[] exits) =>
        new([new(x, y, z), new(x + 100, y, z), new(x + 100, y, z + 100), new(x, y, z + 100)], exits);
}
