using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Endpoints;

internal static class VirtualDisplayEndpoints
{
    private const int DefaultWidth = 1920;
    private const int DefaultHeight = 1080;
    private const int DefaultRefreshRate = 60;

    internal static void MapVirtualDisplayEndpoints(this WebApplication app)
    {
        app.MapGet("/display/virtual", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Screen, originOptional: true) is not { } deviceId)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IVirtualDisplayService>() is not { } service)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            await context.Response.WriteAsJsonAsync(ToResponse(service.GetStatus(), deviceId), context.RequestAborted);
        });

        app.MapPost("/display/virtual", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Screen, originOptional: true) is not { } deviceId)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IVirtualDisplayService>() is not { } service)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            StartVirtualDisplayBody? body = null;
            if (context.Request.ContentLength is not 0)
            {
                try
                {
                    body = await context.Request.ReadFromJsonAsync<StartVirtualDisplayBody>(context.RequestAborted);
                }
                catch
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }
            }

            var request = new VirtualDisplayRequest(
                body?.Width ?? DefaultWidth,
                body?.Height ?? DefaultHeight,
                body?.RefreshRate ?? DefaultRefreshRate,
                VirtualDisplayPositions.Normalize(body?.Position),
                deviceId.ToString());

            try
            {
                var status = await service.StartAsync(request, context.RequestAborted);
                await context.Response.WriteAsJsonAsync(ToResponse(status, deviceId), context.RequestAborted);
            }
            catch (VirtualDisplayUnavailableException exception)
            {
                app.Logger.LogWarning(exception, "Virtueller Monitor nicht verfuegbar.");
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(
                    new
                    {
                        error = service.IsDriverInstalled ? "unavailable" : "driver_missing",
                        message = exception.Message,
                    },
                    context.RequestAborted);
            }
        });

        app.MapPost("/display/virtual/heartbeat", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Screen, originOptional: true) is not { } deviceId)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IVirtualDisplayService>() is not { } service)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            context.Response.StatusCode = service.Heartbeat(deviceId.ToString())
                ? StatusCodes.Status204NoContent
                : StatusCodes.Status404NotFound;
        });

        app.MapPost("/display/virtual/configure-120hz", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Screen, originOptional: true) is not { } deviceId)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IVirtualDisplayService>() is not { } service)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            try
            {
                var status = await service.ConfigureHighRefreshAsync(context.RequestAborted);
                await context.Response.WriteAsJsonAsync(ToResponse(status, deviceId), context.RequestAborted);
            }
            catch (VirtualDisplayUnavailableException exception)
            {
                app.Logger.LogWarning(exception, "120-Hz-Konfiguration fuer virtuellen Monitor fehlgeschlagen.");
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                await context.Response.WriteAsJsonAsync(
                    new
                    {
                        error = "configure_failed",
                        message = exception.Message,
                    },
                    context.RequestAborted);
            }
        });

        app.MapDelete("/display/virtual", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.Screen, originOptional: true) is not { } deviceId)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            if (context.RequestServices.GetService<IVirtualDisplayService>() is not { } service)
            {
                context.Response.StatusCode = StatusCodes.Status501NotImplemented;
                return;
            }

            // Verlaesst ein Geraet den Tab, nimmt es nur seinen eigenen Monitor mit; der Stopp-Knopf
            // schickt kein "own" und entfernt ihn immer.
            service.Stop(context.Request.Query.ContainsKey("own") ? deviceId.ToString() : null);
            context.Response.StatusCode = StatusCodes.Status204NoContent;
        });
    }

    private static object ToResponse(VirtualDisplayStatus status, Guid deviceId) => new
    {
        driverInstalled = status.DriverInstalled,
        active = status.Active,
        monitorId = status.MonitorId,
        width = status.Width,
        height = status.Height,
        refreshRate = status.RefreshRate,
        position = status.Position,
        highRefreshConfigured = status.HighRefreshConfigured,
        owned = status.OwnerDeviceId == deviceId.ToString(),
        supportedModes = status.SupportedModes.Select(mode => new
        {
            width = mode.Width,
            height = mode.Height,
            maxRefreshRate = mode.MaxRefreshRate,
        }),
    };

    private sealed record StartVirtualDisplayBody(int? Width, int? Height, int? RefreshRate, string? Position);
}
