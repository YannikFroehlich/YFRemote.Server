using System.Net.WebSockets;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Endpoints;

internal static class MicrophoneEndpoints
{
    private const int DefaultSampleRate = 48000;
    private const int MinSampleRate = 8000;
    private const int MaxSampleRate = 96000;
    private const int DefaultChannels = 1;
    private const int MaxFrameBytes = 65536;

    internal static void MapMicrophoneEndpoints(this WebApplication app)
    {
        app.MapGet("/microphone/status", async (HttpContext context) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Screen, originOptional: true) is null)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IMicrophoneOutput>() is not { } output)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            var status = output.GetStatus();
            await context.Response.WriteAsJsonAsync(
                new { status.Available, status.DeviceName, status.Active, status.InputName },
                context.RequestAborted);
        });

        // Map statt MapGet: ueber HTTP/2 (HTTPS im Browser) kommt ein WebSocket als CONNECT.
        app.Map("/microphone/ws", async (HttpContext context, int? sampleRate, int? channels) =>
        {
            var token = context.Request.Query["token"].ToString();
            var pairing = context.RequestServices.GetRequiredService<PairingService>();
            if (await RequestGuards.AuthorizeStreamSocketAsync(context, "Microphone", token, DevicePermissions.Screen) is not { } deviceId)
            {
                return;
            }

            if (context.RequestServices.GetService<IMicrophoneOutput>() is not { } output)
            {
                app.Logger.LogWarning("Microphone WebSocket rejected: IMicrophoneOutput is not registered.");
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                app.Logger.LogWarning("Microphone WebSocket rejected: non-WebSocket request from {DeviceId}.", deviceId);
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var rate = Math.Clamp(sampleRate ?? DefaultSampleRate, MinSampleRate, MaxSampleRate);
            var ch = Math.Clamp(channels ?? DefaultChannels, 1, 2);

            IMicrophoneSession session;
            try
            {
                session = await output.OpenAsync(rate, ch, context.RequestAborted);
            }
            catch (MicrophoneUnavailableException exception)
            {
                app.Logger.LogWarning(
                    "Microphone WebSocket rejected for {DeviceId}: {Reason}",
                    deviceId,
                    exception.Message);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
                return;
            }
            catch (Exception exception)
            {
                app.Logger.LogError(
                    exception,
                    "Microphone output failed to open for {DeviceId} ({SampleRate} Hz, {Channels} ch).",
                    deviceId,
                    rate,
                    ch);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
                return;
            }

            await using (session)
            {
                using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                using var registration = context.RequestServices
                    .GetRequiredService<WebSocketConnectionRegistry>()
                    .Register(deviceId, streamCts);
                var aborted = streamCts.Token;

                if (!pairing.TryValidateToken(token, out _, out var currentPermissions)
                    || !currentPermissions.HasFlag(DevicePermissions.Screen))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                app.Logger.LogInformation(
                    "Microphone stream started from {DeviceId} ({SampleRate} Hz, {Channels} ch -> {DeviceName}).",
                    deviceId,
                    rate,
                    ch,
                    session.DeviceName);

                var buffer = new byte[MaxFrameBytes];
                try
                {
                    while (socket.State == WebSocketState.Open && !aborted.IsCancellationRequested)
                    {
                        var result = await socket.ReceiveAsync(buffer, aborted);
                        if (result.MessageType == WebSocketMessageType.Close)
                        {
                            break;
                        }

                        if (result.MessageType == WebSocketMessageType.Binary && result.Count > 0)
                        {
                            await session.WriteAsync(buffer.AsMemory(0, result.Count), aborted);
                        }
                    }
                }
                catch (OperationCanceledException) when (aborted.IsCancellationRequested)
                {
                }
                catch (WebSocketException)
                {
                }
                finally
                {
                    if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    {
                        try
                        {
                            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None);
                        }
                        catch
                        {
                        }
                    }
                }
            }
        });
    }
}
