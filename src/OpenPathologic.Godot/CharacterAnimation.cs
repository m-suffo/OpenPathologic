using System.Collections.Concurrent;
using Godot;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using System.Text.Json;

namespace OpenPathologic.Godot;

internal static class CharacterAnimation
{
    /// <summary>The bone group whose clips are loaded. Scripts call PlayAnimation(group, clip).</summary>
    internal const string Group = "all";

    /// <summary>Clip name for a type 16 record, which its trigger script plays with PlayAnimation().</summary>
    internal const string Record = "record";

    internal const string ForwardMetersMeta = "forward_meters";
    private static readonly StringName DefaultClipMeta = "default_clip";
    private static readonly NodePath PlaybackPath = "Playback", ModelPlaybackPath = "Model/Playback";
    // The name Godot has for each clip, made once: the clips are few, and every person and script asks for them all the time.
    private static readonly ConcurrentDictionary<string, StringName> Names = new();

    private static StringName NameOf(string clip) => Names.GetOrAdd(clip, static text => new StringName(text));

    // The longest record, three minutes of cs_intro_klara, has 277683 keys.
    private const int MaxKeyCount = 400000;
    // Fewer than the head of any street model has, more than their eyes, brows and jaws.
    private const int MinHeadVertices = 100;

    /// <summary>How many times each (actor, group, clip) was requested and played, kept for checks.</summary>
    internal static Dictionary<(string Actor, string Group, string Clip), int> Played { get; } = [];

    internal static AnimationPlayer? Player(Node3D figure) =>
        figure.GetNodeOrNull<AnimationPlayer>(PlaybackPath) ?? figure.GetNodeOrNull<AnimationPlayer>(ModelPlaybackPath);

    internal static bool Play(AnimationPlayer player, string group, string clip)
    {
        StringName name = NameOf(clip);
        if (group != Group || !player.HasAnimation(name)) return false;
        player.Stop();
        SetLoop(player.GetAnimation(name), Animation.LoopModeEnum.None);
        player.Play(name);
        return player.IsPlaying();
    }

    /// <summary>Changes whether a clip repeats. A clip that stays the same is left alone: writing it tells everyone who shares it.</summary>
    internal static void SetLoop(Animation clip, Animation.LoopModeEnum mode)
    {
        if (clip.LoopMode != mode) clip.LoopMode = mode;
    }

    /// <summary>Lays down a figure built for someone who is already dead (after a load, or back in the scene).</summary>
    private static bool LayDown(AnimationPlayer player)
    {
        // The death handlers choose between a fall backwards and one forwards (fdie). Which one it was is not kept.
        const string fall = "bdie";
        if (!player.HasAnimation(fall)) return false;
        player.Play(fall);
        player.Seek(player.GetAnimation(fall).Length, update: true);
        player.Stop(keepState: true);
        return true;
    }

