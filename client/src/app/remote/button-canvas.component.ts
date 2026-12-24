import {
  Component,
  computed,
  DOCUMENT,
  effect,
  ElementRef,
  inject,
  input,
  OnDestroy,
  output,
  signal,
  untracked,
  viewChild,
  ChangeDetectionStrategy,
} from '@angular/core';
import { ButtonLayoutService } from './button-layout.service';
import {
  holdableAction,
  labelVisibleFor,
  LAYOUT_COLUMNS,
  LAYOUT_GAP_PX,
  LAYOUT_ROW_HEIGHT_PX,
  PlacedButton,
  readableTextColor,
  resolveButtonSteps,
} from './button-layout';
import { POWER_ACTIONS, POWER_MENU_ID } from './remote-actions';
import { REMOTE_ICON_PATHS } from './remote-icons';
import { KeyboardAction, RemoteButtonConfig, TimerPower } from './remote.models';
import { RemoteService } from './remote.service';
import { TranslationService } from './translation.service';

const DRAG_THRESHOLD_PX = 6;

// Ohne showModal (aeltere WebViews, jsdom) reicht das open-Attribut.
function showDialog(dialog: HTMLDialogElement): void {
  if (typeof dialog.showModal === 'function') {
    dialog.showModal();
  } else {
    dialog.setAttribute('open', '');
  }
}

function closeDialog(dialog: HTMLDialogElement): void {
  if (typeof dialog.close === 'function') {
    dialog.close();
  } else {
    dialog.removeAttribute('open');
  }
}

interface DragState {
  readonly pointerId: number;
  readonly id: string;
  readonly startClientX: number;
  readonly startClientY: number;
  readonly startCol: number;
  readonly startRow: number;
  readonly cellWidthPx: number;
  moved: boolean;
}

interface DragPosition {
  readonly col: number;
  readonly row: number;
}

@Component({
  selector: 'app-button-canvas',
  templateUrl: './button-canvas.component.html',
  changeDetection: ChangeDetectionStrategy.Eager,
  styleUrl: './button-canvas.component.scss',
})
export class ButtonCanvasComponent implements OnDestroy {
  private readonly remote = inject(RemoteService);
  protected readonly i18n = inject(TranslationService);

  protected readonly layout = inject(ButtonLayoutService);
  protected readonly iconPaths = REMOTE_ICON_PATHS;
  protected readonly columns = LAYOUT_COLUMNS;
  protected readonly rowHeight = LAYOUT_ROW_HEIGHT_PX;
  protected readonly gap = LAYOUT_GAP_PX;

  readonly editMode = input.required<boolean>();
  readonly editButton = output<string>();

  protected readonly draggingId = signal<string | null>(null);
  protected readonly dragPreview = signal<DragPosition | null>(null);

  protected readonly renderItems = computed<readonly PlacedButton[]>(() => {
    const draggingId = this.draggingId();
    const preview = this.dragPreview();

    if (draggingId === null || preview === null) {
      return this.layout.visibleButtons();
    }

    return this.layout
      .visibleButtons()
      .map((item) =>
        item.placement.id === draggingId
          ? { ...item, placement: { ...item.placement, col: preview.col, row: preview.row } }
          : item,
      );
  });

  private readonly canvasRef = viewChild<ElementRef<HTMLElement>>('canvas');
  private readonly timerDialog = viewChild.required<ElementRef<HTMLDialogElement>>('timerDialog');
  private readonly powerDialog = viewChild.required<ElementRef<HTMLDialogElement>>('powerDialog');
  protected readonly powerButtons = POWER_ACTIONS;
  protected readonly powerOpen = signal(false);
  protected readonly timerPowers: readonly TimerPower[] = ['shutdown', 'sleep', 'displayOff'];
  /** null = geschlossen; der Dialoginhalt wird nur waehrend der Eingabe gerendert. */
  protected readonly timerDraft = signal<{ minutes: number; power: TimerPower } | null>(null);

  private drag: DragState | null = null;
  private pendingPreview: DragPosition | null = null;
  private animationFrameId: number | null = null;

  /** Welcher Finger (`pointerId`) oder die Tastatur welchen Button haelt. */
  private readonly holds = signal<ReadonlyMap<number | 'keyboard', string>>(new Map());
  protected readonly heldIds = computed(() => [...this.holds().values()]);
  private readonly window = inject(DOCUMENT).defaultView;
  private readonly releaseHolds = (): void => {
    for (const source of this.holds().keys()) {
      this.releaseHold(source);
    }
  };
  private readonly releaseWhenHidden = (): void => {
    if (this.window?.document.visibilityState === 'hidden') {
      this.releaseHolds();
    }
  };
  // Anderes Profil, geaendertes Layout, Bearbeiten: der gehaltene Button ist dann evtl. weg oder ein
  // anderer, sein pointerup kaeme nie an.
  private readonly releaseOnChange = effect(() => {
    this.layout.layout();
    this.layout.activeProfileId();
    this.editMode();
    untracked(this.releaseHolds);
  });

