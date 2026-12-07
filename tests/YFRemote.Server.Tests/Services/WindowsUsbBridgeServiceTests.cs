using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsUsbBridgeServiceTests
{
    [TestMethod]
    public void ParseDeviceSerials_ReturnsOnlyAuthorizedUsbDevices()
    {
        var output = """
            * daemon not running; starting now at tcp:5037
            * daemon started successfully
            List of devices attached
            R52W123456A	device
            R52W999999B	unauthorized
            R52W000000C	offline
            192.168.178.109:5555	device
            adb-R52W123456A-AbCdEf._adb-tls-connect._tcp	device
            emulator-5554	device
            """;

        var serials = WindowsUsbBridgeService.ParseDeviceSerials(output);

        CollectionAssert.AreEqual(new[] { "R52W123456A" }, serials.ToArray());
    }

    [TestMethod]
    public void FindAdbPath_ChecksPathThenLocalAppDataAndroidSdk()
    {
        var sdkPath = Path.Combine(@"C:\Users\Test\AppData\Local", "Android", "Sdk", "platform-tools", "adb.exe");

        var fromPath = WindowsUsbBridgeService.FindAdbPath(
            pathEnv: @"C:\Tools;C:\Other",
            localAppData: @"C:\Users\Test\AppData\Local",
            fileExists: p => string.Equals(p, @"C:\Tools\adb.exe", StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(@"C:\Tools\adb.exe", fromPath);

        var fromSdk = WindowsUsbBridgeService.FindAdbPath(
            pathEnv: @"C:\Tools",
            localAppData: @"C:\Users\Test\AppData\Local",
            fileExists: p => string.Equals(p, sdkPath, StringComparison.OrdinalIgnoreCase));
        Assert.AreEqual(sdkPath, fromSdk);

        var missing = WindowsUsbBridgeService.FindAdbPath(
            pathEnv: "",
            localAppData: @"C:\Users\Test\AppData\Local",
            fileExists: _ => false);
        Assert.IsNull(missing);
    }

    [TestMethod]
    public void ResolveAdbWorkingDirectory_UsesAdbFolderOrTempFallback()
    {
        Assert.AreEqual(
            @"C:\Android\platform-tools",
            WindowsUsbBridgeService.ResolveAdbWorkingDirectory(@"C:\Android\platform-tools\adb.exe"));
        Assert.AreEqual(
            Path.GetTempPath(),
            WindowsUsbBridgeService.ResolveAdbWorkingDirectory("adb.exe"));
    }

    [TestMethod]
    public void HasReverseRule_MatchesActiveTunnelOnly()
    {
        var output = "UsbFfs tcp:15050 tcp:5050\n";
        Assert.IsTrue(WindowsUsbBridgeService.HasReverseRule(output, 15050, 5050));
        Assert.IsFalse(WindowsUsbBridgeService.HasReverseRule(output, 15050, 5051));
        Assert.IsFalse(WindowsUsbBridgeService.HasReverseRule(string.Empty, 15050, 5050));
    }
}
