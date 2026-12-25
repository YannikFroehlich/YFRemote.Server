using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.Tests.Integration;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class AutomationServiceTests
{
    private string directory = null!;
    private CountingPowerService power = null!;
    private ManualTimeProvider clock = null!;
    private AutomationService service = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        power = new CountingPowerService();
        clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        service = Create();
    }

    [TestCleanup]
    public void Cleanup()
    {
        service.Dispose();
        Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public async Task Time_RunsOnceOnTheChosenDays()
    {
        // Donnerstag, 24.12.2026.
        var day = new DateTime(2026, 12, 24);
        Save(new AutomationTrigger { Type = "time", Time = "08:00", Days = [4] });

        service.CheckTime(day.AddHours(7).AddMinutes(59).AddSeconds(59));
        service.CheckTime(day.AddHours(8).AddSeconds(1));
        service.CheckTime(day.AddHours(8).AddSeconds(3));
        await ExpectRunsAsync(1);

        service.CheckTime(day.AddDays(1).AddHours(8).AddSeconds(-1));
        service.CheckTime(day.AddDays(1).AddHours(8).AddSeconds(1));
        await ExpectRunsAsync(1);
    }

    [TestMethod]
    public async Task Time_MissedWhileAsleep_IsDropped()
    {
        var day = new DateTime(2026, 12, 24);
        Save(new AutomationTrigger { Type = "time", Time = "08:00", Days = [4] });

        service.CheckTime(day.AddHours(7));
        service.CheckTime(day.AddHours(9));

        await ExpectRunsAsync(0);
    }

    [TestMethod]
    public async Task Apps_RunOnStartAndEndButNotForWhatAlreadyRuns()
    {
        Save(new AutomationTrigger { Type = "appStarted", App = "Spotify.exe" });
        service.CheckApps(["spotify"]);
        service.CheckApps(["spotify"]);
        await ExpectRunsAsync(0);

        service.CheckApps([]);
        service.CheckApps(["spotify"]);
        await ExpectRunsAsync(1);

        Save(new AutomationTrigger { Type = "appEnded", App = "Spotify" });
        service.CheckApps([]);
        await ExpectRunsAsync(2);
    }

    [TestMethod]
    public async Task DeviceConnected_IgnoresOtherDevicesAndShortDropouts()
    {
        var device = Guid.NewGuid();
        Save(new AutomationTrigger { Type = "deviceConnected", DeviceId = device });

        service.OnDeviceConnected(Guid.NewGuid());
        await ExpectRunsAsync(0);
        service.OnDeviceConnected(device);
        await ExpectRunsAsync(1);

        service.OnDeviceDisconnected(device);
        clock.Advance(TimeSpan.FromSeconds(10));
        service.OnDeviceConnected(device);
        await ExpectRunsAsync(1);

        service.OnDeviceDisconnected(device);
        clock.Advance(TimeSpan.FromMinutes(5));
        service.OnDeviceConnected(device);
        await ExpectRunsAsync(2);
    }

    [TestMethod]
    public async Task DeviceConnected_IgnoresDevicesThatComeBackAfterARestart()
    {
        Save(new AutomationTrigger { Type = "deviceConnected" });

        service.AfterRestart();
        clock.Advance(TimeSpan.FromSeconds(10));
        service.OnDeviceConnected(Guid.NewGuid());
        await ExpectRunsAsync(0);

        clock.Advance(TimeSpan.FromMinutes(1));
        service.OnDeviceConnected(Guid.NewGuid());
        await ExpectRunsAsync(1);
    }

    [TestMethod]
    public async Task DeviceDisconnected_RunsOnceTheDeviceStaysAway()
    {
        var device = Guid.NewGuid();
        Save(new AutomationTrigger { Type = "deviceDisconnected", DeviceId = device });

        service.OnDeviceDisconnected(Guid.NewGuid());
        service.OnDeviceDisconnected(device);
        CheckDevicesFor(seconds: 60);
        service.OnDeviceConnected(device);
        CheckDevicesFor(seconds: 180);
        await ExpectRunsAsync(0);

        service.OnDeviceDisconnected(device);
        CheckDevicesFor(seconds: 180);
        await ExpectRunsAsync(1);
        CheckDevicesFor(seconds: 180);
        await ExpectRunsAsync(1);
    }

    [TestMethod]
    public async Task DeviceDisconnected_GivesDevicesTimeAfterThePcSlept()
    {
        Save(new AutomationTrigger { Type = "deviceDisconnected" });
        service.CheckDevices();
        service.OnDeviceDisconnected(Guid.NewGuid());

        clock.Advance(TimeSpan.FromHours(8));
        CheckDevicesFor(seconds: 60);
        await ExpectRunsAsync(0);

        CheckDevicesFor(seconds: 120);
        await ExpectRunsAsync(1);
    }

    [TestMethod]
    public async Task Disabled_DoesNotRunAndSurvivesARestart()
    {
        var automation = Save(new AutomationTrigger { Type = "deviceConnected" });
        Assert.IsTrue(service.SetEnabled(automation.Id, false));

        service.OnDeviceConnected(Guid.NewGuid());
        await ExpectRunsAsync(0);

        using var reloaded = Create();
        Assert.IsFalse(reloaded.List().Single().Enabled);
        Assert.IsTrue(reloaded.Remove(automation.Id));
        Assert.IsEmpty(reloaded.List());
    }

    [TestMethod]
    public void Validate_RejectsUnsafeAndIncompleteAutomations()
    {
        var valid = Automation(new AutomationTrigger { Type = "deviceConnected" });
        Assert.IsNull(AutomationService.Validate(valid));
        Assert.IsNull(AutomationService.Validate(valid with
        {
            Trigger = new AutomationTrigger { Type = "locked" },
            Steps = [new AutomationStep { Action = new RemoteActionRequest { Type = "notifyDevices", Text = "Gesperrt" } }]
        }));
        Assert.IsNotNull(AutomationService.Validate(valid with { Trigger = null }));
        Assert.IsNotNull(AutomationService.Validate(valid with { Steps = [] }));
        Assert.IsNotNull(AutomationService.Validate(valid with { Trigger = new AutomationTrigger { Type = "time", Time = "25:00", Days = [1] } }));
        Assert.IsNotNull(AutomationService.Validate(valid with
        {
            Steps = [new AutomationStep { Action = new RemoteActionRequest { Type = "shutdown" } }]
        }));
        Assert.IsNotNull(AutomationService.Validate(valid with
        {
            Trigger = new AutomationTrigger { Type = "unlocked" },
            Steps = [new AutomationStep { Action = new RemoteActionRequest { Type = "lock" } }]
        }));
    }

    private void CheckDevicesFor(int seconds)
    {
        for (var elapsed = 0; elapsed < seconds; elapsed += 10)
        {
            clock.Advance(TimeSpan.FromSeconds(10));
            service.CheckDevices();
        }
    }

    private AutomationService Create() => new(
        new PairingStorageOptions { DevicesFilePath = Path.Combine(directory, "devices.json") },
        new RemoteActionHandler(new FakeInputService(), new FakeInputService(), power, NullLogger<RemoteActionHandler>.Instance),
        new WebSocketConnectionRegistry(),
        clock,
        NullLogger<AutomationService>.Instance);

    private static Automation Automation(AutomationTrigger trigger) => new()
    {
        Id = Guid.NewGuid(),
        Name = "Test",
        Trigger = trigger,
        Steps = [new AutomationStep { Action = new RemoteActionRequest { Type = "displayOff" } }]
    };

    private Automation Save(AutomationTrigger trigger)
    {
        var automation = Automation(trigger);
        Assert.IsNull(service.Save(automation));
        return automation;
    }

    private async Task ExpectRunsAsync(int count)
    {
        for (var i = 0; i < 40 && power.DisplaysOff < count; i++)
        {
            await Task.Delay(25);
        }

        await Task.Delay(50);
        Assert.AreEqual(count, power.DisplaysOff);
    }

    private sealed class CountingPowerService : IPowerService
    {
        private int displaysOff;

        public int DisplaysOff => Volatile.Read(ref displaysOff);

        public void Shutdown() { }

        public void Restart() { }

        public void Sleep() { }

        public void Lock() { }

        public void TurnOffDisplay() => Interlocked.Increment(ref displaysOff);
    }
}
