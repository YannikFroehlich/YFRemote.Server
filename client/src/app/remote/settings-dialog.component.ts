import {
  Component,
  computed,
  inject,
  output,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { ClipboardSyncService } from './clipboard-sync.service';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ButtonLayoutService } from './button-layout.service';
import { normalizeProfileView, PROFILE_VIEWS, ProfileView } from './button-layout-profiles';
import { FILE_SAVER } from './file-transfer.service';
import { LayoutSyncService } from './layout-sync.service';
import { REMOTE_ICON_PATHS } from './remote-icons';
import { ServerConfig } from './remote.models';
import { REMOTE_CAN_VIBRATE, RemoteService } from './remote.service';
import {
  hostValidator,
  isValidHost,
  MOUSE_SENSITIVITY_MAX,
  MOUSE_SENSITIVITY_MIN,
  MOUSE_SENSITIVITY_STEP,
  mouseSensitivityValidator,
  normalizeHost,
  normalizeMouseSensitivity,
  normalizeScrollSpeed,
  parsePortValue,
  portValidator,
  SCROLL_SPEED_MAX,
  SCROLL_SPEED_MIN,
  SCROLL_SPEED_STEP,
  scrollSpeedValidator,
  isTrustworthyOrigin,
  SERVER_LOCATION,
} from './server-config';
import { IS_IOS } from './device';
import { CustomTheme, ThemeMode, ThemeStyle } from './theme';
import { ThemeEditorDialogComponent } from './theme-editor-dialog.component';
import { ThemeService } from './theme.service';
import { Lang } from './translation';
import { TranslationService } from './translation.service';
import {
  DEFAULT_VIEW_TAB_SETTINGS,
  isViewSupportedOnPlatform,
  VIEW_TAB_DETAILS,
  viewTabLabelKey,
} from './view-tabs';

const CUSTOM_STYLE_PREFIX = 'custom:';

type SettingsCategory = 'connection' | 'controls' | 'tabs' | 'appearance' | 'layouts';

@Component({
  selector: 'app-settings-dialog',
  imports: [ReactiveFormsModule, ThemeEditorDialogComponent],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './settings-dialog.component.html',
})
export class SettingsDialogComponent {
  private readonly remote = inject(RemoteService);
  protected readonly layout = inject(ButtonLayoutService);
  protected readonly theme = inject(ThemeService);
  protected readonly i18n = inject(TranslationService);
  protected readonly clipboardSync = inject(ClipboardSyncService);
  protected readonly layoutSync = inject(LayoutSyncService);
  protected readonly canVibrate = inject(REMOTE_CAN_VIBRATE);
  private readonly location = inject(SERVER_LOCATION);
  private readonly isIos = inject(IS_IOS);
  // Nur iPhone/iPad ueber http:// an einem PC: dort fehlt ohne HTTPS am meisten, und iOS verlangt
  // fuers Zertifikat mehrere Schritte in den Einstellungen.
  protected readonly httpsGuide = computed(
    () =>
      this.isIos &&
      !isTrustworthyOrigin(this.location) &&
      (this.remote.serverPlatform() === 'windows' || this.remote.serverPlatform() === 'linux'),
  );
  protected readonly httpsUrl = computed(() => {
    const port = this.remote.httpsPort();
    return port === null ? null : `https://${this.location.hostname}:${port}/`;
  });
  protected readonly pcNotificationsSupported = this.remote.pcNotificationsSupported;
  protected readonly autoProfile = this.remote.autoProfile;
  protected readonly autoProfileSupported = this.remote.autoProfileSupported;
  protected readonly foregroundApp = this.remote.foregroundApp;
  private readonly activeProfile = computed(() =>
    this.layout.profiles().find((profile) => profile.id === this.layout.activeProfileId()),
  );
  protected readonly activeProfileApps = computed(
    () => this.activeProfile()?.apps?.join(', ') ?? '',
  );
  protected readonly activeProfileView = computed(() => this.activeProfile()?.view ?? '');
  protected readonly profileViews: readonly { value: ProfileView; label: string }[] =
    PROFILE_VIEWS.map((value) => ({ value, label: VIEW_TAB_DETAILS[value].label }));
  /** label sind Keys ins Uebersetzungs-Dictionary. */
  protected readonly categories: readonly { value: SettingsCategory; label: string }[] = [
    { value: 'connection', label: 'settings.category.connection' },
    { value: 'controls', label: 'settings.category.controls' },
    { value: 'tabs', label: 'settings.category.tabs' },
    { value: 'appearance', label: 'settings.category.appearance' },
    { value: 'layouts', label: 'settings.category.layouts' },
  ];
  protected readonly category = signal<SettingsCategory>('connection');
  // Wie die anderen Schalter erst mit "Speichern" uebernommen.
  protected readonly tabDraft = signal(this.remote.viewTabs());
  protected readonly tabsHintKey = computed(() =>
    this.remote.serverPlatform() === 'android' ? 'settings.tabs.hint.android' : 'settings.tabs.hint',
  );
  protected readonly tabRows = computed(() => {
    const { order, hidden } = this.tabDraft();
    const platform = this.remote.serverPlatform();
    return order
      .filter((view) => isViewSupportedOnPlatform(view, platform))
      .map((view) => ({
        view,
        ...VIEW_TAB_DETAILS[view],
        label: viewTabLabelKey(view, platform),
        visible: !hidden.includes(view),
        available: this.remote.viewAvailable(view),
      }));
  });
  // Ueber die App-Bruecke, wo es eine gibt: im WebView der Android-App tut ein blob:-Link nichts.
  private readonly saveFile = inject(FILE_SAVER);
  protected readonly iconPaths = REMOTE_ICON_PATHS;

