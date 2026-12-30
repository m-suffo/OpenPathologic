using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;

namespace OpenPathologic.Godot;

/// <summary>The player's own hands and weapon in front of the eyes (<c>danko.hand</c>), and what <c>player_danko.bin</c> does with
/// them: Tab takes the weapon out or puts it away (handler 15), the left button strikes for as long as it is held (13), and the right
/// one raises the empty hands (36) or loads the gun. The lockpick does not strike: the left button uses it on a lock. No enemy is needed. Not thread-safe.</summary>
internal sealed partial class PlayerHands : Node3D
{
    private enum Act { Away, Drawing, Ready, Swinging, Following, Picking, Dry, Loading, Raising, Raised, Lowering, Stowing }

    private const string Empty = "empty", Lockpick = "lockpick", SoundTable = FootSteps.PlayerTable;
    // Ours: part of the real depth the hands are drawn at, so that they do not enter a wall the player touches.
    private const float DepthScale = 0.1f;
    // player_hit.bin: SetTimer(0, 3) between screams, and the speed the player is thrown back at.
    private const double ScreamSeconds = 3;
    private const float KnockSpeed = 4;
    // R401 of the same script: where a full blow puts the focus, and where it is without depth of field.
    private const float HitFocusMeters = 0.5f, HitBlurMeters = 0.7f, HitFarMeters = 40;
    // Handler 7 with the timer of R3861: rand(10, 30).
    private const double IdleLeast = 10, IdleMost = 30;

    private readonly string _directory;
    private readonly PlayerArt _art;
    private readonly PlayerGear _gear;
    private readonly Inventory _inventory;
    private readonly QuestWorld _quests;
    private readonly Random _random = new(0);
    private readonly Dictionary<string, Node3D> _held = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AudioStream> _sounds = new(StringComparer.Ordinal);
    private readonly AudioStreamPlayer _voice = new() { MaxPolyphony = 4, Bus = GameSettings.SoundsBus };
    private AnimationPlayer? _player;
    private bool _isLoaded;
    private Act _act = Act.Away;
    private string _weapon = Empty;
    private string _swing = "";
    private bool _wantsStrike, _wantsToggle, _wantsSecond, _isChanging, _isBare;
    private double _idle = IdleLeast, _scream;
    private int _blows;
    private readonly ColorRect _shade = new() { Color = Colors.Transparent, MouseFilter = Control.MouseFilterEnum.Ignore };
    private float _baseFov;
    private CameraAttributes? _baseLens;
    private double _pulse, _peak;

    internal PlayerHands(PlayerArt art, PlayerGear gear, Inventory inventory, QuestWorld quests)
    {
        _directory = art.Directory;
        _art = art;
        _gear = gear;
        _inventory = inventory;
        _quests = quests;
        quests.IsWeaponOut = () => IsOut;
        TopLevel = true;
        Visible = false;
        AddChild(_voice);
        // Over the world and under every window.
        var veil = new CanvasLayer { Layer = -1 };
        AddChild(veil);
        _shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        veil.AddChild(_shade);
        LoadSounds();
    }

    /// <summary>Whether the weapon or the fists are out.</summary>
    internal bool IsOut => _act != Act.Away;

    /// <summary>Whether the hands rest, ready for the next action.</summary>
    internal bool IsReady => _act == Act.Ready;

    /// <summary>The weapon in hand by its script name.</summary>
    internal string Weapon => _weapon;

    /// <summary>The clip being played, or empty.</summary>
    internal string Clip => _player?.CurrentAnimation.ToString() ?? "";

    /// <summary>Sound keys played, in order, for checks.</summary>
    internal List<string> Heard { get; } = [];

    /// <summary>Whether the left and the right button are held; the live input, or what a check says.</summary>
    internal (bool Strike, bool Second) Held { get; set; }

    /// <summary>Tries the lockpick on what the player looks at; true when a lock opened. Null without a scripted world.</summary>
    internal Func<bool>? PickLock { get; set; }

    /// <summary>Takes the weapon out or puts it away.</summary>
    internal void Toggle() => _wantsToggle = true;

    /// <summary>Goes from the weapon to the fists and back, or brings the fists out. <c>init.cfg</c> calls it "handcombat" and the options
    /// "Sheathe/Holster Weapon"; that it is this is a hypothesis.</summary>
    internal void ToggleBare()
    {
        if (!IsOut) (_isBare, _wantsToggle) = (true, true);
        else _isBare = !_isBare;
    }

