using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace YFRemote.Server.Services;

// Spielt den eingehenden Mikrofon-Stream (16-Bit-PCM) ueber WASAPI auf ein virtuelles
// Wiedergabegeraet (z. B. VB-Cable "CABLE Input" oder Voicemeeter "VoiceMeeter Input"), sodass
// Windows-Apps (Discord, Teams, OBS, ...) das Handy als normales Mikrofon auswaehlen koennen.
public sealed class WindowsMicrophoneOutput : IMicrophoneOutput
{
    private const int ERender = 0;
    private const int DeviceStateActive = 1;
    private const int StgmRead = 0;
    private const int ClsCtxAll = 0x17;
    private const int SharedMode = 0;
    private const short FormatPcm = 1;
    private const short FormatFloat = 3;
    private const short FormatExtensible = unchecked((short)0xFFFE);
    private const long BufferDuration = 2_000_000; // 200 ms in 100-ns-Einheiten
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");
    private static readonly PropertyKey FriendlyNameKey = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

    // Bevorzugte virtuelle Audiokabel (Reihenfolge = Prioritaet).
    private static readonly string[] VirtualDevicePatterns =
    [
        "CABLE Input",
        "VoiceMeeter Input",
        "VoiceMeeter Aux Input",
        "VoiceMeeter VAIO3 Input",
        "VB-Audio",
        "Virtual Audio"
    ];

    private readonly SemaphoreSlim sessionLock = new(1, 1);
    private volatile bool active;

    public MicrophoneOutputStatus GetStatus()
    {
        var found = FindVirtualDeviceName();
        return new MicrophoneOutputStatus(found is not null, found, active, InputNameFor(found));
    }

    public async Task<IMicrophoneSession> OpenAsync(int sampleRate, int channels, CancellationToken cancellationToken)
    {
        if (!await sessionLock.WaitAsync(0, cancellationToken))
        {
            throw new MicrophoneUnavailableException("Das PC-Mikrofon wird bereits von einem anderen Gerät verwendet.");
        }

        try
        {
            var session = WindowsWasapiMicrophoneSession.Create(sampleRate, channels, ReleaseSession);
            active = true;
            return session;
        }
        catch
        {
            sessionLock.Release();
            throw;
        }
    }

    private void ReleaseSession()
    {
        active = false;
        sessionLock.Release();
    }

