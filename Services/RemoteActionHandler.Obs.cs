using System.Text.Json.Nodes;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler
{
    // Wie Voicemeeter: OBS wird nur gefragt, solange ein Geraet den Tab "OBS" offen hat.
    private RemoteActionResponse HandleObsWatch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (obsStatus is null || session is null)
        {
            return Fail("OBS is not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'obs' requires enabled.");
        }

        if (!enabled)
        {
            session.ObsSubscription?.Dispose();
            session.ObsSubscription = null;
        }
        else
        {
            session.ObsSubscription ??= obsStatus.Subscribe(session.PushObs);
        }

        return RemoteActionResponse.Ok();
    }

    // Nur diese festen Anfragen, keine freie obs-websocket-Anfrage: die koennte Profile und
    // Szenensammlungen loeschen, Aufnahmepfade setzen oder OBS-Einstellungen aendern.
    private RemoteActionResponse HandleObsScene(RemoteActionRequest request)
    {
        if (!IsObsName(request.Name))
        {
            return Fail("Action 'obsScene' requires a scene name.");
        }

        return SendObs("SetCurrentProgramScene", new JsonObject { ["sceneName"] = request.Name });
    }

    // Ohne mode wird umgeschaltet. Pausieren gibt es nur fuer die Aufnahme, Speichern nur fuer den
    // Wiederholungspuffer.
    private RemoteActionResponse HandleObsOutput(RemoteActionRequest request, string output)
    {
        var requestType = (request.Mode?.Trim().ToLowerInvariant(), output) switch
        {
            (null or "toggle", _) => $"Toggle{output}",
            ("start", _) => $"Start{output}",
            ("stop", _) => $"Stop{output}",
            ("pause", "Record") => "PauseRecord",
            ("resume", "Record") => "ResumeRecord",
            ("togglepause", "Record") => "ToggleRecordPause",
            ("save", "ReplayBuffer") => "SaveReplayBuffer",
            _ => null
        };

        return requestType is null
            ? Fail($"Unsupported OBS {output.ToLowerInvariant()} mode: {request.Mode}")
            : SendObs(requestType, null);
    }

    // Ohne muted wird umgeschaltet.
    private RemoteActionResponse HandleObsMute(RemoteActionRequest request)
    {
        if (!IsObsName(request.Name))
        {
            return Fail("Action 'obsMute' requires an input name.");
        }

        return request.Muted is { } muted
            ? SendObs("SetInputMute", new JsonObject { ["inputName"] = request.Name, ["inputMuted"] = muted })
            : SendObs("ToggleInputMute", new JsonObject { ["inputName"] = request.Name });
    }

    // value in dB wie der Fader in OBS.
    private RemoteActionResponse HandleObsVolume(RemoteActionRequest request)
    {
        if (!IsObsName(request.Name))
        {
            return Fail("Action 'obsVolume' requires an input name.");
        }

        if (request.Value is not (>= ObsService.MinVolumeDb and <= ObsService.MaxVolumeDb) || double.IsNaN(request.Value.Value))
        {
            return Fail("Action 'obsVolume' takes -100 to 26 dB.");
        }

        return SendObs("SetInputVolume", new JsonObject { ["inputName"] = request.Name, ["inputVolumeDb"] = request.Value });
    }

    // Blendet eine Quelle einer Szene ein oder aus: name ist die Szene, id OBS' sceneItemId.
    private RemoteActionResponse HandleObsSource(RemoteActionRequest request)
    {
        if (!IsObsName(request.Name)
            || !int.TryParse(request.Id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var itemId)
            || request.Enabled is not { } enabled)
        {
            return Fail("Action 'obsSource' requires a scene name, an item id and enabled.");
        }

        return SendObs("SetSceneItemEnabled", new JsonObject
        {
            ["sceneName"] = request.Name,
            ["sceneItemId"] = itemId,
            ["sceneItemEnabled"] = enabled
        });
    }

    private RemoteActionResponse SendObs(string requestType, JsonObject? requestData)
    {
        if (obs is null)
        {
            return Fail("OBS is not supported.");
        }

        logger.LogDebug("Sending OBS request {RequestType}.", requestType);
        obs.SendAsync(requestType, requestData).GetAwaiter().GetResult();
        return RemoteActionResponse.Ok();
    }

    private static bool IsObsName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= MaxObsNameLength;
}
