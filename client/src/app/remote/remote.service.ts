import { DOCUMENT } from '@angular/common';
import { computed, inject, Injectable, InjectionToken, OnDestroy, signal } from '@angular/core';
import {
  AccessMessage,
  ClipboardPushMessage,
  ConnectionStatus,
  FileOfferMessage,
  GamepadRumbleMessage,
  MacroStep,
  MediaStatusMessage,
  MonitorBrightness,
  OpenWindow,
  PcNotificationMessage,
  PowerMode,
  DisplayMode,
  FolderFile,
  ProcessInfo,
  ScreenMonitor,
  StartVirtualDisplayOptions,
  VirtualDisplayStatus,
  RemoteAction,
  RemoteResponse,
  ServerConfig,
  ServerPlatform,
  ShutdownTimerMessage,
  TimerPower,
  SystemStatsMessage,
  VoicemeeterMessage,
  AppVolumesMessage,
  ForegroundAppMessage,
  ObsMessage,
  ScreenCursorMessage,
  DEVICE_PERMISSIONS,
  DevicePermission,
} from './remote.models';
import { MAX_MACRO_STEPS, normalizeMacroStep, splitText } from './button-layout';
import { PAIRING_FETCH, PairingService } from './pairing.service';
import {
  AUTO_PROFILE_STORAGE_KEY,
  DISMISSED_FILE_OFFER_STORAGE_KEY,
  CLIPBOARD_SYNC_STORAGE_KEY,
  PC_NOTIFICATIONS_STORAGE_KEY,
  getServerConfigFromLocation,
  getServerHttpBaseUrl,
  getServerPageUrl,
  getServerWebSocketBaseUrl,
  HAPTICS_STORAGE_KEY,
  parseScreenQuality,
  parseStoredPressureCurve,
  PressureCurve,
  SCREEN_MONITOR_STORAGE_KEY,
  SCREEN_QUALITY_STORAGE_KEY,
  SCREEN_VOLUME_STORAGE_KEY,
  SCREEN_TOUCH_STORAGE_KEY,
  ScreenQuality,
  TABLET_BARREL_ERASER_STORAGE_KEY,
  TABLET_FINGER_TOUCH_STORAGE_KEY,
  TABLET_PRESSURE_CURVE_STORAGE_KEY,
  TABLET_SHOW_SCREEN_STORAGE_KEY,
  INVERT_SCROLL_STORAGE_KEY,
  LIVE_TYPING_STORAGE_KEY,
  MOUSE_SENSITIVITY_STORAGE_KEY,
  normalizeMouseSensitivity,
  normalizeScreenVolume,
  normalizeScrollSpeed,
  normalizeServerConfig,
  parseStoredFlag,
  parseStoredMouseSensitivity,
  parseStoredScreenVolume,
  parseStoredScrollSpeed,
  parseStoredServerProfiles,
  POINTER_ACCELERATION_STORAGE_KEY,
  SCROLL_SPEED_STORAGE_KEY,
  SERVER_LOCATION,
  SERVER_PROFILES_STORAGE_KEY,
  withoutServerProfile,
  withServerProfile,
} from './server-config';
import { TranslationService } from './translation.service';
import { ProfileView } from './button-layout-profiles';
import {
  VIEW_PERMISSIONS,
  normalizeViewTabSettings,
  parseStoredViewTabSettings,
  VIEW_TABS_STORAGE_KEY,
  ViewTabSettings,
} from './view-tabs';

export interface RemoteSocket {
  readonly url: string;
  readonly readyState: number;
  onopen: ((event: Event) => void) | null;
  onmessage: ((event: MessageEvent<string>) => void) | null;
  onerror: ((event: Event) => void) | null;
  onclose: ((event: CloseEvent) => void) | null;
  send(data: string): void;
  close(): void;
}

export type RemoteSocketFactory = (url: string) => RemoteSocket;

export const REMOTE_STORAGE = new InjectionToken<Storage | null>('REMOTE_STORAGE', {
  providedIn: 'root',
  factory: () => getBrowserStorage(),
});

export const REMOTE_WEBSOCKET_FACTORY = new InjectionToken<RemoteSocketFactory>(
  'REMOTE_WEBSOCKET_FACTORY',
  {
    providedIn: 'root',
    factory: () => (url: string) => new WebSocket(url),
  },
);

export const REMOTE_AUTO_CONNECT = new InjectionToken<boolean>('REMOTE_AUTO_CONNECT', {
  providedIn: 'root',
  factory: () => true,
});

export const REMOTE_VIBRATE = new InjectionToken<(pattern: VibratePattern) => void>(
  'REMOTE_VIBRATE',
  {
    providedIn: 'root',
    // iOS kennt navigator.vibrate nicht; dort bleibt es einfach still.
    factory: () => (pattern: VibratePattern) => void globalThis.navigator?.vibrate?.(pattern),
  },
);

/** Ohne Vibration (iOS) ist der Schalter "Vibration bei Tastendruck" sinnlos und wird ausgeblendet. */
export const REMOTE_CAN_VIBRATE = new InjectionToken<boolean>('REMOTE_CAN_VIBRATE', {
  providedIn: 'root',
  factory: () => typeof globalThis.navigator?.vibrate === 'function',
});

const SOCKET_OPEN = 1;
const RECONNECT_DELAYS_MS = [2000, 4000, 6000, 8000, 10000] as const;
// iOS laesst einen neuen WebSocket zur LAN-IP nach der Rueckkehr aus dem Hintergrund manchmal
// ohne jedes Ereignis haengen (WebKit-Bug 308073); ohne Frist bliebe es bei "Verbinde...".
const CONNECT_TIMEOUT_MS = 8000;
const STUCK_AFTER_TIMEOUTS = 2;
// Reisst das WLAN ab, meldet der Browser das oft minutenlang nicht. Nach so langer Stille fragt der
// Client deshalb nach; bleibt auch die Antwort aus, baut er die Verbindung neu auf.
const PING_AFTER_SILENCE_MS = 5000;
const PING_TIMEOUT_MS = 8000;
const PING_REQUEST_ID = 'ping';
const ERROR_VISIBLE_MS = 4200;
const PC_NOTIFICATION_VISIBLE_MS = 8000;
const CLIPBOARD_HISTORY_SIZE = 10;
const ACTION_CONFIRMATION_TIMEOUT_MS = 5000;
// Der PC tippt mit 30 ms je Zeichen (Input:TypeTextCharacterDelayMs, auf langsamen PCs mehr).
const TEXT_CONFIRMATION_TIMEOUT_PER_CHARACTER_MS = 100;
const HAPTIC_PULSE_MS = 10;
/** Wortgleich mit InputBlockedException des Servers: Windows weist waehrend der
 *  Benutzerkontensteuerung und des Sperrbildschirms jede Eingabe ab. */
const INPUT_BLOCKED_ERROR = 'Input is blocked by a secure desktop (UAC prompt or lock screen).';
/** Wortgleich mit InputBlockedException.ElevatedWindowMessage: Windows verwirft Eingaben an ein
 *  Admin-Fenster, ohne den Dienst fuer Sperrbildschirm und UAC kommt dort nichts an. */
const ELEVATED_WINDOW_ERROR =
  'Input to an administrator window needs the lock screen and UAC service.';
/** Wortgleich mit RemoteActionHandler.NotAllowedError: dem Geraet fehlt am PC das Recht dafuer. */
const NOT_ALLOWED_ERROR = 'Not allowed for this device.';
// Nur für einzelne Tipp-Aktionen vibrieren, nicht für den Strom aus Bewegungen, Scrollen und
// Text (die Handy-Tastatur gibt beim Tippen schon selbst Rückmeldung).
const HAPTIC_ACTION_TYPES: ReadonlySet<RemoteAction['type']> = new Set([
  'key',
  'hotkey',
  'mouseClick',
  'mouseDown',
]);

interface PendingAction {
  readonly resolve: (success: boolean) => void;
  readonly timeout: ReturnType<typeof setTimeout>;
}

@Injectable({
  providedIn: 'root',
})
export class RemoteService implements OnDestroy {
  private readonly storage = inject(REMOTE_STORAGE);
  private readonly createSocket = inject(REMOTE_WEBSOCKET_FACTORY);
  private readonly autoConnect = inject(REMOTE_AUTO_CONNECT);
  private readonly vibrate = inject(REMOTE_VIBRATE);
  private readonly pairing = inject(PairingService);
  private readonly fetchFn = inject(PAIRING_FETCH);
  private readonly serverLocation = inject(SERVER_LOCATION);
  private readonly i18n = inject(TranslationService);

