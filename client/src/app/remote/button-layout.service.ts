import { computed, inject, Injectable, InjectionToken, signal } from '@angular/core';
import {
  ANDROID_BUTTON_LAYOUT,
  BUTTON_LAYOUT_STORAGE_KEY,
  ButtonLayout,
  ButtonPlacement,
  CUSTOM_BUTTON_ID_PREFIX,
  CustomButtonDefinition,
  DEFAULT_BUTTON_LAYOUT,
  LAYOUT_MIN_ROWS,
  MAX_CUSTOM_BUTTONS,
  PlacedButton,
  customButtonToConfig,
  defaultSpanFor,
  findFreeSlot,
  isCustomButtonId,
  normalizeButtonColor,
  normalizeCustomButtonDefinition,
  parseStoredButtonLayout,
  resolveButtonLayout,
  roundPlacementForStorage,
  snapPlacement,
} from './button-layout';
import {
  ANDROID_PROFILE_ID,
  BUTTON_LAYOUT_PROFILES_STORAGE_KEY,
  ButtonLayoutProfile,
  LayoutProfileState,
  ProfileView,
  withProfileExtras,
  countOwnProfiles,
  MAX_LAYOUT_PROFILES,
  findProfileForApp,
  importProfileState,
  normalizeProfileApps,
  normalizeProfileName,
  parseStoredProfileState,
  serializeProfileState,
} from './button-layout-profiles';
import {
  ANDROID_BUILT_IN_BUTTONS,
  ANDROID_DEFAULT_PLACEMENTS,
  BUILT_IN_BUTTONS,
  DEFAULT_HIDDEN_BUILT_IN_IDS,
  DEFAULT_PLACEMENTS,
} from './remote-actions';
import { MacroStep, RemoteButtonConfig, RemoteIcon, ServerPlatform } from './remote.models';
import { REMOTE_STORAGE } from './remote.service';
import { TranslationService } from './translation.service';

export const BUTTON_ID_FACTORY = new InjectionToken<() => string>('BUTTON_ID_FACTORY', {
  providedIn: 'root',
  factory: () => () =>
    `${CUSTOM_BUTTON_ID_PREFIX}${Date.now().toString(36)}${Math.random().toString(36).slice(2, 8)}`,
});

export const PROFILE_ID_FACTORY = new InjectionToken<() => string>('PROFILE_ID_FACTORY', {
  providedIn: 'root',
  factory: () => () =>
    `profile:${Date.now().toString(36)}${Math.random().toString(36).slice(2, 8)}`,
});

export interface CustomButtonDraft {
  readonly label: string;
  readonly icon: RemoteIcon | null;
  readonly steps: readonly MacroStep[];
  readonly hold?: boolean;
  readonly color?: string | null;
}

/** Eingebaute Buttons sind nur ausgeblendet und lassen sich beim Bearbeiten zurueckholen. */
const EMPTY_BUTTON_LAYOUT: ButtonLayout = {
  ...DEFAULT_BUTTON_LAYOUT,
  placements: [],
  hiddenBuiltInIds: BUILT_IN_BUTTONS.map((button) => button.id),
};

const DEFAULT_CUSTOM_SPAN = { colSpan: 3, rowSpan: 2 } as const;

@Injectable({
  providedIn: 'root',
})
export class ButtonLayoutService {
  private readonly storage = inject(REMOTE_STORAGE);
  private readonly nextId = inject(BUTTON_ID_FACTORY);
  private readonly nextProfileId = inject(PROFILE_ID_FACTORY);
  private readonly i18n = inject(TranslationService);

  private readonly initialProfileState = this.loadProfileState();
  private readonly profilesSignal = signal(this.initialProfileState.profiles);
  private readonly activeProfileIdSignal = signal(this.initialProfileState.activeProfileId);
  private readonly layoutSignal = signal<ButtonLayout>(
    this.getActiveLayout(this.initialProfileState),
  );
  private readonly profileErrorSignal = signal<string | null>(null);

