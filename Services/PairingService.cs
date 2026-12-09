using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

public sealed class PairingService
{
    private const int PinLength = 6;
    private const int MaxFailedAttempts = 5;
    private const int MaxDeviceNameLength = 60;
    internal const int MaxWaitingUsbDevices = 5;
    private const string DefaultDeviceName = "Unbekanntes Gerät";

    private readonly ILogger<PairingService> logger;
    private readonly PairingStorageOptions options;
    private readonly TimeProvider timeProvider;
    private readonly WebSocketConnectionRegistry? connections;
    private readonly string devicesFilePath;
    private readonly string backupFilePath;
    private readonly string lockoutsFilePath;
    private readonly object syncRoot = new();
    private readonly List<PairedDeviceRecord> devices;
    private readonly Dictionary<string, FailedAttemptState> failedAttemptsByIp;

    private (string Pin, DateTimeOffset ExpiresAtUtc) pinState;
    private DateTimeOffset nextLastSeenPersistenceUtc;
    private bool primaryFileIsValid;

    // Ein per USB gekoppeltes Geraet wartet auf Rechte; kommt ausserhalb der Sperre.
    public event Action<string>? UsbDeviceWaiting;

    public PairingService(
        ILogger<PairingService> logger,
        PairingStorageOptions options,
        TimeProvider timeProvider,
        WebSocketConnectionRegistry? connections = null)
    {
        options.Validate();

        this.logger = logger;
        this.options = options;
        this.timeProvider = timeProvider;
        this.connections = connections;
        devicesFilePath = Path.GetFullPath(options.DevicesFilePath);
        backupFilePath = $"{devicesFilePath}.bak";
        lockoutsFilePath = Path.Combine(
            Path.GetDirectoryName(devicesFilePath) ?? ".",
            "pairing-lockouts.json");
        devices = LoadDevices(out primaryFileIsValid);
        failedAttemptsByIp = LoadFailedAttempts();

        var now = UtcNow;
        RemoveExpiredDevices(now);
        connections?.KeepActivityOf(devices.Select(device => device.Id));
        pinState = GenerateNewPin(now);
        nextLastSeenPersistenceUtc = now.Add(options.LastSeenPersistenceInterval);
    }

    public (string Pin, DateTimeOffset ExpiresAtUtc) GetCurrentPin()
    {
        lock (syncRoot)
        {
            EnsurePinValid();
            return pinState;
        }
    }

    public (string Pin, DateTimeOffset ExpiresAtUtc) RegeneratePin()
    {
        lock (syncRoot)
        {
            pinState = GenerateNewPin(UtcNow);
            return pinState;
        }
    }

    public PairResponse TryPair(PairRequest? request, string clientIp)
    {
        var pin = request?.Pin?.Trim();

        if (string.IsNullOrEmpty(pin) || pin.Length != PinLength || !pin.All(char.IsAsciiDigit))
        {
            return PairResponse.Fail("PIN muss aus 6 Ziffern bestehen.");
        }

        lock (syncRoot)
        {
            var now = UtcNow;
            if (TryGetLockout(clientIp, now, out var lockedUntilUtc))
            {
                var secondsRemaining =
                    Math.Max(1, (int)Math.Ceiling((lockedUntilUtc - now).TotalSeconds));
                return PairResponse.Fail($"Zu viele Fehlversuche. Erneut versuchen in {secondsRemaining}s.");
            }

            EnsurePinValid(now);

            if (!string.Equals(pin, pinState.Pin, StringComparison.Ordinal))
            {
                RegisterFailedAttempt(clientIp, now);
                return PairResponse.Fail("PIN ungültig.");
            }

            failedAttemptsByIp.Remove(clientIp);
            TryPersistFailedAttempts();

            var token = GenerateDeviceToken();
            var deviceName = NormalizeDeviceName(request!.DeviceName);
            var device = new PairedDeviceRecord(
                Guid.NewGuid(),
                deviceName,
                HashToken(token),
                now,
                now);

            devices.Add(device);
            if (!TryPersistDevices())
            {
                devices.Remove(device);
                return PairResponse.Fail(
                    "Kopplung konnte nicht dauerhaft gespeichert werden. Bitte erneut versuchen.");
            }

            // Eine erfolgreich verwendete PIN darf kein weiteres Gerät koppeln. Eine neue
            // PIN wird erst erzeugt, nachdem der neue Geräteeintrag sicher gespeichert ist.
            pinState = GenerateNewPin(now);
            nextLastSeenPersistenceUtc = now.Add(options.LastSeenPersistenceInterval);

            logger.LogInformation("Device paired: {DeviceName} from {ClientIp}", deviceName, clientIp);

            return PairResponse.Ok(token);
        }
    }

