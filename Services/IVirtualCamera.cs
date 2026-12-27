namespace YFRemote.Server.Services;

// Available: der Kameratreiber (OBS Virtual Camera) ist installiert. Active: gerade in Benutzung.
public sealed record VirtualCameraStatus(bool Available, bool Active);

// Bildgroesse und Bildrate, die der Filter den Programmen am PC anbietet.
public sealed record VirtualCameraFormat(int Width, int Height, int Fps)
{
    // Was das Handy in ?height= und ?fps= waehlen darf; aeltere Apps schicken beides nicht.
    internal static VirtualCameraFormat? TryCreate(string? height, string? fps) =>
        ((string.IsNullOrEmpty(height) ? "720" : height) switch
        {
            "540" => 960,
            "720" => 1280,
            "1080" => 1920,
            _ => 0
        },
        (string.IsNullOrEmpty(fps) ? "30" : fps) switch
        {
            "15" => 15,
            "24" => 24,
            "30" => 30,
            "60" => 60,
            _ => 0
        }) is var (width, rate) && width > 0 && rate > 0
            ? new VirtualCameraFormat(width, width * 9 / 16, rate)
            : null;
}

public sealed class CameraUnavailableException(string message) : Exception(message);

public interface IVirtualCameraSession : IDisposable
{
    // orientation, Bit 0-1: so oft im Uhrzeigersinn um 90 Grad drehen, bis das Bild aufrecht steht.
    // Bit 2: danach links und rechts vertauschen.
    // Wirft InvalidDataException bei etwas anderem als einem JPEG.
    void Write(ReadOnlyMemory<byte> jpeg, int orientation);
}

// Das Handybild als Webcam fuer Teams, Discord, OBS usw.; nur Windows.
public interface IVirtualCamera
{
    VirtualCameraStatus GetStatus();

    Task<IVirtualCameraSession> OpenAsync(VirtualCameraFormat format, CancellationToken cancellationToken);
}
