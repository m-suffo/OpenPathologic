#if IMPORTED_SCENE
using Godot;

namespace OpenPathologic.Godot;

// ENG-102: the view goes to the face of who talks and comes back, nothing sways meanwhile, and a click brings no weapon out.
internal static class TalkCameraCheck
{
    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session, RoomDialogue panel)
    {
        SceneTree tree = view.GetTree();
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        PlayerHands hands = session.Hands ?? throw new InvalidOperationException("The player has no hands.");
        HeadLook head = view.FindChildren(HeadLook.NodeName, owned: false).OfType<HeadLook>().Single();
        Node3D figure = head.GetSkeleton().GetParent<Node3D>();
        Vector3 face = Face();
        player.GlobalPosition = figure.GlobalPosition + (-head.GetSkeleton().GlobalBasis.Z).Slide(Vector3.Up).Normalized().Rotated(Vector3.Up, 0.6f) * 1.2f;
        player.Eyes.LookAt(face);
        player.EnableControls();
        await Frames(2);

        hands.Strike();
        for (int i = 0; i < 30; i++) session.Tick(1.0 / 60, sneak: false);
        Require(!hands.IsOut, "A click took the weapon out.");

        Basis stood = figure.GlobalBasis;
        Require(services.TryUse(player.Eyes), "The use ray missed.");
        // The last step before the talk.
        player.Velocity = new Vector3(3, 0, 0);
        panel.Refresh();
        Require(panel.Visible && panel.View.IsActive && panel.View.Current, "The view stayed with the player.");
        Vector3 rest = player.Eyes.Position;
        for (int i = 0; i < 600 && !panel.View.IsThere; i++) await Frames(1);
        Require(panel.View.IsThere, "The view never arrived.");
        await Frames(5);
        Vector3 there = panel.View.GlobalPosition;
        for (int i = 0; i < 30; i++)
        {
            session.Tick(1.0 / 60, sneak: false);
            await Frames(1);
            Require(panel.View.GlobalPosition.IsEqualApprox(there), "The view moves during the talk.");
        }
        Require(player.Velocity.IsZeroApprox() && player.Eyes.Position.IsEqualApprox(rest), "The player sways during the talk.");
        face = Face();
        float distance = there.DistanceTo(face), turn = Mathf.RadToDeg((-head.GetSkeleton().GlobalBasis.Z).Slide(Vector3.Up)
            .AngleTo((player.GlobalPosition - face).Slide(Vector3.Up)));
        GD.Print($"talk_view distance_m={distance:0.00} turn_error_degrees={turn:0.0} in_view={panel.View.IsPositionInFrustum(face)}");
        Require(distance is > 0.6f and < 0.9f && turn < 10 && panel.View.IsPositionInFrustum(face), "The face is not in the view.");

        panel.ToggleCard();
        string[] texts = [.. panel.Card!.FindChildren("*", nameof(Label), owned: false).Cast<Label>().Select(line => line.Text)];
        GD.Print($"talk_card texts={string.Join('|', texts.Select(text => text.Length))} pictures={panel.Card.FindChildren("*", nameof(TextureRect), owned: false).Count}");
        Require(texts.Length == 2 && texts.All(text => text.Length > 0), "The card lacks the name or the description.");
        panel.ToggleCard();
        Require(panel.Card == null, "The second click must close the card.");
        panel.ToggleCard();

        // Another quality in the middle of the talk: its own view and the lamps take it at once, and the focus goes back to the face.
        GameSettings settings = await QualityCheck.Install(view);
        QualityCheck.Use(settings, "Low");
        OmniLight3D[] lamps = [.. view.FindChildren("*", nameof(OmniLight3D), owned: false).OfType<OmniLight3D>()];
        Require(panel.View is { IsThere: true, Attributes: null } && player.Eyes.Attributes == null && lamps.Length > 0 && lamps.All(lamp => lamp.DistanceFadeEnabled) &&
            Math.Abs(view.GetViewport().Scaling3DScale - 0.67f) < 0.001f, "The low preset did not reach the talk.");
        QualityCheck.Use(settings, "High");
        await Frames(2);
        Require(panel.View.Attributes is CameraAttributesPractical { DofBlurFarEnabled: true } lens && Math.Abs(lens.DofBlurFarDistance - GameSettings.TalkFocusMeters) < 0.01f &&
            Math.Abs(panel.View.Fov - settings.Values.VerticalFov) < 0.001f && lamps.All(lamp => !lamp.DistanceFadeEnabled) && panel.View.GlobalPosition.IsEqualApprox(there), "The high preset did not come back to the talk.");
        QualityCheck.Remove(settings);

        for (int i = 0; i < 100 && panel.Visible; i++) panel.SelectReply(Key.Key1);
        Require(!panel.Visible, "The talk did not end.");
        Require(panel.Card == null, "The card outlived the talk.");
        // ENG-166: a window opened while the view comes back stops the player. Eva's talk asks for the map, which waits for the window.
        Require(panel.View.IsActive, "The view came back at once.");
        session.ToggleInventory();
        Require(session.Items.Visible && !panel.View.IsActive && player.Eyes.Current && player.ProcessMode == Node.ProcessModeEnum.Disabled, "The player walks under the inventory.");
        session.Refresh();
        session.ToggleInventory();
        Require(session.Journal is { Visible: true, IsMap: true } && player.ProcessMode == Node.ProcessModeEnum.Disabled, "The map of the talk did not open.");
        session.ToggleJournal(Key.Escape);
        Require(!session.HasOpenWindow && player.ProcessMode != Node.ProcessModeEnum.Disabled, "The player stays stopped.");
        await Frames(2);
        Require(!panel.View.IsActive && player.Eyes.Current && figure.GlobalBasis.IsEqualApprox(stood), "The view did not come back.");

        // ENG-162: no save during a talk, whichever room it is of, and who dies in one gets the end of the game and not a window left open.
        Require(services.TryUse(player.Eyes), "The use ray missed the second time.");
        panel.Refresh();
        for (int i = 0; i < 600 && !panel.View.IsThere; i++) await Frames(1);
        Require(panel.View.IsThere && view.SaveRefusal() != null, "A talk can be saved.");
        session.State.Health = 0;
        session.Refresh();
        Require(session.IsOver && !panel.Visible && !panel.View.IsActive, "Dying in a talk left it open.");
        GD.Print("Talk camera check passed.");

        Vector3 Face() => (head.GetSkeleton().GlobalTransform * head.GetSkeleton().GetBoneGlobalPose(head.Head)).Origin;

        async Task Frames(int count)
        {
            for (int i = 0; i < count; i++) await view.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
