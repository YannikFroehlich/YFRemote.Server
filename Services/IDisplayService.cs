namespace YFRemote.Server.Services;

// Die angeschlossenen Monitore einzeln, wie in den Anzeigeeinstellungen von Windows.
public interface IDisplayService
{
    IReadOnlyList<DisplayMonitor> List();

    // mode: "primary", "extend", "clone" (von cloneOf) oder "off".
    void Set(string id, string mode, string? cloneOf);
}

// State wie mode bei IDisplayService.Set; Breite und Hoehe fehlen bei einem abgeschalteten Monitor.
public sealed record DisplayMonitor(
    string Id,
    string Name,
    int? Width,
    int? Height,
    string State,
    string? CloneOf = null);