  private readonly configSignal = signal<ServerConfig>(
    getServerConfigFromLocation(this.serverLocation),
  );
  private readonly serverProfilesSignal = signal<ServerConfig[]>(this.loadServerProfiles());
  private readonly mouseSensitivitySignal = signal(this.loadMouseSensitivity());
  private readonly scrollSpeedSignal = signal(
    parseStoredScrollSpeed(this.readStorage(SCROLL_SPEED_STORAGE_KEY)),
  );
  private readonly invertScrollSignal = signal(
    parseStoredFlag(this.readStorage(INVERT_SCROLL_STORAGE_KEY), false),
  );
  private readonly hapticsSignal = signal(
    parseStoredFlag(this.readStorage(HAPTICS_STORAGE_KEY), true),
  );
  private readonly screenMonitorSignal = signal(this.readStorage(SCREEN_MONITOR_STORAGE_KEY));
  private readonly screenVolumeSignal = signal(
    parseStoredScreenVolume(this.readStorage(SCREEN_VOLUME_STORAGE_KEY)),
  );
  private readonly screenQualitySignal = signal(
    parseScreenQuality(this.readStorage(SCREEN_QUALITY_STORAGE_KEY)),
  );
  private readonly pointerAccelerationSignal = signal(
    parseStoredFlag(this.readStorage(POINTER_ACCELERATION_STORAGE_KEY), true),
  );
  private readonly liveTypingSignal = signal(
    parseStoredFlag(this.readStorage(LIVE_TYPING_STORAGE_KEY), false),
  );
  private readonly clipboardSyncSignal = signal(
    parseStoredFlag(this.readStorage(CLIPBOARD_SYNC_STORAGE_KEY), false),
  );
  private readonly statusSignal = signal<ConnectionStatus>('disconnected');
  private readonly lastErrorSignal = signal<string | null>(null);
  private readonly manualDisconnectSignal = signal(false);
  private readonly serverPlatformSignal = signal<ServerPlatform | null>(null);
  private readonly gamepadAvailableSignal = signal(false);
  private readonly permissionsSignal = signal<readonly string[]>(DEVICE_PERMISSIONS);
  private readonly gamepadRumbleSignal = signal(0);
  private readonly fileOfferSignal = signal<FileOfferMessage | null>(null);
  private readonly ringingSignal = signal(false);
  private readonly layoutsChangedSignal = signal(0);
  private readonly mediaStatusSignal = signal<MediaStatusMessage | null>(null);
  private readonly mediaCoverSignal = signal<string | null>(null);
  private mediaCoverId: string | null = null;
  private readonly shutdownDeadlineSignal = signal<number | null>(null);
  private readonly shutdownTimerPowerSignal = signal<TimerPower>('shutdown');
  private readonly pcClipboardSignal = signal<ClipboardPushMessage | null>(null);
  private readonly clipboardHistorySignal = signal<readonly string[]>([]);
  private readonly pcNotificationsSignal = signal(
    parseStoredFlag(this.readStorage(PC_NOTIFICATIONS_STORAGE_KEY), false),
  );
  private readonly autoProfileSignal = signal(
    parseStoredFlag(this.readStorage(AUTO_PROFILE_STORAGE_KEY), false),
  );
  private readonly foregroundAppSignal = signal<string | null>(null);
  private readonly viewTabsSignal = signal(
    parseStoredViewTabSettings(this.readStorage(VIEW_TABS_STORAGE_KEY)),
  );
  private readonly pcNotificationSignal = signal<PcNotificationMessage | null>(null);
  private pcNotificationTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly systemStatsSignal = signal<SystemStatsMessage | null>(null);
  private systemStatsWatched = false;
  private readonly voicemeeterAvailableSignal = signal(false);
  private readonly httpsPortSignal = signal<number | null>(null);
  private readonly screenAvailableSignal = signal(false);
  private readonly virtualDisplayAvailableSignal = signal(false);
  private readonly virtualDisplayDriverInstalledSignal = signal(false);
  private readonly audioAvailableSignal = signal(false);
  private readonly microphoneAvailableSignal = signal(false);
  private readonly touchAvailableSignal = signal(false);
  private readonly serverNameSignal = signal<string | null>(null);
  private readonly screenTouchSignal = signal(
    parseStoredFlag(this.readStorage(SCREEN_TOUCH_STORAGE_KEY), false),
  );
  private readonly tabletShowScreenSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_SHOW_SCREEN_STORAGE_KEY), true),
  );
  private readonly tabletPressureCurveSignal = signal<PressureCurve>(
    parseStoredPressureCurve(this.readStorage(TABLET_PRESSURE_CURVE_STORAGE_KEY)),
  );
  private readonly tabletBarrelEraserSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_BARREL_ERASER_STORAGE_KEY), false),
  );
  private readonly tabletFingerTouchSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_FINGER_TOUCH_STORAGE_KEY), false),
  );
  private readonly voicemeeterSignal = signal<VoicemeeterMessage | null>(null);
  private readonly recordedStepsSignal = signal<readonly MacroStep[] | null>(null);
  private lastRecordedAt = 0;
  private voicemeeterWatched = false;
  private readonly appsSignal = signal<AppVolumesMessage | null>(null);
  private appsWatched = false;
  private readonly obsAvailableSignal = signal(false);
  private readonly obsSignal = signal<ObsMessage | null>(null);
  private obsWatched = false;
  private readonly screenCursorSignal = signal<string | null>(null);
  private screenCursorWatched = false;
  // Der Server schickt das Angebot bei jedem Verbinden erneut - ein angenommenes oder verworfenes
  // soll dann nicht wieder auftauchen, auch nicht nach einem Neuladen der Seite (die Android-App
  // baut sie bei jedem Oeffnen neu auf), solange es noch gilt.
  private dismissedFileOfferId: string | null = this.readStorage(DISMISSED_FILE_OFFER_STORAGE_KEY);

  private socket: RemoteSocket | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | null = null;
  private errorTimer: ReturnType<typeof setTimeout> | null = null;
  private reconnectAttempt = 0;
  private connectTimer: ReturnType<typeof setTimeout> | null = null;
  // Wartet erst auf den naechsten Ping, danach auf dessen Antwort.
  private pingTimer: ReturnType<typeof setTimeout> | undefined;
  // Nur Aufbauten ohne jedes Ereignis zaehlen. Ein ausgeschalteter PC antwortet mit close und ist
  // kein Fall fuers Neuladen.
  private connectTimeouts = 0;
  private readonly connectionStuckSignal = signal(false);
  private readonly document = inject(DOCUMENT);
  // Zurueck in der App: nicht erst die laufende Wartezeit abwarten. iOS hat den Socket im
  // Hintergrund ohnehin geschlossen.
  private readonly onVisibilityChange = (): void => {
    if (this.statusSignal() === 'connected') {
      // Im Hintergrund drosselt der Browser Timer und Netz, eine Frist waere dort wertlos.
      if (this.document.visibilityState === 'visible') {
        this.sendPing();
      } else {
        clearTimeout(this.pingTimer);
      }
      return;
    }

    if (this.document.visibilityState === 'visible' && !this.manualDisconnectSignal()) {
      this.reconnectAttempt = 0;
      this.openFreshSocket();
    }
  };
  private requestSequence = 0;
  private readonly pendingActions = new Map<string, PendingAction>();

  readonly config = this.configSignal.asReadonly();
  readonly serverProfiles = this.serverProfilesSignal.asReadonly();
  readonly mouseSensitivity = this.mouseSensitivitySignal.asReadonly();
  readonly scrollSpeed = this.scrollSpeedSignal.asReadonly();
  readonly invertScroll = this.invertScrollSignal.asReadonly();
  readonly haptics = this.hapticsSignal.asReadonly();
  /** Bildschirm-Tab: Bilder pro Sekunde oder Bildschaerfe vorziehen. */
  readonly screenQuality = this.screenQualitySignal.asReadonly();
  readonly screenVolume = this.screenVolumeSignal.asReadonly();
  /** Der im Tab "Bildschirm" gewaehlte Monitor, `null` = Hauptbildschirm. Eine veraltete Kennung
   *  ist harmlos: der PC nimmt dann fuer Bild und Klick den Hauptbildschirm. */
  readonly screenMonitor = this.screenMonitorSignal.asReadonly();
  readonly pointerAcceleration = this.pointerAccelerationSignal.asReadonly();
  readonly liveTyping = this.liveTypingSignal.asReadonly();
  /** Gewuenschter Zwischenablage-Abgleich; wirksam nur, wo `clipboardSyncSupported()` gilt. */
  readonly clipboardSync = this.clipboardSyncSignal.asReadonly();
  readonly status = this.statusSignal.asReadonly();
  /** Plattform der Gegenstelle laut `GET /health`; `null`, solange sie unbekannt ist. */
  readonly serverPlatform = this.serverPlatformSignal.asReadonly();
  /** Ob die Gegenstelle virtuelle Xbox-Controller anlegen kann (Windows mit ViGEmBus-Treiber). */
  readonly gamepadAvailable = this.gamepadAvailableSignal.asReadonly();
  /** Rechte dieses Geraets am PC. Bleiben ueber Verbindungsabbrueche
   *  stehen, damit die Tabs beim Neuverbinden nicht kurz aufblitzen; jedes Verbinden meldet sie neu. */
  readonly permissions = this.permissionsSignal.asReadonly();
  /** Staerkerer der beiden Vibrationsmotoren (0-255), wie ihn das Spiel zuletzt gesetzt hat. */
  readonly gamepadRumble = this.gamepadRumbleSignal.asReadonly();
  /** Datei, die der PC gerade anbietet; `null`, solange keine angeboten ist. */
  readonly fileOffer = this.fileOfferSignal.asReadonly();
  /** "Gerät klingeln lassen" im Tray des PCs. Bleibt auch bei einem Verbindungsabbruch an - wer
   *  das Handy sucht, soll es weiter hoeren -, bis `stopRinging` es ausschaltet. */
  readonly ringing = this.ringingSignal.asReadonly();
  /** Zaehlt hoch, wenn ein anderes Geraet neue Layouts am PC gespeichert hat. */
  readonly layoutsChanged = this.layoutsChangedSignal.asReadonly();
  /** Lautstaerke und laufendes Medium am PC; `null`, solange die Gegenstelle keine meldet. */
  readonly mediaStatus = this.mediaStatusSignal.asReadonly();
  /** Albumcover des laufenden Mediums als Data-URL; `null` ohne Cover oder solange es laedt. */
  readonly mediaCover = this.mediaCoverSignal.asReadonly();
  /** Zeitpunkt (`Date.now()`-Basis), zu dem der PC herunterfaehrt; `null` ohne geplanten Termin.
   *  Aus der gemeldeten Restzeit berechnet, weil die Uhr des Geraets von der des PCs abweichen kann. */
  readonly shutdownDeadline = this.shutdownDeadlineSignal.asReadonly();
  /** Was der laufende Timer tut - nur zusammen mit `shutdownDeadline` aussagekraeftig. */
  readonly shutdownTimerPower = this.shutdownTimerPowerSignal.asReadonly();
  /** Zuletzt vom PC gemeldeter Zwischenablage-Text (nur bei eingeschaltetem Abgleich). Ein neues
   *  Objekt pro Meldung, damit auch derselbe Text erneut auslöst. */
  readonly pcClipboard = this.pcClipboardSignal.asReadonly();
  /** Die letzten Texte aus der Zwischenablage des Servers, der neueste zuerst. */
  readonly clipboardHistory = this.clipboardHistorySignal.asReadonly();
  /** Gewuenschte Weiterleitung der Windows-Benachrichtigungen; nur der Windows-Server kann sie. */
  readonly pcNotifications = this.pcNotificationsSignal.asReadonly();
  readonly pcNotificationsSupported = computed(() => this.serverPlatformSignal() === 'windows');
  /** Layout-Profil passend zum Programm vorne am PC wechseln; standardmaessig aus, nur Windows. */
  readonly autoProfile = this.autoProfileSignal.asReadonly();
  readonly autoProfileSupported = computed(() => this.serverPlatformSignal() === 'windows');
  /** Programm im Vordergrund, solange `autoProfile` an ist. Bleibt beim Trennen stehen, damit das
   *  Profil waehrend eines Neuverbindens nicht hin- und herspringt. */
  readonly foregroundApp = this.foregroundAppSignal.asReadonly();
  /** Die zuletzt weitergeleitete Benachrichtigung, fuer ein paar Sekunden. */
  readonly pcNotification = this.pcNotificationSignal.asReadonly();
  /** Den Abgleich koennen nur der Windows- und der Linux-Server, nicht die Android-App. */
  readonly clipboardSyncSupported = computed(
    () => this.serverPlatformSignal() === 'windows' || this.serverPlatformSignal() === 'linux',
  );
  /** Zuletzt gemeldete Auslastung des PCs; `null`, solange niemand zusieht oder nichts kam. */
  readonly systemStats = this.systemStatsSignal.asReadonly();
  /** Die Systemanzeige kann jeder Server; die Android-App meldet Speicher und Akku statt CPU/GPU. */
  readonly systemStatsSupported = computed(() => this.serverPlatformSignal() !== null);
  /** Lautstaerke pro App (Mixer, App-Schritte) koennen nur die PC-Server. */
  readonly mixerSupported = this.clipboardSyncSupported;
  /** Ob am PC Voicemeeter installiert ist (`GET /health`); dann gibt es den Tab "Mixer". */
  readonly voicemeeterAvailable = this.voicemeeterAvailableSignal.asReadonly();
  /** HTTPS-Port laut /health, `null` solange der PC nur HTTP anbietet (oder unbekannt). */
  readonly httpsPort = this.httpsPortSignal.asReadonly();
  /** `GET /screen` gibt es erst ab dem Server, der es in /health meldet. */
  readonly screenAvailable = this.screenAvailableSignal.asReadonly();
  /** `POST /display/virtual` (Zweiter Monitor ueber Parsec VDD), laut /health. */
  readonly virtualDisplayAvailable = this.virtualDisplayAvailableSignal.asReadonly();
  readonly virtualDisplayDriverInstalled = this.virtualDisplayDriverInstalledSignal.asReadonly();
  /** `GET /screen/audio` (PC-Ton im Tab "Bildschirm"), ebenfalls laut /health. */
  readonly audioAvailable = this.audioAvailableSignal.asReadonly();
  /** `GET /microphone/ws` (Handy-Mikrofon als PC-Mikrofon), laut /health. */
  readonly microphoneAvailable = this.microphoneAvailableSignal.asReadonly();
  /** Aktion `touch` (echte Touch-Eingabe im Tab "Bildschirm"), laut /health. */
  readonly touchAvailable = this.touchAvailableSignal.asReadonly();
  /** Rechnername laut /health (z. B. "YUNNIK-LAPTOP"); `null`, solange er unbekannt ist. Bleibt
   *  beim Trennen stehen, damit der Kopf beim Neuverbinden nicht auf die Adresse zurueckspringt. */
  readonly serverName = this.serverNameSignal.asReadonly();
  /** Schalter "Touch" im Tab "Bildschirm": Finger statt Maus. */
  readonly screenTouch = this.screenTouchSignal.asReadonly();
  /** Schalter "Bildschirm" im Tab "Zeichentablett": PC-Bild im Hintergrund anzeigen. */
  readonly tabletShowScreen = this.tabletShowScreenSignal.asReadonly();
  /** Druckkurve im Tab "Zeichentablett" ("soft", "linear", "firm"). */
  readonly tabletPressureCurve = this.tabletPressureCurveSignal.asReadonly();
  /** Seitentaste des Stifts im Zeichentablett als Radierer statt Stifttaste senden. */
  readonly tabletBarrelEraser = this.tabletBarrelEraserSignal.asReadonly();
  /** Finger im Zeichentablett als echte Touch-Eingabe durchlassen statt nur 2-Finger-Zoom/Scroll. */
  readonly tabletFingerTouch = this.tabletFingerTouchSignal.asReadonly();
  /** Zuletzt gemeldete Voicemeeter-Kanaele; `null`, solange niemand zusieht oder nichts kam. */
  readonly voicemeeter = this.voicemeeterSignal.asReadonly();
  /** Apps mit Ton am PC; `null`, solange niemand zusieht oder nichts kam. Nur PC-Server. */
  readonly apps = this.appsSignal.asReadonly();
  /** Ob am PC OBS Studio eingerichtet ist (`GET /health`); dann gibt es den Tab "OBS". */
  readonly obsAvailable = this.obsAvailableSignal.asReadonly();
  /** Zuletzt gemeldeter Zustand von OBS; `null`, solange niemand zusieht oder nichts kam. */
  readonly obs = this.obsSignal.asReadonly();
  /** CSS-Form des PC-Zeigers, solange `watchScreenCursor(true)` gilt; sonst `null`. */
  readonly screenCursor = this.screenCursorSignal.asReadonly();
  /** Reihenfolge und ausgeblendete Tabs aus den Einstellungen. */
  readonly viewTabs = this.viewTabsSignal.asReadonly();
  /** Bisher aufgenommene Makro-Schritte; `null`, solange keine Aufnahme laeuft. */
  readonly recordedSteps = this.recordedStepsSignal.asReadonly();
  readonly lastError = this.lastErrorSignal.asReadonly();
  readonly manuallyDisconnected = this.manualDisconnectSignal.asReadonly();
  /** Mehrere Verbindungsaufbauten nacheinander blieben ohne jede Antwort haengen (iOS nach dem
   *  Hintergrund, WebKit-Bug 308073); dann hilft laut Bugbericht nur Neuladen der Seite. */
  readonly connectionStuck = this.connectionStuckSignal.asReadonly();
  readonly socketUrl = computed(() => this.createSocketUrl());

  constructor() {
    this.recordServerProfile(this.configSignal());
    this.document.addEventListener('visibilitychange', this.onVisibilityChange);

    if (this.autoConnect) {
      this.connect();
    }
  }

  connect(): void {
    this.manualDisconnectSignal.set(false);
    this.openFreshSocket();
  }

  disconnect(): void {
    this.connectTimeouts = 0;
    this.connectionStuckSignal.set(false);
    this.manualDisconnectSignal.set(true);
    this.clearReconnectTimer();
    this.closeActiveSocket();
    this.statusSignal.set('disconnected');
  }

  async unpair(): Promise<boolean> {
    const unpaired = await this.pairing.unpair();
    if (!unpaired) {
      this.showError(this.pairing.lastError() ?? this.i18n.t('remoteService.error.unpairFailed'));
      return false;
    }

    this.disconnect();
    return true;
  }

  reconnect(): void {
    this.manualDisconnectSignal.set(false);
    this.openFreshSocket();
  }

  saveConfig(config: ServerConfig): boolean {
    const normalizedConfig = normalizeServerConfig(config);

    if (normalizedConfig === null) {
      this.showError(this.i18n.t('remoteService.error.invalidServerConfig'));
      return false;
    }

    const activeConfig = this.configSignal();
    if (
      normalizedConfig.host === activeConfig.host &&
      normalizedConfig.port === activeConfig.port
    ) {
      // Eine stehende Verbindung bleibt: sonst trennte jedes "Speichern" in den Einstellungen kurz.
      if (this.status() !== 'connected') {
        this.reconnectAttempt = 0;
        this.reconnect();
      }
      return true;
    }

    try {
      const targetUrl = getServerPageUrl(normalizedConfig, this.serverLocation);
      this.recordServerProfile(normalizedConfig);
      this.serverLocation.assign(targetUrl);
      return true;
    } catch (error) {
      this.showError(
        this.i18n.t('remoteService.error.serverChangeFailed', {
          message: this.getErrorMessage(error),
        }),
      );
      return false;
    }
  }

  saveMouseSensitivity(sensitivity: number): boolean {
    const normalizedSensitivity = normalizeMouseSensitivity(sensitivity);

    if (normalizedSensitivity === null) {
      this.showError(this.i18n.t('remoteService.error.invalidMouseSensitivity'));
      return false;
    }

    this.mouseSensitivitySignal.set(normalizedSensitivity);
    this.persistMouseSensitivity(normalizedSensitivity);
    return true;
  }

  saveScrollSettings(speed: number, invert: boolean): boolean {
    const normalizedSpeed = normalizeScrollSpeed(speed);

    if (normalizedSpeed === null) {
      this.showError(this.i18n.t('remoteService.error.invalidScrollSpeed'));
      return false;
    }

    this.scrollSpeedSignal.set(normalizedSpeed);
    this.invertScrollSignal.set(invert);
    this.storage?.setItem(SCROLL_SPEED_STORAGE_KEY, String(normalizedSpeed));
    this.storage?.setItem(INVERT_SCROLL_STORAGE_KEY, String(invert));
    return true;
  }

  saveScreenMonitor(monitor: string): void {
    this.screenMonitorSignal.set(monitor);
    this.writeStorage(SCREEN_MONITOR_STORAGE_KEY, monitor);
  }

  saveScreenQuality(quality: ScreenQuality): void {
    this.screenQualitySignal.set(quality);
    this.writeStorage(SCREEN_QUALITY_STORAGE_KEY, quality);
  }

  saveScreenVolume(volume: number): void {
    const normalized = normalizeScreenVolume(volume);
    if (normalized !== null) {
      this.screenVolumeSignal.set(normalized);
      this.writeStorage(SCREEN_VOLUME_STORAGE_KEY, String(normalized));
    }
  }

  saveScreenTouch(enabled: boolean): void {
    this.screenTouchSignal.set(enabled);
    this.storage?.setItem(SCREEN_TOUCH_STORAGE_KEY, String(enabled));
  }

  saveTabletShowScreen(enabled: boolean): void {
    this.tabletShowScreenSignal.set(enabled);
    this.storage?.setItem(TABLET_SHOW_SCREEN_STORAGE_KEY, String(enabled));
  }

  saveTabletPressureCurve(curve: PressureCurve): void {
    this.tabletPressureCurveSignal.set(curve);
    this.storage?.setItem(TABLET_PRESSURE_CURVE_STORAGE_KEY, curve);
  }

  saveTabletBarrelEraser(enabled: boolean): void {
    this.tabletBarrelEraserSignal.set(enabled);
    this.storage?.setItem(TABLET_BARREL_ERASER_STORAGE_KEY, String(enabled));
  }

  saveTabletFingerTouch(enabled: boolean): void {
    this.tabletFingerTouchSignal.set(enabled);
    this.storage?.setItem(TABLET_FINGER_TOUCH_STORAGE_KEY, String(enabled));
  }

  saveHaptics(enabled: boolean): void {
    this.hapticsSignal.set(enabled);
    this.storage?.setItem(HAPTICS_STORAGE_KEY, String(enabled));
  }

  savePointerAcceleration(enabled: boolean): void {
    this.pointerAccelerationSignal.set(enabled);
    this.storage?.setItem(POINTER_ACCELERATION_STORAGE_KEY, String(enabled));
  }

  saveLiveTyping(enabled: boolean): void {
    this.liveTypingSignal.set(enabled);
    this.storage?.setItem(LIVE_TYPING_STORAGE_KEY, String(enabled));
  }

  // Nur im Speicher, nie in localStorage: Zwischenablagen enthalten oft Passwoerter.
  rememberClipboardText(text: string): void {
    this.clipboardHistorySignal.update((history) =>
      [text, ...history.filter((entry) => entry !== text)].slice(0, CLIPBOARD_HISTORY_SIZE),
    );
  }

  savePcNotifications(enabled: boolean): void {
    this.pcNotificationsSignal.set(enabled);
    this.storage?.setItem(PC_NOTIFICATIONS_STORAGE_KEY, String(enabled));
    this.sendPcNotifications();
  }

  saveViewTabs(settings: ViewTabSettings): void {
    const normalized = normalizeViewTabSettings(settings);
    this.viewTabsSignal.set(normalized);
    this.storage?.setItem(VIEW_TABS_STORAGE_KEY, JSON.stringify(normalized));
  }

  isAllowed(permission: DevicePermission): boolean {
    return this.permissions().includes(permission);
  }

  /** Ob dieser Server den Tab hat; ausgeblendete Tabs zaehlen hier mit. */
  viewAvailable(view: ProfileView): boolean {
    const permission = VIEW_PERMISSIONS[view];
    return !(
      (permission !== undefined && !this.isAllowed(permission)) ||
      (view === 'system' && this.permissions().length === 0) ||
      (view === 'gamepad' && !this.gamepadAvailable()) ||
      (view === 'system' && !this.systemStatsSupported()) ||
      (view === 'mixer' && !this.mixerSupported()) ||
      (view === 'obs' && !this.obsAvailable()) ||
      (view === 'screen' && !this.screenAvailable()) ||
      (view === 'display' && (!this.screenAvailable() || !this.virtualDisplayAvailable())) ||
      (view === 'tablet' && !this.touchAvailable())
    );
  }

  saveAutoProfile(enabled: boolean): void {
    this.autoProfileSignal.set(enabled);
    this.storage?.setItem(AUTO_PROFILE_STORAGE_KEY, String(enabled));
    if (!enabled) {
      this.foregroundAppSignal.set(null);
    }
    this.sendForegroundAppWatch();
  }

  /** Entfernt die angezeigte Benachrichtigung auch am PC (Info-Center) und blendet sie aus. */
  removePcNotification(): void {
    const notification = this.pcNotificationSignal();
    if (notification !== null) {
      this.sendAction({ type: 'dismissNotification', id: String(notification.id) });
    }
    this.dismissPcNotification();
  }

  /** Stellt den Energiemodus um; die Anzeige folgt sofort, die Bestaetigung kommt mit der naechsten Messung. */
  setPowerMode(mode: PowerMode): void {
    const stats = this.systemStatsSignal();
    if (this.sendAction({ type: 'powerMode', mode }) && stats !== null) {
      this.systemStatsSignal.set({ ...stats, powerMode: mode });
    }
  }

  /** Wie setPowerMode: Die Anzeige folgt sofort, die naechste Messung bestaetigt oder korrigiert. */
  setDisplayMode(mode: DisplayMode): void {
    const stats = this.systemStatsSignal();
    if (this.sendAction({ type: 'displayMode', mode }) && stats !== null) {
      this.systemStatsSignal.set({ ...stats, displayMode: mode });
    }
  }

  setMicMuted(muted: boolean): void {
    const stats = this.systemStatsSignal();
    if (this.sendAction({ type: 'micMute', muted }) && stats !== null) {
      this.systemStatsSignal.set({ ...stats, micMuted: muted });
    }
  }

  dismissPcNotification(): void {
    if (this.pcNotificationTimer !== null) {
      clearTimeout(this.pcNotificationTimer);
      this.pcNotificationTimer = null;
    }
    this.pcNotificationSignal.set(null);
  }

  saveClipboardSync(enabled: boolean): void {
    this.clipboardSyncSignal.set(enabled);
    this.storage?.setItem(CLIPBOARD_SYNC_STORAGE_KEY, String(enabled));
    this.sendClipboardSync();
  }

  /** Nur solange die Anzeige sichtbar ist - ohne Zuhoerer misst der PC nichts. */
  watchSystemStats(enabled: boolean): void {
    this.systemStatsWatched = enabled;
    if (!enabled) {
      this.systemStatsSignal.set(null);
    }
    this.sendSystemStats();
  }

  /** Wie `watchSystemStats`: der PC liest Voicemeeter nur, solange Mixer oder Button-Editor offen sind. */
  watchVoicemeeter(enabled: boolean): void {
    this.voicemeeterWatched = enabled;
    if (!enabled) {
      this.voicemeeterSignal.set(null);
    }
    this.sendVoicemeeterWatch();
  }

  /** Setzt einen Voicemeeter-Wert und zeigt ihn sofort an - die Bestaetigung kommt erst mit der
   *  naechsten sekuendlichen Meldung. Ohne `value` wird ein Schalter umgeschaltet. */
  setVoicemeeterParameter(parameter: string, value?: number): void {
    const sent = this.sendAction(
      value === undefined
        ? { type: 'voicemeeterParameter', parameter }
        : { type: 'voicemeeterParameter', parameter, value },
    );

    const state = this.voicemeeterSignal();
    const [id, name] = parameter.split('.');
    if (!sent || state?.channels === undefined || (name !== 'Mute' && name !== 'Gain')) {
      return;
    }

    this.voicemeeterSignal.set({
      ...state,
      channels: state.channels.map((channel) =>
        channel.id !== id
          ? channel
          : name === 'Gain'
            ? { ...channel, gain: value ?? channel.gain }
            : { ...channel, muted: value === undefined ? !channel.muted : value === 1 },
      ),
    });
  }

  /** Wie `watchVoicemeeter`: der PC fragt OBS nur, solange der Tab "OBS" offen ist. */
  watchObs(enabled: boolean): void {
    this.obsWatched = enabled;
    if (!enabled) {
      this.obsSignal.set(null);
    }
    this.sendObsWatch();
  }

  /** Mit der Maus ueber dem Bild im Tab "Bildschirm": der PC laesst seinen Zeiger aus dem Bild weg
   *  und meldet dessen Form, die das Bild dann dem eigenen Zeiger gibt. Wird bei jeder Mausbewegung
   *  gerufen, schickt aber nur Wechsel. */
  watchScreenCursor(enabled: boolean): void {
    if (enabled === this.screenCursorWatched) {
      return;
    }

    this.screenCursorWatched = enabled;
    if (!enabled) {
      this.screenCursorSignal.set(null);
    }
    this.sendScreenCursorWatch();
  }

  /** Wechselt die Szene und zeigt sie sofort an, die Bestaetigung kommt mit der naechsten Meldung. */
  setObsScene(name: string): void {
    const state = this.obsSignal();
    if (this.sendAction({ type: 'obsScene', name }) && state !== null) {
      this.obsSignal.set({ ...state, currentScene: name });
    }
  }

  /** Setzt die Lautstaerke einer Audioquelle in OBS (dB), ebenfalls sofort angezeigt. */
  setObsVolume(name: string, value: number): void {
    const state = this.obsSignal();
    if (!this.sendAction({ type: 'obsVolume', name, value }) || state?.inputs === undefined) {
      return;
    }

    this.obsSignal.set({
      ...state,
      inputs: state.inputs.map((input) =>
        input.name === name ? { ...input, volume: value } : input,
      ),
    });
  }

  /** Blendet eine Quelle der aktuellen Szene ein oder aus, ebenfalls sofort angezeigt. */
  setObsSource(id: number, enabled: boolean): void {
    const state = this.obsSignal();
    if (state?.currentScene === undefined || state.sources === undefined) {
      return;
    }

    if (this.sendAction({ type: 'obsSource', name: state.currentScene, id: String(id), enabled })) {
      this.obsSignal.set({
        ...state,
        sources: state.sources.map((source) =>
          source.id === id ? { ...source, enabled } : source,
        ),
      });
    }
  }

  /** Schaltet eine Audioquelle in OBS um, ebenfalls sofort angezeigt. */
  toggleObsMute(name: string): void {
    const state = this.obsSignal();
    if (!this.sendAction({ type: 'obsMute', name }) || state?.inputs === undefined) {
      return;
    }

    this.obsSignal.set({
      ...state,
      inputs: state.inputs.map((input) =>
        input.name === name ? { ...input, muted: !input.muted } : input,
      ),
    });
  }

  /** Wie `watchSystemStats`: der PC liest die Audio-Sitzungen nur, solange der Mixer offen ist. */
  watchApps(enabled: boolean): void {
    this.appsWatched = enabled;
    if (!enabled) {
      this.appsSignal.set(null);
    }
    this.sendAppsWatch();
  }

  /** Wie `setVoicemeeterParameter`: sofort anzeigen, die Bestaetigung kommt mit der naechsten Meldung. */
  setApp(id: string, change: { readonly volume?: number; readonly muted?: boolean }): void {
    const state = this.appsSignal();
    if (!this.sendAction({ type: 'appVolume', id, ...change }) || state === null) {
      return;
    }

    this.appsSignal.set({
      ...state,
      apps: state.apps.map((app) => (app.id === id ? { ...app, ...change } : app)),
    });
  }

  /** Wechselt das Standard-Wiedergabegeraet des PCs, ebenfalls sofort angezeigt. */
  setAudioOutput(id: string): void {
    const state = this.appsSignal();
    if (!this.sendAction({ type: 'audioOutput', id }) || state?.outputs === undefined) {
      return;
    }

    this.appsSignal.set({
      ...state,
      outputs: state.outputs.map((output) => ({ ...output, default: output.id === id })),
    });
  }

  /** Die Apps, die ein eigener Button am PC starten darf; leer, wenn der PC nicht antwortet. */
  async readLaunchApps(): Promise<readonly string[]> {
    const apps = (await this.readJson('/launch/apps'))?.['apps'];
    return Array.isArray(apps)
      ? apps.filter((name): name is string => typeof name === 'string')
      : [];
  }

  /** Die offenen Fenster am PC (nur Windows); null, wenn der PC nicht antwortet. */
  async readWindows(): Promise<readonly OpenWindow[] | null> {
    const windows = (await this.readJson('/windows'))?.['windows'];
    return Array.isArray(windows)
      ? windows.filter(
          (window): window is OpenWindow =>
            typeof window?.id === 'string' &&
            typeof window.title === 'string' &&
            typeof window.app === 'string',
        )
      : null;
  }

  /** Die Prozesse mit der hoechsten Last; `null` bei einem Server ohne diese Liste. Die Antwort
   *  dauert eine halbe Sekunde, weil der PC dafuer zweimal misst. */
  async readProcesses(): Promise<readonly ProcessInfo[] | null> {
    const processes = (await this.readJson('/processes'))?.['processes'];
    return Array.isArray(processes)
      ? processes.filter(
          (process): process is ProcessInfo =>
            typeof process?.id === 'number' &&
            typeof process.name === 'string' &&
            typeof process.cpu === 'number' &&
            typeof process.memoryMb === 'number',
        )
      : null;
  }

  /** Die Dateien im Empfangsordner des PCs, neueste zuerst; `null` bei einem Server ohne diese
   *  Liste (aelter, Android-App) oder wenn er nicht antwortet. */
  async readFolder(): Promise<readonly FolderFile[] | null> {
    const files = (await this.readJson('/folder'))?.['files'];
    return Array.isArray(files)
      ? files.filter(
          (file): file is FolderFile =>
            typeof file?.name === 'string' && typeof file.size === 'number',
        )
      : null;
  }

  /** Die Bildschirme mit regelbarer Helligkeit (nur Windows); leer bei einem Server ohne diese Liste. */
  async readBrightness(): Promise<readonly MonitorBrightness[]> {
    const monitors = (await this.readJson('/brightness'))?.['monitors'];
    return Array.isArray(monitors)
      ? monitors.filter(
          (monitor): monitor is MonitorBrightness =>
            typeof monitor?.id === 'string' && typeof monitor.brightness === 'number',
        )
      : [];
  }

  /** Die Monitore des PCs von links nach rechts; `null` bei einem Server ohne diese Liste. */
  async readScreenMonitors(): Promise<readonly ScreenMonitor[] | null> {
    const monitors = (await this.readJson('/screen/monitors'))?.['monitors'];
    return Array.isArray(monitors)
      ? monitors.filter(
          (monitor): monitor is ScreenMonitor =>
            typeof monitor?.id === 'string' &&
            typeof monitor.width === 'number' &&
            typeof monitor.height === 'number' &&
            typeof monitor.primary === 'boolean',
        )
      : null;
  }

  /** Ein Standbild des PC-Bildschirms, hoechstens `width` Pixel breit; `'blocked'` auf dem
   *  sicheren Desktop (UAC, Sperrbildschirm), `null`, wenn der PC nicht antwortet. */
  async readScreen(
    width: number,
    quality: number,
    monitor: string | null = null,
    signal?: AbortSignal,
  ): Promise<Blob | 'blocked' | null> {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/screen?width=${Math.round(width)}&quality=${quality}${monitorQuery(monitor)}`,
        { cache: 'no-store', headers: { Authorization: `Bearer ${token}` }, signal },
      );
      if (response.status === 503) {
        return 'blocked';
      }
      return response.ok ? await response.blob() : null;
    } catch {
      return null;
    }
  }

  pairingToken(): string | null {
    return this.pairing.token();
  }

  /** Der PC-Bildschirm als H.264-Strom (fragmentiertes MP4) samt Codec-Angabe; `'blocked'` auf
   *  dem sicheren Desktop, `'unsupported'`, wenn der Server antwortet, aber kein Video kann (kein
   *  Hardware-Encoder, gedrehter Monitor ohne Drehung im Treiber, aelterer Server, dessen
   *  SPA-Rueckfall hier `index.html` liefert), `null`, wenn er nicht antwortet. Beendet wird er
   *  ueber `signal`. */
  async openScreenVideo(
    width: number,
    bitrateKbps: number,
    signal: AbortSignal,
    monitor: string | null = null,
    fps?: number,
  ): Promise<
    | { body: ReadableStream<Uint8Array<ArrayBuffer>>; codec: string }
    | 'blocked'
    | 'unsupported'
    | null
  > {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    const fpsQuery = fps !== undefined ? `&fps=${Math.round(fps)}` : '';
    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/screen/video?width=${Math.round(width)}&bitrate=${bitrateKbps}${fpsQuery}${monitorQuery(monitor)}`,
        { cache: 'no-store', headers: { Authorization: `Bearer ${token}` }, signal },
      );
      if (response.status === 503) {
        return 'blocked';
      }

      const codec = response.headers.get('X-Codec');
      return response.ok &&
        response.body !== null &&
        codec !== null &&
        response.headers.get('Content-Type')?.startsWith('video/mp4')
        ? { body: response.body, codec }
        : 'unsupported';
    } catch {
      return null;
    }
  }

  /** Liest den Status des virtuellen Monitors (`GET /display/virtual`). */
  async readVirtualDisplayStatus(): Promise<VirtualDisplayStatus | null> {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/display/virtual`,
        { cache: 'no-store', headers: { Authorization: `Bearer ${token}` } },
      );
      if (!response.ok) {
        return null;
      }

      const status = (await response.json()) as VirtualDisplayStatus;
      this.virtualDisplayDriverInstalledSignal.set(status.driverInstalled === true);
      return status;
    } catch {
      return null;
    }
  }

  /** Legt den virtuellen Monitor am PC an oder passt Aufloesung/Position/Hz an (`POST /display/virtual`). */
  async startVirtualDisplay(
    options: StartVirtualDisplayOptions,
  ): Promise<{ ok: true; status: VirtualDisplayStatus } | { ok: false; driverMissing: boolean }> {
    const token = this.pairing.token();
    if (token === null) {
      return { ok: false, driverMissing: false };
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/display/virtual`,
        {
          method: 'POST',
          cache: 'no-store',
          headers: {
            Authorization: `Bearer ${token}`,
            'Content-Type': 'application/json',
          },
          body: JSON.stringify(options),
        },
      );
      if (response.ok) {
        const status = (await response.json()) as VirtualDisplayStatus;
        this.virtualDisplayDriverInstalledSignal.set(status.driverInstalled === true);
        return { ok: true, status };
      }

      let driverMissing = false;
      try {
        const body = (await response.json()) as { readonly error?: unknown };
        driverMissing = body.error === 'driver_missing';
        if (driverMissing) {
          this.virtualDisplayDriverInstalledSignal.set(false);
        }
      } catch {
        // Ignorieren, falls der Fehlertext kein JSON ist.
      }
      return { ok: false, driverMissing };
    } catch {
      return { ok: false, driverMissing: false };
    }
  }

  /** Haelt die Lease des virtuellen Monitors aktiv (`POST /display/virtual/heartbeat`). */
  async heartbeatVirtualDisplay(): Promise<boolean> {
    const token = this.pairing.token();
    if (token === null) {
      return false;
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/display/virtual/heartbeat`,
        { method: 'POST', cache: 'no-store', headers: { Authorization: `Bearer ${token}` } },
      );
      return response.ok;
    } catch {
      return false;
    }
  }

  /** Richtet 120-Hz-Modi im Parsec-Treiber am PC ein (einmalige UAC-Bestaetigung) und startet den Adapter neu. */
  async configureVirtualDisplay120Hz(): Promise<VirtualDisplayStatus | null> {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/display/virtual/configure-120hz`,
        { method: 'POST', cache: 'no-store', headers: { Authorization: `Bearer ${token}` } },
      );
      if (!response.ok) {
        return null;
      }

      const status = (await response.json()) as VirtualDisplayStatus;
      this.virtualDisplayDriverInstalledSignal.set(status.driverInstalled === true);
      return status;
    } catch {
      return null;
    }
  }

  /** Entfernt den virtuellen Monitor am PC wieder (`DELETE /display/virtual`). Beim Verlassen des
   *  Tabs (`leaving`) nur den eigenen, nicht den eines anderen Geraets. */
  async stopVirtualDisplay(leaving = false): Promise<void> {
    const token = this.pairing.token();
    if (token === null) {
      return;
    }

    try {
      await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/display/virtual${leaving ? '?own=1' : ''}`,
        {
          method: 'DELETE',
          cache: 'no-store',
          keepalive: leaving,
          headers: { Authorization: `Bearer ${token}` },
        },
      );
    } catch {
      // Beim Schliessen der Seite oder Netzverlust greift das Server-Timeout.
    }
  }

  /** Der PC-Ton als offene Antwort mit rohem PCM; `null`, wenn er nicht geht. Beendet wird er
   *  ueber `signal`. */
  async openScreenAudio(signal: AbortSignal): Promise<Response | null> {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/screen/audio`,
        {
          cache: 'no-store',
          headers: { Authorization: `Bearer ${token}` },
          signal,
        },
      );
      return response.ok && response.body !== null ? response : null;
    } catch {
      return null;
    }
  }

  /** WebSocket-Adresse fuer das Handy-Mikrofon (`/microphone/ws`). */
  microphoneWsUrl(sampleRate: number, channels = 1): string | null {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    const base = getServerHttpBaseUrl(this.serverLocation).replace(/^http/i, 'ws');
    const query = new URLSearchParams({
      token,
      sampleRate: String(sampleRate),
      channels: String(channels),
    });
    return `${base}/microphone/ws?${query.toString()}`;
  }

  /** Status des PC-Mikrofon-Ausgangs (`GET /microphone/status`). */
  async readMicrophoneStatus(): Promise<{
    available: boolean;
    deviceName: string | null;
    active: boolean;
    inputName?: string | null;
  } | null> {
    const data = await this.readJson('/microphone/status');
    if (data === null || typeof data['available'] !== 'boolean') {
      return null;
    }

    return {
      available: data['available'],
      deviceName: typeof data['deviceName'] === 'string' ? data['deviceName'] : null,
      active: data['active'] === true,
      inputName: typeof data['inputName'] === 'string' ? data['inputName'] : null,
    };
  }

  private async readJson(path: string): Promise<Record<string, unknown> | null> {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    try {
      const response = await this.fetchFn(`${getServerHttpBaseUrl(this.serverLocation)}${path}`, {
        cache: 'no-store',
        headers: { Authorization: `Bearer ${token}` },
      });
      return response.ok ? ((await response.json()) as Record<string, unknown>) : null;
    } catch {
      return null;
    }
  }

  dismissFileOffer(): void {
    const id = this.fileOfferSignal()?.id;
    if (id !== undefined) {
      this.dismissedFileOfferId = id;
      this.storage?.setItem(DISMISSED_FILE_OFFER_STORAGE_KEY, id);
    }
    this.fileOfferSignal.set(null);
  }

  stopRinging(): void {
    this.ringingSignal.set(false);
  }

  removeServerProfile(config: ServerConfig): void {
    const updated = withoutServerProfile(this.serverProfilesSignal(), config);
    this.serverProfilesSignal.set(updated);
    this.persistServerProfiles(updated);
  }

  /** Führt eine Aktionskette sequenziell aus und wartet neben der konfigurierten
   *  Verzögerung auch auf die Serverbestätigung jedes einzelnen Schritts. */
  async runSteps(steps: readonly MacroStep[]): Promise<void> {
    const waitForServerConfirmation = steps.length > 1;
    this.hapticPulse();

    for (const step of steps) {
      if (step.delayMs > 0) {
        await sleep(step.delayMs);
      }

      this.record(step.action);
      const succeeded = waitForServerConfirmation
        ? await this.sendActionAndWait(step.action)
        : this.sendActionRequest(step.action);

      if (!succeeded) {
        return;
      }
    }
  }

  sendAction(action: RemoteAction): boolean {
    if (HAPTIC_ACTION_TYPES.has(action.type)) {
      this.hapticPulse();
    }

    const parts: readonly RemoteAction[] =
      action.type === 'text' ? splitText(action.text).map((text) => ({ ...action, text })) : [action];
    return parts.every((part) => {
      this.record(part);
      return this.sendActionRequest(part);
    });
  }

  /** Nimmt ab jetzt alles auf, was ein eigener Button wiederholen kann (Tasten, Text, Klicks,
   *  Öffnen, ...); Mausbewegungen, Scrollen und Controller fallen weg. */
  startRecording(): void {
    this.recordedStepsSignal.set([]);
  }

  stopRecording(): readonly MacroStep[] {
    const steps = this.recordedStepsSignal() ?? [];
    this.recordedStepsSignal.set(null);
    return steps;
  }

  // Die Pause vor einem Schritt ist der Abstand zur vorigen Eingabe, gekappt wie im Editor.
  private record(action: RemoteAction): void {
    const steps = this.recordedStepsSignal();
    if (steps === null || steps.length >= MAX_MACRO_STEPS) {
      return;
    }

    const now = Date.now();
    const step = normalizeMacroStep({
      action,
      delayMs: steps.length === 0 ? 0 : now - this.lastRecordedAt,
    });
    if (step !== null) {
      this.lastRecordedAt = now;
      this.recordedStepsSignal.set([...steps, step]);
    }
  }

  private hapticPulse(): void {
    if (this.hapticsSignal()) {
      this.vibrate(HAPTIC_PULSE_MS);
    }
  }

  private sendActionAndWait(action: RemoteAction): Promise<boolean> {
    const requestId = this.createRequestId();
    const typingMs =
      action.type === 'text' ? action.text.length * TEXT_CONFIRMATION_TIMEOUT_PER_CHARACTER_MS : 0;

    return new Promise((resolve) => {
      const timeout = setTimeout(() => {
        if (this.settlePendingAction(requestId, false)) {
          this.showError(this.i18n.t('remoteService.error.noConfirmation'));
        }
      }, ACTION_CONFIRMATION_TIMEOUT_MS + typingMs);

      this.pendingActions.set(requestId, { resolve, timeout });

      if (!this.sendActionRequest(action, requestId)) {
        this.settlePendingAction(requestId, false);
      }
    });
  }

  private sendActionRequest(action: RemoteAction, requestId?: string): boolean {
    if (this.socket === null || this.socket.readyState !== SOCKET_OPEN) {
      this.showError(this.i18n.t('remoteService.error.noConnection'));
      return false;
    }

    try {
      const message = requestId === undefined ? action : { requestId, ...action };
      this.socket.send(JSON.stringify(message));
      return true;
    } catch (error) {
      this.showError(
        this.i18n.t('remoteService.error.sendFailed', { message: this.getErrorMessage(error) }),
      );
      this.closeActiveSocket();
      this.statusSignal.set('disconnected');
      this.scheduleReconnect();
      return false;
    }
  }

  ngOnDestroy(): void {
    this.document.removeEventListener('visibilitychange', this.onVisibilityChange);
    this.manualDisconnectSignal.set(true);
    this.clearReconnectTimer();
    this.clearErrorTimer();
    this.dismissPcNotification();
    this.closeActiveSocket();
  }

  private openFreshSocket(): void {
    this.clearReconnectTimer();
    this.closeActiveSocket();
    this.statusSignal.set('connecting');
    this.clearError();

    const socketUrl = this.socketUrl();

    try {
      const socket = this.createSocket(socketUrl);
      this.socket = socket;
      this.bindSocket(socket);
      this.connectTimer = setTimeout(() => {
        this.connectTimer = null;
        if (this.socket === socket && this.statusSignal() === 'connecting') {
          this.closeActiveSocket();
          this.statusSignal.set('disconnected');
          this.connectTimeouts += 1;
          this.connectionStuckSignal.set(this.connectTimeouts >= STUCK_AFTER_TIMEOUTS);
          this.scheduleReconnect();
        }
      }, CONNECT_TIMEOUT_MS);
    } catch (error) {
      this.statusSignal.set('disconnected');
      this.showError(
        this.i18n.t('remoteService.error.connectFailed', { message: this.getErrorMessage(error) }),
      );
      this.scheduleReconnect();
    }
  }

  private bindSocket(socket: RemoteSocket): void {
    socket.onopen = () => {
      if (this.socket !== socket) {
        return;
      }

      this.clearConnectTimer();
      this.reconnectAttempt = 0;
      this.connectTimeouts = 0;
      this.connectionStuckSignal.set(false);
      this.statusSignal.set('connected');
      this.schedulePing();
      this.clearError();
      void this.detectServerPlatform();
    };

    socket.onmessage = (event: MessageEvent<string>) => {
      if (this.socket !== socket) {
        return;
      }

      // Jede Nachricht ist ein Lebenszeichen, nicht nur die Antwort auf den Ping.
      this.schedulePing();
      this.handleResponse(event.data);
    };

    socket.onerror = () => {
      if (this.socket !== socket) {
        return;
      }

      this.showError(this.i18n.t('remoteService.error.socketError'));
    };

    socket.onclose = () => {
      if (this.socket !== socket) {
        return;
      }

      this.socket = null;
      clearTimeout(this.pingTimer);
      // Eine Antwort, wenn auch eine Absage: der Aufbau haengt nicht.
      this.connectTimeouts = 0;
      this.connectionStuckSignal.set(false);
      this.gamepadRumbleSignal.set(0);
      this.fileOfferSignal.set(null);
      this.mediaStatusSignal.set(null);
      this.clearMediaCover();
      this.shutdownDeadlineSignal.set(null);
      this.systemStatsSignal.set(null);
      this.voicemeeterSignal.set(null);
      this.appsSignal.set(null);
      this.obsSignal.set(null);
      this.screenCursorSignal.set(null);
      this.failPendingActions(this.i18n.t('remoteService.error.disconnected'));
      this.statusSignal.set('disconnected');
      this.scheduleReconnect();
      this.recheckPairing();
    };
  }

  private schedulePing(): void {
    clearTimeout(this.pingTimer);
    if (this.document.visibilityState === 'visible') {
      this.pingTimer = setTimeout(() => this.sendPing(), PING_AFTER_SILENCE_MS);
    }
  }

  private sendPing(): void {
    clearTimeout(this.pingTimer);
    this.pingTimer = setTimeout(() => this.openFreshSocket(), PING_TIMEOUT_MS);
    this.socket?.send(JSON.stringify({ requestId: PING_REQUEST_ID, type: 'ping' }));
  }

  /** Ein serverseitig entkoppeltes Geraet verbindet sich sonst endlos mit einem
   *  ungueltigen Token neu, ohne dass der Nutzer je wieder zur PIN-Eingabe kommt.
   *  Ein Verbindungsabbruch ist daher der Anlass, das Token gegenzupruefen -
   *  ein echter Netzwerkfehler loescht es dabei nicht (siehe PairingService.verify). */
  private recheckPairing(): void {
    if (this.manuallyDisconnected()) {
      return;
    }

    void this.pairing.verify();
  }

  private handleResponse(rawMessage: string): void {
    const message = parseJson(rawMessage);

    // Auch die Absage eines aelteren Servers beweist, dass die Verbindung steht.
    if ((message as { requestId?: unknown } | null)?.requestId === PING_REQUEST_ID) {
      return;
    }

    if (isAccessMessage(message)) {
      this.permissionsSignal.set(
        message.permissions ?? (message.mediaOnly ? ['media'] : DEVICE_PERMISSIONS),
      );
      return;
    }

    if (isRumbleMessage(message)) {
      this.gamepadRumbleSignal.set(Math.max(message.largeMotor, message.smallMotor));
      return;
    }

    if ((message as { type?: unknown } | null)?.type === 'ring') {
      this.ringingSignal.set(true);
      return;
    }

    if ((message as { type?: unknown } | null)?.type === 'layoutsChanged') {
      this.layoutsChangedSignal.update((count) => count + 1);
      return;
    }

    if (isMediaStatusMessage(message)) {
      this.mediaStatusSignal.set(message);
      void this.loadMediaCover(message.coverId ?? null);
      return;
    }

    if (isClipboardPushMessage(message)) {
      this.pcClipboardSignal.set(message);
      if (message.text !== undefined) {
        this.rememberClipboardText(message.text);
      }
      return;
    }

    if (isForegroundAppMessage(message)) {
      if (this.autoProfileSignal()) {
        this.foregroundAppSignal.set(message.name);
      }
      return;
    }

    if (isPcNotificationMessage(message)) {
      this.dismissPcNotification();
      this.pcNotificationSignal.set(message);
      this.pcNotificationTimer = setTimeout(
        () => this.dismissPcNotification(),
        PC_NOTIFICATION_VISIBLE_MS,
      );
      return;
    }

    if (isShutdownTimerMessage(message)) {
      this.shutdownTimerPowerSignal.set(message.action ?? 'shutdown');
      this.shutdownDeadlineSignal.set(
        message.remainingSeconds === undefined
          ? null
          : Date.now() + message.remainingSeconds * 1000,
      );
      return;
    }

    if (isSystemStatsMessage(message)) {
      if (this.systemStatsWatched) {
        this.systemStatsSignal.set(message);
      }
      return;
    }

    if (isVoicemeeterMessage(message)) {
      if (this.voicemeeterWatched) {
        this.voicemeeterSignal.set(message);
      }
      return;
    }

    if (isAppVolumesMessage(message)) {
      if (this.appsWatched) {
        this.appsSignal.set(message);
      }
      return;
    }

    if (isObsMessage(message)) {
      if (this.obsWatched) {
        this.obsSignal.set(message);
      }
      return;
    }

    if (isScreenCursorMessage(message)) {
      if (this.screenCursorWatched) {
        this.screenCursorSignal.set(message.shape);
      }
      return;
    }

    if (isFileOfferMessage(message)) {
      if (message.id !== this.dismissedFileOfferId) {
        this.fileOfferSignal.set(message);
      }
      return;
    }

    const response = this.isRemoteResponse(message) ? message : null;

    if (response === null) {
      this.showError(this.i18n.t('remoteService.error.invalidResponse'));
      console.warn('YFRemote: invalid server response', rawMessage);
      return;
    }

    if (response.requestId !== undefined) {
      this.settlePendingAction(response.requestId, response.success);
    }

    if (response.success) {
      this.clearError();
      return;
    }

    const error = response.error?.trim();
    this.showError(
      error === INPUT_BLOCKED_ERROR
        ? this.i18n.t('remoteService.error.inputBlocked')
        : error === ELEVATED_WINDOW_ERROR
          ? this.i18n.t('remoteService.error.elevatedWindow')
          : error === NOT_ALLOWED_ERROR
            ? this.i18n.t('remoteService.error.notAllowed')
            : error || this.i18n.t('remoteService.error.actionRejected'),
    );
  }

  private isRemoteResponse(value: unknown): value is RemoteResponse {
    if (typeof value !== 'object' || value === null) {
      return false;
    }

    const response = value as {
      readonly requestId?: unknown;
      readonly success?: unknown;
      readonly error?: unknown;
    };

    if (response.requestId !== undefined && typeof response.requestId !== 'string') {
      return false;
    }

    if (response.success === true) {
      return true;
    }

    return (
      response.success === false &&
      (response.error === undefined || typeof response.error === 'string')
    );
  }

  // Einziger Zweck: der Remote-Tab muss wissen, ob am anderen Ende ein Telefon oder ein PC
  // haengt - ein Android-Server kann weder Browser-Tab-Hotkeys noch Herunterfahren. Schlaegt der
  // Aufruf fehl, bleibt die Plattform unbekannt und das Layout unveraendert.
  private async detectServerPlatform(): Promise<void> {
    try {
      const response = await this.fetchFn(`${getServerHttpBaseUrl(this.serverLocation)}/health`);
      const body = (await response.json()) as {
        readonly platform?: unknown;
        readonly gamepad?: unknown;
        readonly voicemeeter?: unknown;
        readonly screen?: unknown;
        readonly audio?: unknown;
        readonly touch?: unknown;
        readonly name?: unknown;
        readonly httpsPort?: unknown;
        readonly obs?: unknown;
        readonly virtualDisplay?: unknown;
        readonly virtualDisplayDriverInstalled?: unknown;
        readonly microphone?: unknown;
      };
      this.httpsPortSignal.set(
        Number.isInteger(body.httpsPort) && (body.httpsPort as number) > 0
          ? (body.httpsPort as number)
          : null,
      );
      this.serverNameSignal.set(
        typeof body.name === 'string' && body.name.trim() !== ''
          ? body.name.trim().slice(0, 64)
          : null,
      );
      this.serverPlatformSignal.set(
        body.platform === 'windows' || body.platform === 'linux' || body.platform === 'android'
          ? body.platform
          : null,
      );
      this.gamepadAvailableSignal.set(body.gamepad === true);
      this.voicemeeterAvailableSignal.set(body.voicemeeter === true);
      this.screenAvailableSignal.set(body.screen === true);
      this.virtualDisplayAvailableSignal.set(body.virtualDisplay === true);
      this.virtualDisplayDriverInstalledSignal.set(body.virtualDisplayDriverInstalled === true);
      this.audioAvailableSignal.set(body.audio === true);
      this.microphoneAvailableSignal.set(body.microphone === true);
      this.touchAvailableSignal.set(body.touch === true);
      this.obsAvailableSignal.set(body.obs === true);
    } catch {
      this.serverPlatformSignal.set(null);
      this.httpsPortSignal.set(null);
      this.gamepadAvailableSignal.set(false);
      this.voicemeeterAvailableSignal.set(false);
      this.screenAvailableSignal.set(false);
      this.virtualDisplayAvailableSignal.set(false);
      this.virtualDisplayDriverInstalledSignal.set(false);
      this.audioAvailableSignal.set(false);
      this.microphoneAvailableSignal.set(false);
      this.touchAvailableSignal.set(false);
      this.obsAvailableSignal.set(false);
    }

    // Der Server vergisst den Abgleich mit jeder Verbindung; er wird erst hier eingeschaltet,
    // weil erst /health sagt, ob die Gegenstelle ihn kann.
    if (this.clipboardSyncSignal()) {
      this.sendClipboardSync();
    }
    if (this.pcNotificationsSignal()) {
      this.sendPcNotifications();
    }
    if (this.systemStatsWatched) {
      this.sendSystemStats();
    }
    if (this.voicemeeterWatched) {
      this.sendVoicemeeterWatch();
    }
    if (this.appsWatched) {
      this.sendAppsWatch();
    }
    if (this.obsWatched) {
      this.sendObsWatch();
    }
    if (this.screenCursorWatched) {
      this.sendScreenCursorWatch();
    }
    if (this.autoProfileSignal()) {
      this.sendForegroundAppWatch();
    }
  }

  private sendForegroundAppWatch(): void {
    if (this.autoProfileSupported() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'foregroundApp', enabled: this.autoProfileSignal() });
    }
  }

  private sendPcNotifications(): void {
    if (this.pcNotificationsSupported() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'notifications', enabled: this.pcNotificationsSignal() });
    }
  }

  private sendClipboardSync(): void {
    if (this.clipboardSyncSupported() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'clipboardSync', enabled: this.clipboardSyncSignal() });
    }
  }

  private sendSystemStats(): void {
    if (this.systemStatsSupported() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'systemStats', enabled: this.systemStatsWatched });
    }
  }

  // Das Bild kommt nicht mit der sekuendlichen Meldung, sondern nur bei neuer CoverId per HTTP - mit
  // Token im Header, deshalb fetch statt <img src>. Eine Antwort zu einem inzwischen anderen Cover
  // wird verworfen.
  private async loadMediaCover(coverId: string | null): Promise<void> {
    if (coverId === this.mediaCoverId) {
      return;
    }

    this.mediaCoverId = coverId;
    this.mediaCoverSignal.set(null);
    const token = this.pairing.token();
    if (coverId === null || token === null) {
      return;
    }

    try {
      const response = await this.fetchFn(
        `${getServerHttpBaseUrl(this.serverLocation)}/media/cover`,
        { cache: 'no-store', headers: { Authorization: `Bearer ${token}` } },
      );
      const cover = response.status === 200 ? await toDataUrl(response) : null;
      if (this.mediaCoverId === coverId) {
        this.mediaCoverSignal.set(cover);
      }
    } catch {
      // Ohne Cover bleibt das Symbol stehen.
    }
  }

  private clearMediaCover(): void {
    this.mediaCoverId = null;
    this.mediaCoverSignal.set(null);
  }

  private sendAppsWatch(): void {
    if (this.mixerSupported() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'apps', enabled: this.appsWatched });
    }
  }

  private sendObsWatch(): void {
    if (this.obsAvailableSignal() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'obs', enabled: this.obsWatched });
    }
  }

  // Nur ein Windows-PC kennt die Form; ohne Abfrage zeichnet jeder Server den Zeiger wie bisher ins Bild.
  private sendScreenCursorWatch(): void {
    if (this.serverPlatform() === 'windows' && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'screenCursor', enabled: this.screenCursorWatched });
    }
  }

  private sendVoicemeeterWatch(): void {
    if (this.voicemeeterAvailableSignal() && this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest({ type: 'voicemeeter', enabled: this.voicemeeterWatched });
    }
  }

  private scheduleReconnect(): void {
    if (this.manualDisconnectSignal()) {
      return;
    }

    this.clearReconnectTimer();
    const delay =
      RECONNECT_DELAYS_MS[Math.min(this.reconnectAttempt, RECONNECT_DELAYS_MS.length - 1)];
    this.reconnectAttempt += 1;

    this.reconnectTimer = setTimeout(() => {
      this.reconnectTimer = null;

      if (!this.manualDisconnectSignal() && this.statusSignal() !== 'connected') {
        this.openFreshSocket();
      }
    }, delay);
  }

  private closeActiveSocket(): void {
    this.clearConnectTimer();
    clearTimeout(this.pingTimer);
    this.failPendingActions();
    this.gamepadRumbleSignal.set(0);
    // Ein noch gueltiges Angebot kommt beim naechsten Verbinden wieder, ein abgelaufenes nicht.
    this.fileOfferSignal.set(null);
    this.mediaStatusSignal.set(null);
    this.clearMediaCover();
    // Ein noch geplanter Termin kommt beim naechsten Verbinden wieder.
    this.shutdownDeadlineSignal.set(null);
    this.systemStatsSignal.set(null);
    this.voicemeeterSignal.set(null);
    this.appsSignal.set(null);
    this.obsSignal.set(null);
    this.screenCursorSignal.set(null);

    if (this.socket === null) {
      return;
    }

    const socket = this.socket;
    this.socket = null;
    socket.onopen = null;
    socket.onmessage = null;
    socket.onerror = null;
    socket.onclose = null;
    socket.close();
  }

  private createRequestId(): string {
    this.requestSequence += 1;
    return String(this.requestSequence);
  }

  private settlePendingAction(requestId: string, success: boolean): boolean {
    const pendingAction = this.pendingActions.get(requestId);
    if (pendingAction === undefined) {
      return false;
    }

    clearTimeout(pendingAction.timeout);
    this.pendingActions.delete(requestId);
    pendingAction.resolve(success);
    return true;
  }

  private failPendingActions(error?: string): void {
    if (this.pendingActions.size === 0) {
      return;
    }

    const pendingActions = Array.from(this.pendingActions.values());
    this.pendingActions.clear();

    for (const pendingAction of pendingActions) {
      clearTimeout(pendingAction.timeout);
      pendingAction.resolve(false);
    }

    if (error !== undefined) {
      this.showError(error);
    }
  }

  private showError(message: string): void {
    this.clearErrorTimer();
    this.lastErrorSignal.set(message);
    this.errorTimer = setTimeout(() => this.clearError(), ERROR_VISIBLE_MS);
  }

  private clearError(): void {
    this.clearErrorTimer();
    this.lastErrorSignal.set(null);
  }

  private clearReconnectTimer(): void {
    if (this.reconnectTimer !== null) {
      clearTimeout(this.reconnectTimer);
      this.reconnectTimer = null;
    }
  }

  private clearConnectTimer(): void {
    if (this.connectTimer !== null) {
      clearTimeout(this.connectTimer);
      this.connectTimer = null;
    }
  }

  private clearErrorTimer(): void {
    if (this.errorTimer !== null) {
      clearTimeout(this.errorTimer);
      this.errorTimer = null;
    }
  }

  private createSocketUrl(): string {
    const baseUrl = `${getServerWebSocketBaseUrl(this.serverLocation)}/ws`;
    const token = this.pairing.token();
    return token === null ? baseUrl : `${baseUrl}?token=${encodeURIComponent(token)}`;
  }

  private loadMouseSensitivity(): number {
    return parseStoredMouseSensitivity(this.readStorage(MOUSE_SENSITIVITY_STORAGE_KEY));
  }

  private loadServerProfiles(): ServerConfig[] {
    return parseStoredServerProfiles(this.readStorage(SERVER_PROFILES_STORAGE_KEY));
  }

  private recordServerProfile(config: ServerConfig): void {
    const updated = withServerProfile(this.serverProfilesSignal(), config);
    this.serverProfilesSignal.set(updated);
    this.persistServerProfiles(updated);
  }

  private persistServerProfiles(profiles: readonly ServerConfig[]): void {
    this.storage?.setItem(SERVER_PROFILES_STORAGE_KEY, JSON.stringify(profiles));
  }

  private readStorage(key: string): string | null {
    return this.storage?.getItem(key) ?? null;
  }

  private writeStorage(key: string, value: string): void {
    try {
      this.storage?.setItem(key, value);
    } catch {
      // Speicher gesperrt oder voll; der Wert im Signal bleibt fuer die Sitzung erhalten.
    }
  }

  private persistMouseSensitivity(sensitivity: number): void {
    this.storage?.setItem(MOUSE_SENSITIVITY_STORAGE_KEY, String(sensitivity));
  }

  private getErrorMessage(error: unknown): string {
    return error instanceof Error && error.message.length > 0
      ? error.message
      : this.i18n.t('common.unknownError');
  }
}

