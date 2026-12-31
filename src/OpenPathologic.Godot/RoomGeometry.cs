using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Godot;

internal static class RoomGeometry
{
    internal const uint LevelLayer = 1;
    internal const uint ObjectLayer = 4;
    internal const uint DoorLayer = 8;
    /// <summary>What stops the player's feet and no ray: people, and the edge of the pool.</summary>
    internal const uint PlayerOnlyLayer = 32;
    internal const uint SolidLayers = LevelLayer | ObjectLayer | DoorLayer;
    // Set on the node holding a railway track segment's collision. The track is climbed with a taller step (RoomPlayer).
    internal const string TrackMeta = "rail_track";

    // Reflect Z once for everything. Y remains up and file +Z becomes Godot forward.
    // Reflection makes the original cross product oppose the converted normal,
    // giving Godot's clockwise front faces without swapping triangle indices.
    internal static Vector3 ConvertVector(System.Numerics.Vector3 value) => new(value.X, value.Y, -value.Z);

    // ENG-12b: 208.8 units for a door, 52.4 for a stool. Only positions have length.
    internal const float UnitsPerMeter = 100f;

    internal static Vector3 PositionMeters(System.Numerics.Vector3 value) => ConvertVector(value) / UnitsPerMeter;

    internal static Transform3D DoorTransform(System.Numerics.Matrix4x4 matrix)
    {
        // File rows are images of unit vectors. Reflect both input and output Z.
        var basis = new Basis(
            ConvertVector(new(matrix.M11, matrix.M12, matrix.M13)),
            ConvertVector(new(matrix.M21, matrix.M22, matrix.M23)),
            -ConvertVector(new(matrix.M31, matrix.M32, matrix.M33)));
        return new Transform3D(basis, PositionMeters(matrix.Translation));
    }

    internal static Transform3D? CameraTransform(ScenePoint point)
    {
        Vector3 direction = ConvertVector(point.Direction).Normalized();
        if (!direction.IsNormalized() || direction.Cross(Vector3.Up).IsZeroApprox()) return null;
        return new Transform3D(Basis.LookingAt(direction, Vector3.Up), PositionMeters(point.Position));
    }

    internal static int AddCollision(Node3D parent, ArrayMesh mesh, bool isLevel = false)
    {
        Vector3[] faces = mesh.GetFaces();
        if (faces.Length == 0 || faces.Length % 3 != 0)
            throw new UnsupportedFormatException("Expected triangle faces for room collision.");
        AddCollision(parent, faces, isLevel);
        return faces.Length / 3;
    }

    internal static void AddCollision(Node3D parent, CollisionSurface surface)
    {
        var faces = new Vector3[surface.Triangles.Count * 3];
        int index = 0;
        foreach (CollisionTriangle triangle in surface.Triangles)
        {
            faces[index++] = PositionMeters(surface.Positions[triangle.A]);
            faces[index++] = PositionMeters(surface.Positions[triangle.B]);
            faces[index++] = PositionMeters(surface.Positions[triangle.C]);
        }
        AddCollision(parent, faces, isLevel: false);
    }

    private static void AddCollision(Node3D parent, Vector3[] faces, bool isLevel)
    {
        var shape = new ConcavePolygonShape3D { BackfaceCollision = true };
        shape.SetFaces(faces);
        var body = new StaticBody3D { CollisionLayer = isLevel ? LevelLayer : ObjectLayer };
        body.AddChild(new CollisionShape3D { Shape = shape });
        parent.AddChild(body);
    }

    /// <summary>One surface in Godot's terms. Without normals or texture coordinates the list is empty.</summary>
    internal readonly record struct SurfaceArrays(Vector3[] Vertices, Vector3[] Normals, Vector2[] UVs, int[] Indices);

    internal static void AddSurface(ArrayMesh mesh, MeshGroup group, StandardMaterial3D material) =>
        AddSurface(mesh, group.Positions, group.Normals, group.UVs, group.Indices, material);

    internal static void AddSurface(ArrayMesh mesh, IReadOnlyList<System.Numerics.Vector3> positions,
        IReadOnlyList<System.Numerics.Vector3> normals, IReadOnlyList<System.Numerics.Vector2> uvs,
        IReadOnlyList<ushort> indices, StandardMaterial3D material) => AddSurface(mesh, ConvertSurface(positions, normals, uvs, indices), material);

