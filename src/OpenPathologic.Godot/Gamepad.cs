using Godot;

namespace OpenPathologic.Godot;

/// <summary>The gamepad, with the buttons of <c>init.cfg</c>. While the player walks a button is an action of <see cref="KeyMap"/>. While a
/// window shows the pointer the left stick moves it and the buttons click, so every window works as it does with the mouse. One node beside
/// <see cref="GameSettings"/>; checks move it themselves. Main thread only.</summary>
internal sealed partial class Gamepad : Node
{
    // Ours: what the original's "sensivity" of 1 turns (radians a second) and moves (parts of the screen's height a second), and the rest of a stick.
    private const float TurnSpeed = 2.6f, PointerSpeed = 0.9f, DeadZone = 0.2f, TriggerPoint = 0.4f;
    // Ours: how often the right stick turns the wheel over a window.
    private const double WheelSeconds = 0.1;
    // Ours: the original binds nothing to B, and has no key to run either.
    internal const string Run = "run";

    // init.cfg. LS and RS are the sticks pressed. Start is Escape everywhere, and B is over a window.
    private static readonly Dictionary<JoyButton, string> Actions = new()
    {
        [JoyButton.A] = KeyMap.Use,
        [JoyButton.X] = KeyMap.Jump,
        [JoyButton.Y] = KeyMap.Reload,
        [JoyButton.B] = Run,
        [JoyButton.Back] = KeyMap.Stats,
        [JoyButton.LeftStick] = KeyMap.Finder,
        [JoyButton.RightStick] = KeyMap.Flashlight,
        [JoyButton.LeftShoulder] = KeyMap.Sneak,
        [JoyButton.RightShoulder] = KeyMap.Holster,
        [JoyButton.DpadLeft] = KeyMap.Message,
        [JoyButton.DpadRight] = KeyMap.Diary,
        [JoyButton.DpadUp] = KeyMap.Inventory,
        [JoyButton.DpadDown] = KeyMap.Map
    };

    private static readonly HashSet<string> Held = new(StringComparer.Ordinal);
    private static Gamepad? _instance;
    private readonly GameSettings _settings;
    private readonly Queue<(JoyButton Button, bool IsPressed)> _changes = [];
    private readonly HashSet<MouseButton> _clicks = [];
    private Vector2 _left, _right, _pointer;
    private int _device;
    private double _wheel;
    private bool _isLeftTriggerDown, _isRightTriggerDown, _hadPointer;

    internal Gamepad(GameSettings settings)
    {
        _settings = settings;
        Name = nameof(Gamepad);
        ProcessMode = ProcessModeEnum.Always;
    }

    /// <summary>Whether the last thing the player touched was the gamepad, so the hints name its buttons.</summary>
    internal static bool IsInUse { get; private set; }

    /// <summary>Where the player walks, right and back, or zero.</summary>
    internal static Vector2 Move { get; private set; }

    /// <summary>Whether the walking stick is away from its middle, over a window too.</summary>
    internal static bool IsStickMoved => _instance is { } pad && Bend(pad._left) != Vector2.Zero;

    /// <summary>How fast the view turns, in radians a second to the right and down, with the player's settings.</summary>
    internal static Vector2 Look { get; private set; }

    /// <summary>Where the pointer is over the windows.</summary>
    internal Vector2 Pointer => _pointer;

    /// <summary>Whether the button of an action is down while the player walks.</summary>
    internal static bool IsHeld(string action) => Held.Contains(action);

    /// <summary>The button of an action as the player reads it, or empty.</summary>
    internal static string NameOf(string action) => action switch
    {
        KeyMap.Shoot => "RT",
        KeyMap.AltShoot => "LT",
        _ => Actions.FirstOrDefault(each => each.Value == action) is { Value: not null } found ? found.Key switch
        {
            JoyButton.LeftStick => "LS",
            JoyButton.RightStick => "RS",
            JoyButton.LeftShoulder => "LB",
            JoyButton.RightShoulder => "RB",
            JoyButton.DpadLeft => "D-pad left",
            JoyButton.DpadRight => "D-pad right",
            JoyButton.DpadUp => "D-pad up",
            JoyButton.DpadDown => "D-pad down",
            var button => button.ToString()
        } : ""
    };

