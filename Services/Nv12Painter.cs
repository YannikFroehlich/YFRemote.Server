using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace YFRemote.Server.Services;

// Ein Bild in NV12: erst die Helligkeit, ab Zeile Rows die Farbe in halber Aufloesung (U, V, U, V, ...).
// Stride und Rows sind groesser als das Bild, wenn der Decoder es auf volle Bloecke auffuellt.
internal readonly record struct Nv12Image(
    byte[] Data, int Width, int Height, int Stride, int Rows, bool Bt709 = false, bool FullRange = false);

// Malt ein Bild aufrecht, gespiegelt, eingepasst und nachgeregelt in das feste Format der Webcam.
// Das Ergebnis ist BT.601 mit eingeschraenktem Wertebereich, wie es Programme bei NV12 einer Webcam
// erwarten; HD-Video vom Handy kommt in BT.709.
internal sealed class Nv12Painter(int width, int height)
{
    private const int Black = 16;
    private const int White = 235;

    private readonly byte[] tone = new byte[256];
    private readonly byte[] range = new byte[256];
    private readonly int[] lumaFromBlue = new int[256];
    private readonly int[] lumaFromRed = new int[256];
    // Je Farbwert die Anteile fuer U und V, mit 256 malgenommen.
    private readonly int[] blueFromBlue = new int[256];
    private readonly int[] blueFromRed = new int[256];
    private readonly int[] redFromBlue = new int[256];
    private readonly int[] redFromRed = new int[256];
    private (int Brightness, int Contrast, int Saturation, bool Bt709, bool FullRange)? prepared;

    // target darf source.Data sein, solange nichts gedreht, gespiegelt oder skaliert wird.
    public void Draw(Nv12Image source, CameraPicture picture, byte[] target)
    {
        Prepare(picture, source.Bt709, source.FullRange);
        var turns = picture.Orientation & 3;
        var mirrored = (picture.Orientation & 4) != 0;
        var sideways = turns % 2 == 1;
        var (uprightWidth, uprightHeight) = sideways ? (source.Height, source.Width) : (source.Width, source.Height);

        // Ganzes Bild mit schwarzem Rand: hochkant gehalten bleibt der Kopf im Bild.
        var scale = Math.Min((double)width / uprightWidth, (double)height / uprightHeight);
        var contentWidth = Math.Min(width, (int)Math.Round(uprightWidth * scale / 2) * 2);
        var contentHeight = Math.Min(height, (int)Math.Round(uprightHeight * scale / 2) * 2);
        var left = (width - contentWidth) / 4 * 2;
        var top = (height - contentHeight) / 4 * 2;

        var stride = source.Stride;
        var flipX = turns is 1 or 2 != mirrored;
        var flipY = turns >= 2;
        var lumaX = new Axis(contentWidth, uprightWidth, flipX, sideways ? stride : 1);
        var lumaY = new Axis(contentHeight, uprightHeight, flipY, sideways ? 1 : stride);
        var chromaX = new Axis(contentWidth / 2, uprightWidth / 2, flipX, sideways ? stride : 2);
        var chromaY = new Axis(contentHeight / 2, uprightHeight / 2, flipY, sideways ? 2 : stride);
        var exact = contentWidth == uprightWidth && contentHeight == uprightHeight;
        var chromaStart = stride * source.Rows;
        // Exact liest ohne Grenzpruefung.
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Width, stride);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(source.Height, source.Rows);
        ArgumentOutOfRangeException.ThrowIfLessThan(source.Data.Length, chromaStart / 2 * 3);

