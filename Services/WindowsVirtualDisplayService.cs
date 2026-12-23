using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace YFRemote.Server.Services;

// Steuert den WHQL-signierten Parsec Virtual Display Adapter (IddCx) direkt per DeviceIoControl
// (protokollkompatibel zu parsec-vdd.h), damit Handy oder Tablet als echter erweiterter Windows-
// Monitor mit 60 Hz (WLAN) oder bis zu 120 Hz (USB-Kabel) arbeiten koennen.
public sealed class WindowsVirtualDisplayService : IVirtualDisplayService
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;
    private const uint FileAttributeNormal = 0x00000080;
    private const uint FileFlagWriteThrough = 0x80000000;
    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagNoBuffering = 0x20000000;

    private const uint DigcfPresent = 0x00000002;
    private const uint DigcfDeviceInterface = 0x00000010;

    // Offizielle Parsec-VDD-IOCTL-Codes (nomi-san/parsec-vdd).
    private const uint IoctlAdd = 0x0022e004;
    private const uint IoctlRemove = 0x0022a008;
    private const uint IoctlUpdate = 0x0022a00c;
    private const uint IoctlVersion = 0x0022e010;

    private const int DmPosition = 0x00000020;
    private const int DmDisplayOrientation = 0x00000080;
    private const int DmBitsPerPel = 0x00040000;
    private const int DmPelsWidth = 0x00080000;
    private const int DmPelsHeight = 0x00100000;
    private const int DmDisplayFrequency = 0x00400000;
    private const int CdsUpdateRegistry = 0x00000001;
    private const int CdsNoReset = 0x10000000;
    private const int DispChangeSuccessful = 0;
    private const int DisplayDeviceActive = 0x00000001;
    private const int EnumCurrentSettings = -1;

    private const int MinWidth = 640;
    private const int MaxWidth = 3840;
    private const int MinHeight = 480;
    private const int MaxHeight = 2160;
    private const int MinRefreshRate = 30;
    private const int MaxRefreshRate = 120;

    // Parsec VDD verlangt alle < 100 ms ein VDD_IOCTL_UPDATE, sonst trennt der Treiber nach ~1 s.
    private static readonly TimeSpan DriverHeartbeatInterval = TimeSpan.FromMilliseconds(60);
    // Ohne Lebenszeichen vom Client (Tab geschlossen, Netz abgerissen) den Monitor sauber entfernen.
    private static readonly TimeSpan ClientLeaseTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MonitorAttachTimeout = TimeSpan.FromSeconds(6);
    private static readonly Guid ParsecVddInterfaceGuid = new("00b41627-04c4-429e-a26e-0265cf50c8fa");

    private readonly ILogger<WindowsVirtualDisplayService> logger;
    private readonly Lock stateGate = new();
    private readonly Lock ioctlGate = new();
    private readonly SemaphoreSlim startGate = new(1, 1);
    private readonly System.Threading.Timer leaseTimer;

    private SafeFileHandle? deviceHandle;
    private Thread? heartbeatThread;
    private CancellationTokenSource? heartbeatCts;
    private int? activeDisplayIndex;
    private string? activeMonitorId;
    private string? activeDeviceId;
    private int activeWidth;
    private int activeHeight;
    private int activeRefreshRate;
    private string activePosition = VirtualDisplayPositions.Right;
    private IReadOnlyList<VirtualDisplayMode> activeSupportedModes = [];
    private DateTime lastActivityUtc = DateTime.MinValue;
    private bool disposed;

    public WindowsVirtualDisplayService(ILogger<WindowsVirtualDisplayService> logger)
    {
        this.logger = logger;
        leaseTimer = new System.Threading.Timer(_ => CheckLeaseExpiry(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
    }

    public bool IsDriverInstalled => IsParsecVddPresent();

    public bool IsHighRefreshConfigured =>
        WindowsVirtualDisplayDriverInstaller.HasHighRefreshModes()
        || activeSupportedModes.Any(mode => mode.MaxRefreshRate >= 120);

    public async Task<VirtualDisplayStatus> ConfigureHighRefreshAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        VirtualDisplayRequest? resumeRequest = null;
        lock (stateGate)
        {
            if (activeDisplayIndex is not null && activeMonitorId is not null)
            {
                resumeRequest = new VirtualDisplayRequest(
                    activeWidth > 0 ? activeWidth : 1920,
                    activeHeight > 0 ? activeHeight : 1080,
                    MaxRefreshRate,
                    activePosition,
                    activeDeviceId ?? string.Empty);
            }
        }

        if (resumeRequest is not null)
        {
            Stop();
        }

        var configured = await WindowsVirtualDisplayDriverInstaller.ConfigureHighRefreshModesAsync(cancellationToken);
        if (!configured)
        {
            throw new VirtualDisplayUnavailableException("120-Hz-Modi konnten nicht im Parsec-Treiber eingerichtet werden.");
        }

        // Kurz warten, bis der neu gestartete Parsec-Adapter wieder ueber SetupDi erreichbar ist.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(6);
        while (!IsParsecVddPresent() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(150, cancellationToken);
        }

        if (resumeRequest is not null)
        {
            return await StartAsync(resumeRequest, cancellationToken);
        }

        return GetStatus();
    }

    public VirtualDisplayStatus GetStatus()
    {
        lock (stateGate)
        {
            if (activeMonitorId is not null)
            {
                var current = WindowsMonitors.List().FirstOrDefault(m => string.Equals(m.Id, activeMonitorId, StringComparison.OrdinalIgnoreCase));
                if (current is not null)
                {
                    activeWidth = current.Width;
                    activeHeight = current.Height;
                }
            }

            return BuildStatusLocked();
        }
    }

    // Nacheinander: das Anstecken dauert einige Sekunden, und ein zweiter Start in dieser Zeit legte
    // einen weiteren Monitor an, den danach niemand mehr entfernte.
    public async Task<VirtualDisplayStatus> StartAsync(VirtualDisplayRequest request, CancellationToken cancellationToken)
    {
        await startGate.WaitAsync(cancellationToken);
        try
        {
            return await StartCoreAsync(request, cancellationToken);
        }
        finally
        {
            startGate.Release();
        }
    }

    private async Task<VirtualDisplayStatus> StartCoreAsync(VirtualDisplayRequest request, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(disposed, this);

        var targetWidth = Math.Clamp(request.Width, MinWidth, MaxWidth);
        var targetHeight = Math.Clamp(request.Height, MinHeight, MaxHeight);
        var targetRefreshRate = Math.Clamp(request.RefreshRate, MinRefreshRate, MaxRefreshRate);
        var position = VirtualDisplayPositions.Normalize(request.Position);

        string monitorId;
        IReadOnlyList<VirtualDisplayMode> modes;

        lock (stateGate)
        {
            if (activeMonitorId is not null && activeDisplayIndex is not null)
            {
                // Bereits aktiver virtueller Monitor: direkt neu konfigurieren statt neu anzustecken.
                activeDeviceId = request.DeviceId;
                lastActivityUtc = DateTime.UtcNow;
                monitorId = activeMonitorId;
                modes = EnumerateSupportedModes(monitorId);
                var applied = ConfigureMonitor(monitorId, targetWidth, targetHeight, targetRefreshRate, position);
                activeWidth = applied.Width;
                activeHeight = applied.Height;
                activeRefreshRate = applied.RefreshRate;
                activePosition = position;
                activeSupportedModes = modes;
                return BuildStatusLocked();
            }
        }

        var handle = OpenParsecVddHandle()
            ?? throw new VirtualDisplayUnavailableException("Parsec Virtual Display Driver ist nicht installiert oder nicht bereit.");

        var beforeIds = WindowsMonitors.List()
            .Select(m => m.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int displayIndex;
        try
        {
            var added = SendIoctl(handle, IoctlAdd, ReadOnlySpan<byte>.Empty);
            if (added < 0)
            {
                handle.Dispose();
                throw new VirtualDisplayUnavailableException("Parsec Virtual Display konnte nicht angelegt werden.");
            }

            displayIndex = added;
            SendIoctl(handle, IoctlUpdate, ReadOnlySpan<byte>.Empty);
        }
        catch
        {
            handle.Dispose();
            throw;
        }

        var cts = new CancellationTokenSource();
        var thread = StartHeartbeatThread(handle, cts.Token);

        lock (stateGate)
        {
            deviceHandle = handle;
            heartbeatCts = cts;
            heartbeatThread = thread;
            activeDisplayIndex = displayIndex;
            activeDeviceId = request.DeviceId;
            lastActivityUtc = DateTime.UtcNow;
        }

        try
        {
            monitorId = await WaitForNewMonitorAsync(beforeIds, cancellationToken);
            modes = EnumerateSupportedModes(monitorId);
            var applied = ConfigureMonitor(monitorId, targetWidth, targetHeight, targetRefreshRate, position);

            lock (stateGate)
            {
                activeMonitorId = monitorId;
                activeWidth = applied.Width;
                activeHeight = applied.Height;
                activeRefreshRate = applied.RefreshRate;
                activePosition = position;
                activeSupportedModes = modes;
                lastActivityUtc = DateTime.UtcNow;
                logger.LogInformation(
                    "Virtual display {MonitorId} (index {Index}) active at {Width}x{Height}@{Hz}Hz ({Position}).",
                    monitorId,
                    displayIndex,
                    applied.Width,
                    applied.Height,
                    applied.RefreshRate,
                    position);
                return BuildStatusLocked();
            }
        }
        catch
        {
            Stop();
            throw;
        }
    }

    public bool Heartbeat(string deviceId)
    {
        lock (stateGate)
        {
            if (activeDisplayIndex is null)
            {
                return false;
            }

            lastActivityUtc = DateTime.UtcNow;
            return true;
        }
    }

    public void TouchMonitor(string? monitorId)
    {
        if (string.IsNullOrWhiteSpace(monitorId))
        {
            return;
        }

        lock (stateGate)
        {
            if (activeMonitorId is not null && string.Equals(activeMonitorId, monitorId, StringComparison.OrdinalIgnoreCase))
            {
                lastActivityUtc = DateTime.UtcNow;
            }
        }
    }

    public void Stop(string? deviceId = null)
    {
        SafeFileHandle? handleToClose;
        CancellationTokenSource? ctsToCancel;
        Thread? threadToJoin;
        int? indexToRemove;
        string? monitorToLog;

        lock (stateGate)
        {
            if (activeDisplayIndex is null && deviceHandle is null)
            {
                return;
            }

            if (deviceId is not null && activeDeviceId is not null && !string.Equals(deviceId, activeDeviceId, StringComparison.Ordinal))
            {
                return;
            }

            handleToClose = deviceHandle;
            ctsToCancel = heartbeatCts;
            threadToJoin = heartbeatThread;
            indexToRemove = activeDisplayIndex;
            monitorToLog = activeMonitorId;

            deviceHandle = null;
            heartbeatCts = null;
            heartbeatThread = null;
            activeDisplayIndex = null;
            activeMonitorId = null;
            activeDeviceId = null;
            activeWidth = 0;
            activeHeight = 0;
            activeRefreshRate = 0;
            activeSupportedModes = [];
        }

        try
        {
            ctsToCancel?.Cancel();
            if (threadToJoin is not null && threadToJoin.IsAlive && threadToJoin != Thread.CurrentThread)
            {
                threadToJoin.Join(TimeSpan.FromSeconds(1));
            }
        }
        catch
        {
        }
        finally
        {
            ctsToCancel?.Dispose();
        }

        if (handleToClose is not null)
        {
            try
            {
                if (indexToRemove is { } idx && !handleToClose.IsInvalid && !handleToClose.IsClosed)
                {
                    Span<byte> payload = stackalloc byte[2];
                    // 16-Bit Big-Endian wie in parsec-vdd.h: ((index & 0xFF) << 8) | ((index >> 8) & 0xFF) auf x86.
                    payload[0] = (byte)((idx >> 8) & 0xFF);
                    payload[1] = (byte)(idx & 0xFF);
                    SendIoctl(handleToClose, IoctlRemove, payload);
                    SendIoctl(handleToClose, IoctlUpdate, ReadOnlySpan<byte>.Empty);
                }
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to cleanly remove Parsec virtual display {Index}.", indexToRemove);
            }
            finally
            {
                handleToClose.Dispose();
            }
        }

        logger.LogInformation("Virtual display {MonitorId} (index {Index}) removed.", monitorToLog ?? "?", indexToRemove);
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        leaseTimer.Dispose();
        Stop();
    }

    internal static bool IsParsecVddPresent() => FindParsecVddDevicePath() is not null;

    internal static (int Width, int Height, int RefreshRate) SelectBestMode(
        IReadOnlyList<(int Width, int Height, int RefreshRate)> availableModes,
        int targetWidth,
        int targetHeight,
        int targetRefreshRate)
    {
        if (availableModes.Count == 0)
        {
            return (targetWidth, targetHeight, targetRefreshRate);
        }

        var targetAspect = (double)targetWidth / Math.Max(1, targetHeight);
        var targetPixels = (long)targetWidth * targetHeight;

        // Gruppiert nach Aufloesung: bei 120-Hz-Wunsch zuerst Modi mit >= Ziel-Hz bevorzugen,
        // danach 60-Hz-Modi, und innerhalb der Stufe die passendste Aufloesung waehlen.
        var bestResolution = availableModes
            .GroupBy(m => (m.Width, m.Height))
            .OrderBy(group =>
            {
                var aspect = (double)group.Key.Width / Math.Max(1, group.Key.Height);
                var aspectDiff = Math.Abs(aspect - targetAspect);
                var pixelDiff = Math.Abs((double)((long)group.Key.Width * group.Key.Height - targetPixels)) / Math.Max(1, targetPixels);
                var hzTier = group.Any(m => m.RefreshRate >= targetRefreshRate)
                    ? 0
                    : group.Any(m => m.RefreshRate >= 60)
                        ? 1
                        : 2;
                return (hzTier, aspectDiff * 3.0 + pixelDiff);
            })
            .First();

        var withinTarget = bestResolution
            .Where(m => m.RefreshRate <= targetRefreshRate)
            .OrderByDescending(m => m.RefreshRate)
            .FirstOrDefault();

        if (withinTarget.Width > 0)
        {
            return withinTarget;
        }

        return bestResolution.OrderBy(m => m.RefreshRate).First();
    }

    internal static (int X, int Y) CalculatePosition(
        ScreenMonitor primary,
        int virtualWidth,
        int virtualHeight,
        string position) =>
        VirtualDisplayPositions.Normalize(position) switch
        {
            VirtualDisplayPositions.Left => (
                primary.Left - virtualWidth,
                primary.Top + (primary.Height - virtualHeight) / 2),
            VirtualDisplayPositions.Above => (
                primary.Left + (primary.Width - virtualWidth) / 2,
                primary.Top - virtualHeight),
            VirtualDisplayPositions.Below => (
                primary.Left + (primary.Width - virtualWidth) / 2,
                primary.Top + primary.Height),
            _ => (
                primary.Left + primary.Width,
                primary.Top + (primary.Height - virtualHeight) / 2),
        };

    private VirtualDisplayStatus BuildStatusLocked() =>
        new(
            IsParsecVddPresent(),
            activeDisplayIndex is not null && activeMonitorId is not null,
            activeMonitorId,
            activeWidth,
            activeHeight,
            activeRefreshRate,
            activePosition,
            activeSupportedModes,
            WindowsVirtualDisplayDriverInstaller.HasHighRefreshModes()
                || activeSupportedModes.Any(mode => mode.MaxRefreshRate >= 120),
            activeDeviceId);

    private void CheckLeaseExpiry()
    {
        bool expired;
        lock (stateGate)
        {
            expired = activeDisplayIndex is not null && DateTime.UtcNow - lastActivityUtc > ClientLeaseTimeout;
        }

        if (expired)
        {
            logger.LogInformation("Virtual display lease expired without client heartbeat; removing monitor.");
            Stop();
        }
    }

    private Thread StartHeartbeatThread(SafeFileHandle handle, CancellationToken token)
    {
        var thread = new Thread(() =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (handle.IsInvalid || handle.IsClosed)
                    {
                        break;
                    }

                    SendIoctl(handle, IoctlUpdate, ReadOnlySpan<byte>.Empty);
                }
                catch
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }
                }

                token.WaitHandle.WaitOne(DriverHeartbeatInterval);
            }
        })
        {
            IsBackground = true,
            Name = "ParsecVddHeartbeat",
        };
        thread.Start();
        return thread;
    }

    private async Task<string> WaitForNewMonitorAsync(HashSet<string> beforeIds, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + MonitorAttachTimeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = WindowsMonitors.List();
            var added = current.FirstOrDefault(m => !beforeIds.Contains(m.Id));
            if (added is not null)
            {
                return added.Id;
            }

            var parsecActive = FindActiveParsecDeviceName();
            if (parsecActive is not null && !beforeIds.Contains(parsecActive))
            {
                return parsecActive;
            }

            await Task.Delay(120, cancellationToken);
        }

        var fallback = FindActiveParsecDeviceName();
        if (fallback is not null)
        {
            return fallback;
        }

        throw new VirtualDisplayUnavailableException("Der virtuelle Monitor ist unter Windows nicht rechtzeitig erschienen.");
    }

    private (int Width, int Height, int RefreshRate) ConfigureMonitor(
        string monitorId,
        int targetWidth,
        int targetHeight,
        int targetRefreshRate,
        string position)
    {
        var wantsPortrait = targetHeight > targetWidth;
        var modeSearchWidth = wantsPortrait ? targetHeight : targetWidth;
        var modeSearchHeight = wantsPortrait ? targetWidth : targetHeight;

        var rawModes = EnumerateRawModes(monitorId);
        var chosen = SelectBestMode(rawModes, modeSearchWidth, modeSearchHeight, targetRefreshRate);

        var devMode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
        if (!EnumDisplaySettingsExW(monitorId, EnumCurrentSettings, ref devMode, 0))
        {
            devMode.dmBitsPerPel = 32;
        }

        var finalWidth = wantsPortrait ? chosen.Height : chosen.Width;
        var finalHeight = wantsPortrait ? chosen.Width : chosen.Height;

        var primary = WindowsMonitors.List().FirstOrDefault(m => m.Primary)
            ?? new ScreenMonitor(string.Empty, 0, 0, 1920, 1080, true);
        var (posX, posY) = CalculatePosition(primary, finalWidth, finalHeight, position);

        devMode.dmPelsWidth = (uint)finalWidth;
        devMode.dmPelsHeight = (uint)finalHeight;
        devMode.dmDisplayFrequency = (uint)chosen.RefreshRate;
        devMode.dmBitsPerPel = 32;
        devMode.dmPositionX = posX;
        devMode.dmPositionY = posY;
        devMode.dmDisplayOrientation = wantsPortrait ? 1u : 0u;
        devMode.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency | DmBitsPerPel | DmPosition | DmDisplayOrientation;

        var stage = ChangeDisplaySettingsExW(monitorId, ref devMode, IntPtr.Zero, CdsUpdateRegistry | CdsNoReset, IntPtr.Zero);
        if (stage == DispChangeSuccessful)
        {
            ChangeDisplaySettingsExW(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
            return (finalWidth, finalHeight, chosen.RefreshRate);
        }

        // Manche Modi erlauben keine Rotation direkt mit Aufloesungswechsel: ohne Rotation wiederholen.
        devMode.dmPelsWidth = (uint)chosen.Width;
        devMode.dmPelsHeight = (uint)chosen.Height;
        devMode.dmDisplayOrientation = 0;
        (posX, posY) = CalculatePosition(primary, chosen.Width, chosen.Height, position);
        devMode.dmPositionX = posX;
        devMode.dmPositionY = posY;
        devMode.dmFields = DmPelsWidth | DmPelsHeight | DmDisplayFrequency | DmBitsPerPel | DmPosition;

        if (ChangeDisplaySettingsExW(monitorId, ref devMode, IntPtr.Zero, CdsUpdateRegistry | CdsNoReset, IntPtr.Zero) == DispChangeSuccessful)
        {
            ChangeDisplaySettingsExW(null, IntPtr.Zero, IntPtr.Zero, 0, IntPtr.Zero);
            return (chosen.Width, chosen.Height, chosen.RefreshRate);
        }

        var actual = WindowsMonitors.List().FirstOrDefault(m => string.Equals(m.Id, monitorId, StringComparison.OrdinalIgnoreCase));
        var currentDevMode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
        var currentHz = EnumDisplaySettingsExW(monitorId, EnumCurrentSettings, ref currentDevMode, 0) && currentDevMode.dmDisplayFrequency > 0
            ? (int)currentDevMode.dmDisplayFrequency
            : 60;
        return (actual?.Width ?? chosen.Width, actual?.Height ?? chosen.Height, currentHz);
    }

    private static IReadOnlyList<(int Width, int Height, int RefreshRate)> EnumerateRawModes(string monitorId)
    {
        var modes = new List<(int Width, int Height, int RefreshRate)>();
        var devMode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
        for (var i = 0; EnumDisplaySettingsExW(monitorId, i, ref devMode, 0); i++)
        {
            if (devMode.dmBitsPerPel == 32 && devMode.dmPelsWidth >= MinWidth && devMode.dmPelsHeight >= MinHeight)
            {
                modes.Add(((int)devMode.dmPelsWidth, (int)devMode.dmPelsHeight, (int)devMode.dmDisplayFrequency));
            }
        }

        return modes;
    }

    private static IReadOnlyList<VirtualDisplayMode> EnumerateSupportedModes(string monitorId) =>
        [.. EnumerateRawModes(monitorId)
            .GroupBy(m => (m.Width, m.Height))
            .Select(g => new VirtualDisplayMode(g.Key.Width, g.Key.Height, g.Max(x => x.RefreshRate)))
            .OrderByDescending(m => m.Width * m.Height)
            .ThenByDescending(m => m.MaxRefreshRate)];

    private static string? FindActiveParsecDeviceName()
    {
        var device = new DisplayDevice { cb = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref device, 0); i++)
        {
            if ((device.StateFlags & DisplayDeviceActive) != 0
                && device.DeviceString.Contains("Parsec", StringComparison.OrdinalIgnoreCase))
            {
                return device.DeviceName;
            }
        }

        return null;
    }

    private static SafeFileHandle? OpenParsecVddHandle()
    {
        var path = FindParsecVddDevicePath();
        if (path is null)
        {
            return null;
        }

        var handle = CreateFileW(
            path,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            FileAttributeNormal | FileFlagNoBuffering | FileFlagOverlapped | FileFlagWriteThrough,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        return handle;
    }

    internal static string? FindParsecVddInstanceId()
    {
        var interfaceGuid = ParsecVddInterfaceGuid;
        var devInfo = SetupDiGetClassDevsW(ref interfaceGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
        {
            return null;
        }

        try
        {
            var interfaceData = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref interfaceGuid, 0, ref interfaceData))
            {
                return null;
            }

            var devInfoData = new SpDevInfoData { cbSize = Marshal.SizeOf<SpDevInfoData>() };
            SetupDiGetDeviceInterfaceDetailW(devInfo, ref interfaceData, IntPtr.Zero, 0, out var requiredSize, ref devInfoData);
            if (requiredSize <= 4)
            {
                return null;
            }

            var detailBuffer = Marshal.AllocHGlobal(requiredSize);
            try
            {
                Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref interfaceData, detailBuffer, requiredSize, out _, ref devInfoData))
                {
                    return null;
                }

                var chars = new char[256];
                if (SetupDiGetDeviceInstanceIdW(devInfo, ref devInfoData, chars, chars.Length, out _))
                {
                    var nullIndex = Array.IndexOf(chars, '\0');
                    return nullIndex >= 0 ? new string(chars, 0, nullIndex) : new string(chars);
                }

                return null;
            }
            finally
            {
                Marshal.FreeHGlobal(detailBuffer);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }

    private static string? FindParsecVddDevicePath()
    {
        var interfaceGuid = ParsecVddInterfaceGuid;
        var devInfo = SetupDiGetClassDevsW(ref interfaceGuid, null, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (devInfo == IntPtr.Zero || devInfo == new IntPtr(-1))
        {
            return null;
        }

        try
        {
            var interfaceData = new SpDeviceInterfaceData { cbSize = Marshal.SizeOf<SpDeviceInterfaceData>() };
            if (!SetupDiEnumDeviceInterfaces(devInfo, IntPtr.Zero, ref interfaceGuid, 0, ref interfaceData))
            {
                return null;
            }

            SetupDiGetDeviceInterfaceDetailW(devInfo, ref interfaceData, IntPtr.Zero, 0, out var requiredSize, IntPtr.Zero);
            if (requiredSize <= 4)
            {
                return null;
            }

            var detailBuffer = Marshal.AllocHGlobal(requiredSize);
            try
            {
                // SP_DEVICE_INTERFACE_DETAIL_DATA_W: 4-Byte cbSize + WCHAR[1] (auf x64 durch Alignment 8, auf x86 6).
                Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                if (!SetupDiGetDeviceInterfaceDetailW(devInfo, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                {
                    return null;
                }

                return Marshal.PtrToStringUni(detailBuffer + 4);
            }
            finally
            {
                Marshal.FreeHGlobal(detailBuffer);
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(devInfo);
        }
    }

    private int SendIoctl(SafeFileHandle handle, uint ioctlCode, ReadOnlySpan<byte> payload)
    {
        lock (ioctlGate)
        {
            var inBuffer = new byte[32];
            if (!payload.IsEmpty)
            {
                payload[..Math.Min(payload.Length, inBuffer.Length)].CopyTo(inBuffer);
            }

            var eventHandle = CreateEventW(IntPtr.Zero, true, false, null);
            if (eventHandle == IntPtr.Zero)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Event fuer Parsec-VDD-IOCTL fehlgeschlagen.");
            }

            try
            {
                var overlapped = new NativeOverlapped { EventHandle = eventHandle };
                uint outBuffer = 0;
                DeviceIoControl(
                    handle,
                    ioctlCode,
                    inBuffer,
                    inBuffer.Length,
                    ref outBuffer,
                    sizeof(uint),
                    IntPtr.Zero,
                    ref overlapped);

                if (!GetOverlappedResultEx(handle, ref overlapped, out _, 5000, false))
                {
                    // Der Treiber schriebe sein Ergebnis sonst spaeter in den laengst freien Stack.
                    CancelIoEx(handle, ref overlapped);
                    GetOverlappedResultEx(handle, ref overlapped, out _, uint.MaxValue, false);
                    return -1;
                }

                return unchecked((int)outBuffer);
            }
            finally
            {
                CloseHandle(eventHandle);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDevInfoData
    {
        public int cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(
        ref Guid classGuid,
        string? enumerator,
        IntPtr hwndParent,
        uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(
        IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        int deviceInterfaceDetailDataSize,
        out int requiredSize,
        ref SpDevInfoData deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr deviceInfoSet,
        ref SpDevInfoData deviceInfoData,
        [Out] char[] deviceInstanceId,
        int deviceInstanceIdSize,
        out int requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        byte[] inBuffer,
        int inBufferSize,
        ref uint outBuffer,
        int outBufferSize,
        IntPtr bytesReturned,
        ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetOverlappedResultEx(
        SafeFileHandle file,
        ref NativeOverlapped overlapped,
        out uint bytesTransferred,
        uint timeoutMilliseconds,
        bool alertable);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelIoEx(SafeFileHandle file, ref NativeOverlapped overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateEventW(
        IntPtr securityAttributes,
        bool manualReset,
        bool initialState,
        string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevicesW(
        string? device,
        uint deviceIndex,
        ref DisplayDevice displayDevice,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettingsExW(
        string deviceName,
        int modeNum,
        ref DevMode devMode,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(
        string? deviceName,
        ref DevMode devMode,
        IntPtr hwnd,
        int flags,
        IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ChangeDisplaySettingsExW(
        string? deviceName,
        IntPtr devMode,
        IntPtr hwnd,
        int flags,
        IntPtr lParam);
}
