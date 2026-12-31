using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Godot;

// Building all 1,924 static triangle shapes costs about 1 GiB. Keep the
// terrain permanent and build two-sided shapes only near the player.
internal sealed class TownCollisions
{
    private sealed class Solid(Aabb bounds, ArrayMesh? mesh, CollisionSurface? surface, int triangles, bool isTrack)
    {
        internal ArrayMesh? Mesh { get; } = mesh;
        internal CollisionSurface? Surface { get; } = surface;
        internal int Triangles { get; } = triangles;
        internal Aabb Bounds { get; } = bounds;
        internal bool IsTrack { get; } = isTrack;
        internal Node3D? BodyRoot { get; set; }
    }

    // Cap aggregate decoded data as well as the individual compressed blocks.
    private const int MaxSurfaceElements = 2_000_000;
    private int _surfaceElements;
    private readonly List<Solid> _solids = [];
    private Vector3? _lastPosition;

    internal int ActiveCount { get; private set; }
    internal int CreatedCount { get; private set; }

    internal int SurfaceCount { get; private set; }
    internal int SurfaceTriangleCount { get; private set; }

    internal void Add(ArrayMesh mesh, int triangles, bool isTrack = false) =>
        _solids.Add(new Solid(mesh.GetAabb(), mesh, null, triangles, isTrack));

    internal void Add(SceneActor actor, bool isTrack = false)
    {
        // With two pairs the second is the simplified hull (e.g. street stair ramps).
        CollisionSurface surface = actor.ReadCollisionSurface(actor.CollisionSurfaceCount - 1);
        _surfaceElements += surface.Positions.Count + surface.Triangles.Count;
        if (_surfaceElements > MaxSurfaceElements)
            throw new UnsupportedFormatException("Too many town collision vertices and triangles.");
        // Some surfaces extend well beyond the render mesh and the actor header.
        Vector3 first = RoomGeometry.PositionMeters(surface.Positions[0]);
        var bounds = new Aabb(first, Vector3.Zero);
        foreach (var position in surface.Positions)
            bounds = bounds.Expand(RoomGeometry.PositionMeters(position));
        _solids.Add(new Solid(bounds, null, surface, surface.Triangles.Count, isTrack));
        SurfaceCount++;
        SurfaceTriangleCount += surface.Triangles.Count;
    }

    /// <summary>Forgets a town that could not be built. Its bodies go with its nodes.</summary>
    internal void Clear()
    {
        _solids.Clear();
        _lastPosition = null;
        _surfaceElements = ActiveCount = CreatedCount = SurfaceCount = SurfaceTriangleCount = 0;
    }

    internal void Update(Node3D parent, Vector3 position)
    {
        // At walking speed even a full step between scans leaves 12 m
        // of coverage. A wider exit margin avoids churn at the boundary.
        if (_lastPosition is { } last && last.DistanceSquaredTo(position) < 4 * 4) return;
        _lastPosition = position;
        foreach (Solid solid in _solids)
        {
            if (solid.BodyRoot is { } root)
            {
                if (solid.Bounds.Grow(24).HasPoint(position)) continue;
                root.QueueFree();
                solid.BodyRoot = null;
                ActiveCount--;
            }
            else if (solid.Bounds.Grow(16).HasPoint(position))
            {
                var bodyRoot = new Node3D();
                if (solid.IsTrack) bodyRoot.SetMeta(RoomGeometry.TrackMeta, true);
                parent.AddChild(bodyRoot);
                if (solid.Surface is { } surface) RoomGeometry.AddCollision(bodyRoot, surface);
                else if (RoomGeometry.AddCollision(bodyRoot, solid.Mesh!) != solid.Triangles)
                    throw new InvalidOperationException("Town collision triangle count differs from the mesh.");
                solid.BodyRoot = bodyRoot;
                ActiveCount++;
                CreatedCount++;
            }
        }
    }
}
