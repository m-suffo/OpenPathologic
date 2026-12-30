using Godot;

namespace OpenPathologic.Godot;

/// <summary>The solid part of somebody who stands: it stops the player and nothing else, so aims, shots and the walks of others go on as
/// they were. Gone while the figure is hidden. The size is ours.</summary>
internal sealed partial class PersonBody : StaticBody3D
{
    internal const string NodeName = "Solid";
    // Together with the player's radius it leaves 53 cm between two axes: who stands in a passage of a house can still be passed.
    private const float RadiusMeters = 0.25f, HeightMeters = 1.7f;

    internal PersonBody()
    {
        Name = NodeName;
        CollisionLayer = RoomGeometry.PlayerOnlyLayer;
        CollisionMask = 0;
        AddChild(new CollisionShape3D { Shape = new CapsuleShape3D { Height = HeightMeters, Radius = RadiusMeters } });
    }

    public override void _Notification(int what)
    {
        if (what == NotificationVisibilityChanged || what == NotificationEnterTree)
            CollisionLayer = IsVisibleInTree() ? RoomGeometry.PlayerOnlyLayer : 0;
    }
}
