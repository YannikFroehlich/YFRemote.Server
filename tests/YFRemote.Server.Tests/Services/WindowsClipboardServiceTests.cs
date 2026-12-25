using System.Drawing;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

// Diese Tests ueberschreiben kurzzeitig die echte Systemzwischenablage der Maschine, auf der sie
// laufen (STA-Marshaling laesst sich nicht ohne echten Clipboard.SetText/GetImage-Aufruf pruefen).
// Der Testlaeufer-Thread selbst ist nicht STA, deshalb muss auch das Zurueck-Lesen zur Pruefung
// ueber einen eigenen kurzlebigen STA-Thread laufen (RunOnSta) - nicht nur das Schreiben.
// Haelt ein anderes Programm die Zwischenablage laenger als die ~1 s offen, die Clipboard.SetText/
// GetText selbst wiederholen, endet der Test als "nicht aussagekraeftig" statt rot: Auf einem
// Entwickler-PC passierte das in etwa jedem zehnten Lauf, in der CI nie. Um die Verfuegbarkeit
// der Zwischenablage geht es hier nicht, eine ThreadStateException faellt weiter durch.
[TestClass]
public sealed class WindowsClipboardServiceTests
{
    [TestMethod]
    public Task SetTextAsync_MarshalsOntoStaThreadAndWritesRealClipboard() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        var text = $"YFRemote-Test-{Guid.NewGuid():N}";

        await service.SetTextAsync(text);

