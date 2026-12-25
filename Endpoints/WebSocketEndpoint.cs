using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Endpoints;

internal static class WebSocketEndpoint
{
    internal static void MapWebSocketEndpoint(this WebApplication app)
    {
        app.Map("/ws", async context =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsync("WebSocket connection required.");
                return;
            }

            if (!RequestGuards.IsAllowedOrigin(context.Request))
            {
                app.Logger.LogWarning(
                    "Rejected WebSocket handshake with disallowed Origin '{Origin}' from {RemoteAddress}.",
                    context.Request.Headers.Origin.ToString(),
                    context.Connection.RemoteIpAddress);
                await RequestGuards.WriteOriginRejectedAsync(context.Response);
                return;
            }

            var pairingService = context.RequestServices.GetRequiredService<PairingService>();
            var token = context.Request.Query["token"].ToString();
            if (!pairingService.TryValidateToken(token, out var deviceId))
            {
                app.Logger.LogWarning(
                    "Rejected WebSocket handshake with invalid pairing token from {RemoteAddress}.",
                    context.Connection.RemoteIpAddress);
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Pairing required.");
                return;
            }

            var connectionRegistry = context.RequestServices.GetRequiredService<WebSocketConnectionRegistry>();
            var handler = context.RequestServices.GetRequiredService<YFRemoteWebSocketHandler>();

            // Ein eigener CancellationTokenSource statt direkt context.RequestAborted, damit ein
            // Entkoppeln des Geräts (Tray oder DELETE /pair) diese Verbindung gezielt beenden kann,
            // ohne auf ein Schließen durch den Client warten zu müssen.
            using var connectionCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
            // background=1: Hintergrundverbindung der Android-App, die nur aufs Klingeln wartet.
            var background = context.Request.Query["background"] == "1";
            using var registration = connectionRegistry.Register(deviceId, connectionCts, background);

            // Erneut prüfen: wurde das Gerät zwischen TryValidateToken und Register entkoppelt oder
            // eingeschränkt, hat CloseConnections diese Verbindung noch nicht gesehen.
            if (!pairingService.TryValidateToken(token, out _, out var permissions))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsync("Pairing required.");
                return;
            }

            pairingService.SetConnectionType(deviceId, RequestGuards.IsUsbTunnel(context));

            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var client = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var deviceName = pairingService.GetPairedDevices().FirstOrDefault(device => device.Id == deviceId)?.Name;
            try
            {
                await handler.HandleAsync(socket, client, connectionCts.Token, deviceName, permissions, deviceId, background);
            }
            finally
            {
                pairingService.MarkSeen(deviceId);
            }
        });
    }
}
