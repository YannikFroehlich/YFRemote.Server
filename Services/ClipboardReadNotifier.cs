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

    // Am Handy entfernt: der Tray nimmt sie auch am PC weg.
    public event Action<Guid, string>? PhoneNotificationRemoved;

    public void NotifyPhoneNotification(PhoneNotification notification) => PhoneNotificationReceived?.Invoke(notification);

    public void NotifyPhoneNotificationRemoved(Guid deviceId, string id) => PhoneNotificationRemoved?.Invoke(deviceId, id);
}

// Id: Kennung des Handys fuer diese Benachrichtigung, null bei einer aelteren App (dann kein Abgleich).
// IconPng: optionales App-Logo als PNG (z. B. WhatsApp), fuer Windows-Toast appLogoOverride.
public sealed record PhoneNotification(
    string DeviceName,
    string App,
    string Title,
    string Text,
    Guid? DeviceId = null,
    string? Id = null,
    byte[]? IconPng = null,
    bool CanReply = false);
