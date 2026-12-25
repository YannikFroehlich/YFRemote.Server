using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.WebSockets;

public sealed class YFRemoteWebSocketHandler(
    RemoteActionHandler actionHandler,
    FileOfferService fileOfferService,
    TimeProvider timeProvider,
    ILogger<YFRemoteWebSocketHandler> logger,
    PollingBroadcaster<MediaStatusMessage>? mediaStatus = null,
    ShutdownTimer? shutdownTimer = null,
    WebSocketConnectionRegistry? connectionRegistry = null)
{
    private const int BufferSize = 4096;
    internal const int MaxMessageBytes = 64 * 1024;

    // Ein gepairtes Gerät gilt bereits als vertrauenswürdig; das Limit schützt nur vor einer
    // durchgehenden Flut (Bug oder Missbrauch). Touchpad und Stift senden pro Animationsframe, auf
    // 120-240-Hz-Displays also bis zu 240/s, dazu kommen Klicks und Tasten.
    internal const int MaxMessagesPerRateLimitWindow = 300;
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromSeconds(1);

    // Eingaben, die auf einen noch laufenden Text warten duerfen.
    private const int MaxQueuedInputs = 1000;

    // Alles, was an die Eingabe am PC geht oder das Fenster davor wechselt und deshalb die
    // Reihenfolge zum Text halten muss.
    private static readonly HashSet<string> OrderedInputs =
    [
        "key", "hotkey", "keydown", "keyup", "redo",
        "mousemove", "mouseclick", "mousedown", "mouseup", "mousescroll", "mousezoom",
        "screenclick", "screenmove", "touch", "pen",
        "launch", "focuswindow", "minimizewindow", "closewindow", "killwindow", "lock",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNameCaseInsensitive = true
    };

    public async Task HandleAsync(
        WebSocket socket,
        string client,
        CancellationToken cancellationToken,
        string? deviceName = null,
        DevicePermissions permissions = DevicePermissions.All,
        Guid? deviceId = null,
        bool background = false)
    {
        logger.LogInformation("WebSocket client connected: {Client}", client);
        var connectedAtUtc = timeProvider.GetUtcNow();

        var rateLimiter = new FixedWindowRateLimiter(timeProvider, MaxMessagesPerRateLimitWindow, RateLimitWindow);
        // Vibrationsmeldungen kommen auf einem Treiber-Thread, parallel zu den Antworten - ein
        // WebSocket erlaubt aber nur ein SendAsync gleichzeitig.
        var sendLock = new SemaphoreSlim(1, 1);
        using var session = new RemoteActionSession(
            rumble => _ = SendPushAsync(socket, sendLock, rumble, client, cancellationToken),
            clipboard => _ = SendPushAsync(socket, sendLock, clipboard, client, cancellationToken),
            stats => _ = SendPushAsync(socket, sendLock, stats, client, cancellationToken),
            voicemeeter => _ = SendPushAsync(socket, sendLock, voicemeeter, client, cancellationToken),
            apps => _ = SendPushAsync(socket, sendLock, apps, client, cancellationToken),
            notification => _ = SendPushAsync(socket, sendLock, notification, client, cancellationToken),
            foreground => _ = SendPushAsync(socket, sendLock, foreground, client, cancellationToken),
            obs => _ = SendPushAsync(socket, sendLock, obs, client, cancellationToken),
            cursor => _ = SendPushAsync(socket, sendLock, cursor, client, cancellationToken))
        {
            DeviceName = deviceName ?? client,
            Permissions = permissions,
            DeviceId = deviceId
        };
        // Ohne das Recht "Dateien" darf das Geraet die Datei ohnehin nicht laden. Die Hintergrundverbindung der
        // Android-App wartet nur aufs Klingeln: ohne Medienstatus und Angebote, sonst fragte der PC den
        // Medienstatus ab, solange das Handy an ist, und weckte es jede Sekunde.
        void OnFileOffered(FileOfferMessage offer) =>
            _ = SendPushAsync(socket, sendLock, offer, client, cancellationToken);
        var offers = permissions.HasFlag(DevicePermissions.Files) && !background;
        var timerVisible = permissions != DevicePermissions.None && !background;
        if (offers)
        {
            fileOfferService.Offered += OnFileOffered;
        }
        // Jedes Geraet soll den Termin sehen und abbrechen koennen, nicht nur das, das ihn gesetzt hat.
        void OnShutdownTimerChanged(string? changedBy) =>
            _ = SendPushAsync(socket, sendLock, shutdownTimer!.Status, client, cancellationToken);
        if (shutdownTimer is not null && timerVisible)
        {
            shutdownTimer.Changed += OnShutdownTimerChanged;
        }
        using var mediaSubscription = background || !permissions.HasFlag(DevicePermissions.Media)
            ? null
            : mediaStatus?.Subscribe(status =>
                _ = SendPushAsync(socket, sendLock, status, client, cancellationToken));
        void OnPushRequested(Guid requested, object message)
        {
            if (requested == deviceId)
            {
                _ = SendPushAsync(socket, sendLock, message, client, cancellationToken);
            }
        }
        void OnNotifyRequested(PcNotificationMessage message) =>
            _ = SendPushAsync(socket, sendLock, message, client, cancellationToken);
        if (connectionRegistry is not null)
        {
            connectionRegistry.PushRequested += OnPushRequested;
            if (permissions.HasFlag(DevicePermissions.Notifications))
            {
                connectionRegistry.NotifyRequested += OnNotifyRequested;
            }
        }

        // Tippen dauert am PC 30 ms je Zeichen, bis zu 15 s je Text. Liefe es hier in der Schleife,
        // bliebe so lange auch jedes "ping" liegen und das Geraet hielte die Verbindung fuer tot.
        // Tasten und Klicks warten weiter auf den Text davor: sonst landete ein Klick auf "Senden"
        // oder ein ENTER mitten im Text. Mausbewegungen warten nur, wenn schon ein Klick wartet -
        // der traefe sonst die falsche Stelle.
        var typing = Task.CompletedTask;
        var queuedInputs = 0;
        var onlyTextQueued = true;
        bool MustQueue(RemoteActionRequest? request)
        {
            if (typing.IsCompleted)
            {
                queuedInputs = 0;
                onlyTextQueued = true;
            }

            var type = request?.Type?.Trim().ToLowerInvariant();
            if (type == "text")
            {
                return true;
            }

            if (typing.IsCompleted
                || !OrderedInputs.Contains(type ?? "")
                || (onlyTextQueued && type is "mousemove" or "mousescroll" or "mousezoom"))
            {
                return false;
            }

            onlyTextQueued = false;
            return true;
        }

        async Task HandleAfterAsync(Task previous, RemoteActionRequest? request)
        {
            await previous;
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            RemoteActionResponse response;
            try
            {
                response = await Task.Run(() => HandleRequest(request, session));
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Queued input action failed: {Client}", client);
                response = RemoteActionResponse.Fail("Action failed.") with { RequestId = request?.RequestId };
            }

            await SendPushAsync(socket, sendLock, response, client, cancellationToken);
        }

        try
        {
            await SendJsonAsync(socket, sendLock, new AccessMessage(permissions), cancellationToken);

            // Ein Geraet, das sich erst nach der Freigabe verbindet, soll die Dateien trotzdem sehen.
            foreach (var offer in offers ? fileOfferService.Current : [])
            {
                await SendJsonAsync(socket, sendLock, offer, cancellationToken);
            }

            if (timerVisible && shutdownTimer?.Status is { RemainingSeconds: not null } timerStatus)
            {
                await SendJsonAsync(socket, sendLock, timerStatus, cancellationToken);
            }

            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                var receivedMessage = await ReceiveMessageAsync(socket, cancellationToken);
                if (receivedMessage is null)
                {
                    break;
                }

                RemoteActionResponse response;
                RemoteActionRequest? request = null;
                if (!rateLimiter.TryAcquire()
                    && TryReadRequest(receivedMessage.Payload) is var rejected
                    && !IsRelease(rejected))
                {
                    logger.LogWarning("WebSocket client {Client} exceeded the message rate limit.", client);
                    response = RemoteActionResponse.Fail("Rate limit exceeded.") with
                    {
                        RequestId = rejected?.RequestId
                    };
                }
                else if (receivedMessage.ErrorResponse is { } error)
                {
                    response = error;
                }
                else if (!TryParse(receivedMessage.Payload!.Value, out request))
                {
                    response = RemoteActionResponse.Fail("Invalid JSON.");
                }
                else if (MustQueue(request))
                {
                    // Wer trotz voller Schlange weiterschickt, wartet wieder wie frueher.
                    if (++queuedInputs > MaxQueuedInputs)
                    {
                        await typing;
                    }

                    typing = HandleAfterAsync(typing, request);
                    continue;
                }
                else
                {
                    response = HandleRequest(request, session);
                }

                await SendJsonAsync(socket, sendLock, response, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            logger.LogInformation("WebSocket client cancelled: {Client}", client);
        }
        catch (WebSocketException ex)
        {
            logger.LogWarning(ex, "WebSocket client error: {Client}", client);
        }
        finally
        {
            // Die Sitzung laesst gleich gedrueckte Tasten los - erst muss alles Eingereihte durch sein.
            await typing;
            fileOfferService.Offered -= OnFileOffered;
            if (connectionRegistry is not null)
            {
                connectionRegistry.PushRequested -= OnPushRequested;
                connectionRegistry.NotifyRequested -= OnNotifyRequested;
            }
            if (shutdownTimer is not null)
            {
                shutdownTimer.Changed -= OnShutdownTimerChanged;
            }
            // Die Hintergrundverbindung der Android-App laeuft den ganzen Tag und benutzt nichts.
            if (deviceId is { } id && !background)
            {
                connectionRegistry?.RecordActivity(
                    id,
                    new DeviceActivity(connectedAtUtc, timeProvider.GetUtcNow(), session.UsedPermissions));
            }
            logger.LogInformation("WebSocket client disconnected: {Client}", client);
        }
    }

    private bool TryParse(ReadOnlyMemory<byte> message, out RemoteActionRequest? request)
    {
        var json = Encoding.UTF8.GetString(message.Span);
        try
        {
            request = JsonSerializer.Deserialize<RemoteActionRequest>(json, JsonOptions);
            // Nur die Art: der Inhalt kann getippter Text sein, auch ein Passwort.
            logger.LogDebug("Received WebSocket action: {Type}", request?.Type);
            return true;
        }
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid WebSocket JSON payload.");
            request = null;
            return false;
        }
    }

    private RemoteActionResponse HandleRequest(RemoteActionRequest? request, RemoteActionSession session)
    {
        var response = actionHandler.Handle(request, session);

        if (response.Success)
        {
            logger.LogDebug("WebSocket action succeeded.");
        }
        else
        {
            logger.LogWarning("WebSocket action failed: {Error}", response.Error);
        }

        return response;
    }

    // Die requestId gehoert auch in die Ablehnung, sonst wartet der Client auf die Antwort zu
    // einem Makro-Schritt, die nie kommt.
    private static RemoteActionRequest? TryReadRequest(ReadOnlyMemory<byte>? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RemoteActionRequest>(payload.Value.Span, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Loslassen gilt auch ueber dem Limit (etwa wenn sich nach einem WLAN-Aussetzer alles staut):
    // verworfen bliebe die Maustaste, der Finger oder der Stift am PC gedrueckt.
    private static bool IsRelease(RemoteActionRequest? request) =>
        request?.Type?.Trim().ToLowerInvariant() switch
        {
            "mouseup" or "keyup" => true,
            "touch" => request.Points is null or { Count: 0 },
            "pen" => request.Pen is null && request.PenPoints is null,
            _ => false
        };

    private static async Task<ReceivedMessage?> ReceiveMessageAsync(
        WebSocket socket,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        var writer = new ArrayBufferWriter<byte>();

        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);

            if (result.MessageType == WebSocketMessageType.Close)
            {
                if (socket.State is WebSocketState.CloseReceived or WebSocketState.Open)
                {
                    await socket.CloseAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "Closing",
                        cancellationToken);
                }

                return null;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                await DrainMessageAsync(socket, result, buffer, cancellationToken);
                return ReceivedMessage.Fail("Only text JSON messages are supported.");
            }

            if (writer.WrittenCount + result.Count > MaxMessageBytes)
            {
                await DrainMessageAsync(socket, result, buffer, cancellationToken);
                return ReceivedMessage.Fail("Message is too large.");
            }

            writer.Write(buffer.AsSpan(0, result.Count));

            if (result.EndOfMessage)
            {
                return ReceivedMessage.Ok(writer.WrittenMemory);
            }
        }
    }

    private static async Task DrainMessageAsync(
        WebSocket socket,
        WebSocketReceiveResult currentResult,
        byte[] buffer,
        CancellationToken cancellationToken)
    {
        var result = currentResult;
        while (!result.EndOfMessage && socket.State == WebSocketState.Open)
        {
            result = await socket.ReceiveAsync(buffer, cancellationToken);
        }
    }

    private async Task SendPushAsync<T>(
        WebSocket socket,
        SemaphoreSlim sendLock,
        T message,
        string client,
        CancellationToken cancellationToken)
    {
        try
        {
            await SendJsonAsync(socket, sendLock, message, cancellationToken);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // Die Verbindung schliesst gerade - eine verlorene Vibration oder ein Dateiangebot ist
            // dann egal, das Angebot kommt beim naechsten Verbinden erneut.
            logger.LogDebug(ex, "Dropped push message for closing WebSocket client {Client}.", client);
        }
    }

    private static async Task SendJsonAsync<T>(
        WebSocket socket,
        SemaphoreSlim sendLock,
        T message,
        CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);

        await sendLock.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private sealed record ReceivedMessage(
        ReadOnlyMemory<byte>? Payload,
        RemoteActionResponse? ErrorResponse)
    {
        public static ReceivedMessage Ok(ReadOnlyMemory<byte> payload) => new(payload, null);

        public static ReceivedMessage Fail(string error) => new(null, RemoteActionResponse.Fail(error));
    }

    // Ein Zaehler pro Verbindung genuegt: HandleAsync verarbeitet die Nachrichten einer
    // Verbindung ohnehin seriell, daher ist keine Synchronisierung noetig.
    private sealed class FixedWindowRateLimiter(TimeProvider timeProvider, int limit, TimeSpan window)
    {
        private DateTimeOffset windowStart = timeProvider.GetUtcNow();
        private int messagesInWindow;

        public bool TryAcquire()
        {
            var now = timeProvider.GetUtcNow();
            if (now - windowStart >= window)
            {
                windowStart = now;
                messagesInWindow = 0;
            }

            messagesInWindow++;
            return messagesInWindow <= limit;
        }
    }
}
