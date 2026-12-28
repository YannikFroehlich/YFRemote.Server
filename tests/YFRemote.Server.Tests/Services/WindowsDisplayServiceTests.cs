using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsDisplayServiceTests
{
    // Prueft nur, ob Windows die gelesene Anordnung wieder annimmt; umgestellt wird nichts.
    [TestMethod]
    public void List_ReadsWhatWindowsAccepts()
    {
        var monitors = new WindowsDisplayService().List();
        if (monitors.Count == 0)
        {
            Assert.Inconclusive("No monitor on this machine.");
        }

        Assert.HasCount(1, monitors.Where(monitor => monitor.State == "primary"));
        Assert.IsTrue(monitors.Where(monitor => monitor.State != "off").All(monitor => monitor is { Width: > 0, Height: > 0 }));
        Assert.AreEqual(0, WindowsDisplayService.ValidateCurrent());
    }
}
