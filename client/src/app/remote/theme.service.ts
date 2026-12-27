import { DOCUMENT } from '@angular/common';
import { computed, inject, Injectable, signal } from '@angular/core';
import { REMOTE_STORAGE } from './remote.service';
import {
  ACTIVE_CUSTOM_THEME_STORAGE_KEY,
  ANIMATIONS_STORAGE_KEY,
  AppliedTheme,
  APPLIED_THEME_STORAGE_KEY,
  applyTheme,
  builtInTheme,
  CUSTOM_THEMES_STORAGE_KEY,
  CustomTheme,
  customThemeSnapshot,
  MAX_CUSTOM_THEMES,
  normalizeCustomTheme,
  parseStoredCustomThemes,
  parseStoredThemeMode,
  parseStoredThemeStyle,
  readThemeValues,
  THEME_MODE_STORAGE_KEY,
  THEME_STYLE_STORAGE_KEY,
  ThemeMode,
  ThemeStyle,
  CustomThemeValues,
} from './theme';

/** Haengt die Android-App (remote/RemoteWebActivity.kt) als window.YFRemoteDevice ein. */
interface BarColorBridge {
  setBarColor?(color: string): void;
}

/** Besitzt Hell/Dunkel, den Stil und die eigenen Stile und wendet das Ergebnis am <html> an. */
@Injectable({ providedIn: 'root' })
export class ThemeService {
  private readonly storage = inject(REMOTE_STORAGE);
  private readonly document = inject(DOCUMENT);

  private readonly modeSignal = signal(
    parseStoredThemeMode(this.readStorage(THEME_MODE_STORAGE_KEY)),
  );
  private readonly styleSignal = signal(
    parseStoredThemeStyle(this.readStorage(THEME_STYLE_STORAGE_KEY)),
  );
  private readonly customThemesSignal = signal(
    parseStoredCustomThemes(this.readStorage(CUSTOM_THEMES_STORAGE_KEY)),
  );
  private readonly activeCustomIdSignal = signal(this.readStorage(ACTIVE_CUSTOM_THEME_STORAGE_KEY));
  // Standardmaessig an; "Animationen reduzieren" des Systems gilt trotzdem (styles.scss).
  private readonly animationsSignal = signal(this.readStorage(ANIMATIONS_STORAGE_KEY) !== 'false');

  readonly mode = this.modeSignal.asReadonly();
  readonly animations = this.animationsSignal.asReadonly();
  readonly style = this.styleSignal.asReadonly();
  readonly customThemes = this.customThemesSignal.asReadonly();
  /** Der aktive eigene Stil; null, wenn ein eingebauter Stil gilt. */
  readonly activeCustomTheme = computed(
    () => this.customThemes().find((theme) => theme.id === this.activeCustomIdSignal()) ?? null,
  );

  constructor() {
    this.applyCurrent();
    this.applyAnimations();
    const window = this.document.defaultView;
    // Hell/Dunkel nach dem System wechselt allein das CSS; und beim Start fehlt es noch.
    window
      ?.matchMedia?.('(prefers-color-scheme: light)')
      .addEventListener('change', () => this.paintSystemBars());
    if (this.document.readyState !== 'complete') {
      window?.addEventListener('load', () => this.paintSystemBars(), { once: true });
    }
  }

  saveAnimations(enabled: boolean): void {
    this.animationsSignal.set(enabled);
    this.storage?.setItem(ANIMATIONS_STORAGE_KEY, String(enabled));
    this.applyAnimations();
  }

  // Eigenes Attribut neben data-mode/data-style; applyTheme fasst es nicht an. index.html setzt es
  // schon vor dem Start, damit die Eingangsanimation bei "aus" gar nicht erst beginnt.
  private applyAnimations(): void {
    const root = this.document.documentElement;
    if (this.animationsSignal()) {
      root.removeAttribute('data-motion');
    } else {
      root.setAttribute('data-motion', 'off');
    }
  }

  saveMode(mode: ThemeMode): void {
    this.modeSignal.set(mode);
    this.storage?.setItem(THEME_MODE_STORAGE_KEY, mode);
    this.applyCurrent();
  }

  saveStyle(style: ThemeStyle): void {
    this.styleSignal.set(style);
    this.storage?.setItem(THEME_STYLE_STORAGE_KEY, style);
    this.applyCurrent();
  }

