<p align="center">
  <img src="https://raw.githubusercontent.com/YannikFroehlich/YFRemote.Server/main/client/public/brand-mark.png" alt="YFRemote logo" width="160">
</p>

<h1 align="center">YFRemote</h1>

<p align="center">
  Turn a smartphone, tablet, or second computer into a keyboard-and-mouse remote control for a Windows PC.
</p>

<p align="center">
  <a href="https://github.com/YannikFroehlich/YFRemote.Server/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/YannikFroehlich/YFRemote.Server?label=Release&color=2ea44f"></a>
  <a href="https://github.com/YannikFroehlich/YFRemote.Server/actions/workflows/ci.yml"><img alt="Build status" src="https://github.com/YannikFroehlich/YFRemote.Server/actions/workflows/ci.yml/badge.svg"></a>
  <a href="https://github.com/YannikFroehlich/YFRemote.Server/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/YannikFroehlich/YFRemote.Server/total?color=blue"></a>
  <img alt="Platform" src="https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6?logo=windows&logoColor=white">
</p>

YFRemote turns a smartphone, tablet, or second computer into a remote control for
a Windows PC. It runs quietly in the taskbar's notification area and serves its
control UI over the local network through a browser — no app install required on
the controlling device.

```mermaid
flowchart LR
    A["📱 Smartphone / Tablet<br/>Browser UI"] -- "WebSocket (ws/wss)" --> B["🖥️ YFRemote Server<br/>Windows tray app"]
    B -- "SendInput" --> C["⌨️🖱️ Windows session<br/>Keyboard & mouse"]
```

## Features

- **Touchpad & keyboard** — mouse movement, clicks, and scrolling plus key presses
  and hotkeys via touch, low-latency over WebSocket.
- **Custom buttons & macros** — place your own buttons with key/hotkey actions
  freely on a grid; multi-step macros wait for the server's acknowledgement of
  each individual step. A key button can also be held down for as long as you touch it.
- **Phone as webcam** — use the phone's camera in Teams, Discord, and other apps on a Windows
  PC, with a choice of lens, zoom, brightness, resolution up to 1080p and frame rate up to 60. Needs
  OBS Studio installed there for its virtual camera.
- **Automation** — the PC runs your macros by itself: at a set time, when an app starts
  or ends, when a device connects or disconnects, or when the PC is locked or unlocked. A
  step can also send a message to your phone.
- **Layout profiles** — create and switch between multiple named button layouts
  right on the first page, for example one per game,
  share them between devices through the PC, or export/import them as JSON.
- **Screen view** — see the PC's screen live and control it by touch, mouse and
  keyboard, with sound, the phone as a microphone, clipboard and file transfer.
- **Second monitor (beta)** — a tablet or phone becomes an extended Windows
  monitor, at 60 Hz over Wi-Fi and up to 120 Hz over a USB cable. Uses the
  Parsec virtual display driver.
- **Drawing tablet (beta)** — a tablet with a pen works as a Windows Ink graphics
  tablet with pressure, tilt and eraser.
- **Voice commands** — "louder", "lock", "open Spotify" or the name of an own
  button or macro, matched on the device. Unknown phrases do nothing.
- **Phone notifications on the PC (Android app)** — shows the phone's
  notifications in Windows, with a reply field where the phone app offers one.
- **Home screen widgets (Android app)** — media controls, quick actions, PC status
  and own buttons, plus quick settings tiles.
- **Secure pairing** — connections require a PIN or a scanned QR code first;
  paired devices can be limited to single permissions or revoked at any time in the
  YFRemote window.
- **Optional HTTPS** — a self-issued local certificate authority, installable
  on a phone via a tray QR code, for a browser-warning-free connection.
- **Tray integration** — device address, PIN, paired devices, and updates from the
  notification area; double-clicking the tray icon opens a YFRemote window that shows
  and changes all of it in one place.
- **Automatic updates** — new versions from this repository's public GitHub Releases install
  by themselves while nobody uses YFRemote, or with one click on the PC or the phone. The
  optional YFRemote service does it without a Windows prompt.
- **Traceable diagnostics** — rotating log files that never contain PINs, tokens,
  or typed text, reachable from the "Einstellungen" page of the YFRemote window.
