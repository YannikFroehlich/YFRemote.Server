using YFRemote.Server.Models;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler
{
    // Ohne mode wird umgeschaltet; value ist die Helligkeit eines Lichts in Prozent.
    private RemoteActionResponse HandleHomeAssistant(RemoteActionRequest request)
    {
        if (homeAssistant is null)
        {
            return Fail("Home Assistant is not supported.");
        }

        if (!HomeAssistantService.IsSupportedEntity(request.Id))
        {
            return Fail("Action 'homeAssistant' requires the id of a light, switch, scene, script, fan or media player.");
        }

        if (request.Value is { } value
            && (value is not (>= 1 and <= 100) || !request.Id!.StartsWith("light.", StringComparison.Ordinal)))
        {
            return Fail("Action 'homeAssistant' takes a brightness of 1 to 100 for lights only.");
        }

        bool? on;
        switch (request.Mode?.Trim().ToLowerInvariant())
        {
            case null or "toggle":
                on = null;
                break;
            case "on":
                on = true;
                break;
            case "off":
                on = false;
                break;
            default:
                return Fail($"Unsupported Home Assistant mode: {request.Mode}");
        }

        homeAssistant.SwitchAsync(request.Id!, on, (int?)request.Value).GetAwaiter().GetResult();
        return RemoteActionResponse.Ok();
    }
}
