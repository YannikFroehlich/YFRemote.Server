namespace YFRemote.Server.Models;

// Was ein gekoppeltes Geraet am PC darf, im YFRemote-Fenster pro Geraet einstellbar. Die Werte stehen
// in devices.json und duerfen sich nicht mehr aendern.
[Flags]
public enum DevicePermissions
{
    None = 0,
    Media = 1,
    Input = 2,
    Screen = 4,
    Files = 8,
    Clipboard = 16,
    Notifications = 32,
    System = 64,
    All = Media | Input | Screen | Files | Clipboard | Notifications | System
}
