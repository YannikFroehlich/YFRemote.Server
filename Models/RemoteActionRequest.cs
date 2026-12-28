namespace YFRemote.Server.Models;

public sealed record RemoteActionRequest
{
    public string? RequestId { get; init; }

    public string? Type { get; init; }

    public IReadOnlyList<string>? Keys { get; init; }

    public string? Text { get; init; }

    // phoneNotification: Titel der Benachrichtigung, App-Name in Name, Inhalt in Text, Kennung in Id, App-Icon (Base64-PNG) in Icon.
    public string? Title { get; init; }

    public string? Icon { get; init; }

    // phoneNotification: das Handy kann eine Antwort an die App weitergeben.
    public bool? CanReply { get; init; }

    // phoneReplyResult: die Antwort mit der Kennung Id ging an die App.
    public bool? Sent { get; init; }

    // phoneStatus: Akkustand des Handys in Prozent und ob es laedt.
    public int? BatteryLevel { get; init; }

    public bool? Charging { get; init; }

    public int? DeltaX { get; init; }

    public int? DeltaY { get; init; }

    public string? Button { get; init; }

    public int? Delta { get; init; }

    public GamepadState? Gamepad { get; init; }

    public bool? Enabled { get; init; }

    // clipboardSync: auch melden, was seit der letzten Verbindung dieses Geraets kopiert wurde.
    public bool? CatchUp { get; init; }

    public int? Volume { get; init; }

    public int? Minutes { get; init; }

    public string? Parameter { get; init; }

    public double? Value { get; init; }

    public double? Position { get; init; }

    public string? Id { get; init; }

    public string? Name { get; init; }

    public bool? Muted { get; init; }

    public string? Url { get; init; }

    public double? X { get; init; }

    public double? Y { get; init; }

    // screenClick: der Monitor aus GET /screen/monitors, ohne Angabe der Hauptbildschirm. monitorMode: der
    // Monitor aus GET /monitors, dessen Bild der andere zeigen soll.
    public string? Monitor { get; init; }

    // touch: alle Finger, die gerade das Bild beruehren; eine leere Liste hebt alle ab.
    public IReadOnlyList<TouchPoint>? Points { get; init; }

    // pen: der Stift ueber oder auf dem Bild; null nimmt ihn aus der Reichweite.
    public PenState? Pen { get; init; }

    // pen (gebuendelt): Zwischenpunkte eines schnellen Strichs (getCoalescedEvents) in einer Nachricht.
    public IReadOnlyList<PenState>? PenPoints { get; init; }

    // shutdownTimer: was bei Ablauf passiert ("shutdown", "sleep", "displayOff"), ohne Angabe "shutdown".
    public string? Power { get; init; }

    // monitorMode: "primary", "extend", "clone" oder "off" (IDisplayService).
    // powerMode: "efficiency", "balanced" oder "performance" (Windows-Energiemodus).
    public string? Mode { get; init; }
}
