using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class Nv12PainterTests
{
    // Vier Ecken mit eigener Helligkeit und Farbe; der Decoder haengt Fuellung an Zeilen und Hoehe.
    private const int Width = 64;
    private const int Height = 32;
    private const int Stride = 80;
    private const int Rows = 48;

    [TestMethod]
    // Ecken des Ergebnisses: oben links, oben rechts, unten links, unten rechts. 1 2 / 3 4 ist die Vorlage.
    [DataRow(0, 1, 2, 3, 4)]
    [DataRow(1, 3, 1, 4, 2)]
    [DataRow(2, 4, 3, 2, 1)]
    [DataRow(3, 2, 4, 1, 3)]
    [DataRow(4, 2, 1, 4, 3)]
    [DataRow(5, 1, 3, 2, 4)]
    [DataRow(6, 3, 4, 1, 2)]
    [DataRow(7, 4, 2, 3, 1)]
    public void Draw_TurnsAndMirrorsLikeRotateFlip(int orientation, int topLeft, int topRight, int bottomLeft, int bottomRight)
    {
        var sideways = orientation % 2 == 1;
        // Einmal genau passend, einmal mit Umrechnen der Groesse.
        foreach (var scale in new[] { 1, 2 })
        {
            var (width, height) = ((sideways ? Height : Width) * scale, (sideways ? Width : Height) * scale);
            var target = new byte[width * height * 3 / 2];
            new Nv12Painter(width, height).Draw(Corners(), new CameraPicture(orientation), target);

            void Check(int corner, int x, int y)
            {
                var chroma = width * height + y / 2 * width + x / 2 * 2;
                Assert.AreEqual(corner * 40, target[y * width + x]);
                Assert.AreEqual(100 + corner * 10, target[chroma]);
                Assert.AreEqual(200 - corner * 10, target[chroma + 1]);
            }

            Check(topLeft, 0, 0);
            Check(topRight, width - 1, 0);
            Check(bottomLeft, 0, height - 1);
            Check(bottomRight, width - 1, height - 1);
        }
    }

    [TestMethod]
    public void Draw_KeepsAnUprightPhoneInsideBlackBars()
    {
        const int width = 128;
        const int height = 64;
        var target = new byte[width * height * 3 / 2];
        Array.Fill(target, (byte)77);
        new Nv12Painter(width, height).Draw(Corners(), new CameraPicture(1), target);

        // 32 breit in der Mitte, bei 48 bis 79.
        foreach (var (x, y, luma) in new[] { (0, 0, 16), (47, 63, 16), (48, 0, 120), (79, 0, 40), (80, 0, 16), (127, 63, 16) })
        {
            Assert.AreEqual(luma, target[y * width + x], $"{x}, {y}");
        }

        Assert.AreEqual(128, target[width * height]);
        Assert.AreEqual(128, target[^1]);
    }

    [TestMethod]
    [DataRow(255, 0, 0)]
    [DataRow(0, 255, 0)]
    [DataRow(0, 0, 255)]
    [DataRow(200, 150, 120)]
    public void Draw_ConvertsHdColoursForWebcams(int r, int g, int b)
    {
        foreach (var fullRange in new[] { false, true })
        {
            var (y, u, v) = Encode(r, g, b, 0.2126, 0.0722, fullRange);
            var target = new byte[4 * 2 * 3 / 2];
            new Nv12Painter(4, 2).Draw(
                new Nv12Image([y, y, y, y, y, y, y, y, u, v, u, v], 4, 2, 4, 2, Bt709: true, fullRange), new CameraPicture(0), target);

            var expected = Encode(r, g, b, 0.299, 0.114, fullRange: false);
            Assert.AreEqual(expected.Y, target[0], 2.0);
            Assert.AreEqual(expected.U, target[8], 2.0);
            Assert.AreEqual(expected.V, target[9], 2.0);
        }
    }

    [TestMethod]
    public void Draw_AdjustsInPlaceWithoutTouchingBlackAndWhite()
    {
        byte[] Draw(CameraPicture picture)
        {
            var frame = new byte[] { 16, 235, 100, 160, 16, 235, 100, 160, 100, 180, 100, 180 };
            new Nv12Painter(4, 2).Draw(new Nv12Image(frame, 4, 2, 4, 2), picture, frame);
            return frame;
        }

        CollectionAssert.AreEqual(new byte[] { 16, 235, 100, 160, 16, 235, 100, 160, 100, 180, 100, 180 }, Draw(new CameraPicture(0)));

        var brighter = Draw(new CameraPicture(0, Brightness: 100));
        Assert.AreEqual(16, brighter[0]);
        Assert.AreEqual(235, brighter[1]);
        Assert.IsGreaterThan(140, brighter[2]);
        Assert.IsLessThan(70, Draw(new CameraPicture(0, Brightness: -100))[2]);

        var contrast = Draw(new CameraPicture(0, Contrast: 50));
        Assert.IsLessThan(100, contrast[2]);
        Assert.IsGreaterThan(160, contrast[3]);

        CollectionAssert.AreEqual(new byte[] { 128, 128, 128, 128 }, Draw(new CameraPicture(0, Saturation: -100))[8..]);
        CollectionAssert.AreEqual(new byte[] { 72, 232, 72, 232 }, Draw(new CameraPicture(0, Saturation: 100))[8..]);
    }

    private static Nv12Image Corners()
    {
        var data = new byte[Stride * Rows * 3 / 2];
        Array.Fill(data, (byte)255);
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var corner = 1 + (x >= Width / 2 ? 1 : 0) + (y >= Height / 2 ? 2 : 0);
                data[y * Stride + x] = (byte)(corner * 40);
                data[(Rows + y / 2) * Stride + x] = (byte)(x % 2 == 0 ? 100 + corner * 10 : 200 - corner * 10);
            }
        }

        return new Nv12Image(data, Width, Height, Stride, Rows);
    }

    private static (byte Y, byte U, byte V) Encode(int r, int g, int b, double red, double blue, bool fullRange)
    {
        var y = red * r + (1 - red - blue) * g + blue * b;
        var u = (b - y) / (2 * (1 - blue));
        var v = (r - y) / (2 * (1 - red));
        return fullRange
            ? ((byte)Math.Round(y), (byte)Math.Clamp(Math.Round(128 + u), 0, 255), (byte)Math.Clamp(Math.Round(128 + v), 0, 255))
            : ((byte)Math.Round(16 + y * 219 / 255), (byte)Math.Round(128 + u * 224 / 255), (byte)Math.Round(128 + v * 224 / 255));
    }
}
