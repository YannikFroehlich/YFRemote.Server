import { describe, expect, it } from 'vitest';
import { CustomButtonDefinition } from './button-layout';
import { ANDROID_BUILT_IN_BUTTONS, BUILT_IN_BUTTONS } from './remote-actions';
import { translate } from './translation';
import {
  findLaunchApp,
  matchVoiceCommand,
  normalizeVoicePhrase,
  VoiceCommandContext,
} from './voice-commands';

const FILMABEND_MACRO: CustomButtonDefinition = {
  id: 'custom:filmabend',
  label: 'Filmabend',
  icon: 'star',
  steps: [
    { action: { type: 'launch', name: 'Spotify' }, delayMs: 0 },
    { action: { type: 'volume', volume: 35 }, delayMs: 500 },
  ],
};

const MUTE_DISCORD_BUTTON: CustomButtonDefinition = {
  id: 'custom:discord-mute',
  label: 'Discord Mute',
  icon: 'mic',
  steps: [{ action: { type: 'hotkey', keys: ['CTRL', 'SHIFT', 'M'] }, delayMs: 0 }],
};

function createContext(overrides: Partial<VoiceCommandContext> = {}): VoiceCommandContext {
  return {
    customButtons: [FILMABEND_MACRO, MUTE_DISCORD_BUTTON],
    builtInButtons: BUILT_IN_BUTTONS,
    launchApps: ['Spotify', 'Google Chrome', 'VLC media player', 'OBS Studio', 'Discord'],
    platform: 'windows',
    translate: (key, params) => translate('de', key, params),
    ...overrides,
  };
}

describe('normalizeVoicePhrase', () => {
  it('lowercases, strips punctuation and collapses whitespace', () => {
    expect(normalizeVoicePhrase('  Öffne   Spotify!  ')).toBe('öffne spotify');
    expect(normalizeVoicePhrase('„Makro Filmabend.“')).toBe('makro filmabend');
    expect(normalizeVoicePhrase('Play/Pause')).toBe('play pause');
  });
});

describe('findLaunchApp', () => {
  const apps = ['Spotify', 'Google Chrome', 'VLC media player', 'OBS Studio', 'Spotify Web'];

  it('prefers exact matches over prefix and suffix word matches', () => {
    expect(findLaunchApp('Spotify', apps)).toBe('Spotify');
    expect(findLaunchApp('VLC', apps)).toBe('VLC media player');
    expect(findLaunchApp('OBS', apps)).toBe('OBS Studio');
    expect(findLaunchApp('Chrome', apps)).toBe('Google Chrome');
  });

  it('ignores single-character queries and partial-word substrings', () => {
    expect(findLaunchApp('S', apps)).toBeNull();
    expect(findLaunchApp('pot', apps)).toBeNull();
    expect(findLaunchApp('Unbekannt', apps)).toBeNull();
  });
});

