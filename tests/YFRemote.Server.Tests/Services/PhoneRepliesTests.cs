using Microsoft.Extensions.Logging.Abstractions;
using YFRemote.Server.Models;
using YFRemote.Server.Services;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class PhoneRepliesTests
{
    private static readonly Guid DeviceId = Guid.NewGuid();

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task SendAsync_ReturnsWhatThePhoneReports(bool sent)
    {
        var connections = new WebSocketConnectionRegistry();
        var replies = new PhoneReplies(connections);
        using var cts = new CancellationTokenSource();
        using var registration = connections.Register(DeviceId, cts);
        ReplyPhoneNotificationMessage? pushed = null;
        connections.PushRequested += (_, message) =>
        {
            pushed = (ReplyPhoneNotificationMessage)message;
            // Ein anderes Geraet kann die Antwort nicht bestaetigen.
            replies.Complete(Guid.NewGuid(), pushed.ReplyId, !sent);
            replies.Complete(DeviceId, pushed.ReplyId, sent);
        };

        Assert.AreEqual(sent, await replies.SendAsync(DeviceId, "1a2b", "Bin gleich da"));
        Assert.AreEqual("1a2b", pushed?.Id);
        Assert.AreEqual("Bin gleich da", pushed?.Text);
    }

    [TestMethod]
    public async Task SendAsync_WithoutConnectionOrConfirmation_ReportsFailure()
    {
        var connections = new WebSocketConnectionRegistry();
        var replies = new PhoneReplies(connections);
        var pushes = 0;
        connections.PushRequested += (_, _) => pushes++;

        Assert.IsFalse(await replies.SendAsync(DeviceId, "1a2b", "Hallo"));
        Assert.AreEqual(0, pushes);

        using var cts = new CancellationTokenSource();
        using var registration = connections.Register(DeviceId, cts);
        Assert.IsFalse(await replies.SendAsync(DeviceId, "1a2b", "Hallo", TimeSpan.FromMilliseconds(50)));
        Assert.AreEqual(1, pushes);
    }

    [TestMethod]
    public async Task Handler_PassesTheResultOfThePhoneOn()
    {
        var connections = new WebSocketConnectionRegistry();
        var replies = new PhoneReplies(connections);
        var handler = new RemoteActionHandler(
            null!, null!, null!, NullLogger<RemoteActionHandler>.Instance, phoneReplies: replies);
        using var session = new RemoteActionSession { DeviceId = DeviceId };
        using var cts = new CancellationTokenSource();
        using var registration = connections.Register(DeviceId, cts);
        connections.PushRequested += (_, message) =>
        {
            var replyId = ((ReplyPhoneNotificationMessage)message).ReplyId;
            Assert.IsFalse(handler.Handle(new RemoteActionRequest { Type = "phoneReplyResult", Id = replyId }, session).Success);
            Assert.IsTrue(handler.Handle(new RemoteActionRequest { Type = "phoneReplyResult", Id = replyId, Sent = true }, session).Success);
        };

        Assert.IsTrue(await replies.SendAsync(DeviceId, "1a2b", "Hallo"));
    }
}
