using System.Collections.Concurrent;
using System.Security;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tray;

// Benachrichtigungen des Handys als echte Windows-Benachrichtigungen statt Sprechblase: nur die lassen
// sich gezielt wieder entfernen (am Handy weggewischt) und melden ein Wegklicken am PC.
// Ohne Paket-Identitaet gilt die App-ID der Startmenue-Verknuepfung, die Velopack anlegt - Windows
// leitet sie aus deren Ziel ab ("{Known-Folder-GUID}\YFRemote\YFRemote.exe", wie Get-StartApps sie
// zeigt). Ein "dotnet run" hat keine Verknuepfung, dort bleibt es bei der Sprechblase.
internal sealed class PhoneToasts(Action<Guid, string> onDismissed)
{
    private static readonly (Environment.SpecialFolder Folder, string Id)[] KnownFolders =
    [
        (Environment.SpecialFolder.ProgramFiles, "{6D809377-6AF0-444B-8957-A3773F02200E}"),
        (Environment.SpecialFolder.LocalApplicationData, "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"),
    ];

    private readonly string? appId = AppIdFor(WindowsStartupService.GetLauncherPath());

    // Ohne Referenz raeumte der GC das Objekt samt Dismissed-Handler weg, solange es noch angezeigt wird.
    private readonly ConcurrentDictionary<(string Group, string Tag), ToastNotification> shown = new();

    public bool IsAvailable => appId is not null;

    internal static string? AppIdFor(string? launcherPath)
    {
        if (launcherPath is null)
        {
            return null;
        }

        foreach (var (folder, id) in KnownFolders)
        {
            var root = Environment.GetFolderPath(folder).TrimEnd('\\');
            if (root.Length > 0 && launcherPath.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            {
                return id + launcherPath[root.Length..];
            }
        }

        return launcherPath;
    }

    // false: nicht angezeigt (keine App-ID, Windows lehnt ab) - der Aufrufer zeigt dann die Sprechblase.
    public bool Show(PhoneNotification notification)
    {
        if (appId is null)
        {
            return false;
        }

        try
        {
            var xml = new XmlDocument();
            xml.LoadXml(
                "<toast><visual><binding template=\"ToastGeneric\">" +
                $"<text>{SecurityElement.Escape(notification.Title.Length > 0 ? notification.Title : notification.App)}</text>" +
                (notification.Text.Length > 0 ? $"<text>{SecurityElement.Escape(notification.Text)}</text>" : "") +
                $"<text placement=\"attribution\">{SecurityElement.Escape($"{notification.App} · {notification.DeviceName}")}</text>" +
                "</binding></visual></toast>");
            var toast = new ToastNotification(xml);
            if (notification is { DeviceId: { } deviceId, Id: { } id })
            {
                var key = (deviceId.ToString("N"), id);
                toast.Group = key.Item1;
                toast.Tag = id;
                toast.Dismissed += (_, args) =>
                {
                    shown.TryRemove(key, out _);
                    if (args.Reason == ToastDismissalReason.UserCanceled)
                    {
                        onDismissed(deviceId, id);
                    }
                };
                shown[key] = toast;
            }

            ToastNotificationManager.CreateToastNotifier(appId).Show(toast);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Remove(Guid deviceId, string id)
    {
        if (appId is null)
        {
            return;
        }

        var group = deviceId.ToString("N");
        shown.TryRemove((group, id), out _);
        try
        {
            ToastNotificationManager.History.Remove(id, group, appId);
        }
        catch (Exception)
        {
            // Schon weg oder vom Nutzer im Infocenter geloescht - nichts zu tun.
        }
    }
}
