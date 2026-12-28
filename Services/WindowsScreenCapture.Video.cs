using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.MediaFoundation;
using VideoProcessorRotation = Vortice.Direct3D11.VideoProcessorRotation;

namespace YFRemote.Server.Services;

// H.264 statt JPEG: Aufnahme, Mauszeiger, Umrechnung nach NV12 samt Verkleinern und Kodieren
// laufen auf der Grafikkarte (Hardware-Encoder ueber Media Foundation), der Prozessor sortiert nur
// noch Bytes. Ein Video braucht fuer dieselbe Bildqualitaet einen Bruchteil der JPEG-Bandbreite,
// weil es nur die Aenderungen zum vorigen Bild schickt.
public sealed partial class WindowsScreenCapture
{
    private const int MinFps = 30;
    private const int MaxFps = 120;
    private const int VideoFrameDuration = 1000;
    private const uint UnconstrainedVbr = 2;
    // scrcpy-kompatible Paket-Flags im 8-Byte-PTS-Header (Bit 62 = Config SPS/PPS, Bit 61 = Keyframe).
    internal const ulong RawPacketFlagConfig = 1UL << 62;
    internal const ulong RawPacketFlagKeyframe = 1UL << 61;
    private const ulong RawPacketPtsMask = RawPacketFlagKeyframe - 1;
    // Auch ohne Aenderung ein Bild pro Sekunde, damit der Client die Verbindung nicht fuer tot haelt.
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(1);
    private static readonly Guid LowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid DefaultBPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    private static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    private static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    private static readonly Guid EnumAdapterLuid = new("1d39518c-e220-4da8-a07f-ba172552d6b1");
    private static readonly Guid H264 = VideoFormatGuids.FromFourCC(new FourCC("H264"));
    private static readonly Guid Nv12 = VideoFormatGuids.FromFourCC(new FourCC("NV12"));
    internal static readonly Lazy<bool> MediaFoundationStarted = new(() =>
    {
        MediaFactory.MFStartup(false).CheckError();
        return true;
    });

    public Task StreamVideoAsync(
        int maxWidth,
        int bitrateKbps,
        string? monitor,
        Action<string> onStart,
        Func<byte[], Task> onFragment,
        CancellationToken cancellationToken) =>
        StreamVideoAsync(maxWidth, bitrateKbps, monitor, onStart, onFragment, cancellationToken, 60);

