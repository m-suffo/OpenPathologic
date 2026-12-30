using System.Diagnostics;

namespace OpenPathologic.Formats.Vfs;

/// <summary>Tells a listener which resources were asked for: a warning with the name of each one that is not there and, at the verbose
/// level, the name of each one that is. Nobody listens until a program adds a listener and a level to <see cref="Source"/>.</summary>
public static class ResourceLog
{
    /// <summary>Its messages are only the name: <c>Textures.vfs:ui/x.tex</c> in an archive, <c>Video/x.mot</c> for a loose file.</summary>
    public static TraceSource Source { get; } = new("OpenPathologic.Resources", SourceLevels.Off);

    /// <summary>Whether a loose file of the game's data exists, told to the listener. <paramref name="name"/> is relative to
    /// <paramref name="dataDirectory"/>.</summary>
    public static bool FileExists(string dataDirectory, string name)
    {
        bool exists = File.Exists(Path.Combine(dataDirectory, name));
        Tell(exists, name);
        return exists;
    }

    internal static void Tell(string archivePath, string name, bool exists)
    {
        // Asked thousands of times in a load: no text is made for nobody.
        if (Source.Switch.ShouldTrace(exists ? TraceEventType.Verbose : TraceEventType.Warning)) Tell(exists, $"{Path.GetFileName(archivePath)}:{name}");
    }

    private static void Tell(bool exists, string name) =>
        Source.TraceEvent(exists ? TraceEventType.Verbose : TraceEventType.Warning, 0, PathologicDataException.EscapeControls(name));
}