  // Welche eingebauten Buttons gelten, haengt am aktiven Profil, nicht an der laufenden
  // Verbindung: sonst wuerfe der naechste commit() im Android-Profil ohne Verbindung dessen
  // Home-/Uebersicht-Buttons als "unbekannte Id" weg.
  private readonly builtIns = computed<readonly RemoteButtonConfig[]>(() =>
    this.activeProfileIdSignal() === ANDROID_PROFILE_ID
      ? ANDROID_BUILT_IN_BUTTONS
      : BUILT_IN_BUTTONS,
  );
  private readonly defaultPlacements = computed<readonly ButtonPlacement[]>(() =>
    this.activeProfileIdSignal() === ANDROID_PROFILE_ID
      ? ANDROID_DEFAULT_PLACEMENTS
      : DEFAULT_PLACEMENTS,
  );

  /** Profil, das vor dem Wechsel ins Android-Profil aktiv war - nur fuer diese Sitzung. */
  private profileBeforeAndroid: string | null = null;
  /** Profil, das vor dem ersten automatischen Wechsel aktiv war; dahin geht es zurueck, sobald
   *  vorne kein zugeordnetes Programm mehr ist. */
  private profileBeforeAuto: string | null = null;

  readonly layout = this.layoutSignal.asReadonly();
  readonly snapToGrid = computed(() => this.layoutSignal().snapToGrid);
  readonly profiles = this.profilesSignal.asReadonly();
  readonly ownProfileCount = computed(() => countOwnProfiles(this.profilesSignal()));
  readonly activeProfileId = this.activeProfileIdSignal.asReadonly();
  readonly profileError = this.profileErrorSignal.asReadonly();
  readonly builtInButtons = this.builtIns;

  /** Eigene Buttons und Makros fuer Sprachbefehle: aktives Profil zuerst, danach uebrige Profile
   *  derselben Plattform (PC vs. Android). */
  readonly allCustomButtons = computed<readonly CustomButtonDefinition[]>(() => {
    const activeId = this.activeProfileIdSignal();
    const activeIsAndroid = activeId === ANDROID_PROFILE_ID;
    const result: CustomButtonDefinition[] = [...this.layoutSignal().customButtons];

    for (const profile of this.profilesSignal()) {
      if (profile.id === activeId || (profile.id === ANDROID_PROFILE_ID) !== activeIsAndroid) {
        continue;
      }
      result.push(...profile.layout.customButtons);
    }

    return result;
  });

  private readonly buttonsById = computed<ReadonlyMap<string, RemoteButtonConfig>>(() => {
    const map = new Map<string, RemoteButtonConfig>(
      this.builtIns().map((button) => [button.id, button]),
    );

    for (const custom of this.layoutSignal().customButtons) {
      map.set(custom.id, customButtonToConfig(custom));
    }

    return map;
  });

  /** Liefert einen Button (eingebaut oder eigen) unabhängig von seiner Herkunft. */
  getButton(id: string): RemoteButtonConfig | undefined {
    return this.buttonsById().get(id);
  }

  /** Eigene Hintergrundfarbe eines Buttons, oder `null` beim Theme-Standard. */
  getButtonColor(id: string): string | null {
    return this.layoutSignal().placements.find((placement) => placement.id === id)?.color ?? null;
  }

  /** Sortiert nach (row, col), damit DOM-Reihenfolge = Lesereihenfolge = Tab-Reihenfolge. */
  readonly visibleButtons = computed<readonly PlacedButton[]>(() => {
    const buttons = this.buttonsById();

    return [...this.layoutSignal().placements]
      .sort((a, b) => a.row - b.row || a.col - b.col)
      .flatMap((placement) => {
        const button = buttons.get(placement.id);
        return button === undefined
          ? []
          : [{ placement, button, isCustom: isCustomButtonId(placement.id) }];
      });
  });

  readonly hiddenButtons = computed<readonly RemoteButtonConfig[]>(() => {
    const buttons = this.buttonsById();

    return this.layoutSignal()
      .hiddenBuiltInIds.map((id) => buttons.get(id))
      .filter((button): button is RemoteButtonConfig => button !== undefined);
  });

