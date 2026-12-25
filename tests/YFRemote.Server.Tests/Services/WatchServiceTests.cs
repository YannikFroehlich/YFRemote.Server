using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WatchServiceTests
{
    private static readonly Guid Device = Guid.NewGuid();
    private readonly ManualTimeProvider time = new(new DateTimeOffset(2026, 12, 25, 12, 0, 0, TimeSpan.Zero));
    private readonly WebSocketConnectionRegistry connections = new();
    private readonly List<string> messages = [];
    private WatchService service = null!;

    [TestInitialize]
    public void Create()
    {
        service = new WatchService(
            connections,
            new PollingBroadcaster<SystemStatsMessage>(
                () => Task.FromResult(Stats()), Timeout.InfiniteTimeSpan, announceCurrent: true, NullLogger.Instance),
            time,
            NullLogger<WatchService>.Instance);
        connections.PushRequested += (device, message) =>
        {
            Assert.AreEqual(Device, device);
            messages.Add(((PcNotificationMessage)message).Text);
        };
    }

    [TestMethod]
    public void Download_ReportsOnceAfterTheRateStayedLow()
    {
        using var connection = Connect();
        Assert.IsNull(service.Add(Device, Watch("download", limit: 5000)));

        Check(TimeSpan.FromSeconds(60), Stats(down: 100));
        Assert.IsEmpty(messages, "nothing was loading yet");

        Check(TimeSpan.FromSeconds(4), Stats(down: 90_000));
        Check(TimeSpan.FromSeconds(10), Stats(down: 100));
        Check(TimeSpan.FromSeconds(4), Stats(down: 90_000));
        Check(TimeSpan.FromSeconds(18), Stats(down: 100));
        Assert.IsEmpty(messages, "a short pause is not the end");

        Check(TimeSpan.FromSeconds(30), Stats(down: 100));

        CollectionAssert.AreEqual(new[] { "fertig" }, messages);
        Assert.IsFalse(service.HasWatches);
    }

    [TestMethod]
    public void Download_SleepingPc_DoesNotCountAsQuiet()
    {
        using var connection = Connect();
        service.Add(Device, Watch("download", limit: 5000));
        Check(TimeSpan.FromSeconds(4), Stats(down: 90_000));
        Check(TimeSpan.FromSeconds(4), Stats(down: 100));

        time.Advance(TimeSpan.FromHours(1));
        service.Check(Stats(down: 100));

        Assert.IsEmpty(messages);
    }

    [TestMethod]
    [DataRow("cpuTemperature")]
    [DataRow("gpuTemperature")]
    public void Temperature_IgnoresASpikeAndMissingValues(string type)
    {
        using var connection = Connect();
        service.Add(Device, Watch(type, limit: 85));

        Check(TimeSpan.FromSeconds(4), Stats(temperature: 90));
        Check(TimeSpan.FromSeconds(4), Stats());
        Check(TimeSpan.FromSeconds(4), Stats(temperature: 90));
        Assert.IsEmpty(messages);

        Check(TimeSpan.FromSeconds(8), Stats(temperature: 85));

        Assert.HasCount(1, messages);
    }

    [TestMethod]
    public void Process_ReportsItsEndAndWaitsForTheDevice()
    {
        using var process = Process.Start(new ProcessStartInfo("dotnet", "--info")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false
        })!;
        var watch = Watch("process") with { ProcessId = process.Id, Name = process.ProcessName };
        Assert.IsNull(service.Add(Device, watch));
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        service.Check(null);
        Assert.IsEmpty(messages, "the device is offline");
        Assert.IsTrue(service.HasWatches);

        using var connection = Connect();
        service.Check(null);
        service.Check(null);

        Assert.HasCount(1, messages);
    }

    [TestMethod]
    public void Process_StillRunningOrUnknown()
    {
        using var connection = Connect();
        using var own = Process.GetCurrentProcess();

        Assert.IsNull(service.Add(Device, Watch("process") with { ProcessId = own.Id, Name = own.ProcessName }));
        Assert.IsNotNull(service.Add(Device, Watch("process") with { ProcessId = own.Id, Name = "anderes" }));
        service.Check(null);

        Assert.IsEmpty(messages);
        Assert.HasCount(1, service.List(Device));
    }

    [TestMethod]
    public void Devices_SeeAndRemoveOnlyTheirOwn()
    {
        var watch = Watch("download", limit: 5000);
        service.Add(Device, watch);

        Assert.IsEmpty(service.List(Guid.NewGuid()));
        Assert.IsFalse(service.Remove(Guid.NewGuid(), watch.Id));
        Assert.IsTrue(service.Remove(Device, watch.Id));
        Assert.IsFalse(service.HasWatches);
    }

    [TestMethod]
    public void Add_RejectsInvalidWatchesAndTooMany()
    {
        Assert.IsNotNull(service.Add(Device, Watch("download")));
        Assert.IsNotNull(service.Add(Device, Watch("cpuTemperature", limit: 5)));
        Assert.IsNotNull(service.Add(Device, Watch("process")));
        Assert.IsNotNull(service.Add(Device, Watch("explode", limit: 50)));
        Assert.IsNotNull(service.Add(Device, Watch("download", limit: 5) with { Text = " " }));

        for (var i = 0; i < WatchService.MaxWatchesPerDevice; i++)
        {
            Assert.IsNull(service.Add(Device, Watch("download", limit: 5)));
        }

        Assert.IsNotNull(service.Add(Device, Watch("download", limit: 5)));
    }

    // Prueft alle zwei Sekunden, wie der Dienst.
    private void Check(TimeSpan duration, SystemStatsMessage stats)
    {
        for (var passed = TimeSpan.Zero; passed < duration; passed += TimeSpan.FromSeconds(2))
        {
            time.Advance(TimeSpan.FromSeconds(2));
            service.Check(stats);
        }
    }

    private IDisposable Connect() => connections.Register(Device, new CancellationTokenSource(), background: true);

    private static PcWatch Watch(string type, int? limit = null) =>
        new() { Id = Guid.NewGuid(), Type = type, Limit = limit, Text = "fertig" };

    private static SystemStatsMessage Stats(int? down = null, int? temperature = null) =>
        new(1, temperature, 1, temperature, 1, 2, NetDownKbps: down);
}
