using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

// Zeitgesteuerte und ausgeloeste Makros. Laeuft am PC, auch ohne verbundenes Geraet; gespeichert in
// automations.json neben devices.json.
public sealed class AutomationService(
    PairingStorageOptions options,
    RemoteActionHandler actions,
    WebSocketConnectionRegistry connections,
    TimeProvider timeProvider,
    ILogger<AutomationService> logger) : BackgroundService
{
    internal const int MaxAutomations = 50;
    internal const int MaxSteps = 20;
    private const int MaxNameLength = 60;
    private const int MaxAppLength = 100;
    private const int MaxDelayMs = 5000;

    // ponytail: Abfrage statt Prozess-Ereignissen (die brauchen Adminrechte); ein Programm, das kuerzer
    // laeuft, wird uebersehen.
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    // Wie beim Zeitgeber: ein verschlafener Termin wird nicht nachgeholt.
    private static readonly TimeSpan MissedAfter = TimeSpan.FromSeconds(30);

    // Ein WLAN-Aussetzer ist kein neues Verbinden.
    private static readonly TimeSpan ReconnectGrace = TimeSpan.FromMinutes(1);

    // Erst dann gilt ein Geraet als getrennt: die Android-App sucht einen PC, der gerade aufgewacht ist, nur
    // alle 60 Sekunden.
    private static readonly TimeSpan GoneAfter = TimeSpan.FromMinutes(2);

    // Dieselben Schritte wie im Button-Editor des Clients (normalizeRemoteAction). Herunterfahren und
    // Neustart fehlen absichtlich: niemand koennte rueckfragen.
    private static readonly HashSet<string> AllowedActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "key", "hotkey", "text", "mouseClick", "voicemeeterParameter", "appVolume", "launch", "obsScene",
        "obsStream", "obsVirtualCam", "obsRecord", "obsReplay", "obsMute", "lock", "displayOff",
        "audioOutput", "displayMode", "powerMode", "brightness", "micMute", "notifyDevices",
        "homeAssistant",
    };

    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly string filePath = Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(options.DevicesFilePath))!,
        "automations.json");
    private readonly Lock gate = new();
    // Zwei Makros zugleich mischten ihre Tasten.
    private readonly SemaphoreSlim runLock = new(1, 1);
    private readonly Dictionary<Guid, DateTimeOffset> disconnectedAt = [];
    private readonly Dictionary<Guid, DateTimeOffset> missingSince = [];
    private readonly Dictionary<Guid, (DateTimeOffset At, string? Error)> lastRuns = [];
    private readonly Dictionary<int, (string Process, string? Description)> knownProcesses = [];
    private DateTimeOffset restartedAt = DateTimeOffset.MinValue;
    private DateTimeOffset lastDeviceCheck = DateTimeOffset.MinValue;
    private IReadOnlyList<Automation>? automations;
    private HashSet<string>? runningApps;
    private DateTime? lastTimeCheck;

    public bool IsRunning => runLock.CurrentCount == 0;

    // Nach einem Update oder einer neuen Einstellung verbinden sich alle Geraete neu. Das ist wie ein
    // WLAN-Aussetzer kein "Gerät verbunden".
    public void AfterRestart() => restartedAt = timeProvider.GetUtcNow();

    public IReadOnlyList<Automation> List()
    {
        lock (gate)
        {
            return automations ??= Load();
        }
    }

    public (DateTimeOffset At, string? Error)? LastRun(Guid id)
    {
        lock (gate)
        {
            return lastRuns.TryGetValue(id, out var run) ? run : null;
        }
    }

    // Fehlertext fuer den Client oder null, wenn gespeichert.
    public string? Save(Automation automation)
    {
        if (Validate(automation) is { } error)
        {
            return error;
        }

        lock (gate)
        {
            var current = List();
            var known = current.Any(entry => entry.Id == automation.Id);
            if (!known && current.Count >= MaxAutomations)
            {
                return $"At most {MaxAutomations} automations are possible.";
            }

            Write(known
                ? [.. current.Select(entry => entry.Id == automation.Id ? automation : entry)]
                : [.. current, automation]);
        }

        return null;
    }

    public bool SetEnabled(Guid id, bool enabled)
    {
        lock (gate)
        {
            if (List().FirstOrDefault(entry => entry.Id == id) is not { } automation)
            {
                return false;
            }

            Write([.. List().Select(entry => entry.Id == id ? automation with { Enabled = enabled } : entry)]);
            return true;
        }
    }

    public bool Remove(Guid id)
    {
        lock (gate)
        {
            if (!List().Any(entry => entry.Id == id))
            {
                return false;
            }

            Write([.. List().Where(entry => entry.Id != id)]);
            lastRuns.Remove(id);
            return true;
        }
    }

    // Erst schreiben, dann uebernehmen: schlaegt das Schreiben fehl, gilt weiter der alte Stand.
    private void Write(IReadOnlyList<Automation> updated)
    {
        UserSettingsStore.WriteAtomically(filePath, JsonSerializer.SerializeToUtf8Bytes(updated, JsonOptions));
        automations = updated;
    }

    private IReadOnlyList<Automation> Load()
    {
        try
        {
            return File.Exists(filePath)
                ? [.. (JsonSerializer.Deserialize<List<Automation>>(File.ReadAllBytes(filePath), JsonOptions) ?? [])
                    .Where(automation => Validate(automation) is null)]
                : [];
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Automations could not be read.");
            return [];
        }
    }

    internal static string? Validate(Automation? automation)
    {
        if (automation is null || automation.Id == Guid.Empty)
        {
            return "Automation requires id.";
        }

        if (string.IsNullOrWhiteSpace(automation.Name) || automation.Name.Length > MaxNameLength)
        {
            return $"Automation requires name with at most {MaxNameLength} characters.";
        }

        if (automation.Steps is not { Count: > 0 and <= MaxSteps } steps
            || steps.Any(step => step?.Action?.Type is not { } type
                || !AllowedActions.Contains(type)
                || step.DelayMs is < 0 or > MaxDelayMs))
        {
            return $"Automation requires 1-{MaxSteps} supported steps.";
        }

        var trigger = automation.Trigger;
        return trigger?.Type switch
        {
            "time" when TryParseTime(trigger.Time, out _)
                && trigger.Days is { Count: > 0 and <= 7 } days && days.All(day => day is >= 0 and <= 6) => null,
            "appStarted" or "appEnded" when !string.IsNullOrWhiteSpace(trigger.App) && trigger.App.Length <= MaxAppLength => null,
            "deviceConnected" or "deviceDisconnected" or "locked" => null,
            // Entsperren und sofort wieder sperren: man kaeme nicht mehr an den PC.
            "unlocked" => steps.Any(step => step.Action!.Type!.Equals("lock", StringComparison.OrdinalIgnoreCase))
                ? "An automation on unlock must not lock the PC."
                : null,
            _ => "Automation requires a valid trigger.",
        };
    }

    private static bool TryParseTime(string? time, out TimeOnly parsed) =>
        TimeOnly.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        connections.DeviceConnected += OnDeviceConnected;
        connections.DeviceDisconnected += OnDeviceDisconnected;
