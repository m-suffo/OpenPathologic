using Godot;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Godot;

internal sealed partial class PolyhedronStairCheck : SceneTree
{
    public override async void _Initialize()
    {
        try
        {
            await ToSignal(this, SignalName.PhysicsFrame);
            var room = new Node3D();
            Root.AddChild(room);
            string[] args = OS.GetCmdlineUserArgs();
            bool run = args is [_, "--run"];
            string directory = run ? args[0] : args.Single();
            RoomBuilder.Build(room, directory, "mnogogrannik.isc");
            var start = new Transform3D(Basis.Identity, new Vector3(5, -12.85f, 1.34f));
            RoomPlayer player = RoomPlayer.Spawn(room, [], default, start);
            await Climb(player, run);
            room.QueueFree();
            await ToSignal(this, SignalName.PhysicsFrame);

            // Exercise each side of the scene boundary independently of story locks.
            foreach (string scene in new[] { "vagon_mishka_danko.isc", "vagon_army.isc" })
            {
                var wagon = new Node3D();
                Root.AddChild(wagon);
                var (locators, bounds) = RoomBuilder.Build(wagon, directory, scene);
                ScenePoint door = locators.Single(p => p.Name == "pt_door1");
                Vector3 entry = RoomGeometry.PositionMeters(door.Position);
                Vector3 inward = RoomGeometry.ConvertVector(door.Direction).Normalized();
                player = RoomPlayer.Spawn(wagon, locators, bounds, new Transform3D(Basis.Identity, entry));
                await Approach(player, entry + inward * 1.5f, run);
                await Approach(player, entry, run);
                wagon.QueueFree();
                await ToSignal(this, SignalName.PhysicsFrame);
            }

            // The last stair between blocks is also a plausible match in the exterior.
            var town = new Node3D();
            Root.AddChild(town);
            var collisions = new TownCollisions();
            var points = new List<ScenePoint>();
            TownBuilder.Build(town, directory, false, collisions, points);
            var bottom = new Vector3(-248.5f, 52.49f, -104.6f);
            collisions.Update(town, bottom);
            await ToSignal(this, SignalName.PhysicsFrame);
            player = RoomPlayer.Spawn(town, [], default, new Transform3D(Basis.Identity, bottom));
            await Approach(player, new(-256.65f, 57.74f, -106.48f), run);
            // The marker is in the recessed centre. A ray from marker height six metres
            // out starts below this platform and picks up a different storey.
            await Approach(player, new(-259, 57.07f, -106.4f), run);
            await Approach(player, new(-263.65f, 57.07f, -109.85f), run);
            await Approach(player, new(-265.41f, 55.05f, -113.06f), run);
            await CheckApproaches(town, collisions, points, player, run);
            Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(error);
            Quit(1);
        }
    }

    private static async Task CheckApproaches(Node3D town, TownCollisions collisions, List<ScenePoint> points,
        RoomPlayer player, bool run)
    {
        await WalkToDoor("pt_vagon_mishka@door1", 6, returnToStart: true);
        await WalkToDoor("pt_vagon_army@door1", 6, returnToStart: true);
        // Start on a 6 m circle like town-stairs-check. The ordinary 2 m turn is inside
        // or beyond a fence on these lanes. Lara's ramp faces sideways.
        await WalkToDoor("pt_house7_shop_up01@door1", 6);
        await WalkToDoor("pt_house7_shop_m02@door1", 5, offsetMeters: 0.45f);
        await WalkToDoor("pt_cot_lara@door1", 0.8f, -1);
        await WalkToDoor("pt_lc_house_2_02@door2", 1.25f);
        await WalkToDoor("pt_r3_house_2_02@door2", 1.25f);
        await WalkToDoor("pt_r4_house_2_04@door2", 1.25f);
        await WalkToDoor("pt_r6_house4_02@door3", 1.25f);
        await WalkToDoor("pt_r6_house4_02_i2@door4", 1.25f);
        await WalkToDoor("pt_house5_03@door1", 1.25f);

        async Task WalkToDoor(string name, float turnMeters, int side = 1, float offsetMeters = 0,
            bool returnToStart = false)
        {
            ScenePoint point = points.Single(p => p.Name == name);
            Vector3 marker = RoomGeometry.PositionMeters(point.Position);
            Vector3 outward = RoomGeometry.ConvertVector(point.Direction) with { Y = 0 };
            outward = outward.Normalized();
            Vector3 corner = marker + outward * turnMeters;
            Vector3 start = corner + outward.Cross(Vector3.Up) * (side * Mathf.Sqrt(36 - turnMeters * turnMeters));
            collisions.Update(town, start);
            await player.ToSignal(player.GetTree(), SignalName.PhysicsFrame);
            Vector3 ground = Ground(start);
            player.Position = ground + Vector3.Up * 0.05f;
            player.Velocity = Vector3.Zero;
            GD.Print($"approach={name} start={player.Position}");
            if (turnMeters < 6) await Approach(player, Ground(corner + outward.Cross(Vector3.Up) * offsetMeters), run);
            await Approach(player, Ground(marker), run, heightToleranceMeters: 0.1f);
            if (returnToStart) await Approach(player, ground, run);
        }

        Vector3 Ground(Vector3 position)
        {
            using var ray = PhysicsRayQueryParameters3D.Create(position + Vector3.Up * 0.15f,
                position + Vector3.Down * 3, RoomGeometry.SolidLayers);
            using var hit = town.GetWorld3D().DirectSpaceState.IntersectRay(ray);
            if (hit.Count == 0) throw new InvalidOperationException($"Missing floor at {position}.");
            return hit["position"].AsVector3();
        }
    }