  readonly visibleRows = computed(() => computeVisibleRows(this.layoutSignal().placements));

  /** Legt ein Profil an und wechselt dorthin: eine Kopie des aktiven oder (`empty`) ganz ohne Buttons. */
  createProfile(rawName: string, empty = false): boolean {
    this.profileErrorSignal.set(null);
    const name = normalizeProfileName(rawName);
    const profiles = this.profilesSignal();

    if (name === null) {
      this.profileErrorSignal.set(this.i18n.t('buttonLayoutService.error.invalidName'));
      return false;
    }
    if (
      profiles.some(
        (profile) => profile.name.localeCompare(name, 'de-DE', { sensitivity: 'base' }) === 0,
      )
    ) {
      this.profileErrorSignal.set(this.i18n.t('buttonLayoutService.error.duplicateName'));
      return false;
    }
    if (countOwnProfiles(profiles) >= MAX_LAYOUT_PROFILES) {
      this.profileErrorSignal.set(
        this.i18n.t('buttonLayoutService.error.tooManyProfiles', { max: MAX_LAYOUT_PROFILES }),
      );
      return false;
    }

    const id = this.createUniqueProfileId();
    const layout = empty ? EMPTY_BUTTON_LAYOUT : this.layoutSignal();
    this.profilesSignal.set([...profiles, { id, name, layout }]);
    this.activeProfileIdSignal.set(id);
    this.layoutSignal.set(layout);
    this.persistProfileState();
    return true;
  }

  /** Wechselt zum Profil, dem `app` zugeordnet ist, und ohne Treffer zurueck zum Profil von vor dem
   *  ersten Wechsel. Gibt das passende Profil zurueck (fuer dessen Tab). Im Android-Profil passiert
   *  nichts. */
  applyForegroundApp(app: string | null): ButtonLayoutProfile | undefined {
    if (this.activeProfileIdSignal() === ANDROID_PROFILE_ID) {
      return undefined;
    }

    const target = findProfileForApp(this.profilesSignal(), app);
    if (target !== undefined) {
      if (target.id !== this.activeProfileIdSignal()) {
        const before = this.profileBeforeAuto ?? this.activeProfileIdSignal();
        this.switchProfile(target.id);
        this.profileBeforeAuto = before;
      }
      return target;
    }

    const before = this.profileBeforeAuto;
    if (before !== null) {
      this.profileBeforeAuto = null;
      if (this.profilesSignal().some((profile) => profile.id === before)) {
        this.switchProfile(before);
      }
    }
    return undefined;
  }

  setProfileApps(id: string, apps: readonly string[]): void {
    const normalized = normalizeProfileApps(apps);
    this.updateProfile(id, (profile) => withProfileExtras(profile, normalized, profile.view));
  }

  setProfileView(id: string, view: ProfileView | null): void {
    this.updateProfile(id, (profile) => withProfileExtras(profile, profile.apps, view));
  }

  private updateProfile(
    id: string,
    change: (profile: ButtonLayoutProfile) => ButtonLayoutProfile,
  ): void {
    this.profilesSignal.update((profiles) =>
      profiles.map((profile) => (profile.id === id ? change(profile) : profile)),
    );
    this.persistProfileState();
  }

  switchProfile(id: string): boolean {
    // Ein Wechsel von Hand gilt: danach geht der automatische nicht mehr dorthin zurueck.
    this.profileBeforeAuto = null;
    this.profileErrorSignal.set(null);
    const profile = this.profilesSignal().find((candidate) => candidate.id === id);
    if (profile === undefined) {
      this.profileErrorSignal.set(this.i18n.t('buttonLayoutService.error.profileNotFound'));
      return false;
    }

    this.activeProfileIdSignal.set(profile.id);
    this.layoutSignal.set(profile.layout);
    this.persistProfileState();
    return true;
  }

