using System.Buffers.Binary;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;

namespace YFRemote.Server.Services;

// Dekodiert das Kameravideo vom Handy (H.264 oder HEVC, Annex B) mit den Decodern von Windows. HEVC
// kann Windows nur mit der "HEVC-Videoerweiterung" aus dem Store.
internal sealed class WindowsVideoDecoder : IDisposable
{
    private const uint Bt601 = 2;
    private const uint FullRange = 1;
    // Darueber wird es dem Prozessor zu viel, dann rechnet die Grafikkarte.
    private const int MaxSoftwareHeight = 1080;

    private static readonly Guid LowLatency = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    private static readonly Guid Nv12 = VideoFormatGuids.FromFourCC(new Vortice.FourCC("NV12"));
    private static readonly Lazy<IReadOnlyList<string>> Supported = new(FindSupported);

    private readonly CameraCodec codec;
    private readonly VirtualCameraFormat format;
    private IMFTransform decoder;
    private ID3D11Device? device;
    private IMFDXGIDeviceManager? deviceManager;
    private bool started;
    private long time;
    private byte[] pixels = [];

    public WindowsVideoDecoder(VirtualCameraFormat format)
    {
        this.format = format;
        codec = format.Codec;
        _ = WindowsScreenCapture.MediaFoundationStarted.Value;
        if (format.Height > MaxSoftwareHeight)
        {
            try
            {
                decoder = Open(useGraphicsCard: true);
                return;
            }
            catch (SharpGenException)
            {
                ReleaseGraphicsCard();
            }
        }

        decoder = Open(useGraphicsCard: false);
    }

    public static IReadOnlyList<string> SupportedCodecs => Supported.Value;

    // false: das Bild ist noch nicht fertig. image gilt bis zum naechsten Aufruf.
    public bool Decode(ReadOnlyMemory<byte> data, bool keyFrame, out Nv12Image image)
    {
        image = default;
        // Mitten im Strom fehlt dem Decoder die Vorlage.
        if (!started && !keyFrame)
        {
            return false;
        }

        try
        {
            started = true;
            Feed(data);
            var ready = false;
            while (TryRead(ref image))
            {
                ready = true;
            }

            return ready;
        }
        catch (Exception exception) when (device is not null && exception is SharpGenException or InvalidDataException)
        {
            // Die Grafikkarte kann dieses Video doch nicht; ab dem naechsten Schluesselbild ohne sie.
            decoder.Dispose();
            ReleaseGraphicsCard();
            decoder = Open(useGraphicsCard: false);
            started = false;
            return false;
        }
        catch (SharpGenException exception)
        {
            throw new InvalidDataException("Camera video could not be decoded.", exception);
        }
    }

    public void Dispose()
    {
        decoder.Dispose();
        ReleaseGraphicsCard();
    }

    private static IReadOnlyList<string> FindSupported()
    {
        var found = new List<string>();
        foreach (var (name, codec) in new[] { ("h264", CameraCodec.H264), ("hevc", CameraCodec.Hevc) })
        {
            try
            {
                using var decoder = new WindowsVideoDecoder(new VirtualCameraFormat(1920, 1080, 30, codec));
                found.Add(name);
            }
            // Windows N hat kein Media Foundation, und ohne die Erweiterung fehlt HEVC.
            catch (Exception exception) when (exception is SharpGenException or DllNotFoundException or NotSupportedException)
            {
            }
        }

        return found;
    }

    private IMFTransform Open(bool useGraphicsCard)
    {
        var transform = Activate(codec) ?? throw new NotSupportedException($"No decoder for {codec}.");
        try
        {
            var attributes = transform.Attributes;
            attributes.Set(LowLatency, 1u);
            if (useGraphicsCard)
            {
                AttachGraphicsCard(transform);
            }

            using (var input = MediaFactory.MFCreateMediaType())
            {
                input.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                input.Set(MediaTypeAttributeKeys.Subtype, Subtype(codec));
                input.Set(MediaTypeAttributeKeys.FrameSize, ((ulong)format.Width << 32) | (uint)format.Height);
                input.Set(MediaTypeAttributeKeys.FrameRate, ((ulong)format.Fps << 32) | 1);
                input.Set(MediaTypeAttributeKeys.InterlaceMode, 2u);
                transform.SetInputType(0, input, 0);
            }

            SelectNv12(transform);
            transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
            transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
            return transform;
        }
        catch
        {
            transform.Dispose();
            throw;
        }
    }

    private void AttachGraphicsCard(IMFTransform transform)
    {
        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            (FeatureLevel[]?)null!,
            out device).CheckError();
        // Der Decoder benutzt das Geraet auch von eigenen Threads aus.
        using (var multithread = device!.QueryInterface<ID3D11Multithread>())
        {
            multithread.SetMultithreadProtected(true);
        }

