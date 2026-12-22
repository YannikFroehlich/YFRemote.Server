import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  OnDestroy,
  OnInit,
  signal,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { USB_BRIDGE_PORT } from './pairing.service';
import { VirtualDisplayPosition, VirtualDisplayStatus } from './remote.models';
import { REMOTE_STORAGE, RemoteService } from './remote.service';
import { ScreenViewComponent } from './screen-view.component';
import { SERVER_LOCATION } from './server-config';
import { TranslationService } from './translation.service';

const DISPLAY_SETTINGS_KEY = 'yfremote.extendedDisplay';
const HEARTBEAT_INTERVAL_MS = 10_000;
const WIFI_REFRESH_RATE = 60;
const USB_REFRESH_RATE = 120;

export type ResolutionPreset = 'auto' | '1280x720' | '1920x1080' | '2560x1440';

interface StoredDisplaySettings {
  readonly position?: VirtualDisplayPosition;
  readonly resolution?: ResolutionPreset;
  readonly usbHz?: 60 | 120;
}

interface NativeDisplayBridge {
  isAvailable?(): boolean;
  open?(
    token: string,
    monitor: string | null,
    quality: string,
    fps: number,
    themeJson?: string,
  ): boolean;
}

const POSITIONS: readonly VirtualDisplayPosition[] = ['left', 'right', 'above', 'below'];
const RESOLUTIONS: readonly ResolutionPreset[] = ['auto', '1280x720', '1920x1080', '2560x1440'];

