using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class PairingServiceTests
{
    private static readonly DateTimeOffset InitialTime = new(2026, 8, 23, 12, 0, 0, TimeSpan.Zero);

    private string testDirectory = null!;
    private string devicesFilePath = null!;
    private ManualTimeProvider timeProvider = null!;

    [TestInitialize]
    public void Initialize()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests");
        testDirectory = Path.Combine(testRoot, Guid.NewGuid().ToString("N"));
        devicesFilePath = Path.Combine(testDirectory, "devices.json");
        timeProvider = new ManualTimeProvider(InitialTime);
        Directory.CreateDirectory(testDirectory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (!Directory.Exists(testDirectory))
        {
            return;
        }

        var testRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests"))
            + Path.DirectorySeparatorChar;
        var resolvedTestDirectory = Path.GetFullPath(testDirectory) + Path.DirectorySeparatorChar;
        if (!resolvedTestDirectory.StartsWith(testRoot, StringComparison.OrdinalIgnoreCase))
        {
            Assert.Fail($"Unsicheres Testverzeichnis: {resolvedTestDirectory}");
        }

        Directory.Delete(testDirectory, recursive: true);
    }

    [TestMethod]
    public void TryPair_PersistsHashedTokenAndRotatesPinAfterSuccessfulWrite()
    {
        var service = CreateService();
        var originalPin = service.GetCurrentPin();
        timeProvider.Advance(TimeSpan.FromMinutes(1));

        var response = Pair(service, originalPin.Pin, "  Testgerät  ");

        Assert.IsTrue(response.Success, response.Error);
        Assert.IsNotNull(response.Token);
        Assert.IsTrue(File.Exists(devicesFilePath));
        Assert.IsFalse(File.ReadAllText(devicesFilePath).Contains(response.Token, StringComparison.Ordinal));

        var rotatedPin = service.GetCurrentPin();
        Assert.IsGreaterThan(originalPin.ExpiresAtUtc, rotatedPin.ExpiresAtUtc);
        Assert.IsEmpty(Directory.GetFiles(testDirectory, "*.tmp"));

        var reloadedService = CreateService();
        Assert.IsTrue(reloadedService.IsValidToken(response.Token));
        Assert.HasCount(1, reloadedService.GetPairedDevices());
        Assert.AreEqual("Testgerät", reloadedService.GetPairedDevices()[0].Name);
    }

    [TestMethod]
    public void SetPermissions_IsPersistedAndReportedWithTheToken()
    {
        var service = CreateService();
        var response = Pair(service, service.GetCurrentPin().Pin, "Telefon");
        Assert.IsTrue(response.Success, response.Error);
        var deviceId = service.GetPairedDevices()[0].Id;
        Assert.AreEqual(DevicePermissions.All, service.GetPairedDevices()[0].Permissions);

        Assert.IsTrue(service.SetPermissions(deviceId, DevicePermissions.Media));
        Assert.IsFalse(service.SetPermissions(Guid.NewGuid(), DevicePermissions.Media));

        var reloadedService = CreateService();
        Assert.AreEqual(DevicePermissions.Media, reloadedService.GetPairedDevices()[0].Permissions);
        Assert.IsTrue(reloadedService.TryValidateToken(response.Token, out _, out var permissions));
        Assert.AreEqual(DevicePermissions.Media, permissions);
    }

    [TestMethod]
    public void PairViaUsb_StartsWithoutAccessAndIsCapped()
    {
        var service = CreateService();
        var waiting = new List<string>();
        service.UsbDeviceWaiting += waiting.Add;

        for (var i = 0; i < PairingService.MaxWaitingUsbDevices; i++)
        {
            Assert.IsTrue(service.PairViaUsb($"Handy {i}", "127.0.0.1").Success);
        }

        Assert.IsFalse(service.PairViaUsb("Zu viel", "127.0.0.1").Success);
        Assert.HasCount(PairingService.MaxWaitingUsbDevices, waiting);

        // Neu geladen immer noch ohne Zugriff; eine aeltere Version saehe hoechstens "Nur Medien".
        Assert.Contains("\"MediaOnly\": true", File.ReadAllText(devicesFilePath));
        var reloaded = CreateService();
        var devices = reloaded.GetPairedDevices();
        Assert.IsTrue(devices.All(device => device.ViaUsb && device.Permissions == DevicePermissions.None));

        // Ein freigegebenes Geraet wartet nicht mehr und macht Platz fuer das naechste.
        Assert.IsTrue(reloaded.SetPermissions(devices[0].Id, DevicePermissions.Input | DevicePermissions.Screen));
        Assert.IsTrue(reloaded.PairViaUsb("Naechstes", "127.0.0.1").Success);
        reloaded.SetConnectionType(devices[0].Id, viaUsb: false);
        var changed = CreateService().GetPairedDevices().Single(device => device.Id == devices[0].Id);
        Assert.AreEqual(DevicePermissions.Input | DevicePermissions.Screen, changed.Permissions);
        Assert.IsFalse(changed.ViaUsb);
    }

    [TestMethod]
    [DataRow(false, DevicePermissions.All)]
    [DataRow(true, DevicePermissions.Media)]
    public void DevicesFile_FromOlderVersion_KeepsItsAccess(bool mediaOnly, DevicePermissions expected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(devicesFilePath)!);
        var now = timeProvider.GetUtcNow();
        File.WriteAllText(devicesFilePath, System.Text.Json.JsonSerializer.Serialize(new
        {
            Devices = new[] { new { Id = Guid.NewGuid(), Name = "Alt", TokenHash = "x", PairedAtUtc = now, LastSeenUtc = now, MediaOnly = mediaOnly } }
        }));

        Assert.AreEqual(expected, CreateService().GetPairedDevices().Single().Permissions);
    }

    [TestMethod]
    public void Devices_ExpireAfterNinetyDaysWithoutConnection()
    {
        var service = CreateService();
        var stale = Pair(service, service.GetCurrentPin().Pin, "Altes Handy");
        var active = Pair(service, service.GetCurrentPin().Pin, "Tablet");
        Assert.IsTrue(stale.Success && active.Success);

        timeProvider.Advance(TimeSpan.FromDays(89));
        Assert.IsTrue(service.IsValidToken(active.Token));
        timeProvider.Advance(TimeSpan.FromDays(1));

        Assert.IsFalse(service.IsValidToken(stale.Token));
        Assert.IsTrue(service.IsValidToken(active.Token));
        Assert.AreEqual("Tablet", CreateService().GetPairedDevices().Single().Name);
    }

    [TestMethod]
    public void Devices_DoNotExpireWhileConnected_AndCountFromDisconnect()
    {
        var registry = new WebSocketConnectionRegistry();
        var service = CreateService(connections: registry);
        var paired = Pair(service, service.GetCurrentPin().Pin, "Wandtablet");
        Assert.IsTrue(paired.Success, paired.Error);
        var deviceId = service.GetPairedDevices().Single().Id;

        using (var connection = new CancellationTokenSource())
        using (registry.Register(deviceId, connection))
        {
            timeProvider.Advance(TimeSpan.FromDays(120));
            Assert.AreEqual(1, service.GetPairedDevices().Count);
        }

        service.MarkSeen(deviceId);
        timeProvider.Advance(TimeSpan.FromDays(89));
        Assert.IsTrue(service.IsValidToken(paired.Token));
    }

    [TestMethod]
    public void TryPair_WhenWriteFails_RollsBackDeviceAndKeepsPinUsable()
    {
        var pathBlockingDirectory = Path.Combine(testDirectory, "blocker");
        File.WriteAllText(pathBlockingDirectory, "not a directory");
        var blockedDevicesFilePath = Path.Combine(pathBlockingDirectory, "devices.json");
        var service = CreateService(blockedDevicesFilePath);
        var originalPin = service.GetCurrentPin();

        var failedResponse = Pair(service, originalPin.Pin, "Nicht gespeichert");

        Assert.IsFalse(failedResponse.Success);
        Assert.IsNotNull(failedResponse.Error);
        StringAssert.Contains(failedResponse.Error, "dauerhaft gespeichert");
        Assert.IsEmpty(service.GetPairedDevices());
        Assert.AreEqual(originalPin, service.GetCurrentPin());

        File.Delete(pathBlockingDirectory);
        var retryResponse = Pair(service, originalPin.Pin, "Gespeichert");

        Assert.IsTrue(retryResponse.Success, retryResponse.Error);
        Assert.HasCount(1, service.GetPairedDevices());
    }

    // Simuliert den Schreibfehlschlag ueber eine exklusive FileShare.None-Sperre: Windows
    // erzwingt diese Sperre (ein zweiter Handle auf denselben Pfad scheitert), POSIX/Linux
    // File-Locking ist nur "advisory" - File.Replace (rename()) prueft dort keine fremden
    // offenen Handles und schreibt einfach durch, der Test-Fehlschlag tritt also nicht ein.
    // Der eigentliche Rollback-Pfad (TryPersistDevices faengt jede Exception ab) ist derselbe
    // Code wie in TryPair_WhenWriteFails_RollsBackDeviceAndKeepsPinUsable, die plattform-
    // uebergreifend mit einer blockierenden Datei statt eines Verzeichnisses laeuft.
