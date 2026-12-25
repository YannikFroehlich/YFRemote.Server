using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.WebSockets;

[TestClass]
public sealed class WebSocketConnectionRegistryTests
{
    [TestMethod]
    public void CloseConnections_CancelsAllRegisteredConnectionsForTheDevice()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        using var firstConnection = new CancellationTokenSource();
        using var secondConnection = new CancellationTokenSource();
        using var firstRegistration = registry.Register(deviceId, firstConnection);
        using var secondRegistration = registry.Register(deviceId, secondConnection);

        registry.CloseConnections(deviceId);

        Assert.IsTrue(firstConnection.IsCancellationRequested);
        Assert.IsTrue(secondConnection.IsCancellationRequested);
    }

    [TestMethod]
    public void InUse_IgnoresBackgroundConnections()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        using var connection = new CancellationTokenSource();
        using var background = registry.Register(deviceId, connection, background: true);
        Assert.IsFalse(registry.InUse);

        using (registry.Register(deviceId, connection))
        {
            Assert.IsTrue(registry.InUse);
        }

        Assert.IsFalse(registry.InUse);
        Assert.IsTrue(registry.IsConnected(deviceId));
    }

    [TestMethod]
    public void CloseConnections_DoesNotAffectOtherDevices()
    {
        var registry = new WebSocketConnectionRegistry();
        var closedDeviceId = Guid.NewGuid();
        var otherDeviceId = Guid.NewGuid();
        using var closedConnection = new CancellationTokenSource();
        using var otherConnection = new CancellationTokenSource();
        using var closedRegistration = registry.Register(closedDeviceId, closedConnection);
        using var otherRegistration = registry.Register(otherDeviceId, otherConnection);

        registry.CloseConnections(closedDeviceId);

        Assert.IsTrue(closedConnection.IsCancellationRequested);
        Assert.IsFalse(otherConnection.IsCancellationRequested);
    }

    [TestMethod]
    public void CloseConnections_ForUnknownDevice_DoesNothing()
    {
        var registry = new WebSocketConnectionRegistry();

        registry.CloseConnections(Guid.NewGuid());
    }

    [TestMethod]
    public void DisposingRegistration_StopsTrackingTheConnection()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        using var connection = new CancellationTokenSource();
        var registration = registry.Register(deviceId, connection);

        registration.Dispose();
        registry.CloseConnections(deviceId);

        Assert.IsFalse(connection.IsCancellationRequested);
    }

    [TestMethod]
    public void ConnectedDevices_FollowRegistrationsAndRaiseChanged()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        var changes = 0;
        registry.ConnectionsChanged += () => changes++;
        using var firstConnection = new CancellationTokenSource();
        using var secondConnection = new CancellationTokenSource();

        var first = registry.Register(deviceId, firstConnection);
        var second = registry.Register(deviceId, secondConnection);
        Assert.IsTrue(registry.IsConnected(deviceId));
        Assert.AreEqual(1, registry.ConnectedDeviceCount);

        first.Dispose();
        Assert.IsTrue(registry.IsConnected(deviceId));

        second.Dispose();
        Assert.IsFalse(registry.IsConnected(deviceId));
        Assert.AreEqual(0, registry.ConnectedDeviceCount);
        Assert.AreEqual(4, changes);
    }

    [TestMethod]
    public void CloseConnections_IgnoresAlreadyDisposedConnections()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        var disposedConnection = new CancellationTokenSource();
        using var registration = registry.Register(deviceId, disposedConnection);
        disposedConnection.Dispose();

        registry.CloseConnections(deviceId);
    }

    [TestMethod]
    public void RecordActivity_KeepsTheNewestEntriesPerDevice()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 9, 18, 0, 0, TimeSpan.Zero);

        for (var i = 0; i <= WebSocketConnectionRegistry.MaxActivitiesPerDevice; i++)
        {
            registry.RecordActivity(
                deviceId,
                new DeviceActivity(start.AddMinutes(i), start.AddMinutes(i + 1), DevicePermissions.Media));
        }

        var activities = registry.GetActivity(deviceId);
        Assert.HasCount(WebSocketConnectionRegistry.MaxActivitiesPerDevice, activities);
        Assert.AreEqual(start.AddMinutes(WebSocketConnectionRegistry.MaxActivitiesPerDevice), activities[0].ConnectedAtUtc);
        Assert.AreEqual(start.AddMinutes(1), activities[^1].ConnectedAtUtc);
        Assert.IsEmpty(registry.GetActivity(Guid.NewGuid()));
    }

    [TestMethod]
    public void Activity_SurvivesARestartAndForgetsDevicesThatAreGone()
    {
        var directory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        var filePath = Path.Combine(directory, "history.json");
        var kept = Guid.NewGuid();
        var gone = Guid.NewGuid();
        var start = new DateTimeOffset(2026, 12, 9, 18, 0, 0, TimeSpan.Zero);
        try
        {
            var registry = new WebSocketConnectionRegistry(filePath);
            registry.RecordActivity(kept, new DeviceActivity(start, start.AddHours(1), DevicePermissions.Media | DevicePermissions.Input));
            registry.RecordActivity(gone, new DeviceActivity(start, start.AddHours(2), DevicePermissions.None));

            var restarted = new WebSocketConnectionRegistry(filePath);
            restarted.KeepActivityOf([kept]);

            Assert.AreEqual(
                new DeviceActivity(start, start.AddHours(1), DevicePermissions.Media | DevicePermissions.Input),
                restarted.GetActivity(kept).Single());
            Assert.IsEmpty(restarted.GetActivity(gone));
            Assert.IsEmpty(new WebSocketConnectionRegistry(filePath).GetActivity(gone));

            File.WriteAllText(filePath, "{kaputt");
            Assert.IsEmpty(new WebSocketConnectionRegistry(filePath).GetActivity(kept));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
