using System.Text.RegularExpressions;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler
{
    private RemoteActionResponse HandleVolume(RemoteActionRequest request)
    {
        if (volumeService is null)
        {
            return Fail("Setting the volume is not supported.");
        }

        if (request.Volume is not { } volume || !IsInRange(volume, 0, 100))
        {
            return Fail("Action 'volume' requires volume between 0 and 100.");
        }

        logger.LogDebug("Setting volume to {Volume}.", volume);
        volumeService.SetVolume(volume);

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleMediaSeek(RemoteActionRequest request)
    {
        if (mediaControl is null)
        {
            return Fail("Seeking is not supported.");
        }

        if (request.Position is not { } position || position is not (>= 0 and <= MaxSeekSeconds))
        {
            return Fail($"Action 'mediaSeek' requires position between 0 and {MaxSeekSeconds} seconds.");
        }

        logger.LogDebug("Seeking media to {Position} s.", position);
        mediaControl.Seek(position);

        return RemoteActionResponse.Ok();
    }

    // Wie die Systemanzeige: Voicemeeter wird nur gelesen, solange ein Geraet den Mixer offen hat.
    private RemoteActionResponse HandleVoicemeeterWatch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (voicemeeterStatus is null || session is null)
        {
            return Fail("Voicemeeter is not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'voicemeeter' requires enabled.");
        }

        if (!enabled)
        {
            session.VoicemeeterSubscription?.Dispose();
            session.VoicemeeterSubscription = null;
        }
        else
        {
            session.VoicemeeterSubscription ??= voicemeeterStatus.Subscribe(session.PushVoicemeeter);
        }

        return RemoteActionResponse.Ok();
    }

    // Nur Stummschaltung, Lautstaerke und Routing - kein freies Voicemeeter-Skript, das z.B.
    // Konfigurationsdateien laden oder Voicemeeter beenden koennte. Ohne value wird umgeschaltet.
    private RemoteActionResponse HandleVoicemeeterParameter(RemoteActionRequest request)
    {
        if (voicemeeter is null)
        {
            return Fail("Voicemeeter is not supported.");
        }

        var parameter = request.Parameter?.Trim();
        if (parameter is null || !VoicemeeterParameterPattern().IsMatch(parameter))
        {
            return Fail($"Unsupported Voicemeeter parameter: {request.Parameter}");
        }

        var valid = parameter.EndsWith(".Gain", StringComparison.Ordinal)
            ? request.Value is >= IVoicemeeterService.MinGain and <= IVoicemeeterService.MaxGain
            : request.Value is null or 0 or 1;
        if (!valid)
        {
            return Fail("Voicemeeter gain takes -60 to 12 dB, switches take 0, 1 or no value to toggle.");
        }

        logger.LogDebug("Setting Voicemeeter {Parameter} to {Value}.", parameter, request.Value?.ToString() ?? "toggle");
        voicemeeter.SetParameter(parameter, (float?)request.Value);

        return RemoteActionResponse.Ok();
    }

    [GeneratedRegex(@"^(Strip\[[0-7]\]\.(Mute|Gain|A[1-5]|B[1-3])|Bus\[[0-7]\]\.(Mute|Gain))$")]
    private static partial Regex VoicemeeterParameterPattern();

    // Wie Systemanzeige und Mixer: die Audio-Sitzungen werden nur gelesen, solange ein Geraet zusieht.
    private RemoteActionResponse HandleAppsWatch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (appVolumeStatus is null || session is null)
        {
            return Fail("App volume is not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'apps' requires enabled.");
        }

        if (!enabled)
        {
            session.AppsSubscription?.Dispose();
            session.AppsSubscription = null;
        }
        else
        {
            session.AppsSubscription ??= appVolumeStatus.Subscribe(session.PushApps);
        }

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleAppVolume(RemoteActionRequest request)
    {
        if (appVolumes is null)
        {
            return Fail("App volume is not supported.");
        }

        if (request.Volume is { } volume && !IsInRange(volume, 0, 100))
        {
            return Fail("Action 'appVolume' requires volume between 0 and 100.");
        }

        if (request.Name is { } name)
        {
            return HandleAppVolumeByName(appVolumes, name.Trim(), request.Volume, request.Muted);
        }

        if (request.Id is not { } id || !AppIdPattern().IsMatch(id))
        {
            return Fail("Action 'appVolume' requires id or name.");
        }

        if (request.Volume is null && request.Muted is null)
        {
            return Fail("Action 'appVolume' requires volume or muted.");
        }

        logger.LogDebug("Setting app {Id}: volume {Volume}, muted {Muted}.", id, request.Volume, request.Muted);
        appVolumes.SetApp(id, request.Volume, request.Muted);

        return RemoteActionResponse.Ok();
    }

    // Fuer eigene Buttons: die Prozessnummer wechselt mit jedem Start, der Name nicht. Trifft alle
    // Eintraege dieses Namens (unter Linux einer je Stream). Ohne volume und muted wird umgeschaltet.
    private RemoteActionResponse HandleAppVolumeByName(IAppVolumeService service, string name, int? volume, bool? muted)
    {
        if (name.Length is 0 or > MaxAppNameLength)
        {
            return Fail($"Action 'appVolume' requires a name of 1 to {MaxAppNameLength} characters.");
        }

        var apps = service.ReadAppsAsync().GetAwaiter().GetResult().Apps
            .Where(app => string.Equals(app.Name, name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (apps.Count == 0)
        {
            return Fail("This app is not playing sound.");
        }

        // Sind alle stumm, wieder an, sonst alle stumm.
        if (volume is null && muted is null)
        {
            muted = !apps.All(app => app.Muted);
        }

        logger.LogDebug("Setting {Count} app(s) by name: volume {Volume}, muted {Muted}.", apps.Count, volume, muted);
        foreach (var app in apps)
        {
            service.SetApp(app.Id, volume, muted);
        }

        return RemoteActionResponse.Ok();
    }

    // Nur ein Geraet aus der eigenen Liste - so erreicht nichts Fremdes pactl oder IPolicyConfig.
    // Eigene Buttons nennen den Namen statt der id, wie bei den Apps.
    private RemoteActionResponse HandleAudioOutput(RemoteActionRequest request)
    {
        if (appVolumes is null)
        {
            return Fail("Switching the audio output is not supported.");
        }

        var outputs = appVolumes.ReadAppsAsync().GetAwaiter().GetResult().Outputs ?? [];
        var name = request.Name?.Trim();
        var target = outputs.FirstOrDefault(output => request.Id is { } id
            ? output.Id == id
            : string.Equals(output.Name, name, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return Fail("Unknown audio output.");
        }

        logger.LogInformation("Switching the audio output to {Id}.", target.Id);
        appVolumes.SetOutput(target.Id);

        return RemoteActionResponse.Ok();
    }

    // Prozessnummer bzw. Sink-Input-Nummer oder die Systemklaenge - nichts, was pactl als Option
    // lesen koennte.
    [GeneratedRegex(@"^(system|\d{1,10})$")]
    private static partial Regex AppIdPattern();
}
