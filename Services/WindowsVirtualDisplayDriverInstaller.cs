using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace YFRemote.Server.Services;

// Installiert den offiziellen, WHQL-signierten Parsec Virtual Display Driver (v0.45.0.0) still
// per /S mit einer einmaligen UAC-Abfrage und traegt 120-Hz-Modi in HKLM\SOFTWARE\Parsec\vdd ein,
// weil der Treiber ab Werk nur 60-Hz-Modi anbietet. Im Release-Paket liegt der Installer direkt
// unter drivers\parsec-vdd-setup.exe neben der EXE; im Entwicklungsbetrieb laedt er ihn einmalig
// von Parsec nach und prueft dessen SHA-256.
internal static class WindowsVirtualDisplayDriverInstaller
{
    internal const string InstallerRelativePath = @"drivers\parsec-vdd-setup.exe";
    internal const string OfficialDownloadUrl = "https://builds.parsec.app/vdd/parsec-vdd-0.45.0.0.exe";
    internal const string ExpectedSha256 = "E23332448FDAF5AA017CB308DB5EF6855FAC526A7DED05D80C039404126D5362";
    internal const string ConfigureHighRefreshArgument = "--configure-vdd-120hz";

    private const string RegistryKeyPath = @"SOFTWARE\Parsec\vdd";
    private const int MaxCustomModeSlots = 5;
    private const int HighRefreshRate = 120;

    // Parsec VDD v0.45 erlaubt genau 5 eigene Modi in den Schluesseln 0..4.
    internal static readonly (int Width, int Height, int Hz)[] DefaultHighRefreshModes =
    [
        (1920, 1080, HighRefreshRate),
        (2560, 1440, HighRefreshRate),
        (1280, 720, HighRefreshRate),
        (2560, 1600, HighRefreshRate),
        (2340, 1080, HighRefreshRate),
    ];

    public static string BundledInstallerPath =>
        Path.Combine(AppContext.BaseDirectory, InstallerRelativePath);

    public static bool HasBundledInstaller => File.Exists(BundledInstallerPath);

    // Prueft ohne Adminrechte, ob mindestens ein >=120-Hz-Modus in HKLM\SOFTWARE\Parsec\vdd\0..4 steht.
    public static bool HasHighRefreshModes()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var vddKey = baseKey.OpenSubKey(RegistryKeyPath, writable: false);
            if (vddKey is null)
            {
                return false;
            }

