using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using YFRemote.Server.Configuration;
using YFRemote.Server.Diagnostics;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.Updates;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tray;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan AutomaticUpdateInterval = TimeSpan.FromMinutes(5);
    private const string GamepadDriverUrl = "https://github.com/nefarius/ViGEmBus/releases/latest";
    private const string SensorToolUrl = "https://github.com/LibreHardwareMonitor/LibreHardwareMonitor/releases/latest";

    private readonly UpdateService updateService;
    private readonly ILogger<TrayApplicationContext> logger;
    private readonly PairingService pairingService;
    private readonly WebSocketConnectionRegistry connectionRegistry;
    private readonly FileTransferService fileTransferService;
    private readonly FileOfferService fileOfferService;
    private readonly FileTransferOptions fileTransferOptions;
    private readonly System.Windows.Forms.Timer fileNotificationTimer = new() { Interval = 1000 };
    private readonly List<string> offeredFiles = [];
    private readonly List<(string Name, string Device)> downloadedFiles = [];
    private readonly ClipboardReadNotifier clipboardReadNotifier;
    private readonly PhoneReplies phoneReplies;
    private readonly PhoneToasts phoneToasts;
    private readonly ScreenViewNotifier screenViewNotifier;
    private readonly IGamepadService gamepadService;
    private readonly IVirtualDisplayService? virtualDisplayService;
    private readonly Icon trayIcon;
    private readonly NotifyIcon notifyIcon;

    internal AutomationService Automations { get; }

    private readonly ToolStripMenuItem updateItem;
    private readonly ToolStripMenuItem statusItem;
    private readonly ToolStripMenuItem pinItem;
    private readonly ToolStripMenuItem pairedDevicesItem;
    private readonly ToolStripMenuItem ringItem;
    private readonly ToolStripMenuItem shutdownTimerItem;
    private readonly ToolStripMenuItem httpsItem;
    private readonly ToolStripMenuItem startWithWindowsItem;
    private readonly ShutdownTimer shutdownTimer;
    private readonly System.Windows.Forms.Timer initialUpdateTimer;
    private readonly System.Windows.Forms.Timer periodicUpdateTimer;
    private readonly System.Windows.Forms.Timer automaticUpdateTimer;
    private readonly Control uiDispatcher = new();
    private readonly CancellationTokenSource offerPipeStop = new();
    private readonly ToolStripMenuItem addressItem;
    private readonly string localAddress;
    private readonly string addressScheme;
    private readonly int addressPort;
    private readonly ServerOptions serverOptions;
    private readonly HttpsOptions httpsOptions;
    private readonly HomeAssistantOptions homeAssistantOptions;
    private readonly HomeAssistantService homeAssistantService;
    private readonly WatchService watches;
    private readonly string? authoritySha256;

    private string? balloonFilePath;
    private bool exiting;
    private MainWindow? mainWindow;
    private IReadOnlySet<string> disabledNotifications = UserSettingsStore.GetDisabledNotifications();

    internal string Version => updateService.CurrentVersion;
    // Beides folgt dem Netz: beim Autostart ist oft noch keins da, spaeter wechselt die Adresse.
    internal string DeviceAddress { get; private set; } = string.Empty;
    internal string? LanAddress { get; private set; }
    internal bool HttpsEnabled => httpsOptions.Enabled;
    internal int HttpsPort => httpsOptions.Port;
    internal bool CertificateAvailable => httpsOptions.Enabled;
    internal bool GamepadDriverMissing => !gamepadService.IsAvailable;
    internal bool DisplayDriverMissing => virtualDisplayService is not null && !virtualDisplayService.IsDriverInstalled;
    internal string? HomeAssistantUrl => homeAssistantOptions.IsConfigured ? homeAssistantOptions.Url : null;
    internal string ReceiveFolder => fileTransferOptions.TargetDirectory;
    internal string StatusText => statusItem.Text ?? string.Empty;
    internal (string Text, bool Enabled) UpdateState => (updateItem.Text ?? string.Empty, updateItem.Enabled);
    internal bool CanUpdateAutomatically => updateService.CanUpdate && !UpdateService.NeedsConfirmation;

    public TrayApplicationContext(WebApplication app, bool afterUpdate = false)
    {
        updateService = app.Services.GetRequiredService<UpdateService>();
        serverOptions = app.Services.GetRequiredService<ServerOptions>();
        logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<TrayApplicationContext>();
        pairingService = app.Services.GetRequiredService<PairingService>();
        connectionRegistry = app.Services.GetRequiredService<WebSocketConnectionRegistry>();
        fileTransferService = app.Services.GetRequiredService<FileTransferService>();
        fileOfferService = app.Services.GetRequiredService<FileOfferService>();
        fileTransferOptions = app.Services.GetRequiredService<FileTransferOptions>();
        clipboardReadNotifier = app.Services.GetRequiredService<ClipboardReadNotifier>();
        phoneReplies = app.Services.GetRequiredService<PhoneReplies>();
        screenViewNotifier = app.Services.GetRequiredService<ScreenViewNotifier>();
        gamepadService = app.Services.GetRequiredService<IGamepadService>();
        virtualDisplayService = app.Services.GetService<IVirtualDisplayService>();
        shutdownTimer = app.Services.GetRequiredService<ShutdownTimer>();
        watches = app.Services.GetRequiredService<WatchService>();
        Automations = app.Services.GetRequiredService<AutomationService>();
        httpsOptions = app.Services.GetRequiredService<HttpsOptions>();
        homeAssistantOptions = app.Services.GetRequiredService<HomeAssistantOptions>();
        homeAssistantService = app.Services.GetRequiredService<HomeAssistantService>();
        var scheme = httpsOptions.Enabled ? "https" : "http";
        var port = httpsOptions.Enabled ? httpsOptions.Port : serverOptions.Port;
        addressScheme = scheme;
        addressPort = port;
        localAddress = NetworkAddressService.GetLocalAddress(port, scheme);
        var authority = httpsOptions.Enabled
            ? app.Services.GetService<ServerCertificateProvider>()?.ExportAuthorityCertificate()
            : null;
        authoritySha256 = authority is null ? null : Convert.ToHexStringLower(SHA256.HashData(authority));

        uiDispatcher.CreateControl();
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;
        fileTransferService.FileReceived += OnFileReceived;
        fileOfferService.Downloaded += OnOfferedFileDownloaded;
        pairingService.UsbDeviceWaiting += OnUsbDeviceWaiting;
        clipboardReadNotifier.Read += OnClipboardRead;
        clipboardReadNotifier.SyncEnabled += OnClipboardSyncEnabled;
        clipboardReadNotifier.NotificationsEnabled += OnNotificationsEnabled;
        clipboardReadNotifier.PhoneNotificationReceived += OnPhoneNotification;
        clipboardReadNotifier.PhoneNotificationRemoved += OnPhoneNotificationRemoved;
        // Am PC weggeklickt: das Handy entfernt sie auch.
        phoneToasts = new PhoneToasts(
            (deviceId, id) => connectionRegistry.Push(deviceId, new DismissPhoneNotificationMessage(id)),
            OnPhoneReply);
        screenViewNotifier.Started += OnScreenViewStarted;
        screenViewNotifier.AudioStarted += OnScreenAudioStarted;
        shutdownTimer.Changed += OnShutdownTimerChanged;

        var versionItem = new ToolStripMenuItem($"YFRemote v{updateService.CurrentVersion}")
        {
            Enabled = false
        };
        statusItem = new ToolStripMenuItem("Server läuft")
        {
            Enabled = false
        };
        addressItem = new ToolStripMenuItem
        {
            Enabled = false
        };
        RefreshAddresses();
        shutdownTimerItem = new ToolStripMenuItem();
        shutdownTimerItem.Click += (_, _) => CancelShutdownTimer();
        var showWindowItem = new ToolStripMenuItem("YFRemote öffnen...")
        {
            Font = new Font(SystemFonts.MenuFont ?? Control.DefaultFont, FontStyle.Bold)
        };
        showWindowItem.Click += (_, _) => ShowMainWindow();
        var openItem = new ToolStripMenuItem("Im Browser öffnen");
        openItem.Click += (_, _) => OpenInBrowser();

        var copyAddressItem = new ToolStripMenuItem("Geräteadresse kopieren");
        copyAddressItem.Click += (_, _) => CopyDeviceAddress();

        var qrCodeItem = new ToolStripMenuItem("QR-Code zum Verbinden...");
        qrCodeItem.Click += (_, _) => ShowPairingQrCode();

        var sendFileItem = new ToolStripMenuItem("Dateien an Geräte senden...");
        sendFileItem.Click += (_, _) => OfferFiles();
        fileNotificationTimer.Tick += (_, _) => NotifyFiles();

        httpsItem = new ToolStripMenuItem("HTTPS verwenden")
        {
            CheckOnClick = true,
            Checked = httpsOptions.Enabled
        };
        httpsItem.Click += (_, _) => ChangeHttps(httpsItem.Checked);

        var certificateItem = new ToolStripMenuItem("Zertifikat installieren...")
        {
            Visible = CertificateAvailable
        };
        certificateItem.Click += (_, _) => ShowCertificateInstallDialog();

        pinItem = new ToolStripMenuItem(FormatPinText(pairingService.GetCurrentPin()))
        {
            Enabled = false
        };

        var copyPinItem = new ToolStripMenuItem("PIN kopieren");
        copyPinItem.Click += (_, _) => CopyPin();

        var regeneratePinItem = new ToolStripMenuItem("PIN neu erzeugen");
        regeneratePinItem.Click += (_, _) => RegeneratePin();

        pairedDevicesItem = new ToolStripMenuItem("Gekoppelte Geräte");
        pairedDevicesItem.Click += (_, _) => ShowMainWindow(MainWindow.PcPageId);

        ringItem = new ToolStripMenuItem("Gerät klingeln lassen");

        updateItem = new ToolStripMenuItem { Visible = !updateService.IsDevBuild };
        updateItem.Click += async (_, _) => await HandleUpdateClickAsync();
        RefreshUpdateItem();
        updateService.Changed += OnUpdateChanged;
        updateService.ReadyToRestart += OnReadyToRestart;

        startWithWindowsItem = new ToolStripMenuItem("Mit Windows starten")
        {
            CheckOnClick = true,
            Checked = WindowsStartupService.IsEnabled(),
            Enabled = WindowsStartupService.IsAvailable
        };
        startWithWindowsItem.Click += (_, _) => ChangeStartWithWindows(startWithWindowsItem.Checked);

        // Treiber, Diagnose und Meldungen stehen nur im Fenster, sonst ist das Menue zu lang.
        var allSettingsItem = new ToolStripMenuItem("Alle Einstellungen...");
        allSettingsItem.Click += (_, _) => ShowMainWindow(MainWindow.SettingsPageId);
        var settingsItem = new ToolStripMenuItem("Einstellungen");
        settingsItem.DropDownItems.AddRange(
        [
            httpsItem,
            certificateItem,
            startWithWindowsItem,
            new ToolStripSeparator(),
            allSettingsItem
        ]);

        var exitItem = new ToolStripMenuItem("Beenden");
        exitItem.Click += (_, _) => ExitApplication();

        var contextMenu = new ContextMenuStrip();
        Theme.UseDarkMenus(contextMenu);
        ringItem.DropDown.HandleCreated += (_, _) => Theme.UseRoundedCorners(ringItem.DropDown);
        settingsItem.DropDown.HandleCreated += (_, _) => Theme.UseRoundedCorners(settingsItem.DropDown);
        contextMenu.Items.AddRange(
        [
            showWindowItem,
            new ToolStripSeparator(),
            versionItem,
            statusItem,
            addressItem,
            shutdownTimerItem,
            new ToolStripSeparator(),
            openItem,
            copyAddressItem,
            sendFileItem,
            ringItem,
            new ToolStripSeparator(),
            pinItem,
            copyPinItem,
            regeneratePinItem,
            qrCodeItem,
            pairedDevicesItem,
            new ToolStripSeparator(),
            settingsItem,
            updateItem,
            new ToolStripSeparator(),
            exitItem
        ]);
        connectionRegistry.ConnectionsChanged += OnConnectionsChanged;
        contextMenu.Opening += (_, _) =>
        {
            RefreshPairingMenu();
            // Ein abgelaufener Termin meldet sich nicht, das Menue holt ihn hier nach.
            RefreshShutdownTimerItem();
            // Das Fenster kann den Autostart geaendert haben.
            startWithWindowsItem.Checked = WindowsStartupService.IsEnabled();
        };
        RefreshPairingMenu();
        RefreshShutdownTimerItem();

        trayIcon = LoadTrayIcon();
        notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = contextMenu,
            Icon = trayIcon,
            Text = "YFRemote - Server läuft",
            Visible = true
        };
        notifyIcon.DoubleClick += (_, _) => ShowMainWindow();
        notifyIcon.BalloonTipClicked += (_, _) => ShowReceivedFile();

        initialUpdateTimer = new System.Windows.Forms.Timer
        {
            Interval = 1500
        };
        initialUpdateTimer.Tick += async (_, _) =>
        {
            initialUpdateTimer.Stop();
            await CheckForUpdatesAsync();
        };

        periodicUpdateTimer = new System.Windows.Forms.Timer
        {
            Interval = checked((int)UpdateCheckInterval.TotalMilliseconds)
        };
        periodicUpdateTimer.Tick += async (_, _) => await CheckForUpdatesAsync();

        automaticUpdateTimer = new System.Windows.Forms.Timer
        {
            Interval = checked((int)AutomaticUpdateInterval.TotalMilliseconds)
        };
        automaticUpdateTimer.Tick += async (_, _) => await InstallUpdateAutomaticallyAsync();

        if (updateService.CanUpdate)
        {
            initialUpdateTimer.Start();
            periodicUpdateTimer.Start();
            automaticUpdateTimer.Start();
        }

        if (afterUpdate && UserSettingsStore.GetAttemptedUpdate() is { } attempted)
        {
            if (updateService.HasReached(attempted))
            {
                Notify(TrayNotification.Update, "YFRemote aktualisiert", $"Version v{updateService.CurrentVersion} ist installiert.");
            }
            else
            {
                logger.LogError("The update to v{Version} was not applied.", attempted);
                Notify(
                    TrayNotification.Update,
                    "Update fehlgeschlagen",
                    $"v{attempted} ließ sich nicht installieren. Es läuft weiter v{updateService.CurrentVersion}.",
                    ToolTipIcon.Warning);
            }
        }
        else
        {
            Notify(TrayNotification.Started, "YFRemote läuft", $"Der Server ist unter {DeviceAddress} erreichbar.");
        }

        _ = WindowsExplorerSendMenu.ListenAsync(
            path => uiDispatcher.BeginInvoke(() =>
            {
                if (path == WindowsExplorerSendMenu.ShowWindowMessage)
                {
                    ShowMainWindow();
                }
                else
                {
                    OfferPaths([path]);
                }
            }),
            offerPipeStop.Token);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            updateService.Changed -= OnUpdateChanged;
            updateService.ReadyToRestart -= OnReadyToRestart;
            NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
            offerPipeStop.Cancel();
            offerPipeStop.Dispose();
            fileTransferService.FileReceived -= OnFileReceived;
            fileOfferService.Downloaded -= OnOfferedFileDownloaded;
            pairingService.UsbDeviceWaiting -= OnUsbDeviceWaiting;
            clipboardReadNotifier.Read -= OnClipboardRead;
            clipboardReadNotifier.SyncEnabled -= OnClipboardSyncEnabled;
            clipboardReadNotifier.NotificationsEnabled -= OnNotificationsEnabled;
            clipboardReadNotifier.PhoneNotificationReceived -= OnPhoneNotification;
            clipboardReadNotifier.PhoneNotificationRemoved -= OnPhoneNotificationRemoved;
            screenViewNotifier.Started -= OnScreenViewStarted;
            screenViewNotifier.AudioStarted -= OnScreenAudioStarted;
            shutdownTimer.Changed -= OnShutdownTimerChanged;
            connectionRegistry.ConnectionsChanged -= OnConnectionsChanged;
            mainWindow?.Dispose();
            initialUpdateTimer.Dispose();
            periodicUpdateTimer.Dispose();
            automaticUpdateTimer.Dispose();
            fileNotificationTimer.Dispose();
            notifyIcon.Visible = false;
            notifyIcon.ContextMenuStrip?.Dispose();
            notifyIcon.Dispose();
            trayIcon.Dispose();
            uiDispatcher.Dispose();
        }

        base.Dispose(disposing);
    }

    // Ein einziges Fenster: ein zweiter Doppelklick holt es nur nach vorn.
    internal void ShowMainWindow(string? page = null)
    {
        if (mainWindow is null || mainWindow.IsDisposed)
        {
            mainWindow = new MainWindow(this, pairingService, connectionRegistry, trayIcon);
        }

        if (page is not null)
        {
            mainWindow.ShowPage(page);
        }

        mainWindow.Show();
        if (mainWindow.WindowState == FormWindowState.Minimized)
        {
            mainWindow.WindowState = FormWindowState.Normal;
        }

        mainWindow.Activate();
    }

    // Ein Klick installiert ohne Rueckfrage: YFRemote startet neu und oeffnet sein Fenster wieder.
    internal async Task HandleUpdateClickAsync()
    {
        if (updateService.AvailableVersion is not null)
        {
            await updateService.InstallAsync(atPc: true);
            if (updateService.Error is { } error)
            {
                ShowUpdateError("Das Update konnte nicht installiert werden.", error);
            }

            return;
        }

        await CheckForUpdatesAsync();
        if (updateService.Error is { } checkError)
        {
            ShowUpdateError("Die Updatesuche ist fehlgeschlagen.", checkError);
        }
        else if (updateService.AvailableVersion is null)
        {
            Notify(TrayNotification.Confirmations, "YFRemote ist aktuell", $"Installierte Version: v{updateService.CurrentVersion}");
        }
    }

    private async Task CheckForUpdatesAsync()
    {
        await updateService.CheckAsync();
        if (updateService.AvailableVersion is { } version && !exiting)
        {
            Notify(
                TrayNotification.Update,
                "YFRemote-Update verfügbar",
                CanUpdateAutomatically && UserSettingsStore.GetAutomaticUpdates()
                    ? $"Version v{version} wird installiert, sobald YFRemote gerade nicht gebraucht wird."
                    : $"Version v{version} kann über das Tray-Menü installiert werden.");
        }
    }

    // Von selbst nur, wenn niemand den Neustart merkt. Jede Version nur einmal: laesst sie sich nicht
    // einspielen, startet die alte wieder und versuchte es sonst alle fuenf Minuten neu.
    private async Task InstallUpdateAutomaticallyAsync()
    {
        if (updateService is { AvailableVersion: { } version, Error: null }
            && CanUpdateAutomatically
            && UserSettingsStore.GetAutomaticUpdates()
            && UserSettingsStore.GetAttemptedUpdate() != version
            && !connectionRegistry.InUse
            && !Automations.IsRunning
            && !watches.HasWatches
            && shutdownTimer.DueAt is null
            && fileOfferService.Current.Count == 0
            && !Application.OpenForms.Cast<Form>().Any(form => form.Visible))
        {
            await updateService.InstallAsync(atPc: false);
        }
    }

    // Beide kommen vom Thread des Updates oder einer Anfrage vom Handy.
    private void OnUpdateChanged() => uiDispatcher.BeginInvoke(RefreshUpdateItem);

    private void OnReadyToRestart() => uiDispatcher.BeginInvoke(ExitApplication);

    private void RefreshUpdateItem()
    {
        (updateItem.Text, updateItem.Enabled) = updateService switch
        {
            { CanUpdate: false } => ("Updates nach Installation verfügbar", false),
            { IsChecking: true } => ("Suche nach Updates...", false),
            { IsInstalling: true } => ($"Update v{updateService.AvailableVersion} wird installiert...", false),
            { AvailableVersion: { } version } => ($"Neue Version v{version} verfügbar - installieren", true),
            { Error: not null } => ("Updatesuche fehlgeschlagen - erneut versuchen", true),
            _ => ("Nach Updates suchen...", true),
        };
    }

    internal void OpenInBrowser()
    {
        try
        {
            Process.Start(new ProcessStartInfo(localAddress)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to open the local web UI.");
            MessageDialog.Show(
                $"Der Browser konnte nicht geöffnet werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // Kommt vom HTTP-Request-Thread des /files-Endpoints, nicht vom UI-Thread - deshalb ueber
    // uiDispatcher.BeginInvoke statt notifyIcon direkt anzufassen.
    private void OnFileReceived(string filePath) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(TrayNotification.FileReceived, "Datei empfangen", Path.GetFileName(filePath), filePath: filePath));

    // Klick auf "Datei empfangen": Explorer mit markierter Datei, oder nur der Ordner, wenn sie
    // inzwischen verschoben oder geloescht ist (mit /select oeffnete sich sonst "Dokumente").
    private void ShowReceivedFile()
    {
        if (balloonFilePath is not { } filePath)
        {
            return;
        }

        try
        {
            using var process = Process.Start(File.Exists(filePath)
                ? new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"")
                : new ProcessStartInfo(Path.GetDirectoryName(filePath)!) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to open the folder of a received file.");
            MessageDialog.Show(
                $"Der Ordner konnte nicht geöffnet werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // Wie OnFileReceived vom HTTP-Request-Thread aufgerufen, daher ueber den uiDispatcher.
    private void OnOfferedFileDownloaded(string fileName, string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
        {
            downloadedFiles.Add((fileName, deviceName));
            RestartFileNotificationTimer();
        });

    internal void OfferFiles()
    {
        using var dialog = new OpenFileDialog { Title = "Dateien an Geräte senden", Multiselect = true };
        if (dialog.ShowDialog() == DialogResult.OK)
        {
            OfferPaths(dialog.FileNames);
        }
    }

    // Auch fuer Drag & Drop ins Fenster und "An YFRemote-Geräte senden" im Explorer, siehe
    // WindowsExplorerSendMenu.
    public void OfferPaths(IReadOnlyList<string> paths)
    {
        var problems = new List<string>();
        if (paths.Count > FileOfferService.MaxOffers)
        {
            problems.Add($"Höchstens {FileOfferService.MaxOffers} Dateien auf einmal. Mehr gehen als ZIP-Datei.");
            paths = [];
        }

        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                problems.Add($"\"{Path.GetFileName(path)}\" ist ein Ordner. Als ZIP-Datei lässt er sich senden.");
                continue;
            }

            try
            {
                offeredFiles.Add(fileOfferService.Offer(path).Name);
                RestartFileNotificationTimer();
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to offer a file.");
                problems.Add(exception.Message);
            }
        }

        if (problems.Count > 0)
        {
            MessageDialog.Show(
                $"Nicht alles konnte bereitgestellt werden.\n\n{string.Join('\n', problems)}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    // Mehrere Dateien kommen kurz nacheinander (der Explorer startet fuer jede einen Prozess, das Handy laedt
    // sie der Reihe nach): eine Meldung fuer alle, sobald eine Sekunde lang keine mehr dazukommt.
    private void RestartFileNotificationTimer()
    {
        fileNotificationTimer.Stop();
        fileNotificationTimer.Start();
    }

    private void NotifyFiles()
    {
        fileNotificationTimer.Stop();
        if (offeredFiles is [var offered, .. var others])
        {
            Notify(
                TrayNotification.Confirmations,
                others.Count == 0 ? "Datei bereitgestellt" : "Dateien bereitgestellt",
                $"{(others.Count == 0 ? $"\"{offered}\" kann" : $"{offeredFiles.Count} Dateien können")} jetzt 10 Minuten lang auf den gekoppelten Geräten geladen werden.");
            offeredFiles.Clear();
        }

        foreach (var device in downloadedFiles.GroupBy(file => file.Device, file => file.Name))
        {
            var names = device.ToList();
            Notify(
                TrayNotification.FileSent,
                names.Count == 1 ? "Datei gesendet" : "Dateien gesendet",
                $"{(names.Count == 1 ? $"\"{names[0]}\" wurde" : $"{names.Count} Dateien wurden")} an \"{device.Key}\" gesendet.");
        }

        downloadedFiles.Clear();
    }

    internal void ChangeReceiveFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "Ordner für empfangene Dateien wählen",
            UseDescriptionForTitle = true,
            SelectedPath = ReceiveFolder
        };
        if (dialog.ShowDialog() != DialogResult.OK || dialog.SelectedPath == ReceiveFolder)
        {
            return;
        }

        try
        {
            // Lieber jetzt merken als erst, wenn das Handy eine Datei schickt.
            File.Create(Path.Combine(dialog.SelectedPath, $"{Guid.NewGuid():N}.tmp"), 1, FileOptions.DeleteOnClose).Dispose();
            UserSettingsStore.SetReceiveFolder(dialog.SelectedPath);
            fileTransferOptions.TargetDirectory = dialog.SelectedPath;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to change the receive folder.");
            MessageDialog.Show(
                $"Der Ordner konnte nicht übernommen werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void ConfigureHomeAssistant()
    {
        using var dialog = new HomeAssistantDialog(homeAssistantService, homeAssistantOptions);
        dialog.ShowDialog(mainWindow);
    }

    internal void RemoveHomeAssistant()
    {
        try
        {
            UserSettingsStore.SetHomeAssistant(null, null);
            homeAssistantOptions.Url = homeAssistantOptions.Token = homeAssistantOptions.ProtectedToken = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Failed to remove the Home Assistant access.");
            MessageDialog.Show(
                $"Die Verbindung konnte nicht entfernt werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void OpenReceiveFolder()
    {
        try
        {
            Directory.CreateDirectory(ReceiveFolder);
            using var process = Process.Start(new ProcessStartInfo(ReceiveFolder) { UseShellExecute = true });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to open the receive folder.");
            MessageDialog.Show(
                $"Der Ordner konnte nicht geöffnet werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // Wie OnFileReceived vom HTTP-Request-Thread aufgerufen, daher ueber den uiDispatcher.
    private void OnClipboardRead(string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(TrayNotification.Clipboard, "Zwischenablage gesendet", $"Die Zwischenablage wurde an \"{deviceName}\" gesendet."));

    private void OnUsbDeviceWaiting(string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(
                TrayNotification.UsbDevice,
                "Neues USB-Gerät",
                $"\"{deviceName}\" hat noch keinen Zugriff. Berechtigungen gibst du unter \"Gekoppelte Geräte\"."));

    private void OnClipboardSyncEnabled(string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(TrayNotification.Clipboard, "Zwischenablage-Abgleich", $"\"{deviceName}\" bekommt ab jetzt alles, was du kopierst."));

    private void OnNotificationsEnabled(string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(
                TrayNotification.PcNotifications,
                "Benachrichtigungen weitergeleitet",
                $"\"{deviceName}\" bekommt ab jetzt die Windows-Benachrichtigungen dieses PCs."));

    // ShowBalloonTip lehnt einen leeren Text ab, daher steht App und Geraet immer darunter.
    private void OnPhoneNotification(PhoneNotification notification) =>
        uiDispatcher.BeginInvoke(() =>
        {
            if (!IsNotificationEnabled(TrayNotification.PhoneNotifications) || phoneToasts.Show(notification))
            {
                return;
            }

            var source = $"{notification.App} · {notification.DeviceName}";
            Notify(
                TrayNotification.PhoneNotifications,
                notification.Title.Length > 0 ? notification.Title : notification.App,
                notification.Text.Length > 0 ? $"{notification.Text}\n{source}" : source);
        });

    // Der Text steht in der Meldung, damit er nicht verloren ist.
    private async void OnPhoneReply(PhoneNotification notification, string text)
    {
        if (notification is not { DeviceId: { } deviceId, Id: { } id } || await phoneReplies.SendAsync(deviceId, id, text))
        {
            return;
        }

        logger.LogWarning("The phone did not confirm a reply to a notification.");
        if (!exiting)
        {
            uiDispatcher.BeginInvoke(() =>
                ShowBalloon(
                    "Antwort wohl nicht gesendet",
                    $"\"{notification.DeviceName}\" hat sie nicht bestätigt: {(text.Length > 150 ? text[..150] + "…" : text)}",
                    ToolTipIcon.Warning));
        }
    }

    private void OnPhoneNotificationRemoved(Guid deviceId, string id) => phoneToasts.Remove(deviceId, id);

    private void OnScreenViewStarted(string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(TrayNotification.ScreenView, "Bildschirm wird übertragen", $"\"{deviceName}\" sieht deinen Bildschirm."));

    private void OnScreenAudioStarted(string deviceName) =>
        uiDispatcher.BeginInvoke(() =>
            Notify(TrayNotification.ScreenAudio, "PC-Ton wird übertragen", $"\"{deviceName}\" hört den Ton deines PCs."));

    // Ein Geraet plant das Herunterfahren aus der Ferne - wer am PC sitzt, soll das sehen und
    // ueber das Tray-Menue abbrechen koennen, bevor ungespeicherte Arbeit im Weg steht.
    private void OnShutdownTimerChanged(string? deviceName) =>
        uiDispatcher.BeginInvoke(() =>
        {
            RefreshShutdownTimerItem();
            if (deviceName is null)
            {
                return;
            }

            var (noun, announcement) = TimerTexts(shutdownTimer.Action);
            if (shutdownTimer.DueAt is { } dueAt)
            {
                Notify(
                    TrayNotification.ShutdownTimer,
                    $"{noun} geplant",
                    $"\"{deviceName}\" {string.Format(announcement, dueAt)}. Abbrechen über das Tray-Menü.", ToolTipIcon.Warning);
            }
            else
            {
                Notify(TrayNotification.ShutdownTimer, $"{noun} abgebrochen", $"\"{deviceName}\" hat den Termin abgebrochen.");
            }
        });

    private static (string Noun, string Announcement) TimerTexts(TimerAction action) => action switch
    {
        TimerAction.Sleep => ("Ruhemodus", "schickt den PC um {0:HH:mm} Uhr in den Ruhemodus"),
        TimerAction.DisplayOff => ("Bildschirm aus", "schaltet den Bildschirm um {0:HH:mm} Uhr aus"),
        _ => ("Herunterfahren", "fährt den PC um {0:HH:mm} Uhr herunter"),
    };

    internal void CancelShutdownTimer() => shutdownTimer.Cancel(deviceName: null);

    internal string? GetShutdownTimerText()
    {
        if (shutdownTimer.DueAt is not { } dueAt)
        {
            return null;
        }

        var (noun, _) = TimerTexts(shutdownTimer.Action);
        return $"{noun} um {dueAt:HH:mm} Uhr geplant";
    }

    private void RefreshShutdownTimerItem()
    {
        var dueAt = shutdownTimer.DueAt;
        var (noun, _) = TimerTexts(shutdownTimer.Action);
        shutdownTimerItem.Visible = dueAt is not null;
        shutdownTimerItem.Text = $"{noun} um {dueAt:HH:mm} Uhr abbrechen";
    }

    // Kommt vom Thread der WebSocket-Verbindung. Ist das Menue gerade offen, wird die Geraeteanzahl
    // sofort aktualisiert, sonst reicht das naechste Opening.
    private void OnConnectionsChanged() =>
        uiDispatcher.BeginInvoke(() =>
        {
            UpdateConnectionStatus();
            if (notifyIcon.ContextMenuStrip?.Visible == true)
            {
                RefreshPairingMenu();
            }
        });

    private void UpdateConnectionStatus()
    {
        var connected = connectionRegistry.ConnectedDeviceCount;
        var status = connected switch
        {
            0 => "Server läuft",
            1 => "1 Gerät verbunden",
            _ => $"{connected} Geräte verbunden"
        };
        statusItem.Text = status;
        // Akku der verbundenen Handys, die ihn melden; NotifyIcon.Text wirft ab 128 Zeichen.
        var phones = connected == 0
            ? ""
            : string.Concat(pairingService.GetPairedDevices()
                .Select(device => (device.Name, Status: connectionRegistry.GetPhoneStatus(device.Id)))
                .Where(phone => phone.Status is not null)
                .Select(phone => $"\n{phone.Name}: {FormatPhoneStatus(phone.Status!)}"));
        var text = $"YFRemote - {status}{phones}";
        notifyIcon.Text = text.Length > 127 ? text[..127] : text;
    }

    internal static string FormatPhoneStatus(PhoneStatus status) =>
        $"Akku {status.BatteryLevel} %" + (status.Charging ? ", lädt" : "");

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        if (!uiDispatcher.IsDisposed)
        {
            uiDispatcher.BeginInvoke(RefreshAddresses);
        }
    }

    private void RefreshAddresses()
    {
        DeviceAddress = NetworkAddressService.GetDeviceAddress(addressPort, addressScheme);
        var lan = NetworkAddressService.GetWiredLanAddress(addressPort, addressScheme);
        LanAddress = string.Equals(lan, DeviceAddress, StringComparison.OrdinalIgnoreCase) ? null : lan;
        addressItem.Text = DeviceAddress;
    }

    internal void CopyDeviceAddress()
    {
        RefreshAddresses();
        CopyAddress(DeviceAddress, "Adresse kopiert");
    }

    internal void CopyLanAddress()
    {
        RefreshAddresses();
        if (LanAddress is { } lan)
        {
            CopyAddress(lan, "LAN-Adresse kopiert");
        }
    }

    private void CopyAddress(string address, string title)
    {
        try
        {
            Clipboard.SetText(address);
            Notify(TrayNotification.Confirmations, title, address);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to copy the device address.");
            MessageDialog.Show(
                $"Die Adresse konnte nicht kopiert werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal string CreatePairingQrPayload(string? pin) =>
        PairingQrCodePayload.Create(DeviceAddress, pin, authoritySha256, serverOptions.Port);

    internal void ShowPairingQrCode()
    {
        try
        {
            RefreshAddresses();
            using var dialog = new PairingQrCodeDialog(DeviceAddress, pairingService, authoritySha256, serverOptions.Port);
            dialog.ShowDialog();
            RefreshPairingMenu();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to show the pairing QR code dialog.");
            MessageDialog.Show(
                $"Der QR-Code konnte nicht angezeigt werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void ShowCertificateInstallDialog()
    {
        if (!CertificateAvailable)
        {
            return;
        }

        try
        {
            using var dialog = new CertificateInstallDialog(NetworkAddressService.GetCertificateUrl(serverOptions.Port));
            dialog.ShowDialog();
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to show the certificate install dialog.");
            MessageDialog.Show(
                $"Der QR-Code für das Zertifikat konnte nicht angezeigt werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal async Task InstallDisplayDriverAsync()
    {
        if (!DisplayDriverMissing)
        {
            return;
        }

        var answer = MessageDialog.Show(
            "Für den Zweiten-Monitor-Modus braucht Windows den WHQL-signierten \"Parsec Virtual Display Driver\". "
                + "Er legt bei Bedarf einen virtuellen Monitor an (60 Hz im WLAN, bis zu 120 Hz per USB) "
                + "und entfernt ihn beim Trennen automatisch wieder.\n\n"
                + "Treiber jetzt installieren? (Einmalige Administrator-Bestätigung nötig.)",
            "YFRemote - Monitor-Treiber",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            var installed = await WindowsVirtualDisplayDriverInstaller.InstallAsync();
            mainWindow?.RefreshState();

            if (installed)
            {
                MessageDialog.Show(
                    "Der virtuelle Monitor-Treiber wurde installiert. Der Tab \"Zweiter Monitor\" ist sofort einsatzbereit.",
                    "YFRemote - Monitor-Treiber",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
            }
            else
            {
                MessageDialog.Show(
                    "Die Treiberinstallation wurde abgebrochen oder ist noch nicht abgeschlossen.",
                    "YFRemote - Monitor-Treiber",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to install Parsec Virtual Display Driver.");
            MessageDialog.Show(
                $"Der Monitor-Treiber konnte nicht installiert werden:\n\n{exception.Message}",
                "YFRemote - Monitor-Treiber",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    // ViGEmBus braucht Adminrechte und laesst sich deshalb nicht mit der benutzerbezogenen
    // Velopack-Installation ausliefern - der Nutzer installiert ihn einmalig selbst.
    internal void OpenGamepadDriverDownload()
    {
        var answer = MessageDialog.Show(
            "Für den Controller-Modus braucht Windows den Treiber \"ViGEmBus\". Er macht das Handy "
            + "für Spiele zu einem Xbox-Controller.\n\nAuf der folgenden Seite die Datei "
            + "\"ViGEmBus_…_x64_x86_arm64.exe\" herunterladen und installieren. Ein Neustart von "
            + "YFRemote ist danach nicht nötig.\n\nDownloadseite jetzt öffnen?",
            "YFRemote - Controller-Treiber",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(GamepadDriverUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to open the gamepad driver download page.");
            MessageDialog.Show(
                $"Der Browser konnte nicht geöffnet werden.\n\n{GamepadDriverUrl}\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void OpenSensorToolDownload()
    {
        var answer = MessageDialog.Show(
            "Für CPU- und GPU-Temperaturen im Tab \"PC\" und im Android-Widget nutzt YFRemote "
            + "\"LibreHardwareMonitor\".\n\nNach dem Herunterladen und Starten dort unter "
            + "\"Options → Remote Web Server → Run\" den lokalen Webserver aktivieren (Standardport 8085). "
            + "Ein Neustart von YFRemote ist danach nicht nötig.\n\nDownloadseite jetzt öffnen?",
            "YFRemote - Temperatur-Sensoren",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Information);

        if (answer != DialogResult.Yes)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(SensorToolUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to open the LibreHardwareMonitor download page.");
            MessageDialog.Show(
                $"Der Browser konnte nicht geöffnet werden.\n\n{SensorToolUrl}\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void OpenDiagnosticsFolder()
    {
        try
        {
            var logDirectory = DiagnosticPaths.EnsureLogDirectory();
            Process.Start(new ProcessStartInfo(logDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to open the diagnostics directory.");
            MessageDialog.Show(
                $"Der Diagnoseordner konnte nicht geöffnet werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private void RefreshPairingMenu()
    {
        pinItem.Text = FormatPinText(pairingService.GetCurrentPin());

        var pairedDevices = pairingService.GetPairedDevices();
        var connectedCount = pairedDevices.Count(device => connectionRegistry.IsConnected(device.Id));
        pairedDevicesItem.Text = connectedCount == 0
            ? $"Gekoppelte Geräte ({pairedDevices.Count})..."
            : $"Gekoppelte Geräte ({pairedDevices.Count}, {connectedCount} verbunden)...";
        pairedDevicesItem.Enabled = pairedDevices.Count > 0;

        // Nur verbundene Geraete koennen klingeln; die Android-App haelt die Verbindung auch im
        // Hintergrund, ein Browser nur, solange die Seite offen ist.
        ringItem.DropDownItems.Clear();
        foreach (var device in pairedDevices.Where(device => connectionRegistry.IsConnected(device.Id)))
        {
            var deviceItem = new ToolStripMenuItem(device.Name);
            deviceItem.Click += (_, _) => RingDevice(device);
            ringItem.DropDownItems.Add(deviceItem);
        }

        ringItem.Enabled = ringItem.DropDownItems.Count > 0;
    }

    internal void RingDevice(PairedDeviceInfo device)
    {
        if (!connectionRegistry.IsConnected(device.Id))
        {
            return;
        }

        connectionRegistry.Ring(device.Id);
        Notify(TrayNotification.Confirmations, "Gerät klingelt", $"\"{device.Name}\" klingelt, bis es dort gestoppt wird.");
    }

    internal void SetPermissions(IReadOnlyList<PairedDeviceInfo> devices, DevicePermissions permissions)
    {
        var failed = new List<string>();
        foreach (var device in devices)
        {
            if (device.Permissions == permissions)
            {
                continue;
            }

            if (!pairingService.SetPermissions(device.Id, permissions))
            {
                failed.Add(device.Name);
                continue;
            }

            // Die offene Verbindung hat das alte Recht; der Client verbindet sich gleich neu.
            connectionRegistry.CloseConnections(device.Id);
        }

        if (failed.Count > 0)
        {
            MessageDialog.Show(
                $"Nicht dauerhaft gespeichert: {string.Join(", ", failed)}\n\nBitte erneut versuchen.",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return;
        }

        Notify(TrayNotification.Confirmations, DevicePermissionsDialog.Describe(permissions), string.Join(", ", devices.Select(device => device.Name)));
    }

    internal void UnpairDevices(IReadOnlyList<PairedDeviceInfo> devices)
    {
        var removed = new List<string>();
        var failed = new List<string>();
        foreach (var selected in devices)
        {
            if (pairingService.RemoveDevice(selected.Id))
            {
                connectionRegistry.CloseConnections(selected.Id);
                removed.Add(selected.Name);
                continue;
            }

            logger.LogWarning("Failed to permanently unpair device {DeviceId}.", selected.Id);
            failed.Add(selected.Name);
        }

        if (removed.Count > 0)
        {
            Notify(
                TrayNotification.Confirmations,
                removed.Count == 1 ? "Gerät entkoppelt" : $"{removed.Count} Geräte entkoppelt",
                string.Join(", ", removed));
        }

        if (failed.Count > 0)
        {
            MessageDialog.Show(
                $"Nicht dauerhaft entkoppelt: {string.Join(", ", failed)}\n\nBitte erneut versuchen.",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void CopyPin()
    {
        try
        {
            var (pin, _) = pairingService.GetCurrentPin();
            Clipboard.SetText(pin);
            Notify(TrayNotification.Confirmations, "PIN kopiert", pin);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to copy the pairing PIN.");
            MessageDialog.Show(
                $"Die PIN konnte nicht kopiert werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    internal void RegeneratePin()
    {
        var pin = pairingService.RegeneratePin();
        pinItem.Text = FormatPinText(pin);
        Notify(TrayNotification.Confirmations, "Neue PIN erzeugt", pin.Pin);
    }

    // Eine Dauer fuer alle: Windows richtet sich seit Vista ohnehin nach den Systemeinstellungen.
    private void Notify(
        TrayNotification kind,
        string title,
        string text,
        ToolTipIcon icon = ToolTipIcon.Info,
        string? filePath = null)
    {
        if (IsNotificationEnabled(kind))
        {
            ShowBalloon(title, text, icon, filePath);
        }
    }

    // BalloonTipClicked sagt nicht, welche Sprechblase gemeint war - es gilt immer die letzte.
    private void ShowBalloon(string title, string text, ToolTipIcon icon, string? filePath = null)
    {
        balloonFilePath = filePath;
        notifyIcon.ShowBalloonTip(4000, title, text, icon);
    }

    internal bool IsNotificationEnabled(TrayNotification kind) => !disabledNotifications.Contains(kind.ToString());

    // Gibt wie ChangeStartWithWindows den Zustand zurueck, der jetzt gilt.
    internal bool ChangeNotification(TrayNotification kind, bool enabled)
    {
        StoreSetting(kind.ToString(), () =>
        {
            UserSettingsStore.SetNotificationEnabled(kind.ToString(), enabled);
            disabledNotifications = UserSettingsStore.GetDisabledNotifications();
        });
        return IsNotificationEnabled(kind);
    }

    internal bool ChangeDeviceFullscreen(bool enabled)
    {
        StoreSetting("DeviceFullscreen", () => UserSettingsStore.SetDeviceFullscreen(enabled));
        return UserSettingsStore.GetDeviceFullscreen();
    }

    internal bool ChangeAutomaticUpdates(bool enabled)
    {
        StoreSetting("AutomaticUpdates", () => UserSettingsStore.SetAutomaticUpdates(enabled));
        return UserSettingsStore.GetAutomaticUpdates();
    }

    private void StoreSetting(string name, Action store)
    {
        try
        {
            store();
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to store the setting {Name}.", name);
            MessageDialog.Show(
                $"Die Einstellung konnte nicht gespeichert werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static string FormatPinText((string Pin, DateTimeOffset ExpiresAtUtc) pin) =>
        $"PIN: {pin.Pin} (gültig bis {pin.ExpiresAtUtc.ToLocalTime():HH:mm})";

    // Gibt den tatsaechlichen Zustand zurueck, damit Menue und Fenster ihren Haken danach setzen.
    internal bool ChangeStartWithWindows(bool requestedState)
    {
        try
        {
            WindowsStartupService.SetEnabled(requestedState);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to change the Windows startup setting.");
            MessageDialog.Show(
                $"Die Autostart-Einstellung konnte nicht gespeichert werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }

        return startWithWindowsItem.Checked = WindowsStartupService.IsEnabled();
    }

    // Rueckgabe ist der Zustand, der jetzt gilt. Einrichten und Entfernen laufen in einem erhoehten
    // Prozess, Windows fragt dafuer einmal per UAC.
    internal bool ChangeSecureDesktop(bool requestedState)
    {
        var question = requestedState
            ? "Sperrbildschirm und UAC-Abfragen vom Handy bedienen?\n\n"
                + "Dafür richtet YFRemote einen Windows-Dienst mit SYSTEM-Rechten ein. Gekoppelte Geräte mit "
                + "Vollzugriff sehen dann auch den Sperrbildschirm und UAC-Abfragen und können sie bedienen - "
                + "also den PC entsperren und Programmen Adminrechte geben. Ebenso bedienen sie Fenster, die "
                + "als Administrator laufen (z. B. den Task-Manager).\n\n"
                + "Bitte beachten:\n"
                + "- Ein am Handy getipptes Windows-Passwort geht über das Netzwerk. Ohne HTTPS ist es im "
                + "WLAN nicht verschlüsselt.\n"
                + "- Schadsoftware, die schon unter deinem Benutzer läuft, könnte darüber ihre eigene "
                + "UAC-Abfrage bestätigen.\n\n"
                + "Der Dienst installiert außerdem Updates von YFRemote, ohne dass Windows jedes Mal nach "
                + "Adminrechten fragt.\n\n"
                + "Windows fragt gleich nach Adminrechten."
            : "Den Dienst für Sperrbildschirm und UAC-Abfragen entfernen?\n\nWindows fragt dann auch bei jedem "
                + "YFRemote-Update wieder nach Adminrechten - und gleich für das Entfernen.";
        if (MessageDialog.Show(question, "YFRemote", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return !requestedState;
        }

        if (!WindowsSecureDesktop.ChangeServiceElevated(requestedState))
        {
            logger.LogWarning("Changing the secure desktop service to {State} failed or was cancelled.", requestedState);
        }
        else
        {
            logger.LogInformation("Secure desktop service {State}.", requestedState ? "installed" : "removed");
        }

        return WindowsSecureDesktop.IsServiceInstalled();
    }

    // Wie ChangeStartWithWindows: Rueckgabe ist der Zustand, der jetzt gilt. Bei Erfolg startet
    // YFRemote neu, der Haken spielt dann keine Rolle mehr.
    internal bool ChangeHttps(bool requestedState)
    {
        httpsItem.Checked = !requestedState;
        if (!TryStoreHttps(requestedState))
        {
            return !requestedState;
        }

        httpsItem.Checked = requestedState;
        RestartApplication();
        return requestedState;
    }

    private bool TryStoreHttps(bool requestedState)
    {
        // Mit HTTPS bindet Kestrel die Ports selbst und braucht dafuer eine IP statt eines Namens.
        // Ohne diese Pruefung wuerde der Neustart im Startfehler enden.
        if (requestedState && !IPAddress.TryParse(serverOptions.Host, out _))
        {
            MessageDialog.Show(
                $"HTTPS braucht unter \"Server:Host\" eine IP-Adresse (zum Beispiel 0.0.0.0). "
                    + $"Eingetragen ist \"{serverOptions.Host}\".",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return false;
        }

        var question = requestedState
            ? $"HTTPS einschalten?\n\nYFRemote ist danach zusätzlich über Port {httpsOptions.Port} "
                + "erreichbar; Port "
                + $"{serverOptions.Port} bleibt bestehen. Der Browser zeigt dabei eine "
                + "Zertifikatswarnung, die sich wegklicken lässt; wer sie dauerhaft los sein will, "
                + "installiert einmalig das Zertifikat (\"Zertifikat installieren...\" im "
                + "YFRemote-Fenster).\n\n"
                + "Weil sich die Adresse der Seite ändert, müssen alle gekoppelten Geräte neu gekoppelt "
                + "werden.\n\nYFRemote startet dafür neu."
            : "HTTPS ausschalten?\n\nYFRemote ist danach nur noch über HTTP erreichbar. Weil sich die "
                + "Adresse der Seite ändert, müssen alle über HTTPS gekoppelten Geräte neu gekoppelt "
                + "werden.\n\nYFRemote startet dafür neu.";

        if (MessageDialog.Show(
                question,
                "YFRemote",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return false;
        }

        try
        {
            UserSettingsStore.SetHttpsEnabled(requestedState);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Failed to store the HTTPS setting.");
            MessageDialog.Show(
                $"Die HTTPS-Einstellung konnte nicht gespeichert werden.\n\n{exception.Message}",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            return false;
        }

        return true;
    }

    private void RestartApplication()
    {
        var executablePath = Environment.ProcessPath;

        if (executablePath is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo(executablePath)
                {
                    Arguments = Program.RestartWaitArgument,
                    UseShellExecute = true
                });

                ExitApplication();
                return;
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Failed to restart YFRemote after a settings change.");
            }
        }

        MessageDialog.Show(
            "Die Einstellung ist gespeichert. Beende YFRemote und starte es neu, damit sie wirksam wird.",
            "YFRemote",
            MessageBoxButtons.OK,
            MessageBoxIcon.Information);
    }

    private static void ShowUpdateError(string message, string details)
    {
        MessageDialog.Show(
            $"{message}\n\n{details}",
            "YFRemote-Update",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private static Icon LoadTrayIcon()
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "wwwroot", "favicon.ico");
        return File.Exists(iconPath)
            ? new Icon(iconPath)
            : (Icon)SystemIcons.Application.Clone();
    }

    internal void ExitApplication()
    {
        if (exiting)
        {
            return;
        }

        exiting = true;
        logger.LogInformation("Exit requested from the tray menu.");
        initialUpdateTimer.Stop();
        periodicUpdateTimer.Stop();
        automaticUpdateTimer.Stop();
        notifyIcon.Visible = false;
        ExitThread();
    }
}

// Arten der Tray-Meldungen, die sich im YFRemote-Fenster einzeln abschalten lassen. Der Name
// landet als Schluessel in settings.json und darf sich deshalb nicht mehr aendern.
internal enum TrayNotification
{
    Started,
    Update,
    FileReceived,
    FileSent,
    Clipboard,
    PcNotifications,
    ScreenView,
    ScreenAudio,
    ShutdownTimer,
    Confirmations,
    PhoneNotifications,
    UsbDevice
}
