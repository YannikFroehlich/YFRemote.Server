using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Integration;

// Deckt die Verdrahtung aus Program.BuildApplication und Endpoints/ ab (Origin-Pruefung,
// Bearer-Token, Endpoint-Routing), die
// von keinem der Service-Unittests beruehrt wird: PairingService, YFRemoteWebSocketHandler und
// WebSocketConnectionRegistry sind dort einzeln getestet, aber nicht ihre Verschaltung über den
// echten HTTP-Stack.
[TestClass]
public sealed class ServerEndpointsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private string testDirectory = null!;
    private WebApplication app = null!;
    private HttpClient httpClient = null!;
    private string baseUrl = null!;
    private string wsUrl = null!;
    private FakeInputService fakeInput = null!;
    private FakeUsbBridgeState fakeUsbBridge = null!;

    [TestInitialize]
    public async Task InitializeAsync()
    {
        var testRoot = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests");
        testDirectory = Path.Combine(testRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);

        var port = GetFreeTcpPort();
        baseUrl = $"http://127.0.0.1:{port}";
        wsUrl = $"ws://127.0.0.1:{port}";

        fakeInput = new FakeInputService();
        fakeUsbBridge = new FakeUsbBridgeState();
        app = Program.BuildApplication(
            [
                "Server:Host=127.0.0.1",
                $"Server:Port={port}",
                $"PairingStorage:DevicesFilePath={Path.Combine(testDirectory, "devices.json")}",
                $"Diagnostics:LogDirectory={Path.Combine(testDirectory, "Logs")}",
                $"UserSettings:FilePath={Path.Combine(testDirectory, "settings.json")}"
            ],
            services =>
            {
                services.AddSingleton<IInputService>(fakeInput);
                services.AddSingleton<IMouseService>(fakeInput);
                services.AddSingleton<IUsbBridgeState>(fakeUsbBridge);
            });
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
    public async Task Health_ReturnsOkStatus()
    {
        var response = await httpClient.GetFromJsonAsync<HealthResponse>("/health", JsonOptions);

        Assert.AreEqual("ok", response!.Status);
        Assert.AreEqual("YFRemote.Server", response.Service);
        Assert.AreEqual(Environment.MachineName, response.Name);
    }

    [TestMethod]
    public async Task Pair_WithoutOriginHeader_IsRejected()
    {
        var response = await httpClient.PostAsync("/pair", JsonBody("""{"pin":"000000"}"""));

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [TestMethod]
    public async Task Pair_WithMismatchedOrigin_IsRejected()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/pair")
        {
            Content = JsonBody("""{"pin":"000000"}""")
        };
        request.Headers.Add("Origin", "http://evil.example.com");

        var response = await httpClient.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [TestMethod]
    public async Task Pair_WithSameOriginAndCorrectPin_Succeeds()
    {
        var response = await PostPairAsync(CurrentPin(), "Testgerät");

        Assert.IsTrue(response.Success, response.Error);
        Assert.IsFalse(string.IsNullOrEmpty(response.Token));
    }

    [TestMethod]
    public async Task PairUsb_RequiresActiveUsbDeviceAndUsbPortAndPairsWithoutPin()
    {
        // Ohne aktives USB-Geraet abgelehnt.
        using (var rejected = CreateUsbPairRequest("Galaxy Tab"))
        {
            var response = await httpClient.SendAsync(rejected);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        // Mit aktivem USB-Geraet, aber auf dem normalen Server-Port (nicht 15050) abgelehnt.
        fakeUsbBridge.HasConnectedUsbDevice = true;
        using (var wrongPort = new HttpRequestMessage(HttpMethod.Post, "/pair/usb")
        {
            Content = JsonBody("""{"deviceName":"Galaxy Tab"}""")
        })
        {
            wrongPort.Headers.Add("Origin", baseUrl);
            var response = await httpClient.SendAsync(wrongPort);
            Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
        }

        // Ueber den USB-Port 15050 mit passendem Origin und aktivem USB-Geraet klappt es ohne PIN.
        using var allowed = CreateUsbPairRequest("Galaxy Tab");
        var okResponse = await httpClient.SendAsync(allowed);
        Assert.AreEqual(HttpStatusCode.OK, okResponse.StatusCode);
        var payload = await okResponse.Content.ReadFromJsonAsync<PairResponse>(JsonOptions);
        Assert.IsTrue(payload!.Success, payload.Error);
        Assert.IsFalse(string.IsNullOrEmpty(payload.Token));

        var status = await httpClient.GetFromJsonAsync<PairStatusResponse>(
            $"/pair/status?token={Uri.EscapeDataString(payload.Token!)}",
            JsonOptions);
        Assert.IsTrue(status!.Valid);

        // Gekoppelt, aber ohne Rechte: erst eine Freigabe am PC oeffnet etwas, und nur das Freigegebene.
        var pairing = app.Services.GetRequiredService<PairingService>();
        var device = pairing.GetPairedDevices().Single(entry => entry.ViaUsb);
        Assert.AreEqual(DevicePermissions.None, device.Permissions);
        Assert.AreEqual(HttpStatusCode.Forbidden, await GetStatusAsync("/media/cover", payload.Token!));
        Assert.AreEqual(HttpStatusCode.Forbidden, await GetStatusAsync("/launch/apps", payload.Token!));

        Assert.IsTrue(pairing.SetPermissions(device.Id, DevicePermissions.System));
        Assert.AreEqual(HttpStatusCode.Forbidden, await GetStatusAsync("/media/cover", payload.Token!));
        Assert.AreNotEqual(HttpStatusCode.Forbidden, await GetStatusAsync("/launch/apps", payload.Token!));
    }

    private async Task<HttpStatusCode> GetStatusAsync(string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Authorization", $"Bearer {token}");
        using var response = await httpClient.SendAsync(request);
        return response.StatusCode;
    }

    private static HttpRequestMessage CreateUsbPairRequest(string deviceName)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/pair/usb")
        {
            Content = JsonBody(JsonSerializer.Serialize(new { deviceName }))
        };
        request.Headers.Host = $"127.0.0.1:{IUsbBridgeState.UsbDevicePort}";
        request.Headers.Add("Origin", $"http://127.0.0.1:{IUsbBridgeState.UsbDevicePort}");
        return request;
    }

    private sealed class FakeUsbBridgeState : IUsbBridgeState
    {
        public bool HasConnectedUsbDevice { get; set; }
    }

    [TestMethod]
    public async Task Pair_WithSameOriginAndWrongPin_Fails()
    {
        var response = await PostPairAsync(InvalidPin(), "Testgerät");

        Assert.IsFalse(response.Success);
        Assert.AreEqual("PIN ungültig.", response.Error);
    }

    [TestMethod]
    public async Task PairStatus_WithoutOriginHeader_StillWorks()
    {
        var response = await httpClient.GetFromJsonAsync<PairStatusResponse>(
            "/pair/status?token=unknown",
            JsonOptions);

        Assert.IsFalse(response!.Valid);
    }

    [TestMethod]
    public async Task WebSocket_NonUpgradeRequest_ReturnsBadRequest()
    {
        var response = await httpClient.GetAsync("/ws");

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task WebSocket_WithMismatchedOrigin_IsRejected()
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", "http://evil.example.com");

        await Assert.ThrowsExactlyAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"{wsUrl}/ws?token=anything"), CancellationToken.None));
    }

    [TestMethod]
    public async Task WebSocket_WithoutToken_IsRejected()
    {
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", baseUrl);

        await Assert.ThrowsExactlyAsync<WebSocketException>(
            () => socket.ConnectAsync(new Uri($"{wsUrl}/ws"), CancellationToken.None));
    }

    [TestMethod]
    public async Task WebSocket_WithValidTokenAndOrigin_Connects()
    {
        var token = (await PostPairAsync(CurrentPin(), "Testgerät")).Token!;

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", baseUrl);
        await socket.ConnectAsync(new Uri($"{wsUrl}/ws?token={token}"), CancellationToken.None);

        Assert.AreEqual(WebSocketState.Open, socket.State);

        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    // Dieselben Nachrichten, die der Client fuer Tasten, Text, Maus und Scrollen sendet - ueber den
    // echten HTTP-Stack bis in die Eingabedienste.
    [TestMethod]
    public async Task WebSocket_Actions_ReachTheInputServicesAndAreAcknowledged()
    {
        var token = (await PostPairAsync(CurrentPin(), "Testgerät")).Token!;

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", baseUrl);
        await socket.ConnectAsync(new Uri($"{wsUrl}/ws?token={token}"), CancellationToken.None);

        string[] payloads =
        [
            """{"type":"key","keys":["ENTER"],"requestId":"1"}""",
            """{"type":"hotkey","keys":["CTRL","SHIFT","TAB"],"requestId":"2"}""",
            """{"type":"text","text":"Hallo","requestId":"3"}""",
            """{"type":"mouseMove","deltaX":-50,"deltaY":20,"requestId":"4"}""",
            """{"type":"mouseClick","button":"right","requestId":"5"}""",
            """{"type":"mouseScroll","delta":120,"requestId":"6"}""",
            """{"type":"mouseScroll","deltaX":-120,"requestId":"7"}"""
        ];

        foreach (var payload in payloads)
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(payload), WebSocketMessageType.Text, true, CancellationToken.None);
            var response = await ReceiveResponseAsync(socket);
            Assert.IsTrue(response.Success, $"{payload}: {response.Error}");
            Assert.IsNotNull(response.RequestId);
        }

        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);

        CollectionAssert.AreEqual(
            new[]
            {
                "key ENTER",
                "hotkey CTRL+SHIFT+TAB",
                "text Hallo",
                "move -50,20",
                "click right",
                "scroll 120",
                "scrollX -120"
            },
            fakeInput.Calls.ToArray());
    }

    [TestMethod]
    public async Task WebSocket_LostConnection_ReleasesHeldKeys()
    {
        var token = (await PostPairAsync(CurrentPin(), "Testgerät")).Token!;
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", baseUrl);
        await socket.ConnectAsync(new Uri($"{wsUrl}/ws?token={token}"), CancellationToken.None);
        await socket.SendAsync("""{"type":"keyDown","keys":["SHIFT","C"]}"""u8.ToArray(), WebSocketMessageType.Text, true, CancellationToken.None);
        Assert.IsTrue((await ReceiveResponseAsync(socket)).Success);

        socket.Abort();

        for (var i = 0; i < 100 && fakeInput.Calls.Count < 4; i++)
        {
            await Task.Delay(50);
        }

        CollectionAssert.AreEqual(
            new[] { "keyDown SHIFT", "keyDown C", "keyUp C", "keyUp SHIFT" },
            fakeInput.Calls.ToArray());
    }

    [TestMethod]
    public async Task WebSocket_InvalidAction_IsRejectedWithoutClosingTheConnection()
    {
        var token = (await PostPairAsync(CurrentPin(), "Testgerät")).Token!;

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", baseUrl);
        await socket.ConnectAsync(new Uri($"{wsUrl}/ws?token={token}"), CancellationToken.None);

        await socket.SendAsync(Encoding.UTF8.GetBytes("kein json"), WebSocketMessageType.Text, true, CancellationToken.None);
        var response = await ReceiveResponseAsync(socket);

        Assert.IsFalse(response.Success);
        Assert.AreEqual(WebSocketState.Open, socket.State);
        Assert.IsTrue(fakeInput.Calls.IsEmpty);

        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
    }

    [TestMethod]
    public async Task Unpair_WithoutBearerToken_IsUnauthorized()
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, "/pair");
        request.Headers.Add("Origin", baseUrl);

        var response = await httpClient.SendAsync(request);

        Assert.AreEqual(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [TestMethod]
    public async Task Unpair_WithValidToken_RevokesTokenAndForceClosesOpenSocket()
    {
        var token = (await PostPairAsync(CurrentPin(), "Testgerät")).Token!;

        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Origin", baseUrl);
        await socket.ConnectAsync(new Uri($"{wsUrl}/ws?token={token}"), CancellationToken.None);

        using var deleteRequest = new HttpRequestMessage(HttpMethod.Delete, "/pair");
        deleteRequest.Headers.Add("Origin", baseUrl);
        deleteRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var deleteResponse = await httpClient.SendAsync(deleteRequest);

        Assert.AreEqual(HttpStatusCode.NoContent, deleteResponse.StatusCode);
        Assert.IsTrue(await WaitForSocketToCloseAsync(socket), "Der Socket wurde nach dem Entkoppeln nicht beendet.");

        var statusAfterRemoval = await httpClient.GetFromJsonAsync<PairStatusResponse>(
            $"/pair/status?token={token}",
            JsonOptions);
        Assert.IsFalse(statusAfterRemoval!.Valid);
    }

    private string CurrentPin() => app.Services.GetRequiredService<PairingService>().GetCurrentPin().Pin;

    private string InvalidPin() => CurrentPin() == "000000" ? "111111" : "000000";

    private async Task<PairResponse> PostPairAsync(string pin, string deviceName)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/pair")
        {
            Content = JsonBody($$"""{"pin":"{{pin}}","deviceName":"{{deviceName}}"}""")
        };
        request.Headers.Add("Origin", baseUrl);

        var response = await httpClient.SendAsync(request);
        return (await response.Content.ReadFromJsonAsync<PairResponse>(JsonOptions))!;
    }

    private static async Task<RemoteActionResponse> ReceiveResponseAsync(ClientWebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[4096];

        // Ungefragte Server-Nachrichten (unter Windows z.B. der Medienstatus beim Verbinden) haben
        // ein "type" und sind keine Antwort - ueberspringen wie der Client.
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, timeout.Token);
            using var message = JsonDocument.Parse(buffer.AsMemory(0, result.Count));
            if (!message.RootElement.TryGetProperty("type", out _))
            {
                return message.RootElement.Deserialize<RemoteActionResponse>(JsonOptions)!;
            }
        }
    }

    private static async Task<bool> WaitForSocketToCloseAsync(ClientWebSocket socket)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[16];

        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(buffer, timeout.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return true;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            return socket.State != WebSocketState.Open;
        }
    }

    private static StringContent JsonBody(string json) => new(json, Encoding.UTF8, "application/json");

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
