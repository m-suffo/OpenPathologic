using System.Text;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Vfs;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

internal static class SoundTests
{
    internal static void Run(TestRunner runner)
    {
        const string ambient = "<Extras><stream_sounds><a>x.ogg</a><b>y.ogg</b></stream_sounds><morning/><region/>" +
            "<refdist>12.5</refdist><dist>30</dist><mindelay>2</mindelay><maxdelay>4</maxdelay></Extras>";
        runner.Test("ambient sound: variants, flags and ranges", () =>
        {
            AmbientSound sound = AmbientSound.Parse("test", Encoding.UTF8.GetBytes(ambient));
            Check(sound.Files["a"] == "x.ogg" && sound.Files["b"] == "y.ogg");
            Check(sound.Flags.SequenceEqual(["morning", "region"]));
            Check(sound is { ReferenceDistance: 12.5f, Distance: 30, MinDelay: 2, MaxDelay: 4 });
        });
        runner.Test("ambient sound: reject duplicate keys and invalid ranges", () =>
        {
            foreach (string bad in new[] { ambient.Replace("<b>y.ogg</b>", "<A>z</A>", StringComparison.Ordinal),
                ambient.Replace("30", "NaN", StringComparison.Ordinal), ambient.Replace("30", "10", StringComparison.Ordinal),
                ambient.Replace(">4<", ">1<", StringComparison.Ordinal) })
                Throws<MalformedDataException>(() => AmbientSound.Parse("test", Encoding.UTF8.GetBytes(bad)));
        });
        runner.Test("sound table: world, shared and Extras shapes, keys ignore case", () =>
        {
            SoundTable world = SoundTableReader.Parse("sounds.xml", "<sounds>\n<Thunder1> t1.ogg </Thunder1><bell>bell.ogg</bell></sounds>"u8);
            Check(world.Name == "sounds.xml" && world.Entries.Count == 2);
            Check(world.Entries["thunder1"] == "t1.ogg" && world.Entries["BELL"] == "bell.ogg");
            SoundTable extras = SoundTableReader.Parse("door.xml",
                "<Extras><usable/><Sounds><door_closed>dc.ogg</door_closed></Sounds><Script>x.bin</Script></Extras>"u8);
            Check(extras.Entries.Count == 1 && extras.Entries["door_closed"] == "dc.ogg");
            Check(SoundTableReader.Parse("steps.xml", "<Sounds><step_wood1>w.ogg</step_wood1></Sounds>"u8).Entries["step_wood1"] == "w.ogg");
            Check(SoundTableReader.Parse("bed.xml", "<Extras><usable/></Extras>"u8).Entries.Count == 0);
        });
        runner.Test("sound table: invalid XML, duplicates, empty values, other roots, DTDs", () =>
        {
            Throws<MalformedDataException>(() => SoundTableReader.Parse("a", "<sounds><a>x.ogg</sounds>"u8));
            Throws<MalformedDataException>(() => SoundTableReader.Parse("a", "<sounds><a>x.ogg</a><A>y.ogg</A></sounds>"u8));
            Throws<MalformedDataException>(() => SoundTableReader.Parse("a", "<sounds><a>  </a></sounds>"u8));
            Throws<UnsupportedFormatException>(() => SoundTableReader.Parse("a", "<Other/>"u8));
            Throws<UnsupportedFormatException>(() => SoundTableReader.Parse("a", new byte[(1 << 20) + 1]));
            Throws<MalformedDataException>(() => SoundTableReader.Parse("a",
                "<!DOCTYPE sounds [<!ENTITY e \"x\">]><sounds><a>&e;</a></sounds>"u8));
        });
        runner.Test("sound resolver: table order, named table, file-name fallback and misses", () =>
        {
            string path = Path.Combine(Path.GetTempPath(), $"openpathologic-sound-{Guid.NewGuid():N}.vfs");
            try
            {
                File.WriteAllBytes(path, BuildArchive(("a.ogg", "AAAA"), ("Shared/b.ogg", "BB"), ("plain.ogg", "C")));
                using VfsArchive archive = VfsArchive.Open(path);
                var first = new SoundTable("first.xml", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                { ["k"] = "a.ogg", ["gone"] = "missing.ogg" });
                var second = new SoundTable("second.xml", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                { ["k"] = "shared\\B.ogg", ["gone"] = "plain.ogg" });
                var resolver = new SoundResolver(archive, [first, second]);
                SoundMatch? match = resolver.Resolve("K");
                Check(match == new SoundMatch("K", "a.ogg", 4, "first.xml"));
                Check(resolver.Resolve("k", "SECOND.xml") == new SoundMatch("k", "Shared/b.ogg", 2, "second.xml"));
                Check(resolver.CountTargets("k") == 2 && resolver.CountTargets("none") == 0);
                // A table entry whose file is absent does not stop the search.
                Check(resolver.Resolve("gone")?.Table == "second.xml");
                Check(resolver.Resolve("plain") == new SoundMatch("plain", "plain.ogg", 1, SoundResolver.DirectTableName));
                Check(resolver.Resolve("plain", "first.xml") == null && resolver.Resolve("nothing") == null);
                Throws<ArgumentException>(() => resolver.Resolve(""));
            }
            finally { File.Delete(path); }
        });
        runner.Test("music: own, shared and inherited nodes of a scene, and districts", () => Music(scenes =>
        {
            MusicTheme own = MusicReader.ReadScene(scenes, "own.isc")!;
            Check(own.Main == "own.ogg" && own.Attacks is ["a1.ogg", "a2.ogg"]);
            Check(MusicReader.ReadScene(scenes, "day.isc") is { Main: "shop.ogg", Attacks.Count: 0 });
            Check(MusicReader.ReadScene(scenes, "plain.isc") == null);
            var districts = MusicReader.ReadDistricts(scenes);
            Check(districts.Count == 1 && districts[7]["day"].Main == "d.ogg" && districts[7]["night"].Attacks.Single() == "f.ogg");
        }));
        runner.Test("music: repeated districts and categories", () =>
        {
            string[] bad = ["<Regions><Region id=\"1\"/><Region id=\"1\"/></Regions>", "<Regions><Region id=\"x\"/></Regions>",
                "<Regions><Region id=\"1\"><day/><day/></Region></Regions>"];
            foreach (string regions in bad)
                Music(scenes => Throws<MalformedDataException>(() => MusicReader.ReadDistricts(scenes)), regions);
        });
    }

