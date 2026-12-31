using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Scenes;

/// <summary>Oriented box axes, suspected hinge and two signed travel limits in scene coordinates.</summary>
public sealed record SceneDoor(Vector3 FirstAxis, Vector3 SecondAxis, Vector3 ThirdAxis,
    Vector3 Pivot, Vector3 HingeAxis, Vector3 FaceDirection, float FirstAngleRadians, float SecondAngleRadians);

/// <summary>Light header shared by all positions. The inferred quadratic falloff and range use file distances.</summary>
public sealed record SceneLight(uint PackedColor, float Attenuation, float Cutoff, float Range, uint BlockId);

/// <summary>One `corona.tex` extra of a light record: a positive scalar (10 to 75 in the surveyed scenes) and a position,
/// both in file units. Reading the scalar as the sprite radius is a hypothesis.</summary>
public sealed record SceneLightCorona(float Size, Vector3 Position);

/// <summary>Planar bounds for types 7 and 15. The XZ fit is verified only for type 7.</summary>
public sealed record ScenePlanarBounds(Vector2 Center, Vector2 FirstAxis, Vector2 SecondAxis, Vector2 HalfExtents);

/// <summary>Stored type-5 head fields. Their use for animated poses remains open.</summary>
/// <param name="Affine">Confirmed row-vector affine layout with translation in the last row.</param>
/// <param name="Scale">Confirmed positive scalar, interpreted as uniform local scale.</param>
/// <param name="Bone">Type 17 only: the word after the scale, read as the index of the bone that carries the head.</param>
public sealed record SceneHeadTransform(Matrix4x4 Affine, float Scale, int? Bone = null);

/// <summary>Placement fields of one actor in the original coordinate system.</summary>
/// <param name="RecordType">Stored binary discriminator.</param>
/// <param name="Center">Bounds center, type-11 reference point or aggregate light position.
/// Unused (zero) for characters, planar bounds and sampled records (4, 5, 7, 15, 16, 17).</param>
/// <param name="GeometryName">Stored geometry key, absent for lights and types 11 and 20.</param>
/// <param name="HalfExtents">Three-dimensional half extents in box-axis order, when present.</param>
/// <param name="ThirdVector">Type-zero triple at +28, of unknown purpose.</param>
/// <param name="DoorTransform">Stored row-vector matrix for a door. Static meshes have no such field.</param>
/// <param name="LightPositions">One entry per light, excluding the aggregate of a group.</param>
public sealed record SceneActor(uint RecordType, Vector3 Center, string? GeometryName, Vector3? HalfExtents,
    Vector3? ThirdVector, Matrix4x4? DoorTransform, IReadOnlyList<Vector3> LightPositions)
{
    // Keep the framed payloads compressed. Placement-only callers need neither the
    // triangle buffers nor validation of the contents of these optional blocks.
    internal byte[][] CollisionBlocks { get; init; } = [];

    /// <summary>Number of surface pairs in file order (zero to two).</summary>
    public int CollisionSurfaceCount => CollisionBlocks.Length;

    /// <summary>Decodes the geometry of one pair on demand. The spatial index is unused.</summary>
    public CollisionSurface ReadCollisionSurface(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, CollisionSurfaceCount);
        return CollisionSurfaceParser.ParseBlock(CollisionBlocks[index]);
    }

    /// <summary>Affine and scalar of types 5 and 17, absent on characters with an integrated head.</summary>
    public SceneHeadTransform? HeadTransform { get; init; }

    /// <summary>Additional placement fields for type 6.</summary>
    public SceneDoor? Door { get; init; }

    /// <summary>Shared lighting parameters for types 1 and 2.</summary>
    public SceneLight? Light { get; init; }

    /// <summary>Corona extras of a light record in file order. They are not additional light sources.</summary>
    public IReadOnlyList<SceneLightCorona> Coronas { get; init; } = [];

    /// <summary>Planar fields for types 7 and 15, without an inferred height.</summary>
    public ScenePlanarBounds? PlanarBounds { get; init; }

    /// <summary>Three box axes for type 8, in stored order.</summary>
    public IReadOnlyList<Vector3> BoxAxes { get; init; } = [];

    /// <summary>Last triple of the first sample in the leading track of types 16 and 17.</summary>
    public Vector3? FirstSamplePosition { get; init; }
}

