namespace YFRemote.Server.Services;

// Meldet, ob gerade mindestens ein autorisiertes Android-Geraet per USB-Kabel ueber ADB
// durchgeschleift ist (127.0.0.1:15050 -> PC-Port). Nur dann erlaubt /pair/usb die PIN-freie Kopplung.
public interface IUsbBridgeState
{
    public const int UsbDevicePort = 15050;

    bool HasConnectedUsbDevice { get; }
}
