using System.Diagnostics;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

// Meldet einem Geraet einmal, dass am PC etwas fertig ist: ein Prozess endet, der Durchsatz faellt nach einem
// Download wieder ab, oder CPU/GPU werden zu heiss. Die Meldung ist dieselbe wie bei "notifyDevices", die die
// Android-App auch im Hintergrund zeigt.
// ponytail: nur im Speicher; nach einem Neustart des PCs gibt es die ueberwachten Prozesse ohnehin nicht mehr.
public sealed class WatchService(
    WebSocketConnectionRegistry connections,
    PollingBroadcaster<SystemStatsMessage> systemStats,
    TimeProvider timeProvider,
    ILogger<WatchService> logger) : BackgroundService
{
    internal const int MaxWatchesPerDevice = 10;
    private const int MaxNameLength = 260;
    private const int MaxTextLength = 500;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    // Eine kurze Pause zwischen zwei Dateien ist noch kein Ende, eine einzelne Spitze noch keine Hitze.
    private static readonly TimeSpan DownloadQuietFor = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan HotFor = TimeSpan.FromSeconds(6);

    // Der PC hat geschlafen: was davor gemessen wurde, zaehlt nicht mehr.
    private static readonly TimeSpan PausedAfter = TimeSpan.FromSeconds(15);

    private readonly Lock gate = new();
    private readonly List<Entry> entries = [];
    private IDisposable? statsSubscription;
    private volatile SystemStatsMessage? stats;
    private DateTimeOffset lastCheck = DateTimeOffset.MinValue;

    // Ein Update startet YFRemote neu und vergaesse sie.
    public bool HasWatches
    {
        get
        {
            lock (gate)
            {
                return entries.Count > 0;
            }
        }
    }

    public IReadOnlyList<PcWatch> List(Guid deviceId)
    {
        lock (gate)
        {
            return [.. entries.Where(entry => entry.DeviceId == deviceId && !entry.Done).Select(entry => entry.Watch)];
        }
    }

    // Fehlertext fuer den Client oder null, wenn uebernommen.
    public string? Add(Guid deviceId, PcWatch watch)
    {
        if (Validate(watch) is { } error)
        {
            return error;
        }

        lock (gate)
        {
            if (entries.Any(entry => entry.Watch.Id == watch.Id))
            {
                return "This watch already exists.";
            }

            if (entries.Count(entry => entry.DeviceId == deviceId) >= MaxWatchesPerDevice)
            {
                return $"At most {MaxWatchesPerDevice} watches are possible.";
            }

            if (watch.Type == "process" && !IsRunning(watch.ProcessId!.Value, watch.Name!))
            {
                return "This process is not running.";
            }

            entries.Add(new Entry(deviceId, watch));
            UpdateSubscription();
            return null;
        }
    }

    public bool Remove(Guid deviceId, Guid id)
    {
        lock (gate)
        {
            var removed = entries.RemoveAll(entry => entry.DeviceId == deviceId && entry.Watch.Id == id) > 0;
            UpdateSubscription();
            return removed;
        }
    }

    internal static string? Validate(PcWatch watch)
    {
        if (watch.Id == Guid.Empty)
        {
            return "Watch requires id.";
        }

        if (string.IsNullOrWhiteSpace(watch.Text) || watch.Text.Length > MaxTextLength)
        {
            return $"Watch requires text with 1-{MaxTextLength} characters.";
        }

        return watch.Type switch
        {
            "process" when watch.ProcessId > 0 && watch.Name is { Length: > 0 and <= MaxNameLength } => null,
            "download" when watch.Limit is >= 1 and <= 10_000_000 => null,
            "cpuTemperature" or "gpuTemperature" when watch.Limit is >= 30 and <= 120 => null,
            _ => "Watch requires a valid condition.",
        };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(PollInterval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    Check(stats);
                }
                catch (Exception exception)
                {
                    // Eine Ausnahme hier beendete sonst den ganzen Server (BackgroundService).
                    logger.LogError(exception, "Checking the watches failed.");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            lock (gate)
            {
                entries.Clear();
                UpdateSubscription();
            }
        }
    }

    internal void Check(SystemStatsMessage? current)
    {
        List<Entry> due;
        lock (gate)
        {
            var now = timeProvider.GetUtcNow();
            var paused = now - lastCheck > PausedAfter;
            lastCheck = now;
            foreach (var entry in entries.Where(entry => !entry.Done))
            {
                if (paused)
                {
                    entry.HoldsSince = null;
                }

                entry.Done = IsDone(entry, current, now);
            }

            // Schlaeft das Handy gerade, wartet die Meldung auf seine naechste Verbindung.
            due = [.. entries.Where(entry => entry.Done && connections.IsConnected(entry.DeviceId))];
            entries.RemoveAll(due.Contains);
            UpdateSubscription();
        }

        foreach (var entry in due)
        {
            connections.Push(entry.DeviceId, new PcNotificationMessage(0, "YFRemote", string.Empty, entry.Watch.Text!.Trim()));
        }
    }

    private static bool IsDone(Entry entry, SystemStatsMessage? stats, DateTimeOffset now)
    {
        var watch = entry.Watch;
        switch (watch.Type)
        {
            case "process":
                return !IsRunning(watch.ProcessId!.Value, watch.Name!);
            case "download":
                // Erst muss ueberhaupt etwas laden, sonst waere jede ruhige Leitung sofort "fertig".
                entry.Started |= stats?.NetDownKbps >= watch.Limit;
                return entry.Started && Holds(entry, stats?.NetDownKbps < watch.Limit, now, DownloadQuietFor);
            case "cpuTemperature":
                return Holds(entry, stats?.CpuTemperature >= watch.Limit, now, HotFor);
            default:
                return Holds(entry, stats?.GpuTemperature >= watch.Limit, now, HotFor);
        }
    }

    private static bool Holds(Entry entry, bool condition, DateTimeOffset now, TimeSpan duration)
    {
        if (!condition)
        {
            entry.HoldsSince = null;
            return false;
        }

        entry.HoldsSince ??= now;
        return now - entry.HoldsSince >= duration;
    }

    // Der Name muss noch stimmen: das System vergibt die Nummer eines beendeten Prozesses neu.
    private static bool IsRunning(int id, string name)
    {
        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName == name;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    // Messwerte liest der PC nur, solange sie jemand braucht. Der Aufrufer haelt gate.
    private void UpdateSubscription()
    {
        var needed = entries.Any(entry => !entry.Done && entry.Watch.Type != "process");
        if (needed)
        {
            statsSubscription ??= systemStats.Subscribe(message => stats = message);
        }
        else if (statsSubscription is not null)
        {
            statsSubscription.Dispose();
            statsSubscription = null;
            stats = null;
        }
    }

    private sealed class Entry(Guid deviceId, PcWatch watch)
    {
        public Guid DeviceId { get; } = deviceId;
        public PcWatch Watch { get; } = watch;
        public bool Started { get; set; }
        public DateTimeOffset? HoldsSince { get; set; }
        public bool Done { get; set; }
    }
}
