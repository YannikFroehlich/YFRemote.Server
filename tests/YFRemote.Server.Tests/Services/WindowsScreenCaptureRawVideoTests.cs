using System.Buffers.Binary;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsScreenCaptureRawVideoTests
{
    [TestMethod]
    public void BuildRawPacket_WritesScrcpyCompatibleHeaderAndPayload()
    {
        byte[] payload = [0, 0, 0, 1, 0x65, 0x88];
        var packet = WindowsScreenCapture.BuildRawPacket(123456, isConfig: false, isKeyframe: true, payload);

        Assert.AreEqual(12 + payload.Length, packet.Length);
        var header = BinaryPrimitives.ReadUInt64BigEndian(packet.AsSpan(0, 8));
        Assert.AreEqual(WindowsScreenCapture.RawPacketFlagKeyframe, header & WindowsScreenCapture.RawPacketFlagKeyframe);
        Assert.AreEqual(0UL, header & WindowsScreenCapture.RawPacketFlagConfig);
        Assert.AreEqual(123456UL, header & (WindowsScreenCapture.RawPacketFlagKeyframe - 1));
        Assert.AreEqual((uint)payload.Length, BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(8, 4)));
        CollectionAssert.AreEqual(payload, packet[12..]);
    }

    [TestMethod]
    public void SplitRawAnnexB_SeparatesSpsPpsConfigFromIdrFrame()
    {
        byte[] annexB =
        [
            0, 0, 0, 1, 0x67, 0x4D, 0x00, 0x28, // SPS (type 7)
            0, 0, 0, 1, 0x68, 0xEE, 0x3C, 0x80, // PPS (type 8)
            0, 0, 0, 1, 0x09, 0x10,             // AUD (type 9, dropped)
            0, 0, 0, 1, 0x65, 0xAA, 0xBB,       // IDR (type 5)
        ];

        var (config, frame, isKeyframe) = WindowsScreenCapture.SplitRawAnnexB(annexB);

        Assert.IsTrue(isKeyframe);
        Assert.IsNotNull(config);
        CollectionAssert.AreEqual(
            new byte[] { 0, 0, 0, 1, 0x67, 0x4D, 0x00, 0x28, 0, 0, 0, 1, 0x68, 0xEE, 0x3C, 0x80 },
            config);
        CollectionAssert.AreEqual(
            new byte[] { 0, 0, 0, 1, 0x65, 0xAA, 0xBB },
            frame);
    }
}
