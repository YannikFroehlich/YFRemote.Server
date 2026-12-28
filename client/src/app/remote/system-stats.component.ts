import {
  Component,
  computed,
  inject,
  OnDestroy,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { FileTransferService } from './file-transfer.service';
import { REMOTE_ICON_PATHS } from './remote-icons';
import {
  DISPLAY_MODES,
  DisplayMode,
  FolderFile,
  MonitorBrightness,
  MonitorMode,
  OpenWindow,
  PcMonitor,
  POWER_MODES,
  PowerMode,
  ProcessInfo,
} from './remote.models';
import { PcWatchesComponent } from './pc-watches.component';
import { RemoteService } from './remote.service';
import { SettingSwitchComponent } from './setting-switch.component';
import { TranslationService } from './translation.service';

/** Windows braucht zum Umschalten ein bis zwei Sekunden, mit traegen Monitoren auch laenger. */
const MONITORS_CHANGED_MS = [1500, 5000];

interface StatsRow {
  readonly label: string;
  readonly load?: number;
  /** Ersetzt die Prozentzahl im Kopf der Kachel (Netzwerk: Rate statt Auslastung). */
  readonly value?: string;
  readonly detail: string;
}

// Der PC misst nur, solange diese Ansicht offen ist: Einschalten beim Erzeugen, Ausschalten beim
// Verlassen des Tabs.
@Component({
  selector: 'app-system-stats',
  imports: [PcWatchesComponent, SettingSwitchComponent],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './system-stats.component.html',
})
export class SystemStatsComponent implements OnDestroy {
  private readonly remote = inject(RemoteService);
  private readonly fileTransfer = inject(FileTransferService);
  protected readonly i18n = inject(TranslationService);
  protected readonly iconPaths = REMOTE_ICON_PATHS;

  protected readonly rows = computed<readonly StatsRow[] | null>(() => {
    const stats = this.remote.systemStats();
    if (!stats) {
      return null;
    }

    const gb = (mb: number) => this.i18n.number(mb / 1024, 1);
    // Die Android-App darf CPU und GPU nicht messen - die Zeilen blieben immer leer.
    const android = this.remote.serverPlatform() === 'android';
    return [
      ...(android
        ? []
        : [
            { label: 'CPU', load: stats.cpuLoad, detail: this.temperature(stats.cpuTemperature) },
            { label: 'GPU', load: stats.gpuLoad, detail: this.temperature(stats.gpuTemperature) },
          ]),
      {
        label: this.i18n.t('stats.memory'),
        load:
          stats.memoryTotalMb > 0
            ? Math.round((stats.memoryUsedMb / stats.memoryTotalMb) * 100)
            : undefined,
        detail: `${gb(stats.memoryUsedMb)} / ${gb(stats.memoryTotalMb)} GB`,
      },
      ...(stats.batteryLevel === undefined
        ? []
        : [
            {
              label: this.i18n.t('stats.battery'),
              load: stats.batteryLevel,
              detail: [
                this.i18n.t(
                  stats.batteryCharging ? 'stats.battery.charging' : 'stats.battery.discharging',
                ),
                ...(stats.batteryTemperature === undefined
                  ? []
                  : [`${stats.batteryTemperature} °C`]),
              ].join(' · '),
            },
          ]),
      ...(stats.drives ?? []).map((drive) => ({
        label: drive.name,
        load:
          drive.totalMb > 0
            ? Math.round(((drive.totalMb - drive.freeMb) / drive.totalMb) * 100)
            : undefined,
        detail: this.i18n.t('stats.drive.free', {
          free: gb(drive.freeMb),
          total: gb(drive.totalMb),
        }),
      })),
      ...(stats.netDownKbps === undefined || stats.netUpKbps === undefined
        ? []
        : [
            {
              label: this.i18n.t('stats.network'),
              value: `↓ ${this.rate(stats.netDownKbps)}`,
              detail: `↑ ${this.rate(stats.netUpKbps)}`,
            },
          ]),
    ];
  });
  protected readonly waitingKey = computed(() =>
    this.remote.serverPlatform() === 'android' ? 'stats.waiting.android' : 'stats.waiting',
  );

  // Fensterwechsel gibt es nur unter Windows; Wayland hat keinen desktopuebergreifenden Weg.
  // Ohne das Recht "PC und Programme" lehnt der PC ihn ab.
  protected readonly windowsSupported = computed(
    () => this.remote.serverPlatform() === 'windows' && this.remote.isAllowed('system'),
  );
  // Nur wenn der PC einen umschaltbaren Energiemodus meldet und dieses Geraet ihn stellen darf.
  protected readonly powerMode = computed(() =>
    this.remote.isAllowed('system') ? this.remote.systemStats()?.powerMode : undefined,
  );
  protected readonly powerModes = POWER_MODES;

  // Wie der Energiemodus: nur wenn der PC ihn meldet und dieses Geraet darf.
  protected readonly displayMode = computed(() =>
    this.remote.isAllowed('system') ? this.remote.systemStats()?.displayMode : undefined,
  );
  protected readonly displayModes = DISPLAY_MODES;
  protected readonly micMuted = computed(() =>
    this.remote.isAllowed('system') ? this.remote.systemStats()?.micMuted : undefined,
  );
  // Den Empfangsordner hat nur der PC-Server; die Android-App legt Dateien in "Downloads" ab.
  protected readonly folderSupported = computed(
    () => this.remote.serverPlatform() !== 'android' && this.remote.isAllowed('files'),
  );
  /** null = der PC liefert keine Liste (aelterer Server) - dann fehlt der Abschnitt. */
  protected readonly folder = signal<readonly FolderFile[] | null>(null);
  protected readonly folderFailed = signal<string | null>(null);

  /** null = der PC liefert keine Prozessliste (aelterer Server) - dann fehlt der Abschnitt. */
  protected readonly processes = signal<readonly ProcessInfo[] | null>(null);

  /** undefined = laedt noch, null = der PC hat nicht geantwortet. */
  protected readonly windows = signal<readonly OpenWindow[] | null | undefined>(undefined);
  // Leer, solange der PC keinen regelbaren Bildschirm meldet - dann gibt es keinen Regler.
  protected readonly brightness = signal<readonly MonitorBrightness[]>([]);
  /** Leer bei nur einem Monitor: dann gibt es nichts einzustellen. */
  protected readonly monitors = signal<readonly PcMonitor[]>([]);
  private monitorTimers: ReturnType<typeof setTimeout>[] = [];
  protected readonly watchesAllowed = computed(
    () => this.remote.isAllowed('system') && this.remote.isAllowed('notifications'),
  );
  protected readonly hasControls = computed(
    () =>
      this.brightness().length > 0 ||
      this.monitors().length > 0 ||
      this.micMuted() !== undefined ||
      this.displayMode() !== undefined ||
      this.powerMode() !== undefined,
  );

  constructor() {
    this.remote.watchSystemStats(true);
    if (this.windowsSupported()) {
      void this.refreshWindows();
      void this.remote.readBrightness().then((monitors) => this.brightness.set(monitors));
      void this.refreshMonitors();
    }
    if (this.folderSupported()) {
      void this.refreshFolder();
      void this.refreshProcesses();
    }
  }

  protected async refreshProcesses(): Promise<void> {
    this.processes.set(await this.remote.readProcesses());
  }

  // Wie killWindow: sofort und ohne Rueckfrage der App, deshalb erst nach Bestaetigung.
  protected killProcess(process: ProcessInfo): void {
    if (
      globalThis.confirm(this.i18n.t('stats.windows.kill.confirm', { app: process.name })) &&
      this.remote.sendAction({ type: 'killProcess', id: String(process.id), name: process.name })
    ) {
      this.processes.update(
        (current) => current?.filter((other) => other.id !== process.id) ?? null,
      );
    }
  }

  protected selectDisplayMode(event: Event): void {
    this.remote.setDisplayMode((event.target as HTMLSelectElement).value as DisplayMode);
    this.refreshMonitorsLater();
  }

  protected monitorNumber(id: string | undefined): number {
    return this.monitors().findIndex((monitor) => monitor.id === id) + 1;
  }

  protected monitorDetail(monitor: PcMonitor): string {
    return [monitor.name, ...(monitor.width ? [`${monitor.width} × ${monitor.height}`] : [])]
      .filter((part) => part !== '')
      .join(' · ');
  }

  /** Was Windows fuer diesen Monitor anbietet; `clone:<id>` nennt das Vorbild gleich mit. */
  protected monitorOptions(monitor: PcMonitor): readonly { value: string; label: string }[] {
    const on = this.monitors().filter((other) => other.state !== 'off');
    const option = (mode: MonitorMode) => ({
      value: mode as string,
      label: this.i18n.t(`stats.monitor.${mode}`, { number: '' }),
    });
    return [
      ...(monitor.state === 'primary' || monitor.state === 'extend' ? [option('primary')] : []),
      // Hauptmonitor bleibt er, bis ein anderer es wird.
      ...(monitor.state === 'primary' ? [] : [option('extend')]),
      ...on
        .filter((other) => other.id !== monitor.id && other.state !== 'clone')
        .map((other) => ({
          value: `clone:${other.id}`,
          label: this.i18n.t('stats.monitor.clone', { number: this.monitorNumber(other.id) }),
        })),
      ...(monitor.state === 'off' || on.length > 1 ? [option('off')] : []),
    ];
  }

  protected monitorValue(monitor: PcMonitor): string {
    return monitor.state === 'clone' ? `clone:${monitor.cloneOf}` : monitor.state;
  }

  protected selectMonitorMode(monitor: PcMonitor, event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    const source = value.startsWith('clone:') ? value.slice('clone:'.length) : undefined;
    const mode = source === undefined ? (value as MonitorMode) : 'clone';
    this.remote.sendAction({
      type: 'monitorMode',
      id: monitor.id,
      mode,
      ...(source === undefined ? {} : { monitor: source }),
    });
    // Die Auswahl gilt sofort; lehnt Windows sie ab, stellt die naechste Liste sie zurueck.
    this.monitors.update((current) =>
      current.map((other) =>
        other.id === monitor.id
          ? { ...other, state: mode, cloneOf: source }
          : mode === 'primary' && other.state === 'primary'
            ? { ...other, state: 'extend' }
            : other,
      ),
    );
    this.refreshMonitorsLater();
  }

  private async refreshMonitors(): Promise<void> {
    const monitors = await this.remote.readMonitors();
    this.monitors.set(monitors.length > 1 ? monitors : []);
  }

  private refreshMonitorsLater(): void {
    this.monitorTimers.forEach(clearTimeout);
    this.monitorTimers = MONITORS_CHANGED_MS.map((delay) =>
      setTimeout(() => void this.refreshMonitors(), delay),
    );
  }

  protected toggleMic(): void {
    this.remote.setMicMuted(!this.micMuted());
  }

  protected async refreshFolder(): Promise<void> {
    this.folder.set(await this.remote.readFolder());
  }

  protected async downloadFolderFile(file: FolderFile): Promise<void> {
    this.folderFailed.set(null);
    if (!(await this.fileTransfer.downloadFolderFile(file.name))) {
      this.folderFailed.set(file.name);
    }
  }

  protected fileSize(bytes: number): string {
    return bytes < 1024 * 1024
      ? `${Math.max(1, Math.round(bytes / 1024))} KB`
      : `${this.i18n.number(bytes / 1024 / 1024, 1)} MB`;
  }

  /** Kilobit pro Sekunde als "850 kbit/s" bzw. ab 1000 als "12,3 Mbit/s". */
  private rate(kbps: number): string {
    return kbps < 1000 ? `${kbps} kbit/s` : `${this.i18n.number(kbps / 1000, 1)} Mbit/s`;
  }

  // Bei einem Bildschirm reicht "Helligkeit"; sonst Laptop-Display und externe Monitore durchgezaehlt.
  protected brightnessLabel(monitor: MonitorBrightness): string {
    const monitors = this.brightness();
    if (monitors.length === 1) {
      return this.i18n.t('stats.brightness');
    }
    if (monitor.id === 'internal') {
      return this.i18n.t('stats.brightness.internal');
    }
    const external = monitors.filter((other) => other.id !== 'internal');
    return this.i18n.t('stats.brightness.monitor', { number: external.indexOf(monitor) + 1 });
  }

  // Waehrend des Ziehens nur die Anzeige; gesendet wird beim Loslassen, weil DDC/CI je Wert
  // einige 10 ms braucht.
  protected previewBrightness(monitor: MonitorBrightness, event: Event): void {
    const value = Number((event.target as HTMLInputElement).value);
    this.brightness.update((current) =>
      current.map((other) => (other.id === monitor.id ? { ...other, brightness: value } : other)),
    );
  }

  protected setBrightness(monitor: MonitorBrightness, event: Event): void {
    this.previewBrightness(monitor, event);
    this.remote.sendAction({
      type: 'brightness',
      id: monitor.id,
      value: Number((event.target as HTMLInputElement).value),
    });
  }

  protected selectPowerMode(event: Event): void {
    this.remote.setPowerMode((event.target as HTMLSelectElement).value as PowerMode);
  }

  protected async refreshWindows(): Promise<void> {
    this.windows.set(await this.remote.readWindows());
  }

  // Das gewaehlte Fenster rueckt sofort nach oben, wie es Alt+Tab danach auch zeigt.
  protected focusWindow(window: OpenWindow): void {
    if (!this.remote.sendAction({ type: 'focusWindow', id: window.id })) {
      return;
    }
    this.windows.update((current) =>
      current ? [window, ...current.filter((other) => other.id !== window.id)] : current,
    );
  }

  protected minimizeWindow(window: OpenWindow): void {
    this.remote.sendAction({ type: 'minimizeWindow', id: window.id });
  }

  // Wie das X am Fenster: fragt die App noch nach ungespeicherten Aenderungen, bleibt es offen und
  // steht nach "Aktualisieren" wieder da.
  protected closeWindow(window: OpenWindow): void {
    if (this.remote.sendAction({ type: 'closeWindow', id: window.id })) {
      this.windows.update((current) => current?.filter((other) => other.id !== window.id));
    }
  }

  // Fuer ein haengendes Programm: beendet den ganzen Prozess, ungespeicherte Aenderungen sind weg.
  // Deshalb erst nach Rueckfrage.
  protected killWindow(window: OpenWindow): void {
    if (
      globalThis.confirm(this.i18n.t('stats.windows.kill.confirm', { app: window.app })) &&
      this.remote.sendAction({ type: 'killWindow', id: window.id })
    ) {
      this.windows.update((current) => current?.filter((other) => other.id !== window.id));
    }
  }

  ngOnDestroy(): void {
    this.remote.watchSystemStats(false);
    this.monitorTimers.forEach(clearTimeout);
  }

  // Unter Windows liefert erst ein laufendes LibreHardwareMonitor die CPU-Temperatur - der Hinweis
  // sagt, wie man sie bekommt.
  private temperature(celsius: number | undefined): string {
    if (celsius !== undefined) {
      return `${celsius} °C`;
    }
    return this.i18n.t(
      this.remote.serverPlatform() === 'windows'
        ? 'stats.noTemperature.windows'
        : 'stats.noTemperature',
    );
  }
}
