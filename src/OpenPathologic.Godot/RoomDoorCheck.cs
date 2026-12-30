using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

internal static class RoomDoorCheck
{
    internal static async Task Run(Node3D parent)
    {
        // A door with one limit and a door with two limits, opened from each side, must swing away.
        await Check(parent, Mathf.Pi / 2, 0);
        await Check(parent, 0, -Mathf.Pi / 2);
        await Check(parent, Mathf.Pi / 2, -Mathf.Pi / 2);
        // Locked and limitless doors stay shut.
        if (Build(parent, Mathf.Pi / 2, 0, locked: true).Toggle(new Vector3(0, 1, 2)) ||
            Build(parent, 0, 0, locked: false).Toggle(new Vector3(0, 1, 2)))
            throw new InvalidOperationException("A locked or limitless door toggled.");
        GD.Print("Synthetic door check passed.");
    }

    // ENG-33 D1-D: on the real room, the exit door is inert at the new-game start, the inner door opens and closes
    // through sdoor.bin, the other objects print their requests, and the release reaches the outdoor hand-off.
    internal static async Task CheckRoom(Node3D parent, RoomScriptServices services, Camera3D camera, RoomDialogue panel,
        bool requireDialogue)
    {
        Vector3 eye = camera.GlobalPosition;
        const string exit = "icot_eva@door1";
        ObjectRoom room = services.Objects!;
        IReadOnlyList<string> Used(string actor)
        {
            int before = room.Requests.Count;
            if (!services.Use(actor, eye)) throw new InvalidOperationException($"Missing scripted object {actor}.");
            IReadOnlyList<string> requests = [.. room.Requests.Skip(before)];
            GD.Print($"room_object_use actor={actor} requests={requests.Count}");
            return requests;
        }

        int played = services.SoundPlays.Count;
        IReadOnlyList<string> locked = Used(exit);
        // The exit door has no node of its own in the room, so its sound is not positional.
        ExpectSound(services, played, "indoor_door_id.xml", "door_closed", positional: false);
        if (!locked.Contains($"{exit}: PlaySound door_closed file=door_closed.ogg") ||
            locked.Any(line => line.Contains("GetLocator", StringComparison.Ordinal) || line.Contains("Teleport", StringComparison.Ordinal)))
            throw new InvalidOperationException("The exit door reacted at the new-game start.");

        RoomDoor door = parent.GetChildren().OfType<RoomDoor>().Single(d => d.ActorName == "icot_eva_door");
        Vector3 closedCenter = door.Bounds.GetCenter();
        played = services.SoundPlays.Count;
        if (!door.Toggle(eye)) throw new InvalidOperationException("The inner door refused its script.");
        // sdoor.bin plays nothing when it opens or closes; its door_closed is the locked answer, checked below.
        if (services.SoundPlays.Count != played) throw new InvalidOperationException("The unlocked inner door made a sound.");
        await Settle(parent);
        float travel = door.Bounds.GetCenter().DistanceTo(closedCenter);
        GD.Print($"room_inner_door open_side={room.Find(door.ActorName)!.OpenSide} travel_m={travel}");
        if (travel < 0.2f) throw new InvalidOperationException("The inner door did not open.");
        if (!door.Toggle(eye)) throw new InvalidOperationException("The inner door refused to close.");
        await Settle(parent);
        if (door.Bounds.GetCenter().DistanceTo(closedCenter) > 0.0001f) throw new InvalidOperationException("The inner door did not close.");

        // Locked, the inner door answers with its own table's door_closed, positioned at the door.
        ObjectNatives inner = room.Find(door.ActorName)!;
        inner.SetProperty("locked", 1);
        played = services.SoundPlays.Count;
        Used(door.ActorName);
        ExpectSound(services, played, "sdoor_id.xml", "door_closed", positional: true);
        inner.SetProperty("locked", 0);

        foreach (ObjectNatives item in room.Objects.Where(item => item.Name is not (exit or "NPC_Eva") && item.Name != door.ActorName))
            Used(item.Name);

        if (room.Find("NPC_Eva") == null)
        {
            if (requireDialogue)
                throw new InvalidOperationException("Missing imported NPC.");
            GD.Print("Dialogue check skipped without a bound NPC.");
            GD.Print("Room object check passed.");
            return;
        }
        await Converse(parent, services, camera, panel);
        // ENG-33 D1-G: the outdoor scene is now read, so the released door finds its point and asks for the teleport.
        played = services.SoundPlays.Count;
        IReadOnlyList<string> released = Used(exit);
        // The room is being left, so the sound is not tied to the door's node.
        ExpectSound(services, played, "indoor_door_id.xml", "door_open", positional: false);
        if (!released.Contains($"{exit}: GetLocator pt_cot_eva@door1 found=True") ||
            !released.Any(line => line.StartsWith($"{exit}: Teleport {ObjectRoom.PlayerHandle} {WorldStart.OutdoorScene} ", StringComparison.Ordinal)) ||
            services.LastTeleport is not { Scene: WorldStart.OutdoorScene })
            throw new InvalidOperationException("The released exit door did not request its outdoor point.");
        GD.Print("Room object check passed.");
    }

    /// <summary>Checks that exactly one sound started since <paramref name="before"/>, with a decoded, non-empty stream.</summary>
    internal static SoundPlay ExpectSound(RoomScriptServices services, int before, string table, string key, bool positional)
    {
        if (services.SoundPlays.Count != before + 1 || services.SoundPlays[^1] is not { } play || play.Table != table || play.Key != key ||
            play.IsPositional != positional || play.Seconds <= 0 || !GodotObject.IsInstanceValid(play.Player))
            throw new InvalidOperationException($"Expected one {(positional ? "positional" : "non-positional")} playback of {table}:{key}.");
        GD.Print($"room_sound {table}:{key} seconds={play.Seconds:F3} positional={play.IsPositional}");
        return play;
    }

