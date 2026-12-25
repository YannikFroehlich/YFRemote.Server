import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import {
  Automation,
  AUTOMATION_TRIGGERS,
  AutomationDevice,
  AutomationTrigger,
  AutomationTriggerType,
  locksOnUnlock,
  MAX_AUTOMATION_NAME_LENGTH,
  WEEKDAYS,
} from './automations';
import { MAX_APP_NAME_LENGTH } from './button-layout';
import { ButtonLayoutService } from './button-layout.service';
import { RemoteService } from './remote.service';
import { SettingSwitchComponent } from './setting-switch.component';
import { TranslationService } from './translation.service';

/** Einstellungen → "Automatik": Makros, die der PC nach Zeitplan oder bei einem Ereignis startet. */
@Component({
  selector: 'app-automations',
  imports: [SettingSwitchComponent],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './automations.component.html',
})
export class AutomationsComponent {
  private readonly remote = inject(RemoteService);
  private readonly layout = inject(ButtonLayoutService);
  protected readonly i18n = inject(TranslationService);

  protected readonly triggers = AUTOMATION_TRIGGERS;
  protected readonly weekdays = WEEKDAYS;
  protected readonly maxNameLength = MAX_AUTOMATION_NAME_LENGTH;
  protected readonly maxAppLength = MAX_APP_NAME_LENGTH;

  protected readonly loading = signal(true);
  /** `null`: der PC kennt die Funktion nicht oder antwortet nicht. */
  protected readonly automations = signal<readonly Automation[] | null>(null);
  protected readonly devices = signal<readonly AutomationDevice[]>([]);
  protected readonly apps = signal<readonly string[]>([]);
  protected readonly errorKey = signal<string | null>(null);
  protected readonly deletePending = signal<string | null>(null);

  /** Bearbeitete Automatik; `null` bei einer neuen, `undefined`: Formular zu. */
  protected readonly editing = signal<Automation | null | undefined>(undefined);
  protected readonly name = signal('');
  protected readonly triggerType = signal<AutomationTriggerType>('time');
  protected readonly time = signal('08:00');
  protected readonly days = signal<readonly number[]>([1, 2, 3, 4, 5]);
  protected readonly app = signal('');
  protected readonly deviceId = signal('');
  /** Leer: beim Bearbeiten bleibt der gespeicherte Ablauf. */
  protected readonly macroId = signal('');
  protected readonly macros = this.layout.allCustomButtons;

  private readonly steps = computed(
    () =>
      this.macros().find((macro) => macro.id === this.macroId())?.steps ??
      this.editing()?.steps ??
      [],
  );
  protected readonly locksOnUnlock = computed(() =>
    locksOnUnlock(this.triggerType(), this.steps()),
  );
  protected readonly canSave = computed(
    () =>
      this.name().trim() !== '' &&
      this.steps().length > 0 &&
      !this.locksOnUnlock() &&
      (this.triggerType() !== 'time' || (this.time() !== '' && this.days().length > 0)) &&
      (!this.needsApp() || this.app().trim() !== ''),
  );

  constructor() {
    void this.load();
    void this.remote
      .readWindows()
      .then((windows) => this.apps.set([...new Set((windows ?? []).map((window) => window.app))]));
  }

  protected needsApp(): boolean {
    return this.triggerType() === 'appStarted' || this.triggerType() === 'appEnded';
  }

  protected needsDevice(): boolean {
    return this.triggerType() === 'deviceConnected' || this.triggerType() === 'deviceDisconnected';
  }

  protected value(event: Event): string {
    return (event.target as HTMLInputElement | HTMLSelectElement).value;
  }

  protected selectTrigger(event: Event): void {
    this.triggerType.set(this.value(event) as AutomationTriggerType);
  }

  protected toggleDay(day: number): void {
    this.days.update((days) =>
      days.includes(day) ? days.filter((entry) => entry !== day) : [...days, day],
    );
  }

  /** 4.1.1970 war ein Sonntag. */
  protected weekdayName(day: number, width: 'short' | 'long' = 'short'): string {
    return new Intl.DateTimeFormat(this.i18n.language(), {
      weekday: width,
      timeZone: 'UTC',
    }).format(new Date(Date.UTC(1970, 0, 4 + day)));
  }

