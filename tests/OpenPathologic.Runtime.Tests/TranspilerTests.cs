using System.Diagnostics;
using System.Text;
using OpenPathologic.Formats.Scenes;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime.Tests;

internal static class TranspilerTests
{
    internal static void Generate()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            WriteArchive(folder, "Trace");
            Run(folder, 0);
            string path = Path.Combine(folder.FullName, "out", "ImportedScene.g.cs");
            string source = File.ReadAllText(path);
            if (!source.Contains("host.Trace(", StringComparison.Ordinal) ||
                !source.Contains(@"a\u0022b", StringComparison.Ordinal) ||
                source.Contains("Unproven", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing translated literal or native.");
            Run(folder, 2);
            if (source != File.ReadAllText(path)) throw new InvalidOperationException("Output changed.");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void Unknown()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            WriteArchive(folder, "MissingNative");
            if (!Run(folder, 4).Contains("MissingNative", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing native name in diagnostic.");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void World()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "World.vfs", ("w.xml",
                "<World><Script>spawn.bin</Script><Scenes><Indoor>map.isc</Indoor></Scenes></World>"u8.ToArray()));
            Archive(folder, "Scenes.vfs", ("map.isc", "<Scene><Name>lab</Name></Scene>"u8.ToArray()));
            using var worlds = VfsArchive.Open(Path.Combine(folder.FullName, "World.vfs"));
            using var scenes = VfsArchive.Open(Path.Combine(folder.FullName, "Scenes.vfs"));
            var services = new WorldStart(WorldReader.Read(worlds, scenes, "w.xml"), _ => [], _ => { });
            if (services.GetSceneByName("LAB") != "map.isc") throw new InvalidOperationException("Wrong indoor key.");
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("spawn.bin", Start()));
            Run(folder, 4, "--world-start", "w.xml", "0"); // Entry
            Run(folder, 4, "--world-start", "w.xml", "5"); // Interior instruction
            Run(folder, 0, "--world-start", "w.xml", "3");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "spawn.bin", "R3([])", "services.Call(\"FindActor\"", "services.Call(\"GetSceneByName\"",
                "services.GetLocator(", "= v[2];", "services.Call(\"Teleport\"", "pad" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated world operation.");
            if (source.Contains("Forbidden", StringComparison.Ordinal))
                throw new InvalidOperationException("Emitted world entry.");
        }
        finally { folder.Delete(recursive: true); }
    }

    // ENG-83: the class and the file take the name; quests wait for their time events though none is imported.
    internal static void SecondClass()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "World.vfs", ("w.xml",
                "<World><Script>entry.bin</Script><Scenes><Indoor>map.isc</Indoor></Scenes></World>"u8.ToArray()));
            Archive(folder, "Scenes.vfs", ("map.isc", "<Scene><Name>lab</Name></Scene>"u8.ToArray()));
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("entry.bin", Entry()));
            Run(folder, 2, "--world-start", "w.xml", "--class", "bad name");
            Run(folder, 0, "--world-start", "w.xml", "--class", "Second");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "Second.g.cs"));
            if (!source.Contains("internal static class Second", StringComparison.Ordinal) ||
                !source.Contains("DispatchTimeEvent(id, hours)", StringComparison.Ordinal))
                throw new InvalidOperationException("Wrong second class.");
        }
        finally { folder.Delete(recursive: true); }
    }

    // ENG-33 D1-B: the entry, its time handler and the local routines they reach.
    internal static void WorldEntry()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "World.vfs", ("w.xml",
                "<World><Script>entry.bin</Script><Scenes><Indoor>map.isc</Indoor></Scenes></World>"u8.ToArray()));
            Archive(folder, "Scenes.vfs", ("map.isc", "<Scene><Name>lab</Name></Scene>"u8.ToArray()));
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("entry.bin", Entry()));
            Run(folder, 0, "--world-start", "w.xml");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "entry.bin", "var global = new object?[1];", "R1([])",
                "OnGameTime: (id, hours) => R0([id, hours])", "services.Call(\"SetVariable\"", "v[0] = 0;",
                "<= Convert.ToSingle(", "host.SetTimeEvent(Convert.ToInt32(", "WorldStart.Add(", "services.Loop(); goto L7;",
                "= global[0];", "global[0] = ", "services.Unproven(21, 62);", "R28(v.AsSpan(0, 0));", "host.Hold();" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated world entry operation: " + token);
        }
        finally { folder.Delete(recursive: true); }
    }

    // ENG-33 D1-D: an object factory with its entry, handler 0 and the 58, 66, 86 and 87 forms.
    internal static void Objects()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("o.bin", Object(useHandler: 0)), ("n.bin", Object(useHandler: 9)));
            Run(folder, 0, "--objects", "o.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "[\"o.bin\"] = CreateObject0", "CreateObject0(ScriptHost host, ObjectNatives services)",
                "Use: actor => R4([actor])", "host.Hold();", "services.Event(87, 0);", "services.Event(86, 0);",
                "v[0] = !WorldStart.Same(v[1], v[2]);", "v[0] = !WorldStart.Truth(v[0]);", "World => null" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated object operation: " + token);
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            if (!Run(folder, 4, "--objects", "n.bin").Contains("use handler", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing use handler diagnostic.");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void ObjectReceive()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("gate.bin", Gate(4)), ("wrong.bin", Gate(5)));
            if (!Run(folder, 4, "--objects", "wrong.bin").Contains("text handler", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing text handler diagnostic.");
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            Run(folder, 0, "--objects", "gate.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "var group = new object?[1];", "Use: actor => R1([actor])",
                "Receive: text => R7([text])", "v[0] = group[0];", "services.Trigger(args[^1], v[0]);",
                "WorldStart.Same(args[^1], v[0])", "group[0] = v[0];" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated object message operation: " + token);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static byte[] Gate(byte tag)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        byte[] pool = Encoding.Unicode.GetBytes("Zone\0");
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(1);
        writer.Write("Trigger");
        writer.Write(2);
        writer.Write(0L); // Group and entry
        writer.Write(1);
        writer.Write(1);
        writer.Write((byte)1); // Boolean group slot
        writer.Write(0);
        writer.Write(2);
        writer.Write(0);
        writer.Write(1);
        writer.Write(1);
        writer.Write((byte)5);
        writer.Write(26);
        writer.Write(7);
        writer.Write(1);
        writer.Write(tag);
        writer.Write(0);
        writer.Write(11);
        Op(80, 0);
        Op(21, 0); // 1 Use reads the gate and sends the user a text
        Op(26, 1);
        Op(20, 0);
        Op(83, 0);
        writer.Write(2);
        writer.Write((byte)0);
        writer.Write(1);
        writer.Write((byte)0);
        Op(26, 1);
        Op(80, 0);
        Op(20, 0); // 7 Receive compares its argument with the literal
        Op(39, 2);
        writer.Write(1);
        writer.Write((byte)1);
        Op(7, 1);
        writer.Write(0);
        Op(80, 1);
        return stream.ToArray();

        void Op(ushort opcode, int operand)
        {
            writer.Write(opcode);
            writer.Write(operand);
        }
    }

    internal static void NpcReceive()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("NPC_Danko_Test.bin", DialogueGate()));
            Run(folder, 0, "--objects", "NPC_Danko_Test.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "Receive: text => R8([text])", "WorldStart.Same(args[^1], v[0])",
                "R14(v.AsSpan(0, 0))", "useGroup[0] = true;", "v[0] = useGroup[0];", "group[3] = true;",
                "ObjectScript(() => A46()", "L40: A46(); return;", "services.Call(\"PlayAnimation\", a)",
                "services.WaitForAnimEnd(() => B51()); return;", "if (!WorldStart.Truth(v[0])) { B55(); return; }",
                "B50(); return;", "B60(); return;" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated dialogue gate operation: " + token);
            // The lsh probe is not called and the lsh wait is not emitted.
            if (source.Contains("lshWaitForAnimEnd", StringComparison.Ordinal) || source.Contains("R61(", StringComparison.Ordinal))
                throw new InvalidOperationException("The lsh branch was emitted.");
        }
        finally { folder.Delete(recursive: true); }
    }

    internal static void DialogueTriplets()
    {
        string source = GenerateDialogue(2);
        foreach (string token in new[] {
            "if (!WorldStart.Truth(v[0])) goto L18;", "R34(new ArraySegment<object?>(v, 0, 2));",
            "R69(new ArraySegment<object?>(v, 0, 3));", "args[^2] = v[6];",
            "R67([next, reply]); return WorldStart.Truth(groups[1][3]);",
            "R102([next, reply]); return WorldStart.Truth(groups[3][3]);",
            "L57: A63(); return;", "L92: A98(); return;", "groups[3][3] = true;"
        })
            if (!source.Contains(token, StringComparison.Ordinal))
                throw new InvalidOperationException("Missing dialogue branch operation: " + token);
        int call = source.IndexOf("R69(new ArraySegment", StringComparison.Ordinal);
        int resume = source.IndexOf("services.Dialogue.AfterStop(", call, StringComparison.Ordinal);
        if (resume < 0 || source.IndexOf("WorldStart.Same(v[0], v[1])", resume, StringComparison.Ordinal) < 0 ||
            source.Contains("services.Unproven(", StringComparison.Ordinal))
            throw new InvalidOperationException("The dispatcher must compare the returned slot after closing.");
    }

    // ENG-71: the conversation before the day test runs once, sets its mark and goes on to the day's in the same use.
    internal static void FirstMeeting()
    {
        string source = GenerateDialogue(2, meets: true);
        int from = -1;
        foreach (string token in new[] {
            "var global = services.Globals(2);", "v[0] = global[1];", "goto L18;", "R81(new ArraySegment<object?>(v, 0, 2));",
            "services.Dialogue.AfterStop(() => {", "v[0] = true;", "global[1] = v[0];", "Met(); }); return;", "L18: ;", "Met(); return;", "void Met() {",
            "R46(new ArraySegment<object?>(v, 0, 2));" })
        {
            from = source.IndexOf(token, from + 1, StringComparison.Ordinal);
            if (from < 0) throw new InvalidOperationException("Missing or out of order: " + token);
        }
        if (source.Contains("services.Unproven(", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected unproven operation.");
    }

    // ENG-85: the same meeting in a routine of its own, which the dispatcher calls first.
    internal static void CalledFirstMeeting()
    {
        string source = GenerateDialogue(2, calls: true);
        foreach (string[] order in new string[][] {
            ["R108(v.AsSpan(0, 1));", "services.Dialogue.AfterStop(() => {", "goto L22;", "R38(new ArraySegment<object?>(v, 0, 2));", "});"],
            ["void R108(Span<object?> args)", "goto L120;", "R73(new ArraySegment<object?>(v, 0, 2));", "global[1] = v[0];", "Met(); }); return;", "L120: ;", "void Met() {"] })
        {
            int from = -1;
            foreach (string token in order)
            {
                from = source.IndexOf(token, from + 1, StringComparison.Ordinal);
                if (from < 0) throw new InvalidOperationException("Missing or out of order: " + token);
            }
        }
        if (source.Contains("services.Unproven(", StringComparison.Ordinal)) throw new InvalidOperationException("Unexpected unproven operation.");
    }

    internal static void InvalidDialogueTriplet()
    {
        // The low byte alone would incorrectly select the valid second wrapper.
        string source = GenerateDialogue(258);
        foreach (string token in new[] { "Unproven(21, 81)", "Unproven(22, 79)", "Unproven(23, 82)", "R34(new ArraySegment" })
            if (!source.Contains(token, StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected handling of invalid dialogue group: " + token);
        if (source.Contains("void R69(", StringComparison.Ordinal))
            throw new InvalidOperationException("An invalid group must not make a dialogue reachable.");
    }

    private static string GenerateDialogue(int secondGroup, bool meets = false, bool calls = false)
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("NPC_Danko_Test.bin", TwoDialogues(secondGroup, meets, calls)));
            Run(folder, 0, "--objects", "NPC_Danko_Test.bin");
            return File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static byte[] TwoDialogues(int secondGroup, bool meets = false, bool calls = false)
    {
        // The first meeting puts twelve instructions before the day test, or four that call it; every later address moves with them.
        int s = meets ? 12 : calls ? 4 : 0;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(meets || calls ? 2 : 0);
        if (meets || calls) writer.Write(new byte[] { 5, 0, 1, 0 });
        byte[] pool = "IsDialogEnd\0GetReturnValue\0"u8.ToArray();
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(3);
        writer.Write("lshWaitForAnimEnd");
        writer.Write(0);
        writer.Write("WaitForAnimEnd");
        writer.Write(0);
        writer.Write("StopDialog");
        Words(1, 4, 0, 5);
        foreach (int reply in new[] { 67, 102 })
        {
            Tags(5);
            Words(0, 0);
            Tags(5, 5, 4, 1);
            Words(0, 1, 11, reply + s);
            Tags(2, 2);
        }
        Tags();
        Words(0, 1, 0, 1);
        Tags(5);
        Words(0, 104 + s + (calls ? 13 : 0));
        Op(80, 0);
        Op(23); Tags(5); // Use forwards the actor.
        Op(0, 2, 1);
        Op(79, 6);
        Op(26, 1);
        Op(80, 0);
        if (meets) Meeting(18);
        if (calls)
        {
            Op(23); Tags(5);
            Op(0, 2, 1);
            Op(79, 104 + s);
            Op(26, 1);
        }
        Op(23); Tags(1, 2); // Dispatcher
        Op(2, 1, 1);
        Op(79, 33 + s);
        Op(26, 1);
        Branch(18 + s);
        Op(23); Tags(2, 5);
        Op(0, 3, 1);
        Triplet(0, 34 + s);
        Op(26, 2);
        Op(80, 0);
        Op(18, 1000); // Default branch consumes the result.
        Op(23); Tags(2, 5);
        Op(0, 4, 1);
        Triplet(secondGroup, 69 + s);
        Op(26, 1);
        Op(39, 2, 1); writer.Write((byte)2);
        Branch(31 + s);
        Op(23); Tags(5);
        Op(0, 2, 1);
        Op(79, 32 + s);
        Op(26, 1);
        Op(80, 0);
        Op(80, 0);
        Op(80, 0);
        Dialogue(34 + s, 1);
        Dialogue(69 + s, 3);
        if (calls)
        {
            Meeting(104 + s + 12);
            Op(80, 0);
        }
        return stream.ToArray();

        void Meeting(int landing)
        {
            Op(25, 1);
            Op(48, 1); writer.Write((byte)1);
            Branch(landing);
            Op(23); Tags(2, 5);
            Op(0, 3, 1);
            Triplet(2, 69 + s);
            Op(26, 2);
            Op(25, 1);
            Op(1, 1); writer.Write((byte)1);
            Op(28, 1); writer.Write((byte)0);
        }

        void Dialogue(int start, int group)
        {
            Op(23); Tags(5, 1, 2, 1, 5, 1, 2, 1);
            Op(23); Tags(5, 5);
            Op(0, 11, 2);
            Op(0, 6, 1);
            Triplet(group, start + 16);
            Op(26, 2);
            Op(84, 4, 0, 1, 1); writer.Write((byte)0);
            Op(26, 0);
            Op(83, 2, 4); writer.Write((byte)0);
            Op(26, 0);
            Op(84, 4, 12, 1, 2); writer.Write((byte)0);
            Op(26, 0);
            Op(0, 2, 10);
            Op(80, 8);
            Op(23, 0); // Opening
            Op(7, 1, 0);
            Op(7, 2, 1);
            Op(8, 3); writer.Write((byte)0);
            Op(18, 0);
            Branch(start + 23);
            Op(80, 0);
            Op(23); Tags(1);
            Op(79, 33 + s);
            Op(26, 0);
            Branch(start + 29);
            Op(83, 0);
            Op(80, 0);
            Op(83, 1); // Plain wait loop
            Op(21, 3);
            Branch(start + 29);
            Op(80, 0);
            Op(8, 3); writer.Write((byte)1); // Reply
            Op(80, 0);
        }

        void Triplet(int group, int target)
        {
            Op(81, group);
            Op(79, target);
            Op(82);
        }

        void Branch(int target)
        {
            Op(15, 1, target);
            writer.Write(new byte[] { 0, 1, 0 });
        }

        void Words(params int[] words)
        {
            foreach (int word in words) writer.Write(word);
        }

        void Tags(params byte[] tags)
        {
            writer.Write(tags.Length);
            writer.Write(tags);
        }

        void Op(ushort opcode, params int[] words)
        {
            writer.Write(opcode);
            Words(words);
        }
    }


    // A minimal day dispatcher, wrapper and opening. Receive calls a helper in the use group.
    // With defaultDay set, the dispatcher has no day-one test: it tests that day (2 or 1) and the untested last branch enters the wrapper.
    private static byte[] DialogueGate(int defaultDay = 0)
    {
        int s = defaultDay == 0 ? 0 : 7;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0);
        byte[] pool = [.. Encoding.Unicode.GetBytes("Zone\0"), .. "IsDialogEnd\0"u8];
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(3);
        writer.Write("lshWaitForAnimEnd");
        writer.Write(0);
        writer.Write("PlayAnimation");
        writer.Write(2);
        writer.Write("WaitForAnimEnd");
        Words(0, 2, 0, 3); // Arity, initial group, entry, group count
        Tags(5);
        Words(0, 0);
        Tags(5, 5, 4, 1);
        Words(0, 1, 11, 1);
        Tags(2, 2);
        Tags(1);
        Words(0, 2, 0, 3);
        Tags(5);
        Words(26, 8);
        Tags(4);
        Words(0, 62 + s); // Outer handlers, instruction count
        Op(80, 0);
        Op(8, 3); // 1 Reply ends the dialogue
        writer.Write((byte)1);
        Op(80, 0);
        Op(21, 0); // 3 Use
        Branch(7);
        Op(79, 16);
        Op(26, 0);
        Op(80, 0);
        Op(20, 0); // 8 Receive
        Op(39, 2, 1);
        writer.Write((byte)1);
        Branch(13);
        Op(79, 14);
        Op(26, 0);
        Op(80, 0);
        Op(8, 0); // 14 Helper opens the gate
        writer.Write((byte)1);
        Op(80, 0);
        Op(23); // 16 Dispatcher
        if (defaultDay == 0)
        {
            Tags(2);
            Op(2, 1, 1);
            Op(79, 24);
            Op(81, 0);
            Op(79, 25);
            Op(82);
            Op(26, 1);
            Op(80, 0);
            Op(80, 0); // 24 Day test stub
        }
        else
        {
            Tags(1, 2);
            Op(2, 1, defaultDay);
            Op(79, 31);
            Op(26, 1);
            Branch(24);
            Op(21, 0); // The tested day has no dialogue here
            Op(26, 1);
            Op(80, 0);
            Op(23); // 24 Untested branch: the default dialogue
            Tags(5);
            Op(14, 26);
            Op(81, 0);
            Op(79, 25 + s);
            Op(82);
            Op(26, 1);
            Op(80, 0);
            Op(80, 0); // 31 Day test stub
        }
        Op(23); // 25 Wrapper (32 with a default day)
        Tags(5, 1);
        Op(81, 1);
        Op(79, 33 + s);
        Op(82);
        Op(26, 0);
        Op(84, 2, 10, 1, 1);
        writer.Write((byte)0);
        Op(26, 0);
        Op(80, 2);
        Op(8, 3); // 33 Opening
        writer.Write((byte)0);
        Op(23, 0);
        Op(26, 0);
        Op(23, 0);
        Op(18, 0);
        Branch(40 + s);
        Op(80, 0);
        Op(23, 1); // 40 Wait block: the lsh probe allocates its result, calls, pops and branches
        writer.Write((byte)1);
        Op(79, 61 + s);
        Op(26, 0);
        Branch(46 + s);
        Op(83, 0); // 44 lsh wait
        Op(80, 0);
        Op(20, 0); // 46 Plain loop: play
        Op(20, 0);
        Play();
        Op(26, 2);
        Op(83, 2); // 50 wait
        Op(26, 0);
        Op(21, 3); // 52 test slot 3
        Branch(55 + s);
        Op(14, 60 + s);
        Op(20, 0); // 55 replay
        Op(20, 0);
        Play();
        Op(26, 2);
        Op(14, 50 + s);
        Op(80, 0); // 60 end of the loop
        Op(80, 0); // 61 lsh probe
        return stream.ToArray();

        void Words(params int[] words)
        {
            foreach (int word in words) writer.Write(word);
        }

        void Tags(params byte[] tags)
        {
            writer.Write(tags.Length);
            writer.Write(tags);
        }

        void Op(ushort opcode, params int[] words)
        {
            writer.Write(opcode);
            Words(words);
        }

        void Branch(int target)
        {
            Op(15, 1, target);
            writer.Write(new byte[] { 0, 1, 0 });
        }

        void Play()
        {
            Op(83, 1);
            writer.Write(2);
            writer.Write((byte)0);
            writer.Write(1);
            writer.Write((byte)0);
        }
    }

    // ENG-33 D1-K2: any NPC_Danko_ script takes the dialogue path and derives its layout from the instructions. A script
    // without the day dispatcher, wrapper and dialogue groups is refused by name instead of matching a fixed layout.
    internal static void NpcLayout()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("NPC_Danko_Test.bin", Object(useHandler: 0)));
            if (!Run(folder, 4, "--objects", "NPC_Danko_Test.bin").Contains("NPC dialogue layout", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing NPC dialogue layout diagnostic.");
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("NPC_Danko_Test.bin", Object(useHandler: 9)));
            if (!Run(folder, 4, "--objects", "NPC_Danko_Test.bin").Contains("NPC dialogue layout", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing NPC dialogue layout diagnostic for a missing use handler.");
        }
        finally { folder.Delete(recursive: true); }
        NpcDefaultDay();
    }

    // The dispatcher has no day-one test and the untested last branch is the default dialogue: accepted as the day-one branch.
    // A day-one test with no dialogue, or a dialogue entered ahead of the day tests, is refused by name.
    private static void NpcDefaultDay()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("NPC_Danko_Test.bin", DialogueGate(defaultDay: 2)));
            Run(folder, 0, "--objects", "NPC_Danko_Test.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "services.Dialogue.Bind(", "R32(", "Use: actor => R3([actor])" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated default-day operation: " + token);
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("NPC_Danko_Test.bin", DialogueGate(defaultDay: 1)));
            if (!Run(folder, 4, "--objects", "NPC_Danko_Test.bin").Contains("day-one branch has no dialogue", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing diagnostic for a day-one test without a dialogue.");
        }
        finally { folder.Delete(recursive: true); }
    }

    // ENG-33 D1-H1: a quest factory binds the entry and handler 26 (one string), keeps group slots and records the event.
    internal static void Quests()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("q.bin", Quest(textHandler: 26)), ("n.bin", Quest(textHandler: 9)));
            Run(folder, 0, "--quests", "q.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "[\"q.bin\"] = CreateQuest0", "CreateQuest0(ScriptHost host, QuestNatives services)",
                "var group = new object?[2];", "Receive: text => R4([text])", "Enter: actor => R6([actor])",
                "services.WaitForCamera(() => {", "host.Hold();", "services.Event(87, 26);",
                "Func<ScriptHost, QuestNatives, QuestScript>", "Objects { get; }" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated quest operation: " + token);
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            if (!Run(folder, 4, "--quests", "n.bin").Contains("time handler", StringComparison.Ordinal))
                throw new InvalidOperationException("A time handler with a string argument must be refused.");
            // ENG-82: a quest's hour is its own event; in the world's queue it would run the world's handler.
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("t.bin", Quest(textHandler: 26, isTimed: true)));
            Run(folder, 0, "--quests", "t.bin");
            source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            if (!source.Contains("(0, 9)) return false; R9(args); return true; }, EntryGroup: 0", StringComparison.Ordinal) ||
                !source.Contains("services.SetTimeEvent(", StringComparison.Ordinal) || source.Contains("host.SetTimeEvent(", StringComparison.Ordinal))
                throw new InvalidOperationException("The quest does not own its time event.");
            Directory.Delete(Path.Combine(folder.FullName, "out"), recursive: true);
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("silent.bin", Quest(textHandler: null, isTimed: true, counter: true)));
            Run(folder, 0, "--quests", "silent.bin");
            source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            if (!source.Contains("group[0] = 4;", StringComparison.Ordinal) ||
                !source.Contains("< Convert.ToSingle(group[0]", StringComparison.Ordinal) ||
                !source.Contains("group[0] = QuestMath.Add(group[0], v[1]);", StringComparison.Ordinal))
                throw new InvalidOperationException("Missing single-group counter operation.");
            if (!source.Contains("R11(args); return true; }, EntryGroup: 0", StringComparison.Ordinal) ||
                source.Contains("Receive: text", StringComparison.Ordinal))
                throw new InvalidOperationException("A time-only quest must not receive texts.");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static byte[] Quest(int? textHandler, bool isTimed = false, bool counter = false)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0); // Script-level slots
        writer.Write(0); // Empty pool
        writer.Write(isTimed ? 3 : 2);
        writer.Write("Hold");
        writer.Write(0);
        writer.Write("CameraWaitForPlayFinish");
        writer.Write(0);
        if (isTimed)
        {
            writer.Write("SetTimeEvent");
            writer.Write(2);
        }
        writer.Write(0); // Group index
        writer.Write(0); // Entry index
        writer.Write(1);
        writer.Write(2); // Two group slots
        writer.Write(new byte[] { 5, 5 });
        writer.Write(0); // Group value
        int timeEntry = counter ? 11 : textHandler == null ? 4 : 9;
        writer.Write((textHandler == null ? 0 : 2) + (isTimed ? 1 : 0));
        if (textHandler is int handler)
        {
            writer.Write(handler); // Handler at 4 with one string argument
            writer.Write(4);
            writer.Write(1);
            writer.Write((byte)4);
            writer.Write(23);
            writer.Write(6);
            writer.Write(1);
            writer.Write((byte)5);
        }
        if (isTimed)
        {
            writer.Write(9);
            writer.Write(timeEntry);
            writer.Write(2);
            writer.Write(new byte[] { 2, 3 });
        }
        writer.Write(0); // Outer handlers
        writer.Write(timeEntry + (isTimed ? 5 : 0));
        if (counter)
        {
            Op(9, 0); // group[0] = 4
            writer.Write(4);
            Op(18, 0);
            Op(41, 1); // local < group[0]
            writer.Write(0);
            writer.Write((byte)64);
            Op(26, 1);
            Op(18, -1);
            Op(49, 0); // group[0] += -1
            writer.Write(1);
            writer.Write(0);
            writer.Write((byte)161);
            Op(26, 1);
        }
        Op(83, 0); // Hold loop
        Op(26, 0);
        Op(14, counter ? 7 : 0);
        Op(80, 0);
        if (textHandler != null)
        {
            Op(87, 26); // 4 handler event
            Op(80, 0);
            Op(83, 1); // 6 camera wait
            Op(26, 0);
            Op(80, 0);
        }
        if (isTimed)
        {
            Op(18, 0); // The hour asks for the next one
            Op(18, 24);
            Op(83, 2);
            writer.Write(2);
            writer.Write((byte)0);
            writer.Write(1);
            writer.Write((byte)0);
            Op(26, 2);
            Op(80, 0);
        }
        return stream.ToArray();

        void Op(ushort opcode, int operand)
        {
            writer.Write(opcode);
            writer.Write(operand);
        }
    }

    // ENG-77: a customer of the tavern has an entry and no handler; the tavern's script adds a group value to a vector.
    internal static void FigureForms()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("q.bin", Figure()));
            Run(folder, 0, "--quests", "q.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            if (!source.Contains("new object?[] { groups[0][0] }; services.Method(\"add\", v[0], a)", StringComparison.Ordinal) ||
                source.Contains("Unproven", StringComparison.Ordinal))
                throw new InvalidOperationException("The group value did not reach the method.");
        }
        finally { folder.Delete(recursive: true); }

        static byte[] Figure()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0); // Script-level slots
            writer.Write(4);
            writer.Write("add\0"u8);
            writer.Write(1);
            writer.Write("Hold");
            writer.Write(0);
            writer.Write(0); // Group index
            writer.Write(0); // Entry index
            writer.Write(1);
            writer.Write(1); // One group slot
            writer.Write((byte)2);
            writer.Write(0); // Group value
            writer.Write(0); // No handlers
            writer.Write(0); // Outer handlers
            writer.Write(6);
            Op(18, 0); // 0 the vector
            Op(84, 1); // 1 v0.add(group0)
            writer.Write(0);
            writer.Write(1);
            writer.Write(0);
            writer.Write((byte)1);
            Op(83, 0); // 2 Hold loop
            Op(26, 0);
            Op(14, 2);
            Op(80, 1);
            return stream.ToArray();

            void Op(ushort opcode, int operand)
            {
                writer.Write(opcode);
                writer.Write(operand);
            }
        }
    }

    // ENG-74: a shopkeeper compares slots of its group with a local, keeps "is not zero" in another.
    internal static void ShopForms()
    {
        DirectoryInfo folder = Directory.CreateTempSubdirectory();
        try
        {
            Archive(folder, "Scripts.vfs", ("x.bin", Scene("Trace")), ("q.bin", Shop()));
            Run(folder, 0, "--quests", "q.bin");
            string source = File.ReadAllText(Path.Combine(folder.FullName, "out", "ImportedScene.g.cs"));
            foreach (string token in new[] { "v[1] = !WorldStart.Same(groups[0][0], v[1]);", " > ", "groups[0][1] = !WorldStart.Same(v[0], v[1]);" })
                if (!source.Contains(token, StringComparison.Ordinal))
                    throw new InvalidOperationException("Missing generated shop operation: " + token);
            if (source.Contains("Unproven", StringComparison.Ordinal)) throw new InvalidOperationException("Unproven shop operation.");
        }
        finally { folder.Delete(recursive: true); }

        static byte[] Shop()
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(0); // Script-level slots
            writer.Write(0); // Empty pool
            writer.Write(1);
            writer.Write("Hold");
            writer.Write(0);
            writer.Write(0); // Group index
            writer.Write(0); // Entry index
            writer.Write(1);
            writer.Write(2); // Two group slots
            writer.Write(new byte[] { 2, 1 });
            writer.Write(0); // Group value
            writer.Write(1);
            writer.Write(0); // Use handler at 6 with one object argument
            writer.Write(6);
            writer.Write(1);
            writer.Write((byte)5);
            writer.Write(0); // Outer handlers
            writer.Write(7);
            Op(18, 3); // 0, 1 two integers
            Op(18, 5);
            Words(40, 129, 0, 1); // 2 v1 = group0 != v1
            Words(42, 129, 0, 1); // 3 v1 = group0 > v1
            Words(58, 33, 2, 1, 1); // 4 group1 = v0 != v1, consumes one
            Op(80, 1);
            Op(80, 0);
            return stream.ToArray();

            void Op(ushort opcode, int operand)
            {
                writer.Write(opcode);
                writer.Write(operand);
            }

            void Words(ushort opcode, byte flags, params int[] words)
            {
                writer.Write(opcode);
                foreach (int word in words) writer.Write(word);
                writer.Write(flags);
            }
        }
    }

    private static byte[] Object(int useHandler)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0); // Script-level slots
        writer.Write(0); // Empty pool
        writer.Write(1);
        writer.Write("Hold");
        writer.Write(0);
        writer.Write(0); // Group index
        writer.Write(0); // Entry index
        writer.Write(1);
        writer.Write(0L); // Group tags and value
        writer.Write(1);
        writer.Write(useHandler); // Handler at 4 with one object argument
        writer.Write(4);
        writer.Write(1);
        writer.Write((byte)5);
        writer.Write(0); // Outer handlers
        writer.Write(13);
        Op(83, 0); // 0 Hold loop
        Op(26, 0);
        Op(14, 0);
        Op(80, 0);
        Op(23, 1); // 4 one Boolean
        writer.Write((byte)1);
        Op(87, 0);
        Op(18, 0); // 6, 7 two integers
        Op(18, 0);
        Words(58, 2, 1, 3); // 8 v0 = v1 != v2, consumes one
        writer.Write((byte)1);
        Words(66, 2, 2); // 9 v0 = !v0
        writer.Write((byte)0);
        Op(26, 1);
        Op(86, 0);
        Op(80, 1);
        return stream.ToArray();

        void Op(ushort opcode, int operand)
        {
            writer.Write(opcode);
            writer.Write(operand);
        }

        void Words(ushort opcode, params int[] words)
        {
            writer.Write(opcode);
            foreach (int word in words) writer.Write(word);
        }
    }

    private static byte[] Entry()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1);
        writer.Write(new byte[] { 5, 0 }); // One script-level object slot
        byte[] pool = Encoding.Unicode.GetBytes("branch\0");
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(3);
        writer.Write("SetVariable");
        writer.Write(2);
        writer.Write("SetTimeEvent");
        writer.Write(2);
        writer.Write("Hold");
        writer.Write(0);
        writer.Write(0); // Group index
        writer.Write(1); // Entry index
        writer.Write(1);
        writer.Write(0L); // Group tags and value
        writer.Write(1);
        writer.Write(9); // Time handler at 0 with integer and float arguments
        writer.Write(0);
        writer.Write(2);
        writer.Write(new byte[] { 2, 3 });
        writer.Write(0); // Outer handlers
        writer.Write(29);
        Op(80, 0); // 0
        Op(20, 0); // 1 "branch"
        Op(18, 0);
        Op(83, 0);
        Args(2, 1);
        Op(26, 2);
        Op(23, 1); // 5 integer counter
        writer.Write((byte)2);
        Words(2, 1, 1); // 6 counter = 1
        Op(18, 3); // 7 loop
        Words(43, 2, 1);
        writer.Write((byte)1);
        Op(15, 1);
        writer.Write(16);
        writer.Write(new byte[] { 0, 1, 0 });
        Op(18, 5); // 10
        Op(83, 1);
        Args(2, 1);
        Op(26, 1);
        Op(18, 1);
        Words(49, 2, 1, 2);
        writer.Write((byte)1);
        Op(14, 7); // 15
        Op(25, 0); // 16 global read and write back
        Op(28, 0);
        writer.Write((byte)0);
        Op(26, 1);
        writer.Write((ushort)17); // 19 push false
        writer.Write((byte)0);
        Op(15, 1); // 20 skips the unproven form
        writer.Write(22);
        writer.Write(new byte[] { 0, 1, 0 });
        Words(62, 1, 1, 1); // 21
        writer.Write((byte)0);
        Op(23, 0); // 22
        Op(79, 28);
        Op(26, 0);
        Op(83, 2); // 25
        Op(26, 0);
        Op(14, 25);
        Op(80, 0); // 28
        return stream.ToArray();

        void Op(ushort opcode, int operand)
        {
            writer.Write(opcode);
            writer.Write(operand);
        }

        void Words(ushort opcode, params int[] words)
        {
            writer.Write(opcode);
            foreach (int word in words) writer.Write(word);
        }

        void Args(params int[] slots)
        {
            foreach (int slot in slots)
            {
                writer.Write(slot);
                writer.Write((byte)0);
            }
        }
    }

    private static byte[] Start()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        byte[] pool = [.. Encoding.Unicode.GetBytes("player\0lab\0pad\0"), .. "GetLocator\0"u8];
        writer.Write(0);
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(4);
        writer.Write("Forbidden");
        writer.Write(0);
        writer.Write("FindActor");
        writer.Write(2);
        writer.Write("GetSceneByName");
        writer.Write(2);
        writer.Write("Teleport");
        writer.Write(4);
        writer.Write(0L);
        writer.Write(1);
        writer.Write(0L);
        writer.Write(0L);
        writer.Write(17);
        Op(83, 0); // Unsupported entry native, outside the selected leaf.
        Op(79, 3);
        Op(80, 0);
        Op(23, 5);
        writer.Write(new byte[] { 5, 5, 1, 6, 6 });
        Op(20, 0);
        Op(83, 1);
        Args(6, 1);
        Op(26, 1);
        Op(20, 14);
        Op(83, 2);
        Args(5, 1);
        Op(26, 1);
        Op(20, 22);
        Op(84, 5);
        writer.Write(30);
        writer.Write(4);
        Args(1, 4, 3, 2);
        Op(26, 1);
        Op(16, 3);
        Op(15, 1);
        writer.Write(16);
        writer.Write(new byte[] { 0, 1, 0 });
        Op(83, 3);
        Args(5, 4, 2, 1);
        Op(80, 5);
        return stream.ToArray();

        void Op(ushort opcode, int operand)
        {
            writer.Write(opcode);
            writer.Write(operand);
        }

        void Args(params int[] slots)
        {
            foreach (int slot in slots)
            {
                writer.Write(slot);
                writer.Write((byte)0);
            }
        }
    }

    private static void WriteArchive(DirectoryInfo folder, string name) =>
        Archive(folder, "Scripts.vfs", ("x.bin", Scene(name)));

    private static byte[] Scene(string name)
    {
        using var script = new MemoryStream();
        using var writer = new BinaryWriter(script);
        writer.Write(0);
        byte[] pool = Encoding.Unicode.GetBytes("a\"b\0");
        writer.Write(pool.Length);
        writer.Write(pool);
        writer.Write(1);
        writer.Write(name);
        writer.Write(1);
        writer.Write(0L); // Initial group and entry
        writer.Write(1);
        writer.Write(0); // Group tags
        writer.Write(0); // Group value
        writer.Write(0L); // Group and outer handler counts
        writer.Write(5);
        writer.Write((ushort)23);
        writer.Write(1);
        writer.Write((byte)4);
        writer.Write((ushort)4);
        writer.Write(1);
        writer.Write(0);
        writer.Write((ushort)83);
        writer.Write(0);
        writer.Write(1);
        writer.Write((byte)0);
        writer.Write((ushort)26);
        writer.Write(1);
        writer.Write((ushort)80);
        writer.Write(0);

        return script.ToArray();
    }

    internal static void Archive(DirectoryInfo folder, string file, params (string Name, byte[] Data)[] entries)
    {
        using var archive = new BinaryWriter(File.Create(Path.Combine(folder.FullName, file)));
        archive.Write("LP1C"u8);
        archive.Write(0);
        archive.Write(entries.Length);
        int offset = 12 + entries.Sum(entry => 17 + entry.Name.Length);
        foreach ((string name, byte[] data) in entries)
        {
            archive.Write(name);
            archive.Write(data.Length);
            archive.Write(offset);
            archive.Write(0L);
            offset += data.Length;
        }
        foreach (var entry in entries) archive.Write(entry.Data);
    }

    private static string Run(DirectoryInfo folder, int expected, params string[] options)
    {
        string cli = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../..", "src",
            "OpenPathologic.Cli", "bin", "Debug", "net10.0", "OpenPathologic.Cli.dll"));
        using Process process = Process.Start(new ProcessStartInfo("dotnet",
            [cli, "script-transpile", folder.FullName, Path.Combine(folder.FullName, "out"),
                "--script", "x.bin", "--target", "runtime", .. options])
        { RedirectStandardError = true })
            ?? throw new InvalidOperationException("Could not start CLI.");
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != expected) throw new InvalidOperationException(error);
        return error;
    }
}