    /// <summary>Talks to Eva through the real handlers with reply 1 until her conversation ends, as D1-E, and checks that
    /// the exit door stays locked until the final choice and is released by it.</summary>
    internal static async Task Converse(Node3D parent, RoomScriptServices services, Camera3D camera, RoomDialogue panel)
    {
        const string exit = "icot_eva@door1";
        ObjectRoom room = services.Objects!;
        ScenePoint point = WorldStart.FindLocator(room.Points, "pt_eva")
            ?? throw new InvalidOperationException("Missing speaker locator.");
        Vector3 target = RoomGeometry.PositionMeters(point.Position) + Vector3.Up * 1.35f;
        Transform3D saved = camera.GlobalTransform;
        camera.GlobalPosition = target + RoomGeometry.PositionMeters(point.Direction).Normalized() * 1.1f;
        camera.LookAt(target);
        bool used = services.TryUse(camera);
        camera.GlobalTransform = saved;
        Dialogue dialogue = room.Dialogue;
        panel.Refresh();
        await parent.ToSignal(parent.GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!used || !panel.HasVisibleText || !panel.HasPortrait || !panel.StripActive || panel.HistoryLength != 0 ||
            dialogue.MessageId != 504496 || dialogue.Emotion != "Fear" ||
            dialogue.Replies.Count != 2 || room.Find(exit)!.GetProperty("locked") != 1)
            throw new InvalidOperationException("Unexpected opening dialogue or premature release.");
        panel.SelectReply(Key.Key9);
        if (dialogue.MessageId != 504496) throw new InvalidOperationException("Unexpected response to a missing option.");
        int turns = 0;
        while (panel.Visible && turns < 100)
        {
            if (room.Find(exit)!.GetProperty("locked") != 1)
                throw new InvalidOperationException("The door was released before the final choice.");
            if (turns == 10)
            {
                await parent.ToSignal(parent.GetTree(), SceneTree.SignalName.ProcessFrame);
                var history = (RichTextLabel)panel.FindChildren("*", "RichTextLabel", owned: false)[0];
                if (history.GetVScrollBar().Value <= 0)
                    throw new InvalidOperationException("History did not scroll to later turns.");
            }
            if (turns == 0)
            {
                // Exercise the GUI hit test after the containers have laid out the first option.
                await parent.ToSignal(parent.GetTree(), SceneTree.SignalName.ProcessFrame);
                var button = (Button)panel.FindChildren("*", "Button", owned: false)[0];
                Vector2 center = button.GetGlobalRect().GetCenter();
                foreach (bool pressed in new[] { true, false })
                {
                    using var click = new InputEventMouseButton
                    {
                        ButtonIndex = MouseButton.Left,
                        Position = center,
                        Pressed = pressed
                    };
                    parent.GetViewport().PushInput(click, inLocalCoords: true);
                }
            }
            else panel.SelectReply(Key.Key1);
            turns++;
            if (panel.HistoryLength != 2 * turns || panel.StripActive != dialogue.IsOpen)
                throw new InvalidOperationException("Unexpected dialogue history or scene strip.");
        }
        if (turns != 11 || !dialogue.HasEnded || panel.Visible || panel.StripActive || room.Find(exit)!.GetProperty("locked") != 0)
            throw new InvalidOperationException("The conversation did not release the exit.");
        GD.Print($"Dialogue check passed. turns={turns}");
    }

    private static async Task Settle(Node3D parent)
    {
        // The door turns at pi rad/s on physics ticks, and the body syncs its transform on the next tick.
        for (int i = 0; i < Engine.PhysicsTicksPerSecond; i++)
            await parent.ToSignal(parent.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }

    private static RoomDoor Build(Node3D parent, float first, float second, bool locked)
    {
        // A 0.86 x 2 x 0.04 m leaf centred on the origin, hinged on its low-X edge.
        var actor = new SceneActor(6, Position.Zero, "door", null, null, System.Numerics.Matrix4x4.Identity, [])
        {
            Door = new SceneDoor(Position.UnitX, Position.UnitY, Position.UnitZ, new Position(-43, 0, 0),
                Position.UnitY, Position.UnitZ, first, second)
        };
        var mesh = new BoxMesh { Size = new Vector3(0.86f, 2, 0.04f) };
        return RoomDoor.Add(parent, mesh, new SceneActorDeclaration("door", actor) { IsLocked = locked });
    }

    private static async Task Check(Node3D parent, float first, float second)
    {
        RoomDoor door = Build(parent, first, second, locked: false);
        Vector3 closedCenter = door.Bounds.GetCenter();
        foreach (float side in new[] { 2f, -2f })
        {
            var eye = new Vector3(0, 1, side);
            if (!door.Toggle(eye)) throw new InvalidOperationException("Door refused to open.");
            await Settle(parent);
            Vector3 open = door.Bounds.GetCenter();
            GD.Print($"door_limits={first},{second} eye_z={side} open_center={open}");
            // The opened centre must leave the closed plane on the side opposite the eye.
            if (Math.Abs(open.Z) < 0.2f || Math.Sign(open.Z) == Math.Sign(side))
                throw new InvalidOperationException("Door swung toward the player.");
            if (!door.Toggle(eye)) throw new InvalidOperationException("Door refused to close.");
            await Settle(parent);
            if (door.Bounds.GetCenter().DistanceTo(closedCenter) > 0.0001f)
                throw new InvalidOperationException("Door did not close.");
        }
        door.QueueFree();
    }
}
