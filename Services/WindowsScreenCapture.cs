using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using DriverType = Vortice.Direct3D.DriverType;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using InterpolationMode = System.Drawing.Drawing2D.InterpolationMode;
using Vortice.Direct3D11;
using Vortice.DXGI;
using YFRemote.Server.Models;

namespace YFRemote.Server.Services;

// Bevorzugt DXGI Desktop Duplication: die Kopie kommt von der Grafikkarte und dauert wenige ms,
// BitBlt braucht fuer 1080p rund 38 ms (DWM-Rueckkopie) und schafft damit keine 30 Bilder/s.
// BitBlt bleibt der Rueckweg, wenn die Duplication nicht geht (sicherer Desktop, Remotedesktop).
public sealed partial class WindowsScreenCapture : IScreenCapture, IDisposable
{
    private const int CursorShowing = 1;
    // DuplicateOutput meldet das bei sicherem Desktop und bei ausgeschaltetem Bildschirm. BitBlt
    // liefert dann teils ohne Fehler ein altes Bild, deshalb hier kein Rueckweg, sondern ein Hinweis.
    private const int AccessDenied = unchecked((int)0x80070005);
    // Solange sich nichts aendert, wartet ein Abruf hoechstens so lange auf ein neues Bild und
    // liefert dann das letzte noch einmal - so fragt der Client ein stehendes Bild nicht 30-mal
    // pro Sekunde ab.
    private const uint FrameWaitMs = 100;
    private static readonly TimeSpan IdleRelease = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan NoFramesRetry = TimeSpan.FromSeconds(5);
    private const long WakeIntervalMs = 2000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;
    private static readonly IntPtr DpiAwarenessContextPerMonitorAwareV2 = -4;
    private static readonly ImageCodecInfo JpegCodec =
        ImageCodecInfo.GetImageEncoders().First(codec => codec.FormatID == ImageFormat.Jpeg.Guid);

    // Je Monitor eine eigene Sperre: das Warten auf ein neues Bild soll Zuschauer eines anderen
    // Monitors nicht aufhalten.
    private readonly ConcurrentDictionary<string, MonitorCapture> captures = new();
    private readonly WindowsInputSender inputSender;
    private readonly System.Threading.Timer idleTimer;
    private long lastWake = long.MinValue / 2;

    public WindowsScreenCapture(WindowsInputSender inputSender)
    {
        this.inputSender = inputSender;
        idleTimer = new System.Threading.Timer(_ => ReleaseWhenIdle(), null, IdleRelease, IdleRelease);
    }

    public IReadOnlyList<ScreenMonitor> ListMonitors() => WindowsMonitors.List();