    // Kopplung ohne PIN fuer ein physisch per USB (ADB-Tunnel auf 127.0.0.1:15050) verbundenes Geraet.
    // Die laufende WLAN-PIN bleibt davon unberuehrt. Jede App auf dem Handy erreicht den Tunnel, deshalb
    // hat das Geraet erst dann Zugriff, wenn ihm jemand am PC Rechte gibt.
    public PairResponse PairViaUsb(string? rawDeviceName, string clientIp)
    {
        var deviceName = NormalizeDeviceName(rawDeviceName);
        var response = AddUsbDevice(deviceName, clientIp);
        if (response.Success)
        {
            UsbDeviceWaiting?.Invoke(deviceName);
        }

        return response;
    }

    private PairResponse AddUsbDevice(string deviceName, string clientIp)
    {
        lock (syncRoot)
        {
            // Sonst koennte eine App die Geraeteliste beliebig fuellen.
            if (devices.Count(device => device.ViaUsb && device.Access == DevicePermissions.None) >= MaxWaitingUsbDevices)
            {
                return PairResponse.Fail("Es warten bereits zu viele USB-Geräte auf Freigabe am PC.");
            }

            var now = UtcNow;
            var token = GenerateDeviceToken();
            var device = new PairedDeviceRecord(
                Guid.NewGuid(),
                deviceName,
                HashToken(token),
                now,
                now,
                ViaUsb: true).WithAccess(DevicePermissions.None);

            devices.Add(device);
            if (!TryPersistDevices())
            {
                devices.Remove(device);
                return PairResponse.Fail(
                    "Kopplung konnte nicht dauerhaft gespeichert werden. Bitte erneut versuchen.");
            }

            nextLastSeenPersistenceUtc = now.Add(options.LastSeenPersistenceInterval);
            logger.LogInformation("Device paired via USB: {DeviceName} from {ClientIp}", deviceName, clientIp);

            return PairResponse.Ok(token);
        }
    }

    public bool IsValidToken(string? token)
    {
        return TryValidateToken(token, out _);
    }

    public bool TryValidateToken(string? token, out Guid deviceId) =>
        TryValidateToken(token, out deviceId, out _);

    public bool TryValidateToken(string? token, out Guid deviceId, out DevicePermissions permissions)
    {
        deviceId = default;
        permissions = DevicePermissions.None;

        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        var tokenHash = HashToken(token);

        lock (syncRoot)
        {
            var now = UtcNow;
            RemoveExpiredDevices(now);
            var index = devices.FindIndex(device => device.TokenHash == tokenHash);
            if (index < 0)
            {
                return false;
            }

            deviceId = devices[index].Id;
            permissions = devices[index].Access;
            MarkSeen(index, now);
            return true;
        }
    }

    // Beim Trennen einer /ws-Verbindung: die Ablaufzeit zaehlt ab dem Ende der Verbindung, nicht ab
    // ihrem Aufbau, sonst liefe ein Geraet nach langer Verbindung direkt danach ab.
    public void MarkSeen(Guid deviceId)
    {
        lock (syncRoot)
        {
            var index = devices.FindIndex(device => device.Id == deviceId);
            if (index >= 0)
            {
                MarkSeen(index, UtcNow);
            }
        }
    }

    // Ueber welchen Weg das Geraet zuletzt kam; aeltere Eintraege wissen das noch nicht.
    public void SetConnectionType(Guid deviceId, bool viaUsb)
    {
        lock (syncRoot)
        {
            var index = devices.FindIndex(device => device.Id == deviceId);
            if (index >= 0 && devices[index].ViaUsb != viaUsb)
            {
                devices[index] = devices[index] with { ViaUsb = viaUsb };
                TryPersistDevices();
            }
        }
    }

    private void MarkSeen(int index, DateTimeOffset now)
    {
        devices[index] = devices[index] with { LastSeenUtc = now };
        if (now >= nextLastSeenPersistenceUtc)
        {
            TryPersistDevices();
            nextLastSeenPersistenceUtc = now.Add(options.LastSeenPersistenceInterval);
        }
    }

