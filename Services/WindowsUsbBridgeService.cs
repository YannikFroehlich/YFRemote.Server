using System.Diagnostics;
using YFRemote.Server.Configuration;

namespace YFRemote.Server.Services;

// Richtet fuer per USB eingesteckte Android-Geraete (mit USB-Debugging) automatisch einen
// ADB-Reverse-Tunnel auf Port 15050 ein (127.0.0.1:15050 am Geraet -> HTTP-Port des PCs).
// Port 15050 kollidiert nicht mit einem eigenen YFRemote-Server auf dem Android-Geraet (5050).
public sealed class WindowsUsbBridgeService(
    ServerOptions serverOptions,
    ILogger<WindowsUsbBridgeService> logger) : BackgroundService, IUsbBridgeState
{
    internal const int UsbDevicePort = IUsbBridgeState.UsbDevicePort;
    private static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan MissingAdbRetryInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AdbCommandTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan AdbStartServerTimeout = TimeSpan.FromSeconds(15);

    private readonly HashSet<string> forwardedSerials = new(StringComparer.Ordinal);
    private int connectedUsbCount;
    private string? adbPath;
    private bool adbServerReady;

    public bool HasConnectedUsbDevice => Volatile.Read(ref connectedUsbCount) > 0;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Kurz warten, damit kurzlebige Test-Hosts beim Start keinen adb-Prozess starten.
            await Task.Delay(InitialDelay, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                adbPath ??= FindAdbPath();
                if (adbPath is null)
                {
                    await Task.Delay(MissingAdbRetryInterval, stoppingToken);
                    continue;
                }

                await SyncDevicesAsync(adbPath, stoppingToken);
                await Task.Delay(PollInterval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            await RemoveAllTunnelsAsync();
        }
    }

    private async Task SyncDevicesAsync(string adb, CancellationToken cancellationToken)
    {
        if (!adbServerReady)
        {
            if (!await EnsureAdbServerRunningAsync(adb, cancellationToken))
            {
                if (!File.Exists(adb))
                {
                    adbPath = null;
                }

                return;
            }

            adbServerReady = true;
        }

        var devicesResult = await RunAdbAsync(adb, ["devices"], cancellationToken);
        if (devicesResult is null || devicesResult.Value.ExitCode != 0)
        {
            adbServerReady = false;
            forwardedSerials.Clear();
            Volatile.Write(ref connectedUsbCount, 0);
            if (!File.Exists(adb))
            {
                adbPath = null;
            }

            return;
        }

        var connected = ParseDeviceSerials(devicesResult.Value.StdOut);
        forwardedSerials.RemoveWhere(serial => !connected.Contains(serial));

        foreach (var serial in connected)
        {
            if (forwardedSerials.Contains(serial))
            {
                // Pruefen, ob der Tunnel noch aktiv ist (z. B. nach externem `adb kill-server`).
                var listResult = await RunAdbAsync(adb, ["-s", serial, "reverse", "--list"], cancellationToken);
                if (listResult is { ExitCode: 0 }
                    && HasReverseRule(listResult.Value.StdOut, UsbDevicePort, serverOptions.Port))
                {
                    continue;
                }

                forwardedSerials.Remove(serial);
            }

            var reverseResult = await RunAdbAsync(
                adb,
                ["-s", serial, "reverse", $"tcp:{UsbDevicePort}", $"tcp:{serverOptions.Port}"],
                cancellationToken);
            if (reverseResult is { ExitCode: 0 })
            {
                forwardedSerials.Add(serial);
                logger.LogInformation(
                    "USB-Tunnel fuer Geraet {Serial} eingerichtet (127.0.0.1:{DevicePort} -> PC:{ServerPort}).",
                    serial,
                    UsbDevicePort,
                    serverOptions.Port);
            }
        }

        Volatile.Write(ref connectedUsbCount, forwardedSerials.Count);
    }

    private async Task RemoveAllTunnelsAsync()
    {
        if (adbPath is null || forwardedSerials.Count == 0)
        {
            return;
        }

        foreach (var serial in forwardedSerials.ToArray())
        {
            try
            {
                await RunAdbAsync(
                    adbPath,
                    ["-s", serial, "reverse", "--remove", $"tcp:{UsbDevicePort}"],
                    CancellationToken.None);
            }
            catch
            {
                // Beim Beenden egal.
            }
        }

        forwardedSerials.Clear();
        Volatile.Write(ref connectedUsbCount, 0);
    }

    internal static HashSet<string> ParseDeviceSerials(string adbDevicesOutput)
    {
        var serials = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawLine in adbDevicesOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith('*'))
            {
                continue;
            }

            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            // Nur per USB verbundene, autorisierte Geraete - WLAN-ADB traegt host:port oder
            // adb-...._adb-tls-connect._tcp, ein Emulator emulator-5554.
            if (parts.Length >= 2
                && string.Equals(parts[1], "device", StringComparison.OrdinalIgnoreCase)
                && !parts[0].Contains(':')
                && !parts[0].EndsWith("._tcp", StringComparison.Ordinal)
                && !parts[0].StartsWith("emulator-", StringComparison.Ordinal))
            {
                serials.Add(parts[0]);
            }
        }

        return serials;
    }

    internal static string? FindAdbPath(
        string? pathEnv = null,
        string? localAppData = null,
        Func<string, bool>? fileExists = null)
    {
        var exists = fileExists ?? File.Exists;
        var path = pathEnv ?? Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = entry.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                continue;
            }

            var candidate = Path.Combine(trimmed, "adb.exe");
            if (exists(candidate))
            {
                return candidate;
            }
        }

        var appData = localAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(appData))
        {
            var sdkAdb = Path.Combine(appData, "Android", "Sdk", "platform-tools", "adb.exe");
            if (exists(sdkAdb))
            {
                return sdkAdb;
            }
        }

        const string fallbackAdb = @"C:\Android\platform-tools\adb.exe";
        return exists(fallbackAdb) ? fallbackAdb : null;
    }

    internal static bool HasReverseRule(string reverseListOutput, int devicePort, int serverPort)
    {
        var expectedRemote = $"tcp:{devicePort}";
        var expectedLocal = $"tcp:{serverPort}";
        foreach (var rawLine in reverseListOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 3
                && string.Equals(parts[1], expectedRemote, StringComparison.OrdinalIgnoreCase)
                && string.Equals(parts[2], expectedLocal, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static string ResolveAdbWorkingDirectory(string adbPath)
    {
        var dir = Path.GetDirectoryName(adbPath);
        return string.IsNullOrWhiteSpace(dir) ? Path.GetTempPath() : dir;
    }

    // Startet den ADB-Daemon gezielt ohne Pipe-Umleitung: unter Windows erbt `adb fork-server`
    // sonst umgeleitete Stdout/Stderr-Handles, wodurch `ReadToEndAsync` haengen wuerde.
    private static async Task<bool> EnsureAdbServerRunningAsync(string adb, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = adb,
                WorkingDirectory = ResolveAdbWorkingDirectory(adb),
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        process.StartInfo.ArgumentList.Add("start-server");

        try
        {
            if (!process.Start())
            {
                return false;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AdbStartServerTimeout);
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return false;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch
        {
            TryKill(process);
            return false;
        }
    }

    private static async Task<(int ExitCode, string StdOut)?> RunAdbAsync(
        string adb,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = adb,
                // Arbeitsverzeichnis ausserhalb des Velopack-Ordners setzen: der Hintergrund-Daemon
                // `adb fork-server` erbt sonst `...\YFRemoteDev\current` und blockiert Updates/Deinstallation.
                WorkingDirectory = ResolveAdbWorkingDirectory(adb),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        foreach (var arg in arguments)
        {
            process.StartInfo.ArgumentList.Add(arg);
        }

        try
        {
            if (!process.Start())
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AdbCommandTimeout);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            var stdout = await stdoutTask;
            _ = await stderrTask;
            return (process.ExitCode, stdout);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            return null;
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        catch
        {
            TryKill(process);
            return null;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                // Nicht entireProcessTree toeten, damit ein mitgestarteter `adb fork-server` bestehen bleibt.
                process.Kill();
            }
        }
        catch
        {
        }
    }
}
