using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using OpenPathologic.Formats;

namespace OpenPathologic.Runtime;

/// <summary>How an actor trades, from the properties of its Extras, as <c>ui_trade_any.bin</c> reads them. With <c>barter</c> it swaps
/// goods without money by that profile of the items' <c>BarterPrice</c>: it takes the ones above zero and gives the ones below.
/// Without it, it trades for money and changes the price by the percentages <c>sellf1</c> to <c>sellf12</c> (what the player sells)
/// and <c>buyf1</c> to <c>buyf12</c> (what the player buys), the last one up to the day. Immutable. ENG-58.</summary>
public sealed class TradeTerms
{
    private const int LastDay = 12;
    private readonly Dictionary<int, float> _selling = [];
    private readonly Dictionary<int, float> _buying = [];

    private TradeTerms()
    {
    }

    /// <summary>Trade for money at the plain prices.</summary>
    public static TradeTerms Plain { get; } = new();

    /// <summary>The number of the <c>BarterPrice</c> the actor swaps by, or null when it trades for money.</summary>
    public int? BarterProfile { get; private init; }

    /// <summary>Reads the properties of an Extras document. The files it refers to are not followed.</summary>
    public static TradeTerms Parse(string xml)
    {
        ArgumentNullException.ThrowIfNull(xml);
        XElement? properties;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            properties = XElement.Load(reader).Element("Properties");
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Trader XML is not well-formed.", innerException: error);
        }
        if (properties == null) return Plain;
        int? profile = properties.Element("barter") is { } barter
            ? int.TryParse(barter.Value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value
                : throw new MalformedDataException("A barter profile is not a number.")
            : null;
        // The script takes profile 0 as money.
        var terms = new TradeTerms { BarterProfile = profile is 0 ? null : profile };
        foreach (XElement each in properties.Elements())
        {
            if (Number(each, "sellf") is { } sale) terms._selling.TryAdd(sale, Percent(each));
            else if (Number(each, "buyf") is { } purchase) terms._buying.TryAdd(purchase, Percent(each));
        }
        return terms;
    }

    /// <summary>The price of one unit, or null when it cannot change hands. <paramref name="condition"/> is out of 100 for what
    /// wears: in money, new costs the whole price and worn out half of it.</summary>
    public int? PriceOf(ItemDefinition item, ItemPrices? prices, int day, bool playerBuys, int condition = 100)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (BarterProfile is { } profile)
        {
            int value = item.BarterPrices?.GetValueOrDefault(profile) ?? 0;
            return value == 0 || value < 0 != playerBuys ? null : Math.Abs(value);
        }
        if (prices?.OnDay(item.Name, day) is not { } price) return null;
        // Hypothesis: each step drops the fraction, as the script keeps the price in an integer.
        if (item.HasDurability) price = (int)(price * 0.5 * (1 + condition / 100.0));
        return (int)(price * (double)Factor(playerBuys ? _buying : _selling, day) / 100);
    }

    /// <summary>The number that ends the name of a property, or null when it is not <paramref name="prefix"/> and a number.</summary>
    internal static int? Number(XElement property, string prefix) =>
        property.Name.LocalName is { } name && name.StartsWith(prefix, StringComparison.Ordinal) &&
        int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number : null;

    private static float Factor(Dictionary<int, float> factors, int day)
    {
        float factor = 100;
        for (int n = 1; n <= Math.Min(day, LastDay); n++) factor = factors.GetValueOrDefault(n, factor);
        return factor;
    }

    private static float Percent(XElement property) =>
        float.TryParse(property.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value) && value >= 0
            ? value : throw new MalformedDataException("A trade percentage is not a number.");
}