#if WINDOWS
        Microsoft.Win32.SystemEvents.SessionSwitch += OnSessionSwitch;
#endif
        try
        {
            using var timer = new PeriodicTimer(PollInterval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    CheckTime(timeProvider.GetLocalNow().DateTime);
                    CheckApps();
                    CheckDevices();
                }
                catch (Exception exception)
                {
                    // Eine Ausnahme hier beendete sonst den ganzen Server (BackgroundService).
                    logger.LogError(exception, "Checking the automations failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            connections.DeviceConnected -= OnDeviceConnected;
            connections.DeviceDisconnected -= OnDeviceDisconnected;
#if WINDOWS
            // Statisches Ereignis: ohne Abmelden bliebe der Dienst (auch in Tests) fuer immer am Leben.
            Microsoft.Win32.SystemEvents.SessionSwitch -= OnSessionSwitch;
#endif
        }
    }

    internal void CheckTime(DateTime now)
    {
        var previous = lastTimeCheck ?? now;
        lastTimeCheck = now;
        Fire(trigger =>
            trigger.Type == "time"
            && trigger.Days!.Contains((int)now.DayOfWeek)
            && TryParseTime(trigger.Time, out var time)
            && now.Date + time.ToTimeSpan() is var due
            && previous < due && due <= now && now - due < MissedAfter);
    }

    private void CheckApps()
    {
        if (!List().Any(automation => automation.Enabled && automation.Trigger!.Type is "appStarted" or "appEnded"))
        {
            // Beim naechsten Einschalten zaehlt erst wieder, was danach startet.
            runningApps = null;
            knownProcesses.Clear();
            return;
        }

        CheckApps(ReadRunningApps());
    }

    internal void CheckApps(HashSet<string> current)
    {
        var previous = runningApps;
        runningApps = current;
        if (previous is null)
        {
            return;
        }

        Fire(trigger => trigger.Type switch
        {
            "appStarted" => current.Contains(AppKey(trigger.App!)) && !previous.Contains(AppKey(trigger.App!)),
            "appEnded" => previous.Contains(AppKey(trigger.App!)) && !current.Contains(AppKey(trigger.App!)),
            _ => false,
        });
    }

    internal static string AppKey(string app)
    {
        var name = app.Trim();
        return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();
    }

    // Prozessname und Dateibeschreibung ("Code" und "Visual Studio Code"), weil die Fensterliste die
    // Beschreibung zeigt. Die liest ein Prozess nur einmal, sie ist teuer.
    private HashSet<string> ReadRunningApps()
    {
        var names = new HashSet<string>();
        var alive = new HashSet<int>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    alive.Add(process.Id);
                    if (!knownProcesses.TryGetValue(process.Id, out var known) || known.Process != process.ProcessName)
                    {
                        known = (process.ProcessName, ReadDescription(process));
                        knownProcesses[process.Id] = known;
                    }

                    names.Add(AppKey(known.Process));
                    if (known.Description is { } description)
                    {
                        names.Add(AppKey(description));
                    }
                }
                catch (InvalidOperationException)
                {
                    // Gerade beendet.
                }
            }
        }

        foreach (var id in knownProcesses.Keys.Where(id => !alive.Contains(id)).ToList())
        {
            knownProcesses.Remove(id);
        }

        return names;
    }

    private static string? ReadDescription(Process process)
    {
        try
        {
            return process.MainModule?.FileVersionInfo.FileDescription is { Length: > 0 } description
                ? description
                : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or IOException)
        {
            return null;
        }
    }

    internal void OnDeviceConnected(Guid deviceId)
    {
        lock (gate)
        {
            missingSince.Remove(deviceId);
            if (timeProvider.GetUtcNow() - disconnectedAt.GetValueOrDefault(deviceId, restartedAt) < ReconnectGrace)
            {
                return;
            }
        }

        Fire(trigger => trigger.Type == "deviceConnected" && (trigger.DeviceId is not { } id || id == deviceId));
    }

    internal void OnDeviceDisconnected(Guid deviceId)
    {
        lock (gate)
        {
            disconnectedAt[deviceId] = missingSince[deviceId] = timeProvider.GetUtcNow();
        }
    }

    internal void CheckDevices()
    {
        List<Guid> gone;
        lock (gate)
        {
            var now = timeProvider.GetUtcNow();
            if (now - lastDeviceCheck > MissedAfter)
            {
                // Der PC hat geschlafen: jetzt beginnt die Wartezeit von vorn.
                foreach (var deviceId in missingSince.Keys.ToList())
                {
                    missingSince[deviceId] = now;
                }
            }

            lastDeviceCheck = now;
            gone = [.. missingSince.Where(entry => now - entry.Value >= GoneAfter).Select(entry => entry.Key)];
            gone.ForEach(deviceId => missingSince.Remove(deviceId));
        }

        foreach (var deviceId in gone)
        {
            Fire(trigger => trigger.Type == "deviceDisconnected" && (trigger.DeviceId is not { } id || id == deviceId));
        }
    }