            for (var slot = 0; slot < MaxCustomModeSlots; slot++)
            {
                using var slotKey = vddKey.OpenSubKey(slot.ToString(), writable: false);
                if (slotKey is null)
                {
                    continue;
                }

                var hz = slotKey.GetValue("hz") as int?;
                var width = slotKey.GetValue("width") as int?;
                var height = slotKey.GetValue("height") as int?;
                if (hz >= HighRefreshRate && width >= 640 && height >= 480)
                {
                    return true;
                }
            }
        }
        catch
        {
        }

        return false;
    }

    // Baut die 5 Registry-Slots fuer 120 Hz auf: bewahrt eine vorhandene benutzerdefinierte
    // Aufloesung (z. B. 2244x1080) im letzten Slot und hebt sie auf 120 Hz an.
    internal static IReadOnlyList<(int Width, int Height, int Hz)> BuildHighRefreshSlotPlan(
        IReadOnlyList<(int Width, int Height, int Hz)> existingCustomModes)
    {
        var slots = DefaultHighRefreshModes.ToArray();
        var standardResolutions = new HashSet<(int, int)>(slots.Select(m => (m.Width, m.Height)));
        var customToPreserve = existingCustomModes.FirstOrDefault(m =>
            m.Width >= 640 && m.Height >= 480 && !standardResolutions.Contains((m.Width, m.Height)));
        if (customToPreserve.Width > 0)
        {
            slots[^1] = (customToPreserve.Width, customToPreserve.Height, Math.Max(customToPreserve.Hz, HighRefreshRate));
        }

        return slots;
    }

    // Wird beim ersten Installieren (Velopack OnAfterInstallFastCallback) aufgerufen: nur wenn der
    // Treiber fehlt und das Setup im Paket liegt. Ein Abbruch im UAC-Dialog darf die Installation
    // von YFRemote nicht aufhalten.
    public static void TryInstallBundledSilently()
    {
        if (WindowsVirtualDisplayService.IsParsecVddPresent() || !HasBundledInstaller)
        {
            return;
        }

        try
        {
            if (RunInstallerElevated(BundledInstallerPath, waitForExit: true) && !HasHighRefreshModes())
            {
                RunSelfElevated(ConfigureHighRefreshArgument);
            }
        }
        catch
        {
            // Benutzer hat UAC abgebrochen oder Treiber-Setup konnte nicht starten.
        }
    }

    public static async Task<bool> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (!WindowsVirtualDisplayService.IsParsecVddPresent())
        {
            var installerPath = BundledInstallerPath;
            string? downloadedPath = null;
            try
            {
                if (!File.Exists(installerPath))
                {
                    downloadedPath = await DownloadVerifiedInstallerAsync(cancellationToken);
                    installerPath = downloadedPath;
                }

                var installed = await Task.Run(() => RunInstallerElevated(installerPath, waitForExit: true), cancellationToken)
                    && WindowsVirtualDisplayService.IsParsecVddPresent();
                if (!installed)
                {
                    return false;
                }
            }
            finally
            {
                if (downloadedPath is not null)
                {
                    try
                    {
                        File.Delete(downloadedPath);
                    }
                    catch
                    {
                    }
                }
            }
        }

        if (!HasHighRefreshModes())
        {
            await ConfigureHighRefreshModesAsync(cancellationToken);
        }

        return WindowsVirtualDisplayService.IsParsecVddPresent();
    }

    public static async Task<bool> ConfigureHighRefreshModesAsync(CancellationToken cancellationToken = default)
    {
        if (!WindowsVirtualDisplayService.IsParsecVddPresent())
        {
            return false;
        }

        if (HasHighRefreshModes())
        {
            return true;
        }

        return await Task.Run(() => RunSelfElevated(ConfigureHighRefreshArgument), cancellationToken)
            && HasHighRefreshModes();
    }

    // Laeuft erhoeht ueber --configure-vdd-120hz: schreibt die 120-Hz-Modi in HKLM\SOFTWARE\Parsec\vdd
    // und startet den Parsec Virtual Display Adapter per pnputil ohne PC-Neustart neu.
    public static int ConfigureHighRefreshModesDirect()
    {
        try
        {
            var existing = ReadExistingCustomModes();
            var plan = BuildHighRefreshSlotPlan(existing);

            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var vddKey = baseKey.CreateSubKey(RegistryKeyPath, writable: true);
            if (vddKey is null)
            {
                return 1;
            }

            for (var slot = 0; slot < plan.Count && slot < MaxCustomModeSlots; slot++)
            {
                using var slotKey = vddKey.CreateSubKey(slot.ToString(), writable: true);
                if (slotKey is null)
                {
                    continue;
                }

                slotKey.SetValue("width", plan[slot].Width, RegistryValueKind.DWord);
                slotKey.SetValue("height", plan[slot].Height, RegistryValueKind.DWord);
                slotKey.SetValue("hz", plan[slot].Hz, RegistryValueKind.DWord);
            }

            var instanceId = WindowsVirtualDisplayService.FindParsecVddInstanceId();
            if (!string.IsNullOrWhiteSpace(instanceId))
            {
                RestartDeviceViaPnpUtil(instanceId);
            }

            return 0;
        }
        catch
        {
            return 1;
        }
    }

    private static IReadOnlyList<(int Width, int Height, int Hz)> ReadExistingCustomModes()
    {
        var result = new List<(int Width, int Height, int Hz)>();
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var vddKey = baseKey.OpenSubKey(RegistryKeyPath, writable: false);
            if (vddKey is null)
            {
                return result;
            }

            for (var slot = 0; slot < MaxCustomModeSlots; slot++)
            {
                using var slotKey = vddKey.OpenSubKey(slot.ToString(), writable: false);
                if (slotKey is null)
                {
                    continue;
                }

                if (slotKey.GetValue("width") is int width
                    && slotKey.GetValue("height") is int height
                    && slotKey.GetValue("hz") is int hz)
                {
                    result.Add((width, height, hz));
                }
            }
        }
        catch
        {
        }

        return result;
    }

    private static void RestartDeviceViaPnpUtil(string instanceId)
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "pnputil.exe"),
                Arguments = $"/restart-device \"{instanceId}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = Process.Start(startInfo);
            process?.WaitForExit(TimeSpan.FromSeconds(15));
        }
        catch
        {
        }
    }

    private static bool RunSelfElevated(string argument)
    {
        var executable = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executable))
        {
            return false;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            Arguments = argument,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            return process.WaitForExit(TimeSpan.FromSeconds(30)) && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<string> DownloadVerifiedInstallerAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("YFRemote.Server");
        var bytes = await http.GetByteArrayAsync(OfficialDownloadUrl, cancellationToken);
        var actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(actualHash, ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Parsec-VDD-Pruefsumme stimmt nicht ueberein (erwartet {ExpectedSha256}, erhalten {actualHash}).");
        }

        var tempFile = Path.Combine(Path.GetTempPath(), $"parsec-vdd-{Guid.NewGuid():N}.exe");
        await File.WriteAllBytesAsync(tempFile, bytes, cancellationToken);
        return tempFile;
    }

    private static bool RunInstallerElevated(string installerPath, bool waitForExit)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = installerPath,
            Arguments = "/S",
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            return false;
        }

        if (!waitForExit)
        {
            return true;
        }

        return process.WaitForExit(TimeSpan.FromSeconds(90)) && process.ExitCode == 0;
    }
}
