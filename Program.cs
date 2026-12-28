using Microsoft.Extensions.Configuration.CommandLine;
using Microsoft.Extensions.Configuration.Json;
using System.Net;
#if WINDOWS
using Velopack;
#endif
using YFRemote.Server.Configuration;
using YFRemote.Server.Diagnostics;
using YFRemote.Server.Endpoints;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
#if WINDOWS
using YFRemote.Server.Tray;
using YFRemote.Server.Updates;
#endif
using YFRemote.Server.WebSockets;

namespace YFRemote.Server;

internal static class Program
{
    private const string SingleInstanceMutexName = "YFRemote.Server.SingleInstance";

    // Mit diesem Argument startet YFRemote sich nach einer Einstellungsaenderung selbst neu. Der
    // Nachfolger wartet dann auf das Einzelinstanz-Mutex, statt sofort "laeuft bereits" zu melden.
    internal const string RestartWaitArgument = "--wait-for-previous-instance";

    private static readonly TimeSpan RestartWaitTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BroadcastPollInterval = TimeSpan.FromSeconds(1);

    [STAThread]
    private static void Main(string[] args)
    {
#if WINDOWS
        RunWindows(args);
#else
        RunLinux(args);
#endif
    }

#if WINDOWS
    private static void RunWindows(string[] args)
    {
        VelopackApp.Build()
            // Wann ein geladenes Update installiert wird, entscheidet UpdateService. Sonst fragte Windows
            // nach einer abgelehnten Abfrage bei jedem Start wieder.
            .SetAutoApplyOnStartup(false)
            .OnAfterInstallFastCallback(_ => WindowsVirtualDisplayDriverInstaller.TryInstallBundledSilently())
            .OnBeforeUninstallFastCallback(_ =>
            {
                try
                {
                    WindowsStartupService.SetEnabled(false);
                    WindowsExplorerSendMenu.Unregister();
                    if (WindowsSecureDesktop.IsServiceInstalled())
                    {
                        WindowsSecureDesktop.Uninstall();
                    }
                }
                catch
                {
                    // Eine fehlgeschlagene Bereinigung darf die Deinstallation nicht blockieren.
                }
            })
            // Dienst und Helfer laufen aus "current", das Velopack beim Update ersetzt.
            .OnBeforeUpdateFastCallback(_ =>
            {
                if (WindowsSecureDesktop.IsServiceInstalled())
                {
                    WindowsSecureDesktop.Stop();
                }
            })
            .OnAfterUpdateFastCallback(_ =>
            {
                if (WindowsSecureDesktop.IsServiceInstalled())
                {
                    // Auch fuer Dienste, die eine aeltere Version eingerichtet hat.
                    WindowsSecureDesktop.Configure();
                    WindowsSecureDesktop.Start();
                }
            })
            .Run();

        // Dienst, Helfer und das Einrichten (erhoeht) laufen vor der Einzelinstanz-Sperre: sie sind
        // nicht das Tray-Programm.
        switch (args)
        {
            case [WindowsSecureDesktop.ServiceArgument, var sid]:
                System.ServiceProcess.ServiceBase.Run(new WindowsSecureDesktopService(sid));
                return;
            case [WindowsSecureDesktop.HelperArgument, var sid, var parent] when int.TryParse(parent, out var parentProcessId):
                WindowsSecureDesktopHelper.Run(sid, parentProcessId);
                return;
            case [WindowsSecureDesktop.StartAppArgument, var session, .. var appArguments] when uint.TryParse(session, out var sessionId):
                Environment.ExitCode = WindowsSecureDesktopService.StartApp(sessionId, appArguments);
                return;
            case [WindowsSecureDesktop.InstallArgument, var sid]:
                Environment.ExitCode = WindowsSecureDesktop.Install(sid);
                return;
            case [WindowsSecureDesktop.UninstallArgument]:
                Environment.ExitCode = WindowsSecureDesktop.Uninstall();
                return;
            case [WindowsVirtualDisplayDriverInstaller.ConfigureHighRefreshArgument]:
                Environment.ExitCode = WindowsVirtualDisplayDriverInstaller.ConfigureHighRefreshModesDirect();
                return;
        }

        using var singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var isFirstInstance);