    // VB-Cable reicht "CABLE Input" immer an "CABLE Output" weiter.
    internal static string? InputNameFor(string? playbackName) =>
        playbackName?.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase) == true
            ? playbackName.Replace("CABLE Input", "CABLE Output", StringComparison.OrdinalIgnoreCase)
            : null;

    internal static int MatchVirtualDevicePriority(string? friendlyName)
    {
        if (string.IsNullOrWhiteSpace(friendlyName))
        {
            return -1;
        }

        for (var i = 0; i < VirtualDevicePatterns.Length; i++)
        {
            if (friendlyName.Contains(VirtualDevicePatterns[i], StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private static string? FindVirtualDeviceName()
    {
        try
        {
            var (_, name) = FindVirtualDevice(keepDevice: false);
            return name;
        }
        catch (COMException)
        {
            return null;
        }
    }

    private static (IMMDevice? Device, string? Name) FindVirtualDevice(bool keepDevice)
    {
        var enumerator = (IMMDeviceEnumerator)new WindowsMediaStatusReader.MMDeviceEnumerator();
        IMMDeviceCollection? collection = null;
        IMMDevice? bestDevice = null;
        string? bestName = null;
        var bestPriority = int.MaxValue;

        try
        {
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out collection));
            Marshal.ThrowExceptionForHR(collection.GetCount(out var count));
            for (var index = 0; index < count; index++)
            {
                Marshal.ThrowExceptionForHR(collection.Item(index, out var device));
                var name = ReadFriendlyName(device);
                var priority = MatchVirtualDevicePriority(name);
                if (priority >= 0 && priority < bestPriority)
                {
                    if (bestDevice is not null)
                    {
                        Marshal.ReleaseComObject(bestDevice);
                    }

                    bestDevice = keepDevice ? device : null;
                    if (!keepDevice)
                    {
                        Marshal.ReleaseComObject(device);
                    }

                    bestName = name;
                    bestPriority = priority;
                }
                else
                {
                    Marshal.ReleaseComObject(device);
                }
            }

            return (bestDevice, bestName);
        }
        catch
        {
            if (bestDevice is not null)
            {
                Marshal.ReleaseComObject(bestDevice);
            }

            throw;
        }
        finally
        {
            if (collection is not null)
            {
                Marshal.ReleaseComObject(collection);
            }

            Marshal.ReleaseComObject(enumerator);
        }
    }

    private static string? ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? store = null;
        var variant = default(PropVariant);
        try
        {
            if (device.OpenPropertyStore(StgmRead, out store) != 0 || store is null)
            {
                return null;
            }

            var key = FriendlyNameKey;
            if (store.GetValue(ref key, out variant) != 0)
            {
                return null;
            }

            return variant.vt == 31 && variant.ptr != IntPtr.Zero
                ? Marshal.PtrToStringUni(variant.ptr)
                : null;
        }
        finally
        {
            PropVariantClear(ref variant);
            if (store is not null)
            {
                Marshal.ReleaseComObject(store);
            }
        }
    }

    private sealed class WindowsWasapiMicrophoneSession : IMicrophoneSession
    {
        private readonly IMMDevice device;
        private readonly IAudioClient client;
        private readonly IAudioRenderClient renderClient;
        private readonly int inputSampleRate;
        private readonly int inputChannels;
        private readonly int mixSampleRate;
        private readonly int mixChannels;
        private readonly bool mixIsFloat;
        private readonly uint bufferFrameCount;
        private readonly Action onDispose;
        private bool disposed;

        private WindowsWasapiMicrophoneSession(
            string deviceName,
            IMMDevice device,
            IAudioClient client,
            IAudioRenderClient renderClient,
            int inputSampleRate,
            int inputChannels,
            int mixSampleRate,
            int mixChannels,
            bool mixIsFloat,
            uint bufferFrameCount,
            Action onDispose)
        {
            DeviceName = deviceName;
            this.device = device;
            this.client = client;
            this.renderClient = renderClient;
            this.inputSampleRate = inputSampleRate;
            this.inputChannels = inputChannels;
            this.mixSampleRate = mixSampleRate;
            this.mixChannels = mixChannels;
            this.mixIsFloat = mixIsFloat;
            this.bufferFrameCount = bufferFrameCount;
            this.onDispose = onDispose;
        }

        public string DeviceName { get; }

        public static WindowsWasapiMicrophoneSession Create(int sampleRate, int channels, Action onDispose)
        {
            var (device, name) = FindVirtualDevice(keepDevice: true);
            if (device is null || name is null)
            {
                throw new MicrophoneUnavailableException(
                    "Kein virtuelles Audiogerät gefunden (z. B. VB-Cable oder Voicemeeter).");
            }

            object? clientObject = null;
            object? renderObject = null;
            var format = IntPtr.Zero;
            try
            {
                var iid = typeof(IAudioClient).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out clientObject));
                var client = (IAudioClient)clientObject;
                Marshal.ThrowExceptionForHR(client.GetMixFormat(out format));

                var mixChannels = Marshal.ReadInt16(format, 2);
                var mixSampleRate = Marshal.ReadInt32(format, 4);
                var bitsPerSample = Marshal.ReadInt16(format, 14);
                var formatTag = Marshal.ReadInt16(format, 0);
                var isFloat = formatTag == FormatFloat
                    || (formatTag == FormatExtensible && Marshal.PtrToStructure<Guid>(format + 24) == FloatSubFormat);
                if (!(isFloat && bitsPerSample == 32)
                    && !(formatTag is FormatPcm or FormatExtensible && !isFloat && bitsPerSample == 16))
                {
                    throw new MicrophoneUnavailableException($"Audiogerät „{name}“ nutzt ein nicht unterstütztes Format.");
                }

                Marshal.ThrowExceptionForHR(client.Initialize(SharedMode, 0, BufferDuration, 0, format, IntPtr.Zero));
                Marshal.ThrowExceptionForHR(client.GetBufferSize(out var bufferFrameCount));
                iid = typeof(IAudioRenderClient).GUID;
                Marshal.ThrowExceptionForHR(client.GetService(ref iid, out renderObject));
                var renderClient = (IAudioRenderClient)renderObject;
                Marshal.ThrowExceptionForHR(client.Start());

                return new WindowsWasapiMicrophoneSession(
                    name,
                    device,
                    client,
                    renderClient,
                    sampleRate,
                    channels,
                    mixSampleRate,
                    mixChannels,
                    isFloat,
                    bufferFrameCount,
                    onDispose);
            }
            catch
            {
                if (renderObject is not null) Marshal.ReleaseComObject(renderObject);
                if (clientObject is not null) Marshal.ReleaseComObject(clientObject);
                Marshal.ReleaseComObject(device);
                throw;
            }
            finally
            {
                if (format != IntPtr.Zero) Marshal.FreeCoTaskMem(format);
            }
        }

        public Task WriteAsync(ReadOnlyMemory<byte> pcm16Le, CancellationToken cancellationToken)
        {
            if (disposed || pcm16Le.Length < inputChannels * 2)
            {
                return Task.CompletedTask;
            }

            var inFrames = pcm16Le.Length / (inputChannels * 2);
            var outFramesTotal = inputSampleRate == mixSampleRate
                ? inFrames
                : Math.Max(1, (int)Math.Round(inFrames * (double)mixSampleRate / inputSampleRate));

            var written = 0;
            while (written < outFramesTotal)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Marshal.ThrowExceptionForHR(client.GetCurrentPadding(out var padding));
                var available = (int)bufferFrameCount - (int)padding;
                if (available <= 0)
                {
                    // Voller Puffer (200 ms), etwa nach einem WLAN-Haenger: den Rest verwerfen. Mit
                    // Warten bliebe die Stimme fuer den Rest der Aufnahme so weit zurueck.
                    return Task.CompletedTask;
                }

                var batch = Math.Min(available, outFramesTotal - written);
                Marshal.ThrowExceptionForHR(renderClient.GetBuffer((uint)batch, out var destPtr));
                try
                {
                    WriteResampled(pcm16Le.Span, inFrames, written, batch, outFramesTotal, destPtr);
                }
                finally
                {
                    Marshal.ThrowExceptionForHR(renderClient.ReleaseBuffer((uint)batch, 0));
                }

                written += batch;
            }

            return Task.CompletedTask;
        }

        private float[] floatScratch = [];
        private short[] shortScratch = [];

        private void WriteResampled(
            ReadOnlySpan<byte> input,
            int inFrames,
            int outOffset,
            int batchFrames,
            int outTotalFrames,
            IntPtr destPtr)
        {
            var sampleCount = batchFrames * mixChannels;
            if (mixIsFloat)
            {
                if (floatScratch.Length < sampleCount)
                {
                    floatScratch = new float[sampleCount];
                }

                for (var i = 0; i < batchFrames; i++)
                {
                    var srcPos = outTotalFrames <= 1
                        ? 0.0
                        : (outOffset + i) * (double)(inFrames - 1) / (outTotalFrames - 1);
                    var idx0 = (int)srcPos;
                    var idx1 = Math.Min(idx0 + 1, inFrames - 1);
                    var frac = (float)(srcPos - idx0);
                    for (var ch = 0; ch < mixChannels; ch++)
                    {
                        var srcCh = Math.Min(ch, inputChannels - 1);
                        var s0 = BinaryPrimitives.ReadInt16LittleEndian(input[((idx0 * inputChannels + srcCh) * 2)..]) / 32768f;
                        var s1 = BinaryPrimitives.ReadInt16LittleEndian(input[((idx1 * inputChannels + srcCh) * 2)..]) / 32768f;
                        floatScratch[i * mixChannels + ch] = s0 + (s1 - s0) * frac;
                    }
                }

                Marshal.Copy(floatScratch, 0, destPtr, sampleCount);
            }
            else
            {
                if (shortScratch.Length < sampleCount)
                {
                    shortScratch = new short[sampleCount];
                }

                for (var i = 0; i < batchFrames; i++)
                {
                    var srcPos = outTotalFrames <= 1
                        ? 0.0
                        : (outOffset + i) * (double)(inFrames - 1) / (outTotalFrames - 1);
                    var idx0 = (int)srcPos;
                    var idx1 = Math.Min(idx0 + 1, inFrames - 1);
                    var frac = srcPos - idx0;
                    for (var ch = 0; ch < mixChannels; ch++)
                    {
                        var srcCh = Math.Min(ch, inputChannels - 1);
                        var s0 = BinaryPrimitives.ReadInt16LittleEndian(input[((idx0 * inputChannels + srcCh) * 2)..]);
                        var s1 = BinaryPrimitives.ReadInt16LittleEndian(input[((idx1 * inputChannels + srcCh) * 2)..]);
                        shortScratch[i * mixChannels + ch] = (short)Math.Clamp(s0 + (s1 - s0) * frac, short.MinValue, short.MaxValue);
                    }
                }

                Marshal.Copy(shortScratch, 0, destPtr, sampleCount);
            }
        }

        public ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return ValueTask.CompletedTask;
            }

            disposed = true;
            try
            {
                _ = client.Stop();
            }
            catch
            {
            }

            Marshal.ReleaseComObject(renderClient);
            Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(device);
            onDispose();
            return ValueTask.CompletedTask;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct PropertyKey(Guid fmtid, uint pid)
    {
        public readonly Guid fmtid = fmtid;
        public readonly uint pid = pid;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr ptr;
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out int count);

        [PreserveSig]
        int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        [PreserveSig]
        int OpenPropertyStore(int stgmAccess, out IPropertyStore properties);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig]
        int GetCount(out uint count);

        [PreserveSig]
        int GetAt(uint index, out PropertyKey key);

        [PreserveSig]
        int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig]
        int Initialize(int shareMode, int streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr audioSessionGuid);

        [PreserveSig]
        int GetBufferSize(out uint numBufferFrames);

        [PreserveSig]
        int GetStreamLatency(out long latency);

        [PreserveSig]
        int GetCurrentPadding(out uint numPaddingFrames);

        [PreserveSig]
        int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);

        [PreserveSig]
        int GetMixFormat(out IntPtr format);

        [PreserveSig]
        int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);

        [PreserveSig]
        int Start();

        [PreserveSig]
        int Stop();

        [PreserveSig]
        int Reset();

        [PreserveSig]
        int SetEventHandle(IntPtr eventHandle);

        [PreserveSig]
        int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig]
        int GetBuffer(uint numFramesRequested, out IntPtr data);

        [PreserveSig]
        int ReleaseBuffer(uint numFramesWritten, int flags);
    }
}