  readonly closed = output<void>();

  protected readonly status = this.remote.status;
  protected readonly lastError = this.remote.lastError;
  protected readonly serverProfiles = this.remote.serverProfiles;
  protected readonly mouseSensitivityMin = MOUSE_SENSITIVITY_MIN;
  protected readonly mouseSensitivityMax = MOUSE_SENSITIVITY_MAX;
  protected readonly mouseSensitivityStep = MOUSE_SENSITIVITY_STEP;
  protected readonly scrollSpeedMin = SCROLL_SPEED_MIN;
  protected readonly scrollSpeedMax = SCROLL_SPEED_MAX;
  protected readonly scrollSpeedStep = SCROLL_SPEED_STEP;
  protected readonly profileName = new FormControl('', {
    nonNullable: true,
    validators: [Validators.required, Validators.maxLength(40)],
  });
  protected readonly profileDeletePending = signal(false);
  protected readonly unpairPending = signal(false);
  protected readonly unpairing = signal(false);
  protected readonly operationMessage = signal<string | null>(null);
  protected readonly operationSucceeded = signal(false);
  protected readonly form = new FormGroup({
    host: new FormControl(this.remote.config().host, {
      nonNullable: true,
      validators: [Validators.required, hostValidator],
    }),
    port: new FormControl(this.remote.config().port, {
      nonNullable: true,
      validators: [Validators.required, portValidator],
    }),
    mouseSensitivity: new FormControl(this.remote.mouseSensitivity(), {
      nonNullable: true,
      validators: [Validators.required, mouseSensitivityValidator],
    }),
    scrollSpeed: new FormControl(this.remote.scrollSpeed(), {
      nonNullable: true,
      validators: [Validators.required, scrollSpeedValidator],
    }),
    invertScroll: new FormControl(this.remote.invertScroll(), { nonNullable: true }),
    pointerAcceleration: new FormControl(this.remote.pointerAcceleration(), { nonNullable: true }),
    haptics: new FormControl(this.remote.haptics(), { nonNullable: true }),
    clipboardSync: new FormControl(this.remote.clipboardSync(), { nonNullable: true }),
    pcNotifications: new FormControl(this.remote.pcNotifications(), { nonNullable: true }),
    language: new FormControl<Lang>(this.i18n.language(), { nonNullable: true }),
    themeMode: new FormControl<ThemeMode>(this.theme.mode(), { nonNullable: true }),
    animations: new FormControl(this.theme.animations(), { nonNullable: true }),
    /** Eingebauter Stil oder `custom:<id>` für einen eigenen. */
    themeStyle: new FormControl<string>(this.initialStyleSelection(), { nonNullable: true }),
  });
  private readonly selectedStyle = toSignal(this.form.controls.themeStyle.valueChanges, {
    initialValue: this.form.controls.themeStyle.value,
  });
  /** undefined: Editor zu; null: neuer Stil; sonst id des bearbeiteten Stils. */
  protected readonly editingThemeId = signal<string | null | undefined>(undefined);
  protected readonly customStylePrefix = CUSTOM_STYLE_PREFIX;

