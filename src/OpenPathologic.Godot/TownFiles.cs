using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Motion;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using System.Collections.Concurrent;
using System.Diagnostics;

namespace OpenPathologic.Godot;

/// <summary>Reads and converts what a town needs from the archives in a few threads, ahead of the main thread, which only places it (ENG-134).
/// The threads touch neither the scene nor the graphics card. The methods are for the main thread; what was not asked for before is read at once.
/// <see cref="Dispose"/> drops the reads that wait, lets the running ones end and disposes the images nobody took.</summary>
internal sealed class TownFiles : IDisposable
{
    /// <summary>One surface of a mesh, converted. <see cref="Group"/> says what it is, without the points it was converted from.</summary>
    internal sealed record Surface(MeshGroup Group, RoomGeometry.SurfaceArrays Arrays);

    /// <summary>A mesh and its place in the archive. A plant that was cut (<see cref="PlantOutline"/>) keeps the box of the whole one.
    /// <paramref name="Signature"/> is <see cref="TownShapes.SignatureOf"/>.</summary>
    internal sealed record Model(IReadOnlyList<Surface> Surfaces, VfsEntry Entry, Aabb? Box = null, string? Signature = null);

    /// <summary>The copies of one model in one square of a table, as the twelve numbers of each that a MultiMesh keeps.</summary>
    internal sealed record Batch(string Model, int Count, float[] Buffer);

    /// <summary>A table of vegetation, in squares, and its place in the archive.</summary>
    internal sealed record Table(IReadOnlyList<Batch> Batches, int InstanceCount, VfsEntry Entry);

    /// <summary>A decoded texture and its place in the archive. The main thread disposes the image once it is on the graphics card.</summary>
    internal sealed record Picture(Image Image, bool HasTransparentTexels, VfsEntry Entry);

    internal sealed record StreetBody(string Key, SkinnedMesh Body, IReadOnlyDictionary<string, SkeletalMotion> Clips, string Play, byte[]? Texture);

    // Only ordinary type-four residents share a model. Leave unsupported variants to normal placement.
    internal Task<StreetBody?> ReadStreetBody(string actorName) => Read<StreetBody?>(() =>
    {
        try
        {
            var (definition, _) = ReadFile("Actors.vfs", actorName, StaticMeshParser.MaxSize);
            if (SceneActorParser.Parse(definition) is not { RecordType: 4, GeometryName: { } key, HeadTransform: null }) return null;
            var (bytes, entry) = ReadFile("Geometries.vfs", key, StaticMeshParser.MaxSize);
            SkinnedMesh body = StaticMeshParser.ParseSkinned(bytes, entry.Path, entry.Offset);
            if (RoomCharacter.ReadClips(key, bytes, body, out var clips) is not { } play) return null;
            return new StreetBody(key, body, clips, play, body.TextureName is { } name ? ReadFile("Textures.vfs", name, RoomBuilder.MaxTextureSize).Bytes : null);
        }
        catch (Exception error) when (error is KeyNotFoundException or PathologicDataException) { return null; }
    });

    // Actors read before their turn. It bounds the memory: the whole town is 283 MB of files.
    private const int Ahead = 64;
    private const float BatchSize = 64 * RoomGeometry.UnitsPerMeter;
    private readonly string _directory;
    private readonly IReadOnlyList<SceneActorDeclaration> _actors;
    private readonly string _terrain;
    private readonly ConcurrentExclusiveSchedulerPair _threads = new(TaskScheduler.Default, Math.Clamp(System.Environment.ProcessorCount / 2, 1, 4));
    private readonly Dictionary<string, Task<Model>> _models = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<Table>> _tables = new(StringComparer.OrdinalIgnoreCase);
    // Several meshes share a texture, and several tables a plant: the first thread that needs one reads it.
    private readonly ConcurrentDictionary<string, Lazy<Model>> _plants = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<Picture?>> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Lazy<PlantOutline?>> _outlines = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _isStopped;
    private int _asked;
    private readonly int _mainThread = System.Environment.CurrentManagedThreadId;
    private long _waitedTicks;
    private bool _isWaiting;

    /// <summary>Asks for the terrain. The actors come with <see cref="Ask"/>.</summary>
    internal TownFiles(string directory, SceneDeclarations scene)
    {
        _directory = directory;
        _actors = scene.Actors;
        _terrain = scene.Lands[0].GeometryName;
        _models.Add(_terrain, Read(() => LoadModel(_terrain)));
    }

