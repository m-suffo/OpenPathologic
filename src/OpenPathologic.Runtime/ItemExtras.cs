using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>Reads the <c>Items</c> list of an Extras file: <c>&lt;Item1&gt;&lt;Name&gt;powder&lt;/Name&gt;&lt;Amount&gt;3&lt;/Amount&gt;&lt;/Item1&gt;</c>.
/// Without an amount an item counts one (player_danko.xml lists the glove that way). Entries are the child elements in
/// file order; a repeated element name collapses to its first entry (hypothesis from capture 21, which shows one stack of
/// kerosene although the file lists it twice as <c>Item7</c>). ENG-33 D1-V.</summary>
public static class ItemExtras
{
    private const int MaxAmount = 1_000_000;
    private const int MaxXmlSize = 1024 * 1024;

    /// <summary>Parses an Extras document.</summary>
    public static IReadOnlyList<ItemAmount> Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        if (xml.Length > MaxXmlSize) throw new UnsupportedFormatException("Extras XML exceeds the size limit.");
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return Read(XElement.Load(reader));
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Extras are not well-formed XML.", innerException: error);
        }
    }

    /// <summary>Reads the items of a parsed Extras root.</summary>
    public static IReadOnlyList<ItemAmount> Read(XElement root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var items = new List<ItemAmount>();
        foreach (XElement item in root.Element("Items")?.Elements() ?? [])
        {
            if (!seen.Add(item.Name.LocalName)) continue;
            string name = item.Element("Name")?.Value.Trim() ?? throw new MalformedDataException("An Extras item has no name.");
            int count = 1;
            if (item.Element("Amount") is { } amount)
            {
                if (!double.TryParse(amount.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                    throw new MalformedDataException("An Extras item amount is not a number.");
                count = (int)Math.Clamp(value, 0, MaxAmount);
            }
            if (count > 0) items.Add(new ItemAmount(name, count));
        }
        return items.AsReadOnly();
    }
}
