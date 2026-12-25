using YFRemote.Server.Configuration;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tray;

// Adresse und Token von Home Assistant. Gespeichert wird erst, wenn Home Assistant beides annimmt.
internal sealed class HomeAssistantDialog : Form
{
    private readonly HomeAssistantService service;
    private readonly HomeAssistantOptions options;
    private readonly TextBox urlBox;
    private readonly TextBox tokenBox;
    private readonly Label errorLabel;
    private readonly PillButton saveButton;

    public HomeAssistantDialog(HomeAssistantService service, HomeAssistantOptions options)
    {
        this.service = service;
        this.options = options;
        Text = "Home Assistant verbinden";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Theme.Apply(this);

        urlBox = Box("Adresse", "http://homeassistant.local:8123");
        urlBox.Text = options.Url ?? string.Empty;
        // Einen vorhandenen Token zeigt das Feld nicht an; leer heisst: der alte bleibt.
        tokenBox = Box("Token", options.IsConfigured ? "Unverändert lassen" : "Langlebiger Zugriffstoken");
        tokenBox.UseSystemPasswordChar = true;
        errorLabel = Theme.Hint(string.Empty, 460);
        errorLabel.ForeColor = Theme.Danger;
        errorLabel.Visible = false;
        saveButton = new PillButton("Prüfen und speichern", ButtonKind.Primary, () => _ = SaveAsync());
        var cancelButton = new PillButton("Abbrechen", ButtonKind.Secondary) { DialogResult = DialogResult.Cancel };

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Padding = new Padding(24, 20, 24, 16)
        };
        Theme.AddRows(layout,
            Theme.Title("Home Assistant verbinden"),
            Theme.Hint("Den Token erstellst du in Home Assistant: unten links auf dein Profil, Reiter \"Sicherheit\", "
                + "\"Langlebige Zugriffstoken\". Er bleibt verschlüsselt auf diesem PC.", 460),
            FieldLabel("Adresse"),
            urlBox,
            FieldLabel("Token"),
            tokenBox,
            errorLabel,
            MainWindow.Row(saveButton, cancelButton));
        Controls.Add(layout);
        AcceptButton = saveButton;
        CancelButton = cancelButton;
        Theme.ScaleToDpi(this);
    }

    private static Label FieldLabel(string text) => new()
    {
        AutoSize = true,
        Text = text,
        Font = new Font("Segoe UI Semibold", 9.5F),
        Margin = new Padding(0, 4, 0, 4)
    };

    private static TextBox Box(string name, string placeholder) => new()
    {
        AccessibleName = name,
        Width = 460,
        Font = new Font("Segoe UI", 11F),
        BackColor = Theme.Inset,
        ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle,
        Margin = new Padding(0, 0, 0, 10),
        PlaceholderText = placeholder
    };

    private async Task SaveAsync()
    {
        var url = HomeAssistantOptions.NormalizeUrl(urlBox.Text);
        if (url is null)
        {
            ShowError("Das ist keine gültige Adresse. Beispiel: http://192.168.0.10:8123");
            return;
        }

        var entered = tokenBox.Text.Trim();
        // Der alte Token geht nur an die alte Adresse, nie an eine neu eingetippte.
        var token = entered.Length > 0 ? entered
            : url == HomeAssistantOptions.NormalizeUrl(options.Url) ? options.ResolveToken()
            : null;
        if (token is null)
        {
            ShowError("Bitte den Token eingeben.");
            return;
        }

        saveButton.Enabled = false;
        saveButton.Text = "Prüft...";
        try
        {
            await service.CheckAsync(url, token);
            if (IsDisposed)
            {
                return;
            }

            var protectedToken = HomeAssistantOptions.Protect(token);
            UserSettingsStore.SetHomeAssistant(url, protectedToken);
            options.Url = url;
            options.Token = null;
            options.ProtectedToken = protectedToken;
            DialogResult = DialogResult.OK;
        }
        catch (NotSupportedException exception)
        {
            ShowError(exception.Message switch
            {
                "Home Assistant rejected the access token." => "Home Assistant lehnt den Token ab.",
                "Home Assistant is not reachable." => "Unter dieser Adresse antwortet Home Assistant nicht.",
                _ => "Home Assistant antwortet nicht wie erwartet. Stimmt die Adresse, auch http oder https?"
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowError($"Konnte nicht gespeichert werden: {exception.Message}");
        }
        finally
        {
            if (!IsDisposed)
            {
                saveButton.Enabled = true;
                saveButton.Text = "Prüfen und speichern";
            }
        }
    }

    private void ShowError(string message)
    {
        errorLabel.Text = message;
        errorLabel.Visible = true;
    }
}
