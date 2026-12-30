using Godot;

namespace OpenPathologic.Godot;

internal static class RoomStairCheck
{
    internal static async Task CheckSynthetic(RoomPlayer player)
    {
        Transform3D start = player.Transform;
        Vector3 velocity = player.Velocity;
        var stairs = new StaticBody3D { Position = Vector3.Right * 20, CollisionLayer = RoomGeometry.ObjectLayer };
        // A thin lip, two ordinary stairs, the food shop step and a blocking high riser.
        float[] rises = [0, 0.133f, 0.167f, 0.167f, 0.275f, 0.30f];
        float height = 0;
        for (int i = 0; i < rises.Length; i++)
        {
            height += rises[i];
            float thickness = i == 1 ? 0.005f : 1;
            stairs.AddChild(new CollisionShape3D
            {
                Shape = new BoxShape3D { Size = new Vector3(2, thickness, 0.6f) },
                Position = new Vector3(0, height - thickness / 2, -i * 0.6f)
            });
        }
        player.GetParent().AddChild(stairs);
        player.Position = stairs.Position;
        player.Rotation = Vector3.Zero;
        player.Velocity = Vector3.Zero;
        await Travel(Vector2.Up, Engine.PhysicsTicksPerSecond * 3 / 2);
        GD.Print($"synthetic_top={player.Position}");
        if (Math.Abs(player.Position.Y - (height - rises[^1])) > 0.01f || player.Position.Z > -2.35f || !player.IsOnWall())
            throw new InvalidOperationException("Expected four steps and a blocking high riser.");
        await Travel(Vector2.Down, Engine.PhysicsTicksPerSecond * 7 / 6);
        if (Math.Abs(player.Position.Y) > 0.01f || Math.Abs(player.Position.Z) > 0.25f)
            throw new InvalidOperationException("Failed to descend the generated staircase.");
        stairs.QueueFree();
        player.Transform = start;
        player.Velocity = velocity;

        async Task Travel(Vector2 input, int ticks)
        {
            for (int i = 0; i < ticks; i++)
            {
                await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(input, (float)player.GetPhysicsProcessDeltaTime());
                if (!player.IsOnFloor()) throw new InvalidOperationException($"Lost synthetic stairs at {player.Position}.");
            }
        }
    }

    internal static async Task CheckSpiral(RoomPlayer player)
    {
        const float radius = 1.1f;
        const float bottom = 0.7665f;
        const float top = 3.6995f;
        player.Position = new Vector3(radius, bottom, 0.22f);
        player.Velocity = Vector3.Zero;
        player.Rotation = Vector3.Zero;

        // Arc lengths to each leading edge and the landing, sampled at radius 1.10 m.
        int[] edgesMm = [0, 116, 234, 348, 465, 578, 694, 809, 926, 1040, 1155, 1269, 1383, 1497, 1610,
            1725, 1840, 1955, 2070, 2184, 2298, 2412, 2525, 2640, 2761, 2882, 3008, 3131, 3265, 3432];
        int ticks = 0;
        foreach (int sign in new[] { 1, -1 })
        {
            for (int i = 0; i < edgesMm.Length - 1; i++)
            {
                int step = sign > 0 ? i + 1 : edgesMm.Length - 1 - i;
                float angle = (edgesMm[step - 1] + edgesMm[step]) / (2000 * radius);
                var target = new Vector3(radius * Mathf.Cos(angle), 0, -0.213f - radius * Mathf.Sin(angle));
                await Approach(target);
                Vector3 origin = target + Vector3.Up * (player.Position.Y + 0.1f);
                using var ray = PhysicsRayQueryParameters3D.Create(origin, origin + Vector3.Down * 0.6f, RoomGeometry.SolidLayers);
                using var hit = player.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                if (hit.Count == 0) throw new InvalidOperationException($"Missing tread {step}.");
                GD.Print($"stair={step} surface_m={hit["position"].AsVector3().Y} feet_m={player.Position.Y} " +
                    $"elapsed_s={(float)ticks / Engine.PhysicsTicksPerSecond:F3}");
            }
            await Approach(new Vector3(-sign * radius, 0, sign > 0 ? 0.10f : 0.22f));
            GD.Print($"stairs_end={player.Position} ticks={ticks} elapsed_s={(float)ticks / Engine.PhysicsTicksPerSecond:F3}");
            if (Math.Abs(player.Position.Y - (sign > 0 ? top : bottom)) > 0.01f)
                throw new InvalidOperationException("Unexpected staircase landing height.");
        }

        async Task Approach(Vector3 target)
        {
            for (int i = 0; i < Engine.PhysicsTicksPerSecond; i++)
            {
                Vector3 offset = target - player.Position;
                var input = new Vector2(offset.X, offset.Z);
                if (input.Length() < 0.035f) return;
                await player.ToSignal(player.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(input, (float)player.GetPhysicsProcessDeltaTime());
                ticks++;
                if (!player.IsOnFloor()) throw new InvalidOperationException($"Lost floor at {player.Position}.");
            }
            throw new InvalidOperationException($"Stuck at {player.Position} approaching {target}.");
        }
    }
}
