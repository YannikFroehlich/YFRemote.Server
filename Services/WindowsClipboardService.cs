using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace YFRemote.Server.Services;

// System.Windows.Forms.Clipboard verlangt einen STA-Thread (OLE-Zwischenablage), ASP.NET-Core-
// Request-Handler laufen aber auf gewoehnlichen Threadpool-Threads (MTA). Ein dedizierter
// Hintergrund-STA-Thread nimmt die eigentlichen Clipboard-Aufrufe entgegen; Clipboard.SetText/
// SetImage bringen bereits eine interne Retry-Logik gegen den transienten "eine andere App haelt
// die Zwischenablage gerade offen"-Fehler mit.
public sealed class WindowsClipboardService : IClipboardService, IDisposable
{
    private readonly BlockingCollection<Action> workItems = [];
    private readonly Thread staThread;
    // Aenderungen durch eigenes Einfuegen: danach liegt der alte Inhalt wieder da, der Abgleich soll nichts
    // davon merken.
    private uint pasteChanges;

    public WindowsClipboardService()
    {
        staThread = new Thread(RunLoop) { IsBackground = true, Name = "YFRemote-Clipboard" };
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
    }

    public Task SetTextAsync(string text) => RunOnStaThread(() => Clipboard.SetText(text));

    public Task SetImageAsync(Stream imageStream) => RunOnStaThread(() =>
    {
        using var image = Image.FromStream(imageStream);
        Clipboard.SetImage(image);
    });

    public Task<string?> GetTextAsync() =>
        RunOnStaThread(() => Clipboard.ContainsText() ? Clipboard.GetText() : null);

    // Screenshots und "Bild kopieren" liegen als Bitmap vor; PNG zeigt und speichert jedes Geraet.
    public Task<byte[]?> GetImageAsync() => RunOnStaThread(() =>
    {
        using var image = Clipboard.ContainsImage() ? Clipboard.GetImage() : null;
        if (image is null)
        {
            return null;
        }

        using var stream = new MemoryStream();
        image.Save(stream, ImageFormat.Png);
        return (byte[]?)stream.ToArray();
    });

    public long? ChangeCount => GetClipboardSequenceNumber() - Volatile.Read(ref pasteChanges);

    public Task<string?> GetImageIdAsync() => RunOnStaThread(() => Clipboard.ContainsImage()
        ? ChangeCount?.ToString(CultureInfo.InvariantCulture)
        : null);

    public Task<bool> TryPasteAsync(string text, Action pressPaste) => RunOnStaThread(() =>
    {
        // Was ein Passwortmanager kopiert hat, loescht er meist selbst wieder; dabei nicht dazwischengehen.
        if (Clipboard.GetDataObject() is { } data && IsSensitive(data))
        {
            return false;
        }

        var before = GetClipboardSequenceNumber();
        var (pasted, restored) = WindowsClipboardPaste.Run(text, pressPaste);
        if (restored)
        {
            Volatile.Write(ref pasteChanges, pasteChanges + GetClipboardSequenceNumber() - before);
        }

        return pasted;
    });

    public Task<bool> IsSensitiveAsync() =>
        RunOnStaThread(() => Clipboard.GetDataObject() is { } data && IsSensitive(data));

    // Dieselben Markierungen beachten der Windows-Zwischenablageverlauf und die Cloud-Zwischenablage;
    // "Clipboard Viewer Ignore" ist die aeltere Absprache unter Passwortmanagern. Bei den ersten beiden
    // zaehlt, dass es sie gibt, bei den anderen der DWORD 0 ("nicht erlaubt").
    internal static bool IsSensitive(IDataObject data) =>
        data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", autoConvert: false)
        || data.GetDataPresent("Clipboard Viewer Ignore", autoConvert: false)
        || IsDenied(data, "CanIncludeInClipboardHistory")
        || IsDenied(data, "CanUploadToCloudClipboard");

    private static bool IsDenied(IDataObject data, string format) =>
        data.GetDataPresent(format, autoConvert: false)
        && data.GetData(format, autoConvert: false) is MemoryStream { Length: >= sizeof(int) } value
        && BitConverter.ToInt32(value.ToArray()) == 0;

    public Task SetFilesAsync(IReadOnlyList<string> paths) => RunOnStaThread(() =>
    {
        var files = new StringCollection();
        files.AddRange([.. paths]);
        Clipboard.SetFileDropList(files);
    });

    public void Dispose() => workItems.CompleteAdding();

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    private Task RunOnStaThread(Action action) => RunOnStaThread<object?>(() =>
    {
        action();
        return null;
    });

    private Task<T> RunOnStaThread<T>(Func<T> action)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        workItems.Add(() =>
        {
            try
            {
                completion.SetResult(action());
            }
            catch (Exception exception)
            {
                completion.SetException(exception);
            }
        });

        return completion.Task;
    }

    private void RunLoop()
    {
        foreach (var workItem in workItems.GetConsumingEnumerable())
        {
            workItem();
        }
    }
}
