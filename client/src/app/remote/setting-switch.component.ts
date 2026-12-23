import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';

/** Eine Schalter-Zeile der Einstellungen: Text und Hinweis links, Schalter rechts. */
@Component({
  selector: 'app-setting-switch',
  changeDetection: ChangeDetectionStrategy.Eager,
  template: `
    <button
      class="setting-row setting-row--switch"
      type="button"
      role="switch"
      [attr.aria-checked]="checked()"
      [disabled]="disabled()"
      (click)="toggled.emit()"
    >
      <span class="setting-row__text">
        {{ label() }}
        @if (hint(); as text) {
          <small>{{ text }}</small>
        }
      </span>
      <span class="switch-indicator" aria-hidden="true"></span>
    </button>
  `,
})
export class SettingSwitchComponent {
  readonly label = input.required<string>();
  readonly hint = input<string | null>(null);
  readonly checked = input.required<boolean>();
  readonly disabled = input(false);
  readonly toggled = output<void>();
}
