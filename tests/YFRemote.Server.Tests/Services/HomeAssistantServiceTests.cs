using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Configuration;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.Tests.Integration;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class HomeAssistantServiceTests
{
    private static readonly HomeAssistantOptions Options = new() { Url = "ha.test:8123", Token = "geheim" };

    [TestMethod]
    [DataRow("light.sofa", null, null, "homeassistant/toggle {\"entity_id\":\"light.sofa\"}")]
    [DataRow("switch.tv", "on", null, "homeassistant/turn_on {\"entity_id\":\"switch.tv\"}")]
    [DataRow("switch.tv", "off", null, "homeassistant/turn_off {\"entity_id\":\"switch.tv\"}")]
    [DataRow("light.sofa", null, 30.0, "light/turn_on {\"entity_id\":\"light.sofa\",\"brightness_pct\":30}")]
    [DataRow("scene.filmabend", "off", null, "scene/turn_on {\"entity_id\":\"scene.filmabend\"}")]
    [DataRow("script.kino", null, null, "script/turn_on {\"entity_id\":\"script.kino\"}")]
    public void Handle_CallsOnlyFixedServices(string id, string? mode, double? value, string expected)
    {
        var fake = new FakeHomeAssistant();
        using var service = new HomeAssistantService(Options, fake);

        var response = Handler(service).Handle(
            new RemoteActionRequest { Type = "homeAssistant", Id = id, Mode = mode, Value = value });

        Assert.IsTrue(response.Success, response.Error);
        Assert.AreEqual($"POST http://ha.test:8123/api/services/{expected} Bearer geheim", fake.Requests.Single());
    }

    [TestMethod]
    [DataRow(null, null, null)]
    [DataRow("lock.haustuer", "off", null)]
    [DataRow("alarm_control_panel.haus", "off", null)]
    [DataRow("light.sofa/../../x", null, null)]
    [DataRow("light.sofa\n", null, null)]
    [DataRow("light.sofa", "explode", null)]
    [DataRow("light.sofa", null, 0.0)]
    [DataRow("light.sofa", null, 101.0)]
    [DataRow("light.sofa", null, double.NaN)]
    [DataRow("switch.tv", null, 50.0)]
    public void Handle_RejectsAnythingElse(string? id, string? mode, double? value)
    {
        var fake = new FakeHomeAssistant();
        using var service = new HomeAssistantService(Options, fake);

        var response = Handler(service).Handle(
            new RemoteActionRequest { Type = "homeAssistant", Id = id, Mode = mode, Value = value });

        Assert.IsFalse(response.Success);
        Assert.IsEmpty(fake.Requests);
    }

    [TestMethod]
    public void Handle_NeedsTheSystemPermission()
    {
        var fake = new FakeHomeAssistant();
        using var service = new HomeAssistantService(Options, fake);

        var response = Handler(service).Handle(
            new RemoteActionRequest { Type = "homeAssistant", Id = "light.sofa" },
            new RemoteActionSession { Permissions = DevicePermissions.Media });

        Assert.AreEqual(RemoteActionHandler.NotAllowedError, response.Error);
        Assert.IsEmpty(fake.Requests);
    }

    [TestMethod]
    public void Handle_ReportsAWrongTokenAndAMissingSetup()
    {
        using var rejected = new HomeAssistantService(Options, new FakeHomeAssistant { Status = HttpStatusCode.Unauthorized });
        using var missing = new HomeAssistantService(new HomeAssistantOptions(), new FakeHomeAssistant());
        var request = new RemoteActionRequest { Type = "homeAssistant", Id = "light.sofa" };

        Assert.AreEqual("Home Assistant rejected the access token.", Handler(rejected).Handle(request).Error);
        Assert.AreEqual("Home Assistant is not set up on the PC.", Handler(missing).Handle(request).Error);
        Assert.IsFalse(missing.IsConfigured);
    }

    [TestMethod]
    public async Task ListAsync_KeepsOnlyWhatCanBeSwitched()
    {
        var fake = new FakeHomeAssistant
        {
            Body = """
                [{"entity_id":"switch.tv","state":"on","attributes":{"friendly_name":"TV"}},
                 {"entity_id":"sensor.temp","state":"21","attributes":{}},
                 {"entity_id":"lock.haustuer","state":"locked","attributes":{"friendly_name":"Haustür"}},
                 {"entity_id":"light.sofa","state":"off","attributes":{}}]
                """
        };
        using var service = new HomeAssistantService(Options, fake);

        var entities = await service.ListAsync();

        CollectionAssert.AreEquivalent(
            new[] { new HomeAssistantEntity("switch.tv", "TV"), new HomeAssistantEntity("light.sofa", "light.sofa") },
            entities.ToArray());
    }

    [TestMethod]
    public async Task ListAsync_AnotherPageBehindTheAddress_IsAReadableError()
    {
        using var service = new HomeAssistantService(Options, new FakeHomeAssistant { Body = "<html>" });

        await Assert.ThrowsExactlyAsync<NotSupportedException>(service.ListAsync);
    }

    [TestMethod]
    [DataRow("192.168.0.10:8123", "http://192.168.0.10:8123")]
    [DataRow(" https://ha.test/lovelace/0 ", "https://ha.test")]
    [DataRow("ftp://ha.test", null)]
    [DataRow("http://user:pass@ha.test", null)]
    [DataRow("", null)]
    public void NormalizeUrl_KeepsSchemeHostAndPort(string input, string? expected) =>
        Assert.AreEqual(expected, HomeAssistantOptions.NormalizeUrl(input));

#if WINDOWS
    [TestMethod]
    public void ProtectedToken_IsReadBackAndADamagedOneCountsAsMissing()
    {
        var stored = HomeAssistantOptions.Protect("geheim");

        Assert.DoesNotContain("geheim", stored);
        Assert.AreEqual("geheim", new HomeAssistantOptions { ProtectedToken = stored }.ResolveToken());
        Assert.IsFalse(new HomeAssistantOptions { Url = "http://ha.test", ProtectedToken = "kaputt" }.IsConfigured);
    }
#endif

    private static RemoteActionHandler Handler(HomeAssistantService service)
    {
        var input = new FakeInputService();
        return new RemoteActionHandler(
            input, input, new NoPower(), NullLogger<RemoteActionHandler>.Instance, homeAssistant: service);
    }

    private sealed class NoPower : IPowerService
    {
        public void Shutdown() => throw new InvalidOperationException();
        public void Restart() => throw new InvalidOperationException();
        public void Sleep() => throw new InvalidOperationException();
        public void Lock() => throw new InvalidOperationException();
        public void TurnOffDisplay() => throw new InvalidOperationException();
    }

    private sealed class FakeHomeAssistant : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        public string Body { get; init; } = "[]";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add($"{request.Method} {request.RequestUri} {body} {request.Headers.Authorization}");
            return new HttpResponseMessage(Status) { Content = new StringContent(Body, Encoding.UTF8, "application/json") };
        }
    }
}
