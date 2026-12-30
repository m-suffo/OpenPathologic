using System.Buffers.Binary;
using System.Numerics;
using OpenPathologic.Formats.Heads;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class HeadTests
{
    public static void Run(TestRunner runner)
    {
        runner.Test("Head restores vertex order and retains material ranges", () =>
        {
            byte[] data = Fixture();
            HeadMesh mesh = HeadParser.Parse(data);
            Check(mesh.Parts.Count == 2);
            HeadPart face = mesh.Parts[0];
            Check(face.Positions.SequenceEqual([Vector3.Zero, Vector3.UnitX, Vector3.UnitZ]));
            Check(face.UVs[2] == new Vector2(2, -1));
            Check(face.Indices.SequenceEqual(new ushort[] { 0, 2, 1, 1, 2, 0 }));
            Check(face.Materials.SequenceEqual([new HeadMaterial(0, 1, "test.tex"),
                new HeadMaterial(3, 0, null), new HeadMaterial(3, 1, "other.tex")]));
            Check(mesh.Parts[1].Positions.SequenceEqual(face.Positions));
            Check(face.Seams.SequenceEqual([(0, 1)]));
            HeadControl control = face.Rig.Controls.Single();
            Check(control.Name == "a_Pull" && control.FixedEnd == new Vector3(0, 0, 3) && control.MovingEnd == Vector3.UnitZ);
            Check(control.Falloff.SequenceEqual([new Vector2(0, 1), new Vector2(2, 0)]));
            Check(face.Rig.Links.SequenceEqual([new HeadLink(2, 0, 0.5f)]));
            HeadRotation joint = face.Rig.Rotations.Single();
            Check(joint.Name == "a_Jaw_ROT" && joint.Parent == -1 && joint.Center == new Vector3(1, 2, 3) && joint.Controls.SequenceEqual([0]));
            Check(face.Rig.Sets.Select(set => set.Vertices.Single()).SequenceEqual([2, 2]));
            Check(mesh.Parts[1].Rig.Controls.Count == 0 && mesh.Parts[1].Rig.Links.Count == 0);
        });

        runner.Test("Head rejects every truncated prefix and trailing bytes", () =>
        {
            byte[] data = Fixture();
            for (int i = 0; i < data.Length; i++)
                Throws<MalformedDataException>(() => HeadParser.Parse(data.AsSpan(0, i)));
            Throws<MalformedDataException>(() => HeadParser.Parse([.. data, 0]));
        });

        runner.Test("Head bounds counts, nested blocks and material ranges", () =>
        {
            string[] fields = ["parts", "vertices", "indices", "materials", "range", "triangles",
                "pairSize", "pairs", "geometrySize", "controls", "repeated", "weighted", "rotations", "sets",
                "influences", "links", "vertex", "setVertices", "control", "turned", "falloff"];
            foreach (string field in fields)
            {
                Throws<MalformedDataException>(() => HeadParser.Parse(Fixture(field)));
            }
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("indices", 5)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("weighted", 4)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("vertex", 2)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("geometrySize", 8)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("pairSize", 21)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("setSize", 4)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("parent", 0)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("falloff", 0)));
        });

        runner.Test("Head rejects invalid indices, coordinates and unsafe texture keys", () =>
        {
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("index", 3)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("uv", 0x7fc00000)));
            Throws<MalformedDataException>(() => HeadParser.Parse(Fixture("position", 0x7f800000)));
            Throws<UnsupportedFormatException>(() => HeadParser.Parse(Fixture("texture", 0x612f2e2e)));
            Throws<UnsupportedFormatException>(() => HeadParser.Parse(Fixture("layout", 1)));
            Throws<UnsupportedFormatException>(() => HeadParser.Parse(Fixture("tag", 0)));
            Throws<UnsupportedFormatException>(() => HeadParser.Parse(Fixture("parts", 3)));
        });

        runner.Test("Head reports archive context and guards offset overflow", () =>
        {
            var error = Throws<MalformedDataException>(() => HeadParser.Parse([1, 0, 0, 0], "sample.lsh", 90));
            Check(error.ResourcePath == "sample.lsh" && error.Offset == 94);
            Throws<ArgumentOutOfRangeException>(() => HeadParser.Parse([], dataOffset: -1));
            Throws<ArgumentOutOfRangeException>(() => HeadParser.Parse([0], dataOffset: long.MaxValue));
        });
    }

    private static byte[] Fixture(string? corrupt = null, uint replacement = uint.MaxValue)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        var offsets = new Dictionary<string, int>();
        void Mark(string field) => offsets.TryAdd(field, (int)stream.Position);

        Mark("parts");
        writer.Write(2);
        foreach (bool rigged in new[] { true, false })
        {
            Mark("vertices");
            writer.Write(3);
            Mark("uv");
            foreach (float value in new[] { 0f, 0, 1, 0, 2, -1 }) writer.Write(value);
            Mark("indices");
            writer.Write(6);
            Mark("index");
            foreach (ushort index in new ushort[] { 0, 2, 1, 1, 2, 0 }) writer.Write(index);
            Mark("materials");
            writer.Write(3);
            Mark("range");
            writer.Write(0);
            Mark("triangles");
            writer.Write(1);
            Mark("layout");
            writer.Write(512);
            writer.Write((byte)0);
            writer.Write((byte)8);
            Mark("texture");
            writer.Write("test.tex"u8);
            writer.Write(new byte[] { 1, 1, 0 });
            writer.Write(3);
            writer.Write(new byte[34]); // Empty untextured range.
            writer.Write(3);
            writer.Write(1);
            writer.Write(1536);
            writer.Write((byte)0);
            writer.Write("other.tex");
            writer.Write(new byte[] { 1, 1 });

            Mark("pairSize");
            writer.Write(20);
            Mark("tag");
            writer.Write(0x45e77ffa);
            Mark("pairs");
            writer.Write(1);
            writer.Write(2);
            writer.Write(0);
            writer.Write(1);

            Mark("geometrySize");
            long sizeOffset = stream.Position;
            writer.Write(0);
            writer.Write(0x37d30dc0);
            Mark("controls");
            writer.Write(rigged ? 1 : 0);
            Mark("repeated");
            writer.Write(3);
            Mark("weighted");
            writer.Write(rigged ? 1 : 0);
            Mark("rotations");
            writer.Write(rigged ? 1 : 0);
            writer.Write(0);
            Mark("sets");
            writer.Write(rigged ? 2 : 0);
            writer.Write(0);
            writer.Write(1);
            if (rigged)
            {
                writer.Write("a_Pull");
                foreach (float value in new[] { 0f, 0, 3, 0, 0, 1, 0, 0, 2 }) writer.Write(value); // Ends, zero, distances.
                writer.Write(new byte[32]);
                writer.Write(1f); // Shares.
                writer.Write(0f);
                writer.Write(new byte[32]);
                Mark("falloff");
                writer.Write(2);
                writer.Write(2);
                writer.Write(0f);
                writer.Write(0f);
                writer.Write(1f);
                Mark("influences");
                writer.Write(1);
                Mark("control");
                writer.Write(0);
                writer.Write(0.5f);
                writer.Write("a_Jaw_ROT");
                Mark("links");
                writer.Write(1);
                Mark("parent");
                writer.Write(-1);
                writer.Write(new byte[36]);
                foreach (float value in new[] { 1f, 2, 3 }) writer.Write(value);
                writer.Write(new byte[52]);
                Mark("turned");
                writer.Write(0);
            }
            Mark("vertex");
            for (int i = 0; i < (rigged ? 2 : 3); i++)
            {
                writer.Write(i);
                Mark("position");
                writer.Write(i == 1 ? 1f : 0f);
                writer.Write(0f);
                writer.Write(i == 2 ? 1f : 0f);
            }
            if (rigged)
            {
                writer.Write("list");
                Mark("setVertices");
                writer.Write(3);
                Mark("setSize");
                writer.Write(1);
                writer.Write(2);
                writer.Write("mask");
                writer.Write(3);
                writer.Write(-1);
                writer.Write(4);
            }
            long end = stream.Position;
            stream.Position = sizeOffset;
            writer.Write((int)(end - sizeOffset - 4));
            stream.Position = end;
        }
        writer.Write(new byte[24]);
        byte[] data = stream.ToArray();
        if (corrupt != null) BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offsets[corrupt]), replacement);
        return data;
    }
}