  protected close(): void {
    this.closed.emit();
  }

  protected save(): void {
    this.form.markAllAsTouched();

    const host = normalizeHost(this.form.controls.host.value);
    const port = parsePortValue(this.form.controls.port.value);
    const mouseSensitivity = normalizeMouseSensitivity(
      Number(this.form.controls.mouseSensitivity.value),
    );
    const scrollSpeed = normalizeScrollSpeed(Number(this.form.controls.scrollSpeed.value));

    if (
      this.form.invalid ||
      !isValidHost(host) ||
      port === null ||
      mouseSensitivity === null ||
      scrollSpeed === null
    ) {
      return;
    }

    this.remote.savePointerAcceleration(this.form.controls.pointerAcceleration.value);
    this.remote.saveHaptics(this.form.controls.haptics.value);
    if (this.form.controls.clipboardSync.value !== this.remote.clipboardSync()) {
      this.remote.saveClipboardSync(this.form.controls.clipboardSync.value);
    }
    if (this.form.controls.pcNotifications.value !== this.remote.pcNotifications()) {
      this.remote.savePcNotifications(this.form.controls.pcNotifications.value);
    }
    this.i18n.setLanguage(this.form.controls.language.value);
    this.saveTheme();
    this.theme.saveAnimations(this.form.controls.animations.value);
    this.remote.saveViewTabs(this.tabDraft());

    // saveConfig zuletzt: bei geändertem Host/Port navigiert es die Seite weg.
    const configSaved =
      this.remote.saveMouseSensitivity(mouseSensitivity) &&
      this.remote.saveScrollSettings(scrollSpeed, this.form.controls.invertScroll.value) &&
      this.remote.saveConfig({ host, port });

    if (configSaved) {
      this.closed.emit();
    }
  }

  /** name/hint sind Keys ins Uebersetzungs-Dictionary, keine Anzeigetexte. */
  protected readonly themeStyles: readonly { value: ThemeStyle; name: string; hint: string }[] = [
    { value: 'standard', name: 'Standard', hint: 'settings.style.standard.hint' },
    {
      value: 'futuristic',
      name: 'settings.style.futuristic.name',
      hint: 'settings.style.futuristic.hint',
    },
    {
      value: 'minimal',
      name: 'settings.style.minimal.name',
      hint: 'settings.style.minimal.hint',
    },
  ];

  protected customStyleSelected(): boolean {
    return this.selectedStyle().startsWith(CUSTOM_STYLE_PREFIX);
  }

  protected openThemeEditor(id: string | null): void {
    this.editingThemeId.set(id);
  }

  protected onThemeSaved(id: string): void {
    this.form.controls.themeStyle.setValue(CUSTOM_STYLE_PREFIX + id);
  }

  protected onThemeEditorClosed(): void {
    this.editingThemeId.set(undefined);
    // Ein gelöschter Stil darf nicht ausgewählt bleiben.
    const selected = this.form.controls.themeStyle.value;
    const exists = this.theme
      .customThemes()
      .some((theme) => CUSTOM_STYLE_PREFIX + theme.id === selected);
    if (selected.startsWith(CUSTOM_STYLE_PREFIX) && !exists) {
      this.form.controls.themeStyle.setValue(this.theme.style());
    }
  }

  protected customThemePreview(theme: CustomTheme): string {
    const v = theme.values;
    return `linear-gradient(135deg, ${v.accent} 0 30%, ${v.raised} 30% 65%, ${v.background} 65%)`;
  }

