import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import {
  CAMERA_HEIGHTS,
  CAMERA_QUALITIES,
  CAMERA_RATES,
  PhoneCameraLens,
  PhoneCameraSettings,
} from './phone-camera';
import { PhoneCameraService } from './phone-camera.service';
import { SettingSwitchComponent } from './setting-switch.component';
import { TranslationService } from './translation.service';

/** Tab "Webcam": das Handy als Kamera des PCs. */
@Component({
  selector: 'app-phone-camera',
  imports: [SettingSwitchComponent],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './phone-camera.component.html',
  styleUrl: './phone-camera.component.scss',
})
export class PhoneCameraComponent {
  protected readonly camera = inject(PhoneCameraService);
  protected readonly i18n = inject(TranslationService);
  protected readonly qualities = CAMERA_QUALITIES;
  protected readonly settings = this.camera.settings;
  protected readonly starting = computed(() => this.camera.state() === 'starting');
  protected readonly hint = computed(() =>
    this.i18n.t(
      this.camera.state() === 'on'
        ? 'camera.hint.on'
        : this.starting()
          ? 'camera.hint.starting'
          : 'camera.hint.off',
    ),
  );
  /** Was die offene Kamera nicht schafft, fehlt; der gewaehlte Wert bleibt immer sichtbar. */
  protected readonly heights = computed(() =>
    CAMERA_HEIGHTS.filter(
      (height) =>
        height <= (this.camera.capabilities()?.maxHeight ?? Infinity) ||
        height === this.settings().height,
    ),
  );
  protected readonly rates = computed(() =>
    CAMERA_RATES.filter(
      (fps) =>
        fps <= (this.camera.capabilities()?.maxFps ?? Infinity) || fps === this.settings().fps,
    ),
  );
  protected readonly zoom = computed(() => {
    const { minZoom = 1, maxZoom = 1 } = this.camera.capabilities() ?? {};
    return Math.min(Math.max(this.settings().zoom, minZoom), maxZoom);
  });
  protected readonly exposure = computed(() => {
    const { minExposure = 0, maxExposure = 0 } = this.camera.capabilities() ?? {};
    return Math.min(Math.max(this.settings().exposure, minExposure), maxExposure);
  });
  // Erst drehen, dann spiegeln - wie am PC.
  protected readonly previewTransform = computed(
    () =>
      `${this.settings().mirror ? 'scaleX(-1) ' : ''}rotate(${(this.camera.preview()?.turns ?? 0) * 90}deg)`,
  );

  protected lensName(lens: PhoneCameraLens): string {
    if (lens.label !== undefined) {
      return lens.label;
    }
    const side = this.i18n.t(lens.front ? 'camera.lens.front' : 'camera.lens.back');
    const kind = lens.kind === 'main' ? '' : ` · ${this.i18n.t(`camera.lens.${lens.kind}`)}`;
    return `${side}${kind}${lens.degrees > 0 ? ` (${lens.degrees}°)` : ''}`;
  }

  protected select(key: 'lens' | 'whiteBalance', event: Event): void {
    this.camera.update({ [key]: (event.target as HTMLSelectElement).value });
  }

  protected selectNumber(key: 'height' | 'fps' | 'quality', event: Event): void {
    this.camera.update({ [key]: Number((event.target as HTMLSelectElement).value) });
  }

  protected slide(key: 'zoom' | 'exposure', event: Event): void {
    this.camera.update({ [key]: (event.target as HTMLInputElement).valueAsNumber });
  }

  protected flip(key: 'torch' | 'locked' | 'mirror'): void {
    this.camera.update({ [key]: !this.settings()[key] } as Partial<PhoneCameraSettings>);
  }
}
