using System.IO;
using YFRemote.Server.Services;
using YFRemote.Server.Tray;

namespace YFRemote.Server.Tests.Tray;

[TestClass]
public sealed class WindowsPhoneToastsTests
{
    private static readonly byte[] SamplePng = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [TestMethod]
    public void ResolveAppId_PrefersShortcutAumidFromSqVersion()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(
                Path.Combine(dir, "sq.version"),
                """<?xml version="1.0" encoding="utf-8"?><package><metadata><id>YFRemoteDev</id><shortcutAumid>velopack.YFRemoteDev</shortcutAumid></metadata></package>""");

            Assert.AreEqual("velopack.YFRemoteDev", PhoneToasts.ResolveAppId(dir, null));
            Assert.AreEqual("velopack.YFRemoteDev", PhoneToasts.ResolveAppId(dir, @"C:\Fallback\YFRemote.exe"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void BuildToastXml_IncludesAppLogoOverride_WhenIconPathProvided()
    {
        var notification = new PhoneNotification("Handy", "WhatsApp", "Anna", "Hallo");
        var iconPath = Path.Combine(Path.GetTempPath(), "test-icon.png");

        var xml = PhoneToasts.BuildToastXml(notification, iconPath);

        StringAssert.Contains(xml, "placement=\"appLogoOverride\"");
        StringAssert.Contains(xml, new Uri(iconPath).AbsoluteUri);
        StringAssert.Contains(xml, "<text>Anna</text>");
        StringAssert.Contains(xml, "<text>Hallo</text>");
        StringAssert.Contains(xml, "WhatsApp · Handy");
    }

    [TestMethod]
    public void BuildToastXml_OmitsImage_WhenNoIconProvided()
    {
        var notification = new PhoneNotification("Handy", "WhatsApp", "", "Nachricht");

        var xml = PhoneToasts.BuildToastXml(notification, null);

        Assert.IsFalse(xml.Contains("appLogoOverride", StringComparison.Ordinal));
        StringAssert.Contains(xml, "<text>WhatsApp</text>");
    }

    [TestMethod]
    public void BuildToastXml_HasReplyField_OnlyWhenThePhoneCanReply()
    {
        var notification = new PhoneNotification("Handy", "WhatsApp", "Anna", "Hallo");

        Assert.IsFalse(PhoneToasts.BuildToastXml(notification, null).Contains("<input", StringComparison.Ordinal));
        var xml = System.Xml.Linq.XDocument.Parse(PhoneToasts.BuildToastXml(notification with { CanReply = true }, null));
        Assert.AreEqual("reply", xml.Descendants("input").Single().Attribute("id")?.Value);
        Assert.AreEqual("reply", xml.Descendants("action").Single().Attribute("hint-inputId")?.Value);
    }

    [TestMethod]
    public void SaveIcon_DeduplicatesByContentAndPrunesOldest()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var first = PhoneToasts.SaveIcon(SamplePng, dir, maxFiles: 2);
            var second = PhoneToasts.SaveIcon(SamplePng, dir, maxFiles: 2);
            Assert.IsNotNull(first);
            Assert.AreEqual(first, second);
            Assert.IsTrue(File.Exists(first));

            var pngB = (byte[])SamplePng.Clone();
            pngB[^1] = 99;
            var pngC = (byte[])SamplePng.Clone();
            pngC[^1] = 100;
            File.SetLastWriteTimeUtc(first, DateTime.UtcNow.AddMinutes(-10));
            var pathB = PhoneToasts.SaveIcon(pngB, dir, maxFiles: 2);
            File.SetLastWriteTimeUtc(pathB!, DateTime.UtcNow.AddMinutes(-5));
            var pathC = PhoneToasts.SaveIcon(pngC, dir, maxFiles: 2);

            Assert.IsNotNull(pathB);
            Assert.IsNotNull(pathC);
            Assert.AreEqual(2, Directory.GetFiles(dir, "*.png").Length);
            Assert.IsFalse(File.Exists(first));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
