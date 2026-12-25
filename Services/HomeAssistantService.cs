using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YFRemote.Server.Configuration;

namespace YFRemote.Server.Services;

public sealed record HomeAssistantEntity(string Id, string Name);

// Schaltet Geraete ueber die REST-API von Home Assistant. Bewusst nur an, aus, umschalten und Helligkeit fuer
// die Bereiche unten, kein freier Dienstaufruf: sonst koennte ein gekoppeltes Geraet Schloesser oeffnen, die
// Alarmanlage abschalten oder Home Assistant beenden.
public sealed partial class HomeAssistantService(HomeAssistantOptions options, HttpMessageHandler? handler = null) : IDisposable
{
    private const int MaxEntityIdLength = 255;

    private static readonly HashSet<string> Domains =
        ["light", "switch", "scene", "script", "input_boolean", "fan", "media_player", "group"];

    private readonly HttpClient http = new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        // Die Adresse kann sich aendern (DHCP), solange YFRemote laeuft.
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        // Die Aktionen eines Geraets laufen nacheinander, so lange stuende auch seine Maus.
        Timeout = TimeSpan.FromSeconds(4)
    };

    public bool IsConfigured => options.IsConfigured;

    internal static bool IsSupportedEntity(string? id) =>
        id is { Length: <= MaxEntityIdLength } && EntityIdPattern().IsMatch(id) && Domains.Contains(DomainOf(id));

    // on: true an, false aus, null umschalten. brightness (1-100 %) schaltet ein Licht damit ein.
    public async Task SwitchAsync(string entityId, bool? on, int? brightness)
    {
        var domain = DomainOf(entityId);
        var data = new JsonObject { ["entity_id"] = entityId };
        string service;
        if (brightness is { } percent)
        {
            service = "light/turn_on";
            data["brightness_pct"] = percent;
        }
        else if (domain is "scene" or "script")
        {
            // Beide werden gestartet; Aus oder Umschalten kennen Szenen nicht.
            service = $"{domain}/turn_on";
        }
        else
        {
            service = on switch
            {
                true => "homeassistant/turn_on",
                false => "homeassistant/turn_off",
                null => "homeassistant/toggle"
            };
        }

        using var response = await SendAsync(options.Url, options.ResolveToken(), HttpMethod.Post, $"/api/services/{service}", data);
    }

    // Fuer die Vorschlaege im Button-Editor.
    public async Task<IReadOnlyList<HomeAssistantEntity>> ListAsync()
    {
        using var response = await SendAsync(options.Url, options.ResolveToken(), HttpMethod.Get, "/api/states");
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync();
            using var states = await JsonDocument.ParseAsync(body);
            return [.. states.RootElement.EnumerateArray()
                .Select(state => (Id: state.GetProperty("entity_id").GetString(), State: state))
                .Where(entry => IsSupportedEntity(entry.Id))
                .Select(entry => new HomeAssistantEntity(
                    entry.Id!,
                    entry.State.TryGetProperty("attributes", out var attributes)
                        && attributes.ValueKind == JsonValueKind.Object
                        && attributes.TryGetProperty("friendly_name", out var name)
                        && name.ValueKind == JsonValueKind.String
                        && name.GetString() is { Length: > 0 } text
                            ? text
                            : entry.Id!))
                .OrderBy(entity => entity.Name, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or KeyNotFoundException
            or HttpRequestException or IOException)
        {
            throw new NotSupportedException("Home Assistant sent an unexpected answer.", exception);
        }
    }

    // Prueft Adresse und Token, bevor das YFRemote-Fenster sie speichert.
    public async Task CheckAsync(string url, string token)
    {
        using var response = await SendAsync(url, token, HttpMethod.Get, "/api/");
    }

    public void Dispose() => http.Dispose();

    // Fehler als NotSupportedException: deren Text zeigt der Client an, wie bei OBS.
    private async Task<HttpResponseMessage> SendAsync(
        string? url, string? token, HttpMethod method, string path, JsonObject? data = null)
    {
        if (HomeAssistantOptions.NormalizeUrl(url) is not { } baseUrl || string.IsNullOrWhiteSpace(token))
        {
            throw new NotSupportedException("Home Assistant is not set up on the PC.");
        }

        using var request = new HttpRequestMessage(method, baseUrl + path);
        if (!AuthenticationHeaderValue.TryParse($"Bearer {token}", out var authorization))
        {
            throw new NotSupportedException("Home Assistant rejected the access token.");
        }

        request.Headers.Authorization = authorization;
        if (data is not null)
        {
            request.Content = JsonContent.Create(data);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw new NotSupportedException("Home Assistant is not reachable.", exception);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        var status = response.StatusCode;
        response.Dispose();
        throw new NotSupportedException(status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? "Home Assistant rejected the access token."
            : $"Home Assistant answered with error {(int)status}.");
    }

    private static string DomainOf(string entityId) => entityId[..entityId.IndexOf('.')];

    [GeneratedRegex(@"\A[a-z_]+\.[a-z0-9_]+\z")]
    private static partial Regex EntityIdPattern();
}