  constructor() {
    this.window?.addEventListener('blur', this.releaseHolds);
    this.window?.addEventListener('pagehide', this.releaseHolds);
    this.window?.document.addEventListener('visibilitychange', this.releaseWhenHidden);
  }

  /** Tasten eines Buttons mit "Gedrueckt halten"; `null`, wenn er normal tippt. Der Android-Server
   *  kennt kein Halten, dort tippt auch so ein Button. */
  protected holdAction(item: PlacedButton): KeyboardAction | null {
    return item.button.hold === true &&
      !this.editMode() &&
      this.remote.serverPlatform() !== 'android'
      ? holdableAction(resolveButtonSteps(item.button))
      : null;
  }

  private startHold(source: number | 'keyboard', id: string, action: KeyboardAction): void {
    if (!this.heldIds().includes(id) && this.remote.holdKeys(id, action)) {
      this.holds.update((holds) => new Map(holds).set(source, id));
    }
  }

  protected releaseHold(source: number | 'keyboard'): void {
    const id = this.holds().get(source);
    if (id === undefined) {
      return;
    }

    this.holds.update((holds) => {
      const next = new Map(holds);
      next.delete(source);
      return next;
    });
    this.remote.releaseKeys(id);
  }

  // Langes Druecken oeffnet auf Touchgeraeten sonst das Kontextmenue und beendet das Halten.
  protected slotContextMenu(event: Event, item: PlacedButton): void {
    if (this.holdAction(item) !== null) {
      event.preventDefault();
    }
  }

  /** Ungueltige Minuten lehnt der Server mit Meldung ab; 0 bricht einen Termin ab. */
  protected startTimer(event: Event, minutesValue: string, powerValue: string): void {
    event.preventDefault();
    const minutes = minutesValue.trim();
    const power = powerValue as TimerPower;
    if (minutes !== '') {
      this.remote.sendAction({
        type: 'shutdownTimer',
        minutes: Number.parseInt(minutes, 10),
        // Ohne Angabe faehrt der PC herunter - so versteht auch ein aelterer Server den Timer.
        ...(power === 'shutdown' ? {} : { power }),
      });
    }
    this.closeTimer();
  }

  protected closeTimer(): void {
    closeDialog(this.timerDialog().nativeElement);
    this.timerDraft.set(null);
  }

  protected closePower(): void {
    closeDialog(this.powerDialog().nativeElement);
    this.powerOpen.set(false);
  }

  protected triggerPower(button: RemoteButtonConfig): void {
    this.closePower();
    this.trigger(button);
  }

  protected labelVisible(button: RemoteButtonConfig): boolean {
    return labelVisibleFor(button);
  }

  protected textColorFor(color: string): string {
    return readableTextColor(color);
  }

  protected activate(event: MouseEvent, item: PlacedButton): void {
    if (this.editMode() || item.button.disabled === true) {
      return;
    }

    // Den Finger hat schon das Halten bedient. Ein Klick ohne Zeiger (detail 0) kommt von
    // Bedienungshilfen, die nicht halten koennen - er tippt.
    if (this.holdAction(item) !== null && event.detail !== 0) {
      return;
    }

    this.trigger(item.button);
  }

  private trigger(button: RemoteButtonConfig): void {
    if (button.id === POWER_MENU_ID) {
      this.powerOpen.set(true);
      showDialog(this.powerDialog().nativeElement);
      return;
    }

    const action = button.action;

    if (action?.type === 'shutdownTimer') {
      // Laeuft schon ein Termin, stehen seine Restzeit und Aktion im Dialog - so ist Verlaengern
      // nur ein Tippen.
      const deadline = this.remote.shutdownDeadline();
      const remainingMinutes = deadline === null ? 0 : Math.ceil((deadline - Date.now()) / 60_000);
      this.timerDraft.set({
        minutes: remainingMinutes > 0 ? remainingMinutes : action.minutes,
        power:
          remainingMinutes > 0 ? this.remote.shutdownTimerPower() : (action.power ?? 'shutdown'),
      });
      showDialog(this.timerDialog().nativeElement);
      return;
    }

    const steps = resolveButtonSteps(button);

    if (steps.length === 0) {
      return;
    }

    // Energieaktionen sind nicht umkehrbar: lieber einmal nachfragen, als den Rechner durch
    // einen Fehlgriff auf dem Touchscreen herunterzufahren.
    if (button.confirm !== undefined && !globalThis.confirm(this.i18n.t(button.confirm))) {
      return;
    }

    void this.remote.runSteps(steps);
  }

  protected remove(item: PlacedButton): void {
    this.layout.hideButton(item.placement.id);
  }

  protected slotPointerDown(event: PointerEvent, item: PlacedButton): void {
    const holdAction = this.holdAction(item);
    if (holdAction !== null && event.button === 0 && event.currentTarget instanceof HTMLElement) {
      this.capturePointer(event.currentTarget, event.pointerId);
      this.startHold(event.pointerId, item.placement.id, holdAction);
      return;
    }

    if (!this.editMode() || event.button !== 0) {
      return;
    }

    const target = event.currentTarget;

    if (!(target instanceof HTMLElement)) {
      return;
    }

    event.preventDefault();
    this.capturePointer(target, event.pointerId);

    const canvasWidth = this.canvasRef()?.nativeElement.clientWidth ?? 0;
    const cellWidthPx = canvasWidth > 0 ? canvasWidth / this.columns : 1;

    this.drag = {
      pointerId: event.pointerId,
      id: item.placement.id,
      startClientX: event.clientX,
      startClientY: event.clientY,
      startCol: item.placement.col,
      startRow: item.placement.row,
      cellWidthPx,
      moved: false,
    };
    this.draggingId.set(item.placement.id);
  }

