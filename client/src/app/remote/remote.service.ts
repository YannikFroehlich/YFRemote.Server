import {
  RemoteSocket,
  REMOTE_WEBSOCKET_FACTORY,
  REMOTE_AUTO_CONNECT,
  REMOTE_VIBRATE,
} from './remote-tokens';
import {
  toDataUrl,
  parseJson,
  isRumbleMessage,
  isMediaStatusMessage,
  isAccessMessage,
  isShutdownTimerMessage,
  isClipboardPushMessage,
  isForegroundAppMessage,
  isPcNotificationMessage,
  isSystemStatsMessage,
  isVoicemeeterMessage,
  isScreenCursorMessage,
  isObsMessage,
  isAppVolumesMessage,
  isFileOfferMessage,
} from './remote-messages';
import { RemoteHttp } from './remote-http';
import { DOCUMENT } from '@angular/common';
import { computed, inject, Injectable, OnDestroy, signal } from '@angular/core';
import {
  ClipboardPushMessage,
  ConnectionStatus,
  FileOfferMessage,
  MacroStep,
  MediaStatusMessage,
  PcNotificationMessage,
  PowerMode,
  DisplayMode,
  KeyboardAction,
  KeyHoldAction,
  RemoteAction,
  RemoteResponse,
  ServerConfig,
  ServerPlatform,
  TimerPower,
  SystemStatsMessage,
  VoicemeeterMessage,
  AppVolumesMessage,
  ObsMessage,
  DEVICE_PERMISSIONS,
  DevicePermission,
} from './remote.models';
import { MAX_MACRO_STEPS, normalizeMacroStep, splitText } from './button-layout';
import { PairingService } from './pairing.service';
import {
  AUTO_PROFILE_STORAGE_KEY,
  DISMISSED_FILE_OFFER_STORAGE_KEY,
  CLIPBOARD_SYNC_STORAGE_KEY,
  PC_NOTIFICATIONS_STORAGE_KEY,
  getServerConfigFromLocation,
  getServerHttpBaseUrl,
  getServerPageUrl,
  getServerWebSocketBaseUrl,
  normalizeServerConfig,
  parseStoredFlag,
  parseStoredServerProfiles,
  SERVER_PROFILES_STORAGE_KEY,
  withoutServerProfile,
  withServerProfile,
} from './server-config';
import { ProfileView } from './button-layout-profiles';
import { VIEW_PERMISSIONS } from './view-tabs';

