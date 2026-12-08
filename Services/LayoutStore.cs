using System.Security.Cryptography;
using YFRemote.Server.Configuration;

namespace YFRemote.Server.Services;

// Die Button-Profile, die sich die Geraete ueber den PC teilen (layouts.json neben devices.json). Den
// Inhalt prueft und versteht nur der Client; hier zaehlt, dass kein Geraet einen Stand ueberschreibt,
// den es nicht kennt.
public sealed class LayoutStore(PairingStorageOptions options)
{
    private readonly string filePath = Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(options.DevicesFilePath))!,
        "layouts.json");
    private readonly object syncRoot = new();

    public (byte[] Content, string ETag)? Load()
    {
        lock (syncRoot)
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            var content = File.ReadAllBytes(filePath);
            return (content, CreateETag(content));
        }
    }

    // expectedETag: der Stand, auf dem die Aenderung aufbaut; null, wenn noch keiner gespeichert war.
    // Liefert den neuen ETag, oder null, wenn inzwischen ein anderer Stand gilt.
    public string? Save(byte[] content, string? expectedETag)
    {
        lock (syncRoot)
        {
            if (Load()?.ETag != expectedETag)
            {
                return null;
            }

            UserSettingsStore.WriteAtomically(filePath, content);
            return CreateETag(content);
        }
    }

    private static string CreateETag(byte[] content) => $"\"{Convert.ToHexStringLower(SHA256.HashData(content))}\"";
}
