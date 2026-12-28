using System.ComponentModel;
using System.Runtime.InteropServices;

namespace YFRemote.Server.Services;

public sealed class WindowsDisplayService : IDisplayService
{
    private const uint QdcAllPaths = 0x1;
    private const uint QdcVirtualModeAware = 0x10;
    private const uint SdcTopologySupplied = 0x10;
    private const uint SdcUseSuppliedConfig = 0x20;
    private const uint SdcValidate = 0x40;
    private const uint SdcApply = 0x80;
    private const uint SdcSaveToDatabase = 0x200;
    private const uint SdcAllowChanges = 0x400;
    private const uint SdcAllowPathOrderChanges = 0x2000;
    private const uint SdcVirtualModeAware = 0x8000;
    private const int ErrorInsufficientBuffer = 122;
    private const uint GetTargetName = 2;

    private readonly Lock gate = new();

    public IReadOnlyList<DisplayMonitor> List()
    {
        var (paths, modes) = Query();
        return DisplayTopology.Describe(paths, modes, ReadName);
    }

    public void Set(string id, string mode, string? cloneOf)
    {
        lock (gate)
        {
            var (paths, modes) = Query();
            if (DisplayTopology.Change(paths, modes, id, mode, cloneOf) is not { } change)
            {
                return;
            }

            // Wie die Anzeigeeinstellungen: kennt Windows die Anordnung mit diesen Monitoren schon, kommen
            // Position und Bildwiederholrate von dort. Beim Duplizieren und beim Hauptmonitor steht alles fest.
            if (mode is "extend" or "off" && Apply(
                    DisplayTopology.TopologyOnly(change.Paths, change.Modes),
                    [],
                    SdcApply | SdcTopologySupplied | SdcAllowPathOrderChanges) == 0)
            {
                return;
            }

            var result = Apply(
                change.Paths,
                change.Modes,
                SdcApply | SdcUseSuppliedConfig | SdcAllowChanges | SdcSaveToDatabase);
            if (result != 0)
            {
                throw new Win32Exception(result, "Windows does not accept this monitor setup.");
            }
        }
    }

    // Nimmt Windows die Anordnung so an, wie List sie liest? Aendert nichts.
    internal static int ValidateCurrent()
    {
        var (paths, modes) = Query();
        return Apply(
            [.. paths.Where(path => path.IsActive)],
            modes,
            SdcValidate | SdcUseSuppliedConfig | SdcAllowChanges);
    }

    private static int Apply(DisplayPath[] paths, DisplayModeInfo[] modes, uint flags) => SetDisplayConfig(
        (uint)paths.Length,
        paths,
        (uint)modes.Length,
        modes.Length == 0 ? null : modes,
        flags | SdcVirtualModeAware);

    internal static (DisplayPath[] Paths, DisplayModeInfo[] Modes) Query()
    {
        const uint flags = QdcAllPaths | QdcVirtualModeAware;
        while (true)
        {
            var result = GetDisplayConfigBufferSizes(flags, out var pathCount, out var modeCount);
            if (result != 0)
            {
                throw new Win32Exception(result, "Reading the monitors failed.");
            }

            var paths = new DisplayPath[pathCount];
            var modes = new DisplayModeInfo[modeCount];
            result = QueryDisplayConfig(flags, ref pathCount, paths, ref modeCount, modes, 0);
            if (result == 0)
            {
                return (paths[..(int)pathCount], modes[..(int)modeCount]);
            }

            // Dazwischen kam ein Monitor dazu.
            if (result != ErrorInsufficientBuffer)
            {
                throw new Win32Exception(result, "Reading the monitors failed.");
            }
        }
    }

    private static string ReadName(DisplayPath path)
    {
        var name = new TargetDeviceName
        {
            Type = GetTargetName,
            Size = (uint)Marshal.SizeOf<TargetDeviceName>(),
            AdapterLow = path.TargetAdapterLow,
            AdapterHigh = path.TargetAdapterHigh,
            Id = path.TargetId,
        };
        return DisplayConfigGetDeviceInfo(ref name) == 0 ? name.FriendlyName.Trim() : "";
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetDeviceName
    {
        public uint Type;
        public uint Size;
        public uint AdapterLow;
        public int AdapterHigh;
        public uint Id;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufacturer;
        public ushort EdidProduct;
        public uint ConnectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string FriendlyName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        [Out] DisplayPath[] paths,
        ref uint modeCount,
        [Out] DisplayModeInfo[] modes,
        nint topology);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint pathCount,
        [In] DisplayPath[] paths,
        uint modeCount,
        [In] DisplayModeInfo[]? modes,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int DisplayConfigGetDeviceInfo(ref TargetDeviceName name);
}