#if WINDOWS
    private void OnSessionSwitch(object sender, Microsoft.Win32.SessionSwitchEventArgs e)
    {
        var type = e.Reason switch
        {
            Microsoft.Win32.SessionSwitchReason.SessionLock => "locked",
            Microsoft.Win32.SessionSwitchReason.SessionUnlock => "unlocked",
            _ => null
        };
        if (type is not null)
        {
            Fire(trigger => trigger.Type == type);
        }
    }
#endif

    private void Fire(Func<AutomationTrigger, bool> matches)
    {
        foreach (var automation in List().Where(entry => entry.Enabled && matches(entry.Trigger!)))
        {
            _ = Task.Run(() => RunAsync(automation));
        }
    }

    internal async Task RunAsync(Automation automation)
    {
        string? error = null;
        await runLock.WaitAsync();
        try
        {
            foreach (var step in automation.Steps!)
            {
                if (step.DelayMs > 0)
                {
                    await Task.Delay(step.DelayMs);
                }

                // Inzwischen ausgeschaltet oder geloescht: der Rest laeuft nicht mehr.
                if (!List().Any(entry => entry.Id == automation.Id && entry.Enabled))
                {
                    return;
                }

                var response = actions.Handle(step.Action);
                if (!response.Success)
                {
                    error = response.Error ?? "Action failed.";
                    break;
                }
            }
        }
        finally
        {
            runLock.Release();
        }

        lock (gate)
        {
            lastRuns[automation.Id] = (timeProvider.GetLocalNow(), error);
        }

        // Nur Kennung und Ausloeser: der Name ist vom Nutzer getippter Text.
        logger.LogInformation(
            "Automation {Id} ({Trigger}) {Result}.",
            automation.Id,
            automation.Trigger!.Type,
            error is null ? "finished" : "stopped: " + error);
    }
}
