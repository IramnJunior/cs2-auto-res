using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CS2AutoRes;

public readonly record struct RefreshRate
{
    public uint Numerator { get; }
    public uint Denominator { get; }

    [JsonConstructor]
    public RefreshRate(uint numerator, uint denominator)
    {
        ArgumentOutOfRangeException.ThrowIfZero(numerator);
        ArgumentOutOfRangeException.ThrowIfZero(denominator);
        uint gcd = numerator;
        for (uint remainder = denominator; remainder != 0;)
            (gcd, remainder) = (remainder, gcd % remainder);
        Numerator = numerator / gcd;
        Denominator = denominator / gcd;
    }
}

public readonly record struct DisplayMode(int Width, int Height, int Frequency, int BitsPerPixel, int Flags)
{
    public RefreshRate? Timing { get; init; }

    public override string ToString()
    {
        string rate = Timing switch
        {
            { Denominator: 1 } whole => $"{whole.Numerator} Hz",
            { Denominator: > 1 } fraction =>
                $"{(decimal)fraction.Numerator / fraction.Denominator:F3} Hz ({fraction.Numerator}/{fraction.Denominator})",
            _ => $"{Frequency} Windows-reported Hz (exact timing unavailable)"
        };
        if (Timing is { Denominator: > 0 } timing && (ulong)timing.Numerator != (ulong)timing.Denominator * (uint)Frequency)
            rate += $" (Windows label: {Frequency} Hz)";
        return $"{Width} × {Height} — {rate}, {BitsPerPixel}-bit, flags 0x{Flags:X}";
    }
}

public sealed record DisplayMonitor(string Name, string AdapterName, string? Identity, bool IsPrimary);
public sealed record DisplaySnapshot(IReadOnlyList<DisplayMonitor> Monitors, DisplayMode? CurrentMode, IReadOnlyList<DisplayMode> Modes);

public static class WindowsDisplays
{
    public static DisplaySnapshot Detect() => Detect(includeModes: true);

    internal static DisplaySnapshot DetectCurrent() => Detect(includeModes: false);

    private static DisplaySnapshot Detect(bool includeModes)
    {
        var monitors = new List<DisplayMonitor>();
        DisplayMode? current = null;
        List<DisplayMode>? modes = includeModes ? [] : null;
        IReadOnlyList<DisplayMode> driverModes = [];
        for (uint index = 0; ; index++)
        {
            var adapter = Device.Create();
            if (!EnumDisplayDevices(null, index, ref adapter, 0)) break;
            if ((adapter.StateFlags & 1) == 0) continue;
            bool primary = (adapter.StateFlags & 4) != 0;
            bool found = false;
            for (uint monitorIndex = 0; ; monitorIndex++)
            {
                var monitor = Device.Create();
                if (!EnumDisplayDevices(adapter.DeviceName, monitorIndex, ref monitor, 1)) break;
                if ((monitor.StateFlags & 1) == 0) continue;
                found = true;
                monitors.Add(new DisplayMonitor(monitor.DeviceString, adapter.DeviceName,
                    string.IsNullOrWhiteSpace(monitor.DeviceID) ? null : adapter.DeviceName + "|" + monitor.DeviceID, primary));
            }
            if (!found) monitors.Add(new DisplayMonitor(adapter.DeviceString, adapter.DeviceName, null, primary));
            if (!primary) continue;
            var settings = DevMode.Create();
            current = EnumDisplaySettings(adapter.DeviceName, -1, ref settings) ? settings.Mode : null;
            var (currentTiming, catalog) = WindowsDisplayTimings.Read(
                adapter.DeviceName, current, settings.DisplayOrientation, includeModes);
            if (current is { } active) current = active with { Timing = currentTiming };
            if (modes is null) continue;
            driverModes = catalog;
            for (int modeIndex = 0; ; modeIndex++)
            {
                settings = DevMode.Create();
                if (!EnumDisplaySettings(adapter.DeviceName, modeIndex, ref settings)) break;
                var mode = settings.Mode;
                if (mode.BitsPerPixel == 32 && mode.Width > 0 && mode.Height > 0 && mode.Frequency > 1 && !modes.Contains(mode))
                    modes.Add(mode);
            }
        }
        return new DisplaySnapshot(monitors, current, modes is null ? [] : MergeDriverModes(modes, driverModes));
    }

    internal static IReadOnlyList<DisplayMode> MergeDriverModes(
        IReadOnlyList<DisplayMode> legacyModes, IReadOnlyList<DisplayMode> driverModes)
    {
        if (driverModes.Count == 0) return legacyModes;
        var byLegacyMode = driverModes.ToLookup(mode => mode with { Timing = null });
        var modes = new List<DisplayMode>();
        foreach (var legacy in legacyModes)
        {
            var matches = byLegacyMode[legacy];
            if (matches.Any()) modes.AddRange(matches.Distinct());
            else modes.Add(legacy);
        }
        return modes;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref Device display, uint flags);

    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DevMode settings);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Device
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
        public static Device Create() => new() { Size = Marshal.SizeOf<Device>() };
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields;
        public int PositionX, PositionY, DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public short LogPixels;
        public int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public int ICMMethod, ICMIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
        public static DevMode Create() => new() { Size = (short)Marshal.SizeOf<DevMode>() };
        public readonly DisplayMode Mode => new(PelsWidth, PelsHeight, DisplayFrequency, BitsPerPel, DisplayFlags);
    }
}
