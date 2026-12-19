import { CustomButtonDefinition, resolveButtonSteps } from './button-layout';
import { POWER_MENU_ID } from './remote-actions';
import {
  MacroStep,
  RemoteAction,
  RemoteButtonConfig,
  ServerPlatform,
  TimerPower,
} from './remote.models';
import { translate } from './translation';

export type VoiceCommandSource = 'macro' | 'button' | 'launch' | 'action';

export interface VoiceCommandMatch {
  readonly label: string;
  readonly steps: readonly MacroStep[];
  readonly confirm?: string;
  readonly source: VoiceCommandSource;
}

export interface VoiceCommandContext {
  readonly customButtons: readonly CustomButtonDefinition[];
  readonly builtInButtons: readonly RemoteButtonConfig[];
  readonly launchApps: readonly string[];
  readonly platform: ServerPlatform | null;
  readonly translate: (key: string, params?: Record<string, string | number>) => string;
}

const MAX_TIMER_MINUTES = 1440;

const NUMBER_WORDS: Readonly<Record<string, number>> = {
  null: 0,
  zero: 0,
  ein: 1,
  eine: 1,
  einem: 1,
  einen: 1,
  einer: 1,
  eins: 1,
  a: 1,
  an: 1,
  one: 1,
  zwei: 2,
  two: 2,
  drei: 3,
  three: 3,
  vier: 4,
  four: 4,
  fünf: 5,
  fuenf: 5,
  five: 5,
  sechs: 6,
  six: 6,
  sieben: 7,
  seven: 7,
  acht: 8,
  eight: 8,
  neun: 9,
  nine: 9,
  zehn: 10,
  ten: 10,
  fünfzehn: 15,
  fuenfzehn: 15,
  fifteen: 15,
  zwanzig: 20,
  twenty: 20,
  dreißig: 30,
  dreissig: 30,
  thirty: 30,
  vierzig: 40,
  forty: 40,
  fünfzig: 50,
  fuenfzig: 50,
  fifty: 50,
  sechzig: 60,
  sixty: 60,
  siebzig: 70,
  seventy: 70,
  achtzig: 80,
  eighty: 80,
  neunzig: 90,
  ninety: 90,
  hundert: 100,
  hundred: 100,
};

/** Zusaetzliche gesprochene Formulierungen (DE/EN) fuer eingebaute Buttons. Die offiziellen
 *  Button-Beschriftungen und ariaLabels beider Sprachen werden automatisch ergaenzt. */
const BUILT_IN_SYNONYMS: Readonly<Record<string, readonly string[]>> = {
  up: ['oben', 'cursor hoch'],
  down: ['unten', 'cursor runter'],
  left: ['cursor links'],
  right: ['cursor rechts'],
  ok: ['okay', 'bestätigen', 'enter', 'confirm'],
  back: ['escape', 'esc', 'abbrechen'],
  fullscreen: ['vollbildmodus', 'vollbild an', 'vollbild aus', 'full screen'],
  home: ['startbildschirm', 'home screen'],
  recents: ['letzte apps', 'app übersicht'],
  'previous-tab': ['letzter tab', 'tab links'],
  'next-tab': ['tab rechts'],
  'close-tab': ['tab zu', 'schließe tab', 'schliesse tab'],
  'restore-tab': ['tab öffnen', 'tab oeffnen', 'geschlossenen tab öffnen'],
  'play-pause': [
    'pause',
    'pausieren',
    'weiter',
    'abspielen',
    'wiedergabe',
    'wiedergabe starten',
    'wiedergabe pausieren',
    'fortsetzen',
    'musik an',
    'musik aus',
    'resume',
    'play music',
    'pause music',
  ],
  'volume-up': [
    'lautstärke hoch',
    'lautstaerke hoch',
    'lautstärke erhöhen',
    'ton lauter',
    'musik lauter',
    'mehr lautstärke',
    'turn up',
    'turn it up',
    'increase volume',
  ],
  'volume-down': [
    'lautstärke runter',
    'lautstaerke runter',
    'lautstärke verringern',
    'ton leiser',
    'musik leiser',
    'weniger lautstärke',
    'turn down',
    'turn it down',
    'decrease volume',
  ],
  mute: [
    'stummschalten',
    'stumm schalten',
    'ton aus',
    'ton an',
    'lautlos',
    'unmute',
    'mute audio',
    'toggle mute',
  ],
  'previous-track': [
    'vorheriges lied',
    'vorheriger song',
    'letztes lied',
    'letzter titel',
    'previous song',
  ],
  'next-track': [
    'nächstes lied',
    'naechstes lied',
    'nächster song',
    'naechster song',
    'nächstes video',
    'überspringen',
    'ueberspringen',
    'skip',
    'next song',
  ],
  stop: ['stoppen', 'anhalten'],
  'lock-screen': ['pc sperren', 'computer sperren', 'bildschirm sperren', 'lock screen', 'lock pc'],
  lock: ['gerät sperren', 'geraet sperren', 'handy sperren', 'lock screen'],
  'display-off': [
    'monitor aus',
    'monitor ausschalten',
    'display aus',
    'display off',
    'turn off display',
  ],
  sleep: ['energiesparen', 'standby', 'pc schlafen', 'schlafmodus', 'sleep mode', 'go to sleep'],
  restart: ['neu starten', 'pc neu starten', 'computer neu starten', 'reboot'],
  shutdown: [
    'pc herunterfahren',
    'computer herunterfahren',
    'ausschalten',
    'pc ausschalten',
    'shutdown',
    'power off',
  ],
};

