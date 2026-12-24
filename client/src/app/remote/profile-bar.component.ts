import {
  ChangeDetectionStrategy,
  Component,
  computed,
  inject,
  output,
  signal,
} from '@angular/core';
import { ButtonLayoutService } from './button-layout.service';
import { ANDROID_PROFILE_ID, MAX_PROFILE_NAME_LENGTH } from './button-layout-profiles';
import { TranslationService } from './translation.service';

/** Zeile ueber den Buttons im Tab "Remote": Profil wechseln und anlegen, ohne die Einstellungen. */
@Component({
  selector: 'app-profile-bar',
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './profile-bar.component.html',
})
export class ProfileBarComponent {
  protected readonly layout = inject(ButtonLayoutService);
  protected readonly i18n = inject(TranslationService);
  protected readonly maxNameLength = MAX_PROFILE_NAME_LENGTH;

  /** Neues Profil angelegt und aktiv; danach will man es einrichten. */
  readonly created = output<void>();

  protected readonly profiles = computed(() =>
    this.layout.profiles().filter((profile) => profile.id !== ANDROID_PROFILE_ID),
  );
  protected readonly creating = signal(false);
  protected readonly empty = signal(true);

  protected select(event: Event): void {
    this.layout.switchProfile((event.target as HTMLSelectElement).value);
  }

  protected create(event: Event, name: string): void {
    event.preventDefault();
    if (this.layout.createProfile(name, this.empty())) {
      this.creating.set(false);
      this.created.emit();
    }
  }
}
