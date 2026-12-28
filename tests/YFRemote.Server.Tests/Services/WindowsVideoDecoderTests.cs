using System.IO.MemoryMappedFiles;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsVideoDecoderTests
{
    [TestMethod]
    public void H264_IsShownUprightAndSurvivesAnotherLens()
    {
        CollectionAssert.Contains(WindowsVideoDecoder.SupportedCodecs.ToArray(), "h264");
        var name = "YFRemoteTest" + Guid.NewGuid().ToString("N");
        using var session = new WindowsVirtualCamera.Session(name, new VirtualCameraFormat(1920, 1080, 30, CameraCodec.H264));
        using var file = MemoryMappedFile.OpenExisting(name);
        using var view = file.CreateViewAccessor();
        byte Luma(int x, int y) => view.ReadByte(view.ReadInt32(12 + view.ReadInt32(4) % 3 * 4) + 32 + y * 1920 + x);

        var frames = AccessUnits("camera-1080p.h264", hevc: false);
        // Ohne Schluesselbild davor gibt es noch nichts zu sehen.
        session.Write(frames[1], default, show: true);
        Assert.AreEqual(1, view.ReadInt32(8));

        // Jedes Bild kommt sofort heraus, nicht erst mit dem naechsten.
        session.Write(frames[0], new CameraPicture(0, KeyFrame: true), show: true);
        Assert.AreEqual(2, view.ReadInt32(8));
        Assert.AreEqual(1, view.ReadInt32(4));
        Assert.IsGreaterThan(200, Luma(100, 1079));
        Assert.IsLessThan(40, Luma(1800, 1079));

        session.Write(frames[1], default, show: false);
        Assert.AreEqual(1, view.ReadInt32(4));
        session.Write(frames[2], new CameraPicture(4), show: true);
        Assert.AreEqual(2, view.ReadInt32(4));
        Assert.IsLessThan(40, Luma(100, 0));
        Assert.IsGreaterThan(200, Luma(1800, 0));

        // Eine andere Linse kann kleiner sein; hochkant steht das Bild in der Mitte.
        var other = AccessUnits("camera-720p.h264", hevc: false);
        for (var i = 0; i < other.Count; i++)
        {
            session.Write(other[i], new CameraPicture(1, KeyFrame: i == 0), show: true);
        }

        Assert.IsGreaterThan(200, Luma(960, 100));
        Assert.IsLessThan(40, Luma(960, 1000));
        Assert.AreEqual(16, Luma(100, 100));
    }

    [TestMethod]
    public void Hevc_IsShownWhereWindowsCanDecodeIt()
    {
        if (!WindowsVideoDecoder.SupportedCodecs.Contains("hevc"))
        {
            Assert.Inconclusive("Ohne HEVC-Videoerweiterung.");
        }

        using var decoder = new WindowsVideoDecoder(new VirtualCameraFormat(1280, 720, 30, CameraCodec.Hevc));
        var shown = AccessUnits("camera-720p.hevc", hevc: true)
            .Select((frame, index) => decoder.Decode(frame, index == 0, out var image) ? image : default)
            .Last(image => image.Data is not null);
        Assert.AreEqual((1280, 720), (shown.Width, shown.Height));
        Assert.IsGreaterThan(200, shown.Data[100]);
        Assert.IsLessThan(40, shown.Data[1200]);
    }

    // Ein Bild je Eintrag, wie es das Handy schickt: Parametersaetze vor dem Schluesselbild.
    private static List<byte[]> AccessUnits(string resource, bool hevc)
    {
        using var stream = typeof(WindowsVideoDecoderTests).Assembly.GetManifestResourceStream(resource)!;
        var data = new byte[stream.Length];
        stream.ReadExactly(data);

        var units = new List<byte[]>();
        var (start, complete) = (0, false);
        for (var i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
            {
                continue;
            }

            var begin = i > 0 && data[i - 1] == 0 ? i - 1 : i;
            if (complete)
            {
                units.Add(data[start..begin]);
                (start, complete) = (begin, false);
            }

            complete = hevc ? (data[i + 3] >> 1 & 63) < 32 : (data[i + 3] & 31) is 1 or 5;
        }

        units.Add(data[start..]);
        return units;
    }
}
