import {
  ANDROID_DEFAULT_PLACEMENTS,
  BUILT_IN_BUTTONS,
  DEFAULT_HIDDEN_BUILT_IN_IDS,
  DEFAULT_PLACEMENTS,
  LEGACY_DEFAULT_PLACEMENTS,
} from './remote-actions';
import { REMOTE_ICONS } from './remote-icons';
import { keysToAction } from './keyboard-keys';
import {
  DISPLAY_MODES,
  KeyboardAction,
  MacroStep,
  POWER_MODES,
  RemoteAction,
  RemoteButtonConfig,
  RemoteIcon,
} from './remote.models';

export const BUTTON_LAYOUT_STORAGE_KEY = 'yfremote.buttonLayout';
export const BUTTON_LAYOUT_VERSION = 1;

export const LAYOUT_COLUMNS = 12;
export const LAYOUT_ROW_HEIGHT_PX = 34;
export const LAYOUT_GAP_PX = 9;
export const LAYOUT_MIN_ROWS = 14;
export const LAYOUT_MAX_ROWS = 60;

export const CUSTOM_BUTTON_ID_PREFIX = 'custom:';
export const MAX_CUSTOM_BUTTONS = 40;
export const MAX_LABEL_LENGTH = 14;
export const MAX_MACRO_STEPS = 10;
export const MAX_MACRO_DELAY_MS = 5000;
/** So viel Text nimmt der Server je Aktion an. */
export const MAX_MACRO_TEXT_LENGTH = 500;

/** Teilt laengeren Text in Stuecke, die der Server annimmt, ohne ein Emoji zu zerschneiden. */
export function splitText(text: string): readonly string[] {
  const parts: string[] = [];
  let part = '';
  for (const character of text) {
    if (part.length + character.length > MAX_MACRO_TEXT_LENGTH) {
      parts.push(part);
      part = '';
    }
    part += character;
  }
  return [...parts, part];
}

/** Voicemeeter-Werte, die ein eigener Button setzen darf (wie die Pruefung im Server). */
export const VOICEMEETER_PARAMETER_PATTERN =
  /^(Strip\[[0-7]\]\.(Mute|Gain|A[1-5]|B[1-3])|Bus\[[0-7]\]\.(Mute|Gain))$/;
export const VOICEMEETER_MIN_GAIN = -60;
export const VOICEMEETER_MAX_GAIN = 12;
export const MAX_APP_NAME_LENGTH = 100;
export const MAX_AUDIO_OUTPUT_NAME_LENGTH = 256;
/** Laenge von Szenen- und Quellennamen in OBS, wie die Pruefung im Server. */
export const MAX_OBS_NAME_LENGTH = 256;
/** Was der Server in Home Assistant schaltet (HomeAssistantService.Domains). */
export const HOME_ASSISTANT_ENTITY_PATTERN =
  /^(light|switch|scene|script|input_boolean|fan|media_player|group)\.[a-z0-9_]{1,200}$/;
const OBS_OUTPUT_MODES: ReadonlySet<unknown> = new Set(['start', 'stop', 'toggle']);
export const MAX_LAUNCH_URL_LENGTH = 2000;

/** Wie die Pruefung im Server: nur http- und https-Adressen, keine anderen Schemata. */
export function normalizeLaunchUrl(candidate: string): string | null {
  const trimmed = candidate.trim();
  if (trimmed.length === 0 || trimmed.length > MAX_LAUNCH_URL_LENGTH) {
    return null;
  }
  try {
    const url = new URL(trimmed);
    return url.protocol === 'http:' || url.protocol === 'https:' ? trimmed : null;
  } catch {
    return null;
  }
}

export interface ButtonPlacement {
  readonly id: string;
  readonly col: number;
  readonly row: number;
  readonly colSpan: number;
  readonly rowSpan: number;
  /** Eigene Hintergrundfarbe (#rrggbb) - eingebaut oder eigen, gleich behandelt; nicht gesetzt = Theme-Standard. */
  readonly color?: string | null;
}

export interface CustomButtonDefinition {
  readonly id: string;
  readonly label: string;
  readonly icon: RemoteIcon | null;
  readonly steps: readonly MacroStep[];
  /** "Gedrueckt halten"; nur mit genau einem Tastenschritt (`holdableAction`). */
  readonly hold?: boolean;
}