        Parallel.For(0, height / 2, pair =>
        {
            var upper = target.AsSpan(pair * 2 * width, width);
            var lower = target.AsSpan((pair * 2 + 1) * width, width);
            var chroma = target.AsSpan((height + pair) * width, width);
            var row = pair * 2 - top;
            if (row < 0 || row >= contentHeight)
            {
                upper.Fill(Black);
                lower.Fill(Black);
                chroma.Fill(128);
                return;
            }

            Bar(0, left, upper, lower, chroma);
            Bar(left + contentWidth, width, upper, lower, chroma);
            var luma = source.Data.AsSpan();
            var colors = luma[chromaStart..];
            if (exact)
            {
                Exact(
                    ref Unsafe.Add(ref MemoryMarshal.GetReference(luma), lumaX.Low[0] + lumaY.Low[row]),
                    ref Unsafe.Add(ref MemoryMarshal.GetReference(colors), chromaX.Low[0] + chromaY.Low[row / 2]),
                    acrossLuma: lumaX.Low[1] - lumaX.Low[0],
                    downLuma: lumaY.Low[row + 1] - lumaY.Low[row],
                    acrossChroma: contentWidth > 2 ? chromaX.Low[1] - chromaX.Low[0] : 0,
                    upper.Slice(left, contentWidth),
                    lower.Slice(left, contentWidth),
                    chroma.Slice(left, contentWidth),
                    source.FullRange);
                return;
            }

            for (var x = 0; x < contentWidth; x += 2)
            {
                var u = range[Sample(colors, chromaX, x / 2, chromaY, row / 2, 0)];
                var v = range[Sample(colors, chromaX, x / 2, chromaY, row / 2, 1)];
                var shift = lumaFromBlue[u] + lumaFromRed[v];
                upper[left + x] = Tone(Sample(luma, lumaX, x, lumaY, row, 0), shift);
                upper[left + x + 1] = Tone(Sample(luma, lumaX, x + 1, lumaY, row, 0), shift);
                lower[left + x] = Tone(Sample(luma, lumaX, x, lumaY, row + 1, 0), shift);
                lower[left + x + 1] = Tone(Sample(luma, lumaX, x + 1, lumaY, row + 1, 0), shift);
                chroma[left + x] = Clamp(128 + ((blueFromBlue[u] + blueFromRed[v] + 128) >> 8));
                chroma[left + x + 1] = Clamp(128 + ((redFromBlue[u] + redFromRed[v] + 128) >> 8));
            }
        });

