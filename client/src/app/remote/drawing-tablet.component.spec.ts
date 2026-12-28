import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { applyPressureCurve, downsampleBatch, mapClientPointToRect } from './drawing-tablet';
import { DrawingTabletComponent } from './drawing-tablet.component';
import { ScreenMonitor } from './remote.models';
import { RemoteService } from './remote.service';
import { SCREEN_CANVAS_VIDEO_PLAYER, SCREEN_VIDEO_PLAYER } from './screen-video';
import { PressureCurve, ScreenQuality } from './server-config';

describe('drawing-tablet helpers', () => {
  it('shapes pressure according to the selected curve', () => {
    expect(applyPressureCurve(0.5, 'linear')).toBeCloseTo(0.5, 5);
    expect(applyPressureCurve(0.5, 'soft')).toBeGreaterThan(0.5);
    expect(applyPressureCurve(0.5, 'firm')).toBeLessThan(0.5);
    expect(applyPressureCurve(-0.2, 'soft')).toBe(0);
    expect(applyPressureCurve(1.4, 'firm')).toBe(1);
  });

  it('maps coordinates inside a letterboxed monitor rect and clamps when requested', () => {
    const box = { left: 0, top: 0, width: 400, height: 400 };
    // 16:9 inside 400x400 -> 400x225 centered vertically (top 87.5..312.5).
    expect(mapClientPointToRect(200, 200, box, 1920, 1080, false)).toEqual({ x: 0.5, y: 0.5 });
    expect(mapClientPointToRect(200, 10, box, 1920, 1080, false)).toBeNull();
    expect(mapClientPointToRect(200, 10, box, 1920, 1080, true)).toEqual({ x: 0.5, y: 0 });
  });

  it('downsamples oversized batches while preserving the final sample', () => {
    const items = Array.from({ length: 50 }, (_, index) => index);
    const sampled = downsampleBatch(items, 10);
    expect(sampled).toHaveLength(10);
    expect(sampled[0]).toBe(0);
    expect(sampled[9]).toBe(49);
  });
});

