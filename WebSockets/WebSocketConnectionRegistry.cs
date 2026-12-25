using System.Text.Json;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;

namespace YFRemote.Server.WebSockets;

// Erlaubt es, offene /ws-Verbindungen und Bildschirm-Streams eines Geräts gezielt zu beenden (z.B. beim Entkoppeln
// im Tray), ohne dass der Client selbst die Verbindung schließt. Der Tray zeigt darüber auch an,
// welche Geräte gerade verbunden sind.
// historyFilePath: Verlauf fuer das YFRemote-Fenster (history.json neben devices.json); ohne nur im Speicher.
public sealed class WebSocketConnectionRegistry(string? historyFilePath = null)
{
    private readonly object syncRoot = new();
    private readonly Dictionary<Guid, List<CancellationTokenSource>> connectionsByDeviceId = new();
    private readonly Dictionary<Guid, PhoneStatus> phoneStatusByDeviceId = new();
    private int foregroundConnections;
    // Entkoppelte Geraete raeumt PairingService beim naechsten Start weg (KeepActivityOf).
    private readonly Dictionary<Guid, List<DeviceActivity>> activityByDeviceId = LoadActivity(historyFilePath);

    internal const int MaxActivitiesPerDevice = 20;

    // Kommt auf dem Thread der Verbindung, ausserhalb der Sperre.
    public event Action? ConnectionsChanged;

    // Erste Verbindung eines Geraets auf bzw. letzte zu; fuer AutomationService.
    public event Action<Guid>? DeviceConnected;

    public event Action<Guid>? DeviceDisconnected;

    // Jede offene Verbindung des Geraets schickt die Meldung ("ring", "dismissPhoneNotification").
    public event Action<Guid, object>? PushRequested;

    // Eigener Text aus einem Makro: abonniert von jeder Verbindung, die Benachrichtigungen zeigen darf.
    public event Action<PcNotificationMessage>? NotifyRequested;

    // false: gerade ist kein solches Geraet verbunden.
    public bool Notify(string text)
    {
        var receivers = NotifyRequested;
        receivers?.Invoke(new PcNotificationMessage(0, "YFRemote", string.Empty, text));
        return receivers is not null;
    }

    // "Gerät suchen" im Tray.
    public void Ring(Guid deviceId) => Push(deviceId, new RingMessage());

    public void Push(Guid deviceId, object message) => PushRequested?.Invoke(deviceId, message);

    // An jedes verbundene Geraet ausser dem, von dem die Aenderung kam.
    public void PushToOthers(Guid exceptDeviceId, object message)
    {
        List<Guid> deviceIds;
        lock (syncRoot)
        {
            deviceIds = [.. connectionsByDeviceId.Keys.Where(id => id != exceptDeviceId)];
        }

        foreach (var deviceId in deviceIds)
        {
            Push(deviceId, message);
        }
    }

    public bool IsConnected(Guid deviceId)
    {
        lock (syncRoot)
        {
            return connectionsByDeviceId.ContainsKey(deviceId);
        }
    }

    public int ConnectedDeviceCount
    {
        get
        {
            lock (syncRoot)
            {
                return connectionsByDeviceId.Count;
            }
        }
    }

    // Ob jemand YFRemote gerade benutzt: ohne die Hintergrundverbindungen der Android-App, die den
    // ganzen Tag offen sind.
    public bool InUse
    {
        get
        {
            lock (syncRoot)
            {
                return foregroundConnections > 0;
            }
        }
    }

    // Gilt nur, solange das Geraet verbunden ist - danach waere der Akkustand veraltet.
    public PhoneStatus? GetPhoneStatus(Guid deviceId)
    {
        lock (syncRoot)
        {
            return phoneStatusByDeviceId.GetValueOrDefault(deviceId);
        }
    }

    public void SetPhoneStatus(Guid deviceId, PhoneStatus status)
    {
        lock (syncRoot)
        {
            if (!connectionsByDeviceId.ContainsKey(deviceId) || phoneStatusByDeviceId.GetValueOrDefault(deviceId) == status)
            {
                return;
            }

            phoneStatusByDeviceId[deviceId] = status;
        }

        ConnectionsChanged?.Invoke();
    }

