using System.Text.Json;
using System.Text.Json.Nodes;

namespace YFRemote.Server.Configuration;

/// <summary>
/// Einstellungen, die im Infobereich-Menue umgeschaltet werden.
/// </summary>
// Die Datei liegt bewusst neben devices.json in %LOCALAPPDATA%\YFRemote und nicht in der
// appsettings.json der Installation: Velopack ersetzt den "current"-Ordner bei jedem Update,
// ein Eintrag dort waere danach wieder weg.
internal static class UserSettingsStore
{
    private const string EnabledPropertyName = "Enabled";
    private const string NotificationsSectionName = "Notifications";
    private const string WindowSectionName = "Window";
    private const string DeviceFullscreenPropertyName = "DeviceFullscreen";
    private const string UpdatesSectionName = "Updates";
    private const string AutomaticUpdatesPropertyName = "Automatic";
    private const string AttemptedUpdatePropertyName = "Attempted";

    public static string FilePath => GetFilePath(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static void SetHttpsEnabled(bool enabled) => SetHttpsEnabled(FilePath, enabled);

    public static IReadOnlySet<string> GetDisabledNotifications() => GetDisabledNotifications(FilePath);

    public static void SetNotificationEnabled(string name, bool enabled) =>
        SetNotificationEnabled(FilePath, name, enabled);

    // Gespeichert wird jede Art mit true/false; was fehlt, gilt als eingeschaltet - so zeigen neue
    // Benachrichtigungsarten nach einem Update erst einmal etwas an.
    internal static IReadOnlySet<string> GetDisabledNotifications(string filePath)
    {
        if (Read(filePath)[NotificationsSectionName] is not JsonObject section)
        {
            return new HashSet<string>();
        }

        return section
            .Where(entry => entry.Value is JsonValue value && value.TryGetValue(out bool enabled) && !enabled)
            .Select(entry => entry.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    internal static void SetNotificationEnabled(string filePath, string name, bool enabled)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        SetValue(filePath, NotificationsSectionName, name, enabled);
    }

    internal static string GetFilePath(string localApplicationData)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(localApplicationData);
        return Path.Combine(localApplicationData, "YFRemote", "settings.json");
    }

    internal static void SetHttpsEnabled(string filePath, bool enabled) =>
        SetValue(filePath, HttpsOptions.SectionName, EnabledPropertyName, enabled);

    // Geraetefenster beim Verbinden im Vollbild; fehlt der Eintrag, gilt ja.
    public static bool GetDeviceFullscreen() => GetDeviceFullscreen(FilePath);

    public static void SetDeviceFullscreen(bool enabled) => SetDeviceFullscreen(FilePath, enabled);

    internal static bool GetDeviceFullscreen(string filePath) =>
        IsEnabled(filePath, WindowSectionName, DeviceFullscreenPropertyName);

    internal static void SetDeviceFullscreen(string filePath, bool enabled) =>
        SetValue(filePath, WindowSectionName, DeviceFullscreenPropertyName, enabled);

    // Empfangsordner; gelesen wird er mit der uebrigen Konfiguration als FileTransferOptions.
    public static void SetReceiveFolder(string path) => SetReceiveFolder(FilePath, path);

    internal static void SetReceiveFolder(string filePath, string path) =>
        SetValue(filePath, FileTransferOptions.SectionName, nameof(FileTransferOptions.TargetDirectory), path);

    // Gelesen mit der uebrigen Konfiguration als HomeAssistantOptions; null entfernt den Zugang.
    public static void SetHomeAssistant(string? url, string? protectedToken) =>
        SetHomeAssistant(FilePath, url, protectedToken);

    internal static void SetHomeAssistant(string filePath, string? url, string? protectedToken)
    {
        var root = ReadForUpdate(filePath);
        root.Remove(HomeAssistantOptions.SectionName);
        if (url is not null && protectedToken is not null)
        {
            root[HomeAssistantOptions.SectionName] = new JsonObject
            {
                [nameof(HomeAssistantOptions.Url)] = url,
                [nameof(HomeAssistantOptions.ProtectedToken)] = protectedToken
            };
        }

        Write(filePath, root);
    }

    // Updates von selbst installieren; fehlt der Eintrag, gilt ja.
    public static bool GetAutomaticUpdates() => GetAutomaticUpdates(FilePath);

    public static void SetAutomaticUpdates(bool enabled) => SetAutomaticUpdates(FilePath, enabled);

    internal static bool GetAutomaticUpdates(string filePath) =>
        IsEnabled(filePath, UpdatesSectionName, AutomaticUpdatesPropertyName);

    internal static void SetAutomaticUpdates(string filePath, bool enabled) =>
        SetValue(filePath, UpdatesSectionName, AutomaticUpdatesPropertyName, enabled);

    // Die Version, die der Updater zuletzt einspielen sollte.
    public static string? GetAttemptedUpdate() => GetAttemptedUpdate(FilePath);

    public static void SetAttemptedUpdate(string version) => SetAttemptedUpdate(FilePath, version);

    internal static string? GetAttemptedUpdate(string filePath) =>
        ReadValue(filePath, UpdatesSectionName, AttemptedUpdatePropertyName) is { } value && value.TryGetValue(out string? version)
            ? version
            : null;

    internal static void SetAttemptedUpdate(string filePath, string version) =>
        SetValue(filePath, UpdatesSectionName, AttemptedUpdatePropertyName, version);

    private static JsonValue? ReadValue(string filePath, string sectionName, string name) =>
        Read(filePath)[sectionName] is JsonObject section ? section[name] as JsonValue : null;

    private static bool IsEnabled(string filePath, string sectionName, string name) =>
        ReadValue(filePath, sectionName, name) is not { } value || !value.TryGetValue(out bool enabled) || enabled;

    private static void SetValue(string filePath, string sectionName, string name, JsonNode value)
    {
        var root = ReadForUpdate(filePath);

        if (root[sectionName] is not JsonObject section)
        {
            section = [];
            root[sectionName] = section;
        }

        section[name] = value;
        Write(filePath, root);
    }

    private static void Write(string filePath, JsonObject root) =>
        WriteAtomically(filePath, JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions { WriteIndented = true }));

    // Eine halb geschriebene Datei waere ungueltiges JSON und damit ein Startfehler, aus dem
    // heraus sich die Einstellung nicht mehr zuruecknehmen liesse - deshalb erst vollstaendig
    // daneben schreiben und dann ersetzen, wie bei devices.json.
    internal static void WriteAtomically(string filePath, byte[] content)
    {
        var directoryPath = Path.GetDirectoryName(filePath);

        if (!string.IsNullOrEmpty(directoryPath))
        {
            Directory.CreateDirectory(directoryPath);
        }

        var temporaryFilePath = filePath + ".tmp";
        using (var stream = new FileStream(temporaryFilePath, FileMode.Create, FileAccess.Write))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporaryFilePath, filePath, overwrite: true);
    }

    // Andere Eintraege der Datei bleiben erhalten; eine unlesbare Datei wird ersetzt, weil sie
    // den Start ohnehin blockiert.
    // Eine nur gerade gesperrte Datei ist dagegen ein Fehler: leer weitergeschrieben waeren alle
    // anderen Einstellungen weg.
    private static JsonObject ReadForUpdate(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(File.ReadAllText(filePath)) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static JsonObject Read(string filePath)
    {
        try
        {
            return ReadForUpdate(filePath);
        }
        catch (IOException)
        {
            return [];
        }
    }
}
