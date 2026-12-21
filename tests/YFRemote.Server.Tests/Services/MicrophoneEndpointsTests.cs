using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class MicrophoneEndpointsTests
{
    private string testDirectory = null!;
    private WebApplication app = null!;
    private HttpClient http = null!;
    private string baseUrl = null!;
    private string wsUrl = null!;
    private FakeMicrophoneOutput fakeOutput = null!;

    [TestInitialize]
    public async Task InitializeAsync()
    {
        testDirectory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);

        var port = GetFreeTcpPort();
        baseUrl = $"http://127.0.0.1:{port}";
        wsUrl = $"ws://127.0.0.1:{port}";
        fakeOutput = new FakeMicrophoneOutput();

        app = Program.BuildApplication(
            [
                "Server:Host=127.0.0.1",
                $"Server:Port={port}",
                $"PairingStorage:DevicesFilePath={Path.Combine(testDirectory, "devices.json")}",
                $"Diagnostics:LogDirectory={Path.Combine(testDirectory, "Logs")}",
                $"UserSettings:FilePath={Path.Combine(testDirectory, "settings.json")}"
            ],
            services => services.AddSingleton<IMicrophoneOutput>(fakeOutput));
        await app.StartAsync();
        http = new HttpClient { BaseAddress = new Uri(baseUrl) };
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        try
        {
            Directory.Delete(testDirectory, recursive: true);
        }
        catch
        {
        }
    }

    [TestMethod]
    public async Task MicrophoneStatus_AndWebSocketStream_ReceivePcmChunks()
    {
        var token = PairDevice("Handy", DevicePermissions.Screen);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var status = await http.GetFromJsonAsync<MicrophoneOutputStatus>("/microphone/status");
        Assert.IsNotNull(status);
        Assert.IsTrue(status.Available);
        Assert.AreEqual("CABLE Input (Test)", status.DeviceName);
        Assert.IsFalse(status.Active);

        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(
            new Uri($"{wsUrl}/microphone/ws?token={Uri.EscapeDataString(token)}&sampleRate=48000&channels=1"),
            CancellationToken.None);

        var pcm = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        await ws.SendAsync(pcm, WebSocketMessageType.Binary, true, CancellationToken.None);
        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (fakeOutput.DisposedCount == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        Assert.AreEqual(48000, fakeOutput.LastSampleRate);
        Assert.AreEqual(1, fakeOutput.LastChannels);
        CollectionAssert.AreEqual(pcm, fakeOutput.ReceivedBytes);
        Assert.AreEqual(1, fakeOutput.DisposedCount);
    }

    [TestMethod]
    public async Task MicrophoneStatus_WithoutScreenPermission_ReturnsForbidden()
    {
        var token = PairDevice("NurMedien", DevicePermissions.Media);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await http.GetAsync("/microphone/status");
        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private string PairDevice(string name, DevicePermissions permissions)
    {
        var pairing = app.Services.GetRequiredService<PairingService>();
        var pin = pairing.GetCurrentPin().Pin;
        var result = pairing.TryPair(new PairRequest { Pin = pin, DeviceName = name }, "127.0.0.1");
        Assert.IsTrue(result.Success);
        Assert.IsTrue(pairing.TryValidateToken(result.Token, out var deviceId));
        Assert.IsTrue(pairing.SetPermissions(deviceId, permissions));
        return result.Token!;
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

#if WINDOWS
    [TestMethod]
    [DataRow("CABLE Input (VB-Audio Virtual Cable)", "CABLE Output (VB-Audio Virtual Cable)")]
    [DataRow("VoiceMeeter Input (VB-Audio VoiceMeeter VAIO)", null)]
    [DataRow(null, null)]
    public void InputNameFor_OnlyNamesUnambiguousInputs(string? playback, string? expected) =>
        Assert.AreEqual(expected, WindowsMicrophoneOutput.InputNameFor(playback));
#endif

    // HTTP/2 schickt WebSockets als CONNECT; eine auf GET beschraenkte Route passt dann nicht.
    [TestMethod]
    public void MicrophoneWebSocketRoute_IsNotRestrictedToGet()
    {
        var endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(route => route.RoutePattern.RawText == "/microphone/ws");

        Assert.IsNull(endpoint.Metadata.GetMetadata<IHttpMethodMetadata>());
    }

    private sealed class FakeMicrophoneOutput : IMicrophoneOutput
    {
        public int LastSampleRate { get; private set; }
        public int LastChannels { get; private set; }
        public List<byte> ReceivedBytes { get; } = [];
        public int DisposedCount { get; private set; }

        public MicrophoneOutputStatus GetStatus() => new(true, "CABLE Input (Test)", false);

        public Task<IMicrophoneSession> OpenAsync(int sampleRate, int channels, CancellationToken cancellationToken)
        {
            LastSampleRate = sampleRate;
            LastChannels = channels;
            return Task.FromResult<IMicrophoneSession>(new FakeSession(this));
        }

        private sealed class FakeSession(FakeMicrophoneOutput owner) : IMicrophoneSession
        {
            public string DeviceName => "CABLE Input (Test)";

            public Task WriteAsync(ReadOnlyMemory<byte> pcm16Le, CancellationToken cancellationToken)
            {
                owner.ReceivedBytes.AddRange(pcm16Le.ToArray());
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync()
            {
                owner.DisposedCount++;
                return ValueTask.CompletedTask;
            }
        }
    }
}
