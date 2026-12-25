using YFRemote.Server.Configuration;
using YFRemote.Server.Endpoints;
using YFRemote.Server.Models;

namespace YFRemote.Server.Updates;

internal static class UpdateEndpoints
{
    // Nur mit Vollzugriff: ein Update startet YFRemote neu und trennt dabei alle Geraete.
    internal static void MapUpdateEndpoints(this WebApplication app)
    {
        app.MapGet("/update", async (HttpContext context, UpdateService updates) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All, originOptional: true) is null)
            {
                return;
            }

            await updates.CheckAsync(onlyIfStale: true);
            await WriteAsync(context, updates);
        });

        // Antwortet, sobald das Update bereitliegt oder gescheitert ist. Trennt sich das Geraet vorher,
        // laeuft die Installation weiter.
        app.MapPost("/update", async (HttpContext context, UpdateService updates) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All) is null)
            {
                return;
            }

            await updates.InstallAsync(atPc: false);
            await WriteAsync(context, updates);
        });
    }

    private static async Task WriteAsync(HttpContext context, UpdateService updates)
    {
        if (!updates.CanUpdate)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        await context.Response.WriteAsJsonAsync(
            new
            {
                version = updates.CurrentVersion,
                available = updates.AvailableVersion,
                installing = updates.IsInstalling,
                needsPc = UpdateService.NeedsConfirmation,
                // Liess sich ein Update nicht einspielen, laeuft wieder die alte Version, neu gestartet und ohne Error.
                failed = updates.Error is not null
                    || (!updates.IsInstalling
                        && updates.AvailableVersion is { } version
                        && version == UserSettingsStore.GetAttemptedUpdate()),
            },
            context.RequestAborted);
    }
}
