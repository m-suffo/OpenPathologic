using Godot;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Diagnostics;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

/// <summary>Standalone headless runner via --script res://AnimationCheck.cs -- anim-check &lt;data&gt;.</summary>
public sealed partial class AnimationCheck : SceneTree
{
    public override async void _Initialize()
    {
        try
        {
            if (OS.GetCmdlineUserArgs() is not ["anim-check", var directory])
                throw new ArgumentException("Use anim-check <data>.");
            Run(Root, directory);
            // Rooms enter the tree (and their characters settle on the floor) on the next frame.
            List<(string Scene, Node3D Holder)> rooms = AddRooms(Root, directory);
            await ToSignal(this, SceneTree.SignalName.ProcessFrame);
            CheckFloors(rooms);
            Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr(System.Text.Json.JsonSerializer.Serialize(error.ToString()));
            Quit(1);
        }
    }

    internal static void Run(Node parent, string directory)
    {
        using var actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
        using var geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
        var players = new List<AnimationPlayer>();
        string[] names = ["cs_d1q01_morlok", "cs_d1q01_worker", "pers_birdmask", "pers_whitemask",
            "NPC_Eva", "NPC_Maria", "NPC_Georg", "NPC_Viktor", "NPC_Alexandr", "NPC_BigVlad",
            "NPC_MladVlad", "NPC_Anna", "NPC_Julia", "NPC_Lara", "NPC_Ospina"];
        foreach (string name in names)
        {
            int remaining = RoomBuilder.MaxRoomSize;
            SceneActor actor = SceneActorParser.Parse(RoomBuilder.Read(actors, actors.GetEntry(name),
                StaticMeshParser.MaxSize, ref remaining));
            var declaration = new SceneActorDeclaration(name, actor.RecordType == 16 ? actor with { RecordType = 4 } : actor)
            {
                Location = new ScenePoint(name, Position.Zero, Position.UnitZ)
            };
            string? extras = name.StartsWith("NPC_", StringComparison.Ordinal) ? $"NPC_Danko_{name[4..]}.xml" : null;
            MeshInstance3D locator = RoomCharacter.Build(declaration, actors, geometries, _ => RoomTexture.Material(null),
                ref remaining, extras)
                ?? throw new InvalidOperationException("Missing character.");
            parent.AddChild(locator);
            var model = locator.GetNodeOrNull<MeshInstance3D>("Model") ?? locator;
            var rig = model.GetNode<Skeleton3D>("Rig");
            var player = model.GetNode<AnimationPlayer>("Playback");
            player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
            players.Add(player);
            rig.ResetBonePoses();
            float rest = MaxRestDistance(model, rig);
            if (!float.IsFinite(rest) || rest >= 0.001f)
                throw new InvalidOperationException($"Invalid rest pose for {name} ({rest} m).");
            if (actor.RecordType == 16)
            {
                var world = new WorldStart(new WorldDefinition("check", new Dictionary<string, string>()), _ => [], _ => { });
                world.Quests = new QuestWorld(world, new ScriptHost(new GameClock(), _ => { }),
                    new Dictionary<string, Func<ScriptHost, QuestNatives, QuestScript>>
                    {
                        ["check"] = (_, owner) => new QuestScript(() => owner.Call("AddScriptedActor",
                            [null, name, "cs_play_all_trigger.bin", WorldStart.OutdoorScene, Position.Zero]))
                    }, _ => null, () => [], _ => { });
                world.Call("AddBlankActor", [null, WorldStart.OutdoorScene, "trigger", "check"]);
                QuestActor modelActor = world.Quests.Find(name)!;
                if (player.IsPlaying() || QuestActors.PlayRecord(locator, modelActor))
                    throw new InvalidOperationException("The fire model started before the trigger.");
                world.Quests.Send(name, "play");
                if (!QuestActors.PlayRecord(locator, modelActor) || player.CurrentAnimation != CharacterAnimation.Record)
                    throw new InvalidOperationException("The fire model did not start its record.");
            }
            ObjectNatives? item = null;
            if (extras != null)
            {
                player.Stop();
                var definition = SceneObjectReader.ReadCharacter(actors, name, extras);
                var room = new ObjectRoom("check", new SceneObjects("check", [definition]), [], _ => { });
                item = room.Objects.Single();
                CharacterAnimation.Bind(item.Animation, name, locator);
                CheckIdle(item, player, directory, definition.Script!);
                if (name == "NPC_Eva") CheckReplacement(item, player);
            }
            string playing = player.CurrentAnimation;
            string clips = string.Join(",", player.GetAnimationList());
            (int headBone, int neckBone, float neck) = NeckChange(model, rig, player);
            if (!float.IsFinite(neck) || neck > 0.1f)
                throw new InvalidOperationException($"Head moved {neck:P1} away from bone {neckBone} on {name}.");
            // Preserve the script's speed and section when sampling the idle.
            player.Seek(0, update: true);
            var initial = Enumerable.Range(0, rig.GetBoneCount()).Select(rig.GetBonePose).ToArray();
            var moved = new HashSet<int>();
            Vector3[] restSkin = Skinned(model, rig);
            int[] triangles = model.Mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Index].AsInt32Array();
            float stretch = 0, torn = 0, travel = 0, turn = 0;
            for (int frame = 1; frame <= 120; frame++)
            {
                player.Advance(1.0 / 60);
                if (frame % 30 == 0)
                {
                    Vector3[] posed = Skinned(model, rig);
                    (float worst, float share) = Stretch(triangles, restSkin, posed);
                    stretch = Math.Max(stretch, worst);
                    torn = Math.Max(torn, share);
                    travel = Math.Max(travel, Enumerable.Range(0, posed.Length).Max(i => posed[i].DistanceTo(restSkin[i])));
                }
                for (int i = 0; i < initial.Length; i++)
                {
                    if (!rig.GetBonePose(i).IsFinite())
                        throw new InvalidOperationException($"Non-finite bone {i} on {name}.");
                    if (rig.GetBoneParent(i) >= 0 && !rig.GetBonePose(i).IsEqualApprox(initial[i])) moved.Add(i);
                    turn = Math.Max(turn, rig.GetBonePose(i).Basis.GetRotationQuaternion().AngleTo(initial[i].Basis.GetRotationQuaternion()));
                }
            }
            if (moved.Count == 0) throw new InvalidOperationException($"No joint motion on {name}.");
            // A wrong rotation convention tears whole limbs apart. Linear blend skinning only
            // deforms a few short edges around strongly bent joints.
            if (!float.IsFinite(stretch) || torn > 0.02f)
                throw new InvalidOperationException($"{torn:P1} of skin edges changed length by over 30% on {name}.");
            GD.Print($"model={name} playing={playing} clips={clips} head_bone={headBone} neck_bone={neckBone} " +
                $"head_to_neck_change={neck:P2}");
            GD.Print($"model={name} bones={initial.Length} moved_nonroot={moved.Count} rest_mm={rest * 1000:F6} " +
                $"max_edge_stretch={stretch:F4} edges_over_30pct={torn:P2} max_vertex_travel_m={travel:F4} max_bone_turn_deg={Mathf.RadToDeg(turn):F2}");
            if (name == "NPC_Viktor")
            {
                item!.Call("PlayAnimation", ["all", "stand"]);
                player.Advance(0);
                player.Advance(1);
                if (player.CurrentAnimation != "stand" || Math.Abs(player.CurrentAnimationPosition - 1) > 0.01 ||
                    player.GetSectionEndTime() != player.CurrentAnimationLength)
                    throw new InvalidOperationException("The explicit stand request did not restore the full clip.");
                player.Advance(player.CurrentAnimationLength);
                item.Call("PlayAnimation", ["all", "idle"]);
                player.Advance(0);
                player.Advance(1);
                if (!player.IsPlaying() || player.CurrentAnimationPosition < 2.7 || player.CurrentAnimationPosition >= 3)
                    throw new InvalidOperationException("Viktor returned to the initial pose after standing.");
            }
        }

