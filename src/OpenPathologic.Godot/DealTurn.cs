using Godot;

namespace OpenPathologic.Godot;

/// <summary>Who trades with the player, or mends things for him, turns to him and looks at him until the window closes; then turns back.
/// Ours (ENG-168). Main thread only.</summary>
internal sealed partial class DealTurn : Node
{
    private const float TurnSeconds = 0.5f;

    private Node3D? _figure;
    private HeadLook? _head;
    private Node3D? _eyes;
    private Basis _stood, _turned;
    private float _from, _to, _angle, _done;
    private bool _isLeaving;

    internal DealTurn()
    {
        // After the figures were placed and given somebody to look at.
        ProcessPriority = 900;
    }

    public override void _Ready() => SetProcess(IsActive);

    /// <summary>Whether somebody is turned to the player or on the way back.</summary>
    internal bool IsActive => _figure != null;

    /// <summary>How far from the player whoever trades stands turned, in degrees, or NaN when nobody does or the head does not look.</summary>
    internal float OffDegrees => !IsActive || _isLeaving || _head!.Target == null ? float.NaN : Mathf.RadToDeg((-_figure!.GlobalBasis.Z).Slide(Vector3.Up)
        .AngleTo((_eyes!.GlobalPosition - _figure.GlobalPosition).Slide(Vector3.Up)));

    /// <summary>Turns <paramref name="figure"/> to the eyes, from how it was <paramref name="seen"/> last: a talk that ended just now had it
    /// turned already, and it stands as before the talk.</summary>
    internal void Begin(Node3D figure, HeadLook head, Node3D eyes, Basis seen)
    {
        Finish();
        Vector3 toward = (eyes.GlobalPosition - figure.GlobalPosition).Slide(Vector3.Up), forward = (-figure.GlobalBasis.Z).Slide(Vector3.Up);
        if (toward.IsZeroApprox() || forward.IsZeroApprox()) return;
        (_figure, _head, _eyes, _stood) = (figure, head, eyes, figure.GlobalBasis);
        _to = forward.SignedAngleTo(toward, Vector3.Up);
        // The shorter way from what was seen to the player.
        _from = _to - (-seen.Z).Slide(Vector3.Up).SignedAngleTo(toward, Vector3.Up);
        (_done, _isLeaving) = (0, false);
        _turned = _stood;
        Turn(_from);
        _head.Target = eyes.GlobalPosition;
        SetProcess(true);
    }

    /// <summary>Starts the way back.</summary>
    internal void Leave()
    {
        if (!IsActive || _isLeaving) return;
        (_from, _to, _done, _isLeaving) = (_angle, 0, 0, true);
        if (IsInstanceValid(_head)) _head!.Target = null;
    }

    public override void _Process(double delta) => Tick((float)delta);

    /// <summary>One frame of real time.</summary>
    internal void Tick(float seconds)
    {
        if (!IsActive) return;
        _done = Math.Min(1, _done + seconds / TurnSeconds);
        // Whoever walks away or is turned by somebody else is let go.
        if (!IsInstanceValid(_figure) || !_figure!.IsInsideTree() || !_figure.GlobalBasis.IsEqualApprox(_turned))
        {
            Forget();
            return;
        }
        // The player's eyes settle after a talk.
        if (!_isLeaving && IsInstanceValid(_eyes) && (_eyes!.GlobalPosition - _figure.GlobalPosition).Slide(Vector3.Up) is var toward && !toward.IsZeroApprox())
            _to += Mathf.AngleDifference(_to, (-_stood.Z).Slide(Vector3.Up).SignedAngleTo(toward, Vector3.Up));
        Turn(Mathf.Lerp(_from, _to, Mathf.SmoothStep(0, 1, _done)));
        if (_isLeaving && _done >= 1) Forget();
        else if (!_isLeaving && IsInstanceValid(_head) && IsInstanceValid(_eyes)) _head!.Target = _eyes!.GlobalPosition;
    }

    private void Turn(float angle)
    {
        _angle = angle;
        _figure!.GlobalBasis = new Basis(Vector3.Up, angle) * _stood;
        _turned = _figure.GlobalBasis;
    }

    // Another one comes first: the one before stands again as he stood.
    private void Finish()
    {
        if (!IsActive) return;
        if (IsInstanceValid(_figure) && _figure!.IsInsideTree() && _figure.GlobalBasis.IsEqualApprox(_turned)) Turn(0);
        Forget();
    }

    private void Forget()
    {
        if (!_isLeaving && IsInstanceValid(_head)) _head!.Target = null;
        (_figure, _head, _eyes) = (null, null, null);
        SetProcess(false);
    }
}
