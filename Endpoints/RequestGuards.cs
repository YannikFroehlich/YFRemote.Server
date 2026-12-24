using System.Net;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Endpoints;

internal static class RequestGuards
{
    // WebSocket-Handshakes unterliegen nicht der Same-Origin-Policy des Browsers, daher muss der
    // Origin-Header hier selbst geprueft werden, um Steuerbefehle von fremden Webseiten zu verhindern.
    internal static bool IsAllowedOrigin(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin))
        {
            return false;
        }

        var expectedOrigin = $"{request.Scheme}://{request.Host}";
        return string.Equals(origin, expectedOrigin, StringComparison.OrdinalIgnoreCase);
    }

    // Durch den ADB-Tunnel kommt ein USB-Geraet lokal und mit seinem festen Port im Host an.
    internal static bool IsUsbTunnel(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } remoteIp
        && IPAddress.IsLoopback(remoteIp)
        && context.Request.Host.Port == IUsbBridgeState.UsbDevicePort;

    internal static string? GetBearerToken(HttpRequest request)
    {
        const string bearerPrefix = "Bearer ";
        var authorization = request.Headers.Authorization.ToString();

        if (!authorization.StartsWith(bearerPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = authorization[bearerPrefix.Length..].Trim();
        return token.Length == 0 ? null : token;
    }

    internal static Task WriteOriginRejectedAsync(HttpResponse response)
    {
        response.StatusCode = StatusCodes.Status403Forbidden;
        return response.WriteAsync("Origin not allowed.");
    }

    // Gemeinsamer Einlass der Bearer-Token-Endpunkte (/files, /clipboard/*): 403 ohne passenden
    // Origin, 401 ohne gueltiges Token. Liefert die Geraete-ID, oder null, wenn die Ablehnung schon
    // geschrieben ist. originOptional erlaubt einen fehlenden Origin (Same-Origin-GET), nie einen
    // fremden. 403 auch, wenn dem Geraet das Recht dafuer fehlt.
    // /ws und DELETE /pair pruefen bewusst selbst (Token-Quelle, Logs, Antworttexte).
    internal static async Task<Guid?> AuthorizePairedDeviceAsync(
        HttpContext context,
        DevicePermissions required,
        bool originOptional = false)
    {
        var originPresent = context.Request.Headers.Origin.Count > 0;
        if ((originPresent || !originOptional) && !IsAllowedOrigin(context.Request))
        {
            await WriteOriginRejectedAsync(context.Response);
            return null;
        }

        var pairingService = context.RequestServices.GetRequiredService<PairingService>();
        if (!pairingService.TryValidateToken(GetBearerToken(context.Request), out var deviceId, out var permissions))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return null;
        }

        if (!permissions.HasFlag(required))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync(RemoteActionHandler.NotAllowedError);
            return null;
        }

        return deviceId;
    }

    // Einlass der Medien-WebSockets vom Geraet (/microphone/ws, /camera/ws): das Token steht im Query,
    // weil ein Browser-WebSocket keine Header setzen kann. Die Android-App schickt nicht immer einen Origin.
    internal static async Task<Guid?> AuthorizeStreamSocketAsync(
        HttpContext context,
        string stream,
        string token,
        DevicePermissions required)
    {
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("YFRemote.Server");
        if (context.Request.Headers.Origin.Count > 0 && !IsAllowedOrigin(context.Request))
        {
            logger.LogWarning(
                "{Stream} rejected: disallowed Origin {Origin} from {RemoteIp}.",
                stream,
                // Ohne Zeilenumbrueche: fremder Text darf keine eigenen Protokollzeilen erzeugen.
                context.Request.Headers.Origin.ToString().Replace("\r", "").Replace("\n", ""),
                context.Connection.RemoteIpAddress);
            await WriteOriginRejectedAsync(context.Response);
            return null;
        }

        var pairing = context.RequestServices.GetRequiredService<PairingService>();
        if (!pairing.TryValidateToken(token, out var deviceId, out var permissions))
        {
            logger.LogWarning(
                "{Stream} rejected: invalid pairing token from {RemoteIp}.", stream, context.Connection.RemoteIpAddress);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsync("Pairing required.");
            return null;
        }

        if (!permissions.HasFlag(required))
        {
            logger.LogWarning("{Stream} rejected: device {DeviceId} lacks {Permission}.", stream, deviceId, required);
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync(RemoteActionHandler.NotAllowedError);
            return null;
        }

        return deviceId;
    }
}
