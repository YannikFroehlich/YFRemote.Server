using System.Collections.Concurrent;
using System.IO;
using System.Security;
using System.Security.Cryptography;
using System.Xml.Linq;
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
    private const int MaxCachedIcons = 50;

    private static readonly (Environment.SpecialFolder Folder, string Id)[] KnownFolders =
    [
        (Environment.SpecialFolder.ProgramFiles, "{6D809377-6AF0-444B-8957-A3773F02200E}"),
        (Environment.SpecialFolder.LocalApplicationData, "{F1B32785-6FBA-4FCF-9D55-7B8E7F157091}"),
    ];

    private static readonly string IconCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "YFRemote",
        "toast-icons");

    private readonly string? appId = ResolveAppId(AppContext.BaseDirectory, WindowsStartupService.GetLauncherPath());

    // Ohne Referenz raeumte der GC das Objekt samt Dismissed-Handler weg, solange es noch angezeigt wird.
    private readonly ConcurrentDictionary<(string Group, string Tag), ToastNotification> shown = new();

    public bool IsAvailable => appId is not null;

    // Velopack 1.2 traegt in current\sq.version die exakte Shortcut-AUMID ein ("velopack.YFRemote" bzw.
    // "velopack.YFRemoteDev"). Nur wenn sie fehlt, auf den Pfad der Start-EXE zurueckfallen.
    internal static string? ResolveAppId(string baseDirectory, string? launcherPath) =>
        ReadShortcutAumid(baseDirectory) ?? AppIdFor(launcherPath);

    internal static string? ReadShortcutAumid(string baseDirectory)
    {
        try
        {
            var sqVersion = Path.Combine(baseDirectory, "sq.version");
            if (!File.Exists(sqVersion))
            {
                return null;
            }

            var doc = XDocument.Load(sqVersion);
            var aumid = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "shortcutAumid")?.Value?.Trim();
            return string.IsNullOrEmpty(aumid) ? null : aumid;
        }
        catch (Exception)
        {
            return null;
        }
    }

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

    internal static string BuildToastXml(PhoneNotification notification, string? iconPath)
    {
        var iconElement = iconPath is { Length: > 0 }
            ? $"<image placement=\"appLogoOverride\" hint-crop=\"none\" src=\"{SecurityElement.Escape(new Uri(iconPath).AbsoluteUri)}\" />"
            : "";
        return "<toast><visual><binding template=\"ToastGeneric\">" +
            iconElement +
            $"<text>{SecurityElement.Escape(notification.Title.Length > 0 ? notification.Title : notification.App)}</text>" +
            (notification.Text.Length > 0 ? $"<text>{SecurityElement.Escape(notification.Text)}</text>" : "") +
            $"<text placement=\"attribution\">{SecurityElement.Escape($"{notification.App} · {notification.DeviceName}")}</text>" +
            "</binding></visual></toast>";
    }

    // Schreibt das validierte App-Icon nach Hash-Name in den lokalen Cache; dieselbe App (z. B. WhatsApp)
    // nutzt bei jeder weiteren Benachrichtigung dieselbe Datei.
    internal static string? SaveIcon(byte[]? png, string directory, int maxFiles = MaxCachedIcons)
    {
        if (png is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(directory);
            var hash = Convert.ToHexStringLower(SHA256.HashData(png))[..16];
            var path = Path.Combine(directory, $"{hash}.png");
            if (!File.Exists(path))
            {
                var tmp = path + ".tmp";
                File.WriteAllBytes(tmp, png);
                File.Move(tmp, path, overwrite: true);
                PruneIcons(directory, maxFiles);
            }
            else
            {
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }

            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void PruneIcons(string directory, int maxFiles)
    {
        try
        {
            var files = new DirectoryInfo(directory).GetFiles("*.png");
            if (files.Length <= maxFiles)
            {
                return;
            }

            foreach (var old in files.OrderByDescending(f => f.LastWriteTimeUtc).Skip(maxFiles))
            {
                try
                {
                    old.Delete();
                }
                catch (Exception)
                {
                }
            }
        }
        catch (Exception)
        {
        }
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
            var iconPath = SaveIcon(notification.IconPng, IconCacheDir);
            var xml = new XmlDocument();
            xml.LoadXml(BuildToastXml(notification, iconPath));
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