    private static void Music(Action<VfsArchive> check, string? regions = null)
    {
        string path = Path.Combine(Path.GetTempPath(), $"openpathologic-music-{Guid.NewGuid():N}.vfs");
        try
        {
            File.WriteAllBytes(path, BuildArchive(
                ("own.isc", "<Scene><Music><general><music> own.ogg </music><agressive1>a1.ogg</agressive1><agressive2>a2.ogg</agressive2></general></Music></Scene><Cache/>"),
                ("day.isc", "<Scene><reference filename=\"shop.isc\" node=\"Scene\"/></Scene>"),
                ("shop.isc", "<Scene><reference filename=\"plain.isc\" node=\"Scene\"/><reference filename=\"music.xml\" node=\"Music\"/></Scene>"),
                ("music.xml", "<Music><Music><general><music>shop.ogg</music></general></Music></Music>"),
                ("plain.isc", "<Scene><reference filename=\"day.isc\" node=\"Other\"/></Scene>"),
                ("regions.xml", regions ?? "<Regions><Region id=\"7\"><day><music>d.ogg</music></day><night><agressive1>f.ogg</agressive1></night></Region></Regions>")));
            using VfsArchive scenes = VfsArchive.Open(path);
            check(scenes);
        }
        finally { File.Delete(path); }
    }

    // LP1C archive with no child directory: signature, child count 0, entry count, records, payloads.
    private static byte[] BuildArchive(params (string Name, string Content)[] files)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer, Encoding.UTF8, leaveOpen: true);
        int indexSize = 12 + files.Sum(file => 1 + file.Name.Length + 16);
        writer.Write("LP1C"u8);
        writer.Write(0u);
        writer.Write((uint)files.Length);
        uint offset = (uint)indexSize;
        foreach ((string name, string content) in files)
        {
            writer.Write((byte)name.Length);
            writer.Write(Encoding.UTF8.GetBytes(name));
            writer.Write((uint)content.Length);
            writer.Write(offset);
            writer.Write(0u);
            writer.Write(0u);
            offset += (uint)content.Length;
        }
        foreach ((_, string content) in files) writer.Write(Encoding.UTF8.GetBytes(content));
        return buffer.ToArray();
    }
}