    // Fuer Tray-Meldungen und Logs; ein inzwischen entferntes Geraet heisst wie ein namenloses.
    public string GetDeviceName(Guid deviceId) =>
        GetPairedDevices().FirstOrDefault(device => device.Id == deviceId)?.Name ?? DefaultDeviceName;

    public IReadOnlyList<PairedDeviceInfo> GetPairedDevices()
    {
        lock (syncRoot)
        {
            RemoveExpiredDevices(UtcNow);
            return devices
                .Select(device => new PairedDeviceInfo(
                    device.Id,
                    device.Name,
                    device.PairedAtUtc,
                    device.LastSeenUtc,
                    device.Access,
                    device.ViaUsb))
                .ToList();
        }
    }

    // false, wenn das Geraet fehlt oder nicht gespeichert werden konnte (dann bleibt das alte Recht).
    public bool SetPermissions(Guid deviceId, DevicePermissions permissions)
    {
        lock (syncRoot)
        {
            var index = devices.FindIndex(device => device.Id == deviceId);
            if (index < 0)
            {
                return false;
            }

            var previous = devices[index];
            devices[index] = previous.WithAccess(permissions);
            if (!TryPersistDevices())
            {
                devices[index] = previous;
                return false;
            }

            logger.LogInformation(
                "Device {DeviceName} ({DeviceId}) permissions set to {Permissions}.",
                previous.Name,
                previous.Id,
                permissions);
            return true;
        }
    }

    public bool RemoveDevice(Guid deviceId)
    {
        lock (syncRoot)
        {
            var index = devices.FindIndex(device => device.Id == deviceId);
            return RemoveDeviceAt(index) == PairingRemovalResult.Removed;
        }
    }

    public PairingRemovalResult RemoveDeviceByToken(string? token, out Guid deviceId)
    {
        deviceId = default;

        if (string.IsNullOrEmpty(token))
        {
            return PairingRemovalResult.NotFound;
        }

        var tokenHash = HashToken(token);

        lock (syncRoot)
        {
            var index = devices.FindIndex(device => device.TokenHash == tokenHash);
            if (index >= 0)
            {
                deviceId = devices[index].Id;
            }

            return RemoveDeviceAt(index);
        }
    }

    private PairingRemovalResult RemoveDeviceAt(int index)
    {
        if (index < 0)
        {
            return PairingRemovalResult.NotFound;
        }

        var removedDevice = devices[index];
        devices.RemoveAt(index);

        if (!TryPersistDevices())
        {
            devices.Insert(index, removedDevice);
            return PairingRemovalResult.PersistenceFailed;
        }

        // Neue PIN, damit sich ein gerade entferntes Gerät nicht mit der noch angezeigten alten
        // PIN sofort wieder koppeln kann - daher auch nie zufällig dieselbe PIN.
        var now = UtcNow;
        var previousPin = pinState.Pin;
        do
        {
            pinState = GenerateNewPin(now);
        }
        while (pinState.Pin == previousPin);

        nextLastSeenPersistenceUtc = now.Add(options.LastSeenPersistenceInterval);
        logger.LogInformation("Device unpaired: {DeviceName} ({DeviceId})", removedDevice.Name, removedDevice.Id);
        return PairingRemovalResult.Removed;
    }

    // Ein abgelaufenes Geraet gilt sofort nicht mehr, auch wenn das Speichern scheitert - die Datei
    // holt es beim naechsten Schreiben nach, und beim Start wird erneut aussortiert.
    // Ein gerade verbundenes Geraet laeuft nie ab, auch wenn LastSeen vom Verbindungsaufbau vor
    // Monaten stammt; beim Trennen setzt MarkSeen die Zeit neu.
    private void RemoveExpiredDevices(DateTimeOffset now)
    {
        if (options.DeviceExpiry == TimeSpan.Zero)
        {
            return;
        }

        var expired = devices
            .Where(device => now - device.LastSeenUtc >= options.DeviceExpiry)
            .Where(device => connections?.IsConnected(device.Id) != true)
            .ToList();
        if (expired.Count == 0)
        {
            return;
        }

        devices.RemoveAll(expired.Contains);
        foreach (var device in expired)
        {
            logger.LogInformation(
                "Device expired after {Days} days without connection: {DeviceName} ({DeviceId})",
                (int)options.DeviceExpiry.TotalDays,
                device.Name,
                device.Id);
        }

        TryPersistDevices();
    }

