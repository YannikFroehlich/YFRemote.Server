namespace YFRemote.Server.Models;

// Ein Makro, das der PC selbst startet (automations.json, GET/PUT/DELETE /automations). Die Schritte
// sind eine Kopie des Makros vom Geraet - die Profile dort kennt der PC nur mit Layout-Abgleich.
public sealed record Automation
{
    public Guid Id { get; init; }

    public string? Name { get; init; }

    public bool Enabled { get; init; } = true;

    public AutomationTrigger? Trigger { get; init; }

    public IReadOnlyList<AutomationStep>? Steps { get; init; }
}

public sealed record AutomationTrigger
{
    // "time", "appStarted", "appEnded", "deviceConnected", "deviceDisconnected", "locked" oder "unlocked".
    public string? Type { get; init; }

    // time: Ortszeit "HH:mm" und die Wochentage (0 = Sonntag wie DayOfWeek und Date.getDay()).
    public string? Time { get; init; }

    public IReadOnlyList<int>? Days { get; init; }

    // appStarted/appEnded: Prozessname oder der Name, den die Fensterliste zeigt.
    public string? App { get; init; }

    // deviceConnected/deviceDisconnected: null heisst jedes gekoppelte Geraet.
    public Guid? DeviceId { get; init; }
}

public sealed record AutomationStep
{
    public RemoteActionRequest? Action { get; init; }

    // Wartezeit vor dem Schritt, wie im Client.
    public int DelayMs { get; init; }
}