    /// <summary>How long the main thread has waited for files so far, read ahead or not (ENG-144).</summary>
    internal double WaitSeconds => (double)_waitedTicks / Stopwatch.Frequency;

    /// <summary>Asks for the files of this actor and of some after it.</summary>
    internal void Ask(int index)
    {
        for (int end = Math.Min(_actors.Count, index + Ahead); _asked < end; _asked++)
        {
            SceneActor actor = _actors[_asked].Actor;
            if (actor.GeometryName is not { } name) continue;
            if (actor.RecordType == 0 && !_models.ContainsKey(name)) _models.Add(name, Read(() => LoadModel(name)));
            else if (actor.RecordType == 15 && !_tables.ContainsKey(name)) _tables.Add(name, Read(() => LoadTable(name)));
        }
    }

    /// <summary>Whether the files of an actor have been read, or those of the terrain for a negative index. True when none were asked for.</summary>
    internal bool IsReady(int index)
    {
        if ((index < 0 ? _terrain : _actors.ElementAtOrDefault(index)?.Actor.GeometryName) is not { } name) return true;
        return (!_models.TryGetValue(name, out Task<Model>? model) || model.IsCompleted) && (!_tables.TryGetValue(name, out Task<Table>? table) || table.IsCompleted);
    }

    /// <summary>The mesh of an actor or of the terrain. The next call with the same name reads it again.</summary>
    internal Model TakeModel(string name) => Waited(() => _models.Remove(name, out Task<Model>? model) ? model.GetAwaiter().GetResult() : LoadModel(name));

    /// <summary>A table of vegetation. The next call with the same name reads it again.</summary>
    internal Table TakeTable(string name) => Waited(() => _tables.Remove(name, out Task<Table>? table) ? table.GetAwaiter().GetResult() : LoadTable(name));

    /// <summary>The mesh of a plant of a table.</summary>
    internal Model Plant(string name) => Waited(() => _plants.GetOrAdd(name, key => new Lazy<Model>(() => LoadPlant(key))).Value);

    /// <summary>A texture ready for the graphics card, or null when the archive has none of that name.</summary>
    internal Picture? PictureOf(string name) => Waited(() => _pictures.GetOrAdd(name, key => new Lazy<Picture?>(() => LoadPicture(key))).Value);

    /// <summary>Reads textures no mesh names, such as those of the sky.</summary>
    internal void ReadAhead(IEnumerable<string> pictures)
    {
        foreach (string name in pictures) _ = Read(() => PictureOf(name));
    }

    public void Dispose()
    {
        _isStopped = true;
        _threads.Complete();
        // An image made after the engine is gone would bring the game down on its way out.
        _threads.Completion.Wait();
        foreach (Lazy<Picture?> picture in _pictures.Values)
            if (picture.IsValueCreated) picture.Value?.Image.Dispose();
    }

    // Only the outermost wait of the main thread counts; the threads that read also come through here.
    private T Waited<T>(Func<T> get)
    {
        if (System.Environment.CurrentManagedThreadId != _mainThread || _isWaiting) return get();
        _isWaiting = true;
        long start = Stopwatch.GetTimestamp();
        try { return get(); }
        finally
        {
            _waitedTicks += Stopwatch.GetTimestamp() - start;
            _isWaiting = false;
        }
    }

    private Task<T> Read<T>(Func<T> read) => Task.Factory.StartNew(() => _isStopped ? throw new OperationCanceledException() : read(),
        CancellationToken.None, TaskCreationOptions.DenyChildAttach, _threads.ConcurrentScheduler);

    private (byte[] Bytes, VfsEntry Entry) ReadFile(string archive, string name, int limit)
    {
        using var files = VfsArchive.Open(Path.Combine(_directory, archive), useCp1251: true);
        VfsEntry entry = files.GetEntry(name);
        return (RoomBuilder.Read(files, entry, limit, ref limit), entry);
    }

    private Model LoadModel(string name)
    {
        (byte[] bytes, VfsEntry entry) = ReadFile("Geometries.vfs", name, StaticMeshParser.MaxSize);
        StaticMesh geometry = StaticMeshParser.Parse(bytes, entry.Path, entry.Offset);
        foreach (MeshGroup group in geometry.Groups)
            if (group.TextureName is { } texture) PictureOf(texture);
        Surface[] surfaces = [.. geometry.Groups.Select(group => new Surface(
            group with { Positions = [], Normals = [], UVs = [], Indices = [] }, RoomGeometry.JoinCopies(RoomGeometry.ConvertSurface(group.Positions, group.Normals, group.UVs, group.Indices))))];
        return new Model(surfaces, entry, Signature: TownShapes.SignatureOf(surfaces));
    }

