namespace YFRemote.Server.Models;

// Ein "Sag mir Bescheid, wenn ..." eines Geraets (GET/PUT/DELETE /watches). Gilt einmal und nur, solange
// YFRemote laeuft.
public sealed record PcWatch
{
    public Guid Id { get; init; }

    // "process", "download", "cpuTemperature" oder "gpuTemperature".
    public string? Type { get; init; }

    // process: Nummer und Name aus GET /processes.
    public int? ProcessId { get; init; }

    public string? Name { get; init; }

    // download: Kilobit pro Sekunde; Temperaturen: Grad Celsius.
    public int? Limit { get; init; }

    // Der fertige Text der Benachrichtigung in der Sprache des Geraets.
    public string? Text { get; init; }
}
