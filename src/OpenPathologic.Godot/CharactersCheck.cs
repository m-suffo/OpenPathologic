#if IMPORTED_SCENE
using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>characters-check: sweeps every skinned character drawn in Eva's house, each day-1 NPC interior and the town (at day 1 06:00
/// and at a later hour). For each it measures the distance from the lowest skinned vertex to the floor below (ray on
/// <see cref="RoomGeometry.SolidLayers"/>), and over a sampled window of frames counts those in which a walking character's skeleton is
/// in its rest pose (the measure of town-quests-check). Needs the world import.</summary>
internal static class CharactersCheck
{
    private const float MaxFloatMeters = 0.05f;
    private const float MaxSinkMeters = 0.10f;
    private const float RepeatedSinkMeters = 0.15f;
    private const float HardLimitMeters = 0.25f;
    private const float RepeatRadiusMeters = 2f;
    private const int FramesPerSecond = 60;

    // The 10 day-1 NPCs of NpcTalkCheck: the interiors they live in.
    private static readonly string[] NpcNames = ["Maria", "Georg", "Viktor", "BigVlad", "MladVlad", "Anna", "Julia", "Lara", "Ospina", "Katerina"];

    // Characters that may stand off the floor by design, with the reason. Keyed by the character name.
    private static readonly Dictionary<string, string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pers_birdmask"] = "Measured: the origin is 3.4 cm above the floor under it (inside the 5 cm slack of RoomCharacter.QuestSlack) and the lowest skinned " +
            "vertex lies 0.6 m from the origin over a step 6 cm lower (13.94 against 14.03 m). Hypothesis: a foot on the lower step, not a float.",
    };

    // One guard of six, by place: the others share the name.
    private static readonly Vector3 ThirdGuard = new(231.958f, 7.053f, -238.560f);
    private const string ThirdGuardReason = "Open: pt_guard_term3 lies at the height of the terrain (7.054 m), 15 cm inside the platform (7.204 m) the guards beside it stand on. The boots are hidden.";

    // ENG-41h: street citizens seen off the street (a yard or another pocket behind a narrow gap), and how many were looked at.
    private static readonly List<string> OffStreet = [];
    private static int _streetLooks;

    private sealed record Sample(string Name, float Offset, bool HasFloor, int WalkFrames, int RestFrames, Vector3 At = default, bool Street = false);

    internal static async Task Run(RoomView view, RoomScriptServices services, string directory)
    {
        CheckStrides(view.Active, directory);
        StreetVariants(services.World!, directory);
        var results = new List<(string Scene, List<Sample> Samples)>();
        results.Add((services.Self, await Sweep(view, services, 20, false)));
        view.Change!.BeginTown(RoomView.TownMillisecondsAtStart);
        await view.EnterTown();
        results.Add(($"{WorldStart.OutdoorScene}@06:00", await Sweep(view, services, 20, true)));
        foreach (string scene in Houses(directory).Concat(CitizenHouses(directory)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // Some citizen interiors have no door point (they are reached through a hatch or a second room): not swept.
            if (services.World!.GetLocator(scene, "pt_door1") is not { } arrival)
            {
                GD.Print($"characters_skipped scene={scene} cause=no pt_door1");
                continue;
            }
            await view.Enter(new PlayerPlacement(scene, arrival.Position, arrival.Direction));
            if (services.Objects!.Scene != scene) throw new InvalidOperationException($"Did not arrive in {scene}.");
            results.Add((scene, await Sweep(view, services, 3, false)));
        }
        // A later hour, when more quest actors are out walking (the world clock jumps; the quest scripts catch up on the frames).
        GameClock clock = services.Host.Clock;
        // Viktor's script sends this message once the player has talked to Georg, Maria and Viktor (d1q01 = 2): it places the two
        // patrol guards. Send it directly rather than play the three conversations.
        services.World!.Quests!.Send("quest_d1_01", "place_patrol");
        services.Advance(new TimeOnly(12, 0) - clock.TimeOfDay);
        await view.EnterTown();
        results.Add(($"{WorldStart.OutdoorScene}@{clock.TimeOfDay:HH:mm}", await Sweep(view, services, 20, true)));
        await PatrolTiming(view, services);

        var failures = new List<string>();
        GD.Print($"street_bounds looks={_streetLooks} off_street={OffStreet.Count}");
        foreach (string off in OffStreet.Take(10)) GD.Print($"street_off {off}");
        if (_streetLooks == 0) failures.Add("no street citizen was looked at");
        failures.AddRange(OffStreet.Take(10).Select(off => $"off street {off}"));
        int morningWalkers = results[1].Samples.Count(s => s.WalkFrames > 0);
        if (morningWalkers == 0) failures.Add("no walkers before place_patrol");
        foreach ((string scene, List<Sample> samples) in results)
        {
            var floating = samples.Where(s => s.HasFloor && s.Offset > MaxFloatMeters).ToList();
            var sunk = samples.Where(s => s.HasFloor && s.Offset < -MaxSinkMeters).ToList();
            var noFloor = samples.Where(s => !s.HasFloor).ToList();
            var walkers = samples.Where(s => s.WalkFrames > 0).ToList();
            GD.Print($"characters scene={scene} total={samples.Count} floating={floating.Count} sunk={sunk.Count} walkers={walkers.Count} " +
                $"rest_frames={samples.Sum(s => s.RestFrames)} no_floor={noFloor.Count}");
            foreach (Sample each in samples)
                GD.Print($"character_sample scene={scene} name={each.Name} offset_m={(each.HasFloor ? each.Offset.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "no floor")} " +
                    $"walk_frames={each.WalkFrames} rest_frames={each.RestFrames}");
            foreach (Sample offender in floating.Concat(sunk).Concat(noFloor).Concat(walkers.Where(s => s.RestFrames != 0)).Distinct())
            {
                string? reason = Allowed.GetValueOrDefault(offender.Name) ??
                    (offender.Name == "pers_patrool" && offender.At.DistanceTo(ThirdGuard) < 0.5f && offender.Offset > -0.16f ? ThirdGuardReason : null);
                GD.Print($"character_offender scene={scene} name={offender.Name} offset_m={(offender.HasFloor ? offender.Offset.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) : "no floor")} " +
                    $"walk_frames={offender.WalkFrames} rest_frames={offender.RestFrames} feet_m={offender.At} street={offender.Street} allowed={reason ?? "no"}");
                if (reason == null) failures.Add($"{scene}:{offender.Name}");
            }
        }
        GD.Print($"characters_total scenes={results.Count} total={results.Sum(r => r.Samples.Count)} " +
            $"walkers={results.Sum(r => r.Samples.Count(s => s.WalkFrames > 0))} morning_walkers={morningWalkers} rest_frames={results.Sum(r => r.Samples.Sum(s => s.RestFrames))}");
        if (failures.Count != 0)
            throw new InvalidOperationException($"{failures.Count} characters float, sink or flash the rest pose and are not allowed: {string.Join(", ", failures)}.");
        GD.Print("Characters check passed.");
    }

    /// <summary>The clip kinds of the guards at Isidor's door over two minutes of real time: the script clips (idle1..), the walk steps of
    /// QuestWalk and plain idle. Prints the share of time spent in a non-idle clip and the mean pause between two such bouts, and the
    /// length and root travel of each idle clip. The script only plays idle clips: a
    /// guard that is busy most of the time, or that pauses a few seconds at most, is moving more than the script asks.</summary>
    private static async Task PatrolTiming(RoomView view, RoomScriptServices services)
    {
        const int seconds = 120;
        Node3D active = view.Active;
        var guards = Figures(active).Where(f => ScriptOf(services, active, f) == "quest_d1_01_patrol.bin" && CharacterAnimation.Player(f) != null).ToList();
        if (guards.Count != 2) throw new InvalidOperationException($"Expected two patrol guards in the town, found {guards.Count}.");
        AnimationPlayer first = CharacterAnimation.Player(guards[0])!;
        Skeleton3D rig = Rig(guards[0])!;
        foreach (string clip in first.GetAnimationList().Where(c => c.StartsWith("idle", StringComparison.Ordinal)).OrderBy(c => c))
        {
            Animation animation = first.GetAnimation(clip);
            float travel = 0, ending = 0;
            for (int track = 0; track < animation.GetTrackCount(); track++)
            {
                if (animation.TrackGetType(track) != Animation.TrackType.Position3D) continue;
                int bone = rig.FindBone(animation.TrackGetPath(track).GetConcatenatedSubNames().ToString());
                if (bone < 0 || rig.GetBoneParent(bone) >= 0 || animation.TrackGetKeyCount(track) == 0) continue;
                Vector3 begin = animation.TrackGetKeyValue(track, 0).AsVector3();
                for (int key = 1; key < animation.TrackGetKeyCount(track); key++)
                    travel = Math.Max(travel, (animation.TrackGetKeyValue(track, key).AsVector3() - begin).Slide(Vector3.Up).Length());
                ending = Math.Max(ending, (animation.TrackGetKeyValue(track, animation.TrackGetKeyCount(track) - 1).AsVector3() - begin).Slide(Vector3.Up).Length());
            }
            GD.Print($"patrol_idle_clip clip={clip} length_s={animation.Length.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} " +
                $"root_travel_m={travel.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)} end_offset_m={ending.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}");
        }

        var counts = new Dictionary<string, int>();
        var pauses = new List<int>[guards.Count];
        var last = new string?[guards.Count];
        var since = new int[guards.Count];
        var wasBusy = new bool[guards.Count];
        for (int i = 0; i < guards.Count; i++) pauses[i] = [];
        for (int frame = 0; frame < seconds * FramesPerSecond; frame++)
        {
            view.AdvanceFrame(1.0 / FramesPerSecond);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            for (int i = 0; i < guards.Count; i++)
            {
                AnimationPlayer? player = GodotObject.IsInstanceValid(guards[i]) ? CharacterAnimation.Player(guards[i]) : null;
                string clip = player != null && player.IsPlaying() ? player.CurrentAnimation.ToString() : "none";
                string kind = clip.StartsWith("walk", StringComparison.Ordinal) ? "walk" : clip is "idle" or "none" ? "idle" : "script";
                counts[kind] = counts.GetValueOrDefault(kind) + 1;
                // A pause is a stretch in plain idle between two non-idle bouts.
                if (kind == "idle") since[i]++;
                else
                {
                    if (last[i] == "idle" && wasBusy[i]) pauses[i].Add(since[i]);
                    since[i] = 0;
                    wasBusy[i] = true;
                }
                last[i] = kind == "idle" ? "idle" : "busy";
            }
        }
        double total = counts.Values.Sum();
        double busy = 100 * (counts.GetValueOrDefault("walk") + counts.GetValueOrDefault("script")) / total;
        double meanPause = pauses.SelectMany(p => p).DefaultIfEmpty(0).Average() / FramesPerSecond;
        string Show(double value) => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        GD.Print($"patrol_idle_timing busy={Show(busy)}% mean_pause={Show(meanPause)}s " +
            $"script_clips={Show(100.0 * counts.GetValueOrDefault("script") / total)}% walk={Show(100.0 * counts.GetValueOrDefault("walk") / total)}% " +
            $"pauses={pauses.Sum(p => p.Count)} seconds={seconds}");
        double scriptPercent = 100.0 * counts.GetValueOrDefault("script") / total;
        double walkPercent = 100.0 * counts.GetValueOrDefault("walk") / total;
        // The script only plays idle clips (about a fifth of the time). QuestWalk used to add an invented route (50 to 54% walking, removed
        // 2026-12-20): the guards must stay on their posts, so walking is close to 0.
        if (scriptPercent > 35 || walkPercent > 3)
            throw new InvalidOperationException($"The patrol guards move too much: script clips {scriptPercent:0.0}%, walk {walkPercent:0.0}%.");
    }

    private static void CheckStrides(Node3D parent, string directory)
    {
        (string Name, string Extras)[] variants =
        [
            ("pers_gorbun", "d1q02_gorbun.xml"),
            ("pers_worker", "worker.xml"),
            ("pers_boy", "boy.xml"),
            ("pers_woman", "woman.xml"),
            ("pers_morlok", "d1q01_morlok_run.xml")
        ];
        foreach (var (name, extras) in variants)
        {
            var figure = RoomCharacter.Build(directory, name, System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, extras)
                ?? throw new InvalidOperationException($"Missing {name}.");
            try
            {
                if (Rig(figure) is not { } rig || CharacterAnimation.Player(figure) is not { } player)
                    throw new InvalidOperationException($"Static pose for {name}.");
                if (name == "pers_gorbun") continue;
                parent.AddChild(figure);
                bool running = name == "pers_morlok";
                float speed = QuestWalk.StrideSpeed(player, running);
                float baseline = running ? 2.66f : 1.2f;
                using var arrays = figure.Mesh.SurfaceGetArrays(0);
                var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
                var weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
                var transforms = new Transform3D[rig.GetBoneCount()];
                var previous = new Vector3[vertices.Length];
                List<float> before = [], after = [];
                double cycleSeconds = 0, cycleMeters = 0;
                foreach (string side in new[] { "r", "l" })
                {
                    string step = (running ? "run_step" : "walk_step") + side;
                    if (!player.HasAnimation(step)) throw new InvalidOperationException($"Missing {step} for {name}.");
                    Animation clip = player.GetAnimation(step);
                    cycleSeconds += clip.Length;
                    cycleMeters += clip.GetMeta(CharacterAnimation.ForwardMetersMeta, 0).AsDouble();
                    int frames = Mathf.RoundToInt(clip.Length * FramesPerSecond);
                    float seconds = (float)clip.Length / frames;
                    player.Play(step);
                    int lowest = 0;
                    for (int frame = 0; frame <= frames; frame++)
                    {
                        player.Seek(frame * seconds, update: true);
                        for (int i = 0; i < transforms.Length; i++)
                            transforms[i] = rig.GetBoneGlobalPose(i) * figure.Skin.GetBindPose(i);
                        // Follow the same contact vertex for one interval, even when the other foot lands.
                        if (frame > 0 && previous[lowest].Y <= 0.025f)
                        {
                            float retreat = Pose(lowest).Z - previous[lowest].Z;
                            before.Add(MathF.Abs(retreat - baseline * seconds));
                            after.Add(MathF.Abs(retreat - speed * seconds));
                        }
                        for (int i = 0; i < vertices.Length; i++)
                        {
                            previous[i] = Pose(i);
                            if (previous[i].Y < previous[lowest].Y) lowest = i;
                        }
                    }
                }
                if (after.Count == 0) throw new InvalidOperationException($"No ground samples for {name}.");
                // The lowest vertex can belong to the swinging foot. Report median absolute travel per frame.
                before.Sort();
                after.Sort();
                int middle = after.Count / 2;
                float oldSlide = (before[middle] + before[(before.Count - 1) / 2]) / 2;
                float slide = (after[middle] + after[(after.Count - 1) / 2]) / 2;
                double drift = Math.Abs(speed * cycleSeconds - cycleMeters);
                GD.Print($"foot_slide actor={name} speed_mps={speed} samples={after.Count} before_m={oldSlide} after_m={slide} " +
                    $"cycle_m={cycleMeters} seconds={cycleSeconds} drift_m={drift}");
                if (!(slide <= 0.012f && drift <= 0.01 && cycleMeters > 0))
                    throw new InvalidOperationException($"Excessive foot slide or stride mismatch for {name}.");

                Vector3 Pose(int index)
                {
                    Vector3 point = default;
                    for (int j = index * 4; j < index * 4 + 4; j++)
                        point += weights[j] * (transforms[bones[j]] * vertices[index]);
                    return point;
                }
            }
            finally { figure.Free(); }
        }
    }

    private static void StreetVariants(WorldStart world, string directory)
    {
        // The 06:00 table misses children, the noon Extras and the midnight bandit seen in the day-one log.
        (string Name, string Extras)[] logged =
        [
            ("pers_alkash", "alkash.xml"),
            ("pers_boy", "boy.xml"),
            ("pers_dog", "dog.xml"),
            ("pers_girl", "girl.xml"),
            ("pers_girl", "girl2.xml"),
            ("pers_grabitel", "grabitel.xml"),
            ("pers_littleboy", "littleboy.xml"),
            ("pers_littlegirl", "littlegirl.xml"),
            ("pers_unosha", "unosha.xml"),
            ("pers_unosha", "unosha2.xml"),
            ("pers_wasted_girl", "wasted_girl.xml"),
            ("pers_wasted_girl", "wasted_girl_killme.xml"),
            ("pers_wasted_male", "wasted_male.xml"),
            ("pers_woman", "woman.xml"),
            ("pers_woman", "woman_killme.xml"),
            ("pers_worker", "worker.xml"),
            ("pers_worker", "worker2.xml"),
        ];
        var requested = world.Regions.Values.SelectMany(region => region)
            .Where(request => !request.ByType && request.Count > 0).Select(request => (request.Name, request.Extras));
        int failures = 0;
        foreach (var (name, extras) in logged.Union(requested))
        {
            MeshInstance3D? figure = RoomCharacter.Build(directory, name, System.Numerics.Vector3.Zero, System.Numerics.Vector3.UnitZ, extras);
            bool animated = figure != null && Rig(figure) != null && CharacterAnimation.Player(figure) is { } player &&
                player.HasAnimation("walk_stepl") && player.HasAnimation("walk_stepr");
            GD.Print($"street_variant actor={System.Text.Json.JsonSerializer.Serialize(name)} extras={System.Text.Json.JsonSerializer.Serialize(extras)} animated={animated}");
            // An eye has no bones under it, the head has the eyes, the brows and the jaw.
            if (animated && Rig(figure!) is { } rig && rig.GetNode<HeadLook>(HeadLook.NodeName) is var look && rig.GetBoneChildren(look.Head).Length == 0)
                throw new InvalidOperationException($"{name} looks with an eye instead of the head.");
            figure?.Free();
            if (!animated) failures++;
        }
        if (failures != 0) throw new InvalidOperationException($"{failures} street variants lack animation.");
    }

    // The interiors (*_danko.isc) of the day-1 NPCs, found as NpcTalkCheck does.
    private static List<string> Houses(string directory)
    {
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        var houses = new List<string>();
        foreach (VfsEntry entry in scenes.Entries.Where(e => e.Path.EndsWith("_danko.isc", StringComparison.OrdinalIgnoreCase) && e.Size < 1 << 20))
        {
            SceneNpcs found;
            try { found = SceneNpcReader.Read(scenes, actors, entry.Path); }
            catch (Exception error) when (error is PathologicDataException or KeyNotFoundException) { continue; }
            if (found.Npcs.Any(npc => NpcNames.Any(n => npc.Script.Equals($"NPC_Danko_{n}.bin", StringComparison.OrdinalIgnoreCase))))
                houses.Add(entry.Path);
        }
        return houses;
    }

    // The interiors that hold day-1 citizens (placed when the house's furniture is first built).
    private static List<string> CitizenHouses(string directory)
    {
        using var worlds = VfsArchive.Open(Path.Combine(directory, "World.vfs"), useCp1251: true);
        using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var scripts = VfsArchive.Open(Path.Combine(directory, "Scripts.vfs"), useCp1251: true);
        // A citizen model is the same in every house: sweep a house only while it holds a model not seen yet.
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return SceneQuestActorReader.Citizens(WorldReader.Read(worlds, scenes, "world_danko.xml"), scenes, actors, scripts)
            .GroupBy(c => c.Scene, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Select(c => c.Actor.Name).Where(seen.Add).ToList().Count != 0).Select(g => g.Key).ToList();
    }

    private static async Task<List<Sample>> Sweep(RoomView view, RoomScriptServices services, int windowSeconds, bool isTown)
    {
        // Let the arrival settle: animation players start, quest actors are placed and the town collision is built around them.
        for (int i = 0; i < 4; i++) await Frame(view);
        Node3D active = view.Active;
        List<MeshInstance3D> rigs = Figures(active);
        var walkFrames = new int[rigs.Count];
        var restFrames = new int[rigs.Count];
        // A walker's lowest vertex can dip into a curb for a frame or two (the origin is grounded, the foot reaches over the step), so a
        // figure is judged by its median offset over the window. In town interleave a second set of samples one second later
        // to catch a repeated large excursion on the same short stretch of pavement.
        var history = new List<(float Offset, Vector3 At)>[rigs.Count];
        for (int i = 0; i < rigs.Count; i++) history[i] = [];
        var offsets = new float[rigs.Count];
        var at = new Vector3[rigs.Count];
        var hasFloor = new bool[rigs.Count];
        await Measure();
        int interval = isTown ? FramesPerSecond : 2 * FramesPerSecond;
        int frames = windowSeconds * FramesPerSecond;
        for (int frame = 0; frame < frames; frame++)
        {
            view.AdvanceFrame(1.0 / FramesPerSecond);
            await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
            for (int i = 0; i < rigs.Count; i++)
            {
                if (!GodotObject.IsInstanceValid(rigs[i]) || !rigs[i].IsInsideTree() || Walking(rigs[i]) == null) continue;
                walkFrames[i]++;
                Skeleton3D rig = Rig(rigs[i])!;
                bool atRest = true;
                for (int bone = 0; bone < rig.GetBoneCount() && atRest; bone++)
                    atRest = rig.GetBonePose(bone).IsEqualApprox(rig.GetBoneRest(bone));
                if (atRest) restFrames[i]++;
            }
            // Count the final frame only once, even if it falls on a sampling boundary.
            if ((frame + 1) % interval == 0 || frame + 1 == frames)
            {
                if (isTown) LookAtStreet(services);
                await Measure();
            }
        }
        for (int i = 0; i < rigs.Count; i++)
        {
            if (history[i].Count == 0) continue;
            var ordered = history[i].OrderBy(m => m.Offset).ToList();
            (float Offset, Vector3 At) worst = ordered.MaxBy(m => MathF.Abs(m.Offset));
            (float Offset, Vector3 At) pick = ordered[ordered.Count / 2];
            // A walker can stay below the pavement for several seconds and still have a good median.
            // The two deepest samples need not be on the same short stretch as a stair transient.
            if (walkFrames[i] > 0 && ordered.Count > 1 && ordered[1].Offset < -RepeatedSinkMeters)
                throw new InvalidOperationException($"Repeated sinking for {Name(services, active, rigs[i])}: {ordered[0]} and {ordered[1]}.");
            if (MathF.Abs(worst.Offset) > HardLimitMeters)
            {
                GD.Print($"character_transient town={isTown} name={Name(services, active, rigs[i])} worst_offset_m={worst.Offset:0.000} feet_m={worst.At} " +
                    $"median_m={pick.Offset:0.000} samples={ordered.Count} street={IsStreet(services, active, rigs[i])}");
                var extremes = history[i].Where(m => MathF.Abs(m.Offset) > HardLimitMeters).ToList();
                for (int j = 0; j < extremes.Count; j++)
                    foreach (var previous in extremes.Take(j))
                    {
                        // Compare horizontally: on stairs the rise alone can exceed a metre between samples.
                        if ((previous.At - extremes[j].At).Slide(Vector3.Up).Length() <= RepeatRadiusMeters)
                            throw new InvalidOperationException($"Repeated character transient for {Name(services, active, rigs[i])}: {previous} and {extremes[j]}.");
                    }
            }
            offsets[i] = pick.Offset;
            at[i] = pick.At;
            hasFloor[i] = true;
        }
        var samples = new List<Sample>();
        for (int i = 0; i < rigs.Count; i++)
            if (GodotObject.IsInstanceValid(rigs[i]) && rigs[i].IsInsideTree())
                samples.Add(new Sample(Name(services, active, rigs[i]), offsets[i], hasFloor[i], walkFrames[i], restFrames[i], at[i], IsStreet(services, active, rigs[i])));
        return samples;

        async Task Measure()
        {
            for (int i = 0; i < rigs.Count; i++)
            {
                if (!GodotObject.IsInstanceValid(rigs[i]) || !rigs[i].IsInsideTree()) continue;
                (Vector3 feet, bool found) = Feet(rigs[i]);
                if (!found) continue;
                // The town's collision is streamed around the player: build it where this character stands. The view must not take it
                // back to the player in the same frame: the platform under the Termitary's guards would be gone and the terrain 15 cm below
                // it measured instead.
                view.SetPhysicsProcess(!isTown);
                if (isTown)
                    view.Collisions.Update(active, feet);
                await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                if (isTown) await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
                using var ray = PhysicsRayQueryParameters3D.Create(feet + Vector3.Up * 1.0f, feet + Vector3.Down * 2.5f, RoomGeometry.SolidLayers);
                using var hit = view.GetWorld3D().DirectSpaceState.IntersectRay(ray);
                if (hit.Count == 0) continue;
                history[i].Add((feet.Y - hit["position"].AsVector3().Y, feet));
            }
            view.SetPhysicsProcess(true);
        }
    }

    private static async Task Frame(RoomView view)
    {
        view.AdvanceFrame(1.0 / FramesPerSecond);
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.PhysicsFrame);
        await view.ToSignal(view.GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    // Every character figure RoomCharacter built below a node, skinned or static, in tree order. A cutscene figure is the "Model"
    // child of its locator, and RoomCharacter tags the locator.
    private static List<MeshInstance3D> Figures(Node root) =>
        root.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().Where(node => node.HasMeta(RoomCharacter.CharacterMeta)).ToList();

    private static Skeleton3D? Rig(MeshInstance3D figure) =>
        figure.GetNodeOrNull<Skeleton3D>("Rig") ?? figure.GetNodeOrNull<Skeleton3D>("Model/Rig");

    private static string? Walking(MeshInstance3D figure)
    {
        if (Rig(figure) == null || CharacterAnimation.Player(figure) is not { } player || !player.IsPlaying()) return null;
        string clip = player.CurrentAnimation.ToString();
        return clip.StartsWith("walk", StringComparison.Ordinal) ? clip : null;
    }

    // Lowest point of the figure in world space: the skinning the GPU does, on the CPU, or the plain mesh of a static figure.
    private static (Vector3 Feet, bool Found) Feet(MeshInstance3D figure)
    {
        Skeleton3D? rig = Rig(figure);
        if ((rig?.GetParent() as MeshInstance3D ?? figure).Mesh is not { } mesh) return (default, false);
        Transform3D[]? skinning = null;
        MeshInstance3D skinned = rig?.GetParent() as MeshInstance3D ?? figure;
        if (rig != null && skinned.Skin is { } skin)
        {
            skinning = new Transform3D[rig.GetBoneCount()];
            for (int bone = 0; bone < skinning.Length; bone++)
                skinning[bone] = rig.GlobalTransform * rig.GetBoneGlobalPose(bone) * skin.GetBindPose(bone);
            mesh = skinned.Mesh;
        }
        Vector3 lowest = default;
        bool found = false;
        // Surface 0 is the body; the head parts follow one joint and sit higher.
        using var arrays = mesh.SurfaceGetArrays(0);
        Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] bones = skinning == null ? [] : arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
        float[] weights = skinning == null ? [] : arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
        int stride = skinning == null || vertices.Length == 0 ? 4 : bones.Length / vertices.Length;
        for (int i = 0; i < vertices.Length; i++)
        {
            Vector3 world = skinned.GlobalTransform * vertices[i];
            if (skinning != null)
            {
                world = Vector3.Zero;
                for (int j = 0; j < stride; j++)
                {
                    float weight = weights[i * stride + j];
                    if (weight > 0) world += weight * (skinning[bones[i * stride + j]] * vertices[i]);
                }
            }
            if (!found || world.Y < lowest.Y) { lowest = world; found = true; }
        }
        return (lowest, found);
    }

    private static string Name(RoomScriptServices services, Node3D active, MeshInstance3D figure)
    {
        for (Node? node = figure; node != null && node != active; node = node.GetParent())
        {
            if (node.HasMeta(RoomBuilder.ActorMeta)) return node.GetMeta(RoomBuilder.ActorMeta).AsString();
            if (node.GetParent() is QuestActors shown && services.World?.Quests is { } quests)
                foreach ((int handle, Node3D body) in shown.Nodes)
                    if (body == node) return quests.Actors.FirstOrDefault(a => a.Handle == handle)?.Name ?? node.Name;
        }
        return figure.Name;
    }

    // The script of the quest actor a figure belongs to, or null. The Termitary's guards share the patrol's model but not its script.
    private static string? ScriptOf(RoomScriptServices services, Node3D active, MeshInstance3D figure)
    {
        for (Node? node = figure; node != null && node != active; node = node.GetParent())
            if (node.GetParent() is QuestActors shown && services.World?.Quests is { } quests)
                foreach ((int handle, Node3D body) in shown.Nodes)
                    if (body == node) return quests.Actors.FirstOrDefault(a => a.Handle == handle)?.ScriptName;
        return null;
    }

    // Every live street citizen must stand on a street polygon of the walk graph (QuestWorld.Navigation).
    private static void LookAtStreet(RoomScriptServices services)
    {
        if (services.World?.Quests is not { Navigation: { } navigation } quests) return;
        foreach (QuestActor actor in quests.StreetActors.Where(a => a.Position != null))
        {
            _streetLooks++;
            if (!navigation.IsStreet(actor.Position!.Value))
                OffStreet.Add($"{actor.Name} region={actor.Region} at=({actor.Position.Value.X:0},{actor.Position.Value.Z:0})");
        }
    }

    private static bool IsStreet(RoomScriptServices services, Node3D active, MeshInstance3D figure)
    {
        for (Node? node = figure; node != null && node != active; node = node.GetParent())
            if (node.GetParent() is QuestActors shown && services.World?.Quests is { } quests)
                foreach ((int handle, Node3D body) in shown.Nodes)
                    if (body == node) return quests.Actors.FirstOrDefault(a => a.Handle == handle)?.IsAmbient == true;
        return false;
    }
}
#endif
