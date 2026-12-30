using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using OpenPathologic.Runtime;
using System.Diagnostics;

namespace OpenPathologic.Godot;

/// <summary>Builds the outdoor town under a parent little by little: some milliseconds of each frame while the player is in a house, or all at
/// once (ENG-134). The steps are in <see cref="TownBuild"/>, the meshes and materials in <see cref="TownMeshes"/>. Owns the archives until it is
/// disposed; the nodes belong to the parent. Main thread only.</summary>
internal sealed class GradualTown : IDisposable
{
    private readonly TownFiles _files;
    private readonly IEnumerator<double> _steps;
    private readonly VfsArchive _actors, _geometries, _textures;
    // The actor whose turn is next; negative for the terrain.
    private int _next = -1;
    private bool _hasOnlyLight, _hasFailed;
    // The player is waiting at the door: what only spares later stutters is left out.
    private bool _isAwaited;
    private Task<TownFiles.StreetBody?>? _streetBody;
    private Dictionary<string, CharacterModel> _streetModels = new(StringComparer.OrdinalIgnoreCase);

    // The new town owns these once it starts placing people. A town abandoned during loading releases them here.
    internal Dictionary<string, CharacterModel> TakeStreetModels()
    {
        var models = _streetModels;
        _streetModels = new(StringComparer.OrdinalIgnoreCase);
        return models;
    }
    private TownMeshes? _meshes;

