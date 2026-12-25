import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { newId } from './automations';
import { PcWatch, PcWatchType, ProcessInfo } from './remote.models';
import { RemoteService } from './remote.service';
import { TranslationService } from './translation.service';

const DEFAULT_MBIT = 5;
const DEFAULT_CELSIUS = 85;

/** Tab "PC" → "Bescheid sagen": einmalige Meldung ans Handy, wenn am PC etwas fertig ist. */
@Component({
  selector: 'app-pc-watches',
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './pc-watches.component.html',
})
export class PcWatchesComponent {
  private readonly remote = inject(RemoteService);
  protected readonly i18n = inject(TranslationService);

  /** `null`: der PC kennt die Funktion nicht (aelterer Server, Android-App) - dann fehlt der Abschnitt. */
  protected readonly watches = signal<readonly PcWatch[] | null>(null);
  protected readonly processes = signal<readonly ProcessInfo[]>([]);
  protected readonly failed = signal(false);

  // Temperaturen nur, wenn der PC sie meldet.
  protected readonly types = computed<readonly PcWatchType[]>(() => [
    'process',
    'download',
    ...(this.remote.systemStats()?.cpuTemperature === undefined
      ? []
      : (['cpuTemperature'] as const)),
    ...(this.remote.systemStats()?.gpuTemperature === undefined
      ? []
      : (['gpuTemperature'] as const)),
  ]);
  protected readonly type = signal<PcWatchType>('process');
  protected readonly processId = signal<number | null>(null);
  protected readonly limit = signal(DEFAULT_MBIT);
  protected readonly limitRange = computed(() =>
    this.type() === 'download' ? { min: 1, max: 10_000 } : { min: 30, max: 120 },
  );
  private readonly process = computed(() =>
    this.processes().find((process) => process.id === this.processId()),
  );
  protected readonly canAdd = computed(() => {
    const { min, max } = this.limitRange();
    return this.type() === 'process'
      ? this.process() !== undefined
      : Number.isInteger(this.limit()) && this.limit() >= min && this.limit() <= max;
  });

  constructor() {
    // Beim Oeffnen und mit jeder Meldung: was gemeldet ist, steht am PC nicht mehr in der Liste.
    effect(() => {
      this.remote.pcNotification();
      void this.refresh();
    });
  }

  protected async refresh(): Promise<void> {
    const watches = await this.remote.readWatches();
    this.watches.set(watches);
    if (watches !== null) {
      this.processes.set((await this.remote.readProcesses()) ?? []);
    }
  }

  protected selectType(event: Event): void {
    const type = (event.target as HTMLSelectElement).value as PcWatchType;
    this.type.set(type);
    this.limit.set(type === 'download' ? DEFAULT_MBIT : DEFAULT_CELSIUS);
  }

  protected selectProcess(event: Event): void {
    this.processId.set(Number((event.target as HTMLSelectElement).value) || null);
  }

  protected onLimitInput(event: Event): void {
    this.limit.set((event.target as HTMLInputElement).valueAsNumber);
  }

  protected describe(watch: PcWatch): string {
    return this.i18n.t(`stats.watch.describe.${watch.type}`, {
      name: watch.name ?? '',
      limit: this.i18n.number(
        watch.type === 'download' ? (watch.limit ?? 0) / 1000 : (watch.limit ?? 0),
      ),
    });
  }

  protected async add(): Promise<void> {
    const type = this.type();
    const process = this.process();
    const saved = await this.remote.saveWatch({
      id: newId(),
      type,
      ...(type === 'process'
        ? { processId: process?.id, name: process?.name }
        : { limit: type === 'download' ? this.limit() * 1000 : this.limit() }),
      text: this.i18n.t(`stats.watch.message.${type}`, {
        name: process?.name ?? '',
        limit: this.i18n.number(this.limit()),
      }),
    });
    this.processId.set(null);
    await this.refresh();
    this.failed.set(!saved);
  }

  protected async remove(watch: PcWatch): Promise<void> {
    await this.remote.deleteWatch(watch.id);
    await this.refresh();
  }
}