    /// <summary>How dark the last blow has the view, from 0 to 1.</summary>
    internal float Shade => _shade.Color.A;

    /// <summary>Asks for one blow or shot. With the weapon away nothing happens, as in the original.</summary>
    internal void Strike() => _wantsStrike = true;

    /// <summary>Asks for the second action of the weapon: the raised fists, or loading the gun.</summary>
    internal void Second() => _wantsSecond = true;

    /// <summary>One frame of real time. <paramref name="camera"/> is the player's, or null when somebody else's is current.</summary>
    internal void Tick(double seconds, Camera3D? camera, bool isOver)
    {
        QuestActors? actors = camera == null || !IsInsideTree() ? null : GetTree().GetFirstNodeInGroup(QuestActors.Group) as QuestActors;
        // A room without quest figures has no QuestActors: the weapon works there too.
        bool free = !isOver && camera?.GetParent() is RoomPlayer body && body.IsPhysicsProcessing() && !_quests.Dialogue.IsOpen && actors?.CanFight != false;
        _shade.Visible = camera != null && !isOver;
        if (camera != null) React(seconds, camera, isOver);
        if (!free)
        {
            _wantsStrike = _wantsToggle = _wantsSecond = _isChanging = false;
            Held = default;
            if (!IsOut) _isBare = false;
        }
        if (!_isLoaded && _wantsToggle) Load();
        Visible = camera != null && !isOver && IsOut && _player != null && !_quests.Dialogue.IsOpen;
        if (camera != null) GlobalTransform = camera.GlobalTransform;
        if (_player == null) return;
        if (_player.IsPlaying()) _player.Advance(seconds);
        if (!_player.IsPlaying() || _act is Act.Ready or Act.Away or Act.Raised) Step(seconds, actors, camera?.GetParent() is RoomPlayer { } walker && IsWalking(walker));
        _quests.Combat.IsBlocking = _act is Act.Raising or Act.Raised || _act is Act.Swinging or Act.Following && _swing.StartsWith("battack", StringComparison.Ordinal) && _weapon == Empty;
    }

    private static bool IsWalking(RoomPlayer player) => player.Pace > 0.1f;

    private string Chosen => !_isBare && _quests.Combat.WeaponInUse is { } item && _inventory.Catalog.Find(item)?.Weapon?.ToLowerInvariant() is { } weapon &&
        _held.ContainsKey(weapon) ? weapon : Empty;

    // Called when the current clip has ended, or on every frame of the states that wait for the player.
    private void Step(double seconds, QuestActors? actors, bool walking)
    {
        switch (_act)
        {
            case Act.Away:
                _wantsSecond = false;
                _wantsStrike = false;
                if (!_wantsToggle && !_isChanging) return;
                _wantsToggle = _isChanging = false;
                _weapon = Chosen;
                foreach ((string name, Node3D node) in _held) node.Visible = name == _weapon;
                Begin(Act.Drawing, "unholster");
                Sound("_unholster");
                if (_quests.PlayerPosition is { } place) _quests.Frighten(QuestWorld.WeaponDrawn, place);
                break;
            case Act.Ready:
                if (_wantsToggle || _weapon != Chosen)
                {
                    // Another weapon chosen in the inventory: this one goes away and the new one comes out.
                    _isChanging = !_wantsToggle;
                    _wantsToggle = false;
                    Begin(Act.Stowing, "holster");
                    Sound("_holster");
                }
                else if (_weapon == Lockpick)
                {
                    // Once for each press: the script does not repeat it while the button is held.
                    if (_wantsStrike) Begin(Act.Picking, "use_begin");
                    else Rest(seconds, walking);
                    _wantsStrike = _wantsSecond = false;
                }
                else if (_wantsStrike || Held.Strike) Swing(actors, "attack");
                else if (_wantsSecond || Held.Second)
                {
                    _wantsSecond = false;
                    if (_weapon == Empty) Begin(Act.Raising, "block");
                    else if (Firearm.Find(_weapon) is { } gun && _gear.Reload(_inventory, gun)) Reload();
                }
                else Rest(seconds, walking);
                break;
            case Act.Swinging:
                Land(actors);
                break;
            case Act.Picking:
                bool isOpened = PickLock?.Invoke() == true;
                if (isOpened) _gear.SpendLockpick(_inventory);
                _wantsStrike = false;
                Begin(Act.Following, isOpened ? "use_success" : "use_fail");
                break;
            case Act.Following:
                if (Firearm.Find(_weapon) is { } fired && _gear.Rounds(fired) == 0 && _gear.Reload(_inventory, fired)) Reload();
                else if (_weapon == Empty && Held.Second && _swing.StartsWith('b')) _act = Act.Raised;
                else _act = Act.Ready;
                break;
            case Act.Raised:
                if (!Held.Second) Begin(Act.Lowering, "unblock");
                else if (_wantsStrike || Held.Strike) Swing(actors, "battack");
                else if (walking && !_player!.IsPlaying()) _player.Play(Key("walkblock"));
                break;
            case Act.Raising:
                _act = Act.Raised;
                break;
            case Act.Stowing:
                if (!_isChanging) _isBare = false;
                _act = Act.Away;
                break;
            default:
                _act = Act.Ready;
                break;
        }
    }

