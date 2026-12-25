import { ChangeDetectionStrategy, Component, effect, inject, signal } from '@angular/core';
import { PcUpdate } from './remote.models';
import { RemoteService } from './remote.service';
import { TranslationService } from './translation.service';

/** Einstellungen → "Verbindung": YFRemote am PC vom Handy aus aktualisieren. */
@Component({
  selector: 'app-pc-update',
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './pc-update.component.html',
})
export class PcUpdateComponent {
  private readonly remote = inject(RemoteService);
  protected readonly i18n = inject(TranslationService);
  /** `undefined`: noch keine Antwort; `null`: dieser PC aktualisiert sich nicht selbst. */
  protected readonly update = signal<PcUpdate | null | undefined>(undefined);

  constructor() {
    // Auch nach dem Neustart des PCs: dann steht hier die neue Version.
    effect(() => {
      if (this.remote.status() === 'connected') {
        void this.remote.readUpdate().then((update) => this.update.set(update));
      }
    });
  }

  protected describe(update: PcUpdate): string {
    const key = update.installing
      ? 'installing'
      : update.available !== null
        ? update.needsPc
          ? 'needsPc'
          : 'available'
        : update.failed
          ? 'checkFailed'
          : 'current';
    return this.i18n.t(`pcUpdate.${key}`, {
      version: update.version,
      available: update.available ?? '',
    });
  }

  protected async install(update: PcUpdate): Promise<void> {
    this.update.set({ ...update, installing: true, failed: false });
    const result = await this.remote.installUpdate();
    // Ohne Antwort ist der PC schon beim Neustart; danach fragt der Effekt oben neu.
    if (result !== null) {
      this.update.set(result);
    }
  }
}
