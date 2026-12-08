using YFRemote.Server.Models;

namespace YFRemote.Server.WebSockets;

// Erlaubt es, offene /ws-Verbindungen und Bildschirm-Streams eines Geräts gezielt zu beenden (z.B. beim Entkoppeln
// im Tray), ohne dass der Client selbst die Verbindung schließt. Der Tray zeigt darüber auch an,
// welche Geräte gerade verbunden sind.
public sealed class WebSocketConnectionRegistry
{
    private readonly object syncRoot = new();
    private readonly Dictionary<Guid, List<CancellationTokenSource>> connectionsByDeviceId = new();
    private readonly Dictionary<Guid, PhoneStatus> phoneStatusByDeviceId = new();

    // Kommt auf dem Thread der Verbindung, ausserhalb der Sperre.
    public event Action? ConnectionsChanged;

    // Jede offene Verbindung des Geraets schickt die Meldung ("ring", "dismissPhoneNotification").
    public event Action<Guid, object>? PushRequested;

    // "Gerät suchen" im Tray.
    public void Ring(Guid deviceId) => Push(deviceId, new RingMessage());

    public void Push(Guid deviceId, object message) => PushRequested?.Invoke(deviceId, message);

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

    public IDisposable Register(Guid deviceId, CancellationTokenSource connectionCts)
    {
        lock (syncRoot)
        {
            if (!connectionsByDeviceId.TryGetValue(deviceId, out var connections))
            {
                connections = [];
                connectionsByDeviceId[deviceId] = connections;
            }

            connections.Add(connectionCts);
        }

        ConnectionsChanged?.Invoke();
        return new Registration(this, deviceId, connectionCts);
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

    private void Unregister(Guid deviceId, CancellationTokenSource connectionCts)
    {
        lock (syncRoot)
        {
            if (!connectionsByDeviceId.TryGetValue(deviceId, out var connections))
            {
                return;
            }

            connections.Remove(connectionCts);
            if (connections.Count == 0)
            {
                connectionsByDeviceId.Remove(deviceId);
                phoneStatusByDeviceId.Remove(deviceId);
            }
        }

        ConnectionsChanged?.Invoke();
    }

    private sealed class Registration(
        WebSocketConnectionRegistry registry,
        Guid deviceId,
        CancellationTokenSource connectionCts) : IDisposable
    {
        public void Dispose() => registry.Unregister(deviceId, connectionCts);
    }
}