    // Auf dem sicheren Desktop (UAC, Sperrbildschirm) schlaegt BitBlt mit Win32Exception fehl.
    public byte[] CaptureJpeg(int maxWidth, int quality, string? monitor)
    {
        // Physische Pixel wie in WindowsMouseService - sonst schnitte eine skalierte Anzeige ab.
        var previousDpiContext = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            var screen = WindowsMonitors.Find(monitor);
            return TryCaptureDuplicated(screen, maxWidth, quality) ?? CaptureWithBitBlt(screen, maxWidth, quality);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            WakeDisplay();
            // Mit eingerichtetem Dienst nimmt der SYSTEM-Helfer Sperrbildschirm und UAC-Abfrage auf.
            var jpeg = WindowsSecureDesktop.TryCaptureJpeg(maxWidth, quality, monitor);
            if (jpeg is null)
            {
                throw;
            }

            return jpeg;
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    // Fuer den Helfer auf dem sicheren Desktop: BitBlt auf dem Desktop des aufrufenden Threads.
    // ponytail: BitBlt statt Desktop Duplication (~38 ms pro Bild bei 1080p), fuer eine Abfrage genug.
    internal static byte[] CaptureCurrentDesktopJpeg(int maxWidth, int quality, string? monitor)
    {
        var previousDpiContext = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        try
        {
            return CaptureWithBitBlt(WindowsMonitors.Find(monitor), maxWidth, quality);
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    public void Dispose()
    {
        idleTimer.Dispose();
        foreach (var capture in captures.Values)
        {
            capture.Reset();
        }
    }

    private MonitorCapture CaptureFor(ScreenMonitor screen) => captures.GetOrAdd(screen.Id, _ => new MonitorCapture());

    private byte[]? TryCaptureDuplicated(ScreenMonitor screen, int maxWidth, int quality)
    {
        var capture = CaptureFor(screen);
        Bitmap scaled;
        double scale;
        (long, int, int, IntPtr, int, int) key;
        // Nur Abholen und Kopieren brauchen die Duplication; das JPEG entsteht danach ausserhalb
        // der Sperre, so laufen zwei Abrufe des Clients ueberlappend.
        lock (capture.Gate)
        {
            capture.LastUse = DateTime.UtcNow;
            if (capture.Duplication is null && DateTime.UtcNow < capture.NoFramesUntil)
            {
                return null;
            }

            try
            {
                capture.Duplication ??= Duplication.Create(screen.Id);
                if (capture.Duplication is null)
                {
                    return null;
                }

                capture.Duplication.WaitForChange(FrameWaitMs, screen);
                var cursor = ReadCursor(screen);
                key = (capture.Duplication.Frame, cursor.X, cursor.Y, cursor.Handle, maxWidth, quality);
                if (capture.Jpeg is not null && key == capture.JpegKey)
                {
                    return capture.Jpeg;
                }

                scaled = capture.Duplication.CopyScaled(maxWidth, out scale);
            }
            catch (SharpGen.Runtime.SharpGenException exception)
            {
                // Zugriff verloren (Aufloesung geaendert, sicherer Desktop, Vollbildspiel): beim
                // naechsten Abruf neu aufsetzen, diesmal per BitBlt.
                capture.Reset();
                if (exception.HResult == AccessDenied)
                {
                    throw new System.ComponentModel.Win32Exception(exception.HResult, "Bildschirm nicht zugaenglich.");
                }

                // Parsecs virtuelle Anzeige liefert nie ein erstes Bild; jeder neue Versuch kostete
                // den Abruf ueber 500 ms, deshalb solange direkt BitBlt.
                if (exception.HResult == Vortice.DXGI.ResultCode.WaitTimeout.Code)
                {
                    capture.NoFramesUntil = DateTime.UtcNow + NoFramesRetry;
                }

                return null;
            }
        }

        using (scaled)
        {
            using (var graphics = Graphics.FromImage(scaled))
            {
                DrawCursor(graphics, scale, screen);
            }

            var jpeg = Encode(scaled, quality);
            lock (capture.Gate)
            {
                capture.Jpeg = jpeg;
                capture.JpegKey = key;
            }

            return jpeg;
        }
    }

    private static byte[] CaptureWithBitBlt(ScreenMonitor screen, int maxWidth, int quality)
    {
        using var image = new Bitmap(screen.Width, screen.Height, PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.CopyFromScreen(screen.Left, screen.Top, 0, 0, image.Size, CopyPixelOperation.SourceCopy);
            DrawCursor(graphics, 1.0, screen);
        }

        var scale = Math.Min(1.0, (double)maxWidth / screen.Width);
        using var scaled = scale < 1.0 ? Resize(image, scale) : null;
        return Encode(scaled ?? image, quality);
    }

    // Den per Energieeinstellung ausgeschalteten Bildschirm liefert DXGI nicht (AccessDenied).
    // ES_DISPLAY_REQUIRED weckt ihn nicht wieder (gemessen), eine Mausbewegung um 0 Pixel schon -
    // auch auf dem Sperrbildschirm, dort ueber den SYSTEM-Helfer. Hoechstens alle 2 s, weil jeder
    // Abruf auf dem sicheren Desktop hier vorbeikommt.
    private void WakeDisplay()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref lastWake) < WakeIntervalMs)
        {
            return;
        }

        Interlocked.Exchange(ref lastWake, now);
        try
        {
            inputSender.SendMouseInput(0, 0, mouseData: 0, WindowsInputFlags.MouseEventMove);
        }
        catch (Exception exception) when (exception is InputBlockedException or System.ComponentModel.Win32Exception)
        {
            // Sperrbildschirm ohne Dienst: dann bleibt es beim Hinweis im Client.
        }
    }

