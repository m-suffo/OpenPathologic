using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Cli;

internal sealed class SceneAudit
{
    public int SceneCount => AcceptedCount + UnsupportedCount + MalformedCount;
    public int AcceptedCount => AcceptedScenes.Count;
    public int UnsupportedCount { get; private set; }
    public int MalformedCount { get; private set; }
    public long LevelCount { get; private set; }
    public long LandCount { get; private set; }
    public long MissingReferenceCount => MissingReferences.Count;
    public SortedDictionary<string, long> MissingReferenceKinds { get; } = new(StringComparer.Ordinal);
    public List<SceneMissingReference> MissingReferences { get; } = [];
    public SortedDictionary<uint, long> ActorCounts { get; } = [];
    public SortedDictionary<string, long> TypedActorCounts { get; } = new(StringComparer.Ordinal);
    public long PointCount { get; private set; }
    public long LightCount { get; private set; }
    public long DoorCount { get; private set; }
    public int AmbientSceneCount { get; private set; }
    public SortedDictionary<string, long> ErrorCounts { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, string> ErrorExamples { get; } = new(StringComparer.Ordinal);
    public List<string> AcceptedScenes { get; } = [];
    public List<Failure> Failures { get; } = [];

    internal sealed record Failure(string Scene, string Status, string Reason, string? ResourcePath);

    internal static SceneAudit Scan(string dataDirectory, bool useCp1251)
    {
        using var scenes = VfsArchive.Open(Path.Combine(dataDirectory, "Scenes.vfs"), useCp1251);
        using var actors = VfsArchive.Open(Path.Combine(dataDirectory, "Actors.vfs"), useCp1251);
        using var geometries = VfsArchive.Open(Path.Combine(dataDirectory, "Geometries.vfs"), useCp1251);
        var reader = new SceneReader(scenes, actors);
        var result = new SceneAudit();
        foreach (VfsEntry entry in scenes.Entries)
        {
            if (entry.Path.EndsWith(".isc", StringComparison.OrdinalIgnoreCase) ||
                entry.Path.EndsWith(".osc", StringComparison.OrdinalIgnoreCase))
                result.CheckScene(entry.Path, reader, geometries);
        }
        return result;
    }

    private void CheckScene(string path, SceneReader reader, VfsArchive geometries)
    {
        Failure? failure = null;
        try
        {
            SceneDeclarations scene = reader.Read(path);
            LevelCount += scene.Levels.Count;
            LandCount += scene.Lands.Count;
            // Gaps in the original data are skipped by the reader. They do not fail the scene.
            foreach (SceneMissingReference gap in scene.MissingReferences)
            {
                MissingReferences.Add(gap);
                MissingReferenceKinds[gap.Kind] = MissingReferenceKinds.GetValueOrDefault(gap.Kind) + 1;
            }
            PointCount += scene.Points.Count;
            if (scene.Ambient.HasValue) AmbientSceneCount++;
            foreach (SceneTypedActor actor in scene.TypedActors)
                TypedActorCounts[actor.Type] = TypedActorCounts.GetValueOrDefault(actor.Type) + 1;
            foreach (SceneLevel level in scene.Levels) CheckGeometry(level.GeometryName, false);
            foreach (SceneLand land in scene.Lands) CheckGeometry(land.GeometryName, false);
            foreach (SceneActorDeclaration declaration in scene.Actors)
            {
                SceneActor actor = declaration.Actor;
                ActorCounts[actor.RecordType] = ActorCounts.GetValueOrDefault(actor.RecordType) + 1;
                LightCount += actor.LightPositions.Count;
                if (actor.Door != null) DoorCount++;
                if (actor.GeometryName != null) CheckGeometry(actor.GeometryName, actor.Door != null);
            }
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException)
        {
            Record(error);
        }

        if (failure == null) AcceptedScenes.Add(path);
        else
        {
            Failures.Add(failure);
            if (failure.Status == "unsupported") UnsupportedCount++;
            else MalformedCount++;
        }

        void CheckGeometry(string name, bool isDoor)
        {
            try
            {
                VfsEntry entry = geometries.GetEntry(name);
                if (!isDoor)
                {
                    MeshAudit.Read(geometries, entry);
                    return;
                }
                byte[] bytes = new byte[Math.Min(entry.Size, StaticMeshParser.MaxSize + 1L)];
                geometries.ReadPrefix(entry.Path, bytes);
                DoorMeshParser.Parse(bytes, entry.Path, entry.Offset);
            }
            catch (Exception error) when (error is PathologicDataException or KeyNotFoundException)
            {
                Record(error);
            }
        }

        void Record(Exception error)
        {
            string reason = $"{error.GetType().Name}: {error.Message}";
            ErrorCounts[reason] = ErrorCounts.GetValueOrDefault(reason) + 1;
            ErrorExamples.TryAdd(reason, path);
            // Count every failed reference, but classify each root once. Broken links are malformed.
            bool unsupported = error is UnsupportedFormatException;
            if (failure == null || (failure.Status == "unsupported" && !unsupported))
                failure = new Failure(path, unsupported ? "unsupported" : "malformed", reason,
                    (error as PathologicDataException)?.ResourcePath);
        }
    }
}
