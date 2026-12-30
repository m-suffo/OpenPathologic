using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>The base price of each item type: the plain <c>Price</c> of every <c>Items/props/&lt;item&gt;</c> node of
/// <c>prices.xml</c> in World.vfs. The numbered <c>Price2</c> to <c>Price12</c> nodes are the other price levels; <c>ui_trade_any.bin</c>
/// takes the last one up to the day (ENG-58), and repairs ask for each by its number (ENG-52). Immutable. ENG-41o.</summary>
public sealed class ItemPrices
{
    private const int MaxXmlSize = 1024 * 1024;
    private readonly Dictionary<string, int> _prices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Item, string Property), int> _numbered = [];

    private ItemPrices()
    {
    }

    /// <summary>Reads <c>prices.xml</c> from an open World archive, which the caller keeps owning.</summary>
    public static ItemPrices Read(VfsArchive world)
    {
        ArgumentNullException.ThrowIfNull(world);
        VfsEntry entry = world.GetEntry("prices.xml");
        if (entry.Size > MaxXmlSize) throw new UnsupportedFormatException("Price XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        world.ReadPrefix(entry.Path, bytes);
        return Parse(System.Text.Encoding.Latin1.GetString(bytes));
    }

    /// <summary>Parses a prices document.</summary>
    public static ItemPrices Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        var prices = new ItemPrices();
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            foreach (XElement item in XElement.Load(reader).Element("props")?.Elements() ?? [])
                foreach (XElement price in item.Elements())
                {
                    string name = price.Name.LocalName;
                    if (!name.StartsWith("Price", StringComparison.Ordinal) ||
                        !int.TryParse(price.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value <= 0) continue;
                    if (name == "Price") prices._prices.TryAdd(item.Name.LocalName, value);
                    prices._numbered.TryAdd((item.Name.LocalName.ToUpperInvariant(), name), value);
                }
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Price XML is not well-formed.", innerException: error);
        }
        return prices;
    }

    /// <summary>The base price of one unit, or null when the table has none for the item.</summary>
    public int? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _prices.TryGetValue(name, out int price) ? price : null;
    }

    /// <summary>The price on a day: the last of <c>Price</c> (day 1) and <c>Price2</c> to <c>Price12</c> up to that day, or null.</summary>
    public int? OnDay(string name, int day)
    {
        int? price = Find(name);
        for (int n = 2; n <= Math.Min(day, 12); n++)
            price = Find(name, string.Create(CultureInfo.InvariantCulture, $"Price{n}")) ?? price;
        return price;
    }

    /// <summary>The value of a price node by its own name (<c>Price</c>, <c>Price2</c> to <c>Price12</c>), or null.</summary>
    public int? Find(string item, string property)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(property);
        return _numbered.TryGetValue((item.ToUpperInvariant(), property), out int price) ? price : null;
    }
}
