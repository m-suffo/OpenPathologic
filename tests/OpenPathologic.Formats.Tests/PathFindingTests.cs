using System.Buffers.Binary;
using System.Numerics;
using OpenPathologic.Formats.Scenes;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static partial class SceneTests
{
    private static void RunPathFindingTests(TestRunner runner)
    {
        runner.Test("PFD resolves opposite crossings and polygon exits", () =>
        {
            PathFindingData data = PathFindingParser.Parse(PathFile());
            Check(data.Cells.Count == 2 && data.Cells[0].Exits.Single() == 1);
            Check(data.Portals[1].Cell == 1 && data.Portals[1].B == Vector3.Zero);
            Check(data.Portals[0].B == Vector3.UnitX && data.Portals[0].Links.Count == 0);
        });
        runner.Test("PFD rejects missing compressed trailer and wrong length", () =>
        {
            byte[] file = PathFile()[..^1];
            Throws<MalformedDataException>(() => PathFindingParser.Parse(file));
            BinaryPrimitives.WriteInt32LittleEndian(file, file.Length - 4);
            Throws<MalformedDataException>(() => PathFindingParser.Parse(file));
        });
        runner.Test("PFD rejects impossible sizes and truncated polygons", () =>
        {
            Throws<MalformedDataException>(() => PathFindingParser.Parse(PathFile(vertexCount: int.MaxValue)));
            Throws<MalformedDataException>(() => PathFindingParser.Parse(PathFile(truncate: true)));
        });
        runner.Test("PFD rejects invalid coordinates and inconsistent portal indices", () =>
        {
            Throws<MalformedDataException>(() => PathFindingParser.Parse(PathFile(height: float.NaN)));
            Throws<MalformedDataException>(() => PathFindingParser.Parse(PathFile(exit: 2)));
            Throws<MalformedDataException>(() => PathFindingParser.Parse(PathFile(exit: 0)));
            Throws<MalformedDataException>(() => PathFindingParser.Parse(PathFile(link: -1)));
        });
    }

    private static byte[] PathFile(int vertexCount = 4, float height = 0, int exit = 1, int? link = null, bool truncate = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(vertexCount);
        foreach (float value in new float[] { 0, height, 0, 1, 0, 0, 0, 0, 1, 0, 0, -1 }) writer.Write(value);
        writer.Write(2);
        for (int i = 0; i < 2; i++)
        {
            writer.Write(i);
            writer.Write(1 - i);
            writer.Write(i);
            writer.Write(link.HasValue ? 1 : 0);
            if (link.HasValue)
            {
                writer.Write(link.Value);
                writer.Write(1f);
            }
        }
        writer.Write(0);
        writer.Write(2);
        for (int i = 0; i < 2; i++)
        {
            writer.Write(0);
            writer.Write(3);
            writer.Write(i);
            writer.Write(1 - i);
            writer.Write(i + 2);
            writer.Write(new byte[40]);
            writer.Write(1);
            writer.Write(i == 0 ? exit : 0);
            writer.Write(i);
        }
        byte[] bytes = stream.ToArray();
        byte[] compressed = CompressSurface(truncate ? bytes[..^1] : bytes);
        byte[] result = new byte[4 + compressed.Length];
        BinaryPrimitives.WriteInt32LittleEndian(result, compressed.Length);
        compressed.CopyTo(result, 4);
        return result;
    }
}
