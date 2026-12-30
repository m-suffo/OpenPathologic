#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>ENG-47c (<c>hands-check</c>): the weapon comes out and goes away anywhere, with nobody to fight; every melee weapon and
/// gun play their clips and sounds, the fists block, and the guns empty and fill.</summary>
internal static class HandsCheck
{
    private const double Frame = 0.02;

    internal static async Task Run(RoomView view, PlayerSession session)
    {
        PlayerHands hands = session.Hands ?? throw new InvalidOperationException("The check needs the player's hands.");
        // The node turned its own frames on when it entered the tree; here only the check's count.
        session.SetProcess(false);
        view.GetChildren().OfType<RoomPlayer>().Single().SetPhysicsProcess(true);
        Equip(null);
        Require(!hands.IsOut && !hands.Visible, "The hands must start away.");
        hands.Toggle();
        Until(() => hands.IsReady);
        Require(hands.Visible && hands.Weapon == "empty", "Tab must raise the fists.");

        Swing("empty", "punch");
        // Held: one blow after the other.
        hands.Heard.Clear();
        hands.Held = (true, false);
        Until(() => hands.Heard.Count(key => key.StartsWith("punch", StringComparison.Ordinal)) == 3);
        hands.Held = default;
        Until(() => hands.IsReady);

        // The right button keeps the fists up until it is let go.
        hands.Held = (false, true);
        Until(() => hands.Clip == "empty_block");
        for (int i = 0; i < 100; i++) session.Tick(Frame, sneak: false);
        Require(!hands.IsReady && session.IsBlocking, "The fists must stay up.");
        hands.Held = default;
        Until(() => hands.IsReady);
        Require(!session.IsBlocking, "The fists must come down.");

        foreach (string weapon in new[] { "scalpel", "knife" })
        {
            Equip(weapon);
            Until(() => hands.IsReady && hands.Weapon == weapon);
            Swing(weapon, weapon);
        }
        // X: the fists with the knife still equipped, and the knife again.
        hands.ToggleBare();
        Until(() => hands.IsReady && hands.Weapon == "empty");
        hands.ToggleBare();
        Until(() => hands.IsReady && hands.Weapon == "knife");

        // A blow of 0.3 opens, darkens and blurs the view, up to 0.6 in 0.3 s and back in twice that.
        Camera3D eyes = view.GetChildren().OfType<RoomPlayer>().Single().Eyes;
        (float fov, CameraAttributes? lens) = (eyes.Fov, eyes.Attributes);
        hands.Shake(eyes, 0.3);
        Until(() => hands.Shade >= 0.59f);
        Require(Mathf.IsEqualApprox(eyes.Fov, fov * 1.06f, 0.1f) && eyes.Attributes is CameraAttributesPractical { DofBlurFarDistance: < 1 }, "The blow did not reach the eyes.");
        Until(() => hands.Shade == 0);
        Require(eyes.Fov == fov && eyes.Attributes == lens, "The view did not come back after the blow.");

        // Each gun clicks when empty, fires what it holds and loads by itself what is left.
        foreach (Firearm gun in new[] { Firearm.Revolver, Firearm.Rifle, Firearm.Shotgun })
        {
            Equip(gun.Name);
            Until(() => hands.IsReady && hands.Weapon == gun.Name);
            if (session.Inventory.Count(gun.Ammo) is > 0 and int carried) session.Inventory.Remove(gun.Ammo, carried);
            hands.Heard.Clear();
            hands.Strike();
            Until(() => hands.Heard.Contains(gun.Name + "_noammo"));
            Until(() => hands.IsReady);
            session.Inventory.Add(gun.Ammo, gun.Capacity + 1);
            for (int shot = 0; shot < gun.Capacity; shot++)
            {
                hands.Strike();
                Until(() => !hands.IsReady);
                Until(() => hands.IsReady);
            }
            Require(hands.Heard.Count(key => key == gun.Name + "_shot") == gun.Capacity && hands.Heard.Contains(gun.Name + "_reload") &&
                session.Gear.Rounds(gun) == 1 && session.Inventory.Count(gun.Ammo) == 0 && session.Gear.Condition(session.Gear.Weapon!) == 100 - Firearm.Wear * gun.Capacity,
                $"The {gun.Name} must fire {gun.Capacity} and load the last round, not {session.Gear.Rounds(gun)}: {string.Join(",", hands.Heard)}.");
            GD.Print($"hands_gun {gun.Name} sounds={string.Join(",", hands.Heard)}");
        }

        hands.Toggle();
        Until(() => !hands.IsOut);
        session.Tick(Frame, sneak: false);
        Require(!hands.Visible, "The weapon must go away.");
        GD.Print($"hands_check sounds={string.Join(",", hands.Heard)}");
        await Walk(view, session);
        GD.Print("Hands check passed.");

        void Swing(string weapon, string sound)
        {
            hands.Heard.Clear();
            hands.Strike();
            Until(() => hands.Clip.StartsWith(weapon + "_attack", StringComparison.Ordinal) && hands.Clip.EndsWith("_phase1", StringComparison.Ordinal));
            Until(() => hands.Clip.EndsWith("_phase2", StringComparison.Ordinal));
            Until(() => hands.IsReady);
            Require(hands.Heard.Any(key => key.StartsWith(sound, StringComparison.Ordinal)), $"No sound for {weapon}.");
        }

        void Equip(string? weapon)
        {
            ItemDefinition? item = weapon == null ? null : session.Inventory.Catalog.Items.First(each => string.Equals(each.Weapon, weapon, StringComparison.OrdinalIgnoreCase));
            if (item != null && session.Inventory.Count(item.Name) == 0) session.Inventory.Add(item.Name, 1);
            if (session.Gear.Weapon is { } old && old != item?.Name) session.Gear.ToggleEquipped(session.Inventory, old);
            if (item != null && session.Gear.Weapon != item.Name) Require(session.Gear.ToggleEquipped(session.Inventory, item.Name), $"Could not equip {weapon}.");
        }

        void Until(Func<bool> condition)
        {
            for (int i = 0; i < 1000; i++)
            {
                if (condition()) return;
                session.Tick(Frame, sneak: false);
            }
            throw new InvalidOperationException($"The hands stopped: weapon={hands.Weapon} clip={hands.Clip} ready={hands.IsReady} heard={string.Join(",", hands.Heard)}.");
        }
    }