  /** Schaltet das Layout auf die Plattform der Gegenstelle um: ein Android-Server bekommt ein
   *  eigenes Profil (Home/Uebersicht/Sperren statt Browser-Tabs, Vollbild und Herunterfahren),
   *  ein PC das zuletzt genutzte. `null` (Plattform unbekannt) laesst alles, wie es ist. */
  applyServerPlatform(platform: ServerPlatform | null): void {
    if (platform === null) {
      return;
    }

    if (platform === 'android') {
      if (this.activeProfileIdSignal() === ANDROID_PROFILE_ID) {
        return;
      }

      this.profileBeforeAndroid = this.activeProfileIdSignal();

      if (!this.profilesSignal().some((profile) => profile.id === ANDROID_PROFILE_ID)) {
        this.profilesSignal.update((profiles) => [
          ...profiles,
          { id: ANDROID_PROFILE_ID, name: 'Android', layout: ANDROID_BUTTON_LAYOUT },
        ]);
      }

      this.switchProfile(ANDROID_PROFILE_ID);
      return;
    }

    if (this.activeProfileIdSignal() !== ANDROID_PROFILE_ID) {
      return;
    }

    // Nach einem Neuladen ist das vorherige Profil unbekannt - dann irgendein Nicht-Android-Profil,
    // damit der Remote-Tab nicht mit Android-Buttons an einem PC haengen bleibt.
    const profiles = this.profilesSignal();
    const target =
      profiles.find((profile) => profile.id === this.profileBeforeAndroid) ??
      profiles.find((profile) => profile.id !== ANDROID_PROFILE_ID);

    if (target !== undefined) {
      this.switchProfile(target.id);
    }
  }

  deleteProfile(id: string): boolean {
    this.profileErrorSignal.set(null);
    const profiles = this.profilesSignal();
    if (profiles.length <= 1) {
      this.profileErrorSignal.set(this.i18n.t('buttonLayoutService.error.lastProfile'));
      return false;
    }
    if (!profiles.some((profile) => profile.id === id)) {
      this.profileErrorSignal.set(this.i18n.t('buttonLayoutService.error.profileNotFound'));
      return false;
    }

    const remainingProfiles = profiles.filter((profile) => profile.id !== id);
    const activeProfile =
      id === this.activeProfileIdSignal()
        ? remainingProfiles[0]
        : (remainingProfiles.find((profile) => profile.id === this.activeProfileIdSignal()) ??
          remainingProfiles[0]);

    this.profilesSignal.set(remainingProfiles);
    this.activeProfileIdSignal.set(activeProfile.id);
    this.layoutSignal.set(activeProfile.layout);
    this.persistProfileState();
    return true;
  }

  exportProfiles(): string {
    return serializeProfileState({
      activeProfileId: this.activeProfileIdSignal(),
      profiles: this.profilesSignal(),
    });
  }

  importProfiles(rawValue: string): boolean {
    this.profileErrorSignal.set(null);
    const imported = importProfileState(rawValue);
    if (imported === null) {
      this.profileErrorSignal.set(this.i18n.t('buttonLayoutService.error.invalidImport'));
      return false;
    }

    this.profilesSignal.set(imported.profiles);
    this.activeProfileIdSignal.set(imported.activeProfileId);
    this.layoutSignal.set(this.getActiveLayout(imported));
    this.persistProfileState();
    return true;
  }

  /** Uebernimmt die Profile vom PC; das aktive bleibt, solange es noch dabei ist. */
  replaceProfiles(profiles: readonly ButtonLayoutProfile[]): void {
    const active =
      profiles.find((profile) => profile.id === this.activeProfileIdSignal()) ?? profiles[0];
    this.profilesSignal.set(profiles);
    this.activeProfileIdSignal.set(active.id);
    this.layoutSignal.set(active.layout);
    this.persistProfileState();
  }

  setSnapToGrid(enabled: boolean): void {
    this.commit({ ...this.layoutSignal(), snapToGrid: enabled });
  }

