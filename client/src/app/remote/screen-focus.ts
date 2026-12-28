export interface FocusArea {
  /** Sichtbarer Ausschnitt in CSS-Pixeln. */
  readonly stage: { readonly width: number; readonly height: number };
  /** Das Element mit dem Bild, ohne Vergroesserung. */
  readonly media: { readonly width: number; readonly height: number };
  /** Seitenverhaeltnis des PC-Bildschirms. */
  readonly aspect: number;
  /** Stelle im Bild von 0 bis 1, die sichtbar sein soll. */
  readonly spot: { readonly x: number; readonly y: number };
}

// Ab etwa dieser Breite ist Text eines 1080p-Bildschirms gut lesbar.
const READABLE_WIDTH = 1600;
// Auf dem hochkanten Handy bleibt so noch fast die halbe Breite des PCs zu sehen.
const MAX_SCALE = 2.2;

/** Vergroessert das Bild so, dass Text lesbar wird und die Stelle moeglichst mittig steht, ohne dass
 *  neben dem Bild Leere entsteht. Passend zu `transform-origin: 0 0`. */
export function focusTransform(area: FocusArea): { scale: number; x: number; y: number } {
  const { stage, media, aspect, spot } = area;
  // Im Vollbild liegt das Bild mit Raendern (object-fit: contain) im Element.
  const width = Math.min(media.width, media.height * aspect);
  const height = width / aspect;
  const target = stage.width * Math.min(MAX_SCALE, Math.max(1, READABLE_WIDTH / stage.width));
  const scale = Math.max(1, target / width);
  const shift = (visible: number, box: number, content: number, at: number): number => {
    const start = ((box - content) / 2) * scale;
    const size = content * scale;
    if (size <= visible) {
      return (visible - size) / 2 - start;
    }

    return Math.min(-start, Math.max(visible - size - start, visible / 2 - at * size - start));
  };

  return {
    scale,
    x: shift(stage.width, media.width, width, spot.x),
    y: shift(stage.height, media.height, height, spot.y),
  };
}
