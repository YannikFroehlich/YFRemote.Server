#if WINDOWS
using System.Security.Cryptography;
using System.Text;
#endif

namespace YFRemote.Server.Configuration;

// Adresse und langlebiger Zugriffstoken von Home Assistant. Der Token bleibt am PC: weder /health noch
// GET /homeassistant/entities gibt ihn heraus.
public sealed class HomeAssistantOptions
{
    public const string SectionName = "HomeAssistant";

    // Setzbar, damit eine neue Einstellung im YFRemote-Fenster ohne Neustart gilt.
    public string? Url { get; set; }

    // Klartext, nur fuer Linux und Umgebungsvariablen. Das YFRemote-Fenster schreibt ProtectedToken.
    public string? Token { get; set; }

    // Mit DPAPI fuer diesen Windows-Benutzer verschluesselt, Base64.
    public string? ProtectedToken { get; set; }

    public bool IsConfigured => NormalizeUrl(Url) is not null && ResolveToken() is not null;

    // "192.168.0.10:8123" reicht. Ein Pfad wie "/lovelace" aus der Adresszeile faellt weg.
    internal static string? NormalizeUrl(string? input)
    {
        var text = input?.Trim() ?? string.Empty;
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal))
        {
            text = $"http://{text}";
        }

        return Uri.TryCreate(text, UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            && uri.UserInfo.Length == 0
                ? uri.GetLeftPart(UriPartial.Authority)
                : null;
    }

    internal string? ResolveToken()
    {
        if (!string.IsNullOrWhiteSpace(Token))
        {
            return Token.Trim();
        }

#if WINDOWS
        if (string.IsNullOrWhiteSpace(ProtectedToken))
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(ProtectedToken), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            // Von einem anderen PC oder Benutzer kopiert: gilt als nicht eingerichtet.
            return null;
        }
#else
        return null;
#endif
    }

#if WINDOWS
    internal static string Protect(string token) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));
#endif
}
