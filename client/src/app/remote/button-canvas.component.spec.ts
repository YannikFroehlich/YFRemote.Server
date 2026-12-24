import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ButtonCanvasComponent } from './button-canvas.component';
import { BUTTON_ID_FACTORY, ButtonLayoutService } from './button-layout.service';
import {
  REMOTE_AUTO_CONNECT,
  REMOTE_STORAGE,
  REMOTE_WEBSOCKET_FACTORY,
  RemoteService,
  RemoteSocket,
} from './remote.service';

class MemoryStorage implements Storage {
  private readonly values = new Map<string, string>();

  get length(): number {
    return this.values.size;
  }

  clear(): void {
    this.values.clear();
  }

  getItem(key: string): string | null {
    return this.values.get(key) ?? null;
  }

  key(index: number): string | null {
    return Array.from(this.values.keys())[index] ?? null;
  }

  removeItem(key: string): void {
    this.values.delete(key);
  }

  setItem(key: string, value: string): void {
    this.values.set(key, value);
  }
}

class MockRemoteSocket implements RemoteSocket {
  readonly sentMessages: string[] = [];

  readyState = 0;
  onopen: ((event: Event) => void) | null = null;
  onmessage: ((event: MessageEvent<string>) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  onclose: ((event: CloseEvent) => void) | null = null;
  closed = false;

  constructor(readonly url: string) {}

  open(): void {
    this.readyState = 1;
    this.onopen?.(new Event('open'));
  }

  send(data: string): void {
    this.sentMessages.push(data);
  }

  close(): void {
    this.closed = true;
    this.readyState = 3;
  }
}

interface CanvasHarness {
  readonly fixture: ReturnType<typeof TestBed.createComponent<ButtonCanvasComponent>>;
  readonly layout: ButtonLayoutService;
  readonly sockets: MockRemoteSocket[];
  readonly flushRaf: () => void;
  slot(id: string): HTMLElement;
  button(ariaLabel: string): HTMLButtonElement;
  /** Oeffnet "Energie" und liefert die Taste darin. */
  powerButton(ariaLabel: string): HTMLButtonElement;
}

describe('ButtonCanvasComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.unstubAllGlobals();
  });

  it('sends the action for a plain click in view mode', async () => {
    const { sockets, button } = await setupCanvas(false);

    button('Nach oben').click();

    expect(sockets[0].sentMessages).toEqual(['{"type":"key","keys":["UP"]}']);
  });

  it('offers the power actions behind one button instead of in the grid', async () => {
    const { fixture, button, powerButton } = await setupCanvas(false);
    const element = fixture.nativeElement as HTMLElement;
    const dialog = element.querySelector('dialog.power-dialog') as HTMLDialogElement;

    expect(element.querySelector('.layout-slot [aria-label="Rechner herunterfahren"]')).toBeNull();
    expect(button('Energie-Optionen')).toBeTruthy();

    powerButton('Rechner herunterfahren');
    expect(dialog.open).toBe(true);
    expect(dialog.querySelectorAll('.power-menu button')).toHaveLength(6);

    dialog.querySelector<HTMLButtonElement>('button.secondary-button')!.click();
    fixture.detectChanges();
    expect(dialog.open).toBe(false);
    expect(dialog.querySelector('.power-menu')).toBeNull();
  });

  it('sends a power action only after the confirmation is accepted', async () => {
    const { fixture, sockets, powerButton } = await setupCanvas(false);
    const confirmSpy = vi.fn().mockReturnValueOnce(false).mockReturnValueOnce(true);
    vi.stubGlobal('confirm', confirmSpy);
    const dialog = (fixture.nativeElement as HTMLElement).querySelector(
      'dialog.power-dialog',
    ) as HTMLDialogElement;

    powerButton('Rechner herunterfahren').click();
    expect(sockets[0].sentMessages).toEqual([]);
    expect(dialog.open).toBe(false);

    powerButton('Rechner herunterfahren').click();
    expect(sockets[0].sentMessages).toEqual(['{"type":"shutdown"}']);
    expect(confirmSpy).toHaveBeenCalledTimes(2);
  });

  it('asks for minutes and action before scheduling a timer', async () => {
    const { fixture, sockets, powerButton } = await setupCanvas(false);
    const element = fixture.nativeElement as HTMLElement;
    const dialog = element.querySelector('dialog.timer-dialog') as HTMLDialogElement;
    const open = () => {
      powerButton('Timer stellen').click();
      fixture.detectChanges();
    };

    open();
    expect(dialog.open).toBe(true);
    expect(dialog.querySelector('input')!.value).toBe('30');
    expect(dialog.querySelector('select')!.value).toBe('shutdown');
    dialog.querySelector<HTMLButtonElement>('button.secondary-button')!.click();
    fixture.detectChanges();
    expect(dialog.open).toBe(false);
    expect(dialog.querySelector('form')).toBeNull();
    expect(sockets[0].sentMessages).toEqual([]);

    open();
    dialog.querySelector('input')!.value = '45';
    dialog.querySelector('select')!.value = 'sleep';
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"shutdownTimer","minutes":45,"power":"sleep"}',
    ]);
    expect(dialog.open).toBe(false);
  });

  it('sends a plain shutdown timer without power, as older servers expect', async () => {
    const { fixture, sockets, powerButton } = await setupCanvas(false);
    const dialog = (fixture.nativeElement as HTMLElement).querySelector(
      'dialog.timer-dialog',
    ) as HTMLDialogElement;

    powerButton('Timer stellen').click();
    fixture.detectChanges();
    dialog.querySelector<HTMLButtonElement>('button[type="submit"]')!.click();

    expect(sockets[0].sentMessages).toEqual(['{"type":"shutdownTimer","minutes":30}']);
  });

  it('offers the remaining minutes and action of a pending timer', async () => {
    const { fixture, sockets, powerButton } = await setupCanvas(false);
    const dialog = (fixture.nativeElement as HTMLElement).querySelector(
      'dialog.timer-dialog',
    ) as HTMLDialogElement;

    sockets[0].onmessage?.(
      new MessageEvent('message', {
        data: '{"type":"shutdownTimer","remainingSeconds":530,"action":"displayOff"}',
      }),
    );
    powerButton('Timer stellen').click();
    fixture.detectChanges();

    expect(dialog.querySelector('input')!.value).toBe('9');
    expect(dialog.querySelector('select')!.value).toBe('displayOff');
  });

  it('does not send an action when clicked in edit mode', async () => {
    const { sockets, button } = await setupCanvas(true);

    button('Nach oben').click();

    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('drags a button to a new cell and does not fire its action', async () => {
    const { sockets, layout, slot, flushRaf } = await setupCanvas(true);
    const upSlot = slot('up');

    dispatchPointer(upSlot, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(upSlot, 'pointermove', { pointerId: 1, clientX: 180, clientY: 100 });
    flushRaf();
    dispatchPointer(upSlot, 'pointerup', { pointerId: 1, clientX: 180, clientY: 100 });

    const moved = layout.visibleButtons().find((item) => item.placement.id === 'up');
    expect(moved?.placement.col).toBe(5); // startCol 3 + 80px / (480/12=40px per cell) = +2
    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('treats a small movement below the drag threshold as a tap', async () => {
    const { layout, slot } = await setupCanvas(true);
    const upSlot = slot('up');
    const before = layout.visibleButtons().find((item) => item.placement.id === 'up')?.placement;

    dispatchPointer(upSlot, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(upSlot, 'pointermove', { pointerId: 1, clientX: 103, clientY: 100 });
    dispatchPointer(upSlot, 'pointerup', { pointerId: 1, clientX: 103, clientY: 100 });

    const after = layout.visibleButtons().find((item) => item.placement.id === 'up')?.placement;
    expect(after).toEqual(before);
  });

  it('emits editButton on a tap (no movement) in edit mode', async () => {
    const { fixture, slot } = await setupCanvas(true);
    const upSlot = slot('up');
    let emitted: string | null = null;
    fixture.componentInstance.editButton.subscribe((id) => (emitted = id));

    dispatchPointer(upSlot, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(upSlot, 'pointerup', { pointerId: 1, clientX: 100, clientY: 100 });

    expect(emitted).toBe('up');
  });

  it('keeps fractional coordinates after a drag when snap is off', async () => {
    const { layout, slot, flushRaf } = await setupCanvas(true);
    layout.setSnapToGrid(false);
    const upSlot = slot('up');

    dispatchPointer(upSlot, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(upSlot, 'pointermove', { pointerId: 1, clientX: 120, clientY: 100 });
    flushRaf();
    dispatchPointer(upSlot, 'pointerup', { pointerId: 1, clientX: 120, clientY: 100 });

    const moved = layout.visibleButtons().find((item) => item.placement.id === 'up');
    expect(moved?.placement.col).toBeCloseTo(3.5); // 20px / 40px-per-cell = 0.5 cells
  });

  it('reverts a drag on pointercancel without persisting anything', async () => {
    const { layout, slot, flushRaf } = await setupCanvas(true);
    const upSlot = slot('up');
    const before = layout.visibleButtons().find((item) => item.placement.id === 'up')?.placement;

    dispatchPointer(upSlot, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(upSlot, 'pointermove', { pointerId: 1, clientX: 200, clientY: 100 });
    flushRaf();
    dispatchPointer(upSlot, 'pointercancel', { pointerId: 1, clientX: 200, clientY: 100 });

    const after = layout.visibleButtons().find((item) => item.placement.id === 'up')?.placement;
    expect(after).toEqual(before);
  });

  it('shows the grid overlay in edit mode while snap is enabled', async () => {
    const editing = await setupCanvas(true);
    expect(editing.fixture.nativeElement.querySelector('.layout-grid')).not.toBeNull();

    editing.layout.setSnapToGrid(false);
    editing.fixture.detectChanges();
    expect(editing.fixture.nativeElement.querySelector('.layout-grid')).toBeNull();
  });

  it('hides the grid overlay outside edit mode', async () => {
    const viewing = await setupCanvas(false);
    expect(viewing.fixture.nativeElement.querySelector('.layout-grid')).toBeNull();
  });

  it('keeps media buttons interactive in view mode', async () => {
    const view = await setupCanvas(false);

    view.button('Wiedergabe stoppen').click();

    expect(view.button('Wiedergabe stoppen').disabled).toBe(false);
    expect(view.sockets[0].sentMessages).toEqual(['{"type":"key","keys":["MEDIA_STOP"]}']);
  });

  describe('Gedrückt halten', () => {
    const HOLD = { label: 'Blick', icon: null, hold: true } as const;
    const LOOK_BACK = [{ action: { type: 'hotkey', keys: ['SHIFT', 'C'] }, delayMs: 0 }] as const;

    async function setupHold() {
      const harness = await setupCanvas(false);
      harness.layout.addCustomButton({ ...HOLD, steps: LOOK_BACK });
      harness.fixture.detectChanges();
      const slot = harness.slot('custom:test1');
      const messages = harness.sockets[0].sentMessages;
      const press = (type: string, pointerId = 1) => {
        slot.dispatchEvent(new PointerEvent(type, { pointerId, button: 0, bubbles: true }));
        harness.fixture.detectChanges();
      };
      return { ...harness, slot, messages, press };
    }

    const DOWN = '{"type":"keyDown","keys":["SHIFT","C"]}';
    const UP = '{"type":"keyUp","keys":["SHIFT","C"]}';

    it('keeps the keys down until the finger lifts and swallows the click', async () => {
      const { press, messages, slot } = await setupHold();
      const button = slot.querySelector('button')!;

      press('pointerdown');
      expect(messages).toEqual([DOWN]);
      expect(button.classList).toContain('control-button--held');

      press('pointerup');
      press('lostpointercapture');
      button.dispatchEvent(new MouseEvent('click', { bubbles: true, detail: 1 }));
      expect(messages).toEqual([DOWN, UP]);
      expect(button.classList).not.toContain('control-button--held');
    });

    it('renews the hold every second so the PC knows the device is still there', async () => {
      vi.useFakeTimers();
      try {
        const { press, messages } = await setupHold();
        press('pointerdown');
        vi.advanceTimersByTime(2000);
        press('pointerup');
        vi.advanceTimersByTime(2000);
        expect(messages.filter((message) => message.includes('"key'))).toEqual([
          DOWN,
          DOWN,
          DOWN,
          UP,
        ]);
      } finally {
        vi.useRealTimers();
      }
    });

    it.each([
      ['pointercancel', ({ press }: Hold) => press('pointercancel')],
      ['window blur', () => window.dispatchEvent(new Event('blur'))],
      ['page hidden', () => window.dispatchEvent(new Event('pagehide'))],
      ['profile change', ({ layout }: Hold) => layout.createProfile('Spiel', true)],
      ['editing', ({ fixture }: Hold) => fixture.componentRef.setInput('editMode', true)],
      ['tab change', ({ fixture }: Hold) => fixture.destroy()],
    ])('releases the keys on %s', async (_name, interrupt) => {
      const hold = await setupHold();
      hold.press('pointerdown');

      interrupt(hold);
      if (!hold.fixture.componentRef.hostView.destroyed) {
        hold.fixture.detectChanges();
      }

      expect(hold.messages).toEqual([DOWN, UP]);
    });

    type Hold = Awaited<ReturnType<typeof setupHold>>;

    it('holds two buttons at once and sends keyUp for shared keys only once', async () => {
      const { layout, press, messages, fixture } = await setupHold();
      const remote = TestBed.inject(RemoteService);
      expect(layout.layout().customButtons).toHaveLength(1);

      press('pointerdown');
      remote.holdKeys('other', { type: 'hotkey', keys: ['SHIFT', 'C'] });
      remote.holdKeys('gas', { type: 'key', keys: ['W'] });
      press('pointerup');
      expect(messages).not.toContain(UP);

      remote.releaseKeys('other');
      remote.releaseKeys('gas');
      expect(messages.slice(-2)).toEqual([UP, '{"type":"keyUp","keys":["W"]}']);
      fixture.destroy();
    });

    it('follows the keyboard and only taps for a click without a pointer', async () => {
      const { slot, messages, fixture } = await setupHold();
      const button = slot.querySelector('button')!;
      const key = (type: string, init: KeyboardEventInit = {}) =>
        button.dispatchEvent(new KeyboardEvent(type, { key: ' ', bubbles: true, ...init }));

      key('keydown');
      key('keydown', { repeat: true });
      key('keyup');
      expect(messages).toEqual([DOWN, UP]);

      button.click();
      fixture.detectChanges();
      expect(messages.at(-1)).toBe('{"type":"hotkey","keys":["SHIFT","C"]}');
    });

    it('stays silent when the connection is gone at release', async () => {
      const { press, messages, sockets } = await setupHold();
      press('pointerdown');
      sockets[0].readyState = 3;
      press('pointerup');

      expect(messages).toEqual([DOWN]);
      expect(TestBed.inject(RemoteService).lastError()).toBeNull();
    });
  });
});

async function setupCanvas(editMode: boolean): Promise<CanvasHarness> {
  const sockets: MockRemoteSocket[] = [];
  const storage = new MemoryStorage();
  const rafCallbacks: FrameRequestCallback[] = [];

  vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback): number => {
    rafCallbacks.push(callback);
    return rafCallbacks.length;
  });
  vi.stubGlobal('cancelAnimationFrame', () => undefined);

  await TestBed.configureTestingModule({
    imports: [ButtonCanvasComponent],
    providers: [
      { provide: REMOTE_STORAGE, useValue: storage },
      { provide: REMOTE_AUTO_CONNECT, useValue: false },
      { provide: BUTTON_ID_FACTORY, useValue: () => 'custom:test1' },
      {
        provide: REMOTE_WEBSOCKET_FACTORY,
        useValue: (url: string) => {
          const socket = new MockRemoteSocket(url);
          sockets.push(socket);
          return socket;
        },
      },
    ],
  }).compileComponents();

  const remote = TestBed.inject(RemoteService);
  remote.connect();
  sockets[0].open();
  const layout = TestBed.inject(ButtonLayoutService);

  const fixture = TestBed.createComponent(ButtonCanvasComponent);
  fixture.componentRef.setInput('editMode', editMode);
  fixture.detectChanges();
  await fixture.whenStable();

  const root = fixture.nativeElement as HTMLElement;
  const canvas = root.querySelector('.layout-canvas') as HTMLElement | null;

  if (canvas === null) {
    throw new Error('Canvas not found');
  }

  Object.defineProperty(canvas, 'clientWidth', { configurable: true, value: 480 });

  return {
    fixture,
    layout,
    sockets,
    flushRaf: () => {
      const callbacks = rafCallbacks.splice(0, rafCallbacks.length);

      for (const callback of callbacks) {
        callback(performance.now());
      }

      fixture.detectChanges();
    },
    slot: (id: string): HTMLElement => {
      const element = root.querySelector<HTMLElement>(`[data-button-id="${id}"]`);

      if (element === null) {
        throw new Error(`Slot not found: ${id}`);
      }

      stubPointerCapture(element);
      return element;
    },
    button: (ariaLabel: string): HTMLButtonElement => {
      const element = root.querySelector<HTMLButtonElement>(`button[aria-label="${ariaLabel}"]`);

      if (element === null) {
        throw new Error(`Button not found: ${ariaLabel}`);
      }

      return element;
    },
    powerButton: (ariaLabel: string): HTMLButtonElement => {
      root.querySelector<HTMLButtonElement>('button[aria-label="Energie-Optionen"]')?.click();
      fixture.detectChanges();
      const element = root.querySelector<HTMLButtonElement>(
        `dialog.power-dialog button[aria-label="${ariaLabel}"]`,
      );

      if (element === null) {
        throw new Error(`Power button not found: ${ariaLabel}`);
      }

      return element;
    },
  };
}

function stubPointerCapture(element: HTMLElement): void {
  Object.defineProperty(element, 'setPointerCapture', {
    configurable: true,
    value: () => undefined,
  });
  Object.defineProperty(element, 'releasePointerCapture', {
    configurable: true,
    value: () => undefined,
  });
}

function dispatchPointer(
  target: HTMLElement,
  type: string,
  init: { readonly pointerId: number; readonly clientX: number; readonly clientY: number },
): void {
  const event = new Event(type, { bubbles: true, cancelable: true }) as PointerEvent;

  Object.defineProperties(event, {
    pointerId: { value: init.pointerId },
    clientX: { value: init.clientX },
    clientY: { value: init.clientY },
    button: { value: 0 },
    pointerType: { value: 'touch' },
  });

  target.dispatchEvent(event);
}