        deviceManager = MediaFactory.MFCreateDXGIDeviceManager();
        deviceManager.ResetDevice(device).CheckError();
        transform.ProcessMessage(TMessageType.MessageSetD3DManager, (UIntPtr)(ulong)deviceManager.NativePointer);
    }

    private void ReleaseGraphicsCard()
    {
        deviceManager?.Dispose();
        device?.Dispose();
        (deviceManager, device) = (null, null);
    }

    private void Feed(ReadOnlyMemory<byte> data)
    {
        using var sample = MediaFactory.MFCreateSample();
        using var buffer = MediaFactory.MFCreateMemoryBuffer(data.Length);
        buffer.Lock(out var pointer, out _, out _);
        try
        {
            var bytes = MemoryMarshal.TryGetArray(data, out var segment) ? segment : new ArraySegment<byte>(data.ToArray());
            Marshal.Copy(bytes.Array!, bytes.Offset, pointer, bytes.Count);
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.CurrentLength = data.Length;
        sample.AddBuffer(buffer);
        sample.SampleTime = time;
        sample.SampleDuration = 10_000_000L / format.Fps;
        time += sample.SampleDuration;
        decoder.ProcessInput(0, sample, 0);
    }

    private bool TryRead(ref Nv12Image image)
    {
        while (true)
        {
            var info = decoder.GetOutputStreamInfo(0);
            var output = new OutputDataBuffer { StreamID = 0 };
            IMFSample? own = null;
            if ((info.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) == 0)
            {
                own = MediaFactory.MFCreateSample();
                using var memory = MediaFactory.MFCreateMemoryBuffer(info.Size);
                own.AddBuffer(memory);
                output.Sample = own;
            }

            var result = decoder.ProcessOutput(ProcessOutputFlags.None, 1, ref output, out _);
            using var sample = output.Sample ?? own;
            output.Events?.Dispose();
            if (result.Code == Vortice.MediaFoundation.ResultCode.TransformNeedMoreInput.Code)
            {
                return false;
            }

            // Steht die wahre Groesse fest oder wechselt sie mit der Linse, will der Decoder neu gefragt werden.
            if (result.Code == Vortice.MediaFoundation.ResultCode.TransformStreamChange.Code)
            {
                SelectNv12(decoder);
                continue;
            }

            result.CheckError();
            if (sample is null)
            {
                return false;
            }

            image = Copy(sample);
            return true;
        }
    }

    private Nv12Image Copy(IMFSample sample)
    {
        using var type = decoder.GetOutputCurrentType(0);
        MediaFactory.MFGetAttributeSize(type, MediaTypeAttributeKeys.FrameSize, out var stride, out var paddedHeight).CheckError();
        var (width, height) = VisibleSize(type) ?? ((int)stride, (int)paddedHeight);

        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var pointer, out _, out var length);
        try
        {
            // Die Grafikkarte fuellt manchmal mehr Zeilen auf, als der Typ nennt.
            var rows = length * 2 / 3 / (int)stride;
            if (width > stride || height > rows || rows * (int)stride * 3 / 2 != length)
            {
                throw new InvalidDataException("Unexpected layout of the camera picture.");
            }

            if (pixels.Length != length)
            {
                pixels = new byte[length];
            }

            Marshal.Copy(pointer, pixels, 0, length);
            return new Nv12Image(
                pixels,
                width,
                height,
                (int)stride,
                rows,
                Bt709: MediaFactory.MFGetAttributeUInt32(type, MediaTypeAttributeKeys.YuvMatrix, 0) != Bt601,
                FullRange: MediaFactory.MFGetAttributeUInt32(type, MediaTypeAttributeKeys.VideoNominalRange, 0) == FullRange);
        }
        finally
        {
            buffer.Unlock();
        }
    }

    // MFVideoArea: zweimal ein Versatz zu 4 Bytes, dahinter Breite und Hoehe. 1080 Zeilen liegen in 1088.
    private static (int Width, int Height)? VisibleSize(IMFMediaType type)
    {
        Span<byte> area = stackalloc byte[16];
        if (type.GetBlob(MediaTypeAttributeKeys.MinimumDisplayAperture, area).Failure)
        {
            return null;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(area[8..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(area[12..]);
        return width > 0 && height > 0 ? (width, height) : null;
    }

    private static void SelectNv12(IMFTransform transform)
    {
        for (var index = 0; ; index++)
        {
            // Wirft hinter dem letzten Eintrag.
            using var type = transform.GetOutputAvailableType(0, index);
            if (type.GetGUID(MediaTypeAttributeKeys.Subtype) == Nv12)
            {
                transform.SetOutputType(0, type, 0);
                return;
            }
        }
    }

    private static Guid Subtype(CameraCodec codec) =>
        VideoFormatGuids.FromFourCC(new Vortice.FourCC(codec == CameraCodec.Hevc ? "HEVC" : "H264"));

    private static IMFTransform? Activate(CameraCodec codec)
    {
        using var activates = MediaFactory.MFTEnumEx(
            TransformCategoryGuids.VideoDecoder,
            (uint)(EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagLocalmft | EnumFlag.EnumFlagSortandfilter),
            new RegisterTypeInfo { GuidMajorType = MediaTypeGuids.Video, GuidSubtype = Subtype(codec) },
            null);
        IMFTransform? transform = null;
        foreach (var activate in activates)
        {
            transform ??= activate.ActivateObject<IMFTransform>();
        }

        return transform;
    }
}
