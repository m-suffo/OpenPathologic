using System.Diagnostics;
using Godot;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Godot;

/// <summary>Writes in the log, once each, the resources of the game that were asked for and are not there, so a tester can send their
/// names (ENG-96). With OPENPATHOLOGIC_RESOURCES set to a file, it also adds to that file the name of every resource used, from which
/// the list of the demo that carries its data is made.</summary>
internal sealed class ResourceReport : TraceListener
{
    private readonly HashSet<string> _told = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _list = System.Environment.GetEnvironmentVariable("OPENPATHOLOGIC_RESOURCES");

    /// <summary>Starts listening. Every scene of the program calls it, and only the first call counts.</summary>
    internal static void Start()
    {
        if (ResourceLog.Source.Listeners.OfType<ResourceReport>().Any()) return;
        var report = new ResourceReport();
        // Without this the listener of .NET would write the same in the debugger.
        ResourceLog.Source.Listeners.Clear();
        ResourceLog.Source.Listeners.Add(report);
        ResourceLog.Source.Switch.Level = string.IsNullOrEmpty(report._list) ? SourceLevels.Warning : SourceLevels.Verbose;
    }

    /// <summary>Sounds are read outside the main thread too; the source already gives the messages one at a time.</summary>
    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
    {
        if (message == null || !_told.Add(message)) return;
        if (eventType == TraceEventType.Warning) GD.Print($"missing_resource {message}");
        if (!string.IsNullOrEmpty(_list)) File.AppendAllText(_list, $"{(eventType == TraceEventType.Warning ? '-' : '+')} {message}\n");
    }

    public override void Write(string? message) { }

    public override void WriteLine(string? message) { }
}
