#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

// The day1-quests first-choice run in one world, with real models, use rays and panel replies.
// Jump between scenes and speakers, as in npc-talk-check. Door traversal has its own check.
internal static class TownQuestsCheck
{
    internal static async Task Run(TownView root, string directory, bool visitButcher)
    {
        var script = Imported.World(Protagonist.Bachelor) ?? throw new UnsupportedFormatException("Missing world import.");
        var (start, host, world) = RoomScriptServices.StartWorld(directory, script, GameClock.NewGame(), Imported.Quests);
        QuestWorld quests = world.Quests!;
        PlayerSession? session = visitButcher ? PlayerSession.Create(root, directory, host.Clock, host.Advance, manual: true, world) : null;
        double combatSeconds = 0;
        double fireSeconds = 0;
        var town = new Node3D();
        root.AddChild(town);
        var collisions = new TownCollisions();
        Transform3D marker = TownBuilder.Build(town, directory, false, collisions);
        await Physics();
        RoomPlayer player = TownBuilder.SpawnPlayer(root, marker);
        Camera3D camera = root.GetViewport().GetCamera3D();
        QuestActors shown = QuestActors.Show(town, directory, quests, player);
        var panel = new RoomDialogue(quests.Dialogue, player, directory);
        root.AddChild(panel);
        QuestActor lamp = quests.Find("d1q01_light")!;
        OmniLight3D light = shown.Nodes[lamp.Handle].GetChildren().OfType<OmniLight3D>().First();
        Color original = light.LightColor;
        var initialScale = quests.Find("bochka_lights")?.LightScale;
        await Advance(0.25);
        if (light.LightEnergy <= 0 || light.LightColor == original || quests.Now != 0.25)
            throw new InvalidOperationException("The fire light did not flicker.");
        await CheckTownFiresAndBarricade();
        TownAmbience ambience = TownAmbience.Attach(town, directory, player, host.Clock);
        var fires = ambience.GetChildren().OfType<CpuParticles3D>().ToList();
        var barrels = shown.Nodes[quests.Find("bochka_lights")!.Handle].GetChildren().OfType<OmniLight3D>().ToArray();
        var altar = shown.Nodes[quests.Find("altar_light")!.Handle].GetChildren().OfType<OmniLight3D>().ToArray();
        if (barrels.Length != 3 || altar.Length != 4 || barrels.Concat(altar).Any(source => fires.Count(fire => source.Position.DistanceTo(fire.Position) <= 1f) != 1))
            throw new InvalidOperationException("Missing fire under a warehouse or altar light.");
        QuestActor bonfire = quests.Actors.Single(a => a.Point == "pt_d1q01_fire");
        if (fires.Count != 7 || shown.Nodes[bonfire.Handle] is not CpuParticles3D questFire ||
            questFire.Position != RoomGeometry.PositionMeters(bonfire.Position!.Value))
            throw new InvalidOperationException("Missing warehouse or quest fire.");
        fires.Add(questFire);
        foreach (var fire in fires)
        {
            if (!fire.Emitting || fire.Amount != 40 || fire.Lifetime != 1 ||
                (fire.Mesh as QuadMesh)?.Material is not StandardMaterial3D { AlbedoTexture: not null, ParticlesAnimHFrames: 2, ParticlesAnimVFrames: 2 })
                throw new InvalidOperationException($"Invalid fire emitter at {fire.Position}.");
        }
        GD.Print($"emitters={fires.Count}");
        GD.Print($"fire_m={light.Position} energy={light.LightEnergy}");

        // ENG-33 D1-AC: the intro cutscene ends beside the fire (its area and camera have their own check) and places
        // Morlok and the worker there. They are drawn at their points and idle by script. With --butcher Morlok is used.
        // Entering the d1q01_trigger area starts the camera path; skipping it ends the cutscene, which removes the two
        // cutscene models and sends cutscene_end. Playback pauses the simulation, so it adds no quest time.
        TriggerArea fireArea = shown.Areas[quests.Find("d1q01_trigger")!.Handle];
        QuestActor burn = quests.Find("cutscene_d1_01") ?? throw new InvalidOperationException("Missing burn trigger.");
        if (shown.BurnArea is not (int handle, TriggerArea burnArea) || handle != burn.Handle ||
            burnArea.Planes.Count != 8 || !burnArea.Contains(burnArea.Center))
            throw new InvalidOperationException("Invalid burn trigger.");
        player.Position = RoomGeometry.PositionMeters(fireArea.Center) with { Y = player.Position.Y };
        for (int i = 0; i < 10 && shown.Playback == null; i++) await Physics();
        if (shown.Playback == null) throw new InvalidOperationException("The fire area did not start the cutscene.");
        shown.Playback.Skip();
        for (int i = 0; i < 20 && shown.Playback != null; i++) await Physics();
        if (shown.Playback != null || quests.Find("cs_d1q01_morlok") != null || quests.Find("pers_morlok") == null)
            throw new InvalidOperationException("The cutscene did not end with Morlok and the worker placed.");
        QuestActor[] firemen = [quests.Find("pers_morlok")!, quests.Find("pers_worker")!];
        foreach (QuestActor fireman in firemen)
        {
            if (fireman == null || fireman.Position is not { } at || !shown.Nodes.TryGetValue(fireman.Handle, out Node3D? figure) ||
                figure.Position.DistanceTo(RoomGeometry.PositionMeters(at)) > 0.001f)
                throw new InvalidOperationException("A fire actor is missing or not at its point.");
        }
        // The worker's joint frames are not rigid: QuestActors retries them with rigid frames (ENG-33 D1-AD), so both idle by script.
        bool morlokIdle = false;
        bool workerIdle = false;
        for (int i = 0; i < 60 && !(morlokIdle && workerIdle); i++)
        {
            await Advance(1);
            fireSeconds += 1;
            morlokIdle = CharacterAnimation.Played.Keys.Any(key => key.Actor == "pers_morlok" && key.Clip.StartsWith("idle", StringComparison.Ordinal));
            workerIdle = CharacterAnimation.Played.Keys.Any(key => key.Actor == "pers_worker" && key.Clip.StartsWith("idle", StringComparison.Ordinal));
        }
        if (!morlokIdle || !workerIdle || CharacterAnimation.Player(shown.Nodes[firemen[1].Handle]) == null)
            throw new InvalidOperationException("No idle animation for pers_morlok or pers_worker.");
        GD.Print($"fire_actors={string.Join(',', firemen.Select(a => a.Name))} morlok_idle={morlokIdle} worker_idle={workerIdle} worker_animated=True");
        if (visitButcher)
        {
            // Playtest map teleport: a click on the map, 30 m east of the fire, stands the player on the ground there.
            Vector3 before = player.Position;
            session!.ToggleJournal(Key.M);
            System.Numerics.Vector3 spot = bonfire.Position!.Value + System.Numerics.Vector3.UnitX * 3000;
            TownMapView map = session.Journal!.TownMap!;
            map.Pick(map.ToView(map.ToMap(spot.X, spot.Z)));
            Vector3 expected = RoomGeometry.PositionMeters(spot);
            if (session.Journal.Visible || new Vector2(player.Position.X - expected.X, player.Position.Z - expected.Z).Length() > 1 ||
                player.Position.DistanceTo(before) < 20 || player.Velocity != Vector3.Zero)
                throw new InvalidOperationException($"Map click did not teleport the player: {player.Position} expected near {expected}.");
            GD.Print($"map_teleport_check from={before} to={player.Position}");
            player.Position = before;
            QuestActor morlok = firemen[0];
            Node3D morlokModel = shown.Nodes[morlok.Handle];
            collisions.Update(town, morlokModel.Position);
            await UseActor(shown, morlok, 1, Vector3.Left);
            if (!quests.Requests.Contains("pers_morlok: SendPlayerEnemy player=1 enemy=" + morlok.Handle.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                throw new InvalidOperationException("Morlok did not challenge the player.");
            // ENG-47a: the quest passes the challenge on to the worker, and both fight (brawl-check fights them to the end).
            if (firemen.Any(each => !each.IsFightingPlayer || !each.IsFighter) || quests.Combat.Enemy != null)
                throw new InvalidOperationException("Morlok's challenge did not start the fight with both.");
            GD.Print("morlok challenge fighting=both");
            player.Position = before;
        }

        // ENG-33 D1-AD: the two street corpses the town scene declares have a use volume. With the inventory (--butcher) using
        // one moves its Extras items to the player.
        QuestActor[] corpses = [quests.Find("d1_corpse1")!, quests.Find("d1_corpse2")!];
        if (corpses.Any(c => c == null || !c.CanUse || !shown.Nodes.ContainsKey(c.Handle)))
            throw new InvalidOperationException("A street corpse is missing or has no use volume.");
        if (visitButcher)
        {
            Inventory inventory = world.Inventory ?? throw new InvalidOperationException("Missing inventory.");
            int[] expectedAmmo = [3, 2];
            for (int i = 0; i < corpses.Length; i++)
            {
                Vector3 at = shown.Nodes[corpses[i].Handle].Position;
                collisions.Update(town, at);
                int ammo = inventory.Count("revolver_ammo");
                // A body can lie against a wall: use it from the first side where the ray reaches it.
                int? used = null;
                foreach (Vector3 side in new[] { Vector3.Forward, Vector3.Back, Vector3.Left, Vector3.Right })
                {
                    player.Position = at + side * 0.8f;
                    camera.LookAt(at);
                    await Physics();
                    if ((used = shown.TryUse(panel)) != null) break;
                }
                // ENG-43m: using a corpse opens the container window with the items of its Extras; nothing moves until the player takes.
                InventoryWindow loot = session!.Items;
                session.Refresh();
                if (used != corpses[i].Handle || !loot.Visible || loot.Stock is not { } body ||
                    !body.Name.Equals(corpses[i].Name, StringComparison.OrdinalIgnoreCase) || body.Items.Count != (i == 0 ? 1 : 2) ||
                    inventory.Count("revolver_ammo") != ammo ||
                    !quests.Requests.Contains($"{corpses[i].Name}: Barter user=1 items={(i == 0 ? 1 : 2)}"))
                    throw new InvalidOperationException($"Using {corpses[i].Name} did not open its items.");
                // The first stack by slot, then close with the rest still on the body; using it again finds the same stock.
                string first = loot.StockSlot(0)!;
                // One unit per click: click until the first stack is gone.
                int units = body.Items[0].Count, left = body.Items.Count - 1;
                bool taken = true;
                for (int click = 0; click < units; click++) taken &= loot.TakeSlot(0);
                if (!taken || body.Items.Count != left || body.Items.Count != (i == 0 ? 0 : 1)) throw new InvalidOperationException($"Slot take failed on {corpses[i].Name}.");
                loot.Close();
                if (i == 1)
                {
                    Vector3 here = player.Position;
                    if (shown.TryUse(panel) != corpses[i].Handle) throw new InvalidOperationException($"{corpses[i].Name} cannot be used twice.");
                    session.Refresh();
                    if (loot.Stock != body || body.Items.Count != 1)
                        throw new InvalidOperationException($"{corpses[i].Name} was not kept between uses.");
                    ContainerClicks.Empty(loot);
                    if (loot.Visible || body.Items.Count != 0) throw new InvalidOperationException($"Take all failed on {corpses[i].Name}.");
                    player.Position = here;
                }
                if (inventory.Count("revolver_ammo") != ammo + expectedAmmo[i])
                    throw new InvalidOperationException($"{corpses[i].Name} gave the wrong ammunition.");
                GD.Print($"corpse={corpses[i].Name} first_slot={first} revolver_ammo={ammo}->{inventory.Count("revolver_ammo")}");
            }
        }

        // Seen in a playtest: the two masks at Eva's gate (scene actors tutorial_mask1/2) ignored E and never left. They are quest
        // actors now. Each is used through the real camera ray; their script then sends itself "cleanup", which removes them
        // once the player is out of the town (IsLoaded false), as for Morlok and the worker.
        QuestActor[] gate = [quests.Find("pers_birdmask")!, quests.Find("pers_whitemask")!];
        if (gate.Any(a => a == null || a.ScriptName?.StartsWith("tutorial_mask", StringComparison.Ordinal) != true))
            throw new InvalidOperationException("The gate masks are not quest actors.");
        if (town.GetChildren().OfType<MeshInstance3D>().Any(n => n.HasMeta(RoomBuilder.ActorMeta) &&
                n.GetMeta(RoomBuilder.ActorMeta).AsString() is "pers_birdmask" or "pers_whitemask"))
            throw new InvalidOperationException("The unscripted gate masks are still drawn.");
        world.PlayerScene = WorldStart.OutdoorScene;
        foreach (QuestActor mask in gate)
        {
            collisions.Update(town, shown.Nodes[mask.Handle].Position);
            // Use it from the first side where the ray reaches it, as for the corpses (fence and porch stand around the gate).
            Vector3 sideTried = Vector3.Forward;
            foreach (Vector3 side in new[] { Vector3.Forward, Vector3.Back, Vector3.Left, Vector3.Right })
            {
                sideTried = side;
                Aim(shown.Nodes[mask.Handle].Position, side);
                await Physics();
                if (shown.Aimed() == mask.Handle) break;
            }
            await UseActor(shown, mask, 0, sideTried, anyTurns: true);
        }
        GD.Print("gate_masks_used=2");
        // Their script waits for the unload (handler 6): the player entering a house, as RoomNpc reports it, ends the wait.
        quests.Advance(0);
        if (gate.Any(a => a.IsRemoved)) throw new InvalidOperationException("A gate mask left while the player was still in town.");
        var maskSpots = gate.Select(a => shown.Nodes[a.Handle].Position).ToArray();
        // ENG-47a: they stay while they may be seen, and go once the player is far enough with his back to them.
        if (quests.IsInView == null) throw new InvalidOperationException("The town does not say what the camera sees.");
        Vector3 gateSpot = player.Position;
        Vector3 away = (gateSpot - maskSpots[0]).Slide(Vector3.Up).Normalized();
        player.Position = maskSpots[0] + away * 60;
        camera.LookAt(maskSpots[0] + Vector3.Up);
        await Physics();
        await Physics();
        quests.Advance(0);
        if (gate.Any(a => a.IsRemoved)) throw new InvalidOperationException("A gate mask left in the player's sight.");
        camera.LookAt(camera.GlobalPosition + away);
        await Physics();
        quests.Advance(0);
        player.Position = gateSpot;
        if (gate.Any(a => !a.IsRemoved || shown.Nodes.ContainsKey(a.Handle)))
            throw new InvalidOperationException("The gate masks did not leave behind the player's back.");
        for (int i = 0; i < gate.Length; i++) await Probe(gate[i], maskSpots[i], "mask");
        GD.Print("gate_masks_removed=True");

        root.RemoveChild(town);
        try
        {
            var home = new Node3D();
            root.AddChild(home);
            var room = RoomBuilder.Build(home, directory, start.Scene);
            var services = new RoomScriptServices(home, start.Scene, room.Points, host, directory, GameClock.NewGame(), world, root);
            services.Host.Run(Imported.CreateHome(world.Hero, services.Host, services));
            services.BindObjects(directory, room.Points, Imported.Objects);
            await Talk("Eva", 11);
            home.Free();
            await Visit("Georg", "cot_georg_danko.isc", 11);
            Stage(1);
            // Georg's talk sent "cleanup" to both: with the player indoors they unload, and the town drops their models.
            if (firemen.Any(a => !a.IsRemoved || shown.Nodes.ContainsKey(a.Handle)))
                throw new InvalidOperationException("Morlok and the worker were not unloaded after Georg's cleanup.");

            GD.Print("fire_actors_unloaded=True");
            await Visit("Maria", "cot_maria_danko.isc", 8);
            await Visit("Viktor", "cot_viktor_danko.isc", 11);
            Stage(2);

            root.AddChild(town);
            services.Activate(services.Town!);
            QuestActor guard = quests.Find("pers_patrool")!;
            Node3D model = shown.Nodes[guard.Handle];
            Vector3 from = model.Position;
            player.Position = from + Vector3.Forward * 1.5f;
            collisions.Update(town, from);
            await Physics();
            var guards = quests.Actors.Where(a => a.ScriptName == "quest_d1_01_patrol.bin").ToArray();
            if (guards.Length != 2) throw new InvalidOperationException("Expected two guards.");
            Vector3[] posts = guards.Select(a => shown.Nodes[a.Handle].Position).ToArray();
            // The guards' script only plays idle clips and looks at the player (it never calls FollowPath): they must stay on their posts.
            float wander = 0;
            bool walked = false;
            for (int i = 0; i < 32; i++)
            {
                await Advance(0.25);
                for (int j = 0; j < guards.Length; j++)
                {
                    Node3D figure = shown.Nodes[guards[j].Handle];
                    wander = Math.Max(wander, figure.Position.DistanceTo(posts[j]));
                    walked |= CharacterAnimation.Player(figure)?.CurrentAnimation.ToString().StartsWith("walk", StringComparison.Ordinal) == true;
                }
            }
            if (walked || wander > 0.05f ||
                !quests.Requests.Any(line => line.StartsWith("pers_patrool: LookAsync ", StringComparison.Ordinal)))
                throw new InvalidOperationException($"The patrol guards left their posts or never looked. Wander {wander} m, walked={walked}.");
            GD.Print($"patrol_m={from} wander_m={wander} now={quests.Now}");
            // The guards keep their posts for the following 30 s as well (the loop keeps the timeline of the later checks).
            double walkSeconds = visitButcher ? 0 : 30;
            for (int i = 0; i < walkSeconds * 64; i++)
            {
                await Advance(1.0 / 64);
                for (int j = 0; j < guards.Length; j++)
                {
                    Node3D figure = shown.Nodes[guards[j].Handle];
                    if (figure.Position.DistanceTo(posts[j]) > 0.05f ||
                        CharacterAnimation.Player(figure)?.CurrentAnimation.ToString().StartsWith("walk", StringComparison.Ordinal) == true)
                        throw new InvalidOperationException("A patrol guard walked away from its post.");
                }
            }
            // Approach from the clear side so the other guard cannot intercept the use ray.
            Vector3 other = shown.Nodes[guards.Single(a => a.Handle != guard.Handle).Handle].Position;
            await UseActor(shown, guard, 6, (model.Position - other).Slide(Vector3.Up).Normalized());
            Stage(3);
            CheckEntrance("cot_alexandr@door1", "cot_alexandr_danko.isc");
            root.RemoveChild(town);
            await Visit("Alexandr", "cot_alexandr_danko.isc", 8);
            Stage(4);
            await Visit("BigVlad", "cot_bigvlad_danko.isc", 5);
            await Visit("MladVlad", "house_vlad_danko.isc", 8);
            await Visit("Anna", "cot_anna_danko.isc", 6);
            await Visit("Julia", "cot_julia_danko.isc", 10);
            Stage(5);
            await Visit("Lara", "cot_lara_danko.isc", 6);
            await Visit("Ospina", "dt_house_1_04_danko.isc", 6);
            if (visitButcher)
            {
                services.Activate(services.Town!);
                CheckEntrance("ospina_kabak@door1", "ospina_kabak.isc");
                await Visit("Butcher", "ospina_kabak.isc", 1);
            }
            await Visit("BigVlad", "cot_bigvlad_danko.isc", 6);
            Stage(6);
            if (quests.Actors.FirstOrDefault(a => !a.IsRemoved && a.ScriptName == "quest_d1_01_morlok_run.bin") is not { IsScripted: true, MovementTarget: not null } runner ||
                !shown.Nodes.TryGetValue(runner.Handle, out Node3D? runnerModel))
                throw new InvalidOperationException("Missing Morlok path or model.");
            Vector3 pathStart = runnerModel.Position;
            root.AddChild(town);
            services.Activate(services.Town!);
            // Keep the actual buildings and ramps loaded along the entire route, including
            // the steps to the second locator. The player stays clear of the runner.
            collisions.Update(town, pathStart);
            player.Position = marker.Origin;
            int arrivals = 0, runFrames = 0, restFrames = 0, stepChanges = 0;
            string? lastStep = null;
            bool running = false;
            double walkStep = WalkStep();
            double walkTime = 0;
            float leg = 0, longest = 0;
            Vector3 legStart = pathStart;
            for (int i = 0; i < Math.Round(120 / walkStep); i++)
            {
                Vector3 before = runnerModel.Position;
                collisions.Update(town, before);
                await Advance(walkStep);
                walkTime += walkStep;
                // A run step must never end an Advance with the skeleton in its rest pose (the old Stop+Play left it there at every step
                // change until the next Advance). Morlok (morlok_run) is the walker of this check, as the guards no longer walk.
                AnimationPlayer? runPlayer = CharacterAnimation.Player(runnerModel);
                string clip = runPlayer?.CurrentAnimation.ToString() ?? "";
                if (runPlayer != null && clip is "run_stepl" or "run_stepr")
                {
                    Skeleton3D rig = (Skeleton3D)runnerModel.FindChild("Rig", true, false)!;
                    runFrames++;
                    if (lastStep != null && lastStep != clip) stepChanges++;
                    lastStep = clip;
                    bool atRest = true;
                    for (int bone = 0; bone < rig.GetBoneCount() && atRest; bone++)
                        atRest = rig.GetBonePose(bone).IsEqualApprox(rig.GetBoneRest(bone));
                    if (atRest) restFrames++;
                }
                else lastStep = null;
                CheckSample(before, runnerModel.Position, runner);
                leg += runnerModel.Position.DistanceTo(before);
                running |= CharacterAnimation.Player(runnerModel)?.CurrentAnimation.ToString() is "run_stepl" or "run_stepr";
                if (arrivals == 10 || runner.MovementTarget != null) continue;
                string name = FormattableString.Invariant($"pt_d1q01_morlok_run_path{arrivals + 1}");
                var goal = (WorldStart.FindLocator(quests.OutdoorPoints, name) ??
                    throw new InvalidOperationException($"Missing {name}.")).Position;
                if (runner.Position is not { } at || at.X != goal.X || at.Z != goal.Z)
                    throw new InvalidOperationException($"Unexpected Morlok stop before {name}.");
                // Straight over the bridges and yards his points name, without the way round by the pavement. The first starts in a building.
                if (arrivals > 0) longest = Math.Max(longest, leg / runnerModel.Position.DistanceTo(legStart));
                (leg, legStart) = (0, runnerModel.Position);
                arrivals++;
                if (arrivals != 2) continue;
                // On the way he pays no attention to who follows him.
                player.Position = runnerModel.Position + Vector3.Back * 2;
                for (int near = 0; near < 8; near++, walkSeconds += walkStep) await Advance(walkStep);
                player.Position = marker.Origin;
                if (runner.IsFightingPlayer) throw new InvalidOperationException("Morlok attacked on the way.");
            }
            if (!running || arrivals != 10) throw new InvalidOperationException($"Morlok reached {arrivals}/10 at {runnerModel.Position}, running={running}.");
            if (restFrames != 0 || stepChanges < 2)
                throw new InvalidOperationException($"Walk animation restarts: frames={runFrames} step_changes={stepChanges} rest_pose_frames={restFrames}.");
            GD.Print($"walk_continuity actor=morlok_run frames={runFrames} step_changes={stepChanges} rest_pose_frames={restFrames}");
            if (longest > 1.2f) throw new InvalidOperationException($"A leg of Morlok is {longest:0.00} times the straight way.");
            double whole = world.Inventory?.State.Health ?? 1;
            // A blow needs the inventory, which only the --butcher variant has.
            foreach (int turn in Enumerable.Range(0, world.Inventory == null ? 0 : 8))
            {
                if (runner.IsFightingPlayer) break;
                player.Position = runnerModel.Position + Vector3.Back.Rotated(Vector3.Up, turn * Mathf.Pi / 4) * 2;
                for (int near = 0; near < 8; near++, walkSeconds += walkStep) await Advance(walkStep);
            }
            if (world.Inventory != null && !runner.IsFightingPlayer) throw new InvalidOperationException("Morlok lets the player come close at the end of his way.");
            for (int blow = 0; blow < 10 / walkStep && world.Inventory is { } bag && bag.State.Health >= whole; blow++, walkSeconds += walkStep) await Advance(walkStep);
            if (world.Inventory is { } hurt && hurt.State.Health >= whole) throw new InvalidOperationException("Morlok never hit the player.");
            GD.Print($"morlok_attack={world.Inventory != null} longest_leg={longest:0.00} health={whole}->{world.Inventory?.State.Health}");
            if (world.Inventory is { } healed) healed.State.Health = whole;
            player.Position = marker.Origin;
            await Advance(walkStep);
            walkSeconds += walkStep;
            if (runner.IsFightingPlayer) throw new InvalidOperationException("Morlok did not give up.");
            GD.Print($"morlok_m={pathStart} to={runnerModel.Position} arrivals={arrivals} step={walkStep:0.0000} walk_seconds={walkTime:0.000}");
            Stage(6);
            if (Math.Abs(quests.Now - (128.25 + combatSeconds + fireSeconds + walkSeconds)) > 0.01 || quests.UnknownNatives.Count != 0)
                throw new InvalidOperationException("Unexpected simulation time or unhandled native.");
            foreach (string name in new[] { "pers_birdmask", "pers_whitemask" })
            {
                if (!CharacterAnimation.Played.Keys.Any(key => key.Actor == name))
                    throw new InvalidOperationException($"No script animation for {name}.");
                await UseActor(shown, quests.Find(name)!, name == "pers_birdmask" ? 5 : 3);
            }
            // ENG-47a: the quest removes both as soon as the second talk ends. In the player's face they stay, without a use.
            QuestActor?[] pair = [quests.Find("pers_birdmask"), quests.Find("pers_whitemask")];
            if (pair.Any(each => each is not { IsLeaving: true, CanUse: false } || !shown.Nodes.ContainsKey(each.Handle)))
                throw new InvalidOperationException("The masks vanished in the player's face, or the quest did not dismiss them.");
            QuestActor street = quests.StreetActors.First(a => shown.Nodes.ContainsKey(a.Handle));
            Vector3 spot = shown.Nodes[street.Handle].Position;
            root.RemoveChild(town);
            quests.Advance(0);
            root.AddChild(town);
            await Probe(street, spot, "street");
            root.RemoveChild(town);
            await Visit("MladVlad", "house_vlad_danko.isc", 7);
            Stage(7);
            await Visit("Rubin", "cot_viktor_danko.isc", 8);
            Stage(8);
            await Visit("Georg", "cot_georg_danko.isc", 8);
            Stage(1000);
            PlayerHud hud = session?.Hud ?? new PlayerHud(new PlayerArt(directory));
            if (session == null) root.AddChild(hud);
            await CheckTheft();
            await CheckDobermans();
            if (corpses.Any(c => c.IsRemoved || !shown.Bodies.TryGetValue(c.Handle, out var body) || !body.Visible))
                throw new InvalidOperationException("Missing corpse mesh before midnight.");
            await CheckBurn();
            // ENG-33 D1-AC: d1q02 (Julia's reply 2, then Anna) places the salesman and the hunchback in the guardhouse.
            // The dialogues that start it belong to another branch, so the quest actor and its message are added here.
            // Before midnight: the quest ends itself from the 24th hour on.
            world.Call("AddBlankActor", [null, WorldStart.OutdoorScene, "quest_d1_02", "quest_d1_02.bin"]);
            quests.Send("quest_d1_02", "init_storojka");
            await Visit("Salesman", "storojka_danko.isc", 4);
            // The hunchback reads the player's money, which needs the inventory of the --butcher variant.
            if (visitButcher) await Visit("Gorbun", "storojka_danko.isc", 1);
            // Skip the remaining hours on the world clock only, without simulating a night of navigation.
            host.Advance(TimeSpan.FromHours(24) - host.Clock.Elapsed);
            if (corpses.Any(c => !c.IsRemoved || shown.Nodes.ContainsKey(c.Handle) || shown.Bodies[c.Handle].Visible))
                throw new InvalidOperationException("Street corpses survived midnight.");
            root.AddChild(town);
            foreach (var corpse in corpses) await Probe(corpse, RoomGeometry.PositionMeters(corpse.Position!.Value), "midnight");
            root.RemoveChild(town);
            GD.Print("midnight_corpses_removed=2");
            Stage(1000);
            if (host.Clock.Day != 2 || quests.Find("quest_d2_01")?.IsScripted != true ||
                quests.Find("quest_d1_01") != null || quests.UnknownNatives.Count != 0 ||
                // ENG-33 D1-AH: the death handlers of the killed citizen and doberman stop at opcode 32 (GenerateMoney), which the
                // importer does not translate (see the D1-AH report). Nothing else may stop.
                quests.Requests.Any(line => line.Contains(": script stopped:", StringComparison.Ordinal) &&
                    !line.Contains("Unproven quest operation 32", StringComparison.Ordinal)))
                throw new InvalidOperationException("Day transition or quest execution failed.");
            GD.Print($"Town quests check passed. d1q01=1000 day={host.Clock.Day} elapsed={quests.Now}");

            async Task CheckDobermans()
            {
                const string scene = "r2_house_2_02_d1q04.isc";
                var view = new RoomView();
                var interior = new Node3D();
                try
                {
                    SceneChange.BuildInterior(view, interior, directory, scene, services, player);
                    root.AddChild(interior);
                    await Physics();
                    var residents = interior.GetChildren().OfType<QuestActors>().Single();
                    QuestActor[] pair = [.. quests.Actors.Where(a => a.Scene == scene && a.Name == "pers_doberman")];
                    if (pair.Length != 2 || pair.Any(a => !a.IsFighter || !a.CanUse || !residents.Nodes.ContainsKey(a.Handle)))
                        throw new InvalidOperationException("Missing powder house actors.");
                    GD.Print($"dobermans scene={scene} points={string.Join(',', pair.Select(a => a.Point))}");
                    await FightDobermans(residents, pair);
                }
                finally
                {
                    interior.Free();
                    view.Free();
                }
            }

            // ENG-33 D1-AH: the two boys of the powder house. Whoever only comes near is left alone (ENG-112); struck, one bites and the other joins in;
            // a dog is then killed by the player's blows, and the other still bites.
            async Task FightDobermans(QuestActors residents, QuestActor[] pair)
            {
                PlayerState state = world.Inventory!.State;
                state.Health = 1;
                QuestActor dog = pair[0];
                Node3D body = residents.Nodes[dog.Handle];
                Vector3 spot = default;
                bool found = false;
                foreach (Vector3 side in new[] { Vector3.Forward, Vector3.Back, Vector3.Left, Vector3.Right,
                    (Vector3.Forward + Vector3.Left).Normalized(), (Vector3.Forward + Vector3.Right).Normalized(),
                    (Vector3.Back + Vector3.Left).Normalized(), (Vector3.Back + Vector3.Right).Normalized() })
                {
                    spot = body.Position + side * 3;
                    using var ray = PhysicsRayQueryParameters3D.Create(body.GlobalPosition + Vector3.Up, spot + Vector3.Up, RoomGeometry.SolidLayers);
                    using var wall = root.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                    if (wall.Count != 0) continue;
                    using var floor = root.GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(
                        spot + Vector3.Up * 0.3f, spot + Vector3.Down * 0.5f, RoomGeometry.LevelLayer | RoomGeometry.ObjectLayer));
                    if (floor.Count == 0) continue;
                    spot = floor["position"].AsVector3();
                    found = true;
                    break;
                }
                if (!found) throw new InvalidOperationException("No clear spot in sight of the dog.");
                player.Position = spot;
                await Advance(3);
                if (pair.Any(each => each.IsFighting) || state.Health < 1) throw new InvalidOperationException("The boys of the powder house attack who only looks at them.");
                int start = quests.Requests.Count;
                player.Position = body.Position + (spot - body.Position).Normalized();
                for (int i = 0; i < 20 && dog.Health >= 1; i++)
                {
                    Aim(body.Position, (player.Position - body.Position).Slide(Vector3.Up).Normalized());
                    await Advance(0.7);
                    residents.TryAttack();
                }
                state.Health = 1;
                player.Position = spot;
                bool bitten = false;
                for (int i = 0; i < 80 && !bitten; i++)
                {
                    Vector3 before = body.Position;
                    await Advance(0.25);
                    CheckSample(before, body.Position, dog);
                    bitten = state.Health < 1;
                }
                if (!bitten || !dog.IsFightingPlayer || !pair[1].IsFightingPlayer && !pair[1].IsObstructed && residents.Nodes[pair[1].Handle].Position.DistanceTo(player.Position) < 7 || quests.Requests.Count == start)
                    throw new InvalidOperationException("The struck boy did not chase and bite the player with the other.");
                double bites = Math.Round((1 - state.Health) / 0.03);
                if (bites < 1 || Math.Abs(1 - state.Health - bites * 0.03) > 0.0001)
                    throw new InvalidOperationException($"Unexpected doberman damage {1 - state.Health}.");
                float reach = (body.Position - player.Position).Slide(Vector3.Up).Length();
                GD.Print($"doberman_bite bites={bites} reach_m={reach:0.00} player={state.Health}");
                // The answer: stand beside the dog and strike until it falls.
                int swings = 0;
                for (int i = 0; i < 60 && !dog.IsDead; i++)
                {
                    Vector3 away = (player.Position - body.Position).Slide(Vector3.Up).Normalized();
                    Aim(body.Position, away.IsZeroApprox() ? Vector3.Forward : away);
                    await Advance(0.7);
                    if (residents.TryAttack())
                    {
                        swings++;
                    }
                    if (state.Health <= 0.01) throw new InvalidOperationException("The player died fighting the dog.");
                }
                for (int i = 0; i < 40 && state.Reputation >= 1; i++) await Advance(0.25);
                if (!dog.IsDead || dog.Health != 0 || dog.IsFightingPlayer || swings < 1 || !quests.Requests.Contains($"{dog.Name}: combat outcome=player_victory"))
                    throw new InvalidOperationException($"The dog did not die: swings={swings} health={dog.Health}.");
                GD.Print($"doberman_killed swings={swings} player={state.Health} reputation={state.Reputation}");
                await Probe(dog, body.Position, "dog", residents);
            }

            // ENG-33 D1-AH: beside the thief the robbed citizen strikes, and the thief's blows kill him.
            async Task FightCitizen(QuestActors residents, QuestActor citizen, Node3D body, PlayerState state)
            {
                if (!Combat.IsFighterScript(citizen.ScriptName)) throw new InvalidOperationException("The challenger is not a fighter.");
                int soundStart = services.SoundPlays.Count;
                double damage = citizen.ScriptName switch { "icitizen_boy.bin" => 0.03, "icitizen_wasted_male.bin" => 0.1, _ => 0.05 };
                int start = quests.Requests.Count;
                for (int i = 0; i < 40 && state.Health >= 1; i++) await Advance(0.25);
                double hits = Math.Round((1 - state.Health) / damage);
                if (hits < 1 || Math.Abs(1 - state.Health - hits * damage) > 0.0001 ||
                    !quests.Requests.Skip(start).Any(line => line.StartsWith($"{citizen.Name}: ReportHit", StringComparison.Ordinal)))
                    throw new InvalidOperationException($"The citizen did not strike: health {state.Health}.");
                GD.Print($"citizen_strikes script={citizen.ScriptName} blows={hits} damage={damage} player={state.Health}");
                int swings = 0;
                for (int i = 0; i < 60 && !citizen.IsDead; i++)
                {
                    Vector3 away = (player.Position - body.Position).Slide(Vector3.Up).Normalized();
                    Aim(body.Position, away.IsZeroApprox() ? Vector3.Forward : away);
                    await Advance(0.7);
                    if (residents.TryAttack())
                    {
                        swings++;
                    }
                    if (state.Health <= 0.01) throw new InvalidOperationException("The player died fighting the citizen.");
                }
                // The death handler plays the fall, waits for it to end, and only then reports the killing.
                for (int i = 0; i < 40 && state.Reputation >= 1; i++) await Advance(0.25);
                SoundPlay death = services.SoundPlays.Skip(soundStart).Single(play =>
                    play.Table == citizen.Extras && play.Key is "fdie" or "bdie");
                if (!death.IsPositional || death.Seconds <= 0 || death.Player is not AudioStreamPlayer3D ||
                    !quests.Requests.Skip(start).Any(line => line.StartsWith($"{citizen.Name}: PlayGlobalSound {death.Key} file=", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Expected a positional citizen death Ogg.");
                GD.Print($"citizen_death_sound extras={death.Table} key={death.Key} seconds={death.Seconds}");
                if (!citizen.IsDead || citizen.Health != 0 || citizen.IsFightingPlayer || swings < 1 ||
                    !quests.Requests.Contains($"{citizen.Name}: combat outcome=player_victory") || state.Reputation >= 1)
                    throw new InvalidOperationException($"The citizen did not die: swings={swings} health={citizen.Health}.");
                GD.Print($"citizen_killed script={citizen.ScriptName} swings={swings} player={state.Health} reputation={state.Reputation}");
                await Probe(citizen, body.Position, "citizen", residents);
            }

            async Task CheckTheft()
            {
                const string scene = "house4_01.isc";
                using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
                Inventory inventory = world.Inventory ??= new Inventory(ItemCatalog.Read(worlds), new PlayerState(), []);
                using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
                using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
                using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
                SceneObjects furniture = SceneObjectReader.ReadContainers(scenes, actors, scene);
                // The inventory-free route attached an inventory only now. The full route
                // exercises lazy creation through the same Container call as RoomItems.
                if (!visitButcher) quests.PlaceCitizens(scene);
                ItemContainer stock = furniture.Objects.Select(item => inventory.Container(scene, item.Name,
                    ItemContainer.DayOneRolls(scripts, item.Script!, furniture.Nailed)!)).First(c => c.Items.Count > 0);
                var view = new RoomView();
                var interior = new Node3D();
                try
                {
                    SceneChange.BuildInterior(view, interior, directory, scene, services, player);
                    root.AddChild(interior);
                    var residents = interior.GetChildren().OfType<QuestActors>().Single();
                    QuestActor worker = quests.Actors.Single(a => a.Scene == scene && a.Point == "pt_man1");
                    Node3D model = residents.Nodes[worker.Handle];
                    if (residents.Nodes.Count != 9) throw new InvalidOperationException("Missing resident models.");
                    player.Position = model.Position + model.Basis.Z;
                    await Physics();
                    if (stock.Open([])!.Witnesses.Contains(worker.Name) || worker.IsFightingPlayer)
                        throw new InvalidOperationException("Citizen saw through his back.");
                    player.Position = model.Position - model.Basis.Z;
                    await Physics();
                    var wall = new StaticBody3D
                    {
                        CollisionLayer = RoomGeometry.LevelLayer,
                        Position = model.Position - model.Basis.Z * 0.5f + Vector3.Up * 1.5f
                    };
                    wall.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = Vector3.One * 0.4f } });
                    interior.AddChild(wall);
                    await Physics();
                    if (stock.Open([])!.Witnesses.Contains(worker.Name) || worker.IsFightingPlayer)
                        throw new InvalidOperationException("Citizen saw through a solid wall.");
                    wall.Free();
                    await Physics();
                    int musicStart = services.SoundPlays.Count;
                    if (!stock.Open([])!.Witnesses.Contains(worker.Name) || !worker.IsFightingPlayer)
                        throw new InvalidOperationException("Citizen did not challenge a visible thief.");
                    if (!services.SoundPlays.Skip(musicStart).Any(play => play.Table == scene && play.Key == "attack" &&
                        !play.IsPositional && play.Seconds > 0))
                        throw new InvalidOperationException("Missing indoor attack music.");
                    Vector3 startFeet = model.Position;
                    inventory.State.Health = 1;
                    player.Position = residents.Nodes[quests.Actors.Single(a => a.Scene == scene && a.Point == "pt_child3").Handle].Position;
                    for (int i = 0; i < 64; i++)
                    {
                        Vector3 before = model.Position;
                        await Advance(0.25);
                        CheckSample(before, model.Position, worker);
                        if ((model.Position - player.Position).Slide(Vector3.Up).Length() <= 1.51f) break;
                    }
                    GD.Print($"citizen_m={startFeet} to={model.Position} player={player.Position}");
                    if (startFeet.DistanceTo(model.Position) < 1 || (model.Position - player.Position).Slide(Vector3.Up).Length() > 1.51f)
                        throw new InvalidOperationException("Citizen did not pursue the thief.");
                    await FightCitizen(residents, worker, model, inventory.State);
                    GD.Print($"citizen_theft scene={scene} container={stock.Name} worker_challenge=True residents={residents.Nodes.Count}");
                }
                finally
                {
                    interior.Free();
                    view.Free();
                }
            }

            void CheckEntrance(string door, string scene)
            {
                if (!services.Use(door, camera.GlobalPosition) || services.LastTeleport?.Scene != scene)
                    throw new InvalidOperationException($"Entrance {door} did not lead to {scene}.");
                GD.Print($"entrance={door} scene={scene}");
            }

            async Task Visit(string name, string scene, int turns)
            {
                // Keep RoomView off-tree so its normal command-line startup does not run.
                var view = new RoomView();
                var interior = new Node3D();
                try
                {
                    var bindings = SceneChange.BuildInterior(view, interior, directory, scene, services, player);
                    bindings.Room.UseStrings(host.Strings!);
                    root.AddChild(interior);
                    services.Activate(bindings);
                    foreach (RoomTriggerAreas areas in interior.GetChildren().OfType<RoomTriggerAreas>())
                        foreach (var trigger in areas.Areas)
                        {
                            player.Position = RoomGeometry.PositionMeters(trigger.Area.Center);
                            areas.Update();
                        }
                    if (name == "Rubin")
                    {
                        QuestActors actors = interior.GetChildren().OfType<QuestActors>().Single();
                        await UseActor(actors, quests.Find("NPC_Rubin")!, turns);
                    }
                    else if (name is "Salesman" or "Gorbun")
                    {
                        QuestActors actors = interior.GetChildren().OfType<QuestActors>().Single();
                        await UseActor(actors, quests.Find("pers_" + name.ToLowerInvariant())!, turns);
                    }
                    else if (name == "Butcher")
                    {
                        QuestActors actors = interior.GetChildren().OfType<QuestActors>().Single();
                        QuestActor butcher = quests.Find("pers_butcher")!;
                        await UseActor(actors, butcher, turns);
                        if (!quests.Requests.Contains("Trigger actor=quest_d1_03 text=butcher_battle") ||
                            !butcher.IsFightingPlayer || !Equals(world.Variables["d1q03"], 2) ||
                            actors.TryUse(panel) != null || butcher.Health != 1)
                            throw new InvalidOperationException("Unexpected combat start or use bypass.");
                        session!.Refresh();
                        int swings = 0;
                        while (butcher.IsFightingPlayer && swings < 10)
                        {
                            await Advance(0.75);
                            combatSeconds += 0.75;
                            float? before = butcher.Health;
                            if (!actors.TryAttack() || !(butcher.Health < before) || actors.TryAttack())
                                throw new InvalidOperationException("Unexpected strike or cooldown.");
                            swings++;
                        }
                        session.Refresh();
                        GD.Print($"butcher hits={swings} health={butcher.Health} player={session.State.Health}");
                        if (swings != 4 || butcher.Health != 0 || !butcher.IsDead || session.State.Health is <= 0 or >= 1 ||
                            !session.Hud.ShownBars.Contains("health") ||
                            !CharacterAnimation.Played.Keys.Any(key => key.Actor == "pers_butcher" && key.Clip == "attack_begin1") ||
                            !CharacterAnimation.Played.Keys.Any(key => key.Actor == "pers_butcher" && key.Group == "hit_react") ||
                            !quests.Requests.Contains("Trigger actor=quest_d1_03 text=butcher_death") ||
                            !Equals(world.Variables["d1q03"], 1000) ||
                            !CharacterAnimation.Played.Keys.Any(key => key.Actor == "pers_butcher" && key.Clip is "fdie" or "bdie"))
                            throw new InvalidOperationException("The butcher did not react.");
                    }
                    else await Talk(name, turns);
                }
                finally
                {
                    interior.Free();
                    view.Free();
                }
            }

            async Task Talk(string name, int turns)
            {
                ObjectRoom current = services.Objects!;
                panel.Attach(current.Dialogue);
                var point = WorldStart.FindLocator(current.Points, "pt_" + name)
                    ?? throw new InvalidOperationException($"Missing point for {name}.");
                if (name == "Alexandr" && !root.GetChildren().OfType<Node3D>()
                    .SelectMany(node => node.GetChildren().OfType<MeshInstance3D>())
                    .Any(node => (node.Position - RoomGeometry.PositionMeters(point.Position)) with { Y = 0 } is var offset && offset.Length() < 0.01f))
                    throw new InvalidOperationException("Alexandr has no model at the speaker locator.");
                await Physics();
                Aim(RoomGeometry.PositionMeters(point.Position), RoomGeometry.ConvertVector(point.Direction).Normalized());
                if (!services.TryUse(camera)) throw new InvalidOperationException($"Cannot use {name}.");
                panel.Refresh();
                await Replies(current.Dialogue, name, turns);
            }
        }
        finally
        {
            if (!town.IsInsideTree()) town.Free();
        }

        void Aim(Vector3 feet, Vector3 direction)
        {
            player.Position = feet + direction * 1.1f;
            camera.LookAt(feet + Vector3.Up * 1.35f);
        }

        async Task UseActor(QuestActors actors, QuestActor actor, int turns, Vector3? approach = null, bool anyTurns = false)
        {
            Node3D model = actors.Nodes[actor.Handle];
            Aim(model.Position, approach ?? Vector3.Forward);
            await Physics();
            if (actors.TryUse(panel) != actor.Handle)
                throw new InvalidOperationException($"Use ray missed {actor.Name} handle {actor.Handle}.");
            await Replies(quests.Dialogue, actor.Name, turns, anyTurns);
        }

        async Task Replies(Dialogue dialogue, string name, int expected, bool anyTurns = false)
        {
            await root.ToSignal(root.GetTree(), SceneTree.SignalName.ProcessFrame);
            if (!dialogue.IsOpen || !panel.Visible || !panel.HasVisibleText || !panel.StripActive)
                throw new InvalidOperationException($"No visible dialogue for {name}.");
            int turns = 0, opening = dialogue.Openings;
            while (panel.Visible && turns < 100)
            {
                // Ospina's fourth choice leads to the unlock_butcher branch with her second reply.
                bool second = visitButcher && name == "Ospina" && turns == 3 ||
                    name == "MladVlad" && Equals(world.Variables.GetValueOrDefault("d1q01"), 6) && turns == 0;
                panel.SelectReply(second ? Key.Key2 : Key.Key1);
                turns++;
                if (dialogue.Openings == opening) continue;
                // A first meeting (ENG-71) closed and the day's conversation opened: only that one is counted.
                GD.Print($"meeting={name} turns={turns}");
                opening = dialogue.Openings;
                turns = 0;
            }
            if (!dialogue.HasEnded || panel.Visible || turns != expected && !anyTurns)
                throw new InvalidOperationException($"Unexpected dialogue for {name}, {turns} turns.");
            GD.Print($"talk={name} turns={turns}");
        }

        void Stage(int expected)
        {
            object? value = world.Variables.GetValueOrDefault("d1q01");
            if (!Equals(value, expected)) throw new InvalidOperationException($"Expected d1q01={expected}, got {value}.");
            GD.Print($"d1q01={expected}");
        }

        void CheckSample(Vector3 before, Vector3 after, QuestActor actor)
        {
            if (after.DistanceTo(RoomGeometry.PositionMeters(actor.Position!.Value)) > 0.001f)
                throw new InvalidOperationException("Model and script positions disagree.");
            if (before == after) return;
            PhysicsDirectSpaceState3D space = root.GetWorld3D().DirectSpaceState;
            using var ray = PhysicsRayQueryParameters3D.Create(after + Vector3.Up * 0.1f, after + Vector3.Down * 0.1f,
                RoomGeometry.LevelLayer | RoomGeometry.ObjectLayer);
            using var floor = space.IntersectRay(ray);
            if (floor.Count == 0 || floor["position"].AsVector3().DistanceTo(after) > 0.02f)
                throw new InvalidOperationException($"Actor off ground at {after}.");
            ray.CollisionMask = RoomGeometry.SolidLayers;
            for (float height = 0.4f; height < 1.7f; height += 0.3f)
            {
                ray.From = before + Vector3.Up * height;
                ray.To = after + Vector3.Up * height;
                using var hit = space.IntersectRay(ray);
                if (hit.Count != 0) throw new InvalidOperationException($"Actor crossed collision from {before} to {after}.");
            }
        }

        async Task CheckTownFiresAndBarricade()
        {
            using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            int remaining = RoomBuilder.MaxRoomSize;
            SceneActor Record(string name) => SceneActorParser.Parse(
                RoomBuilder.Read(actors, actors.GetEntry(name), 1024 * 1024, ref remaining));

            // At the day-one start, R28 of barricade.bin is false. Probe the streamed hull as well as the mesh.
            SceneActor post = Record("blockpost01");
            Vector3 center = RoomGeometry.PositionMeters(post.Center);
            bool visible = town.GetChildren().OfType<MeshInstance3D>().Any(mesh =>
                mesh.IsVisibleInTree() && (mesh.Transform * mesh.GetAabb()).GetCenter().DistanceTo(center) < 0.1f);
            collisions.Update(town, center);
            await Physics();
            await Physics();
            CollisionSurface surface = post.ReadCollisionSurface(post.CollisionSurfaceCount - 1);
            CollisionTriangle face = surface.Triangles[0];
            Vector3 a = RoomGeometry.PositionMeters(surface.Positions[face.A]);
            Vector3 b = RoomGeometry.PositionMeters(surface.Positions[face.B]);
            Vector3 c = RoomGeometry.PositionMeters(surface.Positions[face.C]);
            Vector3 middle = (a + b + c) / 3;
            Vector3 offset = (b - a).Cross(c - a).Normalized() * 0.05f;
            using var ray = PhysicsRayQueryParameters3D.Create(middle + offset, middle - offset, RoomGeometry.ObjectLayer);
            ray.HitBackFaces = true;
            using var hit = root.GetWorld3D().DirectSpaceState.IntersectRay(ray);
            collisions.Update(town, marker.Origin);

            QuestActor[] placed = [.. quests.Actors.Where(actor => actor.Kind == QuestActorKind.Placed &&
                actor.ScriptName == "light_fire.bin" && actor.Name != "d1q01_light")];
            GD.Print($"town_fire_actors={placed.Length} blockpost01_visible={visible} blocked={hit.Count != 0}");
            if (visible || hit.Count != 0 || placed.Length != 16)
                throw new InvalidOperationException("Unexpected day-one barricade or missing town fire lights.");
            if (quests.Find("bochka_lights")?.LightScale == initialScale)
                throw new InvalidOperationException("The warehouse fire lights did not flicker.");
            var lights = town.FindChildren("*", "OmniLight3D", owned: false).OfType<OmniLight3D>().ToArray();
            int count = 0, lit = 0;
            foreach (QuestActor actor in placed)
            {
                SceneActor record = Record(actor.Name);
                var group = shown.Nodes[actor.Handle].GetChildren().OfType<OmniLight3D>().ToArray();
                if (!actor.IsScripted || group.Length != record.LightPositions.Count || actor.Position != record.Center ||
                    actor.LightScale.X is < 0.92f or > 1f)
                    throw new InvalidOperationException($"Invalid fire group {actor.Name}.");
                foreach (var position in record.LightPositions)
                {
                    Vector3 at = RoomGeometry.PositionMeters(position);
                    OmniLight3D source = lights.Single(item => item.GlobalPosition.IsEqualApprox(at));
                    bool expected = actor.Name is "bochka_lights" or "altar_light";
                    if (!group.Contains(source) || source.IsVisibleInTree() != expected || source.LightEnergy <= 0 ||
                        !Mathf.IsEqualApprox(source.LightColor.R, ((record.Light!.PackedColor >> 16) & 255) / 255f * actor.LightScale.X))
                        throw new InvalidOperationException($"Incorrect fire light at {at}.");
                    if (source.IsVisibleInTree()) lit++;
                    count++;
                }
            }
            GD.Print($"town_fire_lights={count} lit={lit}");
            if (count != 21 || lit != 7)
                throw new InvalidOperationException("Expected seven active sources and fourteen unlit bonfires.");
        }

        async Task Probe(QuestActor actor, Vector3 at, string path, QuestActors? residents = null)
        {
            if (residents == null) collisions.Update(town, at);
            else
            {
                // WaitForAnimEnd precedes the script's switch to loot.
                for (int i = 0; i < 20 && !actor.CanUse; i++) await Advance(0.25);
            }
            await Physics();
            await Physics();
            if (residents != null)
            {
                player.Position = at + Vector3.Right * 0.65f;
                camera.LookAt(at + Vector3.Up * 0.2f);
                // A script may have asked for the map before; the player closes it before searching a body.
                session?.Refresh();
                if (session?.Journal?.Visible == true) session.ToggleJournal(Key.M);
                int before = world.Inventory!.Log.Count;
                int? used = residents.TryUse(panel);
                // ENG-43m: the body's stock is offered in the container window (or, without a session, as the pending request).
                session?.Refresh();
                ItemContainer? stock = session?.Items.Stock ?? world.Quests!.TakeLootRequest();
                GD.Print($"loot={used == actor.Handle} stack_count={stock?.Items.Count}");
                if (used != actor.Handle || stock is not { Items.Count: > 0 } || world.Inventory.Log.Count != before)
                    throw new InvalidOperationException($"No loot from {path}.");
                stock.TakeAll();
                if (session?.Items.Visible == true) session.Items.Close();
                if (world.Inventory.Log.Count <= before) throw new InvalidOperationException($"Taking the loot of {path} gave nothing.");
            }
            var space = root.GetWorld3D().DirectSpaceState;
            bool Hit(float height)
            {
                Vector3 center = at + Vector3.Up * height;
                using var ray = PhysicsRayQueryParameters3D.Create(center + Vector3.Left, center + Vector3.Right, QuestActors.ConversationLayer);
                ray.CollideWithAreas = true;
                using var hit = space.IntersectRay(ray);
                return hit.Count != 0 && hit["collider"].AsGodotObject() is Area3D area &&
                    area.GetMeta(QuestActors.HandleMeta).AsInt32() == actor.Handle;
            }

            using var query = new PhysicsShapeQueryParameters3D
            {
                Shape = new SphereShape3D { Radius = 0.25f },
                // Knee height: a leftover standing body reaches it, a kerb or a sunken walker's ground does not.
                Transform = new Transform3D(Basis.Identity, at + Vector3.Up * 0.6f),
                CollisionMask = RoomGeometry.ObjectLayer | QuestActors.ConversationLayer,
                CollideWithAreas = true
            };
            var shapes = space.IntersectShape(query);
            int bodies = shapes.Count(h => h["collider"].AsGodotObject() is PhysicsBody3D);
            bool high = Hit(1.2f), low = Hit(0.2f);
            Vector3 original = player.Position;
            // Some spots are beside walls. Every candidate crosses the exact horizontal center.
            bool walked = false;
            // Who was removed may have stood beside a kerb, which this straight move does not climb: cross at the height of a step.
            Vector3 start = at + Vector3.Up * (residents == null ? 0.25f : 0.05f);
            for (int i = 0; i < 16 && !walked; i++)
            {
                Vector3 step = Vector3.Right.Rotated(Vector3.Up, i * Mathf.Pi / 16) * 0.7f;
                player.Position = start - step;
                walked = player.MoveAndCollide(step * 2, recoveryAsCollision: true) == null &&
                    player.Position.DistanceTo(start + step) < 0.001f;
            }
            GD.Print($"probe={path} at={at} bodies={bodies} shapes={shapes.Count} high={high} low={low} walk={walked}");
            player.Position = original;
            if (!walked || high || bodies != 0 || low != (residents != null) ||
                (residents == null && (!actor.IsRemoved || shapes.Count != 0)))
                throw new InvalidOperationException($"Residual collision or missing loot target for {path}.");
        }

        async Task CheckBurn()
        {
            host.Advance(TimeSpan.FromHours(7) - host.Clock.Elapsed);
            QuestActor[] cast = quests.Actors.Where(a => a.Name.StartsWith("cs_cannibal_", StringComparison.Ordinal)).ToArray();
            QuestActor fire = quests.Actors.Single(a => a.Extras == "bonfire_big.xml");
            if (cast.Length != 7 || cast.Any(a => !shown.Nodes.ContainsKey(a.Handle) || a.IsAnimationRequested) ||
                shown.Nodes[fire.Handle] is not CpuParticles3D { Emitting: true } || fire.Point != "pt_cs_d1_01_fire" ||
                shown.Nodes[fire.Handle].GetNodeOrNull<AudioStreamPlayer3D>("Loop") is not { Autoplay: true, Stream: AudioStreamOggVorbis { Loop: true } })
                throw new InvalidOperationException("The burn actors or bonfire were not prepared at 07:00.");
            player.Position = RoomGeometry.PositionMeters(burnArea.Center);
            player.Velocity = Vector3.Zero;
            collisions.Update(town, player.Position);
            root.AddChild(town);
            for (int i = 0; i < 10 && shown.BurnCamera == null; i++) await Physics();
            if (shown.BurnCamera is not { Current: true } active || !quests.IsWaitingForCamera ||
                quests.CameraMotion != "cs_cannibal.mot" || quests.CameraKey != "space" || quests.PlayerNoAccess != 1 ||
                !Equals(world.Variables.GetValueOrDefault("cutscene_burn_d1"), 1) ||
                cast.Any(a => !a.IsAnimationRequested || shown.Nodes[a.Handle].GetNodeOrNull<AnimationPlayer>("Model/Playback") == null))
                throw new InvalidOperationException("Burn entry did not start the camera and models.");
            Vector3 from = active.GlobalPosition;
            for (int i = 0; i < 30; i++) await Physics();
            if (active.GlobalPosition.IsEqualApprox(from)) throw new InvalidOperationException("Stationary burn camera.");
            if (visitButcher)
                shown._UnhandledInput(new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true });
            for (int i = 0; i < (visitButcher ? 5 : 700) && shown.BurnCamera != null; i++) await Physics();
            if (shown.BurnCamera != null || !camera.Current || quests.IsWaitingForCamera || quests.CameraMotion != null ||
                quests.CameraKey != null || quests.PlayerNoAccess != 0 || quests.Sepia != default ||
                cast.Any(a => !a.IsRemoved || shown.Nodes.ContainsKey(a.Handle)) ||
                quests.Actors.Count(a => a.Extras?.StartsWith("cutscene_d1_01_", StringComparison.Ordinal) == true &&
                    shown.Nodes.ContainsKey(a.Handle)) != 3)
                throw new InvalidOperationException("Burn playback failed to restore the player or replace the cast.");
            QuestActor[] witnesses = [.. quests.Actors.Where(a => a.IsBurnWitness && !a.IsRemoved)];
            Vector3[] stood = [.. witnesses.Select(a => shown.Nodes[a.Handle].Position)];
            var walked = new float[witnesses.Length];
            for (int i = 0; i < 480 && walked.Any(each => each < 1); i++)
            {
                await Advance(0.125);
                for (int j = 0; j < walked.Length; j++) walked[j] = Math.Max(walked[j], shown.Nodes[witnesses[j].Handle].Position.DistanceTo(stood[j]));
            }
            if (walked.Any(each => each < 1)) throw new InvalidOperationException($"The people at the fire do not walk: {string.Join(' ', walked)}.");
            foreach (QuestActor witness in witnesses) await UseActor(shown, witness, 0, anyTurns: true);
            GD.Print($"burn_people={witnesses.Length} walked_m={string.Join(' ', walked)} talked=True");
            root.RemoveChild(town);
            host.Advance(TimeSpan.FromHours(18) - host.Clock.Elapsed);
            if (!burn.IsRemoved || !fire.IsRemoved || shown.BurnArea != null || shown.Nodes.ContainsKey(fire.Handle))
                throw new InvalidOperationException("Burn trigger or fire survived 18:00.");
            GD.Print($"burn_check center_m={RoomGeometry.PositionMeters(burnArea.Center)} skip={visitButcher} restored=True");
        }

        // Frame rate of the Morlok walk: `--fixed-fps N` after the user-args separator (default 8 fps).
        static double WalkStep()
        {
            string[] args = OS.GetCmdlineUserArgs();
            int at = Array.IndexOf(args, "--fixed-fps");
            return at >= 0 && at + 1 < args.Length ? 1.0 / double.Parse(args[at + 1], System.Globalization.CultureInfo.InvariantCulture) : 0.125;
        }

        async Task Advance(double seconds)
        {
            host.Advance(host.Clock.FrameDuration(seconds));
            await Physics();
            await Physics();
        }

        async Task Physics() => await root.ToSignal(root.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }
}
#endif
