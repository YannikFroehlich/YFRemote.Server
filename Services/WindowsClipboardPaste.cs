using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace YFRemote.Server.Services;

// Legt Text auf die Zwischenablage, laesst ihn einfuegen und stellt den alten Inhalt wieder her. Der Text
// wird nur angekuendigt und erst auf Nachfrage geliefert (WM_RENDERFORMAT): So ist zu sehen, ob das
// Zielprogramm ihn abholt. Tut es das nicht (Spiel, Sperrbildschirm), tippt der Aufrufer den Text.
internal sealed class WindowsClipboardPaste : NativeWindow
{
    // Programme, die die Zwischenablage mitlesen, greifen sofort zu; ab dann zaehlt es als Einfuegen.
    private const int MonitorDelayMs = 50;
    private const int FetchTimeoutMs = 2000;

    // Manche Programme lesen mehrmals (Text, dann HTML); wer zu frueh aufraeumt, fuegt den alten Inhalt ein.
    private const int RestoreDelayMs = 400;

    // Hat vorher schon jemand mitgelesen, ist das Abholen nicht mehr zu sehen: dann feste Wartezeit.
    private const int BlindRestoreDelayMs = 1000;

    private const uint UnicodeText = 13;
    private const int WmRenderFormat = 0x0305;
    private const uint GlobalMoveable = 0x0002;

    // Handles statt Speicherbloecke (Bitmap, Palette, Metadateien). Bilder liegen zusaetzlich als DIB vor.
    private static readonly HashSet<uint> HandleFormats = [2, 3, 9, 14, 0x80, 0x82, 0x83, 0x8E];

    // Verwaltungsdaten von OLE und Verknuepfungen zum Quellprogramm: kopiert waeren sie wertlos, und Office
    // braucht zum Erzeugen teils Sekunden.
    private static readonly HashSet<string> SkippedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        "DataObject",
        "Ole Private Data",
        "Embed Source",
        "Link Source",
        "Native",
        "ObjectLink",
        "OwnerLink"
    };

    private readonly string text;
    private bool fetched;

    private WindowsClipboardPaste(string text)
    {
        this.text = text.ReplaceLineEndings("\r\n");
        const int messageOnlyWindow = -3;
        CreateHandle(new CreateParams { Parent = messageOnlyWindow });
    }

    // Pasted: das Zielprogramm hat den Text geholt. Restored: auf der Zwischenablage liegt wieder der alte
    // Inhalt; sonst hat inzwischen jemand etwas Neues kopiert, oder sie wurde gar nicht angefasst.
    public static (bool Pasted, bool Restored) Run(string text, Action pressPaste)
    {
        var window = new WindowsClipboardPaste(text);
        try
        {
            if (!window.TryOffer(out var previous))
            {
                return default;
            }

            var pasted = false;
            var restored = false;
            try
            {
                pasted = window.Paste(pressPaste);
            }
            finally
            {
                restored = window.Restore(previous);
            }

            return (pasted, restored);
        }
        finally
        {
            window.DestroyHandle();
        }
    }

    protected override void WndProc(ref Message message)
    {
        if (message.Msg == WmRenderFormat)
        {
            fetched = true;
            Put(UnicodeText, Encoding.Unicode.GetBytes(text + '\0'));
            return;
        }

        base.WndProc(ref message);
    }

    private bool Paste(Action pressPaste)
    {
        Wait(MonitorDelayMs);
        var restoreDelay = fetched ? BlindRestoreDelayMs : RestoreDelayMs;
        pressPaste();
        if (!Wait(FetchTimeoutMs, () => fetched))
        {
            return false;
        }

        Wait(restoreDelay);
        return true;
    }

    private bool TryOffer(out List<(uint Format, byte[] Data)> previous)
    {
        previous = [];
        if (!Open())
        {
            return false;
        }

        try
        {
            if (!TryRead(previous) || !EmptyClipboard())
            {
                return false;
            }

            SetClipboardData(UnicodeText, 0);
            // Haelt den Text aus Zwischenablageverlauf, Cloud und unserem Abgleich heraus.
            Put(RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing"), [1]);
            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    // false: Der Inhalt liesse sich nicht wiederherstellen.
    private static bool TryRead(List<(uint Format, byte[] Data)> contents)
    {
        var name = new char[256];
        var found = false;
        for (uint format = 0; (format = EnumClipboardFormats(format)) != 0;)
        {
            found = true;
            var formatName = new string(name, 0, GetClipboardFormatName(format, name, name.Length));
            // Dateien, die es nur im Quellprogramm gibt (Anhang aus Outlook, Inhalt einer ZIP-Datei).
            if (formatName == "FileContents")
            {
                return false;
            }

            if (!HandleFormats.Contains(format) && !SkippedFormats.Contains(formatName)
                && ToBytes(GetClipboardData(format)) is { } data)
            {
                contents.Add((format, data));
            }
        }

        return !found || contents.Count > 0;
    }

    private bool Restore(List<(uint Format, byte[] Data)> previous)
    {
        if (GetClipboardOwner() != Handle || !Open())
        {
            return false;
        }

        try
        {
            EmptyClipboard();
            foreach (var (format, data) in previous)
            {
                Put(format, data);
            }

            return true;
        }
        finally
        {
            CloseClipboard();
        }
    }

    // Ein anderes Programm haelt die Zwischenablage oft fuer einen Moment offen.
    private bool Open() => Wait(1000, () => OpenClipboard(Handle));

    // Bearbeitet dabei Nachrichten, sonst wartet ein Programm vergeblich auf den angekuendigten Text.
    private static bool Wait(int milliseconds, Func<bool>? until = null)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            Application.DoEvents();
            if (until?.Invoke() == true)
            {
                return true;
            }

            if (watch.ElapsedMilliseconds >= milliseconds)
            {
                return false;
            }

            Thread.Sleep(5);
        }
    }

    private static byte[]? ToBytes(nint handle)
    {
        var pointer = handle == 0 ? 0 : GlobalLock(handle);
        if (pointer == 0)
        {
            return null;
        }

        try
        {
            var data = new byte[GlobalSize(handle)];
            Marshal.Copy(pointer, data, 0, data.Length);
            return data;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    // Gelingt SetClipboardData, gehoert der Speicher Windows.
    private static void Put(uint format, byte[] data)
    {
        var handle = GlobalAlloc(GlobalMoveable, (nuint)data.Length);
        var pointer = GlobalLock(handle);
        if (pointer != 0)
        {
            Marshal.Copy(data, 0, pointer, data.Length);
            GlobalUnlock(handle);
            if (SetClipboardData(format, handle) != 0)
            {
                return;
            }
        }

        GlobalFree(handle);
    }

    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(nint owner);

    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    private static extern nint GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern uint EnumClipboardFormats(uint format);

    [DllImport("user32.dll", EntryPoint = "GetClipboardFormatNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClipboardFormatName(uint format, [Out] char[] name, int length);

    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    [DllImport("user32.dll")]
    private static extern nint GetClipboardData(uint format);

    [DllImport("user32.dll")]
    private static extern nint SetClipboardData(uint format, nint data);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalAlloc(uint flags, nuint size);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalFree(nint handle);

    [DllImport("kernel32.dll")]
    private static extern nint GlobalLock(nint handle);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(nint handle);

    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(nint handle);
}