        Assert.AreEqual(text, ReadClipboardTextUntil(read => read == text));
    });

    [TestMethod]
    public Task SetImageAsync_MarshalsOntoStaThreadAndWritesRealClipboard() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        using var originalImage = new Bitmap(4, 4);
        using var pngStream = new MemoryStream();
        originalImage.Save(pngStream, System.Drawing.Imaging.ImageFormat.Png);
        pngStream.Position = 0;

        await service.SetImageAsync(pngStream);

        Assert.IsTrue(RunOnSta(Clipboard.ContainsImage));
    });

    [TestMethod]
    public Task GetImageIdAsync_ChangesWithEveryNewImageAndIsNullForText() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        using var originalImage = new Bitmap(4, 4);

        RunOnSta(() => { Clipboard.SetImage(originalImage); return true; });
        var first = await service.GetImageIdAsync();
        RunOnSta(() => { Clipboard.SetImage(originalImage); return true; });
        var second = await service.GetImageIdAsync();
        await service.SetTextAsync("kein Bild");

        Assert.IsNotNull(first);
        Assert.AreNotEqual(first, second);
        Assert.IsNull(await service.GetImageIdAsync());
    });

    [TestMethod]
    [DataRow("ExcludeClipboardContentFromMonitorProcessing", 1, true)]
    [DataRow("Clipboard Viewer Ignore", 1, true)]
    [DataRow("CanIncludeInClipboardHistory", 0, true)]
    [DataRow("CanUploadToCloudClipboard", 0, true)]
    [DataRow("CanUploadToCloudClipboard", 1, false)]
    [DataRow("YFRemote-Test", 0, false)]
    public Task IsSensitiveAsync_FollowsTheMarkersOfPasswordManagers(string format, int value, bool expected) =>
        WithRealClipboardAsync(async () =>
        {
            using var service = new WindowsClipboardService();
            RunOnSta(() =>
            {
                var data = new DataObject();
                data.SetText("YFRemote-Test");
                data.SetData(format, autoConvert: false, new MemoryStream(BitConverter.GetBytes(value)));
                Clipboard.SetDataObject(data, copy: true);
                return true;
            });

            Assert.AreEqual(expected, await service.IsSensitiveAsync());
        });

    [TestMethod]
    public Task SetFilesAsync_PutsAFileDropListOnTheRealClipboard() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        var path = Path.Combine(Path.GetTempPath(), $"YFRemote-Test-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(path, "x");
        try
        {
            await service.SetFilesAsync([path]);

            CollectionAssert.AreEqual(
                new[] { path },
                RunOnSta(() => Clipboard.GetFileDropList().Cast<string>().ToArray()));
        }
        finally
        {
            File.Delete(path);
        }
    });

    [TestMethod]
    public Task TryPasteAsync_HandsOverTheTextAndRestoresEveryFormat() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        using var image = new Bitmap(4, 4);
        RunOnSta(() =>
        {
            var data = new DataObject();
            data.SetText("vorher");
            data.SetText("<b>vorher</b>", TextDataFormat.Html);
            data.SetImage(image);
            data.SetData("YFRemote-Test", autoConvert: false, new MemoryStream([1, 2, 3]));
            Clipboard.SetDataObject(data, copy: true);
            return true;
        });
        var changeCount = service.ChangeCount;
        var imageId = await service.GetImageIdAsync();
        Task<string>? target = null;

        var pasted = await service.TryPasteAsync(
            "erste Zeile\nzweite Zeile",
            () => target = Task.Run(() => RunOnSta(Clipboard.GetText)));

        Assert.IsTrue(pasted);
        Assert.AreEqual("erste Zeile\r\nzweite Zeile", await target!);
        var (text, html, width, custom) = RunOnSta(() => (
            Clipboard.GetText(),
            Clipboard.GetText(TextDataFormat.Html),
            Clipboard.GetImage()?.Width,
            ((MemoryStream?)Clipboard.GetDataObject()?.GetData("YFRemote-Test", autoConvert: false))?.ToArray()));
        Assert.AreEqual("vorher", text);
        Assert.AreEqual("<b>vorher</b>", html);
        Assert.AreEqual(4, width);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, custom);
        // Der Abgleich darf davon nichts merken, sonst schickt er dasselbe Bild noch einmal an die Geraete.
        Assert.AreEqual(changeCount, service.ChangeCount);
        Assert.AreEqual(imageId, await service.GetImageIdAsync());
    });

    [TestMethod]
    public Task TryPasteAsync_WhenNobodyFetchesTheText_ReportsItAndRestores() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        await service.SetTextAsync("vorher");

        Assert.IsFalse(await service.TryPasteAsync("langer Text", () => { }));

        Assert.AreEqual("vorher", ReadClipboardTextUntil(read => read == "vorher"));
    });

    [TestMethod]
    public Task TryPasteAsync_KeepsWhatWasCopiedMeanwhile() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        await service.SetTextAsync("vorher");
        var changeCount = service.ChangeCount;

        await service.TryPasteAsync("langer Text", () => Task.Run(() => RunOnSta(() =>
        {
            Clipboard.SetText("neu kopiert");
            return true;
        })));

        Assert.AreEqual("neu kopiert", ReadClipboardTextUntil(read => read == "neu kopiert"));
        Assert.AreNotEqual(changeCount, service.ChangeCount);
    });

    [TestMethod]
    public Task TryPasteAsync_LeavesConfidentialContentAlone() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();
        RunOnSta(() =>
        {
            var data = new DataObject();
            data.SetText("geheim");
            data.SetData("CanIncludeInClipboardHistory", autoConvert: false, new MemoryStream(new byte[4]));
            Clipboard.SetDataObject(data, copy: true);
            return true;
        });
        var changeCount = service.ChangeCount;

        Assert.IsFalse(await service.TryPasteAsync("langer Text", () => Assert.Fail("Es wurde eingefuegt.")));

        Assert.AreEqual(changeCount, service.ChangeCount);
    });

    [TestMethod]
    public Task SetTextAsync_CalledConcurrently_CompletesAllWithoutThreadStateException() => WithRealClipboardAsync(async () =>
    {
        using var service = new WindowsClipboardService();

        await Task.WhenAll(Enumerable.Range(0, 5).Select(i => service.SetTextAsync($"concurrent-{i}")));

        // Nur "kein Werfen einer ThreadStateException" ist hier die eigentliche Aussage - welcher
        // der fuenf Werte am Ende gewinnt, ist Zufall (letzter STA-Auftrag in der Warteschlange).
        Assert.IsTrue(ReadClipboardTextUntil(read => read.StartsWith("concurrent-", StringComparison.Ordinal))
            .StartsWith("concurrent-", StringComparison.Ordinal));
    });

    private static async Task WithRealClipboardAsync(Func<Task> test)
    {
        try
        {
            await test();
        }
        catch (ExternalException)
        {
            Assert.Inconclusive("Zwischenablage war von einem anderen Prozess belegt.");
        }
    }

    // Gleicher Entwickler-PC: Direkt nach dem Schreiben war die Zwischenablage gelegentlich kurz
    // leer, weil ein anderes Programm sie gerade neu befuellte. Ein Schreibfehler des Services
    // bleibt auch nach 1 s falsch und laesst den Test weiter scheitern.
    private static string ReadClipboardTextUntil(Func<string, bool> isExpected)
    {
        var read = RunOnSta(Clipboard.GetText);
        for (var attempt = 1; attempt < 10 && !isExpected(read); attempt++)
        {
            Thread.Sleep(100);
            read = RunOnSta(Clipboard.GetText);
        }

        return read;
    }

    private static T RunOnSta<T>(Func<T> func)
    {
        var result = default(T);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result!;
    }
}
