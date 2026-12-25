using System.ComponentModel;
using SharpGen.Runtime;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsScreenCaptureTests
{
    [TestMethod]
    public void ReadCursorShape_GivesCssShapeAndKeepsCursorOutOfPicture()
    {
        var shape = WindowsScreenCapture.ReadCursorShape().Shape;

        CollectionAssert.Contains(
            new[] { "default", "text", "wait", "crosshair", "nwse-resize", "nesw-resize", "ew-resize", "ns-resize", "move", "not-allowed", "pointer", "progress", "help" },
            shape);
        Assert.AreEqual(IntPtr.Zero, WindowsScreenCapture.ReadCursor(WindowsMonitors.Find(null)).Handle);
    }

    // DXGI_ERROR_ACCESS_LOST, E_ACCESSDENIED, E_FAIL: nur ein Encoder, der vor dem ersten Bild nicht
    // will, darf den Client auf JPEG umschalten.
    [TestMethod]
    [DataRow(0x887A0026, false, typeof(Win32Exception))]
    [DataRow(0x80070005, false, typeof(Win32Exception))]
    [DataRow(0x80004005, false, typeof(NotSupportedException))]
    [DataRow(0x80004005, true, typeof(Win32Exception))]
    public void CaptureFailure_KeepsVideoUnlessTheEncoderFails(uint hresult, bool started, Type expected)
    {
        var exception = new SharpGenException(new Result(unchecked((int)hresult)));

        Assert.AreEqual(expected, WindowsScreenCapture.CaptureFailure(exception, started).GetType());
    }
}
