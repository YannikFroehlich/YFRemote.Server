using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;
using YFRemote.Server.Tests.Integration;

namespace YFRemote.Server.Tests.WebSockets;

[TestClass]
public sealed class YFRemoteWebSocketHandlerTests
{
    [TestMethod]
    public async Task HandleAsync_ValidAction_SendsSuccessResponseAndEchoesRequestId()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler().HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"r1"}""");
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual("r1", response.RequestId);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_GameRumble_IsPushedToTheDevice()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(gamepadService: new RumblingGamepadService())
            .HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, """{"type":"gamepad","gamepad":{"buttons":4096}}""");
        var messages = new[] { await ReceiveJsonAsync(pair.Client), await ReceiveJsonAsync(pair.Client) };

        var rumble = messages.Single(message => message.TryGetProperty("type", out _));
        Assert.AreEqual("rumble", rumble.GetProperty("type").GetString());
        Assert.AreEqual(200, rumble.GetProperty("largeMotor").GetInt32());
        Assert.IsTrue(messages.Single(message => message.TryGetProperty("success", out _)).GetProperty("success").GetBoolean());

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task HandleAsync_AccessIsSentFirst_AndMediaOnlyGetsNoFileOffer(bool mediaOnly)
    {
        var offeredFile = Path.GetTempFileName();
        try
        {
            var fileOfferService = new FileOfferService(TimeProvider.System);
            fileOfferService.Offer(offeredFile);

            await using var pair = await WebSocketPair.CreateAsync();
            var handleTask = CreateHandler(fileOfferService: fileOfferService)
                .HandleAsync(pair.Server, "test-client", CancellationToken.None, permissions: mediaOnly ? DevicePermissions.Media : DevicePermissions.All);

            var access = await ReceiveAnyJsonAsync(pair.Client);
            Assert.AreEqual("access", access.GetProperty("type").GetString());
            Assert.AreEqual(mediaOnly, access.GetProperty("mediaOnly").GetBoolean());

            await SendTextAsync(pair.Client, """{"type":"volume","volume":10,"requestId":"next"}""");
            var next = await ReceiveJsonAsync(pair.Client);
            Assert.AreEqual(mediaOnly ? null : "fileOffer", next.TryGetProperty("type", out var type) ? type.GetString() : null);

            await CloseClientAsync(pair.Client);
            await AwaitHandlerAsync(handleTask);
        }
        finally
        {
            File.Delete(offeredFile);
        }
    }

    [TestMethod]
    public async Task HandleAsync_FileOffer_IsPushedOnConnectAndWhenOffered()
    {
        var offeredFile = Path.GetTempFileName();
        var secondFile = Path.GetTempFileName();
        try
        {
            var fileOfferService = new FileOfferService(TimeProvider.System);
            var earlierOffer = fileOfferService.Offer(offeredFile);

            await using var pair = await WebSocketPair.CreateAsync();
            var handleTask = CreateHandler(fileOfferService: fileOfferService)
                .HandleAsync(pair.Server, "test-client", CancellationToken.None);

            var onConnect = await ReceiveJsonAsync(pair.Client);
            Assert.AreEqual("fileOffer", onConnect.GetProperty("type").GetString());
            Assert.AreEqual(earlierOffer.Id, onConnect.GetProperty("id").GetGuid());

            var laterOffer = fileOfferService.Offer(secondFile);
            var pushed = await ReceiveJsonAsync(pair.Client);
            Assert.AreEqual(laterOffer.Id, pushed.GetProperty("id").GetGuid());
            Assert.AreEqual(Path.GetFileName(secondFile), pushed.GetProperty("name").GetString());

            await CloseClientAsync(pair.Client);
            await AwaitHandlerAsync(handleTask);

            // Wer erst jetzt kommt, sieht beide.
            await using var latePair = await WebSocketPair.CreateAsync();
            var lateTask = CreateHandler(fileOfferService: fileOfferService)
                .HandleAsync(latePair.Server, "test-client", CancellationToken.None);
            Assert.AreEqual(earlierOffer.Id, (await ReceiveJsonAsync(latePair.Client)).GetProperty("id").GetGuid());
            Assert.AreEqual(laterOffer.Id, (await ReceiveJsonAsync(latePair.Client)).GetProperty("id").GetGuid());
            await CloseClientAsync(latePair.Client);
            await AwaitHandlerAsync(lateTask);
        }
        finally
        {
            File.Delete(offeredFile);
            File.Delete(secondFile);
        }
    }

    [TestMethod]
    public async Task HandleAsync_Ring_ReachesOnlyTheRequestedDevice()
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(connectionRegistry: registry)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None, deviceId: deviceId);
        // "access" kommt erst nach dem Abonnieren - danach geht kein Ring mehr verloren.
        await ReceiveAnyJsonAsync(pair.Client);

        registry.Ring(Guid.NewGuid());
        registry.Ring(deviceId);

        // Kaeme der fremde Ring an, waere er die erste Nachricht.
        var pushed = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("ring", pushed.GetProperty("type").GetString());

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    [DataRow(DevicePermissions.All, true)]
    [DataRow(DevicePermissions.Media, false)]
    public async Task HandleAsync_NotifyDevices_ReachesOnlyDevicesThatMayShowNotifications(
        DevicePermissions permissions,
        bool reached)
    {
        var registry = new WebSocketConnectionRegistry();
        var deviceId = Guid.NewGuid();
        await using var pair = await WebSocketPair.CreateAsync();
        // Auch die Hintergrundverbindung der Android-App.
        var handleTask = CreateHandler(connectionRegistry: registry)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None, deviceId: deviceId, permissions: permissions, background: true);
        await ReceiveAnyJsonAsync(pair.Client);

        Assert.AreEqual(reached, registry.Notify("Fertig"));
        registry.Ring(deviceId);

        var pushed = await ReceiveJsonAsync(pair.Client);
        if (reached)
        {
            Assert.AreEqual("notification", pushed.GetProperty("type").GetString());
            Assert.AreEqual(0, pushed.GetProperty("id").GetInt32());
            Assert.AreEqual("Fertig", pushed.GetProperty("text").GetString());
            pushed = await ReceiveJsonAsync(pair.Client);
        }

        Assert.AreEqual("ring", pushed.GetProperty("type").GetString());

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
        Assert.IsFalse(registry.Notify("Fertig"));
    }

    [TestMethod]
    public async Task HandleAsync_Background_GetsTheRingButNoMediaOfferOrTimer()
    {
        var offeredFile = Path.GetTempFileName();
        try
        {
            var registry = new WebSocketConnectionRegistry();
            var deviceId = Guid.NewGuid();
            var fileOfferService = new FileOfferService(TimeProvider.System);
            fileOfferService.Offer(offeredFile);
            using var shutdownTimer = new ShutdownTimer(new NoOpPowerService(), NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
            shutdownTimer.Schedule(TimeSpan.FromMinutes(10), "Handy");
            var mediaStatus = new PollingBroadcaster<MediaStatusMessage>(
                () => Task.FromResult(new MediaStatusMessage(40, false, "Song", "Band", true)),
                Timeout.InfiniteTimeSpan,
                announceCurrent: true,
                NullLogger.Instance);
            await using var pair = await WebSocketPair.CreateAsync();
            var handleTask = CreateHandler(
                    fileOfferService: fileOfferService,
                    mediaStatus: mediaStatus,
                    shutdownTimer: shutdownTimer,
                    connectionRegistry: registry)
                .HandleAsync(pair.Server, "test-client", CancellationToken.None, deviceId: deviceId, background: true);
            await ReceiveAnyJsonAsync(pair.Client);

            await mediaStatus.PollAsync();
            fileOfferService.Offer(offeredFile);
            registry.Ring(deviceId);

            // Medien, Angebot oder Termin kaemen vor dem Ring an.
            var pushed = await ReceiveJsonAsync(pair.Client);
            Assert.AreEqual("ring", pushed.GetProperty("type").GetString());

            await CloseClientAsync(pair.Client);
            await AwaitHandlerAsync(handleTask);
        }
        finally
        {
            File.Delete(offeredFile);
        }
    }

    [TestMethod]
    public async Task HandleAsync_ShutdownTimer_IsPushedOnConnectAndWhenCancelled()
    {
        using var shutdownTimer = new ShutdownTimer(new NoOpPowerService(), NullLogger<ShutdownTimer>.Instance, TimeProvider.System);
        shutdownTimer.Schedule(TimeSpan.FromMinutes(10), "Handy");

        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(shutdownTimer: shutdownTimer)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None);

        var onConnect = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("shutdownTimer", onConnect.GetProperty("type").GetString());
        Assert.IsTrue(onConnect.GetProperty("remainingSeconds").GetInt32() is > 590 and <= 600);

        await SendTextAsync(pair.Client, """{"type":"shutdownTimer","minutes":0}""");
        var messages = new[] { await ReceiveJsonAsync(pair.Client), await ReceiveJsonAsync(pair.Client) };

        var cancelled = messages.Single(message => message.TryGetProperty("type", out _));
        Assert.AreEqual("shutdownTimer", cancelled.GetProperty("type").GetString());
        Assert.IsFalse(cancelled.TryGetProperty("remainingSeconds", out _));

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_ClipboardCatchUp_SendsOnlyWhatWasCopiedWhileTheDeviceWasAway()
    {
        var clipboard = new FakeClipboardService { TextToReturn = "alt", ChangeCount = 1 };
        var clipboardSync = new PollingBroadcaster<ClipboardMessage?>(
            ClipboardPoll.Create(clipboard, 1000),
            Timeout.InfiniteTimeSpan,
            announceCurrent: false,
            NullLogger.Instance);
        var handler = CreateHandler(clipboardSync: clipboardSync, clipboard: clipboard);
        var deviceId = Guid.NewGuid();

        // Meldet, was das Geraet nach dem Verbinden als Erstes bekommt: einen Push oder "next".
        async Task<string?> ConnectAsync()
        {
            await using var pair = await WebSocketPair.CreateAsync();
            var handleTask = handler.HandleAsync(pair.Server, "phone", CancellationToken.None, deviceId: deviceId, background: true);
            await SendTextAsync(pair.Client, """{"type":"clipboardSync","enabled":true,"catchUp":true}""");
            Assert.IsTrue((await ReceiveResponseAsync(pair.Client)).Success);
            await clipboardSync.PollAsync();
            await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"next"}""");
            var first = await ReceiveJsonAsync(pair.Client);
            var pushed = first.TryGetProperty("text", out var text) ? text.GetString() : null;
            if (pushed is not null)
            {
                await ReceiveResponseAsync(pair.Client);
            }

            await CloseClientAsync(pair.Client);
            await AwaitHandlerAsync(handleTask);
            return pushed;
        }

        Assert.IsNull(await ConnectAsync(), "Beim ersten Verbinden bleibt der alte Inhalt am PC.");
        Assert.IsNull(await ConnectAsync(), "Nichts Neues kopiert.");

        clipboard.TextToReturn = "waehrend das Handy schlief";
        clipboard.ChangeCount = 2;
        Assert.AreEqual("waehrend das Handy schlief", await ConnectAsync());
        Assert.IsNull(await ConnectAsync(), "Schon gemeldet.");
    }

    [TestMethod]
    public async Task HandleAsync_ClipboardSyncEnabled_PushesNewClipboardTextUntilDisabled()
    {
        var clipboardText = "vorher";
        var clipboardSync = new PollingBroadcaster<ClipboardMessage?>(
            () => Task.FromResult<ClipboardMessage?>(new ClipboardMessage(clipboardText)),
            Timeout.InfiniteTimeSpan,
            announceCurrent: false,
            NullLogger.Instance);
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(clipboardSync: clipboardSync)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, """{"type":"clipboardSync","enabled":true}""");
        Assert.IsTrue((await ReceiveResponseAsync(pair.Client)).Success);

        await clipboardSync.PollAsync();
        clipboardText = "kopiert";
        await clipboardSync.PollAsync();
        var pushed = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("clipboard", pushed.GetProperty("type").GetString());
        Assert.AreEqual("kopiert", pushed.GetProperty("text").GetString());

        await SendTextAsync(pair.Client, """{"type":"clipboardSync","enabled":false,"requestId":"off"}""");
        Assert.AreEqual("off", (await ReceiveResponseAsync(pair.Client)).RequestId);
        clipboardText = "danach";
        await clipboardSync.PollAsync();

        // Nach dem Ausschalten kommt kein Push mehr - die naechste Nachricht ist die Antwort.
        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"next"}""");
        Assert.AreEqual("next", (await ReceiveResponseAsync(pair.Client)).RequestId);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_Notifications_PushesOnlyNewOnesWhileEnabled()
    {
        var newest = new PcNotificationMessage(1, "Outlook", "Alt", "");
        var notifications = new PollingBroadcaster<PcNotificationMessage?>(
            () => Task.FromResult<PcNotificationMessage?>(newest),
            Timeout.InfiniteTimeSpan,
            announceCurrent: false,
            NullLogger.Instance);
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(notifications: notifications)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, """{"type":"notifications","enabled":true}""");
        Assert.IsTrue((await ReceiveResponseAsync(pair.Client)).Success);

        await notifications.PollAsync();
        newest = new PcNotificationMessage(2, "Teams", "Anna", "Kommst du?");
        await notifications.PollAsync();
        var pushed = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("notification", pushed.GetProperty("type").GetString());
        Assert.AreEqual("Teams", pushed.GetProperty("app").GetString());
        Assert.AreEqual("Anna", pushed.GetProperty("title").GetString());
        Assert.AreEqual("Kommst du?", pushed.GetProperty("text").GetString());

        await SendTextAsync(pair.Client, """{"type":"notifications","enabled":false,"requestId":"off"}""");
        Assert.AreEqual("off", (await ReceiveResponseAsync(pair.Client)).RequestId);
        newest = new PcNotificationMessage(3, "Teams", "Anna", "Hallo?");
        await notifications.PollAsync();

        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"next"}""");
        Assert.AreEqual("next", (await ReceiveResponseAsync(pair.Client)).RequestId);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_MediaStatus_IsPushedWhenItChanges()
    {
        var status = new MediaStatusMessage(40, false, "Song", "Band", true);
        var mediaStatus = new PollingBroadcaster<MediaStatusMessage>(
            () => Task.FromResult(status),
            Timeout.InfiniteTimeSpan,
            announceCurrent: true,
            NullLogger.Instance);
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(mediaStatus: mediaStatus)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None);

        // Der Handler abonniert beim Verbinden; eine beantwortete Aktion stellt sicher, dass das passiert ist.
        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"]}""");
        await ReceiveResponseAsync(pair.Client);
        await mediaStatus.PollAsync();
        var onConnect = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("media", onConnect.GetProperty("type").GetString());
        Assert.AreEqual(40, onConnect.GetProperty("volume").GetInt32());
        Assert.AreEqual("Song", onConnect.GetProperty("title").GetString());

        status = status with { Volume = 42, Title = null };
        await mediaStatus.PollAsync();
        var changed = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual(42, changed.GetProperty("volume").GetInt32());
        Assert.IsFalse(changed.TryGetProperty("title", out _));

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_SystemStatsEnabled_PushesStatsUntilDisabled()
    {
        var polls = 0;
        var systemStats = new PollingBroadcaster<SystemStatsMessage>(
            () => Task.FromResult(new SystemStatsMessage(++polls, null, 10, 55, 4000, 16000)),
            Timeout.InfiniteTimeSpan,
            announceCurrent: true,
            NullLogger.Instance);
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(systemStats: systemStats)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, """{"type":"systemStats","enabled":true}""");
        Assert.IsTrue((await ReceiveResponseAsync(pair.Client)).Success);
        await systemStats.PollAsync();
        var pushed = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("systemStats", pushed.GetProperty("type").GetString());
        Assert.AreEqual(1, pushed.GetProperty("cpuLoad").GetInt32());
        Assert.AreEqual(55, pushed.GetProperty("gpuTemperature").GetInt32());
        Assert.IsFalse(pushed.TryGetProperty("cpuTemperature", out _));

        await SendTextAsync(pair.Client, """{"type":"systemStats","enabled":false,"requestId":"off"}""");
        Assert.AreEqual("off", (await ReceiveResponseAsync(pair.Client)).RequestId);
        await systemStats.PollAsync();

        // Nach dem Ausschalten kommt kein Push mehr - die naechste Nachricht ist die Antwort.
        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"next"}""");
        Assert.AreEqual("next", (await ReceiveResponseAsync(pair.Client)).RequestId);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_ForegroundAppEnabled_PushesChangesUntilDisabled()
    {
        var name = "VLC media player";
        var foregroundApp = new PollingBroadcaster<ForegroundAppMessage>(
            () => Task.FromResult(new ForegroundAppMessage(name)),
            Timeout.InfiniteTimeSpan,
            announceCurrent: true,
            NullLogger.Instance);
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler(foregroundApp: foregroundApp)
            .HandleAsync(pair.Server, "test-client", CancellationToken.None, permissions: DevicePermissions.Media);

        // Auch "Nur Medien" darf es: der Remote-Tab mit den Medientasten wechselt mit.
        await SendTextAsync(pair.Client, """{"type":"foregroundApp","enabled":true}""");
        Assert.IsTrue((await ReceiveResponseAsync(pair.Client)).Success);
        await foregroundApp.PollAsync();
        var pushed = await ReceiveJsonAsync(pair.Client);
        Assert.AreEqual("foregroundApp", pushed.GetProperty("type").GetString());
        Assert.AreEqual("VLC media player", pushed.GetProperty("name").GetString());

        await SendTextAsync(pair.Client, """{"type":"foregroundApp","enabled":false,"requestId":"off"}""");
        Assert.AreEqual("off", (await ReceiveResponseAsync(pair.Client)).RequestId);
        name = "PowerPoint";
        await foregroundApp.PollAsync();

        await SendTextAsync(pair.Client, """{"type":"volume","value":50,"requestId":"next"}""");
        Assert.AreEqual("next", (await ReceiveResponseAsync(pair.Client)).RequestId);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_InvalidJson_SendsFailureResponse()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler().HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, "not-json");
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Invalid JSON.", response.Error);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_BinaryMessage_SendsFailureResponse()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler().HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await pair.Client.SendAsync(new byte[] { 1, 2, 3 }, WebSocketMessageType.Binary, endOfMessage: true, CancellationToken.None);
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Only text JSON messages are supported.", response.Error);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_MessageExceedsMaxSize_SendsFailureResponse()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler().HandleAsync(pair.Server, "test-client", CancellationToken.None);

        var oversizedText = $$"""{"type":"text","text":"{{new string('a', YFRemoteWebSocketHandler.MaxMessageBytes + 1)}}"}""";
        await SendTextAsync(pair.Client, oversizedText);
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Message is too large.", response.Error);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_ClientClose_EndsHandlerLoop()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var handleTask = CreateHandler().HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await pair.Client.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);

        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_ExceedsRateLimit_RejectsExtraMessageAndEchoesRequestId()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var handleTask = CreateHandler(timeProvider: timeProvider).HandleAsync(pair.Server, "test-client", CancellationToken.None);

        for (var i = 0; i < YFRemoteWebSocketHandler.MaxMessagesPerRateLimitWindow; i++)
        {
            await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"]}""");
            await ReceiveResponseAsync(pair.Client);
        }

        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"step-7"}""");
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Rate limit exceeded.", response.Error);
        // Ohne die requestId kann der Client einen abgelehnten Makro-Schritt keinem Schritt zuordnen.
        Assert.AreEqual("step-7", response.RequestId);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    public async Task HandleAsync_RateLimitWindowElapsed_AllowsMessagesAgain()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var handleTask = CreateHandler(timeProvider: timeProvider).HandleAsync(pair.Server, "test-client", CancellationToken.None);

        for (var i = 0; i < YFRemoteWebSocketHandler.MaxMessagesPerRateLimitWindow; i++)
        {
            await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"]}""");
            await ReceiveResponseAsync(pair.Client);
        }

        timeProvider.Advance(TimeSpan.FromSeconds(2));

        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"]}""");
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.IsTrue(response.Success, response.Error);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    [DataRow("""{"type":"mouseUp","button":"left"}""")]
    [DataRow("""{"type":"keyUp","keys":["C"]}""")]
    [DataRow("""{"type":"touch","points":[]}""")]
    [DataRow("""{"type":"pen","pen":null}""")]
    public async Task HandleAsync_ExceedsRateLimit_StillHandlesReleases(string release)
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var timeProvider = new ManualTimeProvider(DateTimeOffset.UtcNow);
        var handleTask = CreateHandler(timeProvider: timeProvider).HandleAsync(pair.Server, "test-client", CancellationToken.None);

        for (var i = 0; i < YFRemoteWebSocketHandler.MaxMessagesPerRateLimitWindow; i++)
        {
            await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"]}""");
            await ReceiveResponseAsync(pair.Client);
        }

        await SendTextAsync(pair.Client, release);
        var response = await ReceiveResponseAsync(pair.Client);

        Assert.AreNotEqual("Rate limit exceeded.", response.Error);

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    private sealed class NoOpPowerService : IPowerService
    {
        public void Shutdown()
        {
        }

        public void Restart()
        {
        }

        public void Sleep()
        {
        }

        public void Lock()
        {
        }

        public void TurnOffDisplay()
        {
        }
    }

    private static YFRemoteWebSocketHandler CreateHandler(
        IInputService? inputService = null,
        IMouseService? mouseService = null,
        TimeProvider? timeProvider = null,
        IGamepadService? gamepadService = null,
        FileOfferService? fileOfferService = null,
        PollingBroadcaster<ClipboardMessage?>? clipboardSync = null,
        PollingBroadcaster<MediaStatusMessage>? mediaStatus = null,
        PollingBroadcaster<SystemStatsMessage>? systemStats = null,
        ShutdownTimer? shutdownTimer = null,
        PollingBroadcaster<PcNotificationMessage?>? notifications = null,
        PollingBroadcaster<ForegroundAppMessage>? foregroundApp = null,
        WebSocketConnectionRegistry? connectionRegistry = null,
        IClipboardService? clipboard = null)
    {
        var actionHandler = new RemoteActionHandler(
            inputService ?? new RecordingInputService(),
            mouseService ?? new RecordingMouseService(),
            new NoOpPowerService(),
            NullLogger<RemoteActionHandler>.Instance,
            gamepadService,
            clipboardSync,
            shutdownTimer: shutdownTimer,
            systemStats: systemStats,
            notifications: notifications,
            foregroundApp: foregroundApp,
            clipboard: clipboard);

        return new YFRemoteWebSocketHandler(
            actionHandler,
            fileOfferService ?? new FileOfferService(TimeProvider.System),
            timeProvider ?? TimeProvider.System,
            NullLogger<YFRemoteWebSocketHandler>.Instance,
            mediaStatus,
            shutdownTimer,
            connectionRegistry);
    }

    private static Task SendTextAsync(WebSocket socket, string text) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);

    // Ueberspringt die "access"-Nachricht, die bei jedem Verbinden zuerst kommt.
    private static async Task<JsonElement> ReceiveJsonAsync(WebSocket socket)
    {
        while (true)
        {
            var message = await ReceiveAnyJsonAsync(socket);
            if (!(message.TryGetProperty("type", out var type) && type.GetString() == "access"))
            {
                return message;
            }
        }
    }

    private static async Task<JsonElement> ReceiveAnyJsonAsync(WebSocket socket)
    {
        var buffer = new byte[8192];
        using var stream = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, CancellationToken.None);
            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return JsonDocument.Parse(stream.ToArray()).RootElement.Clone();
            }
        }
    }

    // Vibriert bei jedem Controller-Zustand, wie ein Spiel, das auf einen Tastendruck reagiert.
    private sealed class RumblingGamepadService : IGamepadService
    {
        public bool IsAvailable => true;

        public IVirtualGamepad Connect(Action<GamepadRumble> onRumble) => new RumblingGamepad(onRumble);

        private sealed class RumblingGamepad(Action<GamepadRumble> onRumble) : IVirtualGamepad
        {
            public void Update(GamepadState state) => onRumble(new GamepadRumble(200, 0));

            public void Dispose()
            {
            }
        }
    }

    private static async Task<RemoteActionResponse> ReceiveResponseAsync(WebSocket socket) =>
        (await ReceiveJsonAsync(socket)).Deserialize<RemoteActionResponse>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("No response received.");

    private static async Task CloseClientAsync(WebSocket socket)
    {
        if (socket.State == WebSocketState.Open)
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }
    }

    private static async Task AwaitHandlerAsync(Task handleTask)
    {
        var winner = await Task.WhenAny(handleTask, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.AreSame(handleTask, winner, "HandleAsync did not complete in time.");
        await handleTask;
    }

    // Verbindet Client- und Server-WebSocket über ein echtes Loopback-TCP-Socketpaar, damit
    // HandleAsync über das reale WebSocket-Framing (inkl. Fragmentierung/Nachrichtengrenzen)
    // getestet werden kann statt gegen ein Fake.
    private sealed class WebSocketPair(TcpClient clientTcp, TcpClient serverTcp, WebSocket client, WebSocket server) : IAsyncDisposable
    {
        public WebSocket Client { get; } = client;

        public WebSocket Server { get; } = server;

        public static async Task<WebSocketPair> CreateAsync()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();

            try
            {
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                var acceptTask = listener.AcceptTcpClientAsync();
                var clientTcp = new TcpClient();
                await clientTcp.ConnectAsync(IPAddress.Loopback, port);
                var serverTcp = await acceptTask;

                var client = WebSocket.CreateFromStream(
                    clientTcp.GetStream(), isServer: false, subProtocol: null, keepAliveInterval: TimeSpan.Zero);
                var server = WebSocket.CreateFromStream(
                    serverTcp.GetStream(), isServer: true, subProtocol: null, keepAliveInterval: TimeSpan.Zero);

                return new WebSocketPair(clientTcp, serverTcp, client, server);
            }
            finally
            {
                listener.Stop();
            }
        }

        public ValueTask DisposeAsync()
        {
            Client.Dispose();
            Server.Dispose();
            clientTcp.Dispose();
            serverTcp.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class RecordingInputService : IInputService
    {
        public void PressKey(string key)
        {
        }

        public void PressHotkey(IReadOnlyList<string> keys)
        {
        }

        public void TypeText(string text)
        {
        }

        public void KeyDown(string key)
        {
        }

        public void KeyUp(string key)
        {
        }
    }

    private sealed class RecordingMouseService : IMouseService
    {
        public void MoveRelative(int deltaX, int deltaY)
        {
        }

        public void MoveToScreen(double x, double y, string? monitor)
        {
        }

        public void ClickLeft()
        {
        }

        public void ClickRight()
        {
        }

        public void ClickMiddle()
        {
        }

        public void ButtonDown(string button)
        {
        }

        public void ButtonUp(string button)
        {
        }

        public void Scroll(int delta)
        {
        }

        public void ScrollHorizontal(int delta)
        {
        }
    }

    // Laengerer Text braucht am PC Sekunden: Lebenszeichen und Mausbewegungen duerfen so lange nicht
    // liegen bleiben, Tasten und Klicks aber den Text auch nicht ueberholen.
    [TestMethod]
    [Timeout(20_000)]
    public async Task HandleAsync_WhileTyping_AnswersPingAndMovesButKeepsKeysAndClicksInOrder()
    {
        await using var pair = await WebSocketPair.CreateAsync();
        var input = new BlockingInputService();
        var handleTask = CreateHandler(inputService: input).HandleAsync(pair.Server, "test-client", CancellationToken.None);

        await SendTextAsync(pair.Client, """{"type":"text","text":"hallo","requestId":"text"}""");
        await SendTextAsync(pair.Client, """{"type":"ping","requestId":"ping"}""");
        await SendTextAsync(pair.Client, """{"type":"mouseMove","deltaX":1,"deltaY":1,"requestId":"move"}""");
        Assert.AreEqual("ping", (await ReceiveResponseAsync(pair.Client)).RequestId);
        Assert.AreEqual("move", (await ReceiveResponseAsync(pair.Client)).RequestId);

        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"],"requestId":"key"}""");
        await SendTextAsync(pair.Client, """{"type":"mouseMove","deltaX":1,"deltaY":1,"requestId":"late-move"}""");
        await SendTextAsync(pair.Client, """{"type":"ping","requestId":"ping2"}""");
        Assert.AreEqual("ping2", (await ReceiveResponseAsync(pair.Client)).RequestId);
        Assert.IsEmpty(input.Calls);

        input.Release.Set();
        var order = new List<string?>();
        for (var index = 0; index < 3; index++)
        {
            order.Add((await ReceiveResponseAsync(pair.Client)).RequestId);
        }

        CollectionAssert.AreEqual(new[] { "text", "key", "late-move" }, order);
        CollectionAssert.AreEqual(new[] { "text hallo", "key ENTER" }, input.Calls.ToArray());

        await CloseClientAsync(pair.Client);
        await AwaitHandlerAsync(handleTask);
    }

    [TestMethod]
    [Timeout(20_000)]
    [DataRow(true)]
    [DataRow(false)]
    public async Task HandleAsync_ConnectionEndsWhileTyping_FinishesQueueOnlyWhenNotRevoked(bool revoked)
    {
        await using var pair = await WebSocketPair.CreateAsync();
        using var connection = new CancellationTokenSource();
        var input = new BlockingInputService();
        var handleTask = CreateHandler(inputService: input).HandleAsync(pair.Server, "test-client", connection.Token);

        await SendTextAsync(pair.Client, """{"type":"text","text":"hallo"}""");
        await SendTextAsync(pair.Client, """{"type":"key","keys":["ENTER"]}""");
        await SendTextAsync(pair.Client, """{"type":"ping","requestId":"ping"}""");
        Assert.AreEqual("ping", (await ReceiveResponseAsync(pair.Client)).RequestId);

        if (revoked)
        {
            await connection.CancelAsync();
        }
        else
        {
            await CloseClientAsync(pair.Client);
        }

        input.Release.Set();
        await AwaitHandlerAsync(handleTask);

        CollectionAssert.AreEqual(revoked ? ["text hallo"] : new[] { "text hallo", "key ENTER" }, input.Calls.ToArray());
    }

    private sealed class BlockingInputService : IInputService
    {
        public ManualResetEventSlim Release { get; } = new();

        public System.Collections.Concurrent.ConcurrentQueue<string> Calls { get; } = new();

        public void PressKey(string key) => Calls.Enqueue($"key {key}");

        public void PressHotkey(IReadOnlyList<string> keys)
        {
        }

        public void TypeText(string text)
        {
            Release.Wait(TimeSpan.FromSeconds(10));
            Calls.Enqueue($"text {text}");
        }

        public void KeyDown(string key)
        {
        }

        public void KeyUp(string key)
        {
        }
    }
}
