using System.ComponentModel;
using System.Text.RegularExpressions;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler
{
    private RemoteActionResponse HandlePower(Action execute, string actionName)
    {
        // Absichtlich auf Information-Level: ein Herunterfahren aendert den Rechnerzustand und
        // soll im Standardprotokoll auffindbar sein, anders als normale Tasten-/Mausaktionen.
        logger.LogInformation("Executing power action: {Action}", actionName);
        execute();

        return RemoteActionResponse.Ok();
    }

    // minutes 0 bricht einen geplanten Termin ab.
    private RemoteActionResponse HandleShutdownTimer(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (shutdownTimer is null)
        {
            return Fail("Shutdown timer is not supported.");
        }

        if (request.Minutes is not { } minutes || !IsInRange(minutes, 0, MaxShutdownTimerMinutes))
        {
            return Fail($"Action 'shutdownTimer' requires minutes between 0 and {MaxShutdownTimerMinutes}.");
        }

        TimerAction? action = request.Power?.Trim().ToLowerInvariant() switch
        {
            null or "" or "shutdown" => TimerAction.Shutdown,
            "sleep" => TimerAction.Sleep,
            "displayoff" => TimerAction.DisplayOff,
            _ => null,
        };
        if (action is null)
        {
            return Fail("Action 'shutdownTimer' supports power 'shutdown', 'sleep' or 'displayOff'.");
        }

        var deviceName = session?.DeviceName ?? "Unbekanntes Gerät";
        if (minutes == 0)
        {
            shutdownTimer.Cancel(deviceName);
        }
        else
        {
            shutdownTimer.Schedule(TimeSpan.FromMinutes(minutes), deviceName, action.Value);
        }

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleKillProcess(RemoteActionRequest request)
    {
        if (processes is null)
        {
            return Fail("Ending processes is not supported.");
        }

        var name = request.Name;
        if (request.Id is not { } id || !ProcessIdPattern().IsMatch(id)
            || name is null || name.Length is 0 or > MaxAppNameLength)
        {
            return Fail("Action 'killProcess' requires id and name.");
        }

        if (!processes.TryKill(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture), name))
        {
            return Fail("This process is no longer running.");
        }

        logger.LogInformation("Ended process {Name}.", name);
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleMicMute(RemoteActionRequest request)
    {
        if (volumeService is null)
        {
            return Fail("Muting the microphone is not supported.");
        }

        // Ohne muted wird umgeschaltet (eigene Buttons).
        if ((request.Muted ?? !volumeService.MicMuted) is not { } muted)
        {
            return Fail("No microphone found.");
        }

        volumeService.SetMicMuted(muted);
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleDisplayMode(RemoteActionRequest request)
    {
        var mode = request.Mode?.Trim().ToLowerInvariant();
        if (mode is not ("internal" or "clone" or "extend" or "external"))
        {
            return Fail("Action 'displayMode' requires mode 'internal', 'clone', 'extend' or 'external'.");
        }

        powerService.SetDisplayMode(mode);
        return RemoteActionResponse.Ok();
    }

    // id und monitor (das Vorbild beim Duplizieren) aus GET /monitors.
    private RemoteActionResponse HandleMonitorMode(RemoteActionRequest request)
    {
        if (displays is null)
        {
            return Fail("Setting up single monitors is not supported.");
        }

        var mode = request.Mode?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(request.Id)
            || mode is not ("primary" or "extend" or "clone" or "off")
            || (mode == "clone") == string.IsNullOrEmpty(request.Monitor))
        {
            return Fail("Action 'monitorMode' requires id, mode 'primary', 'extend', 'clone' or 'off' and monitor only for 'clone'.");
        }

        try
        {
            displays.Set(request.Id, mode, request.Monitor);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            logger.LogWarning(ex, "Setting monitor {Id} to {Mode} failed.", request.Id, mode);
            return Fail(ex.Message);
        }

        logger.LogInformation("Monitor {Id} set to {Mode}.", request.Id, mode);
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandlePowerMode(RemoteActionRequest request)
    {
        var mode = request.Mode?.Trim().ToLowerInvariant();
        if (mode is not ("efficiency" or "balanced" or "performance"))
        {
            return Fail("Action 'powerMode' requires mode 'efficiency', 'balanced' or 'performance'.");
        }

        powerService.SetPowerMode(mode);
        return RemoteActionResponse.Ok();
    }

    // Das Geraet schaltet die Anzeige nur ein, solange sie sichtbar ist - ohne Zuhoerer misst der
    // PC gar nichts.
    private RemoteActionResponse HandleSystemStats(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (systemStats is null || session is null)
        {
            return Fail("System stats are not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'systemStats' requires enabled.");
        }

        if (!enabled)
        {
            session.SystemStatsSubscription?.Dispose();
            session.SystemStatsSubscription = null;
        }
        else
        {
            session.SystemStatsSubscription ??= systemStats.Subscribe(session.PushSystemStats);
        }

        return RemoteActionResponse.Ok();
    }

    // Solange die Maus des Geraets ueber dem Bild ist: es bekommt die Zeigerform, und das Bild
    // laesst den Zeiger weg (WindowsScreenCapture.ReadCursorShape).
    private RemoteActionResponse HandleScreenCursorWatch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (screenCursor is null || session is null)
        {
            return Fail("Screen cursor is not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'screenCursor' requires enabled.");
        }

        if (!enabled)
        {
            session.ScreenCursorSubscription?.Dispose();
            session.ScreenCursorSubscription = null;
        }
        else
        {
            session.ScreenCursorSubscription ??= screenCursor.Subscribe(session.PushScreenCursor);
        }

        return RemoteActionResponse.Ok();
    }

    // Fuer den automatischen Profilwechsel im Client; ohne ihn liest der PC den Vordergrund gar nicht.
    private RemoteActionResponse HandleForegroundAppWatch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (foregroundApp is null || session is null)
        {
            return Fail("Foreground app is not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'foregroundApp' requires enabled.");
        }

        if (!enabled)
        {
            session.ForegroundAppSubscription?.Dispose();
            session.ForegroundAppSubscription = null;
        }
        else
        {
            session.ForegroundAppSubscription ??= foregroundApp.Subscribe(session.PushForegroundApp);
        }

        return RemoteActionResponse.Ok();
    }

    // Nur Apps aus der eigenen Liste (Startmenue bzw. .desktop-Dateien) und http(s)-Adressen - keine
    // freie Befehlszeile, die beliebige Programme mit Argumenten starten koennte.
    private RemoteActionResponse HandleLaunch(RemoteActionRequest request)
    {
        if (appLauncher is null)
        {
            return Fail("Launching apps is not supported.");
        }

        if (request.Url is { } url)
        {
            if (url.Length > MaxUrlLength
                || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
                || uri.Scheme is not ("http" or "https"))
            {
                return Fail("Action 'launch' requires an http or https url.");
            }

            // Nur der Host: Pfad und Abfrage koennen Persoenliches enthalten.
            logger.LogInformation("Opening a URL on {Host}.", uri.Host);
            appLauncher.OpenUrl(uri);
            return RemoteActionResponse.Ok();
        }

        var name = request.Name?.Trim();
        if (name is null || name.Length is 0 or > MaxAppNameLength)
        {
            return Fail("Action 'launch' requires name or url.");
        }

        if (!appLauncher.TryLaunchApp(name))
        {
            return Fail("Unknown app.");
        }

        logger.LogInformation("Launched app {Name}.", name);
        return RemoteActionResponse.Ok();
    }

    // id aus GET /brightness; ein unbekannter Bildschirm faellt in TrySet durch, nichts davon erreicht eine Shell.
    // Ohne id (eigene Buttons) gilt der Wert fuer alle Bildschirme, es genuegt, wenn einer ihn annimmt.
    private RemoteActionResponse HandleBrightness(RemoteActionRequest request)
    {
        if (brightness is null)
        {
            return Fail("Brightness is not supported.");
        }

        if (request.Id == "" || request.Value is not { } value || value is < 0 or > 100 || value != Math.Floor(value))
        {
            return Fail("Action 'brightness' requires value 0-100 and, if given, a non-empty id.");
        }

        var ids = request.Id is { } single ? [single] : brightness.List().Select(monitor => monitor.Id).ToArray();
        if (ids.Count(id => brightness.TrySet(id, (int)value)) == 0)
        {
            return Fail("This display does not accept brightness changes.");
        }

        logger.LogDebug("Brightness of {Id} set to {Value} %.", request.Id ?? "all displays", value);
        return RemoteActionResponse.Ok();
    }

    // Nur ein Fenster aus der aktuellen Liste, wie beim Ausgabegeraet.
    private RemoteActionResponse HandleWindow(RemoteActionRequest request, WindowCommand command)
    {
        if (windows is null)
        {
            return Fail("Switching windows is not supported.");
        }

        if (request.Id is not { } id || !WindowIdPattern().IsMatch(id))
        {
            return Fail($"Action '{request.Type}' requires id.");
        }

        if (!windows.TryApply(id, command))
        {
            return Fail("This window is no longer open.");
        }

        logger.LogDebug("Window {Id}: {Command}.", id, command);
        return RemoteActionResponse.Ok();
    }

    [GeneratedRegex(@"^\d{1,20}$")]
    private static partial Regex WindowIdPattern();

    [GeneratedRegex(@"^\d{1,9}$")]
    private static partial Regex ProcessIdPattern();
}