  protected describe({ trigger, lastRun, lastError }: Automation): string {
    const text = this.describeTrigger(trigger);
    if (lastRun === undefined) {
      return text;
    }

    const time = new Date(lastRun).toLocaleString(this.i18n.language(), {
      dateStyle: 'short',
      timeStyle: 'short',
    });
    return `${text} · ${this.i18n.t(lastError === undefined ? 'automations.lastRun' : 'automations.lastRunFailed', { time })}`;
  }

  private describeTrigger(trigger: AutomationTrigger): string {
    switch (trigger.type) {
      case 'time': {
        const days = WEEKDAYS.filter((day) => trigger.days?.includes(day));
        return this.i18n.t('automations.describe.time', {
          days:
            days.length === 7
              ? this.i18n.t('automations.everyDay')
              : days.map((day) => this.weekdayName(day)).join(', '),
          time: trigger.time ?? '',
        });
      }
      case 'appStarted':
      case 'appEnded':
        return this.i18n.t(`automations.describe.${trigger.type}`, { app: trigger.app ?? '' });
      case 'deviceConnected':
      case 'deviceDisconnected':
        return this.i18n.t(`automations.describe.${trigger.type}`, {
          device:
            trigger.deviceId === undefined
              ? this.i18n.t('automations.aDevice')
              : (this.devices().find((device) => device.id === trigger.deviceId)?.name ??
                this.i18n.t('automations.unknownDevice')),
        });
      case 'locked':
      case 'unlocked':
        return this.i18n.t(`automations.trigger.${trigger.type}`);
    }
  }

  protected open(automation: Automation | null): void {
    this.errorKey.set(null);
    this.deletePending.set(null);
    this.editing.set(automation);
    this.name.set(automation?.name ?? '');
    this.triggerType.set(automation?.trigger.type ?? 'time');
    this.time.set(automation?.trigger.time ?? '08:00');
    this.days.set(automation?.trigger.days ?? [1, 2, 3, 4, 5]);
    this.app.set(automation?.trigger.app ?? '');
    this.deviceId.set(automation?.trigger.deviceId ?? '');
    this.macroId.set(automation === null ? (this.macros()[0]?.id ?? '') : '');
  }

  protected cancel(): void {
    this.editing.set(undefined);
  }

  protected async save(): Promise<void> {
    const type = this.triggerType();
    const trigger: AutomationTrigger = {
      type,
      ...(type === 'time' ? { time: this.time(), days: this.days() } : {}),
      ...(this.needsApp() ? { app: this.app().trim() } : {}),
      ...(this.needsDevice() && this.deviceId() !== '' ? { deviceId: this.deviceId() } : {}),
    };
    const editing = this.editing();
    const saved = await this.store({
      id: editing?.id ?? newId(),
      name: this.name().trim(),
      enabled: editing?.enabled ?? true,
      trigger,
      steps: this.steps(),
    });
    if (saved) {
      this.editing.set(undefined);
    }
  }

  protected toggle(automation: Automation): Promise<boolean> {
    return this.store({ ...automation, enabled: !automation.enabled });
  }

  protected async remove(id: string): Promise<void> {
    this.deletePending.set(null);
    const removed = await this.remote.deleteAutomation(id);
    this.errorKey.set(removed ? null : 'automations.error');
    await this.load();
  }

  private async store(automation: Automation): Promise<boolean> {
    const saved = await this.remote.saveAutomation(automation);
    this.errorKey.set(saved ? null : 'automations.error');
    await this.load();
    return saved;
  }

  private async load(): Promise<void> {
    const list = await this.remote.readAutomations();
    this.automations.set(list?.automations ?? null);
    this.devices.set(list?.devices ?? []);
    this.loading.set(false);
  }
}

/** `crypto.randomUUID` gibt es nur ueber HTTPS, `getRandomValues` immer. */
function newId(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(16));
  const hex = [...bytes].map((byte) => byte.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
