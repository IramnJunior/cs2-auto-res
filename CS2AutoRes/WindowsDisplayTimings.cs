using System.Runtime.InteropServices;

namespace CS2AutoRes;

internal static class WindowsDisplayTimings
{
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    private const int ErrorInsufficientBuffer = 122;
    private const uint X8R8G8B8 = 22;
    private const uint RoundedFakeMode = 1 << 1;
    private const uint VirtualRefreshRate = 1 << 8;
    private const uint OnlyActivePaths = 0x2, VirtualModeAware = 0x10, VirtualRefreshRateAware = 0x40;
    private const uint ActivePath = 0x1, SupportsVirtualMode = 0x8, BoostRefreshRate = 0x10;
    private const uint SourceModeType = 1, TargetModeType = 2;
    private const int Interlaced = 2;

    internal static (RefreshRate? CurrentTiming, IReadOnlyList<DisplayMode> DriverModes) Read(
        string adapterName, DisplayMode? current, int orientation, bool includeModes)
    {
        if (current is null && !includeModes) return (null, []);
        var adapter = new OpenAdapter { DeviceName = adapterName };
        if (D3DKMTOpenAdapterFromGdiDisplayName(ref adapter) != 0) return (null, []);
        try
        {
            return (current is { } mode ? ReadCurrent(adapter, mode) : null,
                includeModes ? ReadCatalog(adapter, orientation) : []);
        }
        finally
        {
            D3DKMTCloseAdapter(new CloseAdapter { Handle = adapter.Handle });
        }
    }

    private static IReadOnlyList<DisplayMode> ReadCatalog(OpenAdapter adapter, int orientation)
    {
        var list = new ModeList { Handle = adapter.Handle, SourceId = adapter.SourceId };
        if (D3DKMTGetDisplayModeList(ref list) != 0) return [];
        int stride = Marshal.SizeOf<DriverMode>();
        for (int attempt = 0; attempt < 2 && list.Count > 0 && list.Count <= int.MaxValue / stride; attempt++)
        {
            uint capacity = list.Count;
            IntPtr buffer = Marshal.AllocHGlobal((int)capacity * stride);
            list.Modes = buffer;
            try
            {
                int status = D3DKMTGetDisplayModeList(ref list);
                if (status == StatusBufferTooSmall) continue;
                if (status != 0 || list.Count > capacity) return [];
                var modes = new List<DisplayMode>();
                for (int index = 0; index < list.Count; index++)
                {
                    var row = Marshal.PtrToStructure<DriverMode>(buffer + index * stride);
                    if (row.Format != X8R8G8B8 || row.Orientation != orientation + 1 ||
                        row.Width is 0 or > int.MaxValue || row.Height is 0 or > int.MaxValue ||
                        row.IntegerRefreshRate is <= 1 or > int.MaxValue) continue;

                    var mode = new DisplayMode((int)row.Width, (int)row.Height, (int)row.IntegerRefreshRate, 32, 0);
                    if (GdiScanlineFlags(row.ScanlineOrdering) is not { } flags)
                    {
                        modes.Add(mode);
                        modes.Add(mode with { Flags = Interlaced });
                        continue;
                    }
                    var timing = row.RefreshRate.Exact;
                    if (timing is { Denominator: 1 } &&
                        ((row.Flags & RoundedFakeMode) != 0 || (row.ExtendedFlags & VirtualRefreshRate) != 0)) timing = null;
                    modes.Add(mode with { Flags = flags, Timing = timing });
                }
                return modes;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return [];
    }

    private static RefreshRate? ReadCurrent(OpenAdapter adapter, DisplayMode current)
    {
        uint flags = OnlyActivePaths | VirtualModeAware;
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) flags |= VirtualRefreshRateAware;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int status = GetDisplayConfigBufferSizes(flags, out uint pathCount, out uint modeCount);
            if (status == ErrorInsufficientBuffer) continue;
            if (status != 0 || pathCount == 0 || modeCount == 0) return null;
            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            status = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (status == ErrorInsufficientBuffer) continue;
            if (status != 0) return null;

            PathInfo? match = null;
            for (int index = 0; index < pathCount; index++)
            {
                ref readonly var path = ref paths[index];
                if ((path.Flags & ActivePath) == 0 || path.Source.Adapter != adapter.Adapter || path.Source.Id != adapter.SourceId)
                    continue;
                if (match is not null) return null;
                match = path;
            }
            if (match is not { } active || active.Target.Available == 0 || (active.Flags & BoostRefreshRate) != 0)
                return null;

            bool virtualMode = (active.Flags & SupportsVirtualMode) != 0;
            uint sourceIndex = virtualMode ? active.Source.ModeIndex >> 16 : active.Source.ModeIndex;
            uint targetIndex = virtualMode ? active.Target.ModeIndex >> 16 : active.Target.ModeIndex;
            uint invalidIndex = virtualMode ? ushort.MaxValue : uint.MaxValue;
            if (sourceIndex >= modeCount || targetIndex >= modeCount || sourceIndex == invalidIndex || targetIndex == invalidIndex)
                return null;
            ref readonly var source = ref modes[sourceIndex];
            ref readonly var target = ref modes[targetIndex];
            if (source.Type != SourceModeType || source.Id != active.Source.Id || source.Adapter != active.Source.Adapter ||
                target.Type != TargetModeType || target.Id != active.Target.Id || target.Adapter != active.Target.Adapter ||
                source.SourceWidth != current.Width || source.SourceHeight != current.Height ||
                GdiScanlineFlags(target.Signal.ScanlineOrdering) != (current.Flags & Interlaced)) return null;

            // The path may describe a virtual refresh rate; use the target's actual signal.
            return target.Signal.VSync.Exact;
        }
        return null;
    }

