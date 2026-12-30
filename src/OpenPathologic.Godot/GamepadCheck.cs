#if IMPORTED_SCENE
using Godot;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

/// <summary>Moves the gamepad without having one: the actions while walking, and the pointer over the settings window.</summary>
internal static partial class GamepadCheck
{
    // What reaches the game, as any window sees it.
    private sealed partial class Listener : Node
    {
        internal List<string> Heard { get; } = [];

        public override void _Input(InputEvent @event)
        {
            string? text = @event switch
            {
                InputEventAction action => $"{action.Action}{(action.Pressed ? "+" : "-")}",
                InputEventKey { Pressed: true } key => key.PhysicalKeycode.ToString(),
                InputEventMouseButton click => $"{click.ButtonIndex}{(click.Pressed ? "+" : "-")}",
                _ => null
            };
            if (text == null) return;
            Heard.Add(text);
            GetViewport().SetInputAsHandled();
        }
    }

    internal static void Run(RoomView view, MainMenu menu, GameSettings settings)
    {
        Gamepad pad = settings.GetChildren().OfType<Gamepad>().Single();
        SettingValues first = settings.Values;
        var listener = new Listener();
        view.GetTree().Root.AddChild(listener);
        string Said()
        {
            string said = string.Join(' ', listener.Heard);
            listener.Heard.Clear();
            return said;
        }
        Require(!Gamepad.IsInUse && KeyMap.FirstName(KeyMap.Use) == "E", "Without a gamepad the keys must be named.");

        // Through the engine, as a real one arrives.
        using (var real = new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true })
        {
            Input.ParseInputEvent(real);
            Input.FlushBufferedEvents();
        }
        pad.Tick(0.1, hasPointer: false);
        Require(Said() == "use+" && Gamepad.IsInUse && KeyMap.IsHeld(KeyMap.Use) && KeyMap.FirstName(KeyMap.Use) == "A", "A must use things.");
        Press(JoyButton.A, false);
        Press(JoyButton.LeftShoulder, true);
        Press(JoyButton.B, true);
        Push(JoyAxis.TriggerRight, 1);
        pad.Tick(0.1, hasPointer: false);
        Require(Said() == "use- sneak+ run+ shoot+" && KeyMap.IsHeld(KeyMap.Sneak) && KeyMap.IsHeld(KeyMap.Shoot) && Gamepad.IsHeld(Gamepad.Run), "The buttons are not those of init.cfg.");
        Push(JoyAxis.TriggerRight, 0);
        Press(JoyButton.Start, true);
        pad.Tick(0.1, hasPointer: false);
        Require(Said() == "Escape shoot-", "Start must be Escape.");

        Push(JoyAxis.LeftY, -1);
        Push(JoyAxis.RightX, 0.1f);
        pad.Tick(0.1, hasPointer: false);
        Require(Gamepad.Move == Vector2.Up && Gamepad.Look == Vector2.Zero, "The left stick must walk, and a stick near its middle do nothing.");
        Push(JoyAxis.RightX, 0);
        Push(JoyAxis.RightY, 1);
        pad.Tick(0.1, hasPointer: false);
        float down = Gamepad.Look.Y;
        settings.Apply(first with { InvertGamepad = true, GamepadSensitivity = 2 });
        pad.Tick(0.1, hasPointer: false);
        Require(down > 0 && Math.Abs(Gamepad.Look.Y + 2 * down) < 0.001f, "The view does not follow its settings.");
        settings.Apply(first);
        Push(JoyAxis.RightY, 0);

        // Nothing goes on walking or striking under a window.
        pad.Tick(0.1, hasPointer: true);
        Require(Gamepad.Move == Vector2.Zero && !KeyMap.IsHeld(KeyMap.Sneak), "A window must stop the player.");
        Push(JoyAxis.LeftY, 0);
        Said();
        listener.SetProcessInput(false);
        ClickCheckBox();
        listener.SetProcessInput(true);
        Push(JoyAxis.RightY, 1);
        pad.Tick(0.1, hasPointer: true);
        Require(Said() == "WheelDown+ WheelDown-", "The right stick must turn the wheel.");
        Push(JoyAxis.RightY, 0);
        // A window that closes under the button must still see it let go.
        Press(JoyButton.A, true);
        pad.Tick(0.1, hasPointer: true);
        Press(JoyButton.A, false);
        pad.Tick(0.1, hasPointer: false);
        Require(Said() == "Left+ Left-", "The click was not let go.");
        Press(JoyButton.B, true);
        Press(JoyButton.B, false);
        pad.Tick(0.1, hasPointer: true);
        Require(Said() == "Escape", "B must close a window.");

        using (var key = new InputEventKey { PhysicalKeycode = Key.W, Pressed = true }) pad.Receive(key);
        Require(!Gamepad.IsInUse, "A key must bring back the names of the keys.");
        listener.QueueFree();
        GD.Print("gamepad buttons, sticks and pointer passed");

        // The pointer goes with the stick to a box of the controls page and clicks it.
        void ClickCheckBox()
        {
            menu.Press("gameoptions");
            SettingsWindow window = menu.Settings!;
            window.Press("controls");
            Require(window.Parts.IsChecked("rumble_gamepad_check") && window.ValueText("gamepad_scrollbar") == "1.00", "The gamepad's settings must start as the original's.");
            Control box = window.Parts.CheckBox("rumble_gamepad_check");
            Transform2D canvas = box.GetGlobalTransformWithCanvas();
            Vector2 target = canvas * (box.Size / 2);
            // Well inside the box, which is tiny without a screen.
            float near = box.Size.X * canvas.Scale.X / 4;
            Window root = view.GetTree().Root;
            for (int i = 0; i < 2000 && pad.Pointer.DistanceTo(target) > near; i++)
            {
                Vector2 way = (target - pad.Pointer).Normalized() * 0.45f;
                Push(JoyAxis.LeftX, way.X);
                Push(JoyAxis.LeftY, way.Y);
                pad.Tick(0.01, hasPointer: true);
            }
            Require(pad.Pointer.DistanceTo(target) <= near, $"The pointer stopped at {pad.Pointer}, away from {target} in {root.GetVisibleRect().Size}.");
            Push(JoyAxis.LeftX, 0);
            Push(JoyAxis.LeftY, 0);
            Press(JoyButton.A, true);
            Press(JoyButton.A, false);
            pad.Tick(0.01, hasPointer: true);
            Require(!window.Parts.IsChecked("rumble_gamepad_check") && !settings.Values.GamepadRumble, "The click did not reach the box.");
            window.Press("cancel");
            Require(settings.Values == first, "Cancel must take the gamepad's changes back.");
        }

        void Press(JoyButton button, bool isPressed)
        {
            using var input = new InputEventJoypadButton { ButtonIndex = button, Pressed = isPressed };
            pad.Receive(input);
        }

        void Push(JoyAxis axis, float value)
        {
            using var input = new InputEventJoypadMotion { Axis = axis, AxisValue = value };
            pad.Receive(input);
        }
    }
}
#endif