#if WINDOWS
    [TestMethod]
    public void RemoveDevice_WhenWriteFails_RollsBackAndCanBeRetried()
    {
        var service = CreateService();
        var pairResponse = Pair(service, service.GetCurrentPin().Pin, "Telefon");
        Assert.IsTrue(pairResponse.Success, pairResponse.Error);
        var deviceId = service.GetPairedDevices()[0].Id;

        bool firstRemovalResult;
        using (File.Open(devicesFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            firstRemovalResult = service.RemoveDevice(deviceId);
        }

        Assert.IsFalse(firstRemovalResult);
        Assert.HasCount(1, service.GetPairedDevices());
        Assert.IsTrue(service.RemoveDevice(deviceId));
        Assert.IsEmpty(service.GetPairedDevices());
        Assert.IsEmpty(CreateService().GetPairedDevices());
    }
#endif

    [TestMethod]
    public void RemoveDeviceByToken_RemovesOnlyTheMatchingPersistedDevice()
    {
        var service = CreateService();
        var first = Pair(service, service.GetCurrentPin().Pin, "Telefon");
        var second = Pair(service, service.GetCurrentPin().Pin, "Tablet");
        Assert.IsTrue(first.Success, first.Error);
        Assert.IsTrue(second.Success, second.Error);
        Assert.IsNotNull(first.Token);
        Assert.IsNotNull(second.Token);
        var expectedDeviceId = service.GetPairedDevices().Single(device => device.Name == "Telefon").Id;

        var result = service.RemoveDeviceByToken(first.Token, out var removedDeviceId);

        Assert.AreEqual(PairingRemovalResult.Removed, result);
        Assert.AreEqual(expectedDeviceId, removedDeviceId);
        Assert.IsFalse(service.IsValidToken(first.Token));
        Assert.IsTrue(service.IsValidToken(second.Token));
        Assert.HasCount(1, CreateService().GetPairedDevices());
    }

    [TestMethod]
    public void RemoveDevice_RotatesPin()
    {
        var service = CreateService();
        var pairResponse = Pair(service, service.GetCurrentPin().Pin, "Telefon");
        Assert.IsTrue(pairResponse.Success, pairResponse.Error);
        var pinBeforeRemoval = service.GetCurrentPin().Pin;

        Assert.IsTrue(service.RemoveDevice(service.GetPairedDevices()[0].Id));

        Assert.AreNotEqual(pinBeforeRemoval, service.GetCurrentPin().Pin);
    }

    [TestMethod]
    public void RemoveDeviceByToken_WithUnknownToken_DoesNotChangeStoredDevices()
    {
        var service = CreateService();
        var pairResponse = Pair(service, service.GetCurrentPin().Pin, "Telefon");
        Assert.IsTrue(pairResponse.Success, pairResponse.Error);

        var result = service.RemoveDeviceByToken("unknown-token", out var removedDeviceId);

        Assert.AreEqual(PairingRemovalResult.NotFound, result);
        Assert.AreEqual(Guid.Empty, removedDeviceId);
        Assert.HasCount(1, service.GetPairedDevices());
        Assert.HasCount(1, CreateService().GetPairedDevices());
    }

    // Gleiche Einschraenkung wie RemoveDevice_WhenWriteFails_RollsBackAndCanBeRetried oben.
#if WINDOWS
    [TestMethod]
    public void RemoveDeviceByToken_WhenWriteFails_KeepsTheTokenValidForRetry()
    {
        var service = CreateService();
        var pairResponse = Pair(service, service.GetCurrentPin().Pin, "Telefon");
        Assert.IsTrue(pairResponse.Success, pairResponse.Error);
        Assert.IsNotNull(pairResponse.Token);

        var expectedDeviceId = service.GetPairedDevices()[0].Id;

        PairingRemovalResult firstResult;
        Guid firstDeviceId;
        using (File.Open(devicesFilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            firstResult = service.RemoveDeviceByToken(pairResponse.Token, out firstDeviceId);
        }

        Assert.AreEqual(PairingRemovalResult.PersistenceFailed, firstResult);
        Assert.AreEqual(expectedDeviceId, firstDeviceId);
        Assert.IsTrue(service.IsValidToken(pairResponse.Token));
        Assert.AreEqual(
            PairingRemovalResult.Removed,
            service.RemoveDeviceByToken(pairResponse.Token, out var secondDeviceId));
        Assert.AreEqual(expectedDeviceId, secondDeviceId);
        Assert.IsFalse(service.IsValidToken(pairResponse.Token));
    }
#endif

    [TestMethod]
    public void LoadDevices_WhenPrimaryIsDamaged_RecoversAndPreservesValidBackup()
    {
        var service = CreateService();
        Assert.IsTrue(Pair(service, service.GetCurrentPin().Pin, "Erstes Gerät").Success);
        Assert.IsTrue(Pair(service, service.GetCurrentPin().Pin, "Zweites Gerät").Success);
        Assert.IsTrue(File.Exists($"{devicesFilePath}.bak"));

        File.WriteAllText(devicesFilePath, "{ damaged json");
        var recoveredService = CreateService();
        var recoveredDevices = recoveredService.GetPairedDevices();

        Assert.HasCount(1, recoveredDevices);
        Assert.AreEqual("Erstes Gerät", recoveredDevices[0].Name);
        Assert.IsTrue(Pair(
            recoveredService,
            recoveredService.GetCurrentPin().Pin,
            "Nach Wiederherstellung").Success);

        File.WriteAllText(devicesFilePath, "{ damaged again");
        var recoveredAgainDevices = CreateService().GetPairedDevices();

        Assert.HasCount(1, recoveredAgainDevices);
        Assert.AreEqual("Erstes Gerät", recoveredAgainDevices[0].Name);
        Assert.IsEmpty(Directory.GetFiles(testDirectory, "*.tmp"));
    }

    [TestMethod]
    public void IsValidToken_PersistsLastSeenOnlyAfterConfiguredInterval()
    {
        var service = CreateService(lastSeenPersistenceInterval: TimeSpan.FromMinutes(5));
        var pairResponse = Pair(service, service.GetCurrentPin().Pin, "Tablet");
        Assert.IsTrue(pairResponse.Success, pairResponse.Error);
        Assert.IsNotNull(pairResponse.Token);
        var pairedAt = service.GetPairedDevices()[0].LastSeenUtc;

        timeProvider.Advance(TimeSpan.FromMinutes(1));
        Assert.IsTrue(service.IsValidToken(pairResponse.Token));
        Assert.AreEqual(timeProvider.GetUtcNow(), service.GetPairedDevices()[0].LastSeenUtc);
        Assert.AreEqual(pairedAt, CreateService().GetPairedDevices()[0].LastSeenUtc);

        timeProvider.Advance(TimeSpan.FromMinutes(5));
        Assert.IsTrue(service.IsValidToken(pairResponse.Token));
        Assert.AreEqual(timeProvider.GetUtcNow(), CreateService().GetPairedDevices()[0].LastSeenUtc);
    }

    [TestMethod]
    public void TryPair_AfterFiveInvalidPins_LocksClientUntilTimeoutExpires()
    {
        var service = CreateService();
        var validPin = service.GetCurrentPin().Pin;
        var invalidPin = validPin == "000000" ? "000001" : "000000";

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var response = Pair(service, invalidPin, clientIp: "192.0.2.10");
            Assert.IsFalse(response.Success);
            Assert.AreEqual("PIN ungültig.", response.Error);
        }

        var lockedResponse = Pair(service, validPin, clientIp: "192.0.2.10");
        Assert.IsFalse(lockedResponse.Success);
        Assert.IsNotNull(lockedResponse.Error);
        StringAssert.Contains(lockedResponse.Error, "Zu viele Fehlversuche");

        timeProvider.Advance(TimeSpan.FromSeconds(60));
        var responseAfterTimeout = Pair(service, validPin, clientIp: "192.0.2.10");
        Assert.IsTrue(responseAfterTimeout.Success, responseAfterTimeout.Error);
    }

    [TestMethod]
    public void TryPair_AfterTheLockoutExpired_CountsFromTheStart()
    {
        var service = CreateService();
        var validPin = service.GetCurrentPin().Pin;
        var invalidPin = validPin == "000000" ? "000001" : "000000";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Pair(service, invalidPin, clientIp: "192.0.2.10");
        }

        timeProvider.Advance(TimeSpan.FromSeconds(60));
        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.AreEqual("PIN ungültig.", Pair(service, invalidPin, clientIp: "192.0.2.10").Error);
        }

        StringAssert.Contains(Pair(service, validPin, clientIp: "192.0.2.10").Error!, "Zu viele Fehlversuche");
    }

    [TestMethod]
    public void TryPair_LockoutSurvivesServiceRestart()
    {
        var service = CreateService();
        var validPin = service.GetCurrentPin().Pin;
        var invalidPin = validPin == "000000" ? "000001" : "000000";

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.IsFalse(Pair(service, invalidPin, clientIp: "192.0.2.10").Success);
        }

        // Der PIN selbst ist absichtlich nicht persistiert (er ist an die Serverlaufzeit
        // gebunden), nur der Lockout-Zustand soll den Neustart überleben.
        var restartedService = CreateService();
        var lockedResponse = Pair(restartedService, restartedService.GetCurrentPin().Pin, clientIp: "192.0.2.10");

        Assert.IsFalse(lockedResponse.Success);
        Assert.IsNotNull(lockedResponse.Error);
        StringAssert.Contains(lockedResponse.Error, "Zu viele Fehlversuche");

        timeProvider.Advance(TimeSpan.FromSeconds(60));
        var responseAfterTimeout = Pair(restartedService, restartedService.GetCurrentPin().Pin, clientIp: "192.0.2.10");
        Assert.IsTrue(responseAfterTimeout.Success, responseAfterTimeout.Error);
    }

    [TestMethod]
    public void TryPair_SuccessfulPairingClearsPersistedLockoutState()
    {
        var service = CreateService();
        var validPin = service.GetCurrentPin().Pin;
        var invalidPin = validPin == "000000" ? "000001" : "000000";

        for (var attempt = 0; attempt < 5; attempt++)
        {
            Assert.IsFalse(Pair(service, invalidPin, clientIp: "192.0.2.10").Success);
        }

        timeProvider.Advance(TimeSpan.FromSeconds(60));
        Assert.IsTrue(Pair(service, service.GetCurrentPin().Pin, clientIp: "192.0.2.10").Success);

        var restartedService = CreateService();
        var restartedValidPin = restartedService.GetCurrentPin().Pin;
        var restartedInvalidPin = restartedValidPin == "000000" ? "000001" : "000000";
        for (var attempt = 0; attempt < 4; attempt++)
        {
            Assert.IsFalse(Pair(restartedService, restartedInvalidPin, clientIp: "192.0.2.10").Success);
        }

        var responseWithinLimit = Pair(restartedService, restartedService.GetCurrentPin().Pin, clientIp: "192.0.2.10");
        Assert.IsTrue(responseWithinLimit.Success, responseWithinLimit.Error);
    }

    private PairingService CreateService(
        string? path = null,
        TimeSpan? lastSeenPersistenceInterval = null,
        WebSocketConnectionRegistry? connections = null)
    {
        var options = new PairingStorageOptions
        {
            DevicesFilePath = path ?? devicesFilePath,
            PinLifetime = TimeSpan.FromMinutes(10),
            LockoutDuration = TimeSpan.FromSeconds(60),
            LastSeenPersistenceInterval = lastSeenPersistenceInterval ?? TimeSpan.FromMinutes(5)
        };

        return new PairingService(NullLogger<PairingService>.Instance, options, timeProvider, connections);
    }

    private static PairResponse Pair(
        PairingService service,
        string pin,
        string deviceName = "Testgerät",
        string clientIp = "127.0.0.1")
    {
        return service.TryPair(
            new PairRequest
            {
                Pin = pin,
                DeviceName = deviceName
            },
            clientIp);
    }
}
