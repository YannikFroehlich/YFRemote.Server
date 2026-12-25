namespace YFRemote.Server.Services;

public interface IClipboardService
{
    Task SetTextAsync(string text);

    Task SetImageAsync(Stream imageStream);

    Task<string?> GetTextAsync();

    // Als PNG; null, wenn die Zwischenablage kein Bild enthaelt.
    Task<byte[]?> GetImageAsync();

    // Aendert sich mit jedem neu kopierten Bild; null ohne Bild. Der Abgleich fragt sie ab, statt
    // jedes Mal ein PNG zu erzeugen.
    Task<string?> GetImageIdAsync();

    // Die Quell-App (meist ein Passwortmanager) hat den Inhalt als vertraulich markiert; der Abgleich
    // laesst ihn dann aus.
    Task<bool> IsSensitiveAsync();

    // Wie "Kopieren" im Explorer: Strg+V fuegt die Dateien danach in einen Ordner oder Chat ein.
    Task SetFilesAsync(IReadOnlyList<string> paths);

    // Fuegt Text ueber die Zwischenablage ein (pressPaste drueckt die Tasten) und stellt deren Inhalt danach
    // wieder her. false: nicht eingefuegt, der Aufrufer tippt ihn. Linux: siehe LinuxInputService.
    Task<bool> TryPasteAsync(string text, Action pressPaste) => Task.FromResult(false);

    // Steigt mit jeder Aenderung der Zwischenablage und kostet fast nichts; null, wo es so etwas
    // nicht gibt (Linux) - dann liest der Abgleich jedes Mal den Inhalt.
    long? ChangeCount => null;
}
