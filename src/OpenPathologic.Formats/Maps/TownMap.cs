using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace OpenPathologic.Formats.Maps;

/// <summary>A place drawn on the town map: its number in <c>map.txt</c> and the pixels that enclose it, both ends included.</summary>
public sealed record MapPlace(int Id, int Left, int Top, int Right, int Bottom);

/// <summary>The map of the town (<c>city.map</c>): its districts as convex polygons in the scene, and which building each pixel of its picture belongs to.</summary>
public sealed class TownMap
{
    /// <summary>Largest file accepted, stored or inflated. The observed one is 39 KB and inflates to 401 KB.</summary>
    public const int MaxSize = 16 * 1024 * 1024;

    private const int MaxCount = 4096, MaxPicture = 8192;
    private readonly short[] _ids;
    private readonly Vector2 _center;
    private readonly float _scale;

    private TownMap(IReadOnlyList<IReadOnlyList<IReadOnlyList<Vector2>>> districts, int width, int height, string picture, short[] ids,
        Vector2 center, float scale, IReadOnlyList<MapPlace> places)
    {
        (Districts, Width, Height, Picture, _ids, _center, _scale, Places) = (districts, width, height, picture, ids, center, scale, places);
    }

    /// <summary>By stored order: the convex polygons of each district, as original scene X and Z.</summary>
    public IReadOnlyList<IReadOnlyList<IReadOnlyList<Vector2>>> Districts { get; }

    /// <summary>Pixels of the picture.</summary>
    public int Width { get; }

    /// <summary>Pixels of the picture.</summary>
    public int Height { get; }

    /// <summary>Name of the picture's texture.</summary>
    public string Picture { get; }

    /// <summary>The buildings and places with a name.</summary>
    public IReadOnlyList<MapPlace> Places { get; }

    /// <summary>The pixel of the picture where a point of the scene lies. North, the larger Z, is up.</summary>
    public Vector2 ToPicture(float x, float z) => new((x - _center.X) * _scale + Width / 2f, (_center.Y - z) * _scale + Height / 2f);

    /// <summary>The scene X and Z under a pixel of the picture.</summary>
    public Vector2 ToScene(Vector2 pixel) => new((pixel.X - Width / 2f) / _scale + _center.X, _center.Y - (pixel.Y - Height / 2f) / _scale);

    /// <summary>The place drawn at a pixel, or -1.</summary>
    public int PlaceAt(int x, int y) => x < 0 || y < 0 || x >= Width || y >= Height ? -1 : _ids[y * Width + x];

    /// <summary>The zero-based district that covers a point of the scene, or -1.</summary>
    public int DistrictAt(float x, float z)
    {
        for (int i = 0; i < Districts.Count; i++)
            foreach (IReadOnlyList<Vector2> polygon in Districts[i])
                if (Covers(polygon, x, z)) return i;
        return -1;
    }

    // Convex: the point is on the same side of every edge.
    private static bool Covers(IReadOnlyList<Vector2> polygon, float x, float z)
    {
        bool hasLeft = false, hasRight = false;
        for (int i = 0; i < polygon.Count; i++)
        {
            Vector2 from = polygon[i], to = polygon[(i + 1) % polygon.Count];
            float side = (to.X - from.X) * (z - from.Y) - (to.Y - from.Y) * (x - from.X);
            hasLeft |= side > 0;
            hasRight |= side < 0;
        }
        return hasLeft != hasRight;
    }

