using Godot;

namespace OpenPathologic.Godot;

/// <summary>Cuts the cards of a plant close to its leaves, so the graphics card works less on what the picture leaves empty (ENG-155). Only
/// what no size of the picture shows goes; what stays keeps its place in the picture and in the world. Any thread can use it.</summary>
internal sealed class PlantOutline
{
    // More corners fit the leaves better, but their triangles cost more than what they save (measured with 4, 5, 6 and 8).
    private const int MaxCorners = 4;
    // A card that would lose less than this stays as it is.
    private const float MinSaving = 0.1f;
    private const float Tolerance = 1e-4f;
    // How finely the small sizes of the picture are looked at, in parts of a texel.
    private const int MaxParts = 8;

    private readonly record struct Level(int Width, int Height, bool[] Shows, float[] Alpha);

    private readonly List<Level> _levels = [];
    private readonly float _cutoff;

    /// <summary>Reads how opaque each size of the picture is. <paramref name="cutoff"/> is the least that shows.</summary>
    internal PlantOutline(Image picture, float cutoff)
    {
        _cutoff = cutoff;
        using var image = (Image)picture.Duplicate();
        if (image.IsCompressed() && image.Decompress() != Error.Ok) return;
        image.Convert(Image.Format.Rgba8);
        byte[] data = image.GetData();
        for (int i = 0; i <= image.GetMipmapCount(); i++)
        {
            int width = Math.Max(1, image.GetWidth() >> i), height = Math.Max(1, image.GetHeight() >> i), start = (int)image.GetMipmapOffset(i);
            var alpha = new float[width * height];
            for (int texel = 0; texel < alpha.Length; texel++) alpha[texel] = data[start + texel * 4 + 3] / 255f;
            _levels.Add(new Level(width, height, [.. alpha.Select(each => each >= cutoff)], alpha));
        }
    }

    /// <summary>The same surface with its cards cut. Cards it cannot follow stay whole.</summary>
    internal RoomGeometry.SurfaceArrays Cut(RoomGeometry.SurfaceArrays source)
    {
        if (_levels.Count == 0 || source.Normals.Length != 0 || source.UVs.Length != source.Vertices.Length) return source;
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        var indices = new List<int>();
        for (int i = 0; i + 2 < source.Indices.Length; i += 3)
        {
            var card = new Card(source, i);
            if (card.HasPair) i += 3;
            Vector2[] corners = card.IsFlat ? Outline(card.Corners) : [];
            if (corners.Length == 0)
            {
                // Two triangles at most, as they came.
                foreach (int index in source.Indices.AsSpan((card.HasPair ? i - 3 : i)..(i + 3)))
                {
                    indices.Add(vertices.Count);
                    vertices.Add(source.Vertices[index]);
                    uvs.Add(source.UVs[index]);
                }
                continue;
            }
            int first = vertices.Count;
            foreach (Vector2 corner in corners)
            {
                vertices.Add(card.Place(corner));
                uvs.Add(corner);
            }
            for (int corner = 2; corner < corners.Length; corner++)
                indices.AddRange(card.IsMirrored ? [first, first + corner, first + corner - 1] : [first, first + corner - 1, first + corner]);
        }
        return new RoomGeometry.SurfaceArrays([.. vertices], [], [.. uvs], [.. indices]);
    }

    // The corners in the picture of what shows of a card, or none to leave it whole.
    private Vector2[] Outline(Vector2[] card)
    {
        var seen = new List<Vector2>();
        foreach (Level level in _levels) Look(level, card, seen);
        if (seen.Count < 3) return [];
        List<Vector2> outline = Clip([.. Geometry2D.ConvexHull([.. seen]).SkipLast(1)], card);
        Simplify(outline, card);
        return outline.Count >= 3 && Area(outline) <= (1 - MinSaving) * Area(card) ? [.. outline] : [];
    }

