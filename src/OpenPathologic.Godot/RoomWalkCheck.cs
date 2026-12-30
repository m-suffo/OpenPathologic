using Godot;

namespace OpenPathologic.Godot;

internal static class RoomWalkCheck
{
    internal static async Task CheckForward(RoomPlayer player)
    {
        Vector3 start = player.Position;
        int ticks = Engine.PhysicsTicksPerSecond / 2;
        for (int i = 0; i < ticks; i++)
        {
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(Vector2.Up, (float)player.GetPhysicsProcessDeltaTime());
            if (!player.IsOnFloor()) throw new InvalidOperationException("Lost the floor walking forward.");
        }
        float distance = (player.Position - start).Dot(-player.Basis.Z);
        GD.Print($"ticks={ticks} grounded={ticks} forward_m={distance} end={player.Position}");
        if (distance < 0.01f) throw new InvalidOperationException("Could not move forward from the start.");
    }

    internal static async Task CheckRoomDoor(RoomPlayer player, RoomDoor door)
    {
        // The room-side swing uses the -95 degree file stop, reflected about Y.
        var hinge = new Vector3(-1.525889f, 3.700463f, 0.314427f);
        Vector3 localHinge = door.Transform.Inverse() * hinge;
        // Return from the table along the previous leg, then cross the rug toward the door.
        Vector3 center = door.Bounds.GetCenter();
        player.Rotation = Vector3.Zero;
        await Approach(Vector3.Back, center.Z + 0.32f);
        await Approach(Vector3.Right, center.X);
        GD.Print($"door_approach_feet={player.Position}");
        await CheckDoorTraversal(player, door);
        if (!door.Basis.IsEqualApprox(new Basis(Vector3.Up, Mathf.DegToRad(95))) ||
            (door.Transform * localHinge).DistanceTo(hinge) > 0.0001f)
            throw new InvalidOperationException("Unexpected room door hinge or travel limit.");
        await RoomStairCheck.CheckSpiral(player);

        async Task Approach(Vector3 direction, float targetMeters)
        {
            var input = new Vector2(direction.X, direction.Z);
            for (int i = 0; i < Engine.PhysicsTicksPerSecond * 3 && player.Position.Dot(direction) < targetMeters; i++)
            {
                await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(input, (float)player.GetPhysicsProcessDeltaTime());
                if (!player.IsOnFloor()) throw new InvalidOperationException("Lost the floor approaching the door.");
            }
            if (Math.Abs(player.Position.Dot(direction) - targetMeters) > 0.04f)
                throw new InvalidOperationException("Could not reach the door from the table.");
        }
    }

    internal static async Task CheckDoor(RoomPlayer player, RoomDoor door)
    {
        await RoomStairCheck.CheckSynthetic(player);
        await CheckDoorTraversal(player, door);
    }

