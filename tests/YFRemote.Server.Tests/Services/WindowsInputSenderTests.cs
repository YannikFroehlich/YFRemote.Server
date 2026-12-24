using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class WindowsInputSenderTests
{
    [TestMethod]
    public void ExecuteSynchronized_ConcurrentCalls_NeverOverlap()
    {
        var sender = new WindowsInputSender();
        var concurrentEntries = 0;
        var maxObservedConcurrency = 0;
        var maxLock = new object();

        void CriticalSection()
        {
            var current = Interlocked.Increment(ref concurrentEntries);
            lock (maxLock)
            {
                maxObservedConcurrency = Math.Max(maxObservedConcurrency, current);
            }

            Thread.Sleep(20);
            Interlocked.Decrement(ref concurrentEntries);
        }

        Parallel.Invoke(
            () => sender.ExecuteSynchronized(CriticalSection),
            () => sender.ExecuteSynchronized(CriticalSection),
            () => sender.ExecuteSynchronized(CriticalSection),
            () => sender.ExecuteSynchronized(CriticalSection));

        Assert.AreEqual(1, maxObservedConcurrency);
    }

    [TestMethod]
    public void ExecuteSynchronized_ActionThrows_PropagatesException()
    {
        var sender = new WindowsInputSender();

        Assert.ThrowsExactly<InvalidOperationException>(
            () => sender.ExecuteSynchronized(() => throw new InvalidOperationException("boom")));
    }

    [TestMethod]
    public void ExecuteSynchronized_AfterActionThrows_LockIsReleasedForSubsequentCalls()
    {
        var sender = new WindowsInputSender();

        try
        {
            sender.ExecuteSynchronized(() => throw new InvalidOperationException("boom"));
        }
        catch (InvalidOperationException)
        {
        }

        var executed = false;
        sender.ExecuteSynchronized(() => executed = true);

        Assert.IsTrue(executed);
    }

    // Nur layoutunabhaengige Tasten: die Buchstaben Y und Z tauschen je nach Tastaturlayout.
    [TestMethod]
    [DataRow((ushort)0x11, (ushort)0x1D, false)] // Strg
    [DataRow((ushort)0x10, (ushort)0x2A, false)] // Umschalt
    [DataRow((ushort)0x5B, (ushort)0x5B, true)] // Win
    [DataRow((ushort)0x70, (ushort)0x3B, false)] // F1
    [DataRow((ushort)0x25, (ushort)0x4B, true)] // Pfeil links, nicht die 4 auf dem Ziffernblock
    [DataRow((ushort)0x2E, (ushort)0x53, true)] // Entf
    [DataRow((ushort)0x2C, (ushort)0x37, true)] // Druck
    public void ScanCodeFor_MatchesTheRealKey(ushort virtualKey, ushort scanCode, bool extended)
    {
        var (actual, flags) = WindowsInputSender.ScanCodeFor(virtualKey);

        Assert.AreEqual(scanCode, actual);
        Assert.AreEqual(extended ? WindowsInputFlags.KeyEventExtendedKey : 0u, flags);
    }
}