    internal static void Bind(ScriptAnimation animation, string actor, Node3D figure, bool isDead = false)
    {
        HeadFace? face = HeadFace.Of(figure);
        face?.Play(face.RangeOf(HeadFace.Neutral));
        if (Player(figure) is not { } player) return;
        string? defaultClip = player.HasMeta(DefaultClipMeta) ? player.GetMeta(DefaultClipMeta).AsString() : null;
        bool useStand = defaultClip == "stand" && !player.HasAnimation("idle");
        bool hasStood = false;
        bool reverse = false;
        // ENG-41o: two routines of one actor can wait at once (the trade loop starts while the walking routine still waits for its clip).
        List<Action> waiting = [];
        bool frameQueued = false;
        bool isLockedAtEnd = isDead && LayDown(player);
        player.AnimationFinished += _ => Finish();

        void Finish()
        {
            Action[] resume = [.. waiting];
            waiting.Clear();
            frameQueued = false;
            foreach (Action action in resume) action();
        }

        animation.LengthOf = clip => player.HasAnimation(NameOf(clip)) ? player.GetAnimation(NameOf(clip)).Length : null;
        animation.Requested = (name, args, resume) =>
        {
            switch (name)
            {
                case "GetSecondaryAnimationType":
                    args[0] = 0;
                    break;
                case "FadeSecondaryAnimation" when args is ["hit_react", string first, string second, _]:
                    string reaction = player.HasAnimation(first) ? first : second;
                    if (Play(player, Group, reaction))
                    {
                        waiting.Clear();
                        var key = (actor, "hit_react", reaction);
                        Played[key] = Played.GetValueOrDefault(key) + 1;
                        GD.Print($"hit_reaction clip={JsonSerializer.Serialize(reaction)}");
                    }
                    break;
                case "HasAnimation" when args is [_, Group, string candidate]:
                    // Scripts count numbered variants until this returns false.
                    args[0] = player.HasAnimation(NameOf(candidate)) || (candidate == "idle" && useStand);
                    break;
                case "HasAnimationTrack":
                    args[0] = args[1] is Group && player.GetAnimationList().Length != 0;
                    break;
                case "IsAnimationPlaying":
                    args[0] = player.IsPlaying();
                    break;
                case "GetAnimationLength" when args.Length == 1:
                    args[0] = player.HasAnimation(Record) ? player.GetAnimation(Record).Length : 0f;
                    break;
                case "PlayAnimation":
                    isLockedAtEnd = false;
                    // Without names it is the figure's own record. cs_play_cycle asks for it from 0 to its length: all of it (ENG-77).
                    bool isRecord = args.Length == 0 || args is [int or float, int or float];
                    string group = isRecord ? Group : (args[0] as string ?? "");
                    string clip = isRecord ? Record : (args[1] as string ?? "");
                    bool resting = useStand && group == Group && clip == "idle";
                    // Hypothesis: give a missing body clip a full cycle of the model's default.
                    string selected = group == Group && args.Length != 0 && defaultClip != null && !player.HasAnimation(NameOf(clip))
                        ? defaultClip : clip;
                    bool played;
                    if (resting)
                    {
                        // Hypothesis: rest near the initial pose before Viktor's one-shot stand
                        // and near the final pose afterwards. Reverse each pass to avoid a snap.
                        const float fraction = 0.1f;
                        player.Stop();
                        Animation stand = player.GetAnimation(selected);
                        SetLoop(stand, Animation.LoopModeEnum.None);
                        double span = stand.Length * fraction;
                        player.PlaySection(selected, hasStood ? stand.Length - span : 0, hasStood ? stand.Length : span,
                            customSpeed: reverse ? -fraction : fraction, fromEnd: reverse);
                        reverse = !reverse;
                        played = player.IsPlaying();
                    }
                    else
                    {
                        played = Play(player, group, selected);
                        if (played && useStand && clip == "stand") hasStood = true;
                        reverse = hasStood;
                    }
                    if (played) Played[(actor, group, clip)] = Played.GetValueOrDefault((actor, group, clip)) + 1;
                    GD.Print($"script_animation actor={JsonSerializer.Serialize(actor)} group={JsonSerializer.Serialize(group)} " +
                        $"clip={JsonSerializer.Serialize(clip)} third={JsonSerializer.Serialize(args.ElementAtOrDefault(2))} played={played} " +
                        $"selected={JsonSerializer.Serialize(selected)} fallback={selected != clip}");
                    // After StopTrade, the trade loop plays one last idle over the walker's
                    // new idle clip. Its wait must finish with the replacement or walking stalls.
                    // Keep cancellation for other requests and for scripted indoor playback.
                    bool walkerIdle = player.CallbackModeProcess == AnimationMixer.AnimationCallbackModeProcess.Manual &&
                        group == Group && clip == "idle";
                    if (played && !walkerIdle) waiting.Clear();
                    break;
                case "WaitForAnimEnd" when resume != null:
                    if (waiting.Count >= 3) throw new UnsupportedFormatException("Overlapping animation waits.");
                    // Nothing playing (for example a clip the model lacks): resume on the next frame, not now.
                    // Resuming at once let a script that repeats a missing clip spin inside one frame (Viktor's idle).
                    if (!player.IsPlaying())
                    {
                        // One frame callback resumes every waiter.
                        if (!frameQueued)
                        {
                            frameQueued = true;
                            player.GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(() =>
                            {
                                if (GodotObject.IsInstanceValid(player) && player.IsInsideTree()) Finish();
                            }), (uint)GodotObject.ConnectFlags.OneShot);
                        }
                        waiting.Add(resume);
                    }
                    else
                    {
                        using StringName playing = player.CurrentAnimation;
                        SetLoop(player.GetAnimation(playing), Animation.LoopModeEnum.None);
                        waiting.Add(resume);
                    }
                    break;
                case "lshHasAnimation" when args is [_, string expression]:
                    args[0] = face?.RangeOf(expression) != null;
                    break;
                case "lshGetAnimTimes" when args is [string expression, _, _]:
                    if (face?.RangeOf(expression) is { } times) (args[1], args[2]) = ((float)times.Begin, (float)times.End);
                    break;
                // The third argument is true when a line changes the expression. The face always fades and repeats by itself.
                case "lshPlayAnimation" when args is [float begin, float end, _] && begin < end:
                    face?.Play((begin, end));
                    break;
                case "lshHasSpeech" when args is [_, string line]:
                    args[0] = face?.HasSpeech(line) == true;
                    break;
                case "lshPlaySpeech" when args is [string line]:
                    face?.Speak(line);
                    break;
                case "lshStopSpeech":
                    face?.StopSpeech();
                    break;
                case "lshStopAnimation":
                    face?.Play(null);
                    break;
                case "StopAnimation":
                case "StopGroup0":
                    waiting.Clear();
                    // Searching a body stops its group: rewinding the clip would stand the dead up.
                    player.Stop(keepState: isLockedAtEnd);
                    break;
                // A clip that ended keeps its last frame.
                case "LockAnimationEnd":
                    isLockedAtEnd = true;
                    break;
                default:
                    GD.Print($"animation_unhandled={JsonSerializer.Serialize(name)}");
                    break;
            }
        };
    }

    /// <summary>Skins <paramref name="figure"/>, loads <paramref name="clips"/> and starts ordinary idle clips.
    /// Only the started clip loops; scripts repeat other clips themselves after WaitForAnimEnd.</summary>
    internal static MeshInstance3D Attach(MeshInstance3D figure, SkinnedMesh body,
        IReadOnlyDictionary<string, SkeletalMotion> clips, string play, SceneHeadTransform? head)
    {
        using CharacterModel model = Prepare(figure.Mesh, body, clips, play, head);
        return Assemble(figure, model, model.Clips);
    }

    /// <summary>Makes <paramref name="figure"/> another person of a body already prepared.</summary>
    internal static MeshInstance3D Copy(CharacterModel model, MeshInstance3D figure)
    {
        using var library = new AnimationLibrary();
        foreach (string name in model.Names)
        {
            using Animation shared = model.Clips.GetAnimation(NameOf(name));
            // Only the resting clips ever repeat, and each person stops and starts that by itself.
            using Animation? own = name == model.Play || name == QuestWalk.Rest ? (Animation)shared.Duplicate() : null;
            library.AddAnimation(NameOf(name), own ?? shared);
        }
        return Assemble(figure, model, library);
    }

    /// <summary>Weighs the vertices of <paramref name="source"/> and loads the clips.</summary>
    internal static CharacterModel Prepare(Mesh source, SkinnedMesh body, IReadOnlyDictionary<string, SkeletalMotion> clips, string play,
        SceneHeadTransform? head)
    {
        CharacterModel model = PrepareSkin(source, body, clips, play, head);
        foreach ((string name, SkeletalMotion clip) in clips) AddClip(model, name, clip);
        return model;
    }

    internal static CharacterModel PrepareSkin(Mesh source, SkinnedMesh body, IReadOnlyDictionary<string, SkeletalMotion> clips, string play,
        SceneHeadTransform? head)
    {
        SkeletalMotion motion = clips[play];
        bool cinematic = motion.Trajectory.Count != 0;
        if (clips.Values.Any(clip => clip.Tracks.Max(track => track.Keys[^1].TimeSeconds) <= 0) ||
            clips.Values.Sum(clip => clip.Tracks.Sum(track => track.Keys.Count)) > MaxKeyCount ||
            clips.Keys.Any(name => name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_')) ||
            body.Weights.Any(row => row.Count > 4 || row.Any(pair => pair.Weight < 0) ||
                MathF.Abs(row.Sum(pair => pair.Weight) - 1) > 0.001f))
            throw new UnsupportedFormatException("Unsupported animation size or skin weights.");

        var bind = new Transform3D[body.Bones.Count];
        for (int i = 0; i < bind.Length; i++)
        {
            // Plain cutscene meshes have no joint frames. Their delta transforms act directly
            // on the stored vertices, whose Y already includes the height of the ground.
            if (cinematic) bind[i] = Transform3D.Identity;
            else if (body.Bones[i].Matrix is { } matrix)
            {
                Transform3D joint = RoomGeometry.DoorTransform(matrix);
                // Mesh-space deltas use the same rigid frame and its inverse bind. Project small
                // skews (gorbun bones 12-13) onto a rotation, rejecting reflections and collapsed axes.
                Basis axes = new(joint.Basis.X.Normalized(), joint.Basis.Y.Normalized(), joint.Basis.Z.Normalized());
                if (!(axes.Determinant() >= 0.999f))
                    throw new UnsupportedFormatException($"Expected nearly orthogonal right-handed axes at bone {i}.");
                bind[i] = new Transform3D(axes.Orthonormalized(), joint.Origin);
            }
            else throw new UnsupportedFormatException("Missing idle joint frame.");
        }

        int headBone = head == null ? 0 : head.Bone ?? Enumerable.Range(0, bind.Length).MinBy(i =>
            bind[i].Origin.DistanceSquaredTo(RoomGeometry.PositionMeters(head.Affine.Translation)));
        ArrayMesh mesh = WeightedMesh(source, body, headBone);
        var skin = new Skin();
        for (int i = 0; i < bind.Length; i++) skin.AddBind(i, bind[i].Inverse());

        Vector3 anchor = cinematic ? RoomGeometry.PositionMeters(motion.Trajectory[0].Position) with { Y = 0 } : Vector3.Zero;
        return new CharacterModel(body, mesh, skin, bind, head == null ? -1 : headBone, head, new AnimationLibrary(), play, cinematic ? anchor : null, [.. clips.Keys]);
    }

    internal static void AddClip(CharacterModel model, string name, SkeletalMotion clip)
    {
        using Animation built = Build(clip, model.Body, model.Bind, model.Anchor ?? Vector3.Zero,
            name == model.Play && model.Anchor == null ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None);
        if (name is "walk_stepl" or "walk_stepr" or "run_stepl" or "run_stepr")
            built.SetMeta(ForwardMetersMeta, clip.Displacement.Z / RoomGeometry.UnitsPerMeter);
        model.Clips.AddAnimation(name, built);
    }

    private static MeshInstance3D Assemble(MeshInstance3D figure, CharacterModel model, AnimationLibrary library)
    {
        Transform3D[] bind = model.Bind;
        var skeleton = new Skeleton3D { Name = "Rig" };
        for (int i = 0; i < bind.Length; i++)
        {
            int parent = model.Body.Bones[i].Parent;
            skeleton.AddBone($"Bone{i}");
            if (parent >= 0) skeleton.SetBoneParent(i, parent);
            skeleton.SetBoneRest(i, parent < 0 ? bind[i] : bind[parent].Inverse() * bind[i]);
        }
        skeleton.ResetBonePoses();
        figure.Mesh = model.Mesh;
        figure.Skin = model.Skin;
        figure.Skeleton = "Rig";
        figure.AddChild(skeleton);
        figure.AddChild(new BodyShape(figure, skeleton, model.Body));
        figure.ExtraCullMargin = 2;
        AddHeadLook(skeleton, model.Body, bind, model.HeadBone, model.Head);

        var player = new AnimationPlayer { Name = "Playback" };
        player.AddAnimationLibrary("", library);
        if (model.Anchor != null) player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        figure.AddChild(player);
        if (model.Anchor is not { } start)
        {
            player.SetMeta(DefaultClipMeta, model.Play);
            player.Play(model.Play);
            return figure;
        }

        // QuestActors still moves its locator along the separate trajectory. Keep that handle
        // and lifecycle, but never apply the locator yaw/translation a second time to the skin.
        var locator = new MeshInstance3D { Transform = figure.Transform };
        figure.Name = "Model";
        figure.TopLevel = true;
        figure.Transform = new Transform3D(Basis.Identity, start);
        locator.AddChild(figure);
        return locator;
    }

    // The bone the scripts' head look turns: the one the head parts hang on, or the highest bone of the bind pose. The neck takes
    // part of the turn only when it has the head as its single child (a spine bone with arms would move them).
    private static void AddHeadLook(Skeleton3D skeleton, SkinnedMesh body, Transform3D[] bind, int headBone, SceneHeadTransform? head)
    {
        int look = headBone >= 0 ? headBone : Enumerable.Range(0, bind.Length).MaxBy(i => bind[i].Origin.Y);
        int parent = body.Bones[look].Parent;
        // The highest bone of most street models is an eye or the brows, and one eye alone turned to the player. The head is then its
        // parent, which moves hundreds of vertices against their few dozen.
        if (headBone < 0 && parent >= 0 && Moved(parent) >= Math.Max(MinHeadVertices, 3 * Moved(look))) (look, parent) = (parent, body.Bones[parent].Parent);
        int neck = parent >= 0 && body.Bones.Count(bone => bone.Parent == parent) == 1 ? parent : -1;
        var turned = new HeadLook { Name = HeadLook.NodeName, Head = look, Neck = neck };
        // A large head has its eyes far over the bone: 21 cm on the elder Vlad.
        if (head != null)
            turned.EyesOverBone = (head.Affine.Translation.Y + RoomCharacter.EyeOffset * head.Scale) / RoomGeometry.UnitsPerMeter - bind[look].Origin.Y;
        skeleton.AddChild(turned);

        // Plain loops: it runs for each person placed, over every vertex.
        int Moved(int bone)
        {
            int count = 0;
            for (int row = 0; row < body.Weights.Count; row++)
            {
                var pairs = body.Weights[row];
                for (int i = 0; i < pairs.Count; i++)
                {
                    if (pairs[i].Bone != bone || !(pairs[i].Weight > 0.5f)) continue;
                    count++;
                    break;
                }
            }
            return count;
        }
    }

    // The secondary group uses the same bind frames as "all". Play one directional
    // variant on contact. The ordinary AnimationPlayer does not blend the pair.
    internal static void AddHitClips(AnimationPlayer player, byte[] mesh)
    {
        SkinnedMesh body = StaticMeshParser.ParseSkinned(mesh);
        var clips = SkeletalMotion.ParseClips(mesh.AsSpan(mesh.Length - body.TrailingDataLength), body.Bones.Count, "hit_react");
        var bind = body.Bones.Select(bone => RoomGeometry.DoorTransform(bone.Matrix!.Value).Orthonormalized()).ToArray();
        AnimationLibrary library = player.GetAnimationLibrary("");
        foreach (string name in new[] { "fhit1", "fhit2", "bhit1", "bhit2" })
        {
            if (!clips.TryGetValue(name, out var clip) || player.HasAnimation(name)) continue;
            using Animation animation = Build(clip, body, bind, Vector3.Zero, Animation.LoopModeEnum.None);
            library.AddAnimation(name, animation);
        }
    }

    private static Animation Build(SkeletalMotion motion, SkinnedMesh body, Transform3D[] bind, Vector3 anchor,
        Animation.LoopModeEnum loop)
    {
        var clip = new Animation
        {
            Length = motion.Tracks.Max(track => track.Keys[^1].TimeSeconds),
            LoopMode = loop
        };
        foreach (BoneTrack track in motion.Tracks)
        {
            int bone = track.BoneIndex;
            int parent = body.Bones[bone].Parent;
            Transform3D inverseParent = parent < 0 ? Transform3D.Identity : bind[parent].Inverse();
            int position = clip.AddTrack(Animation.TrackType.Position3D);
            int rotation = clip.AddTrack(Animation.TrackType.Rotation3D);
            using var path = new NodePath($"Rig:Bone{bone}");
            clip.TrackSetPath(position, path);
            clip.TrackSetPath(rotation, path);
            // The keys of a track in Godot's own layout: time, transition and value. One call for each key was most of the cost of a person (ENG-93).
            var positions = new float[5 * track.Keys.Count];
            var rotations = new float[6 * track.Keys.Count];
            for (int i = 0; i < track.Keys.Count; i++)
            {
                BoneKey key = track.Keys[i];
                var q = key.Rotation;
                // Conjugate the stored rotation, then change basis by reflecting Z.
                var basis = new Basis(new Quaternion(q.X, q.Y, -q.Z, q.W));
                Vector3 offset = RoomGeometry.PositionMeters(key.Position);
                if (parent < 0) offset -= anchor;
                // Global pose = parent deformation * delta * bind. Godot wants a local pose.
                Transform3D pose = inverseParent * new Transform3D(basis, offset) * bind[bone];
                Quaternion turn = pose.Basis.GetRotationQuaternion();
                ((ReadOnlySpan<float>)[key.TimeSeconds, 1, pose.Origin.X, pose.Origin.Y, pose.Origin.Z]).CopyTo(positions.AsSpan(5 * i));
                ((ReadOnlySpan<float>)[key.TimeSeconds, 1, turn.X, turn.Y, turn.Z, turn.W]).CopyTo(rotations.AsSpan(6 * i));
            }
            clip.Set($"tracks/{position}/keys", positions);
            clip.Set($"tracks/{rotation}/keys", rotations);
        }

        return clip;
    }

    private static ArrayMesh WeightedMesh(Mesh source, SkinnedMesh body, int headBone)
    {
        var result = new ArrayMesh();
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            using var arrays = source.SurfaceGetArrays(surface);
            int count = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            var bones = new int[count * 4];
            var weights = new float[count * 4];
            for (int i = 0; i < count; i++)
            {
                if (surface != 0)
                {
                    // LSH parts are already in mesh space. Follow the closest joint rigidly.
                    bones[4 * i] = headBone;
                    weights[4 * i] = 1;
                    continue;
                }
                var row = body.Weights[i];
                float sum = row.Sum(pair => pair.Weight);
                for (int j = 0; j < row.Count; j++)
                {
                    bones[4 * i + j] = row[j].Bone;
                    weights[4 * i + j] = row[j].Weight / sum;
                }
            }
            arrays[(int)Mesh.ArrayType.Bones] = bones;
            arrays[(int)Mesh.ArrayType.Weights] = weights;
            RoomGeometry.AddTriangles(result, arrays);
            result.SurfaceSetMaterial(surface, source.SurfaceGetMaterial(surface));
        }
        return result;
    }
}
