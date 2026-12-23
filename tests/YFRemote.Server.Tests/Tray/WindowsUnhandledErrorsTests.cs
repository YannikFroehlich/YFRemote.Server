using Microsoft.Extensions.Logging;
using YFRemote.Server.Tray;

namespace YFRemote.Server.Tests.Tray;

[TestClass]
public sealed class WindowsUnhandledErrorsTests
{
    [TestMethod]
    public void UiError_IsLoggedOnce_AndMessageLoopKeepsRunning()
    {
        var logger = new ListLogger();
        var ticks = 0;

        var thread = new Thread(() =>
        {
            using var errors = new UnhandledErrors(logger);
            using var timer = new System.Windows.Forms.Timer { Interval = 10 };
            timer.Tick += (_, _) =>
            {
                switch (++ticks)
                {
                    case <= 3:
                        throw new InvalidOperationException("same");
                    case 4:
                        throw new InvalidOperationException("other");
                    default:
                        Application.ExitThread();
                        break;
                }
            };
            timer.Start();
            Application.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "The message loop did not end.");
        Assert.AreEqual(5, ticks);
        CollectionAssert.AreEqual(new[] { "same", "other" }, logger.Errors);
    }

    private sealed class ListLogger : ILogger
    {
        public List<string?> Errors { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Error)
            {
                Errors.Add(exception?.Message);
            }
        }
    }
}