    // Steps in the house and in the town: by the clock of the script, on the ground that is there, with the head swaying.
    private static async Task Walk(RoomView view, PlayerSession session)
    {
        FootSteps steps = session.Steps;
        foreach (string place in new[] { "house", "town", "earth" })
        {
            RoomPlayer player = place == "town" ? await view.EnterTown() : view.GetChildren().OfType<RoomPlayer>().Single();
            player.SetPhysicsProcess(false);
            if (place == "earth")
            {
                // Beside the path to Eva's gate.
                player.GlobalPosition += player.GlobalBasis.X * 6 - player.GlobalBasis.Z * 6 + Vector3.Up * 0.5f;
            }
            for (int i = 0; i < 60; i++)
            {
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Walk(Vector2.Zero, 1 / 60f);
            }
            steps.Heard.Clear();
            var camera = player.GetChildren().OfType<Camera3D>().Single();
            float low = float.MaxValue, high = float.MinValue;
            Vector3 from = player.GlobalPosition;
            for (int i = 0; i < 150; i++)
            {
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                // Back and forth, not to run into a wall of the small room.
                player.Walk(new Vector2(0, i / 30 % 2 == 0 ? -1 : 1), 1 / 60f);
                player.SetPhysicsProcess(true);
                session.Tick(1 / 60.0, sneak: false);
                player.SetPhysicsProcess(false);
                low = Math.Min(low, camera.Position.Y);
                high = Math.Max(high, camera.Position.Y);
            }
            GD.Print($"steps place={place} heard={string.Join(",", steps.Heard)} sway_m={high - low:0.000} from={from}");
            Require((session.CurrentScene == WorldStart.OutdoorScene) == (place != "house"), $"The world has the player in {session.CurrentScene}.");
            Require(steps.Heard.Count is >= 5 and <= 8, $"Two and a half seconds of walking are about seven steps, not {steps.Heard.Count}.");
            Require(steps.Heard.All(kind => kind == (place == "house" ? "wood" : place == "town" ? "stone" : "ground")), $"Wrong ground in {place}.");
            Require(high - low > 0.05f, "The head must sway.");
        }
        GD.Print($"people_steps={steps.PeopleCount}");
    }
}
#endif
