namespace YFRemote.Server.Services;

// DeviceName ist das Ziel der Wiedergabe, InputName das Mikrofon, das man am PC auswaehlt
// (null, wenn es sich nicht sicher ableiten laesst, z. B. bei Voicemeeter-Routing).
public sealed record MicrophoneOutputStatus(bool Available, string? DeviceName, bool Active, string? InputName = null);

public sealed class MicrophoneUnavailableException(string message) : Exception(message);

public interface IMicrophoneSession : IAsyncDisposable
{
    string DeviceName { get; }
    Task WriteAsync(ReadOnlyMemory<byte> pcm16Le, CancellationToken cancellationToken);
}

public interface IMicrophoneOutput
{
    MicrophoneOutputStatus GetStatus();
    Task<IMicrophoneSession> OpenAsync(int sampleRate, int channels, CancellationToken cancellationToken);
}
