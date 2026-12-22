using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using YFRemote.Server.Models;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class VirtualDisplayTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [TestMethod]
    public void PositionNormalization_HandlesAllValidValuesAndFallsBackToRight()
    {
        Assert.AreEqual("left", VirtualDisplayPositions.Normalize(" LEFT "));
        Assert.AreEqual("right", VirtualDisplayPositions.Normalize("right"));
        Assert.AreEqual("above", VirtualDisplayPositions.Normalize("Above"));
        Assert.AreEqual("below", VirtualDisplayPositions.Normalize("below"));
        Assert.AreEqual("right", VirtualDisplayPositions.Normalize("diagonal"));
        Assert.AreEqual("right", VirtualDisplayPositions.Normalize(null));
    }

#if WINDOWS
    [TestMethod]
    public void SelectBestMode_Picks60HzForWifiAnd120HzForUsb()
    {
        var modes = new (int Width, int Height, int RefreshRate)[]
        {
            (1920, 1080, 60),
            (1920, 1080, 120),
            (2560, 1440, 60),
            (2560, 1440, 120),
            (1280, 720, 60),
        };

        Assert.AreEqual((1920, 1080, 60), WindowsVirtualDisplayService.SelectBestMode(modes, 1920, 1080, 60));
        Assert.AreEqual((1920, 1080, 120), WindowsVirtualDisplayService.SelectBestMode(modes, 1920, 1080, 120));
        Assert.AreEqual((2560, 1440, 120), WindowsVirtualDisplayService.SelectBestMode(modes, 2560, 1440, 120));
    }

    [TestMethod]
    public void SelectBestMode_Prefers120HzOverCloserAspect60HzWhen120HzRequested()
    {
        var modes = new (int Width, int Height, int RefreshRate)[]
        {
            (2244, 1080, 60),
            (1920, 1080, 60),
            (1920, 1080, 120),
        };

        Assert.AreEqual((1920, 1080, 120), WindowsVirtualDisplayService.SelectBestMode(modes, 2244, 1080, 120));
        Assert.AreEqual((2244, 1080, 60), WindowsVirtualDisplayService.SelectBestMode(modes, 2244, 1080, 60));
    }

    [TestMethod]
    public void BuildHighRefreshSlotPlan_PreservesCustomResolutionAt120Hz()
    {
        var plan = WindowsVirtualDisplayDriverInstaller.BuildHighRefreshSlotPlan([(2244, 1080, 60)]);
        Assert.AreEqual(5, plan.Count);
        Assert.IsTrue(plan.All(mode => mode.Hz >= 120));
        Assert.AreEqual((2244, 1080, 120), plan[^1]);
    }

    [TestMethod]
    public void CalculatePosition_PlacesVirtualDisplayAdjacentToPrimary()
    {
        var primary = new ScreenMonitor(@"\\.\DISPLAY1", 0, 0, 2560, 1440, true);

        Assert.AreEqual((2560, 180), WindowsVirtualDisplayService.CalculatePosition(primary, 1920, 1080, "right"));
        Assert.AreEqual((-1920, 180), WindowsVirtualDisplayService.CalculatePosition(primary, 1920, 1080, "left"));
        Assert.AreEqual((320, -1080), WindowsVirtualDisplayService.CalculatePosition(primary, 1920, 1080, "above"));
        Assert.AreEqual((320, 1440), WindowsVirtualDisplayService.CalculatePosition(primary, 1920, 1080, "below"));
    }