- **Controller mode** — turns the phone into a virtual Xbox 360
  controller for games; every connected device becomes its own player (up to 4
  on Windows).
  Presets for Xbox, PlayStation, Nintendo Switch and Retro (SNES) labels and
  layouts; every button and stick can be moved, resized or hidden.
  Windows needs the free [ViGEmBus](https://github.com/nefarius/ViGEmBus/releases/latest)
  driver once; the "Erweiterungen" page of the YFRemote window links to it while it is missing. Linux needs no
  driver, only the same `/dev/uinput` access as keyboard and mouse (rumble included, not yet verified on a real kernel).
- **OBS Studio** — an "OBS" tab starts and stops streaming and recording,
  pauses the recording, runs the replay buffer and saves replays, toggles the
  virtual camera, switches scenes, shows and hides sources of the current
  scene, and sets volume and mute of audio sources. Turn on OBS's
  built-in WebSocket server once (Tools → WebSocket Server Settings, OBS 28 or
  newer); YFRemote reads its port and password from OBS itself.
- **Home Assistant** — custom buttons, macros and automations switch lights,
  sockets, scenes and scripts, or dim a light ("movie night": dim the lights,
  sound to the TV, start the player). Connect it once in the YFRemote window
  under "Einstellungen" with the address and a long-lived access token.
- **Tell me when** — the "PC" tab sends one notification to the phone when a
  program ends (render, build, installer), a download is done, or CPU or GPU
  get too hot; with the Android app also while it is closed.
- **Wake-on-LAN (Android app)** — the YFRemote Android app remembers each PC's
  network adapter and can wake it from sleep with "Aufwecken" while it is
  offline. The PC must allow it once: in Device Manager, on the network
  adapter, enable "Wake on Magic Packet" and "Allow this device to wake the
  computer"; waking from shutdown also needs Wake-on-LAN enabled in the
  BIOS/UEFI. Works within the same network (Wi-Fi to a wired PC is fine).
- **Linux support (beta)** — a `uinput`-based input backend, verified end-to-end
  on x86_64; arm64 and the installed package are not yet verified
  (details in [`AGENTS.md`](AGENTS.md)). Clipboard sync needs `wl-clipboard`
  (Wayland) or `xclip` (X11) on the target; the volume and now-playing strip
  needs `pactl` and `playerctl`.

## Getting started

In-depth guides live in the [wiki](https://github.com/YannikFroehlich/YFRemote.Server/wiki) (German):

- [Installation](https://github.com/YannikFroehlich/YFRemote.Server/wiki/Installation) — requirements, download, install steps, uninstalling
- [Usage](https://github.com/YannikFroehlich/YFRemote.Server/wiki/Verwendung) — operation, connecting, updates
- [Troubleshooting](https://github.com/YannikFroehlich/YFRemote.Server/wiki/Fehlerbehebung) — solutions for common problems

All ready-to-run downloads (installer, MSI, Android APK) are on the
[latest GitHub Release](https://github.com/YannikFroehlich/YFRemote.Server/releases/latest);
the Android app and the installer are also in the [YFAppstore](https://apps.yfserver.de).
Short version: download and run the installer, then enter the PIN from the tray
menu on the controlling device — done. See [`CHANGELOG.md`](CHANGELOG.md) for what
changed in each version.

## Security

A device must pair once via a PIN before it can send control commands. The
current PIN is shown in YFRemote's tray menu (also available to copy, and
replaceable via "regenerate PIN"). A QR dialog opens the device address on the
mobile device and can optionally pre-fill the PIN in the URL fragment, without
transmitting it to the HTTP server. A new PIN is generated automatically after a
successful pairing. A device only receives a permanent token once its pairing
has been safely persisted; paired devices can be viewed and individually removed
on the "Dieser PC" page of the YFRemote window, or limited to individual permissions (media, mouse and
keyboard, screen, files, clipboard, notifications, PC and apps). A device
connected over the USB cable pairs without a PIN but has no access until it is
given permissions on the PC. Devices that have not connected for 90 days are unpaired
automatically (`PairingStorage:DeviceExpiry` in
`%LOCALAPPDATA%\YFRemote\settings.json`, `00:00:00` turns this off). The
Android app offers the same permissions, except notifications, under "Rechte" in
its paired-devices list and expires devices after 90 days as well. In the
client, the current device can also revoke its own
token server-side via "Unpair this device" in settings.

HTTPS is optional (port 5443) and switched on with "HTTPS verwenden" under
"Einstellungen" in the tray menu, which stores the choice in `%LOCALAPPDATA%\YFRemote\settings.json` and
restarts YFRemote; `Https:Enabled` in `appsettings.json` still works for
unattended setups. The server issues its own local certificate authority once
and signs a certificate for every local IPv4 address. "Zertifikat installieren..."
in the same place shows a QR code and instructions to trust it on Android or
iOS. Installing it is optional: without it the connection is still encrypted,
the browser just shows a warning you have to click through, and the service
worker stays unregistered. Note that on Android the QR code only downloads the
file — installing it is a separate step in the system settings. HTTP keeps
serving unchanged either way; enabling HTTPS changes the page origin, so paired
devices need to pair again.

Without HTTPS the browser refuses the microphone, the camera, and clipboard
access on a page served over a plain-HTTP LAN address — that is a browser rule
for insecure origins, not a setting, so dictation in the touchpad's text field
needs HTTPS (or the phone keyboard's own dictation, which is plain typing). The
YFRemote Android app is the exception: it recognizes speech itself and needs no
HTTPS for dictation.
Likewise, text or an image fetched from the PC's clipboard can only be copied with one tap
over HTTPS; over plain HTTP text is shown for you to select and copy manually, and an
image can be saved instead.

Still, only use YFRemote on a trusted private network, and don't forward port
`5050` (or `5443` with HTTPS enabled) to the internet on your router. See
[Security](https://github.com/YannikFroehlich/YFRemote.Server/wiki/Sicherheit) in
the wiki for details.

### Controlling other devices from this PC

The YFRemote window opens on "Fernzugriff", which lists other YFRemote devices:
PCs, Linux machines and phones or TV boxes running the Android app. Devices on
the same network show up under "Im Netzwerk gefunden" by themselves (YFRemote
answers a short UDP search on port 45050). The address field at the top takes
an address or device name for everything the search cannot reach, such as
guest networks, other subnets or VPNs. If a PC is not found, check that Windows
Firewall allows YFRemote on the private network. A click on a device (or
"Verbinden") shows its screen,
like Remote Desktop, by default across the whole monitor (the logo in the
picture leads back to the window; "Einstellungen" → "Im Vollbild starten"
switches that off). Pair it there with the PIN the device shows. A device
without screen view, such as a phone, opens its usual web interface.
If the device has "HTTPS verwenden" switched on, the window connects
encrypted: YFRemote remembers the device's certificate on first contact and
afterwards refuses any other one.

### Access from outside your home network

To reach the PC from a mobile network or another Wi-Fi, use a private VPN such
as [Tailscale](https://tailscale.com) instead of forwarding a port. Only your own
devices can then reach YFRemote, and nothing on your router is opened.

1. Install Tailscale on the PC and on the phone or tablet, and sign in to the
   same account on both.
2. Look up the PC's Tailscale address (`100.x.y.z`) in the Tailscale app.
3. Open `http://100.x.y.z:5050` (or `https://100.x.y.z:5443` with HTTPS) on the
   device and pair with the PIN as usual.

YFRemote needs no setting for this. It already listens on all network
interfaces, and the HTTPS certificate covers every local IPv4 address,
including the Tailscale one. The certificate does not cover Tailscale's
MagicDNS name, so use the IP address with HTTPS. Each address is its own page
origin with its own pairing: a device paired via the LAN address has to pair
once more via the Tailscale address. To pair only once, use the Tailscale
address at home too. If the page does not load, check that Windows Firewall
allows YFRemote on the Tailscale network. Wake-on-LAN does not work through
the VPN, so the PC has to be on.

## Diagnostics

YFRemote writes rotating runtime logs to `%LOCALAPPDATA%\YFRemote\Logs`. "Diagnoseordner
öffnen" on the "Einstellungen" page of the YFRemote window opens it directly. Logs rotate daily and at
10 MB; the newest 14 files are kept. PINs, tokens, and typed text are never
logged.

## Layout profiles

Custom buttons, macros, and their arrangement can be saved into named profiles
and switched between directly in the "Remote" tab. Settings lets you export all profiles as a JSON
file and import them again on another device. Or turn on "Layouts mit diesem PC
abgleichen" on each device: they then share their profiles through the PC. This
needs full access. An existing single layout is
automatically adopted as the "Default" profile on first launch.

## For developers

YFRemote lives entirely in this repository:

| Area | Location | Technology |
| --- | --- | --- |
| Server, tray app, installer, releases | Repository root | .NET (`net10.0-windows10.0.17763.0` / `net10.0`) |
| Control UI | [`client/`](client) | Angular 22, zoneless, signals |

Start the server:

```powershell
dotnet restore
dotnet test tests\YFRemote.Server.Tests\YFRemote.Server.Tests.csproj --configuration Release
dotnet run
```

Build the client and wire it into the server:

```powershell
cd client
npm ci
npm run build
cd ..
New-Item -ItemType Directory -Path wwwroot -Force | Out-Null
Copy-Item client\dist\YFRemote.Client\browser\* wwwroot -Recurse -Force
```

Details on the development environment, client integration, and endpoints live
in the wiki under
[Development](https://github.com/YannikFroehlich/YFRemote.Server/wiki/Entwicklung).
For the release process, see
[Release process](https://github.com/YannikFroehlich/YFRemote.Server/wiki/Release-Prozess)
in the wiki, as well as [`AGENTS.md`](AGENTS.md).
