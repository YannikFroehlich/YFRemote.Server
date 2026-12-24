using System.ComponentModel;

namespace YFRemote.Server.Services;

// Tasten, die ein Geraet gerade gedrueckt haelt ("keyDown"/"keyUp"), ueber alle Verbindungen gezaehlt:
// halten zwei Buttons oder zwei Geraete dieselbe Taste (etwa Strg), geht sie erst mit dem letzten hoch.
internal sealed class HeldKeys(IInputService input, TimeProvider timeProvider, ILogger logger)
{
    // Der Client wiederholt "keyDown" jede Sekunde. Bleibt das aus (WLAN weg, Browser abgestuerzt), geht
    // die Taste hoch - bis der Server die tote Verbindung selbst bemerkt, vergeht sonst bis zu eine Minute.
    internal static readonly TimeSpan Lease = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    private static readonly HashSet<string> Modifiers = ["CTRL", "SHIFT", "ALT", "WIN"];

    private readonly object gate = new();
    private readonly Dictionary<(RemoteActionSession Session, string Combo), Hold> holds = [];
    private readonly Dictionary<string, int> counts = [];

    // Loslassen, das der PC gerade verweigert (UAC-Abfrage, Sperrbildschirm, Admin-Fenster vorne).
    private readonly HashSet<string> stuck = [];
    private ITimer? retryTimer;

    public void Press(RemoteActionSession session, IReadOnlyList<string> keys)
    {
        var id = (session, string.Join('+', keys));
        lock (gate)
        {
            if (holds.TryGetValue(id, out var existing))
            {
                existing.Timer.Change(Lease, Timeout.InfiniteTimeSpan);
                return;
            }

            var pressed = new List<string>();
            try
            {
                foreach (var key in keys.OrderByDescending(Modifiers.Contains))
                {
                    if (!counts.TryGetValue(key, out var count))
                    {
                        input.KeyDown(key);
                        stuck.Remove(key);
                    }

                    counts[key] = count + 1;
                    pressed.Add(key);
                }
            }
            catch
            {
                ReleaseKeys(pressed);
                throw;
            }

            var timer = timeProvider.CreateTimer(
                _ => Release(session, keys), null, Lease, Timeout.InfiniteTimeSpan);
            holds[id] = new Hold(pressed, timer);
        }
    }

    public void Release(RemoteActionSession session, IReadOnlyList<string> keys)
    {
        lock (gate)
        {
            Release((session, string.Join('+', keys)));
        }
    }

    public void ReleaseAll(RemoteActionSession session)
    {
        lock (gate)
        {
            foreach (var id in holds.Keys.Where(id => id.Session == session).ToList())
            {
                Release(id);
            }
        }
    }

    // Ein Kuerzel laesst am Ende seine Modifikatoren los; ein gehaltener muss dabei unten bleiben.
    public IReadOnlyList<string> WithoutHeldModifiers(IReadOnlyList<string> keys)
    {
        lock (gate)
        {
            return keys.Where(key => !(Modifiers.Contains(key) && counts.ContainsKey(key))).ToList();
        }
    }

    private void Release((RemoteActionSession, string) id)
    {
        if (holds.Remove(id, out var hold))
        {
            hold.Timer.Dispose();
            ReleaseKeys(hold.Keys);
        }
    }

    private void ReleaseKeys(IReadOnlyList<string> pressed)
    {
        foreach (var key in pressed.Reverse())
        {
            if (--counts[key] > 0)
            {
                continue;
            }

            counts.Remove(key);
            if (!TryKeyUp(key))
            {
                stuck.Add(key);
                retryTimer ??= timeProvider.CreateTimer(_ => RetryStuck(), null, RetryInterval, RetryInterval);
            }
        }
    }

    private void RetryStuck()
    {
        lock (gate)
        {
            stuck.RemoveWhere(TryKeyUp);
            if (stuck.Count == 0)
            {
                retryTimer?.Dispose();
                retryTimer = null;
            }
        }
    }

    private bool TryKeyUp(string key)
    {
        try
        {
            input.KeyUp(key);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            logger.LogDebug(ex, "Releasing held key {Key} failed, retrying.", key);
            return false;
        }
    }

    private sealed record Hold(IReadOnlyList<string> Keys, ITimer Timer);
}