function monitorQuery(monitor: string | null): string {
  return monitor === null ? '' : `&monitor=${encodeURIComponent(monitor)}`;
}

function parseJson(rawMessage: string): unknown {
  try {
    return JSON.parse(rawMessage);
  } catch {
    return null;
  }
}

function isRumbleMessage(value: unknown): value is GamepadRumbleMessage {
  const message = value as Partial<GamepadRumbleMessage> | null;
  return (
    message?.type === 'rumble' &&
    typeof message.largeMotor === 'number' &&
    typeof message.smallMotor === 'number'
  );
}

function isMediaStatusMessage(value: unknown): value is MediaStatusMessage {
  const message = value as Partial<MediaStatusMessage> | null;
  const optional = (field: unknown, type: string) => field === undefined || typeof field === type;
  return (
    message?.type === 'media' &&
    optional(message.volume, 'number') &&
    typeof message.muted === 'boolean' &&
    optional(message.title, 'string') &&
    optional(message.artist, 'string') &&
    typeof message.playing === 'boolean' &&
    optional(message.position, 'number') &&
    optional(message.duration, 'number') &&
    optional(message.canSeek, 'boolean') &&
    optional(message.coverId, 'string')
  );
}

// Data-URL statt Blob-URL: nichts freizugeben, wenn das Cover wechselt. In Stuecken, weil
// String.fromCharCode nur begrenzt viele Argumente nimmt.
async function toDataUrl(response: Response): Promise<string> {
  const bytes = new Uint8Array(await response.arrayBuffer());
  let binary = '';
  for (let offset = 0; offset < bytes.length; offset += 0x8000) {
    binary += String.fromCharCode(...bytes.subarray(offset, offset + 0x8000));
  }
  return `data:${response.headers.get('Content-Type') ?? 'image/png'};base64,${btoa(binary)}`;
}

