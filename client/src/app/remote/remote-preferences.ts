import { REMOTE_STORAGE } from './remote-tokens';
import { inject, signal } from '@angular/core';
import {
  HAPTICS_STORAGE_KEY,
  parseScreenQuality,
  parseStoredPressureCurve,
  PressureCurve,
  SCREEN_MONITOR_STORAGE_KEY,
  SCREEN_QUALITY_STORAGE_KEY,
  SCREEN_VOLUME_STORAGE_KEY,
  SCREEN_TOUCH_STORAGE_KEY,
  ScreenQuality,
  TABLET_BARREL_ERASER_STORAGE_KEY,
  TABLET_FINGER_TOUCH_STORAGE_KEY,
  TABLET_PRESSURE_CURVE_STORAGE_KEY,
  TABLET_QUICK_BUTTONS_STORAGE_KEY,
  TABLET_SHOW_SCREEN_STORAGE_KEY,
  INVERT_SCROLL_STORAGE_KEY,
  LIVE_TYPING_STORAGE_KEY,
  MOUSE_SENSITIVITY_STORAGE_KEY,
  normalizeMouseSensitivity,
  normalizeScreenVolume,
  normalizeScrollSpeed,
  parseStoredFlag,
  parseStoredMouseSensitivity,
  parseStoredScreenVolume,
  parseStoredScrollSpeed,
  POINTER_ACCELERATION_STORAGE_KEY,
  SCROLL_SPEED_STORAGE_KEY,
} from './server-config';
import { TranslationService } from './translation.service';
import {
  normalizeViewTabSettings,
  parseStoredViewTabSettings,
  VIEW_TABS_STORAGE_KEY,
  ViewTabSettings,
} from './view-tabs';

