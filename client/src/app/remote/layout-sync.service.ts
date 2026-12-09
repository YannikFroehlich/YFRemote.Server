import { DOCUMENT } from '@angular/common';
import {
  computed,
  effect,
  inject,
  Injectable,
  InjectionToken,
  signal,
  untracked,
} from '@angular/core';
import {
  ButtonLayoutProfile,
  importProfileState,
  serializeProfileState,
} from './button-layout-profiles';
import { ButtonLayoutService } from './button-layout.service';
import { PairingService } from './pairing.service';
import { DEVICE_PERMISSIONS } from './remote.models';
import { REMOTE_STORAGE, RemoteService } from './remote.service';
import { getServerHttpBaseUrl, SERVER_LOCATION } from './server-config';

export const LAYOUT_SYNC_STORAGE_KEY = 'yfremote.layoutSync';
export const LAYOUT_SYNC_BASE_STORAGE_KEY = 'yfremote.layoutSyncBase';
/** Beim Bearbeiten kommen viele Aenderungen kurz nacheinander. */
const LAYOUT_SYNC_DELAY_MS = 1000;

export const LAYOUT_SYNC_FETCH = new InjectionToken<typeof fetch>('LAYOUT_SYNC_FETCH', {
  providedIn: 'root',
  factory: () => globalThis.fetch.bind(globalThis),
});

/** Der Stand, den Geraet und PC zuletzt gemeinsam hatten. */
interface SyncBase {
  readonly etag: string;
  readonly profiles: string;
}

interface PcLayouts {
  readonly etag: string;
  readonly profiles: readonly ButtonLayoutProfile[];
}

/** Teilt die Button-Profile ueber den PC mit dessen anderen Geraeten. Welches Profil aktiv ist, bleibt
 *  Sache jedes Geraets. Haben sich beide Seiten geaendert, entscheidet der Nutzer (`conflict`).
 *  Geholt wird beim Verbinden, bei der Rueckkehr in die App und wenn der PC meldet, dass ein anderes
 *  Geraet neue Layouts gespeichert hat. */
@Injectable({
  providedIn: 'root',
})
export class LayoutSyncService {
  private readonly remote = inject(RemoteService);
  private readonly layout = inject(ButtonLayoutService);
  private readonly pairing = inject(PairingService);
  private readonly storage = inject(REMOTE_STORAGE);
  private readonly fetchFn = inject(LAYOUT_SYNC_FETCH);
  private readonly serverLocation = inject(SERVER_LOCATION);
  private readonly document = inject(DOCUMENT);

  private readonly enabledSignal = signal(
    this.storage?.getItem(LAYOUT_SYNC_STORAGE_KEY) === 'true',
  );
  private readonly conflictSignal = signal<PcLayouts | null>(null);
  private readonly failedSignal = signal(false);
  private queue: Promise<void> = Promise.resolve();

  readonly enabled = this.enabledSignal.asReadonly();
  readonly conflict = computed(() => this.conflictSignal() !== null);
  readonly failed = this.failedSignal.asReadonly();
  /** Der PC gibt die Layouts nur an Geraete mit Vollzugriff heraus, siehe LayoutEndpoints.cs. */
  readonly supported = computed(
    () =>
      (this.remote.serverPlatform() === 'windows' || this.remote.serverPlatform() === 'linux') &&
      DEVICE_PERMISSIONS.every((permission) => this.remote.permissions().includes(permission)),
  );
  private readonly active = computed(
    () => this.enabledSignal() && this.supported() && this.remote.status() === 'connected',
  );

  constructor() {
    effect(() => {
      if (this.active()) {
        untracked(() => void this.sync());
      }
    });
    effect(() => {
      if (this.remote.layoutsChanged() > 0) {
        untracked(() => void this.sync());
      }
    });
    effect((onCleanup) => {
      this.layout.profiles();
      const timer = setTimeout(() => void this.sync(), LAYOUT_SYNC_DELAY_MS);
      onCleanup(() => clearTimeout(timer));
    });
    this.document.addEventListener('visibilitychange', () => {
      if (this.document.visibilityState === 'visible') {
        void this.sync();
      }
    });
  }

  setEnabled(enabled: boolean): void {
    this.enabledSignal.set(enabled);
    this.storage?.setItem(LAYOUT_SYNC_STORAGE_KEY, String(enabled));
    if (!enabled) {
      // Beim naechsten Einschalten soll kein alter gemeinsamer Stand etwas stillschweigend ersetzen.
      this.storage?.removeItem(LAYOUT_SYNC_BASE_STORAGE_KEY);
      this.conflictSignal.set(null);
      this.failedSignal.set(false);
    }
  }

