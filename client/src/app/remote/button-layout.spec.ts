import { describe, expect, it } from 'vitest';
import {
  BUTTON_LAYOUT_VERSION,
  clampPlacement,
  DEFAULT_BUTTON_LAYOUT,
  defaultSpanFor,
  findFreeSlot,
  LAYOUT_COLUMNS,
  MAX_MACRO_STEPS,
  normalizeCustomButtonDefinition,
  normalizeMacroStep,
  overlaps,
  parseStoredButtonLayout,
  resolveButtonLayout,
  resolveButtonSteps,
  snapPlacement,
} from './button-layout';
import { BUILT_IN_BUTTONS } from './remote-actions';
import { RemoteButtonConfig } from './remote.models';

describe('button-layout', () => {
  it('places or hides every built-in button exactly once in the default layout', () => {
    const ids = [
      ...DEFAULT_BUTTON_LAYOUT.placements.map((placement) => placement.id),
      ...DEFAULT_BUTTON_LAYOUT.hiddenBuiltInIds,
    ];

    expect(new Set(ids).size).toBe(ids.length);
    expect(ids.sort()).toEqual(BUILT_IN_BUTTONS.map((button) => button.id).sort());
  });

  it('keeps a real default size for the buttons the default layout hides', () => {
    for (const id of DEFAULT_BUTTON_LAYOUT.hiddenBuiltInIds) {
      expect(defaultSpanFor(id)).toBeDefined();
    }
  });

  describe('parseStoredButtonLayout', () => {
    it('falls back to the default layout for null, malformed JSON, or the wrong version', () => {
      expect(parseStoredButtonLayout(null)).toEqual(DEFAULT_BUTTON_LAYOUT);
      expect(parseStoredButtonLayout('{')).toEqual(DEFAULT_BUTTON_LAYOUT);
      expect(parseStoredButtonLayout('"just a string"')).toEqual(DEFAULT_BUTTON_LAYOUT);
      expect(
        parseStoredButtonLayout(JSON.stringify({ ...DEFAULT_BUTTON_LAYOUT, version: 99 })),
      ).toEqual(DEFAULT_BUTTON_LAYOUT);
    });

    it('drops placements referencing unknown ids', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [{ id: 'ghost', col: 0, row: 0, colSpan: 1, rowSpan: 1 }],
        customButtons: [],
        hiddenBuiltInIds: [],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));

      expect(resolved.placements.some((placement) => placement.id === 'ghost')).toBe(false);
      // missing built-ins get auto-placed instead of silently disappearing
      expect(resolved.placements.length).toBe(BUILT_IN_BUTTONS.length);
    });

    it('drops placements with non-finite coordinates', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [{ id: 'up', col: Number.NaN, row: 0, colSpan: 1, rowSpan: 1 }],
        customButtons: [],
        hiddenBuiltInIds: [],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));
      const upPlacement = resolved.placements.find((placement) => placement.id === 'up');

      expect(upPlacement).toBeDefined();
      expect(Number.isFinite(upPlacement?.col)).toBe(true);
    });

    it('preserves fractional coordinates when snap is off', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: false,
        // colSpan/rowSpan matchen 'up's echte Default-Größe: ein eingebauter Button ist in der
        // UI nie 1x1 verkleinerbar, sonst behandelt resolveButtonLayout diese Platzierung als
        // Altlast einer (inzwischen behobenen) Notlösung und platziert sie neu.
        placements: [{ id: 'up', col: 2.37, row: 1.5, colSpan: 3, rowSpan: 2 }],
        customButtons: [],
        hiddenBuiltInIds: [],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));
      const upPlacement = resolved.placements.find((placement) => placement.id === 'up');

      expect(upPlacement?.col).toBeCloseTo(2.37);
      expect(upPlacement?.row).toBeCloseTo(1.5);
    });

    it('respects hiddenBuiltInIds instead of re-adding a hidden built-in', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: DEFAULT_BUTTON_LAYOUT.placements.filter((p) => p.id !== 'mute'),
        customButtons: [],
        hiddenBuiltInIds: ['mute'],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));

      expect(resolved.placements.some((placement) => placement.id === 'mute')).toBe(false);
      expect(resolved.hiddenBuiltInIds).toContain('mute');
    });

    it('auto-places a built-in that is neither placed nor hidden (new app version)', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: DEFAULT_BUTTON_LAYOUT.placements.filter((p) => p.id !== 'mute'),
        customButtons: [],
        hiddenBuiltInIds: [],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));

      expect(resolved.placements.some((placement) => placement.id === 'mute')).toBe(true);
    });

    it('drops a custom button with an unsupported key, keeping its placement out too', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [{ id: 'custom:1', col: 0, row: 12, colSpan: 3, rowSpan: 2 }],
        customButtons: [
          { id: 'custom:1', label: 'Test', icon: null, action: { type: 'key', keys: ['INSERT'] } },
        ],
        hiddenBuiltInIds: [],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));

      expect(resolved.customButtons).toEqual([]);
      expect(resolved.placements.some((placement) => placement.id === 'custom:1')).toBe(false);
    });

    it('drops a custom button with an empty label', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [],
        customButtons: [
          { id: 'custom:1', label: '  ', icon: null, action: { type: 'key', keys: ['A'] } },
        ],
        hiddenBuiltInIds: [],
      };

      expect(parseStoredButtonLayout(JSON.stringify(stored)).customButtons).toEqual([]);
    });

    it('keeps a valid custom button and its placement', () => {
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [{ id: 'custom:1', col: 0, row: 12, colSpan: 3, rowSpan: 2 }],
        customButtons: [
          {
            id: 'custom:1',
            label: 'Speichern',
            icon: 'key',
            action: { type: 'hotkey', keys: ['CTRL', 'S'] },
          },
        ],
        hiddenBuiltInIds: [],
      };

      const resolved = parseStoredButtonLayout(JSON.stringify(stored));

      expect(resolved.customButtons).toHaveLength(1);
      expect(resolved.placements.some((placement) => placement.id === 'custom:1')).toBe(true);
    });
  });

  describe('clampPlacement', () => {
    it('clamps a placement that runs past the right edge back into the canvas', () => {
      const clamped = clampPlacement({ id: 'x', col: 99, row: 0, colSpan: 3, rowSpan: 1 });
      expect(clamped.col).toBe(LAYOUT_COLUMNS - 3);
    });

    it('clamps colSpan to at most the column count', () => {
      const clamped = clampPlacement({ id: 'x', col: 0, row: 0, colSpan: 99, rowSpan: 1 });
      expect(clamped.colSpan).toBe(LAYOUT_COLUMNS);
    });

    it('never returns a colSpan below 1', () => {
      const clamped = clampPlacement({ id: 'x', col: 0, row: 0, colSpan: 0, rowSpan: 0 });
      expect(clamped.colSpan).toBeGreaterThanOrEqual(1);
      expect(clamped.rowSpan).toBeGreaterThanOrEqual(1);
    });
  });

  describe('snapPlacement', () => {
    it('rounds fractional coordinates to whole cells', () => {
      expect(snapPlacement({ id: 'x', col: 2.6, row: 1.4, colSpan: 1, rowSpan: 1 })).toEqual({
        id: 'x',
        col: 3,
        row: 1,
        colSpan: 1,
        rowSpan: 1,
      });
    });
  });

  describe('overlaps / findFreeSlot', () => {
    it('detects overlapping rectangles', () => {
      const a = { id: 'a', col: 0, row: 0, colSpan: 2, rowSpan: 2 };
      const b = { id: 'b', col: 1, row: 1, colSpan: 2, rowSpan: 2 };
      const c = { id: 'c', col: 5, row: 5, colSpan: 1, rowSpan: 1 };

      expect(overlaps(a, b)).toBe(true);
      expect(overlaps(a, c)).toBe(false);
    });

    it('finds a slot that does not overlap existing placements', () => {
      const existing = [{ id: 'a', col: 0, row: 0, colSpan: LAYOUT_COLUMNS, rowSpan: 2 }];
      const slot = findFreeSlot(existing, 3, 2);

      const candidate = { id: '', col: slot.col, row: slot.row, colSpan: 3, rowSpan: 2 };
      expect(existing.some((placement) => overlaps(placement, candidate))).toBe(false);
    });
  });

  it('keeps "hold" only for a button with exactly one key step', () => {
    const key = { action: { type: 'key', keys: ['C'] }, delayMs: 0 };
    const hold = (steps: unknown[], value: unknown = true) =>
      normalizeCustomButtonDefinition({ id: 'custom:a', label: 'A', steps, hold: value })?.hold;

    expect(hold([key])).toBe(true);
    expect(hold([key], 'yes')).toBeUndefined();
    expect(hold([key, key])).toBeUndefined();
    expect(hold([{ action: { type: 'text', text: 'x' }, delayMs: 0 }])).toBeUndefined();
  });

  describe('normalizeCustomButtonDefinition', () => {
    it('accepts a valid candidate using the legacy single-action format', () => {
      const result = normalizeCustomButtonDefinition({
        id: 'custom:1',
        label: 'Speichern',
        icon: 'key',
        action: { keys: ['ctrl', 's'] },
      });

      expect(result).toEqual({
        id: 'custom:1',
        label: 'Speichern',
        icon: 'key',
        steps: [{ action: { type: 'hotkey', keys: ['CTRL', 'S'] }, delayMs: 0 }],
      });
    });

    it('accepts a valid candidate using the multi-step macro format', () => {
      const result = normalizeCustomButtonDefinition({
        id: 'custom:1',
        label: 'Makro',
        icon: 'key',
        steps: [
          { action: { type: 'hotkey', keys: ['WIN'] }, delayMs: 0 },
          { action: { type: 'text', text: 'notepad' }, delayMs: 300.6 },
          { action: { type: 'key', keys: ['ENTER'] }, delayMs: -5 },
        ],
      });

      expect(result).toEqual({
        id: 'custom:1',
        label: 'Makro',
        icon: 'key',
        steps: [
          { action: { type: 'key', keys: ['WIN'] }, delayMs: 0 },
          { action: { type: 'text', text: 'notepad' }, delayMs: 301 },
          { action: { type: 'key', keys: ['ENTER'] }, delayMs: 0 },
        ],
      });
    });

    it('accepts a mouseClick step', () => {
      const result = normalizeCustomButtonDefinition({
        id: 'custom:1',
        label: 'Klick',
        icon: 'key',
        steps: [{ action: { type: 'mouseClick', button: 'right' }, delayMs: 0 }],
      });

      expect(result).toEqual({
        id: 'custom:1',
        label: 'Klick',
        icon: 'key',
        steps: [{ action: { type: 'mouseClick', button: 'right' }, delayMs: 0 }],
      });
    });

    it('drops invalid steps but keeps the valid ones', () => {
      const result = normalizeCustomButtonDefinition({
        id: 'custom:1',
        label: 'Gemischt',
        icon: 'key',
        steps: [
          { action: { type: 'key', keys: ['A'] }, delayMs: 0 },
          { action: { type: 'key', keys: ['INSERT'] }, delayMs: 0 },
          { action: { type: 'mouseClick', button: 'up' }, delayMs: 0 },
          'not an object',
        ],
      });

      expect(result?.steps).toEqual([{ action: { type: 'key', keys: ['A'] }, delayMs: 0 }]);
    });

    it('rejects an empty steps array, falling back to no legacy action', () => {
      expect(
        normalizeCustomButtonDefinition({
          id: 'custom:1',
          label: 'Leer',
          icon: 'key',
          steps: [],
        }),
      ).toBeNull();
    });

    it('caps the number of steps at MAX_MACRO_STEPS', () => {
      const steps = Array.from({ length: 20 }, () => ({
        action: { type: 'key', keys: ['A'] },
        delayMs: 0,
      }));

      const result = normalizeCustomButtonDefinition({
        id: 'custom:1',
        label: 'Viele',
        icon: 'key',
        steps,
      });

      expect(result?.steps).toHaveLength(MAX_MACRO_STEPS);
    });

    it('rejects a candidate whose id is not a custom id', () => {
      expect(
        normalizeCustomButtonDefinition({
          id: 'up',
          label: 'X',
          icon: null,
          action: { keys: ['A'] },
        }),
      ).toBeNull();
    });

    it('rejects a label longer than the maximum length', () => {
      expect(
        normalizeCustomButtonDefinition({
          id: 'custom:1',
          label: 'A very long label indeed',
          icon: null,
          action: { keys: ['A'] },
        }),
      ).toBeNull();
    });
  });

  describe('normalizeMacroStep (Voicemeeter)', () => {
    it('keeps Voicemeeter switches with toggle, on or off and gain in range', () => {
      for (const action of [
        { type: 'voicemeeterParameter', parameter: 'Strip[3].Mute' },
        { type: 'voicemeeterParameter', parameter: 'Strip[0].A1', value: 1 },
        { type: 'voicemeeterParameter', parameter: 'Bus[0].Mute', value: 0 },
        { type: 'voicemeeterParameter', parameter: 'Strip[3].Gain', value: -10.5 },
        { type: 'voicemeeterParameter', parameter: 'Bus[1].Gain', value: 12 },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toEqual({ action, delayMs: 0 });
      }
    });

    it('drops foreign parameters and odd values', () => {
      for (const action of [
        { type: 'voicemeeterParameter', parameter: 'Strip[3].Gain' },
        { type: 'voicemeeterParameter', parameter: 'Strip[3].Gain', value: 13 },
        { type: 'voicemeeterParameter', parameter: 'Command.Shutdown', value: 1 },
        { type: 'voicemeeterParameter', parameter: 'Bus[0].A1' },
        { type: 'voicemeeterParameter', parameter: 'Strip[3].Mute', value: 0.5 },
        { type: 'voicemeeterParameter' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toBeNull();
      }
    });
  });

  describe('normalizeMacroStep (app volume)', () => {
    it('keeps app steps by name with toggle, mute or volume', () => {
      for (const action of [
        { type: 'appVolume', name: 'Spotify' },
        { type: 'appVolume', name: 'Discord', muted: true },
        { type: 'appVolume', name: 'Google Chrome', volume: 30 },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toEqual({ action, delayMs: 0 });
      }
      expect(
        normalizeMacroStep({ action: { type: 'appVolume', name: '  Spotify ' }, delayMs: 0 }),
      ).toEqual({ action: { type: 'appVolume', name: 'Spotify' }, delayMs: 0 });
    });

    it('drops app steps by id, without name or with odd values', () => {
      for (const action of [
        { type: 'appVolume', id: '4711', muted: true },
        { type: 'appVolume', name: '   ' },
        { type: 'appVolume', name: 'x'.repeat(101) },
        { type: 'appVolume', name: 'Spotify', volume: 101 },
        { type: 'appVolume', name: 'Spotify', volume: 12.5 },
        { type: 'appVolume', name: 'Spotify', muted: 'yes' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toBeNull();
      }
    });
  });

  describe('normalizeMacroStep (OBS)', () => {
    it('keeps scene, output and mute steps as the server allows them', () => {
      for (const action of [
        { type: 'obsScene', name: 'Live' },
        { type: 'obsStream' },
        { type: 'obsStream', mode: 'stop' },
        { type: 'obsRecord', mode: 'togglePause' },
        { type: 'obsReplay', mode: 'save' },
        { type: 'obsVirtualCam', mode: 'start' },
        { type: 'obsMute', name: 'Mic/Aux' },
        { type: 'obsMute', name: 'Mic/Aux', muted: false },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toEqual({ action, delayMs: 0 });
      }
    });

    it('drops steps without a name or with modes the output does not have', () => {
      for (const action of [
        { type: 'obsScene', name: '  ' },
        { type: 'obsScene', name: 'x'.repeat(257) },
        { type: 'obsStream', mode: 'pause' },
        { type: 'obsReplay', mode: 'pause' },
        { type: 'obsVirtualCam', mode: 'save' },
        { type: 'obsMute', name: 'Mic/Aux', muted: 'yes' },
        { type: 'obsMute' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toBeNull();
      }
    });
  });

  describe('normalizeMacroStep (Home Assistant)', () => {
    it('keeps switching and brightness steps', () => {
      for (const action of [
        { type: 'homeAssistant', id: 'light.sofa', name: 'Sofa' },
        { type: 'homeAssistant', id: 'switch.tv', mode: 'off' },
        { type: 'homeAssistant', id: 'light.sofa', value: 30 },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toEqual({ action, delayMs: 0 });
      }
    });

    it('drops other domains, modes and brightness values', () => {
      for (const action of [
        { type: 'homeAssistant' },
        { type: 'homeAssistant', id: 'lock.haustuer' },
        { type: 'homeAssistant', id: 'light.sofa/../x' },
        { type: 'homeAssistant', id: 'light.sofa', mode: 'explode' },
        { type: 'homeAssistant', id: 'light.sofa', value: 0 },
        { type: 'homeAssistant', id: 'switch.tv', value: 50 },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toBeNull();
      }
    });
  });

  describe('normalizeMacroStep (PC)', () => {
    it('keeps the PC steps as the server allows them', () => {
      for (const action of [
        { type: 'audioOutput', name: 'TV (NVIDIA High Definition Audio)' },
        { type: 'displayMode', mode: 'external' },
        { type: 'powerMode', mode: 'performance' },
        { type: 'brightness', value: 0 },
        { type: 'micMute' },
        { type: 'micMute', muted: false },
        { type: 'lock' },
        { type: 'displayOff' },
        { type: 'notifyDevices', text: 'Render fertig' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toEqual({ action, delayMs: 0 });
      }
    });

    it('drops odd values and power actions that ask for confirmation', () => {
      for (const action of [
        { type: 'audioOutput', id: '{0.0.0}.{tv}' },
        { type: 'audioOutput', name: ' ' },
        { type: 'displayMode', mode: 'mirror' },
        { type: 'powerMode' },
        { type: 'brightness', value: 101 },
        { type: 'brightness', value: 12.5 },
        { type: 'micMute', muted: 'yes' },
        { type: 'notifyDevices', text: '' },
        { type: 'shutdown' },
        { type: 'restart' },
        { type: 'sleep' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toBeNull();
      }
    });
  });

  describe('normalizeMacroStep (launch)', () => {
    it('keeps app names and http(s) addresses', () => {
      for (const action of [
        { type: 'launch', name: 'Spotify' },
        { type: 'launch', url: 'https://www.youtube.com/watch?v=1' },
        { type: 'launch', url: 'http://192.168.1.10:8080' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toEqual({ action, delayMs: 0 });
      }
    });

    it('drops other schemes, plain words and empty names', () => {
      for (const action of [
        { type: 'launch', url: 'file:///C:/Windows/System32/calc.exe' },
        { type: 'launch', url: 'javascript:alert(1)' },
        { type: 'launch', url: 'youtube.com' },
        { type: 'launch', name: '  ' },
        { type: 'launch' },
      ]) {
        expect(normalizeMacroStep({ action, delayMs: 0 })).toBeNull();
      }
    });
  });

  describe('resolveButtonLayout', () => {
    it('is idempotent: resolving an already-resolved layout changes nothing', () => {
      const once = resolveButtonLayout(DEFAULT_BUTTON_LAYOUT);
      const twice = resolveButtonLayout(once);
      expect(twice).toEqual(once);
    });

    it('re-places a built-in stuck at a stale 1x1 auto-placement at its real default size', () => {
      // Reproduziert den Bug: eine fruehere Notloesung platzierte neue eingebaute Buttons immer
      // 1x1 statt mit ihrer DEFAULT_PLACEMENTS-Groesse - so ein gespeicherter Zustand muss sich
      // beim Laden selbst heilen, nicht winzig bleiben.
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [{ id: 'sleep', col: 0, row: 0, colSpan: 1, rowSpan: 1 }],
        customButtons: [],
        hiddenBuiltInIds: [],
      };

      const resolved = resolveButtonLayout(stored);
      const sleepPlacement = resolved.placements.find((placement) => placement.id === 'sleep');

      expect(sleepPlacement).toMatchObject({ colSpan: 4, rowSpan: 2 });
    });

    it('drops duplicate placements for the same id, keeping the first', () => {
      const builtIns: readonly RemoteButtonConfig[] = [
        { id: 'a', label: 'A', ariaLabel: 'A', icon: 'key' },
      ];
      const stored = {
        version: BUTTON_LAYOUT_VERSION,
        snapToGrid: true,
        placements: [
          { id: 'a', col: 0, row: 0, colSpan: 1, rowSpan: 1 },
          { id: 'a', col: 5, row: 5, colSpan: 1, rowSpan: 1 },
        ],
        customButtons: [],
        hiddenBuiltInIds: [],
      };

      const resolved = resolveButtonLayout(stored, builtIns);
      expect(resolved.placements).toHaveLength(1);
      expect(resolved.placements[0]).toMatchObject({ col: 0, row: 0 });
    });
  });

  describe('resolveButtonSteps', () => {
    it('wraps a single-action button (built-ins) into a one-step sequence', () => {
      expect(
        resolveButtonSteps({
          id: 'x',
          label: 'X',
          ariaLabel: 'X',
          icon: 'key',
          action: { type: 'key', keys: ['ENTER'] },
        }),
      ).toEqual([{ action: { type: 'key', keys: ['ENTER'] }, delayMs: 0 }]);
    });

    it('prefers steps over a plain action when both are present', () => {
      const steps = [{ action: { type: 'key' as const, keys: ['A'] }, delayMs: 0 }];
      expect(
        resolveButtonSteps({
          id: 'x',
          label: 'X',
          ariaLabel: 'X',
          icon: 'key',
          action: { type: 'key', keys: ['ENTER'] },
          steps,
        }),
      ).toBe(steps);
    });

    it('returns an empty sequence for a button with neither action nor steps', () => {
      expect(resolveButtonSteps({ id: 'x', label: 'X', ariaLabel: 'X', icon: 'key' })).toEqual([]);
    });
  });
});