    // R1153: the walk clip while walking, otherwise the last pose. Now and then an idle clip, where the weapon has one.
    private void Rest(double seconds, bool walking)
    {
        if (_player!.IsPlaying()) return;
        if (walking)
        {
            _player.Play(Key("walk"));
            return;
        }
        _idle -= seconds;
        if (_idle > 0) return;
        _idle = IdleLeast + _random.NextDouble() * (IdleMost - IdleLeast);
        if (Count("idle", "") is > 0 and int idles) _player.Play(Key($"idle{1 + _random.Next(idles)}"));
    }

    private void Swing(QuestActors? actors, string kind)
    {
        _wantsStrike = false;
        if (Firearm.Find(_weapon) is { } gun)
        {
            if (_gear.Rounds(gun) == 0 && !_gear.Reload(_inventory, gun))
            {
                Begin(Act.Dry, "noammo");
                Sound("_noammo");
                return;
            }
            _swing = "attack1";
        }
        else if (_weapon != Empty && Has("battack_phase1") && actors?.IsBehindTarget() == true)
        {
            _swing = "battack";
            Sound("_back");
        }
        else
        {
            int number = 1 + _random.Next(Math.Max(1, Count(kind, "_phase1")));
            _swing = $"{kind}{number}";
            Sound(number.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        Begin(Act.Swinging, _swing + "_phase1");
    }

    // The first clip ended: this is when the blow reaches.
    private void Land(QuestActors? actors)
    {
        Firearm? gun = Firearm.Find(_weapon);
        int condition = 100;
        if (gun != null)
        {
            _gear.Fire(gun);
            // The shot wears the gun before it leaves.
            if (_gear.Weapon is { } item)
            {
                _gear.Wear(item, Firearm.Wear);
                condition = _gear.Condition(item);
            }
            Sound("_shot");
            if (_quests.PlayerPosition is { } place) _quests.Frighten(QuestWorld.PlayerShot, place);
        }
        if (actors?.Strike(gun, condition) == true && gun == null) Sound($"_hit{1 + _random.Next(2)}");
        Begin(Act.Following, _swing + "_phase2");
    }

    private void Reload()
    {
        Begin(Act.Loading, "reload");
        Sound("_reload");
    }

    private void Begin(Act act, string clip)
    {
        _act = act;
        string key = Key(clip);
        _player!.Stop(keepState: true);
        if (_player.HasAnimation(key)) _player.Play(key);
    }

    private string Key(string clip) => _weapon + "_" + clip;

    private bool Has(string clip) => _player!.HasAnimation(Key(clip));

    private int Count(string prefix, string suffix)
    {
        int count = 0;
        while (Has($"{prefix}{count + 1}{suffix}")) count++;
        return count;
    }

    // The scripts ask IsExistingSound first, so a missing key is silence. The fists' sounds are called punch.
    private void Sound(string suffix) => Play((_weapon == Empty ? "punch" : _weapon) + suffix);

    /// <summary>Plays one of the player's own sounds. False when the table has no such key.</summary>
    internal bool Play(string key)
    {
        if (!_sounds.TryGetValue(key, out AudioStream? stream)) return false;
        Heard.Add(key);
        _voice.Stream = stream;
        _voice.Play();
        return true;
    }

    // player_hit.bin: a blow is heard, answered with a cry at most every three seconds, and throws the player back. The view opens,
    // darkens and loses its focus, in to 0.5 m. Hypothesis: a darkness of one is black. The strength of the blur is ours.
    private void React(double seconds, Camera3D camera, bool isOver)
    {
        if (_scream > 0) _scream -= seconds;
        if (_blows != _quests.Combat.BlowsTaken && !isOver)
        {
            _blows = _quests.Combat.BlowsTaken;
            PlayAny("hit_physical1_");
            if (_scream <= 0 && PlayAny("scream_physical1_")) _scream = ScreamSeconds;
            Shake(camera, _quests.Combat.LastBlow);
            if (_act == Act.Raised && _player != null) _player.Play(Key("hitblock"));
            if (camera.GetParent() is RoomPlayer player && _quests.Combat.LastStriker?.Position is { } from)
                player.Knock((player.GlobalPosition - RoomGeometry.PositionMeters(from)) with { Y = 0 }, KnockSpeed);
        }
        if (_peak == 0 && _pulse == 0) return;
        _pulse = _peak > 0 ? Math.Min(_peak, _pulse + 2 * seconds) : Math.Max(0, _pulse - seconds);
        if (_pulse >= _peak) _peak = 0;
        camera.Fov = _baseFov * (1 + 0.1f * (float)_pulse);
        _shade.Color = Colors.Black with { A = (float)_pulse };
        if (_pulse == 0)
        {
            camera.Attributes = _baseLens;
            return;
        }
        bool isFocused = _baseLens is CameraAttributesPractical { DofBlurFarEnabled: true };
        float left = 1 - Math.Min(2 * (float)_pulse, 0.99f), sharp = isFocused ? GameSettings.FarFocusMeters : HitFarMeters, blurred = isFocused ? GameSettings.FarBlurMeters : HitFarMeters;
        camera.Attributes = GameSettings.Focus(Mathf.Lerp(HitFocusMeters, sharp, left), Mathf.Lerp(HitBlurMeters, blurred, left), Mathf.Lerp(GameSettings.TalkBlur, GameSettings.FarBlur, left));
    }

    /// <summary>Starts what the eyes make of a blow of this damage.</summary>
    internal void Shake(Camera3D camera, double damage)
    {
        double strength = Math.Max(0.2, damage);
        // A light blow after a hard one does not clear the view at once.
        _peak = Math.Max(_pulse, _quests.Combat.IsBlocking ? strength : Math.Clamp(2 * strength, 0, 1));
        if (_pulse == 0) (_baseFov, _baseLens) = (camera.Fov, camera.Attributes);
    }

    // The whole table at once: opening the archives at a blow would stop the picture. The steps belong to FootSteps.
    private void LoadSounds()
    {
        using var actors = VfsArchive.Open(Path.Combine(_directory, "Actors.vfs"), useCp1251: true);
        using SoundBank bank = SoundBank.Open(_directory);
        int budget = 1 << 20;
        foreach (string key in SoundTableReader.Parse(SoundTable, RoomBuilder.Read(actors, actors.GetEntry(SoundTable), 1 << 20, ref budget)).Entries.Keys)
            if (!key.StartsWith("step_", StringComparison.Ordinal) && bank.Resolve(key, SoundTable) != null) _sounds[key] = bank.Load(key, SoundTable);
    }

    private bool PlayAny(string prefix)
    {
        int count = 0;
        while (_sounds.ContainsKey($"{prefix}{count + 1}")) count++;
        return count > 0 && Play($"{prefix}{1 + _random.Next(count)}");
    }

    private void Load()
    {
        _isLoaded = true;
        try
        {
            Build();
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException or IOException)
        {
            GD.PushWarning($"The player's hands are not drawn: {error.Message}");
        }
    }

    private void Build()
    {
        using var geometries = VfsArchive.Open(Path.Combine(_directory, "Geometries.vfs"), useCp1251: true);
        using var textures = VfsArchive.Open(Path.Combine(_directory, "Textures.vfs"), useCp1251: true);
        int remaining = 64 * 1024 * 1024;
        HandModel model = HandModel.Parse(Read(geometries, "danko.hand", HandModel.MaxSize));
        byte[] bytes = Read(geometries, model.GeometryName, StaticMeshParser.MaxSize);
        SkinnedMesh body = StaticMeshParser.ParseSkinned(bytes);
        var materials = new Dictionary<string, StandardMaterial3D>(StringComparer.OrdinalIgnoreCase);

        var clips = new Dictionary<string, SkeletalMotion>(StringComparer.Ordinal);
        foreach (HandWeapon weapon in model.Weapons)
            foreach ((string clip, SkeletalMotion motion) in SkeletalMotion.ParseClips(bytes.AsSpan(bytes.Length - body.TrailingDataLength), body.Bones.Count, weapon.Name))
                if (clip[0] != '<') clips.Add(weapon.Name + "_" + clip, motion);
        MeshInstance3D arms = CharacterAnimation.Attach(
            RoomCharacter.Create(body, null, 0, Transform3D.Identity, MaterialFor), body, clips, Empty + "_unholster", null);
        arms.CastShadow = GeometryInstance3D.ShadowCastingSetting.Off;
        arms.Transform = Pose(model.Placement);
        _player = arms.GetNode<AnimationPlayer>("Playback");
        _player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        AddChild(arms);
        // Attach repeats its first clip.
        _player.GetAnimation(Empty + "_unholster").LoopMode = Animation.LoopModeEnum.None;
        _player.Stop();

        foreach (HandWeapon weapon in model.Weapons)
        {
            var holder = new Node3D { Name = "Held_" + weapon.Name, Visible = false };
            arms.AddChild(holder);
            _held.Add(weapon.Name, holder);
            for (int i = 0; i < weapon.Parts.Count; i++)
            {
                HandPart part = weapon.Parts[i];
                var piece = new ArrayMesh();
                foreach (MeshGroup group in StaticMeshParser.Parse(Read(geometries, part.GeometryName, StaticMeshParser.MaxSize)).Groups)
                    RoomGeometry.AddSurface(piece, group, MaterialFor(group.TextureName));
                holder.AddChild(new MeshInstance3D
                {
                    Name = $"Part{i}",
                    Mesh = piece,
                    Transform = Pose(part.Rest),
                    CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                });
                foreach ((string clip, IReadOnlyList<BoneKey> track) in part.Tracks)
                    if (track.Count > 0 && _player.HasAnimation(weapon.Name + "_" + clip))
                        AddTrack(_player.GetAnimation(weapon.Name + "_" + clip), $"Held_{weapon.Name}/Part{i}", track);
            }
        }
        GD.Print($"player_hands weapons={string.Join(",", model.Weapons.Select(weapon => weapon.Name))} clips={clips.Count}");

        byte[] Read(VfsArchive archive, string name, int limit) => RoomBuilder.Read(archive, archive.GetEntry(name), limit, ref remaining);

        StandardMaterial3D MaterialFor(string? name)
        {
            if (materials.TryGetValue(name ?? "", out StandardMaterial3D? found)) return found;
            StandardMaterial3D material = RoomTexture.Material(name == null ? null : RoomTexture.Load(Read(textures, name, RoomBuilder.MaxTextureSize)));
            material.UseZClipScale = true;
            material.ZClipScale = DepthScale;
            return materials[name ?? ""] = material;
        }
    }

    private static void AddTrack(Animation animation, string path, IReadOnlyList<BoneKey> keys)
    {
        int position = animation.AddTrack(Animation.TrackType.Position3D), rotation = animation.AddTrack(Animation.TrackType.Rotation3D);
        using var node = new NodePath(path);
        animation.TrackSetPath(position, node);
        animation.TrackSetPath(rotation, node);
        foreach (BoneKey key in keys)
        {
            Transform3D pose = Pose(key);
            animation.PositionTrackInsertKey(position, key.TimeSeconds, pose.Origin);
            animation.RotationTrackInsertKey(rotation, key.TimeSeconds, pose.Basis.GetRotationQuaternion());
        }
    }

    // As the bones: the conjugate of the stored rotation with Z reflected.
    private static Transform3D Pose(BoneKey key) =>
        new(new Basis(new Quaternion(key.Rotation.X, key.Rotation.Y, -key.Rotation.Z, key.Rotation.W).Normalized()), RoomGeometry.PositionMeters(key.Position));
}
