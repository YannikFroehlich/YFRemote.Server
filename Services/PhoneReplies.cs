using System.Collections.Concurrent;
using YFRemote.Server.Models;
using YFRemote.Server.WebSockets;

namespace YFRemote.Server.Services;

// Antworten auf Handy-Benachrichtigungen. Das Handy bestaetigt jede ("phoneReplyResult"): eine still
// verlorene Antwort hielte der Nutzer fuer gesendet, daher meldet der Tray alles ohne Bestaetigung.
public sealed class PhoneReplies(WebSocketConnectionRegistry connections)
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    private readonly ConcurrentDictionary<(Guid DeviceId, string ReplyId), TaskCompletionSource<bool>> pending = new();

    public async Task<bool> SendAsync(Guid deviceId, string notificationId, string text, TimeSpan? timeout = null)
    {
        if (!connections.IsConnected(deviceId))
        {
            return false;
        }

        var key = (deviceId, Guid.NewGuid().ToString("N"));
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[key] = result;
        try
        {
            connections.Push(deviceId, new ReplyPhoneNotificationMessage(notificationId, key.Item2, text));
            return await result.Task.WaitAsync(timeout ?? DefaultTimeout);
        }
        catch (TimeoutException)
        {
            return false;
        }
        finally
        {
            pending.TryRemove(key, out _);
        }
    }

    public void Complete(Guid deviceId, string replyId, bool sent)
    {
        if (pending.TryGetValue((deviceId, replyId), out var result))
        {
            result.TrySetResult(sent);
        }
    }
}
