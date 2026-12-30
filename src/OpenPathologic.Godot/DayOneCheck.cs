#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>day-one-check: the Bachelor's first day as somebody would play it. The player walks and runs with their own collisions
/// from one door to the next, uses doors and people with the ray of the use key and answers the talks. It is put down by hand only where it
/// stays stuck, and each of those places is counted and named. The day is long, so it goes in parts that can run at once: what comes before
/// a part is done too, only without the streets in between.</summary>
internal static class DayOneCheck
{
    private static SceneNavigation? _navigation;
    private static System.Numerics.Vector3[] _cells = [];

    internal static async Task Run(RoomView view, RoomScriptServices services, PlayerSession session, string directory, string part)
    {
        QuestWorld quests = services.World!.Quests!;
        RoomPlayer player = view.GetChildren().OfType<RoomPlayer>().Single();
        Camera3D camera = view.GetViewport().GetCamera3D();
        RoomDialogue panel = view.DialogueUi!;
        var problems = new List<string>();
        double walked = 0;
        bool isWalking = true;
        bool isFighting = false;

        await Frames(30);
        await Talk("Eva");
        await Leave();
        await Burn();
        await (part switch
        {
            "1" => Morning(),
            "2" => Noon(),
            "3" => Evening(),
            "4" => Ground(),
            "5" => Powder(),
            "6" => Visits(),
            _ => Whole()
        });

        if (quests.Requests.FirstOrDefault(line => line.Contains("script stopped", StringComparison.Ordinal)) is { } stop) problems.Add(stop);
        if (quests.UnknownNatives.Count != 0) problems.Add("unknown natives " + string.Join(", ", quests.UnknownNatives));
        foreach (string problem in problems) GD.Print($"day_one_problem {problem}");
        GD.Print($"day_one part={part} walked_m={walked:0} ended={services.Host.Clock.Day} {services.Host.Clock.TimeOfDay:HH:mm} problems={problems.Count}");
        if (problems.Count != 0) throw new InvalidOperationException($"{problems.Count} problems in the day.");
        GD.Print("Day one check passed.");

        async Task Morning()
        {
            await Visit("cot_georg@door1", "Georg");
            Stage("d1q01", 1);
            await Visit("cot_maria@door1", "Maria");
            await Visit("cot_viktor@door1", "Viktor");
            Stage("d1q01", 2);
        }

        async Task Noon()
        {
            bool walks = isWalking;
            isWalking = false;
            await Morning();
            isWalking = walks;
            await NoonOnly();
        }

        async Task NoonOnly()
        {
            await TalkOutside(actor => actor.ScriptName == "quest_d1_01_patrol.bin", "patrol");
            Stage("d1q01", 3);
            await Visit("cot_alexandr@door1", "Alexandr");
            Stage("d1q01", 4);
            await Visit("cot_julia@door1", "Julia");
            Stage("d1q01", 5);
        }

        async Task Evening()
        {
            isWalking = false;
            await Noon();
            isWalking = true;
            await EveningOnly();
        }

        async Task EveningOnly()
        {
            await Visit("cot_bigvlad@door1", "BigVlad");
            Stage("d1q01", 6);
            await TalkOutside(actor => actor.Name == "pers_birdmask", "bird mask");
            await TalkOutside(actor => actor.Name == "pers_whitemask", "white mask");
            if (await Enter("house_vlad@door1"))
            {
                await Talk("MladVlad");
                // The first time he speaks of the butcher. Asked again, the second answer is the one about Isidor.
                await Talk("MladVlad", null, 1);
                await Leave();
            }
            Stage("d1q01", 7);
            if (quests.Actors.Any(actor => actor.ScriptName == Combat.RunnerScript && !actor.IsRemoved)) problems.Add("the Morlok still waits at the door of Vlad the Younger");
            await Visit("cot_viktor@door1", "Isidor", "NPC_Rubin");
            Stage("d1q01", 8);
            await Visit("cot_georg@door1", "Georg");
            Stage("d1q01", 1000);
        }

        // What lies on the ground: the two dead of the street and what the graves have.
        async Task Ground()
        {
            foreach (string corpse in new[] { "d1_corpse1", "d1_corpse2" }) await UseThing(quests.Find(corpse), corpse);
            foreach (QuestActor food in quests.Actors.Where(actor => actor is { ScriptName: "actor_item_stat.bin", IsRemoved: false }).ToArray())
            {
                await UseThing(food, food.Extras!);
                if (!food.IsRemoved) problems.Add($"{food.Extras} at {food.Position} was not taken");
            }
        }

        async Task Powder()
        {
            isWalking = false;
            await Visit("cot_georg@door1", "Georg");
            isWalking = true;
            await PowderOnly();
        }

        async Task PowderOnly()
        {
            await Visit("cot_lara@door1", "Lara");
            Stage("d1q04", 1);
            if (!await Enter("r2_house_2_02@door1")) return;
            foreach (QuestActor guard in quests.Actors.Where(actor => !actor.IsRemoved && actor.ScriptName?.StartsWith("quest_d1_04_doberman", StringComparison.Ordinal) == true).ToArray())
            {
                await TalkWith(Shown().Nodes[guard.Handle], guard.Point ?? guard.Name, [0]);
                if (guard.IsFighting) problems.Add($"{guard.Name} fights who only talked");
            }
            await UseThing(quests.Actors.FirstOrDefault(actor => !actor.IsRemoved && actor.Extras == "d1q04_item_powder.xml"), "powder");
            if (session.Inventory.Count("powder") != 1) problems.Add("the powder was not taken");
            await Leave();
            await Visit("cot_lara@door1", "Lara");
            Stage("d1q04", 1000);
        }

        async Task Visits()
        {
            isWalking = false;
            await Visit("cot_georg@door1", "Georg");
            isWalking = true;
            await Visit("house_vlad@door1", "MladVlad");
            Stage("d1q03", 1);
            await Visit("cot_anna@door1", "Anna");
            await Visit("dt_house_1_04@door1", "Ospina");
        }

        // Every quest, errand and visit in one go, on foot, saving after each. Nothing may be left behind by what is over.
        async Task Whole()
        {
            string save = ProjectSettings.GlobalizePath("user://checks/day-one-check.json");
            Left("burn");
            foreach ((string name, Func<Task> go) in new (string, Func<Task>)[] { ("morning", Morning), ("powder", PowderOnly), ("noon", NoonOnly), ("ground", Ground),
                ("evening", EveningOnly), ("anna", () => Visit("cot_anna@door1", "Anna")), ("ospina", () => Visit("dt_house_1_04@door1", "Ospina")) })
            {
                await go();
                if (view.QuickSave(save) is var answer && answer != "Game saved.") problems.Add($"no save after {name}: {answer}");
                Left(name);
            }
            File.Delete(save);
        }

        void Left(string after)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            GD.Print($"day_one_left_behind after={after} time={services.Host.Clock.TimeOfDay:HH:mm} managed_mb={GC.GetTotalMemory(false) >> 20} " +
                $"engine_mb={Performance.GetMonitor(Performance.Monitor.MemoryStatic) / 1048576:F0} objects={Performance.GetMonitor(Performance.Monitor.ObjectCount)} " +
                $"resources={Performance.GetMonitor(Performance.Monitor.ObjectResourceCount)} nodes={Performance.GetMonitor(Performance.Monitor.ObjectNodeCount)} " +
                $"orphans={Performance.GetMonitor(Performance.Monitor.ObjectOrphanNodeCount)} actors={quests.Actors.Count} requests={quests.Requests.Count}");
        }

