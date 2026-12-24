import { inject, Injectable, InjectionToken, signal } from '@angular/core';
import { PhoneCameraCapabilities, PhoneCameraSession, startPhoneCamera } from './phone-camera';
import { RemoteService } from './remote.service';

export const PHONE_CAMERA_STARTER = new InjectionToken<typeof startPhoneCamera>(
  'PHONE_CAMERA_STARTER',
  { providedIn: 'root', factory: () => startPhoneCamera },
);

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
  private session: PhoneCameraSession | null = null;
  /** Zaehlt Starts und Stopps, damit ein spaet fertiger Start nach "Stopp" nicht weiterlaeuft. */
  private run = 0;

  readonly state = signal<'off' | 'starting' | 'on'>('off');
  /** Key ins Uebersetzungs-Dictionary. */
  readonly errorKey = signal<string | null>(null);
  readonly capabilities = signal<PhoneCameraCapabilities | null>(null);
  readonly stream = signal<MediaStream | null>(null);
  readonly preview = signal<{ readonly image: string; readonly turns: number } | null>(null);
  readonly torch = signal(false);
  readonly zoom = signal(1);

  async toggle(): Promise<void> {
    if (this.state() !== 'off') {
      this.stop();
      return;
    }

    const run = ++this.run;
    this.errorKey.set(null);
    this.state.set('starting');
    const status = await this.remote.readCameraStatus();
    const url = this.remote.cameraWsUrl();
    if (run !== this.run) {
      return;
    }
    if (url === null || status?.available === false || status?.active === true) {
      this.close(
        url === null ? 'ws-failed' : status?.available === false ? 'camera-missing' : 'camera-busy',
      );
      return;
    }

    try {
      const session = await this.start(url, true, {
        onCapabilities: (capabilities) => {
          this.capabilities.set(capabilities);
          this.torch.set(false);
          this.zoom.set(1);
        },
        onStream: (stream) => this.stream.set(stream),
        onPreview: (image, turns) => this.preview.set({ image, turns }),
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
    } catch (error) {
      if (run === this.run) {
        this.close(error instanceof Error ? error.message : '');
      }
    }
  }

  switchCamera(): void {
    this.session?.switchCamera();
  }

  toggleTorch(): void {
    this.torch.update((on) => !on);
    this.session?.setTorch(this.torch());
  }

  setZoom(zoom: number): void {
    this.zoom.set(zoom);
    this.session?.setZoom(zoom);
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
    this.torch.set(false);
    this.zoom.set(1);
  }
}
