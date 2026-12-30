using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// The end of the game and the menus over it: death, the end of the demo, the pause, saves.
internal sealed partial class PlayerSession
{
    private bool _isStopped;

    private void ShowDeath(bool failed = false)
    {
        StopGame();
        if (failed) Ending.Fail();
        else if (GetViewport().GetCamera3D() is { } eyes) Ending.Fall(eyes, (_frozen ?? eyes.GetParent<Node3D>()).GlobalPosition.Y);
        else Death.Open();
        GD.Print($"player_death cause={(failed ? "day_failed" : _quests?.Combat.DeathCause)} ending={Ending.IsPlaying}");
    }

    /// <summary>Ends the demo: the screen goes dark, says so and gives way to the menu.</summary>
    internal void EndDemo()
    {
        StopGame();
        Ending.Close(DemoEnd.Text);
        GD.Print($"demo_end day={_clock.Day} time={_clock.TimeOfDay:HH:mm} scene={CurrentScene}");
    }

    // The end of the game: windows close, the player stops and the mouse is freed for the two buttons. A new game start
    // (the load) replaces this whole session, so nothing here is undone.
    private void StopGame()
    {
        // First: a window that closes refreshes the session, which would end the game a second time.
        _isStopped = true;
        // Its view hangs from the window of the talk, not from the player.
        if (GetParent() is RoomView { DialogueUi: { } talk }) talk.Abandon();
        if (Sleep.IsSleeping) Sleep.Stop();
        if (Window.Visible) Window.Close();
        if (Items.Visible) Items.Close();
        if (Character.Visible) Character.Close();
        if (People.Visible) People.Close();
        if (Scope.Visible) Scope.Close();
        if (Repair.Visible) Repair.Close(false);
        if (Journal?.Visible == true)
        {
            Journal.Close();
            OnWindowClosed();
        }
        FreezeForWindow();
        Day.Clear();
        Hud.Visible = false;
    }

    private static string SaveFolder => ProjectSettings.GlobalizePath("user://saves");

    // The view before the menu covered it, for the picture of a save.
    private Image? _pausedView;

    /// <summary>Opens the menu over the game and stops it. Nothing happens over another window, a dialogue, a scene change or an ended game.</summary>
    internal bool OpenPause()
    {
        if (IsOver || HasOpenWindow || Pause.Visible || GetParent() is RoomView { DialogueUi.Visible: true } or RoomView { IsChangingScene: true }) return false;
        _pausedView = ViewPicture();
        GetTree().Paused = true;
        Pause.Open();
        return true;
    }

    private void ClosePause()
    {
        Pause.Close();
        GetTree().Paused = false;
        _pausedView = null;
        Input.MouseMode = Input.MouseModeEnum.Captured;
    }

    /// <summary>The view in the size a save keeps, or null without a screen.</summary>
    internal Image? ViewPicture() =>
#if IMPORTED_SCENE
        DisplayServer.GetName() == "headless" ? null : SaveSlots.Shrink(GetViewport().GetTexture().GetImage());

#else
        null;

#endif

    private string? WriteSave(string path)
    {
#if IMPORTED_SCENE
        if (GetParent() is RoomView view) return view.Save(path, _pausedView);
#endif
        return "Cannot save.";
    }

    // Before the player's own Escape, which only frees the mouse. The mouse is captured only when no window is open.
    public override void _Input(InputEvent @event)
    {
        if (@event is not InputEventKey { PhysicalKeycode: Key.Escape, Pressed: true, Echo: false } ||
            Input.MouseMode != Input.MouseModeEnum.Captured && Lights?.Visible != true || !OpenPause()) return;
        if (Lights != null) Lights.Visible = false;
        GetViewport().SetInputAsHandled();
    }

    // ui_gameover.bin and ui_ingame.bin: "New game" removes the world and starts world_intro.xml, so the choice comes after the theatre.
    private void StartAgain()
    {
        GetTree().Paused = false;
#if IMPORTED_SCENE
        if (GetParent() is RoomView view) view.StartNewGame();
#endif
    }

    private string? LoadSave(string path)
    {
#if IMPORTED_SCENE
        if (GetParent() is RoomView view)
        {
            SceneTree tree = GetTree();
            string result = view.QuickLoad(path);
            if (result != "Loading.") return result;
            tree.Paused = false;
            return null;
        }
#endif
        return "Cannot load.";
    }
}