export interface ButtonLayout {
  readonly version: number;
  readonly snapToGrid: boolean;
  readonly placements: readonly ButtonPlacement[];
  readonly customButtons: readonly CustomButtonDefinition[];
  readonly hiddenBuiltInIds: readonly string[];
}

/** Zusammengeführte Sicht für die Darstellung; wird nie persistiert. */
export interface PlacedButton {
  readonly placement: ButtonPlacement;
  readonly button: RemoteButtonConfig;
  readonly isCustom: boolean;
}

export const DEFAULT_BUTTON_LAYOUT: ButtonLayout = {
  version: BUTTON_LAYOUT_VERSION,
  snapToGrid: true,
  placements: DEFAULT_PLACEMENTS,
  customButtons: [],
  hiddenBuiltInIds: DEFAULT_HIDDEN_BUILT_IN_IDS,
};

/** Startlayout des Android-Profils - siehe ANDROID_BUILT_IN_BUTTONS fuer die Auswahl. */
export const ANDROID_BUTTON_LAYOUT: ButtonLayout = {
  version: BUTTON_LAYOUT_VERSION,
  snapToGrid: true,
  placements: ANDROID_DEFAULT_PLACEMENTS,
  customButtons: [],
  hiddenBuiltInIds: [],
};

export function isCustomButtonId(id: string): boolean {
  return id.startsWith(CUSTOM_BUTTON_ID_PREFIX);
}

export function customButtonToConfig(definition: CustomButtonDefinition): RemoteButtonConfig {
  return {
    id: definition.id,
    label: definition.label,
    ariaLabel: definition.label,
    icon: definition.icon ?? 'key',
    steps: definition.steps,
    ...(definition.hold === true ? { hold: true } : {}),
  };
}

/** Die Tasten, die ein Button gedrueckt halten kann; `null` fuer Makros und andere Schritte. */
export function holdableAction(steps: readonly MacroStep[]): KeyboardAction | null {
  const action = steps.length === 1 ? steps[0].action : undefined;
  return action?.type === 'key' || action?.type === 'hotkey' ? action : null;
}

const HEX_COLOR_PATTERN = /^#[0-9a-f]{6}$/i;

export function normalizeButtonColor(value: unknown): string | null {
  return typeof value === 'string' && HEX_COLOR_PATTERN.test(value) ? value.toLowerCase() : null;
}

/** Schwarz oder Weiß, je nachdem, was auf `backgroundHex` besser lesbar ist (WCAG-Luminanz). */
export function readableTextColor(backgroundHex: string): '#000000' | '#ffffff' {
  const hex = backgroundHex.replace('#', '');
  const r = parseInt(hex.slice(0, 2), 16) / 255;
  const g = parseInt(hex.slice(2, 4), 16) / 255;
  const b = parseInt(hex.slice(4, 6), 16) / 255;
  const channel = (c: number) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
  const luminance = 0.2126 * channel(r) + 0.7152 * channel(g) + 0.0722 * channel(b);
  return luminance > 0.35 ? '#000000' : '#ffffff';
}

/** Liefert die auszuführenden Schritte für einen Button, egal ob er ein einfaches `action`
 *  (eingebaute Buttons) oder eine mehrschrittige `steps`-Kette (Custom-Buttons) trägt. */
export function resolveButtonSteps(button: RemoteButtonConfig): readonly MacroStep[] {
  if (button.steps !== undefined) {
    return button.steps;
  }

  return button.action === undefined ? [] : [{ action: button.action, delayMs: 0 }];
}

export function clampPlacement(
  placement: ButtonPlacement,
  columns: number = LAYOUT_COLUMNS,
): ButtonPlacement {
  const colSpan = clampInteger(placement.colSpan, 1, columns);
  const rowSpan = clampInteger(placement.rowSpan, 1, LAYOUT_MAX_ROWS);
  const col = clampNumber(placement.col, 0, columns - colSpan);
  const row = clampNumber(placement.row, 0, LAYOUT_MAX_ROWS - rowSpan);

  return {
    id: placement.id,
    col,
    row,
    colSpan,
    rowSpan,
    color: normalizeButtonColor(placement.color) ?? undefined,
  };
}

