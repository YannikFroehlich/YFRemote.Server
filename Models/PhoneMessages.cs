namespace YFRemote.Server.Models;

// Akku des Handys aus der Hintergrundverbindung der Android-App ("phoneStatus"), fuer Fenster und Tray.
public sealed record PhoneStatus(int BatteryLevel, bool Charging);

// Am PC weggeklickte Handy-Benachrichtigung: die App entfernt sie dann auch am Handy.
public sealed record DismissPhoneNotificationMessage(string Id)
{
    public string Type => "dismissPhoneNotification";
}

// Am PC getippte Antwort auf die Handy-Benachrichtigung Id; die App bestaetigt mit "phoneReplyResult" und ReplyId.
public sealed record ReplyPhoneNotificationMessage(string Id, string ReplyId, string Text)
{
    public string Type => "replyPhoneNotification";
}
