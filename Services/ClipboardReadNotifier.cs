using System.Collections.Concurrent;

namespace YFRemote.Server.Services;

// Ein gekoppeltes Geraet kann die PC-Zwischenablage (ggf. mit Passwoertern) auslesen - der Tray
// zeigt das jedes Mal an, damit ein unerwarteter Zugriff am PC auffaellt. Beim automatischen
// Abgleich nur einmal pro Geraet und Programmlauf: das Geraet schaltet ihn bei jedem
// Wiederverbinden erneut ein, und jede kopierte Zeile als Sprechblase waere zu viel.
// Ebenso einmal, wenn ein Geraet die Windows-Benachrichtigungen weitergeleitet bekommt.
public sealed class ClipboardReadNotifier
{
    private readonly ConcurrentDictionary<string, bool> syncAnnounced = new();
    private readonly ConcurrentDictionary<string, bool> notificationsAnnounced = new();

    public event Action<string>? Read;

    public event Action<string>? SyncEnabled;

    public event Action<string>? NotificationsEnabled;

    // Ein Geraet mit Abgleich bekommt ohnehin alles Neue, und das wurde schon einmal angezeigt;
    // sonst kaeme fuer jedes am PC kopierte Bild, das es holt, eine Sprechblase.
    public void NotifyRead(string deviceName)
    {
        if (!syncAnnounced.ContainsKey(deviceName))
        {
            Read?.Invoke(deviceName);
        }
    }

    public void NotifySyncEnabled(string deviceName)
    {
        if (syncAnnounced.TryAdd(deviceName, true))
        {
            SyncEnabled?.Invoke(deviceName);
        }
    }

    public void NotifyNotificationsEnabled(string deviceName)
    {
        if (notificationsAnnounced.TryAdd(deviceName, true))
        {
            NotificationsEnabled?.Invoke(deviceName);
        }
    }

    // Jede einzeln: das Handy schickt sie nur, solange dort "Benachrichtigungen an PC senden" an ist.
    public event Action<PhoneNotification>? PhoneNotificationReceived;

    public void NotifyPhoneNotification(PhoneNotification notification) => PhoneNotificationReceived?.Invoke(notification);
}

public sealed record PhoneNotification(string DeviceName, string App, string Title, string Text);