export function snapPlacement(placement: ButtonPlacement): ButtonPlacement {
  return {
    ...placement,
    col: Math.round(placement.col),
    row: Math.round(placement.row),
  };
}

export function roundPlacementForStorage(placement: ButtonPlacement): ButtonPlacement {
  return {
    ...placement,
    col: roundTo(placement.col, 3),
    row: roundTo(placement.row, 3),
  };
}

export function overlaps(a: ButtonPlacement, b: ButtonPlacement): boolean {
  return (
    a.col < b.col + b.colSpan &&
    a.col + a.colSpan > b.col &&
    a.row < b.row + b.rowSpan &&
    a.row + a.rowSpan > b.row
  );
}

export function findFreeSlot(
  existing: readonly ButtonPlacement[],
  colSpan: number,
  rowSpan: number,
  columns: number = LAYOUT_COLUMNS,
): { readonly col: number; readonly row: number } {
  const span = clampInteger(colSpan, 1, columns);

  for (let row = 0; row <= LAYOUT_MAX_ROWS - rowSpan; row += 1) {
    for (let col = 0; col <= columns - span; col += 1) {
      const candidate: ButtonPlacement = { id: '', col, row, colSpan: span, rowSpan };

      if (!existing.some((placement) => overlaps(placement, candidate))) {
        return { col, row };
      }
    }
  }

  return { col: 0, row: computeMaxRow(existing) };
}

export function computeMaxRow(placements: readonly ButtonPlacement[]): number {
  return placements.reduce((max, placement) => Math.max(max, placement.row + placement.rowSpan), 0);
}

export function normalizeCustomButtonDefinition(candidate: unknown): CustomButtonDefinition | null {
  if (typeof candidate !== 'object' || candidate === null) {
    return null;
  }

  const value = candidate as Partial<CustomButtonDefinition> & {
    readonly action?: { readonly keys?: unknown };
  };

  if (typeof value.id !== 'string' || !isCustomButtonId(value.id)) {
    return null;
  }

  const label = typeof value.label === 'string' ? value.label.trim() : '';

  if (label.length === 0 || label.length > MAX_LABEL_LENGTH) {
    return null;
  }

  const icon = isRemoteIcon(value.icon) ? value.icon : null;

  // `steps` ist das aktuelle Format; ältere gespeicherte Buttons haben stattdessen ein
  // einzelnes `action.keys` (vor Einführung von Aktionsketten) und werden hier in einen
  // Ein-Schritt-Ablauf migriert.
  const steps = normalizeMacroSteps(value.steps) ?? legacyStepsFromAction(value.action);

  if (steps === null) {
    return null;
  }

  return {
    id: value.id,
    label,
    icon,
    steps,
    ...(value.hold === true && holdableAction(steps) !== null ? { hold: true } : {}),
  };
}

function legacyStepsFromAction(
  action: { readonly keys?: unknown } | undefined,
): readonly MacroStep[] | null {
  const rawKeys = Array.isArray(action?.keys) ? (action?.keys as unknown[]) : [];
  const keys = rawKeys.filter((entry): entry is string => typeof entry === 'string');
  const keyboardAction = keysToAction(keys);

  return keyboardAction === null ? null : [{ action: keyboardAction, delayMs: 0 }];
}

export function normalizeMacroSteps(candidate: unknown): readonly MacroStep[] | null {
  if (!Array.isArray(candidate)) {
    return null;
  }

  const steps = candidate
    .map((entry) => normalizeMacroStep(entry))
    .filter((step): step is MacroStep => step !== null)
    .slice(0, MAX_MACRO_STEPS);

  return steps.length === 0 ? null : steps;
}

export function normalizeMacroStep(candidate: unknown): MacroStep | null {
  if (typeof candidate !== 'object' || candidate === null) {
    return null;
  }

  const value = candidate as { readonly action?: unknown; readonly delayMs?: unknown };
  const action = normalizeRemoteAction(value.action);

  if (action === null) {
    return null;
  }

  const delayMs =
    typeof value.delayMs === 'number' && Number.isFinite(value.delayMs)
      ? Math.min(Math.max(Math.round(value.delayMs), 0), MAX_MACRO_DELAY_MS)
      : 0;

  return { action, delayMs };
}

