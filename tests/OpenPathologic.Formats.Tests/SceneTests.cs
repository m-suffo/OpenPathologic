using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static partial class SceneTests
{
    private static byte[] StaticActor(string geometryName = "box.mesh", byte[]? trailer = null)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        writer.Write(0u);
        for (int i = 1; i <= 9; i++) writer.Write((float)i);
        writer.Write((byte)geometryName.Length);
        writer.Write(Encoding.ASCII.GetBytes(geometryName));
        writer.Write(trailer ?? [1, 1]);
        return stream.ToArray();
    }

    private static byte[] Light(uint type, int count = 0)
    {
        var data = new byte[type == 1 ? 40 : 44 + count * 24];
        BinaryPrimitives.WriteUInt32LittleEndian(data, type);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(8), 8f);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 0xff123456);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(20), 0.001f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(24), 0.5f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(28), 100f);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 42);
        if (type == 2)
        {
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(40), count);
            for (int i = 0; i < count; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(44 + i * 24), i + 1);
                data.AsSpan(20, 12).CopyTo(data.AsSpan(56 + i * 24));
            }
        }
        return data;
    }

    private static byte[] Door()
    {
        var data = new byte[172];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 6);
        for (int i = 0; i < 3; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(16 + i * 16), 1f);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(52 + i * 4), i + 1);
        }
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(128), 5f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(144), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(160), -1f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(164), 1.5f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(168), -1f);
        for (int i = 0; i < 4; i++)
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(64 + 20 * i), 1f);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(112), 10f);
        return [.. data, 4, .. "gate"u8];
    }

    private static byte[] Character(uint type)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(type);
        writer.Write(10f);
        writer.Write(20f);
        writer.Write((byte)0);
        writer.Write("\u0004unit"u8);
        if (type == 4)
        {
            writer.Write(2);
            writer.Write("\u0004walk"u8);
            writer.Write(40f);
            writer.Write("\u0003run"u8);
            writer.Write(80f);
        }
        else
        {
            writer.Write(0);
            writer.Write(Door().AsSpan(64, 64));
            writer.Write(1f);
        }
        return stream.ToArray();
    }

    private static byte[] Planar(uint type)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(type);
        if (type == 15) writer.Write((byte)1);
        writer.Write("\u0003mat"u8);
        foreach (float value in new float[] { -4, 5, 0.6f, -0.8f, 0.8f, 0.6f, 9, 10 })
            writer.Write(value);
        return stream.ToArray();
    }

    private static byte[] Tracks(uint type)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(type);
        writer.Write("\u0003rig"u8);
        writer.Write(2);
        if (type == 17)
        {
            writer.Write(Door().AsSpan(64, 64));
            writer.Write(1.25f);
            writer.Write(3);
        }
        for (int i = 0; i < 3; i++)
        {
            writer.Write(2);
            for (int j = 0; j < 2; j++)
            {
                writer.Write((float)j);
                writer.Write(new byte[12]);
                writer.Write(1f);
                writer.Write(3f + i);
                writer.Write(4f);
                writer.Write(-5f);
            }
            if (i == 0) writer.Write(new byte[12]);
        }
        return stream.ToArray();
    }

    private static byte[] Volume()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(11);
        writer.Write(1f);
        writer.Write(2f);
        writer.Write(3f);
        writer.Write(10f);
        writer.Write(6);
        for (int i = 0; i < 6; i++)
        {
            float sign = i % 2 == 0 ? 1 : -1;
            for (int j = 0; j < 3; j++) writer.Write(i / 2 == j ? sign : 0f);
            writer.Write(5f);
        }
        return stream.ToArray();
    }

    private static byte[] WithCorona(uint type)
    {
        byte[] data = Light(type, 1);
        data[36] = 1;
        byte[] extra = [0, 0, 0, 0, 10, .. "corona.tex"u8, .. new byte[16]];
        BinaryPrimitives.WriteSingleLittleEndian(extra.AsSpan(15), 2f);
        BinaryPrimitives.WriteSingleLittleEndian(extra.AsSpan(19), 1f);
        return [.. data[..40], .. extra, .. data[40..]];
    }

    private static byte[] LandRecord(string geometryName) =>
        [(byte)geometryName.Length, .. Encoding.ASCII.GetBytes(geometryName), 1, 0, 0, 0, 42, 2, 0, 0, 0, 10, 11];

    // Put both catalogs in one temporary LP1C for tests that use only distinct keys.
    private static SceneDeclarations ReadScene(string xml, params (string Name, byte[] Data)[] records) =>
        ReadSceneAt("room.isc", xml, records);

    private static SceneDeclarations ReadSceneAt(string root, string xml, params (string Name, byte[] Data)[] records)
        => ReadArchive(archive => new SceneReader(archive, archive).Read(root),
            (root, Encoding.UTF8.GetBytes(xml)), records);

    private static T ReadArchive<T>(Func<VfsArchive, T> read, (string Name, byte[] Data) first,
        params (string Name, byte[] Data)[] records)
    {
        (string Name, byte[] Data)[] entries = [first, .. records];
        string path = Path.GetTempFileName();
        try
        {
            using (var writer = new BinaryWriter(File.Create(path)))
            {
                writer.Write("LP1C"u8);
                writer.Write(0);
                writer.Write(entries.Length);
                int offset = 12 + entries.Sum(entry => 17 + entry.Name.Length);
                foreach ((string name, byte[] data) in entries)
                {
                    writer.Write((byte)name.Length);
                    writer.Write(Encoding.ASCII.GetBytes(name));
                    writer.Write(data.Length);
                    writer.Write(offset);
                    writer.Write(0L);
                    offset += data.Length;
                }
                foreach (var entry in entries) writer.Write(entry.Data);
            }
            using var archive = VfsArchive.Open(path);
            return read(archive);
        }
        finally { File.Delete(path); }
    }

    public static void Run(TestRunner runner)
    {
        RunCollisionSurfaceTests(runner);
        RunPathFindingTests(runner);
        runner.Test("World reads only the direct script and resolves declared indoor names", () =>
        {
            WorldDefinition world = ReadArchive(a => WorldReader.Read(a, a, "w.xml"),
                ("w.xml", """
                <World><Weather><Script>rain.bin</Script></Weather><Script>start.bin</Script>
                <Scenes><reference filename="more.xml"/><Indoor>one.isc</Indoor><Indoor>two.isc</Indoor></Scenes></World>
                """u8.ToArray()),
                ("one.isc", "<Scene><reference filename='base.isc' node='Scene'/></Scene>"u8.ToArray()),
                ("base.isc", "<Scene><Name>Hall</Name></Scene>"u8.ToArray()),
                ("two.isc", "<Scene><Name>Lab</Name></Scene>"u8.ToArray()));
            Check(world.Script == "start.bin" && world.IndoorScenes.Count == 2 &&
                world.IndoorScenes["hall"] == "one.isc" && world.IndoorScenes["Lab"] == "two.isc");
        });
        runner.Test("World combines shared and direct declarations and tolerates repeated shared paths", () =>
        {
            WorldDefinition world = ReadArchive(a => WorldReader.Read(a, a, "w.xml"),
                ("w.xml", """
                <World><Script>start.bin</Script><Scenes><reference filename="more.xml" node="Scenes/"/>
                <Indoor>two.isc</Indoor></Scenes></World>
                """u8.ToArray()),
                ("more.xml", "<Scenes><Indoor>one.isc</Indoor><Indoor>one.isc</Indoor></Scenes>"u8.ToArray()),
                ("one.isc", "<Scene><reference filename='base.isc' node='Scene'/></Scene>"u8.ToArray()),
                ("base.isc", "<Scene><Name>Hall</Name></Scene>"u8.ToArray()),
                ("two.isc", "<Scene><Name>Lab</Name></Scene>"u8.ToArray()));
            Check(world.IndoorScenes.Count == 2 && world.IndoorScenes["Hall"] == "one.isc" && world.IndoorScenes["lab"] == "two.isc");
        });
        runner.Test("World rejects nested lists, unsafe references and conflicting indoor names", () =>
        {
            static WorldDefinition Read(string path, string list) => ReadArchive(a => WorldReader.Read(a, a, "w.xml"),
                ("w.xml", Encoding.UTF8.GetBytes($"<World><Script>w.bin</Script><Scenes><reference filename='{path}' node='Scenes/'/><Indoor>b.isc</Indoor></Scenes></World>")),
                ("more.xml", Encoding.UTF8.GetBytes(list)),
                ("a.isc", "<Scene><Name>Hall</Name></Scene>"u8.ToArray()),
                ("b.isc", "<Scene><Name>hall</Name></Scene>"u8.ToArray()));
            Throws<MalformedDataException>(() => Read("../more.xml", "<Scenes/>"));
            Throws<UnsupportedFormatException>(() => Read("more.xml", "<Scenes><reference filename='more.xml' node='Scenes/'/></Scenes>"));
            Throws<UnsupportedFormatException>(() => Read("more.xml", "<Scenes><Indoor>a.isc</Indoor></Scenes>"));
        });
        runner.Test("World rejects unsafe paths, missing or duplicate scripts and ambiguous names", () =>
        {
            static WorldDefinition Read(string body) => ReadArchive(a => WorldReader.Read(a, a, "w.xml"),
                ("w.xml", Encoding.UTF8.GetBytes($"<World>{body}</World>")),
                ("a.isc", "<Scene><Name>Hall</Name></Scene>"u8.ToArray()));
            Throws<MalformedDataException>(() => Read("<Script>../x.bin</Script>"));
            Throws<MalformedDataException>(() => Read("<Weather><Script>x.bin</Script></Weather>"));
            Throws<MalformedDataException>(() => Read("<Script>a.bin</Script><Script>b.bin</Script>"));
            Throws<UnsupportedFormatException>(() => Read(
                "<Script>x.bin</Script><Scenes><Indoor>a.isc</Indoor><Indoor>a.isc</Indoor></Scenes>"));
        });
        runner.Test("ISC follows Scene XML breadth first and deduplicates cycles across extensions", () =>
        {
            SceneDeclarations scene = ReadScene("""
                <Scene>
                  <reference filename="more.XML" node="Scene"/>
                  <reference filename="base.isc" node="Scene"/>
                  <Actor Name="a"/>
                </Scene>
                """, ("more.xml", """
                <Scene>
                  <reference filename="room.isc" node="Scene"/>
                  <reference filename="last.xml" node="Scene"/>
                  <Actor Name="b"/>
                </Scene>
                """u8.ToArray()), ("base.isc", "<Scene><Actor Name='c'/></Scene>"u8.ToArray()),
                ("last.xml", "<Scene><Actor Name='d'/></Scene>"u8.ToArray()),
                ("a", Light(1)), ("b", Light(1)), ("c", Light(1)), ("d", Light(1)));
            Check(scene.Actors.Select(item => item.Name).SequenceEqual(["a", "b", "c", "d"]));
        });
        runner.Test("Scene XML enforces reference forms, document safety and the shared scene limit", () =>
        {
            const string xml = "<Scene><reference filename='more.xml' node='Scene'/></Scene>";
            string[] invalid = ["<Scene>", "<Music/>", "<!DOCTYPE Scene><Scene/>", "<Scene xmlns='x'/>"];
            foreach (string bad in invalid)
                Check(Throws<MalformedDataException>(() =>
                    ReadScene(xml, ("more.xml", Encoding.UTF8.GetBytes(bad)))).ResourcePath == "more.xml");
            Throws<KeyNotFoundException>(() => ReadScene(xml));
            Throws<MalformedDataException>(() => ReadScene("<Scene><reference filename='../x.xml' node='Scene'/></Scene>"));
            Throws<UnsupportedFormatException>(() => ReadScene("<Scene><reference filename='x.xml' node='Other'/></Scene>"));
            Throws<UnsupportedFormatException>(() => ReadScene("<Scene><reference filename='sub/x.xml' node='Scene'/></Scene>"));
            Throws<UnsupportedFormatException>(() => ReadScene("<Scene><reference filename='x.xml' node='Scene' mode='x'/></Scene>"));
            string links = string.Concat(Enumerable.Range(0, 128).Select(i => $"<reference filename='{i}.xml' node='Scene'/>"));
            Throws<UnsupportedFormatException>(() => ReadScene($"<Scene>{links}</Scene>"));
        });
        runner.Test("Characters and XML actors resolve inherited points without losing occurrences", () =>
        {
            SceneDeclarations scene = ReadScene("""
                <Scene>
                  <Actor Name="a" Location="P"/>
                  <Actor Name="b" Location="p"/>
                  <Actor Type="scripted" Location="p" Extras="extra.xml"/>
                  <Actor Type="sound-fake3d" Location="p" Extras="extra.xml"/>
                  <reference filename="base.isc" node="Scene"/>
                </Scene>
                """, ("base.isc", "<Scene><Point Name='p' Position='1 2 3' Direction='0 1 0'/></Scene>"u8.ToArray()),
                ("a", Character(4)), ("b", Character(5)), ("extra.xml", "<Extras/>"u8.ToArray()));
            ScenePoint point = scene.Points.Single();
            Check(scene.Actors.Count == 2 && scene.Actors.All(item => item.Location == point));
            Check(scene.TypedActors.SequenceEqual([new SceneTypedActor("scripted", "extra.xml", point),
                new SceneTypedActor("sound-fake3d", "extra.xml", point)]));
        });
        runner.Test("Actor locations cannot borrow a parent point or select ambiguous matches", () =>
        {
            const string point = "<Point Name='p' Position='1 2 3' Direction='0 0 1'/>";
            const string actor = "<Actor Name='a' Location='p'/>";
            Throws<MalformedDataException>(() => ReadScene($"<Scene>{point}<reference filename='b.isc' node='Scene'/></Scene>",
                ("b.isc", Encoding.UTF8.GetBytes($"<Scene>{actor}</Scene>")), ("a", Character(4))));
            Throws<UnsupportedFormatException>(() => ReadScene($"<Scene>{point}{point}{actor}</Scene>", ("a", Character(5))));
            const string typed = "<Scene><Actor Type='scripted' Location='p' Extras='x.xml'/></Scene>";
            Check(ReadScene(typed, ("x.xml", "<Extras/>"u8.ToArray())).MissingReferences.Single().Kind == "typed-actor-point");
            Throws<MalformedDataException>(() => ReadScene(typed, ("x.xml", "<!DOCTYPE Extras><Extras/>"u8.ToArray())));
        });
        runner.Test("ISC follows base links once and preserves stored keys and occurrences", () =>
        {
            SceneDeclarations scene = ReadScene("""
                <Scene>
                  <reference filename="BASE.isc" node="Scene"/>
                  <reference filename="music.xml" node="Music"/>
                  <Actor Name="box"/>
                </Scene>
                """, ("base.isc", """
                <Scene>
                  <reference filename="ROOM.ISC" node="Scene"/>
                  <Level> shell </Level>
                  <Actor Name="box" StaticID="2"/>
                  <Actor Name="lamp"/>
                  <Point Name="start" Position="-2.5  1 3" Direction="0 0 1"/>
                </Scene>
                """u8.ToArray()), ("shell", [6, .. "a.mesh"u8]), ("box", StaticActor("alias.mesh")), ("lamp", Light(1)));
            Check(scene.Levels.Single() == new SceneLevel("shell", "a.mesh"));
            Check(scene.Actors.Count == 3 && scene.Actors[0].Name == "box");
            Check(scene.Actors[1].Actor.GeometryName == "alias.mesh" && scene.Actors[2].Actor.RecordType == 1);
            Check(scene.Points.Single() == new ScenePoint("start", new Vector3(-2.5f, 1, 3), Vector3.UnitZ));
        });
        runner.Test("ISC rejects malformed XML, DTDs and unsafe links", () =>
        {
            string[] invalidDocuments = ["<Scene>", "<Music/>", "<!DOCTYPE Scene><Scene/>",
                "<Scene><Actor/></Scene>", "<Scene><Level><Actor>box</Actor></Level></Scene>",
                "<Scene><reference filename='../a.isc' node='Scene'/></Scene>"];
            foreach (string xml in invalidDocuments)
                Check(Throws<MalformedDataException>(() => ReadScene(xml)).ResourcePath == "room.isc");
        });
        runner.Test("ISC requires finite triples", () =>
        {
            string[] invalidVectors = ["0 1", "1 2 3 4", "0 NaN 1", "0 1 1e100", "0 1,2 3"];
            foreach (string value in invalidVectors)
                Throws<MalformedDataException>(() =>
                    ReadScene($"<Scene><Point Name='p' Position='0 0 0' Direction='{value}'/></Scene>"));
        });
        runner.Test("ISC distinguishes missing records and unsupported variants", () =>
        {
            Throws<KeyNotFoundException>(() => ReadScene("<Scene><Level>absent</Level></Scene>"));
            Throws<KeyNotFoundException>(() => ReadScene("<Scene><Land>absent</Land></Scene>"));
            Throws<KeyNotFoundException>(() => ReadScene("<Scene><reference filename='absent.isc' node='Scene'/></Scene>"));
            Throws<UnsupportedFormatException>(() => ReadScene("<Scene><Actor Type='effect'/></Scene>"));
            UnsupportedFormatException error = Throws<UnsupportedFormatException>(() =>
                ReadScene("<Scene><Actor Name='new'/></Scene>", ("new", [42, 0, 0, 0])));
            Check(error.ResourcePath == "new" && error.Offset > 0);
        });
        runner.Test("ISC limits the total number of declarations", () =>
        {
            const string point = "<Point Name='p' Position='0 0 0' Direction='1 0 0'/>";
            string xml = "<Scene>" + string.Concat(Enumerable.Repeat(point, 8193)) + "</Scene>";
            Throws<UnsupportedFormatException>(() => ReadScene(xml));
        });
        runner.Test("OSC static groups come from Extras, independently of actor and file names", () =>
        {
            const string xml = "<Scene><Actor Name='wall' Extras='district.xml'/><Actor Name='lamp'/></Scene>";
            static SceneDeclarations Read(string extras) => ReadSceneAt("town.osc", xml,
                ("wall", StaticActor()), ("lamp", StaticActor()), ("district.xml", System.Text.Encoding.UTF8.GetBytes(extras)));
            Check(Read("<Extras><Group id='12'/></Extras>").Actors is [{ GroupId: 12 }, { GroupId: null }]);
            Throws<MalformedDataException>(() => Read("<Extras><Group id='-1'/></Extras>"));
            Throws<UnsupportedFormatException>(() => Read("<Extras><Group id='1'/><Group id='2'/></Extras>"));
        });
        runner.Test("OSC chain reads the Land record, Cache roots and references to other OSC files", () =>
        {
            byte[] land = LandRecord("terra.mesh");
            SceneDeclarations scene = ReadSceneAt("town.osc", """
                <Scene>
                  <reference filename="city.osc" node="Scene"/>
                  <Actor Name="a" Extras="x.xml"/>
                </Scene>
                <Cache>
                  <reference filename="city.osc" node="Cache"/>
                </Cache>
                """, ("city.osc", "<Scene><Name>city</Name><Group id='0'/><reference filename='CITY_BASE.OSC' node='Scene'/></Scene>\n<Cache/>"u8.ToArray()),
                ("city_base.osc", "<Scene><Land>zterra</Land><Actor Name='a'/><Map filename='x.map'/></Scene>"u8.ToArray()),
                ("zterra", land), ("a", StaticActor()), ("x.xml", "<Extras/>"u8.ToArray()));
            Check(scene.Lands.Single() == new SceneLand("zterra", "terra.mesh"));
            Check(scene.Actors.Select(a => a.Name).SequenceEqual(["a", "a"]) && scene.Levels.Count == 0);
            Throws<ArgumentException>(() => ReadSceneAt("town.txt", "<Scene/>"));
            Throws<ArgumentException>(() => ReadSceneAt("town.xml", "<Scene/>"));
            Throws<UnsupportedFormatException>(() => ReadSceneAt("town.osc",
                "<Scene><reference filename='b.txt' node='Scene'/></Scene>"));
        });
        runner.Test("OSC allows only Cache elements after the first Scene root", () =>
        {
            foreach (string tail in (string[])["<Cache/>", "<Cache/>\n<!-- c -->\n<Cache><a/></Cache>\n"])
                Check(ReadSceneAt("a.osc", "<Scene><Point Name='p' Position='0 0 0' Direction='1 0 0'/></Scene>\n" + tail)
                    .Points.Count == 1);
            foreach (string tail in (string[])["<Scene/>", "<Other/>", "text", "<cache/>", "<Cache xmlns='x'/>", "<Cache>", "<?xml version='1.0'?>"])
                Check(Throws<MalformedDataException>(() => ReadSceneAt("a.osc", "<Scene/>" + tail)).ResourcePath == "a.osc");
            foreach (string head in (string[])["<Cache/><Scene/>", "text<Scene/>", "<Other/>", "", "<!DOCTYPE Scene><Scene/>",
                "<!DOCTYPE Scene [<!ENTITY e 'x'>]><Scene/>"])
                Throws<MalformedDataException>(() => ReadSceneAt("a.osc", head));
            // The same rules cover ISC roots, and a declaration still starts a document.
            Throws<MalformedDataException>(() => ReadScene("<Scene/><Scene/>"));
            Check(ReadScene("<?xml version='1.0'?><Scene/>").Points.Count == 0);
        });
        runner.Test("Bare ampersands are escaped, real references are untouched", () =>
        {
            // Point names are free text, so they show exactly what the XML parser saw.
            const string tail = " Position='0 0 0' Direction='1 0 0'/>";
            SceneDeclarations scene = ReadSceneAt("a.osc", "<Scene><Point Name='kachely&pesochnitsa_01'" + tail + "<Point Name='x&amp;y'" + tail +
                "<Point Name='&#65;&#x42;&lt;'" + tail + "<Point Name='&&amp;&'" + tail +
                "<Point Name='p &#; q &#x; &1; &a b'" + tail + "</Scene>");
            Check(scene.Points.Select(p => p.Name).SequenceEqual(
                ["kachely&pesochnitsa_01", "x&y", "AB<", "&&&", "p &#; q &#x; &1; &a b"]));
            // The escape is not applied to Extras files.
            Throws<MalformedDataException>(() => ReadScene(
                "<Scene><Point Name='p' Position='0 0 0' Direction='1 0 0'/><Actor Type='scripted' Location='p' Extras='x.xml'/></Scene>",
                ("x.xml", "<Extras a='b&c'/>"u8.ToArray())));
        });
        runner.Test("Dangling references in the original data are recorded and skipped", () =>
        {
            const string point = "<Point Name='p' Position='0 0 0' Direction='1 0 0'/>";
            // 1. A door whose Extras file is missing keeps an unknown lock state.
            SceneDeclarations scene = ReadScene("<Scene><Actor Name='door' Extras='gone.xml'/></Scene>", ("door", Door()));
            Check(scene.Actors.Single().IsLocked == null);
            Check(scene.MissingReferences.Single() == new SceneMissingReference("door-extras", "gone.xml", "room.isc"));
            // 2. A typed actor whose point is not in the chain is skipped. Resolvable ones stay.
            scene = ReadScene("<Scene>" + point + "<Actor Type='scripted' Location='nowhere' Extras='x.xml'/>" +
                "<Actor Type='scripted' Location='p' Extras='x.xml'/></Scene>", ("x.xml", "<Extras/>"u8.ToArray()));
            Check(scene.TypedActors.Count == 1 && scene.TypedActors[0].Location.Name == "p");
            Check(scene.MissingReferences.Single() == new SceneMissingReference("typed-actor-point", "nowhere", "room.isc"));
            // 3. A named actor without a record is skipped, and the others keep their order.
            scene = ReadScene("<Scene><Actor Name='a'/><Actor Name='absent'/><Actor Name='b'/></Scene>",
                ("a", StaticActor()), ("b", StaticActor()));
            Check(scene.Actors.Select(a => a.Name).SequenceEqual(["a", "b"]));
            Check(scene.MissingReferences.Single() == new SceneMissingReference("actor-record", "absent", "room.isc"));
            scene = ReadScene("<Scene><Actor Name='a'/></Scene>", ("a", StaticActor()));
            Check(scene.MissingReferences.Count == 0);
            // Everything else stays an error: unsafe keys, a missing point of a character, a broken record or Extras.
            Throws<MalformedDataException>(() => ReadScene("<Scene><Actor Name='../a'/></Scene>"));
            Throws<MalformedDataException>(() => ReadScene("<Scene><Actor Name='c' Location='nowhere'/></Scene>", ("c", Character(4))));
            Throws<MalformedDataException>(() => ReadScene("<Scene><Actor Name='a'/></Scene>", ("a", [])));
            Throws<MalformedDataException>(() => ReadScene("<Scene><Actor Name='door' Extras='bad.xml'/></Scene>",
                ("door", Door()), ("bad.xml", "<Scene/>"u8.ToArray())));
        });
        runner.Test("Missing references are bounded", () =>
        {
            string Actors(int count) => "<Scene>" + string.Concat(Enumerable.Range(0, count).Select(i => $"<Actor Name='m{i}'/>")) + "</Scene>";
            Check(ReadScene(Actors(256)).MissingReferences.Count == 256);
            Throws<UnsupportedFormatException>(() => ReadScene(Actors(257)));
        });
        runner.Test("Land records need a key and exactly two framed blocks", () =>
        {
            Check(SceneActorParser.ParseLandGeometryName(LandRecord("terra.mesh")) == "terra.mesh");
            byte[] valid = LandRecord("t");
            for (int length = 0; length < valid.Length; length++)
                Throws<MalformedDataException>(() => SceneActorParser.ParseLandGeometryName(valid.AsSpan(0, length)));
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandGeometryName([.. valid, 0]));
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandGeometryName([1, 116, 0, 0, 0, 0, 1, 0, 0, 0, 1]));
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandGeometryName([1, 116, 255, 255, 255, 127, 1]));
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandGeometryName([1, 116, 1, 0, 0, 0, 1]));
            Throws<MalformedDataException>(() => SceneActorParser.ParseLandGeometryName([0, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1]));
            Throws<UnsupportedFormatException>(() => SceneActorParser.ParseLandGeometryName([3, .. "a/b"u8, 1, 0, 0, 0, 1, 1, 0, 0, 0, 1]));
            Check(Throws<MalformedDataException>(() =>
                ReadSceneAt("a.osc", "<Scene><Land>z</Land></Scene>", ("z", [1, 116]))).ResourcePath == "z");
            // Land counts toward the declaration limit.
            const string point = "<Point Name='p' Position='0 0 0' Direction='1 0 0'/>";
            Throws<UnsupportedFormatException>(() => ReadSceneAt("a.osc",
                "<Scene>" + string.Concat(Enumerable.Repeat(point, 8192)) + "<Land>z</Land></Scene>"));
        });
        runner.Test("Level links require exactly one complete name", () =>
        {
            foreach (byte[] bytes in new byte[][] { [], [0], [2, 65], [1, 65, 66] })
                Check(Throws<MalformedDataException>(() =>
                    ReadScene("<Scene><Level>shell</Level></Scene>", ("shell", bytes))).ResourcePath == "shell");
        });

        // The placement parser checks only the framing of the two compressed blocks.
        byte[] pair = [1, 0, 0, 0, 42, 2, 0, 0, 0, 10, 11];
        byte[] twoSurfaces = StaticActor(trailer: [0, 0, .. pair, 0, 0, 0, 0, 0, .. pair]);
        byte[] surface = [20, 0, 0, 0, .. StaticActor()[4..28], .. pair];
        byte[] box = [8, 0, 0, 0, .. Door()[4..64], 3, .. "box"u8];

        runner.Test("Planar actors preserve the stored axes and key", () =>
        {
            foreach (uint type in new uint[] { 7, 15 })
            {
                byte[] bytes = Planar(type);
                SceneActor actor = SceneActorParser.Parse(bytes);
                Check(actor.RecordType == type && actor.GeometryName == "mat");
                Check(actor.PlanarBounds == new ScenePlanarBounds(new(-4, 5), new(0.6f, -0.8f), new(0.8f, 0.6f), new(9, 10)));
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(^4), 0);
                Throws<MalformedDataException>(() => SceneActorParser.Parse(bytes));
                bytes = Planar(type);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(^16), 0);
                Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(bytes));
            }
            byte[] invalid = Planar(15);
            invalid[4] = 2;
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(invalid));
        });
        runner.Test("Only type 5 stores a head affine and independent scale", () =>
        {
            Check(SceneActorParser.Parse(Character(4)).HeadTransform == null);
            byte[] bytes = Character(5);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(^64), -0.5f);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(^4), 1.25f);
            var expected = Matrix4x4.CreateTranslation(10, 0, 0);
            expected.M12 = -0.5f;
            Check(SceneActorParser.Parse(bytes).HeadTransform == new SceneHeadTransform(expected, 1.25f));
        });

        runner.Test("Characters check flags, movement entries and affine framing", () =>
        {
            foreach (uint type in new uint[] { 4, 5 })
            {
                byte[] bytes = Character(type);
                SceneActor actor = SceneActorParser.Parse(bytes);
                Check(actor.RecordType == type && actor.GeometryName == "unit" && actor.DoorTransform == null);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(^4), float.NaN);
                Throws<MalformedDataException>(() => SceneActorParser.Parse(bytes));
                bytes = Character(type);
                bytes[12] = 2;
                Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(bytes));
            }
            byte[] data = Character(4);
            byte[] prefix = data[..18];
            Check(SceneActorParser.Parse([.. prefix, 0, 0, 0, 0]).RecordType == 4);
            Check(SceneActorParser.Parse([.. prefix, 1, 0, 0, 0, .. data[22..31]]).RecordType == 4);
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse([.. prefix, 3, 0, 0, 0]));
            data[23] = (byte)'x';
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(data));
            data = Character(5);
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(34), 1f);
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(data));
        });
        runner.Test("Sampled actors distinguish the leading track and reject impossible counts", () =>
        {
            foreach (uint type in new uint[] { 16, 17 })
            {
                byte[] data = Tracks(type);
                SceneActor actor = SceneActorParser.Parse(data);
                Check(actor.RecordType == type && actor.GeometryName == "rig" && actor.FirstSamplePosition == new Vector3(3, 4, -5));
                foreach (int offset in new[] { 8, type == 17 ? 84 : 12, data.Length - 68 })
                {
                    data = Tracks(type);
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), uint.MaxValue);
                    Throws<MalformedDataException>(() => SceneActorParser.Parse(data));
                }
            }
        });
        runner.Test("Box, plane volume and paired surface records have distinct bounds and links", () =>
        {
            SceneActor item = SceneActorParser.Parse(box);
            Check(item.RecordType == 8 && item.GeometryName == "box" && item.HalfExtents == new Vector3(1, 2, 3));
            Check(item.BoxAxes.SequenceEqual([Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ]));
            SceneActor volume = SceneActorParser.Parse(Volume());
            Check(volume.RecordType == 11 && volume.Center == new Vector3(1, 2, 3) && volume.GeometryName == null);
            SceneActor hidden = SceneActorParser.Parse(surface);
            Check(hidden.RecordType == 20 && hidden.Center == volume.Center && hidden.GeometryName == null);
            Check(hidden.HalfExtents == new Vector3(4, 5, 6));
            byte[] invalid = Volume();
            BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(20), uint.MaxValue);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(invalid));
            invalid = Volume();
            BinaryPrimitives.WriteSingleLittleEndian(invalid.AsSpan(24), 0);
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(invalid));
            Throws<MalformedDataException>(() => SceneActorParser.Parse([.. box[..52], 0, 0, 0, 0, .. box[56..]]));
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse([.. box[..28], .. box[16..28], .. box[40..]]));
            Throws<MalformedDataException>(() => SceneActorParser.Parse([.. surface[..28], 255, 255, 255, 255, .. pair]));
        });
        runner.Test("Corona extras are framed separately from light positions", () =>
        {
            Check(SceneActorParser.Parse(WithCorona(1)).LightPositions.Single().X == 8);
            Check(SceneActorParser.Parse(WithCorona(2)).LightPositions.Single().X == 1);
            foreach (uint type in new uint[] { 1, 2 })
            {
                SceneLightCorona corona = SceneActorParser.Parse(WithCorona(type)).Coronas.Single();
                Check(corona.Size == 2 && corona.Position == new Vector3(1, 0, 0));
            }
            Check(SceneActorParser.Parse(Light(1)).Coronas.Count == 0);
            byte[] invalid = WithCorona(1);
            invalid[45] = (byte)'x';
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(invalid));
            invalid = WithCorona(2);
            BinaryPrimitives.WriteSingleLittleEndian(invalid.AsSpan(55), float.NaN);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(invalid));
        });

        runner.Test("Static actor fields keep the stored frame and key", () =>
        {
            SceneActor actor = SceneActorParser.Parse(StaticActor("Model"));
            Check(actor.RecordType == 0 && actor.GeometryName == "Model");
            Check(actor.Center == new Vector3(1, 2, 3) && actor.HalfExtents == new Vector3(4, 5, 6));
            Check(actor.ThirdVector == new Vector3(7, 8, 9) && actor.DoorTransform is null);
            Check(actor.LightPositions.Count == 0);
        });
        runner.Test("Static actor accepts the observed block sequences", () =>
        {
            foreach (byte[] trailer in new byte[][] { [0, 1], [1, 0, .. pair, 5, 0, 0, 0], [0, 0, .. pair, 0, 0, 0, 0, 1] })
                Check(SceneActorParser.Parse(StaticActor(trailer: trailer)).GeometryName == "box.mesh");
            Check(SceneActorParser.Parse(twoSurfaces).RecordType == 0);
        });
        runner.Test("Scene actor rejects every truncation and surplus data", () =>
        {
            foreach (byte[] data in new[] { StaticActor(), twoSurfaces, Light(1), Light(2, 2), Door(),
                Character(4), Character(5), Planar(7), box, Volume(), Planar(15), Tracks(16), Tracks(17),
                surface, WithCorona(1), WithCorona(2) })
            {
                for (int length = 0; length < data.Length; length++)
                    Throws<MalformedDataException>(() => SceneActorParser.Parse(data.AsSpan(0, length)));
                Throws<MalformedDataException>(() => SceneActorParser.Parse([.. data, 0]));
            }
        });
        runner.Test("Static actor validates geometry names", () =>
        {
            Throws<MalformedDataException>(() => SceneActorParser.Parse(StaticActor("")));
            Throws<MalformedDataException>(() => SceneActorParser.Parse(StaticActor("bad\nkey")));
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(StaticActor("../file")));
        });
        runner.Test("Static actor rejects non-finite fields and invalid extents", () =>
        {
            byte[] data = StaticActor();
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(16), -1f);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(data));
            data = StaticActor();
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(36), float.NaN);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(data));
        });
        runner.Test("Actor block size cannot overflow", () =>
        {
            Throws<MalformedDataException>(() => SceneActorParser.Parse(StaticActor(trailer: [1, 0, 255, 255, 255, 255])));
            Throws<MalformedDataException>(() => SceneActorParser.Parse(StaticActor(trailer: [1, 0, 0, 0, 0, 0])));
        });
        runner.Test("Unknown actor variants remain unsupported", () =>
        {
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse([3, 0, 0, 0]));
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(StaticActor(trailer: [2, 1])));
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(StaticActor(trailer: [0, 0, .. pair, 9, 0, 0, 0])));
            byte[] light = Light(1);
            light[36] = 1;
            Throws<MalformedDataException>(() => SceneActorParser.Parse(light));
        });
        runner.Test("Single and grouped lights exclude duplicate group center", () =>
        {
            Check(SceneActorParser.Parse(Light(1)).LightPositions.Single() == new Vector3(8, 0, 0));
            SceneActor group = SceneActorParser.Parse(Light(2, 2));
            Check(group.Center.X == 8 && group.GeometryName is null);
            Check(group.LightPositions.SequenceEqual([Vector3.UnitX, 2 * Vector3.UnitX]));
        });
        runner.Test("Light count is bounded before allocation", () =>
        {
            byte[] data = Light(2);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(data));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), uint.MaxValue);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(data));
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(Light(2, 4097)));
        });
        runner.Test("Light headers and member parameters are checked", () =>
        {
            var expected = new SceneLight(0xff123456, 0.001f, 0.5f, 100, 42);
            Check(SceneActorParser.Parse(Light(1)).Light == expected);
            byte[] bytes = Light(2, 1);
            Check(SceneActorParser.Parse(bytes).Light == expected);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(64), 99);
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(bytes));
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(64), float.NaN);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(bytes));
            foreach ((int offset, float value) in new[] { (20, -1f), (24, 0f), (24, 1f), (28, 0f), (28, float.NaN) })
            {
                bytes = Light(1);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(offset), value);
                Throws<MalformedDataException>(() => SceneActorParser.Parse(bytes));
                bytes = Light(2, 1);
                // The same triple starts at +20 in the header and +56 in the first member.
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(56 + (offset - 20)), value);
                Throws<MalformedDataException>(() => SceneActorParser.Parse(bytes));
            }
        });
        runner.Test("Scenes expose script names and declared Extras", () =>
        {
            const string xml = "<Scene><Script> a.bin </Script><Script/><Actor Name='lamp' Extras='light.xml'/><Actor Name='plain'/></Scene>";
            SceneDeclarations scene = ReadScene(xml, ("lamp", StaticActor()), ("plain", StaticActor()));
            Check(scene.Scripts.SequenceEqual(["a.bin"]));
            Check(scene.Actors.Select(actor => actor.Extras).SequenceEqual(["light.xml", null]));
        });
        runner.Test("ISC reads ambient and resolves lock state only for doors", () =>
        {
            const string xml = "<Scene><Ambient>10 20 30</Ambient><Actor Name='door' Extras='lock.xml'/></Scene>";
            Check(ReadScene(xml, ("door", StaticActor())).Actors.Single().IsLocked == null);
            Check(ReadScene(xml, ("door", Door())).MissingReferences.Single().Kind == "door-extras");
            for (int flag = 0; flag <= 1; flag++)
            {
                string extra = $"<Extras><Properties><locked type='int'>{flag}</locked></Properties></Extras>";
                SceneDeclarations scene = ReadScene(xml, ("door", Door()), ("lock.xml", Encoding.UTF8.GetBytes(extra)));
                Check(scene.Ambient == new Vector3(10, 20, 30) && scene.Actors.Single().IsLocked == (flag == 1));
            }
            Check(ReadScene(xml, ("door", Door()), ("lock.xml", "<Extras/>"u8.ToArray())).Actors.Single().IsLocked == null);
            const string otherType = "<Extras><Properties><locked type='string'>0</locked></Properties></Extras>";
            var error = Throws<UnsupportedFormatException>(() =>
                ReadScene(xml, ("door", Door()), ("lock.xml", Encoding.UTF8.GetBytes(otherType))));
            Check(error.ResourcePath == "lock.xml");
            Throws<MalformedDataException>(() => ReadScene(xml, ("door", Door()),
                ("lock.xml", "<Extras><Properties><locked>2</locked></Properties></Extras>"u8.ToArray())));
            Throws<MalformedDataException>(() => ReadScene("<Scene><Ambient>0 -1 256</Ambient></Scene>"));
            Throws<UnsupportedFormatException>(() =>
                ReadScene("<Scene><Ambient>1 2 3</Ambient><Ambient>4 5 6</Ambient></Scene>"));
        });
        runner.Test("Ambient and door flags require plain text from bounded XML", () =>
        {
            Throws<MalformedDataException>(() => ReadScene("<Scene><Ambient><rgb>1 2 3</rgb></Ambient></Scene>"));
            const string scene = "<Scene><Actor Name='door' Extras='lock.xml'/></Scene>";
            string[] invalidExtras = [
                "<Extras><Properties><locked><value>0</value></locked></Properties></Extras>",
                "<Extras><Properties><locked>0</locked><locked>1</locked></Properties></Extras>",
                "<!DOCTYPE Extras><Extras/>", "<Scene/>"];
            foreach (string xml in invalidExtras)
            {
                var error = Throws<MalformedDataException>(() =>
                    ReadScene(scene, ("door", Door()), ("lock.xml", Encoding.UTF8.GetBytes(xml))));
                Check(error.ResourcePath == "lock.xml");
            }
        });
        runner.Test("Door group uses checked textured geometry and exact trailer", () =>
        {
            var data = new byte[99 + 5 + 13 + 3 * 18 + 6 + 60];
            data[0] = data[8] = 1;
            data[13] = 5;
            "a.tex"u8.CopyTo(data.AsSpan(14));
            data[20] = 3;
            data[24] = 1;
            data[104] = 1;
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(105), 2f);
            BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(117), -15);
            data[^64] = 1;
            data[^62] = 2;
            var group = DoorMeshParser.Parse(data).Groups.Single();
            Check(group.TextureName == "a.tex" && group.Positions[0] == new Vector3(0.5f, 0, 0));
            for (int i = 0; i < data.Length; i++)
                Throws<MalformedDataException>(() => DoorMeshParser.Parse(data.AsSpan(0, i)));
            Throws<MalformedDataException>(() => DoorMeshParser.Parse([.. data, 0]));
            data[104] = 0;
            Throws<UnsupportedFormatException>(() => DoorMeshParser.Parse(data));
            data[104] = 1;
            data[^62] = 3;
            var badIndex = Throws<MalformedDataException>(() => DoorMeshParser.Parse(data, "door.mesh", 1000));
            Check(badIndex.ResourcePath == "door.mesh" && badIndex.Offset == 1000 + data.Length - 62);
            data[^62] = 2;
            data[14] = (byte)'/';
            var badKey = Throws<UnsupportedFormatException>(() => DoorMeshParser.Parse(data, "door.mesh", 1000));
            Check(badKey.ResourcePath == "door.mesh" && badKey.Offset == 1013);
            data[14] = (byte)'a';
            data[8] = 17;
            Throws<UnsupportedFormatException>(() => DoorMeshParser.Parse(data));
            data[8] = 1;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), uint.MaxValue);
            Throws<MalformedDataException>(() => DoorMeshParser.Parse(data));
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), uint.MaxValue);
            Throws<MalformedDataException>(() => DoorMeshParser.Parse(data));
        });
        runner.Test("Door matrix acts on row vectors", () =>
        {
            byte[] data = Door();
            SceneActor actor = SceneActorParser.Parse(data);
            Check(actor.HalfExtents == new Vector3(1, 2, 3));
            Check(actor.Door == new SceneDoor(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ,
                Vector3.UnitX * 5, Vector3.UnitY, -Vector3.UnitZ, 1.5f, -1f));
            Check(actor.GeometryName == "gate" && actor.RecordType == 6);
            Check(Vector3.Transform(Vector3.One, actor.DoorTransform!.Value) == new Vector3(11, 1, 1));
            byte[] invalid = Door();
            BinaryPrimitives.WriteSingleLittleEndian(invalid.AsSpan(76), 1f);
            Throws<UnsupportedFormatException>(() => SceneActorParser.Parse(invalid));
            BinaryPrimitives.WriteSingleLittleEndian(invalid.AsSpan(52), -1f);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(invalid));
            BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(64), float.PositiveInfinity);
            Throws<MalformedDataException>(() => SceneActorParser.Parse(data));
        });
    }
}
