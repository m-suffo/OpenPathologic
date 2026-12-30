using OpenPathologic.Formats;
using OpenPathologic.Formats.Scripts;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Cli;

internal sealed class ScriptAudit
{
    public int ScriptCount { get; private set; }
    public int DisassembledCount { get; private set; }
    public long TotalSize { get; private set; }
    public long InstructionCount => OpcodeHistogram.Values.Sum();
    public int OpcodeCount => OpcodeHistogram.Count;
    public int NativeCallNameCount => NativeCalls.Count;
    public int MethodNameCount => MethodCalls.Count;
    public SortedDictionary<ushort, long> OpcodeHistogram { get; } = [];
    public SortedDictionary<ushort, int> UnknownOpcodes { get; } = [];
    public SortedDictionary<string, long> NativeCalls { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, long> MethodCalls { get; } = new(StringComparer.Ordinal);
    public List<Failure> Failures { get; } = [];

    internal sealed record Failure(string Path, string Status, string Reason, long? Offset);

    internal static ScriptData Read(VfsArchive archive, VfsEntry entry)
    {
        byte[] bytes = new byte[Math.Min(entry.Size, ScriptReader.MaxSize + 1L)];
        archive.ReadPrefix(entry.Path, bytes);
        return ScriptReader.Parse(bytes);
    }

    internal static ScriptAudit Scan(string dataDirectory, bool useCp1251)
    {
        using var archive = VfsArchive.Open(Path.Combine(dataDirectory, "Scripts.vfs"), useCp1251);
        var report = new ScriptAudit();
        foreach (VfsEntry entry in archive.Entries)
        {
            if (!entry.Path.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) continue;
            report.ScriptCount++;
            report.TotalSize += entry.Size;
            try
            {
                ScriptData script = Read(archive, entry);
                foreach (ScriptInstruction instruction in script.Instructions)
                {
                    ushort opcode = instruction.Opcode;
                    report.OpcodeHistogram[opcode] = report.OpcodeHistogram.GetValueOrDefault(opcode) + 1;
                    if (instruction.ImportIndex is int index)
                    {
                        string name = script.Imports[index].Name;
                        report.NativeCalls[name] = report.NativeCalls.GetValueOrDefault(name) + 1;
                    }
                    if (instruction.MethodName is string method)
                        report.MethodCalls[method] = report.MethodCalls.GetValueOrDefault(method) + 1;
                }
                if (script.UnknownOpcode is ushort unknown)
                {
                    report.UnknownOpcodes[unknown] = report.UnknownOpcodes.GetValueOrDefault(unknown) + 1;
                    report.Failures.Add(new Failure(entry.Path, "unknown", "Unknown opcode.", script.UnknownOffset));
                }
                else report.DisassembledCount++;
            }
            catch (PathologicDataException error)
            {
                string status = error is UnsupportedFormatException ? "unsupported" : "malformed";
                report.Failures.Add(new Failure(entry.Path, status, error.Message, error.Offset));
            }
        }
        return report;
    }
}