function isAccessMessage(value: unknown): value is AccessMessage {
  const message = value as Partial<AccessMessage> | null;
  return (
    message?.type === 'access' &&
    typeof message.mediaOnly === 'boolean' &&
    (message.permissions === undefined || Array.isArray(message.permissions))
  );
}

function isShutdownTimerMessage(value: unknown): value is ShutdownTimerMessage {
  const message = value as Partial<ShutdownTimerMessage> | null;
  return (
    message?.type === 'shutdownTimer' &&
    (message.remainingSeconds === undefined || typeof message.remainingSeconds === 'number') &&
    (message.action === undefined ||
      message.action === 'shutdown' ||
      message.action === 'sleep' ||
      message.action === 'displayOff')
  );
}

function isClipboardPushMessage(value: unknown): value is ClipboardPushMessage {
  const message = value as Partial<ClipboardPushMessage> | null;
  return (
    message?.type === 'clipboard' &&
    (typeof message.text === 'string' || typeof message.imageId === 'string')
  );
}

function isForegroundAppMessage(value: unknown): value is ForegroundAppMessage {
  const message = value as Partial<ForegroundAppMessage> | null;
  return (
    message?.type === 'foregroundApp' && (message.name === null || typeof message.name === 'string')
  );
}

function isPcNotificationMessage(value: unknown): value is PcNotificationMessage {
  const message = value as Partial<PcNotificationMessage> | null;
  return (
    message?.type === 'notification' &&
    typeof message.id === 'number' &&
    typeof message.app === 'string' &&
    typeof message.title === 'string' &&
    typeof message.text === 'string'
  );
}

