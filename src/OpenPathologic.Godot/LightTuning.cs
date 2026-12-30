namespace OpenPathologic.Godot;

/// <summary>Factors over the tuned lights, 1 being the committed value. The town takes all but the hand lamp.</summary>
internal sealed record LightTuning(float Ambient = 1, float Moon = 1, float Sun = 1, float StreetLamps = 1, float Halo = 1, float HandLamp = 1, float Sky = 1);
