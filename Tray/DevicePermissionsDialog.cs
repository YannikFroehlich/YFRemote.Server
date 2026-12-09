using YFRemote.Server.Models;

namespace YFRemote.Server.Tray;

internal sealed class DevicePermissionsDialog : Form
{
    internal static readonly (DevicePermissions Permission, string Title, string Description)[] Entries =
    [
        (DevicePermissions.Media, "Medien", "Wiedergabe, Lautstärke und Mixer."),
        (DevicePermissions.Input, "Maus und Tastatur", "Auch Controller, Touch und Stift. Damit lässt sich der PC voll bedienen."),
        (DevicePermissions.Screen, "Bildschirm", "Bild und Ton dieses PCs, auch als zweiter Monitor."),
        (DevicePermissions.Files, "Dateien", "Dateien senden und aus dem Empfangsordner laden."),
        (DevicePermissions.Clipboard, "Zwischenablage", "Lesen, schreiben und abgleichen."),
        (DevicePermissions.Notifications, "Benachrichtigungen", "In beide Richtungen."),
        (DevicePermissions.System, "PC und Programme", "Ausschalten, Apps starten, Fenster und Prozesse, Helligkeit, OBS.")
    ];

    private readonly List<(DevicePermissions Permission, ToggleSwitch Switch)> switches = [];

    public DevicePermissionsDialog(PairedDeviceInfo device)
    {
        Text = "Berechtigungen";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Theme.Apply(this);

        var saveButton = new PillButton("Speichern", ButtonKind.Primary) { DialogResult = DialogResult.OK };
        var cancelButton = new PillButton("Abbrechen", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(24, 20, 24, 16)
        };
        foreach (var (permission, title, description) in Entries)
        {
            switches.Add((permission, new ToggleSwitch(title, description) { Checked = device.Permissions.HasFlag(permission) }));
        }

        Theme.AddRows(layout,
        [
            Theme.Title("Berechtigungen"),
            Theme.Hint($"Was \"{device.Name}\" ({DescribeConnection(device)}) an diesem PC darf.", 440),
            .. switches.Select(entry => entry.Switch),
            MainWindow.Row(saveButton, cancelButton)
        ]);
        Controls.Add(layout);
        AcceptButton = saveButton;
        CancelButton = cancelButton;
        Theme.ScaleToDpi(this);
    }

    public DevicePermissions Permissions =>
        switches.Where(entry => entry.Switch.Checked)
            .Aggregate(DevicePermissions.None, (granted, entry) => granted | entry.Permission);

    internal static string DescribeConnection(PairedDeviceInfo device) => device.ViaUsb ? "USB" : "WLAN";

    internal static string Describe(DevicePermissions permissions) => permissions switch
    {
        DevicePermissions.None => "Kein Zugriff",
        DevicePermissions.Media => "Nur Medien",
        DevicePermissions.All => "Vollzugriff",
        _ => $"{Entries.Count(entry => permissions.HasFlag(entry.Permission))} von {Entries.Length} Rechten"
    };
}