        async Task Burn()
        {
            QuestActors town = Shown();
            QuestActor? trigger = quests.Find("d1q01_trigger");
            if (trigger == null || !town.Areas.TryGetValue(trigger.Handle, out TriggerArea? area))
            {
                problems.Add("no film at the fire");
                return;
            }
            Vector3 fire = RoomGeometry.PositionMeters(area.Center);
            await WalkTo(fire with { Y = player.GlobalPosition.Y }, "the fire", 0.6f, () => town.Playback != null);
            await Frames(5);
            if (town.Playback == null) problems.Add("the film of the fire did not start");
            else
            {
                town.Playback.Skip();
                for (int i = 0; i < 300 && town.Playback != null; i++) await Frames(1);
            }
            GD.Print($"day_one film_over={town.Playback == null} at={player.GlobalPosition}");
        }

        void Stage(string quest, int wanted)
        {
            object? now = services.World!.Variables.GetValueOrDefault(quest);
            GD.Print($"day_one_stage {quest}={now} time={services.Host.Clock.TimeOfDay:HH:mm}");
            if (!Equals(now, wanted)) problems.Add($"{quest} is {now}, not {wanted}");
        }

        async Task Visit(string door, string npc, string? name = null, params int[] replies)
        {
            if (!await Enter(door)) return;
            await Talk(npc, name, replies);
            await Leave();
        }

