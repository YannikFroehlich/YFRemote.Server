namespace YFRemote.Server.Services;

// Fragt eine Quelle (Zwischenablage, Medienstatus) im festen Takt ab, solange mindestens eine
// Verbindung zuhoert, und meldet nur Aenderungen. Ohne Zuhoerer laeuft kein Timer - die
// Zwischenablage wird dann gar nicht gelesen.
// ponytail: Abfrage im festen Takt statt Systemereignissen; reicht fuer Anzeige und Abgleich (die
// Zwischenablage unter Windows fragt guenstig alle 100 ms, siehe ClipboardPoll). Ereignisse
// (AddClipboardFormatListener, GSMTC-Events) erst, wenn die Verzoegerung stoert.
public sealed class PollingBroadcaster<T>(
    Func<Task<T>> poll,
    TimeSpan interval,
    bool announceCurrent,
    ILogger logger)
{
    private readonly object syncRoot = new();
    private readonly List<Action<T>> subscribers = [];
    // Wollen den aktuellen Stand, obwohl die Quelle ihn sonst nicht meldet, und warten auf die erste Abfrage.
    private readonly List<Action<T>> awaitingFirst = [];
    private System.Threading.Timer? timer;
    private bool hasValue;
    private T? lastValue;
    private int polling;

    // announceCurrent: ein neuer Zuhoerer bekommt sofort den letzten Stand (Medienstatus). Ohne
    // nur echte Aenderungen ab jetzt (Zwischenablage - kein Abgleich alter Inhalte beim Einschalten),
    // ausser dieser Zuhoerer verlangt ihn mit announceNow.
    public IDisposable Subscribe(Action<T> onChanged, bool announceNow = false)
    {
        lock (syncRoot)
        {
            subscribers.Add(onChanged);

            if (subscribers.Count == 1)
            {
                // Timeout.InfiniteTimeSpan: kein Timer, Tests rufen PollAsync selbst auf.
                timer = interval == Timeout.InfiniteTimeSpan
                    ? null
                    : new System.Threading.Timer(_ => _ = PollAsync(), null, TimeSpan.Zero, interval);
            }
            else if ((announceCurrent || announceNow) && hasValue)
            {
                onChanged(lastValue!);
            }

            if (announceNow && !hasValue)
            {
                awaitingFirst.Add(onChanged);
            }
        }

        return new Subscription(this, onChanged);
    }

    internal async Task PollAsync()
    {
        if (Interlocked.Exchange(ref polling, 1) == 1)
        {
            return;
        }

        try
        {
            T value;
            try
            {
                value = await poll();
            }
            catch (Exception exception)
            {
                logger.LogDebug(exception, "Polling {Source} failed.", typeof(T).Name);
                return;
            }

            Action<T>[] targets;
            lock (syncRoot)
            {
                if (subscribers.Count == 0
                    || (hasValue && EqualityComparer<T>.Default.Equals(lastValue, value)))
                {
                    return;
                }

                targets = hasValue || announceCurrent ? [.. subscribers] : [.. awaitingFirst];
                awaitingFirst.Clear();
                hasValue = true;
                lastValue = value;
            }

            foreach (var target in targets)
            {
                target(value);
            }
        }
        finally
        {
            Volatile.Write(ref polling, 0);
        }
    }

    private void Unsubscribe(Action<T> onChanged)
    {
        lock (syncRoot)
        {
            awaitingFirst.Remove(onChanged);
            if (!subscribers.Remove(onChanged) || subscribers.Count > 0)
            {
                return;
            }

            timer?.Dispose();
            timer = null;
            hasValue = false;
            lastValue = default;
        }
    }

    private sealed class Subscription(PollingBroadcaster<T> owner, Action<T> onChanged) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Unsubscribe(onChanged);
            }
        }
    }
}
