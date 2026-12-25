using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed partial class RemoteActionHandler
{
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

    // Ohne verbundenes Geraet laeuft das Makro trotzdem weiter.
    private RemoteActionResponse HandleNotifyDevices(RemoteActionRequest request)
    {
        if (connectionRegistry is null)
        {
            return Fail("Notifying devices is not supported.");
        }

        if (request.Text?.Trim() is not { Length: > 0 and <= MaxTextLength } text)
        {
            return Fail($"Action 'notifyDevices' requires text with 1-{MaxTextLength} characters.");
        }

        if (!connectionRegistry.Notify(text))
        {
            logger.LogInformation("No connected device may show notifications.");
        }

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
}