function normalizeRemoteAction(candidate: unknown): RemoteAction | null {
  if (typeof candidate !== 'object' || candidate === null) {
    return null;
  }

  const value = candidate as { readonly type?: unknown };

  switch (value.type) {
    case 'key':
    case 'hotkey': {
      const rawKeys = (candidate as { readonly keys?: unknown }).keys;
      const keys = Array.isArray(rawKeys)
        ? rawKeys.filter((entry): entry is string => typeof entry === 'string')
        : [];
      return keysToAction(keys);
    }

    case 'text':
    case 'notifyDevices': {
      const text = (candidate as { readonly text?: unknown }).text;
      return typeof text === 'string' && text.length > 0 && text.length <= MAX_MACRO_TEXT_LENGTH
        ? { type: value.type, text }
        : null;
    }

    case 'mouseClick': {
      const button = (candidate as { readonly button?: unknown }).button;
      return button === 'left' || button === 'right' ? { type: 'mouseClick', button } : null;
    }

    case 'voicemeeterParameter': {
      const { parameter, value } = candidate as {
        readonly parameter?: unknown;
        readonly value?: unknown;
      };
      if (typeof parameter !== 'string' || !VOICEMEETER_PARAMETER_PATTERN.test(parameter)) {
        return null;
      }
      if (parameter.endsWith('.Gain')) {
        return typeof value === 'number' &&
          value >= VOICEMEETER_MIN_GAIN &&
          value <= VOICEMEETER_MAX_GAIN
          ? { type: 'voicemeeterParameter', parameter, value }
          : null;
      }
      if (value === undefined) {
        return { type: 'voicemeeterParameter', parameter };
      }
      return value === 0 || value === 1 ? { type: 'voicemeeterParameter', parameter, value } : null;
    }

    // Eigene Buttons treffen Apps nur per Name: die Prozessnummer wechselt mit jedem Start.
    case 'appVolume': {
      const { name, volume, muted } = candidate as {
        readonly name?: unknown;
        readonly volume?: unknown;
        readonly muted?: unknown;
      };
      const trimmed = typeof name === 'string' ? name.trim() : '';
      if (trimmed.length === 0 || trimmed.length > MAX_APP_NAME_LENGTH) {
        return null;
      }
      if (volume !== undefined) {
        return typeof volume === 'number' &&
          Number.isInteger(volume) &&
          volume >= 0 &&
          volume <= 100
          ? { type: 'appVolume', name: trimmed, volume }
          : null;
      }
      if (muted === undefined) {
        return { type: 'appVolume', name: trimmed };
      }
      return typeof muted === 'boolean' ? { type: 'appVolume', name: trimmed, muted } : null;
    }

    case 'launch': {
      const { name, url } = candidate as { readonly name?: unknown; readonly url?: unknown };
      if (typeof url === 'string') {
        const normalized = normalizeLaunchUrl(url);
        return normalized === null ? null : { type: 'launch', url: normalized };
      }
      const trimmed = typeof name === 'string' ? name.trim() : '';
      return trimmed.length > 0 && trimmed.length <= MAX_APP_NAME_LENGTH
        ? { type: 'launch', name: trimmed }
        : null;
    }

    // OBS-Schritte wie im Tab "OBS": Szenen und Audioquellen per Name, Ausgaben mit festen Modi.
    case 'obsScene': {
      const name = (candidate as { readonly name?: unknown }).name;
      return isObsName(name) ? { type: 'obsScene', name } : null;
    }

    case 'obsStream':
    case 'obsVirtualCam': {
      const mode = (candidate as { readonly mode?: unknown }).mode;
      if (mode === undefined) {
        return { type: value.type };
      }
      return OBS_OUTPUT_MODES.has(mode)
        ? { type: value.type, mode: mode as 'start' | 'stop' | 'toggle' }
        : null;
    }

    case 'obsRecord': {
      const mode = (candidate as { readonly mode?: unknown }).mode;
      if (mode === undefined) {
        return { type: 'obsRecord' };
      }
      return OBS_OUTPUT_MODES.has(mode) ||
        mode === 'pause' ||
        mode === 'resume' ||
        mode === 'togglePause'
        ? {
            type: 'obsRecord',
            mode: mode as 'start' | 'stop' | 'toggle' | 'pause' | 'resume' | 'togglePause',
          }
        : null;
    }

    case 'obsReplay': {
      const mode = (candidate as { readonly mode?: unknown }).mode;
      if (mode === undefined) {
        return { type: 'obsReplay' };
      }
      return OBS_OUTPUT_MODES.has(mode) || mode === 'save'
        ? { type: 'obsReplay', mode: mode as 'start' | 'stop' | 'toggle' | 'save' }
        : null;
    }

    case 'obsMute': {
      const { name, muted } = candidate as { readonly name?: unknown; readonly muted?: unknown };
      if (!isObsName(name)) {
        return null;
      }
      if (muted === undefined) {
        return { type: 'obsMute', name };
      }
      return typeof muted === 'boolean' ? { type: 'obsMute', name, muted } : null;
    }

    case 'homeAssistant': {
      const { id, name, mode, value } = candidate as {
        readonly id?: unknown;
        readonly name?: unknown;
        readonly mode?: unknown;
        readonly value?: unknown;
      };
      if (typeof id !== 'string' || !HOME_ASSISTANT_ENTITY_PATTERN.test(id)) {
        return null;
      }
      const target = {
        type: 'homeAssistant' as const,
        id,
        ...(typeof name === 'string' && name.trim() !== ''
          ? { name: name.slice(0, MAX_APP_NAME_LENGTH) }
          : {}),
      };
      if (value !== undefined) {
        return id.startsWith('light.') &&
          typeof value === 'number' &&
          Number.isInteger(value) &&
          value >= 1 &&
          value <= 100
          ? { ...target, value }
          : null;
      }
      if (mode === undefined) {
        return target;
      }
      return mode === 'on' || mode === 'off' ? { ...target, mode } : null;
    }

    // PC-Schritte wie im Tab "PC". Ausgabegeraete per Name wie Apps, Helligkeit fuer alle Bildschirme.
    // Herunterfahren, Neustart und Ruhemodus fehlen absichtlich: ein Makro fragt nicht nach.
    case 'lock':
    case 'displayOff':
      return { type: value.type };

    case 'audioOutput': {
      const name = (candidate as { readonly name?: unknown }).name;
      const trimmed = typeof name === 'string' ? name.trim() : '';
      return trimmed.length > 0 && trimmed.length <= MAX_AUDIO_OUTPUT_NAME_LENGTH
        ? { type: 'audioOutput', name: trimmed }
        : null;
    }

    case 'displayMode': {
      const mode = DISPLAY_MODES.find((known) => known === (candidate as { mode?: unknown }).mode);
      return mode === undefined ? null : { type: 'displayMode', mode };
    }

    case 'powerMode': {
      const mode = POWER_MODES.find((known) => known === (candidate as { mode?: unknown }).mode);
      return mode === undefined ? null : { type: 'powerMode', mode };
    }

    case 'brightness': {
      const percent = (candidate as { readonly value?: unknown }).value;
      return typeof percent === 'number' &&
        Number.isInteger(percent) &&
        percent >= 0 &&
        percent <= 100
        ? { type: 'brightness', value: percent }
        : null;
    }

    case 'micMute': {
      const muted = (candidate as { readonly muted?: unknown }).muted;
      if (muted === undefined) {
        return { type: 'micMute' };
      }
      return typeof muted === 'boolean' ? { type: 'micMute', muted } : null;
    }

    default:
      return null;
  }
}