    internal GradualTown(Node3D parent, string directory, bool rainyDawn, TownCollisions collisions,
        List<ScenePoint>? checkPoints = null, ObjectRoom? entrances = null, WorldStart? checkWorld = null, IEnumerable<string>? streetActors = null)
    {
        try
        {
            using var scenes = VfsArchive.Open(Path.Combine(directory, "Scenes.vfs"), useCp1251: true);
            _actors = VfsArchive.Open(Path.Combine(directory, "Actors.vfs"), useCp1251: true);
            _geometries = VfsArchive.Open(Path.Combine(directory, "Geometries.vfs"), useCp1251: true);
            _textures = VfsArchive.Open(Path.Combine(directory, "Textures.vfs"), useCp1251: true);
            string scenePath = (WorldStart.HeroOf(entrances) ?? checkWorld?.Hero ?? Protagonist.Bachelor).Town;
            SceneDeclarations scene = new SceneReader(scenes, _actors).Read(scenePath);
            var scripted = SceneQuestActorReader.Read(scenes, _actors, scenePath, () => scene.Points,
                script => script is "light_fire.bin" or "barricade.bin").ToDictionary(actor => actor.Name, StringComparer.OrdinalIgnoreCase);
            checkPoints?.AddRange(scene.Points);
            ScenePoint[] points = [.. scene.Points.Where(point => point.Name == TownBuilder.DoorPoint)];
            if (points.Length != 1 || RoomGeometry.CameraTransform(points[0]) is not { } marker)
                throw new UnsupportedFormatException("Expected one valid arrival point at Eva's door.", scenePath);
            if (scene.Lands.Count != 1)
                throw new UnsupportedFormatException("Expected one town terrain.", scenePath);
            Marker = marker;
            _files = new TownFiles(directory, scene);
            TownWeather? weather = WorldStart.WeatherOf(entrances) ?? checkWorld?.Quests?.Weather;
            _files.ReadAhead(TownEnvironment.SkyTextures(weather));
            _steps = Steps(parent, scene, scenePath, scripted, rainyDawn, collisions, entrances, entrances?.Variables ?? checkWorld?.Variables, weather, streetActors).GetEnumerator();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The arrival marker at Eva's door.</summary>
    internal Transform3D Marker { get; }

    /// <summary>Whether the whole town is there.</summary>
    internal bool IsDone { get; private set; }

    /// <summary>Whether <see cref="Advance"/> has nothing left to do: only the last step is missing, or nothing is.</summary>
    internal bool IsPrepared => IsDone || _hasOnlyLight;

    /// <summary><see cref="TownMeshes.Uploaded"/>.</summary>
    internal string Uploaded => _meshes?.Uploaded ?? "";

    /// <summary>The first steps, for about this long, waiting for the files: the terrain and some large actors take tens of milliseconds each. For
    /// behind a loading picture.</summary>
    internal void Begin(double milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (!IsPrepared && watch.Elapsed.TotalMilliseconds < milliseconds) Step();
    }

    /// <summary>Goes on for about this long, and only while what comes next has been read. One step is never cut. After a step that failed it
    /// does nothing: <see cref="Finish"/> says so.</summary>
    internal void Advance(double milliseconds)
    {
        var watch = Stopwatch.StartNew();
        while (!IsPrepared && watch.Elapsed.TotalMilliseconds < milliseconds && !_hasFailed && _files.IsReady(_next) && _streetBody?.IsCompleted != false) Step();
    }

    /// <summary>Builds all that is missing. Says how much of the town is there, from 0 to 1, and returns how long it waited for files, built
    /// meshes and textures, and added the sky, the lamps and the rain.</summary>
    internal (double Files, double Meshes, double World) Finish(Action<double>? progress = null)
    {
        _isAwaited = true;
        double waited = _files.WaitSeconds;
        long start = Stopwatch.GetTimestamp(), prepared = IsPrepared ? start : 0;
        while (!IsDone)
        {
            Step();
            progress?.Invoke(_steps.Current);
            if (prepared == 0 && IsPrepared) prepared = Stopwatch.GetTimestamp();
        }
        if (prepared == 0) prepared = Stopwatch.GetTimestamp();
        double files = _files.WaitSeconds - waited;
        return (files, Math.Max(0, Stopwatch.GetElapsedTime(start, prepared).TotalSeconds - files), Stopwatch.GetElapsedTime(prepared).TotalSeconds);
    }

    public void Dispose()
    {
        // The constructor may have failed before any of them.
        _steps?.Dispose();
        foreach (CharacterModel model in _streetModels.Values) model.Dispose();
        _streetModels.Clear();
        _files?.Dispose();
        _actors?.Dispose();
        _geometries?.Dispose();
        _textures?.Dispose();
    }

    private void Step()
    {
        // Until the step comes back: after one that throws there are no more.
        _hasFailed = true;
        _hasFailed = !_steps.MoveNext() && !IsDone;
        if (_hasFailed) throw new InvalidOperationException("An earlier step of the town failed.");
        _files.Ask(_next);
    }

    // Each yield is a place to stop until the next frame.
    private IEnumerable<double> Steps(Node3D parent, SceneDeclarations scene, string scenePath, Dictionary<string, ScenePlacedActor> scripted, bool rainyDawn,
        TownCollisions collisions, ObjectRoom? entrances, IReadOnlyDictionary<string, object?>? variables, TownWeather? weather, IEnumerable<string>? streetActors)
    {
        TownBuilder.AddOwnSolids(parent, scene);
        TownMeshes meshes = _meshes = new TownMeshes(_textures, _files, new TownSubsetView());
        using var water = TownEnvironment.Water(rainyDawn);
        var build = new TownBuild(parent, scene, scenePath, _actors, _geometries, _files, meshes, collisions, new Node3D { Name = "TownLights" }, water);
        build.PlaceTerrain();
        for (_next = 0; _next < scene.Actors.Count;)
        {
            yield return (double)_next / scene.Actors.Count;
            SceneActorDeclaration declaration = scene.Actors[_next++];
            foreach (int _ in build.Place(declaration, scripted.GetValueOrDefault(declaration.Name), entrances?.Find(declaration.Name)?.Name))
                yield return (double)_next / scene.Actors.Count;
        }
        foreach (string name in TownEnvironment.SkyTextures(weather))
        {
            yield return 1;
            meshes.MaterialFor(name);
        }
        yield return 1;
        meshes.Subsets.Bind(variables);
        TownLamps lamps = build.FinishLights();
        yield return 1;
        collisions.Update(parent, Marker.Origin);
        if (streetActors != null)
        {
            foreach (string actor in streetActors.Distinct(StringComparer.OrdinalIgnoreCase).ToArray())
            {
                if (_isAwaited) break;
                _streetBody = _files.ReadStreetBody(actor);
                yield return 1;
                var data = _streetBody.GetAwaiter().GetResult();
                _streetBody = null;
                if (data == null || _streetModels.ContainsKey(data.Key)) continue;
                CharacterModel model;
                try
                {
                    using var source = new ArrayMesh();
                    using var material = RoomTexture.Material(data.Texture == null ? null : RoomTexture.Load(data.Texture));
                    RoomGeometry.AddSurface(source, data.Body.Positions, data.Body.Normals, data.Body.UVs, data.Body.Indices, material);
                    model = CharacterAnimation.PrepareSkin(source, data.Body, data.Clips, data.Play, null);
                }
                catch (PathologicDataException) { continue; }
                bool ready = false;
                try
                {
                    foreach (var clip in data.Clips)
                    {
                        yield return 1;
                        CharacterAnimation.AddClip(model, clip.Key, clip.Value);
                    }
                    _streetModels.Add(data.Key, model);
                    ready = true;
                }
                finally { if (!ready) model.Dispose(); }
            }
        }
        // The sky, the lamps and the rain take 27 ms in one piece: they stay for the way out.
        _hasOnlyLight = true;
        yield return 1;
        TownEnvironment.Add(parent, rainyDawn, name => meshes.MaterialFor(name).AlbedoTexture, weather, lamps, [.. meshes.GroundCover]);
        build.Report(rainyDawn);
        GD.Print($"spawn_point={TownBuilder.DoorPoint} marker_m={Marker.Origin}");
        IsDone = true;
    }
}
