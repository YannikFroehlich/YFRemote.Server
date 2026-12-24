using System.Text.Json;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Endpoints;

internal static class AutomationEndpoints
{
    private const int MaxSizeBytes = 64 * 1024;

    // Alles nur mit Vollzugriff, wie /layouts: die Schritte laufen spaeter ohne Rechtepruefung.
    internal static void MapAutomationEndpoints(this WebApplication app)
    {
        app.MapGet("/automations", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All, originOptional: true) is null)
            {
                return;
            }

            var service = context.RequestServices.GetRequiredService<AutomationService>();
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsJsonAsync(
                new
                {
                    automations = service.List().Select(automation => new
                    {
                        automation.Id,
                        automation.Name,
                        automation.Enabled,
                        automation.Trigger,
                        automation.Steps,
                        LastRun = service.LastRun(automation.Id)?.At,
                        LastError = service.LastRun(automation.Id)?.Error,
                    }),
                    devices = context.RequestServices.GetRequiredService<PairingService>().GetPairedDevices()
                        .Select(device => new { device.Id, device.Name }),
                },
                AutomationService.JsonOptions,
                context.RequestAborted);
        });

        app.MapPut("/automations/{id:guid}", async (HttpContext context, Guid id) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All) is null)
            {
                return;
            }

            if (context.Request.ContentLength is not (> 0 and <= MaxSizeBytes))
            {
                context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            Automation? automation;
            try
            {
                automation = await JsonSerializer.DeserializeAsync<Automation>(
                    context.Request.Body, AutomationService.JsonOptions, context.RequestAborted);
            }
            catch (JsonException)
            {
                automation = null;
            }

            var error = automation is null
                ? "Invalid automation."
                : context.RequestServices.GetRequiredService<AutomationService>().Save(automation with { Id = id });
            if (error is null)
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error }, context.RequestAborted);
        });

        app.MapDelete("/automations/{id:guid}", async (HttpContext context, Guid id) =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.All) is null)
            {
                return;
            }

            context.Response.StatusCode = context.RequestServices.GetRequiredService<AutomationService>().Remove(id)
                ? StatusCodes.Status204NoContent
                : StatusCodes.Status404NotFound;
        });
    }
}
