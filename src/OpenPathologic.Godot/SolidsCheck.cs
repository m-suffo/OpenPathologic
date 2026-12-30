#if IMPORTED_SCENE
using Godot;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-112: the player walks into people and into the pool behind Eva's house and goes through neither.
internal static class SolidsCheck
{
    // Between two axes that touch: the player's radius and a person's, with a little for the margin of the physics.
    private const float TouchMeters = 0.5f;

    internal static async Task Run(RoomView view)
    {
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        PersonBody eva = view.FindChildren(PersonBody.NodeName, owned: false).OfType<PersonBody>().Single();
        await Bump(eva, "Eva");

        player = await view.EnterTown();
        await AnnaQuestCheck.Pass(view, 10);
        PersonBody[] people = [.. view.Active.FindChildren(PersonBody.NodeName, owned: false).OfType<PersonBody>().Where(body => body.CollisionLayer != 0)];
        GD.Print($"town_people={people.Length}");
        Require(people.Length > 0, "Nobody in the town is solid.");
        int bumped = 0;
        foreach (PersonBody body in people.OrderBy(body => body.GlobalPosition.DistanceSquaredTo(player.GlobalPosition)))
        {
            if (bumped == 5) break;
            if (GodotObject.IsInstanceValid(body) && body.IsInsideTree() && await Bump(body, body.GetParent().Name)) bumped++;
        }
        Require(bumped > 0, "Nobody in the town could be walked into.");

        // From every side, walking and jumping.
        var pool = new Vector3(-174.2f, 14.1f, -7.7f);
        for (int side = 0; side < 16; side++)
        {
            Vector3 toward = Vector3.Forward.Rotated(Vector3.Up, side * Mathf.Pi / 8);
            player.GlobalPosition = pool - toward * 9.5f + Vector3.Up * 0.3f;
            player.Velocity = Vector3.Zero;
            player.Rotation = Vector3.Up * (side * Mathf.Pi / 8);
            float lowest = float.MaxValue;
            for (int i = 0; i < 360; i++)
            {
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(Vector2.Up, 1f / 60, run: true, jump: side % 2 == 1);
                if (i > 60) lowest = Math.Min(lowest, player.GlobalPosition.Y);
            }
            float away = (player.GlobalPosition - pool).Slide(Vector3.Up).Length();
            GD.Print($"pool side={side} lowest_m={lowest:0.00} end={player.GlobalPosition} away_m={away:0.0}");
            Require(lowest > 13.6f, $"The player fell into the pool from side {side}.");
        }

        // The invisible walls of the river open where its four bridges are: nobody falls into the water beside them.
        foreach (Vector3 bridge in new[] { new Vector3(124.7f, 9, -76.2f), new Vector3(51.2f, 9, -192), new Vector3(-108, 9.5f, -103.2f), new Vector3(-93.7f, 9.5f, 2.7f) })
            for (int side = 0; side < 8; side++)
            {
                player.GlobalPosition = bridge;
                player.Velocity = Vector3.Zero;
                player.Rotation = Vector3.Up * (side * Mathf.Pi / 4);
                view.Collisions.Update(view.Active, bridge);
                for (int i = 0; i < 300; i++)
                {
                    await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                    view.Collisions.Update(view.Active, player.GlobalPosition);
                    player.Walk(i < 40 ? Vector2.Zero : Vector2.Up, 1f / 60, run: true, jump: side % 2 == 1);
                }
                GD.Print($"bridge at={bridge} side={side} end={player.GlobalPosition}");
                Require(player.GlobalPosition.Y > 6, $"The player fell beside the bridge at {bridge}, from side {side}.");
            }
        GD.Print("Solids check passed.");

        // Walks at somebody from each side where there is floor. False if there was none.
        async Task<bool> Bump(PersonBody body, string name)
        {
            bool isTried = false;
            for (int side = 0; side < 4; side++)
            {
                if (!GodotObject.IsInstanceValid(body) || !body.IsInsideTree()) return isTried;
                Vector3 toward = Vector3.Forward.Rotated(Vector3.Up, side * Mathf.Pi / 2);
                player.GlobalPosition = body.GlobalPosition + Vector3.Down * 0.8f - toward * 1.1f;
                player.Rotation = Vector3.Up * (side * Mathf.Pi / 2);
                player.Velocity = Vector3.Zero;
                float nearest = float.MaxValue;
                for (int i = 0; i < 60; i++)
                {
                    await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                    if (!GodotObject.IsInstanceValid(body) || !body.IsInsideTree()) return isTried;
                    player.Walk(Vector2.Up, 1f / 60);
                    nearest = Math.Min(nearest, (player.GlobalPosition - body.GlobalPosition).Slide(Vector3.Up).Length());
                }
                bool isLevel = Math.Abs(player.GlobalPosition.Y - (body.GlobalPosition.Y - 0.85f)) < 0.4f;
                GD.Print($"bump name={name} side={side} nearest_m={nearest:0.00} level={isLevel}");
                // Furniture or a wall may stop the player before.
                if (isLevel && nearest < 0.7f) isTried = true;
                Require(!isLevel || nearest >= TouchMeters, $"The player went through {name}: {nearest:0.00} m.");
            }
            return isTried;
        }
    }
}
#endif