function isObsName(name: unknown): name is string {
  return typeof name === 'string' && name.trim() !== '' && name.length <= MAX_OBS_NAME_LENGTH;
}

/**
 * Führt ein gespeichertes Layout mit den eingebauten Buttons dieser App-Version
 * zusammen: unbekannte Platzierungen fallen weg, neue eingebaute Buttons werden
 * automatisch platziert (außer sie stehen bereits in hiddenBuiltInIds).
 */
export function resolveButtonLayout(
  storedLayout: ButtonLayout,
  builtIns: readonly RemoteButtonConfig[] = BUILT_IN_BUTTONS,
  defaultPlacements: readonly ButtonPlacement[] = DEFAULT_PLACEMENTS,
): ButtonLayout {
  const stored =
    defaultPlacements === DEFAULT_PLACEMENTS
      ? migrateUntouchedLegacyDefault(storedLayout)
      : storedLayout;
  const customButtons = stored.customButtons
    .map((candidate) => normalizeCustomButtonDefinition(candidate))
    .filter((definition): definition is CustomButtonDefinition => definition !== null)
    .slice(0, MAX_CUSTOM_BUTTONS);

  const knownIds = new Set<string>([
    ...builtIns.map((button) => button.id),
    ...customButtons.map((definition) => definition.id),
  ]);

  // Spaetere Eintraege gewinnen: die aktuellen Standardgroessen vor denen des alten Layouts.
  const defaultSpanById = new Map(
    defaultSpanSource(defaultPlacements).map((placement) => [placement.id, placement] as const),
  );

  const placements: ButtonPlacement[] = [];
  const seen = new Set<string>();

  for (const placement of stored.placements) {
    if (
      typeof placement.id !== 'string' ||
      !knownIds.has(placement.id) ||
      seen.has(placement.id) ||
      !Number.isFinite(placement.col) ||
      !Number.isFinite(placement.row) ||
      !Number.isFinite(placement.colSpan) ||
      !Number.isFinite(placement.rowSpan)
    ) {
      continue;
    }

    // Ein eingebauter Button lässt sich in der UI nicht auf 1x1 verkleinern - so eine
    // Platzierung stammt von einer inzwischen behobenen Notlösung, die neue eingebaute Buttons
    // ohne ihre eigentliche Default-Größe eingesetzt hat. Hier fallen lassen, damit er unten
    // erneut (diesmal richtig) platziert wird, statt winzig gespeichert zu bleiben.
    const defaultSpan = defaultSpanById.get(placement.id);
    const looksLikeStaleAutoPlacement =
      placement.colSpan === 1 &&
      placement.rowSpan === 1 &&
      defaultSpan !== undefined &&
      (defaultSpan.colSpan !== 1 || defaultSpan.rowSpan !== 1);

    if (looksLikeStaleAutoPlacement) {
      continue;
    }

    seen.add(placement.id);
    placements.push(clampPlacement(placement));
  }

  const hiddenBuiltInIds = stored.hiddenBuiltInIds.filter(
    (id) => typeof id === 'string' && knownIds.has(id) && !seen.has(id),
  );

  for (const builtIn of builtIns) {
    if (seen.has(builtIn.id) || hiddenBuiltInIds.includes(builtIn.id)) {
      continue;
    }

    // Ein Button, der schon eine feste Default-Platzierung hat (der Normalfall - siehe
    // DEFAULT_PLACEMENTS), bekommt hier deren Größe statt einer winzigen 1x1-Notlösung, sonst
    // landen neu hinzugekommene eingebaute Buttons in einer bestehenden Ablage abgeschnitten.
    const defaultSpan = defaultSpanById.get(builtIn.id);
    const colSpan = defaultSpan?.colSpan ?? 1;
    const rowSpan = defaultSpan?.rowSpan ?? 1;
    const slot = findFreeSlot(placements, colSpan, rowSpan);
    placements.push({ id: builtIn.id, col: slot.col, row: slot.row, colSpan, rowSpan });
    seen.add(builtIn.id);
  }

  return {
    version: BUTTON_LAYOUT_VERSION,
    snapToGrid: stored.snapToGrid !== false,
    placements,
    customButtons,
    hiddenBuiltInIds,
  };
}

