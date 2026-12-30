#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using static OpenPathologic.Godot.CheckTools;

namespace OpenPathologic.Godot;

// ENG-79: the food, bottles and knives on the tables of ordinary houses. Their street doors are locked on day 1 and the
// lockpick opens them. Something on a table is reached on
// foot and taken with the ray, once unseen and once in front of a resident. What was taken stays taken on the next visit and
// after a load, which starts the scene again; the rest stays where it was. At the end every ordinary house is furnished and counted.
internal static class StealCheck
{
    private const string PowderHouse = "r2_house_2_02_d1q04.isc";
    private static readonly string Path = ProjectSettings.GlobalizePath("user://checks/steal-check.json");
    private static readonly Dictionary<string, string> Left = [];

    /// <summary>Returns true after asking for the load: the scene starts again and calls this once more.</summary>
    internal static async Task<bool> Run(RoomView view, RoomScriptServices services, PlayerSession session, string directory)
    {
        QuestWorld quests = services.World!.Quests!;
        Camera3D camera = view.GetViewport().GetCamera3D();
        string[] houses;
        using (var worlds = VfsArchive.Open(System.IO.Path.Combine(directory, "World.vfs"), useCp1251: true))
        using (var scenes = VfsArchive.Open(System.IO.Path.Combine(directory, "Scenes.vfs"), useCp1251: true))
            houses = [.. WorldReader.Read(worlds, scenes, "world_danko.xml").IndoorScenes.Values.Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(scene => RoomBuilder.SceneScript(directory, scene) == "scene_normal.bin").Order(StringComparer.Ordinal)];
        if (Left.Count > 0)
        {
            File.Delete(Path);
            Require(view.WasLoaded, "The load was not applied.");
            for (int i = 0; i < 600 && !Left.ContainsKey(services.Objects!.Scene); i++) await Frames(1);
            await Frames(30);
            foreach ((string scene, string things) in Left)
            {
                // The door the lockpick opened stays open.
                Require(scene == PowderHouse || services.Town!.Room.Find(DoorOf(scene))!.GetProperty("locked") == 0, $"{scene} is locked again.");
                Require(Describe(scene) == things, $"{scene} has {Describe(scene)} after the load, not {things}.");
                await Enter(scene);
                Require(Describe(scene) == things, $"{scene} has {Describe(scene)} on the visit after the load, not {things}.");
                CheckDrawn(scene);
            }
            Survey();
            CheckScripts();
            GD.Print("Steal check passed.");
            return false;
        }

        // Unseen: the residents of the first house look away.
        string first = await EnterByDoor(0);
        QuestActor thing = await Take(first, isSeen: false);
        string left = Describe(first);
        string second = await EnterByDoor(Array.IndexOf(houses, first) + 1);
        Require(Describe(first) == left, "The first house changed while the player was away.");
        await Take(second, isSeen: true);
        Left.Add(second, Describe(second));
        // The house of the powder has a script of its own, with the same tables.
        await Enter(PowderHouse);
        CheckDrawn(PowderHouse);
        Require(Things(PowderHouse).Any(), "The tables of the powder house are empty.");
        Left.Add(PowderHouse, Describe(PowderHouse));
        await Enter(first);
        Require(Describe(first) == left && thing.IsRemoved, $"{first} has {Describe(first)} on the second visit, not {left}.");
        CheckDrawn(first);
        Left.Add(first, left);
        CheckScripts();
        Require(view.QuickSave(Path) == "Game saved.", "The game was not saved.");
        Require(view.QuickLoad(Path) == "Loading.", "The load did not start.");
        return true;

        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();

        IEnumerable<QuestActor> Things(string scene) => quests.Actors.Where(actor => !actor.IsRemoved && actor.Kind == QuestActorKind.ByType &&
            actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase));

        string Describe(string scene) => string.Join(' ', Things(scene).Select(actor => $"{actor.Handle}:{actor.Extras}@{actor.Position}"));