/// <summary>Reads placement from the observed actor record variants. Compressed blocks are
/// length-checked. Types 0 and 20 retain surface geometry for on-demand decoding.
/// No geometry is transformed or resolved here.</summary>
public static class SceneActorParser
{
    private const int MaxLightCount = 4096;
    private const int MaxMovementCount = 2;
    private const int MaxPlaneCount = 256;
    private const int MaxTrackCount = 256;
    private const int MaxSampleCount = 65536;

    /// <summary>Reads a Level link from Actors.vfs. Its entire payload is one geometry key.</summary>
    public static string ParseLevelGeometryName(ReadOnlySpan<byte> bytes)
    {
        var reader = new Reader(bytes);
        string name = reader.ReadGeometryName();
        if (reader.RemainingSize != 0)
            throw new MalformedDataException("Unexpected bytes follow the level link.");
        return name;
    }

    /// <summary>Reads a Land record from Actors.vfs: one geometry key, then two length-prefixed
    /// compressed blocks that are framed and length-checked but not decoded.</summary>
    public static string ParseLandGeometryName(ReadOnlySpan<byte> bytes)
    {
        return ReadLand(bytes, out _);
    }

    /// <summary>Decodes the first surface block of the Land record, including the per-triangle material byte.</summary>
    public static CollisionSurface ParseLandSurface(ReadOnlySpan<byte> bytes)
    {
        ReadLand(bytes, out ReadOnlySpan<byte> surface);
        return CollisionSurfaceParser.Parse(surface);
    }

    private static string ReadLand(ReadOnlySpan<byte> bytes, out ReadOnlySpan<byte> surface)
    {
        var reader = new Reader(bytes);
        string name = reader.ReadGeometryName();
        surface = reader.ReadBlock();
        reader.ReadBlock();
        if (reader.RemainingSize != 0)
            throw new MalformedDataException("Unexpected bytes follow the land blocks.");
        return name;
    }

    /// <summary>Parses one complete binary actor entry, excluding XML and level links.</summary>
    /// <exception cref="MalformedDataException">Truncation, invalid fields or trailing bytes.</exception>
    /// <exception cref="UnsupportedFormatException">Unknown layout, excessive count or unsupported key.</exception>
    public static SceneActor Parse(ReadOnlySpan<byte> bytes)
    {
        var reader = new Reader(bytes);
        uint recordType = reader.ReadWord();
        SceneActor actor = recordType switch
        {
            0 => ReadStatic(ref reader),
            1 or 2 => ReadLights(ref reader, recordType),
            4 or 5 => ReadCharacter(ref reader, recordType),
            6 => ReadDoor(ref reader),
            7 or 15 => ReadPlanar(ref reader, recordType),
            8 => ReadBox(ref reader),
            11 => ReadVolume(ref reader),
            16 or 17 => ReadTracks(ref reader, recordType),
            20 => ReadSurface(ref reader),
            _ => throw new UnsupportedFormatException("Unsupported scene actor type.")
        };
        if (reader.RemainingSize != 0)
            throw new MalformedDataException("Unexpected bytes follow the actor record.");
        return actor;
    }

    private static SceneActor ReadStatic(ref Reader reader)
    {
        Vector3 center = reader.ReadVector();
        Vector3 halfExtents = reader.ReadHalfExtents();
        Vector3 thirdVector = reader.ReadVector();
        string geometryName = reader.ReadGeometryName();
        reader.ReadFlag(); // Independent of the presence of surface data. Meaning unknown.
        byte[][] blocks = [];
        if (!reader.ReadFlag())
        {
            byte[] first = reader.ReadSurfacePair();
            blocks = [first];
            uint tag = reader.ReadWord();
            if (tag == 0)
            {
                if (!reader.ReadFlag()) blocks = [first, reader.ReadSurfacePair()];
            }
            else if (tag != 5)
                throw new UnsupportedFormatException("Unsupported actor surface tag.");
        }
        return new SceneActor(0, center, geometryName, halfExtents, thirdVector, null, []) { CollisionBlocks = blocks };
    }

