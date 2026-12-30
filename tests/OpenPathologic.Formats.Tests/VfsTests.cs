using System.Diagnostics;
using OpenPathologic.Formats.Vfs;
using static OpenPathologic.Formats.Tests.TestRunner;

namespace OpenPathologic.Formats.Tests;

/// <summary>Tests for Formats/Vfs: VfsArchive and ResourceMount, using synthetic fixtures.</summary>
internal static class VfsTests
{
    public static void Run(TestRunner runner, string fixturesDirectory)
    {
        VfsArchive Open(string name) => VfsArchive.Open(Path.Combine(fixturesDirectory, name + ".vfs"));
        runner.Test("valid archive: paths, metadata and selected payload", () =>
        {
            using VfsArchive archive = Open("valid");
            Check(archive.Entries.Count == 3);
            Check(archive.GetEntry("example\\TEST.txt").Metadata1 == 0x1234);
            using var output = new MemoryStream();
            archive.CopyEntryTo("Example/test.txt", output);
            Check(output.ToArray().AsSpan().SequenceEqual("OpenPathologic synthetic\n"u8));
            using var empty = new MemoryStream();
            archive.CopyEntryTo("empty.bin", empty);
            Check(empty.Length == 0);
            Check(archive.GetEntry("long/" + new string('x', 250)).Size == 3);
            Throws<KeyNotFoundException>(() => archive.GetEntry("missing"));
        });
        runner.Test("resource log names what is used and what is missing", () =>
        {
            using VfsArchive archive = Open("child");
            using var text = new StringWriter();
            using var listener = new TextWriterTraceListener(text);
            ResourceLog.Source.Listeners.Add(listener);
            ResourceLog.Source.Switch.Level = SourceLevels.Warning;
            try
            {
                Check(archive.Contains("ART\\B") && !archive.Contains("lost"));
                Check(!text.ToString().Contains("child.vfs:ART") && text.ToString().Contains("child.vfs:lost"));
                ResourceLog.Source.Switch.Level = SourceLevels.Verbose;
                archive.GetEntry("a");
                Check(ResourceLog.FileExists(fixturesDirectory, "child.vfs") && !ResourceLog.FileExists(fixturesDirectory, "lost.mot"));
                Check(text.ToString().Contains("child.vfs:a") && text.ToString().Contains("lost.mot"));
            }
            finally
            {
                ResourceLog.Source.Switch.Level = SourceLevels.Off;
                ResourceLog.Source.Listeners.Remove(listener);
            }
        });
        runner.Test("prefix reads stop at entry boundaries", () =>
        {
            using VfsArchive archive = Open("child");
            byte[] data = [0, 42, 42];
            Check(archive.ReadPrefix("a", data) == 1 && data[0] == 'X' && data[1] == 42);
            Check(archive.ReadPrefix("Art/b", data.AsSpan(0, 1)) == 1 && data[0] == 'Y');
            Check(archive.ReadPrefix("Art/b", Span<byte>.Empty) == 0);
        });
        runner.Test("empty archive", () => { using VfsArchive archive = Open("empty"); Check(archive.Entries.Count == 0); });
        runner.Test("single child: lookup, metadata and payload", () =>
        {
            using VfsArchive archive = Open("child");
            Check(archive.Entries.Count == 2 && archive.Entries[0].Path == "a");
            Check(archive.GetEntry("ART\\B") == new VfsEntry("Art/b", 2, 61, 3, 4));
            using var output = new MemoryStream();
            archive.CopyEntryTo("art/b", output);
            Check(output.ToArray().AsSpan().SequenceEqual("YZ"u8));
        });
        runner.Test("explicit Windows-1251 lookup", () =>
        {
            using var archive = VfsArchive.Open(Path.Combine(fixturesDirectory, "legacy.vfs"), useCp1251: true);
            Check(archive.GetEntry("\u0414.bin").Path == "\u0434.bin");
        });
        runner.Test("reject undefined Windows-1251 byte", () => Throws<MalformedDataException>(() =>
            VfsArchive.Open(Path.Combine(fixturesDirectory, "legacy-undefined.vfs"), useCp1251: true).Dispose()));
        string[] malformedFixtures = ["child-overlap", "child-duplicate", "child-unsafe", "child-truncated", "legacy",
            "bad-magic", "nested", "truncated", "truncated-index", "unsafe", "duplicate", "bad-encoding", "bad-offset",
            "index-overlap", "huge-count", "empty-name"];
        foreach (string name in malformedFixtures)
            runner.Test($"reject {name} as malformed", () => Throws<MalformedDataException>(() => Open(name).Dispose()));
        foreach (string name in (string[])["lp2c", "child-deeper", "child-many"])
            runner.Test($"reject {name} as unsupported", () => Throws<UnsupportedFormatException>(() => Open(name).Dispose()));
        // Offsets follow tools/make_fixtures.py: 12-byte header, then 18-byte records for one-letter names.
        foreach ((string name, string? resourcePath, long offset) in new (string, string?, long)[]
        {
            ("lp2c", null, 0), ("child-many", null, 4), ("huge-count", null, 8), ("unsafe", "../x", 12),
            ("bad-offset", "a", 12), ("duplicate", "A", 30), ("child-deeper", "Art", 34)
        })
            runner.Test($"{name} reports resource path and offset", () =>
            {
                PathologicDataException exception = Throws<PathologicDataException>(() => Open(name).Dispose(), exact: false);
                Check(exception.ResourcePath == resourcePath && exception.Offset == offset);
            });
        // Synthetic archives built inline: written to a temporary file because VfsArchive opens paths.
        void WithArchiveBytes(byte[] bytes, Action<string> body)
        {
            string path = Path.GetTempFileName();
            try { File.WriteAllBytes(path, bytes); body(path); }
            finally { File.Delete(path); }
        }
        byte[] ArchiveBytes(params byte[][] names)
        {
            using var data = new MemoryStream();
            using var writer = new BinaryWriter(data);
            writer.Write("LP1C"u8); writer.Write(0u); writer.Write(names.Length);
            foreach (byte[] name in names)
            {
                writer.Write((byte)name.Length); writer.Write(name);
                writer.Write(0u); writer.Write(0u); writer.Write(0u); writer.Write(0u);
            }
            writer.Flush();
            return data.ToArray();
        }
        runner.Test("unsafe Windows components are rejected on every host", () =>
        {
            using VfsArchive archive = Open("valid");
            string[] names = ["CON", "aux.txt", "conin$", "ConOut$.log", "a/PrN .txt", "NUL.tar.gz",
                "com1", "COM9/file", "lpt\u00b2.bin", "a\\LPT1", "a./b", ".. /x", "x ", "x<", "x>", "x\"",
                "x|", "x?", "x*"];
            foreach (string name in names)
            {
                Throws<ArgumentException>(() => archive.GetEntry(name));
                WithArchiveBytes(ArchiveBytes(System.Text.Encoding.UTF8.GetBytes(name)), path =>
                {
                    MalformedDataException error = Throws<MalformedDataException>(() => VfsArchive.Open(path).Dispose());
                    Check(error.ResourcePath == name && error.Offset == 12);
                });
            }
            Throws<KeyNotFoundException>(() => archive.GetEntry("console/com10/lpt0/auxiliary.txt"));
        });
        runner.Test("a file cannot also be a directory in either index order", () =>
        {
            byte[] file = "a/B"u8.ToArray(), child = "A\\b/c/d"u8.ToArray();
            foreach (byte[] bytes in new[] { ArchiveBytes(file, child), ArchiveBytes(child, file) })
                WithArchiveBytes(bytes, path => Check(Throws<MalformedDataException>(() =>
                    VfsArchive.Open(path).Dispose()).ResourcePath == "A/b/c/d"));
        });
        runner.Test("Unicode format characters survive lookup but are escaped in diagnostics", () =>
        {
            const string name = "\ufeffa\u202e\u200b\U000e0001";
            const string escaped = @"\ufeffa\u202e\u200b\U000e0001";
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(name);
            WithArchiveBytes(ArchiveBytes(bytes), path =>
            {
                using var archive = VfsArchive.Open(path);
                Check(archive.GetEntry(name).Path == name);
                Check(Throws<KeyNotFoundException>(() => archive.GetEntry(name + "x")).Message
                    .Contains(escaped, StringComparison.Ordinal));
            });
            WithArchiveBytes(ArchiveBytes(bytes, bytes), path => Check(Throws<MalformedDataException>(() =>
                VfsArchive.Open(path).Dispose()).ResourcePath == escaped));
        });
        runner.Test("unsafe archive name is not echoed with control characters", () =>
            WithArchiveBytes(ArchiveBytes("\u001b]0;x\u0007a"u8.ToArray()), path =>
            {
                MalformedDataException exception = Throws<MalformedDataException>(() => VfsArchive.Open(path).Dispose());
                Check(!exception.Message.Any(char.IsControl) && exception.ResourcePath is { } resourcePath &&
                    !resourcePath.Any(char.IsControl) && resourcePath.Contains("\\u001b", StringComparison.Ordinal));
            }));
        foreach ((string name, byte[] bytes) in new[] { ("empty", Array.Empty<byte>()), ("partial", "LP1"u8.ToArray()) })
            runner.Test($"short {name} signature is truncated, not unsupported", () => WithArchiveBytes(bytes, path =>
                Check(Throws<MalformedDataException>(() => VfsArchive.Open(path).Dispose()).Offset == 0)));
        runner.Test("unsafe or null lookup path is a caller error", () =>
        {
            using VfsArchive archive = Open("valid");
            Throws<ArgumentException>(() => archive.GetEntry("../a"));
            Throws<ArgumentNullException>(() => archive.GetEntry(null!));
            Throws<ArgumentException>(() => archive.CopyEntryTo("a/./b", Stream.Null));
        });
        void MountTest(string name, Action<string, VfsArchive> body)
        {
            runner.Test(name, () =>
            {
                using VfsArchive archive = Open("child");
                DirectoryInfo folder = Directory.CreateTempSubdirectory("openpathologic-");
                try
                {
                    string artDirectory = folder.CreateSubdirectory("art").FullName;
                    File.WriteAllText(Path.Combine(artDirectory, "B"), "loose");
                    File.WriteAllBytes(Path.Combine(artDirectory, "only.bin"), []);
                    body(folder.FullName, archive);
                }
                finally { folder.Delete(recursive: true); }
            });
        }
        MountTest("prefer loose bytes on collision", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
            using var stream = new MemoryStream();
            ResourceMatch match = mount.CopyTo("ART\\b", stream);
            Check(match == new ResourceMatch("art/B", 5, ResourceSource.Loose, true));
            Check(stream.CanWrite && stream.ToArray().AsSpan().SequenceEqual("loose"u8));
        });
        MountTest("prefer archive bytes on collision", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Archive);
            using var stream = new MemoryStream();
            ResourceMatch match = mount.CopyTo("ART/b", stream);
            Check(match == new ResourceMatch("Art/b", 2, ResourceSource.Archive, true));
            Check(stream.ToArray().AsSpan().SequenceEqual("YZ"u8));
        });
        MountTest("archive fallback", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
            Check(mount.CopyTo("A", Stream.Null) == new ResourceMatch("a", 1, ResourceSource.Archive, false));
        });
        MountTest("loose fallback including empty files", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Archive);
            Check(mount.CopyTo("Art/ONLY.bin", Stream.Null) ==
                new ResourceMatch("art/only.bin", 0, ResourceSource.Loose, false));
        });
        MountTest("missing and unsafe paths are distinct", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
            Throws<KeyNotFoundException>(() => mount.Resolve("absent"));
            string[] unsafePaths = ["../a", "Art/../a", "C:\\a", "/a", "\\\\host\\a", "art//B", "art/B:stream"];
            foreach (string path in unsafePaths)
                Throws<ArgumentException>(() => mount.CopyTo(path, Stream.Null));
            Throws<ArgumentNullException>(() => mount.Resolve(null!));
        });
        MountTest("disappearing loose file cannot silently fall back", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
            File.Delete(Path.Combine(folder, "art", "B"));
            Throws<FileNotFoundException>(() => mount.CopyTo("art/b", Stream.Null));
        });
        MountTest("different length requires rebuilding the mount", (folder, archive) =>
        {
            var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
            File.WriteAllText(Path.Combine(folder, "art", "B"), "changed");
            Throws<IOException>(() => mount.CopyTo("art/b", Stream.Null));
        });
        MountTest("linked subdirectory does not override an archive entry", (folder, archive) =>
        {
            string art = Path.Combine(folder, "art"), target = Path.Combine(folder, "target");
            Directory.Move(art, target);
            CreateDirectoryLink(art, target);
            try
            {
                var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
                Check(mount.CopyTo("Art/b", Stream.Null) == new ResourceMatch("Art/b", 2, ResourceSource.Archive, false));
            }
            finally { Directory.Delete(art); }
        });
        MountTest("the caller selects the parent of the mount root", (folder, archive) =>
        {
            string link = folder + "-link";
            CreateDirectoryLink(link, folder);
            try
            {
                var mount = new ResourceMount(archive, Path.Combine(link, "art"), ResourceSource.Loose);
                Check(mount.CopyTo("B", Stream.Null).Size == 5);
            }
            finally { Directory.Delete(link); }
        });
        if (!OperatingSystem.IsWindows())
        {
            MountTest("file symlinks are skipped and replacements rejected", (folder, archive) =>
            {
                string file = Path.Combine(folder, "art", "B");
                File.CreateSymbolicLink(Path.Combine(folder, "a"), file);
                var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
                Check(mount.Resolve("a").Source == ResourceSource.Archive);
                File.Delete(file);
                File.CreateSymbolicLink(file, "only.bin");
                Throws<UnsupportedFormatException>(() => mount.CopyTo("art/b", Stream.Null));
            });
        }
        MountTest("loose growth during copy cannot exceed the indexed length", (folder, archive) =>
        {
            string file = Path.Combine(folder, "art", "B");
            var mount = new ResourceMount(archive, folder, ResourceSource.Loose);
            using var destination = new GrowingFileDestination(file);
            if (OperatingSystem.IsWindows())
            {
                mount.CopyTo("art/b", destination);
                Check(new FileInfo(file).Length == 5);
            }
            else
            {
                Throws<IOException>(() => mount.CopyTo("art/b", destination));
                Check(new FileInfo(file).Length == 9);
            }
            Check(destination.Length == 5);
        });
        MountTest("linked mount root is unsupported", (folder, archive) =>
        {
            string link = folder + "-link";
            CreateDirectoryLink(link, folder);
            try { Throws<UnsupportedFormatException>(() => _ = new ResourceMount(archive, link, ResourceSource.Loose)); }
            finally { Directory.Delete(link); }
        });
        // Windows junctions need no privilege, unlike symbolic links (ENG-04 H3).
        void CreateDirectoryLink(string link, string target)
        {
            if (!OperatingSystem.IsWindows()) { Directory.CreateSymbolicLink(link, target); return; }
            using Process process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target])
            {
                RedirectStandardOutput = true
            }) ?? throw new TestFailureException("cmd.exe did not start");
            process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new TestFailureException("mklink /J failed");
        }
    }

    private sealed class GrowingFileDestination(string file) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);
            if (Length != count) return;
            // Windows enforces FileShare.Read. On Unix the writer can append during the copy.
            if (OperatingSystem.IsWindows())
                Throws<IOException>(() => File.AppendAllText(file, "more"));
            else
                File.AppendAllText(file, "more");
        }
    }
}