        // One model for each thing, and a use volume for each that can be taken.
        void CheckDrawn(string scene)
        {
            QuestActor[] things = [.. Things(scene)];
            MeshInstance3D[] models = [.. view.Active.GetChildren().OfType<MeshInstance3D>()];
            foreach (QuestActor actor in things)
                Require(models.Count(model => model.Position.DistanceTo(RoomGeometry.PositionMeters(actor.Position!.Value)) < 0.001f && model.Mesh.GetSurfaceCount() > 0) == 1,
                    $"{actor.Extras} of {scene} is not drawn.");
            int volumes = models.SelectMany(model => model.GetChildren().OfType<Area3D>()).Count(area => area.HasMeta("quest_actor_handle") &&
                things.Any(actor => actor.Handle == area.GetMeta("quest_actor_handle").AsInt32()));
            Require(volumes == things.Count(actor => actor.CanUse), $"{scene} has {volumes} things to take, not {things.Count(actor => actor.CanUse)}.");
            GD.Print($"steal_house scene={scene} plates={things.Count(actor => !actor.CanUse)} things={string.Join(',', things.Where(actor => actor.CanUse).Select(actor => actor.Extras))}");
        }

        async Task Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                view.AdvanceFrame(1.0 / 60);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
            }
        }

        async Task Enter(string scene)
        {
            ScenePoint point = services.World!.GetLocator(scene, "pt_door1") ?? throw new InvalidOperationException($"No arrival point in {scene}.");
            await view.Enter(new PlayerPlacement(scene, point.Position, point.Direction));
            await Frames(5);
        }

        // The first house from this one on that has something to take and a resident.
        async Task<string> EnterByDoor(int from)
        {
            await view.EnterTown();
            foreach (string scene in houses.Skip(from))
            {
                string door = DoorOf(scene);
                if (services.Town!.Room.Find(door) == null || await LockpickCheck.Open(view, services, session, door) != null) continue;
                Task? before = view.PendingChange;
                if (!services.TryUse(camera) || view.PendingChange == null || view.PendingChange == before) continue;
                await view.PendingChange;
                await Frames(5);
                Require(services.Objects!.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase), $"{door} leads to {services.Objects.Scene}.");
                CheckDrawn(services.Objects.Scene);
                if (Things(scene).Any(actor => actor.CanUse) && Residents(scene).Length > 0) return services.Objects.Scene;
                await view.EnterTown();
            }
            throw new InvalidOperationException("No house has something to take.");
        }

        QuestActor[] Residents(string scene) => [.. quests.Actors.Where(actor => actor.IsCitizen && !actor.IsRemoved &&
            actor.ScriptName is not ("icitizen_littleboy.bin" or "icitizen_littlegirl.bin") && actor.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))];

        async Task<QuestActor> Take(string scene, bool isSeen)
        {
            QuestActor? thing = null;
            float metres = 0;
            foreach (QuestActor candidate in Things(scene).Where(actor => actor.CanUse).ToArray())
            {
                RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
                Vector3 start = player.GlobalPosition;
                try
                {
                    metres = await ShopsCheck.Approach(view, candidate, aimHeight: 0.03f);
                    thing = candidate;
                    break;
                }
                catch (InvalidOperationException error)
                {
                    GD.Print($"steal_unreached {error.Message}");
                    player.GlobalPosition = start;
                }
            }
            Require(thing != null, $"Nothing in {scene} can be reached.");
            string item = thing!.Extras!["item_".Length..^"_steal.xml".Length];
            if (item == "knife") item = "Knife";
            Vector3 feet = view.GetChildren().OfType<RoomPlayer>().Single().GlobalPosition;
            QuestActor[] residents = Residents(scene);
            foreach (QuestActor resident in residents)
            {
                Node3D model = Shown().Nodes[resident.Handle];
                Vector3 away = (model.GlobalPosition - feet) with { Y = 0 };
                model.LookAt(model.GlobalPosition + (away.IsZeroApprox() ? Vector3.Forward : away), Vector3.Up);
            }
            if (isSeen)
            {
                Node3D model = Shown().Nodes[residents[0].Handle];
                model.GlobalPosition = feet + camera.GlobalBasis.Z with { Y = 0 } * 0.5f;
                model.LookAt(feet, Vector3.Up);
            }
            if (!isSeen) await RefuseFull(scene, thing, item);
            int owned = session.Inventory.Count(item), requests = quests.Requests.Count;
            double reputation = session.State.Reputation;
            Require(Shown().TryUse(view.DialogueUi!) == thing.Handle, $"{thing.Extras} cannot be used.");
            string noise = quests.Requests.Skip(requests).Single(line => line.Contains("BroadcastSteal", StringComparison.Ordinal));
            bool answered = residents[0].IsFightingPlayer || residents[0].IsAlarmed;
            GD.Print($"steal_taken scene={scene} item={item} walked_m={metres:0.0} seen={isSeen} resident={residents[0].ScriptName} answered={answered} reputation={reputation}->{session.State.Reputation} {noise}");
            Require(thing.IsRemoved && session.Inventory.Count(item) == owned + 1, $"{item} did not reach the inventory.");
            Require(noise.EndsWith("witnesses=", StringComparison.Ordinal) != isSeen && answered == isSeen, "The resident did not answer as expected.");
            await Frames(5);
            session.Tick(1.0 / 60, sneak: false);
            Require(session.Hud.ItemText.Split("   ").Any(line => line.StartsWith("+1 ", StringComparison.Ordinal)), $"The notice says \"{session.Hud.ItemText}\".");
            CheckDrawn(scene);
            return thing;
        }

        // With no room for one more, the thing stays on the table, nobody hears a theft and the screen says why.
        async Task RefuseFull(string scene, QuestActor thing, string item)
        {
            int owned = session.Inventory.Count(item), most = session.Inventory.Catalog.Find(item)!.MaxStackSize;
            if (owned < most) Require(session.Inventory.Add(item, most - owned), $"{item} cannot be filled up to {most}.");
            session.Tick(1.0 / 60, sneak: false);
            string things = Describe(scene);
            int requests = quests.Requests.Count, changes = session.Inventory.Log.Count;
            Require(Shown().TryUse(view.DialogueUi!) == thing.Handle, $"{thing.Extras} cannot be used with a full stack.");
            await Frames(5);
            session.Tick(1.0 / 60, sneak: false);
            GD.Print($"steal_full item={item} most={most} says=\"{session.Hud.UpdateText}\"");
            Require(!thing.IsRemoved && Describe(scene) == things && session.Inventory.Count(item) == most && session.Inventory.Log.Count == changes, $"{item} was lost with a full stack.");
            Require(!quests.Requests.Skip(requests).Any(line => line.Contains("BroadcastSteal", StringComparison.Ordinal)), "A thing that stays is no theft.");
            Require(session.Hud.UpdateText.StartsWith("No room for ", StringComparison.Ordinal), "Nothing says that there is no room.");
            CheckDrawn(scene);
            if (owned < most) Require(session.Inventory.Remove(item, most - owned), $"{item} cannot be emptied again.");
            session.Tick(1.0 / 60, sneak: false);
        }

        void Survey()
        {
            foreach (string scene in houses) quests.OpenScene(scene, "scene_normal.bin");
            var counts = houses.SelectMany(Things).GroupBy(actor => actor.Extras!).OrderByDescending(group => group.Count()).ToDictionary(group => group.Key, group => group.Count());
            int plates = counts.GetValueOrDefault("item_plate.xml"), things = counts.Values.Sum() - plates;
            GD.Print($"steal_survey houses={houses.Length} things={things} plates={plates} actors={quests.Actors.Count} {string.Join(' ', counts.Select(pair => $"{pair.Key}={pair.Value}"))}");
            // 1329 and 1511 places at 0.2, 1009 at 0.05 and 225 at 0.4; plates at 0.4, and under each of the 1511 with food.
            Require(houses.Length == 234 && things is > 620 and < 790 && plates is > 1300 and < 1580, "The houses have more or fewer things than the script's chances give.");
        }

        void CheckScripts()
        {
            if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop) throw new InvalidOperationException(stop);
            Require(quests.UnknownNatives.Count == 0, "Unknown natives: " + string.Join(", ", quests.UnknownNatives));
        }
    }

    private static string DoorOf(string scene) => scene.Replace(".isc", "@door1", StringComparison.OrdinalIgnoreCase);
}
#endif