// Auf diesem Geraet gespeicherte Vorlieben des RemoteService (localStorage).
export abstract class RemotePreferences {
  protected readonly storage = inject(REMOTE_STORAGE);
  protected readonly i18n = inject(TranslationService);
  protected readonly mouseSensitivitySignal = signal(this.loadMouseSensitivity());
  protected readonly scrollSpeedSignal = signal(
    parseStoredScrollSpeed(this.readStorage(SCROLL_SPEED_STORAGE_KEY)),
  );
  protected readonly invertScrollSignal = signal(
    parseStoredFlag(this.readStorage(INVERT_SCROLL_STORAGE_KEY), false),
  );
  protected readonly hapticsSignal = signal(
    parseStoredFlag(this.readStorage(HAPTICS_STORAGE_KEY), true),
  );
  protected readonly screenMonitorSignal = signal(this.readStorage(SCREEN_MONITOR_STORAGE_KEY));
  protected readonly screenVolumeSignal = signal(
    parseStoredScreenVolume(this.readStorage(SCREEN_VOLUME_STORAGE_KEY)),
  );
  protected readonly screenQualitySignal = signal(
    parseScreenQuality(this.readStorage(SCREEN_QUALITY_STORAGE_KEY)),
  );
  protected readonly pointerAccelerationSignal = signal(
    parseStoredFlag(this.readStorage(POINTER_ACCELERATION_STORAGE_KEY), true),
  );
  protected readonly liveTypingSignal = signal(
    parseStoredFlag(this.readStorage(LIVE_TYPING_STORAGE_KEY), false),
  );
  protected readonly viewTabsSignal = signal(
    parseStoredViewTabSettings(this.readStorage(VIEW_TABS_STORAGE_KEY)),
  );
  protected readonly screenTouchSignal = signal(
    parseStoredFlag(this.readStorage(SCREEN_TOUCH_STORAGE_KEY), false),
  );
  protected readonly tabletShowScreenSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_SHOW_SCREEN_STORAGE_KEY), true),
  );
  protected readonly tabletPressureCurveSignal = signal<PressureCurve>(
    parseStoredPressureCurve(this.readStorage(TABLET_PRESSURE_CURVE_STORAGE_KEY)),
  );
  protected readonly tabletBarrelEraserSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_BARREL_ERASER_STORAGE_KEY), false),
  );
  protected readonly tabletFingerTouchSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_FINGER_TOUCH_STORAGE_KEY), false),
  );
  protected readonly tabletQuickButtonsSignal = signal(
    parseStoredFlag(this.readStorage(TABLET_QUICK_BUTTONS_STORAGE_KEY), false),
  );
  readonly mouseSensitivity = this.mouseSensitivitySignal.asReadonly();
  readonly scrollSpeed = this.scrollSpeedSignal.asReadonly();
  readonly invertScroll = this.invertScrollSignal.asReadonly();
  readonly haptics = this.hapticsSignal.asReadonly();
  /** Bildschirm-Tab: Bilder pro Sekunde oder Bildschaerfe vorziehen. */
  readonly screenQuality = this.screenQualitySignal.asReadonly();
  readonly screenVolume = this.screenVolumeSignal.asReadonly();
  /** Der im Tab "Bildschirm" gewaehlte Monitor, `null` = Hauptbildschirm. Eine veraltete Kennung
   *  ist harmlos: der PC nimmt dann fuer Bild und Klick den Hauptbildschirm. */
  readonly screenMonitor = this.screenMonitorSignal.asReadonly();
  readonly pointerAcceleration = this.pointerAccelerationSignal.asReadonly();
  readonly liveTyping = this.liveTypingSignal.asReadonly();
  /** Schalter "Touch" im Tab "Bildschirm": Finger statt Maus. */
  readonly screenTouch = this.screenTouchSignal.asReadonly();
  /** Schalter "Bildschirm" im Tab "Zeichentablett": PC-Bild im Hintergrund anzeigen. */
  readonly tabletShowScreen = this.tabletShowScreenSignal.asReadonly();
  /** Druckkurve im Tab "Zeichentablett" ("soft", "linear", "firm"). */
  readonly tabletPressureCurve = this.tabletPressureCurveSignal.asReadonly();
  /** Seitentaste des Stifts im Zeichentablett als Radierer statt Stifttaste senden. */
  readonly tabletBarrelEraser = this.tabletBarrelEraserSignal.asReadonly();
  /** Finger im Zeichentablett als echte Touch-Eingabe durchlassen statt nur 2-Finger-Zoom/Scroll. */
  readonly tabletFingerTouch = this.tabletFingerTouchSignal.asReadonly();
  /** Rueckgaengig, Wiederholen und Radierer im Zeichentablett zeigen. Aus, weil jede Zeichen-App
   *  ihre eigenen Knoepfe und Kuerzel hat. */
  readonly tabletQuickButtons = this.tabletQuickButtonsSignal.asReadonly();
  /** Reihenfolge und ausgeblendete Tabs aus den Einstellungen. */
  readonly viewTabs = this.viewTabsSignal.asReadonly();

  saveMouseSensitivity(sensitivity: number): boolean {
    const normalizedSensitivity = normalizeMouseSensitivity(sensitivity);

    if (normalizedSensitivity === null) {
      this.showError(this.i18n.t('remoteService.error.invalidMouseSensitivity'));
      return false;
    }

    this.mouseSensitivitySignal.set(normalizedSensitivity);
    this.persistMouseSensitivity(normalizedSensitivity);
    return true;
  }

  saveScrollSettings(speed: number, invert: boolean): boolean {
    const normalizedSpeed = normalizeScrollSpeed(speed);

    if (normalizedSpeed === null) {
      this.showError(this.i18n.t('remoteService.error.invalidScrollSpeed'));
      return false;
    }

    this.scrollSpeedSignal.set(normalizedSpeed);
    this.invertScrollSignal.set(invert);
    this.storage?.setItem(SCROLL_SPEED_STORAGE_KEY, String(normalizedSpeed));
    this.storage?.setItem(INVERT_SCROLL_STORAGE_KEY, String(invert));
    return true;
  }

  saveScreenMonitor(monitor: string): void {
    this.screenMonitorSignal.set(monitor);
    this.writeStorage(SCREEN_MONITOR_STORAGE_KEY, monitor);
  }

  saveScreenQuality(quality: ScreenQuality): void {
    this.screenQualitySignal.set(quality);
    this.writeStorage(SCREEN_QUALITY_STORAGE_KEY, quality);
  }

  saveScreenVolume(volume: number): void {
    const normalized = normalizeScreenVolume(volume);
    if (normalized !== null) {
      this.screenVolumeSignal.set(normalized);
      this.writeStorage(SCREEN_VOLUME_STORAGE_KEY, String(normalized));
    }
  }

  saveScreenTouch(enabled: boolean): void {
    this.screenTouchSignal.set(enabled);
    this.storage?.setItem(SCREEN_TOUCH_STORAGE_KEY, String(enabled));
  }

  saveTabletShowScreen(enabled: boolean): void {
    this.tabletShowScreenSignal.set(enabled);
    this.storage?.setItem(TABLET_SHOW_SCREEN_STORAGE_KEY, String(enabled));
  }

  saveTabletPressureCurve(curve: PressureCurve): void {
    this.tabletPressureCurveSignal.set(curve);
    this.storage?.setItem(TABLET_PRESSURE_CURVE_STORAGE_KEY, curve);
  }

  saveTabletBarrelEraser(enabled: boolean): void {
    this.tabletBarrelEraserSignal.set(enabled);
    this.storage?.setItem(TABLET_BARREL_ERASER_STORAGE_KEY, String(enabled));
  }

  saveTabletFingerTouch(enabled: boolean): void {
    this.tabletFingerTouchSignal.set(enabled);
    this.storage?.setItem(TABLET_FINGER_TOUCH_STORAGE_KEY, String(enabled));
  }

  saveTabletQuickButtons(enabled: boolean): void {
    this.tabletQuickButtonsSignal.set(enabled);
    this.storage?.setItem(TABLET_QUICK_BUTTONS_STORAGE_KEY, String(enabled));
  }

  saveHaptics(enabled: boolean): void {
    this.hapticsSignal.set(enabled);
    this.storage?.setItem(HAPTICS_STORAGE_KEY, String(enabled));
  }

  savePointerAcceleration(enabled: boolean): void {
    this.pointerAccelerationSignal.set(enabled);
    this.storage?.setItem(POINTER_ACCELERATION_STORAGE_KEY, String(enabled));
  }

  saveLiveTyping(enabled: boolean): void {
    this.liveTypingSignal.set(enabled);
    this.storage?.setItem(LIVE_TYPING_STORAGE_KEY, String(enabled));
  }

  saveViewTabs(settings: ViewTabSettings): void {
    const normalized = normalizeViewTabSettings(settings);
    this.viewTabsSignal.set(normalized);
    this.storage?.setItem(VIEW_TABS_STORAGE_KEY, JSON.stringify(normalized));
  }

  protected loadMouseSensitivity(): number {
    return parseStoredMouseSensitivity(this.readStorage(MOUSE_SENSITIVITY_STORAGE_KEY));
  }

  protected readStorage(key: string): string | null {
    return this.storage?.getItem(key) ?? null;
  }

  protected writeStorage(key: string, value: string): void {
    try {
      this.storage?.setItem(key, value);
    } catch {
      // Speicher gesperrt oder voll; der Wert im Signal bleibt fuer die Sitzung erhalten.
    }
  }

  protected persistMouseSensitivity(sensitivity: number): void {
    this.storage?.setItem(MOUSE_SENSITIVITY_STORAGE_KEY, String(sensitivity));
  }

  protected abstract showError(message: string): void;
}