    private static SceneActor ReadLights(ref Reader reader, uint recordType)
    {
        uint color = reader.ReadWord();
        Vector3 center = reader.ReadVector();
        Vector3 parameters = reader.ReadLightParameters();
        var light = new SceneLight(color, parameters.X, parameters.Y, parameters.Z, reader.ReadWord());
        uint extraCount = reader.ReadWord();
        if (extraCount > reader.RemainingSize / 31)
            throw new MalformedDataException("Truncated light extras.");
        if (extraCount > MaxLightCount)
            throw new UnsupportedFormatException("Too many light extras.");
        var coronas = new SceneLightCorona[extraCount];
        for (int i = 0; i < coronas.Length; i++)
        {
            if (reader.ReadWord() != 0 || !reader.ReadLabel().SequenceEqual("corona.tex"u8))
                throw new UnsupportedFormatException("Unsupported light extra layout.");
            float size = reader.ReadPositive();
            coronas[i] = new SceneLightCorona(size, reader.ReadVector());
        }
        if (recordType == 1)
        {
            return new SceneActor(1, center, null, null, null, null, Array.AsReadOnly(new[] { center }))
            { Light = light, Coronas = Array.AsReadOnly(coronas) };
        }

        uint count = reader.ReadWord();
        if (count == 0 || count > reader.RemainingSize / 24)
            throw new MalformedDataException("Invalid light group count.");
        if (extraCount != 0 && extraCount != count)
            throw new UnsupportedFormatException("Unsupported light extra count.");
        if (count > MaxLightCount)
            throw new UnsupportedFormatException("Light group exceeds the supported size.");
        var positions = new Vector3[count];
        for (int i = 0; i < positions.Length; i++)
        {
            positions[i] = reader.ReadVector();
            // Every plain group repeats its header parameters for each member.
            if (reader.ReadLightParameters() != parameters)
                throw new UnsupportedFormatException("Different falloff within a light group is unsupported.");
        }
        return new SceneActor(2, center, null, null, null, null, Array.AsReadOnly(positions))
        { Light = light, Coronas = Array.AsReadOnly(coronas) };
    }

    private static SceneActor ReadCharacter(ref Reader reader, uint recordType)
    {
        // Placement is supplied by the ISC Location. The two positive scalars and
        // the type-5 affine matrix do not identify a scene point.
        reader.ReadPositive();
        reader.ReadPositive();
        bool flag = reader.ReadFlag();
        string geometryName = reader.ReadGeometryName();
        uint count = reader.ReadWord();
        SceneHeadTransform? head = null;
        if (recordType == 5)
        {
            if (flag || count != 0)
                throw new UnsupportedFormatException("Unsupported type-5 character header.");
            head = new SceneHeadTransform(reader.ReadAffineMatrix(), reader.ReadPositive());
        }
        else
        {
            if (count > MaxMovementCount)
                throw new UnsupportedFormatException("Unsupported character movement count.");
            for (int i = 0; i < count; i++)
            {
                if (!reader.ReadLabel().SequenceEqual(i == 0 ? "walk"u8 : "run"u8))
                    throw new UnsupportedFormatException("Unsupported character movement.");
                reader.ReadPositive();
            }
        }
        return new SceneActor(recordType, default, geometryName, null, null, null, []) { HeadTransform = head };
    }

