namespace YFRemote.Server.Tray;

// Ohne eigene Behandlung zeigt WinForms bei einem Fehler im UI-Thread seinen Absturzdialog, und dessen
// "Beenden" beendet den ganzen Server ohne eine Zeile im Log oder in der Windows-Ereignisanzeige.
// Server und Verbindungen haengen nicht am UI-Thread, deshalb laeuft YFRemote nach einem solchen Fehler
// weiter. Dispose nach dem regulaeren Ende der Nachrichtenschleife, sonst gilt es als unerwartet.
internal sealed class UnhandledErrors : IDisposable
{
    private readonly ILogger logger;
    private string? lastUiError;

    public UnhandledErrors(ILogger logger)
    {
        this.logger = logger;
        Application.ThreadException += OnUiError;
        AppDomain.CurrentDomain.UnhandledException += OnFatalError;
        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    public void Dispose()
    {
        Application.ThreadException -= OnUiError;
        AppDomain.CurrentDomain.UnhandledException -= OnFatalError;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
    }

    // MainWindow aktualisiert sich jede Sekunde: derselbe Fehler steht nur einmal im Log, sonst
    // verdraengte er die aelteren Logdateien.
    private void OnUiError(object? sender, ThreadExceptionEventArgs e)
    {
        var error = e.Exception.ToString();
        if (error == lastUiError)
        {
            return;
        }

        lastUiError = error;
        logger.LogError(e.Exception, "Unhandled error in the user interface. YFRemote keeps running.");
    }

    private void OnFatalError(object? sender, UnhandledExceptionEventArgs e) =>
        logger.LogCritical(e.ExceptionObject as Exception, "Unhandled error, YFRemote is terminating.");

    private void OnProcessExit(object? sender, EventArgs e) =>
        logger.LogWarning("YFRemote.Server is exiting without a regular shutdown.");
}