    private DateTimeOffset UtcNow => timeProvider.GetUtcNow();

    private void EnsurePinValid()
    {
        EnsurePinValid(UtcNow);
    }

    private void EnsurePinValid(DateTimeOffset now)
    {
        if (now >= pinState.ExpiresAtUtc)
        {
            pinState = GenerateNewPin(now);
        }
    }

    private bool TryGetLockout(
        string clientIp,
        DateTimeOffset now,
        out DateTimeOffset lockedUntilUtc)
    {
        if (failedAttemptsByIp.TryGetValue(clientIp, out var state)
            && state.Count >= MaxFailedAttempts
            && now < state.LockedUntilUtc)
        {
            lockedUntilUtc = state.LockedUntilUtc;
            return true;
        }

        lockedUntilUtc = default;
        return false;
    }

    private void RegisterFailedAttempt(string clientIp, DateTimeOffset now)
    {
        // Hierher kommt ein gesperrtes Geraet erst nach Ablauf der Sperre. Dann zaehlt es wieder von vorn,
        // sonst sperrte jeder einzelne Tippfehler sofort erneut.
        var previousCount = failedAttemptsByIp.TryGetValue(clientIp, out var state)
            && state.Count < MaxFailedAttempts
                ? state.Count
                : 0;
        var newCount = previousCount + 1;
        var lockedUntilUtc = newCount >= MaxFailedAttempts
            ? now.Add(options.LockoutDuration)
            : DateTimeOffset.MinValue;

        failedAttemptsByIp[clientIp] = new FailedAttemptState(newCount, lockedUntilUtc);
        TryPersistFailedAttempts();
    }

    private (string Pin, DateTimeOffset ExpiresAtUtc) GenerateNewPin(DateTimeOffset now)
    {
        var pin = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
        return (pin, now.Add(options.PinLifetime));
    }

