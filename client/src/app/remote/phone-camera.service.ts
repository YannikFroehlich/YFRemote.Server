import { inject, Injectable, InjectionToken, signal } from '@angular/core';
import {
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

/** Handy als Webcam. Lebt ueber den Tab hinaus: man will nebenbei weiter steuern. */
@Injectable({ providedIn: 'root' })
export class PhoneCameraService {
  private readonly remote = inject(RemoteService);
  private readonly start = inject(PHONE_CAMERA_STARTER);
  private readonly storage = inject(REMOTE_STORAGE);
  private session: PhoneCameraSession | null = null;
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
    await this.open();
  }

  update(change: Partial<PhoneCameraSettings>): void {
    const previous = this.settings();
    const next: PhoneCameraSettings = {
      ...previous,
      // Licht und Zoom der alten Linse passen selten zur neuen.
      ...(change.lens === undefined ? {} : { torch: false, zoom: 1, locked: false }),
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

    try {
      const session = await this.start(url, settings, {
        onCapabilities: (capabilities) => this.capabilities.set(capabilities),
        onStream: (stream) => this.stream.set(stream),
        onPreview: (image, turns) => this.preview.set({ image, turns }),
        onRate: (rate) => this.rate.set(rate),
        onClose: (reason) => {
          if (run === this.run) {
            this.close(reason);
          }
        },
      });
      if (run !== this.run) {
        session.stop();
        this.reset();
        return;
      }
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
    this.session?.stop();
    this.reset();
  }

  private close(reason: string): void {
    this.run++;
    this.reset();
    this.errorKey.set(`camera.error.${ERROR_CODES.has(reason) ? reason : 'failed'}`);
  }

  private reset(): void {
    this.session = null;
    this.state.set('off');
    this.capabilities.set(null);
    this.stream.set(null);
    this.preview.set(null);
    this.rate.set(null);
    this.settings.update((settings) => ({ ...settings, torch: false, zoom: 1, locked: false }));
  }
}
