using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenPathologic.Cli;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Meshes;
using OpenPathologic.Formats.Sounds;
using OpenPathologic.Formats.Textures;
using OpenPathologic.Formats.Vfs;

// Exit codes: 0 success; 1 texture-audit or mesh-audit found rejected, missing or no items; 2 usage or invalid
// argument; 3 malformed data; 4 unsupported format; 5 resource not found; 6 I/O or access error.

try
{
    if (args.Length == 2 && args[0] == "texture-inspect")
    {
        using FileStream input = File.OpenRead(args[1]);
        byte[] header = new byte[DdsHeader.HeaderSize];
        // A short file is a truncated DDS header, not a generic I/O failure (same as texture-audit).
        int length = (int)Math.Min(input.Length, header.Length);
        input.ReadExactly(header.AsSpan(0, length));
        Console.WriteLine(JsonSerializer.Serialize(DdsHeader.Inspect(header.AsSpan(0, length), input.Length), new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
    bool useCp1251 = args.Length > 0 && args[0] == "--cp1251";
    if (useCp1251) args = args[1..];
    if (args.Length == 5 && args[0] == "resolve")
    {
        ResourceSource preferred = args[1] switch
        {
            "loose-first" => ResourceSource.Loose,
            "archive-first" => ResourceSource.Archive,
            _ => throw new ArgumentException("Specify loose-first or archive-first.")
        };
        using var archive = VfsArchive.Open(args[2], useCp1251);
        var mount = new ResourceMount(archive, args[3], preferred);
        using var hash = SHA256.Create();
        using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
        ResourceMatch match = mount.CopyTo(args[4], sink);
        sink.FlushFinalBlock();
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            match.Path,
            match.Size,
            Source = match.Source.ToString(),
            match.HasBoth,
            Sha256 = Convert.ToHexString(hash.Hash!)
        }));
        return 0;
    }
    if (args.Length == 2 && args[0] == "texture-audit")
    {
        var report = TextureAudit.Scan(args[1], useCp1251);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report.TextureCount == 0 || report.RejectedCount != 0 ? 1 : 0;
    }
    if (args is ["script-audit", _])
    {
        var report = ScriptAudit.Scan(args[1], useCp1251);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report.ScriptCount == 0 || report.DisassembledCount != report.ScriptCount ? 1 : 0;
    }
    // ENG-83: the class of a second campaign, the outermost trailing option.
    string className = ScriptTranspiler.MainClass;
    if (args is ["script-transpile", _, _, "--script", _, "--target", "runtime", .., "--class", var named])
    {
        if (named.Length == 0 || !char.IsAsciiLetterUpper(named[0]) || !named.All(char.IsAsciiLetterOrDigit))
            throw new ArgumentException("Expected an ASCII class name.");
        className = named;
        args = args[..^2];
    }
    // ENG-43a: item use scripts, a trailing list.
    string[] items = [];
    if (args is ["script-transpile", _, _, "--script", _, "--target", "runtime", .., "--items", var itemList])
    {
        items = itemList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        args = args[..^2];
    }
    // ENG-33 D1-H1: outdoor quest scripts, as a trailing comma-separated list before --objects.
    string[] quests = [];
    if (args is ["script-transpile", _, _, "--script", _, "--target", "runtime", .., "--quests", var questList])
    {
        quests = questList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        args = args[..^2];
    }
    // ENG-33 D1-D: room object scripts compiled next to the scene, as a trailing comma-separated list.
    string[] objects = [];
    if (args is ["script-transpile", _, _, "--script", _, "--target", "runtime", .., "--objects", var objectList])
    {
        objects = objectList.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        args = args[..^2];
    }
    if (args is ["script-transpile", _, _, "--script", var sceneScript, "--target", "runtime", "--world-start", var world, var routine] &&
        int.TryParse(routine, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index))
        return ScriptTranspiler.WriteRuntime(args[1], args[2], sceneScript, useCp1251, world, index, objects, quests, items, className);
    if (args is ["script-transpile", _, _, "--script", var worldScene, "--target", "runtime", "--world-start", var worldPath])
        return ScriptTranspiler.WriteRuntime(args[1], args[2], worldScene, useCp1251, worldPath, objects: objects, quests: quests, items: items, className: className);
    if (args is ["script-transpile", _, _, "--script", var selected, "--target", "runtime"])
        return ScriptTranspiler.WriteRuntime(args[1], args[2], selected, useCp1251, objects: objects, quests: quests, items: items, className: className);
    if (args is ["script-transpile", _, _] && Directory.Exists(args[1]))
        return ScriptTranspiler.WriteArchive(args[1], args[2], useCp1251);
    if (args is ["script-inspect" or "script-transpile", _, _])
    {
        using var archive = VfsArchive.Open(args[1], useCp1251);
        var script = ScriptAudit.Read(archive, archive.GetEntry(args[2]));
        if (args[0] == "script-transpile")
        {
            Console.Write(ScriptTranspiler.Generate(script));
            return 0;
        }
        Console.WriteLine(JsonSerializer.Serialize(script, new JsonSerializerOptions { WriteIndented = true }));
        return script.UnknownOpcode.HasValue ? 1 : 0;
    }
    if (args is ["scene-audit", _])
    {
        var report = SceneAudit.Scan(args[1], useCp1251);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report.SceneCount == 0 || report.AcceptedCount != report.SceneCount ? 1 : 0;
    }

    if (args is ["mesh-audit", _] or ["mesh-audit", _, "--stdin"])
    {
        var report = MeshAudit.Scan(args[1], useCp1251, args.Length == 3);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        return report.Passed ? 0 : 1;
    }
    if (args is ["mesh-inspect", _, _] or ["mesh-inspect", _, _, "--collision"])
    {
        using var archive = VfsArchive.Open(args[1], useCp1251);
        StaticMesh mesh = MeshAudit.Read(archive, archive.GetEntry(args[2]));
        // Stored UVs may be NaN; write them as named literals instead of failing.
        object description = args.Length == 4 ? MeshAudit.DescribeWithCollision(mesh) : MeshAudit.Describe(mesh);
        Console.WriteLine(JsonSerializer.Serialize(description,
            new JsonSerializerOptions { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals }));
        return 0;
    }
    if (args.Length >= 3 && args[0] == "sound-resolve")
    {
        string dataDirectory = args[1];
        using var worldArchive = VfsArchive.Open(Path.Combine(dataDirectory, "World.vfs"), useCp1251);
        using var actorArchive = VfsArchive.Open(Path.Combine(dataDirectory, "Actors.vfs"), useCp1251);
        using var sounds = VfsArchive.Open(Path.Combine(dataDirectory, "Sounds.vfs"), useCp1251);
        var resolver = new SoundResolver(sounds, SoundCatalog.LoadTables(worldArchive, actorArchive));
        int unresolved = 0;
        foreach (string key in args[2..])
        {
            // "table.xml:key" restricts the lookup to one table; a plain key takes the first table that has it.
            int separator = key.IndexOf(':');
            string soundKey = separator < 0 ? key : key[(separator + 1)..];
            SoundMatch? match = soundKey.Length == 0 ? null
                : resolver.Resolve(soundKey, separator < 0 ? null : key[..separator]);
            if (match == null)
            {
                unresolved++;
                Console.WriteLine($"{string.Concat(key.Select(c => char.IsControl(c) ? '?' : c))}: unresolved");
            }
            else
            {
                int targets = resolver.CountTargets(match.Key);
                Console.WriteLine($"{match.Key}: Sounds.vfs {match.Path} {match.Size} bytes via {match.Table}"
                    + (separator < 0 && targets > 1 ? $" (tables disagree: {targets} different files, name the table)" : ""));
            }
        }
        return unresolved == 0 ? 0 : 1;
    }
    if (args.Length == 2 && args[0] == "inspect")
    {
        using var archive = VfsArchive.Open(args[1], useCp1251);
        Console.WriteLine(JsonSerializer.Serialize(archive.Entries, new JsonSerializerOptions { WriteIndented = true }));
        return 0;
    }
    if (args.Length == 4 && args[0] == "extract")
    {
        using var archive = VfsArchive.Open(args[1], useCp1251);
        VfsEntry entry = archive.GetEntry(args[2]);
        // Explicit destination only; never use archive paths as filesystem paths. No overwriting.
        using (var output = new FileStream(args[3], FileMode.CreateNew, FileAccess.Write))
            archive.CopyEntryTo(entry.Path, output);
        Console.WriteLine($"Extracted {entry.Size} bytes to {args[3]}");
        return 0;
    }
    Console.Error.WriteLine("Usage: texture-inspect <file.tex> | [--cp1251] script-audit <data-directory> | [--cp1251] script-inspect <archive.vfs> <path> | [--cp1251] script-transpile <data-directory> <empty-output-directory> [--script <name.bin> --target runtime [--world-start <world.xml> [<routine-index>]] [--objects <a.bin,b.bin>] [--quests <a.bin,b.bin>] [--items <item_a.bin,item_b.bin>] [--class <Name>]] | [--cp1251] script-transpile <archive.vfs> <path> | [--cp1251] scene-audit <data-directory> | [--cp1251] mesh-audit <data-directory> [--stdin] | [--cp1251] mesh-inspect <archive.vfs> <resource-path> [--collision] | [--cp1251] texture-audit <archive.vfs|directory> | [--cp1251] sound-resolve <data-directory> [<table.xml>:]<key>... | [--cp1251] inspect <archive.vfs> | [--cp1251] extract <archive.vfs> <resource-path> <new-output-file> | [--cp1251] resolve <loose-first|archive-first> <archive.vfs> <directory> <resource-path>");
    return 2;
}
catch (Exception exception) when (exception is PathologicDataException or ArgumentException
    or KeyNotFoundException or IOException or UnauthorizedAccessException)
{
    (string category, int exitCode) = exception switch
    {
        MalformedDataException => ("malformed data", 3),
        UnsupportedFormatException => ("unsupported format", 4),
        KeyNotFoundException => ("resource not found", 5),
        IOException or UnauthorizedAccessException => ("I/O error", 6),
        _ => ("invalid argument", 2)
    };
    Console.Error.WriteLine($"error ({category}): {exception.Message}");
    if (exception is PathologicDataException { ResourcePath: { } resourcePath })
        Console.Error.WriteLine($"  resource: {resourcePath}");
    if (exception is PathologicDataException { Offset: { } offset })
        Console.Error.WriteLine($"  offset: {offset} (0x{offset:X})");
    return exitCode;
}
