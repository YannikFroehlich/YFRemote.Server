using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using SharpGen.Runtime;

namespace YFRemote.Server.Services;

// Schreibt die Bilder in den gemeinsamen Speicher der OBS Virtual Camera, einem DirectShow-Filter,
// den OBS Studio mitinstalliert. Ein eigener Kameratreiber braeuchte eine Signatur und Adminrechte.
// Aufbau des Speichers: shared/obs-shared-memory-queue in obsproject/obs-studio.
public sealed class WindowsVirtualCamera : IVirtualCamera
{
    private const string QueueName = "OBSVirtualCamVideo";
    private const string FilterClsid = "{A3FCE0F5-3493-419F-958A-ABA1250EC20B}";

    // Der Filter gibt den Speicher erst frei, wenn er das Ende gesehen hat; ein schneller Neustart
    // laeuft sonst in "belegt".
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(2);

    public VirtualCameraStatus GetStatus() => new(IsInstalled(), IsInUse(QueueName), WindowsVideoDecoder.SupportedCodecs);

    public async Task<IVirtualCameraSession> OpenAsync(VirtualCameraFormat format, CancellationToken cancellationToken)
    {
        if (!IsInstalled())
        {
            throw new CameraUnavailableException("camera-missing");
        }

        var deadline = Environment.TickCount64 + (long)OpenTimeout.TotalMilliseconds;
        while (true)
        {
            try
            {
                return new Session(QueueName, format);
            }
            catch (Exception exception) when (exception is SharpGenException or NotSupportedException)
            {
                throw new CameraUnavailableException("codec-missing");
            }
            // Gibt es den Speicher schon, sendet OBS selbst oder ein anderes Geraet.
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                await Task.Delay(100, cancellationToken);
            }
            catch (IOException)
            {
                throw new CameraUnavailableException("camera-busy");
            }
        }
    }

    private static bool IsInstalled()
    {
        using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{FilterClsid}\InprocServer32");
        return key is not null;
    }

    private static bool IsInUse(string name)
    {
        try
        {
            using var file = MemoryMappedFile.OpenExisting(name, MemoryMappedFileRights.Read);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    internal sealed class Session : IVirtualCameraSession
    {
        private const int HeaderSize = 96; // sizeof(queue_header) = 80, auf 32 ausgerichtet
        private const int FrameHeaderSize = 32;
        private const int StateStarting = 1;
        private const int StateReady = 2;
        private const int StateStopping = 3;
        private const int MaxSourceSize = 8192;

        // Nach zehn gleichen Bildern zeigt der Filter sein Platzhalterbild. Stockt das WLAN, steht so
        // stattdessen das letzte Bild. Bei 60 Bildern pro Sekunde sind zehn Bilder 167 ms.
        private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(50);
        private const int RepeatAfterMilliseconds = 100;

        private readonly Lock gate = new();
        private readonly MemoryMappedFile file;
        private readonly MemoryMappedViewAccessor view;
        private readonly int width;
        private readonly int height;
        private readonly int slotSize;
        // Nur fuer JPEG.
        private readonly Bitmap? canvas;
        private readonly byte[] pixels = [];
        private readonly WindowsVideoDecoder? decoder;
        private readonly Nv12Painter painter;
        private readonly byte[] frame;
        private readonly System.Threading.Timer repeat;
        private uint index;
        private long lastWrite;
        private bool disposed;

        public Session(string name, VirtualCameraFormat format)
        {
            (width, height, _, _) = format;
            var frameSize = width * height * 3 / 2;
            slotSize = frameSize + FrameHeaderSize;
            // Zuerst: wirft, wenn die Kamera belegt ist.
            file = MemoryMappedFile.CreateNew(name, HeaderSize + slotSize * 3);
            try
            {
                if (format.Codec == CameraCodec.Jpeg)
                {
                    canvas = new Bitmap(width, height, PixelFormat.Format32bppRgb);
                    pixels = new byte[width * height * 4];
                }
                else
                {
                    decoder = new WindowsVideoDecoder(format);
                }
            }
            catch
            {
                file.Dispose();
                throw;
            }

            painter = new Nv12Painter(width, height);
            frame = new byte[frameSize];
            view = file.CreateViewAccessor();
            for (var slot = 0; slot < 3; slot++)
            {
                view.Write(12 + slot * 4, HeaderSize + slotSize * slot);
            }

            view.Write(28, width);
            view.Write(32, height);
            view.Write(40, 10_000_000L / format.Fps); // Bildabstand in 100-ns-Einheiten
            view.Write(8, StateStarting);
            repeat = new System.Threading.Timer(_ => Repeat(), null, RepeatInterval, RepeatInterval);
        }

        public void Write(ReadOnlyMemory<byte> data, CameraPicture picture, bool show)
        {
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                if (decoder is null)
                {
                    DecodeJpeg(data, picture.Orientation);
                    ToNv12(pixels, frame, width, height);
                    if (picture is not { Brightness: 0, Contrast: 0, Saturation: 0 })
                    {
                        painter.Draw(new Nv12Image(frame, width, height, width, height), picture with { Orientation = 0 }, frame);
                    }
                }
                else if (!decoder.Decode(data, picture.KeyFrame, out var image) || !show)
                {
                    return;
                }
                else
                {
                    painter.Draw(image, picture, frame);
                }

                Publish();
            }
        }

        private void DecodeJpeg(ReadOnlyMemory<byte> jpeg, int orientation)
        {
            if (jpeg.Length < 3 || jpeg.Span[0] != 0xFF || jpeg.Span[1] != 0xD8)
            {
                throw new InvalidDataException("Not a JPEG.");
            }

            try
            {
                using var stream = new MemoryStream(jpeg.ToArray(), writable: false);
                using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
                if (image.Width > MaxSourceSize || image.Height > MaxSourceSize)
                {
                    throw new InvalidDataException("Camera image is too large.");
                }

                // RotateFlipType zaehlt genauso: 0-3 Vierteldrehungen, 4-7 dasselbe gespiegelt.
                if ((orientation & 7) is var turn && turn != 0)
                {
                    image.RotateFlip((RotateFlipType)turn);
                }

                if (image is Bitmap bitmap && bitmap.Width == width && bitmap.Height == height)
                {
                    CopyPixels(bitmap);
                }
                else
                {
                    Draw(image);
                    CopyPixels(canvas!);
                }
            }
            // GDI+ meldet kaputte Bilder als eine dieser drei.
            catch (Exception exception) when (exception is ArgumentException or ExternalException or OutOfMemoryException)
            {
                throw new InvalidDataException("Camera image could not be decoded.", exception);
            }
        }

        // Ganzes Bild mit schwarzem Rand: hochkant gehalten bleibt der Kopf im Bild.
        private void Draw(Image image)
        {
            using var graphics = Graphics.FromImage(canvas!);
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.Bilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            var scale = Math.Min((float)width / image.Width, (float)height / image.Height);
            var size = new SizeF(image.Width * scale, image.Height * scale);
            graphics.Clear(Color.Black);
            graphics.DrawImage(image, (width - size.Width) / 2, (height - size.Height) / 2, size.Width, size.Height);
        }

        private void CopyPixels(Bitmap bitmap)
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        private void Repeat()
        {
            // Nicht warten: ist gerade ein Bild in Arbeit, stauten sich hier sonst Pool-Threads.
            if (!gate.TryEnter())
            {
                return;
            }

            try
            {
                if (!disposed && index > 0 && Environment.TickCount64 - lastWrite >= RepeatAfterMilliseconds)
                {
                    Publish();
                }
            }
            finally
            {
                gate.Exit();
            }
        }

        private void Publish()
        {
            index++;
            var offset = HeaderSize + slotSize * (int)(index % 3);
            view.Write(0, index);
            view.Write(offset, (ulong)(Environment.TickCount64 * 1_000_000));
            view.WriteArray(offset + FrameHeaderSize, frame, 0, frame.Length);
            view.Write(4, index);
            view.Write(8, StateReady);
            lastWrite = Environment.TickCount64;
        }

        public void Dispose()
        {
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;
                view.Write(8, StateStopping);
            }

            repeat.Dispose();
            view.Dispose();
            file.Dispose();
            canvas?.Dispose();
            decoder?.Dispose();
        }
    }

    // BT.601 mit eingeschraenktem Wertebereich, wie es Programme bei NV12 einer Webcam erwarten.
    internal static void ToNv12(byte[] bgrx, byte[] nv12, int width, int height) =>
        Parallel.For(0, height / 2, pair =>
        {
            for (var y = pair * 2; y < pair * 2 + 2; y++)
            {
                var source = y * width * 4;
                var target = y * width;
                for (var x = 0; x < width; x++, source += 4)
                {
                    nv12[target + x] = (byte)(((66 * bgrx[source + 2] + 129 * bgrx[source + 1] + 25 * bgrx[source] + 128) >> 8) + 16);
                }
            }

            var chroma = width * height + pair * width;
            for (var x = 0; x < width; x += 2)
            {
                var first = (pair * 2 * width + x) * 4;
                var second = first + width * 4;
                var b = (bgrx[first] + bgrx[first + 4] + bgrx[second] + bgrx[second + 4]) >> 2;
                var g = (bgrx[first + 1] + bgrx[first + 5] + bgrx[second + 1] + bgrx[second + 5]) >> 2;
                var r = (bgrx[first + 2] + bgrx[first + 6] + bgrx[second + 2] + bgrx[second + 6]) >> 2;
                nv12[chroma + x] = (byte)(((-38 * r - 74 * g + 112 * b + 128) >> 8) + 128);
                nv12[chroma + x + 1] = (byte)(((112 * r - 94 * g - 18 * b + 128) >> 8) + 128);
            }
        });
}