const MACRO_PATTERNS: readonly RegExp[] = [
  /^(?:starte|führe|fuehre|aktiviere|run|execute|start)\s+(?:das\s+)?(?:makro|macro)\s+(.+?)(?:\s+aus)?$/,
  /^(?:makro|macro)\s+(.+?)(?:\s+(?:starten|ausführen|ausfuehren|run|start))?$/,
];

const LAUNCH_PREFIX_PATTERN = /^(?:öffne|oeffne|starte|open|launch|start)\s+(.+)$/;
const LAUNCH_SUFFIX_PATTERN = /^(.+?)\s+(?:öffnen|oeffnen|starten|aufmachen)$/;
const BUTTON_PREFIX_PATTERN = /^(?:button|taste|drücke|druecke|press)\s+(.+)$/;

const VOLUME_PATTERN =
  /^(?:lautstärke|lautstaerke|ton|volume|set volume)(?:\s+(?:auf|to))?\s+(\S+?)(?:\s*(?:%|prozent|percent))?$/;
const BRIGHTNESS_PATTERN =
  /^(?:helligkeit|bildschirmhelligkeit|brightness|set brightness)(?:\s+(?:auf|to))?\s+(\S+?)(?:\s*(?:%|prozent|percent))?$/;

const MIC_MUTE_ON: ReadonlySet<string> = new Set([
  'mikrofon stumm',
  'mikro stumm',
  'mikrofon stummschalten',
  'mikrofon aus',
  'mikro aus',
  'mute mic',
  'mute microphone',
]);
const MIC_MUTE_OFF: ReadonlySet<string> = new Set([
  'mikrofon an',
  'mikro an',
  'mikrofon ein',
  'mikro ein',
  'mikrofon aktivieren',
  'unmute mic',
  'unmute microphone',
]);
const MIC_MUTE_TOGGLE: ReadonlySet<string> = new Set([
  'mikrofon umschalten',
  'mikro umschalten',
  'toggle mic',
  'toggle microphone',
]);

const TIMER_CANCEL: ReadonlySet<string> = new Set([
  'timer abbrechen',
  'timer aus',
  'timer stoppen',
  'herunterfahren abbrechen',
  'shutdown timer abbrechen',
  'cancel timer',
  'stop timer',
]);

/** Vereinheitlicht gesprochenen Text fuer den Vergleich: kleingeschrieben, ohne Satzzeichen und
 *  mit einfachen Leerzeichen. */
