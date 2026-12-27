# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in `client/`.
The .NET server, the tray application, and the release automation live in the repository root —
see the root [CLAUDE.md](../CLAUDE.md) and [AGENTS.md](../AGENTS.md), which are authoritative for
anything release-related.

## What this is

YFRemote.Client is a standalone Angular 22 web app that turns a browser (typically a phone) into
a remote control for a PC. A device must first pair with the server via a one-time PIN (shown in
the server's tray menu, exchanged for a device token over `POST /pair`); once paired, it connects
over a same-origin WebSocket to a companion server process (`ws(s)://<page-origin>/ws?token=...`) and streams key
presses, hotkeys, mouse moves/clicks/scrolls as JSON messages, and the server replies with
`{ success: true }` or `{ success: false, error?: string }`.
The server lives in the repository root (one level up). This directory implements only the client
UI and protocol; it does not implement or mock a real server beyond tests. The production build
from `dist/YFRemote.Client/browser/` is copied into the server's `wwwroot/` — locally by hand, and
by `release.yml` when packaging a release.

## Commands

```bash
npm start              # ng serve — dev server (also runnable via .claude/launch.json "yfremote-dev" on port 4301)
npm run build          # ng build — production build to dist/
npm run watch          # ng build --watch --configuration development
npm test               # ng test — runs the Vitest-based unit test suite once
```

- Run a single test file: `ng test -- src/app/remote/remote.service.spec.ts` (the unit-test builder
  forwards extra args to Vitest).
- There is no separate `vitest.config.ts`; the test runner is configured entirely through the
  `test` target (`@angular/build:unit-test`) in [angular.json](angular.json).
- There is no lint script configured and no e2e framework wired up.
- Formatting: Prettier via `.prettierrc` (single quotes, printWidth 100, Angular parser for
  `*.html`). `npm run format` formats `src`, `npm run format:check` is part of the CI. No separate
  lint script is wired up — rely on `tsc`/`ng build`.

## Architecture

**Zoneless, standalone-component Angular.** There is no `NgModule` anywhere and `zone.js` is not a
dependency — change detection relies on signals. `src/main.ts` bootstraps the root `App` component
directly with `bootstrapApplication` using [app.config.ts](src/app/app.config.ts). Keep new
components standalone (`imports: [...]` on the `@Component` decorator) and prefer signals over
manual `ChangeDetectorRef` calls. Every component sets `changeDetection: ChangeDetectionStrategy.Eager`:
Angular 22 made OnPush the default, and its `ng update` migration kept the previous behavior. Give a
new component the same, unless everything its template reads is a signal or an input.

**Everything meaningful lives under `src/app/remote/`.** The feature has six layers:

1. **`remote.models.ts`** — shared types: `RemoteAction` (discriminated union of `key`/`hotkey`/
   `mouseMove`/`mouseClick`/`mouseScroll`/`mouseZoom`/`shutdown`/`restart`/`sleep`/`lock`/`displayOff`/
   `shutdownTimer`/`volume`), `ServerConfig`,
   `RemoteResponse`, `RemoteButtonConfig`, `RemoteIcon`.
2. **`remote.service.ts`** (`RemoteService`) — the single source of truth for connection state and
   the only thing that talks to the WebSocket. Exposes readonly signals (`config`, `status`,
   `lastError`, `manuallyDisconnected`, plus the persisted input preferences `mouseSensitivity`,
   `pointerAcceleration`, `scrollSpeed`, `invertScroll`, `haptics`, `liveTyping`) and imperative
   methods (`connect`/`disconnect`/`reconnect`/`saveConfig`/`saveMouseSensitivity`/
   `savePointerAcceleration`/`saveScrollSettings`/`saveHaptics`/`saveLiveTyping`/`sendAction`/
   `runSteps`). `sendAction` (for `key`, `hotkey`,
   `mouseClick`, `mouseDown`) and each `runSteps` call trigger a short vibration when `haptics`
   is on. Owns reconnect-with-backoff logic (`RECONNECT_DELAYS_MS`) and transient-error
   display (`ERROR_VISIBLE_MS`). Every step in a multi-step macro carries a connection-local
   `requestId`; `runSteps` advances only after the matching successful server response and stops
   on rejection, disconnect, or a five-second acknowledgement timeout. A second multi-step macro
   waits until the running one has ended, so their keys never mix. Single actions remain
   fire-and-forget and use the compact existing message format. It is injected everywhere else
   that needs connection state or wants to send an action — components never touch `WebSocket`
   or `localStorage` directly.
   The class sits on plain abstract bases: `remote-preferences.ts` (persisted preferences) and
   `remote-http.ts` (HTTP reads and streams). `remote-messages.ts` holds the type guards for server
   pushes, `remote-tokens.ts` the injection tokens (re-exported by `remote.service.ts`).
   - The socket, page location, storage, vibration, and auto-connect-on-construct behavior are all
     swapped via `InjectionToken`s (`REMOTE_WEBSOCKET_FACTORY`, `SERVER_LOCATION`,
     `REMOTE_STORAGE`, `REMOTE_VIBRATE`, `REMOTE_CAN_VIBRATE`, `REMOTE_AUTO_CONNECT`) so
     tests can inject fakes (see `RemoteSocket` interface and `MockRemoteSocket` in
     [remote.service.spec.ts](src/app/remote/remote.service.spec.ts)) instead of hitting a real
     socket/`localStorage`. Follow this pattern for any other browser API a service needs to own.
   - `createSocketUrl` appends `?token=...` from `PairingService.token()` when a pairing token
     exists — the server rejects a `/ws` handshake without one. `RemoteService` injects
     `PairingService`, never the other way around (see below), so there is no DI cycle.
   - `access` (`{type:'access', mediaOnly, permissions?}`, first message of every PC connection) sets the
     `permissions` signal (without `permissions`, `mediaOnly` decides: older PCs, Android server); it is deliberately not reset on disconnect, so hidden tabs don't flash
     back during a reconnect. `RemoteControlComponent` hides the tabs whose `VIEW_PERMISSIONS`
     entry is missing (and leaves them if open), `SystemStatsComponent` hides its controls the same way
     (`isAllowed`), and an empty list shows the "Aktuell kein Zugriff" banner.
   - Besides `rumble` and `fileOffer`, `handleResponse` takes three more server pushes out of the
     response path: `media` (`mediaStatus` signal, the strip above the Remote buttons, reset on
     disconnect; a new `coverId` makes the service fetch `GET /media/cover` with the `Bearer`
     token into the `mediaCover` data-URL signal, and an answer for an outdated id is dropped; the
     strip's second row is the timeline, whose `seekPreview` holds the dragged position until
     shortly after the `mediaSeek` action, since the per-second push would reset it), `shutdownTimer` (`shutdownDeadline` signal, a local `Date.now()` deadline
     computed from `remainingSeconds`, reset on disconnect; `RemoteControlComponent` ticks a
     countdown strip with "Abbrechen" from it only while it is set) and `clipboard`
     (`pcClipboard` signal). `clipboardSync` is a persisted preference
     (`yfremote.clipboardSync`); after `/health` reports `windows`/`linux`
     (`clipboardSyncSupported`) the service sends `{type:'clipboardSync', enabled}` on every
     connect, because the server forgets it per connection. `ClipboardSyncService`
     (`clipboard-sync.service.ts`, injected by `RemoteControlComponent`) does the device side:
     it writes pushed text via `DEVICE_CLIPBOARD_WRITER` (deferred until the document has focus),
     and on `focus`/`visibilitychange` it reads `DEVICE_CLIPBOARD_READER` and sends changed text
     with `ClipboardService.sendText`. The first read only sets the baseline, and the PC's echo of
     sent text is skipped. It stays off unless `CLIPBOARD_AUTO_SYNC_PROBE` resolves `true` (the
     browser knows the `clipboard-read` permission, i.e. Chromium): Safari needs a tap for every
     clipboard access, so automatic sync could never land there. It syncs images too (an
     `imageId` push → `ClipboardService.readImage`; device images via `navigator.clipboard.read()`),
     comparing both sides by key and running every step in one queue. `ScreenViewComponent` reuses
     it: a "Zwischenablage" toolbar switch, Ctrl+V in the picture that lets the browser's `paste`
     event through to `syncPasted` (or uploads pasted files) before sending the hotkey, and file
     drag & drop onto the view (`POST /files`, then `ClipboardService.sendFiles`). That paste path
     is `ClipboardSyncService.pasteActive` and works without HTTPS or the Clipboard API, so the
     tab's switch can be turned on over plain HTTP and in Safari too.
     A mouse over the picture calls `RemoteService.watchScreenCursor(true)` (`false` on
     `pointerleave`): the PC drops its cursor from the picture and pushes its shape
     (`screenCursor` signal, known CSS keywords only), which the stage uses as its `cursor`.
   - A handshake without answer is abandoned after `CONNECT_TIMEOUT_MS` and retried, and
     `visibilitychange` back to visible reconnects at once: iOS can leave a new socket to a LAN IP
     hanging forever after the background (WebKit bug 308073).
   - `systemStats` pushes land in the `systemStats` signal, but only while
     `watchSystemStats(true)` is in effect: `SystemStatsComponent` (the "PC" tab, shown where
     `systemStatsSupported()`, i.e. any known platform; on the Android server it is labeled "Gerät" and
     shows memory and the battery fields instead of CPU/GPU) calls it on creation and with `false` on destroy,
     and the service re-sends it after every connect's `/health`, like `clipboardSync`. The PC
     measures only while a device watches, so never subscribe to it in the background. On a
     Windows server the tab also shows the window switcher: `RemoteService.readWindows`
     (`GET /windows`) on creation and on "Aktualisieren", a tap sends `focusWindow` and moves that
     window to the top locally.
   - `apps` pushes (volume per app) work the same way via `watchApps` on every PC server;
     `setApp(id, {volume?, muted?})` sends `appVolume` and patches the signal right away;
     `setAudioOutput(id)` does the same with `audioOutput` for the push's `outputs` (the Mixer's
     "Ausgabegerät" select, shown with more than one device).
     `voicemeeter` pushes via `watchVoicemeeter` are sent only where `/health`
     reports `voicemeeter: true` (`voicemeeterAvailable`). `obs` pushes work the same via
     `watchObs`/`obsAvailable` (`/health` `obs: true`): `ObsComponent` (`obs.component.ts`, the
     "OBS" tab, hidden for "Nur Medien", lazy like the Mixer, with its own
     `obs.component.scss` so its styles stay out of the initial bundle) shows stream/record with
     their running time and explicit `start`/`stop`/`pause`/`resume` modes (stopping a stream asks
     first), replay buffer and virtual camera cards only when the push carries them, the scenes
     (`setObsScene`), the current scene's sources (`setObsSource`) and the audio inputs
     (`toggleObsMute`, `setObsVolume` with a -60...0 dB fader); the setters patch the signal at once.
     The button editor offers "OBS" steps (scene by name, stream/record with toggle/on/off, replay
     save, mute by input name) and watches `obs` while open for the name suggestions; the OBS tab and
     the editor are never open at once. The editor renders inside `@defer (on immediate)` in
     `RemoteControlComponent`, so it is a lazy chunk like the tabs: a test that opens it has to
     `await fixture.whenStable()` first. `MixerComponent`
     (`mixer.component.ts`, the "Mixer" tab, shown where `mixerSupported()`, i.e. windows/linux: an
     Apps/Inputs/Outputs switch, the Voicemeeter groups only with Voicemeeter installed; one row
     shape for both, apps in %, Voicemeeter in dB with a 0 dB tick and "0 dB" reset) and the
     button editor (for channel names) watch
     while they are open; both are never open at once. `setVoicemeeterParameter` sends a
     `voicemeeterParameter` action and patches the signal right away, because the confirming push
     comes up to a second later. Custom buttons can carry Voicemeeter steps (toggle/on/off of
     `Mute`/`A1`...`B3`, or `Gain` with a fixed dB value); `VOICEMEETER_PARAMETER_PATTERN` in
     `button-layout.ts` mirrors the server's allowlist. They can also carry app steps
     (`appVolume` by `name`, never `id`, since the process id changes with every start; without
     `volume`/`muted` the server toggles mute). The editor watches `apps` too, for the name
     suggestions in a `<datalist>`. "Öffnen" steps are `launch` with an app `name` (suggestions
     from `RemoteService.readLaunchApps`, i.e. `GET /launch/apps`) or an http(s) `url`
     (`normalizeLaunchUrl`, mirroring the server's check). "Öffnen" is offered for every known
     platform including the Android server (`launchSupported`), the app volume steps only where
     `mixerSupported()`.
3. **`server-config.ts`** — pure, side-effect-free validation/parsing/normalization functions for
   host, port, mouse sensitivity, and scroll speed, the injectable page location, same-origin
   HTTP/WebSocket URL builders, the `localStorage` keys of all input preferences
   (`parseStoredFlag` for the boolean ones), and Angular reactive-form `ValidatorFn`s
   built on top of the same predicates. `RemoteService`, `PairingService`, and
   `SettingsDialogComponent` import from here so endpoint and validation logic never lives twice.
4. **The button layout is a free-form, user-editable canvas**, layered on top of the static
   button definitions:
   - `remote-actions.ts` still defines the built-in buttons (`D_PAD_ACTIONS`, `BROWSER_ACTIONS`,
     `SYSTEM_ACTIONS`, `MEDIA_ACTIONS`, `POWER_MENU_BUTTON`, `POWER_ACTIONS`, flattened into
     `BUILT_IN_BUTTONS`), plus `DEFAULT_PLACEMENTS`, the default arrangement as cell coordinates on
     a 12-column grid. Adding a new built-in button means adding a `RemoteButtonConfig` to the
     right array *and* a `DEFAULT_PLACEMENTS` entry for it — otherwise it has no default position
     (it will still auto-place itself once, via the merge logic below). A built-in that the
     default layout should hide goes into `DEFAULT_HIDDEN_BUILT_IN_IDS` instead: today the media
     keys the media strip already offers and the power buttons behind "Energie". Their size when
     restored comes from `LEGACY_DEFAULT_PLACEMENTS` (`defaultSpanFor`), the layout up to v2.55;
     `resolveButtonLayout` also moves a stored, never touched copy of that legacy layout to the
     current default (`migrateUntouchedLegacyDefault`), while a customized one stays as it is.
   - **The set of built-in buttons depends on the server's platform.** `RemoteService` reads
     `GET /health` on every successful connect and exposes the reported platform as
     `serverPlatform()` (`windows`/`linux`/`android`, `null` while unknown).
     `RemoteControlComponent` feeds that signal into `ButtonLayoutService.applyServerPlatform`,
     which switches to a dedicated `profile:android` layout profile (created on first use from
     `ANDROID_BUTTON_LAYOUT`) and back to the previously active profile for a PC. The Android
     profile uses `ANDROID_BUILT_IN_BUTTONS`/`ANDROID_DEFAULT_PLACEMENTS` instead of
     `BUILT_IN_BUTTONS`/`DEFAULT_PLACEMENTS`: no browser-tab hotkeys, no fullscreen, no
     restart/shutdown (the Android server rejects them or they do nothing), plus `home`,
     `recents` and `lock`. Which set applies is derived from the *active profile id*, not from
     the live connection - otherwise a `commit()` in the Android profile while disconnected
     would drop its Android-only placements as unknown ids. A new Android-only button therefore
     needs an entry in `ANDROID_ACTIONS` *and* in `ANDROID_DEFAULT_PLACEMENTS`.
   - `button-layout.ts` is the pure, side-effect-free module for the layout: types
     (`ButtonPlacement`, `CustomButtonDefinition`, `ButtonLayout`), the storage key
     (`yfremote.buttonLayout`), geometry helpers (`clampPlacement`, `snapPlacement`,
     `findFreeSlot`, `overlaps`), and `resolveButtonLayout`/`parseStoredButtonLayout` — the
     defensive merge that reconciles a stored layout against the built-ins of the running app
     version (unknown ids dropped, missing built-ins auto-placed unless hidden, invalid custom
     buttons dropped). Same shape as `server-config.ts`: `normalize*` + `parseStored*` with a
     safe default fallback.
   - `keyboard-keys.ts` mirrors the server's key allowlist (`WindowsInputService.VirtualKeys`,
     minus the volume/media keys, which only the built-in buttons use) so a custom button's
     `key`/`hotkey` action is validated client-side before it can ever reach the server.
     `keyLabel` gives keys whose internal name is too long for a key chip their German keyboard
     label (`PAGE_UP` → `Bild ↑`). `keyGroups(language)` holds the rows of the key pickers (QWERTZ
     for German, QWERTY for English). A new key needs the Windows *and* Linux map on the server
     (`WindowsInputService`, `LinuxInputService`) plus this file.
   - `ButtonLayoutService` (`button-layout.service.ts`) owns the layout signal and all mutations
     (`movePlacement`, `hideButton`/`restoreButton`, `addCustomButton`/`updateCustomButton`/
     `deleteCustomButton`, `resetLayout`, `setSnapToGrid`); it injects the same `REMOTE_STORAGE`
     token as `RemoteService` rather than owning a second storage token. Every mutation is
     normalized through `resolveButtonLayout` before being persisted, so the stored JSON is
     always self-consistent.
   - `ButtonCanvasComponent` renders `ButtonLayoutService.visibleButtons()` as absolutely
     positioned slots on a 12-column, fixed-row-height grid (percentage width so it scales with
     `.remote-panel`'s `min(100%, 480px)`, fixed pixel row height so touch targets stay usable).
     Dragging is hand-rolled Pointer Events (no `@angular/cdk`), following the same
     capture/rAF-batching pattern as `TouchpadComponent`. Coordinates are only rounded to whole
     cells when `snapToGrid` is on; with it off they stay fractional. Outside edit mode the
     canvas behaves exactly like the old static grids — a plain `click` sends the button's
     action. A button with `confirm` set (the power buttons: Ruhemodus/Neustart/Herunterfahren)
     asks via `globalThis.confirm` first, since those actions are not undoable from a phone.
     `POWER_MENU_ID` ("Energie") has no action of its own: the canvas opens its `.power-dialog`
     with all `POWER_ACTIONS`, which run through the same `trigger` path (confirm, timer dialog).
   - A custom button with `hold` (`holdableAction`: exactly one key step) presses its keys for as long as
     it is touched: `ButtonCanvasComponent.holds` maps each `pointerId` to its button and calls
     `RemoteService.holdKeys`/`releaseKeys` (`keyDown`, repeated every second as a sign of life, and
     `keyUp`). Every way to lose the button has to end in `releaseHolds`. On the Android server it taps.
   - `ProfileBarComponent` above the canvas switches and creates profiles
     (`ButtonLayoutService.createProfile(name, empty)`); the rest of the profile options is in Settings.
   - `ButtonEditorDialogComponent` is the create/edit modal for custom buttons (label, one of the
     existing `RemoteIcon`s, and a key/hotkey picker built from `keyboard-keys.ts`), structured
     like `SettingsDialogComponent`.
   - `RemoteControlComponent` owns the edit-mode toggle and wires the toolbar (add/reset/snap)
     and the "hidden buttons" tray on top of `ButtonCanvasComponent`.
5. **Other UI components**, each paired with its own `.html` template (styles are mostly global,
   see below):
   - `TouchpadComponent` (`touchpad/`) — raw Pointer Events (not a library) implementing a
     laptop-trackpad UX: 1 finger drags the cursor, scaled by `remote.mouseSensitivity()` and,
     unless `remote.pointerAcceleration()` is off, a speed-based acceleration factor (`ACCEL_*`
     constants, from `event.timeStamp`). A tap within
     `TAP_MAX_MOVEMENT_PX`/`TAP_MAX_DURATION_MS` left-clicks, but only after `TAP_DRAG_WINDOW_MS`:
     touching down again inside that window sends `mouseDown` and drags until lift (a second
     short tap instead becomes a double click). 2 fingers scroll vertically and horizontally
     (`SCROLL_SCALE`); a 2-finger tap right-clicks and a 3-finger tap middle-clicks (scrolling
     is held back while such a tap is still possible). Movement/scroll deltas are
     accumulated and flushed at most once per animation frame (`requestAnimationFrame`) rather than
     sent per pointer event, to avoid flooding the socket. The text field above the surface
     sends its content on submit, or with the "Live" switch on, sends every change immediately
     as a diff against the last sent text (`BACKSPACE` keys plus a `text` action). A microphone
     button next to it dictates into the same field via the Web Speech API and reuses that exact
     diff path (`onTextInput`) instead of a second send mechanism — it only ever writes
     `input.value` and calls `onTextInput` again. The recognizer itself sits behind its own
     `SpeechRecognizer`/`SPEECH_RECOGNIZER_FACTORY` injection token in `speech.ts` (re-exported
     by `touchpad.component.ts`), the same swap-every-browser-API convention as `RemoteService`'s
     tokens; the factory returns `null` on a browser without support (Firefox), and the button
     simply does not render.
     Recognition restarts itself on `onend` for as long as dictation is still toggled on, so
     multiple sentences append instead of overwriting each other. Inside the Android app the
     default factory returns `AppSpeechRecognizer` instead, an adapter over the app's
     `window.YFRemoteSpeech` (`SPEECH_BRIDGE`): the app recognizes natively and answers with
     `yfremote-speech` events, so dictation works over plain HTTP there and skips the HTTPS hint.
     `VoiceCommandService` (`voice-command.service.ts`) + pure matcher `voice-commands.ts` reuse
     the same `SPEECH_RECOGNIZER_FACTORY`/`SPEECH_BRIDGE` tokens for the header microphone button
     in `RemoteControlComponent`: a single utterance is matched locally against custom
     buttons/macros, built-in buttons/actions (including volume, brightness, PC mic mute and
     shutdown timer), and installed launchable apps (`GET /launch/apps`); unknown phrases trigger
     no action, and irreversible power commands still ask via `globalThis.confirm`.
     The clipboard menu's "Verlauf" lists the last 10 server clipboard texts
     (`RemoteService.clipboardHistory`, from `clipboard` pushes and "Vom PC holen"; memory only,
     never `localStorage`, since clipboards hold passwords) to copy or send again.
     The clipboard button's "Vom PC holen" shows the PC's text or, when it has none and the server
     is a PC, the image from `GET /clipboard/image` (`ClipboardService.readImage`) with "Kopieren"
     (`DEVICE_CLIPBOARD_IMAGE_WRITER`, secure context only) and "Speichern" (`FILE_SAVER`). Inside
     the Android app `FILE_SAVER` goes through `YFRemoteDownloads.save` (base64), because the
     WebView ignores `blob:` links; the settings dialog's JSON exports use it too.
     The upload button's `POST /files` goes through `FILE_UPLOADER` (`XMLHttpRequest`, since `fetch`
     reports no upload progress) and fills `FileTransferService.uploadProgress`, shown as
     `.upload-progress` under the text row; downloads stay on `FILE_TRANSFER_FETCH`.
   - `GamepadComponent` (`gamepad/`) — the controller view, shown only when `/health` reports
     `gamepad: true` (`RemoteService.gamepadAvailable`; Windows with ViGEmBus or Linux with
     `/dev/uinput`, never the Android server). It renders as a
     `position: fixed` layer at `<main>` level, not inside `.remote-panel`, whose
     `backdrop-filter` would otherwise become the containing block. Pointer Events per control
     (multi-touch: one `pointerId` per finger), combined into one `GamepadState` that is sent
     as a `gamepad` action: buttons immediately (a short tap would otherwise be released before
     the next frame), stick movement at most once per animation frame and every 16 ms, so a
     120 Hz display stays under the server's 120 messages/s limit. `visibilitychange`/`blur`
     release everything; leaving the view sends `gamepadDisconnect`. `RemoteService` takes the
     server-pushed `rumble` message out of the response path (`gamepadRumble` signal, reset on
     disconnect); the component maps it to `REMOTE_VIBRATE` as on/off only, since
     `navigator.vibrate` has no intensity. The layout is user-editable: `gamepad-layout.ts` (pure,
     same `normalize`/`parseStored*` shape as `button-layout.ts`) holds the presets `xbox`,
     `playstation`, `nintendo` and `retro` - each a label set plus a center point in percent of
     the area and a scale per control (`dpad` and `face` move as one group) - and
     `parseStoredGamepadLayout` for `yfremote.gamepadLayout`, which falls back to the preset per
     control. Labels never change what is sent: the bottom face button is always XInput A, even
     where Nintendo prints "B" on it. In edit mode (✎) a transparent `.gp-slot__grab` over each
     control catches the pointer, so dragging sends no input; the selected control gets
     smaller/larger/hide buttons. With `snapToGrid` (default on) the dragged center snaps to square
     cells of `GRID_CELLS` per height; the grid lines are drawn with `cqh` on `.gamepad::before`,
     since container query units on the container element itself resolve against its ancestor.
     Switching the preset resets the layout to it but keeps the grid setting. The ◎ switch
     (`gyro`, stored as `yfremote.gamepadGyro`) drives the right stick from `deviceorientation`:
     `tiltToStick` turns beta/gamma since a reference (taken on switch-on and reset by
     `releaseAll`) into axes for the current `screen.orientation.angle`; a finger on the right
     stick overrides it. Sensor events need a trustworthy origin, so over plain `http://<LAN-IP>`
     the switch only shows an HTTPS hint (same check as dictation). Every preset also looks like its pad (Switch = Pro Controller, Retro = SNES): a preset's `icons` render stroke SVGs from `GAMEPAD_ICON_PATHS`
     (the label becomes the `aria-label`), and `[data-preset]` rules in the component SCSS shape
     the keys. Their brand colors are `--pad-*`/`--xbox-*`/`--ps-*`/`--snes-*` tokens in `:root` with no
     light-mode override on purpose - the buttons stay dark like on the real pad. That styling is
     why the `anyComponentStyle` budget in `angular.json` is 16/20 kB.
   - `PresentationComponent` (the "Folien" tab, hidden for "Nur Medien") sends `LEFT`/`RIGHT`,
     `F5`, `SHIFT+F5`, `B`, `ESC`; "Laserpointer" sends PowerPoint's `CTRL+L` (`CTRL+A` back to the
     arrow) and shows a drag pad that sends `mouseMove` like the touchpad (rAF-batched). In the
     Android app it takes the phone's volume keys via `MediaBridgeService.setVolumeKeyHandler`
     (`window.YFRemoteMedia`, `media-bridge.service.ts`), which otherwise sends them as
     `VOLUME_UP`/`VOLUME_DOWN`. Presentation, system stats, mixer and gamepad render inside
     `@defer (on immediate)`, so they are lazy chunks - keep them out of eager imports elsewhere,
     or they fall back into the initial bundle. Each of these blocks needs an `@error` with
     `<app-reload-hint>`: after a PC update an open page asks for chunks that no longer exist.
   - Macro recorder: `RemoteService.startRecording`/`stopRecording` (`recordedSteps` signal) record
     every action of `sendAction` and `runSteps` that `normalizeMacroStep` accepts, with the time
     since the previous one as `delayMs`, up to `MAX_MACRO_STEPS`. `RemoteControlComponent` starts
     it from the edit toolbar, shows the `.recorder-strip` and hands the steps to
     `ButtonEditorDialogComponent`'s `initialSteps`.
   - `SettingsDialogComponent` — every setting applies immediately through `RemoteService` (no save
     button); on/off options use `<app-setting-switch>` inside a `.setting-group`. Only the server
     address is a `ReactiveFormsModule` form with its own "Verbinden" button (`connect()`), validated
     with the shared validators from `server-config.ts`. It closes itself via an `output()`
     (`closed`) rather than owning any open/close state. Connecting to another host or port
     performs a full-page navigation instead of attempting a cross-origin socket connection. Its
     content is split into categories (`category` signal, one `@case` each), so a control exists
     in the DOM only while its category is open - a test has to click the category first.
   - `PhoneCameraComponent` (view `webcam`, where `/health` reports `camera: true`) switches the phone as
     webcam and holds its settings (`yfremote.phoneCamera`). It shows only what the chosen lens reports in
     `CameraCapabilities`. `PhoneCameraService` is a root service, so the stream survives a tab change;
     a new resolution or frame rate restarts the stream, everything else applies at once.
     `phone-camera.ts` captures with `getUserMedia` plus a canvas (needs HTTPS) or, in the Android app,
     through `window.YFRemoteCamera` and its `yfremote-camera` events.
   - `AutomationsComponent` (settings category "Automatik", a lazy chunk) lists, creates and switches the
     macros the PC starts itself (`automations.ts`, `RemoteService.readAutomations`/`saveAutomation`/
     `deleteAutomation`). It copies the steps of a custom button; later edits of the button do not follow.
   - Tab bar: `view-tabs.ts` holds every tab's label and icon (`VIEW_TAB_DETAILS`) and the
     per-device order and hidden tabs (`yfremote.viewTabs`; `normalizeViewTabSettings` appends tabs
     a stored order doesn't know yet and never hides `remote`, the fallback tab). Without a stored
     value `DEFAULT_VIEW_TAB_SETTINGS` hides `presentation`, `gamepad` and `obs`.
     `RemoteControlComponent.tabs` shows `RemoteService.viewTabs()` minus hidden tabs minus those
     `RemoteService.viewAvailable` rules out for this server; a new tab needs an entry in
     `PROFILE_VIEWS`, `VIEW_TAB_DETAILS` and, if a server can lack it, `viewAvailable`. The
     settings' "Tabs" category stores every change at once via `saveViewTabs`; on an
     Android server it omits PC-only tabs (`isViewSupportedOnPlatform` in `view-tabs.ts`) and uses
     the `Gerät`/`Device` label for `system` (`viewTabLabelKey`).
6. **`pairing.ts`**/**`pairing.service.ts`** (`PairingService`) — the app is gated behind a
   one-time PIN pairing step: a PIN shown in the server's tray menu is exchanged for a device
   token via `POST /pair`. `PairingService` exposes `token`/`isPaired`/`lastError` signals and
   `pair(pin, deviceName, remember)`/`verify()` methods. Same shape as `server-config.ts`
   (`pairing.ts` holds pure validation helpers plus a `ValidatorFn`); reuses `RemoteService`'s
   `REMOTE_STORAGE` token directly instead of owning a second one (same pattern as
   `ButtonLayoutService`) and avoids injecting `RemoteService`, so there is no DI cycle
   (`RemoteService` injects `PairingService`, not the reverse). It derives its HTTP endpoint
   directly from the injected same-origin page location.
   Its HTTP calls go through a `PAIRING_FETCH` injection token (default
   `globalThis.fetch`) — the same swap-every-browser-API convention as the WebSocket/storage
   tokens above. "Gerät merken" (remember device) is a purely client-side choice: a remembered
   token is written to `REMOTE_STORAGE` (`yfremote.pairingToken`); an un-remembered one lives only
   in the signal and is gone after a reload. `verify()` clears a stored token only on an explicit
   `{valid:false}` from `/pair/status`, never on a network error, so a brief connectivity blip
   can't force re-pairing. `PairingGateComponent` (`pairing-gate.component.ts`, structured like
   `SettingsDialogComponent`) renders in `app.html` instead of `RemoteControlComponent` while
   `pairing.isPaired()` is false.

**iPhone/iPad (`device.ts`).** `IS_IOS` and `IS_STANDALONE` (started from the home screen) are
tokens like the other browser APIs. `App` runs `watchKeyboardInset`, which keeps `--keyboard-inset`
on `body` (not `<html>`, whose inline styles `ThemeService` replaces) at the height the on-screen
keyboard covers: Safari shrinks neither the layout nor `dvh` for it and ignores
`interactive-widget`. Every rule sized from `dvh` subtracts it, and `.settings-layer` ends above it;
a new full-height or bottom-fixed element must do the same. `RemoteControlComponent` shows a
one-time "Zum Home-Bildschirm" banner in Safari tabs (`yfremote.homeScreenHint`), and the settings
show an HTTPS guide over `http://` (links to `/ca.mobileconfig` and to `https://` on the
`/health` `httpsPort`, `RemoteService.httpsPort`). On iOS `App` also runs `preventEdgeSwipe`: a
`touchstart` near the left/right edge of `.touchpad-surface` or `.gamepad` is cancelled so Safari
does not navigate back/forward (not the screen view, which relies on `click`). Two connection
attempts in a row that time out without any event set `RemoteService.connectionStuck`, and
`RemoteControlComponent` offers "Neu laden" (`PAGE_RELOAD`, now in `device.ts`). In the home-screen
app on iOS a `--status-bar-scrim` strip sits under the white `black-translucent` status bar.
`keepScreenAwake()` (also `device.ts`, behind the `SCREEN_WAKE_LOCK` token, `null` without the API)
holds a screen wake lock for as long as the calling component lives; `PresentationComponent`,
`ScreenViewComponent` and `GamepadComponent` call it in their constructor. The browser drops the lock
when the page is hidden, so it is taken again on `visibilitychange`, and a refusal is retried on the
next `pointerdown`.

**Update hint.** The production build runs Angular's service worker (`provideServiceWorker` in
`app.config.ts`), which keeps serving the cached version and only downloads a new one in the
background. `App` listens to `SwUpdate.versionUpdates` (injected optionally - it only exists with
the service worker) and on `VERSION_READY` shows the `.update-banner` with a reload button,
which calls the `PAGE_RELOAD` token (`location.reload()`, swapped in tests).

**Screen view layout.** `ScreenViewComponent`'s toolbar holds groups (`.screen-tools`: input, sound,
picture), the selects, and `.screen-audio` (volume, microphone level, mute) as a row of its own. A new
switch belongs into one of the groups as a `.screen-tool` with icon and label. In fullscreen the same
markup becomes the panel behind the logo (`.screen-view--immersive`), and below 681 px the picture
comes first through `order`. Its styles are in `screen-view.component.scss`; stage, picture, logo and
the fullscreen frame are shared with `DrawingTabletComponent` and stay in `styles.scss`.

**Styling** is mostly centralized in [src/styles.scss](src/styles.scss) (global classes like
`.remote-panel`, `.control-button`, `.status-pill` used directly in templates); only
`touchpad.component.scss` and `button-canvas.component.scss` are component-scoped — the latter
holds only the canvas's absolute-positioning geometry (cell math via CSS custom properties), not
its visual language, which stays in the shared `.control-button` classes. When adding UI, check
`styles.scss` for an existing class before introducing component-scoped styles.
Every color lives as a custom property in the `:root` block at the top of `styles.scss`, never
as a literal in a rule, so a theme only has to override that block. Translucent variants use
channel tokens: `rgba(var(--accent-rgb), 0.12)`. Keep that block ASCII-only — a single umlaut in
it (even in a comment) makes the build emit `@charset`.
Light mode is the `light-tokens` mixin right below that block, applied for
`:root[data-mode='light']` and, when no mode is stored ("System"), via
`prefers-color-scheme: light`. `theme.ts` (`applyThemeMode`) sets `data-mode` and the
`theme-color` metas; an inline script in `index.html` repeats that logic before Angular starts
so the stored mode never flashes — change both together. The mode is a `RemoteService`
preference (`themeMode`/`saveThemeMode`, stored as `yfremote.themeMode`).
Styles work the same way via `data-style` (`futuristic`/`minimal`; `standard` = no attribute,
`themeStyle`/`saveThemeStyle`, `yfremote.themeStyle`): each style has a dark mixin and a light
mixin that starts from `light-tokens`, so no dark value leaks into light mode. Besides colors, a
style turns the shape knobs `--radius-scale`, `--radius-pill`, `--shadow-strength`,
`--decor-strength`, `--grid-strength` and `--font-display`; standard keeps them at 1/defaults.
Write new radii as `calc(Npx * var(--radius-scale))` and shadow/decor alphas as
`calc(A * var(--shadow-strength))` / `calc(A * var(--decor-strength))` so every style follows.

**`ThemeService`** (`theme.service.ts`) owns mode, style and the user's own styles and is the only
place that touches `<html>`: `applyTheme` writes `data-mode`/`data-style` plus, for an own style,
the derived tokens as inline custom properties (it clears the whole inline `style` first, so nothing
else may put inline styles on `<html>`). Every change also stores the finished `AppliedTheme` under
`yfremote.appliedTheme`; the inline script in `index.html` only replays that snapshot, so the boot
path has no theme logic of its own. The settings switch "Animationen" is `ThemeService.animations`
(`yfremote.animations`, default on): off sets `data-motion="off"` on `<html>` (also from the inline
script, before the entry animation starts), and `styles.scss` then applies the same `no-motion`
mixin as `prefers-reduced-motion` (0.01ms durations, not `none`, because `animate.leave` waits for
`animationend`). Tab switches set `data-enter="forward"`/`"back"` on `.remote-panel`
(`RemoteControlComponent.showView`), which picks the slide direction; the button wave of
`.layout-slot` runs only while that attribute is still absent, i.e. on the first render. An own style is a `CustomTheme` (base style + light/dark + a
handful of values); `deriveCustomThemeProperties` expands those into the full token set, then the
`advanced` map overrides single tokens. `normalizeCustomTheme` is the trust boundary for stored and
imported styles: hex colors and in-range numbers only, so no foreign CSS reaches a token.
Borders use `var(--border-width)` (never a literal `1px`), and text sizes use `rem` so
`--font-scale` (applied to the `html` font size) scales them.

**The app is bilingual (German/English), switched at runtime.** `translation.ts` (pure - types,
the `TRANSLATIONS` dictionary, `parseStoredLang`/`translate`) and `translation.service.ts`
(`TranslationService`, `providedIn: 'root'`) follow the exact same shape as `theme.ts`/
`ThemeService`: a signal for the current language, persisted under `yfremote.language` via the
same `REMOTE_STORAGE` token every other service reuses. Default is German with no browser-language
detection, so the existing test suite's German assertions keep working unchanged; switching is an
explicit choice in Settings ("Sprache"). Components inject `TranslationService` as `i18n` and call
`i18n.t('some.key', params?)` directly in templates - no pipe, same pattern as calling `theme.mode()`
in a template today. Static config that used to hold display text (`RemoteButtonConfig.label`/
`ariaLabel`/`confirm` in `remote-actions.ts`, `KeyGroup.label`/`KEY_LABELS` in `keyboard-keys.ts`,
the color/font/advanced-token label arrays in `theme.ts`) now holds dictionary keys instead,
resolved through `i18n.t()` only when rendered; `CustomButtonDefinition.label` (user-typed custom
button names) is unaffected and stays free text. `translate()` falls back to returning the key
itself when no entry exists, which is used deliberately for strings that are identical in both
languages (e.g. "OK", single letter/function keys) instead of listing a redundant dictionary row.