        if (!isFirstInstance && args.Contains(RestartWaitArgument))
        {
            isFirstInstance = WaitForPreviousInstance(singleInstanceMutex);
        }

        var offerPath = WindowsExplorerSendMenu.GetOfferPath(args);
        var autostart = args.Contains(WindowsStartupService.AutostartArgument);
        var afterUpdate = args.Contains(WindowsStartupService.AfterUpdateArgument);
        if (!isFirstInstance)
        {
            if (WindowsExplorerSendMenu.TrySendToRunningInstance(offerPath ?? WindowsExplorerSendMenu.ShowWindowMessage))
            {
                return;
            }

            MessageBox.Show(
                "YFRemote läuft bereits im Infobereich der Taskleiste.",
                "YFRemote",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        ApplicationConfiguration.Initialize();

        WebApplication? app = null;
        UnhandledErrors? unhandledErrors = null;

        try
        {
            app = BuildApplication([.. WindowsExplorerSendMenu.WithoutOfferArgument(args)
                .Where(argument => argument is not (RestartWaitArgument
                    or WindowsStartupService.AutostartArgument or WindowsStartupService.AfterUpdateArgument))]);
            unhandledErrors = new UnhandledErrors(app.Logger);
            if (afterUpdate || args.Contains(RestartWaitArgument))
            {
                app.Services.GetRequiredService<AutomationService>().AfterRestart();
            }

            app.StartAsync().GetAwaiter().GetResult();
            app.Logger.LogInformation(
                "YFRemote.Server started successfully. Diagnostics directory: {LogDirectory}",
                DiagnosticPaths.LogDirectory);

            try
            {
                WindowsExplorerSendMenu.Register();
            }
            catch (Exception exception)
            {
                // Ohne Explorer-Eintrag laeuft alles andere weiter.
                app.Logger.LogWarning(exception, "Failed to register the Explorer send menu.");
            }

            try
            {
                WindowsStartupService.UpgradeCommand();
            }
            catch (Exception exception)
            {
                app.Logger.LogWarning(exception, "Failed to update the Windows startup entry.");
            }

            // Kein using: Application.Run gibt den Kontext beim Beenden selbst frei. Ein zweites
            // Dispose warf ObjectDisposedException aus offerPipeStop.Cancel() und landete als
            // "Startfehler" bei jedem Beenden, Neustart (HTTPS-Schalter) und Update.
            var trayContext = new TrayApplicationContext(app, afterUpdate);
            if (offerPath is not null)
            {
                trayContext.OfferPaths([offerPath]);
            }
            else if (!autostart)
            {
                trayContext.ShowMainWindow();
            }

            Application.Run(trayContext);
        }
        catch (Exception exception)
        {
            try
            {
                app?.Logger.LogCritical(exception, "YFRemote.Server failed to start.");
            }
            catch
            {
                // Der separate Startfehler-Fallback unten muss auch bei einem Loggerfehler laufen.
            }

            WriteStartupError(exception);
            MessageBox.Show(
                $"YFRemote konnte nicht gestartet werden.\n\n{exception.Message}{DescribeUserSettingsRecovery()}",
                "YFRemote - Startfehler",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
        finally
        {
            unhandledErrors?.Dispose();
            if (app is not null)
            {
                app.Logger.LogInformation("YFRemote.Server is stopping.");
                StopAndDisposeApplication(app);
            }
        }
    }
    // Der Vorgaenger gibt das Mutex erst beim Beenden frei. Ein vom Betriebssystem freigegebenes
    // Mutex kommt als AbandonedMutexException zurueck - der Besitz geht dabei trotzdem ueber.
    private static bool WaitForPreviousInstance(Mutex singleInstanceMutex)
    {
        try
        {
            return singleInstanceMutex.WaitOne(RestartWaitTimeout);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    // Eine im Infobereich umgeschaltete Einstellung kann den Start verhindern (zum Beispiel HTTPS
    // mit beschaedigter CA-Datei). Dann kommt man ohne diesen Hinweis nicht mehr an den Schalter.
    private static string DescribeUserSettingsRecovery()
    {
        var filePath = UserSettingsStore.FilePath;

        return File.Exists(filePath)
            ? $"\n\nFalls es an einer Einstellung aus dem Infobereich-Menü liegt: Lösche\n{filePath}\nund starte YFRemote erneut."
            : string.Empty;
    }
#else
    // Kein Tray, kein Velopack-Lifecycle, kein Mutex: ein fehlgeschlagenes Port-Binding sagt
    // bereits "es laeuft schon eine Instanz", ganz ohne separate Einzelinstanz-Pruefung.
    private static void RunLinux(string[] args)
    {
        if (args.Contains("--uinput-smoke-test"))
        {
            RunUinputSmokeTest();
            return;
        }

        WebApplication? app = null;

        try
        {
            app = BuildApplication(args);
            app.Logger.LogInformation(
                "YFRemote.Server started successfully. Diagnostics directory: {LogDirectory}",
                DiagnosticPaths.LogDirectory);

            // Kein Tray auf Linux, also kein Menue-Eintrag fuer die PIN: sie muss stattdessen
            // hier auf der Konsole des Servers erscheinen, sonst kann sich kein Geraet koppeln.
            var (pin, expiresAtUtc) = app.Services.GetRequiredService<PairingService>().GetCurrentPin();
            Console.WriteLine($"Pairing-PIN: {pin} (gueltig bis {expiresAtUtc:HH:mm:ss} UTC)");

            app.Run();
        }
        catch (Exception exception)
        {
            try
            {
                app?.Logger.LogCritical(exception, "YFRemote.Server failed to start.");
            }
            catch
            {
                // Der separate Startfehler-Fallback unten muss auch bei einem Loggerfehler laufen.
            }

            WriteStartupError(exception);
            Console.Error.WriteLine(
                $"YFRemote konnte nicht gestartet werden.{Environment.NewLine}{Environment.NewLine}{exception.Message}");
        }
    }

    // Manueller Diagnosemodus fuer den Stufe-2-Beweis aus AGENTS.md "Linux support": prueft den
    // echten uinput-Sendepfad isoliert, ganz ohne Pairing/WebSocket/HTTP. Tippt in das gerade
    // fokussierte Fenster und bewegt die Maus - vorher ein harmloses Textfeld fokussieren.
    // Aufruf: dotnet run -- --uinput-smoke-test  (oder die publizierte Binary mit demselben Flag).
    private static void RunUinputSmokeTest()
    {
        Console.WriteLine("uinput-Smoketest: lege virtuelles Tastatur- und Mausgeraet an...");

        try
        {
            using var sender = new LinuxInputSender();
            var inputService = new LinuxInputService(sender);
            var mouseService = new LinuxMouseService(sender);

            Console.WriteLine("In 3 Sekunden wird 'yfremote' in das fokussierte Fenster getippt - jetzt ein Textfeld fokussieren.");
            Thread.Sleep(3000);
            inputService.TypeText("yfremote");
            Console.WriteLine("TypeText gesendet.");

            Console.WriteLine("Bewege die Maus in einem Quadrat...");
            mouseService.MoveRelative(80, 0);
            Thread.Sleep(300);
            mouseService.MoveRelative(0, 80);
            Thread.Sleep(300);
            mouseService.MoveRelative(-80, 0);
            Thread.Sleep(300);
            mouseService.MoveRelative(0, -80);
            Console.WriteLine("Mausbewegung gesendet.");

            Console.WriteLine("Linksklick...");
            mouseService.ClickLeft();

            Console.WriteLine("Scrollen...");
            mouseService.Scroll(-3);

            Console.WriteLine();
            Console.WriteLine("Fertig. Ist 'yfremote' angekommen und hat sich die Maus sichtbar bewegt: uinput funktioniert.");
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"uinput-Smoketest fehlgeschlagen: {exception}");
            Environment.Exit(1);
        }
    }
#endif

    private static void WriteStartupError(Exception exception)
    {
        try
        {
            DiagnosticPaths.EnsureLogDirectory();
            File.AppendAllText(
                DiagnosticPaths.StartupErrorLogFilePath,
                $"[{DateTimeOffset.Now:O}] {exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Das Schreiben eines Diagnoseprotokolls darf den Startfehler nicht verdecken.
        }
    }

    // Reihenfolge der Quellen: Kommandozeile schlaegt die im Infobereich gespeicherte Einstellung,
    // diese wiederum Umgebungsvariablen und appsettings.json. Ein "dotnet run -- Https:Enabled=true"
    // bleibt damit auch dann wirksam, wenn der Schalter etwas anderes gespeichert hat.
    internal static void AddUserSettings(IConfigurationBuilder configuration, string filePath)
    {
        var directoryPath = Path.GetDirectoryName(filePath);

        if (!string.IsNullOrEmpty(directoryPath))
        {
            Directory.CreateDirectory(directoryPath);
        }

        var source = new JsonConfigurationSource
        {
            Path = filePath,
            Optional = true,
            ReloadOnChange = false
        };
        source.ResolveFileProvider();

        // Vor die letzte Kommandozeilen-Quelle: WebApplication.CreateBuilder legt bei Argumenten
        // schon in der Host-Konfiguration eine an. Vor der ersten landete die Datei unter
        // appsettings.json, und deren "Https:Enabled": false gewann, sobald Argumente kamen.
        var insertIndex = configuration.Sources.Count;

        for (var index = configuration.Sources.Count - 1; index >= 0; index--)
        {
            if (configuration.Sources[index] is CommandLineConfigurationSource)
            {
                insertIndex = index;
                break;
            }
        }

        configuration.Sources.Insert(insertIndex, source);
    }

    internal static WebApplication BuildApplication(
        string[] args,
        Action<IServiceCollection>? configureServices = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = AppContext.BaseDirectory,
            WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot")
        });

        // Ueberschreibbar, damit die Tests nicht die echte settings.json des Rechners lesen.
        AddUserSettings(
            builder.Configuration,
            builder.Configuration["UserSettings:FilePath"] ?? UserSettingsStore.FilePath);
        DiagnosticLogging.Configure(builder);

        var serverOptions = builder.Configuration
            .GetSection(ServerOptions.SectionName)
            .Get<ServerOptions>() ?? new ServerOptions();
        serverOptions.Validate();

        var httpsOptions = builder.Configuration
            .GetSection(HttpsOptions.SectionName)
            .Get<HttpsOptions>() ?? new HttpsOptions();
        httpsOptions.Validate();

        var fileTransferOptions = builder.Configuration
            .GetSection(FileTransferOptions.SectionName)
            .Get<FileTransferOptions>() ?? new FileTransferOptions();
        fileTransferOptions.Validate();

        var clipboardOptions = builder.Configuration
            .GetSection(ClipboardOptions.SectionName)
            .Get<ClipboardOptions>() ?? new ClipboardOptions();
        clipboardOptions.Validate();

        var inputOptions = builder.Configuration
            .GetSection(InputOptions.SectionName)
            .Get<InputOptions>() ?? new InputOptions();
        inputOptions.Validate();

        var systemStatsOptions = builder.Configuration
            .GetSection(SystemStatsOptions.SectionName)
            .Get<SystemStatsOptions>() ?? new SystemStatsOptions();
        systemStatsOptions.Validate();

        var voicemeeterOptions = builder.Configuration
            .GetSection(VoicemeeterOptions.SectionName)
            .Get<VoicemeeterOptions>() ?? new VoicemeeterOptions();
        voicemeeterOptions.Validate();

        var obsOptions = builder.Configuration
            .GetSection(ObsOptions.SectionName)
            .Get<ObsOptions>() ?? new ObsOptions();
        obsOptions.Validate();

        var homeAssistantOptions = builder.Configuration
            .GetSection(HomeAssistantOptions.SectionName)
            .Get<HomeAssistantOptions>() ?? new HomeAssistantOptions();

        if (httpsOptions.Enabled)
        {
            if (!IPAddress.TryParse(serverOptions.Host, out var bindAddress))
            {
                throw new InvalidOperationException(
                    "Server:Host must be an IP address (for example 0.0.0.0) when Https:Enabled is set.");
            }

            var certificateProvider = new ServerCertificateProvider(httpsOptions, TimeProvider.System);
            builder.Services.AddSingleton(certificateProvider);

            // UseUrls und eigene Kestrel-Endpunkte schliessen sich aus: sobald Listen aufgerufen
            // wird, ignoriert Kestrel UseUrls. Deshalb bindet dieser Zweig beide Ports selbst.
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.Listen(bindAddress, serverOptions.Port);
                kestrel.Listen(bindAddress, httpsOptions.Port, listenOptions =>
                    listenOptions.UseHttps(https =>
                        https.ServerCertificateSelector = (_, _) => certificateProvider.GetServerCertificate()));
            });
        }
        else
        {
            builder.WebHost.UseUrls(serverOptions.Url);
        }

        builder.Services.AddSingleton(serverOptions);
        builder.Services.AddSingleton(httpsOptions);
        builder.Services.AddSingleton(fileTransferOptions);
        builder.Services.AddSingleton<FileTransferService>();
        builder.Services.AddSingleton<IProcessService, ProcessService>();
        builder.Services.AddSingleton<SystemExtrasReader>();
        builder.Services.AddSingleton<FileOfferService>();
        builder.Services.AddSingleton(clipboardOptions);
        builder.Services.AddSingleton(inputOptions);
        builder.Services.AddSingleton(systemStatsOptions);
        builder.Services.AddSingleton<ClipboardReadNotifier>();
        builder.Services.AddSingleton<ScreenViewNotifier>();
#if WINDOWS
        builder.Services.AddSingleton<UpdateService>();
        builder.Services.AddSingleton<WindowsInputSender>();
        builder.Services.AddSingleton<IInputService, WindowsInputService>();
        builder.Services.AddSingleton<IMouseService, WindowsMouseService>();
        builder.Services.AddSingleton<ITouchService, WindowsTouchService>();
        builder.Services.AddSingleton<IPowerService, WindowsPowerService>();
        builder.Services.AddSingleton<IDisplayService, WindowsDisplayService>();
        builder.Services.AddSingleton<IAppLauncher, WindowsAppLauncher>();
        builder.Services.AddSingleton<IWindowService, WindowsWindowService>();
        builder.Services.AddSingleton<IBrightnessService, WindowsBrightnessService>();
        builder.Services.AddSingleton<IScreenCapture, WindowsScreenCapture>();
        builder.Services.AddSingleton<IVirtualDisplayService, WindowsVirtualDisplayService>();
        builder.Services.AddSingleton<IAudioCapture, WindowsAudioCapture>();
        builder.Services.AddSingleton<IMicrophoneOutput, WindowsMicrophoneOutput>();
        builder.Services.AddSingleton<IVirtualCamera, WindowsVirtualCamera>();
        builder.Services.AddSingleton<IClipboardService, WindowsClipboardService>();
        builder.Services.AddSingleton<IGamepadService, WindowsGamepadService>();
        builder.Services.AddSingleton(voicemeeterOptions);
        builder.Services.AddSingleton<WindowsVoicemeeter>();
        builder.Services.AddSingleton<IVoicemeeterService>(services =>
            services.GetRequiredService<WindowsVoicemeeter>());
        builder.Services.AddSingleton(services => new PollingBroadcaster<VoicemeeterMessage>(
            services.GetRequiredService<WindowsVoicemeeter>().ReadAsync,
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<VoicemeeterMessage>>>()));
        builder.Services.AddSingleton<WindowsMediaStatusReader>();
        builder.Services.AddSingleton<IVolumeService>(services =>
            services.GetRequiredService<WindowsMediaStatusReader>());
        builder.Services.AddSingleton<IMediaControl>(services =>
            services.GetRequiredService<WindowsMediaStatusReader>());
        builder.Services.AddSingleton<IAppVolumeService>(services =>
            services.GetRequiredService<WindowsMediaStatusReader>());
        builder.Services.AddSingleton(services => new PollingBroadcaster<MediaStatusMessage>(
            services.GetRequiredService<WindowsMediaStatusReader>().ReadAsync,
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<MediaStatusMessage>>>()));
        builder.Services.AddSingleton<WindowsSystemStatsReader>();
        builder.Services.AddSingleton(services => new PollingBroadcaster<SystemStatsMessage>(
            ReadWithPowerMode(
                services.GetRequiredService<SystemExtrasReader>().Wrap(
                    services.GetRequiredService<WindowsSystemStatsReader>().ReadAsync),
                services.GetRequiredService<IPowerService>(),
                services.GetRequiredService<IVolumeService>()),
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<SystemStatsMessage>>>()));
        builder.Services.AddSingleton<WindowsNotificationReader>();
        builder.Services.AddSingleton<IPcNotifications>(services => services.GetRequiredService<WindowsNotificationReader>());
        builder.Services.AddSingleton(services => new PollingBroadcaster<PcNotificationMessage?>(
            services.GetRequiredService<WindowsNotificationReader>().ReadNewestAsync,
            BroadcastPollInterval,
            announceCurrent: false,
            services.GetRequiredService<ILogger<PollingBroadcaster<PcNotificationMessage?>>>()));
        builder.Services.AddSingleton(services => new PollingBroadcaster<ForegroundAppMessage>(
            () => Task.FromResult(new ForegroundAppMessage(WindowsWindowService.ForegroundApp())),
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<ForegroundAppMessage>>>()));
        // Alle 50 ms: die Zeigerform soll mit dem Zeiger wechseln, und jede Abfrage haelt ihn aus
        // dem Bild (WindowsScreenCapture.ReadCursorShape).
        builder.Services.AddSingleton(services => new PollingBroadcaster<ScreenCursorMessage>(
            () => Task.FromResult(WindowsScreenCapture.ReadCursorShape()),
            TimeSpan.FromMilliseconds(50),
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<ScreenCursorMessage>>>()));
        builder.Services.AddSingleton<WindowsUsbBridgeService>();
        builder.Services.AddSingleton<IUsbBridgeState>(services => services.GetRequiredService<WindowsUsbBridgeService>());
        builder.Services.AddHostedService(services => services.GetRequiredService<WindowsUsbBridgeService>());
#else
        builder.Services.AddSingleton<LinuxInputSender>();
        builder.Services.AddSingleton<IInputService, LinuxInputService>();
        builder.Services.AddSingleton<IMouseService, LinuxMouseService>();
        builder.Services.AddSingleton<IPowerService, LinuxPowerService>();
        builder.Services.AddSingleton<IAppLauncher, LinuxAppLauncher>();
        builder.Services.AddSingleton<IClipboardService, LinuxClipboardService>();
        builder.Services.AddSingleton<IMicrophoneOutput, LinuxMicrophoneOutput>();
        builder.Services.AddSingleton<IGamepadService, LinuxGamepadService>();
        builder.Services.AddSingleton<LinuxMediaStatusReader>();
        builder.Services.AddSingleton<IVolumeService>(services =>
            services.GetRequiredService<LinuxMediaStatusReader>());
        builder.Services.AddSingleton<IMediaControl>(services =>
            services.GetRequiredService<LinuxMediaStatusReader>());
        builder.Services.AddSingleton<IAppVolumeService>(services =>
            services.GetRequiredService<LinuxMediaStatusReader>());
        builder.Services.AddSingleton(services => new PollingBroadcaster<MediaStatusMessage>(
            services.GetRequiredService<LinuxMediaStatusReader>().ReadAsync,
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<MediaStatusMessage>>>()));
        builder.Services.AddSingleton<LinuxSystemStatsReader>();
        builder.Services.AddSingleton(services => new PollingBroadcaster<SystemStatsMessage>(
            services.GetRequiredService<SystemExtrasReader>().Wrap(
                services.GetRequiredService<LinuxSystemStatsReader>().ReadAsync),
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<SystemStatsMessage>>>()));
#endif
        builder.Services.AddSingleton(services => new PollingBroadcaster<AppVolumesMessage>(
            services.GetRequiredService<IAppVolumeService>().ReadAppsAsync,
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<AppVolumesMessage>>>()));
        builder.Services.AddSingleton(services =>
        {
            var clipboardService = services.GetRequiredService<IClipboardService>();
            return new PollingBroadcaster<ClipboardMessage?>(
                ClipboardPoll.Create(clipboardService, clipboardOptions.MaxTextLength),
                // Ohne ChangeCount (Linux) startet jede Abfrage wl-paste/xclip; dort bleibt es bei 1 s.
                clipboardService.ChangeCount is null ? BroadcastPollInterval : ClipboardPoll.FastInterval,
                announceCurrent: false,
                services.GetRequiredService<ILogger<PollingBroadcaster<ClipboardMessage?>>>());
        });
        // OBS laeuft auf Windows und Linux gleich; obs-websocket ist plattformunabhaengig.
        builder.Services.AddSingleton(obsOptions);
        builder.Services.AddSingleton<IObsService, ObsService>();
        builder.Services.AddSingleton(services => new PollingBroadcaster<ObsMessage>(
            services.GetRequiredService<IObsService>().ReadAsync,
            BroadcastPollInterval,
            announceCurrent: true,
            services.GetRequiredService<ILogger<PollingBroadcaster<ObsMessage>>>()));
        builder.Services.AddSingleton(homeAssistantOptions);
        builder.Services.AddSingleton(new HomeAssistantService(homeAssistantOptions));
        builder.Services.AddSingleton<ShutdownTimer>();
        builder.Services.AddSingleton<RemoteActionHandler>();
        builder.Services.AddSingleton<YFRemoteWebSocketHandler>();
        builder.Services.AddSingleton<PhoneReplies>();
        builder.Services.AddSingleton(TimeProvider.System);
        var pairingStorageOptions = builder.Configuration
            .GetSection(PairingStorageOptions.SectionName)
            .Get<PairingStorageOptions>() ?? new PairingStorageOptions();
        builder.Services.AddSingleton(new WebSocketConnectionRegistry(Path.Combine(
            Path.GetDirectoryName(Path.GetFullPath(pairingStorageOptions.DevicesFilePath))!,
            "history.json")));
        builder.Services.AddSingleton(pairingStorageOptions);
        builder.Services.AddSingleton<LayoutStore>();
        builder.Services.AddSingleton<PairingService>();
        builder.Services.AddHostedService<NetworkDiscoveryResponder>();
        builder.Services.AddSingleton<AutomationService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<AutomationService>());
        builder.Services.AddSingleton<WatchService>();
        builder.Services.AddHostedService(services => services.GetRequiredService<WatchService>());

        configureServices?.Invoke(builder.Services);

        var app = builder.Build();

        app.UseDefaultFiles();
        app.UseStaticFiles();
        app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(30),
            // Ohne Zeitlimit faellt ein weggebrochenes WLAN erst nach Minuten auf - so lange bliebe
            // etwa eine beim Ziehen gedrueckte Maustaste gedrueckt.
            KeepAliveTimeout = TimeSpan.FromSeconds(30)
        });

        var gamepadService = app.Services.GetService<IGamepadService>();
        var virtualDisplayService = app.Services.GetService<IVirtualDisplayService>();
        var voicemeeterService = app.Services.GetService<IVoicemeeterService>();
        var obsService = app.Services.GetService<IObsService>();
        var screenSupported = app.Services.GetService<IScreenCapture>() is not null;
        var audioSupported = app.Services.GetService<IAudioCapture>() is not null;
        var microphoneSupported = app.Services.GetService<IMicrophoneOutput>() is not null;
        var cameraSupported = app.Services.GetService<IVirtualCamera>() is not null;
        var touchSupported = app.Services.GetService<ITouchService>() is not null;
        app.MapGet("/health", () =>
        {
            var adapter = NetworkAddressService.GetDeviceAdapter();
            var lanAddresses = NetworkAddressService.GetWiredLanIpv4Addresses()
                .Select(address => address.ToString())
                .ToArray();
            return new HealthResponse(
                "ok",
                "YFRemote.Server",
                OperatingSystem.IsWindows() ? "windows" : "linux",
                gamepadService?.IsAvailable ?? false,
                adapter.MacAddress,
                adapter.Wireless,
                voicemeeterService?.IsInstalled ?? false,
                Environment.MachineName,
                screenSupported,
                audioSupported,
                touchSupported,
                httpsOptions.Enabled ? httpsOptions.Port : null,
                obsService?.IsInstalled ?? false,
                virtualDisplayService is not null,
                virtualDisplayService?.IsDriverInstalled ?? false,
                lanAddresses.Length > 0 ? lanAddresses : null,
                microphoneSupported,
                cameraSupported,
                homeAssistantOptions.IsConfigured);
        });

        if (httpsOptions.Enabled)
        {
            // Bewusst ohne Origin- und Pairing-Pruefung und auch ueber HTTP erreichbar: das
            // Zertifikat muss installierbar sein, bevor dem Server vertraut wird. Ausgeliefert
            // wird nur der oeffentliche Teil der CA, nicht ihr Schluessel.
            app.MapGet("/ca.crt", (ServerCertificateProvider provider) => Results.File(
                provider.ExportAuthorityCertificate(),
                "application/x-x509-ca-cert",
                "YFRemote-CA.crt"));
            app.MapGet("/ca.mobileconfig", (ServerCertificateProvider provider) => Results.File(
                AppleConfigurationProfile.Create(provider.ExportAuthorityCertificate()),
                AppleConfigurationProfile.ContentType,
                "YFRemote.mobileconfig"));
        }

        app.MapWebSocketEndpoint();
        app.MapPairingEndpoints();
        app.MapFileEndpoints();
        app.MapClipboardEndpoints();
        app.MapLayoutEndpoints();
        app.MapAutomationEndpoints();
        app.MapWatchEndpoints();
        app.MapMediaEndpoints();
        app.MapLaunchEndpoints();
        app.MapHomeAssistantEndpoints();
        app.MapWindowEndpoints();
        app.MapScreenEndpoints();
        app.MapMicrophoneEndpoints();
        app.MapCameraEndpoints();
        app.MapVirtualDisplayEndpoints();
#if WINDOWS
        app.MapUpdateEndpoints();
#endif

        var indexPath = Path.Combine(app.Environment.WebRootPath, "index.html");
        if (File.Exists(indexPath))
        {
            app.MapFallbackToFile("index.html");
        }

        app.Logger.LogInformation("YFRemote.Server starting on {Url}", serverOptions.Url);

        return app;
    }

#if WINDOWS
    // Energiemodus, Anzeigemodus und Mikrofon kommen mit den Systemwerten, so zeigt der Tab "PC"
    // sie ohne eigene Abfrage.
    private static Func<Task<SystemStatsMessage>> ReadWithPowerMode(
        Func<Task<SystemStatsMessage>> read,
        IPowerService powerService,
        IVolumeService volumeService) =>
        async () => await read() with
        {
            PowerMode = powerService.PowerMode,
            DisplayMode = powerService.DisplayMode,
            MicMuted = volumeService.MicMuted,
        };

    private static void StopAndDisposeApplication(WebApplication app)
    {
        try
        {
            app.StopAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        }
        finally
        {
            app.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
#endif
}
