using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenPathologic.Formats.Heads;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class FaceTests
{
    public static void Run(TestRunner runner)
    {
        RunSubdivision(runner);
        runner.Test("Face library follows references through their own curves", () =>
        {
            FaceLibrary library = FaceLibraryParser.Parse(Library());
            Check(library.Units.Count == 2 && library.Units["SMILE"].Children.Count == 1);
            var pose = new FacePose(library);
            Check(pose.Add("Lift", 0.5f) && Near(pose["a_Pull"], 0.5f) && Near(pose["a_Jaw_ROT", FaceAxis.Pitch], 0.25f));
            // Smile halves its value, then Lift applies. Together too, the joint stops at its limit of 0.3 radians.
            Check(pose.Add("Smile", 1) && Near(pose["a_Pull"], 1) && Near(pose["a_Jaw_ROT", FaceAxis.Pitch], 0.3f));
            pose.Clear();
            pose.Add("Lift", 1);
            Check(Near(pose["a_Jaw_ROT", FaceAxis.Pitch], 0.3f) && !pose.Add("Energy", 1));
        });

        runner.Test("Face library rejects truncation, trailing bytes and bad nodes", () =>
        {
            byte[] data = Library();
            for (int i = 0; i < data.Length; i++) Throws<MalformedDataException>(() => FaceLibraryParser.Parse(data.AsSpan(0, i)));
            Throws<MalformedDataException>(() => FaceLibraryParser.Parse([.. data, 0]));
            Throws<MalformedDataException>(() => FaceLibraryParser.Parse(Library(reference: 33)));
            Throws<MalformedDataException>(() => FaceLibraryParser.Parse(Library(isCyclic: true)));
            Throws<UnsupportedFormatException>(() => FaceLibraryParser.Parse(Library(axis: 4)));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 5);
            Throws<UnsupportedFormatException>(() => FaceLibraryParser.Parse(data));
        });

        runner.Test("Face clip reads its sound and samples its keys", () =>
        {
            FaceClip clip = FaceClipParser.Parse(Clip());
            Check(clip.DurationMs == 2000 && clip.SoundName == "line.wav" && clip.Items.Count == 1);
            var pose = new FacePose(FaceLibraryParser.Parse(Library()));
            float At(double timeMs)
            {
                pose.Clear();
                pose.Add(clip, timeMs);
                return pose["a_Pull"];
            }
            // From 500 to 1500 ms: 0 to 100 at the middle, then held.
            Check(At(499) == 0 && Near(At(750), 0.5f) && Near(At(1400), 1) && At(1500) == 0);
        });

        runner.Test("A spoken line owns its muscles and its consonants replace the vowels", () =>
        {
            var pose = new FacePose(FaceLibraryParser.Parse(Library()));
            FaceClipItem Item(string unit, float value, string track) => new(unit, 0, 1000, [new(0, value), new(1, value)], track);
            float Said(float share, params FaceClipItem[] items)
            {
                pose.Clear();
                pose.Add("Lift", 1);
                pose.Speak(new FaceClip(1000, null, items), 500, share);
                return pose["a_Pull"];
            }
            Check(Near(Said(0, Item("Lift", 0.5f, "Vowel")), 1) && Near(Said(1, Item("Lift", 0.5f, "Vowel")), 0.5f));
            Check(Near(Said(0.5f, Item("Lift", 0.5f, "Vowel")), 0.75f));
            // Silence, then half a voice.
            Check(Near(Said(1, Item("Lift", 0.5f, "Vowel"), Item("Energy", -1, "Energy")), 0));
            Check(Near(Said(1, Item("Lift", 0.5f, "Vowel"), Item("Energy", 0, "Energy")), 0.25f));
            // Smile halves its value. A full consonant leaves no vowel, and one at -1 is not there.
            Check(Near(Said(1, Item("Lift", -1, "Vowel"), Item("Smile", 1, "PhnCons")), 0.5f));
            Check(Near(Said(1, Item("Lift", -1, "Vowel"), Item("Smile", -1, "PhnCons")), -1));
            // A vowel that jumps from end to end every 5 ms does not shake the lips.
            var shaken = new FaceClipItem("Lift", 0, 1000, [.. Enumerable.Range(0, 201).Select(i => new Vector2(i / 200f, i % 2 == 0 ? 1 : -1))], "Vowel");
            Check(MathF.Abs(Said(1, shaken)) < 0.05f);
        });

        runner.Test("Of two tracks with the same unit only the first plays", () =>
        {
            var pose = new FacePose(FaceLibraryParser.Parse(Library()));
            FaceClipItem Track(string unit, int start, float value) => new(unit, start, 500, [new Vector2(0, value), new Vector2(1, value)]);
            var clip = new FaceClip(1000, null, [Track("Lift", 0, 0.2f), Track("lift", 0, 0.6f), Track("Lift", 500, 0.4f)]);
            pose.Add(clip, 100);
            Check(Near(pose["a_Pull"], 0.2f));
            pose.Clear();
            pose.Add(clip, 600);
            Check(Near(pose["a_Pull"], 0.4f));
        });

        runner.Test("An eased joint keeps a small turn and a share of the rest", () =>
        {
            var pose = new FacePose(FaceLibraryParser.Parse(Library()));
            pose.Add("Lift", 0.5f);
            pose.Ease("a_Jaw_ROT", FaceAxis.Pitch, 0.25f, 0.5f);
            Check(Near(pose["a_Jaw_ROT", FaceAxis.Pitch], 0.25f));
            pose.Ease("a_Jaw_ROT", FaceAxis.Pitch, 0.15f, 0.5f);
            Check(Near(pose["a_Jaw_ROT", FaceAxis.Pitch], 0.2f));
            pose.Ease("a_Jaw_ROT", FaceAxis.Yaw, 0.1f, 0.5f);
            Check(pose["a_Jaw_ROT", FaceAxis.Yaw] == 0);
        });

        runner.Test("Face clip rejects truncation, trailing bytes and disordered keys", () =>
        {
            byte[] data = Clip();
            for (int i = 0; i < data.Length; i++) Throws<MalformedDataException>(() => FaceClipParser.Parse(data.AsSpan(0, i)));
            Throws<MalformedDataException>(() => FaceClipParser.Parse([.. data, 0]));
            Throws<MalformedDataException>(() => FaceClipParser.Parse(Clip(middle: 1.5f)));
            Throws<UnsupportedFormatException>(() => FaceClipParser.Parse(Clip(kind: 3)));
        });

        runner.Test("Face deformer pulls toward the fixed end and opens the jaw downward", () =>
        {
            HeadPart part = Part();
            var pose = new FacePose(FaceLibraryParser.Parse(Library()));
            var deformer = new FaceDeformer(part, part);
            var moved = new Vector3[4];
            deformer.Deform(pose, moved);
            Check(moved.SequenceEqual(part.Positions));
            pose.Add("Lift", 1);
            deformer.Deform(pose, moved);
            // At the moving end and on the line: the whole segment. One unit aside: half. The jaw point goes down.
            Check(Vector3.Distance(moved[0], new Vector3(0, 0, 3)) < 1e-5f);
            Check(Vector3.Distance(moved[1], new Vector3(0, 1, 2)) < 1e-5f);
            Check(Vector3.Distance(moved[2], new Vector3(MathF.Cos(0.3f) * 4, 0, -MathF.Sin(0.3f) * 4)) < 1e-5f);
            Check(moved[3] == part.Positions[3]);
            Throws<ArgumentOutOfRangeException>(() => deformer.Deform(pose, new Vector3[3]));
            // Twice as far as the moving end: it goes with that end, two units, and no more.
            HeadPart far = part with { Positions = [new(0, 0, -1), .. part.Positions.Skip(1)], Rig = part.Rig with { Links = [new HeadLink(0, 0, 2)] } };
            new FaceDeformer(far, far).Deform(pose, moved);
            Check(Vector3.Distance(moved[0], Vector3.UnitZ) < 1e-5f);
            // Halfway, half of it.
            HeadPart half = part with { Positions = [new(0, 0, 2), .. part.Positions.Skip(1)], Rig = part.Rig with { Links = [new HeadLink(0, 0, 0.5f)] } };
            new FaceDeformer(half, half).Deform(pose, moved);
            Check(Vector3.Distance(moved[0], new Vector3(0, 0, 3)) < 1e-5f);
        });

        runner.Test("A lid shuts on the lower one with a full blink and turns in proportion before", () =>
        {
            const string lid = "a_EyelidUPP_Open_L";
            var joint = new FaceUnit(lid, FaceUnitKind.Joint, FaceAxis.Pitch, []);
            var library = new FaceLibrary(new(new Dictionary<string, FaceUnit>
            {
                ["Blink"] = new("Blink", FaceUnitKind.Group, FaceAxis.None, [new FaceEdge(joint, [Vector2.Zero, new(1, 0.732f)], -1, 1)]),
            }));
            // The edges of the lids, two units before the joint: the upper one 0.3 radians above it, the lower one 0.2 below.
            static Vector3 Edge(float angle) => new(2 * MathF.Cos(angle), 0, 2 * MathF.Sin(angle));
            HeadControl Control(string name) => new(name, Vector3.Zero, new(2, 0, 0), [new(0, 1), new(2, 1)]);
            var part = new HeadPart([Edge(0.3f), Edge(-0.2f)], [Vector2.Zero, Vector2.Zero], [], [], [],
                new HeadRig([Control("z_aEyelidUPP_L"), Control("a_EyelidLOW_UW_L")], [new HeadLink(0, 0, 1), new HeadLink(1, 1, 1)],
                    [new HeadRotation(lid, -1, Vector3.Zero, [0])], []));
            var deformer = new FaceDeformer(part, part);
            Check(Vector3.Distance(Blinked(1), Edge(-0.2f)) < 1e-5f && Vector3.Distance(Blinked(0.5f), Edge(0.05f)) < 1e-5f);

            Vector3 Blinked(float value)
            {
                var pose = new FacePose(library);
                pose.Add("Blink", value);
                var moved = new Vector3[2];
                deformer.Deform(pose, moved);
                return moved[0];
            }
        });
    }

    private static void RunSubdivision(TestRunner runner) => runner.Test("Head subdivision rounds the inside and keeps borders, folds and seams", () =>
        {
            // A square of four triangles around a raised center. The center has a second copy for the texture.
            Vector3[] positions = [new(0, 0, 0), new(4, 0, 0), new(4, 4, 0), new(0, 4, 0), new(2, 2, 1), new(2, 2, 1)];
            Vector2[] uvs = [new(0, 0), new(1, 0), new(1, 1), new(0, 1), new(0.5f, 0.5f), new(0, 0)];
            var part = new HeadPart(positions, uvs, [0, 1, 4, 1, 2, 4, 2, 3, 5, 3, 0, 5],
                [new HeadMaterial(0, 2, "a"), new HeadMaterial(6, 2, "b")], [(4, 5)], new HeadRig([], [], [], []));
            Check(ReferenceEquals(new HeadSubdivision(part, 0).Part, part));
            HeadPart split = new HeadSubdivision(part, 1).Part;
            Check(split.Indices.Count == 48 && split.Materials.SequenceEqual([new HeadMaterial(0, 8, "a"), new HeadMaterial(24, 8, "b")]));
            Check(split.Positions.Take(4).SequenceEqual(positions.Take(4)) && split.UVs.Take(6).SequenceEqual(uvs));
            // Four neighbors take 3/32 each from the center.
            Check(Near(split.Positions[4].Z, 0.625f) && split.Seams.All(seam => split.Positions[seam.First] == split.Positions[seam.Second]));
            // The middle of a border stays on it. Every edge of the center has 3/8 of its height.
            Check(split.Positions.Contains(new Vector3(2, 0, 0)) && split.Positions.Count(point => Near(point.Z, 0.375f)) == 6);
            // As a steep roof the center is a fold and stays.
            HeadPart steep = part with { Positions = [.. positions.Select(point => point with { Z = point.Z * 20 })] };
            Check(new HeadSubdivision(steep, 1).Part.Positions[4] == steep.Positions[4]);
            Check(new HeadSubdivision(part, 2).Part.Indices.Count == 192);
        });

    private static bool Near(float value, float expected) => MathF.Abs(value - expected) < 1e-5f;

    private static HeadPart Part() => new([Vector3.UnitZ, new(0, 1, 1), new(4, 0, 0), new(9, 9, 9)],
        [Vector2.Zero, Vector2.Zero, Vector2.Zero, Vector2.Zero], [0, 1, 2], [new HeadMaterial(0, 1, null)], [],
        new HeadRig(
            [new HeadControl("a_Pull", new(0, 0, 3), Vector3.UnitZ, [new(0, 1), new(2, 0)]),
                new HeadControl("z_aJaw", Vector3.Zero, new(4, 0, 0), [new(0, 1), new(2, 0)])],
            [new HeadLink(0, 0, 1), new HeadLink(1, 0, 1), new HeadLink(2, 1, 1)],
            [new HeadRotation("a_Jaw_ROT", -1, Vector3.Zero, [1])], []));

    // A folder holding Lift (a muscle and a joint) and Smile, which drives Lift by reference at half its value.
    private static byte[] Library(uint? reference = null, bool isCyclic = false, int axis = 2)
    {
        byte[] muscle = Node(3, "a_Pull", 12, 1, []);
        byte[] joint = Node(4, "a_Jaw_ROT", 16, 0.3f, [], slope: 0.5f, axis: axis);
        byte[] lift = Node(1, "Lift", 20, 1, [.. muscle, .. joint]);
        uint liftOffset = 32 + 32 + (uint)DataSize("Folder", 20), smileOffset = liftOffset + (uint)lift.Length;
        byte[] smile = Node(1, "Smile", 20, 1, Node(1, null, 0, 1, [], slope: 0.5f, target: reference ?? (isCyclic ? smileOffset : liftOffset)));
        byte[] folder = Node(2, "Folder", 20, 1, [.. lift, .. smile]);
        return [.. Section(folder), .. Section([])];
    }

    private static byte[] Section(byte[] nodes)
    {
        byte[] header = new byte[32];
        "MMLF"u8.CopyTo(header);
        header[4] = 4;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(28), nodes.Length);
        return [.. header, .. nodes];
    }

    private static int DataSize(string? name, int tailSize) => 40 + (name == null ? 0 : 4 + name.Length + tailSize);

    private static byte[] Node(uint type, string? name, int tailSize, float limit, byte[] children, float slope = 1, uint target = 0, int axis = 0)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        int dataSize = DataSize(name, tailSize);
        foreach (uint value in new uint[] { type, 0, 40, (uint)dataSize, (uint)(dataSize + children.Length), target, 0, 0, 0, 3u }) writer.Write(value);
        foreach (float value in new[] { -1, 0, 1, -slope, 0, slope, limit, -limit }) writer.Write(value);
        if (name != null)
        {
            writer.Write(name.Length);
            writer.Write(Encoding.ASCII.GetBytes(name));
            var tail = new byte[tailSize];
            if (type == 4) tail[8] = (byte)axis;
            writer.Write(tail);
        }
        writer.Write(children);
        return stream.ToArray();
    }

    private static byte[] Clip(float middle = 0.5f, int kind = 1)
    {
        byte[] sound = Item(2, 0, 2000, "line.wav", Name("line.wav"));
        using var keys = new MemoryStream();
        using (var writer = new BinaryWriter(keys, Encoding.ASCII, leaveOpen: true))
        {
            writer.Write(3);
            foreach (float value in new[] { 0, middle, 1, 0, 100, 100 }) writer.Write(value);
        }
        byte[] tracks = [.. Track("Sound", sound), .. Track("", Item(kind, 500, 1000, "Lift", keys.ToArray()))];
        const int leadSize = 8;
        int size = leadSize + tracks.Length;
        return [.. "MMSF"u8, .. Words(3, size, 2000, 2, leadSize, 0, 0), .. new byte[leadSize], .. tracks];
    }

    private static byte[] Track(string name, byte[] items)
    {
        byte[] title = name.Length == 0 ? [] : Name(name);
        return [.. Words(1, title.Length + items.Length, 1, title.Length, 0, 0, 0, 0), .. title, .. items];
    }

    private static byte[] Item(int kind, int startMs, int durationMs, string name, byte[] body) =>
        [.. Words(kind, 0, 4 + name.Length + body.Length, startMs, durationMs, 0, 0, 0), .. Name(name), .. body];

    private static byte[] Name(string name) => [.. Words(name.Length), .. Encoding.ASCII.GetBytes(name)];

    private static byte[] Words(params int[] values) => [.. values.SelectMany(BitConverter.GetBytes)];
}
