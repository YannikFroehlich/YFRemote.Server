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

        var raw = string.Join('\n', monitors) + '\n' + Raw();
        Assert.HasCount(1, monitors.Where(monitor => monitor.State == "primary"), raw);
        Assert.IsTrue(monitors.Where(monitor => monitor.State != "off").All(monitor => monitor is { Width: > 0, Height: > 0 }), raw);
        Assert.AreEqual(0, WindowsDisplayService.ValidateCurrent(), raw);
    }

    private static string Raw()
    {
        var (paths, modes) = WindowsDisplayService.Query();
        return string.Join(
            '\n',
            [
                .. paths.Select(path =>
                    $"path {path.SourceId}->{path.TargetId} flags {path.Flags:x} source {path.SourceMode:x} target {path.TargetMode:x} available {path.TargetAvailable} status {path.TargetStatus:x}"),
                .. modes.Select(mode => $"mode {mode.InfoType} id {mode.Id} {mode.Width}x{mode.Height} at {mode.X},{mode.Y}"),
            ]);
    }
}