    private static int? GdiScanlineFlags(uint scanlineOrdering) => scanlineOrdering switch
    {
        1 => 0,
        2 or 3 => Interlaced,
        _ => null
    };

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTOpenAdapterFromGdiDisplayName(ref OpenAdapter adapter);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTCloseAdapter(in CloseAdapter adapter);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern int D3DKMTGetDisplayModeList(ref ModeList list);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] PathInfo[] paths,
        ref uint modeCount, [Out] ModeInfo[] modes, IntPtr topology);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Luid(uint LowPart, int HighPart);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OpenAdapter
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public uint Handle;
        public Luid Adapter;
        public uint SourceId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CloseAdapter
    {
        public uint Handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ModeList
    {
        public uint Handle, SourceId;
        public IntPtr Modes;
        public uint Count;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DriverMode
    {
        public uint Width, Height, Format, IntegerRefreshRate;
        public Rational RefreshRate;
        // SDK mode flags occupy two UINTs, including the alignment break after RoundedFakeMode.
        public uint ScanlineOrdering, Orientation, FixedOutput, Flags, ExtendedFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rational
    {
        public uint Numerator, Denominator;
        public readonly RefreshRate? Exact => Numerator != 0 && Denominator != 0 ? new(Numerator, Denominator) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSource Source;
        public PathTarget Target;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSource
    {
        public Luid Adapter;
        public uint Id, ModeIndex, StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTarget
    {
        public Luid Adapter;
        public uint Id, ModeIndex, OutputTechnology, Rotation, Scaling;
        public Rational RefreshRate;
        public uint ScanlineOrdering, Available, StatusFlags;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct ModeInfo
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(4)] public uint Id;
        [FieldOffset(8)] public Luid Adapter;
        [FieldOffset(16)] public uint SourceWidth;
        [FieldOffset(20)] public uint SourceHeight;
        [FieldOffset(16)] public VideoSignal Signal;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VideoSignal
    {
        public ulong PixelRate;
        public Rational HSync, VSync;
        public uint ActiveWidth, ActiveHeight, TotalWidth, TotalHeight, VideoStandard, ScanlineOrdering;
    }
}