    private static string GenerateDeviceToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }

    private static string HashToken(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToBase64String(hash);
    }

    private static string NormalizeDeviceName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return DefaultDeviceName;
        }

        return trimmed.Length > MaxDeviceNameLength ? trimmed[..MaxDeviceNameLength] : trimmed;
    }

    private List<PairedDeviceRecord> LoadDevices(out bool loadedFromPrimaryFile)
    {
        if (TryLoadDevicesFile(devicesFilePath, out var storedDevices))
        {
            loadedFromPrimaryFile = true;
            return storedDevices;
        }

        if (TryLoadDevicesFile(backupFilePath, out var backupDevices))
        {
            loadedFromPrimaryFile = false;
            logger.LogWarning(
                "Recovered paired devices from backup file {BackupFilePath}.",
                backupFilePath);
            return backupDevices;
        }

        loadedFromPrimaryFile = false;
        return [];
    }

    private bool TryLoadDevicesFile(string path, out List<PairedDeviceRecord> storedDevices)
    {
        storedDevices = [];
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            var file = JsonSerializer.Deserialize<DevicesFile>(json)
                ?? throw new JsonException("Pairing devices file is empty.");

            storedDevices = file.Devices ?? [];
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load pairing devices file {DevicesFilePath}.", path);
            return false;
        }
    }

    private Dictionary<string, FailedAttemptState> LoadFailedAttempts()
    {
        if (!File.Exists(lockoutsFilePath))
        {
            return new Dictionary<string, FailedAttemptState>();
        }

        try
        {
            var json = File.ReadAllText(lockoutsFilePath);
            var file = JsonSerializer.Deserialize<LockoutsFile>(json)
                ?? throw new JsonException("Pairing lockouts file is empty.");

            return file.Attempts is null
                ? new Dictionary<string, FailedAttemptState>()
                : new Dictionary<string, FailedAttemptState>(file.Attempts);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load pairing lockouts file {LockoutsFilePath}.", lockoutsFilePath);
            return new Dictionary<string, FailedAttemptState>();
        }
    }

    // Verlorene Lockout-Daten sind unkritisch (sie stellen sich nach LockoutDuration von selbst
    // wieder her), daher genügt ein Best-Effort-Schreibvorgang ohne Rollback der aufrufenden
    // Operation.
    private void TryPersistFailedAttempts()
    {
        try
        {
            var directory = Path.GetDirectoryName(lockoutsFilePath)
                ?? throw new InvalidOperationException("Pairing lockouts file must have a parent directory.");
            Directory.CreateDirectory(directory);

            var json = JsonSerializer.Serialize(
                new LockoutsFile(failedAttemptsByIp),
                new JsonSerializerOptions { WriteIndented = true });
            var temporaryFilePath = Path.Combine(
                directory,
                $".{Path.GetFileName(lockoutsFilePath)}.{Guid.NewGuid():N}.tmp");

            File.WriteAllText(temporaryFilePath, json);
            File.Move(temporaryFilePath, lockoutsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to persist pairing lockouts file {LockoutsFilePath}.", lockoutsFilePath);
        }
    }

    private bool TryPersistDevices()
    {
        try
        {
            PersistDevicesAtomically();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to persist pairing devices file {DevicesFilePath}.", devicesFilePath);
            return false;
        }
    }

    private void PersistDevicesAtomically()
    {
        var directory = Path.GetDirectoryName(devicesFilePath)
            ?? throw new InvalidOperationException("Pairing devices file must have a parent directory.");
        Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(
            new DevicesFile(devices),
            new JsonSerializerOptions { WriteIndented = true });
        var temporaryFilePath = Path.Combine(
            directory,
            $".{Path.GetFileName(devicesFilePath)}.{Guid.NewGuid():N}.tmp");
        var replacementBackupPath = Path.Combine(
            directory,
            $".{Path.GetFileName(backupFilePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            WriteAllTextDurably(temporaryFilePath, json);

            if (File.Exists(devicesFilePath))
            {
                File.Replace(
                    temporaryFilePath,
                    devicesFilePath,
                    replacementBackupPath,
                    ignoreMetadataErrors: true);

                if (primaryFileIsValid)
                {
                    TryPromoteBackupFile(replacementBackupPath);
                }
            }
            else
            {
                File.Move(temporaryFilePath, devicesFilePath);
            }

            primaryFileIsValid = true;
        }
        finally
        {
            TryDeleteTemporaryFile(temporaryFilePath);
            TryDeleteTemporaryFile(replacementBackupPath);
        }
    }

    private void TryPromoteBackupFile(string replacementBackupPath)
    {
        try
        {
            if (File.Exists(backupFilePath))
            {
                File.Replace(
                    replacementBackupPath,
                    backupFilePath,
                    destinationBackupFileName: null,
                    ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(replacementBackupPath, backupFilePath);
            }
        }
        catch (Exception ex)
        {
            // Die neue Hauptdatei ist zu diesem Zeitpunkt bereits atomar gespeichert. Ein
            // älteres, aber valides Backup ist besser als ein fehlgeschlagenes Pairing.
            logger.LogWarning(ex, "Failed to refresh pairing backup file {BackupFilePath}.", backupFilePath);
        }
    }

    private static void WriteAllTextDurably(string path, string contents)
    {
        using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.WriteThrough);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        writer.Write(contents);
        writer.Flush();
        stream.Flush(flushToDisk: true);
    }

    private void TryDeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to clean up temporary pairing file {TemporaryFilePath}.", path);
        }
    }

    private sealed record PairedDeviceRecord(
        Guid Id,
        string Name,
        string TokenHash,
        DateTimeOffset PairedAtUtc,
        DateTimeOffset LastSeenUtc,
        bool MediaOnly = false,
        DevicePermissions? Permissions = null,
        bool ViaUsb = false)
    {
        [JsonIgnore]
        public DevicePermissions Access =>
            Permissions & DevicePermissions.All ?? (MediaOnly ? DevicePermissions.Media : DevicePermissions.All);

        // Vollzugriff bleibt ohne Liste, damit er auch spaeter hinzukommende Rechte umfasst. MediaOnly wird
        // mitgeschrieben: eine aeltere Version kennt die Liste nicht und gaebe dem Geraet sonst alles.
        public PairedDeviceRecord WithAccess(DevicePermissions permissions) =>
            permissions == DevicePermissions.All
                ? this with { MediaOnly = false, Permissions = null }
                : this with { MediaOnly = true, Permissions = permissions };
    }

    private sealed record FailedAttemptState(int Count, DateTimeOffset LockedUntilUtc);

    private sealed record DevicesFile(List<PairedDeviceRecord>? Devices);

    private sealed record LockoutsFile(Dictionary<string, FailedAttemptState>? Attempts);
}

public enum PairingRemovalResult
{
    Removed,
    NotFound,
    PersistenceFailed
}
