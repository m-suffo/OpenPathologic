#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-109: the bread and the milk on three graves of the cemetery. One is taken by looking at it, a load keeps the other two and does
// not bring it back, and the next midnight fills the empty grave.
internal static class GraveFoodCheck
{
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/grave-food-check.json");
    // Kept across the load.
    private static bool _loaded;
    private static string _left = "";
    private static int _taken;

    /// <summary>Returns true after asking for a load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session)
    {
        QuestWorld quests = services.World!.Quests!;
        if (!_loaded)
        {
            RoomPlayer player = await view.EnterTown();
            QuestActor[] food = Food();
            Require(food.Length == 3, $"The cemetery has {food.Length} things to eat.");
            QuestActors shown = view.Active.GetChildren().OfType<QuestActors>().Single();
            QuestActor chosen = food[0];
            string item = chosen.Extras == "item_milk_stat.xml" ? "milk" : "bread";
            Vector3 target = RoomGeometry.PositionMeters(chosen.Position!.Value) + Vector3.Up * 0.05f;
            Camera3D camera = view.GetViewport().GetCamera3D();
            int before = session.Inventory.Count(item);
            for (int step = 0; step < 16 && !chosen.IsRemoved; step++)
            {
                float angle = step * Mathf.Pi / 8;
                Vector3 feet = target + new Vector3(MathF.Sin(angle), 0.3f, MathF.Cos(angle));
                player.GlobalPosition = feet;
                await AnnaQuestCheck.Pass(view, 40);
                camera.LookAt(target);
                bool used = shown.TryUse(view.DialogueUi!) == chosen.Handle;
                GD.Print($"grave_food step={step} feet={player.GlobalPosition} target={target} used={used}");
            }
            Require(chosen.IsRemoved && session.Inventory.Count(item) == before + 1, $"The {item} was not taken.");
            Require(shown.TryUse(view.DialogueUi!) == null && Drawn() == 2, $"{Drawn()} things are drawn after taking one.");
            _taken = chosen.Handle;
            _left = Describe();
            _loaded = true;
            string answer = view.QuickSave(Path);
            Require(answer == "Game saved.", $"The game was not saved: {answer}");
            Require(view.QuickLoad(Path) == "Loading.", "The load did not start.");
            return true;
        }

        Require(view.WasLoaded, "The load was not applied.");
        await AnnaQuestCheck.Pass(view, 5);
        Require(Describe() == _left && Drawn() == 2, $"After the load there is {Describe()}, not {_left}, with {Drawn()} drawn.");
        view.WorldHost!.Advance(TimeSpan.FromDays(1) - view.WorldHost.Clock.Elapsed + TimeSpan.FromMinutes(1));
        await AnnaQuestCheck.Pass(view, 5);
        Require(Food().Length == 3 && Food().All(actor => actor.Handle != _taken) && Drawn() == Outdoors().Length,
            $"After midnight there is {Describe()}, with {Drawn()} drawn.");
        GD.Print($"Grave food check passed. after_midnight={Describe()}");
        return false;

        QuestActor[] Outdoors() => [.. quests.Actors.Where(actor => actor is { ScriptName: "actor_item_stat.bin", IsRemoved: false })];

        QuestActor[] Food() => [.. Outdoors().Where(actor => actor.Extras is "item_bread_stat.xml" or "item_milk_stat.xml")];

        string Describe() => string.Join(',', Food().Select(actor => $"{actor.Handle}:{actor.Extras}@{actor.Position}").Order(StringComparer.Ordinal));

        int Drawn() => view.Active.GetChildren().OfType<QuestActors>().Single().GetChildren().OfType<MeshInstance3D>().Count(model => model.IsVisibleInTree() &&
            model.GetChildren().OfType<Area3D>().Any(area => area.HasMeta("quest_actor_handle") &&
                Outdoors().Any(actor => actor.Handle == area.GetMeta("quest_actor_handle").AsInt32())));
    }
}
#endif