  protected exportCustomThemes(): Promise<void> {
    return this.exportJson(
      this.theme.exportCustomThemes(),
      'yfremote-stile.json',
      'settings.msg.stylesExported',
    );
  }

  protected async importCustomThemes(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (file === undefined) {
      return;
    }
    if (file.size > 1_000_000) {
      this.showOperationMessage(this.i18n.t('settings.msg.importTooLarge'));
      return;
    }
    try {
      const added = this.theme.importCustomThemes(await file.text());
      if (added === null) {
        this.showOperationMessage(this.i18n.t('settings.msg.noValidStyles'));
      } else {
        this.showOperationMessage(
          this.i18n.t('settings.msg.stylesImported', { count: added }),
          added > 0,
        );
      }
    } catch {
      this.showOperationMessage(this.i18n.t('settings.msg.importUnreadable'));
    }
  }

  private initialStyleSelection(): string {
    const custom = this.theme.activeCustomTheme();
    return custom === null ? this.theme.style() : CUSTOM_STYLE_PREFIX + custom.id;
  }

  private saveTheme(): void {
    const selected = this.form.controls.themeStyle.value;
    this.theme.saveMode(this.form.controls.themeMode.value);
    if (selected.startsWith(CUSTOM_STYLE_PREFIX)) {
      this.theme.activateCustomTheme(selected.slice(CUSTOM_STYLE_PREFIX.length));
    } else {
      this.theme.saveStyle(selected as ThemeStyle);
      this.theme.activateCustomTheme(null);
    }
  }

  private async exportJson(content: string, fileName: string, successKey: string): Promise<void> {
    const saved = await this.saveFile(new Blob([content], { type: 'application/json' }), fileName);
    this.showOperationMessage(this.i18n.t(saved ? successKey : 'settings.msg.exportFailed'), saved);
  }

  protected selectCategory(category: SettingsCategory, scroll: HTMLElement): void {
    this.category.set(category);
    scroll.scrollTop = 0;
  }

  protected toggleTab(view: ProfileView): void {
    this.tabDraft.update(({ order, hidden }) => ({
      order,
      hidden: hidden.includes(view) ? hidden.filter((entry) => entry !== view) : [...hidden, view],
    }));
  }

  protected moveTab(index: number, offset: -1 | 1): void {
    const rows = this.tabRows();
    const fromView = rows[index]?.view;
    const toView = rows[index + offset]?.view;
    if (fromView === undefined || toView === undefined) {
      return;
    }
    this.tabDraft.update(({ order, hidden }) => {
      const fromIndex = order.indexOf(fromView);
      const toIndex = order.indexOf(toView);
      if (fromIndex === -1 || toIndex === -1) {
        return { order, hidden };
      }
      const moved = [...order];
      [moved[fromIndex], moved[toIndex]] = [moved[toIndex], moved[fromIndex]];
      return { order: moved, hidden };
    });
  }

  protected resetTabs(): void {
    this.tabDraft.set(DEFAULT_VIEW_TAB_SETTINGS);
  }

  protected toggleSetting(
    name:
      | 'pointerAcceleration'
      | 'invertScroll'
      | 'haptics'
      | 'clipboardSync'
      | 'pcNotifications'
      | 'animations',
  ): void {
    const control = this.form.controls[name];
    control.setValue(!control.value);
    control.markAsDirty();
  }

  protected sensitivityLabel(): string {
    return this.i18n.number(Number(this.form.controls.mouseSensitivity.value), 2);
  }

  protected scrollSpeedLabel(): string {
    return this.i18n.number(Number(this.form.controls.scrollSpeed.value), 2);
  }

  protected hasFieldError(
    fieldName: 'host' | 'port' | 'mouseSensitivity' | 'scrollSpeed',
  ): boolean {
    const control = this.form.controls[fieldName];
    return control.invalid && (control.dirty || control.touched);
  }

  protected selectServerProfile(profile: ServerConfig): void {
    this.form.controls.host.setValue(profile.host);
    this.form.controls.port.setValue(profile.port);
    this.form.controls.host.markAsDirty();
    this.form.controls.port.markAsDirty();
  }

