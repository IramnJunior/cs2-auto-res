using System.Runtime.InteropServices;

namespace CS2AutoRes;

public readonly record struct DisplayMode(int Width, int Height, int Frequency, int BitsPerPixel, int Flags)
{
    public override string ToString() => $"{Width} × {Height} — {Frequency} Windows-reported Hz, {BitsPerPixel}-bit, flags 0x{Flags:X}";
}

public sealed record DisplayMonitor(string Name, string AdapterName, string? Identity, bool IsPrimary);
public sealed record DisplaySnapshot(IReadOnlyList<DisplayMonitor> Monitors, DisplayMode? CurrentMode, IReadOnlyList<DisplayMode> Modes);

public static class WindowsDisplays
{
    public static DisplaySnapshot Detect()
    {
        var monitors = new List<DisplayMonitor>();
        DisplayMode? current = null;
        var modes = new List<DisplayMode>();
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
            if (EnumDisplaySettings(adapter.DeviceName, -1, ref settings)) current = settings.Mode;
            for (int modeIndex = 0; ; modeIndex++)
            {
                settings = DevMode.Create();
                if (!EnumDisplaySettings(adapter.DeviceName, modeIndex, ref settings)) break;
                var mode = settings.Mode;
                if (mode.BitsPerPixel == 32 && mode.Width > 0 && mode.Height > 0 && mode.Frequency > 1 && !modes.Contains(mode))
                    modes.Add(mode);
            }
        }
        return new DisplaySnapshot(monitors, current, modes);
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