  movePlacement(id: string, col: number, row: number): void {
    const current = this.layoutSignal();
    const existing = current.placements.find((placement) => placement.id === id);

    if (existing === undefined) {
      return;
    }

    const candidate: ButtonPlacement = { ...existing, col, row };
    const next = current.snapToGrid
      ? snapPlacement(candidate)
      : roundPlacementForStorage(candidate);

    this.commit({
      ...current,
      placements: current.placements.map((placement) => (placement.id === id ? next : placement)),
    });
  }

  /** Setzt die Hintergrundfarbe eines beliebigen Buttons (eingebaut oder eigen); `null` löscht
   *  sie wieder auf den Theme-Standard. Für eigene Buttons deckt `updateCustomButton` das schon
   *  mit ab - diese Methode ist der einzige Weg für eingebaute, die keine eigene Definition haben. */
  setButtonColor(id: string, color: string | null): boolean {
    const current = this.layoutSignal();

    if (!current.placements.some((placement) => placement.id === id)) {
      return false;
    }

    const normalizedColor = normalizeColorOrNull(color);

    this.commit({
      ...current,
      placements: current.placements.map((placement) =>
        placement.id === id ? { ...placement, color: normalizedColor ?? undefined } : placement,
      ),
    });

    return true;
  }

  hideButton(id: string): void {
    const current = this.layoutSignal();

    this.commit({
      ...current,
      placements: current.placements.filter((placement) => placement.id !== id),
      hiddenBuiltInIds: current.hiddenBuiltInIds.includes(id)
        ? current.hiddenBuiltInIds
        : [...current.hiddenBuiltInIds, id],
    });
  }

  restoreButton(id: string): void {
    const current = this.layoutSignal();

    if (
      !current.hiddenBuiltInIds.includes(id) ||
      current.placements.some((placement) => placement.id === id)
    ) {
      return;
    }

    const defaultSpan = defaultSpanFor(id, this.defaultPlacements());
    const colSpan = defaultSpan?.colSpan ?? DEFAULT_CUSTOM_SPAN.colSpan;
    const rowSpan = defaultSpan?.rowSpan ?? DEFAULT_CUSTOM_SPAN.rowSpan;
    const slot = findFreeSlot(current.placements, colSpan, rowSpan);

    this.commit({
      ...current,
      placements: [...current.placements, { id, col: slot.col, row: slot.row, colSpan, rowSpan }],
      hiddenBuiltInIds: current.hiddenBuiltInIds.filter((hiddenId) => hiddenId !== id),
    });
  }

  addCustomButton(draft: CustomButtonDraft): boolean {
    const current = this.layoutSignal();

    if (current.customButtons.length >= MAX_CUSTOM_BUTTONS) {
      return false;
    }

    const definition = normalizeCustomButtonDefinition({
      id: this.nextId(),
      label: draft.label,
      icon: draft.icon,
      steps: draft.steps,
      hold: draft.hold,
    });

    if (definition === null) {
      return false;
    }

    const slot = findFreeSlot(
      current.placements,
      DEFAULT_CUSTOM_SPAN.colSpan,
      DEFAULT_CUSTOM_SPAN.rowSpan,
    );
    const placement: ButtonPlacement = {
      id: definition.id,
      col: slot.col,
      row: slot.row,
      ...DEFAULT_CUSTOM_SPAN,
      color: normalizeColorOrNull(draft.color) ?? undefined,
    };

    this.commit({
      ...current,
      customButtons: [...current.customButtons, definition],
      placements: [...current.placements, placement],
    });

    return true;
  }

  updateCustomButton(id: string, draft: CustomButtonDraft): boolean {
    const current = this.layoutSignal();

    if (!current.customButtons.some((definition) => definition.id === id)) {
      return false;
    }

    const definition = normalizeCustomButtonDefinition({
      id,
      label: draft.label,
      icon: draft.icon,
      steps: draft.steps,
      hold: draft.hold,
    });

    if (definition === null) {
      return false;
    }

    const color = normalizeColorOrNull(draft.color);

    this.commit({
      ...current,
      customButtons: current.customButtons.map((existing) =>
        existing.id === id ? definition : existing,
      ),
      placements: current.placements.map((placement) =>
        placement.id === id ? { ...placement, color: color ?? undefined } : placement,
      ),
    });

    return true;
  }

