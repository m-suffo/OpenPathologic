using System.Xml;

namespace OpenPathologic.Formats.Sounds;

/// <summary>A named table of sound keys. <paramref name="Name"/> says where it came from (for example an archive path).</summary>
/// <param name="Name">Logical name of the source file.</param>
/// <param name="Entries">Sound key to Sounds.vfs file name; keys compare ignoring case.</param>
public sealed record SoundTable(string Name, IReadOnlyDictionary<string, string> Entries);

/// <summary>
/// Reads the XML shapes that map a sound key to an Ogg file name: the world table and the shared actor tables
/// (<c>&lt;sounds&gt;&lt;key&gt;file.ogg&lt;/key&gt;…</c>) and the <c>&lt;Sounds&gt;</c> block of an actor's Extras file.
/// </summary>
public static class SoundTableReader
{
    private const int MaxXmlSize = 1 << 20;
    private const int MaxEntries = 4096;

    /// <summary>Parses a table from XML bytes. An Extras file without a <c>Sounds</c> block yields an empty table.</summary>
    /// <exception cref="MalformedDataException">The XML is invalid, a key repeats, or a value is empty.</exception>
    /// <exception cref="UnsupportedFormatException">The root element is neither <c>sounds</c> nor <c>Extras</c>, or the file is too large.</exception>
    public static SoundTable Parse(string name, ReadOnlySpan<byte> xml) => ParseTable(name, ReadRoot(name, xml));

    internal static XmlElement ReadRoot(string name, ReadOnlySpan<byte> xml)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (xml.Length > MaxXmlSize) throw new UnsupportedFormatException("Sound table exceeds the size limit.", name);
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        var document = new XmlDocument { XmlResolver = null };
        try
        {
            using var stream = new MemoryStream(xml.ToArray(), writable: false);
            using var reader = XmlReader.Create(stream, settings);
            document.Load(reader);
        }
        catch (XmlException exception)
        {
            throw new MalformedDataException($"Invalid sound table XML: {exception.Message}", name);
        }
        return document.DocumentElement ?? throw new MalformedDataException("Sound table has no root element.", name);
    }

    private static SoundTable ParseTable(string name, XmlElement root)
    {
        XmlElement? container = root.Name switch
        {
            // "Sounds" is the root of the tables other Extras refer to (player_sounds_man.xml, pers_sounds.xml).
            "sounds" or "Sounds" => root,
            "Extras" => root["Sounds"],
            _ => throw new UnsupportedFormatException("Unsupported sound table root.", name)
        };
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (container != null)
        {
            foreach (XmlElement child in container.ChildNodes.OfType<XmlElement>())
            {
                if (entries.Count >= MaxEntries) throw new UnsupportedFormatException("Sound table has too many entries.", name);
                string file = child.InnerText.Trim();
                if (file.Length == 0) throw new MalformedDataException("Sound table entry has no file name.", name);
                if (!entries.TryAdd(child.Name, file)) throw new MalformedDataException("Duplicate sound key.", name);
            }
        }
        return new SoundTable(name, entries);
    }
}
