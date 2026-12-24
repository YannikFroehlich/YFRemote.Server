using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.Tests.Integration;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class HeldKeysTests
{
    private readonly FakeInputService input = new();
    private readonly TimerTimeProvider time = new();
    private readonly RemoteActionHandler handler;

    public HeldKeysTests() => handler = CreateHandler(input);

    [TestMethod]
    public void Hold_PressesModifiersFirstAndReleasesInReverse()
    {
        using var session = new RemoteActionSession();

        Send(session, "keyDown", "a", "ctrl");
        Send(session, "keyUp", "a", "ctrl");

        AssertCalls("keyDown CTRL", "keyDown A", "keyUp A", "keyUp CTRL");
    }

    [TestMethod]
    public void RepeatedKeyDown_OnlyRenewsTheHold()
    {
        using var session = new RemoteActionSession();

        Send(session, "keyDown", "C");
        time.Advance(TimeSpan.FromSeconds(2));
        Send(session, "keyDown", "C");
        time.Advance(TimeSpan.FromSeconds(2));
        AssertCalls("keyDown C");

        Send(session, "keyUp", "C");
        Send(session, "keyUp", "C");
        AssertCalls("keyDown C", "keyUp C");
    }

    [TestMethod]
    public void MissingRenewal_ReleasesTheKeys()
    {
        using var session = new RemoteActionSession();

        Send(session, "keyDown", "C");
        time.Advance(HeldKeys.Lease);

        AssertCalls("keyDown C", "keyUp C");
    }

    [TestMethod]
    public void SharedModifier_StaysDownUntilTheLastHoldEnds()
    {
        using var phone = new RemoteActionSession();
        using var tablet = new RemoteActionSession();

        Send(phone, "keyDown", "CTRL", "A");
        Send(tablet, "keyDown", "CTRL", "B");
        Send(phone, "keyUp", "CTRL", "A");
        Send(tablet, "keyUp", "CTRL", "B");

        AssertCalls("keyDown CTRL", "keyDown A", "keyDown B", "keyUp A", "keyUp B", "keyUp CTRL");
    }

    [TestMethod]
    public void HotkeyDuringHold_LeavesTheHeldModifierDown()
    {
        using var session = new RemoteActionSession();

        Send(session, "keyDown", "SHIFT");
        Send(session, "hotkey", "SHIFT", "F1");
        Send(session, "hotkey", "SHIFT", "CTRL", "F2");

        AssertCalls("keyDown SHIFT", "key F1", "hotkey CTRL+F2");
    }

    [TestMethod]
    public void SessionEnd_ReleasesEverythingStillHeld()
    {
        var session = new RemoteActionSession();
        Send(session, "keyDown", "W");
        Send(session, "keyDown", "SHIFT", "C");

        session.Dispose();

        CollectionAssert.AreEquivalent(
            new[] { "keyUp W", "keyUp C", "keyUp SHIFT" },
            input.Calls.Where(call => call.StartsWith("keyUp", StringComparison.Ordinal)).ToArray());
    }

    [TestMethod]
    public void BlockedRelease_IsRetriedUntilItWorks()
    {
        var blocked = new BlockableInput();
        var blockedHandler = CreateHandler(blocked);
        using var session = new RemoteActionSession();
        blockedHandler.Handle(new RemoteActionRequest { Type = "keyDown", Keys = ["C"] }, session);

        blocked.Blocked = true;
        blockedHandler.Handle(new RemoteActionRequest { Type = "keyUp", Keys = ["C"] }, session);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsTrue(blocked.IsDown);

        blocked.Blocked = false;
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsFalse(blocked.IsDown);
        Assert.AreEqual(0, time.ActiveTimers);
    }

    [TestMethod]
    public void InvalidHolds_FailWithoutPressing()
    {
        using var session = new RemoteActionSession();

        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "keyDown", Keys = [] }, session).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "keyDown", Keys = ["A", "a"] }, session).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "keyDown", Keys = ["1", "2", "3", "4", "5"] }, session).Success);
        Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "keyDown", Keys = ["A"] }).Success);

        using var mediaOnly = new RemoteActionSession { Permissions = DevicePermissions.Media };
        Assert.AreEqual(
            RemoteActionHandler.NotAllowedError,
            handler.Handle(new RemoteActionRequest { Type = "keyDown", Keys = ["A"] }, mediaOnly).Error);
        AssertCalls();
    }

    private RemoteActionHandler CreateHandler(IInputService service) => new(
        service, input, new NoPower(), NullLogger<RemoteActionHandler>.Instance, timeProvider: time);

    private void Send(RemoteActionSession session, string type, params string[] keys)
    {
        var response = handler.Handle(new RemoteActionRequest { Type = type, Keys = keys }, session);
        Assert.IsTrue(response.Success, response.Error);
    }

    private void AssertCalls(params string[] expected) =>
        CollectionAssert.AreEqual(expected, input.Calls.ToArray(), string.Join(" | ", input.Calls));

    private sealed class BlockableInput : IInputService
    {
        public bool Blocked { get; set; }

        public bool IsDown { get; private set; }

        public void PressKey(string key) { }

        public void PressHotkey(IReadOnlyList<string> keys) { }

        public void TypeText(string text) { }

        public void KeyDown(string key) => IsDown = true;

        public void KeyUp(string key) => IsDown = Blocked ? throw new InputBlockedException() : false;
    }

    private sealed class NoPower : IPowerService
    {
        public void Shutdown() { }

        public void Restart() { }

        public void Sleep() { }

        public void Lock() { }

        public void TurnOffDisplay() { }
    }

    // Loest Timer beim Vorstellen der Uhr synchron aus.
    private sealed class TimerTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> timers = [];
        private TimeSpan now;

        public int ActiveTimers => timers.Count;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan duration)
        {
            now += duration;
            foreach (var timer in timers.Where(timer => timer.Due <= now).ToList())
            {
                timer.Fire();
            }
        }

        private sealed class ManualTimer(TimerTimeProvider owner, Action callback) : ITimer
        {
            private TimeSpan period;

            public TimeSpan Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan newPeriod)
            {
                Due = owner.now + dueTime;
                period = newPeriod;
                return true;
            }

            public void Fire()
            {
                Due = period == Timeout.InfiniteTimeSpan ? TimeSpan.MaxValue : owner.now + period;
                callback();
            }

            public void Dispose() => owner.timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