@Component({
  selector: 'app-extended-display',
  imports: [ScreenViewComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './extended-display.component.html',
  styleUrl: './extended-display.component.scss',
  host: {
    '(window:pagehide)': 'onPageHide()',
  },
})
export class ExtendedDisplayComponent implements OnInit, OnDestroy {
  private readonly remote = inject(RemoteService);
  private readonly storage = inject(REMOTE_STORAGE);
  private readonly document = inject(DOCUMENT);
  private readonly serverLocation = inject(SERVER_LOCATION);
  protected readonly i18n = inject(TranslationService);

  protected readonly usbMode =
    this.serverLocation.hostname === '127.0.0.1' && this.serverLocation.port === USB_BRIDGE_PORT;
  protected readonly positions = POSITIONS;
  protected readonly resolutions = RESOLUTIONS;
  protected readonly driverInstalled = this.remote.virtualDisplayDriverInstalled;
  protected readonly nativeDisplayAvailable = Boolean(this.nativeBridge()?.isAvailable?.());

  protected readonly position = signal<VirtualDisplayPosition>('right');
  protected readonly resolution = signal<ResolutionPreset>('auto');
  protected readonly usbRefreshRate = signal<60 | 120>(USB_REFRESH_RATE);
  protected readonly targetRefreshRate = computed(() =>
    this.usbMode ? this.usbRefreshRate() : WIFI_REFRESH_RATE,
  );

  protected readonly starting = signal(false);
  protected readonly configuring120Hz = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly activeStatus = signal<VirtualDisplayStatus | null>(null);
  protected readonly liveStats = signal<{ fps: number; mode: 'webcodecs' | 'mse' | 'jpeg' } | null>(
    null,
  );

  protected readonly activeMonitorId = computed(() => this.activeStatus()?.monitorId ?? null);
  protected readonly activeRefreshRate = computed(() => {
    const status = this.activeStatus();
    if (status === null) {
      return this.targetRefreshRate();
    }
    return Math.min(status.refreshRate || this.targetRefreshRate(), this.targetRefreshRate());
  });
  protected readonly needsHighRefreshSetup = computed(() => {
    const status = this.activeStatus();
    if (!this.usbMode || this.usbRefreshRate() < 120 || status === null) {
      return false;
    }
    return status.refreshRate < 120 || status.highRefreshConfigured === false;
  });
  protected readonly activeBadge = computed(() => {
    const status = this.activeStatus();
    if (status === null) {
      return '';
    }
    const base = this.i18n.t('display.activeBadge', {
      width: status.width,
      height: status.height,
      hz: this.activeRefreshRate(),
      transport: this.i18n.t(this.usbMode ? 'display.transportUsb' : 'display.transportWifi'),
    });
    const stats = this.liveStats();
    if (stats === null || stats.fps <= 0) {
      return base;
    }
    const modeLabel =
      stats.mode === 'webcodecs' ? 'WebCodecs' : stats.mode === 'mse' ? 'MSE' : 'JPEG';
    return `${base} · ${stats.fps} FPS (${modeLabel})`;
  });

  private heartbeatTimer: ReturnType<typeof setInterval> | null = null;
  private ownsDisplay = false;
  private destroyed = false;

  constructor() {
    this.loadStoredSettings();
  }

  ngOnInit(): void {
    void this.refreshStatus();
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.stopHeartbeat();
    if (this.ownsDisplay) {
      this.ownsDisplay = false;
      void this.remote.stopVirtualDisplay(true);
    }
  }

  protected onPageHide(): void {
    if (this.ownsDisplay) {
      this.ownsDisplay = false;
      this.stopHeartbeat();
      void this.remote.stopVirtualDisplay(true);
    }
  }

  protected onStreamStats(stats: { fps: number; mode: 'webcodecs' | 'mse' | 'jpeg' }): void {
    this.liveStats.set(stats);
  }

  protected openNativeDisplay(): boolean {
    const bridge = this.nativeBridge();
    const token = this.remote.pairingToken?.() ?? null;
    const monitor = this.activeMonitorId();
    if (!bridge?.open || !token || !monitor) {
      return false;
    }

    const styles = this.document.defaultView?.getComputedStyle(this.document.documentElement);
    const themeJson = styles
      ? JSON.stringify({
          background: styles.getPropertyValue('--bg').trim(),
          surface: styles.getPropertyValue('--surface').trim(),
          line: styles.getPropertyValue('--line').trim(),
          text: styles.getPropertyValue('--text').trim(),
          accent: styles.getPropertyValue('--accent').trim(),
          danger: styles.getPropertyValue('--danger').trim(),
        })
      : '';
    return bridge.open(
      token,
      monitor,
      this.remote.screenQuality(),
      this.activeRefreshRate(),
      themeJson,
    );
  }

  protected async configureHighRefresh(): Promise<void> {
    if (this.configuring120Hz()) {
      return;
    }

    this.configuring120Hz.set(true);
    this.error.set(null);
    const updated = await this.remote.configureVirtualDisplay120Hz();
    this.configuring120Hz.set(false);
    if (updated === null) {
      this.error.set(this.i18n.t('display.enable120HzFailed'));
      return;
    }

    if (updated.active && updated.monitorId) {
      this.activeStatus.set(updated);
      this.ownsDisplay = true;
      this.startHeartbeat();
    } else {
      await this.start();
    }
  }

  protected async refreshStatus(): Promise<void> {
    const status = await this.remote.readVirtualDisplayStatus();
    // Ohne Antwort oder waehrend eines Starts bleibt alles, wie es ist.
    if (status === null || this.starting() || this.destroyed) {
      return;
    }

    if (status.active && status.monitorId) {
      this.activeStatus.set(status);
      // Den Monitor eines anderen Geraets nur mit ansehen, nicht beim Verlassen abschalten.
      this.ownsDisplay = status.owned === true;
      this.startHeartbeat();
    } else if (this.activeStatus() !== null) {
      this.stopHeartbeat();
      this.ownsDisplay = false;
      this.activeStatus.set(null);
      this.liveStats.set(null);
    }
  }

  protected selectPosition(value: VirtualDisplayPosition): void {
    this.position.set(value);
    this.persistSettings();
    if (this.activeStatus() !== null) {
      void this.start();
    }
  }

  protected selectResolution(event: Event): void {
    const value = (event.target as HTMLSelectElement).value as ResolutionPreset;
    if (!RESOLUTIONS.includes(value)) {
      return;
    }
    this.resolution.set(value);
    this.persistSettings();
    if (this.activeStatus() !== null) {
      void this.start();
    }
  }

  protected selectUsbRefreshRate(hz: 60 | 120): void {
    this.usbRefreshRate.set(hz);
    this.persistSettings();
    if (this.activeStatus() !== null) {
      void this.start();
    }
  }

  protected async start(): Promise<void> {
    if (this.starting()) {
      return;
    }

    this.starting.set(true);
    this.error.set(null);
    const { width, height } = this.resolveDimensions();
    const result = await this.remote.startVirtualDisplay({
      width,
      height,
      refreshRate: this.targetRefreshRate(),
      position: this.position(),
    });
    this.starting.set(false);

    if (!result.ok) {
      this.error.set(
        result.driverMissing
          ? this.i18n.t('display.driverMissingHint')
          : this.i18n.t('display.errorStart'),
      );
      return;
    }

    this.activeStatus.set(result.status);
    this.ownsDisplay = true;
    this.startHeartbeat();
  }

  protected async stop(): Promise<void> {
    this.stopHeartbeat();
    this.ownsDisplay = false;
    this.activeStatus.set(null);
    this.liveStats.set(null);
    await this.remote.stopVirtualDisplay();
  }

  private nativeBridge(): NativeDisplayBridge | undefined {
    return (globalThis as { YFRemoteDisplay?: NativeDisplayBridge }).YFRemoteDisplay;
  }

  private resolveDimensions(): { width: number; height: number } {
    switch (this.resolution()) {
      case '1280x720':
        return { width: 1280, height: 720 };
      case '1920x1080':
        return { width: 1920, height: 1080 };
      case '2560x1440':
        return { width: 2560, height: 1440 };
      default: {
        const win = this.document.defaultView;
        const dpr = Math.min(2, Math.max(1, win?.devicePixelRatio ?? 1));
        const rawW = Math.round((win?.screen?.width ?? 1920) * dpr);
        const rawH = Math.round((win?.screen?.height ?? 1080) * dpr);
        // Querformat bevorzugen (Standard fuer Zweitmonitore), auf max. 1920x1080/2560x1440 begrenzen.
        const longSide = Math.min(2560, Math.max(1280, Math.max(rawW, rawH)));
        const shortSide = Math.min(1440, Math.max(720, Math.min(rawW, rawH)));
        return { width: longSide & ~7, height: shortSide & ~7 };
      }
    }
  }

  private startHeartbeat(): void {
    this.stopHeartbeat();
    this.heartbeatTimer = setInterval(() => void this.heartbeat(), HEARTBEAT_INTERVAL_MS);
  }

  private async heartbeat(): Promise<void> {
    if (!this.ownsDisplay || !(await this.remote.heartbeatVirtualDisplay())) {
      await this.refreshStatus();
    }
  }

  private stopHeartbeat(): void {
    if (this.heartbeatTimer !== null) {
      clearInterval(this.heartbeatTimer);
      this.heartbeatTimer = null;
    }
  }

  private loadStoredSettings(): void {
    try {
      const raw = this.storage?.getItem(DISPLAY_SETTINGS_KEY);
      if (!raw) {
        return;
      }
      const parsed = JSON.parse(raw) as StoredDisplaySettings;
      if (parsed.position && POSITIONS.includes(parsed.position)) {
        this.position.set(parsed.position);
      }
      if (parsed.resolution && RESOLUTIONS.includes(parsed.resolution)) {
        this.resolution.set(parsed.resolution);
      }
      if (parsed.usbHz === 60 || parsed.usbHz === 120) {
        this.usbRefreshRate.set(parsed.usbHz);
      }
    } catch {
      // Ungueltige Einstellungen ignorieren.
    }
  }

  private persistSettings(): void {
    try {
      const payload: StoredDisplaySettings = {
        position: this.position(),
        resolution: this.resolution(),
        usbHz: this.usbRefreshRate(),
      };
      this.storage?.setItem(DISPLAY_SETTINGS_KEY, JSON.stringify(payload));
    } catch {
      // Speicher gesperrt.
    }
  }
}