        async Task<bool> Enter(string door)
        {
            ScenePointOf(door, out Vector3 before, out Vector3 leaf);
            if (isWalking) await WalkTo(before, door, 0.35f);
            else await PutDown(before);
            Task<RoomPlayer>? last = view.PendingChange;
            await Use(() => view.PendingChange != last, leaf, door);
            if (view.PendingChange == last)
            {
                problems.Add($"{door} does not open at {player.GlobalPosition}");
                return false;
            }
            await view.PendingChange!;
            await Frames(10);
            GD.Print($"day_one_enter door={door} scene={services.Objects!.Scene} feet={player.GlobalPosition}");
            return true;
        }

        async Task PutDown(Vector3 place)
        {
            player.GlobalPosition = place + Vector3.Up * 0.05f;
            view.Collisions.Update(view.Active, place);
            await Frames(10);
        }

        // The player stands where the people who leave that house appear; the leaf is behind that place.
        void ScenePointOf(string door, out Vector3 before, out Vector3 leaf)
        {
            var point = WorldStart.FindLocator(services.Home!.Room.OutdoorPoints!, "pt_" + door) ?? throw new InvalidOperationException($"No point for {door}.");
            before = RoomGeometry.PositionMeters(point.Position);
            leaf = Body(door) is { } body ? Center(body) : before - RoomGeometry.ConvertVector(point.Direction).Normalized();
        }

        CollisionObject3D? Body(string name) => view.Active.FindChildren("*", nameof(CollisionObject3D), owned: false).OfType<CollisionObject3D>()
            .FirstOrDefault(body => body.HasMeta(RoomBuilder.ActorMeta) && body.GetMeta(RoomBuilder.ActorMeta).AsString().Equals(name, StringComparison.OrdinalIgnoreCase));

        static Vector3 Center(CollisionObject3D body)
        {
            var shape = body.GetChildren().OfType<CollisionShape3D>().First();
            return shape.GlobalTransform * shape.Shape.GetDebugMesh().GetAabb().GetCenter();
        }

        async Task Leave()
        {
            ObjectNatives exit = services.Objects!.Objects.First(item => item.Definition.Script == "indoor_door.bin");
            Vector3 leaf = Center(Body(exit.Name)!);
            await WalkTo(leaf + Vector3.Down, exit.Name, 1.1f);
            Task<RoomPlayer>? last = view.PendingChange;
            await Use(() => view.PendingChange != last, leaf, exit.Name);
            if (view.PendingChange == last)
            {
                problems.Add($"{exit.Name} does not let the player out from {player.GlobalPosition}");
                await view.EnterTown();
            }
            else await view.PendingChange!;
            await Frames(10);
            GD.Print($"day_one_left door={exit.Name} feet={player.GlobalPosition}");
        }

        async Task Talk(string npc, string? name = null, params int[] replies)
        {
            name ??= "NPC_" + npc;
            if (Body(name) is { } body) await TalkWith(body, name, replies);
            else if (quests.Actors.FirstOrDefault(actor => !actor.IsRemoved && actor.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && Shown().Nodes.ContainsKey(actor.Handle)) is { } actor)
                await TalkWith(Shown().Nodes[actor.Handle], name, replies);
            else problems.Add($"{name} is not in {services.Objects!.Scene}");
        }

