namespace YFRemote.Server.Services;

// Available: der Kameratreiber (OBS Virtual Camera) ist installiert. Active: gerade in Benutzung.
// Codecs: welche Videoformate dieser PC vom Handy annimmt; JPEG geht immer.
public sealed record VirtualCameraStatus(bool Available, bool Active, IReadOnlyList<string> Codecs);

public enum CameraCodec
{
    Jpeg,
    H264,
    Hevc
}

// Bildgroesse und Bildrate, die der Filter den Programmen am PC anbietet.
public sealed record VirtualCameraFormat(int Width, int Height, int Fps, CameraCodec Codec = CameraCodec.Jpeg)
{
    // Was das Handy in ?height=, ?fps= und ?codec= waehlen darf; aeltere Apps schicken weniger.
    internal static VirtualCameraFormat? TryCreate(string? height, string? fps, string? codec)
    {
        var lines = (string.IsNullOrEmpty(height) ? "720" : height) switch
        {
            "540" => 540,
            "720" => 720,
            "1080" => 1080,
            "1440" => 1440,
            "2160" => 2160,
            "4320" => 4320,
            _ => 0
        };
        var rate = (string.IsNullOrEmpty(fps) ? "30" : fps) switch
        {
            "15" => 15,
            "24" => 24,
            "30" => 30,
            "60" => 60,
            _ => 0
        };
        CameraCodec? format = (string.IsNullOrEmpty(codec) ? "jpeg" : codec) switch
        {
            "jpeg" => CameraCodec.Jpeg,
            "h264" => CameraCodec.H264,
            "hevc" => CameraCodec.Hevc,
            _ => null
        };
        return lines > 0 && rate > 0 && format is { } known
            ? new VirtualCameraFormat(lines * 16 / 9, lines, rate, known)
            : null;
    }
}

// Orientation, Bit 0-1: so oft im Uhrzeigersinn um 90 Grad drehen, bis das Bild aufrecht steht.
// Bit 2: danach links und rechts vertauschen. Helligkeit, Kontrast und Saettigung von -100 bis 100.
public readonly record struct CameraPicture(
    int Orientation, int Brightness = 0, int Contrast = 0, int Saturation = 0, bool KeyFrame = false)
{
    private const int AdjustedFlag = 8;
    private const int KeyFrameFlag = 16;

    // Kopf jeder Nachricht: ein Byte Lage und Flags, bei AdjustedFlag drei weitere mit den Reglern.
    internal static CameraPicture Read(ReadOnlyMemory<byte> message, out ReadOnlyMemory<byte> data)
    {
        var header = message.Span;
        var adjusted = (header[0] & AdjustedFlag) != 0 && header.Length > 4;
        data = message[(adjusted ? 4 : 1)..];
        var picture = new CameraPicture(header[0] & 7, KeyFrame: (header[0] & KeyFrameFlag) != 0);
        return adjusted
            ? picture with { Brightness = Level(header[1]), Contrast = Level(header[2]), Saturation = Level(header[3]) }
            : picture;
    }

    private static int Level(byte value) => Math.Clamp((int)(sbyte)value, -100, 100);
}

public sealed class CameraUnavailableException(string message) : Exception(message);

public interface IVirtualCameraSession : IDisposable
{
    // show ist false, wenn schon ein neueres Bild wartet: ein Video muss trotzdem jedes Bild dekodieren.
    // Wirft InvalidDataException bei etwas anderem als dem vereinbarten Format.
    void Write(ReadOnlyMemory<byte> data, CameraPicture picture, bool show);
}

// Das Handybild als Webcam fuer Teams, Discord, OBS usw.; nur Windows.
public interface IVirtualCamera
{
    VirtualCameraStatus GetStatus();

    Task<IVirtualCameraSession> OpenAsync(VirtualCameraFormat format, CancellationToken cancellationToken);
}
