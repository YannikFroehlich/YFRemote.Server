namespace YFRemote.Server.Models;

// Platform sagt dem Client, welche Aktionen die Gegenstelle ueberhaupt ausfuehren kann
// ("windows", "linux", "android") - der Remote-Tab blendet danach sein Layout um. Gamepad sagt,
// ob der Controller-Modus verfuegbar ist (nur Windows mit installiertem ViGEmBus-Treiber).
// MacAddress merkt sich die Android-App, um den PC spaeter per Wake-on-LAN zu wecken - im LAN ist
// sie ohnehin per ARP sichtbar, deshalb ohne Kopplung. MacAddressWireless: die Karte ist WLAN, dann
// klappt Wake-on-LAN meist nicht - die App weist darauf hin. Voicemeeter: installiert, der Client
// zeigt dann den Tab "Mixer". Name: der Rechnername, den die Android-App in "Steuern" statt der IP
// zeigt - im LAN ohnehin sichtbar (NetBIOS/mDNS). Screen: GET /screen gibt es, der Client zeigt
// dann den Tab "Bildschirm" - aeltere Server antworteten dort mit der Startseite. Audio: GET
// /screen/audio gibt es, der Tab zeigt dann den Schalter "Ton". Touch: die Aktion "touch" gibt es,
// der Tab zeigt den Schalter "Touch". HttpsPort: HTTPS ist eingeschaltet, der Client fuehrt ein
// iPhone ueber HTTP damit zur Zertifikatsinstallation und zur https-Adresse; null bei nur HTTP.
// Camera: /camera/ws gibt es, der Tab "PC" bietet "Handy als Webcam" an.
// Obs: OBS Studio ist eingerichtet (Konfigurationsordner gefunden), der Client zeigt den Tab "OBS".
// HomeAssistant: am PC eingerichtet, der Button-Editor zeigt den Schritt "Home".
public sealed record HealthResponse(
    string Status,
    string Service,
    string Platform,
    bool Gamepad = false,
    string? MacAddress = null,
    bool MacAddressWireless = false,
    bool Voicemeeter = false,
    string? Name = null,
    bool Screen = false,
    bool Audio = false,
    bool Touch = false,
    int? HttpsPort = null,
    bool Obs = false,
    bool VirtualDisplay = false,
    bool VirtualDisplayDriverInstalled = false,
    string[]? LanAddresses = null,
    bool Microphone = false,
    bool Camera = false,
    bool HomeAssistant = false);
