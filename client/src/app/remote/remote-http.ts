import { Automation, AutomationList, parseAutomationList } from './automations';
import { RemotePreferences } from './remote-preferences';
import { inject, signal } from '@angular/core';
import {
  HomeAssistantEntity,
  MONITOR_MODES,
  MonitorBrightness,
  OpenWindow,
  FolderFile,
  PcMonitor,
  PcUpdate,
  PcWatch,
  ProcessInfo,
  ScreenMonitor,
  StartVirtualDisplayOptions,
  VirtualDisplayStatus,
} from './remote.models';
import { PAIRING_FETCH, PairingService } from './pairing.service';
import { getServerHttpBaseUrl, SERVER_LOCATION } from './server-config';

function monitorQuery(monitor: string | null): string {
  return monitor === null ? '' : `&monitor=${encodeURIComponent(monitor)}`;
}

function parsePcUpdate(value: Record<string, unknown> | null): PcUpdate | null {
  if (typeof value?.['version'] !== 'string') {
    return null;
  }

  return {
    version: value['version'],
    available: typeof value['available'] === 'string' ? value['available'] : null,
    installing: value['installing'] === true,
    needsPc: value['needsPc'] === true,
    failed: value['failed'] === true,
  };
}

// HTTP-Abfragen des RemoteService neben dem WebSocket.
export abstract class RemoteHttp extends RemotePreferences {
  protected readonly pairing = inject(PairingService);
  protected readonly fetchFn = inject(PAIRING_FETCH);
  protected readonly serverLocation = inject(SERVER_LOCATION);
  protected readonly virtualDisplayDriverInstalledSignal = signal(false);
  readonly virtualDisplayDriverInstalled = this.virtualDisplayDriverInstalledSignal.asReadonly();

  /** Die Apps, die ein eigener Button am PC starten darf; leer, wenn der PC nicht antwortet. */
  async readLaunchApps(): Promise<readonly string[]> {
    const apps = (await this.readJson('/launch/apps'))?.['apps'];
    return Array.isArray(apps)
      ? apps.filter((name): name is string => typeof name === 'string')
      : [];
  }

  /** Schaltbares in Home Assistant; `null`, wenn es nicht antwortet. */
  async readHomeAssistantEntities(): Promise<readonly HomeAssistantEntity[] | null> {
    const entities = (await this.readJson('/homeassistant/entities'))?.['entities'];
    return Array.isArray(entities)
      ? entities.filter(
          (entity): entity is HomeAssistantEntity =>
            typeof entity?.id === 'string' && typeof entity.name === 'string',
        )
      : null;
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

  /** Die angeschlossenen Monitore, auch abgeschaltete (nur Windows); leer bei einem Server ohne diese Liste. */
  async readMonitors(): Promise<readonly PcMonitor[]> {
    const monitors = (await this.readJson('/monitors'))?.['monitors'];
    return Array.isArray(monitors)
      ? monitors.filter(
          (monitor): monitor is PcMonitor =>
            typeof monitor?.id === 'string' &&
            typeof monitor.name === 'string' &&
            MONITOR_MODES.includes(monitor.state),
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

  /** WebSocket-Adresse fuer das Handy als Webcam (`/camera/ws`). */
  cameraWsUrl(height: number, fps: number): string | null {
    const token = this.pairing.token();
    return token === null
      ? null
      : `${getServerHttpBaseUrl(this.serverLocation).replace(/^http/i, 'ws')}/camera/ws?${new URLSearchParams({ token, height: String(height), fps: String(fps) })}`;
  }

  /** `available`: virtuelle Kamera installiert, `active`: gerade belegt, `codecs`: Videoformate, die
   *  der PC dekodieren kann. */
  async readCameraStatus(): Promise<{
    available: boolean;
    active: boolean;
    codecs: readonly string[];
  } | null> {
    const data = await this.readJson('/camera/status');
    return data === null || typeof data['available'] !== 'boolean'
      ? null
      : {
          available: data['available'],
          active: data['active'] === true,
          codecs: Array.isArray(data['codecs']) ? data['codecs'] : [],
        };
  }

  /** Die Makros, die der PC selbst startet; `null` bei einem Server ohne sie. */
  /** Die eigenen "Sag mir Bescheid, wenn ..."; `null` bei einem Server ohne diese Funktion. */
  async readWatches(): Promise<readonly PcWatch[] | null> {
    const watches = (await this.readJson('/watches'))?.['watches'];
    return Array.isArray(watches)
      ? watches
          .filter((watch) => typeof watch?.id === 'string' && typeof watch.type === 'string')
          .map((watch) => ({
            id: watch.id,
            type: watch.type,
            text: String(watch.text ?? ''),
            ...(typeof watch.name === 'string' ? { name: watch.name } : {}),
            ...(typeof watch.limit === 'number' ? { limit: watch.limit } : {}),
          }))
      : null;
  }

  saveWatch({ id, ...watch }: PcWatch): Promise<boolean> {
    return this.sendJson('PUT', `/watches/${id}`, watch);
  }

  deleteWatch(id: string): Promise<boolean> {
    return this.sendJson('DELETE', `/watches/${id}`);
  }

  async readAutomations(): Promise<AutomationList | null> {
    return parseAutomationList(await this.readJson('/automations'));
  }

  saveAutomation({ id, name, enabled, trigger, steps }: Automation): Promise<boolean> {
    return this.sendJson('PUT', `/automations/${id}`, { name, enabled, trigger, steps });
  }

  deleteAutomation(id: string): Promise<boolean> {
    return this.sendJson('DELETE', `/automations/${id}`);
  }

  /** Stand der Updates am PC; `null` ohne Vollzugriff oder bei einem Server, der sich nicht selbst
   *  aktualisiert (Linux, Android-App, Entwicklungsversion). */
  async readUpdate(): Promise<PcUpdate | null> {
    return parsePcUpdate(await this.readJson('/update'));
  }

  /** Installiert das Update. Die Antwort kommt, sobald der PC es geladen hat; danach startet er neu. */
  async installUpdate(): Promise<PcUpdate | null> {
    return parsePcUpdate(await this.readJson('/update', 'POST'));
  }

  private async sendJson(method: string, path: string, body?: unknown): Promise<boolean> {
    const token = this.pairing.token();
    if (token === null) {
      return false;
    }

    try {
      const response = await this.fetchFn(`${getServerHttpBaseUrl(this.serverLocation)}${path}`, {
        method,
        headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      return response.ok;
    } catch {
      return false;
    }
  }

  protected async readJson(path: string, method = 'GET'): Promise<Record<string, unknown> | null> {
    const token = this.pairing.token();
    if (token === null) {
      return null;
    }

    try {
      const response = await this.fetchFn(`${getServerHttpBaseUrl(this.serverLocation)}${path}`, {
        method,
        cache: 'no-store',
        headers: { Authorization: `Bearer ${token}` },
      });
      return response.ok ? ((await response.json()) as Record<string, unknown>) : null;
    } catch {
      return null;
    }
  }
}