    private static async Task Climb(RoomPlayer player, bool run)
    {
        // Follow the centre of each turn, then cross the large landings to the next flight.
        Vector3[] targets =
        [
            new(4.2f, -12.91f, 1.33f), new(1.1f, -11.15f, 1.28f), new(0.6f, -11.14f, 0.92f),
            new(-1.45f, -9.38f, -1.4f), new(-1.53f, -9.37f, -2.0f),
            new(-1.26f, -7.61f, -5.27f), new(-0.93f, -7.59f, -5.55f),
            new(1.35f, -5.83f, -7.65f), new(1.85f, -5.82f, -7.74f),
            new(4.9f, -4.06f, -8.04f), new(5.34f, -4.04f, -7.9f),
            new(8.12f, -2.29f, -6.54f), new(8.37f, -2.28f, -6.22f),
            new(10.15f, -0.53f, -3.66f), new(10.2f, -0.51f, -3.2f),
            new(10.28f, 1.24f, -0.1f), new(10.04f, 1.26f, 0.28f),
            new(8.0f, 3.04f, 3.55f), new(6, 3.04f, 4.6f), new(3, 3.04f, 4.6f),
            new(1.23f, 3.04f, 2.93f), new(-1.04f, 4.8f, 0.72f), new(-1.1f, 4.81f, 0.21f),
            new(-1.1f, 6.57f, -2.9f), new(-0.98f, 6.59f, -3.25f),
            new(0.05f, 8.34f, -6.1f), new(0.41f, 8.36f, -6.34f),
            new(3.7f, 10.13f, -8.5f), new(9, 10.13f, -9), new(12, 10.13f, -4),
            new(12, 10.13f, 1.5f), new(9.72f, 10.11f, 3.43f),
            new(7.31f, 11.87f, 5.45f), new(6.95f, 11.88f, 5.5f),
            new(3.83f, 13.64f, 5.98f), new(3.53f, 13.66f, 5.87f),
            new(0.55f, 15.41f, 4.86f), new(0.29f, 15.43f, 4.58f),
            new(-2.2f, 17.2f, 1.63f), new(-5.8f, 17.2f, -2.75f)
        ];
        foreach (Vector3 target in targets) await Approach(player, target, run);
    }

    private static async Task Approach(RoomPlayer player, Vector3 target, bool run, float heightToleranceMeters = 0.2f)
    {
        for (int tick = 0; ; tick++)
        {
            await player.ToSignal(player.GetTree(), SignalName.PhysicsFrame);
            Vector3 offset = target - player.Position;
            var input = new Vector2(offset.X, offset.Z);
            if (input.Length() < 0.1f && player.IsOnFloor() && Math.Abs(offset.Y) < heightToleranceMeters) break;
            if (tick >= Engine.PhysicsTicksPerSecond * 5)
                throw new InvalidOperationException($"Stuck at {player.Position} approaching {target}.");
            player.Walk(input, (float)player.GetPhysicsProcessDeltaTime(), run);
        }
        GD.Print($"stair_target={target} feet={player.Position}");
    }
}