    /// <summary>Shakes the gamepad in use, as <c>RumblePlay</c> asks: a strength from 0 to 1 and milliseconds.</summary>
    internal static void Rumble(float strength, int milliseconds)
    {
        if (!IsInUse || _instance is not { } pad || !pad._settings.Values.GamepadRumble) return;
        strength = Math.Clamp(strength, 0, 1);
        Input.StartJoyVibration(pad._device, strength, strength, Math.Clamp(milliseconds, 0, 5000) / 1000f);
    }

    public override void _EnterTree()
    {
        _instance = this;
        // Before any window can keep the event for itself.
        GetTree().Root.WindowInput += Receive;
        Input.JoyConnectionChanged += Connected;
    }

    public override void _ExitTree()
    {
        GetTree().Root.WindowInput -= Receive;
        Input.JoyConnectionChanged -= Connected;
        Release();
        (_instance, IsInUse) = (null, false);
    }

    // A gamepad that goes away, or another program in front, must not leave the player walking.
    private void Connected(long device, bool isConnected)
    {
        if (!isConnected && device == _device) Release();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut) Release();
    }

    private void Release()
    {
        foreach (MouseButton button in _clicks.ToList()) Click(button, false);
        _changes.Clear();
        Held.Clear();
        (_left, _right, Move, Look) = (Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero);
        _isLeftTriggerDown = _isRightTriggerDown = false;
    }

    /// <summary>Takes what the gamepad says. It acts on the next frame.</summary>
    internal void Receive(InputEvent input)
    {
        switch (input)
        {
            case InputEventJoypadButton button:
                (_device, IsInUse) = (button.Device, true);
                _changes.Enqueue((button.ButtonIndex, button.Pressed));
                break;
            case InputEventJoypadMotion motion:
                switch (motion.Axis)
                {
                    case JoyAxis.LeftX: _left.X = motion.AxisValue; break;
                    case JoyAxis.LeftY: _left.Y = motion.AxisValue; break;
                    case JoyAxis.RightX: _right.X = motion.AxisValue; break;
                    case JoyAxis.RightY: _right.Y = motion.AxisValue; break;
                    case JoyAxis.TriggerLeft: _isLeftTriggerDown = motion.AxisValue > TriggerPoint; break;
                    case JoyAxis.TriggerRight: _isRightTriggerDown = motion.AxisValue > TriggerPoint; break;
                }
                // A stick at rest still trembles.
                if (Math.Abs(motion.AxisValue) > TriggerPoint) (_device, IsInUse) = (motion.Device, true);
                break;
            case InputEventKey or InputEventMouseButton:
                IsInUse = false;
                break;
        }
    }

    public override void _Process(double delta) => Tick(delta, Input.MouseMode == Input.MouseModeEnum.Visible);

    /// <summary>One frame of real time, over a window with the pointer or without it.</summary>
    internal void Tick(double seconds, bool hasPointer)
    {
        if (hasPointer && !_hadPointer) _pointer = GetTree().Root.GetMousePosition();
        _hadPointer = hasPointer;
        while (_changes.TryDequeue(out (JoyButton Button, bool IsPressed) change)) Change(change.Button, change.IsPressed, hasPointer);
        Pull(KeyMap.AltShoot, _isLeftTriggerDown && !hasPointer);
        Pull(KeyMap.Shoot, _isRightTriggerDown && !hasPointer);
        Vector2 left = Bend(_left), right = Bend(_right);
        (Move, Look) = (Vector2.Zero, Vector2.Zero);
        if (hasPointer)
        {
            Held.Clear();
            MovePointer(left * (PointerSpeed * _settings.Values.GamepadPointer * (float)seconds));
            TurnWheel(right.Y, seconds);
            return;
        }
        Move = left;
        Look = right * (TurnSpeed * _settings.Values.GamepadSensitivity);
        if (_settings.Values.InvertGamepad) Look = Look with { Y = -Look.Y };
    }

    // Nothing near the middle, and finer the less it is moved.
    private static Vector2 Bend(Vector2 stick)
    {
        float length = stick.Length();
        if (length <= DeadZone) return Vector2.Zero;
        float strength = Math.Min(1, (length - DeadZone) / (1 - DeadZone));
        return stick / length * (strength * strength);
    }

    private void Change(JoyButton button, bool isPressed, bool hasPointer)
    {
        if (button == JoyButton.Start || button == JoyButton.B && hasPointer)
        {
            using var escape = new InputEventKey { PhysicalKeycode = Key.Escape, Keycode = Key.Escape, Pressed = isPressed };
            GetTree().Root.PushInput(escape);
            if (!isPressed) return;
        }
        MouseButton click = button == JoyButton.A ? MouseButton.Left : button == JoyButton.X ? MouseButton.Right : MouseButton.None;
        // What was pressed over a window is let go there too, even if it closed in between.
        if (click != MouseButton.None && (isPressed ? hasPointer : _clicks.Contains(click))) Click(click, isPressed);
        else if (Actions.TryGetValue(button, out string? action) && !(button == JoyButton.B && hasPointer)) Send(action, isPressed);
    }

    private void Pull(string action, bool isDown)
    {
        if (Held.Contains(action) != isDown) Send(action, isDown);
    }

    private void Send(string action, bool isPressed)
    {
        if (isPressed) Held.Add(action);
        else Held.Remove(action);
        using var input = new InputEventAction { Action = action, Pressed = isPressed };
        GetTree().Root.PushInput(input);
    }

    private void Click(MouseButton button, bool isPressed)
    {
        if (isPressed) _clicks.Add(button);
        else _clicks.Remove(button);
        using var click = new InputEventMouseButton { ButtonIndex = button, Pressed = isPressed, ButtonMask = Mask, Position = _pointer, GlobalPosition = _pointer };
        GetTree().Root.PushInput(click);
    }

    private MouseButtonMask Mask => (_clicks.Contains(MouseButton.Left) ? MouseButtonMask.Left : 0) | (_clicks.Contains(MouseButton.Right) ? MouseButtonMask.Right : 0);

    private void MovePointer(Vector2 part)
    {
        Window root = GetTree().Root;
        // The hand on the mouse wins. The system only keeps whole pixels, so a small difference is ours.
        if (part == Vector2.Zero)
        {
            if (_clicks.Count == 0) _pointer = root.GetMousePosition();
            return;
        }
        Vector2 size = root.GetVisibleRect().Size, before = _pointer;
        _pointer = (_pointer + part * size.Y).Clamp(Vector2.Zero, size - Vector2.One);
        using var motion = new InputEventMouseMotion { Position = _pointer, GlobalPosition = _pointer, Relative = _pointer - before, ScreenRelative = _pointer - before, ButtonMask = Mask };
        root.PushInput(motion);
        root.WarpMouse(_pointer);
    }

    private void TurnWheel(float push, double seconds)
    {
        _wheel -= seconds;
        if (push == 0) _wheel = 0;
        if (push == 0 || _wheel > 0) return;
        _wheel = WheelSeconds / Math.Max(0.2, Math.Abs(push));
        foreach (bool isPressed in new[] { true, false })
        {
            using var wheel = new InputEventMouseButton
            {
                ButtonIndex = push < 0 ? MouseButton.WheelUp : MouseButton.WheelDown,
                Pressed = isPressed,
                Factor = 1,
                ButtonMask = Mask,
                Position = _pointer,
                GlobalPosition = _pointer
            };
            GetTree().Root.PushInput(wheel);
        }
    }
}
