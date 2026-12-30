using System.Globalization;
using System.Xml;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Formats.Sounds;

/// <summary>Town sound variants and placement settings, in original units. Flags are literal XML element names.</summary>
public sealed record AmbientSound(IReadOnlyDictionary<string, string> Files, float ReferenceDistance,
    float Distance, float MinDelay, float MaxDelay, IReadOnlyList<string> Flags)
{
    /// <summary>Reads one Extras entry from the caller-owned actor archive.</summary>
    public static AmbientSound Read(VfsArchive actors, string path)
    {
        ArgumentNullException.ThrowIfNull(actors);
        if (actors.GetEntry(path).Size > 1 << 20)
            throw new UnsupportedFormatException("Ambient sound XML exceeds the size limit.", path);
        using var buffer = new MemoryStream();
        actors.CopyEntryTo(path, buffer);
        return Parse(path, buffer.ToArray());
    }

    /// <summary>Parses a sound-fake3d Extras document, preserving table-local keys.</summary>
    public static AmbientSound Parse(string name, ReadOnlySpan<byte> xml)
    {
        XmlElement root = SoundTableReader.ReadRoot(name, xml);
        if (root.Name != "Extras" || root["stream_sounds"] is not { } streams)
            throw new UnsupportedFormatException("Expected ambient sound Extras.", name);
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (XmlElement item in streams.ChildNodes.OfType<XmlElement>())
        {
            string file = item.InnerText.Trim();
            if (files.Count >= 64) throw new UnsupportedFormatException("Too many ambient sound variants.", name);
            if (file.Length == 0 || !files.TryAdd(item.Name, file))
                throw new MalformedDataException("Empty file or duplicate ambient sound key.", name);
        }
        float reference = Number("refdist"), distance = Number("dist");
        float min = Number("mindelay"), max = Number("maxdelay");
        if (files.Count == 0 || reference <= 0 || distance < reference || min < 0 || max < min)
            throw new MalformedDataException("Invalid ambient sound variants or ranges.", name);
        string[] flags = ["morning", "day", "evening", "night", "region", "cregion", "dregion"];
        return new(files, reference, distance, min, max, flags.Where(flag => root[flag] != null).ToArray());

        float Number(string field)
        {
            if (!float.TryParse(root[field]?.InnerText, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                || !float.IsFinite(value))
                throw new MalformedDataException("Missing or invalid ambient sound number.", name);
            return value;
        }
    }
}