    private static SceneActor ReadPlanar(ref Reader reader, uint recordType)
    {
        if (recordType == 15) reader.ReadFlag();
        string geometryName = reader.ReadGeometryName();
        var center = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var first = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        var second = new Vector2(reader.ReadSingle(), reader.ReadSingle());
        if (MathF.Abs(first.LengthSquared() - 1) > 0.001f || second != new Vector2(-first.Y, first.X))
            throw new UnsupportedFormatException("Unsupported planar actor axes.");
        var halfExtents = new Vector2(reader.ReadPositive(), reader.ReadPositive());
        return new SceneActor(recordType, default, geometryName, null, null, null, [])
        {
            PlanarBounds = new ScenePlanarBounds(center, first, second, halfExtents)
        };
    }

    private static SceneActor ReadBox(ref Reader reader)
    {
        Vector3 center = reader.ReadVector();
        Vector3[] axes = [reader.ReadVector(), reader.ReadVector(), reader.ReadVector()];
        for (int i = 0; i < axes.Length; i++)
        {
            if (MathF.Abs(axes[i].LengthSquared() - 1) > 0.001f)
                throw new UnsupportedFormatException("Expected a unit actor box axis.");
            for (int j = 0; j < i; j++)
                if (MathF.Abs(Vector3.Dot(axes[i], axes[j])) > 0.001f)
                    throw new UnsupportedFormatException("Expected perpendicular actor box axes.");
        }
        Vector3 halfExtents = reader.ReadHalfExtents();
        return new SceneActor(8, center, reader.ReadGeometryName(), halfExtents, null, null, [])
        {
            BoxAxes = Array.AsReadOnly(axes)
        };
    }

    private static SceneActor ReadVolume(ref Reader reader)
    {
        Vector3 center = reader.ReadVector();
        reader.ReadPositive();
        uint count = reader.ReadWord();
        if (count == 0 || count > reader.RemainingSize / 16)
            throw new MalformedDataException("Invalid actor plane count.");
        if (count > MaxPlaneCount)
            throw new UnsupportedFormatException("Too many actor planes.");
        for (int i = 0; i < count; i++)
        {
            if (MathF.Abs(reader.ReadVector().LengthSquared() - 1) > 0.001f)
                throw new UnsupportedFormatException("Expected a unit actor plane normal.");
            reader.ReadSingle();
        }
        return new SceneActor(11, center, null, null, null, null, []);
    }

    private static SceneActor ReadTracks(ref Reader reader, uint recordType)
    {
        string geometryName = reader.ReadGeometryName();
        uint count = reader.ReadWord();
        SceneHeadTransform? head = null;
        if (recordType == 17)
        {
            Matrix4x4 affine = reader.ReadAffineMatrix();
            float scale = reader.ReadPositive();
            uint bone = reader.ReadWord();
            // Kept only when it can be a bone. Placement does not depend on it.
            head = new SceneHeadTransform(affine, scale, bone < count ? (int)bone : null);
        }
        if (count == 0 || count > reader.RemainingSize / 4)
            throw new MalformedDataException("Invalid actor track count.");
        if (count > MaxTrackCount)
            throw new UnsupportedFormatException("Too many actor tracks.");

        // One leading track and a separate triple precede the counted tracks.
        // Keep the first translation, without assuming playback or bone semantics.
        var leading = new Reader(reader.ReadTrack());
        leading.Take(20);
        Vector3 firstPosition = leading.ReadVector();
        reader.ReadVector();
        for (int i = 0; i < count; i++) reader.ReadTrack();
        return new SceneActor(recordType, default, geometryName, null, null, null, []) { FirstSamplePosition = firstPosition, HeadTransform = head };
    }

    private static SceneActor ReadSurface(ref Reader reader)
    {
        Vector3 center = reader.ReadVector();
        Vector3 halfExtents = reader.ReadHalfExtents();
        return new SceneActor(20, center, null, halfExtents, null, null, [])
        {
            CollisionBlocks = [reader.ReadSurfacePair()]
        };
    }

