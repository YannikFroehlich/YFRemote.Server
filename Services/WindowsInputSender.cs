using System.ComponentModel;
using System.Runtime.InteropServices;

namespace YFRemote.Server.Services;

public sealed class WindowsInputSender
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;

    private readonly object syncRoot = new();

    public void ExecuteSynchronized(Action action)
    {
        lock (syncRoot)
        {
            action();
        }
    }

    // Spiele lesen die Tastatur oft ueber DirectInput oder Raw Input und sehen dort nur den Scancode; ohne
    // ihn kaeme bei ihnen Taste 0 an. Die virtuelle Taste bleibt gesetzt, fuer alle anderen Programme
    // aendert sich nichts. Den Pfeil- und Navigationstasten fehlt bei MapVirtualKey das E0 (gemessen),
    // es waeren sonst die Tasten auf dem Ziffernblock.
    internal static (ushort ScanCode, uint Flags) ScanCodeFor(ushort virtualKey)
    {
        const ushort printScreen = 0x2C;
        var mapped = virtualKey == printScreen ? 0xE037 : MapVirtualKey(virtualKey, MapVirtualKeyToScanCodeEx);
        var isNavigation = virtualKey is >= 0x21 and <= 0x28 or 0x2D or 0x2E;
        var isExtended = isNavigation || mapped >> 8 == 0xE0;
        return ((ushort)(mapped & 0xFF), isExtended ? WindowsInputFlags.KeyEventExtendedKey : 0);
    }

    public void SendKeyboardInput(ushort virtualKey, bool keyUp)
    {
        var (scanCode, scanFlags) = ScanCodeFor(virtualKey);
        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    ScanCode = scanCode,
                    Flags = scanFlags | (keyUp ? WindowsInputFlags.KeyEventKeyUp : 0)
                }
            }
        };

        SendSingle(input, $"keyboard virtual key 0x{virtualKey:X2}");
    }

    public void SendUnicodeInput(char character, bool keyUp)
    {
        var input = new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = 0,
                    ScanCode = character,
                    Flags = WindowsInputFlags.KeyEventUnicode
                        | (keyUp ? WindowsInputFlags.KeyEventKeyUp : 0)
                }
            }
        };

        SendSingle(input, $"unicode character U+{(int)character:X4}");
    }

    public void SendMouseInput(int dx, int dy, int mouseData, uint flags)
    {
        var input = new Input
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MouseInput
                {
                    Dx = dx,
                    Dy = dy,
                    MouseData = mouseData,
                    Flags = flags
                }
            }
        };

        SendSingle(input, $"mouse flags 0x{flags:X}");
    }

    internal static int InputSize => Marshal.SizeOf<Input>();

    private static void SendSingle(Input input, string description)
    {
        // Eingaben an ein Admin-Fenster verwirft Windows ohne Fehler (UIPI) - auch Bewegungen, solange
        // es im Vordergrund ist (gemessen mit dem Task-Manager: der Zeiger blieb stehen, der Klick
        // ueber den Helfer traf dann die alte Stelle). Mit eingerichtetem Dienst gibt sie der
        // SYSTEM-Helfer ein. Ohne ihn melden nur Klicks, Rad und Tasten den Hinweis; Bewegungen
        // gehen wie bisher direkt raus, sonst kaeme der Hinweis bei jeder Bewegung.
        if (WindowsSecureDesktop.TargetIntegrityAbove(WindowsSecureDesktop.OwnIntegrity))
        {
            if (WindowsSecureDesktop.TrySendInput(ToBytes(input)))
            {
                return;
            }

            if (!IsMoveOnly(input))
            {
                throw new InputBlockedException(InputBlockedException.ElevatedWindowMessage);
            }
        }

        var sent = SendInput(1, [input], InputSize);
        if (sent == 1)
        {
            return;
        }

        var error = Marshal.GetLastWin32Error();
        // Sperrbildschirm oder UAC-Abfrage: mit eingerichtetem Dienst tippt der SYSTEM-Helfer dort.
        if (error == ErrorAccessDenied && WindowsSecureDesktop.TrySendInput(ToBytes(input)))
        {
            return;
        }

        throw Failure(error, $"SendInput failed for {description}.");
    }

    private static bool IsMoveOnly(Input input) =>
        input.Type == InputMouse
        && (input.Data.Mouse.Flags & ~(WindowsInputFlags.MouseEventMove | WindowsInputFlags.MouseEventAbsolute | WindowsInputFlags.MouseEventVirtualDesk)) == 0;

    private static byte[] ToBytes(Input input)
    {
        var bytes = new byte[InputSize];
        MemoryMarshal.Write(bytes, in input);
        return bytes;
    }

    internal static Exception LastWin32Failure(string message) => Failure(Marshal.GetLastWin32Error(), message);

    private static Exception Failure(int error, string message) =>
        error == ErrorAccessDenied ? new InputBlockedException() : new Win32Exception(error, message);

    private const int ErrorAccessDenied = 5;
    private const uint MapVirtualKeyToScanCodeEx = 4;

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;

        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;

        [FieldOffset(0)]
        public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;

        public int Dy;

        public int MouseData;

        public uint Flags;

        public uint Time;

        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;

        public ushort ScanCode;

        public uint Flags;

        public uint Time;

        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;

        public ushort ParamLow;

        public ushort ParamHigh;
    }
}

internal static class WindowsInputFlags
{
    public const uint KeyEventExtendedKey = 0x0001;
    public const uint KeyEventKeyUp = 0x0002;
    public const uint KeyEventUnicode = 0x0004;

    public const uint MouseEventMove = 0x0001;
    public const uint MouseEventLeftDown = 0x0002;
    public const uint MouseEventLeftUp = 0x0004;
    public const uint MouseEventRightDown = 0x0008;
    public const uint MouseEventRightUp = 0x0010;
    public const uint MouseEventMiddleDown = 0x0020;
    public const uint MouseEventMiddleUp = 0x0040;
    public const uint MouseEventWheel = 0x0800;
    public const uint MouseEventHWheel = 0x1000;
    public const uint MouseEventVirtualDesk = 0x4000;
    public const uint MouseEventAbsolute = 0x8000;
}