    /// <summary>Parses a whole file. Throws <see cref="MalformedDataException"/> for truncated or inconsistent data and
    /// <see cref="UnsupportedFormatException"/> for sizes far from the observed ones.</summary>
    public static TownMap Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > MaxSize) throw new UnsupportedFormatException("Town map is too large.");
        var reader = new Reader(bytes);
        var districts = new IReadOnlyList<IReadOnlyList<Vector2>>[reader.Count(MaxCount, 4)];
        for (int i = 0; i < districts.Length; i++)
        {
            var polygons = new IReadOnlyList<Vector2>[reader.Count(MaxCount, 4)];
            for (int j = 0; j < polygons.Length; j++)
            {
                var points = new Vector2[reader.Count(MaxCount, 20)];
                for (int k = 0; k < points.Length; k++) points[k] = new Vector2(reader.Single(), reader.Single());
                // One line per side, which the points already give.
                reader.Take(points.Length * 12);
                polygons[j] = Array.AsReadOnly(points);
            }
            districts[i] = Array.AsReadOnly(polygons);
        }
        int stored = reader.Int();
        if (stored != reader.Length) throw new MalformedDataException("Wrong size of the map's picture data.");
        return Buildings(Inflate(reader.Take(stored)), Array.AsReadOnly(districts));
    }

    private static TownMap Buildings(byte[] bytes, IReadOnlyList<IReadOnlyList<IReadOnlyList<Vector2>>> districts)
    {
        var reader = new Reader(bytes);
        int width = reader.Int(), height = reader.Int();
        string picture = Encoding.ASCII.GetString(reader.Take(reader.Take(1)[0]));
        int cell = reader.Int();
        if (width is <= 0 or > MaxPicture || height is <= 0 or > MaxPicture || cell is <= 0 or > 256 || width % cell != 0 || height % cell != 0)
            throw new UnsupportedFormatException("Unexpected map picture size.");
        var ids = new short[width * height];
        for (int top = 0; top < height; top += cell)
            for (int left = 0; left < width; left += cell)
            {
                byte whole = reader.Take(1)[0];
                if (whole > 1) throw new UnsupportedFormatException("Unknown kind of map cell.");
                ReadOnlySpan<byte> values = reader.Take(whole == 1 ? 2 : cell * cell * 2);
                for (int row = 0; row < cell; row++)
                    for (int column = 0; column < cell; column++)
                        ids[(top + row) * width + left + column] = BinaryPrimitives.ReadInt16LittleEndian(whole == 1 ? values : values[((row * cell + column) * 2)..]);
            }
        var center = new Vector2(reader.Single(), reader.Single());
        float scale = reader.Single();
        if (scale <= 0) throw new MalformedDataException("The map has no scale.");
        var places = new MapPlace[reader.Count(MaxCount, 20)];
        for (int i = 0; i < places.Length; i++) places[i] = new MapPlace(reader.Int(), reader.Int(), reader.Int(), reader.Int(), reader.Int());
        if (reader.Length != 0) throw new MalformedDataException("Unexpected bytes after the map.");
        return new TownMap(districts, width, height, picture, ids, center, scale, Array.AsReadOnly(places));
    }

    private static byte[] Inflate(ReadOnlySpan<byte> bytes)
    {
        using var input = new MemoryStream(bytes.ToArray(), writable: false);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        try
        {
            int count;
            while ((count = zlib.Read(buffer)) > 0)
            {
                if (output.Length + count > MaxSize) throw new UnsupportedFormatException("Inflated map exceeds the size limit.");
                output.Write(buffer, 0, count);
            }
        }
        catch (InvalidDataException error)
        {
            throw new MalformedDataException("Damaged map picture data.", innerException: error);
        }
        return output.ToArray();
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> _remaining = bytes;

        internal readonly int Length => _remaining.Length;

        internal ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _remaining.Length) throw new MalformedDataException("Truncated town map.");
            ReadOnlySpan<byte> taken = _remaining[..count];
            _remaining = _remaining[count..];
            return taken;
        }

        internal int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));

        internal float Single()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            return float.IsFinite(value) ? value : throw new MalformedDataException("The map has a number that is not finite.");
        }

        internal int Count(int limit, int size)
        {
            int count = Int();
            if (count < 0 || count > _remaining.Length / size) throw new MalformedDataException("Truncated town map.");
            return count <= limit ? count : throw new UnsupportedFormatException("Too many parts in the town map.");
        }
    }
}