export * from './remote-tokens';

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
/** Deutlich unter `HeldKeys.Lease` (3 s) am Server. */
const KEY_HOLD_RENEW_MS = 1000;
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
export class RemoteService extends RemoteHttp implements OnDestroy {
  private readonly createSocket = inject(REMOTE_WEBSOCKET_FACTORY);
  private readonly autoConnect = inject(REMOTE_AUTO_CONNECT);
  private readonly vibrate = inject(REMOTE_VIBRATE);
  private readonly configSignal = signal<ServerConfig>(
    getServerConfigFromLocation(this.serverLocation),
  );
  private readonly serverProfilesSignal = signal<ServerConfig[]>(this.loadServerProfiles());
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
  private readonly fileOffersSignal = signal<readonly FileOfferMessage[]>([]);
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
  private readonly pcNotificationSignal = signal<PcNotificationMessage | null>(null);
  private pcNotificationTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly systemStatsSignal = signal<SystemStatsMessage | null>(null);
  private systemStatsWatched = false;
  private readonly voicemeeterAvailableSignal = signal(false);
  private readonly httpsPortSignal = signal<number | null>(null);
  private readonly screenAvailableSignal = signal(false);
  private readonly virtualDisplayAvailableSignal = signal(false);
  private readonly audioAvailableSignal = signal(false);
  private readonly microphoneAvailableSignal = signal(false);
  private readonly cameraAvailableSignal = signal(false);
  private readonly touchAvailableSignal = signal(false);
  private readonly serverNameSignal = signal<string | null>(null);
  private readonly voicemeeterSignal = signal<VoicemeeterMessage | null>(null);
  private readonly recordedStepsSignal = signal<readonly MacroStep[] | null>(null);
  private lastRecordedAt = 0;
  private voicemeeterWatched = false;
  private readonly appsSignal = signal<AppVolumesMessage | null>(null);
  private appsWatched = false;
  private readonly obsAvailableSignal = signal(false);
  private readonly homeAssistantAvailableSignal = signal(false);
  private readonly obsSignal = signal<ObsMessage | null>(null);
  private obsWatched = false;
  private readonly screenCursorSignal = signal<string | null>(null);
  private screenCursorWatched = false;
  // Der Server schickt die Angebote bei jedem Verbinden erneut - ein angenommenes oder verworfenes
  // soll dann nicht wieder auftauchen, auch nicht nach einem Neuladen der Seite (die Android-App
  // baut sie bei jedem Oeffnen neu auf), solange es noch gilt.
  private dismissedFileOfferIds: readonly string[] =
    this.readStorage(DISMISSED_FILE_OFFER_STORAGE_KEY)?.split(',') ?? [];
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
  /** Gehaltene Tasten je Button; der Server laesst sie los, wenn ihre Wiederholung ausbleibt. */
  private readonly heldKeys = new Map<string, readonly string[]>();
  private holdTimer: ReturnType<typeof setInterval> | undefined;
  private runningMacro: Promise<void> | null = null;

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
  readonly fileOffers = this.fileOffersSignal.asReadonly();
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
  /** `GET /screen/audio` (PC-Ton im Tab "Bildschirm"), ebenfalls laut /health. */
  readonly audioAvailable = this.audioAvailableSignal.asReadonly();
  /** `GET /microphone/ws` (Handy-Mikrofon als PC-Mikrofon), laut /health. */
  readonly microphoneAvailable = this.microphoneAvailableSignal.asReadonly();
  /** `/camera/ws` (Handy als Webcam), laut /health. */
  readonly cameraAvailable = this.cameraAvailableSignal.asReadonly();
  /** Aktion `touch` (echte Touch-Eingabe im Tab "Bildschirm"), laut /health. */
  readonly touchAvailable = this.touchAvailableSignal.asReadonly();
  /** Rechnername laut /health (z. B. "YUNNIK-LAPTOP"); `null`, solange er unbekannt ist. Bleibt
   *  beim Trennen stehen, damit der Kopf beim Neuverbinden nicht auf die Adresse zurueckspringt. */
  readonly serverName = this.serverNameSignal.asReadonly();
  /** Zuletzt gemeldete Voicemeeter-Kanaele; `null`, solange niemand zusieht oder nichts kam. */
  readonly voicemeeter = this.voicemeeterSignal.asReadonly();
  /** Apps mit Ton am PC; `null`, solange niemand zusieht oder nichts kam. Nur PC-Server. */
  readonly apps = this.appsSignal.asReadonly();
  /** Ob am PC OBS Studio eingerichtet ist (`GET /health`); dann gibt es den Tab "OBS". */
  readonly obsAvailable = this.obsAvailableSignal.asReadonly();
  readonly homeAssistantAvailable = this.homeAssistantAvailableSignal.asReadonly();
  /** Zuletzt gemeldeter Zustand von OBS; `null`, solange niemand zusieht oder nichts kam. */
  readonly obs = this.obsSignal.asReadonly();
  /** CSS-Form des PC-Zeigers, solange `watchScreenCursor(true)` gilt; sonst `null`. */
  readonly screenCursor = this.screenCursorSignal.asReadonly();
  /** Bisher aufgenommene Makro-Schritte; `null`, solange keine Aufnahme laeuft. */
  readonly recordedSteps = this.recordedStepsSignal.asReadonly();
  readonly lastError = this.lastErrorSignal.asReadonly();
  readonly manuallyDisconnected = this.manualDisconnectSignal.asReadonly();
  /** Mehrere Verbindungsaufbauten nacheinander blieben ohne jede Antwort haengen (iOS nach dem
   *  Hintergrund, WebKit-Bug 308073); dann hilft laut Bugbericht nur Neuladen der Seite. */
  readonly connectionStuck = this.connectionStuckSignal.asReadonly();
  readonly socketUrl = computed(() => this.createSocketUrl());