    private void ReleaseWhenIdle()
    {
        var watched = false;
        // Eine offene Duplication laesst den DWM jedes Bild bereitstellen - ohne Zuschauer zuruecklegen.
        foreach (var capture in captures.Values)
        {
            lock (capture.Gate)
            {
                if (DateTime.UtcNow - capture.LastUse <= IdleRelease)
                {
                    watched = true;
                }
                else if (capture.Duplication is not null)
                {
                    capture.Reset();
                }
            }
        }

        // Wer nur zusieht, gibt am PC keine Eingaben - ohne das schaltete Windows nach der Zeit aus
        // den Energieeinstellungen den Bildschirm ab (und sperrte danach evtl.) oder legte den PC schlafen.
        if (watched)
        {
            SetThreadExecutionState(EsDisplayRequired | EsSystemRequired);
        }
    }

    private static byte[] Encode(Bitmap bitmap, long quality)
    {
        using var stream = new MemoryStream();
        using var parameters = new EncoderParameters(1);
        parameters.Param[0] = new EncoderParameter(Encoder.Quality, quality);
        bitmap.Save(stream, JpegCodec, parameters);
        return stream.ToArray();
    }

    private static Bitmap Resize(Bitmap source, double scale)
    {
        var target = new Bitmap(
            Math.Max(1, (int)(source.Width * scale)),
            Math.Max(1, (int)(source.Height * scale)),
            PixelFormat.Format24bppRgb);
        using var graphics = Graphics.FromImage(target);
        graphics.InterpolationMode = InterpolationMode.Bilinear;
        graphics.DrawImage(source, 0, 0, target.Width, target.Height);
        return target;
    }

    // Weder BitBlt noch die Duplication nehmen den Mauszeiger mit; ohne ihn liesse sich das
    // Touchpad nach dem Bild kaum fuehren.
    private static void DrawCursor(Graphics graphics, double scale, ScreenMonitor screen)
    {
        var info = ReadCursor(screen);
        if (info.Handle == IntPtr.Zero)
        {
            return;
        }

        // Der Cursor gehoert nicht diesem Prozess, Cursor(IntPtr) gibt das Handle nicht frei.
        using var cursor = new System.Windows.Forms.Cursor(info.Handle);
        var hotSpot = cursor.HotSpot;
        cursor.Draw(graphics, new Rectangle(
            (int)((info.X - hotSpot.X) * scale),
            (int)((info.Y - hotSpot.Y) * scale),
            Math.Max(1, (int)(cursor.Size.Width * scale)),
            Math.Max(1, (int)(cursor.Size.Height * scale))));
    }

    // Wie bei Parsec: Ist ein Geraet mit der Maus ueber dem Bild, zeigt es seinen eigenen Zeiger in
    // der Form des PC-Zeigers - der folgt der Hand ohne die Verzoegerung des Bildes. Das Bild laesst
    // den Zeiger dann weg, sonst saehe man zwei. Jede Abfrage der Form (alle 50 ms, solange ein
    // Geraet zusieht) verlaengert das; endet sie, auch mit einer abgerissenen Verbindung, ist der
    // Zeiger kurz danach wieder im Bild.
    // ponytail: gilt fuer alle Zuschauer zugleich; ein zweiter am Handy saehe dann auch keinen Zeiger.
    private const long CursorHiddenMs = 250;
    private static long cursorHiddenUntil;