        async Task TalkOutside(Func<QuestActor, bool> who, string name)
        {
            QuestActor? actor = quests.Actors.FirstOrDefault(each => !each.IsRemoved && Shown().Nodes.ContainsKey(each.Handle) && who(each));
            if (actor == null) problems.Add($"the {name} is not in the street");
            else
            {
                Node3D body = Shown().Nodes[actor.Handle];
                if (!isWalking) await PutDown(body.GlobalPosition - body.GlobalBasis.Z * 1.5f);
                await TalkWith(body, name, []);
            }
        }

        async Task TalkWith(Node3D body, string name, int[] replies)
        {
            await WalkTo(Feet(body), name, 1.15f, target: () => Feet(body));
            for (int attempt = 0; attempt < 4 && !panel.Visible; attempt++)
            {
                await Use(() => panel.Visible, Feet(body) + Vector3.Up * 1.3f, name);
                // Some get up first (Viktor).
                if (!panel.Visible) await Frames(120);
            }
            if (!panel.Visible)
            {
                problems.Add($"{name} does not talk to who stands at {player.GlobalPosition}");
                return;
            }
            int turns = 0, waited = 0, longest = 0;
            for (; panel.Visible && turns < 100; turns++)
            {
                waited = 0;
                for (; !panel.IsShown && waited < 300; waited++) await Frames(1);
                longest = Math.Max(longest, waited);
                if (panel.Visible && !panel.IsShown) problems.Add($"the window of {name} never came");
                if (!panel.HasVisibleText) problems.Add($"{name} shows no text at turn {turns}");
                Dialogue open = quests.Dialogue.IsOpen ? quests.Dialogue : services.Objects!.Dialogue;
                if (replies.Length > 0) GD.Print($"day_one_replies {turns}: {string.Join(" | ", open.Replies.Select(reply => reply.Text))}");
                panel.SelectReply(Key.Key1 + (turns < replies.Length ? replies[turns] : 0));
                await Frames(6);
            }
            if (panel.Visible) problems.Add($"{name} does not end the talk");
            GD.Print($"day_one_talk name={name} turns={turns} longest_wait_frames={longest} time={services.Host.Clock.TimeOfDay:HH:mm}");
            await Frames(30);
            // Talks open the map, the list of people or a trade.
            for (int i = 0; i < 4 && session.HasOpenWindow; i++)
            {
                GD.Print($"day_one_window after={name} map={session.Journal?.Visible} people={session.People.Visible} items={session.Items.Visible}");
                if (session.People.Visible) session.TogglePeople();
                else if (session.Items.Visible) session.ToggleInventory();
                else session.ToggleJournal(session.Journal?.IsMap == true ? Key.M : session.Journal?.IsLetters == true ? Key.L : Key.J);
                await Frames(30);
            }
            if (session.HasOpenWindow) problems.Add($"a window stays open after {name}");
            TalkCamera.Finish(view.GetTree());
        }

        static Vector3 Feet(Node3D body) => body is CollisionObject3D ? body.GlobalPosition + Vector3.Down * 0.85f : body.GlobalPosition;

        async Task UseThing(QuestActor? actor, string name)
        {
            if (actor?.Position is not { } place)
            {
                problems.Add($"{name} is not there");
                return;
            }
            // What can be picked up is not among the drawn people.
            Vector3 at = Shown().Nodes.TryGetValue(actor.Handle, out Node3D? node) ? node.GlobalPosition : RoomGeometry.PositionMeters(place);
            await WalkTo(at, name, 1f);
            // From seven on, the burning at the stake begins when somebody comes near the two dead: it is watched first.
            int watched = 0;
            for (; Shown().BurnCamera != null && watched < 60 * 180; watched++)
            {
                view.AdvanceFrame(1.0 / 60);
                await Frames(1);
            }
            if (watched > 0) GD.Print($"day_one_scene seconds={watched / 60} over={Shown().BurnCamera == null}");
            if (Shown().BurnCamera != null) problems.Add("the scene at the stake does not end");
            bool used = false;
            for (int i = 0; i < 5 && !used; i++)
            {
                Look(at + Vector3.Up * (0.05f + 0.1f * i));
                await Frames(2);
                used = Shown().TryUse(panel) == actor.Handle;
            }
            if (!used) problems.Add($"{name} cannot be used from {player.GlobalPosition}, it is at {at}");
            await Frames(3);
            session.Refresh();
            GD.Print($"day_one_thing name={name} used={used} window={session.Items.Visible} at={at}");
            if (session.Items.Visible)
            {
                ContainerClicks.Empty(session.Items);
                if (session.Items.Visible) session.Items.Close();
            }
        }

