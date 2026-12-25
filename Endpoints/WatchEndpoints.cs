using System.Text.Json;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Endpoints;

internal static class WatchEndpoints
{
    private const int MaxSizeBytes = 8 * 1024;

    // Wie GET /processes, dazu das Recht, das auch "notifyDevices" am Geraet braucht.
    private const DevicePermissions Required = DevicePermissions.System | DevicePermissions.Notifications;

    // "Sag mir Bescheid, wenn ..." - jedes Geraet sieht und aendert nur seine eigenen.
    internal static void MapWatchEndpoints(this WebApplication app)
    {
        app.MapGet("/watches", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, Required, originOptional: true) is not { } deviceId)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(
                new { watches = context.RequestServices.GetRequiredService<WatchService>().List(deviceId) },
                context.RequestAborted);
        });

        app.MapPut("/watches/{id:guid}", async (HttpContext context, Guid id) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, Required) is not { } deviceId)
            {
                return;
            }

            if (context.Request.ContentLength is not (> 0 and <= MaxSizeBytes))
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            PcWatch? watch;
            try
            {
                watch = await JsonSerializer.DeserializeAsync<PcWatch>(
                    context.Request.Body, JsonSerializerOptions.Web, context.RequestAborted);
            }
            catch (JsonException)
            {
                watch = null;
            }

            var error = watch is null
                ? "Invalid watch."
                : context.RequestServices.GetRequiredService<WatchService>().Add(deviceId, watch with { Id = id });
            if (error is null)
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error }, context.RequestAborted);
        });

        app.MapDelete("/watches/{id:guid}", async (HttpContext context, Guid id) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, Required) is not { } deviceId)
            {
                return;
            }

            context.Response.StatusCode = context.RequestServices.GetRequiredService<WatchService>().Remove(deviceId, id)
                ? StatusCodes.Status204NoContent
                : StatusCodes.Status404NotFound;
        });
    }
}
