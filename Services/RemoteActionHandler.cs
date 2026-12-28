using System.Collections.Concurrent;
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
    IClipboardService? clipboard = null,
    TimeProvider? timeProvider = null,
    HomeAssistantService? homeAssistant = null,
    IDisplayService? displays = null)
{
    private readonly HeldKeys heldKeys = new(inputService, timeProvider ?? TimeProvider.System, logger);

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
                "keydown" => HandleHeldKeys(keys, isDown: true, session),
                "keyup" => HandleHeldKeys(keys, isDown: false, session),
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
                "monitormode" => HandleMonitorMode(request),
                "dismissnotification" => HandleDismissNotification(request),
                "notifydevices" => HandleNotifyDevices(request),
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
                "homeassistant" => HandleHomeAssistant(request),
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
            "key" or "hotkey" or "keydown" or "keyup" or "redo" or "text" or "mousemove" or "mouseclick" or "screenclick" or "screenmove" or "touch"
                or "pen" or "mousedown" or "mouseup" or "mousescroll" or "mousezoom" or "gamepad"
                => DevicePermissions.Input,
            "screencursor" => DevicePermissions.Screen,
            "clipboardsync" => DevicePermissions.Clipboard,
            "notifications" or "dismissnotification" or "notifydevices" or "phonenotification"
                or "phonenotificationremoved" or "phonereplyresult"
                => DevicePermissions.Notifications,
            "shutdown" or "restart" or "sleep" or "lock" or "displayoff" or "shutdowntimer" or "launch" or "focuswindow"
                or "minimizewindow" or "closewindow" or "killwindow" or "killprocess" or "micmute" or "displaymode"
                or "monitormode" or "powermode" or "brightness" or "obs" or "obsscene" or "obsstream" or "obsrecord" or "obsreplay"
                or "obsvirtualcam" or "obsvolume" or "obssource" or "obsmute" or "homeassistant"
                => DevicePermissions.System,
            _ => DevicePermissions.All
        };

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