        var watch = Stopwatch.StartNew();
        for (int frame = 0; frame < 120; frame++)
            foreach (AnimationPlayer player in players)
                player.Advance(1.0 / 60);
        GD.Print($"players={players.Count} advance_ms_per_frame={watch.Elapsed.TotalMilliseconds / 120:F4}");
    }

    // Each interior NPC is built from its own room as the game does. Its lowest skinned vertex in the first frame of
    // the idle clip must lie within FloorTolerance of the floor under it (ENG-33: Georg floated 35 cm, Katerina 13 cm).
    private const float FloorTolerance = 0.03f;

    private static List<(string Scene, Node3D Holder)> AddRooms(Node parent, string directory)
    {
        var rooms = new List<(string, Node3D)>();
        foreach (string room in new[] { "georg", "katerina", "viktor", "maria", "anna", "julia", "bigvlad" })
        {
            string scene = $"cot_{room}_danko.isc";
            var holder = new Node3D { Name = room };
            parent.AddChild(holder);
            RoomBuilder.Build(holder, directory, scene);
            rooms.Add((scene, holder));
        }
        return rooms;
    }

    private static void CheckFloors(List<(string Scene, Node3D Holder)> rooms)
    {
        foreach ((string scene, Node3D holder) in rooms)
        {
            MeshInstance3D figure = holder.GetChildren().OfType<MeshInstance3D>().Single(child => child.GetNodeOrNull("Rig") != null);
            var rig = figure.GetNode<Skeleton3D>("Rig");
            var player = figure.GetNode<AnimationPlayer>("Playback");
            player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
            player.Seek(0, update: true);
            Vector3[] posed = Skinned(figure, rig);
            Vector3 lowest = posed.Select(point => figure.Transform * point).MinBy(point => point.Y);
            float floor = RoomCharacter.FloorUnder(holder, figure, lowest + Vector3.Up * 0.05f)
                ?? throw new InvalidOperationException($"No floor under {figure.GetMeta(RoomBuilder.ActorMeta)} in {scene}.");
            GD.Print($"floor_check scene={scene} feet_y={lowest.Y:F3} floor_y={floor:F3} gap_cm={(lowest.Y - floor) * 100:F1}");
            if (MathF.Abs(lowest.Y - floor) > FloorTolerance)
                throw new InvalidOperationException($"{scene}: feet {lowest.Y - floor:F3} m from the floor.");
        }
    }

    private static void CheckIdle(ObjectNatives item, AnimationPlayer player, string directory, string script)
    {
        string expected = item.Name == "NPC_Viktor" ? "stand" : "idle";
        object?[] query = [false, "all", "idle"];
        item.Call("HasAnimation", query);
        var key = (item.Name, CharacterAnimation.Group, "idle");
        int before = CharacterAnimation.Played.GetValueOrDefault(key);
        if (query[0] is not true || !RoomScriptServices.StartIdle(item, directory, script))
            throw new InvalidOperationException($"Missing scripted idle for {item.Name}.");
        for (int cycle = 1; cycle <= 3; cycle++)
        {
            player.Advance(0);
            bool reverse = expected == "stand" && cycle == 2;
            double start = reverse ? player.GetSectionEndTime() : 0;
            if (!player.IsPlaying() || player.CurrentAnimation != expected || (player.GetPlayingSpeed() < 0) != reverse ||
                Math.Abs(player.CurrentAnimationPosition - start) > 0.01 ||
                CharacterAnimation.Played.GetValueOrDefault(key) != before + cycle)
                throw new InvalidOperationException($"{item.Name} did not start idle cycle {cycle}.");
            player.Advance(player.CurrentAnimationLength / 2);
            if (Math.Abs(player.CurrentAnimationPosition - start) < 0.1 || CharacterAnimation.Played[key] != before + cycle)
                throw new InvalidOperationException($"{item.Name} restarted idle early.");
            if (cycle < 3) player.Advance(player.CurrentAnimationLength / 2 + 0.01);
        }
    }

    private static void CheckReplacement(ObjectNatives item, AnimationPlayer player)
    {
        item.Call("PlayAnimation", ["all", "idle1", 1]);
        if (player.CurrentAnimation != "idle1") throw new InvalidOperationException("Idle replaced a new request.");
        int resumed = 0;
        item.WaitForAnimEnd(() => resumed++);
        player.Advance(0);
        player.Advance(1);
        if (resumed != 0) throw new InvalidOperationException("Wait resumed early.");
        player.Advance(player.CurrentAnimationLength);
        if (resumed != 1) throw new InvalidOperationException("Expected one resume.");
        object?[] missing = [true, "all", "idle99"];
        item.Call("HasAnimation", missing);
        if (missing[0] is not false) throw new InvalidOperationException("Unexpected clip.");
        item.Call("PlayAnimation", ["all", "idle99"]);
        if (!player.IsPlaying() || player.CurrentAnimation != "idle")
            throw new InvalidOperationException("Missing variant did not play the default.");
    }

    // Head = the bone whose rigid vertices (weight 1) sit highest at rest; neck = its nearest ancestor with
    // rigid vertices. Over the whole playing clip, the largest relative change of the distance between
    // both rigid centroids. The skin keeps it unless the head detaches from the neck.
    private static (int Head, int Neck, float Change) NeckChange(MeshInstance3D model, Skeleton3D rig, AnimationPlayer player)
    {
        using var arrays = model.Mesh.SurfaceGetArrays(0);
        int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
        float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
        var rigid = new List<int>[rig.GetBoneCount()];
        for (int b = 0; b < rigid.Length; b++) rigid[b] = [];
        for (int i = 0; i < weights.Length / 4; i++)
            if (weights[4 * i] >= 0.999f) rigid[bones[4 * i]].Add(i);
        Vector3 Centroid(Vector3[] points, int bone) => rigid[bone].Aggregate(Vector3.Zero, (sum, i) => sum + points[i]) / rigid[bone].Count;
        player.Seek(0, update: true);
        Vector3[] rest = Skinned(model, rig);
        int head = Enumerable.Range(0, rigid.Length).Where(b => rigid[b].Count >= 10).MaxBy(b => Centroid(rest, b).Y);
        int neck = rig.GetBoneParent(head);
        while (neck >= 0 && rigid[neck].Count < 10) neck = rig.GetBoneParent(neck);
        if (neck < 0) return (head, neck, 0);
        float before = Centroid(rest, head).DistanceTo(Centroid(rest, neck)), change = 0;
        double length = player.GetAnimation(player.CurrentAnimation).Length;
        for (double t = 0.25; t <= length; t += 0.25)
        {
            player.Seek(t, update: true);
            Vector3[] posed = Skinned(model, rig);
            change = Math.Max(change, MathF.Abs(Centroid(posed, head).DistanceTo(Centroid(posed, neck)) / before - 1));
        }
        return (head, neck, change);
    }

    // Surface 0 is the weighted body; mesh vertices skinned with the current bone poses.
    private static Vector3[] Skinned(MeshInstance3D model, Skeleton3D rig)
    {
        Transform3D[] transforms = SkinTransforms(model, rig);
        using var arrays = model.Mesh.SurfaceGetArrays(0);
        Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
        float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
        var result = new Vector3[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
            for (int j = 4 * i; j < 4 * i + 4; j++)
                result[i] += (transforms[bones[j]] * vertices[i]) * weights[j];
        return result;
    }

    // Largest relative length change of a triangle edge longer than 1 cm, and the share of edges over 30%.
    private static (float Max, float Share) Stretch(int[] triangles, Vector3[] rest, Vector3[] posed)
    {
        float max = 0;
        int edges = 0, torn = 0;
        for (int t = 0; t + 2 < triangles.Length; t += 3)
            for (int e = 0; e < 3; e++)
            {
                int a = triangles[t + e], b = triangles[t + (e + 1) % 3];
                float before = rest[a].DistanceTo(rest[b]);
                if (before <= 0.01f) continue;
                float change = MathF.Abs(posed[a].DistanceTo(posed[b]) / before - 1);
                max = Math.Max(max, change);
                edges++;
                if (change > 0.3f) torn++;
            }
        return (max, edges == 0 ? 0 : (float)torn / edges);
    }

    // Composes the local poses directly: the skeleton refreshes its global poses only on a later frame.
    private static Transform3D[] SkinTransforms(MeshInstance3D model, Skeleton3D rig)
    {
        var global = new Transform3D[rig.GetBoneCount()];
        for (int i = 0; i < global.Length; i++)
        {
            int parent = rig.GetBoneParent(i);
            global[i] = (parent < 0 ? Transform3D.Identity : global[parent]) * rig.GetBonePose(i);
        }
        var skin = model.Skin;
        var transforms = new Transform3D[skin.GetBindCount()];
        for (int i = 0; i < transforms.Length; i++) transforms[i] = global[skin.GetBindBone(i)] * skin.GetBindPose(i);
        return transforms;
    }

    private static float MaxRestDistance(MeshInstance3D model, Skeleton3D rig)
    {
        Transform3D[] transforms = SkinTransforms(model, rig);
        float max = 0;
        for (int surface = 0; surface < model.Mesh.GetSurfaceCount(); surface++)
        {
            using var arrays = model.Mesh.SurfaceGetArrays(surface);
            Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            int[] bones = arrays[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights = arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 point = Vector3.Zero;
                for (int j = 4 * i; j < 4 * i + 4; j++)
                    point += (transforms[bones[j]] * vertices[i]) * weights[j];
                max = Math.Max(max, point.DistanceTo(vertices[i]));
            }
        }
        return max;
    }
}