    public async Task StreamVideoAsync(
        int maxWidth,
        int bitrateKbps,
        string? monitor,
        Action<string> onStart,
        Func<byte[], Task> onFragment,
        CancellationToken cancellationToken,
        int fps)
    {
        var targetFps = Math.Clamp(fps, MinFps, MaxFps);
        // Rueckstau: kommt die Verbindung nicht nach, wartet die Aufnahme. Drei Bilder Puffer, sonst
        // fehlen bei jedem kurzen WLAN-Aussetzer Bilder; das native Zeichentablett (StreamRawVideoAsync)
        // nimmt fuer die geringste Verzoegerung nur eins.
        var fragments = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(3) { SingleReader = true, SingleWriter = true });
        var started = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var bitrate = new VideoBitrateControl(bitrateKbps);
        var producer = Task.Factory.StartNew(
            () =>
            {
                try
                {
                    ProduceVideo(maxWidth, targetFps, bitrate, monitor, started, fragments.Writer, stop.Token);
                    fragments.Writer.TryComplete();
                }
                catch (Exception exception)
                {
                    started.TrySetException(exception);
                    fragments.Writer.TryComplete(exception);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        try
        {
            onStart(await started.Task.WaitAsync(cancellationToken));
            var clock = Stopwatch.StartNew();
            await foreach (var fragment in fragments.Reader.ReadAllAsync(cancellationToken))
            {
                var before = clock.Elapsed;
                await onFragment(fragment);
                bitrate.Report(fragment.Length, clock.Elapsed - before, clock.Elapsed);
            }
        }
        finally
        {
            stop.Cancel();
            await producer;
        }
    }

    public async Task StreamRawVideoAsync(
        int maxWidth,
        int bitrateKbps,
        string? monitor,
        Action<int, int, int> onStart,
        Func<byte[], Task> onPacket,
        CancellationToken cancellationToken,
        int fps = 60)
    {
        var targetFps = Math.Clamp(fps, MinFps, MaxFps);
        var packets = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1) { SingleReader = true, SingleWriter = true });
        var started = new TaskCompletionSource<(int Width, int Height, int Fps)>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var bitrate = new VideoBitrateControl(bitrateKbps);
        var producer = Task.Factory.StartNew(
            () =>
            {
                try
                {
                    ProduceRawVideo(maxWidth, targetFps, bitrate, monitor, started, packets.Writer, stop.Token);
                    packets.Writer.TryComplete();
                }
                catch (Exception exception)
                {
                    started.TrySetException(exception);
                    packets.Writer.TryComplete(exception);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        try
        {
            var info = await started.Task.WaitAsync(cancellationToken);
            onStart(info.Width, info.Height, info.Fps);
            var clock = Stopwatch.StartNew();
            await foreach (var packet in packets.Reader.ReadAllAsync(cancellationToken))
            {
                var before = clock.Elapsed;
                await onPacket(packet);
                bitrate.Report(packet.Length, clock.Elapsed - before, clock.Elapsed);
            }
        }
        finally
        {
            stop.Cancel();
            await producer;
        }
    }

    internal static byte[] BuildRawPacket(ulong ptsUs, bool isConfig, bool isKeyframe, ReadOnlySpan<byte> payload)
    {
        var packet = new byte[12 + payload.Length];
        var header = (ptsUs & RawPacketPtsMask)
            | (isConfig ? RawPacketFlagConfig : 0UL)
            | (isKeyframe ? RawPacketFlagKeyframe : 0UL);
        BinaryPrimitives.WriteUInt64BigEndian(packet.AsSpan(0, 8), header);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(8, 4), (uint)payload.Length);
        payload.CopyTo(packet.AsSpan(12));
        return packet;
    }

    internal static (byte[]? Config, byte[] Frame, bool IsKeyframe) SplitRawAnnexB(ReadOnlySpan<byte> annexB)
    {
        ReadOnlySpan<byte> startCode = [0, 0, 0, 1];
        byte[]? sps = null;
        byte[]? pps = null;
        var frame = new MemoryStream(annexB.Length);
        var keyframe = false;

        foreach (var (start, length) in Fmp4Writer.SplitNalUnits(annexB))
        {
            var nal = annexB.Slice(start, length);
            switch (nal[0] & 0x1F)
            {
                case 7:
                    sps = nal.ToArray();
                    continue;
                case 8:
                    pps = nal.ToArray();
                    continue;
                case 9:
                    continue;
                case 5:
                    keyframe = true;
                    break;
            }

            frame.Write(startCode);
            frame.Write(nal);
        }

        byte[]? config = null;
        if (sps is not null && pps is not null)
        {
            var configStream = new MemoryStream(8 + sps.Length + pps.Length);
            configStream.Write(startCode);
            configStream.Write(sps);
            configStream.Write(startCode);
            configStream.Write(pps);
            config = configStream.ToArray();
        }

        return (config, frame.ToArray(), keyframe);
    }

    private void ProduceVideo(
        int maxWidth,
        int fps,
        VideoBitrateControl bitrate,
        string? monitor,
        TaskCompletionSource<string> started,
        ChannelWriter<byte[]> fragments,
        CancellationToken cancellationToken)
    {
        Fmp4Writer? writer = null;
        RunEncoderLoop(
            maxWidth,
            fps,
            bitrate,
            monitor,
            () => started.Task.IsCompleted,
            (width, height) => writer = new Fmp4Writer(width, height, fps * 1000, VideoFrameDuration),
            (annexB, _) =>
            {
                if (writer!.WriteFrame(annexB) is { } fragment)
                {
                    started.TrySetResult(writer.Codec!);
                    fragments.WriteAsync(fragment, cancellationToken).AsTask().GetAwaiter().GetResult();
                }
            },
            cancellationToken);
    }

    private void ProduceRawVideo(
        int maxWidth,
        int fps,
        VideoBitrateControl bitrate,
        string? monitor,
        TaskCompletionSource<(int Width, int Height, int Fps)> started,
        ChannelWriter<byte[]> packets,
        CancellationToken cancellationToken)
    {
        var width = 0;
        var height = 0;
        byte[]? lastConfig = null;
        var sentFirstFrame = false;

        RunEncoderLoop(
            maxWidth,
            fps,
            bitrate,
            monitor,
            () => started.Task.IsCompleted,
            (w, h) =>
            {
                width = w;
                height = h;
            },
            (annexB, ptsUs) =>
            {
                var (config, frame, isKeyframe) = SplitRawAnnexB(annexB);
                if (config is not null)
                {
                    lastConfig = config;
                }

                if (!sentFirstFrame)
                {
                    if (!isKeyframe || lastConfig is null || frame.Length == 0)
                    {
                        return;
                    }

                    started.TrySetResult((width, height, fps));
                    packets.WriteAsync(BuildRawPacket(0, isConfig: true, isKeyframe: false, lastConfig), cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                    sentFirstFrame = true;
                }
                else if (config is not null)
                {
                    packets.WriteAsync(BuildRawPacket(0, isConfig: true, isKeyframe: false, config), cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }

                if (frame.Length > 0)
                {
                    packets.WriteAsync(BuildRawPacket(ptsUs, isConfig: false, isKeyframe, frame), cancellationToken)
                        .AsTask()
                        .GetAwaiter()
                        .GetResult();
                }
            },
            cancellationToken);
    }

    private void RunEncoderLoop(
        int maxWidth,
        int fps,
        VideoBitrateControl bitrate,
        string? monitor,
        Func<bool> hasStarted,
        Action<int, int> onPipelineReady,
        Action<byte[], ulong> onEncodedFrame,
        CancellationToken cancellationToken)
    {
        _ = MediaFoundationStarted.Value;
        var screen = WindowsMonitors.Find(monitor);
        var capture = CaptureFor(screen);
        var previousDpiContext = SetThreadDpiAwarenessContext(DpiAwarenessContextPerMonitorAwareV2);
        var frameTicks = TimeSpan.TicksPerSecond / fps;
        // Wartezeit je Bild an die Ziel-Bildrate anpassen (8 ms bei 120 Hz, 16 ms bei 60 Hz):
        // ein festes 50-ms-Timeout bremste virtuelle Monitore ohne Hardware-Cursor-Event auf 20 FPS aus.
        var acquireWaitMs = (uint)Math.Clamp(1000 / fps, 8, 50);
        // Thread.Sleep rundet auf 15,6 ms; danach wartet die Aufnahme noch auf das naechste Bild des
        // Monitors, und aus 60/120 Bildern/s werden halb so viele. timeBeginPeriod hilft nicht:
        // Windows 11 ignoriert es fuer Prozesse ohne sichtbares Fenster, und der Tray hat keins.
        using var timer = new HighResolutionTimer();
        try
        {
            var encoderKbps = bitrate.Kbps;
            var start = StartPipeline(screen, capture, maxWidth, encoderKbps, fps);
            var source = start.Source;
            using var pipeline = start.Pipeline;
            onPipelineReady(start.Width, start.Height);
            var clock = Stopwatch.StartNew();
            var lastFrame = -1L;
            var lastCursor = (X: int.MinValue, Y: int.MinValue, Handle: IntPtr.Zero);
            var lastInput = -KeepAlive;
            var nextDue = TimeSpan.Zero;

            while (!cancellationToken.IsCancellationRequested)
            {
                using var mediaEvent = pipeline.Events.GetEvent(0);
                switch ((MediaEventTypes)mediaEvent.EventType)
                {
                    case MediaEventTypes.TransformNeedInput:
                        // Fester Takt (60 oder 120 Bilder/s) statt "X ms nach dem letzten Bild":
                        // sonst addiert sich jede Verspaetung, bis regelmaessig ein Bild ausfaellt.
                        var wait = nextDue - clock.Elapsed;
                        if (wait > TimeSpan.Zero)
                        {
                            timer.Sleep(wait);
                        }

                        while (!cancellationToken.IsCancellationRequested)
                        {
                            lock (capture.Gate)
                            {
                                if (!ReferenceEquals(capture.Duplication, source))
                                {
                                    throw new SharpGenException(Vortice.DXGI.ResultCode.AccessLost);
                                }

                                capture.LastUse = DateTime.UtcNow;
                                source.WaitForChange(acquireWaitMs, screen);
                                var cursor = ReadCursor(screen);
                                if (source.Frame == lastFrame && cursor == lastCursor && clock.Elapsed - lastInput < KeepAlive)
                                {
                                    continue;
                                }

                                lastFrame = source.Frame;
                                lastCursor = cursor;
                                lastInput = clock.Elapsed;
                                nextDue += TimeSpan.FromTicks(frameTicks);
                                if (nextDue < lastInput)
                                {
                                    nextDue = lastInput;
                                }

                                if (bitrate.Kbps != encoderKbps)
                                {
                                    encoderKbps = bitrate.Kbps;
                                    pipeline.SetBitrate(encoderKbps * 1000);
                                }

                                pipeline.Encode(source, screen, clock.Elapsed.Ticks, frameTicks);
                                break;
                            }
                        }

                        break;
                    case MediaEventTypes.TransformHaveOutput:
                        if (pipeline.ReadOutput() is { } annexB)
                        {
                            onEncodedFrame(annexB, (ulong)(clock.Elapsed.Ticks / 10));
                        }

                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SharpGenException exception)
        {
            // Wie beim JPEG: Zugriff verloren (sicherer Desktop, Aufloesung) - neu aufsetzen,
            // sobald wieder jemand zusieht.
            capture.Reset();
            throw CaptureFailure(exception, hasStarted());
        }
        finally
        {
            SetThreadDpiAwarenessContext(previousDpiContext);
        }
    }

    // Win32Exception: nur unterbrochen, der Client versucht das Video weiter. Den Zugriff verliert auch
    // eine frische Duplication, solange Windows den Desktop noch wechselt (UAC-Abfrage bestaetigt,
    // Aufloesung geaendert). Sonst will vor dem ersten Bild der Encoder nicht, und der Client bleibt
    // bei JPEG.
    internal static Exception CaptureFailure(SharpGenException exception, bool started) =>
        started || exception.HResult == AccessDenied || exception.HResult == Vortice.DXGI.ResultCode.AccessLost.Code
            ? new Win32Exception(exception.HResult, "Bildschirmaufnahme unterbrochen.")
            : new NotSupportedException("H.264-Aufnahme nicht moeglich.", exception);

    private static (Duplication Source, VideoPipeline Pipeline, int Width, int Height) StartPipeline(ScreenMonitor screen, MonitorCapture capture, int maxWidth, int bitrateKbps, int fps)
    {
        Duplication source;
        lock (capture.Gate)
        {
            capture.LastUse = DateTime.UtcNow;
            capture.Duplication ??= Duplication.Create(screen.Id);
            source = capture.Duplication ?? throw new NotSupportedException("Kein Bildschirm fuer die Aufnahme.");
        }

        // Krumme Groessen laesst der Intel-Encoder erst beim ersten Bild scheitern (gemessen:
        // 710x398 und 1376x774 gehen nicht, 1360x764 und 704x396 schon). Die paar Pixel
        // Verzerrung sieht niemand.
        var width = Math.Max(16, Math.Min(maxWidth, source.Width) & ~15);
        var height = Math.Max(4, (int)((long)source.Height * width / source.Width) & ~3);
        var pipeline = VideoPipeline.Create(source, width, height, bitrateKbps * 1000, fps)
            ?? throw new NotSupportedException("Kein Hardware-Encoder fuer H.264.");
        return (source, pipeline, width, height);
    }

    // Bild mit Zeiger -> Videoprozessor (BGRA nach NV12, verkleinert) -> Hardware-Encoder.
    private sealed class VideoPipeline : IDisposable
    {
        private const int InputTextures = 4;
        private readonly ID3D11Texture2D composed;
        private readonly IDXGISurface1 composedSurface;
        private readonly ID3D11VideoDevice videoDevice;
        private readonly ID3D11VideoContext1 videoContext;
        private readonly ID3D11VideoProcessorEnumerator processorEnumerator;
        private readonly ID3D11VideoProcessor processor;
        private readonly ID3D11VideoProcessorInputView inputView;
        private readonly ID3D11Texture2D[] nv12 = new ID3D11Texture2D[InputTextures];
        private readonly ID3D11VideoProcessorOutputView[] outputViews = new ID3D11VideoProcessorOutputView[InputTextures];
        private readonly IMFDXGIDeviceManager deviceManager;
        private readonly IMFTransform encoder;
        private readonly bool encoderProvidesSamples;
        private readonly int outputSize;
        private readonly Xform? toPanel;
        private int next;

        private VideoPipeline(Duplication source, int width, int height, int fps, IMFDXGIDeviceManager deviceManager, IMFTransform encoder)
        {
            this.deviceManager = deviceManager;
            this.encoder = encoder;
            Events = encoder.QueryInterface<IMFMediaEventGenerator>();
            var streamInfo = encoder.GetOutputStreamInfo(0);
            encoderProvidesSamples = (streamInfo.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) != 0;
            outputSize = Math.Max(streamInfo.Size, width * height);

            // composed liegt wie das Panel; erst der Videoprozessor dreht das Bild aufrecht.
            toPanel = PanelTransform(source.Rotation, source.Width, source.Height);
            var device = source.Device;
            composed = device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)source.TextureWidth,
                Height = (uint)source.TextureHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                MiscFlags = ResourceOptionFlags.GdiCompatible
            });
            composedSurface = composed.QueryInterface<IDXGISurface1>();
            videoDevice = device.QueryInterface<ID3D11VideoDevice>();
            videoContext = source.Context.QueryInterface<ID3D11VideoContext1>();
            var content = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = (uint)source.TextureWidth,
                InputHeight = (uint)source.TextureHeight,
                OutputWidth = (uint)width,
                OutputHeight = (uint)height,
                InputFrameRate = new Rational((uint)fps, 1),
                OutputFrameRate = new Rational((uint)fps, 1),
                Usage = VideoUsage.PlaybackNormal
            };
            videoDevice.CreateVideoProcessorEnumerator(ref content, out processorEnumerator).CheckError();
            var rotation = source.Rotation switch
            {
                ModeRotation.Rotate90 => VideoProcessorRotation.Rotation90,
                ModeRotation.Rotate180 => VideoProcessorRotation.Rotation180,
                ModeRotation.Rotate270 => VideoProcessorRotation.Rotation270,
                _ => VideoProcessorRotation.Identity,
            };
            if (rotation != VideoProcessorRotation.Identity && (processorEnumerator.VideoProcessorCaps.FeatureCaps & VideoProcessorFeatureCaps.Rotation) == 0)
            {
                // Der Client faellt bei 501 von selbst auf JPEG zurueck, das per GDI+ dreht.
                throw new NotSupportedException("Videoprozessor kann nicht drehen.");
            }

            videoDevice.CreateVideoProcessor(processorEnumerator, 0, out processor).CheckError();
            if (rotation != VideoProcessorRotation.Identity)
            {
                // Gleiche Richtung wie UprightCorners beim JPEG: die Textur im Uhrzeigersinn drehen.
                videoContext.VideoProcessorSetStreamRotation(processor, 0, true, rotation);
            }
            videoContext.VideoProcessorSetStreamColorSpace1(processor, 0, ColorSpaceType.RgbFullG22NoneP709);
            videoContext.VideoProcessorSetOutputColorSpace1(processor, ColorSpaceType.YcbcrStudioG22LeftP709);
            videoContext.VideoProcessorSetStreamAutoProcessingMode(processor, 0, false);
            videoDevice.CreateVideoProcessorInputView(
                composed,
                processorEnumerator,
                new VideoProcessorInputViewDescription { ViewDimension = VideoProcessorInputViewDimension.Texture2D },
                out inputView).CheckError();
            for (var index = 0; index < InputTextures; index++)
            {
                nv12[index] = device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.NV12,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget
                });
                videoDevice.CreateVideoProcessorOutputView(
                    nv12[index],
                    processorEnumerator,
                    new VideoProcessorOutputViewDescription { ViewDimension = VideoProcessorOutputViewDimension.Texture2D },
                    out outputViews[index]).CheckError();
            }
        }

        public IMFMediaEventGenerator Events { get; }

        public static VideoPipeline? Create(Duplication source, int width, int height, int bitrate, int fps)
        {
            var encoder = ActivateEncoder(source.AdapterLuid);
            if (encoder is null)
            {
                return null;
            }

            var deviceManager = MediaFactory.MFCreateDXGIDeviceManager();
            try
            {
                deviceManager.ResetDevice(source.Device).CheckError();
                var attributes = encoder.Attributes;
                attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
                attributes.Set(LowLatencyMode, 1u);
                encoder.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)(ulong)deviceManager.NativePointer);
                SetCodecValue(encoder, LowLatencyMode, 1u);
                // Keine B-Bilder zulassen: verhindert Pufferverzoegerungen bei Hardware-Encodern.
                SetCodecValue(encoder, DefaultBPictureCount, 0u);
                SetCodecValue(encoder, GopSize, (uint)(fps * 2));
                // Nur im VBR-Modus nimmt der Intel-Encoder eine neue Bitrate waehrend des Stroms an;
                // im Standardmodus und bei CBR meldet IsModifiable S_FALSE und nichts aendert sich.
                SetCodecValue(encoder, RateControlMode, UnconstrainedVbr);

                using (var output = MediaFactory.MFCreateMediaType())
                {
                    SetVideoType(output, H264, width, height, fps);
                    output.Set(MediaTypeAttributeKeys.AvgBitrate, (uint)bitrate);
                    // Main-Profil ohne B-Bilder: das kann jeder Browser, und nichts wartet auf spaetere Bilder.
                    output.Set(MediaTypeAttributeKeys.Mpeg2Profile, 77u);
                    encoder.SetOutputType(0, output, 0);
                }

                using (var input = MediaFactory.MFCreateMediaType())
                {
                    SetVideoType(input, Nv12, width, height, fps);
                    encoder.SetInputType(0, input, 0);
                }

                var pipeline = new VideoPipeline(source, width, height, fps, deviceManager, encoder);
                encoder.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
                encoder.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
                return pipeline;
            }
            catch
            {
                ReleaseEncoder(encoder);
                deviceManager.Dispose();
                throw;
            }
        }

        // Asynchrone Encoder und ihre Ereignisschlange halten sich gegenseitig fest. Ohne Shutdown
        // blieben nach jedem Stream rund 55 MB und ein Thread liegen (gemessen am Intel-Encoder).
        private static void ReleaseEncoder(IMFTransform encoder)
        {
            using (var shutdown = encoder.QueryInterfaceOrNull<IMFShutdown>())
            {
                shutdown?.Shutdown();
            }

            encoder.Dispose();
        }

        public void SetBitrate(int bitrate) => SetCodecValue(encoder, MeanBitRate, (uint)bitrate);

        // Desktop- in Texturkoordinaten, Umkehrung von UprightCorners; null fuer aufrechte Monitore.
        // width/height sind die Desktop-Lage.
        private static Xform? PanelTransform(ModeRotation rotation, int width, int height) => rotation switch
        {
            ModeRotation.Rotate90 => new Xform(0, -1, 1, 0, 0, width),
            ModeRotation.Rotate180 => new Xform(-1, 0, 0, -1, width, height),
            ModeRotation.Rotate270 => new Xform(0, 1, -1, 0, height, 0),
            _ => null,
        };

        public void Encode(Duplication source, ScreenMonitor screen, long timestamp, long frameDurationTicks)
        {
            source.Context.CopyResource(composed, source.Latest);
            var hdc = composedSurface.GetDC(false);
            try
            {
                if (toPanel is { } transform)
                {
                    // Zeigerposition ist in Desktop-Lage; GDI dreht sie samt Zeigerbild in die des Panels.
                    SetGraphicsMode(hdc, GraphicsModeAdvanced);
                    SetWorldTransform(hdc, transform);
                    var info = ReadCursor(screen);
                    if (info.Handle != IntPtr.Zero)
                    {
                        using var cursor = new System.Windows.Forms.Cursor(info.Handle);
                        DrawIconEx(hdc, info.X - cursor.HotSpot.X, info.Y - cursor.HotSpot.Y, info.Handle, 0, 0, 0, IntPtr.Zero, DiNormal);
                    }
                }
                else
                {
                    using var graphics = Graphics.FromHdc(hdc);
                    DrawCursor(graphics, 1.0, screen);
                }
            }
            finally
            {
                composedSurface.ReleaseDC(null);
            }

            var index = next++ % InputTextures;
            videoContext.VideoProcessorBlt(processor, outputViews[index], 0, 1, [new VideoProcessorStream { Enable = true, InputSurface = inputView }]).CheckError();
            using var buffer = MediaFactory.MFCreateDXGISurfaceBuffer(typeof(ID3D11Texture2D).GUID, nv12[index], 0, false);
            using var sample = MediaFactory.MFCreateSample();
            sample.AddBuffer(buffer);
            sample.SampleTime = timestamp;
            sample.SampleDuration = frameDurationTicks;
            encoder.ProcessInput(0, sample, 0);
        }

        public byte[]? ReadOutput()
        {
            var output = new OutputDataBuffer { StreamID = 0 };
            IMFSample? ownSample = null;
            if (!encoderProvidesSamples)
            {
                ownSample = MediaFactory.MFCreateSample();
                using var memory = MediaFactory.MFCreateMemoryBuffer(outputSize);
                ownSample.AddBuffer(memory);
                output.Sample = ownSample;
            }

            var result = encoder.ProcessOutput(ProcessOutputFlags.None, 1, ref output, out _);
            using var sample = output.Sample;
            output.Events?.Dispose();
            if (result.Code == Vortice.MediaFoundation.ResultCode.TransformStreamChange.Code)
            {
                // Manche Encoder legen ihr Ausgabeformat erst beim ersten Bild endgueltig fest.
                using var type = encoder.GetOutputAvailableType(0, 0);
                encoder.SetOutputType(0, type, 0);
                return null;
            }

            result.CheckError();
            if (sample is null)
            {
                return null;
            }

            using var contiguous = sample.ConvertToContiguousBuffer();
            contiguous.Lock(out var pointer, out _, out var length);
            try
            {
                var bytes = new byte[length];
                Marshal.Copy(pointer, bytes, 0, length);
                return bytes;
            }
            finally
            {
                contiguous.Unlock();
            }
        }

        public void Dispose()
        {
            try
            {
                encoder.ProcessMessage(TMessageType.MessageNotifyEndOfStream, UIntPtr.Zero);
                encoder.ProcessMessage(TMessageType.MessageNotifyEndStreaming, UIntPtr.Zero);
            }
            catch (SharpGenException)
            {
                // Beim Aufraeumen egal.
            }

            Events.Dispose();
            ReleaseEncoder(encoder);
            deviceManager.Dispose();
            foreach (var view in outputViews)
            {
                view?.Dispose();
            }

            foreach (var texture in nv12)
            {
                texture?.Dispose();
            }

            inputView.Dispose();
            processor.Dispose();
            processorEnumerator.Dispose();
            videoContext.Dispose();
            videoDevice.Dispose();
            composedSurface.Dispose();
            composed.Dispose();
        }

        private static void SetVideoType(IMFMediaType type, Guid subtype, int width, int height, int fps)
        {
            type.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            type.Set(MediaTypeAttributeKeys.Subtype, subtype);
            type.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)width << 32) | (uint)height);
            type.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)fps << 32) | 1);
            type.Set(MediaTypeAttributeKeys.PixelAspectRatio, (1UL << 32) | 1);
            type.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
        }

        // Der Encoder muss auf derselben Grafikkarte laufen wie die Aufnahme.
        private static IMFTransform? ActivateEncoder(long adapterLuid)
        {
            using var attributes = MediaFactory.MFCreateAttributes(1);
            attributes.Set(EnumAdapterLuid, (ulong)adapterLuid);
            MediaFactory.MFTEnum2(
                TransformCategoryGuids.VideoEncoder,
                (uint)(EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter),
                null,
                new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = H264 },
                attributes,
                out var activates,
                out var count);
            try
            {
                IMFTransform? transform = null;
                for (var index = 0; index < count; index++)
                {
                    using var activate = new IMFActivate(Marshal.ReadIntPtr(activates, index * IntPtr.Size));
                    if (transform is null)
                    {
                        transform = activate.ActivateObject<IMFTransform>();
                    }
                }

                return transform;
            }
            finally
            {
                Marshal.FreeCoTaskMem(activates);
            }
        }

        private static void SetCodecValue(IMFTransform encoder, Guid api, uint value)
        {
            if (Marshal.GetObjectForIUnknown(encoder.NativePointer) is not ICodecApi codecApi)
            {
                return;
            }

            try
            {
                object boxed = value;
                codecApi.SetValue(ref api, ref boxed);
            }
            finally
            {
                Marshal.ReleaseComObject(codecApi);
            }
        }
    }

    private const int GraphicsModeAdvanced = 2;
    private const int DiNormal = 3;

    // GDI-XFORM: x' = x * M11 + y * M21 + Dx, y' = x * M12 + y * M22 + Dy.
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Xform(float M11, float M12, float M21, float M22, float Dx, float Dy);

    // Wartbarer Zeitgeber mit CREATE_WAITABLE_TIMER_HIGH_RESOLUTION (ab Windows 10 1803): genau auf
    // unter 1 ms, ohne die Zeitgeberaufloesung des ganzen Systems zu aendern.
    private sealed class HighResolutionTimer : IDisposable
    {
        private const uint HighResolution = 2;
        private const uint TimerAllAccess = 0x1F0003;
        private readonly Microsoft.Win32.SafeHandles.SafeWaitHandle handle =
            CreateWaitableTimerExW(IntPtr.Zero, null, HighResolution, TimerAllAccess);

        public void Sleep(TimeSpan duration)
        {
            // Negativ = relativ, in 100 ns.
            var due = -duration.Ticks;
            if (handle.IsInvalid || !SetWaitableTimer(handle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
            {
                Thread.Sleep(duration);
                return;
            }

            WaitForSingleObject(handle, uint.MaxValue);
        }

        public void Dispose() => handle.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeWaitHandle CreateWaitableTimerExW(IntPtr attributes, string? name, uint flags, uint access);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(Microsoft.Win32.SafeHandles.SafeWaitHandle timer, ref long dueTime, int period, IntPtr completion, IntPtr argument, bool resume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(Microsoft.Win32.SafeHandles.SafeWaitHandle handle, uint milliseconds);

    [DllImport("gdi32.dll")]
    private static extern int SetGraphicsMode(IntPtr hdc, int mode);

    [DllImport("gdi32.dll")]
    private static extern bool SetWorldTransform(IntPtr hdc, in Xform transform);

    [DllImport("user32.dll")]
    private static extern bool DrawIconEx(IntPtr hdc, int x, int y, IntPtr icon, int width, int height, int step, IntPtr brush, int flags);

    // ICodecAPI fehlt in Vortice; nur die Methoden bis SetValue, in vtable-Reihenfolge.
    [ComImport]
    [Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICodecApi
    {
        [PreserveSig] int IsSupported(ref Guid api);
        [PreserveSig] int IsModifiable(ref Guid api);
        [PreserveSig] int GetParameterRange(ref Guid api, IntPtr min, IntPtr max, IntPtr step);
        [PreserveSig] int GetParameterValues(ref Guid api, IntPtr values, IntPtr count);
        [PreserveSig] int GetDefaultValue(ref Guid api, IntPtr value);
        [PreserveSig] int GetValue(ref Guid api, IntPtr value);
        [PreserveSig] int SetValue(ref Guid api, [In] ref object value);
    }
}
