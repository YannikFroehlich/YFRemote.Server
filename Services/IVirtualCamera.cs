namespace YFRemote.Server.Services;

// Available: der Kameratreiber (OBS Virtual Camera) ist installiert. Active: gerade in Benutzung.
public sealed record VirtualCameraStatus(bool Available, bool Active);

public sealed class CameraUnavailableException(string message) : Exception(message);

public interface IVirtualCameraSession : IDisposable
{
    // quarterTurns: so oft im Uhrzeigersinn um 90 Grad drehen, bis das Bild aufrecht steht.
    // Wirft InvalidDataException bei etwas anderem als einem JPEG.
    void Write(ReadOnlyMemory<byte> jpeg, int quarterTurns);
}

// Das Handybild als Webcam fuer Teams, Discord, OBS usw.; nur Windows.
public interface IVirtualCamera
{
    VirtualCameraStatus GetStatus();

    Task<IVirtualCameraSession> OpenAsync(CancellationToken cancellationToken);
}
