using YFRemote.Server.Models;

namespace YFRemote.Server.Services;

// Haelt die Dateien, die der PC gerade den gekoppelten Geraeten anbietet. Wie die PIN laeuft jede nach
// 10 Minuten ab, damit ein Geraet, das sich Stunden spaeter verbindet, keine laengst vergessenen Dateien
// mehr angeboten bekommt.
public sealed class FileOfferService(TimeProvider timeProvider)
{
    // Mehr stehen auf dem Handy nicht sinnvoll untereinander; darueber hinaus fallen die aeltesten weg.
    public const int MaxOffers = 50;

    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly object syncRoot = new();
    private volatile IReadOnlyList<ActiveOffer> offers = [];

    public event Action<FileOfferMessage>? Offered;

    public event Action<string, string>? Downloaded;

    public FileOfferMessage Offer(string path)
    {
        var file = new FileInfo(path);
        var message = new FileOfferMessage(Guid.NewGuid(), file.Name, file.Length);
        var offer = new ActiveOffer(message, file.FullName, timeProvider.GetUtcNow() + Lifetime);
        lock (syncRoot)
        {
            // Dieselbe Datei noch einmal geschickt: es gilt nur das neue Angebot.
            offers = [.. GetActive().Where(other => other.Path != offer.Path).TakeLast(MaxOffers - 1), offer];
        }

        Offered?.Invoke(message);
        return message;
    }

    public IReadOnlyList<FileOfferMessage> Current => [.. GetActive().Select(offer => offer.Message)];

    public string? TryGetPath(Guid id) => GetActive().FirstOrDefault(offer => offer.Message.Id == id)?.Path;

    public void NotifyDownloaded(string fileName, string deviceName) => Downloaded?.Invoke(fileName, deviceName);

    private IEnumerable<ActiveOffer> GetActive()
    {
        var now = timeProvider.GetUtcNow();
        return offers.Where(offer => now < offer.ExpiresAt);
    }

    private sealed record ActiveOffer(FileOfferMessage Message, string Path, DateTimeOffset ExpiresAt);
}
