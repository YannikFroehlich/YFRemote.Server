import { MacroStep } from './remote.models';
import { normalizeMacroSteps } from './button-layout';

/** Makros, die der PC selbst startet (`/automations`, nur mit Vollzugriff). Die Pruefung am PC
 *  steht in AutomationService.Validate. */
export const AUTOMATION_TRIGGERS = [
  'time',
  'appStarted',
  'appEnded',
  'deviceConnected',
  'deviceDisconnected',
  'locked',
  'unlocked',
] as const;
export type AutomationTriggerType = (typeof AUTOMATION_TRIGGERS)[number];

export interface AutomationTrigger {
  readonly type: AutomationTriggerType;
  /** Ortszeit des PCs, `HH:mm`. */
  readonly time?: string;
  /** 0 = Sonntag, wie `Date.getDay()`. */
  readonly days?: readonly number[];
  readonly app?: string;
  /** Ohne Angabe jedes gekoppelte Geraet. */
  readonly deviceId?: string;
}

export interface Automation {
  readonly id: string;
  readonly name: string;
  readonly enabled: boolean;
  readonly trigger: AutomationTrigger;
  readonly steps: readonly MacroStep[];
  readonly lastRun?: string;
  readonly lastError?: string;
}

export interface AutomationDevice {
  readonly id: string;
  readonly name: string;
}

export interface AutomationList {
  readonly automations: readonly Automation[];
  readonly devices: readonly AutomationDevice[];
}

export const MAX_AUTOMATION_NAME_LENGTH = 60;
/** Montag zuerst. */
export const WEEKDAYS = [1, 2, 3, 4, 5, 6, 0] as const;

/** `null` bei einem Server ohne diese Funktion (aelter, Android-App). */
export function parseAutomationList(value: Record<string, unknown> | null): AutomationList | null {
  if (value === null || !Array.isArray(value['automations'])) {
    return null;
  }

  const devices = Array.isArray(value['devices']) ? value['devices'] : [];
  return {
    automations: value['automations']
      .map(parseAutomation)
      .filter((automation): automation is Automation => automation !== null),
    devices: devices.filter(
      (device): device is AutomationDevice =>
        typeof device?.id === 'string' && typeof device.name === 'string',
    ),
  };
}

function parseAutomation(value: unknown): Automation | null {
  const automation = value as Partial<Automation> | null;
  const steps = normalizeMacroSteps(automation?.steps);
  const type = AUTOMATION_TRIGGERS.find((known) => known === automation?.trigger?.type);
  if (
    typeof automation?.id !== 'string' ||
    typeof automation.name !== 'string' ||
    automation.trigger === undefined ||
    type === undefined ||
    steps === null
  ) {
    return null;
  }

  return {
    id: automation.id,
    name: automation.name,
    enabled: automation.enabled === true,
    trigger: automation.trigger,
    steps,
    ...(typeof automation.lastRun === 'string' ? { lastRun: automation.lastRun } : {}),
    ...(typeof automation.lastError === 'string' ? { lastError: automation.lastError } : {}),
  };
}

/** Entsperren und sofort wieder sperren: man kaeme nicht mehr an den PC. */
export function locksOnUnlock(type: AutomationTriggerType, steps: readonly MacroStep[]): boolean {
  return type === 'unlocked' && steps.some((step) => step.action.type === 'lock');
}

/** `crypto.randomUUID` gibt es nur ueber HTTPS, `getRandomValues` immer. */
export function newId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  const hex = [...bytes].map((byte) => byte.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
