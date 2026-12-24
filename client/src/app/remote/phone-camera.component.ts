import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { PhoneCameraService } from './phone-camera.service';
import { SettingSwitchComponent } from './setting-switch.component';
import { TranslationService } from './translation.service';

/** Karte "Handy als Webcam" im Tab "PC". */
@Component({
  selector: 'app-phone-camera',
  imports: [SettingSwitchComponent],
  changeDetection: ChangeDetectionStrategy.Eager,
  template: `
    <section class="setting-group pc-section">
      <h3>{{ i18n.t('camera.title') }}</h3>
      <div class="setting-group__card">
        <app-setting-switch
          [label]="i18n.t('camera.toggle')"
          [hint]="hint()"
          [checked]="camera.state() !== 'off'"
          (toggled)="camera.toggle()"
        />
        @if (camera.state() === 'on') {
          <div class="phone-camera">
            @if (camera.stream(); as stream) {
              <video
                [srcObject]="stream"
                [muted]="true"
                autoplay
                playsinline
                [attr.aria-label]="i18n.t('camera.preview')"
              ></video>
            } @else if (camera.preview(); as preview) {
              <img
                [src]="preview.image"
                [style.transform]="'rotate(' + preview.turns * 90 + 'deg)'"
                [alt]="i18n.t('camera.preview')"
              />
            }
          </div>
          @if (camera.capabilities(); as capabilities) {
            @if (capabilities.maxZoom > 1) {
              <label class="setting-row setting-row--range">
                <span>{{ i18n.t('camera.zoom') }}</span>
                <output>{{ i18n.number(camera.zoom(), 1) }}×</output>
                <input
                  type="range"
                  min="1"
                  step="0.1"
                  [max]="capabilities.maxZoom"
                  [value]="camera.zoom()"
                  (input)="setZoom($event)"
                />
              </label>
            }
            @if (capabilities.torch) {
              <app-setting-switch
                [label]="i18n.t('camera.torch')"
                [checked]="camera.torch()"
                (toggled)="camera.toggleTorch()"
              />
            }
            <div class="setting-block">
              <button class="secondary-button" type="button" (click)="camera.switchCamera()">
                {{ i18n.t(capabilities.front ? 'camera.useBack' : 'camera.useFront') }}
              </button>
            </div>
          }
        }
      </div>
      @if (camera.errorKey(); as key) {
        <p class="settings-message" role="alert">{{ i18n.t(key) }}</p>
      }
    </section>
  `,
})
export class PhoneCameraComponent {
  protected readonly camera = inject(PhoneCameraService);
  protected readonly i18n = inject(TranslationService);
  protected readonly hint = computed(() =>
    this.i18n.t(
      this.camera.state() === 'on'
        ? 'camera.hint.on'
        : this.camera.state() === 'starting'
          ? 'camera.hint.starting'
          : 'camera.hint.off',
    ),
  );

  protected setZoom(event: Event): void {
    this.camera.setZoom((event.target as HTMLInputElement).valueAsNumber);
  }
}
