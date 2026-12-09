using System.Text.Json;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Endpoints;

internal static class LayoutEndpoints
{
    // Wie die Grenze beim JSON-Import im Client.
    private const int MaxSizeBytes = 1_000_000;

    // Beides nur mit Vollzugriff: Makros koennen Passwoerter enthalten, und ein Geraet mit wenig
    // Rechten koennte sonst einem mit Vollzugriff ein Makro unterschieben.
    internal static void MapLayoutEndpoints(this WebApplication app)
    {
        app.MapGet("/layouts", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All, originOptional: true) is null)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetRequiredService<LayoutStore>().Load() is not { } layouts)
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            context.Response.Headers.ETag = layouts.ETag;
            context.Response.ContentType = "application/json";
            await context.Response.Body.WriteAsync(layouts.Content, context.RequestAborted);
        });

        // If-Match nennt den Stand, auf dem die Aenderung aufbaut; ohne darf noch keiner gespeichert
        // sein. 412, wenn ein anderes Geraet schneller war.
        app.MapPut("/layouts", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All) is not { } deviceId)
            {
                return;
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await context.Request.Body.ReadAsync(chunk, context.RequestAborted)) > 0)
            {
                if (buffer.Length + read > MaxSizeBytes)
                {
                    context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                    return;
                }

                buffer.Write(chunk, 0, read);
            }

            var content = buffer.ToArray();
            if (!IsJsonObject(content))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }

            var ifMatch = context.Request.Headers.IfMatch.ToString();
            var etag = context.RequestServices.GetRequiredService<LayoutStore>()
                .Save(content, ifMatch.Length == 0 ? null : ifMatch);
            if (etag is null)
            {
                context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
                return;
            }

            context.Response.Headers.ETag = etag;
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            context.RequestServices.GetService<WebSocketConnectionRegistry>()
                ?.PushToOthers(deviceId, new LayoutsChangedMessage());
        });
    }

    private static bool IsJsonObject(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