    // Die Standardzeiger von Windows; GetCursorInfo liefert fuer sie dieselben geteilten Handles.
    // ponytail: eigene Zeigerbilder von Programmen werden zum Pfeil; als PNG schicken, wenn das stoert.
    private static readonly Lazy<Dictionary<IntPtr, string>> CursorShapes = new(() => new()
    {
        [LoadCursor(IntPtr.Zero, 32512)] = "default",
        [LoadCursor(IntPtr.Zero, 32513)] = "text",
        [LoadCursor(IntPtr.Zero, 32514)] = "wait",
        [LoadCursor(IntPtr.Zero, 32515)] = "crosshair",
        [LoadCursor(IntPtr.Zero, 32642)] = "nwse-resize",
        [LoadCursor(IntPtr.Zero, 32643)] = "nesw-resize",
        [LoadCursor(IntPtr.Zero, 32644)] = "ew-resize",
        [LoadCursor(IntPtr.Zero, 32645)] = "ns-resize",
        [LoadCursor(IntPtr.Zero, 32646)] = "move",
        [LoadCursor(IntPtr.Zero, 32648)] = "not-allowed",
        [LoadCursor(IntPtr.Zero, 32649)] = "pointer",
        [LoadCursor(IntPtr.Zero, 32650)] = "progress",
        [LoadCursor(IntPtr.Zero, 32651)] = "help",
    });

    // Ein versteckter Zeiger wird bewusst nicht "none": hat der PC keine Maus, versteckt Windows ihn
    // dauerhaft, und das Geraet saehe gar keinen mehr.
    internal static ScreenCursorMessage ReadCursorShape()
    {
        Volatile.Write(ref cursorHiddenUntil, Environment.TickCount64 + CursorHiddenMs);
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        var shape = GetCursorInfo(ref cursor) && CursorShapes.Value.TryGetValue(cursor.Cursor, out var known)
            ? known
            : "default";
        return new ScreenCursorMessage(shape);
    }

    // Position relativ zum Monitor; Zeiger auf einem anderen Monitor zaehlt als unsichtbar, damit
    // seine Bewegung hier kein neues Bild ausloest. Ebenso, solange ein Geraet ihn selbst zeigt.
    internal static (int X, int Y, IntPtr Handle) ReadCursor(ScreenMonitor screen)
    {
        var cursor = new CursorInfo { Size = Marshal.SizeOf<CursorInfo>() };
        return Environment.TickCount64 >= Volatile.Read(ref cursorHiddenUntil)
            && GetCursorInfo(ref cursor)
            && cursor.Flags == CursorShowing
            && cursor.Cursor != IntPtr.Zero
            && cursor.X >= screen.Left && cursor.X < screen.Left + screen.Width
            && cursor.Y >= screen.Top && cursor.Y < screen.Top + screen.Height
            ? (cursor.X - screen.Left, cursor.Y - screen.Top, cursor.Cursor)
            : (0, 0, IntPtr.Zero);
    }

    private sealed class MonitorCapture
    {
        public Lock Gate { get; } = new();

        public Duplication? Duplication { get; set; }

        public DateTime LastUse { get; set; }

        public DateTime NoFramesUntil { get; set; }

        public (long Frame, int CursorX, int CursorY, IntPtr Cursor, int MaxWidth, int Quality) JpegKey { get; set; }

        public byte[]? Jpeg { get; set; }

        public void Reset()
        {
            lock (Gate)
            {
                Duplication?.Dispose();
                Duplication = null;
                Jpeg = null;
            }
        }
    }

    // Desktop Duplication eines Monitors. Die Textur Latest behaelt das letzte Bild, solange sich
    // nichts aendert.
    private sealed class Duplication : IDisposable
    {
        private readonly IDXGIOutputDuplication outputDuplication;
        private readonly ID3D11Texture2D staging;
        private readonly ModeRotation rotation;
        private readonly int textureWidth;
        private readonly int textureHeight;

