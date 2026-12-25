using Microsoft.Extensions.Logging.Abstractions;
using Velopack.Locators;
using Velopack.Sources;
using YFRemote.Server.Updates;

namespace YFRemote.Server.Tests.Updates;

// Das Einspielen startet Update.exe und beendet YFRemote; hier laufen nur Suche und Fehlschlag, mit
// einem Ordner statt GitHub. Ein TestVelopackLocator wird immer explizit übergeben, damit die Tests
// nicht vom globalen, prozessweiten VelopackLocator.Current abhängen.
[TestClass]
public sealed class UpdateServiceTests
{
    private string feedDirectory = null!;

    [TestInitialize]
    public void Initialize()
    {
        feedDirectory = Path.Combine(Path.GetTempPath(), "YFRemote.Server.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(feedDirectory);
        // Die Datei zum Eintrag fehlt absichtlich: das Laden scheitert.
        File.WriteAllText(
            Path.Combine(feedDirectory, "releases.win.json"),
            """{"Assets":[{"PackageId":"YFRemote.Server.Tests","Version":"1.2.4","Type":"Full","FileName":"missing-1.2.4-full.nupkg","SHA1":"00","SHA256":"00","Size":1}]}""");
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(feedDirectory, recursive: true);

    [TestMethod]
    public void InstalledVersion_CanUpdate()
    {
        var updateService = Create("1.2.3");

        Assert.IsTrue(updateService.CanUpdate);
        Assert.AreEqual("1.2.3", updateService.CurrentVersion);
        Assert.IsFalse(updateService.IsDevBuild);
    }

    [TestMethod]
    public async Task DevBuild_DisablesStableSelfUpdates()
    {
        var updateService = Create("1.2.3-dev.572");

        await updateService.CheckAsync();

        Assert.IsTrue(updateService.IsDevBuild);
        Assert.IsFalse(updateService.CanUpdate);
        Assert.IsNull(updateService.AvailableVersion);
    }

    [TestMethod]
    public async Task FailedInstallation_KeepsTheUpdateAvailable()
    {
        var updateService = Create("1.2.3");
        updateService.ReadyToRestart += () => Assert.Fail("Nichts installiert, also kein Neustart.");

        await updateService.CheckAsync();
        Assert.AreEqual("1.2.4", updateService.AvailableVersion);
        Assert.IsNull(updateService.Error);

        await updateService.InstallAsync(atPc: false);
        Assert.IsNotNull(updateService.Error);
        Assert.IsFalse(updateService.IsInstalling);
        Assert.AreEqual("1.2.4", updateService.AvailableVersion);

        // Auch die naechste Suche darf nicht an der gescheiterten Installation haengen.
        await updateService.CheckAsync();
        Assert.IsNull(updateService.Error);
    }

    [TestMethod]
    public void HasReached_AcceptsNewerVersions()
    {
        var updateService = Create("2.10.0");

        Assert.IsTrue(updateService.HasReached("2.9.1"));
        Assert.IsTrue(updateService.HasReached("2.10.0"));
        Assert.IsFalse(updateService.HasReached("2.10.1"));
    }

    private UpdateService Create(string version) => new(
        NullLogger<UpdateService>.Instance,
        new TestVelopackLocator(appId: "YFRemote.Server.Tests", version: version, packagesDir: feedDirectory),
        new SimpleFileSource(new DirectoryInfo(feedDirectory)));
}