function isSystemStatsMessage(value: unknown): value is SystemStatsMessage {
  const message = value as Partial<SystemStatsMessage> | null;
  const optionalNumber = (field: unknown) => field === undefined || typeof field === 'number';
  return (
    message?.type === 'systemStats' &&
    optionalNumber(message.cpuLoad) &&
    optionalNumber(message.cpuTemperature) &&
    optionalNumber(message.gpuLoad) &&
    optionalNumber(message.gpuTemperature) &&
    typeof message.memoryUsedMb === 'number' &&
    typeof message.memoryTotalMb === 'number' &&
    optionalNumber(message.batteryLevel) &&
    (message.batteryCharging === undefined || typeof message.batteryCharging === 'boolean') &&
    optionalNumber(message.batteryTemperature) &&
    optionalNumber(message.netDownKbps) &&
    optionalNumber(message.netUpKbps) &&
    (message.drives === undefined || Array.isArray(message.drives))
  );
}

function isVoicemeeterMessage(value: unknown): value is VoicemeeterMessage {
  const message = value as Partial<VoicemeeterMessage> | null;
  if (message?.type !== 'voicemeeter') {
    return false;
  }

  const channels = message.channels as unknown;
  const routes = message.routes as unknown;
  return (
    (channels === undefined ||
      (Array.isArray(channels) &&
        channels.every(
          (channel) =>
            typeof channel?.id === 'string' &&
            typeof channel.name === 'string' &&
            typeof channel.muted === 'boolean' &&
            typeof channel.gain === 'number',
        ))) &&
    (routes === undefined ||
      (Array.isArray(routes) && routes.every((route) => typeof route === 'string')))
  );
}

