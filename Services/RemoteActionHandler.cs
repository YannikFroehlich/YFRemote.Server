using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler(
    IInputService inputService,
    IMouseService mouseService,
    IPowerService powerService,
    ILogger<RemoteActionHandler> logger,
    IGamepadService? gamepadService = null,
    PollingBroadcaster<ClipboardMessage?>? clipboardSync = null,
    ClipboardReadNotifier? clipboardReadNotifier = null,
    IVolumeService? volumeService = null,
    ShutdownTimer? shutdownTimer = null,
    PollingBroadcaster<SystemStatsMessage>? systemStats = null,
    IVoicemeeterService? voicemeeter = null,
    PollingBroadcaster<VoicemeeterMessage>? voicemeeterStatus = null,
    IMediaControl? mediaControl = null,
    IAppVolumeService? appVolumes = null,
    PollingBroadcaster<AppVolumesMessage>? appVolumeStatus = null,
    IAppLauncher? appLauncher = null,
    IWindowService? windows = null,
    PollingBroadcaster<PcNotificationMessage?>? notifications = null,
    IPcNotifications? pcNotifications = null,
    IBrightnessService? brightness = null,
    IProcessService? processes = null,
    ITouchService? touch = null,
    PollingBroadcaster<ForegroundAppMessage>? foregroundApp = null,
    IObsService? obs = null,
    PollingBroadcaster<ObsMessage>? obsStatus = null,
    PollingBroadcaster<ScreenCursorMessage>? screenCursor = null,
    WebSocketConnectionRegistry? connectionRegistry = null,
    PhoneReplies? phoneReplies = null,
    IClipboardService? clipboard = null)
{
    // Bis zu welcher Aenderung (IClipboardService.ChangeCount) ein Geraet die Zwischenablage kennt.
    private readonly ConcurrentDictionary<Guid, long> knownClipboard = new();

    private const int MaxShutdownTimerMinutes = 24 * 60;
    private const double MaxSeekSeconds = 24 * 60 * 60;
    private const int MinMouseMoveDelta = -5000;
    private const int MaxMouseMoveDelta = 5000;
    private const int MinMouseScrollDelta = -1200;
    private const int MaxMouseScrollDelta = 1200;
    private const int MaxTextLength = 500;
    private const int MaxAppNameLength = 100;
    private const int MaxUrlLength = 2000;
    private const int MaxObsNameLength = 256;
    private const int MaxPhoneNotificationTitleLength = 200;
    private const int MaxPhoneNotificationTextLength = 1000;
    private const int MaxPhoneNotificationIconBytes = 32 * 1024;
    private const int MaxPhoneNotificationIconBase64Length = 48_000;
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    // Wortgleich im Client, der dafuer einen uebersetzten Hinweis zeigt.
    internal const string NotAllowedError = "Not allowed for this device.";

    public RemoteActionResponse Handle(RemoteActionRequest? request, RemoteActionSession? session = null)
    {
        if (request is null)
        {
            return Fail("Invalid action payload.");
        }

        var type = request.Type?.Trim().ToLowerInvariant();
        var keys = NormalizeKeys(request.Keys);
        RemoteActionResponse response;

        if (session is not null && !IsAllowed(session.Permissions, type, keys, request))
        {
            return Fail(NotAllowedError) with { RequestId = request.RequestId };
        }

        try
        {
            response = type switch
            {
                "ping" => RemoteActionResponse.Ok(),
                "key" => HandleKey(keys),
                "hotkey" => HandleHotkey(keys),
                "redo" => HandleRedo(),
                "text" => HandleText(request),
                "mousemove" => HandleMouseMove(request),
                "mouseclick" => HandleMouseClick(request),
                "screenclick" => HandleScreenClick(request),
                "screenmove" => HandleScreenMove(request),
                "touch" => HandleTouch(request, session),
                "pen" => HandlePen(request, session),
                "mousedown" => HandleMouseButton(request, isDown: true, session),
                "mouseup" => HandleMouseButton(request, isDown: false, session),
                "mousescroll" => HandleMouseScroll(request),
                "mousezoom" => HandleMouseZoom(request),
                "shutdown" => HandlePower(powerService.Shutdown, "shutdown"),
                "restart" => HandlePower(powerService.Restart, "restart"),
                "sleep" => HandlePower(powerService.Sleep, "sleep"),
                "lock" => HandlePower(powerService.Lock, "lock"),
                "displayoff" => HandlePower(powerService.TurnOffDisplay, "displayOff"),
                "shutdowntimer" => HandleShutdownTimer(request, session),
                "volume" => HandleVolume(request),
                "mediaseek" => HandleMediaSeek(request),
                "gamepad" => HandleGamepad(request, session),
                "gamepaddisconnect" => HandleGamepadDisconnect(session),
                "clipboardsync" => HandleClipboardSync(request, session),
                "notifications" => HandleNotifications(request, session),
                "phonenotification" => HandlePhoneNotification(request, session),
                "phonenotificationremoved" => HandlePhoneNotificationRemoved(request, session),
                "phonereplyresult" => HandlePhoneReplyResult(request, session),
                "phonestatus" => HandlePhoneStatus(request, session),
                "systemstats" => HandleSystemStats(request, session),
                "voicemeeter" => HandleVoicemeeterWatch(request, session),
                "voicemeeterparameter" => HandleVoicemeeterParameter(request),
                "apps" => HandleAppsWatch(request, session),
                "foregroundapp" => HandleForegroundAppWatch(request, session),
                "appvolume" => HandleAppVolume(request),
                "audiooutput" => HandleAudioOutput(request),
                "launch" => HandleLaunch(request),
                "focuswindow" => HandleWindow(request, WindowCommand.Focus),
                "minimizewindow" => HandleWindow(request, WindowCommand.Minimize),
                "closewindow" => HandleWindow(request, WindowCommand.Close),
                "killwindow" => HandleWindow(request, WindowCommand.Kill),
                "killprocess" => HandleKillProcess(request),
                "micmute" => HandleMicMute(request),
                "displaymode" => HandleDisplayMode(request),
                "dismissnotification" => HandleDismissNotification(request),
                "powermode" => HandlePowerMode(request),
                "brightness" => HandleBrightness(request),
                "obs" => HandleObsWatch(request, session),
                "screencursor" => HandleScreenCursorWatch(request, session),
                "obsscene" => HandleObsScene(request),
                "obsstream" => HandleObsOutput(request, "Stream"),
                "obsrecord" => HandleObsOutput(request, "Record"),
                "obsreplay" => HandleObsOutput(request, "ReplayBuffer"),
                "obsvirtualcam" => HandleObsOutput(request, "VirtualCam"),
                "obsvolume" => HandleObsVolume(request),
                "obssource" => HandleObsSource(request),
                "obsmute" => HandleObsMute(request),
                null or "" => Fail("Missing action type."),
                _ => Fail($"Unsupported action type: {request.Type}")
            };
        }
        catch (UnsupportedKeyException ex)
        {
            response = Fail(ex.Message);
        }
        catch (GamepadUnavailableException ex)
        {
            response = Fail(ex.Message);
        }
        catch (NotSupportedException ex)
        {
            response = Fail(ex.Message);
        }
        catch (InputBlockedException ex)
        {
            response = Fail(ex.Message);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Action {ActionType} failed.", request.Type);
            response = Fail("Action failed.");
        }

        if (session is not null && response.Success && RequiredPermission(type, keys) is var used
            && used != DevicePermissions.All)
        {
            session.MarkUsed(used);
        }

        return response with { RequestId = request.RequestId };
    }

    // Abbestellen und Abstecken geht immer, sonst bliebe nach einem Entzug etwas haengen.
    private static bool IsAllowed(
        DevicePermissions permissions,
        string? type,
        IReadOnlyList<string> keys,
        RemoteActionRequest request) =>
        type switch
        {
            "gamepaddisconnect" or "ping" => true,
            "clipboardsync" or "notifications" or "systemstats" or "foregroundapp" or "apps" or "voicemeeter" or "obs"
                or "screencursor" when request.Enabled == false => true,
            "systemstats" or "foregroundapp" or "phonestatus" => permissions != DevicePermissions.None,
            _ => permissions.HasFlag(RequiredPermission(type, keys))
        };

    // Eine neue Aktion ohne Eintrag hier geht nur mit Vollzugriff.
    private static DevicePermissions RequiredPermission(string? type, IReadOnlyList<string> keys) =>
        type switch
        {
            "key" when keys.Count == 1 && (keys[0].StartsWith("MEDIA_") || keys[0].StartsWith("VOLUME_"))
                => DevicePermissions.Media,
            "volume" or "mediaseek" or "appvolume" or "audiooutput" or "voicemeeter" or "voicemeeterparameter" or "apps"
                => DevicePermissions.Media,
            "key" or "hotkey" or "redo" or "text" or "mousemove" or "mouseclick" or "screenclick" or "screenmove" or "touch"
                or "pen" or "mousedown" or "mouseup" or "mousescroll" or "mousezoom" or "gamepad"
                => DevicePermissions.Input,
            "screencursor" => DevicePermissions.Screen,
            "clipboardsync" => DevicePermissions.Clipboard,
            "notifications" or "dismissnotification" or "phonenotification" or "phonenotificationremoved"
                or "phonereplyresult"
                => DevicePermissions.Notifications,
            "shutdown" or "restart" or "sleep" or "lock" or "displayoff" or "shutdowntimer" or "launch" or "focuswindow"
                or "minimizewindow" or "closewindow" or "killwindow" or "killprocess" or "micmute" or "displaymode"
                or "powermode" or "brightness" or "obs" or "obsscene" or "obsstream" or "obsrecord" or "obsreplay"
                or "obsvirtualcam" or "obsvolume" or "obssource" or "obsmute"
                => DevicePermissions.System,
            _ => DevicePermissions.All
        };

    private RemoteActionResponse HandleKey(IReadOnlyList<string> keys)
    {
        if (keys.Count != 1)
        {
            return Fail("Action 'key' requires exactly one key.");
        }

        logger.LogDebug("Executing key action: {Key}", keys[0]);
        if (keys[0] is "VOLUME_MUTE" or "VOLUME_UP" or "VOLUME_DOWN"
            && volumeService?.TryHandleVolumeKey(keys[0]) == true)
        {
            logger.LogDebug("Volume key handled by the audio mixer instead of the OS.");
            return RemoteActionResponse.Ok();
        }

        inputService.PressKey(keys[0]);
        logger.LogDebug("Key action succeeded: {Key}", keys[0]);

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleHotkey(IReadOnlyList<string> keys)
    {
        if (keys.Count < 2)
        {
            return Fail("Action 'hotkey' requires at least two keys.");
        }

        if (keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count)
        {
            return Fail("Hotkey keys must be distinct.");
        }

        logger.LogDebug("Executing hotkey action: {Keys}", string.Join("+", keys));
        inputService.PressHotkey(keys);
        logger.LogDebug("Hotkey action succeeded: {Keys}", string.Join("+", keys));

        return RemoteActionResponse.Ok();
    }

    // Kreativ- und Zeichenprogramme nutzen Strg+Umschalt+Z fuer Wiederholen statt Strg+Y
    // (z. B. Krita, Photoshop, GIMP, Blender, Affinity, Inkscape, Figma, Clip Studio).
    private static readonly string[] CtrlShiftZRedoApps =
    [
        "krita",
        "photoshop",
        "illustrator",
        "indesign",
        "after effects",
        "afterfx",
        "premiere",
        "gimp",
        "inkscape",
        "blender",
        "affinity",
        "figma",
        "clip studio",
        "clipstudio",
        "medibang",
        "firealpaca",
        "rebelle",
        "aseprite",
        "corel painter",
        "davinci",
        "pureref",
        "zbrush",
        "substance",
        "excalidraw",
    ];

    internal static string[] RedoShortcutForApp(string? appName)
    {
        if (!string.IsNullOrWhiteSpace(appName))
        {
            foreach (var token in CtrlShiftZRedoApps)
            {
                if (appName.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return ["CTRL", "SHIFT", "Z"];
                }
            }
        }

        return ["CTRL", "Y"];
    }

    private RemoteActionResponse HandleRedo()
    {
        var keys = RedoShortcutForApp(windows?.GetForegroundApp());
        logger.LogDebug("Executing app-aware redo: {Keys}", string.Join("+", keys));
        inputService.PressHotkey(keys);
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleText(RemoteActionRequest request)
    {
        var text = request.Text;

        if (string.IsNullOrEmpty(text))
        {
            return Fail("Action 'text' requires text.");
        }

        if (text.Length > MaxTextLength)
        {
            return Fail($"text must be at most {MaxTextLength} characters.");
        }

        // Nur die Länge loggen, nicht den Inhalt: der Text kann beliebige, ggf. sensible
        // Nutzereingaben enthalten.
        logger.LogDebug("Executing text action with {Length} characters.", text.Length);
        inputService.TypeText(text);
        logger.LogDebug("Text action succeeded.");

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleMouseMove(RemoteActionRequest request)
    {
        if (request.DeltaX is null || request.DeltaY is null)
        {
            return Fail("Action 'mouseMove' requires deltaX and deltaY.");
        }

        if (!IsInRange(request.DeltaX.Value, MinMouseMoveDelta, MaxMouseMoveDelta))
        {
            return Fail($"deltaX must be between {MinMouseMoveDelta} and {MaxMouseMoveDelta}.");
        }

        if (!IsInRange(request.DeltaY.Value, MinMouseMoveDelta, MaxMouseMoveDelta))
        {
            return Fail($"deltaY must be between {MinMouseMoveDelta} and {MaxMouseMoveDelta}.");
        }

        logger.LogTrace(
            "Executing mouseMove action: deltaX={DeltaX}, deltaY={DeltaY}",
            request.DeltaX.Value,
            request.DeltaY.Value);

        mouseService.MoveRelative(request.DeltaX.Value, request.DeltaY.Value);

        return RemoteActionResponse.Ok();
    }

    // Ein Tipp ins Bild des Tabs "Bildschirm": Zeiger an die Stelle, dann klicken.
    private RemoteActionResponse HandleScreenClick(RemoteActionRequest request)
    {
        if (request.X is not { } x || request.Y is not { } y || !(x is >= 0 and <= 1) || !(y is >= 0 and <= 1))
        {
            return Fail("Action 'screenClick' requires x and y between 0 and 1.");
        }

        if (request.Button?.Trim().ToLowerInvariant() is not ("left" or "right"))
        {
            return Fail("Action 'screenClick' requires button 'left' or 'right'.");
        }

        mouseService.MoveToScreen(x, y, request.Monitor);
        return HandleMouseClick(request);
    }

    // Ziehen im Bild des Tabs "Bildschirm": der Zeiger folgt dem Finger, gedrueckt wird mit mouseDown.
    private RemoteActionResponse HandleScreenMove(RemoteActionRequest request)
    {
        if (request.X is not { } x || request.Y is not { } y || !(x is >= 0 and <= 1) || !(y is >= 0 and <= 1))
        {
            return Fail("Action 'screenMove' requires x and y between 0 and 1.");
        }

        mouseService.MoveToScreen(x, y, request.Monitor);
        return RemoteActionResponse.Ok();
    }

    // Finger im Bild des Tabs "Bildschirm" als echte Touch-Eingabe. Wie mouseDown merkt sich die
    // Verbindung liegende Finger, damit sie bei einem Abbruch nicht am PC liegen bleiben.
    private RemoteActionResponse HandleTouch(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (touch is null)
        {
            return Fail("Touch input is not supported on this server.");
        }

        var points = request.Points ?? [];
        if (points.Count > MaxTouchPoints
            || points.Any(point => point is null || point.Id is < 0 or >= MaxTouchPoints || !(point.X is >= 0 and <= 1) || !(point.Y is >= 0 and <= 1))
            || points.Select(point => point.Id).Distinct().Count() != points.Count)
        {
            return Fail($"Action 'touch' requires up to {MaxTouchPoints} points with distinct ids 0-{MaxTouchPoints - 1} and x and y between 0 and 1.");
        }

        var monitor = request.Monitor;
        touch.Apply(points, monitor);
        if (points.Count == 0)
        {
            session?.ReleaseMouseButton(TouchHoldKey);
        }
        else
        {
            session?.HoldMouseButton(TouchHoldKey, () => touch.Apply([], monitor));
        }

        return RemoteActionResponse.Ok();
    }

    private const int MaxTouchPoints = 10;
    private const int MaxPenBatch = 32;
    private const string TouchHoldKey = "touch";
    private const string PenHoldKey = "pen";

    // Der Stift mit "Touch" und im Zeichentablett: wie bei den Fingern nimmt ein Abbruch der Verbindung ihn vom Bildschirm.
    private RemoteActionResponse HandlePen(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (touch is null)
        {
            return Fail("Touch input is not supported on this server.");
        }

        var monitor = request.Monitor;
        if (request.PenPoints is { } batch)
        {
            if (batch.Count == 0 || batch.Count > MaxPenBatch || batch.Any(point => point is null || !IsValidPenState(point)))
            {
                return Fail($"Action 'pen' requires 1 to {MaxPenBatch} penPoints with x, y and pressure between 0 and 1 and tiltX and tiltY between -90 and 90.");
            }

            touch.ApplyPenBatch(batch, monitor);
            session?.HoldMouseButton(PenHoldKey, () => touch.ApplyPen(null, monitor));
            return RemoteActionResponse.Ok();
        }

        var pen = request.Pen;
        if (pen is not null && !IsValidPenState(pen))
        {
            return Fail("Action 'pen' requires x, y and pressure between 0 and 1 and tiltX and tiltY between -90 and 90.");
        }

        touch.ApplyPen(pen, monitor);
        if (pen is null)
        {
            session?.ReleaseMouseButton(PenHoldKey);
        }
        else
        {
            session?.HoldMouseButton(PenHoldKey, () => touch.ApplyPen(null, monitor));
        }

        return RemoteActionResponse.Ok();
    }

    private static bool IsValidPenState(PenState pen) =>
        pen.X is >= 0 and <= 1
        && pen.Y is >= 0 and <= 1
        && pen.Pressure is >= 0 and <= 1
        && pen.TiltX is >= -90 and <= 90
        && pen.TiltY is >= -90 and <= 90;

    private RemoteActionResponse HandleMouseClick(RemoteActionRequest request)
    {
        var button = request.Button?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(button))
        {
            return Fail("Action 'mouseClick' requires button.");
        }

        switch (button)
        {
            case "left":
                logger.LogDebug("Executing mouseClick action: left");
                mouseService.ClickLeft();
                logger.LogDebug("Mouse left click succeeded.");
                return RemoteActionResponse.Ok();

            case "right":
                logger.LogDebug("Executing mouseClick action: right");
                mouseService.ClickRight();
                logger.LogDebug("Mouse right click succeeded.");
                return RemoteActionResponse.Ok();

            case "middle":
                logger.LogDebug("Executing mouseClick action: middle");
                mouseService.ClickMiddle();
                logger.LogDebug("Mouse middle click succeeded.");
                return RemoteActionResponse.Ok();

            default:
                return Fail($"Unsupported mouse button: {request.Button}");
        }
    }

    private RemoteActionResponse HandleMouseButton(RemoteActionRequest request, bool isDown, RemoteActionSession? session)
    {
        var actionName = isDown ? "mouseDown" : "mouseUp";
        var button = request.Button?.Trim().ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(button))
        {
            return Fail($"Action '{actionName}' requires button.");
        }

        if (button is not ("left" or "right" or "middle"))
        {
            return Fail($"Unsupported mouse button: {request.Button}");
        }

        logger.LogDebug("Executing {Action} action: {Button}", actionName, button);

        if (isDown)
        {
            mouseService.ButtonDown(button);
            session?.HoldMouseButton(button, () => mouseService.ButtonUp(button));
        }
        else
        {
            mouseService.ButtonUp(button);
            session?.ReleaseMouseButton(button);
        }

        logger.LogDebug("Mouse {Button} {Action} succeeded.", button, actionName);

        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleMouseScroll(RemoteActionRequest request)
    {
        if (request.Delta is null && request.DeltaX is null)
        {
            return Fail("Action 'mouseScroll' requires delta or deltaX.");
        }

        if (request.Delta is not null && !IsInRange(request.Delta.Value, MinMouseScrollDelta, MaxMouseScrollDelta))
        {
            return Fail($"delta must be between {MinMouseScrollDelta} and {MaxMouseScrollDelta}.");
        }

        if (request.DeltaX is not null && !IsInRange(request.DeltaX.Value, MinMouseScrollDelta, MaxMouseScrollDelta))
        {
            return Fail($"deltaX must be between {MinMouseScrollDelta} and {MaxMouseScrollDelta}.");
        }

        if (request.Delta is not null)
        {
            logger.LogTrace("Executing mouseScroll action: delta={Delta}", request.Delta.Value);
            mouseService.Scroll(request.Delta.Value);
        }

        if (request.DeltaX is not null)
        {
            logger.LogTrace("Executing mouseScroll action: deltaX={DeltaX}", request.DeltaX.Value);
            mouseService.ScrollHorizontal(request.DeltaX.Value);
        }

        return RemoteActionResponse.Ok();
    }

    // Strg + Mausrad: so liefert auch ein echtes Touchpad das Spreizen, Chrome, Office und der
    // Explorer zoomen damit.
    private RemoteActionResponse HandleMouseZoom(RemoteActionRequest request)
    {
        if (request.Delta is null || !IsInRange(request.Delta.Value, MinMouseScrollDelta, MaxMouseScrollDelta))
        {
            return Fail($"Action 'mouseZoom' requires delta between {MinMouseScrollDelta} and {MaxMouseScrollDelta}.");
        }

        inputService.KeyDown("CTRL");
        try
        {
            mouseService.Scroll(request.Delta.Value);
        }
        finally
        {
            inputService.KeyUp("CTRL");
        }

        return RemoteActionResponse.Ok();
    }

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

    private RemoteActionResponse HandleDismissNotification(RemoteActionRequest request)
    {
        if (pcNotifications is null)
        {
            return Fail("Notifications are not supported.");
        }

        // Nur Ziffern, wie bei den Fenster-Kennungen - nichts anderes erreicht die Windows-API.
        if (request.Id is not { } id || !id.All(char.IsAsciiDigit) || !uint.TryParse(id, out var notificationId))
        {
            return Fail("Action 'dismissNotification' requires a numeric id.");
        }

        pcNotifications.Dismiss(notificationId);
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

    private RemoteActionResponse HandleGamepad(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (gamepadService is null || session is null)
        {
            return Fail("Gamepad is not supported.");
        }

        if (request.Gamepad is null)
        {
            return Fail("Action 'gamepad' requires gamepad.");
        }

        // Erst mit dem ersten Controller-Zustand anstecken, nicht schon beim Verbinden: sonst
        // saehen Spiele fuer jedes Geraet im Maus- oder Tastaturmodus einen Controller.
        session.Gamepad ??= gamepadService.Connect(session.Rumble);
        session.Gamepad.Update(request.Gamepad);

        return RemoteActionResponse.Ok();
    }

    private static RemoteActionResponse HandleGamepadDisconnect(RemoteActionSession? session)
    {
        session?.DisconnectGamepad();
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandleClipboardSync(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (clipboardSync is null || session is null)
        {
            return Fail("Clipboard sync is not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'clipboardSync' requires enabled.");
        }

        if (!enabled)
        {
            session.ClipboardSubscription?.Dispose();
            session.ClipboardSubscription = null;
            return RemoteActionResponse.Ok();
        }

        if (session.ClipboardSubscription is null)
        {
            // Schlaeft das Handy, reisst die Verbindung ab. Was der Nutzer solange am PC kopiert, fehlte
            // sonst am Handy; beim allerersten Verbinden bleibt der alte Inhalt weiter hier.
            var deviceId = request.CatchUp == true ? session.DeviceId : null;
            var missed = deviceId is { } id && knownClipboard.TryGetValue(id, out var known) && known != clipboard?.ChangeCount;
            void Remember()
            {
                if (deviceId is { } device && clipboard?.ChangeCount is { } count)
                {
                    knownClipboard[device] = count;
                }
            }

            Remember();
            session.ClipboardSubscription = clipboardSync.Subscribe(
                message =>
                {
                    Remember();
                    if (message is not null)
                    {
                        session.PushClipboard(message);
                    }
                },
                announceNow: missed);
            logger.LogInformation("Clipboard sync enabled for {DeviceName}.", session.DeviceName);
            clipboardReadNotifier?.NotifySyncEnabled(session.DeviceName);
        }

        return RemoteActionResponse.Ok();
    }

    // Wie der Zwischenablage-Abgleich: nur was ab dem Einschalten neu kommt, und der Tray zeigt es an.
    private RemoteActionResponse HandleNotifications(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (notifications is null || session is null)
        {
            return Fail("Notifications are not supported.");
        }

        if (request.Enabled is not { } enabled)
        {
            return Fail("Action 'notifications' requires enabled.");
        }

        if (!enabled)
        {
            session.NotificationsSubscription?.Dispose();
            session.NotificationsSubscription = null;
        }
        else if (session.NotificationsSubscription is null)
        {
            session.NotificationsSubscription = notifications.Subscribe(message =>
            {
                if (message is not null)
                {
                    session.PushNotification(message);
                }
            });
            logger.LogInformation("Notifications forwarded to {DeviceName}.", session.DeviceName);
            clipboardReadNotifier?.NotifyNotificationsEnabled(session.DeviceName);
        }

        return RemoteActionResponse.Ok();
    }

    // Gegenrichtung zu "notifications": eine Benachrichtigung des Handys, die der Tray anzeigt.
    private RemoteActionResponse HandlePhoneNotification(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (clipboardReadNotifier is null || session is null)
        {
            return Fail("Phone notifications are not supported.");
        }

        if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > MaxAppNameLength)
        {
            return Fail($"Action 'phoneNotification' requires a name of at most {MaxAppNameLength} characters.");
        }

        if (request.Title?.Length > MaxPhoneNotificationTitleLength || request.Text?.Length > MaxPhoneNotificationTextLength)
        {
            return Fail("Phone notification title or text is too long.");
        }

        var id = IsPhoneNotificationId(request.Id) ? request.Id : null;
        var iconPng = DecodePhoneNotificationIcon(request.Icon);
        clipboardReadNotifier.NotifyPhoneNotification(
            new PhoneNotification(
                session.DeviceName,
                request.Name.Trim(),
                request.Title?.Trim() ?? "",
                request.Text?.Trim() ?? "",
                session.DeviceId,
                id,
                iconPng,
                request.CanReply == true && id is not null && session.DeviceId is not null));
        return RemoteActionResponse.Ok();
    }

    private static byte[]? DecodePhoneNotificationIcon(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64) || base64.Length > MaxPhoneNotificationIconBase64Length)
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(base64);
            if (bytes.Length < PngSignature.Length || bytes.Length > MaxPhoneNotificationIconBytes)
            {
                return null;
            }

            return bytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature) ? bytes : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private RemoteActionResponse HandlePhoneNotificationRemoved(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (clipboardReadNotifier is null || session?.DeviceId is not { } deviceId)
        {
            return Fail("Phone notifications are not supported.");
        }

        if (!IsPhoneNotificationId(request.Id))
        {
            return Fail("Action 'phoneNotificationRemoved' requires an id.");
        }

        clipboardReadNotifier.NotifyPhoneNotificationRemoved(deviceId, request.Id!);
        return RemoteActionResponse.Ok();
    }

    private RemoteActionResponse HandlePhoneReplyResult(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (phoneReplies is null || session?.DeviceId is not { } deviceId)
        {
            return Fail("Phone notifications are not supported.");
        }

        if (request.Id is not { } replyId || request.Sent is not { } sent)
        {
            return Fail("Action 'phoneReplyResult' requires id and sent.");
        }

        phoneReplies.Complete(deviceId, replyId, sent);
        return RemoteActionResponse.Ok();
    }

    // Wird Tag der Windows-Benachrichtigung (hoechstens 64 Zeichen); die App schickt einen Hash in Hex.
    private static bool IsPhoneNotificationId(string? id) =>
        id is { Length: > 0 and <= 16 } && id.All(char.IsAsciiHexDigit);

    private RemoteActionResponse HandlePhoneStatus(RemoteActionRequest request, RemoteActionSession? session)
    {
        if (connectionRegistry is null || session?.DeviceId is not { } deviceId)
        {
            return Fail("Phone status is not supported.");
        }

        if (request.BatteryLevel is not (>= 0 and <= 100) || request.Charging is not { } charging)
        {
            return Fail("Action 'phoneStatus' requires batteryLevel 0-100 and charging.");
        }

        connectionRegistry.SetPhoneStatus(deviceId, new PhoneStatus(request.BatteryLevel.Value, charging));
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

    // Prozessnummer bzw. Sink-Input-Nummer oder die Systemklaenge - nichts, was pactl als Option
    // lesen koennte.
    [GeneratedRegex(@"^(system|\d{1,10})$")]
    private static partial Regex AppIdPattern();

    private RemoteActionResponse Fail(string error)
    {
        logger.LogWarning("Action rejected: {Error}", error);
        return RemoteActionResponse.Fail(error);
    }

    private static IReadOnlyList<string> NormalizeKeys(IReadOnlyList<string>? keys)
    {
        if (keys is null)
        {
            return [];
        }

        var normalizedKeys = new List<string>(keys.Count);
        foreach (var key in keys)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                continue;
            }

            normalizedKeys.Add(key.Trim().ToUpperInvariant());
        }

        return normalizedKeys;
    }

    private static bool IsInRange(int value, int min, int max) => value >= min && value <= max;
}
