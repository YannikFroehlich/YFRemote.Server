using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace YFRemote.Server.Services;

// Schreibt die Bilder in den gemeinsamen Speicher der OBS Virtual Camera, einem DirectShow-Filter,
// den OBS Studio mitinstalliert. Ein eigener Kameratreiber braeuchte eine Signatur und Adminrechte.
// Aufbau des Speichers: shared/obs-shared-memory-queue in obsproject/obs-studio.
public sealed class WindowsVirtualCamera : IVirtualCamera
{
    internal const int Width = 1280;
    internal const int Height = 720;
    private const string QueueName = "OBSVirtualCamVideo";
    private const string FilterClsid = "{A3FCE0F5-3493-419F-958A-ABA1250EC20B}";

    // Der Filter gibt den Speicher erst frei, wenn er das Ende gesehen hat; ein schneller Neustart
    // laeuft sonst in "belegt".
    private static readonly TimeSpan OpenTimeout = TimeSpan.FromSeconds(2);

    public VirtualCameraStatus GetStatus() => new(IsInstalled(), IsInUse(QueueName));

    public async Task<IVirtualCameraSession> OpenAsync(CancellationToken cancellationToken)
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
                return new Session(QueueName);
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
        internal const int FrameSize = Width * Height * 3 / 2;
        private const int HeaderSize = 96; // sizeof(queue_header) = 80, auf 32 ausgerichtet
        private const int FrameHeaderSize = 32;
        private const int SlotSize = FrameSize + FrameHeaderSize;
        private const int StateStarting = 1;
        private const int StateReady = 2;
        private const int StateStopping = 3;
        private const int MaxSourceSize = 4096;

        // Nach zehn gleichen Bildern zeigt der Filter sein Platzhalterbild. Stockt das WLAN, steht so
        // stattdessen das letzte Bild.
        private static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(100);

        private readonly Lock gate = new();
        private readonly MemoryMappedFile file;
        private readonly MemoryMappedViewAccessor view;
        private readonly Bitmap canvas = new(Width, Height, PixelFormat.Format32bppRgb);
        private readonly byte[] pixels = new byte[Width * Height * 4];
        private readonly byte[] frame = new byte[FrameSize];
        private readonly System.Threading.Timer repeat;
        private uint index;
        private long lastWrite;
        private bool disposed;

        public Session(string name)
        {
            file = MemoryMappedFile.CreateNew(name, HeaderSize + SlotSize * 3);
            view = file.CreateViewAccessor();
            for (var slot = 0; slot < 3; slot++)
            {
                view.Write(12 + slot * 4, HeaderSize + SlotSize * slot);
            }

            view.Write(28, Width);
            view.Write(32, Height);
            view.Write(40, 10_000_000L / 30); // Bildabstand in 100-ns-Einheiten
            view.Write(8, StateStarting);
            repeat = new System.Threading.Timer(_ => Repeat(), null, RepeatInterval, RepeatInterval);
        }

        public void Write(ReadOnlyMemory<byte> jpeg, int quarterTurns)
        {
            lock (gate)
            {
                if (disposed)
                {
                    return;
                }

                Draw(jpeg, quarterTurns);
                var data = canvas.LockBits(new Rectangle(0, 0, Width, Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                try
                {
                    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
                }
                finally
                {
                    canvas.UnlockBits(data);
                }

                ToNv12(pixels, frame, Width, Height);
                Publish();
            }
        }

        // Ganzes Bild mit schwarzem Rand: hochkant gehalten bleibt der Kopf im Bild.
        private void Draw(ReadOnlyMemory<byte> jpeg, int quarterTurns)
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

                image.RotateFlip((RotateFlipType)(quarterTurns & 3));
                using var graphics = Graphics.FromImage(canvas);
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.InterpolationMode = InterpolationMode.Bilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                var scale = Math.Min((float)Width / image.Width, (float)Height / image.Height);
                var size = new SizeF(image.Width * scale, image.Height * scale);
                graphics.Clear(Color.Black);
                graphics.DrawImage(image, (Width - size.Width) / 2, (Height - size.Height) / 2, size.Width, size.Height);
            }
            // GDI+ meldet kaputte Bilder als eine dieser drei.
            catch (Exception exception) when (exception is ArgumentException or ExternalException or OutOfMemoryException)
            {
                throw new InvalidDataException("Camera image could not be decoded.", exception);
            }
        }

        private void Repeat()
        {
            lock (gate)
            {
                if (!disposed && index > 0 && Environment.TickCount64 - lastWrite >= RepeatInterval.TotalMilliseconds)
                {
                    Publish();
                }
            }
        }

        private void Publish()
        {
            index++;
            var offset = HeaderSize + SlotSize * (int)(index % 3);
            view.Write(0, index);
            view.Write(offset, (ulong)(Environment.TickCount64 * 1_000_000));
            view.WriteArray(offset + FrameHeaderSize, frame, 0, FrameSize);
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
            canvas.Dispose();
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