        // With what the player has in hand from the start. The wounds are counted and healed: how hard the fight is, is not judged here.
        async Task Fight(QuestActor enemy)
        {
            isFighting = true;
            Node3D body = Shown().Nodes[enemy.Handle];
            double wounds = 0;
            int blows = 0;
            for (; blows < 80 && !enemy.IsDead; blows++)
            {
                if (Flat(body.GlobalPosition - player.GlobalPosition) > 1.3f) await WalkTo(body.GlobalPosition, enemy.Name, 1.1f, () => enemy.IsDead, () => body.GlobalPosition);
                Look(body.GlobalPosition + Vector3.Up);
                await Frames(42);
                Look(body.GlobalPosition + Vector3.Up);
                Shown().TryAttack();
                wounds += 1 - session.State.Health;
                session.State.Health = 1;
            }
            GD.Print($"day_one_fight with={enemy.ScriptName} blows={blows} dead={enemy.IsDead} wounds={wounds:0.00}");
            if (!enemy.IsDead) problems.Add($"{enemy.Name} does not die");
            isFighting = false;
        }

        void Look(Vector3 target)
        {
            Vector3 to = target - player.Eyes.GlobalPosition;
            player.Rotation = Vector3.Up * MathF.Atan2(-to.X, -to.Z);
            player.Eyes.Rotation = Vector3.Right * MathF.Atan2(to.Y, new Vector2(to.X, to.Z).Length());
        }

        // Presses the use key looking at the target, a little up and down and to the sides as one does.
        async Task Use(Func<bool> isDone, Vector3 target, string name)
        {
            foreach (Vector3 offset in new[] { Vector3.Zero, Vector3.Down * 0.4f, Vector3.Up * 0.3f, Vector3.Left * 0.3f, Vector3.Right * 0.3f, Vector3.Forward * 0.3f, Vector3.Back * 0.3f })
            {
                Look(target + offset);
                await Frames(2);
                if (!player.TryUseDoor() && services.TryUse(player.Eyes)) session.AfterUse(services.Objects!);
                if (!isDone() && view.Active.GetChildren().OfType<QuestActors>().SingleOrDefault() is { } shown && !shown.IsQueuedForDeletion()) shown.TryUse(panel);
                panel.Refresh();
                if (isDone()) return;
                await Frames(1);
            }
        }