        byte Tone(int luma, int shift) => this.Tone(luma, shift, source.FullRange);
    }

    // Kein Umrechnen der Groesse, der uebliche Fall: 4K hat acht Millionen Pixel je Bild. Ohne Regler
    // ist die Kurve die Gerade und faellt weg.
    private void Exact(
        ref byte luma,
        ref byte color,
        int acrossLuma,
        int downLuma,
        int acrossChroma,
        Span<byte> upper,
        Span<byte> lower,
        Span<byte> chroma,
        bool fullRange)
    {
        lower = lower[..upper.Length];
        chroma = chroma[..upper.Length];
        var plain = !fullRange && prepared is { Brightness: 0, Contrast: 0 };
        if (plain && prepared is { Bt709: false, Saturation: 0 } && acrossLuma == 1)
        {
            MemoryMarshal.CreateReadOnlySpan(ref luma, upper.Length).CopyTo(upper);
            MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref luma, downLuma), lower.Length).CopyTo(lower);
            MemoryMarshal.CreateReadOnlySpan(ref color, chroma.Length).CopyTo(chroma);
            return;
        }

        for (var x = 0; x + 1 < upper.Length; x += 2)
        {
            var u = range[color];
            var v = range[Unsafe.Add(ref color, 1)];
            var shift = lumaFromBlue[u] + lumaFromRed[v];
            int first = luma;
            int second = Unsafe.Add(ref luma, acrossLuma);
            int third = Unsafe.Add(ref luma, downLuma);
            int fourth = Unsafe.Add(ref luma, acrossLuma + downLuma);
            if (plain)
            {
                upper[x] = Clamp(first + shift);
                upper[x + 1] = Clamp(second + shift);
                lower[x] = Clamp(third + shift);
                lower[x + 1] = Clamp(fourth + shift);
            }
            else
            {
                upper[x] = Tone(first, shift, fullRange);
                upper[x + 1] = Tone(second, shift, fullRange);
                lower[x] = Tone(third, shift, fullRange);
                lower[x + 1] = Tone(fourth, shift, fullRange);
            }

            chroma[x] = Clamp(128 + ((blueFromBlue[u] + blueFromRed[v] + 128) >> 8));
            chroma[x + 1] = Clamp(128 + ((redFromBlue[u] + redFromRed[v] + 128) >> 8));
            luma = ref Unsafe.Add(ref luma, 2 * acrossLuma);
            color = ref Unsafe.Add(ref color, acrossChroma);
        }
    }

    private byte Tone(int luma, int shift, bool fullRange) =>
        tone[Clamp((fullRange ? Black + luma * 219 / 255 : luma) + shift)];

    private static void Bar(int from, int to, Span<byte> upper, Span<byte> lower, Span<byte> chroma)
    {
        upper[from..to].Fill(Black);
        lower[from..to].Fill(Black);
        chroma[from..to].Fill(128);
    }

    private static int Sample(ReadOnlySpan<byte> plane, in Axis x, int column, in Axis y, int row, int offset)
    {
        var near = offset + x.Low[column] + y.Low[row];
        var (wx, wy) = (x.Weight[column], y.Weight[row]);
        var above = plane[near] * (256 - wx) + plane[offset + x.High[column] + y.Low[row]] * wx;
        var below = plane[offset + x.Low[column] + y.High[row]] * (256 - wx) + plane[offset + x.High[column] + y.High[row]] * wx;
        return (above * (256 - wy) + below * wy + 32768) >> 16;
    }

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    private void Prepare(CameraPicture picture, bool bt709, bool fullRange)
    {
        var key = (picture.Brightness, picture.Contrast, picture.Saturation, bt709, fullRange);
        if (prepared == key)
        {
            return;
        }

        prepared = key;
        // Als Kurve statt als Aufschlag: Schwarz bleibt schwarz und nichts reisst in den Lichtern aus.
        var gamma = Math.Pow(2, -picture.Brightness / 100.0);
        var contrast = Math.Pow(2, picture.Contrast / 100.0);
        var saturation = 1 + picture.Saturation / 100.0;
        for (var value = 0; value < 256; value++)
        {
            var level = Math.Pow(Math.Clamp((value - Black) / (double)(White - Black), 0, 1), gamma);
            tone[value] = picture is { Brightness: 0, Contrast: 0 }
                ? (byte)value
                : (byte)Math.Round(Black + (White - Black) * Math.Clamp(0.5 + (level - 0.5) * contrast, 0, 1));
            range[value] = fullRange ? Clamp((int)Math.Round(128 + (value - 128) * 224 / 255.0)) : (byte)value;

            var color = value - 128;
            lumaFromBlue[value] = bt709 ? (int)Math.Round(color * 0.101579) : 0;
            lumaFromRed[value] = bt709 ? (int)Math.Round(color * 0.196076) : 0;
            blueFromBlue[value] = (int)Math.Round(color * saturation * (bt709 ? 0.989854 : 1) * 256);
            blueFromRed[value] = bt709 ? (int)Math.Round(color * saturation * -0.110653 * 256) : 0;
            redFromBlue[value] = bt709 ? (int)Math.Round(color * saturation * -0.072453 * 256) : 0;
            redFromRed[value] = (int)Math.Round(color * saturation * (bt709 ? 0.983398 : 1) * 256);
        }
    }

    // Wo im Quellbild die Spalten oder Zeilen des Ziels liegen, schon in Bytes; dazwischen wird gemittelt.
    private readonly struct Axis
    {
        public readonly int[] Low;
        public readonly int[] High;
        public readonly int[] Weight;

        public Axis(int count, int length, bool reversed, int step)
        {
            (Low, High, Weight) = (new int[count], new int[count], new int[count]);
            for (var i = 0; i < count; i++)
            {
                var position = Math.Clamp((i + 0.5) * length / count - 0.5, 0, length - 1);
                position = reversed ? length - 1 - position : position;
                var low = (int)position;
                Low[i] = low * step;
                High[i] = Math.Min(low + 1, length - 1) * step;
                Weight[i] = (int)((position - low) * 256);
            }
        }
    }
}
