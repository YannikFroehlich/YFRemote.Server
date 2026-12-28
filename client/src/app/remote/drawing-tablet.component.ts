import {
  afterRenderEffect,
  ChangeDetectionStrategy,
  Component,
  computed,
  ElementRef,
  inject,
  OnDestroy,
  signal,
  viewChild,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { keepScreenAwake } from './device';
import {
  applyPressureCurve,
  downsampleBatch,
  extractPenSamples,
  mapClientPointToRect,
  MAX_PEN_BATCH,
} from './drawing-tablet';
import { REMOTE_ICON_PATHS } from './remote-icons';
import { USB_BRIDGE_PORT } from './pairing.service';
import { PenPoint, ScreenMonitor } from './remote.models';
import { RemoteService } from './remote.service';
import { distance, Point } from './screen-gestures';
import { SCREEN_CANVAS_VIDEO_PLAYER, SCREEN_VIDEO_PLAYER } from './screen-video';
import {
  PRESSURE_CURVES,
  PressureCurve,
  SCREEN_QUALITIES,
  ScreenQuality,
  SERVER_LOCATION,
} from './server-config';
import { MAX_SCROLL_DELTA, SCROLL_SCALE } from './touchpad/touchpad.component';
import { TranslationService } from './translation.service';

const PARALLEL_REQUESTS = 2;
const FRAME_INTERVAL_MS = 33;
const RETRY_MS = 1000;
const SCREEN_PROFILES: Readonly<
  Record<ScreenQuality, { pixelRatio: number; jpegQuality: number; videoKbps: number }>
> = {
  performance: { pixelRatio: 1, jpegQuality: 50, videoKbps: 4000 },
  balanced: { pixelRatio: 1.5, jpegQuality: 70, videoKbps: 8000 },
  quality: { pixelRatio: 3, jpegQuality: 85, videoKbps: 16000 },
};
const MAX_VIDEO_WIDTH = 2560;
const DRAG_THRESHOLD_PX = 8;
const ZOOM_STEP = 1.15;
const MAX_TOUCH_POINTS = 10;
// Scrollen/Touch auf 16 ms (~60/s) drosseln; der Stift hat ein eigenes 300/s-Limit am Server und
// sendet alle ~7 ms (120 Hz auf Samsung-Tablets) gleichmaessig statt in 16-ms-Bursts fuer glatte Kurven.
const INPUT_INTERVAL_MS = 16;
const PEN_FLUSH_INTERVAL_MS = 7;
// Druckanzeige in der Ecke mit ~30 Hz aktualisieren, damit Pointer-Events die UI nicht ueberlasten.
const PEN_INDICATOR_INTERVAL_MS = 33;
// PointerEvent.buttons eines Stifts mit Kontakt: Spitze (1) oder Radierer (32).
const PEN_CONTACT = 1 | 32;
const STALL_CHECK_MS = 1000;
const STALL_HINT_MS = 3000;
const STALL_RECONNECT_MS = 10000;

const delay = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

interface NativeTabletBridge {
  isAvailable?(): boolean;
  open?(
    token: string,
    monitor: string | null,
    pressureCurve: string,
    barrelEraser: boolean,
    quality: string,
    themeJson?: string,
  ): boolean;
}

const USB_VIDEO_FPS = 120;
const WIFI_VIDEO_FPS = 60;

interface PenIndicator {
  readonly x: number;
  readonly y: number;
  readonly pressure: number;
  readonly contact: boolean;
  readonly eraser: boolean;
}

@Component({
  selector: 'app-drawing-tablet',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './drawing-tablet.component.html',
  styleUrl: './drawing-tablet.component.scss',
  host: {
    '(document:fullscreenchange)': 'onFullscreenChange()',
    '(document:visibilitychange)': 'onVisibilityChange()',
  },
})
export class DrawingTabletComponent implements OnDestroy {
  private readonly remote = inject(RemoteService);
  protected readonly i18n = inject(TranslationService);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly document = inject(DOCUMENT);
  private readonly videoPlayer = inject(SCREEN_VIDEO_PLAYER);
  private readonly canvasPlayer = inject(SCREEN_CANVAS_VIDEO_PLAYER);
  private readonly serverLocation = inject(SERVER_LOCATION);
  private readonly usbMode =
    this.serverLocation.hostname === '127.0.0.1' && this.serverLocation.port === USB_BRIDGE_PORT;
  protected readonly iconPaths = REMOTE_ICON_PATHS;

  protected readonly screenAvailable = this.remote.screenAvailable;
  protected readonly showScreen = computed(
    () => this.remote.screenAvailable() && this.remote.tabletShowScreen(),
  );
  protected readonly pressureCurve = this.remote.tabletPressureCurve;
  protected readonly barrelEraser = this.remote.tabletBarrelEraser;
  protected readonly fingerTouch = this.remote.tabletFingerTouch;
  protected readonly quickButtons = this.remote.tabletQuickButtons;
  protected readonly eraserMode = signal(false);

  protected readonly qualities = SCREEN_QUALITIES;
  protected readonly quality = this.remote.screenQuality;
  protected readonly pressureCurves = PRESSURE_CURVES;
  protected readonly monitors = signal<readonly ScreenMonitor[]>([]);
  private readonly pressureCurveSelect =
    viewChild<ElementRef<HTMLSelectElement>>('pressureCurveSelect');
  private readonly qualitySelect = viewChild<ElementRef<HTMLSelectElement>>('qualitySelect');
  private readonly monitorSelect = viewChild<ElementRef<HTMLSelectElement>>('monitorSelect');
  private readonly syncSelectsEffect = afterRenderEffect(() => {
    const curveEl = this.pressureCurveSelect()?.nativeElement;
    const curve = this.pressureCurve();
    if (curveEl && curveEl.value !== curve) {
      curveEl.value = curve;
    }

    const qualityEl = this.qualitySelect()?.nativeElement;
    const quality = this.quality();
    if (qualityEl && qualityEl.value !== quality) {
      qualityEl.value = quality;
    }

    const monitorEl = this.monitorSelect()?.nativeElement;
    const selected = this.selectedMonitor();
    if (monitorEl && selected && monitorEl.value !== selected.id) {
      monitorEl.value = selected.id;
    }
  });

  protected readonly selectedMonitor = computed<ScreenMonitor | null>(() => {
    const list = this.monitors();
    if (list.length === 0) {
      return null;
    }

    const selected = this.remote.screenMonitor();
    return (
      list.find((candidate) => candidate.id === selected) ?? list.find((m) => m.primary) ?? list[0]
    );
  });

  protected readonly monitorAspectRatio = computed(() => {
    const monitor = this.selectedMonitor();
    return monitor && monitor.width > 0 && monitor.height > 0
      ? `${monitor.width} / ${monitor.height}`
      : '16 / 9';
  });

  protected readonly monitorAspectValue = computed(() => {
    const monitor = this.selectedMonitor();
    return monitor && monitor.width > 0 && monitor.height > 0
      ? monitor.width / monitor.height
      : 16 / 9;
  });

  protected readonly frame = signal<string | null>(null);
  protected readonly videoShown = signal(false);
  protected readonly canvasShown = signal(false);
  protected readonly blocked = signal(false);
  protected readonly stalled = signal(false);
  protected readonly fullscreen = signal(false);
  protected readonly menuOpen = signal(false);
  protected readonly handle = signal({ x: 0.94, y: 0.08 });
  protected readonly penIndicator = signal<PenIndicator | null>(null);

  protected readonly pressurePercent = computed(() => {
    const indicator = this.penIndicator();
    return indicator && indicator.contact ? Math.round(indicator.pressure * 100) : 0;
  });

  private readonly view = viewChild.required<ElementRef<HTMLElement>>('view');
  private readonly optionalView = viewChild<ElementRef<HTMLElement>>('view');
  private readonly stage = viewChild.required<ElementRef<HTMLElement>>('stage');
  private readonly canvas = viewChild<ElementRef<HTMLCanvasElement>>('canvas');
  private readonly video = viewChild<ElementRef<HTMLVideoElement>>('video');
  private readonly image = viewChild<ElementRef<HTMLImageElement>>('image');

  private readonly fullscreenSupported =
    typeof this.document.documentElement.requestFullscreen === 'function' &&
    this.document.fullscreenEnabled !== false;
  protected readonly nativeTabletAvailable = Boolean(this.nativeBridge()?.isAvailable?.());

  private handleOrigin: { pointerId: number; x: number; y: number } | null = null;
  private handleMoved = false;

  // Stift-Zustand und Frame-Buendelung fuer 120-240 Hz S-Pen-Kurven.
  private penInRange = false;
  private lastPenState: PenPoint | null = null;
  private pendingPenPoints: PenPoint[] = [];
  private penFrame: number | null = null;
  private lastPenAt = 0;
  private lastIndicatorAt = 0;
  private canvasFallback = false;

  // Finger: entweder echter Touch (Schalter "Finger") oder 2-Finger-Zoom/Scroll (Standard).
  private readonly touchSlots = new Map<number, { id: number; clientX: number; clientY: number }>();
  private touchFrame: number | null = null;
  private lastTouchAt = 0;

  private readonly gesturePointers = new Map<number, Point>();
  private pinchStart: { distance: number; center: Point } | null = null;
  private gestureMode: 'scroll' | 'zoom' | null = null;
  private zoomDistance = 0;
  private lastPinchCenter: Point | null = null;
  private scrollTarget: { x: number; y: number } | null = null;
  private pendingScrollX = 0;
  private pendingScrollY = 0;
  private scrollFrame: number | null = null;
  private lastScrollAt = 0;

  private streamGeneration = 0;
  private videoAbort: AbortController | null = null;
  private jpegAbort = new AbortController();
  private stopped = false;
  private requested = 0;
  private shown = 0;
  private lastDataAt = Date.now();
  private lastReconnectAt = 0;
  private readonly stallTimer = setInterval(() => this.checkStall(), STALL_CHECK_MS);

  constructor() {
    keepScreenAwake();
    void this.loadMonitors();
    if (this.showScreen()) {
      this.startStream();
    }
  }

  ngOnDestroy(): void {
    this.stopped = true;
    clearInterval(this.stallTimer);
    this.stopStream();
    this.liftPenAndTouches();
    if (this.scrollFrame !== null) {
      cancelAnimationFrame(this.scrollFrame);
    }
    if (this.fullscreen()) {
      void this.document.exitFullscreen?.().catch(() => undefined);
    }
  }

  private async loadMonitors(): Promise<void> {
    const monitors = await this.remote.readScreenMonitors();
    if (monitors !== null && !this.stopped) {
      this.monitors.set(monitors);
    }
  }

  protected isSelectedMonitor(monitor: ScreenMonitor): boolean {
    const selected = this.remote.screenMonitor();
    return this.monitors().some((candidate) => candidate.id === selected)
      ? monitor.id === selected
      : monitor.primary;
  }

  protected selectMonitor(event: Event): void {
    this.liftPenAndTouches();
    this.remote.saveScreenMonitor((event.target as HTMLSelectElement).value);
    if (this.showScreen()) {
      this.videoAbort?.abort();
      this.jpegAbort.abort();
      this.jpegAbort = new AbortController();
    }
  }

  protected selectQuality(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    const quality = this.qualities.find((candidate) => candidate === value);
    if (quality !== undefined) {
      this.remote.saveScreenQuality(quality);
      if (this.showScreen()) {
        this.videoAbort?.abort();
      }
    }
  }

  protected selectPressureCurve(event: Event): void {
    const value = (event.target as HTMLSelectElement).value;
    const curve = this.pressureCurves.find((candidate) => candidate === value);
    if (curve !== undefined) {
      this.remote.saveTabletPressureCurve(curve);
    }
  }

  protected toggleShowScreen(): void {
    const next = !this.remote.tabletShowScreen();
    this.remote.saveTabletShowScreen(next);
    if (next && this.remote.screenAvailable()) {
      this.startStream();
    } else {
      this.stopStream();
    }
  }

  protected toggleEraserMode(): void {
    this.eraserMode.update((on) => !on);
  }

  protected toggleBarrelEraser(): void {
    this.remote.saveTabletBarrelEraser(!this.remote.tabletBarrelEraser());
  }

  protected toggleFingerTouch(): void {
    this.liftAllTouches();
    this.gesturePointers.clear();
    this.pinchStart = null;
    this.gestureMode = null;
    this.remote.saveTabletFingerTouch(!this.remote.tabletFingerTouch());
  }

  protected toggleQuickButtons(): void {
    this.remote.saveTabletQuickButtons(!this.remote.tabletQuickButtons());
    // Ohne den Knopf liesse sich der Radierer nicht mehr ausschalten.
    this.eraserMode.set(false);
  }

  protected undo(): void {
    this.remote.sendAction({ type: 'hotkey', keys: ['CTRL', 'Z'] });
  }

  protected redo(): void {
    this.remote.sendAction({ type: 'redo' });
  }

  protected onHandleDown(event: PointerEvent): void {
    this.handleOrigin = { pointerId: event.pointerId, x: event.clientX, y: event.clientY };
    this.handleMoved = false;
    try {
      (event.currentTarget as HTMLElement).setPointerCapture?.(event.pointerId);
    } catch {
      // Zeiger bereits beendet.
    }
  }

  protected onHandleMove(event: PointerEvent): void {
    const origin = this.handleOrigin;
    if (origin === null || origin.pointerId !== event.pointerId) {
      return;
    }

    const point = { x: event.clientX, y: event.clientY };
    if (!this.handleMoved && distance(origin, point) < DRAG_THRESHOLD_PX) {
      return;
    }

    this.handleMoved = true;
    const view = this.view().nativeElement.getBoundingClientRect();
    this.handle.set({
      x: Math.min(1, Math.max(0, (point.x - view.left) / view.width)),
      y: Math.min(1, Math.max(0, (point.y - view.top) / view.height)),
    });
  }

  protected onHandleEnd(): void {
    this.handleOrigin = null;
  }

  protected toggleMenu(): void {
    if (this.handleMoved) {
      this.handleMoved = false;
      return;
    }

    this.menuOpen.update((open) => !open);
  }

  protected onPointerDown(event: PointerEvent): void {
    if (this.menuOpen()) {
      this.menuOpen.set(false);
      return;
    }

    if (event.pointerType === 'pen') {
      this.capturePointer(event);
      this.handlePenImmediate(event, true);
      return;
    }

    if (event.pointerType === 'touch') {
      // Sobald der Stift in Reichweite ist, werden versehentliche Handballen-Kontakte verworfen.
      if (this.penInRange) {
        return;
      }

      this.capturePointer(event);
      if (this.fingerTouch()) {
        this.trackTouchDown(event);
      } else {
        this.trackGestureDown(event);
      }
      return;
    }

    // Maus zum Testen am Desktop: links zeichnet wie ein Stift mit halbem Druck.
    if (event.pointerType === 'mouse' && event.button === 0) {
      this.capturePointer(event);
      this.handlePenImmediate(event, true);
    }
  }

  protected onPointerMove(event: PointerEvent): void {
    if (event.pointerType === 'pen') {
      this.handlePenMove(event);
      return;
    }

    if (event.pointerType === 'touch') {
      if (this.penInRange) {
        return;
      }

      if (this.fingerTouch()) {
        this.trackTouchMove(event);
      } else {
        this.trackGestureMove(event);
      }
      return;
    }

    if (event.pointerType === 'mouse' && (event.buttons & 1) !== 0) {
      this.handlePenMove(event);
    }
  }

  protected onPointerEnd(event: PointerEvent): void {
    if (event.pointerType === 'pen') {
      if (event.type === 'pointercancel') {
        this.sendPenOutOfRange();
      } else {
        this.handlePenImmediate(event, false);
      }
      return;
    }

    if (event.pointerType === 'touch') {
      if (this.fingerTouch()) {
        this.trackTouchEnd(event);
      } else {
        this.trackGestureEnd(event);
      }
      return;
    }

    if (event.pointerType === 'mouse' && this.penInRange) {
      this.sendPenOutOfRange();
    }
  }

  protected onPointerLeave(event: PointerEvent): void {
    if (event.pointerType === 'pen' && (event.buttons & PEN_CONTACT) === 0) {
      this.sendPenOutOfRange();
    }
  }

  protected onContextMenu(event: Event): void {
    event.preventDefault();
  }

  protected openNativeTablet(): boolean {
    const bridge = this.nativeBridge();
    const token = this.remote.pairingToken?.() ?? null;
    if (!bridge?.open || !token) {
      return false;
    }

    this.liftPenAndTouches();
    this.menuOpen.set(false);
    const styles = this.document.defaultView?.getComputedStyle(this.document.documentElement);
    const themeJson = styles
      ? JSON.stringify({
          background: styles.getPropertyValue('--bg').trim(),
          surface: styles.getPropertyValue('--surface').trim(),
          line: styles.getPropertyValue('--line').trim(),
          text: styles.getPropertyValue('--text').trim(),
          accent: styles.getPropertyValue('--accent').trim(),
          danger: styles.getPropertyValue('--danger').trim(),
        })
      : '';
    return bridge.open(
      token,
      this.remote.screenMonitor(),
      this.pressureCurve(),
      this.barrelEraser(),
      this.quality(),
      themeJson,
    );
  }

  private nativeBridge(): NativeTabletBridge | undefined {
    return (globalThis as { YFRemoteTablet?: NativeTabletBridge }).YFRemoteTablet;
  }

  protected async toggleFullscreen(): Promise<void> {
    if (!this.fullscreen() && this.showScreen() && this.openNativeTablet()) {
      return;
    }

    if (!this.fullscreenSupported) {
      this.fullscreen.update((on) => !on);
      this.menuOpen.set(false);
      if (this.showScreen()) {
        this.videoAbort?.abort();
      }
      return;
    }

    if (this.fullscreen()) {
      await this.document.exitFullscreen?.().catch(() => undefined);
      return;
    }

    try {
      await this.view().nativeElement.requestFullscreen();
      const orientation = this.document.defaultView?.screen.orientation as
        { lock?: (orientation: string) => Promise<void> } | undefined;
      await orientation?.lock?.('landscape');
    } catch {
      // Kein Vollbild oder keine Ausrichtungssperre moeglich.
    }
  }

  protected onFullscreenChange(): void {
    this.fullscreen.set(this.document.fullscreenElement === this.view().nativeElement);
    this.menuOpen.set(false);
    if (this.showScreen()) {
      this.videoAbort?.abort();
    }
  }

  protected onVisibilityChange(): void {
    if (this.document.hidden) {
      this.videoAbort?.abort();
      this.liftPenAndTouches();
      this.gesturePointers.clear();
      this.pinchStart = null;
      this.gestureMode = null;
    } else {
      this.noteData();
    }
  }

  private capturePointer(event: PointerEvent): void {
    try {
      (event.currentTarget as HTMLElement).setPointerCapture?.(event.pointerId);
    } catch {
      // Zeiger bereits beendet.
    }
  }

  private buildPenPoint(event: PointerEvent, forceContact?: boolean): PenPoint | null {
    const contact = forceContact ?? (event.buttons & PEN_CONTACT) !== 0;
    const position = this.toCanvasPosition(event.clientX, event.clientY, contact);
    if (position === null) {
      return null;
    }

    const rawBarrel = (event.buttons & 2) !== 0;
    const rawEraser = (event.buttons & 32) !== 0;
    const eraser = rawEraser || this.eraserMode() || (this.barrelEraser() && rawBarrel);
    const barrel = rawBarrel && !this.barrelEraser();
    const rawPressure = contact ? event.pressure || 0.5 : 0;
    const pressure = contact ? applyPressureCurve(rawPressure, this.pressureCurve()) : 0;
    return {
      x: position.x,
      y: position.y,
      pressure,
      tiltX: Math.min(90, Math.max(-90, event.tiltX ?? 0)),
      tiltY: Math.min(90, Math.max(-90, event.tiltY ?? 0)),
      contact,
      barrel,
      eraser,
    };
  }

  private handlePenImmediate(event: PointerEvent, contact: boolean): void {
    const point = this.buildPenPoint(event, contact);
    if (point === null) {
      if (this.penInRange) {
        this.sendPenOutOfRange();
      }
      return;
    }

    this.pendingPenPoints.push(point);
    this.updatePenIndicator(point, true);
    this.flushPenBatch();
  }

  private handlePenMove(event: PointerEvent): void {
    const samples = extractPenSamples(event);
    let stateChanged = false;
    let lastValid: PenPoint | null = null;

    for (const sample of samples) {
      const point = this.buildPenPoint(sample);
      if (point === null) {
        continue;
      }

      const previous = lastValid ?? this.lastPenState;
      if (
        previous !== null &&
        (previous.contact !== point.contact ||
          previous.barrel !== point.barrel ||
          previous.eraser !== point.eraser)
      ) {
        stateChanged = true;
      }

      this.pendingPenPoints.push(point);
      lastValid = point;
    }

    if (lastValid === null) {
      if (this.penInRange && (event.buttons & PEN_CONTACT) === 0) {
        this.sendPenOutOfRange();
      }
      return;
    }

    this.updatePenIndicator(lastValid, stateChanged);
    // Sofort senden, sobald der 7-ms-Takt abgelaufen ist, statt auf den naechsten rAF zu warten.
    if (stateChanged || performance.now() - this.lastPenAt >= PEN_FLUSH_INTERVAL_MS) {
      this.flushPenBatch();
    } else {
      this.schedulePenFlush();
    }
  }

  private schedulePenFlush(): void {
    if (this.penFrame !== null) {
      return;
    }

    this.penFrame = requestAnimationFrame(() => {
      this.penFrame = null;
      if (performance.now() - this.lastPenAt < PEN_FLUSH_INTERVAL_MS) {
        this.schedulePenFlush();
      } else {
        this.flushPenBatch();
      }
    });
  }

  private flushPenBatch(): void {
    if (this.penFrame !== null) {
      cancelAnimationFrame(this.penFrame);
      this.penFrame = null;
    }

    if (this.pendingPenPoints.length === 0) {
      return;
    }

    const batch = downsampleBatch(this.pendingPenPoints, MAX_PEN_BATCH);
    this.pendingPenPoints = [];
    this.lastPenState = batch[batch.length - 1];
    this.penInRange = true;
    this.lastPenAt = performance.now();
    const monitor = this.remote.screenMonitor();
    const monitorPart = monitor === null ? {} : { monitor };
    if (batch.length === 1) {
      this.remote.sendAction({ type: 'pen', pen: batch[0], ...monitorPart });
    } else {
      this.remote.sendAction({ type: 'pen', penPoints: batch, ...monitorPart });
    }
  }

  private sendPenOutOfRange(): void {
    this.flushPenBatch();
    if (!this.penInRange) {
      this.penIndicator.set(null);
      return;
    }

    this.penInRange = false;
    this.lastPenState = null;
    this.penIndicator.set(null);
    const monitor = this.remote.screenMonitor();
    this.remote.sendAction({ type: 'pen', pen: null, ...(monitor === null ? {} : { monitor }) });
  }

  private updatePenIndicator(point: PenPoint, force = false): void {
    const now = performance.now();
    if (!force && this.showScreen() && now - this.lastIndicatorAt < PEN_INDICATOR_INTERVAL_MS) {
      return;
    }

    this.lastIndicatorAt = now;
    this.penIndicator.set({
      x: point.x,
      y: point.y,
      pressure: point.pressure,
      contact: point.contact,
      eraser: point.eraser,
    });
  }

  private toCanvasPosition(
    clientX: number,
    clientY: number,
    clampToRect: boolean,
  ): { x: number; y: number } | null {
    if (this.showScreen()) {
      const media = this.canvasShown()
        ? this.canvas()?.nativeElement
        : this.videoShown()
          ? this.video()?.nativeElement
          : this.image()?.nativeElement;
      if (media !== undefined) {
        const [naturalWidth, naturalHeight] =
          media instanceof HTMLCanvasElement
            ? [media.width, media.height]
            : media instanceof HTMLVideoElement
              ? [media.videoWidth, media.videoHeight]
              : [media.naturalWidth, media.naturalHeight];
        return mapClientPointToRect(
          clientX,
          clientY,
          media.getBoundingClientRect(),
          naturalWidth,
          naturalHeight,
          clampToRect,
        );
      }
    }

    const stage = this.stage().nativeElement;
    const monitor = this.selectedMonitor();
    const naturalWidth = monitor?.width ?? 16;
    const naturalHeight = monitor?.height ?? 9;
    return mapClientPointToRect(
      clientX,
      clientY,
      stage.getBoundingClientRect(),
      naturalWidth,
      naturalHeight,
      clampToRect,
    );
  }

  private trackTouchDown(event: PointerEvent): void {
    const used = new Set(Array.from(this.touchSlots.values(), (slot) => slot.id));
    let id = 0;
    while (used.has(id) && id < MAX_TOUCH_POINTS) {
      id++;
    }
    if (id >= MAX_TOUCH_POINTS) {
      return;
    }

    this.touchSlots.set(event.pointerId, { id, clientX: event.clientX, clientY: event.clientY });
    this.sendTouch();
  }

  private trackTouchMove(event: PointerEvent): void {
    const slot = this.touchSlots.get(event.pointerId);
    if (slot === undefined) {
      return;
    }

    slot.clientX = event.clientX;
    slot.clientY = event.clientY;
    this.scheduleTouch();
  }

  private trackTouchEnd(event: PointerEvent): void {
    if (this.touchSlots.delete(event.pointerId)) {
      this.sendTouch();
    }
  }

  private scheduleTouch(): void {
    if (this.touchFrame !== null) {
      return;
    }

    this.touchFrame = requestAnimationFrame(() => {
      this.touchFrame = null;
      if (performance.now() - this.lastTouchAt < INPUT_INTERVAL_MS) {
        this.scheduleTouch();
      } else {
        this.sendTouch();
      }
    });
  }

  private sendTouch(): void {
    if (this.touchFrame !== null) {
      cancelAnimationFrame(this.touchFrame);
      this.touchFrame = null;
    }

    const points = Array.from(this.touchSlots.values()).flatMap(({ id, clientX, clientY }) => {
      const position = this.toCanvasPosition(clientX, clientY, true);
      return position ? [{ id, ...position }] : [];
    });
    const monitor = this.remote.screenMonitor();
    this.lastTouchAt = performance.now();
    this.remote.sendAction({ type: 'touch', points, ...(monitor === null ? {} : { monitor }) });
  }

  private liftAllTouches(): void {
    if (this.touchSlots.size === 0) {
      return;
    }

    this.touchSlots.clear();
    this.sendTouch();
  }

  private liftPenAndTouches(): void {
    this.sendPenOutOfRange();
    this.liftAllTouches();
  }

  // Zwei Finger ohne Schalter "Finger": Zoomen (Strg+Mausrad) und Verschieben (Scrollen) der Leinwand.
  private trackGestureDown(event: PointerEvent): void {
    this.gesturePointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
    if (this.gesturePointers.size === 2) {
      const center = this.fingersCenter();
      this.pinchStart = { distance: this.fingersDistance(), center };
      this.zoomDistance = this.pinchStart.distance;
      this.lastPinchCenter = center;
      this.gestureMode = null;
      this.scrollTarget = this.toCanvasPosition(center.x, center.y, true);
    }
  }

  private trackGestureMove(event: PointerEvent): void {
    if (!this.gesturePointers.has(event.pointerId)) {
      return;
    }

    this.gesturePointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
    if (
      this.gesturePointers.size !== 2 ||
      this.pinchStart === null ||
      this.lastPinchCenter === null
    ) {
      return;
    }

    const center = this.fingersCenter();
    const fingers = this.fingersDistance();
    if (this.gestureMode === null) {
      const moved = distance(this.pinchStart.center, center);
      const spread = Math.abs(fingers - this.pinchStart.distance);
      if (Math.max(moved, spread) < DRAG_THRESHOLD_PX) {
        return;
      }

      this.gestureMode = spread > moved ? 'zoom' : 'scroll';
      this.zoomDistance = Math.max(1, fingers);
      this.lastPinchCenter = center;
      return;
    }

    if (this.gestureMode === 'zoom') {
      this.zoomPc(fingers);
    } else {
      this.scrollPc(center.x - this.lastPinchCenter.x, center.y - this.lastPinchCenter.y);
      this.lastPinchCenter = center;
    }
  }

  private trackGestureEnd(event: PointerEvent): void {
    this.gesturePointers.delete(event.pointerId);
    if (this.gesturePointers.size < 2) {
      this.pinchStart = null;
      this.gestureMode = null;
      this.lastPinchCenter = null;
      this.scrollTarget = null;
    }
  }

  private fingersDistance(): number {
    const [first, second] = this.gesturePointers.values();
    return distance(first, second);
  }

  private fingersCenter(): Point {
    const [first, second] = this.gesturePointers.values();
    return { x: (first.x + second.x) / 2, y: (first.y + second.y) / 2 };
  }

  private scrollPc(deltaX: number, deltaY: number): void {
    this.moveToScrollTarget();
    const scale = SCROLL_SCALE * this.remote.scrollSpeed() * (this.remote.invertScroll() ? -1 : 1);
    this.pendingScrollX -= deltaX * scale;
    this.pendingScrollY += deltaY * scale;
    this.scheduleScroll();
  }

  private scheduleScroll(): void {
    if (this.scrollFrame !== null) {
      return;
    }

    this.scrollFrame = requestAnimationFrame(() => {
      this.scrollFrame = null;
      if (performance.now() - this.lastScrollAt < INPUT_INTERVAL_MS) {
        this.scheduleScroll();
        return;
      }

      const clamp = (value: number) =>
        Math.max(-MAX_SCROLL_DELTA, Math.min(MAX_SCROLL_DELTA, Math.round(value)));
      const x = clamp(this.pendingScrollX);
      const y = clamp(this.pendingScrollY);
      this.pendingScrollX -= x;
      this.pendingScrollY -= y;
      if (x !== 0 || y !== 0) {
        this.lastScrollAt = performance.now();
        this.remote.sendAction({
          type: 'mouseScroll',
          ...(y !== 0 ? { delta: y } : {}),
          ...(x !== 0 ? { deltaX: x } : {}),
        });
      }
    });
  }

  private zoomPc(fingers: number): void {
    this.moveToScrollTarget();
    while (fingers >= this.zoomDistance * ZOOM_STEP) {
      this.zoomDistance *= ZOOM_STEP;
      this.remote.sendAction({ type: 'mouseZoom', delta: 120 });
    }
    while (fingers <= this.zoomDistance / ZOOM_STEP) {
      this.zoomDistance /= ZOOM_STEP;
      this.remote.sendAction({ type: 'mouseZoom', delta: -120 });
    }
  }

  private moveToScrollTarget(): void {
    if (this.scrollTarget !== null) {
      const monitor = this.remote.screenMonitor();
      this.remote.sendAction({
        type: 'screenMove',
        ...this.scrollTarget,
        ...(monitor === null ? {} : { monitor }),
      });
      this.scrollTarget = null;
    }
  }

  // Bildschirm-Uebertragung (nur aktiv, solange der Schalter "Bildschirm" eingeschaltet ist).
  private startStream(): void {
    const generation = ++this.streamGeneration;
    this.jpegAbort = new AbortController();
    this.noteData();
    void this.runStream(generation);
  }

  private stopStream(): void {
    this.streamGeneration++;
    this.videoAbort?.abort();
    this.videoAbort = null;
    this.jpegAbort.abort();
    const video = this.video()?.nativeElement;
    if (video !== undefined) {
      video.removeAttribute('src');
      video.load();
    }
    this.videoShown.set(false);
    this.canvasShown.set(false);
    this.blocked.set(false);
    this.stalled.set(false);
    this.show(null);
  }

  private isStreamActive(generation: number): boolean {
    return !this.stopped && this.streamGeneration === generation && this.showScreen();
  }

  private async runStream(generation: number): Promise<void> {
    if (
      (this.canvasPlayer !== null || this.videoPlayer !== null) &&
      (await this.runVideo(generation))
    ) {
      return;
    }

    for (let index = 0; index < PARALLEL_REQUESTS; index++) {
      void this.runJpeg(generation);
    }
  }

  private async runVideo(generation: number): Promise<boolean> {
    let played = false;
    while (this.isStreamActive(generation)) {
      if (this.document.hidden) {
        await delay(RETRY_MS);
        continue;
      }

      const useCanvas = this.canvasPlayer !== null && !this.canvasFallback;
      const canvasElement = this.canvas()?.nativeElement;
      const videoElement = this.video()?.nativeElement;
      const targetReady = useCanvas ? canvasElement !== undefined : videoElement !== undefined;
      if (!targetReady || this.host.nativeElement.clientWidth === 0) {
        await delay(50);
        continue;
      }

      const abort = new AbortController();
      this.videoAbort = abort;
      const profile = SCREEN_PROFILES[this.quality()];
      const width = Math.min(MAX_VIDEO_WIDTH, this.viewWidth() * profile.pixelRatio);
      const kbps = Math.round(profile.videoKbps * Math.max(1, (width / 1920) ** 2));
      const stream = await this.remote.openScreenVideo(
        width,
        kbps,
        abort.signal,
        this.remote.screenMonitor(),
        this.usbMode ? USB_VIDEO_FPS : WIFI_VIDEO_FPS,
      );
      if (!this.isStreamActive(generation)) {
        return true;
      }

      this.blocked.set(stream === 'blocked');
      if (stream === 'blocked') {
        this.videoShown.set(false);
        this.canvasShown.set(false);
        const still = await this.remote.readScreen(
          width,
          profile.jpegQuality,
          this.remote.screenMonitor(),
          this.jpegAbort.signal,
        );
        if (!this.isStreamActive(generation)) {
          return true;
        }
        if (still instanceof Blob) {
          this.blocked.set(false);
          this.noteData();
          this.show(URL.createObjectURL(still));
          await delay(FRAME_INTERVAL_MS);
          continue;
        }
      }

      if (!abort.signal.aborted && (stream === 'unsupported' || (stream === null && !played))) {
        this.videoShown.set(false);
        this.canvasShown.set(false);
        return false;
      }

      if (stream !== null && stream !== 'blocked' && stream !== 'unsupported') {
        let roundPlayed = false;
        try {
          if (useCanvas && canvasElement !== undefined) {
            await this.canvasPlayer!.play(
              stream.body,
              canvasElement,
              stream.codec,
              abort.signal,
              () => {
                if (!this.isStreamActive(generation)) {
                  return;
                }
                played = true;
                roundPlayed = true;
                this.canvasShown.set(true);
                this.videoShown.set(false);
                this.show(null);
                this.noteData();
              },
            );
          } else if (this.videoPlayer !== null && videoElement !== undefined) {
            await this.videoPlayer.play(
              stream.body,
              videoElement,
              stream.codec,
              abort.signal,
              () => {
                if (!this.isStreamActive(generation)) {
                  return;
                }
                played = true;
                roundPlayed = true;
                this.videoShown.set(true);
                this.canvasShown.set(false);
                this.show(null);
                this.noteData();
              },
              true,
            );
          }
        } catch {
          // Strom abgerissen oder Decoder nicht unterstuetzt.
        }

        if (!roundPlayed && useCanvas && !abort.signal.aborted && this.videoPlayer !== null) {
          // WebCodecs fehlgeschlagen: direkt auf MediaSource (<video>) zurueckfallen.
          this.canvasFallback = true;
          this.canvasShown.set(false);
          continue;
        }

        // Abgebrochen (Qualitaet, Monitor, Vollbild) heisst nicht, dass Video hier nicht geht.
        if (!played && !abort.signal.aborted) {
          return false;
        }
      }

      if (!abort.signal.aborted) {
        await delay(RETRY_MS);
      }
    }

    return true;
  }

  private async runJpeg(generation: number): Promise<void> {
    while (this.isStreamActive(generation)) {
      const started = Date.now();
      if (this.document.hidden) {
        await delay(RETRY_MS);
        continue;
      }

      const profile = SCREEN_PROFILES[this.quality()];
      const sequence = ++this.requested;
      const result = await this.remote.readScreen(
        this.viewWidth() * profile.pixelRatio,
        profile.jpegQuality,
        this.remote.screenMonitor(),
        this.jpegAbort.signal,
      );
      if (!this.isStreamActive(generation)) {
        return;
      }

      this.blocked.set(result === 'blocked');
      if (result instanceof Blob) {
        this.noteData();
        if (sequence > this.shown) {
          this.shown = sequence;
          this.show(URL.createObjectURL(result));
        }
        await delay(Math.max(0, FRAME_INTERVAL_MS - (Date.now() - started)));
      } else {
        await delay(RETRY_MS);
      }
    }
  }

  private viewWidth(): number {
    return this.optionalView()?.nativeElement.clientWidth || this.host.nativeElement.clientWidth;
  }

  private noteData(): void {
    this.lastDataAt = Date.now();
    this.stalled.set(false);
  }

  private checkStall(): void {
    if (!this.showScreen()) {
      this.stalled.set(false);
      return;
    }

    const now = Date.now();
    const watching =
      !this.document.hidden &&
      !this.blocked() &&
      (this.canvasShown() || this.videoShown() || this.frame() !== null);
    this.stalled.set(watching && now - this.lastDataAt >= STALL_HINT_MS);
    if (watching && now - Math.max(this.lastDataAt, this.lastReconnectAt) >= STALL_RECONNECT_MS) {
      this.lastReconnectAt = now;
      this.videoAbort?.abort();
      this.jpegAbort.abort();
      this.jpegAbort = new AbortController();
    }
  }

  private show(src: string | null): void {
    const previous = this.frame();
    this.frame.set(src);
    if (previous !== null) {
      URL.revokeObjectURL(previous);
    }
  }
}