    // Adds the places of the card where this size of the picture shows something. Of each row only the two ends matter.
    private void Look(Level level, Vector2[] card, List<Vector2> seen)
    {
        var size = new Vector2(level.Width, level.Height);
        // In texels, with the middle of the first one at zero.
        Vector2[] place = [.. card.Select(corner => corner * size - Vector2.One / 2)];
        Vector2 low = place.Aggregate((a, b) => a.Min(b)), high = place.Aggregate((a, b) => a.Max(b));
        int parts = Math.Clamp(_levels[0].Width / level.Width, 1, MaxParts);
        float step = 1f / parts;
        int left = Mathf.FloorToInt(low.X) * parts, right = Mathf.CeilToInt(high.X) * parts;
        for (int row = Mathf.FloorToInt(low.Y) * parts; row < Mathf.CeilToInt(high.Y) * parts; row++)
        {
            int from = left;
            while (from < right && !Shows(from, row)) from++;
            if (from == right) continue;
            int to = right - 1;
            while (to > from && !Shows(to, row)) to--;
            foreach (int column in (int[])[from, to + 1])
                foreach (int line in (int[])[row, row + 1])
                    seen.Add((new Vector2(column, line) * step + Vector2.One / 2) / size);
        }

        // Whether anything shows in one part of the square between four texels: between them the picture never goes past its corners.
        bool Shows(int column, int row)
        {
            int x = Mathf.FloorToInt(column * step), y = Mathf.FloorToInt(row * step);
            int x0 = Mathf.PosMod(x, level.Width), x1 = Mathf.PosMod(x + 1, level.Width);
            int y0 = Mathf.PosMod(y, level.Height) * level.Width, y1 = Mathf.PosMod(y + 1, level.Height) * level.Width;
            if (!(level.Shows[y0 + x0] || level.Shows[y0 + x1] || level.Shows[y1 + x0] || level.Shows[y1 + x1])) return false;
            var corner = new Vector2(column, row) * step;
            if (parts > 1)
            {
                Vector2 near = corner - new Vector2(x, y);
                float most = 0;
                for (int i = 0; i < 4; i++)
                {
                    float across = near.X + (i & 1) * step, down = near.Y + (i >> 1) * step;
                    most = Math.Max(most, Mathf.Lerp(Mathf.Lerp(level.Alpha[y0 + x0], level.Alpha[y0 + x1], across),
                        Mathf.Lerp(level.Alpha[y1 + x0], level.Alpha[y1 + x1], across), down));
                }
                if (most < _cutoff) return false;
            }
            // Its neighbours in the picture are other plants.
            return IsNear(place, corner + Vector2.One * step / 2, step);
        }
    }

    // Whether a point is inside a polygon, or this near it.
    private static bool IsNear(Vector2[] polygon, Vector2 point, float distance)
    {
        for (int i = 0; i < polygon.Length; i++)
        {
            Vector2 start = polygon[i], along = (polygon[(i + 1) % polygon.Length] - start).Normalized();
            if (along.Cross(point - start) < -distance) return false;
        }
        return true;
    }

    // What of a polygon is inside another. Both turn the same way and bend outwards only.
    private static List<Vector2> Clip(List<Vector2> polygon, Vector2[] inside)
    {
        for (int i = 0; i < inside.Length; i++)
        {
            Vector2 start = inside[i], along = inside[(i + 1) % inside.Length] - start;
            var kept = new List<Vector2>();
            for (int j = 0; j < polygon.Count; j++)
            {
                Vector2 here = polygon[j], next = polygon[(j + 1) % polygon.Count];
                float side = along.Cross(here - start), other = along.Cross(next - start);
                if (side >= 0) kept.Add(here);
                if (side < 0 != other < 0) kept.Add(here.Lerp(next, side / (side - other)));
            }
            polygon = kept;
        }
        return polygon;
    }