export function normalizeVoicePhrase(text: string): string {
  return text
    .replace(/[.,!?;:"'„“‚‘()[\]{}/\\–—-]+/g, ' ')
    .replace(/\s+/g, ' ')
    .trim()
    .toLocaleLowerCase('de-DE');
}

/** Ordnet eine erkannte Sprachaeusserung einem Button, Makro, einer eingebauten Aktion oder einer
 *  startbaren App zu. Unbekannte Befehle liefern immer `null` (keine Aktion). */
export function matchVoiceCommand(
  transcript: string,
  context: VoiceCommandContext,
): VoiceCommandMatch | null {
  const phrase = normalizeVoicePhrase(transcript);
  if (phrase.length === 0) {
    return null;
  }

  // 1. Direkter Treffer auf einen eigenen Button / ein eigenes Makro (inkl. exaktem Namen).
  const directCustom = matchCustomButton(phrase, context.customButtons);
  if (directCustom !== null) {
    return directCustom;
  }

  // 2. Expliziter Makro-Befehl ("Makro Filmabend"): nur eigene Buttons/Makros, sonst keine Aktion.
  for (const pattern of MACRO_PATTERNS) {
    const match = pattern.exec(phrase);
    if (match !== null) {
      const target = match[1].trim();
      const custom = matchCustomButton(target, context.customButtons);
      return custom === null ? null : { ...custom, source: 'macro' };
    }
  }

  // 3. Eingebaute Buttons und parametrische Aktionen (vor Launch-Suffixen, damit z. B.
  //    "Rechner neu starten" oder "Wiedergabe starten" nicht als App-Start gedeutet wird).
  const builtIn = matchBuiltInButton(phrase, context.builtInButtons, context.translate);
  if (builtIn !== null) {
    return builtIn;
  }

  const parametric = matchParametricAction(phrase, context);
  if (parametric !== null) {
    return parametric;
  }

  // 4. App starten ("Öffne Spotify", "Spotify öffnen", "Starte Filmabend").
  const launchTarget = extractLaunchTarget(phrase);
  if (launchTarget !== null) {
    const app = findLaunchApp(launchTarget, context.launchApps);
    if (app !== null) {
      return {
        label: context.translate('voice.action.openApp', { app }),
        steps: singleStep({ type: 'launch', name: app }),
        source: 'launch',
      };
    }

    // "Starte Filmabend" / "Öffne YouTube" trifft auch einen eigenen Button gleichen Namens.
    const custom = matchCustomButton(launchTarget, context.customButtons);
    if (custom !== null) {
      return custom;
    }

    return null;
  }

  // 5. Expliziter Button-Prefix ("Button X", "Taste X", "Drücke X").
  const buttonMatch = BUTTON_PREFIX_PATTERN.exec(phrase);
  if (buttonMatch !== null) {
    const target = buttonMatch[1].trim();
    return (
      matchCustomButton(target, context.customButtons) ??
      matchBuiltInButton(target, context.builtInButtons, context.translate)
    );
  }

  return null;
}

function singleStep(action: RemoteAction): readonly MacroStep[] {
  return [{ action, delayMs: 0 }];
}

function matchCustomButton(
  normalizedQuery: string,
  customButtons: readonly CustomButtonDefinition[],
): VoiceCommandMatch | null {
  if (normalizedQuery.length === 0) {
    return null;
  }

  const button = customButtons.find(
    (candidate) =>
      candidate.steps.length > 0 && normalizeVoicePhrase(candidate.label) === normalizedQuery,
  );

  if (button === undefined) {
    return null;
  }

  return {
    label: button.label,
    steps: button.steps,
    source: button.steps.length > 1 ? 'macro' : 'button',
  };
}

function matchBuiltInButton(
  normalizedQuery: string,
  builtInButtons: readonly RemoteButtonConfig[],
  t: (key: string, params?: Record<string, string | number>) => string,
): VoiceCommandMatch | null {
  for (const button of builtInButtons) {
    // Das Energiemenue hat keine eigene Aktion, und der Timer braucht eine konkrete Minutenzahl.
    if (button.id === POWER_MENU_ID || button.action?.type === 'shutdownTimer') {
      continue;
    }

    const steps = resolveButtonSteps(button);
    if (steps.length === 0) {
      continue;
    }

    if (builtInPhrases(button).has(normalizedQuery)) {
      return {
        label: t(button.label),
        steps,
        confirm: button.confirm,
        source: 'button',
      };
    }
  }

  return null;
}

function builtInPhrases(button: RemoteButtonConfig): ReadonlySet<string> {
  const phrases = new Set<string>([
    normalizeVoicePhrase(translate('de', button.label)),
    normalizeVoicePhrase(translate('en', button.label)),
    normalizeVoicePhrase(translate('de', button.ariaLabel)),
    normalizeVoicePhrase(translate('en', button.ariaLabel)),
  ]);

  for (const synonym of BUILT_IN_SYNONYMS[button.id] ?? []) {
    phrases.add(normalizeVoicePhrase(synonym));
  }

  phrases.delete('');
  return phrases;
}

function matchParametricAction(
  phrase: string,
  context: VoiceCommandContext,
): VoiceCommandMatch | null {
  const volumeMatch = VOLUME_PATTERN.exec(phrase);
  if (volumeMatch !== null) {
    const volume = parsePercent(volumeMatch[1]);
    if (volume !== null) {
      return {
        label: context.translate('voice.action.volume', { value: volume }),
        steps: singleStep({ type: 'volume', volume }),
        source: 'action',
      };
    }
  }

  // Helligkeit, PC-Mikrofon und Ausschalt-Timer gibt es nur auf PC-Servern.
  if (context.platform === 'android') {
    return null;
  }

  const brightnessMatch = BRIGHTNESS_PATTERN.exec(phrase);
  if (brightnessMatch !== null) {
    const value = parsePercent(brightnessMatch[1]);
    if (value !== null) {
      return {
        label: context.translate('voice.action.brightness', { value }),
        steps: singleStep({ type: 'brightness', value }),
        source: 'action',
      };
    }
  }

  if (MIC_MUTE_ON.has(phrase)) {
    return {
      label: context.translate('voice.action.micMute'),
      steps: singleStep({ type: 'micMute', muted: true }),
      source: 'action',
    };
  }
  if (MIC_MUTE_OFF.has(phrase)) {
    return {
      label: context.translate('voice.action.micUnmute'),
      steps: singleStep({ type: 'micMute', muted: false }),
      source: 'action',
    };
  }
  if (MIC_MUTE_TOGGLE.has(phrase)) {
    return {
      label: context.translate('voice.action.micToggle'),
      steps: singleStep({ type: 'micMute' }),
      source: 'action',
    };
  }

  if (TIMER_CANCEL.has(phrase)) {
    return {
      label: context.translate('voice.action.timerCancel'),
      steps: singleStep({ type: 'shutdownTimer', minutes: 0 }),
      source: 'action',
    };
  }

  return matchShutdownTimer(phrase, context.translate);
}

function matchShutdownTimer(
  phrase: string,
  t: (key: string, params?: Record<string, string | number>) => string,
): VoiceCommandMatch | null {
  const patterns: readonly { readonly regex: RegExp; readonly power?: TimerPower }[] = [
    { regex: /^(?:shutdown\s+)?timer(?:\s+(?:auf|in))?\s+(.+)$/ },
    {
      regex: /^(?:pc\s+|computer\s+|rechner\s+)?(?:herunterfahren|shutdown|shut down)\s+in\s+(.+)$/,
      power: 'shutdown',
    },
    {
      regex:
        /^in\s+(.+?)\s+(?:(?:den\s+)?(?:pc|computer|rechner)\s+)?(?:herunterfahren|shutdown|shut down)$/,
      power: 'shutdown',
    },
    {
      regex: /^(?:ruhemodus|standby|sleep)\s+in\s+(.+)$/,
      power: 'sleep',
    },
    {
      regex: /^in\s+(.+?)\s+(?:in\s+den\s+)?(?:ruhemodus|standby|sleep)$/,
      power: 'sleep',
    },
    {
      regex: /^(?:bildschirm\s+aus|monitor\s+aus|screen\s+off)\s+in\s+(.+)$/,
      power: 'displayOff',
    },
    {
      regex:
        /^in\s+(.+?)\s+(?:bildschirm\s+aus(?:schalten)?|monitor\s+aus(?:schalten)?|screen\s+off)$/,
      power: 'displayOff',
    },
  ];

  for (const entry of patterns) {
    const match = entry.regex.exec(phrase);
    if (match === null) {
      continue;
    }

    const minutes = parseDurationMinutes(match[1].trim());
    if (minutes === null) {
      return null;
    }

    const power = entry.power ?? 'shutdown';
    return {
      label: t('voice.action.timerSet', { minutes }),
      steps: singleStep({
        type: 'shutdownTimer',
        minutes,
        ...(power === 'shutdown' ? {} : { power }),
      }),
      source: 'action',
    };
  }

  return null;
}

function parseDurationMinutes(raw: string): number | null {
  if (/^(?:einer?\s+)?halben?\s+stunde$|^half\s+an?\s+hour$/.test(raw)) {
    return 30;
  }

  const match = /^(\S+?)(?:\s*(min|minuten?|minutes?|m|std|stunden?|hours?|h))?$/.exec(raw);
  if (match === null) {
    return null;
  }

  const amount = parseWholeNumber(match[1]);
  if (amount === null || amount < 1) {
    return null;
  }

  const unit = match[2] ?? 'm';
  const isHours = unit.startsWith('std') || unit.startsWith('stunde') || unit.startsWith('h');
  const minutes = isHours ? amount * 60 : amount;
  return minutes >= 1 && minutes <= MAX_TIMER_MINUTES ? minutes : null;
}

function parsePercent(raw: string): number | null {
  const cleaned = raw.endsWith('%') ? raw.slice(0, -1) : raw;
  const value = parseWholeNumber(cleaned);
  return value !== null && value >= 0 && value <= 100 ? value : null;
}

function parseWholeNumber(raw: string): number | null {
  if (/^\d+$/.test(raw)) {
    const parsed = Number.parseInt(raw, 10);
    return Number.isSafeInteger(parsed) ? parsed : null;
  }

  return NUMBER_WORDS[raw] ?? null;
}

function extractLaunchTarget(phrase: string): string | null {
  const prefix = LAUNCH_PREFIX_PATTERN.exec(phrase);
  if (prefix !== null) {
    return prefix[1].trim();
  }

  const suffix = LAUNCH_SUFFIX_PATTERN.exec(phrase);
  if (suffix !== null) {
    return suffix[1].trim();
  }

  return null;
}

/** Findet eine installierte App aus `GET /launch/apps` anhand des gesprochenen Namens: exakter
 *  Treffer zuerst, dann ganze Woerter am Anfang/Ende/in der Mitte (kuerzester Name gewinnt). */
export function findLaunchApp(query: string, launchApps: readonly string[]): string | null {
  const normalizedQuery = normalizeVoicePhrase(query);
  if (normalizedQuery.length < 2 || launchApps.length === 0) {
    return null;
  }

  let bestApp: string | null = null;
  let bestRank = Number.POSITIVE_INFINITY;
  let bestLength = Number.POSITIVE_INFINITY;

  for (const app of launchApps) {
    const normalizedApp = normalizeVoicePhrase(app);
    if (normalizedApp.length === 0) {
      continue;
    }

    let rank = Number.POSITIVE_INFINITY;
    if (normalizedApp === normalizedQuery) {
      rank = 0;
    } else if (normalizedApp.startsWith(`${normalizedQuery} `)) {
      rank = 1;
    } else if (normalizedApp.endsWith(` ${normalizedQuery}`)) {
      rank = 2;
    } else if (` ${normalizedApp} `.includes(` ${normalizedQuery} `)) {
      rank = 3;
    }

    if (rank === Number.POSITIVE_INFINITY) {
      continue;
    }

    if (rank < bestRank || (rank === bestRank && normalizedApp.length < bestLength)) {
      bestApp = app;
      bestRank = rank;
      bestLength = normalizedApp.length;
    }
  }

  return bestApp;
}