        // Runs to a place along the walk graph of the scene.
        async Task WalkTo(Vector3 goal, string name, float reach, Func<bool>? until = null, Func<Vector3>? target = null)
        {
            Vector3 from = player.GlobalPosition;
            Queue<Vector3> path = Route(goal);
            GD.Print($"day_one_route to={name} points={path.Count} from={from} goal={goal}");
            // Progress is a point reached or a shorter way to the next one.
            float nearest = float.MaxValue;
            int still = 0, rescues = 0, plans = 0;
            // How many points at the end come from the graph. The planned ones before them hug the corners.
            int graph = view.TownPlayer != null ? path.Count : 0;
            for (int frame = 0; frame < 60 * 400; frame++)
            {
                if (until?.Invoke() == true) break;
                // Somebody attacks on the way.
                if (!isFighting && quests.Actors.FirstOrDefault(actor => actor is { IsFightingPlayer: true, IsDead: false, IsRemoved: false } && Shown().Nodes.ContainsKey(actor.Handle)) is { } attacker)
                {
                    await Fight(attacker);
                    path = Route(goal);
                    graph = view.TownPlayer != null ? path.Count : 0;
                    nearest = float.MaxValue;
                }
                if (target != null) goal = target();
                Vector3 feet = player.GlobalPosition;
                bool isLevel = Math.Abs(feet.Y - goal.Y) < 1.6f;
                if (isLevel && Flat(goal - feet) < reach) break;
                while (path.Count > 0 && Flat(path.Peek() - feet) < (path.Count > graph ? 0.12f : 0.3f))
                {
                    path.Dequeue();
                    nearest = float.MaxValue;
                    still = 0;
                }
                Vector3 next = path.Count > 0 ? path.Peek() : goal;
                Vector3 to = next - feet;
                player.Rotation = Vector3.Up * MathF.Atan2(-to.X, -to.Z);
                // One second blocked: a door leaf, a jump or a step aside, as a person would try.
                Vector2 input = Vector2.Up;
                if (still is 2 or 4) input = new Vector2(still % 2 == 0 ? 1 : -1, -0.6f);
                bool jump = still == 3 && frame % 45 == 20;
                view.AdvanceFrame(1.0 / 60);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                if (view.TownPlayer != null) view.Collisions.Update(view.Active, player.Position);
                player.Walk(input, 1f / 60, run: view.TownPlayer != null, jump: jump);
                walked += Flat(player.GlobalPosition - feet);
                if (frame % 45 != 44) continue;
                float left = Flat(next - player.GlobalPosition);
                still = left > nearest - 0.3f ? still + 1 : 0;
                nearest = Math.Min(nearest, left);
                if (still == 1)
                {
                    Look(next + Vector3.Up * 1.4f);
                    if (player.AimedDoor() is not null) player.TryUseDoor();
                    player.Eyes.Rotation = Vector3.Zero;
                }
                // A point of the graph can lie in a step or a wall: the next ones will do.
                for (int skip = 0; still == 2 && skip < 3 && plans < 20; skip++)
                {
                    bool isLast = skip >= path.Count - 1;
                    if (Plan(isLast ? goal : path.ElementAt(skip), isLast ? reach : 0.3f) is { } around)
                    {
                        graph = Math.Min(graph, Math.Max(0, path.Count - skip - 1));
                        path = new(around.Concat(path.Skip(skip + 1)));
                        nearest = float.MaxValue;
                        still = 0;
                        plans++;
                    }
                    if (isLast) break;
                }
                if (still < 6) continue;
                still = 0;
                problems.Add($"stuck on the way to {name} at {player.GlobalPosition}, next {next}{(Blocker(next) is { } blocker ? ", by " + blocker : "")}");
                GD.Print($"day_one_stuck to={name} at={player.GlobalPosition} next={next} by={Blocker(next)}");
                if (++rescues > 6) break;
                player.GlobalPosition = next + Vector3.Up * 0.2f;
                player.Velocity = Vector3.Zero;
                if (path.Count > 0) path.Dequeue();
                nearest = float.MaxValue;
            }
            player.Eyes.Rotation = Vector3.Zero;
            GD.Print($"day_one_walk to={name} plans={plans} from={from} at={player.GlobalPosition} goal={goal} time={services.Host.Clock.TimeOfDay:HH:mm}");
            if (until?.Invoke() != true && (Flat(goal - player.GlobalPosition) > reach + 0.1f || Math.Abs(goal.Y - player.GlobalPosition.Y) > 1.6f))
                problems.Add($"{name} was not reached: {player.GlobalPosition}, not {goal}");
        }

        string? Blocker(Vector3 next)
        {
            Vector3 to = (next - player.GlobalPosition).Slide(Vector3.Up);
            if (to.IsZeroApprox()) return null;
            using var hit = new KinematicCollision3D();
            return player.TestMove(player.GlobalTransform, to.Normalized() * 0.3f, hit) && hit.GetCollider() is Node node ? $"{node.GetParent()?.Name}/{node.Name}" : null;
        }

        // The walk graph of the town, from and to its cells nearest the two places. The houses have none: there the way is planned.
        Queue<Vector3> Route(Vector3 goal)
        {
            if (view.TownPlayer == null) return new(Plan(goal, 0.6f) ?? []);
            if (_navigation == null)
            {
                using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
                _navigation = SceneNavigation.Read(scenes, services.World!.Hero.Town)!;
                _cells = [.. _navigation.Graph.Cells.Select(cell => cell.Vertices.Aggregate(System.Numerics.Vector3.Zero, (sum, vertex) => sum + vertex) / cell.Vertices.Count)];
            }
            foreach (System.Numerics.Vector3 start in Near(player.GlobalPosition))
                foreach (System.Numerics.Vector3 end in Near(goal))
                    if (_navigation.FindPath(start, end) is { Count: > 0 } found) return new(found.Prepend(start).Select(RoomGeometry.PositionMeters));
            return new();

            IEnumerable<System.Numerics.Vector3> Near(Vector3 place) => _cells.OrderBy(cell => System.Numerics.Vector3.DistanceSquared(cell, Scene(place))).Take(8);
        }

