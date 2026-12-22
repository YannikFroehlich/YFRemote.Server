namespace YFRemote.Server.Services;

public sealed record VirtualDisplayMode(int Width, int Height, int MaxRefreshRate);

public sealed record VirtualDisplayRequest(
    int Width,
    int Height,
    int RefreshRate,
    string Position,
    string DeviceId);

public sealed record VirtualDisplayStatus(
    bool DriverInstalled,
    bool Active,
    string? MonitorId,
    int Width,
    int Height,
    int RefreshRate,
    string Position,
    IReadOnlyList<VirtualDisplayMode> SupportedModes,
    bool HighRefreshConfigured = false,
    string? OwnerDeviceId = null);

public sealed class VirtualDisplayUnavailableException(string message) : InvalidOperationException(message);

public interface IVirtualDisplayService : IDisposable
{
    bool IsDriverInstalled { get; }

    bool IsHighRefreshConfigured => false;

    VirtualDisplayStatus GetStatus();

    Task<VirtualDisplayStatus> StartAsync(VirtualDisplayRequest request, CancellationToken cancellationToken);

    Task<VirtualDisplayStatus> ConfigureHighRefreshAsync(CancellationToken cancellationToken) =>
        Task.FromResult(GetStatus());

    // Haelt den Monitor am Leben, ohne ihn zu uebernehmen: er gehoert dem Geraet, das ihn angelegt hat.
    bool Heartbeat(string deviceId);

    void TouchMonitor(string? monitorId);

    void Stop(string? deviceId = null);
}

internal static class VirtualDisplayPositions
{
    public const string Right = "right";
    public const string Left = "left";
    public const string Above = "above";
    public const string Below = "below";

    public static string Normalize(string? value) =>
        value?.Trim().ToLowerInvariant() switch
        {
            Left => Left,
            Above => Above,
            Below => Below,
            _ => Right,
        };
}
