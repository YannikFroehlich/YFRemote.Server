using System.Diagnostics;
using System.Security.Cryptography;

namespace YFRemote.Server.Services;

// Installiert den offiziellen, WHQL-signierten Parsec Virtual Display Driver (v0.45.0.0) still
// per /S mit einer einmaligen UAC-Abfrage. Im Release-Paket liegt der Installer direkt unter
// drivers\parsec-vdd-setup.exe neben der EXE; im Entwicklungsbetrieb laedt er ihn einmalig von
// Parsec nach und prueft dessen SHA-256.
internal static class WindowsVirtualDisplayDriverInstaller
{
    internal const string InstallerRelativePath = @"drivers\parsec-vdd-setup.exe";
    internal const string OfficialDownloadUrl = "https://builds.parsec.app/vdd/parsec-vdd-0.45.0.0.exe";
    internal const string ExpectedSha256 = "E23332448FDAF5AA017CB308DB5EF6855FAC526A7DED05D80C039404126D5362";

    public static string BundledInstallerPath =>
        Path.Combine(AppContext.BaseDirectory, InstallerRelativePath);

    public static bool HasBundledInstaller => File.Exists(BundledInstallerPath);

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
            RunInstallerElevated(BundledInstallerPath, waitForExit: true);
        }
        catch
        {
            // Benutzer hat UAC abgebrochen oder Treiber-Setup konnte nicht starten.
        }
    }

    public static async Task<bool> InstallAsync(CancellationToken cancellationToken = default)
    {
        if (WindowsVirtualDisplayService.IsParsecVddPresent())
        {
            return true;
        }

        var installerPath = BundledInstallerPath;
        string? downloadedPath = null;
        try
        {
            if (!File.Exists(installerPath))
            {
                downloadedPath = await DownloadVerifiedInstallerAsync(cancellationToken);
                installerPath = downloadedPath;
            }

            return await Task.Run(() => RunInstallerElevated(installerPath, waitForExit: true), cancellationToken)
                && WindowsVirtualDisplayService.IsParsecVddPresent();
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
