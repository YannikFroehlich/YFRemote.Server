import { ChangeDetectionStrategy, Component, inject, input } from '@angular/core';
import { PAGE_RELOAD } from './device';
import { TranslationService } from './translation.service';

/** Hinweis mit Neuladen-Knopf: neue Version, oder ein nachgeladener Tab fehlt auf dem Server. */
@Component({
  selector: 'app-reload-hint',
  changeDetection: ChangeDetectionStrategy.Eager,
  template: `
    <div class="update-banner" role="status">
      <span>{{ i18n.t(message()) }}</span>
      <button class="primary-button" type="button" (click)="reload()">
        {{ i18n.t('app.reload') }}
      </button>
    </div>
  `,
})
export class ReloadHintComponent {
  protected readonly i18n = inject(TranslationService);
  protected readonly reload = inject(PAGE_RELOAD);
  readonly message = input('app.updateReady');
}
