using System.Text.Json;
using Microsoft.Extensions.Configuration;
using YFRemote.Server.Configuration;

namespace YFRemote.Server.Tests.Configuration;

[TestClass]
public sealed class UserSettingsStoreTests
{
    private string directoryPath = string.Empty;
    private string filePath = string.Empty;

    [TestInitialize]
    public void CreateTemporaryDirectory()
    {
        directoryPath = Path.Combine(Path.GetTempPath(), $"yfremote-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directoryPath);
        filePath = Path.Combine(directoryPath, "settings.json");
    }

    [TestCleanup]
    public void RemoveTemporaryDirectory()
    {
        if (Directory.Exists(directoryPath))
        {
            Directory.Delete(directoryPath, recursive: true);
        }
    }

    [TestMethod]
    public void FilePath_IsNextToTheOtherStateFiles()
    {
        var path = UserSettingsStore.GetFilePath(Path.Combine("C:", "state"));

        Assert.AreEqual(Path.Combine("C:", "state", "YFRemote", "settings.json"), path);
    }

    [TestMethod]
    public void DeviceFullscreen_DefaultsToOnAndKeepsOtherEntries()
    {
        Assert.IsTrue(UserSettingsStore.GetDeviceFullscreen(filePath));
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);

        UserSettingsStore.SetDeviceFullscreen(filePath, enabled: false);

        Assert.IsFalse(UserSettingsStore.GetDeviceFullscreen(filePath));
        Assert.IsTrue(ReadHttpsEnabled());
    }

    [TestMethod]
    public void SetReceiveFolder_IsReadWithTheConfigurationOfTheNextStart()
    {
        var folder = Path.Combine(directoryPath, "Empfang");
        UserSettingsStore.SetReceiveFolder(filePath, folder);

        var options = new ConfigurationBuilder()
            .AddJsonFile(filePath)
            .Build()
            .GetSection(FileTransferOptions.SectionName)
            .Get<FileTransferOptions>();

        Assert.AreEqual(folder, options?.TargetDirectory);
    }

    [TestMethod]
    public void SetHomeAssistant_WritesAndRemovesOnlyItsOwnSection()
    {
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);
        UserSettingsStore.SetHomeAssistant(filePath, "http://ha.test:8123", "verschluesselt");

        var options = new ConfigurationBuilder()
            .AddJsonFile(filePath)
            .Build()
            .GetSection(HomeAssistantOptions.SectionName)
            .Get<HomeAssistantOptions>();
        Assert.AreEqual("http://ha.test:8123", options?.Url);
        Assert.AreEqual("verschluesselt", options?.ProtectedToken);

        UserSettingsStore.SetHomeAssistant(filePath, null, null);

        Assert.DoesNotContain(HomeAssistantOptions.SectionName, File.ReadAllText(filePath));
        Assert.IsTrue(ReadHttpsEnabled());
    }

    [TestMethod]
    public void SetDeviceFullscreen_WhileTheFileIsLocked_KeepsTheOtherEntries()
    {
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);

        using (new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.ThrowsExactly<IOException>(() => UserSettingsStore.SetDeviceFullscreen(filePath, enabled: false));
        }

        Assert.IsTrue(ReadHttpsEnabled());
    }

    [TestMethod]
    public void SetHttpsEnabled_WithoutExistingFile_WritesTheSection()
    {
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);

        Assert.IsTrue(ReadHttpsEnabled());
    }

    [TestMethod]
    public void SetHttpsEnabled_CalledAgain_OverwritesThePreviousValue()
    {
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: false);

        Assert.IsFalse(ReadHttpsEnabled());
    }

    [TestMethod]
    public void SetHttpsEnabled_KeepsUnrelatedEntries()
    {
        File.WriteAllText(filePath, """{"Server":{"Port":6060},"Https":{"Port":7443}}""");

        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);

        using var document = JsonDocument.Parse(File.ReadAllText(filePath));
        var root = document.RootElement;

        Assert.AreEqual(6060, root.GetProperty("Server").GetProperty("Port").GetInt32());
        Assert.AreEqual(7443, root.GetProperty("Https").GetProperty("Port").GetInt32());
        Assert.IsTrue(root.GetProperty("Https").GetProperty("Enabled").GetBoolean());
    }

    [TestMethod]
    public void SetHttpsEnabled_WithDamagedFile_StartsOver()
    {
        File.WriteAllText(filePath, "{ not json");

        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);

        Assert.IsTrue(ReadHttpsEnabled());
    }

    [TestMethod]
    public void SetHttpsEnabled_LeavesNoTemporaryFileBehind()
    {
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);

        Assert.AreEqual(1, Directory.GetFiles(directoryPath).Length);
    }

    [TestMethod]
    public void GetDisabledNotifications_WithoutFile_IsEmpty()
    {
        Assert.AreEqual(0, UserSettingsStore.GetDisabledNotifications(filePath).Count);
    }

    [TestMethod]
    public void SetNotificationEnabled_RoundTripsAndKeepsOtherSections()
    {
        UserSettingsStore.SetHttpsEnabled(filePath, enabled: true);
        UserSettingsStore.SetNotificationEnabled(filePath, "FileReceived", enabled: false);
        UserSettingsStore.SetNotificationEnabled(filePath, "ScreenView", enabled: false);
        UserSettingsStore.SetNotificationEnabled(filePath, "ScreenView", enabled: true);

        var disabled = UserSettingsStore.GetDisabledNotifications(filePath);

        CollectionAssert.AreEquivalent(new[] { "FileReceived" }, disabled.ToArray());
        Assert.IsTrue(ReadHttpsEnabled());
    }

    [TestMethod]
    public void GetDisabledNotifications_IgnoresValuesThatAreNotBooleans()
    {
        File.WriteAllText(filePath, """{"Notifications":{"FileReceived":"off","Started":false}}""");

        CollectionAssert.AreEquivalent(new[] { "Started" }, UserSettingsStore.GetDisabledNotifications(filePath).ToArray());
    }

    [TestMethod]
    public void Updates_AreAutomaticByDefaultAndRememberTheAttemptedVersion()
    {
        Assert.IsTrue(UserSettingsStore.GetAutomaticUpdates(filePath));
        Assert.IsNull(UserSettingsStore.GetAttemptedUpdate(filePath));

        UserSettingsStore.SetAutomaticUpdates(filePath, enabled: false);
        UserSettingsStore.SetAttemptedUpdate(filePath, "2.92.0");

        Assert.IsFalse(UserSettingsStore.GetAutomaticUpdates(filePath));
        Assert.AreEqual("2.92.0", UserSettingsStore.GetAttemptedUpdate(filePath));
    }

    private bool ReadHttpsEnabled()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(filePath));
        return document.RootElement.GetProperty("Https").GetProperty("Enabled").GetBoolean();
    }
}
