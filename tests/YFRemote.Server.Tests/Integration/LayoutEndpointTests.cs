using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.Integration;

[TestClass]
public sealed class LayoutEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private string testDirectory = null!;
    private WebApplication app = null!;
    private HttpClient httpClient = null!;
    private string baseUrl = null!;

    [TestInitialize]
    public async Task InitializeAsync()
    {
        testDirectory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        var port = GetFreeTcpPort();
        baseUrl = $"http://127.0.0.1:{port}";
        app = Program.BuildApplication(
            [
                "Server:Host=127.0.0.1",
                $"Server:Port={port}",
                $"PairingStorage:DevicesFilePath={Path.Combine(testDirectory, "devices.json")}",
                $"Diagnostics:LogDirectory={Path.Combine(testDirectory, "Logs")}",
                $"UserSettings:FilePath={Path.Combine(testDirectory, "settings.json")}",
                $"FileTransfer:TargetDirectory={Path.Combine(testDirectory, "Empfangen")}"
            ],
            services => services.AddSingleton<IClipboardService>(new FakeClipboardService()));
        await app.StartAsync();
        httpClient = new HttpClient { BaseAddress = new Uri(baseUrl) };
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        httpClient.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();

        if (Directory.Exists(testDirectory))
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [TestMethod]
    public async Task Layouts_AreStoredAndOnlyReplacedFromTheCurrentState()
    {
        var token = await PairAndGetTokenAsync();
        Assert.AreEqual(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Get, token)).StatusCode);

        var first = await SendAsync(HttpMethod.Put, token, """{"a":1}""");
        Assert.AreEqual(HttpStatusCode.NoContent, first.StatusCode);
        var firstTag = first.Headers.ETag!.ToString();

        var stored = await SendAsync(HttpMethod.Get, token);
        Assert.AreEqual("""{"a":1}""", await stored.Content.ReadAsStringAsync());
        Assert.AreEqual(firstTag, stored.Headers.ETag!.ToString());

        Assert.AreEqual(
            HttpStatusCode.PreconditionFailed,
            (await SendAsync(HttpMethod.Put, token, """{"a":2}""")).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.NoContent,
            (await SendAsync(HttpMethod.Put, token, """{"a":3}""", firstTag)).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.PreconditionFailed,
            (await SendAsync(HttpMethod.Put, token, """{"a":4}""", firstTag)).StatusCode);
        Assert.AreEqual(
            """{"a":3}""",
            await (await SendAsync(HttpMethod.Get, token)).Content.ReadAsStringAsync());
    }

    [TestMethod]
    public async Task Layouts_NeedFullAccess()
    {
        var token = await PairAndGetTokenAsync();
        var pairing = app.Services.GetRequiredService<PairingService>();
        Assert.IsTrue(pairing.SetPermissions(
            pairing.GetPairedDevices()[0].Id,
            DevicePermissions.All & ~DevicePermissions.System));

        Assert.AreEqual(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, token)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, token, "{}")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, "falsch")).StatusCode);
    }

    [TestMethod]
    public async Task Layouts_SavedLayoutsAreAnnouncedToTheOtherConnectedDevices()
    {
        var token = await PairAndGetTokenAsync();
        Assert.IsTrue(app.Services.GetRequiredService<PairingService>().TryValidateToken(token, out var uploader));
        var registry = app.Services.GetRequiredService<WebSocketConnectionRegistry>();
        var other = Guid.NewGuid();
        using var uploaderConnection = new CancellationTokenSource();
        using var otherConnection = new CancellationTokenSource();
        using var uploaderRegistration = registry.Register(uploader, uploaderConnection);
        using var otherRegistration = registry.Register(other, otherConnection);
        var pushed = new List<(Guid DeviceId, object Message)>();
        registry.PushRequested += (deviceId, message) => pushed.Add((deviceId, message));

        Assert.AreEqual(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Put, token, "{\"a\":1}")).StatusCode);

        Assert.HasCount(1, pushed);
        Assert.AreEqual(other, pushed[0].DeviceId);
        Assert.IsInstanceOfType<LayoutsChangedMessage>(pushed[0].Message);
    }

    [TestMethod]
    public async Task Layouts_RejectInvalidAndOversizedContent()
    {
        var token = await PairAndGetTokenAsync();
        var tooLarge = $"{{\"a\":\"{new string('x', 1_000_000)}\"}}";

        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, token, "[1")).StatusCode);
        Assert.AreEqual(
            HttpStatusCode.RequestEntityTooLarge,
            (await SendAsync(HttpMethod.Put, token, tooLarge)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Get, token)).StatusCode);
    }

    [TestMethod]
    public async Task Automations_AreStoredListedAndRemovedWithFullAccessOnly()
    {
        var token = await PairAndGetTokenAsync();
        var path = $"/automations/{Guid.NewGuid()}";
        const string body = """{"name":"Abend","enabled":true,"trigger":{"type":"time","time":"20:00","days":[5]},"steps":[{"action":{"type":"displayOff"},"delayMs":0}]}""";

        Assert.AreEqual(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Put, token, body, path: path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.BadRequest, (await SendAsync(HttpMethod.Put, token, "{}", path: path)).StatusCode);
        var listed = await (await SendAsync(HttpMethod.Get, token, path: "/automations")).Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(listed);
        Assert.AreEqual("Abend", json.RootElement.GetProperty("automations")[0].GetProperty("name").GetString());
        Assert.AreEqual("Testgerät", json.RootElement.GetProperty("devices")[0].GetProperty("name").GetString());

        Assert.AreEqual(HttpStatusCode.NoContent, (await SendAsync(HttpMethod.Delete, token, path: path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Delete, token, path: path)).StatusCode);

        var pairing = app.Services.GetRequiredService<PairingService>();
        pairing.SetPermissions(pairing.GetPairedDevices()[0].Id, DevicePermissions.Media);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Put, token, body, path: path)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, token, path: "/automations")).StatusCode);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string token,
        string? body = null,
        string? ifMatch = null,
        string path = "/layouts")
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Origin", baseUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        if (ifMatch is not null)
        {
            request.Headers.Add("If-Match", ifMatch);
        }

        return await httpClient.SendAsync(request);
    }

    private async Task<string> PairAndGetTokenAsync()
    {
        var pin = app.Services.GetRequiredService<PairingService>().GetCurrentPin().Pin;

        using var request = new HttpRequestMessage(HttpMethod.Post, "/pair")
        {
            Content = new StringContent(
                $$"""{"pin":"{{pin}}","deviceName":"Testgerät"}""",
                Encoding.UTF8,
                "application/json")
        };
        request.Headers.Add("Origin", baseUrl);

        var response = await httpClient.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<PairResponse>(JsonOptions);
        return body!.Token!;
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
