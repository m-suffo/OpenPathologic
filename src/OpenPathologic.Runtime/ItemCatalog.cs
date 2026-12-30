using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using OpenPathologic.Formats;
using OpenPathologic.Formats.Vfs;

namespace OpenPathologic.Runtime;

/// <summary>One item type of <c>items.xml</c>: its ID (what <c>GetItemID</c> returns), name, largest stack, the inventory
/// tab it lives in (<c>Category</c>, equal to the <c>Container</c> of the player's starting items), the icon and the
/// message ID of its description, and the script its <c>OnUse</c> property names (null when the item cannot be used).
/// <c>Microscope</c> is the sample number of the <c>Microscope</c> property (blood, organs: the number picks the video of the
/// microscope window, ENG-43q); null for items that cannot be looked at.
/// <c>Weapon</c> is the <c>Weapon</c> property of the weapons of <c>items_man.xml</c>; <c>Group</c> is the <c>Group</c> property
/// (clothes: 1 to 4, one worn item per group); <c>SelectScript</c> is the script of <c>OnSelect</c>, which the clothes carry.
/// <c>HasDurability</c> is whether it wears; <c>LargeSprite</c> is the big picture of its tooltip (<c>Sprite2</c>).
/// <c>HasUses</c> is the property of the lockpick, spent by use.
/// <c>BarterPrices</c> are the <c>BarterPrice1</c> to <c>BarterPrice10</c> properties by number (ENG-58, see <see cref="TradeTerms"/>).
/// ENG-33 D1-V, ENG-43a, ENG-43c.</summary>
public sealed record ItemDefinition(int Id, string Name, int MaxStackSize, int Category, string? Sprite, int? DescriptionId,
    string? UseScript = null, string? Weapon = null, int? Group = null, string? SelectScript = null, int? Microscope = null,
    ClothesArmor? Armor = null, bool HasDurability = false, string? LargeSprite = null,
    IReadOnlyDictionary<int, int>? BarterPrices = null, bool HasUses = false)
{
    // Ours: no limit was found in the data; it only keeps a save sane.
    private const int MaxLooseCount = 99;

    /// <summary>How many the player can carry. A lockpick does not stack: hypothesis, each one takes a slot of its own in the original.
    /// Here they share one slot with a count.</summary>
    public int MaxCount => HasUses ? MaxLooseCount : MaxStackSize;
}

/// <summary>The five <c>armor*</c> constants of a piece of clothes, read from the literals of its <c>OnSelect</c> script
/// (ENG-43p table, ENG-43t). PROVISIONAL: the original script adds them scaled by a durability that decays and lowers it when the
/// player is hit; here they apply at full value while the item is worn. <c>General</c> is <c>armor</c> and <c>Physical</c> is
/// <c>armor_phys</c>; <c>PlayerState</c> already counts both as physical protection (hypothesis: the same, as the player's own
/// <c>armor</c> and <c>armor_phys</c> are summed that way). <c>Bullet</c>, <c>Fire</c> and <c>Disease</c> are percentage points
/// as well (hypothesis: the same 0 to 100 scale).</summary>
public sealed record ClothesArmor(int General, int Fire, int Physical, int Bullet, int Disease, float WearHours = 0);

/// <summary>The item types of World.vfs: <c>items.xml</c> and the player's <c>items_man.xml</c> (which only adds weapons and
/// tools), with the description IDs of <c>items_base.xml</c>. Immutable after construction. Not thread-safe to build.</summary>
public sealed class ItemCatalog
{
    private const int MaxXmlSize = 1024 * 1024;
    private const int MaxItemCount = 4096;
    private readonly Dictionary<string, ItemDefinition> _byName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, ItemDefinition> _byId = [];

    private ItemCatalog()
    {
    }

    /// <summary>Every item type, in file order.</summary>
    public IReadOnlyList<ItemDefinition> Items { get; private set; } = [];

    /// <summary>Reads the catalog from an open World archive, which the caller keeps owning.</summary>
    public static ItemCatalog Read(VfsArchive world)
    {
        ArgumentNullException.ThrowIfNull(world);
        // ENG-43t: the clothes' armour constants live in the OnSelect scripts of Scripts.vfs, beside World.vfs. Without that archive
        // (a partial data directory) the clothes carry no armour.
        string scripts = Path.Combine(Path.GetDirectoryName(world.FilePath) ?? "", "Scripts.vfs");
        if (!File.Exists(scripts)) return Parse(Text(world, "items.xml"), Text(world, "items_man.xml"), Text(world, "items_base.xml"));
        using var archive = VfsArchive.Open(scripts, useCp1251: true);
        return Parse(Text(world, "items.xml"), Text(world, "items_man.xml"), Text(world, "items_base.xml"),
            script => ReadClothesArmor(archive, script));
    }

    /// <summary>Reads the five <c>armor*</c> constants of an <c>OnSelect</c> script: the first literal naming each property that is
    /// followed, five instructions later, by the push of an integer (opcode 2, value in the last four operand bytes; confirmed on the
    /// 11 clothes scripts by ENG-43p). Returns null when the script is missing or has no such shape.</summary>
    public static ClothesArmor? ReadClothesArmor(VfsArchive scripts, string script)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        ArgumentNullException.ThrowIfNull(script);
        if (!scripts.Contains(script)) return null;
        VfsEntry entry = scripts.GetEntry(script);
        if (entry.Size > Formats.Scripts.ScriptReader.MaxSize) throw new UnsupportedFormatException("Script exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        scripts.ReadPrefix(entry.Path, bytes);
        return ParseClothesArmor(Formats.Scripts.ScriptReader.Parse(bytes));
    }