    private static async Task CheckDoorTraversal(RoomPlayer player, RoomDoor door)
    {
        Aabb closed = door.Bounds;
        player.Rotation = Vector3.Up * Mathf.Pi;
        if (player.TryUseDoor()) throw new InvalidOperationException("Used a door behind the camera.");
        player.Rotation = Vector3.Zero;
        int ticks = Engine.PhysicsTicksPerSecond;
        for (int i = 0; i < ticks; i++)
        {
            await Step(Vector2.Up);
            if (player.Position.Z < closed.End.Z) throw new InvalidOperationException("Walked through a closed door.");
        }
        float clearance = player.Position.Z - closed.End.Z;
        GD.Print($"door_closed_feet={player.Position} clearance_m={clearance}");
        if (!player.IsOnWall() || !player.IsOnFloor() || Math.Abs(clearance - RoomPlayer.RadiusMeters) > 0.01f ||
            !player.TryUseDoor())
            throw new InvalidOperationException("Expected contact and a successful door interaction.");
        for (int i = 0; i < ticks; i++)
            await Step(Vector2.Zero);
        // Both test leaves swing across X. Probe the open leaf away from the
        // hinge so disabling collision cannot masquerade as a successful swing.
        Vector3 center = door.Bounds.GetCenter();
        using var ray = PhysicsRayQueryParameters3D.Create(center + Vector3.Right * 0.15f,
            center + Vector3.Left * 0.15f, RoomGeometry.DoorLayer);
        using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
        if (hit.Count == 0 || hit["collider"].AsGodotObject() != door ||
            Math.Abs(hit["position"].AsVector3().X - center.X - closed.Size.Z / 2) > 0.001f)
            throw new InvalidOperationException("Missing collision at the open door face.");
        for (int i = 0; i < ticks && player.Position.Z > closed.Position.Z - RoomPlayer.RadiusMeters; i++)
            await Step(Vector2.Up);
        float crossing = closed.Position.Z - player.Position.Z;
        GD.Print($"door_open_feet={player.Position} crossed_m={crossing} door_open={door.Transform}");
        if (crossing < RoomPlayer.RadiusMeters || player.Position.Y < closed.Position.Y - 0.2f || player.IsOnWall())
            throw new InvalidOperationException("Player did not clear the open doorway.");

        async Task Step(Vector2 input)
        {
            await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
            player.Walk(input, (float)player.GetPhysicsProcessDeltaTime());
        }
    }

    internal static async Task Run(RoomPlayer player)
    {
        // In the Bachelor room +Z leads to the wall behind the marker, -Z to the table.
        await WalkUntilBlocked(Vector3.Back);
        await WalkUntilBlocked(Vector3.Forward);

        async Task WalkUntilBlocked(Vector3 direction)
        {
            Vector3 start = player.Position;
            Vector3 origin = start + Vector3.Up * 0.8f;
            using var ray = PhysicsRayQueryParameters3D.Create(origin, origin + direction * 5, RoomGeometry.SolidLayers);
            using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
            if (hit.Count == 0) throw new InvalidOperationException("Expected an obstacle along the test path.");
            float distance = origin.DistanceTo(hit["position"].AsVector3());
            Vector3 local = player.Basis.Inverse() * direction;
            var input = new Vector2(local.X, local.Z);
            float minimumHeight = start.Y;
            int groundedTicks = 0, wallTicks = 0;
            Vector3 stop = start;
            float maximumDrift = 0;
            int ticks = Engine.PhysicsTicksPerSecond * 3;
            int stopTicks = Engine.PhysicsTicksPerSecond / 2;
            for (int i = 0; i < ticks; i++)
            {
                await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(input, (float)player.GetPhysicsProcessDeltaTime());
                minimumHeight = Math.Min(minimumHeight, player.Position.Y);
                if (player.IsOnFloor()) groundedTicks++;
                if (i < ticks - stopTicks) continue;
                if (i == ticks - stopTicks) stop = player.Position;
                if (player.IsOnWall()) wallTicks++;
                maximumDrift = Math.Max(maximumDrift, stop.DistanceTo(player.Position));
            }
            float clearance = distance - (player.Position - start).Dot(direction);
            GD.Print($"ticks={ticks} grounded={groundedTicks} wall_ticks={wallTicks}/{stopTicks} drift_m={maximumDrift} " +
                $"start={start} end={player.Position} min_y={minimumHeight} " +
                $"obstacle_m={distance} clearance_m={clearance} floor={player.IsOnFloor()} wall={player.IsOnWall()}");
            // Allow the drop from the rug to parquet. Require sustained contact under input.
            if (minimumHeight < start.Y - 0.05f || !player.IsOnFloor() ||
                wallTicks != stopTicks || maximumDrift > 0.01f || start.DistanceTo(player.Position) < 0.25f ||
                Math.Abs(clearance - RoomPlayer.RadiusMeters) > 0.02f)
                throw new InvalidOperationException("Walk did not stop on the floor at the expected obstacle.");
        }
    }
}