    private static SceneActor ReadDoor(ref Reader reader)
    {
        Vector3 center = reader.ReadVector();
        Vector3 first = reader.ReadVector();
        Vector3 second = reader.ReadVector();
        Vector3 third = reader.ReadVector();
        Vector3 halfExtents = reader.ReadHalfExtents();
        Matrix4x4 matrix = reader.ReadAffineMatrix();
        var door = new SceneDoor(first, second, third, reader.ReadVector(), reader.ReadVector(),
            reader.ReadVector(), reader.ReadSingle(), reader.ReadSingle());
        return new SceneActor(6, center, reader.ReadGeometryName(), halfExtents, null, matrix, []) { Door = door };
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _remaining = bytes;

        public readonly int RemainingSize => _remaining.Length;

        public ReadOnlySpan<byte> Take(int size)
        {
            if (size > RemainingSize)
                throw new MalformedDataException("Truncated scene actor record.");
            ReadOnlySpan<byte> result = _remaining[..size];
            _remaining = _remaining[size..];
            return result;
        }

        public uint ReadWord() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        public float ReadSingle()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            if (!float.IsFinite(value))
                throw new MalformedDataException("Non-finite actor placement component.");
            return value;
        }

        public Vector3 ReadVector() => new(ReadSingle(), ReadSingle(), ReadSingle());

        public float ReadPositive()
        {
            float value = ReadSingle();
            return value > 0 ? value : throw new MalformedDataException("Expected a positive actor field.");
        }

        public Matrix4x4 ReadAffineMatrix()
        {
            var matrix = new Matrix4x4(
                ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle(),
                ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle(),
                ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle(),
                ReadSingle(), ReadSingle(), ReadSingle(), ReadSingle());
            if (matrix.M14 != 0 || matrix.M24 != 0 || matrix.M34 != 0 || matrix.M44 != 1)
                throw new UnsupportedFormatException("Expected an affine actor transform.");
            return matrix;
        }

        public Vector3 ReadLightParameters()
        {
            Vector3 parameters = ReadVector();
            if (parameters.X <= 0 || parameters.Y <= 0 || parameters.Y >= 1 || parameters.Z <= 0)
                throw new MalformedDataException("Invalid light falloff or range.");
            return parameters;
        }

        public Vector3 ReadHalfExtents()
        {
            Vector3 value = ReadVector();
            if (value.X <= 0 || value.Y <= 0 || value.Z <= 0)
                throw new MalformedDataException("Actor half extents must be positive.");
            return value;
        }

        public bool ReadFlag() => Take(1)[0] switch
        {
            0 => false,
            1 => true,
            _ => throw new UnsupportedFormatException("Unsupported actor flag.")
        };

        public ReadOnlySpan<byte> ReadLabel() => Take(Take(1)[0]);

        public ReadOnlySpan<byte> ReadTrack()
        {
            uint samples = ReadWord();
            if (samples == 0 || samples > RemainingSize / 32)
                throw new MalformedDataException("Invalid actor sample count.");
            if (samples > MaxSampleCount)
                throw new UnsupportedFormatException("Too many actor samples.");
            return Take((int)samples * 32);
        }

        public string ReadGeometryName()
        {
            ReadOnlySpan<byte> name = ReadLabel();
            if (name.IsEmpty || name.ContainsAnyExceptInRange((byte)32, (byte)126))
                throw new MalformedDataException("Invalid actor geometry name.");
            // One verified key lacks a suffix. Never derive a filename from the actor name.
            string geometryName = Encoding.ASCII.GetString(name);
            if (geometryName is "." or ".." || geometryName.AsSpan().ContainsAny('/', '\\', ':'))
                throw new UnsupportedFormatException("Expected a plain actor geometry key.");
            return geometryName;
        }

        public byte[] ReadSurfacePair()
        {
            ReadOnlySpan<byte> geometry = ReadBlock();
            ReadBlock(); // Spatial index. Consumers can build their own from the geometry.
            if (geometry.Length > CollisionSurfaceParser.MaxSize)
                throw new UnsupportedFormatException("Compressed surface exceeds the size limit.");
            return geometry.ToArray();
        }

        public ReadOnlySpan<byte> ReadBlock()
        {
            uint size = ReadWord();
            if (size == 0 || size > RemainingSize)
                throw new MalformedDataException("Invalid actor block size.");
            return Take((int)size);
        }
    }
}