    // Eine beendete Verbindung fuer den Verlauf im YFRemote-Fenster, neueste zuerst.
    public void RecordActivity(Guid deviceId, DeviceActivity activity)
    {
        lock (syncRoot)
        {
            if (!activityByDeviceId.TryGetValue(deviceId, out var activities))
            {
                activities = [];
                activityByDeviceId[deviceId] = activities;
            }

            activities.Insert(0, activity);
            if (activities.Count > MaxActivitiesPerDevice)
            {
                activities.RemoveAt(activities.Count - 1);
            }

            SaveActivity();
        }
    }

    // Beim Start: der Verlauf entkoppelter oder abgelaufener Geraete soll nicht liegen bleiben.
    internal void KeepActivityOf(IEnumerable<Guid> deviceIds)
    {
        var keep = deviceIds.ToHashSet();
        lock (syncRoot)
        {
            if (activityByDeviceId.Keys.Where(id => !keep.Contains(id)).ToList() is not { Count: > 0 } removed)
            {
                return;
            }

            removed.ForEach(id => activityByDeviceId.Remove(id));
            SaveActivity();
        }
    }

    private void SaveActivity()
    {
        if (historyFilePath is null)
        {
            return;
        }

        try
        {
            UserSettingsStore.WriteAtomically(historyFilePath, JsonSerializer.SerializeToUtf8Bytes(activityByDeviceId));
        }
        catch (IOException)
        {
            // Nur der Verlauf: lieber einen Eintrag verlieren als die Verbindung stoeren.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Eine beschaedigte Datei kostet nur den Verlauf, kein Grund fuer einen Startfehler.
    private static Dictionary<Guid, List<DeviceActivity>> LoadActivity(string? filePath)
    {
        try
        {
            return filePath is not null && File.Exists(filePath)
                ? JsonSerializer.Deserialize<Dictionary<Guid, List<DeviceActivity>>>(File.ReadAllBytes(filePath)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    public IReadOnlyList<DeviceActivity> GetActivity(Guid deviceId)
    {
        lock (syncRoot)
        {
            return activityByDeviceId.TryGetValue(deviceId, out var activities) ? [.. activities] : [];
        }
    }

    public IDisposable Register(Guid deviceId, CancellationTokenSource connectionCts, bool background = false)
    {
        var first = false;
        lock (syncRoot)
        {
            foregroundConnections += background ? 0 : 1;
            if (!connectionsByDeviceId.TryGetValue(deviceId, out var connections))
            {
                first = true;
                connections = [];
                connectionsByDeviceId[deviceId] = connections;
            }

            connections.Add(connectionCts);
        }

        ConnectionsChanged?.Invoke();
        if (first)
        {
            DeviceConnected?.Invoke(deviceId);
        }

        return new Registration(this, deviceId, connectionCts, background);
    }

    public void CloseConnections(Guid deviceId)
    {
        List<CancellationTokenSource>? connections;
        lock (syncRoot)
        {
            if (!connectionsByDeviceId.TryGetValue(deviceId, out var tracked))
            {
                return;
            }

            connections = [.. tracked];
        }

        foreach (var connectionCts in connections)
        {
            try
            {
                connectionCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Verbindung wurde zwischen dem Erfassen der Liste und dem Abbruch bereits beendet.
            }
        }
    }

    private void Unregister(Guid deviceId, CancellationTokenSource connectionCts, bool background)
    {
        var last = false;
        lock (syncRoot)
        {
            foregroundConnections -= background ? 0 : 1;
            if (!connectionsByDeviceId.TryGetValue(deviceId, out var connections))
            {
                return;
            }

            connections.Remove(connectionCts);
            if (connections.Count == 0)
            {
                last = true;
                connectionsByDeviceId.Remove(deviceId);
                phoneStatusByDeviceId.Remove(deviceId);
            }
        }

        ConnectionsChanged?.Invoke();
        if (last)
        {
            DeviceDisconnected?.Invoke(deviceId);
        }
    }

    private sealed class Registration(
        WebSocketConnectionRegistry registry,
        Guid deviceId,
        CancellationTokenSource connectionCts,
        bool background) : IDisposable
    {
        public void Dispose() => registry.Unregister(deviceId, connectionCts, background);
    }
}
