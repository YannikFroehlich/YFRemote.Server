namespace YFRemote.Server.Models;

// Eine beendete /ws-Verbindung eines Geraets und welche Rechte es dabei benutzt hat.
public sealed record DeviceActivity(
    DateTimeOffset ConnectedAtUtc,
    DateTimeOffset DisconnectedAtUtc,
    DevicePermissions Used);
