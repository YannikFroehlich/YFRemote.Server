using YFRemote.Server.Models;

namespace YFRemote.Server.Services;

// Was der Zwischenablage-Abgleich bei jeder Abfrage meldet: Text, sonst die Kennung eines Bildes,
// sonst null (auch fuer zu langen und fuer vertraulichen Inhalt). Mit ChangeCount (Windows) wird der Inhalt nur nach einer
// Aenderung gelesen, sonst bleibt es beim letzten Stand - so kann der Abgleich alle 100 ms fragen,
// und am PC Kopiertes ist am Geraet, bevor man dorthin gewechselt hat.
public static class ClipboardPoll
{
    public static readonly TimeSpan FastInterval = TimeSpan.FromMilliseconds(100);

    public static Func<Task<ClipboardMessage?>> Create(IClipboardService clipboard, int maxTextLength)
    {
        long? lastCount = null;
        ClipboardMessage? last = null;
        return async () =>
        {
            var count = clipboard.ChangeCount;
            if (count is not null && count == lastCount)
            {
                return last;
            }

            // Vor und nach dem Lesen pruefen: der Inhalt kann dazwischen wechseln.
            var message = await clipboard.IsSensitiveAsync() ? null : await ReadAsync(clipboard, maxTextLength);
            last = message is null || await clipboard.IsSensitiveAsync() ? null : message;
            lastCount = count;
            return last;
        };
    }

    private static async Task<ClipboardMessage?> ReadAsync(IClipboardService clipboard, int maxTextLength) =>
        await clipboard.GetTextAsync() is { Length: > 0 } text
            ? text.Length <= maxTextLength ? new ClipboardMessage(text) : null
            : await clipboard.GetImageIdAsync() is { } imageId
                ? new ClipboardMessage(null, imageId)
                : null;
}