    private Model LoadPlant(string name)
    {
        Model whole = LoadModel(name);
        Vector3[] corners = [.. whole.Surfaces.SelectMany(surface => surface.Arrays.Vertices)];
        if (corners.Length == 0) return whole;
        Vector3 low = corners.Aggregate((a, b) => a.Min(b)), high = corners.Aggregate((a, b) => a.Max(b));
        return new Model([.. whole.Surfaces.Select(surface => surface.Group.TextureName is { } picture && surface.Arrays.Normals.Length == 0 &&
            _outlines.GetOrAdd(picture, key => new Lazy<PlantOutline?>(() => LoadOutline(key))).Value is { } outline
                ? surface with { Arrays = outline.Cut(surface.Arrays) } : surface)], whole.Entry, new Aabb(low, high - low));
    }

    // Reads the picture again: the main thread may already have disposed the one it shares.
    private PlantOutline? LoadOutline(string name)
    {
        if (LoadPicture(name) is not { } picture) return null;
        using (picture.Image) return picture.HasTransparentTexels ? new PlantOutline(picture.Image, TownMeshes.PlantCutoff) : null;
    }

    private Table LoadTable(string name)
    {
        (byte[] bytes, VfsEntry entry) = ReadFile("Geometries.vfs", name, StaticMeshParser.MaxSize);
        MeshNameTable table = StaticMeshParser.ParseNameTable(bytes, entry.Path, entry.Offset);
        var batches = new List<Batch>();
        // Godot culls a MultiMesh as a whole. The largest tables span most of the town.
        // The groups hold indices: there are 681 thousand instances, and copies of them cost collections.
        foreach (var group in Enumerable.Range(0, table.Instances.Count).GroupBy(index => (table.Instances[index].NameIndex,
            X: MathF.Floor(table.Instances[index].Position.X / BatchSize), Z: MathF.Floor(table.Instances[index].Position.Z / BatchSize))))
        {
            string model = table.MeshNames[group.Key.NameIndex] + ".mesh";
            Plant(model);
            var buffer = new float[group.Count() * 12];
            int next = 0;
            foreach (int index in Spread([.. group]))
            {
                MeshNameTableInstance item = table.Instances[index];
                Basis basis = Basis.Identity;
                if (item.Orientation is { } q)
                {
                    // Inverse XYZW takes up to the terrain normal. Reflecting Z on
                    // both sides of that rotation negates X and Y again.
                    var rotation = new Quaternion(q.X, q.Y, -q.Z, q.W);
                    if (!rotation.IsNormalized())
                        throw new UnsupportedFormatException("Expected a unit vegetation orientation.", entry.Path, entry.Offset);
                    basis = new Basis(rotation);
                }
                Vector3 origin = RoomGeometry.PositionMeters(item.Position);
                for (int row = 0; row < 3; row++)
                {
                    // Godot's basis indexer takes the column first.
                    for (int column = 0; column < 3; column++) buffer[next++] = basis[column, row];
                    buffer[next++] = origin[row];
                }
            }
            batches.Add(new Batch(model, buffer.Length / 12, buffer));
        }
        return new Table(batches, table.Instances.Count, entry);
    }

    // The file lists the plants place by place. In steps of about the golden ratio any first part of them covers the whole square, which is
    // what a lower quality of the grass draws.
    private static IEnumerable<int> Spread(int[] plants)
    {
        int step = Math.Max(1, (int)(plants.Length * 0.618));
        while (System.Numerics.BigInteger.GreatestCommonDivisor(step, plants.Length) != 1) step++;
        for (int i = 0; i < plants.Length; i++) yield return plants[(int)((long)i * step % plants.Length)];
    }

    private Picture? LoadPicture(string name)
    {
        byte[] bytes;
        VfsEntry entry;
        try { (bytes, entry) = ReadFile("Textures.vfs", name, RoomBuilder.MaxTextureSize); }
        catch (KeyNotFoundException) { return null; }
        (Image image, bool hasTransparentTexels) = RoomTexture.Decode(bytes);
        try { TownBuilder.PrepareOutdoorPicture(image, hasTransparentTexels); }
        catch
        {
            image.Dispose();
            throw;
        }
        return new Picture(image, hasTransparentTexels, entry);
    }
}
