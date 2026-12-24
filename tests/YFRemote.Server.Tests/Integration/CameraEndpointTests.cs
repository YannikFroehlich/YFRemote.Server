using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Integration;

[TestClass]
public sealed class CameraEndpointTests
{
    private string directory = null!;
    private WebApplication app = null!;
    private int port;
    private readonly FakeCamera camera = new();

    [TestInitialize]
    public async Task InitializeAsync()
    {
        directory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        app = Program.BuildApplication(
            [
                "Server:Host=127.0.0.1",
                $"Server:Port={port}",
                $"PairingStorage:DevicesFilePath={Path.Combine(directory, "devices.json")}",
                $"Diagnostics:LogDirectory={Path.Combine(directory, "Logs")}",
                $"UserSettings:FilePath={Path.Combine(directory, "settings.json")}"
            ],
            services => services.AddSingleton<IVirtualCamera>(camera));
        await app.StartAsync();
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public async Task Stream_AssemblesLargeFramesAndReleasesTheCamera()
    {
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(StreamUri(Pair(DevicePermissions.Screen)), CancellationToken.None);
        // Groesser als der Empfangspuffer.
        var message = new byte[600_000];
        Random.Shared.NextBytes(message);
        message[0] = 3;
        await socket.SendAsync(message, WebSocketMessageType.Binary, true, CancellationToken.None);
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);

        await WaitForDisposeAsync();
        Assert.AreEqual(3, camera.QuarterTurns);
        CollectionAssert.AreEqual(message[1..], camera.Jpeg);
    }

    [TestMethod]
    public async Task Stream_WithoutPermission_IsRejected()
    {
        using var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        await Assert.ThrowsExactlyAsync<WebSocketException>(
            () => socket.ConnectAsync(StreamUri(Pair(DevicePermissions.Media)), CancellationToken.None));
        Assert.AreEqual(HttpStatusCode.Forbidden, socket.HttpStatusCode);
    }

    [TestMethod]
    public async Task Unpairing_EndsTheStream()
    {
        using var socket = new ClientWebSocket();
        // Wie die Android-App: Token im Header statt in der Adresse.
        socket.Options.SetRequestHeader("Authorization", $"Bearer {Pair(DevicePermissions.All)}");
        await socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/camera/ws"), CancellationToken.None);
        app.Services.GetRequiredService<YFRemote.Server.WebSockets.WebSocketConnectionRegistry>()
            .CloseConnections(app.Services.GetRequiredService<PairingService>().GetPairedDevices()[0].Id);

        await WaitForDisposeAsync();
    }

    private Uri StreamUri(string token) => new($"ws://127.0.0.1:{port}/camera/ws?token={Uri.EscapeDataString(token)}");

    private async Task WaitForDisposeAsync()
    {
        for (var i = 0; i < 100 && !camera.Disposed; i++)
        {
            await Task.Delay(20);
        }

        Assert.IsTrue(camera.Disposed);
    }

    private string Pair(DevicePermissions permissions)
    {
        var pairing = app.Services.GetRequiredService<PairingService>();
        var result = pairing.TryPair(new PairRequest { Pin = pairing.GetCurrentPin().Pin, DeviceName = "Handy" }, "127.0.0.1");
        Assert.IsTrue(pairing.TryValidateToken(result.Token, out var deviceId));
        Assert.IsTrue(pairing.SetPermissions(deviceId, permissions));
        return result.Token!;
    }

    private sealed class FakeCamera : IVirtualCamera, IVirtualCameraSession
    {
        public byte[] Jpeg { get; private set; } = [];

        public int QuarterTurns { get; private set; }

        public volatile bool Disposed;

        public VirtualCameraStatus GetStatus() => new(true, false);

        public Task<IVirtualCameraSession> OpenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IVirtualCameraSession>(this);

        public void Write(ReadOnlyMemory<byte> jpeg, int quarterTurns) =>
            (Jpeg, QuarterTurns) = (jpeg.ToArray(), quarterTurns);

        public void Dispose() => Disposed = true;
    }
}