        private Duplication(ID3D11Device device, ID3D11DeviceContext context, IDXGIOutputDuplication outputDuplication, int width, int height, long adapterLuid, ModeRotation rotation)
        {
            Device = device;
            Context = context;
            this.outputDuplication = outputDuplication;
            Width = width;
            Height = height;
            AdapterLuid = adapterLuid;
            this.rotation = rotation;
            // Die Aufnahme kommt in der Lage des Panels, im Hochformat also quer zum Desktop.
            (textureWidth, textureHeight) = rotation is ModeRotation.Rotate90 or ModeRotation.Rotate270 ? (height, width) : (width, height);
            var description = new Texture2DDescription
            {
                Width = (uint)textureWidth,
                Height = (uint)textureHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource
            };
            Latest = device.CreateTexture2D(description);
            staging = device.CreateTexture2D(description with
            {
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });
        }

        public ID3D11Device Device { get; }

        public ID3D11DeviceContext Context { get; }

        // Das letzte Bild auf der Grafikkarte, ohne Mauszeiger.
        public ID3D11Texture2D Latest { get; }

        // Lage auf dem Desktop, bei gedrehtem Monitor also nicht die der Textur.
        public int Width { get; }

        public int Height { get; }

        public ModeRotation Rotation => rotation;

        // Lage des Panels, wie die Textur Latest.
        public int TextureWidth => textureWidth;

        public int TextureHeight => textureHeight;

        public long AdapterLuid { get; }

        // Zaehlt jedes neue Bild; dient dem JPEG-Zwischenspeicher als Schluessel.
        public long Frame { get; private set; }

        private bool HasImage => Frame > 0;

        public static Duplication? Create(string deviceName)
        {
            using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
            for (uint adapterIndex = 0; factory.EnumAdapters1(adapterIndex, out var adapter).Success; adapterIndex++)
            {
                using (adapter)
                {
                    for (uint outputIndex = 0; adapter.EnumOutputs(outputIndex, out var output).Success; outputIndex++)
                    {
                        using (output)
                        {
                            var description = output.Description;
                            if (description.DeviceName != deviceName)
                            {
                                continue;
                            }

                            // VideoSupport fuer den Videoprozessor des H.264-Streams; ohne ihn geht wenigstens JPEG.
                            if (D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport, (FeatureLevel[]?)null!, out ID3D11Device device, out ID3D11DeviceContext context).Failure)
                            {
                                D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, (FeatureLevel[]?)null!, out device, out context).CheckError();
                            }

                            try
                            {
                                // Der Encoder benutzt das Geraet auch von eigenen Threads aus.
                                using (var multithread = device!.QueryInterface<ID3D11Multithread>())
                                {
                                    multithread.SetMultithreadProtected(true);
                                }

                                using var output1 = output.QueryInterface<IDXGIOutput1>();
                                var outputDuplication = output1.DuplicateOutput(device);
                                var mode = outputDuplication.Description.ModeDescription;
                                var luid = adapter.Description1.Luid;
                                var bounds = description.DesktopCoordinates;
                                var upright = description.Rotation is ModeRotation.Identity or ModeRotation.Unspecified;
                                return new Duplication(
                                    device,
                                    context!,
                                    outputDuplication,
                                    upright ? (int)mode.Width : bounds.Right - bounds.Left,
                                    upright ? (int)mode.Height : bounds.Bottom - bounds.Top,
                                    ((long)luid.HighPart << 32) | luid.LowPart,
                                    description.Rotation);
                            }
                            catch
                            {
                                context?.Dispose();
                                device?.Dispose();
                                throw;
                            }
                        }
                    }
                }
            }

