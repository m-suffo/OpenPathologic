#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>ENG-47a, with the real game data: the talk with Morlok at the bonfire starts the fight with both (<c>fire</c>), the men
/// attack a woman who cries out (<c>women</c>), thieves walk the town at night (<c>thieves</c>), and women run from a weapon and a shot
/// (<c>fright</c>, ENG-106). One scenario per run.</summary>
internal static class BrawlCheck
{
    internal static async Task Run(TownView root, string directory, string scenario)
    {
        var script = Imported.World(Protagonist.Bachelor) ?? throw new UnsupportedFormatException("Missing world import.");
        var (_, host, world) = RoomScriptServices.StartWorld(directory, script, GameClock.NewGame(), Imported.Quests);
        QuestWorld quests = world.Quests!;
        PlayerSession session = PlayerSession.Create(root, directory, host.Clock, host.Advance, manual: true, world);
        PlayerState state = world.Inventory!.State;
        var town = new Node3D();
        root.AddChild(town);
        var collisions = new TownCollisions();
        Transform3D marker = TownBuilder.Build(town, directory, false, collisions);
        await Physics();
        RoomPlayer player = TownBuilder.SpawnPlayer(root, marker);
        Camera3D camera = root.GetViewport().GetCamera3D();
        world.PlayerScene = WorldStart.OutdoorScene;
        QuestActors shown = QuestActors.Show(town, directory, quests, player);
        var panel = new RoomDialogue(quests.Dialogue, player, directory);
        root.AddChild(panel);
        if (scenario == "fire") await Fire();
        else if (scenario == "women") await Women();
        else if (scenario == "thieves") await Thieves();
        else if (scenario == "fright") await Fright();
        else throw new ArgumentException("Use fire, women, thieves or fright.");
        GD.Print($"Brawl check passed. scenario={scenario}");

        async Task Fire()
        {
            player.Position = RoomGeometry.PositionMeters(shown.Areas[quests.Find("d1q01_trigger")!.Handle].Center) with { Y = player.Position.Y };
            for (int i = 0; i < 10 && shown.Playback == null; i++) await Physics();
            shown.Playback!.Skip();
            for (int i = 0; i < 20 && shown.Playback != null; i++) await Physics();
            QuestActor morlok = quests.Find("pers_morlok")!, worker = quests.Find("pers_worker")!;
            await Advance(1);
            Require(morlok.IsFighter && worker.IsFighter && morlok.CanUse && worker.CanUse && !morlok.IsFighting, "Both at the bonfire must talk before the fight.");
            // The first reply of the worker, then of Morlok, whose first reply sends "attack" to the quest (R2099).
            foreach (QuestActor each in new[] { worker, morlok })
            {
                if (each.IsFighting) continue;
                Require(await Talk(each), $"{each.Name} did not talk.");
                GD.Print($"talked={each.Name} fighting={morlok.IsFighting},{worker.IsFighting}");
            }
            Require(morlok.IsFightingPlayer && worker.IsFightingPlayer, "The talk must start the fight with both.");
            int swings = 0;
            double lowest = 1;
            // Take blows first, then answer.
            for (int i = 0; i < 60 && state.Health >= 1; i++) await Advance(0.25);
            Require(state.Health < 1, "Nobody struck the player.");
            // One rifle bullet through both, once they stand in a line: the first dies and the second takes what is left.
            ItemDefinition rifle = session.Inventory.Catalog.Items.First(each => Firearm.Find(each.Weapon) == Firearm.Rifle);
            string? worn = session.Gear.Weapon;
            Require(session.Inventory.Add(rifle.Name, 1) && session.Gear.ToggleEquipped(session.Inventory, rifle.Name), "The rifle did not equip.");
            (string pierced, Vector3 eyes) = ("", camera.Position);
            for (int i = 0; i < 100 && pierced.Length == 0 && !morlok.IsDead && !worker.IsDead; i++)
            {
                await Advance(0.1);
                if (Line() is not { } line) continue;
                camera.GlobalPosition = line.Eye;
                camera.LookAt(line.Far);
                (float first, float second) = (morlok.Health!.Value, worker.Health!.Value);
                shown.Strike(Firearm.Rifle with { Spread = 0.0001f });
                GD.Print($"rifle={first:0.###}->{morlok.Health:0.###} {second:0.###}->{worker.Health:0.###}");
                if (morlok.Health <= 0 && worker.Health < second) pierced = $"{second - worker.Health:0.###}";
            }
            GD.Print($"pierced={pierced}");
            Require(pierced.Length > 0, "No bullet went through the first man.");
            camera.Position = eyes;
            session.Gear.ToggleEquipped(session.Inventory, worn ?? rifle.Name);
            foreach (QuestActor foe in new[] { morlok, worker })
                for (int i = 0; i < 80 && !foe.IsDead; i++)
                {
                    Aim(shown.Nodes[foe.Handle].Position);
                    await Advance(0.7);
                    if (shown.TryAttack()) swings++;
                    lowest = Math.Min(lowest, state.Health);
                    state.Health = 1;
                }
            await Advance(4);
            Require(morlok.IsCorpse && worker.IsCorpse && morlok.CanUse && worker.CanUse, $"Both must die and be searchable: {morlok.IsDead},{morlok.IsCorpse},{worker.IsDead},{worker.IsCorpse}.");
            foreach (QuestActor body in new[] { morlok, worker })
                Require(quests.Use(body.Handle, world.FindActor("player")) && quests.Requests[^1].Contains("Barter", StringComparison.Ordinal), $"{body.Name}'s body did not open: {quests.Requests[^1]}");
            GD.Print($"fire_fight swings={swings} strongest_blow={1 - lowest:0.###} clips={Clips("pers_morlok")}|{Clips("pers_worker")}");

            // From where a bullet meets the first and then the second. A lunge takes a body more than a metre from its place.
            (Vector3 Eye, Vector3 Far)? Line()
            {
                Vector3 near = shown.Nodes[morlok.Handle].GlobalPosition + Vector3.Up * 1.3f, far = shown.Nodes[worker.Handle].GlobalPosition + Vector3.Up * 1.3f;
                Vector3 side = (far - near).Cross(Vector3.Up).Normalized();
                for (int a = -12; a <= 12; a++)
                    for (int b = -4; b <= 4; b++)
                    {
                        Vector3 to = far + side * b * 0.1f, from = near + side * a * 0.1f;
                        from += (from - to).Normalized() * 0.8f;
                        if (shown.Meet(from, to * 2 - from)?.Handle == morlok.Handle && shown.Meet(from, to * 2 - from, morlok.Handle)?.Handle == worker.Handle) return (from, to);
                    }
                return null;
            }
        }

        async Task Women()
        {
            At(13);
            QuestActor woman = await Find(actor => actor.ScriptName == "citizen_woman_victim.bin" && quests.StreetActors.Any(other =>
                other.ScriptName is "citizen_unosha.bin" or "citizen_worker.bin" && Gap(other, actor) < 2500));
            GD.Print($"found_ms={Time.GetTicksMsec()}");
            Stand(woman, 5);
            for (int i = 0; i < 240 && !woman.IsDead; i++) await Advance(0.25);
            int attackers = quests.Requests.Count(line => line.Contains($"attacks {woman.Name} handle={woman.Handle}", StringComparison.Ordinal));
            GD.Print($"woman={woman.Name} dead={woman.IsDead} attackers={attackers} clips={Clips(woman.Name)}");
            Require(attackers > 0 && woman.IsDead, "The men must attack the woman who cries out.");
            Require(state.Reputation >= 1, "The player must not pay for it.");
            await Advance(4);
            Require(quests.StreetActors.All(actor => actor.IsDead || actor.Opponent != woman.Handle), "The men must stop once she is dead.");
        }

        async Task Fright()
        {
            At(13);
            QuestActor woman = await Find(actor => actor.ScriptName is "citizen_woman.bin" or "citizen_girl.bin" && quests.StreetActors.Any(other =>
                other.ScriptName is "citizen_unosha.bin" or "citizen_worker.bin" && Gap(other, actor) < 1300));
            QuestActor man = quests.StreetActors.First(other => other.ScriptName is "citizen_unosha.bin" or "citizen_worker.bin" && Gap(other, woman) < 1300);
            // Behind her, a weapon drawn says nothing; before her eyes it does.
            Vector3 at = shown.Nodes[woman.Handle].Position, ahead = -shown.Nodes[woman.Handle].Basis.Z;
            collisions.Update(town, at);
            player.Position = at - ahead * 3;
            await Physics();
            quests.Frighten(QuestWorld.WeaponDrawn, quests.PlayerPosition!.Value);
            Require(!woman.IsFleeing, "She saw a weapon behind her.");
            (at, ahead) = (shown.Nodes[woman.Handle].Position, -shown.Nodes[woman.Handle].Basis.Z);
            player.Position = at + ahead * 2;
            await Physics();
            quests.Frighten(QuestWorld.WeaponDrawn, quests.PlayerPosition!.Value);
            Require(woman.IsFleeing, "She did not see the weapon.");
            quests.Frighten(QuestWorld.PlayerShot, quests.PlayerPosition!.Value);
            bool looked = false;
            double seconds = 0, first = 0;
            for (; seconds < 90 && woman.IsFleeing && !woman.IsRemoved; seconds += 0.5)
            {
                await Advance(0.5);
                looked |= man.Look != null;
                if (seconds == 4) first = shown.Nodes[woman.Handle].Position.DistanceTo(at);
            }
            GD.Print($"woman={woman.Name} ran_s={seconds} after_4s_m={first:0.0} removed={woman.IsRemoved} legs={woman.IsFleeing} " +
                $"end_m={(woman.IsRemoved ? 0 : shown.Nodes[woman.Handle].Position.DistanceTo(at)):0.0} man={man.Name} looked={looked} clips={Clips(woman.Name)}");
            Require(first > 6 && !woman.IsFleeing, "She did not run away, or never stopped.");
            Require(looked, "The man did not turn to the shot.");
            if (woman.IsRemoved) return;
            bool walks = false;
            for (int i = 0; i < 120 && !walks; i++)
            {
                await Advance(0.25);
                walks = woman.IsRemoved || woman.MovementTarget != null;
            }
            Require(walks, "She did not go back to her walk.");
        }

        async Task Thieves()
        {
            // The region routines of world_danko place no thief on the first day: the first ones come after midnight.
            At(22);
            Require(!world.Regions.Values.SelectMany(each => each).Any(each => each.Extras == "grabitel.xml"), "No thief belongs to the first night.");
            world.Call("SetVariable", ["d1q01", 1000]);
            At(25);
            QuestActor thief = await Find(actor => actor.ScriptName == "grabitel.bin");
            Stand(thief, 4);
            for (int i = 0; i < 160 && state.Health >= 1; i++) await Advance(0.25);
            GD.Print($"thief={thief.Name} fighting={thief.IsFightingPlayer} opponent={thief.Opponent} player={state.Health} clips={Clips(thief.Name)}");
            Require(thief.IsFightingPlayer && state.Health < 1, "The thief must attack the player.");
            // His own triangles: the head, the chest, and the air beside him.
            Vector3 feet = default, aside = default;
            bool sawHead = false, sawChest = false;
            // He may be bent over a blow: look again until he stands.
            for (int i = 0; i < 20 && !(sawHead && sawChest); i++)
            {
                if (i > 0) await Advance(0.1);
                feet = shown.Nodes[thief.Handle].GlobalPosition;
                aside = (feet - camera.GlobalPosition).Cross(Vector3.Up).Normalized();
                (sawHead, sawChest) = (false, false);
                for (float height = 0.9f; height < 2.1f; height += 0.02f)
                    if (Past(feet + Vector3.Up * height) is { } met) (sawHead, sawChest) = (sawHead || met.IsHead && height > 1.4f, sawChest || !met.IsHead && height < 1.5f);
            }
            GD.Print($"thief_body head={sawHead} chest={sawChest} beside={Past(feet + Vector3.Up * 1.2f + aside)}");
            Require(sawHead && sawChest && Past(feet + Vector3.Up * 1.2f + aside) == null, "The shots do not follow the body.");
            double reputation = state.Reputation = 0.5;
            // Shots of the sawn-off shotgun from a metre; the fists finish the fight if they do not.
            ItemDefinition shotgun = session.Inventory.Catalog.Items.First(each => Firearm.Find(each.Weapon) == Firearm.Shotgun);
            string? before = session.Gear.Weapon;
            Require(session.Inventory.Add(shotgun.Name, 1) && session.Gear.ToggleEquipped(session.Inventory, shotgun.Name), "The shotgun did not equip.");
            float healthy = thief.Health!.Value;
            for (int i = 0; i < 5 && thief.Health >= healthy; i++)
            {
                Aim(shown.Nodes[thief.Handle].Position);
                await Advance(0.1);
                shown.Strike(Firearm.Shotgun);
            }
            GD.Print($"thief_shot health={healthy:0.###}->{thief.Health:0.###}");
            Require(thief.Health < healthy, "No pellet reached the thief.");
            // Into the ground: one puff for the whole shot.
            int puffs = shown.Ricochets;
            camera.LookAt(camera.GlobalPosition + Vector3.Down + aside * 0.8f);
            shown.Strike(Firearm.Shotgun);
            Require(shown.Ricochets == puffs + 1, $"The ground took {shown.Ricochets - puffs} puffs.");

            (int Handle, bool IsHead)? Past(Vector3 point) => shown.Meet(camera.GlobalPosition, camera.GlobalPosition + (point - camera.GlobalPosition) * 1.5f);
            session.Gear.ToggleEquipped(session.Inventory, before ?? shotgun.Name);
            for (int i = 0; i < 80 && !thief.IsDead; i++)
            {
                Aim(shown.Nodes[thief.Handle].Position);
                await Advance(0.7);
                shown.TryAttack();
                state.Health = 1;
            }
            await Advance(5);
            Require(thief.IsCorpse && thief.CanUse, "The thief must leave a body to search.");
            Require(state.Reputation > reputation, "Killing a thief must raise the reputation (R2986).");
            Require(quests.Use(thief.Handle, world.FindActor("player")), "The thief's body did not open.");
            ItemContainer loot = quests.TakeLootRequest() ?? throw new InvalidOperationException("The thief had nothing on him.");
            GD.Print($"thief_loot={string.Join(',', loot.Items.Select(item => $"{item.Name}:{item.Count}"))} reputation={state.Reputation:0.###}");
        }

        // A citizen the region table places somewhere in the town: stand in each district that asks for one until it appears.
        async Task<QuestActor> Find(Func<QuestActor, bool> match)
        {
            foreach (StreetRegion region in quests.Streets!.Regions)
            {
                player.SetPhysicsProcess(false);
                player.Position = RoomGeometry.PositionMeters(region.Center) + Vector3.Up * 60;
                for (int i = 0; i < 12; i++) await Advance(0.1);
                if (quests.StreetActors.FirstOrDefault(match) is { } found) return found;
            }
            GD.Print($"regions={string.Join(';', world.Regions.Values.SelectMany(r => r).Select(r => r.Extras).Distinct())}");
            throw new InvalidOperationException("No such citizen in any district.");
        }

        void At(int hour)
        {
            ulong began = Time.GetTicksMsec();
            host.Advance(TimeSpan.FromHours(hour) - host.Clock.Elapsed);
            GD.Print($"skipped_to={hour} ms={Time.GetTicksMsec() - began}");
        }

        void Stand(QuestActor actor, float meters)
        {
            Vector3 at = shown.Nodes[actor.Handle].Position;
            collisions.Update(town, at);
            Vector3 best = at + Vector3.Forward * meters;
            foreach (Vector3 side in new[] { Vector3.Forward, Vector3.Back, Vector3.Left, Vector3.Right })
            {
                using var ray = PhysicsRayQueryParameters3D.Create(at + Vector3.Up, at + side * meters + Vector3.Up, RoomGeometry.SolidLayers);
                using var wall = root.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                if (wall.Count == 0) { best = at + side * meters; break; }
            }
            player.Position = best;
            camera.LookAt(at + Vector3.Up * 1.35f);
        }

        void Aim(Vector3 feet)
        {
            Vector3 away = (player.Position - feet).Slide(Vector3.Up).Normalized();
            player.Position = feet + (away.IsZeroApprox() ? Vector3.Forward : away) * 1.1f;
            camera.LookAt(feet + Vector3.Up * 1.35f);
        }

        async Task<bool> Talk(QuestActor actor)
        {
            foreach (Vector3 side in new[] { Vector3.Left, Vector3.Forward, Vector3.Back, Vector3.Right })
            {
                Vector3 feet = shown.Nodes[actor.Handle].Position;
                player.Position = feet + side * 1.1f;
                camera.LookAt(feet + Vector3.Up * 1.35f);
                await Physics();
                if (shown.TryUse(panel) != actor.Handle) continue;
                await root.ToSignal(root.GetTree(), SceneTree.SignalName.ProcessFrame);
                for (int turns = 0; panel.Visible && turns < 20; turns++) panel.SelectReply(Key.Key1);
                await Advance(0.1);
                return quests.Dialogue.HasEnded;
            }
            return false;
        }

        static float Gap(QuestActor a, QuestActor b) => (a.Position!.Value - b.Position!.Value).Length();

        static string Clips(string actor) => string.Join(',', CharacterAnimation.Played.Keys.Where(key => key.Actor == actor).Select(key => key.Clip).Distinct());

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        async Task Advance(double seconds)
        {
            // Frames of at most a tenth of a second: a fight is decided by clips of a few tenths.
            for (double left = seconds; left > 1e-6; left -= 0.1)
            {
                host.Advance(host.Clock.FrameDuration(Math.Min(left, 0.1)));
                await Physics();
            }
            session.Refresh();
        }

        async Task Physics() => await root.ToSignal(root.GetTree(), SceneTree.SignalName.PhysicsFrame);
    }
}
#endif
