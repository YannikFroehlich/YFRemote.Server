using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsTouchServiceTests
{
    // Bei drei Monitoren (links -1920, Hauptmonitor Mitte 0, rechts +1920) beginnt der virtuelle
    // Desktop bei SM_XVIRTUALSCREEN = -1920. InjectSyntheticPointerInput erwartet Koordinaten ab
    // dieser linken oberen Ecke des virtuellen Desktops.
    [TestMethod]
    public void ToSyntheticPenPixel_OffsetsByVirtualScreenOriginAcrossThreeMonitors()
    {
        var left = new ScreenMonitor(@"\\.\DISPLAY1", -1920, 0, 1920, 1080, Primary: false);
        var middle = new ScreenMonitor(@"\\.\DISPLAY2", 0, 0, 1920, 1080, Primary: true);
        var right = new ScreenMonitor(@"\\.\DISPLAY3", 1920, 0, 1920, 1080, Primary: false);

        Assert.AreEqual((960, 540), WindowsTouchService.ToSyntheticPenPixel(left, 0.5, 0.5, -1920, 0));
        Assert.AreEqual((2880, 540), WindowsTouchService.ToSyntheticPenPixel(middle, 0.5, 0.5, -1920, 0));
        Assert.AreEqual((4800, 540), WindowsTouchService.ToSyntheticPenPixel(right, 0.5, 0.5, -1920, 0));
        Assert.AreEqual((3839, 1079), WindowsTouchService.ToSyntheticPenPixel(middle, 1.0, 1.0, -1920, 0));
    }

    [TestMethod]
    public void ToSyntheticPenPixel_UnchangedWhenVirtualOriginIsZero()
    {
        var primary = new ScreenMonitor(@"\\.\DISPLAY1", 0, 0, 2560, 1440, Primary: true);

        Assert.AreEqual((1280, 720), WindowsTouchService.ToSyntheticPenPixel(primary, 0.5, 0.5, 0, 0));
    }
}
