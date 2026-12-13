namespace YFRemote.Server.Services;

public sealed record MicrophoneOutputStatus(bool Available, string? DeviceName, bool Active);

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