  protected removeServerProfile(profile: ServerConfig): void {
    this.remote.removeServerProfile(profile);
  }

  // Wie das Profil selbst sofort gespeichert, nicht erst mit "Speichern".
  protected toggleAutoProfile(): void {
    this.remote.saveAutoProfile(!this.autoProfile());
  }

  protected saveProfileApps(event: Event): void {
    const value = (event.target as HTMLInputElement).value;
    this.layout.setProfileApps(this.layout.activeProfileId(), value.split(','));
  }

  protected saveProfileView(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    this.layout.setProfileView(this.layout.activeProfileId(), normalizeProfileView(value));
  }

  protected addForegroundApp(app: string): void {
    const id = this.layout.activeProfileId();
    const apps = this.layout.profiles().find((profile) => profile.id === id)?.apps ?? [];
    this.layout.setProfileApps(id, [...apps, app]);
  }

  protected selectProfile(event: Event): void {
    const id = (event.target as HTMLSelectElement).value;
    this.profileDeletePending.set(false);

    if (this.layout.switchProfile(id)) {
      this.showOperationMessage(this.i18n.t('settings.msg.profileLoaded'), true);
    } else {
      this.showOperationMessage(
        this.layout.profileError() ?? this.i18n.t('settings.msg.profileLoadFailed'),
      );
    }
  }

  protected createProfile(): void {
    this.profileName.markAsTouched();
    if (this.profileName.invalid) {
      return;
    }

    if (this.layout.createProfile(this.profileName.value)) {
      this.profileName.setValue('');
      this.profileName.markAsUntouched();
      this.showOperationMessage(this.i18n.t('settings.msg.profileCreated'), true);
    } else {
      this.showOperationMessage(
        this.layout.profileError() ?? this.i18n.t('settings.msg.profileCreateFailed'),
      );
    }
  }

  protected requestProfileDeletion(): void {
    this.profileDeletePending.set(true);
  }

  protected cancelProfileDeletion(): void {
    this.profileDeletePending.set(false);
  }

  protected confirmProfileDeletion(): void {
    const deleted = this.layout.deleteProfile(this.layout.activeProfileId());
    this.profileDeletePending.set(false);
    this.showOperationMessage(
      deleted
        ? this.i18n.t('settings.msg.profileDeleted')
        : (this.layout.profileError() ?? this.i18n.t('settings.msg.profileDeleteFailed')),
      deleted,
    );
  }

  protected exportProfiles(): Promise<void> {
    return this.exportJson(
      this.layout.exportProfiles(),
      'yfremote-layout-profile.json',
      'settings.msg.profilesExported',
    );
  }

  protected async importProfiles(event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';

    if (file === undefined) {
      return;
    }
    if (file.size > 1_000_000) {
      this.showOperationMessage(this.i18n.t('settings.msg.importTooLarge'));
      return;
    }

    try {
      const imported = this.layout.importProfiles(await file.text());
      this.profileDeletePending.set(false);
      this.showOperationMessage(
        imported
          ? this.i18n.t('settings.msg.profilesImported')
          : (this.layout.profileError() ?? this.i18n.t('settings.msg.importFailed')),
        imported,
      );
    } catch {
      this.showOperationMessage(this.i18n.t('settings.msg.importUnreadable'));
    }
  }

  protected requestUnpair(): void {
    this.unpairPending.set(true);
  }

  protected cancelUnpair(): void {
    this.unpairPending.set(false);
  }

  protected async confirmUnpair(): Promise<void> {
    this.unpairing.set(true);
    const unpaired = await this.remote.unpair();
    this.unpairing.set(false);

    if (!unpaired) {
      this.unpairPending.set(false);
      this.showOperationMessage(this.lastError() ?? this.i18n.t('settings.msg.unpairFailed'));
    }
  }

  private showOperationMessage(message: string, succeeded = false): void {
    this.operationSucceeded.set(succeeded);
    this.operationMessage.set(message);
  }
}
