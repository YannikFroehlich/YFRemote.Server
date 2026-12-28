# Changelog

All notable changes to YFRemote (Server, Client, tray app, and installer — released together
from this one repository) are documented here.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Version numbers,
however, are not chosen by hand: `auto-tag.yml` computes the next `X.Y.Z` from
[Conventional Commit](https://www.conventionalcommits.org/) prefixes on every merge to `main`
(`fix:` → patch, `feat:` → minor, `feat!:`/`BREAKING CHANGE:` → major, anything else → patch) and
`release.yml` publishes it automatically — see [AGENTS.md](AGENTS.md#release-automation). A
handful of versions below share an identical commit with their predecessor: those are the
release pipeline being re-run by hand (`workflow_dispatch`) to fix a packaging problem, not a
source change, and are noted as such instead of inventing a changelog entry for them.

## Keeping this file up to date

Add an entry under **[Unreleased]** in the same commit/PR that makes the change. Once that
change reaches `main` and the release pipeline tags a new version, `release.yml` opens a pull
request into `develop` that renames `[Unreleased]` to the new version number and its release
date and starts a fresh empty `[Unreleased]` above it; it merges itself once its checks pass.

## [Unreleased]

## [2.95.0] - 2026-12-28

### Added

- Phone as webcam: the Android app keeps sending the camera picture when you turn the phone's screen off or switch to another app. A notification shows that the camera is running and can stop it. With the screen off the app skips the preview, which saves more battery. Needs the new version of the Android app.

### Fixed

- Phone as webcam: a camera error while the picture was starting could crash the Android app instead of ending the webcam with a message, because parts of the start ran on the wrong thread.

## [2.94.0] - 2026-12-28

### Added

- "PC" tab: with two or more monitors, "Controls" lists each one with its name and resolution, like the
  Windows display settings. Each can be the main monitor, extend the desktop, duplicate one particular
  other monitor or be turned off. The select for the display mode of all monitors stays (Windows only).
- "Webcam" tab: resolutions above 1080p, up to what the phone's camera gives to apps: 1440p, 4K and,
  with the "HEVC Video Extensions" from the Microsoft Store on the PC, 8K. New sliders for brightness,
  contrast and saturation work on the finished picture, so they need no held exposure and also work in
  the browser. The Android app adds manual focus, image stabilization and anti-flicker (50/60 Hz).
  Needs the new version of the Android app.

### Changed

- Phone as webcam: the Android app now sends real video (H.264 from the phone's encoder chip) instead
  of single JPEGs. That needs a fraction of the Wi-Fi bandwidth at the same quality, so the picture
  drops out less and lags less. When the Wi-Fi gets tight, the quality goes down for a moment before
  pictures get lost. With an older app, an older PC or no decoder it still uses JPEG.
- "Webcam" tab: the former slider "Brightness" is now called "Exposure", because it sets the camera
  itself. Some phones only follow it while the exposure is held.
- "Screen" tab: with the phone keyboard open, the special keys (Ctrl, Alt, Win, Esc, …) and a field
  with what you typed now stand above the picture instead of behind the keyboard. The picture zooms
  in on the spot you tapped last, so the text field stays visible and readable while typing.
- "PC" tab: windows, alerts, processes and files now fold open and closed smoothly. The switch
  "Animations" in the settings still turns this off.
- Drawing tablet: undo, redo and eraser are hidden by default, since every drawing app has its own.
  "Zeichen-Tasten" in the menu brings them back, in the browser and in the Android app.

### Fixed

- Phone as webcam: the preview in the app no longer holds up the pictures for the PC, the phone's Wi-Fi
  no longer naps between pictures, and less data waits unseen in the phone's network buffer.
- "Screen" tab: less stutter over Wi-Fi. A change for the drawing tablet in early December had cut the
  reserve of pictures for this tab as well, so every short Wi-Fi hiccup froze the picture. The reserve
  is back (about 0.1 s) and small delays are caught up without a visible jump.
- Drawing tablet: slow slanted lines no longer look like stairs. The PC only takes whole pixels, so
  points closer together than that are now joined into longer, straighter steps.
- Drawing tablet: a hovering pen could get stuck until you drew once. YFRemote now waits the short
  time Windows needs between two pen reports and starts the pen afresh when Windows rejects one. The
  Android app also takes the pen away when Android does not report that it left the display.

## [2.93.0] - 2026-12-27

### Added

- "Webcam" tab: the phone as webcam moved out of the "PC" tab and got its own settings. Choose the
  lens (also the wide-angle cameras, where the phone lets apps use them), zoom, light, brightness and
  white balance, hold the exposure, mirror the picture, and set resolution (540p to 1080p), frame rate
  (15 to 60) and quality. The preview shows what the phone really sends. The settings are remembered.
  Most of them need the new version of the Android app.

### Changed

- Phone as webcam: when the PC cannot keep up, it now skips old pictures instead of falling behind.

### Fixed

- Android app: the status bar with clock and battery now has the same colour as the page, in every theme.

## [2.92.1] - 2026-12-26

### Fixed

- "Bildschirm" tab: after leaving the app and coming back, the picture could stay blurry although
  "Qualität" was still selected, until the quality was switched back and forth by hand. The app now
  reopens the video by itself about three seconds after returning.

## [2.92.0] - 2026-12-25

### Added

- Home Assistant in custom buttons, macros and automations: switch lights, sockets, scenes and scripts,
  or set a light's brightness. Connect it once in the YFRemote window under "Einstellungen" with the
  address and a long-lived access token; the token stays encrypted on the PC.
- "Sag mir Bescheid" in the "PC" tab: one notification on the phone when a program on the PC ends, a download
  is done, or CPU or GPU get too hot. The Android app shows it in the background too, if this PC is its
  "Synchronisierter PC".

### Changed

- Updated libraries, nothing looks or works differently: `Vortice` 3.9.0 (screen video), `QRCoder` 1.10.0,
  `WebView2` 1.0.4443.33 and `Serilog.Sinks.File` 8.0.0 on the PC, Ktor 2.3.13, OkHttp 4.12.1 and
  Kotlin 1.9.25 in the Android app, plus newer test and build tools (`vitest` 5, `jsdom` 31).

## [2.91.0] - 2026-12-25

### Added

- Updates without the Windows prompt: if YFRemote is installed for all users (`Program Files`) and the
  service "Sperrbildschirm und UAC vom Handy bedienen" is on, that service installs updates. One click on
  the update, then YFRemote restarts and is back, without any further question. The step to this version
  still asks once, because the old version installs it.
- Updates install by themselves as soon as nobody uses YFRemote: no device connected, no YFRemote window
  open, no automation running, no shutdown timer and no file waiting for a device. The switch "Updates
  automatisch installieren" in the YFRemote window turns this off.
- Updates from the phone: "Einstellungen" > "Verbindung" shows the version on the PC and installs a newer
  one. Only for devices with full access.
- Several files at once from the PC to the devices: "Dateien an Geräte senden..." takes more than one file,
  files can be dragged into the YFRemote window, and several files selected in the Explorer all arrive (only
  the last one did before). The device lists them and loads one or all.
- The folder for received files can be changed in the YFRemote window under "Dateien" and opened from there.
  Until now that needed an entry in the configuration.
- Automation: two new triggers, "Gerät trennt sich" (once the device has been gone for two minutes) and
  "PC wird gesperrt" (Windows).
- Own buttons and automations: the new step "Handy benachrichtigen" sends a message, for example "Render
  fertig" when a program ends. It appears on every connected device that may show notifications. The
  Android app shows it even while it is closed, if this PC is its "Synchronisierter PC".

### Changed

- Windows: long texts from the phone (50 characters and more) arrive in about half a second instead of
  letter by letter; 500 characters used to take about 15 seconds. YFRemote pastes them through the clipboard
  and then puts back what was there before, including formatted text, images and files. Where pasting does
  not work, it types the text as before.

### Fixed

- Windows: after a short interruption of the screen capture (for example a UAC prompt or a new screen
  resolution), the "Bildschirm" tab could stay on single images until it was opened again. Those need
  more Wi-Fi and processor time than the video. The tab now returns to the video on its own. The same
  goes for the second monitor and the drawing tablet.
- Own buttons: two quick taps on a macro ran it twice at the same time, which could mix up its keys.
  A second macro now waits until the running one has finished. This also applies to voice commands,
  home screen widgets and quick settings tiles.
- Android: the app's internal version number has room for 999 minor versions. Before, 2.100.0 and
  3.0.0 would have had the same number, and after 2.101.0 Android would have refused 3.0.0 as an
  older version.

## [2.90.0] - 2026-12-24

### Added

- Profiles on the first page: the "Remote" tab now has a profile picker and a "Neues Profil" button,
  for example for one profile per game. A new profile starts empty or as a copy of the current one.
  Existing profiles and buttons stay as they are.
- Own buttons can be held down ("Gedrückt halten" in the button editor): key and modifiers go down
  on touch and up on release, for example to look back in a racing game. Several buttons can be held
  at once. The PC releases the keys on its own when the connection is lost. Not available on the
  Android server, where such a button still taps.

### Fixed

- Windows: key presses now carry the scan code of the real key, so games that read the keyboard
  through DirectInput or Raw Input can recognize them. Arrow and navigation keys are no longer sent as
  their number pad twins.

## [2.89.1] - 2026-12-24

### Security

- Client: Angular 22.3.4 and updated build tools. This closes the known vulnerabilities in `vite`
  (critical), `domutils`, `parse5`, `css-what`, and `semver`; `npm audit` reports nothing any more.
  All of them were only in the build and test tools, not in the client that YFRemote ships.

## [2.89.0] - 2026-12-24

### Added

- Automation: the PC runs macros on its own, without a connected phone - at a time on chosen
  weekdays, when an app starts or ends, when a device connects, or when the PC is unlocked. Create
  them in the app under Settings > "Automatik"; the YFRemote window on the PC lists them on a new
  page, where they can be switched off or deleted. Needs full access.
- Phone as webcam (Windows): the "PC" tab streams the phone's camera to the PC, where Teams, Discord
  and other apps can select it as "OBS Virtual Camera". Front and back camera, zoom, and light. Needs
  OBS Studio installed on the PC, because its virtual camera is used; OBS itself does not have to run.
  In the Android app it works right away, in a browser it needs HTTPS.

## [2.88.1] - 2026-12-23

### Fixed

- Tab bar: the names "Zweiter Monitor (Beta)" and "Zeichentablett (Beta)" were cut off on tablets
  and wide windows.

### Changed

- README: describes the second monitor, drawing tablet, voice commands, phone notifications,
  widgets and per-device permissions, and no longer mentions a portable build.

## [2.88.0] - 2026-12-23

### Added

- If a view cannot be loaded, for example because the PC was updated while the page was open, a hint
  with a "Neu laden" button appears instead of an empty tab.

### Changed

- Settings tidied up: every change applies at once, there is no "Speichern" button any more. All
  options are switches in short groups, and the address of another server is folded away under
  "Verbindung".
- "PC" tab: the tiles use the full width, brightness, microphone, display and power mode are one
  group, and windows, processes and files can be folded in.
- "Tastatur" tab and button editor: keys are arranged like on a real keyboard, QWERTZ in German and
  QWERTY in English, with the usual key names.
- Tab bar: the selected tab always scrolls into view.
- Windows: the YFRemote window has separate pages for "Meldungen" and "Erweiterungen" (controller
  driver, monitor driver, temperatures). The tray menu is shorter: HTTPS, certificate and autostart
  are under "Einstellungen", drivers and the diagnostics folder are only in the window.

### Fixed

- Windows: every time a device opened the "Bildschirm" tab, about 55 MB of memory stayed occupied
  until YFRemote was restarted.
- Windows: a shutdown timer that fell due while the PC was asleep no longer shuts it down minutes
  after it wakes up.
- Windows: starting the second monitor twice in quick succession no longer leaves an extra monitor
  behind.
- Windows: a short Wi-Fi dropout no longer delays the phone microphone for the rest of the recording.
- Windows: if `settings.json` is locked for a moment, changing one setting no longer resets all others.
- The debug log no longer contains typed text.
- Saving the settings no longer interrupts a working connection.
- Tapping the phone microphone twice while it starts no longer opens a second one that no button
  could close.
- Dictation listens in the language of the interface instead of always German.
- "Folien" tab: "Beenden" also resets the laser pointer switch.
- Android: no crash when the remote view opens without an address, and widget macros stop at once
  when the PC closes the connection.

## [2.87.1] - 2026-12-23

### Fixed

- Windows: an error in the tray menu or the YFRemote window no longer ends the server. Until now
  Windows showed its ".NET" crash dialog, and "Beenden" there closed YFRemote without a trace. The
  error is now written to the diagnostics log and YFRemote keeps running. The log also records when
  the process ends without a regular shutdown.

## [2.87.0] - 2026-12-23

### Added

- "Bildschirm" tab: while "Ton" is on, a slider sets how loud the PC sound plays on this device. The
  PC's own volume stays as it is, and the device remembers the value.

### Changed

- "Bildschirm" tab tidied up:
  - The switches are grouped by input, sound and picture, all with an icon and a name. Volume,
    microphone level and mute have their own row, so nothing moves when they appear.
  - Phones show the picture first and the controls below it.
  - Wide windows show the whole picture instead of cutting it off at the bottom.
  - In fullscreen, the logo opens one panel with the same groups instead of loose round buttons, and
    hints no longer cover each other.
  - Until the first picture arrives, or while the PC shows its lock screen, a placeholder of the same
    size says so.

### Fixed

- "Bildschirm" tab: the microphone's mute button was an empty circle in fullscreen. It now has an
  icon.

## [2.86.7] - 2026-12-22

### Fixed

- Clipboard sync: text copied on the phone often did not reach the PC.
  - The Android app missed copies that an app only confirms with its own message, and copies followed
    by a notification within 100 ms.
  - A copy made while the PC was not reachable was lost. It is now sent as soon as the PC is back,
    for up to five minutes.
  - Copying the same text again was ignored, even when the PC held something else by then.
  - The Client treated a text as sent even when sending it had failed.
- Clipboard sync: what was copied on the PC while the phone slept now reaches the phone once it is
  connected again, and the phone reconnects as soon as its screen turns on or it is back on a network.
- The server log now names the device when it receives a text or image for the clipboard (never the
  content).

## [2.86.6] - 2026-12-22

### Fixed

- Button profiles could be lost after connecting to an Android device when 20 profiles existed or
  an own profile was named "Android". The Android profile no longer counts toward the limit or
  clashes with that name.
- Screen view and drawing tablet stayed on the slower JPEG stream for good when the video was
  restarted before its first frame, e.g. by changing the quality quickly.
- Android drawing tablet and second monitor: pen and touch stayed dead after the PC restarted, and
  a silent Wi-Fi loss froze the picture. The app now reconnects both, says what is wrong while the
  connection is down, and retries slowly when the PC refuses the device.
- The tray menu, the app window and the pairing QR code kept the address from the start of the app.
  They now follow network changes.
- Long texts: more than 500 characters from the touchpad's text field were rejected and lost,
  macros with long texts stopped early, and other input waited until the PC had finished typing.
  Mouse movement and everything that is not input now keeps working meanwhile; keys and clicks
  still wait so that they do not land in the middle of the text.
- Closing the "Zweiter Monitor" tab on one device removed the virtual monitor of another device.
  The tab now also notices when the PC has removed the monitor.

## [2.86.5] - 2026-12-22

### Fixed

- Clicking the "Datei empfangen" notification on the PC did nothing. It now opens the target folder
  in Explorer with the received file selected (REMOTE-19).

## [2.86.4] - 2026-12-21

### Fixed

- Phone/PC microphone over HTTPS failed with `ws-failed`: browsers and the Windows device
  window open the WebSocket over HTTP/2 (`CONNECT`), which `/microphone/ws` did not accept.

## [2.86.3] - 2026-12-21

### Fixed

- Screen tab microphone (`REMOTE-18`): while the microphone is on, the client now says which
  input to select on the PC (e.g. `CABLE Output`, `YFRemote-Mikrofon`). For other virtual
  devices such as Voicemeeter it names the playback device the audio is sent to.

## [2.86.2] - 2026-12-21

### Fixed

- Android Screen tab microphone (`REMOTE-17`): added a native Android microphone bridge
  (`window.YFRemoteMic`, `NativeMicrophoneStreamer`) using `AudioRecord` + OkHttp WebSocket with
  the pinned local CA (`PinnedCa`) so phone-to-PC microphone streaming works reliably over HTTPS,
  HTTP, and USB without hitting Android WebView's `getUserMedia`/TLS restrictions. Added
  `MODIFY_AUDIO_SETTINGS` permission, browser `getUserMedia` fallback constraints, diagnostic error
  codes in the client, and server-side rejection logging in `/microphone/ws`.

## [2.86.1] - 2026-12-21

### Fixed

- Screen tab microphone (`REMOTE-16`): the Android app (`RemoteWebActivity`) now handles
  `WebChromeClient.onPermissionRequest` for `RESOURCE_AUDIO_CAPTURE` on the paired device origin
  (requesting `RECORD_AUDIO` when needed), and the Windows desktop device window (`WebView2`) allows
  microphone access for the paired device, so tapping the microphone in the Screen tab no longer
  fails immediately. The client also distinguishes permission denial, missing microphone, and an
  already-active PC microphone, and falls back to the device's default `AudioContext` sample rate.
- Screen tab quality & monitor selectors (`REMOTE-16`): leaving and re-entering the Screen (or
  Drawing tablet) tab now reliably restores the selected picture quality and monitor in the `<select>`
  controls.

## [2.86.0] - 2026-12-19

### Added

- Voice commands (`REMOTE-10`): a microphone button in the header listens locally through the
  browser Web Speech API or the Android app's native speech bridge and matches spoken commands
  against custom buttons/macros (e.g. "Makro Filmabend"), built-in actions (e.g. "Lauter",
  "Sperren", volume, brightness, mic mute, shutdown timer), and launchable apps (e.g. "Öffne
  Spotify"). Unrecognized phrases trigger no action; irreversible power commands still ask for
  confirmation.

## [2.85.1] - 2026-12-16

### Fixed

- The pairing QR code no longer points at an address phones cannot reach. Since 2.84.0 any Ethernet
  adapter won over WLAN, even a VirtualBox host-only one, so scanning failed with "Zertifikat des PCs
  konnte nicht geprüft werden". Addresses with a default gateway now come first, and VirtualBox,
  VMware and Hyper-V adapters no longer count as a LAN cable.

## [2.85.0] - 2026-12-16

### Added

- Windows desktop app: dedicated **Treiber & Erweiterungen** card in *Einstellungen* (plus tray menu
  entry) showing live status and install/download buttons for **LibreHardwareMonitor** (CPU/GPU
  temperatures), **ViGEmBus** (controller driver), and **Parsec VDD** (virtual display driver).
- Android: expanded home-screen widgets (`REMOTE-14`) with two new reconfigurable widget types —
  **PC-Status** (CPU/GPU/RAM load and temperatures) and **Schnellaktionen** (lock, sleep, display
  off, shutdown, restart, Wake-on-LAN) — plus device selection, connection status with
  tap-to-reconnect, track/volume display in the media widget, responsive sizing, and Material You /
  light & dark themes.

## [2.83.0] - 2026-12-09

### Added

- Controller: own layout per game. In edit mode, "Nur für <Programm>" keeps the current layout for
  the program in front on the PC; other programs keep the general layout. Needs the automatic
  profile switch (Windows).
- Connection history per device: "Dieser PC" → "Gekoppelte Geräte" → "Verlauf..." lists the last 20
  connections with time and what the device used (media, mouse and keyboard, screen, ...). Kept in
  `history.json` next to `devices.json`; entries of unpaired devices go at the next start. The
  background connection of the Android app is not listed.
- Layout sync: when a device saves layouts, the PC tells its other connected devices, and they fetch them
  at once instead of on the next connect.

### Fixed

- Linux: typed text with umlauts, `ß`, `€` or emoji arrived incomplete, because uinput can only press
  US-layout keys. Such text is now pasted through the clipboard (Ctrl+V); the previous clipboard text
  comes back afterwards. Not in terminals, which paste with Ctrl+Shift+V.

## [2.82.0] - 2026-12-08

### Added

- Android app: quick settings tile "PC-Verbindung" turns the background connection to the PC on and
  off and shows its state. Press and hold it to open the settings.
- Reply to phone messages on the PC: if the phone app allows a reply in its notification (WhatsApp,
  SMS and others), the Windows notification has a text field and "Senden". It also works later from
  the notification center while YFRemote is running. If the phone does not confirm the reply,
  YFRemote says so. Needs the new version on the PC and the phone, and Windows 10 1903 or newer.
- Custom buttons and macros have a new step type "PC": switch the audio output, display mode,
  brightness of all displays, power mode and microphone mute, lock the PC or turn the display off.
  On Linux only the audio output and locking.

## [2.81.0] - 2026-12-08

### Added

- Android app: the permanent "Verbunden mit ..." notification has a "Stoppen" button. It turns the
  background connection to the PC off, like "Verbindung ausschalten" in the settings. It stays off
  until you turn it on again there.

## [2.80.0] - 2026-12-08

### Added

- Layout sync: with "Layouts mit diesem PC abgleichen" (settings, "Layouts") on, devices share their
  profiles, buttons and macros through the PC. Off by default, full access only. If both sides
  changed, the app asks which layouts to keep.
- Android as the target: permissions per device, like on the PC. "Gekoppelte Geräte" → "Rechte" grants
  media, mouse and keyboard, screen, files, clipboard and "Gerät und Apps" separately. Devices with
  "Nur Medien" or full access keep it.

### Fixed

- Android as the target: after unpairing a device or changing its permissions, the server left the
  connection half open until the other side gave up. It now closes at once.

### Security

- Clipboard sync no longer sends content that a password manager marked as confidential (Windows,
  Linux and the Android app). Fetching the clipboard by hand ("Vom PC holen") still works.

## [2.79.0] - 2026-12-08

### Added

- Permissions per device: the YFRemote window on the PC ("Dieser PC" → "Gekoppelte Geräte" →
  "Berechtigungen...") now grants media, mouse and keyboard, screen, files, clipboard, notifications
  and "PC und Programme" separately. "Nur Medien" and "Vollzugriff" stay as shortcuts. The list also
  shows whether a device last connected over USB or WLAN. The web client only shows permitted tabs.

### Security

- A device newly paired over the USB cable no longer gets full access without a PIN: any app on the
  phone could request that. It now starts without any access, says so on its screen, and waits for
  permissions from the PC, which shows a notification. At most five such devices can wait at a time.
  Devices that are already paired keep their access.
- Android emulators and devices connected through wireless debugging no longer count as USB devices.

### Fixed

- Android screen mirroring on Android 14+: sharing stopped as soon as a second stream was opened
  (reconnect, rotation, quality change, screenshot). Video and JPEG now share one `VirtualDisplay`.
  While one device watches the video, other devices get `503` instead of a second picture.
- Unpairing a device or setting it to "Nur Medien" now also ends its running screen video and audio
  streams (Windows and Android), not only its `/ws` connection.
- The web client notices a dead connection (for example lost WLAN) after about 13 seconds and
  reconnects. Before, it could keep showing "verbunden" for minutes.
- After a PIN lockout has expired, a device has five attempts again. Before, every further typo
  locked it again at once (Windows, Linux and Android).
- Android: the list of paired devices is also kept as `devices.json.bak`, so a damaged
  `devices.json` no longer loses all pairings.
- Two simultaneous uploads with the same file name no longer fail or delete each other's file.
- Mouse button stuck after dragging on 120 Hz displays: the limit per connection is now 300 instead
  of 120 messages per second, and releases (`mouseUp`, lifted touch or pen) are never dropped.

## [2.78.0] - 2026-12-07

### Added

- Android server screen mirroring ("Bildschirm" tab when controlling an Android device): opt-in
  "Bildschirm freigeben" toggle under **Freigeben** using `MediaProjection` (`FOREGROUND_SERVICE_MEDIA_PROJECTION`),
  serving hardware-encoded H.264 fMP4 over `GET /screen/video` (`Fmp4Writer.kt`), JPEG fallback/screenshots
  over `GET /screen`, `GET /screen/monitors`, and direct tap/long-press/drag interaction via
  `screenClick` and `screenMove` (`YFRemoteAccessibilityService`).

### Fixed

- Settings → **Tabs** when connected to an Android server: hide PC-only tabs (`Zweiter Monitor (Beta)`,
  `Zeichentablett (Beta)`, `Controller`, `Mixer`, `OBS`) instead of offering switches for them,
  label the system tab `Gerät`/`Device` consistently with the tab bar, and keep up/down reordering
  aligned with the filtered rows.

## [2.77.1] - 2026-12-06

### Added

- Second Monitor mode ("Zweiter Monitor (Beta)" tab on Windows PCs, hidden by default under "Tabs"
  like Drawing Tablet, Slides, Gamepad, and OBS): turn a phone, tablet, or second device into a
  true extended Windows monitor powered by the WHQL-signed Parsec Virtual Display Driver
  (`WindowsVirtualDisplayService`, `GET/POST/DELETE /display/virtual`, `/display/virtual/heartbeat`,
  `POST /display/virtual/configure-120hz`). Runs at 60 Hz over Wi-Fi and up to 120 Hz over USB
  cable (including native Android 120 Hz `MediaCodec -> SurfaceView` fullscreen playback via
  `YFRemoteDisplay` / `TabletActivity` and low-latency WebCodecs `<canvas>` playback in the web
  client with live FPS badge), supports configurable position (left/right/above/below primary
  monitor) and resolution presets, automatically registers 120 Hz custom modes in
  `HKLM\SOFTWARE\Parsec\vdd` without reboot, scales DXGI `AcquireNextFrame` wait timeout to the
  target frame interval (`8 ms` at 120 Hz), bundles `parsec-vdd-setup.exe` in Windows releases for
  automatic installation on first install, and offers one-click driver & 120 Hz setup actions.

## [2.76.0] - 2026-12-06

### Added

- Native 120 Hz Drawing Tablet mode on Android (`TabletActivity`, `GET /screen/video/raw`): streams
  raw scrcpy-style 12-byte framed H.264 packets at up to 120 fps (`fps=30..120` also supported on
  `GET /screen/video`) straight into Android hardware `MediaCodec` (`KEY_LOW_LATENCY = 1`,
  `KEY_PRIORITY = 0`) bound directly to a 120 Hz `SurfaceView`, and sends native 240 Hz `MotionEvent`
  S-Pen batches over `TCP_NODELAY` WebSocket without WebView buffering.
- Automatic USB cable connection (Windows & Android): when an Android device with USB debugging is
  plugged into a Windows PC, `WindowsUsbBridgeService` automatically sets up an ADB reverse tunnel
  (`127.0.0.1:15050 -> PC port`), the Android app's "Steuern" tab automatically shows a
  "USB-Kabel" card to connect directly over USB alongside Wi-Fi, and USB connections pair
  automatically via `POST /pair/usb` without requiring a 6-digit PIN.
- Drawing tablet mode ("Zeichentablett (Beta)" tab on Windows PCs, hidden by default under "Tabs"
  like Slides, Gamepad, and OBS): turn a tablet with an S-Pen or stylus
  into a Windows Ink graphics tablet with 1024 pressure levels, tilt, hover, barrel button, and
  eraser. Displays the live PC screen behind the drawing area by default with a toggle to switch it
  off for a pure low-latency drawing pad in the monitor's aspect ratio, batches coalesced 120-240 Hz
  pen points per frame (`penPoints`), and adds quick Undo, app-aware Redo (`Ctrl+Shift+Z` for
  creative apps like Krita/Photoshop/GIMP/Blender/Affinity/Inkscape/Figma, `Ctrl+Y` elsewhere), and
  Eraser controls, adjustable pressure curves (soft/linear/firm), optional S-Pen
  side-button-as-eraser, and two-finger canvas zoom/scroll.
- Android app: disables Android 14+ WebView auto-handwriting so S-Pen strokes draw cleanly instead
  of opening stylus text input.

### Changed

- Drawing tablet & screen view: automatically run the Screen tab ("Bildschirm") at 120 Hz with
  low-latency WebCodecs canvas decoding when connected over USB (`127.0.0.1:15050`), decode the
  H.264 stream with WebCodecs (`VideoDecoder`, `optimizeForLatency: true`) directly onto a
  desynchronized `<canvas>` when available (with automatic fallback to tightened low-latency
  MediaSource), flush S-Pen moves immediately without waiting for `requestAnimationFrame`, switch
  the drawing tablet component to `OnPush` change detection, and trim server-side H.264 video
  buffering to 1 frame with `0` B-frames.

### Fixed

- Windows USB bridge (`WindowsUsbBridgeService`): start the ADB daemon via `adb start-server`
  without redirected stdio pipes (avoiding Windows handle-inheritance hangs and timeouts killing
  `adb fork-server`), set `adb.exe`'s working directory outside the Velopack install directory so
  updates/reinstalls are never locked, and automatically restore `adb reverse` tunnels if the ADB
  daemon is restarted externally.
- Drawing tablet / Windows pen injection: offset synthetic pen coordinates by `SM_XVIRTUALSCREEN` /
  `SM_YVIRTUALSCREEN` so pen input lands on the selected monitor even when another monitor sits to
  the left or above the primary display.
- Drawing tablet: throttle pen batches and two-finger scroll messages to 16 ms (~60 messages/s while
  keeping all coalesced 120-240 Hz pen points) so 120 Hz tablets no longer hit the server's
  120 messages/s rate limit and drop cursor moves.

## [2.75.0] - 2026-12-05

### Changed

- Android app: background sync (clipboard, phone notifications, battery level, and "Gerät klingeln
  lassen") now connects to exactly one PC that you explicitly choose in the new Settings view
  (gear icon at the top right). Opening another PC under "Steuern" no longer affects which PC is
  synced.
- Android app: the permanent background notification now clearly shows which PC is connected
  ("YFRemote – Verbunden mit <PC>") or connecting, and tapping it opens the Settings view directly.
- Android app: background clipboard sync ("Zwischenablage abgleichen") now also syncs images in
  both directions (PC ↔ phone), with a thumbnail preview in the "Am PC kopiert" notification and
  automatic PNG conversion for WebP/HEIC images copied on Android.
- Windows & Android: forwarded phone notifications ("Benachrichtigungen an PC") now display the
  originating Android app's logo (e.g. WhatsApp) in the Windows toast notification instead of the
  generic YFRemote icon.

## [2.74.2] - 2026-12-01

### Fixed

- Android app: after an app update, "Im Hintergrund erreichbar" (ringing, notifications to the PC,
  clipboard sync) only ran again once you opened the app. It now restarts by itself after an update,
  like after a phone restart.

## [2.74.0] - 2026-11-30

### Added

- Android app, "Steuern" → "Im Hintergrund erreichbar", modeled on Microsoft Phone Link. Both options
  work over the background connection to the paired PCs:
  - "Benachrichtigungen senden" shows the phone's notifications on the PC as Windows notifications.
    You can switch them off in the YFRemote window under "Benachrichtigungen vom Handy". This needs
    notification access on the phone.
    - Dismissing one on either side removes it on the other as well.
    - "Apps auswählen" picks which apps send theirs to the PC.
  - The PC shows the phone's battery level and whether it is charging, in the device list of the
    YFRemote window and in the tray tooltip.
  - "Zwischenablage abgleichen" syncs the clipboard without opening the "Bildschirm" tab. Text copied
    on the PC lands on the phone right away, with a short "Am PC kopiert" notification. Text copied
    on the phone goes to the PC silently when you tap "Kopieren", so Ctrl+V on the PC pastes it. The
    phone-to-PC direction needs the YFRemote accessibility service, because Android blocks reading
    the clipboard in the background. A copy by keyboard shortcut is not noticed. Only text is synced
    this way.
  - Its permanent notification now says "YFRemote läuft im Hintergrund" and lists what is active.
- Android app: the devices under "Steuern" can be reordered. Press and hold a device, then drop it
  on another one to put it there; the app remembers the order. With TalkBack, the same is available
  as "Nach oben verschieben" / "Nach unten verschieben".

### Fixed

- "Fernzugriff": if the device window cannot load its WebView2 component, it now shows a message
  "Das Gerätefenster konnte nicht geöffnet werden" and closes, instead of the Windows crash dialog,
  and the next "Verbinden" tries again instead of failing the same way until YFRemote restarts. The
  release build now also stops before publishing if that component is missing from the package.

## [2.73.1] - 2026-11-27

### Fixed

- "Fernzugriff" in the installed app: "Verbinden" crashed the device window with "Unable to load DLL
  'WebView2Loader.dll'", because the installer package did not contain that DLL next to the program.
  It only worked in a development build. The package ships it again, so the device window opens.

## [2.73.0] - 2026-11-26

### Added

- Device window of the desktop app: the screen view's own toolbar has a "Trennen" button, so the
  connection can be closed in fullscreen too, where the window's toolbar is hidden. It only shows
  inside the desktop app.

### Fixed

- App window: moving the mouse quickly over the paired devices on "Dieser PC" no longer makes the
  list flicker, with rows or badges briefly blank. The list is double-buffered and repaints only the
  row the mouse leaves and the one it enters.

## [2.72.0] - 2026-11-26

### Changed

- The app window is built around remote screen access: "Steuern" is now "Fernzugriff" and the window
  always opens there. An address field at the top connects straight to an address or device name
  (replacing the "Gerät hinzufügen..." dialog), a click anywhere on a device card opens its screen,
  and devices found in the network connect with one click instead of "Hinzufügen" first. The device
  window has a slim toolbar with "Vollbild", "Neu laden" and "Trennen"; "Im Browser öffnen" moved to
  the device card's menu. The window no longer remembers the last page.

### Fixed

- App window: the descriptions under the switches in "Einstellungen" wrap instead of running out of
  the card, "Meine Geräte" on "Steuern" no longer leaves an empty row below the device cards, and
  the list of paired devices on "Dieser PC" is as tall as its entries instead of scrolling inside
  the scrolling page. Page titles line up with the cards below them.

## [2.71.0] - 2026-11-24

### Added

- "Steuern" works like Remote Desktop: "Verbinden" (formerly "Öffnen") goes straight to the
  device's screen, and by default the window fills the whole monitor without a frame. The logo in
  the picture leads back to the window. "Einstellungen" → "Andere Geräte steuern" → "Im Vollbild
  starten" switches the fullscreen start off. Needs this version on the controlled device too; an
  older one or a device without screen view opens the remote control as before.

## [2.70.1] - 2026-11-23

### Fixed

- The app window on a 4K TV with high Windows scaling: the sidebar, its page buttons and the
  text widths now grow with the scaling instead of staying at 100 % sizes, so page names and
  hints are no longer cut off or squeezed. The same applies to the dialogs and the device window.

## [2.70.0] - 2026-11-23

### Added

- "Steuern" opens devices with "HTTPS verwenden" switched on encrypted. YFRemote remembers the
  device's certificate the first time it sees it and from then on only accepts that one; the card
  and the device window show "verschlüsselt". A device that was used unencrypted before asks for
  its PIN once more after the switch.

### Fixed

- "Steuern": the "Öffnen" and "Hinzufügen" buttons on the device cards had a dark rectangle around
  their rounded edges, and "Hinzufügen" was grey on grey. Both now sit cleanly on the card, and
  "Hinzufügen" uses the blue accent like "Öffnen".

## [2.69.1] - 2026-11-23

### Fixed

- "Steuern" → "Im Netzwerk gefunden" found no Windows PC: the search used UDP port 5050, which
  Windows itself already occupies (service "Plattformdienst für verbundene Geräte"), so YFRemote
  could not answer there. The search now runs on port 45050. Devices need this version or newer
  to find each other.
- The YFRemote window on a 4K TV or monitor with high Windows scaling (200-300 %): the window now
  fits the screen instead of reaching past its bottom edge, and the columns of "Gekoppelte Geräte"
  are no longer a third as wide as intended. The device window and the QR code dialog fit the screen
  the same way.

## [2.69.0] - 2026-11-23

### Added

- YFRemote on Windows is now a proper app window with a sidebar: "Steuern", "Dieser PC" and
  "Einstellungen". Starting YFRemote from the Start menu opens the window; when Windows starts it,
  it stays quietly in the notification area. Starting it again while it runs brings the window to
  the front instead of the "läuft bereits" message.
- New page "Steuern": control other YFRemote devices (PCs, Linux, the Android app) from this PC.
  Devices on the same network are found automatically; others can be added by address. A device
  opens in its own window with its usual web interface and pairs with its PIN as in the browser.
- "Dieser PC" shows the pairing QR code right next to the PIN.
- The Android app finds YFRemote devices on the network too ("Steuern" → "Im Netzwerk gefunden"),
  and is found by them while its server runs.

## [2.68.2] - 2026-11-21

### Fixed

- Clipboard sharing from a Windows PC: something copied on the PC now reaches your device within a
  tenth of a second instead of up to a second, so pasting right after switching over finds it.
  The PC checks a cheap change counter that often and reads the clipboard only when it moved.

## [2.68.1] - 2026-11-21

### Fixed

- "Bildschirm" tab over plain HTTP (and in Safari): Ctrl+V in the picture pasted the PC's old
  clipboard instead of what was copied on your own device, because the "Zwischenablage" switch
  needed HTTPS. Ctrl+V takes what you copied from the browser's paste event, which needs no HTTPS,
  so the switch now works there too. Only text copied on the PC reaching your device still needs
  HTTPS.

## [2.68.0] - 2026-11-21

### Added

- "Bildschirm" tab with a mouse: only one pointer, like Parsec. While the mouse is over the
  picture, the PC leaves its pointer out of the picture, and your own pointer takes the PC
  pointer's shape (text cursor, hand, resize arrows, ...), so it moves without delay. Outside the
  picture the PC pointer shows again. Windows PCs only.

### Fixed

- "Bildschirm" tab on a desktop: a PC with a 4K monitor or TV looked blocky at "Qualität". The
  picture is four times the pixels of 1080p, but the video bitrate stopped at 40 Mbit/s; it may
  now go up to 64 Mbit/s and still drops on its own when the Wi-Fi cannot keep up.

## [2.67.0] - 2026-11-21

### Added

- Desktop use of the "Bildschirm" tab: with the new "Zwischenablage" switch in its toolbar (the
  same setting as "Zwischenablage automatisch abgleichen", HTTPS and a Chromium browser needed),
  the clipboard is shared with the PC like in a remote desktop app, now also for images in both
  directions. Ctrl+V (and Ctrl+Shift+V) in the picture first sends what this device copied,
  including files copied in the Explorer, which are uploaded and pasted on a Windows PC. Files dragged onto the picture are
  uploaded and put on the PC's clipboard, so Ctrl+V pastes them into any folder or chat there.

### Fixed

- The "Bildschirm" tab on a desktop: "Leistung", "Ausgeglichen" and "Qualität" gave the same
  blurry picture, because the resolution was capped at the screen's pixel density (1 on most
  monitors) and the video at 1080p. Each level now asks for more pixels than the view, and a
  computer with a mouse gets up to the PC's full resolution with a matching bitrate.

## [2.66.4] - 2026-11-21

### Fixed

- The lock-screen/UAC service now comes back after an app update. Velopack ended it right after
  the update, and it stayed off until the next restart of Windows.

## [2.66.3] - 2026-11-21

### Fixed

- With the lock-screen/UAC service set up, the mouse can now be moved over administrator windows such
  as the Task Manager. Before, the pointer stood still, and a click hit the old position, which often
  minimized the Task Manager through its taskbar button.

## [2.66.2] - 2026-11-20

### Fixed

- The "Bildschirm" tab wakes a display that the Windows power settings switched off, instead of only
  showing the hint, and keeps the display on and the PC awake while a device is watching.
- The hints for the lock screen and the UAC prompt now point to the switch "Sperrbildschirm und UAC
  vom Handy bedienen" in the YFRemote window, which makes both (and administrator windows such as
  the Task Manager) usable from the device.

## [2.66.1] - 2026-11-19

### Changed

- Folien, Controller und OBS sind in der Tab-Leiste anfangs aus und lassen sich in den Einstellungen unter „Tabs“ einschalten. Wer dort schon etwas gespeichert hat, behält seine Auswahl. Ein Layout-Profil, das beim Programmwechsel einen dieser Tabs öffnen soll, tut das erst, wenn der Tab eingeschaltet ist.

## [2.66.0] - 2026-11-19

### Added

- Die Tab-Leiste lässt sich anpassen: In den Einstellungen unter „Tabs“ schaltest du jeden Tab an oder aus und verschiebst ihn mit den Pfeilen nach oben oder unten; „Standard wiederherstellen“ holt die ursprüngliche Reihenfolge zurück. Remote bleibt immer an. Tabs, die der Server gerade nicht hat (etwa OBS ohne OBS Studio am PC oder der Controller ohne Treiber), stehen trotzdem in der Liste und erscheinen, sobald es sie gibt. Die Einstellung gilt pro Gerät und Browser.

### Changed

- Die Einstellungen sind in Bereiche aufgeteilt – Verbindung, Bedienung, Tabs, Aussehen und Layouts – statt einer langen Liste. Ist Host oder Port ungültig, färbt sich der Reiter „Verbindung“, auch wenn gerade ein anderer Bereich offen ist.

## [2.65.0] - 2026-11-19

### Added

- OBS Studio lässt sich vom Handy steuern: Im neuen Tab „OBS“ startest und beendest du Stream und Aufnahme (mit Laufzeit), pausierst die Aufnahme, startest den Replay-Puffer und speicherst ein Replay, schaltest die virtuelle Kamera, wechselst Szenen, blendest Quellen der aktuellen Szene ein und aus und regelst Lautstärke und Stummschaltung der Audioquellen. Eigene Buttons im Remote-Tab können OBS-Schritte haben (Szene wechseln, Stream oder Aufnahme starten/stoppen/umschalten, Replay speichern, Audioquelle stumm schalten), etwa ein Knopf pro Szene wie bei einem Stream Deck. Der PC verbindet sich dafür selbst mit dem WebSocket-Server von OBS (ab OBS 28 eingebaut, unter Werkzeuge → WebSocket-Servereinstellungen einschalten) und liest Port und Passwort aus der OBS-Einstellung. Geräte mit „Nur Medien“ sehen den Tab nicht. Pausieren geht nur, wenn OBS es zulässt – bei der Aufnahmequalität „Wie Stream“ nicht.

### Fixed

- Client: Im Vollbild der Bildschirm-Ansicht sind die Ränder neben oder über und unter dem PC-Bild jetzt schwarz statt in der Hintergrundfarbe der App.

## [2.64.1] - 2026-11-19

### Fixed

- Client: Die Bildschirm-Ansicht im Vollbild ist am Computer wieder scharf. Das Bild wurde in der Breite der Seite (höchstens 960 px) geholt und dann auf den ganzen Bildschirm hochgezogen, egal welche Qualität eingestellt war.

## [2.64.0] - 2026-11-19

### Added

- Client: Die Bildschirm-Ansicht lässt sich am Computer wie ein Remote-Desktop bedienen. Der Zeiger am PC folgt der Maus, linke, rechte und mittlere Taste gehen einzeln durch (Doppelklick, Ziehen), das Mausrad scrollt und Strg + Rad zoomt. Nach einem Klick ins Bild gehen Tasten und Kürzel der echten Tastatur an den PC. Im Vollbild fangen Chrome und Edge dafür auch Esc, Alt+Tab und die Windows-Taste ab.

## [2.63.0] - 2026-11-19

### Added

- Server: Mit dem Schalter „Sperrbildschirm und UAC vom Handy bedienen“ kommen Klicks und Tasten jetzt auch in Fenstern an, die als Administrator laufen, z. B. im Task-Manager. Ohne den Schalter zeigt das Handy dort einen Hinweis, statt Klicks stillschweigend zu verlieren.

## [2.62.0] - 2026-11-19

### Added

- Server: Neuer Schalter „Sperrbildschirm und UAC vom Handy bedienen“ im YFRemote-Fenster (standardmäßig aus, nur bei Installation unter „Program Files“). Ein Windows-Dienst zeigt dann auch Sperrbildschirm und UAC-Abfragen in der Bildschirm-Ansicht und nimmt dort Maus und Tastatur an – zum Entsperren oder Bestätigen vom Handy aus.
- Bildschirm-Ansicht mit „Touch“: Ein Stift kommt am PC als echter Windows-Stift an – mit Schweben, Druck, Neigung, Seitentaste und Radierer, z. B. zum Zeichnen in OneNote oder Krita.
- Client: In der Bildschirm-Ansicht klickt Antippen mit gedrückter Seitentaste des Stifts rechts.

### Changed

- Android: Unter „Steuern“ trennt ein Umschalter „Unverschlüsselt | Verschlüsselt“ die Geräte nach HTTP und HTTPS, sodass derselbe PC nicht zweimal in einer Liste steht. Gibt es nur eine Sorte, bleibt die Liste wie bisher.

### Fixed

- Client: Der Mauszeiger folgt einem schwebenden Stift jetzt auch, solange dessen Seitentaste gedrückt ist (z. B. S Pen).

## [2.61.0] - 2026-11-19

### Added

- Client: In der Bildschirm-Ansicht folgt der Mauszeiger am PC einem schwebenden Stift (z. B. S Pen), ohne dass er das Display berührt. Antippen und Ziehen mit dem Stift klicken und ziehen wie bisher.

## [2.60.0] - 2026-11-18

### Added

- Client: Beim Senden einer Datei zeigt das Touchpad den Fortschritt in Prozent mit Balken ("Datei wird gesendet … 42 %"). Der Upload läuft dafür über `XMLHttpRequest` statt `fetch`, weil nur das den Upload-Fortschritt meldet.

### Changed

- Dateien vom Gerät an den PC (und an den Android-Server) dürfen jetzt bis zu 2 GB groß sein statt 200 MB (`FileTransfer:MaxFileSizeBytes`).

### Fixed

- Server: Uploads über 128 MB scheiterten trotz höherem Limit, weil ASP.NET jeden Formularteil zusätzlich auf 128 MB begrenzt (`FormOptions.MultipartBodyLengthLimit`). Diese Grenze folgt jetzt `FileTransfer:MaxFileSizeBytes`.
- Client: Eine zu große Datei meldet "Datei ist zu groß (max. 2 GB)." statt nur "Datei konnte nicht gesendet werden."
- Client: Im Touchpad haben "An PC senden"/"Vom PC holen" (und Verlauf, Inhalt der PC-Zwischenablage, Einfügefeld, Status- und Fehlermeldungen) wieder Abstand zur Trennlinie der Textzeile darüber; die Meldungen haben außerdem seitlich Abstand zum Kartenrand.

## [2.59.0] - 2026-11-18

### Added

- Windows: Eigenes YFRemote-Fenster mit Status, Adresse, PIN und QR-Code, einer Tabelle der gekoppelten Geräte (verbunden/zuletzt gesehen, Zugriff, Kopplungsdatum - klingeln lassen, "Nur Medien", "Vollzugriff", entkoppeln), Datei senden, HTTPS, Autostart, Zertifikat, Controller-Treiber, Diagnoseordner und Updates. Es öffnet sich per Doppelklick auf das Tray-Symbol oder über "YFRemote öffnen..." im Tray-Menü und aktualisiert sich laufend. Aussehen wie Weboberfläche und Android-App: dunkle Karten, Pillen-Knöpfe mit Akzentverlauf, Schalter statt Häkchen, dunkle Titelleiste. Die Fenster "QR-Code zum Verbinden" und "Zertifikat installieren" haben dasselbe Aussehen bekommen, ebenso das Tray-Menü (dunkel, runde Ecken unter Windows 11, blaue Haken) und alle Rückfragen und Fehlermeldungen des Tray-Programms (eigener Dialog statt der Windows-Meldungsbox). Nur "YFRemote läuft bereits" und der Startfehler bleiben bewusst Windows-Meldungen.
- Windows: Im YFRemote-Fenster lässt sich jede Art von Tray-Meldung einzeln abschalten - Start, Update verfügbar, Datei empfangen/gesendet, Zwischenablage, weitergeleitete Benachrichtigungen, Bildschirm- und Tonübertragung, Ausschalt-Timer und Bestätigungen eigener Aktionen. Die Auswahl steht in `%LOCALAPPDATA%\YFRemote\settings.json` und übersteht Updates. Der Doppelklick öffnete bisher die Weboberfläche im Browser, das geht jetzt über "Im Browser öffnen". "Gekoppelte Geräte" im Tray-Menü öffnet ebenfalls das Fenster statt des bisherigen Auswahldialogs.

## [2.58.1] - 2026-11-18

### Fixed

- Client: Zahlen mit Nachkommastellen stehen auf Deutsch mit Komma ("0,8 %", "8,5 / 15,8 GB", "12,3 Mbit/s", "-6,5 dB") statt mit Punkt - im Tab "PC", im Mixer, beim Dateiangebot, im Knopf-Editor und in den Einstellungen. Auf Englisch bleibt der Punkt.
- Gekoppelte Geräte laufen nicht mehr ab, solange sie verbunden sind - am PC und in der Android-App. Bisher zählten die 90 Tage ab dem Verbindungsaufbau, sodass ein ununterbrochen verbundenes Gerät (etwa ein Wandtablet) danach neu koppeln musste. Jetzt zählen sie ab dem Trennen.

## [2.58.0] - 2026-11-18

### Added

- Bildschirm-Ansicht auf dem iPhone: Mit iOS 17.1 oder neuer kommt der PC-Bildschirm als flüssiges H.264-Video (über `ManagedMediaSource`) statt als einzelne JPEG-Bilder, sofern der PC einen Hardware-Encoder hat.
- Client: Die Tabs "Folien" und "Bildschirm" sowie der Controller halten den Bildschirm des Handys wach (Screen Wake Lock API, iPhone ab iOS 16.4, Chrome auf Android). Ohne Berührung sperrte sich das Handy bisher nach der Auto-Sperrzeit, mitten im Vortrag oder beim Zuschauen. Die Android-App-WebView kennt die API nicht; dort ändert sich nichts.
- README: Anleitung für den Zugriff von unterwegs über ein privates VPN wie Tailscale, statt einen Port im Router freizugeben.

### Fixed

- Controller auf dem iPhone: Statt "Vollbild wird auf diesem Gerät nicht unterstützt" zeigt der Safari-Tab jetzt, wie es geht (Teilen → "Zum Home-Bildschirm"). In der Home-Bildschirm-App, die den Bildschirm ohnehin füllt, entfällt der Hinweis.
- Tab "PC": Die Netzwerk-Kachel zeigt keinen leeren Balken mehr, der nie gefüllt wurde - sie hat keinen Prozentwert.
- Tab "PC": Die Prozessliste zeigt die CPU-Last mit einer Nachkommastelle. Auf einem ruhigen PC standen bisher alle Prozesse auf "0 %".
- Bildschirm-Ansicht: Mit eingeschaltetem Ton melden die Lautstärketasten nicht mehr "Action failed". Lautstärke und Mixer am PC funktionieren währenddessen wieder.
- Fernbedienung bearbeiten: Die Ablage mit den ausgeblendeten Knöpfen liegt nicht mehr über den unteren Reihen des Rasters, wenn der Platz auf dem Handy knapp ist.
- Tray: Beenden, der Neustart nach "HTTPS verwenden" und ein Update zeigen nicht mehr die Meldung "YFRemote konnte nicht gestartet werden" mit "The CancellationTokenSource has been disposed".
- Tests: Die Server-Tests schreiben ihre Logs in ihren eigenen Temp-Ordner (neuer Schlüssel `Diagnostics:LogDirectory`) statt nach `%LOCALAPPDATA%\YFRemote\Logs`, wo sie bei 14 behaltenen Dateien die Logs des installierten Servers verdrängt haben.
- Explorer-Menü "An YFRemote-Geräte senden": Ist die Named Pipe belegt, wartet YFRemote kurz und versucht es erneut, statt in einer Endlosschleife zu hängen. Die Server-Tests hängen deshalb nicht mehr, während YFRemote auf demselben Rechner läuft, und schicken keine Testdatei mehr an den laufenden Server.
- Tray: Der Schalter "HTTPS verwenden" gilt auch, wenn YFRemote mit Kommandozeilen-Argumenten startet (zum Beispiel `dotnet run -- Server:Port=5060`). Bisher hatte dann `appsettings.json` Vorrang vor der gespeicherten Einstellung. Die Server-Tests lesen außerdem nicht mehr die echte `settings.json` (neuer Schlüssel `UserSettings:FilePath`).

## [2.57.0] - 2026-11-16

### Added

- iPhone: Die Einstellungen führen über `http://` Schritt für Schritt zu HTTPS: Profil laden, installieren, Vertrauen einschalten, zur `https://`-Adresse wechseln. Der Server liefert das Zertifikat dafür zusätzlich als iOS-Konfigurationsprofil (`/ca.mobileconfig`), und `/health` meldet den HTTPS-Port.
- iPhone: Ein einmaliger Hinweis empfiehlt im Safari-Tab "Zum Home-Bildschirm", weil Safari die Kopplung sonst nach 7 Tagen ohne Besuch vergisst.

### Changed

- Windows-Installer im Aussehen von YFRemote: Der Assistent (`.msi`, mit Wahl von Installationsart und Zielordner) zeigt Logo und Farben der App und begrüßt und verabschiedet mit eigenen Texten. Das Fenster von `Setup.exe` zeigt beim Installieren das Logo statt eines leeren Fortschrittsbalkens.

### Fixed

- iPhone: Die Bildschirmtastatur verdeckt keine Felder und Knöpfe mehr. Die App und Dialoge enden über der Tastatur, weil Safari dafür weder das Layout noch `dvh` verkleinert.
- iPhone: Uhr und Akku oben bleiben in der Homescreen-App auch im hellen Modus lesbar. Ein dunkler Streifen liegt hinter der weißen Statusleiste.
- iPhone: Wischen vom linken oder rechten Rand auf Touchpad und Controller blättert in Safari nicht mehr zurück oder vor.
- iPhone: Bleibt der Verbindungsaufbau zweimal ohne jede Antwort hängen (nach der Rückkehr aus dem Hintergrund), bietet die App "Neu laden" an. Laut WebKit-Fehlerbericht hilft dann nur das.
- Bildschirm-Ansicht: Der Schalter "Touch" in der Leiste hat jetzt ein Symbol wie die anderen Schalter. Im Vollbild war er bisher eine leere Taste.
- iPhone: Safari vergrößert die Seite nicht mehr beim Antippen eines Eingabe- oder Auswahlfelds. Auswahlfelder nutzen überall die Schrift der App statt einer Serifenschrift.
- iPhone: Was das Gerät nicht kann, steht jetzt sichtbar da statt still zu fehlen: "Vibration bei Tastendruck" und der automatische Zwischenablage-Abgleich sind ausgegraut mit "Auf diesem Gerät nicht unterstützt", und der Controller meldet fehlendes Vollbild und fehlende Vibration (Rumble) in seiner Statuszeile.
- iPhone: Der Vollbild-Knopf der Bildschirm-Ansicht ist jetzt auch auf dem iPhone da. Weil Safari dort kein echtes Vollbild kennt, füllt die Ansicht den ganzen sichtbaren Bereich ohne Kopfzeile und Tabs, mit dem Logo zum Aufklappen der Optionen wie im Vollbild. In der Homescreen-App und quer gehalten ist das praktisch Vollbild, im Safari-Tab bleiben dessen Leisten.
- iPhone: Der Mikrofon-Knopf im Touchpad erscheint über `http://` wieder und zeigt den HTTPS-Hinweis. Safari 26 blendet die Spracherkennung dort ganz aus, der Knopf fehlte deshalb ohne Erklärung.
- iPhone: "Gerät klingeln lassen" ist hörbar, sobald die Seite einmal angetippt wurde. Der PC-Ton der Bildschirm-Ansicht spielt auch bei eingeschaltetem Stummschalter.
- Verbindung: Ein Verbindungsaufbau ohne Antwort bricht nach 8 Sekunden ab und versucht es neu. Nach der Rückkehr in die App wird sofort neu verbunden. iOS ließ den Aufbau nach dem Hintergrund bisher endlos bei "Verbinde..." hängen.

## [2.56.0] - 2026-11-16

### Added

- Einstellungen, "Darstellung": Der neue Schalter "Animationen" (standardmäßig an) schaltet alle Bewegungen der Oberfläche ab. Tabs, Dialoge und Tasten erscheinen dann sofort. "Bewegung reduzieren" des Geräts gilt wie bisher in jedem Fall.

### Changed

- Animationen folgen jetzt der Bedienung:
  - Beim Tabwechsel kommt der neue Inhalt von der Seite, auf der sein Tab liegt, wie beim Wischen. Bisher kam jeder Tab von unten.
  - Die Remote-Tasten laufen nur noch beim Start als Welle ein, nicht mehr bei jeder Rückkehr in den Tab.
  - Der Name des offenen Tabs klappt weich auf, statt zu springen.
  - Das Verbindungsmenü klappt aus der Statusanzeige auf und dorthin wieder zu.
  - Mit "Bewegung reduzieren" des Geräts waren die Remote-Tasten beim Start kurz unsichtbar, weil ihre Verzögerung blieb. Jetzt erscheinen sie sofort.

- Fernbedienung aufgeräumt, damit auf dem Handy mehr Platz für die Tasten bleibt:
  - Kopf: Die eigene Zeile mit der aktiven Adresse ist weg. Die Statusanzeige zeigt verbunden den Namen des Rechners, z. B. "YUNNIK-LAPTOP". Ein Tippen darauf öffnet ein kleines Menü mit der Adresse, "Neu verbinden" und "Verbindung trennen". Auf dem Handy steht im Kopf nur noch das Logo.
  - Tabs: Nur der offene Tab zeigt seinen Namen, die anderen nur ihr Symbol. So passen alle Tabs nebeneinander, auch "Mixer", den man bisher erst durch Wischen fand.
  - Medienleiste: Sie hat jetzt eigene Tasten für "Vorheriger", "Play/Pause" und "Nächster". Ein Tippen auf das Lautsprecher-Symbol schaltet stumm. Auf dem Handy steht der Titel in einer eigenen Zeile.
  - Remote-Tab: Play, Leiser, Lauter, Stumm, Vorheriger und Nächster sind aus dem Standardlayout verschwunden, weil die Medienleiste sie schon hat. Ruhemodus, Neustart, Herunterfahren, Sperren, Bildschirm aus und Timer stecken jetzt hinter einer Taste "Energie", die sie in einem Dialog anbietet, mit derselben Rückfrage wie bisher. Wer das Standardlayout nie verändert hat, bekommt das neue automatisch. Ein angepasstes Layout bleibt, wie es ist, und erhält nur die Taste "Energie" dazu. "Zurücksetzen" im Bearbeiten-Modus führt zum neuen Standard. Die ausgeblendeten Tasten lassen sich dort einzeln wieder einblenden.

### Fixed

- Dateiangebot: Ein angenommenes oder abgelehntes Angebot tauchte wieder auf, sobald die Seite neu geladen wurde, solange es am PC noch galt (10 Minuten). In der Android-App passierte das bei jedem Öffnen der Fernbedienung. Das Gerät merkt sich jetzt, welches Angebot erledigt ist.
- Android-App, "Gerät klingeln lassen": Lief der Weckerton beim ersten Mal nicht an und kam das Klingeln ein zweites Mal, blieb die Wecker-Lautstärke nach "Stopp" auf Maximum. Jetzt kommt die ursprüngliche Lautstärke zurück.
- Das Verbindungsmenü unter der Statusanzeige schließt jetzt auch mit Escape, wenn der Fokus noch auf der Statusanzeige liegt.

## [2.55.0] - 2026-11-16

### Added

- Einstellungen, "Profile und Sicherung": Der neue Schalter "Profil passend zum Programm am PC wechseln" ist standardmäßig aus und nur mit einem Windows-PC verfügbar. Ist er an, ordnet man jedem Layout-Profil Programme zu, z. B. "VLC media player", oder übernimmt das Programm, das gerade vorne ist. Kommt eines davon am PC nach vorne, wechselt der Remote-Tab auf dieses Profil. Unter "Dazu diesen Tab öffnen" kann ein Profil zusätzlich einen Tab öffnen, z. B. für ein Spiel den Controller oder für PowerPoint die Folien. Ist keines mehr vorne, kehren das vorige Profil und der vorige Tab zurück. Ein Profil, das man von Hand wählt, bleibt stehen, bis ein anderes Programm nach vorne kommt. Während man Buttons bearbeitet, wechselt das Profil nicht.
- Tray: "Gerät klingeln lassen" lässt ein verbundenes Gerät klingeln, bis man dort "Klingeln beenden" tippt. In der Android-App klingelt es mit dem Weckerton und voller Lautstärke, auch wenn das Handy lautlos ist, und lässt sich in der Benachrichtigung stoppen. Im Browser piept die offene Seite und vibriert. Das Gerät muss dafür verbunden sein, also die Fernbedienung offen haben.
- Android-App, Tab "Steuern": Mit "Im Hintergrund erreichbar" klingelt "Gerät klingeln lassen" auch, wenn die App geschlossen ist. Der Schalter ist standardmäßig aus und bleibt nach einem Neustart des Handys an. Die App hält dafür eine Verbindung zu jedem gekoppelten PC offen, was etwas Akku kostet, und zeigt eine dauerhafte, stille Benachrichtigung. Über diese Verbindung schickt der PC nur das Klingeln, keine Medienmeldungen.
- Tab "Bildschirm": Mit dem Schalter "Touch" kommen die Finger als echte Touch-Eingabe am PC an statt als Maus. Windows erkennt damit seine eigenen Gesten: Zoomen mit zwei Fingern, Wischen, Wischen vom Rand, langes Drücken. Bis zu 10 Finger, nur mit einem Windows-PC.
- Android-App: Eigene Buttons der Fernbedienung gibt es jetzt als Widget ("YFRemote Button") und als Schnellkachel ("YFRemote 1" bis "3") – z. B. "PC sperren" oder ein Makro, ohne die App zu öffnen. Welcher Button, wählt man beim Ablegen des Widgets bzw. beim ersten Tippen auf die Kachel (ändern: lange drücken). Die Buttons übernimmt die App, sobald man die Fernbedienung des Geräts einmal verlässt.
- Explorer: Rechtsklick auf eine Datei → "An YFRemote-Geräte senden" bietet sie allen gekoppelten Geräten an, wie "Datei an Geräte senden..." im Tray. Unter Windows 11 steht der Eintrag unter "Weitere Optionen anzeigen". Läuft YFRemote nicht, startet es dafür. Nur in der installierten Version.

### Fixed

- Tab "Bildschirm": Das H.264-Bild läuft flüssiger. Die Aufnahme wartete zwischen zwei Bildern mit dem groben 15,6-ms-Takt von Windows und verpasste dadurch an einem 60-Hz-Monitor immer wieder ein Bild (bisher gemessen 36-46 statt 60 Bilder/s). Sie wartet jetzt mit einem genauen Zeitgeber auf einen festen 60-Hz-Takt. Auflösung und Bitrate bleiben gleich.

## [2.54.0] - 2026-11-15

### Security

- Tab "Bildschirm": Holt ein Gerät den PC-Ton, ohne dass schon das Bild läuft, meldet der PC das jetzt im Infobereich ("PC-Ton wird übertragen"). Bisher gab es die Meldung nur für das Bild, der Ton ließ sich unbemerkt mithören.

### Added

- Controller-Modus unter Linux: Vibration. Lässt ein Spiel den virtuellen Controller vibrieren, vibriert das Handy wie bisher schon unter Windows. Noch nicht auf einem echten Linux-System geprüft.
- Tab "PC": Schalter für das Mikrofon des PCs (stumm oder an), mit Anzeige des aktuellen Stands. Nur Windows.
- Tab "PC": Anzeigemodus umschalten wie mit Win+P (Nur PC-Bildschirm, Duplizieren, Erweitern, Nur zweiter Bildschirm). Nur Windows.
- Tab "PC": In der Fensterliste lässt sich der Prozess eines Fensters sofort beenden, für Programme, die hängen. Ungespeicherte Änderungen gehen dabei verloren, deshalb fragt der Client vorher nach.
- Tab "PC": "Dateien vom PC" zeigt die Dateien im Empfangsordner des PCs und lädt sie aufs Gerät, ohne dass sie jemand am PC anbieten muss. Jeder Abruf meldet sich am PC im Infobereich.
- Tab "PC": Prozessliste mit den Programmen, die gerade am meisten CPU und Arbeitsspeicher brauchen, auch ohne eigenes Fenster. Jeder Prozess lässt sich nach Rückfrage beenden. Windows und Linux.
- Tab "PC": Freier Speicher je Laufwerk und der aktuelle Netzwerkdurchsatz (Download und Upload). Windows und Linux.
- Tab "Bildschirm": "Foto" speichert ein Bildschirmfoto des PCs in voller Auflösung auf dem Gerät.

## [2.53.0] - 2026-11-12

### Added

- Android-App: "Teilen" schickt Dateien, Fotos, Links und Text aus jeder App an einen PC. Dateien landen im Empfangsordner des PCs, ein Link öffnet sich dort im Browser, anderer Text in der Zwischenablage. Mit mehreren Geräten fragt die App, wohin. Das geht mit jedem Gerät, das in der App mit "Gerät merken" gekoppelt und seitdem einmal geöffnet wurde.
- Android-App: Medien-Widget für den Startbildschirm mit Leiser, Zurück, Abspielen/Pause, Weiter und Lauter für das zuletzt geöffnete Gerät, ohne die App zu öffnen. Ein Tipp auf den Namen öffnet das Gerät.
- Timer: Statt Herunterfahren kann der Timer den PC auch in den Ruhemodus schicken oder den Bildschirm ausschalten. Der Timer-Button öffnet dafür einen Dialog mit Minuten und Aktion statt der bisherigen Eingabeaufforderung.
- Benachrichtigungen: "Am PC entfernen" im Banner einer weitergeleiteten Windows-Benachrichtigung entfernt sie auch im Info-Center des PCs.
- Tab "PC": Der Windows-Energiemodus (Beste Energieeffizienz, Ausbalanciert, Beste Leistung) lässt sich umschalten. Er erscheint, solange am PC der Energiesparplan "Ausbalanciert" aktiv ist, wie in den Windows-Einstellungen.
- Tab "PC": Regler für die Helligkeit, für das eingebaute Laptop-Display und für externe Monitore, die DDC/CI können (in den Monitoreinstellungen meist abschaltbar). Bildschirme ohne beides bekommen keinen Regler.

## [2.52.0] - 2026-11-12

### Changed

- Tab "Bildschirm": Gedrehte Monitore (Hochformat) laufen jetzt auch als H.264-Video statt als JPEG, also flüssiger und mit weniger Datenverkehr. Kann der Grafiktreiber das Bild nicht drehen, bleibt es bei JPEG.

### Fixed

- Tab "Bildschirm": Lief das Video schon und lieferte der PC danach kein Video mehr (etwa nach einem Update auf eine ältere oder andere Version, oder bei einem Monitor, den er nicht als Video kann), blieb das letzte Bild stehen. Jetzt wechselt der Tab auf Einzelbilder.

## [2.51.0] - 2026-11-10

### Added

- Tab "Bildschirm": Zwei Finger funktionieren jetzt wie auf einem Touchpad. Verschieben scrollt am PC, wenn die Seite selbst nichts zu scrollen hat (auch im Vollbild), und Spreizen zoomt am PC mit Strg + Mausrad, etwa in Chrome. Der Mauszeiger springt dafür unter die Finger.
- Tab "Bildschirm": Bei offener Tastatur gibt es eine Leiste mit Strg, Alt, Win, Esc, Tab, Pfeiltasten und Entf. Strg/Alt/Win rasten bis zur nächsten Taste ein, auch für einen getippten Buchstaben (Strg+C).
- Tab "PC": Fenster lassen sich in der Fensterliste minimieren und schließen. Schließen wirkt wie das X am Fenster, die App fragt also noch nach ungespeicherten Änderungen.
- Tab "PC": Ein Laptop zeigt jetzt seinen Akku (Ladestand, am Netz oder nicht).
- Einstellungen: "Windows-Benachrichtigungen anzeigen" zeigt neue Benachrichtigungen des PCs ein paar Sekunden lang im Client an. Der PC meldet das beim Einschalten im Infobereich.
- Zwischenablage: Die letzten 10 Texte vom PC stehen im Zwischenablage-Menü unter "Verlauf" und lassen sich kopieren oder wieder an den PC senden. Sie liegen nur im Speicher, nicht im Browser.

### Changed

- Build: Angular auf 22.2.5 aktualisiert (CLI und Build-Werkzeug 22.2.6), nur Fehlerbehebungen von Angular.

### Removed

- Tab "Bildschirm": Das Bild selbst lässt sich nicht mehr zoomen. Zwei Finger zoomen stattdessen am PC.

## [2.50.3] - 2026-11-10

### Fixed

- Tab "Bildschirm": Ohne H.264 (JPEG-Modus) erholt sich das Bild jetzt nach einem WLAN-Wechsel von selbst. Hängende Abrufe werden nach 10 s abgebrochen und neu gestartet, statt das Bild für immer einzufrieren.

## [2.50.2] - 2026-11-09

### Changed

- Tab "Bildschirm": Gedrehte Monitore (Hochformat) werden schneller übertragen. H.264 bleibt ihnen vorerst verschlossen, sie laufen weiter als JPEG.

## [2.50.1] - 2026-11-09

### Fixed

- Tab "Bildschirm": Der Ton eines 5.1- oder 7.1-Geräts enthält jetzt auch Center und Surround, also etwa die Sprache in Filmen, statt nur vorne links und rechts.
- Tab "Bildschirm": Auf virtuellen Anzeigen wie der von Parsec läuft das Bild flüssiger, weil nicht mehr jeder Abruf über eine halbe Sekunde auf ein Bild wartet, das nie kommt.
- Android-App: Medien-Apps, die ihr Cover nur als Adresse angeben, zeigen jetzt ebenfalls ein Cover.
- Android-App: Der QR-Code eines PCs mit HTTPS funktioniert jetzt auch mit geändertem `Server:Port`.

### Security

- Build: `undici` auf 7.30.2 aktualisiert, das fünf bekannte Schwachstellen behebt. Es wird nur von `jsdom` in den Client-Tests genutzt und nicht ausgeliefert.

## [2.50.0] - 2026-11-06

### Fixed

- Web-Oberfläche: Kommen im Tab "Bildschirm" länger als 3 Sekunden keine Daten vom PC, weist ein Hinweis darauf hin, dass das Bild nicht aktuell ist. Nach 10 Sekunden verbindet sich das Video neu, statt auf einen toten Strom zu warten.

### Changed

- Windows: Die automatische Bitrate im Tab "Bildschirm" tastet sich an einer knappen Verbindung immer seltener nach oben, statt alle gut 20 Sekunden kurz zu stocken.
- Web-Oberfläche: Im Vollbild des Tabs "Bildschirm" verdecken die Schalter das Bild nicht mehr. Es bleibt nur das App-Logo, Tippen klappt die Optionen auf, Ziehen verschiebt es.

## [2.49.0] - 2026-11-06

### Fixed

- Reißt die Verbindung mitten im Ziehen ab, bleibt die Maustaste am PC nicht mehr gedrückt, auch beim Touchpad. Ein weggebrochenes WLAN fällt dem PC dafür jetzt nach spätestens einer Minute auf; das Gerät verbindet sich danach neu.
- Windows: Ist der Bildschirm des PCs aus oder gesperrt, zeigt der Tab "Bildschirm" einen Hinweis statt eines veralteten Bildes und schaltet von selbst aufs Video, sobald der Bildschirm wieder an ist.
- Web-Oberfläche: Über dem Bild im Tab "Bildschirm" scrollen zwei Finger die Seite, solange nicht gezoomt ist.

### Added

- Windows: Der Tab "Bildschirm" passt die Video-Bitrate selbst an die Verbindung an. Bei schwachem WLAN sinkt die Bitrate statt der Bildrate, die gewählte Stufe gilt als Obergrenze.
- Web-Oberfläche: Im Tab "Bildschirm" zoomen und verschieben zwei Finger das Bild, ein Finger zieht am PC mit gedrückter linker Maustaste, zum Beispiel Fenster oder Markierungen. Tippen und langes Drücken klicken weiterhin, auch im Zoom an der richtigen Stelle.
- Windows: Mit mehr als einem Monitor erscheint im Tab "Bildschirm" eine Monitor-Auswahl. Bild, Mauszeiger und Tipps gelten dann für den gewählten Monitor, das Gerät merkt sich die Wahl. Gibt es den Monitor nicht mehr, nimmt der PC den Hauptmonitor.

### Changed

- Windows: Der Tab "Bildschirm" überträgt jetzt ein H.264-Video vom Hardware-Encoder der Grafikkarte statt einzelner JPEG-Bilder. Am Entwickler-PC (Intel UHD, 1080p) kostet ein Bild rund 3 ms statt rund 20 ms Prozessorzeit, und statt rund 36 MBit/s bei 30 JPEG-Bildern pro Sekunde fließen rund 5 MBit/s bei rund 40 Videobildern pro Sekunde. Ohne Hardware-Encoder und im iPhone-Safari, das kein MediaSource kennt, bleibt es automatisch bei JPEG.

## [2.48.1] - 2026-11-04

### Fixed

- Web-Oberfläche: Im Tab "Bildschirm" öffnet der Schalter "Tastatur" jetzt zuverlässig die Handy-Tastatur, ohne zusätzliches Eingabefeld; jeder Buchstabe geht sofort an den PC, die Eingabetaste schickt Enter. Schließt man die Tastatur, geht der Schalter von selbst aus. Bisher blieb die Tastatur auf Android oft zu.
- Web-Oberfläche: Im Tab "Mixer" ragen Apps mit langem Namen (z. B. "VB-AUDIO Virtual Audio Device Mixing Console Application") nicht mehr rechts über den Bildschirm hinaus; der Name wird gekürzt, und alle Karten samt Schieberegler passen wieder in die Breite.

## [2.48.0] - 2026-11-03

### Added

- Web-Oberfläche: Der Tab "Bildschirm" hat jetzt die Schalter "Ton", "Tastatur" und "Vollbild". "Ton" spielt den Ton des PCs auf dem Gerät ab (unkomprimiert, etwa 1,5 MBit/s im WLAN). "Tastatur" blendet unter dem Bild ein Feld ein und öffnet die Handy-Tastatur; jeder Buchstabe geht sofort an den PC, die Eingabetaste schickt Enter. "Vollbild" zeigt nur noch das Bild, quer gedreht; die Schalter schweben dann als Symbole über dem Bild.

### Changed

- Web-Oberfläche: Der Tab "Bildschirm" läuft deutlich flüssiger, mit 30 Bildern pro Sekunde und mehr statt bisher etwa 5 bis 10. Der PC nimmt den Bildschirm jetzt über die Grafikkarte auf (DXGI Desktop Duplication) statt über GDI, und das Gerät holt zwei Bilder gleichzeitig ab. Steht das Bild still, schickt der PC deutlich weniger. Neben den Schaltern wählt man "Leistung" (mehr Bilder, gröber), "Ausgeglichen" oder "Qualität" (schärfer, mehr WLAN); das Gerät merkt sich die Wahl.

## [2.47.1] - 2026-11-03

### Fixed

- Android-App: Nach dem einmaligen Erlauben von "Unbekannte Apps installieren" lädt das Update gleich weiter. Bisher musste man danach "Installieren" ein zweites Mal antippen.

## [2.47.0] - 2026-11-03

### Added

- Web-Oberfläche: Im Tab "Bildschirm" klickt ein Tipp ins Bild an genau dieser Stelle am PC, langes Drücken klickt rechts. Der Mauszeiger springt dabei dorthin.

## [2.46.0] - 2026-11-03

### Added

- Web-Oberfläche: Neuer Tab "Bildschirm" zeigt den Hauptbildschirm des Windows-PCs live auf dem Gerät, samt Mauszeiger (bis zu etwa 10 Bilder pro Sekunde, je nach WLAN weniger). Das Bild kommt nur, solange der Tab offen und die App im Vordergrund ist. Am PC meldet das Tray "Bildschirm wird übertragen", sobald ein Gerät nach einer Pause wieder zusieht. Geräte mit "Nur Medien" bekommen den Tab nicht; bei einer UAC-Abfrage oder auf dem Sperrbildschirm zeigt er einen Hinweis statt des Bildes.

### Changed

- Web-Oberfläche: Passen nicht alle Tabs nebeneinander (schmales Telefon), lässt sich die Tab-Leiste seitlich wischen, statt dass sich die Beschriftungen überlappen.

## [2.45.0] - 2026-11-03

### Added

- Android-App: Aktualisiert sich selbst. Beim Öffnen (und danach alle 6 Stunden, solange sie offen ist) prüft die App, ob auf GitHub eine neuere Version liegt, und zeigt dann oben "Update verfügbar". "Installieren" lädt die neue APK und installiert sie über die alte, die Daten bleiben erhalten. Beim ersten Mal fragt Android, ob YFRemote Apps installieren darf; danach bestätigt man jedes Update mit einem Tippen (ab Android 12 kann diese Rückfrage auch entfallen). Gilt ab der Version nach dieser: die erste muss man noch von Hand installieren.
- Android-App: Die Lautstärketasten des Handys regeln die Lautstärke am gesteuerten PC, solange die Fernbedienung offen und verbunden ist. Ohne Verbindung regeln sie wie gewohnt das Handy.
- Web-Oberfläche: Neuer Tab "Folien" zum Präsentieren. Große Tasten für Zurück und Weiter, dazu "Starten", "Ab hier", "Schwarz" und "Beenden"; das klappt mit PowerPoint, LibreOffice, Google Slides und PDF-Betrachtern. "Laserpointer" schaltet in PowerPoint den Laserpointer ein und blendet eine Fläche ein, mit der man ihn per Finger bewegt. In der Android-App blättern die Lautstärketasten in diesem Tab (lauter = weiter, leiser = zurück).
- Web-Oberfläche: Makro-Rekorder für eigene Buttons. Unter "Layout bearbeiten" startet "Aufnehmen" eine Aufnahme; danach bedient man die Fernbedienung ganz normal, und Tasten, Tastenkombinationen, Text und Klicks werden samt den Pausen dazwischen mitgeschrieben (bis zu 10 Schritte, Mausbewegungen und Scrollen nicht). "Fertig" öffnet den Button-Editor mit den aufgenommenen Schritten, "Verwerfen" bricht ab.

- Web-Oberfläche: Der Tab "Folien" misst die Vortragszeit. Der Timer startet mit "Starten" oder "Ab hier", läuft auch beim Wechsel in andere Tabs weiter, springt beim Antippen auf 0:00 und verschwindet mit "Beenden".
- Web-Oberfläche: Zielzeit im Tab "Folien" (5 bis 60 Minuten, bleibt gespeichert). Der Timer zeigt dann z. B. "12:34 / 15:00", wird zwei Minuten vor Schluss gelb (bei kurzen Vorträgen nach vier Fünfteln der Zeit) und nach Ablauf rot. Beide Male vibriert das Handy lautlos, auch wenn gerade ein anderer Tab offen ist.

### Changed

- Web-Oberfläche: Controller, "PC", "Mixer" und "Folien" laden erst beim Öffnen nach. Das erste Laden wird dadurch rund 40 kB kleiner.

### Added

- Android-App: Was am gesteuerten PC läuft, erscheint als Media-Benachrichtigung und auf dem Sperrbildschirm – mit Titel, Interpret, Cover und Zeitleiste. Zurück, Abspielen/Pause und Weiter steuern den PC direkt von dort, und wo die Medien-App es erlaubt, springt ein Ziehen an der Zeitleiste an die Stelle. Die Benachrichtigung gibt es, solange die Fernbedienung in der App geöffnet ist, und sie verschwindet beim Verlassen oder wenn am PC nichts mehr läuft.

## [2.44.0] - 2026-11-02

### Changed

- Android-App: Der Startbildschirm sieht moderner aus und bewegt sich weich. Karten gleiten beim Öffnen und beim Wechsel zwischen "Steuern", "Freigeben" und "Controller" gestaffelt herein, die Leiste unten blendet den aktiven Eintrag animiert um, Buttons sind Pillen mit Farbverlauf, Ripple und leichtem Eindrücken beim Antippen. Status-Punkte, PIN und QR-Code wechseln mit Übergang statt hart, Dialoge wachsen aus der Mitte auf (ab Android 12 mit unscharfem Hintergrund), und die App reicht randlos bis unter die Statusleiste. Die Liste der gekoppelten Geräte wird nur noch bei einer Änderung neu aufgebaut, sodass ein Tipp auf "Nur Medien" oder "Entkoppeln" nicht mehr verloren gehen kann.
- Web-Oberfläche: Weiche Animationen. Die Oberfläche gleitet beim Laden und nach dem Koppeln herein, die Remote-Buttons laufen als Welle von oben links ein, und der Inhalt eines Tabs gleitet beim Wechsel von unten herein. Das Symbol des aktiven Tabs und der Status-Punkt beim Verbinden ploppen kurz auf, Buttons federn nach dem Antippen zurück. Dialoge (Einstellungen, Button-Editor, Eigener Stil) wachsen beim Öffnen auf und blenden beim Schließen aus, statt hart zu verschwinden; Medien-Leiste, Fehlermeldungen und Hinweise unten blenden ein. Mit "Animationen reduzieren" im System bleibt alles wie bisher ohne Bewegung.
- Web-Oberfläche: Eigener Farbwähler im Look der App statt des grauen System-Dialogs mit acht festen Farben (auf Android). Farbfeld für Sättigung und Helligkeit, Farbton-Regler, Hex-Eingabe, Vorgaben aus den App-Farben und ein Vorher/Nachher-Vergleich; "Übernehmen" setzt die Farbe, "Abbrechen", Esc oder ein Tipp daneben verwerfen sie. Gilt für "Eigener Stil" (auch "Profi: alle Farben einzeln") und die Button-Farbe im Button-Editor.

## [2.43.0] - 2026-11-01

### Changed

- Android-App: Die Liste unter "Steuern" zeigt die Geräte jetzt mit ihrem Namen statt mit der IP-Adresse. Der Name kommt automatisch vom Gerät (am PC der Rechnername, bei einem Android-Gerät dessen Gerätename); Adresse und ob die Verbindung verschlüsselt ist, stehen klein darunter. Über "Bearbeiten" lässt sich ein eigener Name vergeben, ein leerer Name nimmt wieder den des Geräts; dort sitzt jetzt auch "Entfernen". Selbst vergebene Namen bleiben erhalten.

## [2.42.0] - 2026-11-01

### Added

- Android-App: Gekoppelte Geräte lassen sich jetzt auch in der App unter "Gekoppelte Geräte" auf "Nur Medien" stellen, wie im Windows-Tray. So ein Gerät sendet nur noch Medien- und Lautstärketasten; Tippen, Maus, Sperren, Dateien und Zwischenablage sind gesperrt, und Touchpad und Tastatur verschwinden im Client. "Vollzugriff" hebt das wieder auf.
- Android-App: Die Medienleiste zeigt jetzt den Lautstärkeregler des Geräts. Er stellt die Medienlautstärke ein und folgt Änderungen am Gerät selbst, wie am PC hebt er eine Stummschaltung auf. Weil Android nur 15 bis 25 Stufen kennt, springt der Wert auf die nächste Stufe.
- Android-App: Mit dem neuen, optionalen "Benachrichtigungszugriff" (in der App unter "Berechtigungen") zeigt die Medienleiste auch Titel, Interpret, Cover und Zeitleiste der Wiedergabe auf dem Gerät, und man kann spulen, sofern die App das erlaubt - wie am PC. YFRemote liest dafür nur die Medienwiedergabe, keine Benachrichtigungen.
- Android-App: Eigene Buttons mit dem Schritt "Öffnen" können jetzt auch Apps und Webseiten auf dem Android-Gerät öffnen. Zur Auswahl stehen die Apps vom Startbildschirm des Geräts; Webseiten öffnen sich im Standardbrowser. Wie am PC gehen nur Einträge aus dieser Liste und `http`/`https`-Adressen. Dafür muss die Bedienungshilfe aktiv sein.
- Android-App: Der Tab "Gerät" zeigt jetzt Arbeitsspeicher und Akku (Ladestand, ob er lädt, Temperatur) des Android-Geräts, wie der Tab "PC" bei einem Computer. CPU- und GPU-Werte fehlen dort, weil Android sie Apps nicht mehr verrät.
- Android-App: Ein PC mit "HTTPS verwenden" lässt sich jetzt per QR-Code auch in der App über HTTPS steuern, statt wie bisher auf HTTP auszuweichen. Der QR-Code im Tray enthält dafür den Fingerabdruck der lokalen Zertifizierungsstelle des PCs, und die App vertraut nur Zertifikaten genau dieser Stelle. In der App funktionieren damit auch der Zwischenablage-Abgleich und das Kopieren von Bildern. Ein bereits gekoppelter PC muss dafür einmal neu per QR-Code hinzugefügt und gekoppelt werden.
- Android-App: Geräte, die sich 90 Tage nicht verbunden haben, werden wie am PC automatisch entkoppelt und müssen sich mit einer neuen PIN erneut koppeln.

## [2.41.0] - 2026-10-25

### Added

- Mixer: Die Gruppe "Apps" zeigt jetzt auch Apps, die auf einem anderen als dem Standard-Ausgabegerät spielen, z. B. ein Spiel auf den Kopfhörern, während die Lautsprecher Standard sind - wie der Lautstärkemixer von Windows.

- Eigene Buttons mit dem Schritt "Öffnen" können jetzt auch Store-Apps starten, die keine Startmenü-Verknüpfung haben, z. B. Rechner, Paint, Editor, Einstellungen oder die Store-Version von Spotify. Sie stehen in derselben Auswahlliste wie die übrigen Apps.
- Rechte pro Gerät: Im Tray unter "Gekoppelte Geräte" lässt sich ein Gerät auf "Nur Medien" stellen. Es steuert dann nur noch Wiedergabe, Lautstärke, Spulen und den Mixer und sieht die Systemanzeige, kann aber nicht tippen, die Maus bewegen, den PC ausschalten oder sperren, Apps starten, Fenster wechseln, den Controller nutzen, Dateien austauschen oder die Zwischenablage lesen. Gedacht für Handys, die mehrere Leute benutzen. Die Tabs Touchpad, Tastatur und Controller sowie der Fensterwechsel verschwinden auf so einem Gerät. "Vollzugriff" hebt das wieder auf; die Änderung gilt sofort, das Gerät verbindet sich dafür kurz neu. Neu gekoppelte Geräte haben wie bisher Vollzugriff.
- Gekoppelte Geräte, die sich 90 Tage nicht verbunden haben, werden automatisch entkoppelt, damit ein verlorenes oder verkauftes Handy nicht dauerhaft Zugriff behält. Sie müssen sich danach mit einer neuen PIN erneut koppeln. Die Frist lässt sich in `%LOCALAPPDATA%\YFRemote\settings.json` über `PairingStorage:DeviceExpiry` ändern (z. B. `"180.00:00:00"`), `"00:00:00"` schaltet das Entkoppeln ab.

## [2.40.0] - 2026-10-24

### Added

- Eigene Buttons können jetzt Apps und Webseiten am PC öffnen (Schritt "Öffnen"), z. B. "Spotify starten" oder "YouTube öffnen". Zur Auswahl stehen die Apps aus dem Startmenü des PCs, darunter auch Steam-Spiele mit Startmenü-Eintrag; Webseiten öffnen sich im Standardbrowser. Aus Sicherheitsgründen gehen nur Einträge aus dieser Liste und `http`/`https`-Adressen, keine freien Befehle. Store-Apps ohne Startmenü-Verknüpfung fehlen noch. Unter Linux kommen die Apps aus den `.desktop`-Dateien (auch Flatpak und Snap) und starten über `gio`, Webseiten über `xdg-open`. Unter Linux noch nicht auf einem echten System getestet.
- Fensterwechsel: Der Tab "PC" listet unter den Messwerten die offenen Fenster des PCs, wie Alt+Tab mit dem vordersten zuerst. Ein Tipp holt das Fenster in den Vordergrund, auch wenn es minimiert war; "Aktualisieren" liest die Liste neu. Nur für Windows-PCs, unter Linux gibt es dafür keinen Weg, der mit jeder Desktopumgebung funktioniert.
- Medienleiste unter Linux: Das Albumcover des laufenden Titels erscheint jetzt auch bei einem Linux-PC. YFRemote holt es über `playerctl`, als Datei von Browsern und VLC oder als Download etwa von Spotify (PNG oder JPEG, bis 2 MB). Noch nicht auf einem echten Linux-System getestet.

## [2.39.0] - 2026-10-24

### Added

- Lautstärke pro App: Der Tab "Mixer" gibt es jetzt auf jedem PC, nicht nur mit Voicemeeter. Seine Gruppe "Apps" listet jede App, die am PC Ton ausgibt (Spotify, Discord, ein Spiel, die Systemklänge), mit eigenem Regler und Stumm-Knopf - wie der Lautstärkemixer von Windows. Mit Voicemeeter stehen Eingänge und Ausgänge daneben. Unter Linux regelt die Gruppe die einzelnen Audio-Streams über `pactl`.
- Medienleiste: Das Albumcover des laufenden Titels steht jetzt vor dem Titel. Darunter zeigt eine Zeitleiste die Stelle im Titel und die Gesamtlänge, und wer den Regler zieht, spult in der Medien-App an diese Stelle. Lässt eine App kein Spulen zu, ist der Regler gesperrt; ohne Längenangabe (Livestream) fehlt die Zeitleiste. Unter Linux gibt es Zeitleiste und Spulen über `playerctl`, aber noch kein Cover.
- Tab "Mixer": Über den Apps steht eine Auswahl "Ausgabegerät", die das Standard-Wiedergabegerät des PCs wechselt, z. B. von Lautsprechern auf Kopfhörer. Sie erscheint, sobald der PC mehr als ein Gerät hat. Unter Windows bleibt das Kommunikationsgerät für Discord oder Teams dabei, wie es ist. Unter Linux geht das über `pactl`.
- Eigene Buttons können jetzt die Lautstärke einer Voicemeeter-Spur oder eines Busses auf einen festen dB-Wert setzen, z. B. "Discord auf 0 dB".
- Eigene Buttons können jetzt Apps steuern: Stumm umschalten, ein oder aus oder eine feste Lautstärke in Prozent. Die App wird über ihren Namen wie im Mixer gefunden, also auch nach einem Neustart. Laufen mehrere Fenster oder Streams einer App, trifft der Schritt alle.

### Fixed

- Button-Editor auf dem Handy: Lange Schritte machten den Dialog breiter als den Bildschirm, sodass man seitlich scrollen musste. Lange Schritte werden jetzt mit "…" gekürzt. Die Reiter der Schritt-Arten passen nebeneinander.

## [2.38.0] - 2026-10-23

### Added

- Tab "Mixer": Jeder Eingang und jeder Bus hat jetzt einen Knopf "0 dB", der den Fader zurück auf 0 dB stellt. Ein Strich unter dem Fader zeigt, wo 0 dB liegt.

### Changed

- Tab "Mixer" übersichtlicher: Eingänge und Ausgänge stehen nicht mehr untereinander, sondern lassen sich oben umschalten. So passt eine Gruppe meist ohne Scrollen aufs Handy. Die Kanäle sind kompakter. Ein stummer Kanal hat einen roten Stumm-Knopf und zeigt "Ton aus" statt des dB-Werts.

## [2.37.0] - 2026-10-23

### Added

- Neuer Tab "Mixer" für Windows-PCs mit Voicemeeter: Er zeigt alle Eingänge und Ausgänge (Busse) von Voicemeeter mit ihren Namen. Jeder hat einen Stumm-Schalter und einen Fader von -60 bis +12 dB. Der Tab erscheint nur, wenn Voicemeeter am PC installiert ist. Läuft es nicht, sagt der Tab das.
- Eigene Buttons können jetzt Voicemeeter-Schritte enthalten: Einen Eingang oder Bus stumm schalten oder einen Eingang auf A1 bis A5 bzw. B1 bis B3 schalten, jeweils umschalten, ein oder aus. Die Schritte lassen sich mit Tasten und Text in einem Makro kombinieren.
- Welchen Voicemeeter-Kanal Stumm-Button, Lauter/Leiser und Lautstärke-Regler steuern, lässt sich festlegen: in `%LOCALAPPDATA%\YFRemote\settings.json` z. B. `{ "Voicemeeter": { "Target": "Bus[0]" } }` eintragen und YFRemote neu starten. Ohne Eintrag gilt der Voicemeeter-Eingang hinter dem Windows-Standardgerät.

### Fixed

- Windows mit Voicemeeter: Stumm, Lauter, Leiser und der Lautstärke-Regler wirken jetzt. Ist ein Voicemeeter-Gerät ("Voicemeeter Input", "Voicemeeter AUX Input" oder "Voicemeeter VAIO3 Input") das Standard-Wiedergabegerät, steuert YFRemote den passenden Eingang in Voicemeeter. Bisher änderte es nur die Windows-Lautstärke, die Voicemeeter ignoriert. Die Medienleiste zeigt Lautstärke und "Ton aus" dieses Eingangs. Läuft Voicemeeter nicht, bleibt alles wie bisher.

## [2.36.2] - 2026-10-23

### Changed

- Abhängigkeiten ohne Major-Sprung aktualisiert: Client `@angular/build`/`@angular/cli` 22.2.4, Server `Velopack` 1.2.161 und passend dazu das Paketierwerkzeug `vpk` 1.2.161 im Release-Workflow. Mit der neuen Velopack-Version heißt der Starter im Installationsordner bei Setup.exe- und MSI-Installationen gleich (`YFRemote.exe`), statt nach einem Update einen zweiten Starter `YFRemote.Server.exe` daneben abzulegen.

## [2.36.1] - 2026-10-21

### Fixed

- Linux: Läuft YFRemote als systemd-Dienst (`packaging/linux/yfremote.service`) in einer X11-Sitzung, funktioniert die Zwischenablage jetzt auch. Der Dienst startet vor der grafischen Sitzung und kannte deshalb `DISPLAY` nicht, sodass "Vom PC holen", "An PC senden" und der automatische Abgleich scheiterten. Jetzt fragt er bei systemd nach, wo die Sitzung `DISPLAY` und `XAUTHORITY` hinterlegt.

### Security

- Client: Angular auf 22.2.3 und TypeScript auf 6.0 angehoben (`ng update`). Damit sind die letzten `npm audit`-Warnungen behoben: Die Angular CLI bringt `@modelcontextprotocol/sdk` nicht mehr mit, und `vite` ist per npm-`overrides` auf 8.3.4 angehoben, weil `@angular/build` 22.2.3 die verwundbare Version 8.3.0 festlegt. Das Override kann weg, sobald `@angular/build` selbst 8.3.3 oder neuer verlangt. Beides steckt nur in den Build- und Test-Werkzeugen, nicht im ausgelieferten Client.

## [2.36.0] - 2026-10-21

### Added

- Ist am PC ein Herunterfahren geplant (Button "Timer"), zeigt die Fernbedienung jetzt auf jedem verbundenen Gerät die Restzeit über den Knöpfen, mit "Abbrechen" direkt daneben. Bisher wusste nur das Tray-Menü am PC, ob ein Termin läuft.
- Läuft schon ein Termin, schlägt der Button "Timer" dessen Restminuten vor statt 30 - zum Verlängern oder Verkürzen nur die Zahl ändern.
- Tab "PC": Läuft der "Remote Web Server" von LibreHardwareMonitor nicht auf Port 8085, lässt sich der Port jetzt einstellen: in `%LOCALAPPDATA%\YFRemote\settings.json` als `{ "SystemStats": { "SensorToolPort": 8086 } }` eintragen und YFRemote neu starten. Die Datei bleibt bei Updates erhalten.

### Changed

- Abhängigkeiten ohne Major-Sprung aktualisiert: Server `QRCoder` 1.8.1, Tests `MSTest` 4.5.1, Client `@angular/build`/`@angular/cli` 21.2.27, `prettier` 3.9.10 und `vitest` 4.1.12. `npm audit fix` hebt außerdem `hono` auf 4.13.13 (moderate Warnung). Die übrigen vier `npm audit`-Warnungen (`vite`, `@modelcontextprotocol/sdk`) lassen sich erst mit Angular 22 beheben. Alle betreffen nur die Build- und Test-Werkzeuge, nicht den ausgelieferten Client.

### Fixed

- Schlägt das geplante Herunterfahren fehl, zeigt das Tray-Menü nicht mehr weiter "Herunterfahren um ... Uhr abbrechen" für einen Termin, der schon vorbei ist.

## [2.35.1] - 2026-10-20

### Fixed

- Tab "PC": Ist LibreHardwareMonitor auf Fahrenheit eingestellt, zeigt YFRemote die Temperaturen jetzt richtig in °C umgerechnet statt den Fahrenheit-Wert als °C. Bei mehreren Grafikkarten zählt jetzt die heißeste, nicht die zuerst genannte.
- Tab "PC": Wird die GPU-Auslastung beim ersten Öffnen nicht gefunden (etwa kurz nach der Anmeldung oder einem Treiberupdate), versucht YFRemote es nach 30 Sekunden erneut, statt sie bis zum Neustart wegzulassen.
- Linux (Beta), Tab "PC": Bei mehreren Grafikkarten oder CPU-Sockeln zählen jetzt wie unter Windows die heißeste und die am stärksten ausgelastete, statt zufällig einer davon. Ein erst nach dem Start geladener Treiber wird jetzt ohne Neustart gefunden.
- Fällt der Tab "PC" weg, während er offen ist (etwa bei einem Verbindungsproblem), wechselt die App zur Fernbedienung statt eine leere Seite ohne ausgewählten Tab zu zeigen.
- Auf schmalen Handys fehlten seit 2.35.0 die Symbole der Tabs auch dann, wenn nur vier Tabs da sind. Ausgeblendet werden sie jetzt nur noch bei fünf Tabs.

## [2.35.0] - 2026-10-20

### Added

- Neuer Tab "PC": Auslastung von CPU, GPU und Arbeitsspeicher sowie die GPU-Temperatur des PCs, sekündlich aktualisiert. Gemessen wird nur, solange ein Gerät den Tab offen hat - sonst kostet die Anzeige den PC nichts. Windows selbst gibt die CPU-Temperatur nicht heraus, und die GPU-Temperatur nur bei Grafikkarten, die sie auch im Task-Manager zeigen. Läuft am PC [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) mit eingeschaltetem "Remote Web Server" (Options → Remote Web Server → Run, Port 8085), übernimmt YFRemote die fehlenden Temperaturen von dort. YFRemote selbst braucht dafür keine Adminrechte. Unter Linux kommen die Temperaturen aus hwmon, die GPU-Auslastung nur von AMD-Karten.

## [2.34.1] - 2026-10-14

### Fixed

- Während am PC die Benutzerkontensteuerung ("Ja"/"Nein") oder der Sperrbildschirm angezeigt wird, steht am Gerät jetzt ein klarer Hinweis statt "Action failed.". Windows blockt in dieser Zeit jede ferngesteuerte Eingabe, auch Touchpad und Tasten; die Verbindung bleibt bestehen, "Neu verbinden" ist nicht nötig. Den Dialog selbst kann YFRemote nicht bestätigen.

## [2.34.0] - 2026-10-13

### Added

- Neue Buttons "Sperren" und "Bildschirm aus" für den PC. Win+L lässt sich per Tastendruck aus der Ferne nicht auslösen, "Sperren" ruft deshalb Windows direkt auf. "Bildschirm aus" gibt es unter Linux nicht.
- Button "Timer": fährt den PC nach einer wählbaren Zahl Minuten herunter (bis 24 Stunden), 0 bricht den Termin ab. Am PC erscheint ein Hinweis mit Uhrzeit und Gerät, im Tray-Menü lässt sich der Termin abbrechen. Apps mit ungespeicherter Arbeit werden dabei nicht zwangsweise geschlossen.
- Die Lautstärke in der Medienleiste ist jetzt ein Regler: Ziehen setzt die PC-Lautstärke direkt und hebt die Stummschaltung auf.

## [2.33.0] - 2026-10-13

### Changed

- Tray: "Gekoppelte Geräte" öffnet jetzt ein Fenster mit allen gekoppelten Geräten statt eines Untermenüs. Dort lassen sich mehrere Geräte anhaken und auf einmal entkoppeln, statt für jedes einzeln das Tray-Menü neu zu öffnen.

## [2.32.0] - 2026-10-11

### Added

- Linux (Beta): Controller-Modus. Jedes verbundene Gerät wird über `/dev/uinput` zu einem eigenen virtuellen Xbox-360-Controller, ganz ohne zusätzlichen Treiber. Spiele, Steam und Proton sehen ihn wie einen per USB angesteckten Controller. Vibration gibt es unter Linux noch nicht. Noch nicht auf einem echten Linux-System getestet.
- Linux (Beta): Lautstärke und laufender Titel erscheinen jetzt auch bei einem Linux-PC über den Knöpfen der Fernbedienung. Die Lautstärke kommt von `pactl` (PulseAudio oder PipeWire), der Titel von `playerctl` (Spotify, Browser, VLC und alle anderen MPRIS-Player). Fehlt eines der Werkzeuge, bleibt nur dieser Teil leer. Noch nicht auf einem echten Linux-System getestet.
- Client: "Vom PC holen" holt jetzt auch ein Bild, etwa einen Screenshot, wenn die Zwischenablage am PC keinen Text enthält. Das Bild erscheint als Vorschau und lässt sich speichern. Über HTTPS lässt es sich auch direkt in die Zwischenablage des Geräts kopieren. Unter Linux braucht das wie beim Text `wl-clipboard` oder `xclip`.

### Fixed

- Android-App: Der Export von Stilen und Layout-Profilen in den Einstellungen tat in der App nichts. Die Datei landet jetzt unter Download/YFRemote, ebenso ein gespeichertes Bild aus der PC-Zwischenablage. Das Zielgerät braucht dafür diese Version. In einer älteren App meldet der Export jetzt einen Fehler, statt still nichts zu tun.

## [2.31.0] - 2026-10-10

### Added

- Android-App: Beim Koppeln mit einem PC oder Handy steht unter "Gerätename" jetzt der Name des Handys aus den Android-Einstellungen (z. B. "Galaxy S25 Ultra") statt nur "Android-Gerät". Die App reicht ihn an die Kopplungsseite weiter, weil ein Browser ihn nicht erfährt. Im normalen Browser bleibt es bei der groben Vorbelegung. Damit der Name erscheint, braucht das Zielgerät diese Version.
- Android-App: Diktieren (Mikrofon-Knopf über dem Touchpad) funktioniert jetzt auch in der App. Bisher kam dort immer der Hinweis, man solle HTTPS einschalten, obwohl die App den PC grundsätzlich über HTTP öffnet. Die App erkennt die Sprache jetzt selbst mit der Android-Spracherkennung und fragt dafür beim ersten Mal nach der Mikrofon-Berechtigung. HTTPS ist dafür nicht nötig. Auch hier braucht das Zielgerät diese Version.

### Changed

- Android-App: Der Dialog "Gerät hinzufügen" (Steuern > Adresse eingeben) hat jetzt denselben Stil wie der Rest der App statt des grauen System-Dialogs: dunkle Karte, abgerundete Eingabefelder mit Akzentrand beim Tippen und die üblichen Buttons. Eine ungültige Adresse steht als roter Hinweis unter dem Feld.
- Client: Der HTTPS-Hinweis beim Diktieren verweist jetzt auf "HTTPS verwenden" im Infobereich und auf die https-Adresse (Port 5443) statt auf die `appsettings.json`. In einer älteren YFRemote-App ohne eigene Spracherkennung rät er stattdessen zum Mikrofon der Handy-Tastatur.

## [2.30.5] - 2026-10-09

### Security

- Client: Angular auf 21.2.25 (Framework) bzw. 21.2.26 (CLI/Build) angehoben und das Lockfile aktualisiert. Damit sind die Dependabot-Warnungen zu `proxy-addr` (kritisch), `@modelcontextprotocol/sdk`, `source-map-js` und `http-cache-semantics` behoben. Alle vier stecken nur in den Build- und Test-Werkzeugen (Angular CLI/Build, jsdom), nicht im ausgelieferten Client. Das npm-`overrides` für `piscina` ist entfernt, weil `@angular/build` die sichere Version 5.3.2 jetzt selbst verlangt.

## [2.30.4] - 2026-10-09

### Changed

- CI/Release-Pipeline: GitHub Actions auf Versionen mit Node.js 24 angehoben (`upload-artifact` v7, `download-artifact` v8, `setup-java` v6, `setup-gradle` v5, `github-tag-action` v7). Damit verschwinden die Node.js-20-Warnungen in den Läufen. `setup-gradle` bleibt bewusst auf v5, weil v6 für sein Caching neue, proprietäre Lizenzbedingungen voraussetzt. Mit `github-tag-action` v7 führt `feat!:` jetzt wie dokumentiert zu einem Major-Release, und ein manueller Auto-Tag-Lauf erzwingt die gewählte Versionsstufe über `force_bump`.

## [2.30.3] - 2026-10-09

### Changed

- Android-App: Der YFRemote-Dienst startet nicht mehr automatisch beim Öffnen der App, sondern erst nach Tippen auf "Dienst starten". Wer die App nur öffnet, um ein anderes Gerät zu steuern, startet so keinen Server auf dem Handy mehr.

## [2.30.2] - 2026-10-05

### Fixed

- Tray: Das Fenster "YFRemote-Zertifikat installieren" zeigt den QR-Code jetzt auch bei hoher Skalierung (z.B. 4K-Fernseher). Der lange Anleitungstext hat ihn dort ganz aus dem Fenster gedrückt. Text und QR-Code stehen jetzt nebeneinander, und das Fenster passt sich dem Inhalt an. Außerdem sind die Buttons in beiden QR-Fenstern bei hoher Skalierung nicht mehr übergroß.

## [2.30.1] - 2026-10-05

### Fixed

- Tray: Die Fenster "Mit YFRemote verbinden" und "YFRemote-Zertifikat installieren" wachsen jetzt mit der Windows-Skalierung mit. Bei hoher Skalierung (z.B. 4K-Fernseher mit 200-300 %) wurde bisher nur die Schrift größer und der QR-Code war abgeschnitten. Auf kleinen Bildschirmen wird das Fenster auf die Bildschirmhöhe gekürzt, der QR-Code schrumpft dann mit.

## [2.30.0] - 2026-10-03

### Added

- Remote-Ansicht: Eine Leiste über den Tasten zeigt, was am Windows-PC gerade läuft (Titel und Interpret aus der Windows-Mediensteuerung, also z.B. Spotify oder ein Browser-Tab), und die aktuelle Lautstärke samt Stummschaltung. Sie aktualisiert sich etwa im Sekundentakt, auch nach "Lauter"/"Leiser". Der Server schickt dafür die neue WebSocket-Nachricht `{"type":"media",...}`.
- Zwischenablage automatisch abgleichen (Einstellungen): Was am PC kopiert wird, landet von selbst in der Zwischenablage des Geräts. Was auf dem Gerät kopiert wird, geht beim Zurückkehren in YFRemote an den PC. Funktioniert nur über HTTPS (Browser-Vorgabe) und mit einem Windows- oder Linux-PC. Gerät→PC braucht einen Browser, der das Lesen der Zwischenablage erlaubt (Chrome auf Android ja, Safari und Firefox nein). Schaltet ein Gerät den Abgleich zum ersten Mal ein, meldet der Tray das mit einer Sprechblase.
- Tray: Zeigt live, welche Geräte gerade verbunden sind: im Tooltip und in der Statuszeile ("2 Geräte verbunden") sowie mit Häkchen unter "Gekoppelte Geräte".

### Changed

- Windows: Mindestversion ist jetzt Windows 10 1809 (Ziel `net10.0-windows10.0.17763.0`), weil die Medienanzeige die WinRT-Mediensteuerung braucht. Installer und erstes Update werden dadurch etwa 23 MB größer.

## [2.29.0] - 2026-10-03

### Added

- Android-App: Die Neigungssteuerung des Controllers funktioniert jetzt auch in der App. Bisher meldete sie dort immer "braucht HTTPS", weil die App den PC über HTTP öffnet und das WebView dann keine Bewegungssensoren herausgibt. Die App liest die Lage des Handys jetzt selbst aus, solange die Neigung eingeschaltet ist. Braucht diese App-Version und einen PC mit dieser oder einer neueren YFRemote-Version.
- Android-App: Hängt der PC nur im WLAN, weist die App nach "Aufwecken" darauf hin, dass der Weckruf meist nur per Kabel wirkt. Über WLAN wachen die meisten PCs nicht auf. Dafür meldet der Server in `GET /health` zusätzlich `macAddressWireless`.

### Changed

- Android-App: "Zurück" schließt im Controller jetzt den Controller (und steckt ihn am PC ab), statt nur das Vollbild zu verlassen und ihn hochkant offen zu lassen. Im Browser bleibt es wie bisher: Dort endet das Vollbild auch beim Wechsel in eine andere App, und der Controller soll dabei nicht verschwinden.

### Fixed

- Android-App: Die Benachrichtigung des laufenden Dienstes ließ sich ab Android 14 wegwischen, obwohl der Dienst weiterlief - damit fehlten PIN und "Stoppen" in der Benachrichtigungsleiste. Sie kommt jetzt sofort zurück und verschwindet nur, wenn der Dienst endet.
- Android-App: In der Geräteliste unter "Steuern" ging gelegentlich ein Tipp verloren ("Aufwecken", "Entfernen" oder ein Gerät öffnen), weil die App die Liste alle 2 Sekunden komplett neu aufbaute. Sie baut sie jetzt nur noch neu auf, wenn sich ein Gerät oder dessen Status geändert hat.

## [2.28.1] - 2026-10-03

### Fixed

- Android-App: Der Controller im eingebetteten Web-Client ging nicht in den Vollbildmodus und drehte nicht ins Querformat - das WebView lehnte Vollbild ab, und bei ausgeschaltetem Auto-Drehen blieb er hochkant mit dem Hinweis "Handy quer halten". Jetzt läuft er wie im Browser im Vollbild, quer und ohne Statusleiste; "Zurück" verlässt zuerst das Vollbild.

## [2.28.0] - 2026-10-02

### Added

- Android-App: Ist das Handy in mehreren lokalen Netzen zugleich, etwa im WLAN und mit eingeschaltetem Hotspot, zeigt "Freigeben" unter der Hauptadresse auch die übrigen ("Auch erreichbar: 10.93.70.108:5050"). Ein Gerät im Hotspot-Netz fand bisher keine passende Adresse. Der QR-Code enthält weiter die Hauptadresse.

### Fixed

- Release-Pipeline: Der automatische CHANGELOG-PR nach einem Release blieb bisher jedes Mal hängen, bis jemand seine CI freigab ("Approve workflows to run") - GitHub startet seit Juni 2026 die CI von PRs des `github-actions`-Bots nur noch nach Freigabe. Der Job öffnet den PR jetzt mit dem Secret `CHANGELOG_PR_TOKEN` (fine-grained Token des Repo-Owners) und schaltet Auto-merge ein, sodass er nach grüner CI von selbst landet. Ohne das Secret bleibt nur der Freigabe-Klick übrig.

## [2.27.0] - 2026-10-02

### Added

- Android-App: PCs unter "Steuern" lassen sich per Wake-on-LAN wecken. Ist ein PC offline, erscheint "Aufwecken" neben "Entfernen" - die App kennt dafür die Netzwerkkarte des PCs, sobald sie ihn einmal online gesehen hat (mit dieser oder einer neueren YFRemote-Version). Am PC muss das einmal erlaubt sein: im Geräte-Manager beim Netzwerkadapter "Wake on Magic Packet" und "Gerät kann den Computer aus dem Ruhezustand aktivieren"; aus dem ausgeschalteten Zustand zusätzlich Wake-on-LAN im BIOS/UEFI.
- Server: `GET /health` meldet zusätzlich `macAddress`, die MAC-Adresse des Netzwerkadapters hinter der im Tray angezeigten Adresse.
- Client: Im Controller ist die Vibration jetzt abgestuft - ein leichtes Rütteln im Spiel vibriert als kurze Pulse, ein starkes durchgehend. Bisher vibrierte das Handy bei jedem Rütteln voll und hörte nach 10 Sekunden auf, auch wenn das Spiel weiter rüttelte.
- Client: Bei eingeschalteter Neigungssteuerung lässt sich die Empfindlichkeit wählen (niedrig, mittel, hoch). Das Gerät merkt sich die Wahl.
- Server: Die Pause pro Zeichen bei der Texteingabe ist per `Input:TypeTextCharacterDelayMs` einstellbar (Standard 30 ms, z. B. `dotnet run -- Input:TypeTextCharacterDelayMs=60`). Hilft auf langsamen PCs, wenn beim Text senden Zeichen vertauscht oder doppelt ankommen.

### Fixed

- Android-App: Unter "Freigeben" stand bei eingeschaltetem Hotspot oder bei Mobilfunk mit 10.x.x.x-Adresse manchmal die falsche Adresse. Die App bevorzugt jetzt das aktive WLAN, beim Hotspot dessen Adresse, und nimmt Mobilfunk nur noch, wenn nichts anderes da ist.

## [2.26.2] - 2026-10-02

### Security

- Client: `piscina` per npm-`overrides` auf 5.3.2 angehoben (kritische Dependabot-Warnung GHSA-67c8-pqhq-4rmx, Prototype Pollution mit Codeausführung). `piscina` steckt nur im Build-Werkzeug `@angular/build`, nicht im ausgelieferten Client. Angular 21.2.24 legt die verwundbare Version 5.2.0 fest; das Override kann weg, sobald `@angular/build` selbst 5.3.2 oder neuer verlangt.

## [2.26.1] - 2026-10-02

### Fixed

- Android-App: Der grüne Mauszeiger blieb auf dem Bildschirm stehen, nachdem das steuernde Gerät getrennt oder der Dienst gestoppt wurde - selbst bei geschlossener App. Er verschwindet jetzt, sobald kein Gerät mehr verbunden ist oder der Dienst stoppt, und erscheint bei der nächsten Mausbewegung wieder.

## [2.26.0] - 2026-09-30

### Added

- Android-App: Verbinden per QR-Code in beide Richtungen. Unter "Steuern" scannt "QR-Code scannen" den Code aus dem Tray-Menü des PCs ("QR-Code zum Verbinden...") oder von einem anderen Handy, legt das Gerät an und trägt die PIN gleich ins Kopplungsformular ein - die Adresse muss nicht mehr getippt werden. Unter "Freigeben" steht neben der PIN ein QR-Code mit Adresse und PIN, den ein anderes Gerät mit der YFRemote-App oder der normalen Kamera scannt. Ein HTTPS-Code aus dem Tray wird über HTTP auf Port 5050 geöffnet, weil die App der lokalen Zertifizierungsstelle nicht vertraut.
- Client: Die Leiste für eine angebotene Datei sagt jetzt, was los ist: "Der PC möchte dir eine Datei senden" (bzw. "Das Gerät..."), darunter Dateiname und Größe, dazu "Annehmen" und "Ablehnen" statt "Laden"/"Verwerfen". Bisher stand alles in einer Zeile, auf dem Handy blieb vom Dateinamen oft nur "Vom PC: Url...".
- Android-App: Unter "Steuern" lädt "Annehmen" (bisher "Laden") bei einer angebotenen Datei ("Datei an Geräte senden..." im Tray) die Datei jetzt tatsächlich herunter - bisher tat der Knopf im eingebetteten Browser nichts. Die App übernimmt den Download über den Android-Download-Manager, mit Fortschrittsanzeige in der Benachrichtigungsleiste, nach Downloads/YFRemote. Braucht Android 10 und auf dem gesteuerten Gerät diese oder eine neuere YFRemote-Version.
- Android-App: Die Benachrichtigung des laufenden Dienstes hat neben "Stoppen" jetzt "PIN neu erzeugen" - wie der gleichnamige Knopf unter "Freigeben", nur ohne die App zu öffnen.

### Fixed

- Client: Mit einem Android-Gerät verbunden fehlten nach jedem Neuladen die Buttons Home, Übersicht und Sperren - an ihrer Stelle blieb eine Lücke. Das gespeicherte Android-Layout wurde beim Laden gegen die PC-Buttons geprüft und verlor dabei alles, was es nur auf Android gibt.
- Android-App: Unter "Freigeben" stand bei eingeschalteten mobilen Daten oft die Mobilfunk-Adresse (etwa 100.x.x.x) statt der WLAN-Adresse, weil die App einfach die erste gefundene IPv4-Adresse nahm. Sie bevorzugt jetzt private LAN-Adressen - wichtig, seit der QR-Code diese Adresse enthält.
- Android-App: Die Benachrichtigung des Dienstes zeigte nach einer Kopplung, nach dem Entkoppeln über ein anderes Gerät und nach Ablauf der PIN (10 Minuten) weiter die alte, ungültige PIN. Sie wird jetzt bei jedem PIN-Wechsel aktualisiert.

### Security

- Client: Angular auf 21.2.24 angehoben. Damit sind die Dependabot-Warnungen zu `undici`, `ip-address` und `qs` behoben. Alle drei stecken nur in den Build- und Test-Werkzeugen (Angular CLI/Build, jsdom), nicht im ausgelieferten Client.

## [2.25.0] - 2026-09-29

### Added

- Android-App: Neuer Bereich "Controller" - das Handy meldet sich per Bluetooth als Gamepad an einem anderen Gerät an, etwa an einem Android-Gerät, auf dem der WebSocket-Weg nicht geht, oder an einem PC. Auf dem Zielgerät ist keine App nötig. Der Controller ist derselbe wie im Web-Client (Xbox, PlayStation, Nintendo, Retro, eigenes Layout, Neigungssteuerung). Das Zielgerät einmal in den Bluetooth-Einstellungen koppeln, danach im Bereich "Controller" verbinden. Braucht Android 9; Vibration vom Spiel kommt nicht zurück.
- Android-App: Die App ist in drei Bereiche aufgeteilt, umschaltbar über eine Leiste unten: "Steuern" (andere Geräte von hier steuern), "Freigeben" (Dienst, PIN, Berechtigungen und gekoppelte Geräte dieses Telefons) und "Controller" (Bluetooth-Controller, siehe oben). Die App merkt sich den zuletzt gewählten Bereich. Die Leiste passt sich dem Handy an: auf Samsung-Geräten eine Leiste über die ganze Breite mit Symbolen wie in den One-UI-Apps, sonst eine schwebende Material-3-Leiste mit Symbolen.
- Android-App: Das Handy kann jetzt auch selbst andere Geräte steuern. Der Bereich "Steuern" listet die hinzugefügten PCs und Android-Geräte mit Online-Anzeige (grün/rot, dazu Windows-PC, Linux-PC oder Android-Gerät). Über "+ Gerät hinzufügen" gibt man die IP-Adresse ein (optional mit Port und Namen), danach öffnet sich die gewohnte Fernbedienung und fragt beim ersten Mal die PIN ab. "Entfernen" löscht das Gerät aus der Liste und vergisst die Kopplung auf dem Handy. Dateien vom Zielgerät laden und Diktieren gehen in der App noch nicht, dafür weiter den Browser nutzen.

- Controller-Modus: LT/RT sind jetzt analog statt nur "ganz oder gar nicht". Wie weit der Finger auf dem Trigger nach unten gezogen ist, bestimmt, wie stark er gedrückt ist - oben angetippt leicht, ab vier Fünfteln der Höhe voll, auch wenn der Finger dabei über den Rand rutscht. Schon der leichteste Wert liegt über der XInput-Schwelle, ein kurzer Tipp kommt also in jedem Spiel als Druck an. Eine Füllung im Trigger zeigt, wie weit er gezogen ist.
- Linux: Die Zwischenablage funktioniert jetzt in beide Richtungen (Text senden und holen, Bilder als PNG/JPEG senden). YFRemote nutzt dafür `wl-clipboard` unter Wayland bzw. `xclip` unter X11 - eines der beiden Pakete muss installiert sein, sonst nennt die Fehlermeldung das fehlende Paket. Auch als `systemd --user`-Dienst, der vor der grafischen Sitzung startet, findet YFRemote die Wayland-Sitzung selbst. Noch nicht auf einer echten Linux-Sitzung geprüft.
- Android-App: Datei vom Android-Gerät aufs Handy - in einer beliebigen App "Teilen" → "An gekoppelte Geräte senden" wählen, dann erscheint auf allen verbundenen Geräten der Hinweis "Vom Gerät: Name (Größe)" mit "Laden" und "Verwerfen", wie beim Tray-Menü "Datei an Geräte senden..." unter Windows. Eine neue Freigabe ersetzt die alte, nach 10 Minuten läuft sie ab; nach jedem Download zeigt das Android-Gerät "Datei gesendet".
- Android-App: Die Zwischenablage lässt sich jetzt auch vom Android-Gerät holen (`GET /clipboard/text`, im Client "Vom Gerät holen"). Android 10+ gibt die Zwischenablage nur der ausgewählten Tastatur frei - das klappt also nur, solange am Gerät die YFRemote-Tastatur ausgewählt ist, sonst nennt der Client genau diesen Grund. Ab Android 12 blendet das System beim Lesen selbst einen Hinweis ein.

### Fixed

- Client: Erfolgsmeldungen im Touchpad ("Datei gesendet", "Zwischenablage gesendet.", "In die Zwischenablage kopiert.") erscheinen jetzt grün statt rot wie ein Fehler.

- Android: "Entkoppeln" in der Setup-UI trennt jetzt auch die offene Verbindung des Geräts,
  statt es bis zum nächsten Verbindungsaufbau weiter steuern zu lassen - das Gerät landet sofort
  wieder auf der PIN-Eingabe, und die angezeigte PIN wird erneuert (#118).
- Android: Jede WebSocket-Nachricht prüft das Token erneut, damit ein entkoppeltes Gerät auch
  dann keine Aktion mehr auslösen kann, wenn es den Close-Frame ignoriert.
- Windows/Linux: Entkoppeln eines Geräts erneuert die PIN. Außerdem bleibt eine WebSocket-Verbindung
  nicht mehr offen, wenn das Gerät genau während des Verbindungsaufbaus entkoppelt wird.

### Changed

- Client: Das Standard-Design passt jetzt zum Logo und zur Android-App - dunkles Blau statt Schwarzgrün, Cyan als Akzent, dieselben Farben für OK, Warnung und Fehler. Auch der helle Modus nutzt den blauen Akzent. Futuristisch, Minimal und eigene Stile bleiben unverändert.
- CI: Jeder Pull Request baut jetzt auch die Android-App und führt ihre Unit-Tests aus (Job
  `android` in `ci.yml`). Bisher wurde der Kotlin-Code erst im Release-Job `release-android`
  kompiliert, ein Fehler fiel also erst auf, als Windows und Linux schon veröffentlicht waren.
  Das Android-SDK-Setup teilen sich beide Jobs über `.github/actions/setup-android`.

## [2.24.0] - 2026-09-26

### Added

- Datei vom PC aufs Handy: Im Tray-Menue "Datei an Geräte senden..." eine Datei waehlen, dann erscheint auf allen verbundenen Geraeten unten der Hinweis "Vom PC: Name (Groesse)" mit "Laden" und "Verwerfen". "Laden" legt die Datei im Download-Ordner des Geraets ab, am PC meldet der Tray "Datei gesendet". Ein Geraet, das sich erst spaeter verbindet, bekommt das Angebot beim Verbinden. Eine neue Freigabe ersetzt die alte, nach 10 Minuten laeuft sie ab. Im Controller-Modus bleibt der Hinweis ausgeblendet. Nur der Windows-Server kann Dateien anbieten (dort sitzt das Tray-Menue).
- Controller-Modus: Neigungssteuerung fuer den rechten Stick, ein- und ausschaltbar mit dem neuen Knopf ◎ oben in der Mitte (Standard aus, die Wahl wird pro Geraet gespeichert). Handy zu sich kippen = hoch, rechte Kante nach unten = rechts; volle Auslenkung bei 25 Grad, kleines Wackeln bleibt in einer Totzone. Die Nullstellung ist die Haltung beim Einschalten und wird nach dem Zurueckkehren in die App neu gesetzt. Liegt ein Finger auf dem rechten Stick, hat er Vorrang. Browser liefern die Bewegungssensoren nur ueber HTTPS - ohne zeigt der Controller einen Hinweis auf "HTTPS verwenden" im Tray. Auf dem iPhone fragt Safari beim Einschalten einmal nach der Erlaubnis.

## [2.23.0] - 2026-09-26

### Added

- Controller-Modus: Vorlagen fuer Xbox (farbige A/B/X/Y auf dunklen Tasten, Leuchtring als Xbox-Taste, runde View/Menu-Tasten, durchgehendes Steuerkreuz, geformte Trigger), PlayStation (farbige Symbole ✕○□△ als Grafik, vier getrennte spitze Richtungstasten, Share/Options/PS, L1/L2), Nintendo Switch (wie der Pro Controller: dunkle Tasten mit B/A/Y/X, Home-Taste mit Haus und Leuchtring, runde −/+, ZL/ZR) und Retro (wie ein SNES-Pad: rote/gelbe/blaue/gruene Aktionstasten, graues Steuerkreuz, schraege Select/Start, graue L/R; keine Sticks). Mit dem Stift oben in der Mitte laesst sich jede Taste, jeder Stick, das Steuerkreuz und der Tastenblock verschieben, vergroessern/verkleinern und ausblenden. Mit "Raster" (Standard an) rasten die Elemente beim Ziehen auf einem sichtbaren Gitter aus quadratischen Zellen ein, damit sie sauber in einer Reihe liegen. Das Layout wird pro Geraet gespeichert. Die Beschriftung aendert nur die Anzeige - die untere Aktionstaste loest immer Xbox-A aus, auch wenn dort wie bei Nintendo "B" steht.

## [2.22.0] - 2026-09-26

### Added

- Controller-Modus (nur Windows): Der neue Tab "Controller" macht das Handy zu einem virtuellen Xbox-360-Controller mit zwei Sticks, Steuerkreuz, A/B/X/Y, LB/RB, LT/RT, Back/Start/Xbox und L3/R3. Jedes verbundene Geraet bekommt einen eigenen Controller, mehrere Handys erscheinen in Spielen also als Spieler 1-4. Der Controller wird erst beim ersten Tastendruck angesteckt und beim Schliessen der Ansicht oder bei Verbindungsende wieder abgesteckt. Auf Touch-Geraeten wechselt die Ansicht in Vollbild und Querformat (nicht auf iOS). Windows braucht dafuer einmalig den Treiber ViGEmBus; solange er fehlt, bleibt der Tab ausgeblendet und das Tray-Menue zeigt "Controller-Treiber installieren...". Vibriert das Spiel den Controller, vibriert das Handy mit (nur Android; der Browser kennt nur an/aus, keine Staerke). LT/RT sind digital (ganz oder gar nicht).
- Client: Sobald eine neue Version im Hintergrund geladen ist, erscheint unten der Hinweis "Neue Version verfuegbar" mit "Neu laden". Bisher zeigte der Offline-Cache (Service Worker) nach einem Update weiter die alte Version, und die neue kam erst nach zweimal Neuladen an - ohne dass man das merkte.

### Changed

- Neues Logo: ein Mauszeiger mit Funkwellen auf dunkler Kachel statt des detailreichen YF-Rasterbilds, das im Tray bei 16 px nicht mehr zu erkennen war. Es ersetzt Favicon, Tray- und Installer-Icon, das Icon der `YFRemote.Server.exe` (bisher das Standard-Symbol), die PWA-Icons, die Android-App-Icons und das Android-Benachrichtigungs-Icon. Alle Dateien entstehen aus `branding/render_icons.py`, die 16-px-Stufe hat einen eigenen, kraeftigeren Bogen. Weil das neue Logo keine Buchstaben mehr enthaelt, steht im Kopf des Web-Clients jetzt "YFRemote" statt nur "Remote" neben dem Logo.

## [2.21.2] - 2026-09-24

### Changed

- Release-Pipeline: Nach jedem Release oeffnet `release.yml` selbst einen PR nach `develop`, der `[Unreleased]` im CHANGELOG in die gerade veroeffentlichte Version samt Datum umbenennt, und startet dafuer die CI. Bisher war das nach jedem Release ein eigener Handgriff. Kamen seit dem Release schon neue Eintraege nach `develop`, legt der Job nichts an und meldet eine Warnung - dann wie bisher von Hand umbenennen.

## [2.21.1] - 2026-09-24

### Fixed

- Windows: Getippter Text kam im Windows-11-Editor (Notepad) verstuemmelt an - ab einem Leerzeichen oder direkt nach ENTER wurde jedes Zeichen durch das zuletzt gesendete ersetzt ("123 456" wurde "123 666"). Der Editor verarbeitet die per `SendInput` als Unicode gesendeten Zeichen verspaetet und liest dann nur noch das letzte; in anderen Programmen (z. B. einem normalen Windows-Textfeld) trat das nicht auf. Der Server sendet die Zeichen jetzt mit 30 ms Abstand und gibt die Eingabesperre zwischen zwei Zeichen frei, damit Mausbewegungen anderer Geraete waehrend eines langen Textes nicht haengen. Ein Text mit 100 Zeichen braucht dadurch rund 3 Sekunden.
- WebSocket: Lehnte der Server eine Nachricht wegen des Rate-Limits (120 Nachrichten pro Sekunde) ab, fehlte in der Antwort die mitgeschickte `requestId`. Der Client konnte die Ablehnung so keinem Makro-Schritt zuordnen, wartete 5 Sekunden und meldete dann eine fehlende Bestaetigung statt des eigentlichen Grundes. Windows-, Linux- und Android-Server geben die `requestId` jetzt auch in dieser Antwort zurueck.
- Android-App: Scrollen mit zwei Fingern auf dem Touchpad lief in die entgegengesetzte Richtung wie mit einem Windows- oder Linux-Server - dieselbe Geste scrollte je nach Zielgeraet nach oben oder nach unten. Die App wertet `delta`/`deltaX` von `mouseScroll` jetzt wie das Mausrad unter Windows aus (positiv = nach oben bzw. nach rechts), auch mit der Einstellung "Scrollrichtung umkehren" verhalten sich beide Server damit gleich.
- Android-App: Die Aktion `text` meldete Erfolg, auch wenn gar kein Textfeld fokussiert war - der Text ging dann verloren, ohne dass das steuernde Geraet einen Fehler zeigte. Android stellt der Tastatur auch ohne Eingabefeld eine Verbindung zum Fenster bereit, die Text stillschweigend verwirft. Die App prueft jetzt, ob ein echtes Eingabefeld aktiv ist, und antwortet sonst mit "Kein fokussiertes Textfeld."
- Touchpad: Beim Scrollen mit zwei Fingern folgte der Inhalt nur senkrecht den Fingern, waagerecht lief er ihnen entgegen (Finger nach links, Seite wanderte nach rechts). Jetzt folgt der Inhalt in beiden Richtungen den Fingern wie auf einem Handy-Bildschirm. "Scrollrichtung umkehren" dreht weiterhin beide Achsen zusammen um. Gilt fuer Windows-, Linux- und Android-Server, weil nur der Client das Vorzeichen setzt.
- Windows: Mausbewegungen vom Touchpad liefen zusaetzlich durch die Windows-Option "Zeigerbeschleunigung verbessern" (Standard: an) - obendrauf auf die Beschleunigung, die der Client schon selbst rechnet. Gemessen landete dieselbe Strecke von 200 Einheiten je nach Tempo bei 142 bis 645 Pixeln: Feinbewegungen wurden zu kurz, schnelle Wischer schossen weit uebers Ziel. Der Server setzt den Zeiger jetzt absolut von der aktuellen Position aus, die Bewegung kommt 1:1 in Pixeln an, unabhaengig von der Windows-Einstellung und der Bildschirmskalierung. Die Zeigerbeschleunigung stellt allein der Client ein (Einstellung "Zeigerbeschleunigung").

## [2.21.0] - 2026-09-24

### Added

- Touchpad: Die Zwischenablage geht jetzt auch vom PC aufs Geraet (`GET /clipboard/text`) - bisher nur in die andere Richtung. Mit einem Windows-Server fragt der Zwischenablage-Knopf nach der Richtung ("An PC senden" / "Vom PC holen"), statt einen weiteren Knopf in die Zeile zu setzen, die auf einem 375 px breiten Handy sonst "Senden" in eine dritte Zeile gedraengt haette. Der geholte Text erscheint in einem Feld; ueber HTTPS kopiert "Kopieren" ihn direkt in die Zwischenablage des Geraets, ueber `http://<LAN-IP>` gibt der Browser diese Funktion nicht frei, dann wird der Text zum manuellen Markieren angezeigt. Linux kann die Zwischenablage noch nicht lesen und der Android-Server kennt den Endpunkt nicht - dort fuehrt der Knopf wie bisher direkt zum Einfuege-Feld. Die Antwort wird nie zwischengespeichert (`Cache-Control: no-store`), da sie Passwoerter enthalten kann.
- Infobereich: Jedes Mal, wenn ein gekoppeltes Geraet die Zwischenablage des PCs abholt, erscheint die Sprechblase "Zwischenablage gesendet" mit dem Namen des Geraets - so faellt am PC auf, wenn jemand unerwartet mitliest. Keine Meldung, wenn die Zwischenablage leer oder der Text zu lang war, denn dann wurde nichts uebertragen.

### Changed

- Release-Assets: Setup.exe und MSI heissen jetzt `YFRemote-win-Setup-X.Y.Z.exe` bzw. `YFRemote-win-X.Y.Z.msi` statt ohne Versionsnummer - wer direkt von GitHub Releases laedt, sieht so beim Speichern welche Version es ist. Die portable ZIP entfaellt (`--noPortable`): Setup.exe deckt den Installationsfall ab, ein zusaetzliches Format ohne echten Anwendungsfall spart Build-Zeit und Release-Groesse.

### Fixed

- Release-Pipeline: Setup.exe und MSI werden jetzt erst nach dem Hochladen umbenannt, per GitHub-API. Vorher benannte ein Schritt die Dateien vor `vpk upload github` um - `vpk` laedt aber die beim Packen erfassten Dateinamen hoch und fand `YFRemote-win-Setup.exe` nicht mehr, der erste Release-Lauf fuer diese Version brach deshalb ab (es blieb nur ein unveroeffentlichter Entwurf, das Auto-Update war nicht betroffen).
- Touchpad: Solange das Einfuege-Feld der Zwischenablage oder eine Statusmeldung (z. B. "Datei gesendet") eingeblendet war, rutschte die Touchpad-Flaeche in die Zeile der Maustasten und ueberdeckte Links-/Mittel-/Rechtsklick. Die Karte war ein Raster mit genau vier festen Zeilen, jedes zusaetzlich eingeblendete Element verschob die Zuordnung. Die Flaeche nimmt jetzt den Restplatz ein, egal wie viel darueber steht.

## [2.20.2] - 2026-09-23

### Fixed

- Zertifikatsdialog: Der Einleitungssatz behauptete, der QR-Code lade das Zertifikat auf das Geraet und erst danach sei die Verbindung verschluesselt. Beides war falsch: Auf Android laedt der QR-Code nur die Datei herunter, installiert wird sie separat ueber die Systemeinstellungen (der Weg dorthin stand schon im selben Dialog, nur unter einem Satz, der die Installation als erledigt darstellte). Und verschluesselt ist die Verbindung auch ohne installiertes Zertifikat - die Warnung betrifft die Echtheit des Servers, nicht die Verschluesselung.
- Infobereich-Menue: Die Rueckfrage beim Einschalten von HTTPS sagte, auf jedem Geraet muesse einmalig das Zertifikat installiert werden. Noetig ist das nicht - ohne Installation erscheint lediglich eine wegklickbare Zertifikatswarnung. Diktieren und Steuern funktionieren auch dann, weil ein Browser den sicheren Kontext am Schema (`https:`) festmacht und nicht an der Gueltigkeit des Zertifikats.

## [2.20.1] - 2026-09-23

### Fixed

- Release-Pipeline: Der Download der Android-cmdline-tools von Google laeuft jetzt mit `--retry 5 --retry-all-errors`. Ein einzelner Netzwerkaussetzer hatte den `release-android`-Job und damit den ganzen Release-Lauf von v2.20.0 abreissen lassen (`curl: (92) HTTP/2 stream 1 was not closed cleanly: INTERNAL_ERROR`); Windows- und Linux-Assets waren da bereits veroeffentlicht, nur die APK fehlte bis zum manuellen Neustart des Jobs.
- Release-Pipeline: Die APK haengt jetzt als `YFRemote-Android-vX.Y.Z.apk` am Release statt als `app-release.apk` (so in v2.18.2 bis v2.20.0). Das `#...`-Suffix von `gh release upload` setzt nur das Label des Assets, nicht seinen Namen - die Datei wird vor dem Upload umbenannt. Ausserdem `--clobber`, damit ein erneuter Lauf desselben Jobs nicht an einem bereits hochgeladenen Asset scheitert.

## [2.20.0] - 2026-09-23

### Added

- Infobereich-Menue: "HTTPS verwenden" schaltet HTTPS ohne Bearbeiten der appsettings.json ein und aus. Die Wahl landet in `%LOCALAPPDATA%\YFRemote\settings.json` - also neben `devices.json` und nicht im `current`-Ordner, den Velopack bei jedem Update ersetzt - und YFRemote startet danach auf Nachfrage selbst neu. Der Dialog nennt vorher beide Folgen: alle gekoppelten Geraete muessen neu gekoppelt werden (die Seite bekommt eine neue Adresse), und auf jedem Geraet ist einmalig das Zertifikat zu installieren. Steht unter `Server:Host` ein Name statt einer IP, lehnt der Schalter mit Begruendung ab, statt den Neustart im Startfehler enden zu lassen. `Https:Enabled` in der appsettings.json und Umgebungsvariablen funktionieren unveraendert; ausdrueckliche Kommandozeilenargumente haben weiterhin Vorrang vor der gespeicherten Einstellung.

### Fixed

- Diktieren im Touchpad-Textfeld meldete ueber die LAN-Adresse nur "Mikrofonzugriff wurde verweigert", ohne dass sich daran etwas aendern liess: Browser geben Mikrofon, Kamera und Zwischenablage nur in einem sicheren Kontext frei, und `http://<LAN-IP>` ist keiner - die Freigabe laesst sich fuer so eine Seite in den Browser-Einstellungen auch gar nicht erteilen. Der Client erkennt das jetzt vorab und nennt den Grund samt Abhilfe ("Setze in der appsettings.json des Servers `"Https": { "Enabled": true }` und starte ihn neu"), statt den Browser erst ins Leere laufen zu lassen. Ueber `http://localhost` (Server auf demselben Rechner) und ueber HTTPS funktioniert das Diktat unveraendert.
- Touchpad-Textfeld auf dem Handy: Mikrofon, Datei, Zwischenablage, "Live" und "Senden" standen in derselben Zeile wie das Eingabefeld und quetschten es auf wenige Zeichen zusammen (auf einem 412 px breiten Bildschirm war nur noch "Te" vom Platzhalter zu sehen). Das Eingabefeld bekommt jetzt eine eigene Zeile, die Schalter ruecken darunter; ab 540 px Breite bleibt das bisherige einzeilige Layout.

## [2.19.0] - 2026-09-23

### Added

- Android-App: Die Setup-Seite zeigt jetzt pro Berechtigung eine Statuszeile statt den fehlenden Schalter erst als Fehler pro Aktion auf dem steuernden Geraet sichtbar zu machen. Die Tastatur-Zeile unterscheidet dabei "aktiviert, aber nicht ausgewaehlt" von "inaktiv" - Android braucht beide Schritte -, ein Button "Tastatur auswaehlen" oeffnet den System-Auswahldialog direkt, und ein Hinweis nennt "Eingeschraenkte Einstellungen zulassen", das Android 13+ bei per APK installierten Apps fuer Bedienungshilfen verlangt.
- Android-App: Die YFRemote-Tastatur zeigt beim Tippen am Telefon selbst eine Leiste mit einem "Andere Tastatur"-Button. Vorher war sie eine unsichtbare 1x1-View, dadurch stand waehrend ihrer Auswahl gar keine bedienbare Tastatur mehr zur Verfuegung und der Weg zurueck fuehrte nur ueber die Systemeinstellungen.
- Android-App: eigenes Erscheinungsbild statt der Android-Standardansicht - das Logo aus `client/public/brand-mark-*.png` ist jetzt App-Icon (adaptiv, mit eigenem Hintergrund) und Kopfzeile der Setup-Seite, dazu ein dunkles Theme in den Farben des Web-Clients, Karten statt loser Buttons, farbige Statuspunkte fuer Dienst/Bedienungshilfe/Tastatur und ein eigenes Benachrichtigungs-Icon statt des generischen System-Icons.
- Der Remote-Tab passt sich der Gegenstelle an: `GET /health` meldet jetzt zusaetzlich ein `platform`-Feld ("windows", "linux", "android"), und bei einer Verbindung zu einem Android-Server wechselt der Client in ein eigenes Layout-Profil "Android". Dort fehlen die Buttons, die ein Telefon nicht ausfuehren kann (Tab zurueck/weiter, Tab schliessen/wiederherstellen, Vollbild, Neustart, Herunterfahren), dafuer gibt es Home, Uebersicht und Bildschirm sperren. Das Profil ist normal editierbar; beim naechsten Verbinden mit einem PC schaltet der Client auf das vorherige Profil zurueck.

### Fixed

- Android-App: Taps und Wischgesten landeten um die Hoehe der Statusleiste neben dem sichtbaren Cursor, weil das Overlay-Fenster ohne `FLAG_LAYOUT_IN_SCREEN` unterhalb der Statusleiste positioniert wird, `dispatchGesture()` aber in Display-Koordinaten arbeitet. Getippte Buttons wurden dadurch verfehlt.
- Android-App: Texte der Setup-Seite, der Benachrichtigung und der Fehlermeldungen zeigen jetzt echte Umlaute ("Gerät", "läuft", "möglich") statt "Geraet"/"laeuft"/"moeglich".
- Kopplungsseite des Clients: Bei einem Android-Server steht dort jetzt "Mit deinem Android-Gerät verbinden" samt Hinweis auf die YFRemote-App statt "Mit deinem PC verbinden" und dem Infobereich-Hinweis; die Plattform kommt vorab aus `GET /health`. Auch der Live-Eingabe-Hinweis im Touchpad-Textfeld sagt jetzt "Gerät" statt "PC".
- Android-App: Drag (Antippen, Halten, Ziehen im Touchpad) funktionierte nicht - jede Fortsetzung der Geste wurde von Android abgebrochen ("Geste abgebrochen" im Log), weil die fortgesetzte Stroke nicht am Endpunkt der vorherigen begann. Sie startet jetzt dort und zieht eine Linie zum Cursor; auf einem Samsung SM-S938B mit 25 Moves im 16-ms-Takt geprueft (Liste scrollt, keine Abbrueche, kein haengender Finger).
- Build: `tests/` und lokale Publish-Ausgaben (`publish/`, `publish-linux/`) sind jetzt aus den Default-Globs des Server-Projekts ausgeschlossen. Vorher landeten sie im Output-Ordner (`bin/Release/net10.0/tests/...`), der beim naechsten Build wieder mitgeglobt wurde - die Verschachtelung wuchs mit jedem `dotnet build`/`dotnet test`, bis allein die Projektauswertung Minuten dauerte. Sauberer Build danach: 14 s, Rebuild 4 s, keine verschachtelten Ordner. Die CI war nicht betroffen, weil sie jedes Mal frisch startet.
- Linux: Nach dem Start des Servers gingen die ersten Tastendruecke beziehungsweise Mausbewegungen verloren - das virtuelle Geraet wird erst beim ersten Sendevorgang angelegt und X11/libinput oeffnet es einen Moment spaeter (auf einer Linux-Mint-VM fehlte der komplette erste Text). Der Server wartet jetzt nach dem Anlegen jedes Geraets 500 ms, bevor er die ersten Events schreibt; nur der allererste Tastendruck bzw. die erste Mausbewegung nach dem Start ist dadurch minimal verzoegert.
- Kopplungsseite des Clients: Bei einem Linux-Server steht dort jetzt "Gib die sechsstellige PIN ein, die YFRemote im Terminal des Ziel-PCs ausgibt" (als Dienst: im Journal) statt des Hinweises auf das Infobereich-Symbol - Linux hat kein Tray. Der Client merkt sich dafuer die Plattform aus `GET /health` als `serverPlatform` (windows/linux/android) statt nur "Android ja/nein".

## [2.18.2] - 2026-09-22

### Fixed

- Release-Pipeline: Das Akzeptieren der Android-SDK-Lizenzen im `release-android`-Job scheiterte an `pipefail`. Keine Aenderung an Server, Client oder App.

## [2.18.1] - 2026-09-22

### Fixed

- Release-Pipeline: `android-actions/setup-android` im `release-android`-Job durch ein direktes Setup der Android-cmdline-tools ersetzt. Keine Aenderung an Server, Client oder App.

## [2.18.0] - 2026-09-22

### Added

- Experimenteller Android-Server-Prototyp unter `android/` (Kotlin + Ktor): dieselbe Pairing-/WebSocket-API wie der Windows/Linux-Server, plus `AccessibilityService`-basierte Zeigersteuerung, eine eigene Tastatur (IME) fuers Tippen, Datei- und Zwischenablage-Uebertragung. Noch kein Bestandteil der Windows/Linux-App-Erfahrung und noch nicht auf echter Hardware verifiziert - siehe `android/PLAN.md`. Die Release-Pipeline baut ab jetzt zusaetzlich eine signierte APK (siehe `release-android`-Job in `release.yml`), sobald die dafuer noetigen Signing-Secrets hinterlegt sind.

## [2.17.0] - 2026-09-22

### Added

- Touchpad text field: a microphone button dictates via the browser's speech recognition instead of typing. With "Live" on, dictated text is sent as it is recognized, same as typing; with it off, it only fills the field for review before "Senden". Multiple sentences append instead of overwriting each other as long as the button stays on. Not shown on browsers without speech recognition support (e.g. Firefox).
- The client now supports English in addition to German. Switch via the new "Sprache"/"Language" field in Settings — German stays the default, and the choice is remembered on the device.
- The client now caches its app shell via an Angular service worker, so it loads even over a flaky connection once it has been opened once. Production builds only; a `dotnet run`/`ng serve` dev session is unaffected.
- The install manifest now ships properly sized 192x192 and 512x512 icons plus a maskable variant, so Android/desktop installs get a crisp, adaptive-icon-compatible app icon instead of one giant PNG scaled down.
- Settings: a "Zuletzt verbunden"/"Recently connected" list under Host/IP remembers up to 6 previously used servers (this device only) so switching between multiple PCs no longer means retyping host and port each time.
- Every button on the Remote page — built-in or custom — can now have its own background color. Opening a button in edit mode reveals "Eigene Farbe verwenden" with a color picker; icon and label switch between black and white automatically for readable contrast. A built-in button's label/icon/action stay fixed; only its color is editable.
- A new upload button next to the touchpad's text field sends a file from the phone to the PC (`POST /files`, same PIN/pairing gate as everything else); it's saved into `Dokumente\YFRemote`, with a Windows tray notification once it arrives. A second file with the same name gets a `(2)`-suffixed name instead of overwriting the first. Size is capped at 200 MB by default (`FileTransfer:MaxFileSizeBytes` in `appsettings.json`).
- A new clipboard button next to the touchpad's text field sends text or an image from the phone's clipboard straight into the PC's clipboard: tap the button, then paste (the browser's own paste gesture — reading the clipboard directly isn't possible without HTTPS). Windows only for now; capped at 200,000 characters / 20 MB by default (`Clipboard:MaxTextLength`/`Clipboard:MaxImageSizeBytes` in `appsettings.json`).

### Fixed

- A built-in button not yet present in a saved layout (e.g. "Vorheriger"/"Stopp"/"Nächster" or "Ruhemodus"/"Neustart"/"Herunterfahren" on a layout saved before they existed) was auto-placed as a tiny 1x1 cell instead of its intended size, rendering with a cut-off label. It now gets its real default size, and an existing layout already stuck with a 1x1 built-in self-heals to the correct size the next time it loads.
- Color swatches in the custom style editor ("Eigener Stil") had square corners despite the app's rounded design language — most visibly on Android, where the native color-picker preview ignores CSS styling entirely. Swatches now show the picked color as their own clipped background instead of relying on the browser to round it. The "Profi: alle Farben einzeln" section also now animates open/closed with a rotating arrow instead of snapping instantly.
- Dialog close buttons (Settings, "Eigener Stil", Button-Editor) showed a plain "x" character instead of an icon; they now use the same X icon as the rest of the app.
- File transfer: a Windows-style path-traversal filename (`..\..\evil.exe`) sent by a client was only sanitized on Windows, since `Path.GetFileName` doesn't treat `\` as a separator on Linux. Filenames are now trimmed at the last `/` or `\` regardless of the server's OS.

## [2.15.0] - 2026-09-21

### Added

- iOS: added to the home screen, YFRemote now starts as a standalone app without the Safari address and tab bars, under the name "YFRemote". The status bar stays transparent over the app background.
- Optional HTTPS. With `Https:Enabled` set in `appsettings.json`, the server additionally listens on port 5443 (`Https:Port`) with a certificate it issues itself. The key material stays on the PC: a local certificate authority is created once under `%LOCALAPPDATA%\YFRemote\ca.pfx`, protected with DPAPI on Windows and with file permissions on Linux. Its public certificate is available at `/ca.crt` over plain HTTP, so it can be installed on a device before that device trusts the server. Once installed, the connection is encrypted without a browser warning, which is also what a browser requires before it will install the page as an app or run a service worker. HTTP on port 5050 stays switched on and unchanged; existing setups are unaffected.
- The server certificate covers every local IPv4 address and is reissued automatically when the network address changes, so a new address from the router does not require installing the certificate again.
- Tray menu: "Zertifikat installieren..." shows a QR code that loads the certificate onto a phone or tablet, together with the steps needed on Android and iOS to actually trust it. The entry only appears when HTTPS is switched on, and the QR code deliberately points at the HTTP address, because the device cannot trust the HTTPS one yet.

## [2.14.0] - 2026-09-20

### Added

- Three power buttons: "Ruhemodus", "Neustart" and "Herunterfahren" put the PC into standby, restart it or shut it down. Because none of that can be taken back from a phone, each one asks for confirmation before it is sent. On Windows they use `shutdown.exe` and the system standby call, on Linux `systemctl`; a command the machine refuses (for example for lack of privileges) is reported as an error instead of silently counting as success.

## [2.13.1] - 2026-09-19

### Fixed

- Button editor: on phones the key picker shows its category headings again (Modifikatoren, Navigation, Funktionstasten, Buchstaben, Zahlen). The compact full-height key grid of the keyboard tab no longer leaks into the editor dialog, where the keys now wrap per category as on a desktop.

## [2.13.0] - 2026-09-19

### Added

- Own styles. Settings → "Neuer Stil" opens an editor for colors (accent, background, surfaces, buttons, text, lines, warning), border thickness, corner rounding, shadows, gradients, background grid, fonts and text size; a "Profi" section sets each of the 36 color tokens on its own. Changes are visible while editing, several styles can be kept side by side, and they can be exported to and imported from a JSON file. An own style brings its own light or dark.
- Three styles, selectable under Settings → "Stil" and combinable with light and dark mode: "Standard" (the existing look), "Futuristisch" (neon cyan and violet, glow, sharper corners, monospace headings, visible grid) and "Minimalistisch" (flat monochrome, no gradients, glow or shadows). The choice is remembered and applied before the page first renders.
- Light mode. Settings → "Darstellung" chooses between "Wie das Gerät (System)" (the default, follows the phone's light/dark setting), "Hell" and "Dunkel". The choice is remembered and applied before the page first renders, so it never flashes the wrong mode on load. The browser bar color follows along.
- Settings: a "Mausbeschleunigung" switch turns the touchpad's pointer acceleration off, so
  cursor movement stays 1:1 regardless of finger speed. It is on by default.

### Fixed

- Phone layout: the touchpad tab no longer runs off the right edge of the screen (the gesture chips, the "Senden" button and "Rechtsklick" were cut off); on phones the gesture hints now sit in the middle of the touchpad. The Live switch shows an on/off indicator.
- Phone layout: the Backspace key on the keyboard tab is labelled "⌫" so it fits its button, and key labels can no longer spill outside their button.
- Settings: the on/off switches are full-width rows like the other fields instead of pills with wrapped text.

## [2.12.0] - 2026-09-19

### Added

- Touchpad: pointer acceleration. Slow finger movement stays 1:1 for precise positioning, fast
  swipes move the cursor up to three times as far.
- Touchpad: tap, then touch down again and move to drag with the left button held (moving
  windows, selecting text). Two quick taps give a double click. A single tap's left click now
  arrives about 0.2 seconds later, because the touchpad first waits to see whether a drag
  follows.
- Touchpad: a short three-finger tap sends a middle click.
- Touchpad text field: a "Live" switch sends every keystroke to the PC immediately, including
  backspace and Enter, instead of waiting for "Senden". Autocorrect replacements from the
  phone keyboard are sent as the matching backspaces plus the new text. The switch is
  remembered across reloads.
- New keys: Home (Pos1), End (Ende), Page Up/Down (Bild ↑/↓) and Print Screen (Druck) on the
  keyboard tab and for custom buttons, on Windows and Linux.
- New built-in buttons for previous track, stop and next track, placed below the volume
  buttons. Existing custom layouts get them in the first free spot.
- Settings: scroll speed and a switch to reverse the scroll direction of the two-finger
  gesture.
- Short vibration on button presses, clicks and macros (Android only; can be turned off in the
  settings).
- Web app manifest, theme color and home-screen icon, so "Add to home screen" shows the YF
  icon and opens without the browser bar where the browser allows it.

## [2.11.0] - 2026-09-19

### Added

- Touchpad: a short two-finger tap sends a right click, like on a laptop trackpad. While the
  two fingers could still be a tap, small jitter no longer scrolls the page.

### Changed

- GitHub Releases now carry release notes: `release.yml` copies the version's section of this
  changelog into the release text instead of leaving it empty. The Linux beta note appended
  to it now says the backend is verified on x86_64 instead of untested.

## [2.10.0] - 2026-09-19

_Merge of `develop` into `main`; the Linux PIN/verification changes it carries already shipped
in 2.9.0._

### Changed

- README and AGENTS.md now describe the Linux backend as verified on x86_64 (arm64 and the
  installed package still unverified) and record the `release-linux` job's first successful
  run.
- Disabled Angular CLI analytics prompts in `client/angular.json`, and ignored the local
  `publish-linux/` output folder.

## [2.9.0] - 2026-09-19

### Added

- On Linux, the pairing PIN is printed to the console (or `journalctl --user -u yfremote` when
  running as a systemd service) at startup, since there is no tray to show it in.

### Changed

- Verified the Linux `uinput` input backend end-to-end on a real x86_64 kernel (Linux Mint VM,
  paired phone over the LAN). arm64 and the Velopack-installed package remain unverified, so
  Linux stays on the `-beta` channels.

## [2.8.2] - 2026-09-17

### Added

- This `CHANGELOG.md`, backfilled from the release history.

### Changed

- Reworked the README with release/build/download badges, a Mermaid diagram of the core
  concept, and a Features section, and translated it to English to match the project's
  commit-message convention.

## [2.8.1] - 2026-09-17

### Fixed

- Linux release packaging: pass `--merge` to the Linux `vpk` upload so it no longer collides
  with the Windows release publish step.

## [2.8.0] - 2026-09-17

### Added

- Linux (beta) input backend built on `/dev/uinput`, and multi-targeted the Server to
  `net10.0`/`net10.0-windows` so the same code builds portably on Linux.
- Linux release packaging and a dedicated Linux CI job. The Linux release channel is labeled
  "beta" because the uinput path has not yet been verified against real hardware.

### Fixed

- Scoped the Linux CI job's restore to the `net10.0` target only.
- Set `EnableWindowsTargeting` so the cross-targeted project restores/builds on a Linux host.
- Fixed two real Linux test failures found by the first real Linux CI run.

### Changed

- Documented the CI workflow and the required status check on `main`.
- Bumped npm/yarn dependencies (Dependabot).

## [2.7.0] - 2026-09-17

### Changed

- **Merged the previously separate `YFRemote.Client` repository into this repository as a
  monorepo** (`client/`). Server and Client are now versioned, built, and released from a
  single commit; the Client is excluded from the Server's own MSBuild globs and built from this
  repository in CI instead of being checked out separately.

### Added

_Carried over from the Client's own history, now tracked in this repository's changelog for the
first time — these features had already shipped previously through the Client's own release
channel, not new in v2.7.0 itself:_

- Angular-based remote control UI (touchpad, keyboard tab, custom buttons) behind a PIN pairing
  gate.
- Freely positionable, user-editable custom button layout with multi-step action chains.
- Layout profiles with JSON export/import, and device self-service (unpair from settings).
- Same-origin connections, with the server confirming each macro step before the client
  advances.
- Multi-finger touchpad gestures: two-finger vertical/horizontal scroll, middle-button click,
  and press-and-hold dragging.
- Mobile layout fixes (prevent page scrolling on Chrome, fit touchpad/keyboard views).
- YF brand mark as the application and browser-tab icon.

## [2.6.2] - 2026-09-15

### Testing

- Added dedicated test coverage for `DiagnosticPaths`.

## [2.6.1] - 2026-09-15

### Changed

- Updated MSTest to 4.4.0.

### Testing

- Added HTTP-layer integration tests for pairing and WebSocket endpoints.

## [2.6.0] - 2026-09-03

### Changed

- Added a `build-and-test` CI pipeline that runs on every pull request.

### Testing

- Added coverage for `WindowsInputSender` locking behavior and `ServerOptions` validation.

## [2.5.0] - 2026-09-01

### Added

- Horizontal mouse scroll support.
- Per-connection rate limiting for WebSocket action messages, as a backstop against a flooding
  bug or misbehaving client.

### Fixed

- Pairing lockouts are now persisted, and open sockets are force-closed when a device is
  unpaired.

### Testing

- Added coverage for `WindowsMouseService`, the WebSocket handler, and the
  network/startup/update services.

## [2.4.2] - 2026-08-31

No source changes — release pipeline re-run of [2.4.0](#240---2026-08-24).

## [2.4.1] - 2026-08-28

No source changes — release pipeline re-run of [2.4.0](#240---2026-08-24).

## [2.4.0] - 2026-08-24

### Added

- Middle-click and press-and-hold mouse actions.

### Changed

- Fixed stale local repository paths referenced in `CLAUDE.md`/`AGENTS.md`.

## [2.3.1] - 2026-08-23

No source changes — release pipeline re-run of [2.3.0](#230---2026-08-23).

## [2.3.0] - 2026-08-23

### Added

- Improved remote management and diagnostics.

## [2.2.0] - 2026-08-22

### Added

- Hardened pairing and confirmation of remote actions.

### Changed

- Merged reliability improvements from `develop`.

## [2.1.0] - 2026-08-22

### Added

- Modernized the remote web interface.
- YFRemote logo in the README.

### Fixed

- Web assets are now copied to the build output correctly.

## [2.0.0] - 2026-08-21

### Added

- **Breaking:** device pairing via PIN is now required before `/ws` accepts input, closing the
  previous "no auth" gap where simply reaching the bound port was enough to send input.

## [1.4.0] - 2026-08-21

No source changes — release pipeline re-run of [1.3.0](#130---2026-08-21).

## [1.3.0] - 2026-08-21

### Added

- A `text` action that types arbitrary Unicode text via `SendInput`.

## [1.2.0] - 2026-08-20

No source changes — release pipeline re-run of [1.1.1](#111---2026-08-20).

## [1.1.1] - 2026-08-20

### Fixed

- Validate the `Origin` header on `/ws` to block cross-origin control.

### Changed

- Shortened the README and linked out to the wiki.

## [1.1.0] - 2026-08-20

### Added

- Automatic semantic-version release pipeline — the basis of today's `auto-tag.yml` /
  `release.yml`.

## [1.0.4] - 2026-08-19

### Added

- Option to launch YFRemote automatically at Windows login.

## [1.0.3] - 2026-08-19

### Changed

- Improved user documentation.

## [1.0.2] - 2026-08-19

### Added

- Configurable MSI installer.

## [1.0.1] - 2026-08-19

No source changes — release pipeline re-run of [1.0.0](#100---2026-08-19).

## [1.0.0] - 2026-08-19

### Added

- Initial release: Windows tray application hosting the local control server, with automatic
  updates via Velopack.