            return null;
        }

        public void WaitForChange(uint timeoutMs, ScreenMonitor screen)
        {
            // Bis zum ersten Bild darf es laenger dauern: ohne Aenderung kaeme sonst gar keins.
            // Ein frisch angelegter virtueller Monitor (Parsec VDD) zeigt oft erst stillen Desktop;
            // dann fuellt ein einmaliges GDI-Startbild die Textur, damit H.264 sofort mit 60/120 Hz startet.
            var result = outputDuplication.AcquireNextFrame(HasImage ? timeoutMs : 350, out var info, out var resource);
            if (result.Code == Vortice.DXGI.ResultCode.WaitTimeout.Code)
            {
                if (!HasImage && !TrySeedFromGdi(screen))
                {
                    throw new SharpGen.Runtime.SharpGenException(result);
                }

                return;
            }

            result.CheckError();
            try
            {
                // Nur Mausbewegung: kein neues Bild, den Zeiger malt DrawCursor ohnehin selbst.
                if (info.LastPresentTime != 0)
                {
                    using var texture = resource!.QueryInterface<ID3D11Texture2D>();
                    Context.CopyResource(Latest, texture);
                    Frame++;
                }
            }
            finally
            {
                resource?.Dispose();
                outputDuplication.ReleaseFrame();
            }
        }

        private bool TrySeedFromGdi(ScreenMonitor screen)
        {
            try
            {
                using var bitmap = new Bitmap(screen.Width, screen.Height, PixelFormat.Format32bppArgb);
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CopyFromScreen(screen.Left, screen.Top, 0, 0, bitmap.Size, CopyPixelOperation.SourceCopy);
                }

                var rotateFlip = rotation switch
                {
                    ModeRotation.Rotate90 => RotateFlipType.Rotate270FlipNone,
                    ModeRotation.Rotate180 => RotateFlipType.Rotate180FlipNone,
                    ModeRotation.Rotate270 => RotateFlipType.Rotate90FlipNone,
                    _ => RotateFlipType.RotateNoneFlipNone,
                };
                if (rotateFlip != RotateFlipType.RotateNoneFlipNone)
                {
                    bitmap.RotateFlip(rotateFlip);
                }

                if (bitmap.Width != textureWidth || bitmap.Height != textureHeight)
                {
                    return false;
                }

                var locked = bitmap.LockBits(
                    new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);
                try
                {
                    Context.UpdateSubresource(Latest, 0, null, locked.Scan0, (uint)locked.Stride, 0);
                    Frame++;
                    return true;
                }
                finally
                {
                    bitmap.UnlockBits(locked);
                }
            }
            catch
            {
                return false;
            }
        }

        public Bitmap CopyScaled(int maxWidth, out double scale)
        {
            scale = Math.Min(1.0, (double)maxWidth / Width);
            var target = new Bitmap(
                Math.Max(1, (int)(Width * scale)),
                Math.Max(1, (int)(Height * scale)),
                PixelFormat.Format24bppRgb);
            Context.CopyResource(staging, Latest);
            var mapped = Context.Map(staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
            try
            {
                using var source = new Bitmap(textureWidth, textureHeight, (int)mapped.RowPitch, PixelFormat.Format32bppRgb, mapped.DataPointer);
                using var graphics = Graphics.FromImage(target);
                graphics.InterpolationMode = scale < 1.0 ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImage(source, UprightCorners(target.Width, target.Height));
            }
            finally
            {
                Context.Unmap(staging, 0);
            }

            return target;
        }

        // Wohin obere linke, obere rechte und untere linke Ecke der Textur im Bild kommen.
        private Point[] UprightCorners(int width, int height) => rotation switch
        {
            ModeRotation.Rotate90 => [new(width, 0), new(width, height), new(0, 0)],
            ModeRotation.Rotate180 => [new(width, height), new(0, height), new(width, 0)],
            ModeRotation.Rotate270 => [new(0, height), new(0, 0), new(width, height)],
            _ => [new(0, 0), new(width, 0), new(0, height)],
        };

        public void Dispose()
        {
            staging.Dispose();
            Latest.Dispose();
            outputDuplication.Dispose();
            Context.Dispose();
            Device.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        public int Size;
        public int Flags;
        public IntPtr Cursor;
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorInfo(ref CursorInfo info);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadCursor(IntPtr instance, IntPtr cursorName);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);
}