describe('DrawingTabletComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  function pointerEvent(
    type: string,
    init: {
      pointerType: string;
      pointerId?: number;
      clientX: number;
      clientY: number;
      buttons?: number;
      button?: number;
      pressure?: number;
      tiltX?: number;
      tiltY?: number;
      coalesced?: readonly PointerEvent[];
    },
  ): PointerEvent {
    const event = new Event(type, { bubbles: true, cancelable: true }) as PointerEvent;
    Object.defineProperties(event, {
      pointerType: { value: init.pointerType },
      pointerId: { value: init.pointerId ?? 1 },
      clientX: { value: init.clientX },
      clientY: { value: init.clientY },
      buttons: { value: init.buttons ?? 0 },
      button: { value: init.button ?? 0 },
      pressure: { value: init.pressure ?? 0 },
      tiltX: { value: init.tiltX ?? 0 },
      tiltY: { value: init.tiltY ?? 0 },
      getCoalescedEvents: { value: () => init.coalesced ?? [] },
    });
    return event;
  }

  async function setup(options?: {
    showScreen?: boolean;
    screenAvailable?: boolean;
    monitors?: readonly ScreenMonitor[];
    frame?: Blob | null;
  }) {
    const screenMonitor = signal<string | null>(null);
    const screenQuality = signal<ScreenQuality>('balanced');
    const tabletShowScreen = signal(options?.showScreen ?? true);
    const tabletPressureCurve = signal<PressureCurve>('linear');
    const tabletBarrelEraser = signal(false);
    const tabletFingerTouch = signal(false);
    const tabletQuickButtons = signal(false);
    const screenAvailable = signal(options?.screenAvailable ?? true);
    const sendAction = vi.fn();
    const readScreen = vi.fn(
      async () => options?.frame ?? new Blob(['jpeg'], { type: 'image/jpeg' }),
    );
    const openScreenVideo = vi.fn(async () => 'unsupported' as const);

    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:tablet-frame');
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => undefined);
    vi.spyOn(HTMLMediaElement.prototype, 'load').mockImplementation(() => undefined);

    TestBed.configureTestingModule({
      imports: [DrawingTabletComponent],
      providers: [
        {
          provide: RemoteService,
          useValue: {
            screenAvailable,
            screenMonitor,
            saveScreenMonitor: (monitor: string) => screenMonitor.set(monitor),
            screenQuality,
            saveScreenQuality: (quality: ScreenQuality) => screenQuality.set(quality),
            tabletShowScreen,
            saveTabletShowScreen: (enabled: boolean) => tabletShowScreen.set(enabled),
            tabletPressureCurve,
            saveTabletPressureCurve: (curve: PressureCurve) => tabletPressureCurve.set(curve),
            tabletBarrelEraser,
            saveTabletBarrelEraser: (enabled: boolean) => tabletBarrelEraser.set(enabled),
            tabletFingerTouch,
            saveTabletFingerTouch: (enabled: boolean) => tabletFingerTouch.set(enabled),
            tabletQuickButtons,
            saveTabletQuickButtons: (enabled: boolean) => tabletQuickButtons.set(enabled),
            scrollSpeed: signal(1),
            invertScroll: signal(false),
            readScreen,
            readScreenMonitors: async () =>
              options?.monitors ?? [
                { id: '\\\\.\\DISPLAY1', width: 1920, height: 1080, primary: true },
              ],
            openScreenVideo,
            sendAction,
          },
        },
        { provide: SCREEN_VIDEO_PLAYER, useValue: null },
        { provide: SCREEN_CANVAS_VIDEO_PLAYER, useValue: null },
      ],
    });

    const fixture = TestBed.createComponent(DrawingTabletComponent);
    Object.defineProperty(fixture.nativeElement, 'clientWidth', { value: 400 });
    await fixture.whenStable();
    fixture.detectChanges();

    const element = fixture.nativeElement as HTMLElement;
    const stage = element.querySelector('.drawing-tablet__stage') as HTMLElement;
    vi.spyOn(stage, 'getBoundingClientRect').mockReturnValue({
      left: 0,
      top: 0,
      width: 320,
      height: 180,
      right: 320,
      bottom: 180,
      x: 0,
      y: 0,
      toJSON: () => ({}),
    });

    return {
      fixture,
      element,
      stage,
      sendAction,
      readScreen,
      tabletShowScreen,
      tabletPressureCurve,
      tabletBarrelEraser,
      tabletFingerTouch,
    };
  }

  it('batches coalesced S-Pen moves at 120Hz cadence and lifts on leave', async () => {
    const { stage, sendAction } = await setup({ showScreen: false });

    let now = 1000;
    vi.spyOn(performance, 'now').mockImplementation(() => now);
    const callbacks: FrameRequestCallback[] = [];
    vi.stubGlobal('requestAnimationFrame', (cb: FrameRequestCallback) => {
      callbacks.push(cb);
      return callbacks.length;
    });
    vi.stubGlobal('cancelAnimationFrame', vi.fn());

    stage.dispatchEvent(
      pointerEvent('pointerdown', {
        pointerType: 'pen',
        clientX: 32,
        clientY: 18,
        buttons: 1,
        pressure: 0.4,
        tiltX: -12,
        tiltY: 20,
      }),
    );

    expect(sendAction).toHaveBeenCalledWith({
      type: 'pen',
      pen: {
        x: 0.1,
        y: 0.1,
        pressure: 0.4,
        tiltX: -12,
        tiltY: 20,
        contact: true,
        barrel: false,
        eraser: false,
      },
    });
    sendAction.mockClear();

    const s1 = pointerEvent('pointermove', {
      pointerType: 'pen',
      clientX: 64,
      clientY: 36,
      buttons: 1,
      pressure: 0.6,
      tiltX: -10,
      tiltY: 18,
    });
    const s2 = pointerEvent('pointermove', {
      pointerType: 'pen',
      clientX: 96,
      clientY: 54,
      buttons: 1,
      pressure: 0.8,
      tiltX: -8,
      tiltY: 16,
    });
    stage.dispatchEvent(
      pointerEvent('pointermove', {
        pointerType: 'pen',
        clientX: 96,
        clientY: 54,
        buttons: 1,
        pressure: 0.8,
        coalesced: [s1, s2],
      }),
    );

    // Vor Ablauf des 7-ms-Takts wartet der Batch noch kurz.
    now += 4;
    const early = callbacks.splice(0);
    for (const cb of early) {
      cb(now);
    }
    expect(sendAction).not.toHaveBeenCalled();

    // Nach 8 ms (~120 Hz) gehen alle gesammelten Punkte in einer einzigen Nachricht raus.
    now += 4;
    const ready = callbacks.splice(0);
    for (const cb of ready) {
      cb(now);
    }

    expect(sendAction).toHaveBeenCalledWith({
      type: 'pen',
      penPoints: [
        {
          x: 0.2,
          y: 0.2,
          pressure: 0.6,
          tiltX: -10,
          tiltY: 18,
          contact: true,
          barrel: false,
          eraser: false,
        },
        {
          x: 0.3,
          y: 0.3,
          pressure: 0.8,
          tiltX: -8,
          tiltY: 16,
          contact: true,
          barrel: false,
          eraser: false,
        },
      ],
    });
    sendAction.mockClear();

    // Nach >= 7 ms geht der naechste Stiftpunkt ohne rAF-Wartezeit sofort raus.
    now += 8;
    stage.dispatchEvent(
      pointerEvent('pointermove', {
        pointerType: 'pen',
        clientX: 128,
        clientY: 72,
        buttons: 1,
        pressure: 0.9,
      }),
    );
    expect(sendAction).toHaveBeenCalledWith({
      type: 'pen',
      pen: {
        x: 0.4,
        y: 0.4,
        pressure: 0.9,
        tiltX: 0,
        tiltY: 0,
        contact: true,
        barrel: false,
        eraser: false,
      },
    });
    sendAction.mockClear();

    stage.dispatchEvent(
      pointerEvent('pointerup', {
        pointerType: 'pen',
        clientX: 96,
        clientY: 54,
        buttons: 0,
        pressure: 0,
      }),
    );
    expect(sendAction).toHaveBeenCalledWith({
      type: 'pen',
      pen: {
        x: 0.3,
        y: 0.3,
        pressure: 0,
        tiltX: 0,
        tiltY: 0,
        contact: false,
        barrel: false,
        eraser: false,
      },
    });
    sendAction.mockClear();

    stage.dispatchEvent(
      pointerEvent('pointerleave', {
        pointerType: 'pen',
        clientX: 96,
        clientY: 54,
        buttons: 0,
      }),
    );
    expect(sendAction).toHaveBeenCalledWith({ type: 'pen', pen: null });
  });

  it('supports barrel-as-eraser, eraser toggle, pressure curve, and screen toggle', async () => {
    const { fixture, element, stage, sendAction, tabletShowScreen } = await setup({
      showScreen: true,
    });
    expect(tabletShowScreen()).toBe(true);

    const screenSwitch = element.querySelector('[aria-label="Bildschirm"]') as HTMLButtonElement;
    screenSwitch.click();
    fixture.detectChanges();
    expect(tabletShowScreen()).toBe(false);
    expect(element.querySelector('.drawing-tablet__pad')).not.toBeNull();

    const barrelSwitch = element.querySelector(
      '[aria-label="Taste = Radierer"]',
    ) as HTMLButtonElement;
    barrelSwitch.click();
    fixture.detectChanges();

    const curveSelect = element.querySelector('[aria-label="Druckkurve"]') as HTMLSelectElement;
    curveSelect.value = 'soft';
    curveSelect.dispatchEvent(new Event('change'));
    fixture.detectChanges();

    stage.dispatchEvent(
      pointerEvent('pointerdown', {
        pointerType: 'pen',
        clientX: 160,
        clientY: 90,
        buttons: 1 | 2,
        pressure: 0.5,
      }),
    );

    const call = sendAction.mock.calls[0]?.[0];
    expect(call.type).toBe('pen');
    expect(call.pen.eraser).toBe(true);
    expect(call.pen.barrel).toBe(false);
    expect(call.pen.pressure).toBeCloseTo(Math.pow(0.5, 0.65), 4);
  });

  it('ignores single-finger palm touch by default', async () => {
    const { stage, sendAction } = await setup({ showScreen: false });

    stage.dispatchEvent(
      pointerEvent('pointerdown', {
        pointerType: 'touch',
        pointerId: 10,
        clientX: 80,
        clientY: 80,
        buttons: 1,
      }),
    );
    stage.dispatchEvent(
      pointerEvent('pointermove', {
        pointerType: 'touch',
        pointerId: 10,
        clientX: 120,
        clientY: 90,
        buttons: 1,
      }),
    );
    stage.dispatchEvent(
      pointerEvent('pointerup', {
        pointerType: 'touch',
        pointerId: 10,
        clientX: 120,
        clientY: 90,
        buttons: 0,
      }),
    );
    expect(sendAction).not.toHaveBeenCalled();
  });

  it('shows undo, redo and eraser only when asked to', async () => {
    const { fixture, element, stage, sendAction } = await setup({ showScreen: false });
    const button = (label: string) =>
      element.querySelector<HTMLButtonElement>(`[aria-label="${label}"]`);
    const toggle = () => {
      button('Zeichen-Tasten')!.click();
      fixture.detectChanges();
    };
    expect(button('Rückgängig')).toBeNull();
    expect(button('Radierer')).toBeNull();

    toggle();
    button('Radierer')!.click();
    (element.querySelector('[aria-label="Rückgängig"]') as HTMLButtonElement).click();
    (element.querySelector('[aria-label="Wiederholen"]') as HTMLButtonElement).click();
    expect(sendAction).toHaveBeenNthCalledWith(1, { type: 'hotkey', keys: ['CTRL', 'Z'] });
    expect(sendAction).toHaveBeenNthCalledWith(2, { type: 'redo' });

    // Der Radierer darf nicht ohne sichtbaren Knopf an bleiben.
    toggle();
    stage.dispatchEvent(
      pointerEvent('pointerdown', {
        pointerType: 'pen',
        clientX: 160,
        clientY: 90,
        buttons: 1,
        pressure: 0.5,
      }),
    );
    expect(sendAction.mock.calls.at(-1)?.[0].pen.eraser).toBe(false);
  });
});
