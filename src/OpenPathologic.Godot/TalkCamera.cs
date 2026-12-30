using Godot;

namespace OpenPathologic.Godot;

/// <summary>The view of a conversation: it goes from the player's eyes to the face of who talks, who turns to the player, and comes back
/// when the talk is over. The place is that of the scripts' <c>CameraTransit</c>, the seconds are ours. Main thread only.</summary>
internal sealed partial class TalkCamera : Camera3D
{
    // The camera routine every NPC script shares (R4435 of NPC_Danko_Eva): so far in front of the eyes, to one side and below them.
    private const float FrontMeters = 0.7f, SideMeters = 0.25f, BelowMeters = 0.1f;
    private const float TransitSeconds = 0.7f;
    // Ours (2026-12-27): a Bachelor of our own shows his face where the lamps of the room are behind him. One from the
    // side of the view and above, one weaker from the view itself, only on him and only as long as the view is there.
    private static readonly (Vector3 Place, Color Color, float Energy, bool HasShadow)[] OwnLamps =
        [(new(0.75f, 0.5f, -0.1f), new(1, 0.84f, 0.68f), 0.45f, true), (new(-0.5f, 0, 0), new(1, 0.92f, 0.84f), 0.1f, false)];

    private Camera3D? _eyes;
    private Node3D? _figure;
    private OmniLight3D[] _lamps = [];
    private HeadLook? _head;
    private Transform3D _from, _to;
    private Basis _stood, _turned;
    private float _angle, _done, _facing;
    private bool _isLeaving;

    internal TalkCamera()
    {
        TopLevel = true;
        // After the figures were placed and given somebody to look at.
        ProcessPriority = 1000;
        AddToGroup(nameof(TalkCamera));
    }

    /// <summary>Whether the view is not the player's.</summary>
    internal bool IsActive => _eyes != null;

    /// <summary>The player whose view it took, or null.</summary>
    internal RoomPlayer? Listener => IsInstanceValid(_eyes) ? _eyes!.GetParent() as RoomPlayer : null;

    /// <summary>Whether it has reached the face.</summary>
    internal bool IsThere => IsActive && !_isLeaving && _done >= 1;

    public override void _Ready() => SetProcess(false);

    /// <summary>Gives the player's view back at once, before something else needs it.</summary>
    internal static void Finish(SceneTree tree)
    {
        foreach (TalkCamera each in tree.GetNodesInGroup(nameof(TalkCamera)).OfType<TalkCamera>()) each.Finish();
    }

    /// <summary>Goes to a figure with a head. <paramref name="at"/> is the place and look its script asked for, if it is known.</summary>
    internal void Begin(RoomPlayer player, HeadLook head, (Vector3 Place, Vector3 Look)? at)
    {
        Transform3D from = IsActive ? GlobalTransform : player.Eyes.GlobalTransform;
        Finish();
        if (head.GetSkeleton() is not { } rig || head.Head < 0 || rig.GetParent() is not Node3D figure) return;
        // A seated figure has its eyes lower than its Extras say, so the bone counts.
        Vector3 now = (rig.GlobalTransform * rig.GetBoneGlobalPose(head.Head)).Origin + Vector3.Up * head.EyesOverBone;
        Vector3 forward = (-rig.GlobalBasis.Z).Slide(Vector3.Up), eyes = now, toward = Vector3.Zero;
        // The head may stand away from the axis the figure turns on: where it will be, not where it is.
        for (int i = 0; i < 4; i++)
        {
            toward = (player.GlobalPosition - eyes).Slide(Vector3.Up).Normalized();
            if (toward.IsZeroApprox()) return;
            _angle = forward.SignedAngleTo(toward, Vector3.Up);
            eyes = figure.GlobalPosition + (now - figure.GlobalPosition).Rotated(Vector3.Up, _angle);
        }
        // The original's axes are left-handed: its cross product of front and up is this one's of up and front.
        (Vector3 place, Vector3 look) = at ?? (eyes + toward * FrontMeters + Vector3.Up.Cross(toward) * SideMeters + Vector3.Down * BelowMeters, -toward);
        _from = from;
        _to = new Transform3D(Basis.LookingAt(look, Vector3.Up), place);
        _eyes = player.Eyes;
        _head = head;
        _figure = figure;
        _stood = _turned = figure.GlobalBasis;
        _done = _facing = 0;
        _isLeaving = false;
        (Fov, Near, Far, Environment, Attributes) = (_eyes.Fov, _eyes.Near, _eyes.Far, _eyes.Environment, _eyes.Attributes);
        // Its own lens: what is behind the face goes out of focus on the way.
        if (Attributes is CameraAttributesPractical { DofBlurFarEnabled: true }) Attributes = GameSettings.Focus(GameSettings.FarFocusMeters, GameSettings.FarBlurMeters, GameSettings.FarBlur);
        GlobalTransform = from;
        if (OwnModel.Of(figure) != null) Hang();
        MakeCurrent();
        SetProcess(true);
    }

