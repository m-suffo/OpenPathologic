using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using Microsoft.Win32;

namespace OpenPathologic.Demo.Measuring;

/// <summary>A graphics card as Windows lists it. The driver's version is Windows' own number, not the maker's.</summary>
internal sealed record GraphicsCard(string Name, string Driver, string DriverDate, long MemoryBytes);

/// <summary>A screen in use and the card it hangs from.</summary>
internal sealed record Screen(string Card, int Width, int Height, int RefreshHz, bool IsMain);

/// <summary>How the computer gets its power. <paramref name="Battery"/> is a percentage, or null without a battery.</summary>
internal sealed record PowerState(bool? IsPluggedIn, int? Battery, string Plan, string Mode)
{
    public override string ToString() => $"{(IsPluggedIn switch { true => "enchufada", false => "CON BATERÍA (sin enchufar)", null => "no se sabe si está enchufada" })}, " +
        $"{(Battery is { } percent ? $"batería {percent} %" : "sin batería")}, plan «{Plan}», modo «{Mode}»";
}

/// <summary>What the log says of the computer. Nothing in it tells whose it is: no names, serial numbers or network.</summary>
internal sealed record Computer(string Model, string Windows, string Processor, int CoreCount, int FastCoreCount, int ThreadCount, long MemoryBytes, long FreeMemoryBytes,
    IReadOnlyList<GraphicsCard> Cards, IReadOnlyList<Screen> Screens, PowerState Power)
{
    private const string Unknown = "no se sabe";

    /// <summary>The lines of the log. <paramref name="usedCard"/> is the name the game gave, or null when it could not start.</summary>
    internal IEnumerable<string> Describe(string? usedCard)
    {
        yield return $"Modelo: {Model}";
        yield return $"Windows: {Windows}";
        string kinds = FastCoreCount > 0 && FastCoreCount < CoreCount ? $" ({FastCoreCount} rápidos y {CoreCount - FastCoreCount} de bajo consumo)" : "";
        yield return $"Procesador: {Processor}, {CoreCount} núcleos{kinds}, {ThreadCount} hilos";
        yield return $"Memoria: {Gigabytes(MemoryBytes)}, libre al empezar {Gigabytes(FreeMemoryBytes)}";
        if (Cards.Count == 0) yield return $"Placas de video: {Unknown}";
        foreach (GraphicsCard card in Cards)
            yield return $"Placa de video: {card.Name}, {(card.MemoryBytes > 0 ? Gigabytes(card.MemoryBytes) : "memoria compartida o desconocida")}, driver {card.Driver} del {card.DriverDate}" +
                (Cards.Count > 1 && usedCard != null && IsSame(card.Name, usedCard) ? "  <-- LA QUE USÓ EL JUEGO" : "");
        yield return $"Placa que usó el juego: {usedCard ?? "ninguna, no llegó a abrirse"}";
        foreach (Screen screen in Screens)
            yield return $"Pantalla{(screen.IsMain ? " principal" : "")}: {screen.Width}x{screen.Height} a {screen.RefreshHz} Hz, conectada a {screen.Card}";
        yield return $"Energía: {Power}";
    }

    // Vulkan and Windows may write the same card with or without the maker's mark.
    private static bool IsSame(string one, string other) => Plain(one) == Plain(other) || Plain(one).Contains(Plain(other), StringComparison.Ordinal) || Plain(other).Contains(Plain(one), StringComparison.Ordinal);

    private static string Plain(string name) => new([.. name.Replace("(R)", "", StringComparison.OrdinalIgnoreCase).Replace("(TM)", "", StringComparison.OrdinalIgnoreCase)
        .Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    private static string Gigabytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (double)(1L << 30):F1} GB");

    /// <summary>Reads this computer. What Windows does not say stays as unknown.</summary>
    [SupportedOSPlatform("windows")]
    internal static Computer Read()
    {
        const string bios = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", windows = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        string build = Text(windows, "CurrentBuild");
        // Windows 11 still calls itself 10 there.
        string product = int.TryParse(build, out int number) && number >= 22000 ? Text(windows, "ProductName").Replace("Windows 10", "Windows 11", StringComparison.Ordinal) : Text(windows, "ProductName");
        (int cores, int fast) = Cores();
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        _ = GlobalMemoryStatusEx(ref memory);
        return new Computer($"{Text(bios, "SystemManufacturer")} {Text(bios, "SystemProductName")}", $"{product} {Text(windows, "DisplayVersion")}, compilación {build}.{Text(windows, "UBR")}",
            Text(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"), cores, fast, Environment.ProcessorCount,
            (long)memory.Total, (long)memory.Free, ReadCards(), ReadScreens(), ReadPower());
    }

    /// <summary>The power now: somebody may pull the plug in the middle.</summary>
    [SupportedOSPlatform("windows")]
    internal static PowerState ReadPower()
    {
        bool isRead = GetSystemPowerStatus(out PowerStatus status);
        string plan = Unknown, mode = Unknown;
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr scheme) == 0)
            {
                plan = PlanName(Marshal.PtrToStructure<Guid>(scheme));
                _ = LocalFree(scheme);
            }
            if (PowerGetEffectiveOverlayScheme(out Guid overlay) == 0) mode = ModeName(overlay);
        }
        // Windows before 10 1709 has no modes.
        catch (EntryPointNotFoundException)
        {
        }
        return new PowerState(isRead ? status.Line switch { 0 => false, 1 => true, _ => null } : null,
            isRead && (status.Flags & 128) == 0 && status.Percent <= 100 ? status.Percent : null, plan, mode);
    }

    internal static string PlanName(Guid scheme) => scheme.ToString() switch
    {
        "381b4222-f694-41f0-9685-ff5bb260df2e" => "Equilibrado",
        "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" => "Alto rendimiento",
        "a1841308-3541-4fab-bc81-f71556f20b4a" => "Economizador",
        "e9a42b02-d5df-448d-aa00-03f14749eb61" => "Máximo rendimiento",
        _ => "propio del fabricante o del dueño"
    };

    internal static string ModeName(Guid overlay) => overlay.ToString() switch
    {
        "00000000-0000-0000-0000-000000000000" => "Equilibrado",
        "961cc777-2547-4f9d-8174-7d86181b8a7a" => "Mejor eficiencia",
        "3af9b8d9-7c97-431d-ad78-34a8bfea439f" => "Mejor rendimiento",
        "ded574b5-45a0-4f42-8737-46345c09c238" => "Máximo rendimiento",
        _ => "otro"
    };

    [SupportedOSPlatform("windows")]
    private static List<GraphicsCard> ReadCards()
    {
        var cards = new List<GraphicsCard>();
        using RegistryKey? all = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (string name in all?.GetSubKeyNames().Where(name => name.All(char.IsDigit)) ?? [])
        {
            try
            {
                using RegistryKey? card = all!.OpenSubKey(name);
                if (card?.GetValue("DriverDesc") is not string title) continue;
                long bytes = (card.GetValue("HardwareInformation.qwMemorySize") ?? card.GetValue("HardwareInformation.MemorySize")) switch
                {
                    long value => value,
                    int value => (uint)value,
                    byte[] { Length: 8 } raw => BitConverter.ToInt64(raw),
                    byte[] { Length: 4 } raw => BitConverter.ToUInt32(raw),
                    _ => 0
                };
                cards.Add(new GraphicsCard(title, card.GetValue("DriverVersion") as string ?? Unknown, card.GetValue("DriverDate") as string ?? Unknown, bytes));
            }
            catch (SecurityException)
            {
                // Not every key of the list is a card.
            }
        }
        return [.. cards.Distinct()];
    }

    private static List<Screen> ReadScreens()
    {
        var screens = new List<Screen>();
        for (uint i = 0; ; i++)
        {
            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref device, 0)) return screens;
            var mode = new DisplayMode { Size = (short)Marshal.SizeOf<DisplayMode>() };
            const int attached = 1, main = 4, current = -1;
            if ((device.Flags & attached) != 0 && EnumDisplaySettings(device.Name, current, ref mode))
                screens.Add(new Screen(device.Text, mode.Width, mode.Height, mode.RefreshHz, (device.Flags & main) != 0));
        }
    }

    // All the cores and how many are of the fastest kind.
    private static (int All, int Fast) Cores()
    {
        const int relation = 0;
        uint length = 0;
        _ = GetLogicalProcessorInformationEx(relation, null, ref length);
        byte[] data = new byte[length];
        if (length == 0 || !GetLogicalProcessorInformationEx(relation, data, ref length)) return (0, 0);
        var kinds = new List<byte>();
        // Each record: relation (4 bytes), its size (4), flags (1), efficiency class (1).
        for (int at = 0; at + 10 <= length; at += Math.Max(10, BitConverter.ToInt32(data, at + 4))) kinds.Add(data[at + 9]);
        return (kinds.Count, kinds.Count(kind => kind == kinds.Max()));
    }

    [SupportedOSPlatform("windows")]
    private static string Text(string key, string name)
    {
        try
        {
            return Registry.GetValue(key, name, null)?.ToString()?.Trim() is { Length: > 0 } text ? text : Unknown;
        }
        catch (Exception exception) when (exception is SecurityException or IOException)
        {
            return Unknown;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Free, TotalPage, FreePage, TotalVirtual, FreeVirtual, FreeExtended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte Line, Flags, Percent, Saver;
        public int Life, FullLife;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    // DEVMODEW, with the members that are not read as gaps.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct DisplayMode
    {
        [FieldOffset(68)] public short Size;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(184)] public int RefreshHz;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("kernel32.dll")]
    private static extern bool GetLogicalProcessorInformationEx(int relation, byte[]? data, ref uint length);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice found, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DisplayMode found);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetEffectiveOverlayScheme(out Guid scheme);
}
