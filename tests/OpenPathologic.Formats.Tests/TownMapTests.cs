using System.IO.Compression;
using System.Numerics;
using OpenPathologic.Formats.Maps;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class TownMapTests
{
    internal static void Run(TestRunner runner)
    {
        runner.Test("town map: districts, whole and drawn cells, places and projection", () =>
        {
            TownMap map = TownMap.Parse(Map());
            Check(map is { Width: 4, Height: 2, Picture: "a.tex", Districts.Count: 1 });
            Check(map.Districts[0].Single().SequenceEqual([new Vector2(1, 2), new Vector2(3, 4), new Vector2(5, 6)]));
            Check(map.PlaceAt(0, 0) == -1 && map.PlaceAt(1, 1) == -1 && map.PlaceAt(2, 0) == 1 && map.PlaceAt(3, 1) == 4 && map.PlaceAt(4, 0) == -1);
            Check(map.Places.Single() == new MapPlace(4, 3, 1, 3, 1));
            Check(map.ToPicture(100, 200) == new Vector2(2, 1) && map.ToPicture(102, 202) == new Vector2(3, 0));
            Check(map.ToScene(new Vector2(3, 0)) == new Vector2(102, 202));
        });
        runner.Test("town map: the district of a point", () =>
        {
            foreach (float[] triangle in new float[][] { [0, 0, 10, 0, 0, 10], [0, 0, 0, 10, 10, 0] })
            {
                TownMap map = TownMap.Parse(Map(triangle: triangle));
                Check(map.DistrictAt(2, 2) == 0 && map.DistrictAt(9, 9) == -1 && map.DistrictAt(-1, 2) == -1);
            }
        });
        runner.Test("town map: truncation, trailing bytes and unknown cells", () =>
        {
            byte[] data = Map();
            for (int length = 0; length < data.Length; length++)
            {
                byte[] cut = data[..length];
                Throws<MalformedDataException>(() => TownMap.Parse(cut));
            }
            Throws<MalformedDataException>(() => TownMap.Parse([.. data, 0]));
            Throws<MalformedDataException>(() => TownMap.Parse(Map(extra: 1)));
            Throws<UnsupportedFormatException>(() => TownMap.Parse(Map(kind: 2)));
        });
    }

    private static byte[] Map(byte kind = 1, int extra = 0, float[]? triangle = null)
    {
        using var inner = new MemoryStream();
        using (var writer = new BinaryWriter(inner, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(4); writer.Write(2); writer.Write("a.tex"); writer.Write(2);
            writer.Write(kind); writer.Write((short)-1);
            writer.Write((byte)0);
            foreach (short id in new short[] { 1, 2, 3, 4 }) writer.Write(id);
            writer.Write(100f); writer.Write(200f); writer.Write(0.5f);
            writer.Write(1);
            foreach (int value in new[] { 4, 3, 1, 3, 1 }) writer.Write(value);
            writer.Write(new byte[extra]);
        }
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(inner.ToArray());
        using var stream = new MemoryStream();
        using var outer = new BinaryWriter(stream);
        outer.Write(1); outer.Write(1); outer.Write(3);
        foreach (float value in triangle ?? [1, 2, 3, 4, 5, 6]) outer.Write(value);
        outer.Write(new byte[36]);
        outer.Write((int)packed.Length);
        outer.Write(packed.ToArray());
        return stream.ToArray();
    }
}