// Im Standardlayout ausgeblendete Tasten (Medien, Energie) haben dort keine Platzierung mehr; ihre
// Groesse beim Wiedereinblenden kommt aus dem alten Layout.
function defaultSpanSource(
  defaultPlacements: readonly ButtonPlacement[],
): readonly ButtonPlacement[] {
  return defaultPlacements === DEFAULT_PLACEMENTS
    ? [...LEGACY_DEFAULT_PLACEMENTS, ...DEFAULT_PLACEMENTS]
    : defaultPlacements;
}

/** Standardgroesse einer eingebauten Taste, `undefined` fuer eine unbekannte. */
export function defaultSpanFor(
  id: string,
  defaultPlacements: readonly ButtonPlacement[] = DEFAULT_PLACEMENTS,
): ButtonPlacement | undefined {
  return (
    defaultPlacements.find((placement) => placement.id === id) ??
    defaultSpanSource(defaultPlacements).find((placement) => placement.id === id)
  );
}

/**
 * Das alte Standardlayout (bis v2.55) mit allen Medien- und Energietasten im Raster wird zum neuen,
 * aber nur, wenn keine eingebaute Taste verschoben, umgefaerbt oder ausgeblendet wurde - eigene
 * Tasten bleiben dabei stehen. Ein angepasstes Layout gehoert dem Nutzer und bleibt unveraendert.
 */
