using System.Reflection;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;

namespace YFRemote.Server.Updates;

// locator bleibt im Produktivbetrieb null (UpdateManager verwendet dann den von
// VelopackApp.Build().Run() gesetzten VelopackLocator.Current); Tests können hier einen
// TestVelopackLocator einsetzen, um IsInstalled/CurrentVersion ohne echte Installation zu prüfen.
public sealed class UpdateService(IVelopackLocator? locator = null)
{
    private const string ReleaseRepositoryUrl = "https://github.com/YannikFroehlich/YFRemote.Server";

    private readonly UpdateManager updateManager = new(
        new GithubSource(ReleaseRepositoryUrl, accessToken: null, prerelease: false),
        options: null,
        locator);

    public bool IsDevBuild => IsDevVersion(CurrentVersion);

    // Develop-Builds (z. B. 2.74.2-dev.572) aktualisieren sich ueber den privaten App Store, nie ueber
    // das stabile GitHub-Release (in SemVer waere 2.74.2 sonst "neuer" als 2.74.2-dev.572).
    public bool CanUpdate => updateManager.IsInstalled && !IsDevBuild;

    public string CurrentVersion =>
        updateManager.CurrentVersion?.ToString() ?? GetAssemblyVersion();

    public Task<UpdateInfo?> CheckForUpdatesAsync()
    {
        if (!CanUpdate)
        {
            return Task.FromResult<UpdateInfo?>(null);
        }

        return updateManager.CheckForUpdatesAsync();
    }

    internal static bool IsDevVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version) && version.Contains("-dev", StringComparison.OrdinalIgnoreCase);

    public Task DownloadUpdatesAsync(UpdateInfo update, Action<int>? progress = null)
    {
        return updateManager.DownloadUpdatesAsync(update, progress);
    }

    public void ApplyAfterExit(UpdateInfo update)
    {
        updateManager.WaitExitThenApplyUpdates(
            update.TargetFullRelease,
            silent: false,
            restart: true);
    }

    private static string GetAssemblyVersion()
    {
        var informationalVersion = Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informationalVersion))
        {
            return informationalVersion.Split('+', 2)[0];
        }

        return Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "unbekannt";
    }
}