  protected slotPointerMove(event: PointerEvent): void {
    if (this.drag === null || this.drag.pointerId !== event.pointerId) {
      return;
    }

    event.preventDefault();

    const deltaX = event.clientX - this.drag.startClientX;
    const deltaY = event.clientY - this.drag.startClientY;

    if (!this.drag.moved && Math.hypot(deltaX, deltaY) > DRAG_THRESHOLD_PX) {
      this.drag.moved = true;
    }

    if (!this.drag.moved) {
      return;
    }

    this.pendingPreview = {
      col: this.drag.startCol + deltaX / this.drag.cellWidthPx,
      row: this.drag.startRow + deltaY / this.rowHeight,
    };
    this.scheduleFlush();
  }

  protected slotPointerUp(event: PointerEvent, item: PlacedButton): void {
    this.releaseHold(event.pointerId);
    if (this.drag === null || this.drag.pointerId !== event.pointerId) {
      return;
    }

    const drag = this.drag;
    const finalPreview = this.pendingPreview ?? this.dragPreview();
    this.releasePointer(event);
    this.endDrag();

    if (drag.moved && finalPreview !== null) {
      this.layout.movePlacement(drag.id, finalPreview.col, finalPreview.row);
    } else if (!drag.moved) {
      this.editButton.emit(item.placement.id);
    }
  }

  protected slotPointerCancel(event: PointerEvent): void {
    this.releaseHold(event.pointerId);
    if (this.drag === null || this.drag.pointerId !== event.pointerId) {
      return;
    }

    this.endDrag();
  }

  protected slotKeyup(event: KeyboardEvent, item: PlacedButton): void {
    if (this.holdAction(item) !== null && (event.key === 'Enter' || event.key === ' ')) {
      event.preventDefault();
      this.releaseHold('keyboard');
    }
  }

  protected slotKeydown(event: KeyboardEvent, item: PlacedButton): void {
    const holdAction = this.holdAction(item);
    if (holdAction !== null && (event.key === 'Enter' || event.key === ' ')) {
      event.preventDefault();
      if (!event.repeat) {
        this.startHold('keyboard', item.placement.id, holdAction);
      }
      return;
    }

    if (!this.editMode()) {
      return;
    }

    const step = this.layout.snapToGrid() ? 1 : 0.25;

    switch (event.key) {
      case 'ArrowUp':
        this.layout.movePlacement(item.placement.id, item.placement.col, item.placement.row - step);
        break;
      case 'ArrowDown':
        this.layout.movePlacement(item.placement.id, item.placement.col, item.placement.row + step);
        break;
      case 'ArrowLeft':
        this.layout.movePlacement(item.placement.id, item.placement.col - step, item.placement.row);
        break;
      case 'ArrowRight':
        this.layout.movePlacement(item.placement.id, item.placement.col + step, item.placement.row);
        break;
      case 'Delete':
        this.layout.hideButton(item.placement.id);
        break;
      case 'Enter':
      case ' ':
        this.editButton.emit(item.placement.id);
        break;
      default:
        return;
    }

    event.preventDefault();
  }

  ngOnDestroy(): void {
    this.window?.removeEventListener('blur', this.releaseHolds);
    this.window?.removeEventListener('pagehide', this.releaseHolds);
    this.window?.document.removeEventListener('visibilitychange', this.releaseWhenHidden);
    this.releaseHolds();
    this.cancelScheduledFlush();
  }

  private endDrag(): void {
    this.drag = null;
    this.pendingPreview = null;
    this.cancelScheduledFlush();
    this.draggingId.set(null);
    this.dragPreview.set(null);
  }

  private scheduleFlush(): void {
    if (this.animationFrameId !== null) {
      return;
    }

    this.animationFrameId = requestAnimationFrame(() => {
      this.animationFrameId = null;

      if (this.pendingPreview !== null) {
        this.dragPreview.set(this.pendingPreview);
      }
    });
  }

  private cancelScheduledFlush(): void {
    if (this.animationFrameId !== null) {
      cancelAnimationFrame(this.animationFrameId);
      this.animationFrameId = null;
    }
  }

  private capturePointer(target: Element, pointerId: number): void {
    if (typeof target.setPointerCapture === 'function') {
      try {
        target.setPointerCapture(pointerId);
      } catch {
        return;
      }
    }
  }

  private releasePointer(event: PointerEvent): void {
    const target = event.currentTarget;

    if (target instanceof Element && typeof target.releasePointerCapture === 'function') {
      try {
        target.releasePointerCapture(event.pointerId);
      } catch {
        return;
      }
    }
  }
}
