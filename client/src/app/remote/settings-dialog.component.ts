import {
  Component,
  computed,
  inject,
  output,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { AutomationsComponent } from './automations.component';
import { ClipboardSyncService } from './clipboard-sync.service';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import { ButtonLayoutService } from './button-layout.service';
import { normalizeProfileView, PROFILE_VIEWS, ProfileView } from './button-layout-profiles';
import { FILE_SAVER } from './file-transfer.service';
import { LayoutSyncService } from './layout-sync.service';
import { PcUpdateComponent } from './pc-update.component';
import { REMOTE_ICON_PATHS } from './remote-icons';
import { ServerConfig } from './remote.models';
import { REMOTE_CAN_VIBRATE, RemoteService } from './remote.service';
import {
  hostValidator,
  isTrustworthyOrigin,
  isValidHost,
  MOUSE_SENSITIVITY_MAX,
  MOUSE_SENSITIVITY_MIN,
  MOUSE_SENSITIVITY_STEP,
  normalizeHost,
  parsePortValue,
  portValidator,
  SCROLL_SPEED_MAX,
  SCROLL_SPEED_MIN,
  SCROLL_SPEED_STEP,
  SERVER_LOCATION,
} from './server-config';
import { ReloadHintComponent } from './reload-hint.component';
import { SettingSwitchComponent } from './setting-switch.component';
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

type SettingsCategory =
  'connection' | 'controls' | 'tabs' | 'appearance' | 'layouts' | 'automations';

@Component({
  selector: 'app-settings-dialog',
  imports: [
    AutomationsComponent,
    PcUpdateComponent,
    ReactiveFormsModule,
    ReloadHintComponent,
    SettingSwitchComponent,
    ThemeEditorDialogComponent,
  ],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './settings-dialog.component.html',
})
export class SettingsDialogComponent {
  protected readonly remote = inject(RemoteService);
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
  protected readonly categories = computed<readonly { value: SettingsCategory; label: string }[]>(
    () => [
      { value: 'controls', label: 'settings.category.controls' },
      { value: 'tabs', label: 'settings.category.tabs' },
      { value: 'appearance', label: 'settings.category.appearance' },
      { value: 'layouts', label: 'settings.category.layouts' },
      // Der PC gibt sie wie die Layouts nur an Geraete mit Vollzugriff heraus.
      ...(this.layoutSync.supported()
        ? [{ value: 'automations' as const, label: 'settings.category.automations' }]
        : []),
      { value: 'connection', label: 'settings.category.connection' },
    ],
  );
  // Ohne Verbindung sucht man hier die Adresse, sonst fast immer etwas anderes.
  protected readonly addressOpen = this.remote.status() !== 'connected';
  protected readonly category = signal<SettingsCategory>(
    this.addressOpen ? 'connection' : 'controls',
  );
  protected readonly tabRows = computed(() => {
    const { order, hidden } = this.remote.viewTabs();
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
  });
  /** undefined: Editor zu; null: neuer Stil; sonst id des bearbeiteten Stils. */
  protected readonly editingThemeId = signal<string | null | undefined>(undefined);

  protected close(): void {
    this.closed.emit();
  }

  // Als Einziges nicht sofort uebernommen: eine andere Adresse laedt die Seite vom anderen PC neu.
  protected connect(): void {
    this.form.markAllAsTouched();
    const host = normalizeHost(this.form.controls.host.value);
    const port = parsePortValue(this.form.controls.port.value);

    if (
      this.form.valid &&
      isValidHost(host) &&
      port !== null &&
      this.remote.saveConfig({ host, port })
    ) {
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

  protected readonly themeModes: readonly ThemeMode[] = ['system', 'light', 'dark'];

  protected selectStyle(style: ThemeStyle): void {
    this.theme.activateCustomTheme(null);
    this.theme.saveStyle(style);
  }

  protected selectThemeMode(event: Event): void {
    this.theme.saveMode((event.target as HTMLSelectElement).value as ThemeMode);
  }

  protected selectLanguage(event: Event): void {
    this.i18n.setLanguage((event.target as HTMLSelectElement).value as Lang);
  }

  protected openThemeEditor(id: string | null): void {
    this.editingThemeId.set(id);
  }

  protected onThemeSaved(id: string): void {
    this.theme.activateCustomTheme(id);
  }

  protected onThemeEditorClosed(): void {
    this.editingThemeId.set(undefined);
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

  private async exportJson(content: string, fileName: string, successKey: string): Promise<void> {
    const saved = await this.saveFile(new Blob([content], { type: 'application/json' }), fileName);
    this.showOperationMessage(this.i18n.t(saved ? successKey : 'settings.msg.exportFailed'), saved);
  }

  protected selectCategory(category: SettingsCategory, scroll: HTMLElement): void {
    this.category.set(category);
    scroll.scrollTop = 0;
  }

  protected toggleTab(view: ProfileView): void {
    const { order, hidden } = this.remote.viewTabs();
    this.remote.saveViewTabs({
      order,
      hidden: hidden.includes(view) ? hidden.filter((entry) => entry !== view) : [...hidden, view],
    });
  }

  protected moveTab(index: number, offset: -1 | 1): void {
    const rows = this.tabRows();
    const from = rows[index]?.view;
    const to = rows[index + offset]?.view;
    if (from === undefined || to === undefined) {
      return;
    }

    // Tauschen statt verschieben: dazwischen koennen Tabs liegen, die dieser Server nicht hat.
    const { order, hidden } = this.remote.viewTabs();
    this.remote.saveViewTabs({
      order: order.map((view) => (view === from ? to : view === to ? from : view)),
      hidden,
    });
  }

  protected resetTabs(): void {
    this.remote.saveViewTabs(DEFAULT_VIEW_TAB_SETTINGS);
  }

  protected setMouseSpeed(event: Event): void {
    this.remote.saveMouseSensitivity((event.target as HTMLInputElement).valueAsNumber);
  }

  protected setScrollSpeed(event: Event): void {
    this.remote.saveScrollSettings(
      (event.target as HTMLInputElement).valueAsNumber,
      this.remote.invertScroll(),
    );
  }

  protected clipboardSyncHint(): string | null {
    const key = !this.clipboardSync.secureContextAvailable
      ? 'settings.clipboardSync.httpsHint'
      : !this.clipboardSync.browserAllowsAutoSync()
        ? 'settings.clipboardSync.browserUnsupported'
        : !this.clipboardSync.available()
          ? 'settings.clipboardSync.unsupported'
          : null;
    return key === null ? null : this.i18n.t(key);
  }

  protected layoutSyncHint(): string {
    return this.i18n.t(
      !this.layoutSync.supported()
        ? 'settings.profiles.sync.unsupported'
        : this.layoutSync.failed()
          ? 'settings.profiles.sync.failed'
          : 'settings.profiles.sync.hint',
    );
  }

  protected hasFieldError(fieldName: 'host' | 'port'): boolean {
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
