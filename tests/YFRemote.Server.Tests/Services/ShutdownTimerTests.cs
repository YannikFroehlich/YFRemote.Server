using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class ShutdownTimerTests
{
    [TestMethod]
    public async Task Schedule_ShutsDownWhenDue()
    {
        var powerService = new CountingPowerService();
        using var shutdownTimer = new ShutdownTimer(powerService, NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
        string? changedBy = null;
        shutdownTimer.Changed += deviceName => changedBy = deviceName;

        shutdownTimer.Schedule(TimeSpan.FromMilliseconds(50), "Handy");

        Assert.AreEqual("Handy", changedBy);
        for (var i = 0; i < 100 && powerService.Shutdowns == 0; i++)
        {
            await Task.Delay(50);
        }

        Assert.AreEqual(1, powerService.Shutdowns);
        Assert.IsNull(shutdownTimer.DueAt);
        // Auch der Ablauf meldet sich, damit Tray und Geraete den Termin nicht weiter zeigen.
        Assert.IsNull(changedBy);
        Assert.IsNull(shutdownTimer.Status.RemainingSeconds);
    }

    [TestMethod]
    public async Task Schedule_Sleep_SleepsInsteadOfShuttingDown()
    {
        var powerService = new CountingPowerService();
        using var shutdownTimer = new ShutdownTimer(powerService, NullLogger<ShutdownTimer>.Instance, TimeProvider.System);

        shutdownTimer.Schedule(TimeSpan.FromMilliseconds(50), "Handy", TimerAction.Sleep);

        Assert.AreEqual("sleep", shutdownTimer.Status.Action);
        for (var i = 0; i < 100 && powerService.Sleeps == 0; i++)
        {
            await Task.Delay(50);
        }

        Assert.AreEqual(1, powerService.Sleeps);
        Assert.AreEqual(0, powerService.Shutdowns);
        Assert.IsNull(shutdownTimer.Status.Action);
    }

    [TestMethod]
    public async Task Reschedule_ReplacesEarlierTimer()
    {
        var powerService = new CountingPowerService();
        using var shutdownTimer = new ShutdownTimer(powerService, NullLogger<ShutdownTimer>.Instance, TimeProvider.System);

        shutdownTimer.Schedule(TimeSpan.FromMilliseconds(50), "Handy");
        shutdownTimer.Schedule(TimeSpan.FromMinutes(10), "Handy");
        await Task.Delay(300);

        Assert.AreEqual(0, powerService.Shutdowns);
        Assert.IsNotNull(shutdownTimer.DueAt);
    }

    [TestMethod]
    public async Task Cancel_PreventsShutdown()
    {
        var powerService = new CountingPowerService();
        using var shutdownTimer = new ShutdownTimer(powerService, NullLogger<ShutdownTimer>.Instance, TimeProvider.System);

        shutdownTimer.Schedule(TimeSpan.FromMilliseconds(100), "Handy");
        shutdownTimer.Cancel(deviceName: null);
        await Task.Delay(300);

        Assert.AreEqual(0, powerService.Shutdowns);
        Assert.IsNull(shutdownTimer.DueAt);
    }

    // Der PC schlaeft ueber den Termin hinweg: nach dem Aufwachen darf er nicht ausgehen.
    [TestMethod]
    public void Check_AfterSleepingThroughTheAppointment_DropsIt()
    {
        var powerService = new CountingPowerService();
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var shutdownTimer = new ShutdownTimer(powerService, NullLogger<ShutdownTimer>.Instance, clock);
        var changes = 0;
        shutdownTimer.Schedule(TimeSpan.FromMinutes(30), "Handy");
        shutdownTimer.Changed += _ => changes++;
        var dueAt = shutdownTimer.DueAt!.Value;

        clock.Advance(TimeSpan.FromMinutes(10));
        shutdownTimer.Check(dueAt);
        Assert.AreEqual(dueAt, shutdownTimer.DueAt);
        Assert.AreEqual(0, changes);

        clock.Advance(TimeSpan.FromHours(8));
        shutdownTimer.Check(dueAt);

        Assert.AreEqual(0, powerService.Shutdowns);
        Assert.IsNull(shutdownTimer.DueAt);
        Assert.AreEqual(1, changes);
    }

    [TestMethod]
    public void Check_WhenDue_ShutsDown()
    {
        var powerService = new CountingPowerService();
        var clock = new ManualTimeProvider(DateTimeOffset.UtcNow);
        using var shutdownTimer = new ShutdownTimer(powerService, NullLogger<ShutdownTimer>.Instance, clock);
        shutdownTimer.Schedule(TimeSpan.FromMinutes(30), "Handy");

        clock.Advance(TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(8));
        shutdownTimer.Check(shutdownTimer.DueAt!.Value);

        Assert.AreEqual(1, powerService.Shutdowns);
    }

    private sealed class CountingPowerService : IPowerService
    {
        private int shutdowns;

        private int sleeps;

        public int Shutdowns => Volatile.Read(ref shutdowns);

        public int Sleeps => Volatile.Read(ref sleeps);

        public void Shutdown() => Interlocked.Increment(ref shutdowns);

        public void Restart() { }

        public void Sleep() => Interlocked.Increment(ref sleeps);

        public void Lock() { }

        public void TurnOffDisplay() { }
    }
}
