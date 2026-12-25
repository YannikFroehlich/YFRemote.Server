using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Endpoints;

internal static class HomeAssistantEndpoints
{
    internal static void MapHomeAssistantEndpoints(this WebApplication app)
    {
        // Was ein eigener Button per "homeAssistant" schalten darf - fuer die Vorschlaege im Button-Editor.
        app.MapGet("/homeassistant/entities", async context =>
        {
            if (await RequestGuards.AuthorizePairedDeviceAsync(context, DevicePermissions.System, originOptional: true) is null)
            {
                return;
            }

            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var entities = await context.RequestServices.GetRequiredService<HomeAssistantService>().ListAsync();
                await context.Response.WriteAsJsonAsync(new { entities }, context.RequestAborted);
            }
            catch (NotSupportedException exception)
            {
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                await context.Response.WriteAsJsonAsync(new { error = exception.Message }, context.RequestAborted);
            }
        });
    }
}