    /// <summary>Converts a surface without touching the engine, so any thread can do it.</summary>
    internal static SurfaceArrays ConvertSurface(IReadOnlyList<System.Numerics.Vector3> positions, IReadOnlyList<System.Numerics.Vector3> normals,
        IReadOnlyList<System.Numerics.Vector2> uvs, IReadOnlyList<ushort> indices)
    {
        // Each group has its own ushort index space, including the expanded level triangles.
        if (positions.Count > StaticMeshParser.MaxVertexCount)
            throw new UnsupportedFormatException("Too many vertices for one surface.");
        return new SurfaceArrays([.. positions.Select(PositionMeters)], [.. normals.Select(ConvertVector)],
            [.. uvs.Select(uv => new Vector2(float.IsFinite(uv.X) ? uv.X : 0, float.IsFinite(uv.Y) ? uv.Y : 0))], [.. indices.Select(index => (int)index)]);
    }

    /// <summary>The same surface with each vertex once: the files repeat many with the same place, normal and texture coordinates. Only exact
    /// copies are joined and the triangles keep their order, so it draws the same. Without touching the engine, so any thread can do it.</summary>
    internal static SurfaceArrays JoinCopies(SurfaceArrays source)
    {
        (Vector3[] vertices, Vector3[] normals, Vector2[] uvs, int[] indices) = source;
        if (vertices.Length == 0) return source;
        // Open addressing, at most half full, without an entry object for each of the five million vertices of the town.
        int mask = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)vertices.Length * 2) - 1, count = 0;
        int[] slots = new int[mask + 1], kept = new int[vertices.Length], places = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            int slot = Hash(i) & mask;
            while (slots[slot] != 0 && !IsCopy(kept[slots[slot] - 1], i)) slot = (slot + 1) & mask;
            if (slots[slot] == 0)
            {
                kept[count++] = i;
                slots[slot] = count;
            }
            places[i] = slots[slot] - 1;
        }
        if (count == vertices.Length) return source;
        ReadOnlySpan<int> first = kept.AsSpan(0, count);
        return new SurfaceArrays(Pick(vertices, first), Pick(normals, first), Pick(uvs, first), Array.ConvertAll(indices, index => places[index]));

        // By bits: zero and minus zero are not the same normal to the packer of the engine.
        int Hash(int i)
        {
            uint hash = Mix(Mix(Mix(17, vertices[i].X), vertices[i].Y), vertices[i].Z);
            if (normals.Length > 0) hash = Mix(Mix(Mix(hash, normals[i].X), normals[i].Y), normals[i].Z);
            if (uvs.Length > 0) hash = Mix(Mix(hash, uvs[i].X), uvs[i].Y);
            return (int)(hash ^ (hash >> 15));
        }

        bool IsCopy(int a, int b) => IsSame(vertices[a].X, vertices[b].X) && IsSame(vertices[a].Y, vertices[b].Y) && IsSame(vertices[a].Z, vertices[b].Z) &&
            (normals.Length == 0 || IsSame(normals[a].X, normals[b].X) && IsSame(normals[a].Y, normals[b].Y) && IsSame(normals[a].Z, normals[b].Z)) &&
            (uvs.Length == 0 || IsSame(uvs[a].X, uvs[b].X) && IsSame(uvs[a].Y, uvs[b].Y));

        static uint Mix(uint hash, float value) => (System.Numerics.BitOperations.RotateLeft(hash, 5) ^ BitConverter.SingleToUInt32Bits(value)) * 0x9E3779B1;
        static bool IsSame(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);
        static T[] Pick<T>(T[] all, ReadOnlySpan<int> places)
        {
            if (all.Length == 0) return all;
            var picked = new T[places.Length];
            for (int i = 0; i < picked.Length; i++) picked[i] = all[places[i]];
            return picked;
        }
    }

    /// <summary>Adds a surface from Godot's own arrays. By default GodotSharp 4.8 makes the empty blend shapes and levels of detail itself and does
    /// not keep them alive: a collection that another thread brings on could free them while the engine read them, and the game crashed
    /// (ENG-134).</summary>
    internal static void AddTriangles(ArrayMesh mesh, global::Godot.Collections.Array arrays)
    {
        var blendShapes = new global::Godot.Collections.Array<global::Godot.Collections.Array>();
        var levels = new global::Godot.Collections.Dictionary();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays, blendShapes, levels);
        GC.KeepAlive(blendShapes);
        GC.KeepAlive(levels);
    }

    internal static void AddSurface(ArrayMesh mesh, SurfaceArrays source, StandardMaterial3D material)
    {
        using var arrays = new global::Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = source.Vertices;
        if (source.Normals.Length > 0) arrays[(int)Mesh.ArrayType.Normal] = source.Normals;
        if (source.UVs.Length > 0) arrays[(int)Mesh.ArrayType.TexUV] = source.UVs;
        arrays[(int)Mesh.ArrayType.Index] = source.Indices;
        int surface = mesh.GetSurfaceCount();
        AddTriangles(mesh, arrays);
        if (mesh.GetSurfaceCount() != surface + 1)
            throw new UnsupportedFormatException("Godot rejected the mesh surface.");
        mesh.SurfaceSetMaterial(surface, material);
    }
}
