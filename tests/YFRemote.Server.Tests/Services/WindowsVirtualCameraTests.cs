using System.Drawing;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsVirtualCameraTests
{
    private const int Width = 1920;
    private const int Height = 1080;
    private static readonly VirtualCameraFormat Format = new(Width, Height, 60);

    [TestMethod]
    [DataRow(255, 255, 255, 235, 128, 128)]
    [DataRow(0, 0, 0, 16, 128, 128)]
    [DataRow(255, 0, 0, 82, 90, 240)]
    public void ToNv12_MatchesBt601(int r, int g, int b, int y, int u, int v)
    {
        var pixels = new byte[4 * 2 * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            (pixels[i], pixels[i + 1], pixels[i + 2]) = ((byte)b, (byte)g, (byte)r);
        }

        var nv12 = new byte[4 * 2 * 3 / 2];
        WindowsVirtualCamera.ToNv12(pixels, nv12, 4, 2);

        Assert.AreEqual(y, nv12[0]);
        Assert.AreEqual(y, nv12[7]);
        Assert.AreEqual(u, nv12[8]);
        Assert.AreEqual(v, nv12[9]);
    }

    // Liest wie der OBS-Filter: Kopf, dann das Bild an read_idx % 3.
    [TestMethod]
    public void Session_PublishesUprightFramesInTheObsQueueLayout()
    {
        var name = "YFRemoteTest" + Guid.NewGuid().ToString("N");
        using var session = new WindowsVirtualCamera.Session(name, Format);
        using var file = MemoryMappedFile.OpenExisting(name);
        using var view = file.CreateViewAccessor();
        Assert.AreEqual(1, view.ReadInt32(8));
        Assert.AreEqual(Width, view.ReadInt32(28));
        Assert.AreEqual(Height, view.ReadInt32(32));
        Assert.AreEqual(10_000_000 / 60, view.ReadInt64(40));

        // Links weiss, rechts schwarz; eine Vierteldrehung macht daraus oben weiss, unten schwarz.
        session.Write(Jpeg(640, 360), new CameraPicture(1), show: true);

        Assert.AreEqual(2, view.ReadInt32(8));
        var frame = view.ReadInt32(12 + view.ReadInt32(4) % 3 * 4) + 32;
        byte Luma(int x, int y) => view.ReadByte(frame + y * Width + x);
        Assert.IsGreaterThan(200, Luma(Width / 2, 100));
        Assert.IsLessThan(40, Luma(Width / 2, Height - 100));
        Assert.IsLessThan(40, Luma(10, 100), "Hochkant braucht schwarze Raender.");

        // Passende Groesse nimmt den kurzen Weg ohne Zeichnen; 4 = nur gespiegelt.
        session.Write(Jpeg(Width, Height), default, show: true);
        frame = view.ReadInt32(12 + view.ReadInt32(4) % 3 * 4) + 32;
        Assert.IsGreaterThan(200, Luma(10, 100));
        session.Write(Jpeg(Width, Height), new CameraPicture(4), show: true);
        frame = view.ReadInt32(12 + view.ReadInt32(4) % 3 * 4) + 32;
        Assert.IsLessThan(40, Luma(10, 100));
        Assert.IsGreaterThan(200, Luma(Width - 10, 100));
        // Schwarz bleibt auch heller geregelt schwarz.
        session.Write(Jpeg(Width, Height), new CameraPicture(4, Brightness: 100), show: true);
        frame = view.ReadInt32(12 + view.ReadInt32(4) % 3 * 4) + 32;
        Assert.IsLessThan(40, Luma(10, 100));

        Assert.ThrowsExactly<InvalidDataException>(() => session.Write(new byte[] { 1, 2, 3, 4 }, default, show: true));
        Assert.ThrowsExactly<InvalidDataException>(() => session.Write(new byte[] { 0xFF, 0xD8, 3, 4 }, default, show: true));
        Assert.ThrowsExactly<IOException>(() => new WindowsVirtualCamera.Session(name, Format));

        session.Dispose();
        Assert.AreEqual(3, view.ReadInt32(8));
    }

    private static byte[] Jpeg(int width, int height)
    {
        using var bitmap = new Bitmap(width, height);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.Black);
            graphics.FillRectangle(Brushes.White, 0, 0, width / 2, height);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Jpeg);
        return stream.ToArray();
    }
}