        // A way for the player's body over the floors around, on a grid of 20 cm, or null. Doors count as open.
        List<Vector3>? Plan(Vector3 goal, float reach)
        {
            const float cell = 0.2f;
            var space = player.GetWorld3D().DirectSpaceState;
            using var body = new CapsuleShape3D { Radius = RoomPlayer.RadiusMeters, Height = 1.3f };
            using var query = new PhysicsShapeQueryParameters3D { Shape = body, CollisionMask = player.CollisionMask, Exclude = [player.GetRid()] };
            using var ray = PhysicsRayQueryParameters3D.Create(Vector3.Zero, Vector3.Zero, player.CollisionMask, [player.GetRid()]);
            var pending = new PriorityQueue<(int, int, int), float>();
            var known = new Dictionary<(int X, int Z, int Y), (Vector3 At, float Cost, (int, int, int)? Before)>();
            Vector3 origin = player.GlobalPosition;
            (int, int, int) first = (0, 0, 0);
            known[first] = (origin, 0, null);
            pending.Enqueue(first, 0);
            var closed = new HashSet<(int, int, int)>();
            while (pending.TryDequeue(out var key, out _) && closed.Count < (view.TownPlayer != null ? 6000 : 30000))
            {
                if (!closed.Add(key)) continue;
                (Vector3 at, float cost, _) = known[key];
                if (Flat(goal - at) <= reach && Math.Abs(goal.Y - at.Y) < 1.6f)
                {
                    var way = new List<Vector3>();
                    for ((int, int, int)? each = key; each is { } step; each = known[step].Before) way.Add(known[step].At);
                    way.Reverse();
                    return way;
                }
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (dx == 0 && dz == 0) continue;
                        int x = key.Item1 + dx, z = key.Item2 + dz;
                        Vector3 to = new(origin.X + x * cell, at.Y, origin.Z + z * cell);
                        ray.From = to + Vector3.Up * 0.4f;
                        ray.To = to + Vector3.Down * 0.5f;
                        using var floor = space.IntersectRay(ray);
                        if (floor.Count == 0 || floor["normal"].AsVector3().Y < 0.5f) continue;
                        to.Y = floor["position"].AsVector3().Y;
                        if (to.Y - at.Y > 0.29f) continue;
                        (int X, int Z, int Y) next = (x, z, Mathf.RoundToInt((to.Y - origin.Y) / 0.6f));
                        float total = cost + (to - at).Length();
                        if (closed.Contains(next) || known.TryGetValue(next, out var old) && old.Cost <= total) continue;
                        query.Transform = new Transform3D(Basis.Identity, to + Vector3.Up * 1f);
                        if (space.IntersectShape(query, 4).Any(hit => hit["collider"].AsGodotObject() is not RoomDoor)) continue;
                        known[next] = (to, total, key);
                        pending.Enqueue(next, total + (goal - to).Length());
                    }
            }
            // Where it gave up, for the report.
            Vector3 best = known.Values.OrderBy(each => each.At.DistanceSquaredTo(goal)).First().At;
            GD.Print($"day_one_no_plan from={origin} goal={goal} seen={closed.Count} nearest={best}");
            return null;
        }

        static System.Numerics.Vector3 Scene(Vector3 value) => new System.Numerics.Vector3(value.X, value.Y, -value.Z) * RoomGeometry.UnitsPerMeter;

        static float Flat(Vector3 value) => value.Slide(Vector3.Up).Length();

        QuestActors Shown() => view.Active.GetChildren().OfType<QuestActors>().Single();

        Task Frames(int count) => AnnaQuestCheck.Pass(view, count);
    }
}
#endif
