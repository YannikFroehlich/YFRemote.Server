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
    // durchgehenden Flut (Bug oder Missbrauch). Bewegen/Scrollen sendet pro Animationsframe eine
    // Nachricht (~60-120/s bei hoher Bildwiederholrate), daher deutlich darüber ansetzen.
    internal const int MaxMessagesPerRateLimitWindow = 120;
    // Stiftdaten im Zeichentablett laufen auf 120-240-Hz-Displays gleichmaessig alle ~8 ms, damit
    // Programme wie Paint glatte Kurven statt eckiger Bursts zeichnen.
    internal const int MaxPenMessagesPerRateLimitWindow = 300;
    private static readonly TimeSpan RateLimitWindow = TimeSpan.FromSeconds(1);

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
        bool mediaOnly = false,
        Guid? deviceId = null,
        bool background = false)
    {
        logger.LogInformation("WebSocket client connected: {Client}", client);

        var rateLimiter = new FixedWindowRateLimiter(timeProvider, MaxMessagesPerRateLimitWindow, RateLimitWindow);
        var penRateLimiter = new FixedWindowRateLimiter(timeProvider, MaxPenMessagesPerRateLimitWindow, RateLimitWindow);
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
            MediaOnly = mediaOnly,
            DeviceId = deviceId
        };
        // Ein Geraet mit "Nur Medien" darf die Datei ohnehin nicht laden. Die Hintergrundverbindung der
        // Android-App wartet nur aufs Klingeln: ohne Medienstatus und Angebote, sonst fragte der PC den
        // Medienstatus ab, solange das Handy an ist, und weckte es jede Sekunde.
        void OnFileOffered(FileOfferMessage offer) =>
            _ = SendPushAsync(socket, sendLock, offer, client, cancellationToken);
        var offers = !mediaOnly && !background;
        if (offers)
        {
            fileOfferService.Offered += OnFileOffered;
        }
        // Jedes Geraet soll den Termin sehen und abbrechen koennen, nicht nur das, das ihn gesetzt hat.
        void OnShutdownTimerChanged(string? changedBy) =>
            _ = SendPushAsync(socket, sendLock, shutdownTimer!.Status, client, cancellationToken);
        if (shutdownTimer is not null && !background)
        {
            shutdownTimer.Changed += OnShutdownTimerChanged;
        }
        using var mediaSubscription = background ? null : mediaStatus?.Subscribe(status =>
            _ = SendPushAsync(socket, sendLock, status, client, cancellationToken));
        void OnPushRequested(Guid requested, object message)
        {
            if (requested == deviceId)
            {
                _ = SendPushAsync(socket, sendLock, message, client, cancellationToken);
            }
        }
        if (connectionRegistry is not null)
        {
            connectionRegistry.PushRequested += OnPushRequested;
        }

        try
        {
            await SendJsonAsync(socket, sendLock, new AccessMessage(mediaOnly), cancellationToken);

            // Ein Geraet, das sich erst nach der Freigabe verbindet, soll die Datei trotzdem sehen.
            if (offers && fileOfferService.Current is { } currentOffer)
            {
                await SendJsonAsync(socket, sendLock, currentOffer, cancellationToken);
            }

            if (!background && shutdownTimer?.Status is { RemainingSeconds: not null } timerStatus)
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
                var activeLimiter = IsPenMessage(receivedMessage.Payload) ? penRateLimiter : rateLimiter;
                if (!activeLimiter.TryAcquire())
                {
                    logger.LogWarning("WebSocket client {Client} exceeded the message rate limit.", client);
                    response = RemoteActionResponse.Fail("Rate limit exceeded.") with
                    {
                        RequestId = TryReadRequestId(receivedMessage.Payload)
                    };
                }
                else
                {
                    response = receivedMessage.ErrorResponse
                        ?? HandleMessage(receivedMessage.Payload!.Value, session);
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
            fileOfferService.Offered -= OnFileOffered;
            if (connectionRegistry is not null)
            {
                connectionRegistry.PushRequested -= OnPushRequested;
            }
            if (shutdownTimer is not null)
            {
                shutdownTimer.Changed -= OnShutdownTimerChanged;
            }
            logger.LogInformation("WebSocket client disconnected: {Client}", client);
        }
    }

    private RemoteActionResponse HandleMessage(ReadOnlyMemory<byte> message, RemoteActionSession session)
    {
        var json = Encoding.UTF8.GetString(message.Span);
        logger.LogDebug("Received WebSocket action payload: {Payload}", json);

        try
        {
            var request = JsonSerializer.Deserialize<RemoteActionRequest>(json, JsonOptions);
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
        catch (JsonException ex)
        {
            logger.LogWarning(ex, "Invalid WebSocket JSON payload.");
            return RemoteActionResponse.Fail("Invalid JSON.");
        }
    }

    private static bool IsPenMessage(ReadOnlyMemory<byte>? payload)
    {
        if (payload is null || payload.Value.IsEmpty)
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(payload.Value.Span);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    return false;
                }

                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    var isType = reader.ValueTextEquals("type"u8);
                    if (!reader.Read())
                    {
                        return false;
                    }

                    if (isType)
                    {
                        return reader.TokenType == JsonTokenType.String
                            && string.Equals(reader.GetString(), "pen", StringComparison.OrdinalIgnoreCase);
                    }

                    reader.Skip();
                }
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    // Die requestId gehoert auch in die Ablehnung, sonst wartet der Client auf die Antwort zu
    // einem Makro-Schritt, die nie kommt.
    private static string? TryReadRequestId(ReadOnlyMemory<byte>? payload)
    {
        if (payload is null)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<RemoteActionRequest>(payload.Value.Span, JsonOptions)?.RequestId;
        }
        catch (JsonException)
        {
            return null;
        }
    }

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
