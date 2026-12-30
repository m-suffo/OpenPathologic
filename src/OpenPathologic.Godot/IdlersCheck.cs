#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-74: the idle people of the houses move by their own script (disp_idler.bin). Each is drawn once, plays clips while the player
// is there and goes on in a second visit.
internal static class IdlersCheck
{
    private static readonly (string Scene, int People)[] Houses =
        [("cot_lara_danko.isc", 4), ("warehouse_grif_danko.isc", 5), ("warehouse_notkin_danko.isc", 4), ("termitnik_mat_danko.isc", 3), ("mnogogrannik_han_danko.isc", 3)];

    internal static async Task Run(RoomView view, RoomScriptServices services)
    {
        QuestWorld quests = services.World!.Quests!;
        foreach ((string scene, int people) in Houses)
        {
            await Enter(scene);
            QuestActor[] idlers = Idlers(scene);
            Require(idlers.Length == people, $"{scene} has {idlers.Length} idle people, not {people}.");
            QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
            foreach (QuestActor idler in idlers)
            {
                Node3D figure = shown.Nodes.GetValueOrDefault(idler.Handle) ?? throw new InvalidOperationException($"{idler.Name} of {scene} is not drawn.");
                int twins = view.Active.GetChildren().OfType<MeshInstance3D>().Count(drawn => drawn.HasMeta(RoomBuilder.ActorMeta) &&
                    drawn.GetMeta(RoomBuilder.ActorMeta).AsString() == idler.Name && drawn.GlobalPosition.DistanceTo(figure.GlobalPosition) < 0.1f);
                Require(twins == 0, $"{idler.Name} of {scene} is drawn twice.");
            }
            await Moves(scene, idlers, "first");
            await view.EnterTown();
            await Frames(120);
            await Enter(scene);
            Require(Idlers(scene).SequenceEqual(idlers), $"{scene} was filled twice.");
            await Moves(scene, idlers, "second");
            await view.EnterTown();
        }
        if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop) throw new InvalidOperationException(stop);
        Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        GD.Print("Idlers check passed.");

        QuestActor[] Idlers(string scene) => [.. quests.Actors.Where(actor => actor.IsHouseholder && !actor.IsRemoved && actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))];

        async Task Enter(string scene)
        {
            ScenePoint point = services.World!.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
        }

        // Half a minute: the longest idle clips last some ten seconds.
        async Task Moves(string scene, QuestActor[] idlers, string visit)
        {
            QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
            var clips = idlers.ToDictionary(idler => idler.Handle, _ => new HashSet<string>());
            var last = new Dictionary<int, (string, double)>();
            var moved = idlers.ToDictionary(idler => idler.Handle, _ => 0);
            for (int i = 0; i < 1800; i++)
            {
                await Frames(1);
                foreach (QuestActor idler in idlers)
                {
                    if (CharacterAnimation.Player(shown.Nodes[idler.Handle]) is not { } player || !player.IsPlaying()) continue;
                    (string, double) now = (player.CurrentAnimation, player.CurrentAnimationPosition);
                    if (last.GetValueOrDefault(idler.Handle) != now) moved[idler.Handle]++;
                    last[idler.Handle] = now;
                    clips[idler.Handle].Add(now.Item1);
                }
            }
            foreach (QuestActor idler in idlers)
            {
                GD.Print($"idler scene={scene} visit={visit} name={idler.Name} point={idler.Point} moving_frames={moved[idler.Handle]} clips={string.Join('+', clips[idler.Handle].Order())}");
                Require(moved[idler.Handle] > 1500, $"{idler.Name} at {idler.Point} of {scene} stands still.");
            }
        }

        async Task Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                view.AdvanceFrame(1.0 / 60);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            }
        }
    }
}
#endif
