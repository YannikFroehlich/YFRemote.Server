import { PressureCurve } from './server-config';

/** Wie `MaxPenBatch` am Server: hoechstens so viele Zwischenpunkte je Nachricht. */
export const MAX_PEN_BATCH = 32;

const CURVE_EXPONENTS: Readonly<Record<PressureCurve, number>> = {
  soft: 0.65,
  linear: 1,
  firm: 1.5,
};

/** Formt den rohen Stiftdruck (0-1) mit der gewaehlten Druckkurve. */
export function applyPressureCurve(raw: number, curve: PressureCurve): number {
  const clamped = Math.min(1, Math.max(0, Number.isFinite(raw) ? raw : 0));
  if (clamped === 0 || clamped === 1 || curve === 'linear') {
    return clamped;
  }

  return Math.pow(clamped, CURVE_EXPONENTS[curve]);
}

export interface RectBounds {
  readonly left: number;
  readonly top: number;
  readonly width: number;
  readonly height: number;
}

/** Rechnet eine Bildschirmposition im Browser auf 0-1 innerhalb eines eingepassten Bildes/Pads um. */
export function mapClientPointToRect(
  clientX: number,
  clientY: number,
  box: RectBounds,
  naturalWidth: number,
  naturalHeight: number,
  clampToRect: boolean,
): { x: number; y: number } | null {
  if (box.width <= 0 || box.height <= 0) {
    return null;
  }

  const scale =
    naturalWidth > 0 && naturalHeight > 0
      ? Math.min(box.width / naturalWidth, box.height / naturalHeight)
      : 0;
  const width = scale > 0 ? naturalWidth * scale : box.width;
  const height = scale > 0 ? naturalHeight * scale : box.height;
  const x = (clientX - box.left - (box.width - width) / 2) / width;
  const y = (clientY - box.top - (box.height - height) / 2) / height;
  if (!clampToRect && scale > 0 && (x < 0 || x > 1 || y < 0 || y > 1)) {
    return null;
  }

  return {
    x: Math.min(1, Math.max(0, x)),
    y: Math.min(1, Math.max(0, y)),
  };
}

/** Holt alle zusammengefassten S-Pen-Zwischenpunkte eines Move-Ereignisses (120-240 Hz). */
export function extractPenSamples(event: PointerEvent): readonly PointerEvent[] {
  const coalesced =
    typeof event.getCoalescedEvents === 'function' ? event.getCoalescedEvents() : [];
  return coalesced.length > 0 ? coalesced : [event];
}

/** Begrenzt eine Punktliste auf `maxCount` Eintraege und behaelt immer den letzten Punkt. */
export function downsampleBatch<T>(items: readonly T[], maxCount: number = MAX_PEN_BATCH): T[] {
  if (items.length <= maxCount) {
    return [...items];
  }

  if (maxCount <= 1) {
    return [items[items.length - 1]];
  }

  const result: T[] = [];
  const lastIndex = items.length - 1;
  for (let index = 0; index < maxCount - 1; index++) {
    result.push(items[Math.floor((index * lastIndex) / (maxCount - 1))]);
  }
  result.push(items[lastIndex]);
  return result;
}
