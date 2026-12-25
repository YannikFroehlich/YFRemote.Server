using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Velopack.Locators;
using Velopack.Sources;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.Tests.Integration;
using YFRemote.Server.Updates;

namespace YFRemote.Server.Tests.Updates;

[TestClass]
public sealed class UpdateEndpointTests
{
    private string directory = null!;
    private WebApplication app = null!;
    private HttpClient httpClient = null!;

    [TestInitialize]
    public async Task InitializeAsync()
    {
        directory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "releases.win.json"),
            """{"Assets":[{"PackageId":"YFRemote.Server.Tests","Version":"1.2.4","Type":"Full","FileName":"missing-1.2.4-full.nupkg","SHA1":"00","SHA256":"00","Size":1}]}""");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        app = Program.BuildApplication(
            [
                "Server:Host=127.0.0.1",
                $"Server:Port={port}",
                $"PairingStorage:DevicesFilePath={Path.Combine(directory, "devices.json")}",
                $"Diagnostics:LogDirectory={Path.Combine(directory, "Logs")}",
                $"UserSettings:FilePath={Path.Combine(directory, "settings.json")}",
                $"FileTransfer:TargetDirectory={Path.Combine(directory, "Empfangen")}"
            ],
            services =>
            {
                services.AddSingleton<IClipboardService>(new FakeClipboardService());
                services.AddSingleton(new UpdateService(
                    NullLogger<UpdateService>.Instance,
                    new TestVelopackLocator(appId: "YFRemote.Server.Tests", version: "1.2.3", packagesDir: directory),
                    new SimpleFileSource(new DirectoryInfo(directory))));
            });
        await app.StartAsync();
        httpClient = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        httpClient.DefaultRequestHeaders.Add("Origin", $"http://127.0.0.1:{port}");
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        httpClient.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        Directory.Delete(directory, recursive: true);
    }

    [TestMethod]
    public async Task Update_IsShownAndInstalledWithFullAccessOnly()
    {
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await httpClient.GetAsync("/update")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await httpClient.PostAsync("/update", null)).StatusCode);

        var pairing = app.Services.GetRequiredService<PairingService>();
        var paired = await (await httpClient.PostAsJsonAsync("/pair", new { pin = pairing.GetCurrentPin().Pin, deviceName = "Testgerät" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", paired.GetProperty("token").GetString());

        var found = await httpClient.GetFromJsonAsync<JsonElement>("/update");
        Assert.AreEqual("1.2.3", found.GetProperty("version").GetString());
        Assert.AreEqual("1.2.4", found.GetProperty("available").GetString());
        Assert.IsFalse(found.GetProperty("failed").GetBoolean());

        // Das Paket fehlt im Ordner: gemeldet wird der Fehlschlag, nicht "wird installiert".
        var failed = await (await httpClient.PostAsync("/update", null)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.IsTrue(failed.GetProperty("failed").GetBoolean());
        Assert.IsFalse(failed.GetProperty("installing").GetBoolean());

        pairing.SetPermissions(pairing.GetPairedDevices()[0].Id, DevicePermissions.All & ~DevicePermissions.System);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await httpClient.GetAsync("/update")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await httpClient.PostAsync("/update", null)).StatusCode);
    }
}