  constructor() {
    super();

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
      (view === 'webcam' && !this.cameraAvailable()) ||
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

  /** Blendet ein angenommenes oder abgelehntes Angebot aus, ohne `id` alle. */
  dismissFileOffer(id?: string): void {
    const offers = this.fileOffersSignal();
    const done = offers.filter((offer) => id === undefined || offer.id === id);
    // Der PC haelt hoechstens 50 bereit; aeltere Kennungen kommen nicht mehr wieder.
    this.dismissedFileOfferIds = [
      ...this.dismissedFileOfferIds,
      ...done.map((offer) => offer.id),
    ].slice(-100);
    this.storage?.setItem(DISMISSED_FILE_OFFER_STORAGE_KEY, this.dismissedFileOfferIds.join(','));
    this.fileOffersSignal.set(offers.filter((offer) => !done.includes(offer)));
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
   *  Verzögerung auch auf die Serverbestätigung jedes einzelnen Schritts. Zwei Makros zugleich
   *  mischten ihre Tasten, daher wartet das zweite; ein einzelner Schritt geht sofort raus. */
  async runSteps(steps: readonly MacroStep[]): Promise<void> {
    this.hapticPulse();
    if (steps.length < 2) {
      return this.executeSteps(steps);
    }

    const run = this.runningMacro?.then(() => this.executeSteps(steps)) ?? this.executeSteps(steps);
    this.runningMacro = run;
    try {
      await run;
    } finally {
      if (this.runningMacro === run) {
        this.runningMacro = null;
      }
    }
  }

  private async executeSteps(steps: readonly MacroStep[]): Promise<void> {
    const waitForServerConfirmation = steps.length > 1;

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
      action.type === 'text'
        ? splitText(action.text).map((text) => ({ ...action, text }))
        : [action];
    return parts.every((part) => {
      this.record(part);
      return this.sendActionRequest(part);
    });
  }

  /** Haelt die Tasten eines Buttons gedrueckt, bis `releaseKeys(id)` kommt. */
  holdKeys(id: string, action: KeyboardAction): boolean {
    if (this.heldKeys.has(id)) {
      return true;
    }

    this.hapticPulse();
    this.record(action);
    if (!this.sendActionRequest({ type: 'keyDown', keys: action.keys })) {
      return false;
    }

    this.heldKeys.set(id, action.keys);
    this.holdTimer ??= setInterval(() => {
      for (const keys of this.heldKeys.values()) {
        this.sendWhileConnected({ type: 'keyDown', keys });
      }
    }, KEY_HOLD_RENEW_MS);
    return true;
  }

  releaseKeys(id: string): void {
    const keys = this.heldKeys.get(id);
    if (keys === undefined) {
      return;
    }

    this.heldKeys.delete(id);
    // Ein zweiter Button mit denselben Tasten haelt sie weiter.
    const combo = keys.join('+');
    if (![...this.heldKeys.values()].some((other) => other.join('+') === combo)) {
      this.sendWhileConnected({ type: 'keyUp', keys });
    }
    if (this.heldKeys.size === 0) {
      clearInterval(this.holdTimer);
      this.holdTimer = undefined;
    }
  }

  // Ohne Verbindung hat der Server die Tasten schon losgelassen - eine Meldung waere nur verwirrend.
  private sendWhileConnected(action: KeyHoldAction): void {
    if (this.socket?.readyState === SOCKET_OPEN) {
      this.sendActionRequest(action);
    }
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
    clearInterval(this.holdTimer);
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
      this.fileOffersSignal.set([]);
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
      if (!this.dismissedFileOfferIds.includes(message.id)) {
        // Ein Android-Geraet haelt nur die letzte Datei bereit. Am PC ersetzt dieselbe, noch einmal
        // geschickte Datei ihr altes Angebot.
        const others = this.serverPlatformSignal() === 'android' ? [] : this.fileOffersSignal();
        this.fileOffersSignal.set([
          ...others.filter(
            (offer) =>
              offer.id !== message.id &&
              (offer.name !== message.name || offer.size !== message.size),
          ),
          message,
        ]);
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
        readonly homeAssistant?: unknown;
        readonly virtualDisplay?: unknown;
        readonly virtualDisplayDriverInstalled?: unknown;
        readonly microphone?: unknown;
        readonly camera?: unknown;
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
      this.cameraAvailableSignal.set(body.camera === true);
      this.touchAvailableSignal.set(body.touch === true);
      this.obsAvailableSignal.set(body.obs === true);
      this.homeAssistantAvailableSignal.set(body.homeAssistant === true);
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
      this.cameraAvailableSignal.set(false);
      this.touchAvailableSignal.set(false);
      this.obsAvailableSignal.set(false);
      this.homeAssistantAvailableSignal.set(false);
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
    this.fileOffersSignal.set([]);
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

  protected showError(message: string): void {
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

  private getErrorMessage(error: unknown): string {
    return error instanceof Error && error.message.length > 0
      ? error.message
      : this.i18n.t('common.unknownError');
  }
}

function sleep(ms: number): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, ms));
}
