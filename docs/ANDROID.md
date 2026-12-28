# Android support

Moved out of [AGENTS.md](../AGENTS.md) unchanged to keep that file readable for release work.
AGENTS.md has the summary and the status; this file is the full record. Keep it up to date in
the same change that touches the code.

An Android APK that runs its own server, so a second device can open the same Angular Client and
remote-control the Android device itself — the same product idea as
[Linux support](LINUX.md) (server runs *on* the target device), but for a device where
`SendInput`/`uinput`-style raw injection isn't available without root. Implemented under
`android/` (native Kotlin + Ktor, its own Gradle build) and merged to `develop` — pairing, the
virtual cursor, typing, the remaining actions, and its own branding are all in place and verified
on real hardware. Released with every version since v2.18.2: the `release-android` job in
`release.yml` attaches a signed `YFRemote-Android-vX.Y.Z.apk` (see "Status" below). [`android/PLAN.md`](../android/PLAN.md) is the
executable roadmap this section summarizes, including the full action-by-action
protocol-compatibility table; read it for implementation detail beyond the decisions recorded
here.

**Why not extend the existing multi-targeted `.csproj`.** `Microsoft.AspNetCore.App` has no
runtime pack for `android-arm64`/`android-x64` — Kestrel is unsupported on Android TFMs
(`dotnet/aspnetcore#35077`, `#60259`). Hosting it there requires unofficial DLL-copying hacks
with no stability guarantee across SDK updates. The Android server is therefore a **separate
native Kotlin + Ktor** project (`android/`, its own Gradle build, no relation to
`YFRemote.Server.csproj`'s `TargetFrameworks`), not a third multi-target leg. It re-implements
the pairing/action protocol against the same wire format the Windows/Linux server and the
Angular Client already use — see `Services/PairingService.cs` and
`Services/RemoteActionHandler.cs` for the exact semantics to match (6-digit PIN with a 10-minute
lifetime, PIN rotates only after a successful pairing write, SHA-256-hashed device tokens, 5
failed attempts per IP → 60s lockout). The Angular Client is reused unmodified: it derives its
HTTP/WebSocket origin from `location.origin` (`client/src/app/remote/server-config.ts`), so
serving the same production `client/dist` bundle from the Ktor server's assets keeps the Client
same-origin and protocol-compatible with no Client changes.

**Screen mirroring (opt-in via `MediaProjection`).** In addition to controlling a visible Android
device without video, the Android server supports the Client's "Bildschirm" tab via opt-in
`MediaProjection` ("Bildschirm freigeben" under "Freigeben", `FOREGROUND_SERVICE_MEDIA_PROJECTION`,
`AndroidScreenCapture.kt` + `Fmp4Writer.kt`): `GET /health` reports `screen: true`,
`GET /screen/video` streams hardware-encoded H.264 in fragmented MP4 (falling back to JPEG on
`GET /screen`, plus `GET /screen/monitors`), and `screenClick`/`screenMove` dispatch direct taps,
long-presses, and drags through `YFRemoteAccessibilityService`. While screen sharing is off, the
screen endpoints return `503` and the Client shows a prompt to enable it on the Android device.
Android 14+ allows only one `createVirtualDisplay()` per consent, so video and JPEG share one
`VirtualDisplay` and swap its surface: the newest request of a device takes over, other devices get
`503` while a video runs. Reconnect, rotation, screenshot and unpairing are checked on the Android 15
emulator, not yet on a phone.

**The app is also a controller.** (`SetupActivity.kt` holds lifecycle, layout and `refreshUi`; each section is a file of extension functions: `SetupRemoteDevices.kt`, `SetupSharePage.kt`, `SetupGamepadPage.kt`, `SetupSettingsPage.kt`, with the shared views in `SetupWidgets.kt`.) `SetupActivity`'s "Steuern" section lists devices
this phone controls (`remote/RemoteDevices`, in `SharedPreferences`) with an online dot from
polling their unauthenticated `GET /health`. Below, "Im Netzwerk gefunden" lists devices that
answer the UDP search of `remote/Discovery` (same protocol as the PC, see ARCHITECTURE.md "Network
discovery"; searched on opening and every 30 s while shown, plus "Erneut suchen"), minus the saved
ones, each with "Hinzufügen". While the server runs, `KtorServer` starts `Discovery.Responder`, so
the phone itself shows up on PCs. Not yet checked on a phone, in particular not whether broadcasts
still arrive with the screen off (else a `WifiManager.MulticastLock` would be needed). When the list holds both `http://` and `https://`
entries (often the same PC twice), a "Unverschlüsselt | Verschlüsselt" switch above it shows one
kind at a time; the choice is the `deviceTabSecure` preference (default encrypted), and with only
one kind there is no switch. Long-pressing an entry and dropping it on another moves it to that
entry's place (`RemoteDevices.move`, the stored list order is the display order; within the switch
only among the shown kind); TalkBack gets "Nach oben/unten verschieben" as accessibility actions
instead, and the list is not rebuilt while a drag runs. Each entry shows its name, with address and
"verschlüsselt" (HTTPS) as secondary text; the name is the `name` from `/health`
(`Environment.MachineName` on the PC, `Settings.Global.DEVICE_NAME` on Android) unless the user set
one under "Bearbeiten" (`RemoteDevice.named`; older entries count as named when their name differs
from the address). The `macAddress` from that response
is stored with the device; while it is offline, "Aufwecken" sends a Wake-on-LAN magic packet
(`remote/WakeOnLan`, UDP port 9 to `255.255.255.255` and every interface's broadcast address) —
native, because the browser Client cannot send UDP. If `/health` reported `macAddressWireless`, the
confirmation toast warns that most PCs do not wake over Wi-Fi. Opening one starts
`remote/RemoteWebActivity`, a plain `WebView` on `http://<host>:<port>/` — the target serves the
same Angular Client, which does the PIN pairing itself and keeps its token in the WebView's
per-origin `localStorage`, exactly like a browser. No native protocol code on this side, hence
`usesCleartextTraffic`. The WebView cannot save the Client's `blob:` downloads, so
`RemoteWebActivity` injects `window.YFRemoteDownloads` and the Client's `FileTransferService`
hands "Laden" on a file offer to it (`DOWNLOAD_BRIDGE`) instead of fetching: the app enqueues
`GET /files/{id}` with the `Bearer` token in Android's `DownloadManager` (Android 10+,
`Downloads/YFRemote`), only for URLs on the loaded target's own origin. The WebView refuses the
microphone over `http://`, so dictation goes through a second bridge, `window.YFRemoteSpeech`:
the app recognizes speech with Android's `SpeechRecognizer` (asking for `RECORD_AUDIO` on first
use) and answers with `yfremote-speech` events (`SPEECH_BRIDGE` in the Client). For the Screen
tab's live phone-to-PC microphone, `RemoteWebActivity` exposes a native bridge `window.YFRemoteMic`
(`NativeMicrophoneStreamer`, target origin only, requesting `RECORD_AUDIO` on first use) that
captures mono 16-bit PCM via `AudioRecord` and streams it over an OkHttp WebSocket using
`PinnedCa` to `/microphone/ws`, avoiding WebView's `getUserMedia`/self-signed TLS restrictions and
working over HTTPS, HTTP, and USB alike; `WebChromeClient.onPermissionRequest` still grants
`RESOURCE_AUDIO_CAPTURE` exclusively for the paired target's origin as a fallback. Files that only
exist in the Client (the settings dialog's JSON exports, an image fetched from the PC clipboard)
have no URL for `DownloadManager`, so the Client's `FILE_SAVER` hands them to
`YFRemoteDownloads.save(fileName, mimeType, base64)`, which writes them through
`MediaStore.Downloads` into `Downloads/YFRemote` - only while the loaded page is still on the
target's origin. An older app without `save` makes `FILE_SAVER` report failure instead of
clicking a dead `blob:` link. `window.YFRemoteRing` (`start()`/`stop()`, target origin only) is
the native side of the tray's "Gerät klingeln lassen": the Client's `RING_PLAYER` calls it on a
`ring` push, and `remote/PhoneRinger` loops the default alarm tone through a `MediaPlayer` with
`USAGE_ALARM`, the alarm stream at full volume (restored on stop), so a silent phone rings too, plus
a high-importance notification (`yfremote_ring`, id 4) whose "Stopp" action or swipe answers with a
`yfremote-ring-stop` event that clears the Client's overlay. `PhoneRinger` is one object per
process, so the WebView and the background socket never play two tones. That socket is
`remote/RingListenerService` (configured in the Settings view opened via the gear icon in `SetupActivity`'s header, off by default,
`ring_listener` prefs): a `dataSync` foreground service (silent `IMPORTANCE_LOW` notification on channel `yfremote_connection`,
id 5; legacy `yfremote_listener` channel deleted) holding a single OkHttp WebSocket to the one PC explicitly chosen by the user (`targetUrl`/`targetChosen` prefs; initial upgrade migrates once to the first device with a token), `/ws?background=1` with a 30 s
ping, reconnecting after 2 s / 5 s doubling to 1 min (that wait stands still in deep sleep, so `ACTION_SCREEN_ON` and a new default
network end it at once), and switching to `AUTH_REQUIRED` on 401. Opening another PC under "Steuern" (`RemoteDevices.setLast`) never changes the Sync PC, and removing the chosen PC clears `targetUrl` instead of jumping to another device. It restarts on boot
(`BootReceiver`), after an app update (`MY_PACKAGE_REPLACED` on the same receiver; an update kills
the service and Android does not restart it, checked on an emulator on 2026-12-01), on app start, and whenever the chosen target is changed, renamed, removed, or receives a token.
Without it, a ring only reaches the phone while `RemoteWebActivity` is connected. Its permanent notification
shows the live connection state ("YFRemote – Verbunden mit <PC>", "Verbinde mit <PC> …", "<PC> neu koppeln", or "Kein PC gewählt"), lists active features, and tapping it opens `SetupActivity` directly in Settings (`EXTRA_OPEN_SETTINGS`). Two options in the "Teilen & Benachrichtigungen" Settings card
(prefs `notifications`/`clipboard`, only effective while the service is on), modeled on Phone Link:
- "Benachrichtigungen senden": `media/MediaAccessListener` (the notification listener that so far only
  unlocked `MediaSessionManager`) sends every new clearable, non-ongoing, non-summary notification of
  another app as `{"type":"phoneNotification","id","name","title","text","icon"}` (trimmed to 100/200/1000
  characters, the same title+text per key only once, with the app's launcher icon cached per package as a
  Base64 PNG ≤ 24 KB) over the single Sync PC socket
  (`RingListenerService.broadcast`, only while `CONNECTED`); `id` is the hex `hashCode` of the notification key
  (`MediaAccessListener.idOf`). On Windows, `PhoneToasts` caches the validated PNG by hash in
  `%LOCALAPPDATA%\YFRemote\toast-icons\` and displays it via `appLogoOverride` in the toast. Removing it on the phone sends `phoneNotificationRemoved` with that
  id; a `dismissPhoneNotification` push from the PC (dismissed there) makes the listener
  `cancelNotification` it. `canReply: true` marks a notification with a free-form `RemoteInput`; the push
  `{"type":"replyPhoneNotification","id","replyId","text"}` hands the text to that action and is answered
  with `{"type":"phoneReplyResult","id":replyId,"sent"}`. The app's own update that repeats the reply is
  not forwarded. "Apps auswählen" lists every app that has posted one since
  (`seenApps`) with a checkbox; unticked ones (`mutedApps`) are not sent, new apps are. The PC shows
  them as Windows notifications, see ARCHITECTURE.md.
- A pushed `notification` (the text of a `notifyDevices` macro step, see ARCHITECTURE.md; Windows
  notifications only go to an open page) becomes a system notification (channel `yfremote_message`, high
  importance, id 7, tagged with its text, so different ones stand side by side). It stays away while
  `RemoteWebActivity.visibleOrigin` is that PC: the page on screen shows the text itself.
- The service also reports the battery (`ACTION_BATTERY_CHANGED`, only on a new level or charging
  state, and on every connect) as `{"type":"phoneStatus","batteryLevel","charging"}` to that single Sync PC.
- "Zwischenablage abgleichen": the Sync PC socket sends `clipboardSync` with `catchUp: true` on open (see
  ARCHITECTURE.md), after anything still unsent from the phone; a pushed `clipboard` text is
  written to the phone clipboard with a silent "Am PC kopiert (PC)" notification (channel
  `yfremote_clipboard`, id 6, gone after 10 s). A pushed `clipboard` with `imageId` fetches the PNG from
  `GET /clipboard/image` on a serialized queue, stores it via `ClipboardBridge.setImage` (pruning older cached PNGs
  in `cacheDir/clipboard/`), and shows the same silent notification with a downscaled `BigPictureStyle` preview.
  Phone to PC: since
  Android 10 only the focused app or the selected IME may read the clipboard, so
  `YFRemoteAccessibilityService` watches `TYPE_VIEW_CLICKED` of other apps and
  `TYPE_NOTIFICATION_STATE_CHANGED` of `com.android.systemui` or of any app's toast for a text matching
  "kopieren/kopiert/copy/copied" (`ClipboardSendActivity.isCopyLabel`). Its `notificationTimeout` must stay 0:
  with 100 ms Android delivers only the last event of a type, and a notification right after the copy
  swallowed the toast (emulator, API 35, 2026-12-22: 0 of 4 copies arrived, 4 of 4 with 0). Chrome's selection toolbar
  sends no click event for "Kopieren"; One UI shows a systemui toast after every copy ("Auf deine
  verbundenen Geräte kopiert." with Link to Windows), which is what catches it there (measured on the
  S25, One UI 9, 2026-11-30). Within 1 s of a text or image from the PC (`receivedAt`) it ignores such a
  toast, since writing that content raises the same one. 300 ms later it starts the transparent
  `ClipboardSendActivity` (own empty task affinity, an accessibility service may start activities
  from the background), which reads the clipboard once it has window focus (up to 10 s later, e.g. when the
  notification shade closes; after a click it waits 1 s more for an app that writes late) — either text (`POST /clipboard/text`)
  or an image URI (`POST /clipboard/image`, transcoding WebP/HEIC to PNG for Windows `System.Drawing`) — and posts it exclusively to the chosen Sync PC; the PC shows nothing for that. What counts as a new copy is
  `ClipDescription.getTimestamp()`, not the text (`isNewCopy`): no older than 3 s before a click or 15 s before a
  toast (Android shows toasts one after another, measured 4.2 s late), and not sent yet. Content labeled
  "YFRemote" (`ClipboardBridge.LABEL`) came from a PC and is skipped. While the PC is unreachable the last copy
  stays in `RingListenerService.outgoing` for up to 5 min and goes out with the retry delays above or on
  reconnect; anything newer from either side replaces it. A copy by keyboard
  shortcut or through an unlabeled button is missed when nothing reports it. `RingListenerService.lastClipboard`, `lastImageId` (from the
  server's `POST /clipboard/image` response), and `lastImageHash` (SHA-256) keep the PC's echo silent on the shared
  serial queue.
Checked on the S25 against a dev server on 2026-11-30: battery in the tray tooltip, notifications as
Windows toasts, removal in both directions, "Apps auswählen", PC to phone with "Am PC kopiert" and
phone to PC from Chrome (Chrome stays in front). Not checked: other apps' copy buttons, a phone
without One UI's copy toast. A third bridge, `window.YFRemoteMedia`, mirrors the target's `media`
push into a media notification: the Client's `MediaBridgeService` (`MEDIA_BRIDGE`) calls
`update(json)` with title/artist/playing/position/duration/canSeek, `cover(dataUrl)` per new cover
and `clear()` without a title, and `remote/RemoteMediaNotification` turns that into a
`MediaSession` plus `Notification.MediaStyle` (lock screen too, no `POST_NOTIFICATIONS` needed for
media notifications on Android 13+). Its buttons answer with `yfremote-media` events (`key` with
`MEDIA_PLAY_PAUSE`/`MEDIA_NEXT`/`MEDIA_PREVIOUS`, `seek` in seconds), which the Client sends as
normal actions. The same bridge's `captureVolumeKeys(enabled)` (sent by the Client while connected)
makes `RemoteWebActivity.dispatchKeyEvent` swallow the phone's volume keys and answer with
`{type:'volume',direction}`, which the Client sends as `VOLUME_UP`/`VOLUME_DOWN`, or which the
"Folien" tab turns into slide steps (`MediaBridgeService.setVolumeKeyHandler`); only in the
foreground. The notification lives as long as `RemoteWebActivity`. Two things keep it working in
the background, both measured on the dev phone (Android 16) on 2026-11-03:
`remote/RemoteMediaService`, a `mediaPlayback` foreground service that runs only while the
notification is shown (Android's background firewall chain otherwise cut the app's network about
6 s after leaving it), and a `WebView` subclass in `RemoteWebActivity` that reports itself visible
while `media.isShowing` (Chromium otherwise froze the hidden page after about 60 s, so no `media`
pushes arrived and the notification stayed on the old state; a Web Lock did not prevent that).
With both, pushes and the notification's buttons kept working with the app in the background and
with the screen off for 150 s, and the lock screen shows the player. Not measured: hours with the
screen off (Doze).
Sharing to a PC and the home-screen media widget talk to the target without the WebView, through
`remote/RemoteClient` (OkHttp: `POST /files`, `POST /clipboard/text`, one short `/ws` connection per
action that waits for the response with its `requestId`; `Origin` set to the target's URL, the
pinned CA for HTTPS). The token comes from the Client: `RemoteWebActivity.copyToken` reads
`localStorage['yfremote.pairingToken']` on `onPageFinished` and `onPause`, only while the page is on
the target's origin, and `RemoteDevices.setToken` keeps a copy per URL in app-private preferences.
A device paired without "Gerät merken" has no stored token there, so it gets none here either, and
removing a device drops it. `ShareActivity` takes `SEND`/`SEND_MULTIPLE`: files go to `POST /files`,
a text that is only an http(s) link (`sharedUrl`, same limits as `HandleLaunch`) is opened with
`launch`, any other text goes to the clipboard; with several targets (every device with a token,
plus "Gekoppelten Geräten anbieten" for one file while the phone's own server runs) it asks first.
`remote/MediaWidget` (4x1 default, resizable and reconfigurable via `WidgetConfigActivity`) sends
`VOLUME_DOWN`, `MEDIA_PREVIOUS`, `MEDIA_PLAY_PAUSE`, `MEDIA_NEXT`, `VOLUME_UP` to the configured
device (or the device opened last via `RemoteDevices.setLast`), displays track title, volume,
play/pause state and connection status, and adapts its layout to compact/tall sizes. Two more
reconfigurable home-screen widgets share `WidgetConfig`, `WidgetStateStore`, `WidgetConfigActivity`,
and `MediaWidgetService`: `remote/SystemStatsWidget` (4x2 default, CPU/GPU/RAM load, temperatures,
progress bars hidden in compact height, 30-minute `updatePeriodMillis` plus tap-to-refresh via
`RemoteClient.fetchSnapshot`) and `remote/QuickActionsWidget` (4x1 default, 1–6 selectable power
actions — `lock`, `sleep`, `displayOff`, `shutdown`, `restart`, and Wake-on-LAN — with 1-row/2-row
layout adaptation). All four widgets (`MediaWidget`, `SystemStatsWidget`, `QuickActionsWidget`,
`ButtonWidget`) show the device connection status (cross-referenced with `RingListenerService` when
active, tap to reconnect/refresh) and use light/dark palettes plus Android 12+ Material You dynamic
colors (`values-v31` / `values-night-v31`). The buttons start `remote/MediaWidgetService`, a
`dataSync` foreground service that ends with the response, because a broadcast receiver would run as
a background process behind the firewall chain described above. None of this is verified on a phone
yet.
Custom buttons reach the home screen and the quick settings the same way: `copyToken` also reads
the WebView's `localStorage['yfremote.buttonLayout']` (the active layout only, not other profiles)
and `RemoteDevices.setButtons` keeps its `customButtons` per origin (`RemoteButton`, steps capped
like the Client: 10 steps, 5 s delay). `remote/ButtonWidget` (1x1, reconfigurable) and the three
fixed tiles `ButtonTile1`-`3` ("YFRemote 1-3", Android only knows tiles declared in the manifest)
point at one device + button id in `ButtonTargets`, chosen in `ButtonPickerActivity` (widget
configure, first tap on an empty tile, or long press via `QS_TILE_PREFERENCES`). A tap starts
`MediaWidgetService` with `EXTRA_TARGET`, which looks the steps up fresh and runs them through
`RemoteClient.sendSteps`: one `/ws` connection, each step only after the previous one's `requestId`
answer, stopping at the first rejection, like the Client's `runSteps`. A second macro for the same
device waits until the running one has ended. If Android refuses the foreground service from a tile,
the tile sends directly. A button only shows up after the remote
was left once (`onPause`), and a deleted button leaves its widget/tile asking for a new choice.
Devices are added by typing an address or by scanning a connection QR code
(`zxing-android-embedded`'s `CaptureActivity`, no Google Play services needed):
`RemoteDevices.parseQrCode` reads the same `http://<host>:<port>/#pin=<pin>` payload as
`PairingQrCodePayload`, and the PIN is handed to the WebView in the URL fragment so the Client
prefills it. With "HTTPS verwenden" the tray's QR code also carries `ca=<sha256>`, the fingerprint
of the PC's local CA (`PairingQrCodePayload`, lowercase hex over the DER). Such a code stays on
`https://<host>:<port>`: `PinnedCa.fetch` loads `/ca.crt` over plain HTTP (port 5050, or the code's
`http=<port>` when `Server:Port` differs; the PC serves it there before anything is trusted) and
keeps it only if its fingerprint matches, then `RemoteDevice.ca` stores it. There is deliberately no
accept-all `TrustManager` (CodeQL flags it). `RemoteWebActivity.onReceivedSslError` proceeds only for that device's origin, only when
"untrusted" is the sole SSL error and only if `PinnedCa.issued` verifies the leaf against the
pinned CA (Android 10+, which exposes the leaf; older versions cancel). `/health` and file
downloads use `HttpsURLConnection` with that CA as the only trust anchor, because
`DownloadManager` cannot. Typed addresses and HTTPS codes without a fingerprint (older PCs) open
as `http://<host>:5050`. Switching a device to HTTPS changes its origin, so it pairs again.
Unit tests only (fixed openssl certificates in `PinnedCaTest`), **not yet checked on a device**.
The "Freigeben" section shows the same kind of QR code for this phone, always
with the current PIN (it is displayed right next to it anyway).

The phone as webcam works the same way: `window.YFRemoteCamera` starts `NativeCameraStreamer` (Camera2,
`CAMERA` permission on first use), which sends to `/camera/ws` over the same pinned OkHttp
client. When the PC names a codec in `codecs` that the phone's encoder chip supports at that size
(`chooseCodec`: H.264 up to 4096x2304, HEVC above), the camera draws straight into a `MediaCodec` surface
(`CameraVideoEncoder`) and a small second stream feeds the preview; if a phone refuses both together, it
runs without preview. If the encoder fails, delivers nothing for four seconds or the PC cannot decode it
(close code 1007), the streamer reconnects with JPEG, at most 1080p. `CameraFlow` watches the send queue:
from 0.1 s of backlog it lowers the bitrate, above 0.5 s it drops everything up to a new key frame. The
socket has `TCP_NODELAY` and a 256 KB send buffer, so a backlog shows up in that queue instead of the
kernel, and a low-latency `WifiLock` (`WAKE_LOCK`) keeps the Wi-Fi awake. Unit tests only, **not yet
checked on a device**. `startWith(token, settings)` and `configure(settings)` take the page's settings as JSON
(`CameraSettings`): lens, height, frame rate, quality, zoom, light, exposure, white balance, lock,
mirroring, focus, stabilization, anti-flicker and the sliders the PC applies to the finished picture. Everything but height and frame rate applies while the stream runs; for those two the
page starts again. The older `start`, `switchCamera`, `setTorch` and `setZoom` stay for PCs that still
serve the old page. The lenses are the entries of `cameraIdList`, named by their angle of view. A phone
that hides its wide-angle lens behind one combined camera offers it through a zoom below 1 instead
(`CONTROL_ZOOM_RATIO`, Android 11+). The upright rotation comes from `OrientationEventListener`, so it is right with the
rotation lock on too. The page gets `yfremote-camera` events: `started` (the lenses and
what the chosen one can do), `preview` (about six small pictures a second, because the page has no video of
its own, with the real size, frame rate and codec) and `close` with a reason.

The webcam keeps running with the screen off and behind other apps: `remote/CameraService`, a `camera`
foreground service, runs as long as the stream, because Android otherwise takes the camera and the network
from a background app. It has to start while the app is visible, so it starts together with the stream, and its
notification has a "Beenden" button (`close` with the reason `stopped`). A partial wake lock keeps the CPU
awake, and a `WIFI_MODE_FULL_HIGH_PERF` lock joins the low-latency one, which only works with the screen on.
`onStop` takes the preview stream out of the capture request (`showPreview`), `onStart` puts it back. If
Android refuses the service, `onStop` ends the stream with `camera-background`. The page still keeps the
screen on, so it goes off only with the power button. Run once in Robolectric, **not yet checked on a device**.

**Bar colours.** `YFRemoteDevice.setBarColor(css)` paints the status and navigation bar in the page's
background colour and picks dark or light icons for it. `ThemeService` calls it on every theme change;
until then the bars keep the app's own colour.

**Bluetooth controller.** The "Controller" section registers the phone as a Bluetooth HID gamepad
(`bluetooth/BluetoothGamepad`, `BluetoothHidDevice`, API 28+) - for targets like another Android
device, where input injection over the WebSocket protocol isn't possible. `bluetooth/GamepadActivity`
loads the bundled Angular Client from `assets/www` under `https://appassets.androidplatform.net/`
(served via `shouldInterceptRequest`, so it is a secure context and tilt control works) and injects
`window.YFRemoteBluetooth`. The Client then renders only `GamepadComponent`, whose
`GAMEPAD_TRANSPORT` sends each `GamepadState` through that bridge instead of `RemoteService`
(`client/src/app/remote/gamepad/gamepad-transport.ts`). `bluetooth/GamepadReport` holds the HID
descriptor and the XInput-to-HID mapping (Linux/Android generic gamepad button order, sticks X/Y and
Z/Rz, triggers Brake/Gas, D-pad as hat). No rumble back from the host, and an HID output report
alone would not change that: hosts only send rumble to gamepads whose driver knows the report
format, chosen by the vendor/product ID (Linux/Android `hid-microsoft`, `hid-playstation`, ...).
Over Bluetooth that ID comes from the phone's Device ID SDP record, which
`BluetoothHidDeviceAppSdpSettings` cannot set, so the host always binds the generic driver
(`hid-generic`, no force feedback). Only Windows DirectInput would honor a full HID PID
force-feedback descriptor (with its Set Effect/Block Load reports), and XInput games don't see a
generic HID gamepad at all.

**Pairing parity with the PC server.** `PairingRepository` mirrors `PairingService`'s device
expiry (90 days without a connection, dropped at startup, on every token check and when the setup
screen lists devices) and the permissions per device (`DevicePermission`: media, input, screen, files,
clipboard, system; no notifications, the app only sends those to a PC). "Gekoppelte Geräte" → "Rechte"
in `SetupActivity` sets them and closes the device's open connections. `devices.json` holds them as
`permissions` next to `mediaOnly` (true for anything below full access, so an older app never grants
more); full access has no list. `/ws` sends `{"type":"access","mediaOnly","permissions"}` first, pushes
`media` and `fileOffer` only with the matching permission and reads the permissions again for every
message. `isAllowed` in `RemoteActionRouter.kt` maps the actions; one without an entry needs full
access. Every `Bearer` endpoint names its permission (`authorizedDevice` in `Http.kt`) and answers 403
`Not allowed for this device.` without it.

**Media status.** `/ws` pushes the same `media` message as the PC from `media/MediaStatusReader`,
read once per second per connection and sent only on change, like `PollingBroadcaster`. Volume and
mute come from `DeviceVolume` (`STREAM_MUSIC` in percent); the `volume` action sets it and unmutes,
and Android's 15-25 steps make the slider snap. Title, artist, timeline and cover come from the
playing `MediaSession` (else the first one), which `MediaSessionManager.getActiveSessions` only
hands to an enabled notification listener: `media/MediaAccessListener` is an empty
`NotificationListenerService`, a third, optional permission in the setup screen ("Medieninfos").
Without it the push carries only volume and `isMusicActive`, and the Client shows "Lautstärke am
Gerät" (`media.nothing.android`) instead of "Am PC läuft nichts". `mediaSeek` uses
`transportControls.seekTo` when the session offers `ACTION_SEEK_TO`; `GET /media/cover` serves the
embedded album-art bitmap as JPEG (max 512 px, re-encoded only when title or bitmap size change;
apps that only set `METADATA_KEY_ALBUM_ART_URI` have no cover). Unit tests only, **not yet checked
on a device**.

**Launching apps.** `launch` and `GET /launch/apps` mirror `IAppLauncher`: `AppLauncher` lists the
labels of all `MAIN`/`LAUNCHER` activities (visible on Android 11+ only through the `<queries>`
entry in the manifest) and starts one only by exact label (case-insensitive), never a free
component or intent; URLs must pass `parseLaunchUrl` (absolute `http`/`https`, ≤ 2000 chars) and
open with `ACTION_VIEW`. Both start from the `AccessibilityService` context, because a bound
accessibility service exempts the app from Android 10+'s background activity start block, so the
action fails while it is off. The Client shows the "Öffnen" step for every known platform
(`launchSupported`), the "App" volume step still only for PCs. Unit tests only, **not yet checked
on a device**.

**System stats.** `{"type":"systemStats","enabled"}` sets `RemoteActionSession.systemStats`, and a
per-connection loop in `Routes.kt` then pushes `SystemStatsReader` once per second on change:
`memoryUsedMb`/`memoryTotalMb` from `ActivityManager.MemoryInfo` plus Android-only
`batteryLevel`/`batteryCharging`/`batteryTemperature` from the sticky `ACTION_BATTERY_CHANGED`
intent (omitted without a battery). CPU load (`/proc/stat` since Android 8) and CPU/GPU temperatures
are closed to normal apps and never sent. The Client shows that tab as "Gerät" without the CPU/GPU
rows; `systemStatsSupported` now means any known platform, `mixerSupported` keeps Mixer and app
steps PC-only. Unit tests only, **not yet checked on a device**.

**Rights model: `AccessibilityService` + a custom `InputMethodService`, both user-enabled in
system settings, no root/Shizuku.** This is what actually bounds the feature set — there is no
way to widen it later without asking for root or an ADB-based tool like Shizuku:
- `shutdown`/`restart` (`IPowerService.Shutdown`/`Restart`) have **no Android equivalent**
  without root; the action must fail with a clear message rather than silently no-op.
  `sleep` maps to `AccessibilityService.performGlobalAction(GLOBAL_ACTION_LOCK_SCREEN)` (API 28+)
  — a lock screen, not the Windows/Linux suspend-to-RAM semantics.
- `key`/`hotkey` (`IInputService`) route through the IME for text/navigation keys
  (`commitText`/`sendKeyEvent`), which only works while a text field has focus and the YFRemote
  keyboard is the active input method. Volume/media keys instead go through `AudioManager` and
  work regardless of focus. Multi-key hotkeys (Ctrl+C and friends) are IME meta-state at best —
  unreliable across third-party apps, unlike the Windows/Linux `SendInput`/`uinput` path.
- `mouseMove`/`mouseClick`/`mouseDown`/`mouseUp`/`mouseScroll` (`IMouseService`) route through
  `AccessibilityService.dispatchGesture`, which only takes **absolute** screen coordinates,
  while the Client sends **relative** deltas (`deltaX`/`deltaY`, unchanged to keep the Client
  untouched). The Android server must therefore track a virtual cursor position itself and
  render it via a `TYPE_ACCESSIBILITY_OVERLAY` window (no `SYSTEM_ALERT_WINDOW` permission
  needed for that window type) so the user can see where clicks will land. Drag
  (`mouseDown`/`mouseUp`) needs a gesture stroke left open with `willContinue` (API 26+); scroll
  becomes a synthesized swipe gesture, not a real scroll event, so its granularity won't match
  the Windows/Linux wheel-delta behavior.
- `/files` (`FileTransferService`) and clipboard (`IClipboardService`) stay close to their
  current shape: `MediaStore`/Downloads for files, `ClipboardManager` for the clipboard (Android
  10+ restricts clipboard reads/writes to the focused app or the active IME).

**Status: Stufen 0–5 done.** Each stage was gated on the previous one actually working on a real device
(an emulator doesn't validate `AccessibilityService`/IME behavior reliably) — verified on a
Galaxy S25 (Android 16).
0. ✅ Bare Kotlin app, `AccessibilityService` only, proved gesture injection reaches a real device.
1. ✅ Ktor server: pairing/`/ws` protocol, matching `PairingService`/`RemoteActionHandler`
   semantics exactly.
2. ✅ Virtual cursor + overlay + gesture dispatch — including a fix for a tap-offset bug caused
   by the overlay window's status-bar positioning.
3. ✅ IME for `text`/`key`, including the enabled-vs-selected keyboard status and an "other
   keyboard" fallback bar while the YFRemote IME is selected (Android leaves no usable keyboard
   otherwise).
4. ✅ Remaining actions (navigation, `sleep`→lock, files, clipboard; `shutdown`/`restart` return
   a clear error) and `GET /health` reporting `platform` so the Client switches to an
   Android-specific button layout.
5. ✅ Foreground service, setup Activity (address, PIN, paired devices, links to the two required
   system-settings screens), its own branding, and release packaging:
   - `DefaultItemExcludes` in `YFRemote.Server.csproj` excludes `android\**`, so the Gradle tree
     never ends up in the server's publish output.
   - A Gradle task in `app/build.gradle.kts` copies `client/dist` into `app/src/main/assets/www/`
     for local builds; the release CI fills `assets/www` directly.
   - The release-signing keystore lives base64-encoded in the `ANDROID_KEYSTORE_*` repository
     secrets. A release-signed APK cannot replace a debug-signed one on a device without
     uninstalling first.
   - `ci.yml`'s `android` job runs `assemble` (debug plus an unsigned release build) and the
     unit tests on every PR; the signed `assembleRelease` only runs in `release-android`. Without
     `YFREMOTE_KEYSTORE_PATH` the release build type has no signing config at all - an empty one
     makes `packageRelease` fail, which also broke CodeQL's Kotlin autobuild (`./gradlew
     assemble`). Neither may be named
     `build-and-test` — that name is the required status check on `main` (see "Release
     automation" below) and must stay pointed at the Windows server job.
   - The app updates itself from the same GitHub Release (`update/AppUpdate.kt`, Velopack has no
     Android support): `SetupActivity.checkForUpdate` asks `releases/latest` on every `onResume`
     at most every 6 hours, takes the `.apk` asset only from this repository's
     `releases/download/` URL, and offers it only for a strictly higher `x.y.z` versionName, so a
     `0.1-dev` build never sees one. "Installieren" streams the APK into a `PackageInstaller`
     session (`setAppPackageName`, `USER_ACTION_NOT_REQUIRED` on Android 12+) and the result comes
     back to `SetupActivity` as a mutable `PendingIntent` (`ACTION_UPDATE_STATUS`, singleTop); on
     `STATUS_PENDING_USER_ACTION` it starts the system's confirm dialog. The first time it sends the
     user to "Unbekannte Apps installieren" (`REQUEST_INSTALL_PACKAGES`); back in the app with the
     permission granted, `onResume` continues the install on its own (`installAfterPermission`).
     Android itself rejects an APK with a different signature. A successful update ends the
     process, so the foreground service is off until the app is opened again. Only the parser and
     version check have unit tests. The update 2.46.0 → 2.47.0 was verified on the phone on
     2026-11-03. The steps were: the permission, Android's "Diese App aktualisieren?", and Google
     Play Protect's "App-Scan empfohlen" (Play Protect does not know the self-signed APK).
     Afterwards YFRemote is its own installer (`installerPackageName`). Whether a later update
     then skips the prompt on Android 12+ is still unverified.
   - There is no separate Android version or trigger: every push to `main` releases Windows,
     Linux and Android together, so an Android-only change releases the PC packages too unless
     `[skip release]` is used deliberately.

   The signed release APK (v2.26.1) is also verified on a device: signature, a non-debuggable
   manifest, the bundled Client, and the full endpoint/action set (see `android/PLAN.md`,
   "Nächster Schritt").
