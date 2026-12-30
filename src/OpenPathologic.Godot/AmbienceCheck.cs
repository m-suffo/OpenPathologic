using Godot;
using System.Diagnostics;
using System.Text.Json;

namespace OpenPathologic.Godot;

public sealed partial class AmbienceCheck : Node3D
{
    public override async void _Ready()
    {
        try
        {
            if (OS.GetCmdlineUserArgs() is not ["ambience-check", var directory])
                throw new ArgumentException("Use ambience-check <data>.");
            Transform3D marker = TownBuilder.Build(this, directory, false, new TownCollisions());
            await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
            RoomPlayer player = TownBuilder.SpawnPlayer(this, marker);
            Vector3 start = player.Position;
            TownAmbience ambience = TownAmbience.Attach(this, directory, player);
            GD.Print($"placements={ambience.PlacementCount} decoded={ambience.FileCount} unresolved=0");
            if (ambience.PlacementCount != 340 || ambience.FileCount != 56)
                throw new InvalidDataException("Unexpected town sound inventory.");
            // Three campfires and the four torches of the altar, each with a light of the scene beside it (ENG-73).
            CpuParticles3D[] fires = [.. ambience.GetChildren().OfType<CpuParticles3D>()];
            Vector3[] lights = [.. FindChildren("*", "OmniLight3D", owned: false).OfType<OmniLight3D>().Select(light => light.GlobalPosition)];
            int unlit = fires.Count(fire => !lights.Any(light => light.DistanceTo(fire.GlobalPosition) < 1));
            GD.Print($"town_fires={fires.Length} unlit={unlit}");
            if (fires.Length != 7 || unlit != 0) throw new InvalidOperationException("Expected seven lit town fires.");

            int peak = 0;
            bool entered = false, left = false;
            HashSet<ulong> previous = [];
            for (int meters = 0; meters <= 100; meters++)
            {
                // Sample a level transect independently of obstacles and movement controls.
                await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                player.Position = start + Vector3.Left * meters;
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                AudioStreamPlayer3D[] voices = [.. ambience.GetChildren().OfType<AudioStreamPlayer3D>()
                    .Where(voice => !voice.IsQueuedForDeletion())];
                // A place that was just reached may still be in its first pause.
                if (voices.Any(v => (v.Playing && v.Stream == null) || v.Position.DistanceTo(player.Position) >= v.MaxDistance))
                    throw new InvalidOperationException("Invalid active ambient player.");
                HashSet<ulong> current = [.. voices.Select(v => v.GetInstanceId())];
                if (!current.SetEquals(previous))
                {
                    GD.Print($"meters={meters} active={current.Count} keys={JsonSerializer.Serialize(ambience.ActiveKeys)}");
                    entered |= meters > 0 && current.Except(previous).Any();
                    left |= previous.Except(current).Any();
                }
                if (meters == 0 && (current.Count != 1 ||
                    !ambience.ActiveKeys.Single().StartsWith("sound_birds.xml:", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Expected one bird emitter at Eva's door.");
                if (meters == 0)
                {
                    int ticks = 0, limit = (int)(ambience.LongestDelay * Engine.PhysicsTicksPerSecond) + 2;
                    while (ambience.StartedCount == 0 && ticks++ < limit) await ToSignal(GetTree(), SceneTree.SignalName.PhysicsFrame);
                    if (ambience.StartedCount == 0) throw new InvalidOperationException("The bird must sing within its longest pause.");
                    GD.Print($"first_sound_s={ticks / (double)Engine.PhysicsTicksPerSecond:0.0} longest_s={ambience.LongestDelay}");
                }
                peak = Math.Max(peak, current.Count);
                previous = current;
            }
            if (!entered || !left) throw new InvalidOperationException("Expected both arrivals and departures.");
            using var process = Process.GetCurrentProcess();
            GD.Print($"peak_players={peak} starts={ambience.StartedCount} working_set_bytes={process.WorkingSet64} peak_working_set_bytes={process.PeakWorkingSet64}");
            GetTree().Quit();
        }
        catch (Exception exception)
        {
            GD.PrintErr(JsonSerializer.Serialize(exception.ToString()));
            GetTree().Quit(1);
        }
    }
}
