import { inject, Injectable, InjectionToken, signal } from '@angular/core';
import {
  AUTO_FOCUS,
  parseStoredCameraSettings,
  PhoneCameraCapabilities,
  PhoneCameraRate,
  PhoneCameraSession,
  PhoneCameraSettings,
  startPhoneCamera,
} from './phone-camera';
import { RemoteService } from './remote.service';
import { REMOTE_STORAGE } from './remote-tokens';

export const PHONE_CAMERA_STARTER = new InjectionToken<typeof startPhoneCamera>(
  'PHONE_CAMERA_STARTER',
  { providedIn: 'root', factory: () => startPhoneCamera },
);

const STORAGE_KEY = 'yfremote.phoneCamera';

const ERROR_CODES = new Set([
  'camera-missing',
  'camera-busy',
  'camera-denied',
  'camera-not-found',
  'camera-in-use',
  'camera-background',
  'https-required',
]);

/** Was nur zur Linse und zum Moment passt. */
const MOMENTARY = { torch: false, zoom: 1, locked: false, focus: AUTO_FOCUS } as const;

/** Handy als Webcam. Lebt ueber den Tab hinaus: man will nebenbei weiter steuern. */
@Injectable({ providedIn: 'root' })
export class PhoneCameraService {
  private readonly remote = inject(RemoteService);
  private readonly start = inject(PHONE_CAMERA_STARTER);
  private readonly storage = inject(REMOTE_STORAGE);
  private session: PhoneCameraSession | null = null;
  private starting: AbortController | null = null;
  private codecs: readonly string[] = [];
  /** Zaehlt Starts und Stopps, damit ein spaet fertiger Start nach "Stopp" nicht weiterlaeuft. */
  private run = 0;

  readonly state = signal<'off' | 'starting' | 'on'>('off');
  /** Key ins Uebersetzungs-Dictionary. */
  readonly errorKey = signal<string | null>(null);
  readonly settings = signal(parseStoredCameraSettings(this.storage?.getItem(STORAGE_KEY) ?? null));
  readonly capabilities = signal<PhoneCameraCapabilities | null>(null);
  readonly stream = signal<MediaStream | null>(null);
  readonly preview = signal<{ readonly image: string; readonly turns: number } | null>(null);
  readonly rate = signal<PhoneCameraRate | null>(null);

  async toggle(): Promise<void> {
    if (this.state() !== 'off') {
      this.stop();
      return;
    }

    const run = ++this.run;
    this.errorKey.set(null);
    this.state.set('starting');
    const status = await this.remote.readCameraStatus();
    if (run !== this.run) {
      return;
    }
    if (status?.available === false || status?.active === true) {
      this.close(status.available ? 'camera-busy' : 'camera-missing');
      return;
    }
    this.codecs = status?.codecs ?? [];
    await this.open();
  }

  update(change: Partial<PhoneCameraSettings>): void {
    const previous = this.settings();
    const next: PhoneCameraSettings = {
      ...previous,
      // Licht, Zoom und Schaerfe der alten Linse passen selten zur neuen.
      ...(change.lens === undefined ? {} : MOMENTARY),
      ...change,
    };
    this.settings.set(next);
    this.storage?.setItem(STORAGE_KEY, JSON.stringify(next));
    // Waehrend des Starts holt open() die Aenderung nach.
    if (this.state() === 'on') {
      this.apply(previous, next);
    }
  }

  private apply(previous: PhoneCameraSettings, next: PhoneCameraSettings): void {
    if (next.height !== previous.height || next.fps !== previous.fps) {
      // Festgehalten ab dem ersten Bild hiesse: bevor die Kamera die Helligkeit gemessen hat.
      this.settings.set({ ...next, locked: false });
      this.session?.stop();
      this.session = null;
      void this.open();
    } else {
      this.session?.configure(next);
    }
  }

  private async open(): Promise<void> {
    const run = ++this.run;
    this.state.set('starting');
    const settings = this.settings();
    const url = this.remote.cameraWsUrl(settings.height, settings.fps);
    if (url === null) {
      this.close('ws-failed');
      return;
    }

    const starting = new AbortController();
    this.starting = starting;
    // Ein abgebrochener Start darf dem naechsten nichts mehr hineinschreiben.
    const current =
      <T extends unknown[]>(action: (...values: T) => void) =>
      (...values: T): void => {
        if (run === this.run) {
          action(...values);
        }
      };
    try {
      const session = await this.start(
        url,
        settings,
        {
          onCapabilities: current((capabilities) => this.capabilities.set(capabilities)),
          onStream: current((stream) => this.stream.set(stream)),
          onPreview: current((image, turns) => this.preview.set({ image, turns })),
          onRate: current((rate) => this.rate.set(rate)),
          onClose: current((reason) => this.close(reason)),
        },
        starting.signal,
        this.codecs,
      );
      if (run !== this.run) {
        session.stop();
        return;
      }
      this.starting = null;
      this.session = session;
      this.state.set('on');
      if (this.settings() !== settings) {
        this.apply(settings, this.settings());
      }
    } catch (error) {
      if (run === this.run) {
        this.close(error instanceof Error ? error.message : '');
      }
    }
  }

  private stop(): void {
    this.run++;
    this.starting?.abort();
    this.session?.stop();
    this.reset();
  }

  private close(reason: string): void {
    this.run++;
    this.reset();
    // "stopped": in der Benachrichtigung der App beendet, das ist kein Fehler.
    this.errorKey.set(
      reason === 'stopped' ? null : `camera.error.${ERROR_CODES.has(reason) ? reason : 'failed'}`,
    );
  }

  private reset(): void {
    this.session = null;
    this.starting = null;
    this.state.set('off');
    this.capabilities.set(null);
    this.stream.set(null);
    this.preview.set(null);
    this.rate.set(null);
    this.settings.update((settings) => ({ ...settings, ...MOMENTARY }));
  }
}