  deleteCustomButton(id: string): void {
    const current = this.layoutSignal();

    this.commit({
      ...current,
      customButtons: current.customButtons.filter((definition) => definition.id !== id),
      placements: current.placements.filter((placement) => placement.id !== id),
      hiddenBuiltInIds: current.hiddenBuiltInIds.filter((hiddenId) => hiddenId !== id),
    });
  }

  resetLayout(): void {
    const current = this.layoutSignal();
    const placements: ButtonPlacement[] = [...this.defaultPlacements()];

    for (const custom of current.customButtons) {
      const slot = findFreeSlot(
        placements,
        DEFAULT_CUSTOM_SPAN.colSpan,
        DEFAULT_CUSTOM_SPAN.rowSpan,
      );
      placements.push({ id: custom.id, col: slot.col, row: slot.row, ...DEFAULT_CUSTOM_SPAN });
    }

    this.commit({
      version: DEFAULT_BUTTON_LAYOUT.version,
      snapToGrid: current.snapToGrid,
      placements,
      customButtons: current.customButtons,
      hiddenBuiltInIds:
        this.activeProfileIdSignal() === ANDROID_PROFILE_ID ? [] : DEFAULT_HIDDEN_BUILT_IN_IDS,
    });
  }

  private commit(next: ButtonLayout): void {
    const resolved = resolveButtonLayout(next, this.builtIns(), this.defaultPlacements());
    this.layoutSignal.set(resolved);
    this.profilesSignal.update((profiles) =>
      profiles.map((profile) =>
        profile.id === this.activeProfileIdSignal() ? { ...profile, layout: resolved } : profile,
      ),
    );
    this.persistProfileState();
  }

  private loadProfileState(): LayoutProfileState {
    const legacyLayout = parseStoredButtonLayout(
      this.storage?.getItem(BUTTON_LAYOUT_STORAGE_KEY) ?? null,
    );
    return parseStoredProfileState(
      this.storage?.getItem(BUTTON_LAYOUT_PROFILES_STORAGE_KEY) ?? null,
      legacyLayout,
    );
  }

  private getActiveLayout(state: LayoutProfileState): ButtonLayout {
    return (
      state.profiles.find((profile) => profile.id === state.activeProfileId)?.layout ??
      DEFAULT_BUTTON_LAYOUT
    );
  }

  private persistProfileState(): void {
    const state: LayoutProfileState = {
      activeProfileId: this.activeProfileIdSignal(),
      profiles: this.profilesSignal(),
    };

    this.storage?.setItem(BUTTON_LAYOUT_PROFILES_STORAGE_KEY, serializeProfileState(state));
    this.storage?.setItem(BUTTON_LAYOUT_STORAGE_KEY, JSON.stringify(this.layoutSignal()));
  }

  private createUniqueProfileId(): string {
    const existingIds = new Set(this.profilesSignal().map((profile) => profile.id));

    for (let attempt = 0; attempt < 10; attempt += 1) {
      const candidate = this.nextProfileId();
      if (/^profile:[a-z0-9_-]{1,64}$/i.test(candidate) && !existingIds.has(candidate)) {
        return candidate;
      }
    }

    return `profile:${Date.now().toString(36)}-${this.profilesSignal().length}`;
  }
}

function computeVisibleRows(placements: readonly ButtonPlacement[]): number {
  const maxRow = placements.reduce(
    (max, placement) => Math.max(max, placement.row + placement.rowSpan),
    0,
  );
  return Math.max(LAYOUT_MIN_ROWS, maxRow);
}

function normalizeColorOrNull(color: string | null | undefined): string | null {
  return color == null ? null : normalizeButtonColor(color);
}
