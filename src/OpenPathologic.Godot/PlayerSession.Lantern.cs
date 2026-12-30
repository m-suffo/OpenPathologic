using Godot;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// The hand lamp: the light at the current camera.
internal sealed partial class PlayerSession
{
    // The scripts give no shape, range or power. We chose a hand lamp that lights all around (2026-12-22), dimmer in rooms.
    private const float LanternRangeMeters = 10;
    private const float LanternEnergy = 3.2f;
    private const float LanternRoomScale = 0.3f;
    // Held low and to the right, near enough to the eye to stay inside the player's body.
    private static readonly Vector3 LanternHand = new(0.2f, -0.45f, -0.15f);
    // Deviation from the original: a warmer flame than the script's PlayerGear.LanternColor.
    internal static readonly Color LanternFlame = new(0.56f, 0.39f, 0.16f);
    private OmniLight3D? _lantern;

    /// <summary>The lantern light of the current camera, if one was made.</summary>
    internal OmniLight3D? Lantern => _lantern is { } light && IsInstanceValid(light) ? light : null;

    /// <summary>Presses the lantern key. Returns whether the lantern is lit afterwards.</summary>
    internal bool ToggleLantern()
    {
        bool wasOn = Gear.IsLanternOn;
        Gear.Toggle(State.IsSleeping);
        UpdateLantern(GetViewport().GetCamera3D());
        Hands?.Play(Gear.IsLanternOn ? "flashlight_on" : wasOn ? "flashlight_off" : "flashlight_nofuel");
        return Gear.IsLanternOn;
    }

    private void UpdateLantern(Camera3D? camera)
    {
        if (camera == null || camera.GetParent() is not RoomPlayer) return;
        // A light made for an earlier camera goes with it; make one for the camera in use.
        if (_lantern == null || !IsInstanceValid(_lantern) || _lantern.GetParent() != camera)
        {
            if (_lantern != null && IsInstanceValid(_lantern)) _lantern.QueueFree();
            _lantern = new OmniLight3D
            {
                Name = "Lantern",
                Position = LanternHand,
                OmniRange = LanternRangeMeters,
                LightColor = LanternFlame,
                ShadowEnabled = true,
                Visible = false
            };
            // The grass casts no shadow from it (cost), as with the street lamps.
            _lantern.ShadowCasterMask &= ~TownEnvironment.GroundCoverLayer;
            camera.AddChild(_lantern);
        }
        _lantern.LightEnergy = (Lights?.Tuning.HandLamp ?? 1) * LanternEnergy * (IsOutdoors ? 1 : LanternRoomScale) * (float)Gear.Flicker;
        _lantern.Visible = Gear.IsLanternOn;
    }
}
