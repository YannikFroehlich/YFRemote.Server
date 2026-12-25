using System.Diagnostics;
using System.Reflection;
using Velopack;
using Velopack.Locators;
using Velopack.Sources;
using YFRemote.Server.Configuration;
using YFRemote.Server.Services;

namespace YFRemote.Server.Updates;

// Sucht und installiert Updates; Infobereich, Fenster und GET/POST /update zeigen denselben Stand.
// Bei einer Installation unter "Program Files" installiert der SYSTEM-Dienst (WindowsSecureDesktop),
// ohne ihn fragt Windows bei jedem Update nach Adminrechten.
//
// locator bleibt im Produktivbetrieb null (UpdateManager verwendet dann den von
// VelopackApp.Build().Run() gesetzten VelopackLocator.Current); Tests können hier einen
// TestVelopackLocator einsetzen, um IsInstalled/CurrentVersion ohne echte Installation zu prüfen,
// und mit source einen Ordner statt GitHub.
public sealed class UpdateService(ILogger<UpdateService> logger, IVelopackLocator? locator = null, IUpdateSource? source = null)
{
    private const string ReleaseRepositoryUrl = "https://github.com/YannikFroehlich/YFRemote.Server";
    private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    private readonly UpdateManager updateManager = new(
        source ?? new GithubSource(ReleaseRepositoryUrl, accessToken: null, prerelease: false),
        options: null,
        locator);
    // Suche und Installation nie zugleich.
    private readonly SemaphoreSlim operation = new(1, 1);
    private UpdateInfo? available;
    private DateTimeOffset checkedAtUtc;

    // Kommt von einem beliebigen Thread.
    public event Action? Changed;

    // Der Updater wartet nur noch darauf, dass YFRemote endet.
    public event Action? ReadyToRestart;

    public bool IsChecking { get; private set; }

    public bool IsInstalling { get; private set; }

    public string? AvailableVersion => available?.TargetFullRelease.Version.ToString();

    // Fehler der letzten Suche oder Installation.
    public string? Error { get; private set; }

    public bool IsDevBuild => IsDevVersion(CurrentVersion);

    // Develop-Builds (z. B. 2.74.2-dev.572) aktualisieren sich ueber den privaten App Store, nie ueber
    // das stabile GitHub-Release (in SemVer waere 2.74.2 sonst "neuer" als 2.74.2-dev.572).
    public bool CanUpdate => updateManager.IsInstalled && !IsDevBuild;

    public static bool NeedsConfirmation => WindowsSecureDesktop.IsAvailable && !WindowsSecureDesktop.IsServiceInstalled();

    public string CurrentVersion =>
        updateManager.CurrentVersion?.ToString() ?? GetAssemblyVersion();

    // Ob mindestens diese Version laeuft: nach einem Update kann es schon eine neuere sein.
    public bool HasReached(string version) =>
        SemanticVersion.TryParse(version, out var wanted) && updateManager.CurrentVersion is { } current && current >= wanted;

    public async Task CheckAsync(bool onlyIfStale = false)
    {
        if (!CanUpdate || IsInstalling)
        {
            return;
        }

        await operation.WaitAsync();
        try
        {
            if (onlyIfStale && DateTimeOffset.UtcNow - checkedAtUtc < StaleAfter)
            {
                return;
            }

            IsChecking = true;
            Changed?.Invoke();
            available = await updateManager.CheckForUpdatesAsync();
            checkedAtUtc = DateTimeOffset.UtcNow;
            Error = null;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Update check failed.");
            Error = exception.Message;
        }
        finally
        {
            IsChecking = false;
            operation.Release();
            Changed?.Invoke();
        }
    }

    // atPc: jemand hat am PC geklickt. Nur dann darf Windows nach Adminrechten fragen, falls der Dienst
    // nicht hilft, und danach geht das Fenster wieder auf.
    public async Task InstallAsync(bool atPc)
    {
        if (available is not { } update || !await operation.WaitAsync(0))
        {
            return;
        }

        IsInstalling = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            if (!WindowsSecureDesktop.IsAvailable || !await WindowsSecureDesktop.TryInstallUpdateAsync(atPc))
            {
                if (WindowsSecureDesktop.IsAvailable && !atPc)
                {
                    throw new InvalidOperationException("The YFRemote service did not install the update.");
                }

                await updateManager.DownloadUpdatesAsync(update);
                Apply(update, Environment.ProcessId, silent: !atPc, RestartArguments(atPc));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to download or install update v{Version}.", update.TargetFullRelease.Version);
            Error = exception.Message;
            IsInstalling = false;
            operation.Release();
            Changed?.Invoke();
            return;
        }

        // Ab hier endet YFRemote. IsInstalling bleibt, damit bis dahin nichts Neues beginnt.
        try
        {
            UserSettingsStore.SetAttemptedUpdate(update.TargetFullRelease.Version.ToString());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Failed to store the attempted update.");
        }

        ReadyToRestart?.Invoke();
    }

    // Laeuft im SYSTEM-Helfer fuer das YFRemote des Benutzers (client). Er sucht und laedt selbst: Version,
    // Adresse oder Datei von dort anzunehmen, waere eine Rechteausweitung.
    internal async Task<bool> InstallForAsync(Process client, string[] restartArguments)
    {
        if (!CanUpdate || await updateManager.CheckForUpdatesAsync() is not { } update)
        {
            return false;
        }

        await updateManager.DownloadUpdatesAsync(update);
        if (client.HasExited)
        {
            // Inzwischen beendet: nicht ungefragt wieder starten.
            return false;
        }

        Apply(update, client.Id, silent: true, restartArguments);
        return true;
    }

    internal static string[] RestartArguments(bool openWindow) =>
        openWindow
            ? [WindowsStartupService.AfterUpdateArgument]
            : [WindowsStartupService.AfterUpdateArgument, WindowsStartupService.AutostartArgument];

    // Der Updater tauscht die Dateien, sobald der Prozess endet, und startet YFRemote danach neu.
    private void Apply(UpdateInfo update, int processId, bool silent, string[] restartArguments) =>
        UpdateExe.Apply(
            locator ?? VelopackLocator.Current,
            update.TargetFullRelease,
            silent,
            (uint)processId,
            true,
            restartArguments);

    internal static bool IsDevVersion(string? version) =>
        !string.IsNullOrWhiteSpace(version) && version.Contains("-dev", StringComparison.OrdinalIgnoreCase);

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