function migrateUntouchedLegacyDefault(stored: ButtonLayout): ButtonLayout {
  if (stored.hiddenBuiltInIds.length > 0 || !Array.isArray(stored.placements)) {
    return stored;
  }

  const builtInPlacements = stored.placements.filter(
    (placement) => typeof placement?.id === 'string' && !isCustomButtonId(placement.id),
  );
  const untouched =
    builtInPlacements.length === LEGACY_DEFAULT_PLACEMENTS.length &&
    LEGACY_DEFAULT_PLACEMENTS.every((legacy) =>
      builtInPlacements.some(
        (placement) =>
          placement.id === legacy.id &&
          placement.col === legacy.col &&
          placement.row === legacy.row &&
          placement.colSpan === legacy.colSpan &&
          placement.rowSpan === legacy.rowSpan &&
          (placement.color ?? null) === null,
      ),
    );

  if (!untouched) {
    return stored;
  }

  return {
    ...stored,
    placements: [
      ...DEFAULT_PLACEMENTS,
      ...stored.placements.filter((placement) => isCustomButtonId(placement.id)),
    ],
    hiddenBuiltInIds: DEFAULT_HIDDEN_BUILT_IN_IDS,
  };
}

export function parseStoredButtonLayout(rawValue: string | null): ButtonLayout {
  if (rawValue === null) {
    return DEFAULT_BUTTON_LAYOUT;
  }

  try {
    const parsedValue: unknown = JSON.parse(rawValue);

    return normalizeButtonLayout(parsedValue) ?? DEFAULT_BUTTON_LAYOUT;
  } catch {
    return DEFAULT_BUTTON_LAYOUT;
  }
}

export function normalizeButtonLayout(
  candidate: unknown,
  builtIns: readonly RemoteButtonConfig[] = BUILT_IN_BUTTONS,
  defaultPlacements: readonly ButtonPlacement[] = DEFAULT_PLACEMENTS,
): ButtonLayout | null {
  if (!isButtonLayoutLike(candidate) || candidate.version !== BUTTON_LAYOUT_VERSION) {
    return null;
  }

  return resolveButtonLayout(candidate, builtIns, defaultPlacements);
}

export function labelVisibleFor(button: RemoteButtonConfig): boolean {
  return button.showLabel !== false;
}

function isButtonLayoutLike(value: unknown): value is ButtonLayout {
  if (typeof value !== 'object' || value === null) {
    return false;
  }

  const candidate = value as Partial<ButtonLayout>;
  return (
    typeof candidate.version === 'number' &&
    Array.isArray(candidate.placements) &&
    Array.isArray(candidate.customButtons) &&
    Array.isArray(candidate.hiddenBuiltInIds)
  );
}

function isRemoteIcon(value: unknown): value is RemoteIcon {
  return typeof value === 'string' && (REMOTE_ICONS as readonly string[]).includes(value);
}

function clampInteger(value: number, min: number, max: number): number {
  if (!Number.isFinite(value)) {
    return min;
  }

  return Math.min(Math.max(Math.round(value), min), Math.max(min, max));
}

function clampNumber(value: number, min: number, max: number): number {
  if (!Number.isFinite(value)) {
    return min;
  }

  return Math.min(Math.max(value, min), Math.max(min, max));
}

function roundTo(value: number, decimals: number): number {
  const factor = 10 ** decimals;
  return Math.round(value * factor) / factor;
}