  /** Aktiviert einen eigenen Stil oder, mit null, wieder den eingebauten. */
  activateCustomTheme(id: string | null): void {
    this.activeCustomIdSignal.set(id);
    if (id === null) {
      this.storage?.removeItem(ACTIVE_CUSTOM_THEME_STORAGE_KEY);
    } else {
      this.storage?.setItem(ACTIVE_CUSTOM_THEME_STORAGE_KEY, id);
    }
    this.applyCurrent();
  }

  /** Legt einen Stil an oder ersetzt den mit gleicher id. False, wenn das Limit erreicht ist. */
  saveCustomTheme(theme: CustomTheme): boolean {
    const themes = this.customThemes();
    const index = themes.findIndex((existing) => existing.id === theme.id);
    if (index === -1 && themes.length >= MAX_CUSTOM_THEMES) {
      return false;
    }
    this.persistCustomThemes(
      index === -1
        ? [...themes, theme]
        : themes.map((existing, i) => (i === index ? theme : existing)),
    );
    return true;
  }

  deleteCustomTheme(id: string): void {
    this.persistCustomThemes(this.customThemes().filter((theme) => theme.id !== id));
    if (this.activeCustomIdSignal() === id) {
      this.activateCustomTheme(null);
    }
  }

  /** Zeigt einen Stil sofort an, ohne ihn zu speichern; null stellt den gespeicherten her. */
  preview(theme: CustomTheme | null): void {
    applyTheme(this.document, theme === null ? this.currentTheme() : customThemeSnapshot(theme));
    this.paintSystemBars();
  }

  /** Wendet einen eingebauten Stil ohne eigene Werte an und liest dessen Grundwerte aus. */
  readBaseValues(base: ThemeStyle, mode: 'light' | 'dark'): CustomThemeValues {
    applyTheme(this.document, builtInTheme(mode, base));
    return readThemeValues(this.document);
  }

  exportCustomThemes(): string {
    return JSON.stringify(this.customThemes(), null, 2);
  }

  /** Hängt gültige Stile aus einer Exportdatei an (mit neuen ids). Liefert die Anzahl oder
   *  null, wenn die Datei kein gültiges Stil-Array enthält. */
  importCustomThemes(json: string): number | null {
    let parsed: unknown;
    try {
      parsed = JSON.parse(json);
    } catch {
      return null;
    }
    if (!Array.isArray(parsed)) {
      return null;
    }
    const imported = parsed
      .map(normalizeCustomTheme)
      .filter((theme): theme is CustomTheme => theme !== null)
      .map((theme) => ({ ...theme, id: createThemeId() }));
    const room = MAX_CUSTOM_THEMES - this.customThemes().length;
    const added = imported.slice(0, Math.max(0, room));
    this.persistCustomThemes([...this.customThemes(), ...added]);
    return added.length;
  }

  private persistCustomThemes(themes: CustomTheme[]): void {
    this.customThemesSignal.set(themes);
    this.storage?.setItem(CUSTOM_THEMES_STORAGE_KEY, JSON.stringify(themes));
    this.applyCurrent();
  }

  private currentTheme(): AppliedTheme {
    const custom = this.activeCustomTheme();
    return custom === null ? builtInTheme(this.mode(), this.style()) : customThemeSnapshot(custom);
  }

  private applyCurrent(): void {
    const theme = this.currentTheme();
    applyTheme(this.document, theme);
    this.paintSystemBars();
    this.storage?.setItem(APPLIED_THEME_STORAGE_KEY, JSON.stringify(theme));
  }

  /** Statusleiste in der Farbe der Seite, sonst hebt sie sich in jedem Stil ausser "Standard" ab. */
  private paintSystemBars(): void {
    const window = this.document.defaultView;
    const color = window
      ?.getComputedStyle(this.document.documentElement)
      .getPropertyValue('--panel-bg-mobile')
      .trim();
    if (!color) {
      return;
    }
    for (const meta of Array.from(
      this.document.querySelectorAll<HTMLMetaElement>('meta[name="theme-color"]'),
    )) {
      meta.content = color;
    }
    (window as { YFRemoteDevice?: BarColorBridge } | null)?.YFRemoteDevice?.setBarColor?.(color);
  }

  private readStorage(key: string): string | null {
    return this.storage?.getItem(key) ?? null;
  }
}

export function createThemeId(): string {
  return `theme-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 8)}`;
}