#endif

    [TestMethod]
    public async Task VirtualDisplayEndpoints_FullLifecycleAndHealthFlags()
    {
        var dir = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var port = GetFreeTcpPort();
        var fake = new FakeVirtualDisplayService { DriverInstalled = true };
        var app = Program.BuildApplication(
            [
                "Server:Host=127.0.0.1",
                $"Server:Port={port}",
                $"PairingStorage:DevicesFilePath={Path.Combine(dir, "devices.json")}",
                $"Diagnostics:LogDirectory={Path.Combine(dir, "Logs")}",
                $"UserSettings:FilePath={Path.Combine(dir, "settings.json")}",
            ],
            services => services.AddSingleton<IVirtualDisplayService>(fake));

        await app.StartAsync();
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };

            var health = await client.GetFromJsonAsync<HealthResponse>("/health", JsonOptions);
            Assert.IsNotNull(health);
            Assert.IsTrue(health.VirtualDisplay);
            Assert.IsTrue(health.VirtualDisplayDriverInstalled);

            // Unauthenticated request rejected.
            var unauth = await client.GetAsync("/display/virtual");
            Assert.AreEqual(HttpStatusCode.Unauthorized, unauth.StatusCode);

            var pairing = app.Services.GetRequiredService<PairingService>();
            var pairResult = pairing.TryPair(new PairRequest { Pin = pairing.GetCurrentPin().Pin, DeviceName = "Test Phone" }, "127.0.0.1");
            Assert.IsNotNull(pairResult.Token);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", pairResult.Token);

            var startResponse = await client.PostAsJsonAsync(
                "/display/virtual",
                new { width = 1920, height = 1080, refreshRate = 120, position = "left" });
            Assert.AreEqual(HttpStatusCode.OK, startResponse.StatusCode);
            var body = await startResponse.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.IsTrue(body.GetProperty("active").GetBoolean());
            Assert.AreEqual(@"\\.\DISPLAY9", body.GetProperty("monitorId").GetString());
            Assert.AreEqual(120, body.GetProperty("refreshRate").GetInt32());
            Assert.AreEqual("left", body.GetProperty("position").GetString());
            Assert.IsTrue(body.GetProperty("owned").GetBoolean());

            // Ein zweites Geraet sieht den Monitor, nimmt ihn beim Verlassen des Tabs aber nicht mit.
            var otherPairing = pairing.TryPair(new PairRequest { Pin = pairing.GetCurrentPin().Pin, DeviceName = "Tablet" }, "127.0.0.1");
            using var other = new HttpClient { BaseAddress = client.BaseAddress };
            other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", otherPairing.Token);
            var otherStatus = await other.GetFromJsonAsync<JsonElement>("/display/virtual", JsonOptions);
            Assert.IsTrue(otherStatus.GetProperty("active").GetBoolean());
            Assert.IsFalse(otherStatus.GetProperty("owned").GetBoolean());
            await other.DeleteAsync("/display/virtual?own=1");
            Assert.IsTrue(fake.Active);

            var hb = await client.PostAsync("/display/virtual/heartbeat", null);
            Assert.AreEqual(HttpStatusCode.NoContent, hb.StatusCode);
            Assert.AreEqual(1, fake.HeartbeatCount);

            var cfg = await client.PostAsync("/display/virtual/configure-120hz", null);
            Assert.AreEqual(HttpStatusCode.OK, cfg.StatusCode);
            var cfgBody = await cfg.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.IsTrue(cfgBody.GetProperty("highRefreshConfigured").GetBoolean());

            var del = await client.DeleteAsync("/display/virtual?own=1");
            Assert.AreEqual(HttpStatusCode.NoContent, del.StatusCode);
            Assert.IsFalse(fake.Active);

            // Der Stopp-Knopf entfernt ihn von jedem Geraet aus.
            await client.PostAsJsonAsync("/display/virtual", new { width = 1920, height = 1080 });
            Assert.IsTrue(fake.Active);
            await other.DeleteAsync("/display/virtual");
            Assert.IsFalse(fake.Active);

            // Missing driver returns 503 driver_missing.
            fake.DriverInstalled = false;
            var missing = await client.PostAsJsonAsync("/display/virtual", new { width = 1920, height = 1080, refreshRate = 60, position = "right" });
            Assert.AreEqual(HttpStatusCode.ServiceUnavailable, missing.StatusCode);
            var err = await missing.Content.ReadFromJsonAsync<JsonElement>(JsonOptions);
            Assert.AreEqual("driver_missing", err.GetProperty("error").GetString());
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed class FakeVirtualDisplayService : IVirtualDisplayService
    {
        public bool DriverInstalled { get; set; } = true;
        public bool Active { get; private set; }
        public int HeartbeatCount { get; private set; }
        private VirtualDisplayRequest? lastRequest;

        public bool IsDriverInstalled => DriverInstalled;
        public bool HighRefreshConfigured { get; set; }

        public VirtualDisplayStatus GetStatus() => new(
            DriverInstalled,
            Active,
            Active ? @"\\.\DISPLAY9" : null,
            lastRequest?.Width ?? 0,
            lastRequest?.Height ?? 0,
            lastRequest?.RefreshRate ?? 0,
            lastRequest?.Position ?? "right",
            [new(1920, 1080, 120)],
            HighRefreshConfigured,
            Active ? lastRequest?.DeviceId : null);

        public Task<VirtualDisplayStatus> ConfigureHighRefreshAsync(CancellationToken cancellationToken)
        {
            HighRefreshConfigured = true;
            return Task.FromResult(GetStatus());
        }

        public Task<VirtualDisplayStatus> StartAsync(VirtualDisplayRequest request, CancellationToken cancellationToken)
        {
            if (!DriverInstalled)
            {
                throw new VirtualDisplayUnavailableException("Missing driver.");
            }

            lastRequest = request;
            Active = true;
            return Task.FromResult(GetStatus());
        }

        public bool Heartbeat(string deviceId)
        {
            if (!Active)
            {
                return false;
            }

            HeartbeatCount++;
            return true;
        }

        public void TouchMonitor(string? monitorId)
        {
        }

        public void Stop(string? deviceId = null) => Active = Active && deviceId is not null && deviceId != lastRequest?.DeviceId;

        public void Dispose()
        {
        }
    }
}
