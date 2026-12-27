using System.Net.WebSockets;
using System.Threading.Channels;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Endpoints;

internal static class CameraEndpoints
{
    private const int MaxFrameBytes = 4 * 1024 * 1024;

    // Dasselbe Recht wie das Handy-Mikrofon.
    private const DevicePermissions Permission = DevicePermissions.Screen;

    internal static void MapCameraEndpoints(this WebApplication app)
    {
        app.MapGet("/camera/status", async (HttpContext context) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, Permission, originOptional: true) is null)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IVirtualCamera>() is not { } camera)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            await context.Response.WriteAsJsonAsync(camera.GetStatus(), context.RequestAborted);
        });

        // Map statt MapGet: ueber HTTP/2 (HTTPS im Browser) kommt ein WebSocket als CONNECT.
        // Jede Nachricht ist ein Byte Lage (0-3 Vierteldrehungen, +4 gespiegelt) und dahinter ein JPEG.
        app.Map("/camera/ws", async (HttpContext context) =>
        {
            // Die Android-App schickt das Token im Header, damit es in keiner Adresse steht; ein
            // Browser-WebSocket kann keine Header setzen.
            var token = RequestGuards.GetBearerToken(context.Request) ?? context.Request.Query["token"].ToString();
            if (await RequestGuards.AuthorizeStreamSocketAsync(context, "Camera", token, Permission) is not { } deviceId)
            {
                return;
            }

            if (context.RequestServices.GetService<IVirtualCamera>() is not { } camera)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var query = context.Request.Query;
            if (VirtualCameraFormat.TryCreate(query["height"], query["fps"]) is not { } format)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            IVirtualCameraSession session;
            try
            {
                session = await camera.OpenAsync(format, context.RequestAborted);
            }
            catch (CameraUnavailableException exception)
            {
                app.Logger.LogWarning("Camera stream rejected for {DeviceId}: {Reason}.", deviceId, exception.Message);
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
                return;
            }

            using (session)
            {
                using var streamCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                using var registration = context.RequestServices
                    .GetRequiredService<WebSocketConnectionRegistry>()
                    .Register(deviceId, streamCts);

                // Nach dem Registrieren noch einmal: sonst liefe ein gerade entkoppeltes Geraet weiter.
                if (!context.RequestServices.GetRequiredService<PairingService>()
                        .TryValidateToken(token, out _, out var permissions) || !permissions.HasFlag(Permission))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                app.Logger.LogInformation("Camera stream started from {DeviceId}: {Format}.", deviceId, format);
                var status = WebSocketCloseStatus.NormalClosure;
                try
                {
                    status = await ReceiveAsync(socket, session, streamCts.Token);
                }
                catch (Exception exception) when (exception is OperationCanceledException or WebSocketException)
                {
                }

                app.Logger.LogInformation("Camera stream from {DeviceId} ended.", deviceId);
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    try
                    {
                        await socket.CloseOutputAsync(status, null, CancellationToken.None);
                    }
                    catch (WebSocketException)
                    {
                    }
                }
            }
        });
    }

    private static async Task<WebSocketCloseStatus> ReceiveAsync(
        WebSocket socket, IVirtualCameraSession session, CancellationToken cancellationToken)
    {
        // Kommt der PC nicht nach, zaehlt nur das neueste Bild; sonst wuechse die Verzoegerung.
        var frames = Channel.CreateBounded<byte[]>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest });
        var writing = Task.Run(
            async () =>
            {
                await foreach (var frame in frames.Reader.ReadAllAsync(cancellationToken))
                {
                    session.Write(frame.AsMemory(1), frame[0]);
                }
            },
            cancellationToken);
        try
        {
            var status = await ReadFramesAsync(socket, frames.Writer, writing, cancellationToken);
            frames.Writer.Complete();
            await writing;
            return status;
        }
        catch (InvalidDataException)
        {
            return WebSocketCloseStatus.InvalidPayloadData;
        }
        finally
        {
            frames.Writer.TryComplete();
        }
    }

    // Endet auch, sobald das Schreiben an einem Bild gescheitert ist.
    private static async Task<WebSocketCloseStatus> ReadFramesAsync(
        WebSocket socket, ChannelWriter<byte[]> frames, Task writing, CancellationToken cancellationToken)
    {
        var buffer = new byte[256 * 1024];
        var length = 0;
        while (!writing.IsFaulted)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(length), cancellationToken);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return WebSocketCloseStatus.NormalClosure;
            }

            length += result.Count;
            if (!result.EndOfMessage)
            {
                if (length == buffer.Length)
                {
                    if (length >= MaxFrameBytes)
                    {
                        return WebSocketCloseStatus.MessageTooBig;
                    }

                    Array.Resize(ref buffer, length * 2);
                }

                continue;
            }

            if (length > 1)
            {
                frames.TryWrite(buffer[..length]);
            }

            length = 0;
        }

        return WebSocketCloseStatus.InvalidPayloadData;
    }
}
