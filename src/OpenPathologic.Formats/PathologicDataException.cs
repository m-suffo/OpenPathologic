using System.Globalization;
using System.Text;

namespace OpenPathologic.Formats;

/// <summary>
/// Base type for problems in original data: <see cref="MalformedDataException"/> or
/// <see cref="UnsupportedFormatException"/>. Caller errors use <see cref="ArgumentException"/>
/// and operating-system failures use <see cref="IOException"/>.
/// </summary>
public abstract class PathologicDataException : Exception
{
    /// <param name="message">One English sentence ending with a period, without the context below.</param>
    /// <param name="resourcePath">Logical path inside the archive or file, if known.</param>
    /// <param name="offset">Byte offset from the start of the containing file or stream, if known.</param>
    /// <param name="innerException">The exception that exposed the problem, if any.</param>
    protected PathologicDataException(string message, string? resourcePath, long? offset, Exception? innerException)
        : base(message, innerException)
    {
        ResourcePath = resourcePath is null ? null : EscapeControls(resourcePath);
        Offset = offset;
    }

    /// <summary>Logical path inside the archive or file, if known. Control and format characters
    /// are escaped as <c>\uXXXX</c> because names come from untrusted data.</summary>
    public string? ResourcePath { get; }

    /// <summary>Byte offset from the start of the containing file or stream, if known.</summary>
    public long? Offset { get; }

    // Untrusted names reach console diagnostics (ENG-04 F1).
    internal static string EscapeControls(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                result.Append(rune.IsBmp ? $"\\u{rune.Value:x4}" : $"\\U{rune.Value:x8}");
            else
                result.Append(rune);
        }
        return result.ToString();
    }
}