    /// <summary>The armour constants of a disassembled <c>OnSelect</c> script, or null when it lacks the shape.</summary>
    public static ClothesArmor? ParseClothesArmor(Formats.Scripts.ScriptData data)
    {
        string[] names = ["armor", "armor_fire", "armor_phys", "armor_bullet", "armor_disease"];
        int[] values = new int[names.Length];
        for (int n = 0; n < names.Length; n++)
        {
            bool found = false;
            for (int i = 0; i + 5 < data.Instructions.Count && !found; i++)
            {
                if (data.Instructions[i].Literal != names[n]) continue;
                Formats.Scripts.ScriptInstruction push = data.Instructions[i + 5];
                if (push.Opcode != 2 || push.Operands.Count != 8) continue;
                values[n] = BitConverter.ToInt32([.. push.Operands.Skip(4)]);
                found = true;
            }
            if (!found) return null;
            if (values[n] is < 0 or > 100) return null;
        }
        // The first float literal is the game hours a worn piece takes to lose one point (instructions 31 and 36, ENG-52).
        Formats.Scripts.ScriptInstruction? hours = data.Instructions.FirstOrDefault(op => op.Opcode == 19 && op.Operands.Count == 4);
        float wear = hours == null ? 0 : BitConverter.ToSingle([.. hours.Operands]);
        return new ClothesArmor(values[0], values[1], values[2], values[3], values[4], float.IsFinite(wear) && wear > 0 ? wear : 0);
    }

    /// <summary>Parses the three files. <paramref name="manXml"/> and <paramref name="baseXml"/> may be null;
    /// <paramref name="armorOf"/> gives the armour of an <c>OnSelect</c> script name (ENG-43t).</summary>
    public static ItemCatalog Parse(string itemsXml, string? manXml = null, string? baseXml = null,
        Func<string, ClothesArmor?>? armorOf = null)
    {
        ArgumentNullException.ThrowIfNull(itemsXml);
        var descriptions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (baseXml != null)
            foreach (XElement prop in Load(baseXml).Element("props")?.Elements() ?? [])
                if (prop.Element("Description") is { } description) descriptions[prop.Name.LocalName] = Integer(description);
        var catalog = new ItemCatalog();
        var all = new List<ItemDefinition>();
        foreach (string xml in manXml == null ? [itemsXml] : new[] { itemsXml, manXml })
            foreach (XElement item in Load(xml).Elements("Item"))
            {
                if (all.Count == MaxItemCount) throw new UnsupportedFormatException("Too many item types.");
                string name = ((string?)item.Attribute("Name"))?.Trim() ?? throw new MalformedDataException("An item has no name.");
                XElement? properties = item.Element("Properties");
                string? select = properties?.Element("OnSelect")?.Element("Script")?.Value.Trim() is { Length: > 0 } script ? script : null;
                var definition = new ItemDefinition(Integer(item.Attribute("ID")), name,
                    Integer(item.Attribute("MaxStackSize")),
                    item.Element("Properties")?.Element("Category") is { } category ? Integer(category) : 0,
                    item.Element("Sprite")?.Value.Trim().Replace('\\', '/'),
                    descriptions.TryGetValue(name, out int key) ? key : null,
                    properties?.Element("OnUse")?.Element("Script")?.Value.Trim() is { Length: > 0 } use ? use : null,
                    properties?.Element("Weapon")?.Value.Trim() is { Length: > 0 } weapon ? weapon : null,
                    properties?.Element("Group") is { } group ? Integer(group) : null,
                    select,
                    properties?.Element("Microscope") is { } sample ? Integer(sample) : null,
                    select != null ? armorOf?.Invoke(select) : null,
                    properties?.Element("HasDurability") != null,
                    item.Element("Sprite2")?.Value.Trim().Replace('\\', '/') is { Length: > 0 } large ? large : null,
                    BarterPrices(properties),
                    properties?.Element("HasUses") != null);
                // The first declaration wins, as in the other readers of repeated Extras.
                if (catalog._byName.TryAdd(name, definition))
                {
                    catalog._byId.TryAdd(definition.Id, definition);
                    all.Add(definition);
                }
            }
        catalog.Items = all.AsReadOnly();
        return catalog;
    }

    /// <summary>The item type with this name (case-insensitive), or null.</summary>
    public ItemDefinition? Find(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _byName.GetValueOrDefault(name);
    }

    /// <summary>The item type with this ID, or null.</summary>
    public ItemDefinition? FindById(int id) => _byId.GetValueOrDefault(id);

    private static Dictionary<int, int>? BarterPrices(XElement? properties)
    {
        Dictionary<int, int>? prices = null;
        foreach (XElement each in properties?.Elements() ?? [])
            if (TradeTerms.Number(each, "BarterPrice") is { } profile) (prices ??= []).TryAdd(profile, Integer(each));
        return prices;
    }

    private static string Text(VfsArchive archive, string path)
    {
        VfsEntry entry = archive.GetEntry(path);
        if (entry.Size > MaxXmlSize) throw new UnsupportedFormatException("Item XML exceeds the size limit.", entry.Path, entry.Offset);
        byte[] bytes = new byte[entry.Size];
        archive.ReadPrefix(entry.Path, bytes);
        return System.Text.Encoding.Latin1.GetString(bytes);
    }

    private static XElement Load(string xml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            XElement root = XElement.Load(reader);
            return root.Name.LocalName == "Items" ? root : throw new MalformedDataException("Unexpected item XML root.");
        }
        catch (XmlException error)
        {
            throw new MalformedDataException("Invalid item XML.", innerException: error);
        }
    }

    private static int Integer(XObject? source)
    {
        string? text = source switch { XElement element => element.Value, XAttribute attribute => attribute.Value, _ => null };
        return int.TryParse(text?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value)
            ? value : throw new MalformedDataException("Invalid item XML: a number is missing or not an integer.");
    }
}