  /** Nacheinander, sonst ueberholten sich Holen und Speichern. */
  sync(): Promise<void> {
    return this.enqueue(() => this.run());
  }

  usePcLayouts(): Promise<void> {
    return this.enqueue(async () => {
      const pc = this.conflictSignal();
      if (pc !== null) {
        this.apply(pc);
      }
    });
  }

  useDeviceLayouts(): Promise<void> {
    return this.enqueue(async () => {
      const pc = this.conflictSignal();
      if (pc !== null) {
        this.conflictSignal.set(null);
        await this.upload(pc.etag);
      }
    });
  }

  private enqueue(task: () => Promise<void>): Promise<void> {
    this.queue = this.queue.then(async () => {
      if (!this.active()) {
        return;
      }
      try {
        await task();
      } catch {
        this.failedSignal.set(true);
      }
    });
    return this.queue;
  }

  private async run(): Promise<void> {
    const response = await this.request({ method: 'GET', cache: 'no-store' });
    const etag = response.headers.get('ETag');
    const state = response.status === 200 ? importProfileState(await response.text()) : null;
    // Waehrend der Anfrage ausgeschaltet: nichts mehr anfassen.
    if (!this.active()) {
      return;
    }
    if (response.status === 204) {
      await this.upload(null);
      return;
    }
    if (etag === null || state === null) {
      this.failedSignal.set(true);
      return;
    }

    const pc: PcLayouts = { etag, profiles: state.profiles };
    const base = this.loadBase();
    const profiles = this.localProfiles();
    const local = JSON.stringify(profiles);
    this.failedSignal.set(false);
    this.conflictSignal.set(null);

    if (local === JSON.stringify(pc.profiles)) {
      this.saveBase(etag, profiles);
    } else if (etag === base?.etag) {
      // Nur das Geraet hat sich geaendert.
      await this.upload(etag);
    } else if (local === base?.profiles) {
      // Nur der PC hat sich geaendert.
      this.apply(pc);
    } else {
      this.conflictSignal.set(pc);
    }
  }

  private apply(pc: PcLayouts): void {
    this.conflictSignal.set(null);
    this.layout.replaceProfiles(pc.profiles);
    this.saveBase(pc.etag, this.localProfiles());
  }

  private async upload(etag: string | null): Promise<void> {
    const profiles = this.localProfiles();
    const response = await this.request({
      method: 'PUT',
      headers: {
        'Content-Type': 'application/json',
        ...(etag === null ? {} : { 'If-Match': etag }),
      },
      body: serializeProfileState({ activeProfileId: profiles[0].id, profiles }),
    });
    if (response.status === 412) {
      // Ein anderes Geraet war schneller: dessen Stand holen und neu entscheiden.
      void this.sync();
      return;
    }

    const newEtag = response.headers.get('ETag');
    this.failedSignal.set(!response.ok || newEtag === null);
    if (response.ok && newEtag !== null && this.enabledSignal()) {
      this.saveBase(newEtag, profiles);
    }
  }

  /** Bereinigt wie nach dem Laden, sonst gaelte dasselbe Layout nach einem Neustart als geaendert. */
  private localProfiles(): readonly ButtonLayoutProfile[] {
    return importProfileState(this.layout.exportProfiles())?.profiles ?? this.layout.profiles();
  }

  private loadBase(): SyncBase | null {
    try {
      return JSON.parse(
        this.storage?.getItem(LAYOUT_SYNC_BASE_STORAGE_KEY) ?? 'null',
      ) as SyncBase | null;
    } catch {
      return null;
    }
  }

  private saveBase(etag: string, profiles: readonly ButtonLayoutProfile[]): void {
    const base: SyncBase = { etag, profiles: JSON.stringify(profiles) };
    this.storage?.setItem(LAYOUT_SYNC_BASE_STORAGE_KEY, JSON.stringify(base));
  }

  private request(init: RequestInit & { headers?: Record<string, string> }): Promise<Response> {
    return this.fetchFn(`${getServerHttpBaseUrl(this.serverLocation)}/layouts`, {
      ...init,
      headers: { ...init.headers, Authorization: `Bearer ${this.pairing.token()}` },
    });
  }
}
