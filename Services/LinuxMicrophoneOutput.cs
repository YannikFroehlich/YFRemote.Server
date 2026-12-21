using System.Diagnostics;

namespace YFRemote.Server.Services;

// Legt unter Linux per PulseAudio/PipeWire-Pulse (pactl module-pipe-source) eine virtuelle
// Mikrofonquelle "YFRemote-Mikrofon" an und speist den eingehenden 16-Bit-PCM-Stream in deren FIFO.
public sealed class LinuxMicrophoneOutput : IMicrophoneOutput
{
    private const string SourceDescription = "YFRemote-Mikrofon";
    private readonly SemaphoreSlim sessionLock = new(1, 1);
    private volatile bool active;

    public MicrophoneOutputStatus GetStatus()
    {
        var available = HasPactl();
        var name = available ? SourceDescription : null;
        return new MicrophoneOutputStatus(available, name, active, name);
    }

    public async Task<IMicrophoneSession> OpenAsync(int sampleRate, int channels, CancellationToken cancellationToken)
    {
        if (!await sessionLock.WaitAsync(0, cancellationToken))
        {
            throw new MicrophoneUnavailableException("Das PC-Mikrofon wird bereits von einem anderen Gerät verwendet.");
        }

        try
        {
            var session = await PipeSourceSession.CreateAsync(sampleRate, channels, ReleaseSession, cancellationToken);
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

    private static bool HasPactl()
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("pactl", "info")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            });
            return process is not null && process.WaitForExit(1500) && process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    private sealed class PipeSourceSession : IMicrophoneSession
    {
        private readonly string fifoPath;
        private readonly string moduleId;
        private readonly FileStream writer;
        private readonly Action onDispose;
        private bool disposed;

        private PipeSourceSession(string fifoPath, string moduleId, FileStream writer, Action onDispose)
        {
            this.fifoPath = fifoPath;
            this.moduleId = moduleId;
            this.writer = writer;
            this.onDispose = onDispose;
        }

        public string DeviceName => SourceDescription;

        public static async Task<PipeSourceSession> CreateAsync(
            int sampleRate,
            int channels,
            Action onDispose,
            CancellationToken cancellationToken)
        {
            var fifoPath = Path.Combine(Path.GetTempPath(), $"yfremote-mic-{Guid.NewGuid():N}.fifo");
            var mkfifo = await RunAsync("mkfifo", [fifoPath], cancellationToken);
            if (mkfifo.ExitCode != 0)
            {
                throw new MicrophoneUnavailableException("Virtuelles Mikrofon (FIFO) konnte nicht angelegt werden.");
            }

            var load = await RunAsync(
                "pactl",
                [
                    "load-module",
                    "module-pipe-source",
                    "source_name=yfremote_mic",
                    $"file={fifoPath}",
                    "format=s16le",
                    $"rate={sampleRate}",
                    $"channels={channels}",
                    $"source_properties=device.description={SourceDescription}"
                ],
                cancellationToken);
            if (load.ExitCode != 0 || string.IsNullOrWhiteSpace(load.StdOut))
            {
                TryDeleteFile(fifoPath);
                throw new MicrophoneUnavailableException(
                    "PulseAudio/PipeWire-Mikrofonquelle konnte nicht geladen werden (pactl).");
            }

            var moduleId = load.StdOut.Trim();
            try
            {
                var stream = new FileStream(fifoPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 4096, useAsync: true);
                return new PipeSourceSession(fifoPath, moduleId, stream, onDispose);
            }
            catch
            {
                _ = await RunAsync("pactl", ["unload-module", moduleId], CancellationToken.None);
                TryDeleteFile(fifoPath);
                throw new MicrophoneUnavailableException("Virtuelles Mikrofon konnte nicht geöffnet werden.");
            }
        }

        public async Task WriteAsync(ReadOnlyMemory<byte> pcm16Le, CancellationToken cancellationToken)
        {
            if (disposed || pcm16Le.IsEmpty)
            {
                return;
            }

            await writer.WriteAsync(pcm16Le, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            try
            {
                await writer.DisposeAsync();
            }
            catch
            {
            }

            try
            {
                _ = await RunAsync("pactl", ["unload-module", moduleId], CancellationToken.None);
            }
            catch
            {
            }

            TryDeleteFile(fifoPath);
            onDispose();
        }

        private static async Task<(int ExitCode, string StdOut)> RunAsync(
            string fileName,
            IEnumerable<string> arguments,
            CancellationToken cancellationToken)
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in arguments)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (-1, string.Empty);
            }

            var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, stdout);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
