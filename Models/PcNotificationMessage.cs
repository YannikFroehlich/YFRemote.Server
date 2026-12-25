namespace YFRemote.Server.Models;

// Eine neue Windows-Benachrichtigung, an Geraete mit eingeschalteter Weiterleitung ("notifications").
// Id 0: eigener Text aus einem Makro ("notifyDevices"), am PC gibt es dazu nichts zu entfernen.
public sealed record PcNotificationMessage(uint Id, string App, string Title, string Text)
{
    public string Type => "notification";
}
