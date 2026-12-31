using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using OpenPathologic.Formats.Scenes;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static partial class SceneTests
{
    private static byte[] SurfaceData(byte flag = 255)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3u);
        foreach (float value in new float[] { -100, 20, 150, 0, 20, 150, 0, 40, 50 })
            writer.Write(value);
        writer.Write(1u);
        writer.Write(new byte[] { 2, 0, 0, 0, 1, 0, flag });
        return stream.ToArray();
    }

    private static byte[] CompressSurface(byte[] data)
    {
        using var output = new MemoryStream();
        using (var stream = new ZLibStream(output, CompressionMode.Compress, leaveOpen: true))
            stream.Write(data);
        return output.ToArray();
    }

    private static byte[] SurfacePair(byte flag)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        foreach (byte[] block in new[] { CompressSurface(SurfaceData(flag)), CompressSurface([0]) })
        {
            writer.Write(block.Length);
            writer.Write(block);
        }
        return output.ToArray();
    }

    private static void RunCollisionSurfaceTests(TestRunner runner)
    {
        runner.Test("Land exposes the first surface and validates both blocks", () =>
        {
            byte[] land = [6, .. "a.mesh"u8, .. SurfacePair(3)];
            Check(SceneActorParser.ParseLandSurface(land).Triangles.Single() == new CollisionTriangle(2, 0, 1, 3));
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandSurface(land.AsSpan()[..^1]));
            land[11] = 0;
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandSurface(land));
        });
        runner.Test("Both static pairs preserve scene coordinates, winding and independent flags", () =>
        {
            byte[] record = StaticActor(trailer: [1, 0, .. SurfacePair(3), 0, 0, 0, 0, 0, .. SurfacePair(255)]);
            SceneActor actor = SceneActorParser.Parse(record);
            Array.Clear(record);
            Check(actor.CollisionSurfaceCount == 2);
            CollisionSurface first = actor.ReadCollisionSurface(0);
            Check(first.Positions.Count == 3 && first.Positions[0] == new Vector3(-100, 20, 150));
            Check(first.Triangles.Single() == new CollisionTriangle(2, 0, 1, 3));
            Check(actor.ReadCollisionSurface(1).Triangles.Single().Flag == 255);
            Throws<ArgumentOutOfRangeException>(() => actor.ReadCollisionSurface(2));
        });
        runner.Test("Type 20 and single-pair statics expose one surface, plain statics none", () =>
        {
            byte[] pair = SurfacePair(4);
            SceneActor hidden = SceneActorParser.Parse([20, 0, 0, 0, .. StaticActor()[4..28], .. pair]);
            Check(hidden.CollisionSurfaceCount == 1 && hidden.ReadCollisionSurface(0).Triangles.Single().Flag == 4);
            foreach (byte[] trailer in new byte[][] { [0, 0, .. pair, 5, 0, 0, 0], [0, 0, .. pair, 0, 0, 0, 0, 1] })
                Check(SceneActorParser.Parse(StaticActor(trailer: trailer)).CollisionSurfaceCount == 1);
            Check(SceneActorParser.Parse(StaticActor()).CollisionSurfaceCount == 0);
        });
        runner.Test("Surface rejects corrupt, short or overlong compressed data on demand", () =>
        {
            byte[] bytes = CompressSurface(SurfaceData());
            for (int i = 0; i < bytes.Length; i++)
                Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(bytes.AsSpan(0, i)));
            Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse([.. bytes, 0]));
            bytes[^1] ^= 1;
            Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(bytes));
            SceneActor actor = SceneActorParser.Parse(StaticActor(trailer: [0, 0, 1, 0, 0, 0, 7, 1, 0, 0, 0, 8, 5, 0, 0, 0]));
            Throws<MalformedDataException>(() => actor.ReadCollisionSurface(0));
        });
        runner.Test("Surface checksum spans several blocks and a partial final block", () =>
        {
            const int triangleCount = 1800;
            byte[] data = new byte[44 + triangleCount * 7];
            SurfaceData().CopyTo(data, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), triangleCount);
            for (int i = 0; i < triangleCount; i++) data[50 + i * 7] = (byte)(i % 256);
            byte[] bytes = CompressSurface(data);
            Check(CollisionSurfaceParser.Parse(bytes).Triangles.Count == triangleCount);
            bytes[^1] ^= 1;
            Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(bytes));
        });
        runner.Test("Surface validates counts and exact inflated length", () =>
        {
            byte[] data = SurfaceData();
            Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(CompressSurface([.. data, 0])));
            Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(CompressSurface(data[..^1])));
            for (int offset = 0; offset <= 40; offset += 40)
            {
                byte[] invalid = SurfaceData();
                BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(offset), uint.MaxValue);
                Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(CompressSurface(invalid)));
            }
            Throws<UnsupportedFormatException>(() => CollisionSurfaceParser.Parse(CompressSurface(new byte[2_000_000])));
        });
        runner.Test("Surface rejects non-finite coordinates and all three out-of-range indices", () =>
        {
            byte[] data = SurfaceData();
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(36), float.NaN);
            Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(CompressSurface(data)));
            for (int offset = 44; offset <= 48; offset += 2)
            {
                byte[] invalid = SurfaceData();
                invalid[offset] = 3;
                Throws<MalformedDataException>(() => CollisionSurfaceParser.Parse(CompressSurface(invalid)));
            }
        });
    }
}