    // Takes away the side whose neighbours, made longer until they meet, add the least, while there are too many. Never past the card.
    private static void Simplify(List<Vector2> outline, Vector2[] card)
    {
        for (int i = outline.Count - 1; i >= 0 && outline.Count > 3; i--)
            if (outline[i].DistanceTo(outline[(i + 1) % outline.Count]) < Tolerance / 10) outline.RemoveAt(i);
        float slack = card.Max(corner => corner.DistanceTo(card[0])) * 1e-3f;
        while (outline.Count > MaxCorners)
        {
            (int Side, Vector2 Corner, float Added) best = (-1, default, float.PositiveInfinity);
            for (int i = 0; i < outline.Count; i++)
            {
                Vector2 before = outline[(i + outline.Count - 1) % outline.Count], start = outline[i];
                Vector2 end = outline[(i + 1) % outline.Count], after = outline[(i + 2) % outline.Count];
                Vector2 first = start - before, second = end - after;
                float turn = first.Cross(second);
                if (turn >= 0) continue;
                Vector2 corner = start + first * ((end - start).Cross(second) / turn);
                float added = (corner - start).Cross(end - start) / -2;
                if (first.Dot(corner - start) < 0 || Math.Abs(added) >= best.Added || !IsNear(card, corner, slack)) continue;
                best = (i, corner, Math.Abs(added));
            }
            if (best.Side < 0) return;
            outline[best.Side] = best.Corner;
            outline.RemoveAt((best.Side + 1) % outline.Count);
        }
    }

    private static float Area(IReadOnlyList<Vector2> polygon) => Math.Abs(polygon.Select((corner, i) => corner.Cross(polygon[(i + 1) % polygon.Count])).Sum()) / 2;

    // One triangle, or two that make a flat piece with one picture across it.
    private sealed class Card
    {
        private readonly Vector3 _origin, _right, _down;

        internal Card(RoomGeometry.SurfaceArrays source, int start)
        {
            ReadOnlySpan<int> own = source.Indices.AsSpan(start, 3);
            Vector2 uv = source.UVs[own[0]], first = source.UVs[own[1]] - uv, second = source.UVs[own[2]] - uv;
            Vector3 place = source.Vertices[own[0]], along = source.Vertices[own[1]] - place, across = source.Vertices[own[2]] - place;
            float turn = first.Cross(second);
            Corners = [uv, uv + first, uv + second];
            IsFlat = Math.Abs(turn) > 1e-9f;
            IsMirrored = turn < 0;
            if (!IsFlat) return;
            // How the place changes along each side of the picture.
            _right = (along * second.Y - across * first.Y) / turn;
            _down = (across * first.X - along * second.X) / turn;
            _origin = place - _right * uv.X - _down * uv.Y;
            if (start + 6 <= source.Indices.Length)
            {
                ReadOnlySpan<int> pair = source.Indices.AsSpan(start + 3, 3);
                for (int i = 0; i < 3 && !HasPair; i++)
                    for (int j = 0; j < 3 && !HasPair; j++)
                    {
                        // They share a side, which each goes through its own way.
                        if (!IsSame(source, own[i], pair[(j + 1) % 3]) || !IsSame(source, own[(i + 1) % 3], pair[j])) continue;
                        int far = pair[(j + 2) % 3];
                        Vector2[] corners = [source.UVs[own[i]], source.UVs[far], source.UVs[own[(i + 1) % 3]], source.UVs[own[(i + 2) % 3]]];
                        if (Place(source.UVs[far]).DistanceTo(source.Vertices[far]) > Tolerance || !IsConvex(corners)) continue;
                        (Corners, HasPair) = (corners, true);
                    }
            }
            if (IsMirrored) Array.Reverse(Corners);
        }

        /// <summary>The corners in the picture, always turning the same way.</summary>
        internal Vector2[] Corners { get; }

        internal bool HasPair { get; }

        internal bool IsFlat { get; }

        /// <summary>Whether its triangles turn the other way than <see cref="Corners"/>.</summary>
        internal bool IsMirrored { get; }

        internal Vector3 Place(Vector2 uv) => _origin + _right * uv.X + _down * uv.Y;

        private static bool IsSame(RoomGeometry.SurfaceArrays source, int a, int b) =>
            source.Vertices[a].DistanceTo(source.Vertices[b]) < Tolerance && source.UVs[a].DistanceTo(source.UVs[b]) < Tolerance;

        private static bool IsConvex(Vector2[] corners)
        {
            int left = 0, right = 0;
            for (int i = 0; i < corners.Length; i++)
            {
                float turn = (corners[(i + 1) % 4] - corners[i]).Cross(corners[(i + 2) % 4] - corners[(i + 1) % 4]);
                if (turn > 0) left++;
                if (turn < 0) right++;
            }
            return left == 0 || right == 0;
        }
    }
}
