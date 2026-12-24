using System.Net.WebSockets;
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
        // Jede Nachricht ist ein Byte Drehung (0-3 Vierteldrehungen) und dahinter ein JPEG.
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

            IVirtualCameraSession session;
            try
            {
                session = await camera.OpenAsync(context.RequestAborted);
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
                app.Logger.LogInformation("Camera stream started from {DeviceId}.", deviceId);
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
        var buffer = new byte[256 * 1024];
        var length = 0;
        while (true)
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
                try
                {
                    session.Write(buffer.AsMemory(1, length - 1), buffer[0]);
                }
                catch (InvalidDataException)
                {
                    return WebSocketCloseStatus.InvalidPayloadData;
                }
            }

            length = 0;
        }
    }
}
