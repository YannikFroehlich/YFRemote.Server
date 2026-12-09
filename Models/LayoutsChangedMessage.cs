namespace YFRemote.Server.Models;

// Ein Geraet hat neue Layouts gespeichert: die anderen holen sie sofort statt erst beim naechsten Verbinden.
public sealed record LayoutsChangedMessage
{
    public string Type => "layoutsChanged";
}