    /// <summary>The settings changed during the talk.</summary>
    internal void Fit(float fov, bool isBlurred)
    {
        Fov = fov;
        // The next frame puts the focus where it was.
        if (isBlurred != Attributes is CameraAttributesPractical { DofBlurFarEnabled: true })
            Attributes = isBlurred ? GameSettings.Focus(GameSettings.FarFocusMeters, GameSettings.FarBlurMeters, GameSettings.FarBlur) : null;
    }

    /// <summary>Goes again from the player's eyes, for a second conversation right after the first. Who talks stays turned.</summary>
    internal void Repeat()
    {
        if (!IsActive || _isLeaving || !IsInstanceValid(_eyes)) return;
        _facing = Mathf.SmoothStep(0, 1, _done);
        _from = _eyes!.GlobalTransform;
        _done = 0;
        GlobalTransform = _from;
    }

    /// <summary>Starts the way back.</summary>
    internal void Leave()
    {
        if (!IsActive || _isLeaving) return;
        _isLeaving = true;
        _from = GlobalTransform;
        _done = 0;
        if (IsInstanceValid(_head)) _head!.Target = null;
    }

    public override void _Process(double delta) => Tick((float)delta);

    /// <summary>One frame of real time.</summary>
    internal void Tick(float seconds)
    {
        if (!IsActive) return;
        if (!IsInstanceValid(_eyes) || !_eyes!.IsInsideTree())
        {
            _eyes = null;
            SetProcess(false);
            return;
        }
        _done = Math.Min(1, _done + seconds / TransitSeconds);
        float part = Mathf.SmoothStep(0, 1, _done);
        GlobalTransform = _from.InterpolateWith(_isLeaving ? _eyes.GlobalTransform : _to, part);
        Turn(_isLeaving ? 1 - part : Math.Max(part, _facing));
        for (int i = 0; i < _lamps.Length; i++) _lamps[i].LightEnergy = OwnLamps[i].Energy * (_isLeaving ? 1 - part : Math.Max(part, _facing));
        if (Attributes is CameraAttributesPractical { DofBlurFarEnabled: true } lens)
        {
            float near = _isLeaving ? 1 - part : part, sharp = Mathf.Lerp(GameSettings.FarFocusMeters, GameSettings.TalkFocusMeters, near);
            lens.DofBlurFarDistance = sharp;
            lens.DofBlurFarTransition = Mathf.Lerp(GameSettings.FarBlurMeters, GameSettings.TalkBlurMeters, near) - sharp;
            lens.DofBlurAmount = Mathf.Lerp(GameSettings.FarBlur, GameSettings.TalkBlur, near);
        }
        if (!_isLeaving && IsInstanceValid(_head)) _head!.Target = GlobalPosition;
        if (_isLeaving && _done >= 1) Finish();
    }

    // They stand where the view will, not where it is on the way.
    private void Hang()
    {
        _lamps = [.. OwnLamps.Select(each => new OmniLight3D
        {
            TopLevel = true,
            LightColor = each.Color,
            LightEnergy = 0,
            LightSpecular = 0.3f,
            LightCullMask = OwnModel.Layer,
            OmniRange = 3,
            ShadowEnabled = each.HasShadow,
            ShadowBlur = 2
        })];
        for (int i = 0; i < _lamps.Length; i++)
        {
            AddChild(_lamps[i]);
            _lamps[i].GlobalPosition = _to * OwnLamps[i].Place;
        }
    }

    // Whoever walks away or is turned by somebody else is let go.
    private void Turn(float part)
    {
        if (_figure == null) return;
        if (!IsInstanceValid(_figure) || !_figure.IsInsideTree() || !_figure.GlobalBasis.IsEqualApprox(_turned))
        {
            _figure = null;
            return;
        }
        _figure.GlobalBasis = new Basis(Vector3.Up, _angle * part) * _stood;
        _turned = _figure.GlobalBasis;
    }

    private void Finish()
    {
        if (!IsActive) return;
        Turn(0);
        if (IsInstanceValid(_head)) _head!.Target = null;
        // A camera sequence may have taken the view meanwhile.
        if (Current && IsInstanceValid(_eyes)) _eyes!.MakeCurrent();
        foreach (OmniLight3D lamp in _lamps) lamp.QueueFree();
        _lamps = [];
        (_eyes, _figure, _head) = (null, null, null);
        SetProcess(false);
    }
}