const OBS_STATES: ReadonlySet<unknown> = new Set([
  'connected',
  'offline',
  'disabled',
  'authFailed',
]);

// Die Formen, die der Windows-Server meldet (WindowsScreenCapture.CursorShapes); nur sie landen in
// `cursor`, nichts wie url(...).
const SCREEN_CURSOR_SHAPES: ReadonlySet<string> = new Set([
  'default',
  'text',
  'wait',
  'crosshair',
  'nwse-resize',
  'nesw-resize',
  'ew-resize',
  'ns-resize',
  'move',
  'not-allowed',
  'pointer',
  'progress',
  'help',
]);

function isScreenCursorMessage(value: unknown): value is ScreenCursorMessage {
  const message = value as Partial<ScreenCursorMessage> | null;
  return (
    message?.type === 'screenCursor' &&
    typeof message.shape === 'string' &&
    SCREEN_CURSOR_SHAPES.has(message.shape)
  );
}

function isObsMessage(value: unknown): value is ObsMessage {
  const message = value as Partial<ObsMessage> | null;
  const scenes = message?.scenes as unknown;
  const inputs = message?.inputs as unknown;
  const sources = message?.sources as unknown;
  return (
    message?.type === 'obs' &&
    OBS_STATES.has(message.state) &&
    typeof message.streaming === 'boolean' &&
    typeof message.recording === 'boolean' &&
    typeof message.recordPaused === 'boolean' &&
    (message.currentScene === undefined || typeof message.currentScene === 'string') &&
    [message.streamSeconds, message.recordSeconds].every(
      (seconds) => seconds === undefined || typeof seconds === 'number',
    ) &&
    [message.replayBuffer, message.virtualCam].every(
      (active) => active === undefined || typeof active === 'boolean',
    ) &&
    (scenes === undefined ||
      (Array.isArray(scenes) && scenes.every((scene) => typeof scene === 'string'))) &&
    (inputs === undefined ||
      (Array.isArray(inputs) &&
        inputs.every(
          (input) =>
            typeof input?.name === 'string' &&
            typeof input.muted === 'boolean' &&
            typeof input.volume === 'number',
        ))) &&
    (sources === undefined ||
      (Array.isArray(sources) &&
        sources.every(
          (source) =>
            typeof source?.id === 'number' &&
            typeof source.name === 'string' &&
            typeof source.enabled === 'boolean',
        )))
  );
}

function isAppVolumesMessage(value: unknown): value is AppVolumesMessage {
  const message = value as Partial<AppVolumesMessage> | null;
  const apps = message?.apps as unknown;
  const outputs = message?.outputs as unknown;
  return (
    message?.type === 'apps' &&
    Array.isArray(apps) &&
    apps.every(
      (app) =>
        typeof app?.id === 'string' &&
        typeof app.name === 'string' &&
        typeof app.volume === 'number' &&
        typeof app.muted === 'boolean',
    ) &&
    (outputs === undefined ||
      (Array.isArray(outputs) &&
        outputs.every(
          (output) =>
            typeof output?.id === 'string' &&
            typeof output.name === 'string' &&
            typeof output.default === 'boolean',
        )))
  );
}

function isFileOfferMessage(value: unknown): value is FileOfferMessage {
  const message = value as Partial<FileOfferMessage> | null;
  return (
    message?.type === 'fileOffer' &&
    typeof message.id === 'string' &&
    typeof message.name === 'string' &&
    typeof message.size === 'number'
  );
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

function getBrowserStorage(): Storage | null {
  try {
    return globalThis.localStorage ?? null;
  } catch {
    return null;
  }
}