describe('matchVoiceCommand', () => {
  it('matches the four examples from REMOTE-10', () => {
    const context = createContext();

    const openSpotify = matchVoiceCommand('Öffne Spotify', context);
    expect(openSpotify).toEqual({
      label: 'Spotify öffnen',
      steps: [{ action: { type: 'launch', name: 'Spotify' }, delayMs: 0 }],
      source: 'launch',
    });

    const louder = matchVoiceCommand('Lauter', context);
    expect(louder).toEqual({
      label: 'Lauter',
      steps: [{ action: { type: 'key', keys: ['VOLUME_UP'] }, delayMs: 0 }],
      confirm: undefined,
      source: 'button',
    });

    const lock = matchVoiceCommand('Sperren', context);
    expect(lock).toEqual({
      label: 'Sperren',
      steps: [{ action: { type: 'lock' }, delayMs: 0 }],
      confirm: undefined,
      source: 'button',
    });

    const macro = matchVoiceCommand('Makro Filmabend', context);
    expect(macro).toEqual({
      label: 'Filmabend',
      steps: FILMABEND_MACRO.steps,
      source: 'macro',
    });
  });

  it('matches custom buttons and macros directly, with macro phrasing, or with start verbs', () => {
    const context = createContext();

    expect(matchVoiceCommand('Filmabend', context)?.steps).toEqual(FILMABEND_MACRO.steps);
    expect(matchVoiceCommand('Starte das Makro Filmabend', context)?.steps).toEqual(
      FILMABEND_MACRO.steps,
    );
    expect(matchVoiceCommand('Führe Makro Filmabend aus', context)?.steps).toEqual(
      FILMABEND_MACRO.steps,
    );
    expect(matchVoiceCommand('Starte Filmabend', context)?.steps).toEqual(FILMABEND_MACRO.steps);
    expect(matchVoiceCommand('Discord Mute', context)?.steps).toEqual(MUTE_DISCORD_BUTTON.steps);
    expect(matchVoiceCommand('Button Discord Mute', context)?.steps).toEqual(
      MUTE_DISCORD_BUTTON.steps,
    );
  });

  it('returns null for an unknown explicit macro instead of falling back', () => {
    expect(matchVoiceCommand('Makro GibtEsNicht', createContext())).toBeNull();
  });

  it('matches launch commands in German and English and returns null for unknown apps', () => {
    const context = createContext();

    expect(matchVoiceCommand('Spotify öffnen', context)?.steps).toEqual([
      { action: { type: 'launch', name: 'Spotify' }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Open Chrome', context)?.steps).toEqual([
      { action: { type: 'launch', name: 'Google Chrome' }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Launch OBS', context)?.steps).toEqual([
      { action: { type: 'launch', name: 'OBS Studio' }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Öffne UnbekannteApp', context)).toBeNull();
  });

  it('matches built-in buttons and synonyms without confusing restart with app launch', () => {
    const context = createContext();

    expect(matchVoiceCommand('Leiser', context)?.steps).toEqual([
      { action: { type: 'key', keys: ['VOLUME_DOWN'] }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Ton aus', context)?.steps).toEqual([
      { action: { type: 'key', keys: ['VOLUME_MUTE'] }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Pause', context)?.steps).toEqual([
      { action: { type: 'key', keys: ['MEDIA_PLAY_PAUSE'] }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Nächstes Lied', context)?.steps).toEqual([
      { action: { type: 'key', keys: ['MEDIA_NEXT'] }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Tab schließen', context)?.steps).toEqual([
      { action: { type: 'hotkey', keys: ['CTRL', 'W'] }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Bildschirm aus', context)?.steps).toEqual([
      { action: { type: 'displayOff' }, delayMs: 0 },
    ]);

    const restart = matchVoiceCommand('Rechner neu starten', context);
    expect(restart?.steps).toEqual([{ action: { type: 'restart' }, delayMs: 0 }]);
    expect(restart?.confirm).toBe('button.restart.confirm');

    const shutdown = matchVoiceCommand('Herunterfahren', context);
    expect(shutdown?.steps).toEqual([{ action: { type: 'shutdown' }, delayMs: 0 }]);
    expect(shutdown?.confirm).toBe('button.shutdown.confirm');

    expect(matchVoiceCommand('Wiedergabe starten', context)?.steps).toEqual([
      { action: { type: 'key', keys: ['MEDIA_PLAY_PAUSE'] }, delayMs: 0 },
    ]);
  });

  it('respects Android built-in actions and skips PC-only commands on Android', () => {
    const androidContext = createContext({
      builtInButtons: ANDROID_BUILT_IN_BUTTONS,
      platform: 'android',
    });

    expect(matchVoiceCommand('Sperren', androidContext)?.steps).toEqual([
      { action: { type: 'sleep' }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Home', androidContext)?.steps).toEqual([
      { action: { type: 'key', keys: ['WIN'] }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Herunterfahren', androidContext)).toBeNull();
    expect(matchVoiceCommand('Tab schließen', androidContext)).toBeNull();
    expect(matchVoiceCommand('Helligkeit 50', androidContext)).toBeNull();
    expect(matchVoiceCommand('Mikrofon stumm', androidContext)).toBeNull();
    expect(matchVoiceCommand('Timer 10 Minuten', androidContext)).toBeNull();
  });

  it('matches parametric volume, brightness, mic mute, and shutdown timer commands', () => {
    const context = createContext();

    expect(matchVoiceCommand('Lautstärke auf 50 Prozent', context)?.steps).toEqual([
      { action: { type: 'volume', volume: 50 }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Volume 80%', context)?.steps).toEqual([
      { action: { type: 'volume', volume: 80 }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Lautstärke 150', context)).toBeNull();

    expect(matchVoiceCommand('Helligkeit 40', context)?.steps).toEqual([
      { action: { type: 'brightness', value: 40 }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Mikrofon stumm', context)?.steps).toEqual([
      { action: { type: 'micMute', muted: true }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Mikrofon an', context)?.steps).toEqual([
      { action: { type: 'micMute', muted: false }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Mikrofon umschalten', context)?.steps).toEqual([
      { action: { type: 'micMute' }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Timer 30 Minuten', context)?.steps).toEqual([
      { action: { type: 'shutdownTimer', minutes: 30 }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('In einer halben Stunde herunterfahren', context)?.steps).toEqual([
      { action: { type: 'shutdownTimer', minutes: 30 }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('In 2 Stunden herunterfahren', context)?.steps).toEqual([
      { action: { type: 'shutdownTimer', minutes: 120 }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Ruhemodus in 15 Minuten', context)?.steps).toEqual([
      { action: { type: 'shutdownTimer', minutes: 15, power: 'sleep' }, delayMs: 0 },
    ]);
    expect(matchVoiceCommand('Timer abbrechen', context)?.steps).toEqual([
      { action: { type: 'shutdownTimer', minutes: 0 }, delayMs: 0 },
    ]);
    // "Timer" allein ohne Zeitangabe darf keinen Timer starten.
    expect(matchVoiceCommand('Timer', context)).toBeNull();
  });

  it('returns null for unknown or empty speech without triggering any action', () => {
    const context = createContext();

    expect(matchVoiceCommand('', context)).toBeNull();
    expect(matchVoiceCommand('   ...  ', context)).toBeNull();
    expect(matchVoiceCommand('Hallo wie geht es dir', context)).toBeNull();
    expect(matchVoiceCommand('Mach mir einen Kaffee', context)).toBeNull();
  });
});
