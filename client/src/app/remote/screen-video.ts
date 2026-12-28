import { InjectionToken } from '@angular/core';

/** Spielt den H.264-Strom von `GET /screen/video` in `video` ab, bis er endet oder `signal`
 *  abbricht; `onFrame` meldet jedes angekommene Bild. `live` zieht beim Zeichnen die geringste
 *  Verzoegerung einem ruhigen Bild vor. In Tests durch eine Attrappe ersetzt. */
export interface ScreenVideoPlayer {
  play(
    body: ReadableStream<Uint8Array<ArrayBuffer>>,
    video: HTMLVideoElement,
    codec: string,
    signal: AbortSignal,
    onFrame: () => void,
    live?: boolean,
  ): Promise<void>;
}

/** Spielt den H.264-Strom von `GET /screen/video` per WebCodecs direkt auf ein `<canvas>` ab -
 *  ohne `<video>`/MediaSource-Puffer fuer minimale Latenz beim Zeichnen. */
export interface ScreenCanvasVideoPlayer {
  play(
    body: ReadableStream<Uint8Array<ArrayBuffer>>,
    canvas: HTMLCanvasElement,
    codec: string,
    signal: AbortSignal,
    onFrame: () => void,
  ): Promise<void>;
}

/** `null` ohne WebCodecs (z. B. unsicheres HTTP im LAN oder aeltere Browser) - dann uebernimmt MSE. */
export const SCREEN_CANVAS_VIDEO_PLAYER = new InjectionToken<ScreenCanvasVideoPlayer | null>(
  'SCREEN_CANVAS_VIDEO_PLAYER',
  {
    providedIn: 'root',
    factory: () =>
      hasWebCodecs(globalThis)
        ? {
            play: (body, canvas, codec, signal, onFrame) =>
              playFmp4OnCanvas(body, canvas, codec, signal, onFrame),
          }
        : null,
  },
);

export function hasWebCodecs(scope: object): boolean {
  const candidate = scope as { VideoDecoder?: unknown; EncodedVideoChunk?: unknown };
  return (
    typeof candidate.VideoDecoder === 'function' &&
    typeof candidate.EncodedVideoChunk === 'function'
  );
}

/** `null` ohne MediaSource und ManagedMediaSource (alte Browser) - dann bleibt es bei JPEG. */
export const SCREEN_VIDEO_PLAYER = new InjectionToken<ScreenVideoPlayer | null>(
  'SCREEN_VIDEO_PLAYER',
  {
    providedIn: 'root',
    factory: () => {
      const Source = findMediaSource(globalThis);
      return Source
        ? {
            play: (body, video, codec, signal, onFrame, live) =>
              playFmp4Stream(Source, body, video, codec, signal, onFrame, live),
          }
        : null;
    },
  },
);

export interface MediaSourceConstructor {
  new (): MediaSource;
  isTypeSupported(type: string): boolean;
}

/** MediaSource, sonst ManagedMediaSource: Safari auf dem iPhone kennt nur diese (ab iOS 17.1). */
export function findMediaSource(scope: object): MediaSourceConstructor | null {
  const { MediaSource, ManagedMediaSource } = scope as {
    MediaSource?: MediaSourceConstructor;
    ManagedMediaSource?: MediaSourceConstructor;
  };
  return (
    [MediaSource, ManagedMediaSource].find(
      (candidate) =>
        typeof candidate === 'function' &&
        candidate.isTypeSupported('video/mp4; codecs="avc1.4d0028"'),
    ) ?? null
  );
}

// Der Server zaehlt jedes Bild als 1/60 s Videozeit, egal wie selten es kommt. Kommen Bilder
// langsamer, wartet das Video am Pufferende und zeigt jedes sofort; liegt mehr vor (Stau), holt es
// auf und springt notfalls ans Live-Ende. Das WLAN liefert nie ganz gleichmaessig: `smooth` haelt
// darum rund 0,1 s Reserve und holt kleine Rueckstaende unmerklich auf. `live` spart diese Reserve
// fuer das Zeichnen und nimmt Ruckler in Kauf.
interface Pacing {
  /** Abstand zum Live-Ende nach einem Sprung. */
  readonly edge: number;
  readonly catchUp: number;
  readonly fastCatchUp: number;
  readonly jump: number;
}
const SMOOTH: Pacing = { edge: 0.1, catchUp: 0.1, fastCatchUp: 0.3, jump: 1 };
const LIVE: Pacing = { edge: 0.01, catchUp: 0.035, fastCatchUp: 0.035, jump: 0.2 };
const GENTLE_RATE = 1.1;
// Alten Puffer verwerfen, sonst laeuft der Speicher des Browsers voll. Der Server setzt alle
// 2 s Videozeit ein Schluesselbild, bis dahin darf der Browser loeschen.
const KEEP_SECONDS = 10;
const TRIM_SECONDS = 30;
const DEFAULT_TIMESCALE = 60000;
const KEYFRAME_FLAG = 0x02000000;

export interface ParsedFmp4Box {
  readonly type: string;
  readonly payload: Uint8Array;
}

/** Zerlegt einen laufenden fMP4-Bytestrom unabhaengig von Chunk-Grenzen in Top-Level-Boxen. */
export class Fmp4BoxParser {
  private pending = new Uint8Array(0);

  push(chunk: Uint8Array): ParsedFmp4Box[] {
    if (chunk.byteLength === 0) {
      return [];
    }

    const combined = new Uint8Array(this.pending.byteLength + chunk.byteLength);
    combined.set(this.pending, 0);
    combined.set(chunk, this.pending.byteLength);

    const boxes: ParsedFmp4Box[] = [];
    const view = new DataView(combined.buffer, combined.byteOffset, combined.byteLength);
    let offset = 0;
    while (offset + 8 <= combined.byteLength) {
      const size = view.getUint32(offset, false);
      if (size < 8) {
        throw new Error(`Invalid fMP4 box size: ${size}`);
      }
      if (offset + size > combined.byteLength) {
        break;
      }

      const type = String.fromCharCode(
        combined[offset + 4],
        combined[offset + 5],
        combined[offset + 6],
        combined[offset + 7],
      );
      boxes.push({ type, payload: combined.subarray(offset + 8, offset + size) });
      offset += size;
    }

    this.pending = offset < combined.byteLength ? combined.slice(offset) : new Uint8Array(0);
    return boxes;
  }
}

function findChildBox(data: Uint8Array, startOffset: number, target: string): Uint8Array | null {
  const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
  let offset = startOffset;
  while (offset + 8 <= data.byteLength) {
    const size = view.getUint32(offset, false);
    if (size < 8 || offset + size > data.byteLength) {
      return null;
    }

    const type = String.fromCharCode(
      data[offset + 4],
      data[offset + 5],
      data[offset + 6],
      data[offset + 7],
    );
    if (type === target) {
      return data.subarray(offset + 8, offset + size);
    }

    offset += size;
  }

  return null;
}

/** Liest `avcC`-Konfiguration (SPS/PPS) und Timescale aus dem `moov`-Init-Segment. */
export function extractAvcConfig(
  moovPayload: Uint8Array,
): { description: Uint8Array; timescale: number } | null {
  const trak = findChildBox(moovPayload, 0, 'trak');
  const mdia = trak ? findChildBox(trak, 0, 'mdia') : null;
  if (!mdia) {
    return null;
  }

  let timescale = DEFAULT_TIMESCALE;
  const mdhd = findChildBox(mdia, 0, 'mdhd');
  if (mdhd && mdhd.byteLength >= 20) {
    const view = new DataView(mdhd.buffer, mdhd.byteOffset, mdhd.byteLength);
    const version = mdhd[0];
    const tsOffset = version === 1 ? 20 : 12;
    if (mdhd.byteLength >= tsOffset + 4) {
      const parsed = view.getUint32(tsOffset, false);
      if (parsed > 0) {
        timescale = parsed;
      }
    }
  }

  const minf = findChildBox(mdia, 0, 'minf');
  const stbl = minf ? findChildBox(minf, 0, 'stbl') : null;
  const stsd = stbl ? findChildBox(stbl, 0, 'stsd') : null;
  // stsd: 4 Bytes FullBox-Header + 4 Bytes entry_count vor dem ersten SampleEntry.
  const avc1 = stsd && stsd.byteLength > 8 ? findChildBox(stsd, 8, 'avc1') : null;
  // avc1 (VisualSampleEntry): 78 feste Header-Bytes vor Kind-Boxen wie avcC.
  const avcC = avc1 && avc1.byteLength > 78 ? findChildBox(avc1, 78, 'avcC') : null;
  return avcC ? { description: avcC.slice(), timescale } : null;
}

/** Liest Dekodierzeit und Keyframe-Flag aus einem `moof`-Fragment. */
export function parseMoofSample(moofPayload: Uint8Array): {
  decodeTime: number;
  keyframe: boolean;
} {
  let decodeTime = 0;
  let keyframe = false;
  const traf = findChildBox(moofPayload, 0, 'traf');
  if (!traf) {
    return { decodeTime, keyframe };
  }

  const tfdt = findChildBox(traf, 0, 'tfdt');
  if (tfdt && tfdt.byteLength >= 8) {
    const view = new DataView(tfdt.buffer, tfdt.byteOffset, tfdt.byteLength);
    if (tfdt[0] === 1 && tfdt.byteLength >= 12) {
      const high = view.getUint32(4, false);
      const low = view.getUint32(8, false);
      decodeTime = high * 0x100000000 + low;
    } else {
      decodeTime = view.getUint32(4, false);
    }
  }

  const trun = findChildBox(traf, 0, 'trun');
  if (trun && trun.byteLength >= 8) {
    const view = new DataView(trun.buffer, trun.byteOffset, trun.byteLength);
    const flags = view.getUint32(0, false) & 0x00ffffff;
    let cursor = 8;
    if ((flags & 0x000001) !== 0) {
      cursor += 4;
    }
    if ((flags & 0x000004) !== 0 && cursor + 4 <= trun.byteLength) {
      keyframe = (view.getUint32(cursor, false) & KEYFRAME_FLAG) !== 0;
      return { decodeTime, keyframe };
    }
    if ((flags & 0x000100) !== 0) {
      cursor += 4;
    }
    if ((flags & 0x000200) !== 0) {
      cursor += 4;
    }
    if ((flags & 0x000400) !== 0 && cursor + 4 <= trun.byteLength) {
      keyframe = (view.getUint32(cursor, false) & KEYFRAME_FLAG) !== 0;
    }
  }

  return { decodeTime, keyframe };
}

/** Prueft, ob ein laengenpraefixiertes AVCC-Sample eine IDR-NAL-Einheit (Typ 5) enthaelt. */
export function containsIdrNal(avccSample: Uint8Array): boolean {
  const view = new DataView(avccSample.buffer, avccSample.byteOffset, avccSample.byteLength);
  let offset = 0;
  while (offset + 5 <= avccSample.byteLength) {
    const length = view.getUint32(offset, false);
    if (length === 0 || offset + 4 + length > avccSample.byteLength) {
      return false;
    }
    if ((avccSample[offset + 4] & 0x1f) === 5) {
      return true;
    }
    offset += 4 + length;
  }

  return false;
}

async function playFmp4OnCanvas(
  body: ReadableStream<Uint8Array<ArrayBuffer>>,
  canvas: HTMLCanvasElement,
  codec: string,
  signal: AbortSignal,
  onFrame: () => void,
): Promise<void> {
  const ctx =
    canvas.getContext('2d', { alpha: false, desynchronized: true }) ??
    canvas.getContext('2d', { alpha: false });
  if (ctx === null) {
    throw new Error('Canvas 2D context unavailable');
  }

  const reader = body.getReader();
  const cancel = () => void reader.cancel().catch(() => undefined);
  signal.addEventListener('abort', cancel);

  let decoder: VideoDecoder | null = null;
  let fatalError: unknown = null;
  const parser = new Fmp4BoxParser();
  let timescale = DEFAULT_TIMESCALE;
  let pendingSample: { decodeTime: number; keyframe: boolean } | null = null;
  let sawKeyframe = false;

  try {
    while (!signal.aborted && fatalError === null) {
      const { value, done } = await reader.read();
      if (done || signal.aborted) {
        return;
      }

      for (const box of parser.push(value)) {
        if (box.type === 'moov') {
          const config = extractAvcConfig(box.payload);
          if (config === null) {
            throw new Error('Missing avcC in fMP4 init segment');
          }

          timescale = config.timescale;
          const preferred: VideoDecoderConfig = {
            codec,
            description: config.description,
            optimizeForLatency: true,
            hardwareAcceleration: 'prefer-hardware',
          };
          const fallback: VideoDecoderConfig = {
            codec,
            description: config.description,
            optimizeForLatency: true,
          };
          const support = await VideoDecoder.isConfigSupported(preferred);
          if (signal.aborted) {
            return;
          }
          const chosen = support.supported
            ? preferred
            : (await VideoDecoder.isConfigSupported(fallback)).supported
              ? fallback
              : null;
          if (signal.aborted) {
            return;
          }
          if (chosen === null) {
            throw new Error(`WebCodecs unsupported for ${codec}`);
          }

          decoder?.close();
          sawKeyframe = false;
          let pendingFrame: VideoFrame | null = null;
          let drawScheduled = false;
          const paintLatest = () => {
            drawScheduled = false;
            const latest = pendingFrame;
            pendingFrame = null;
            if (latest === null) {
              return;
            }
            try {
              if (signal.aborted) {
                return;
              }
              if (canvas.width !== latest.displayWidth || canvas.height !== latest.displayHeight) {
                canvas.width = latest.displayWidth;
                canvas.height = latest.displayHeight;
              }
              ctx.drawImage(latest, 0, 0);
              onFrame();
            } finally {
              latest.close();
            }
          };

          decoder = new VideoDecoder({
            output: (frame) => {
              if (signal.aborted) {
                frame.close();
                return;
              }
              // Falls mehrere Bilder schneller dekodiert werden als das Display zeichnet, nur das
              // allerneueste darstellen und aeltere sofort freigeben - kein wachsender Pufferstau.
              if (pendingFrame !== null) {
                pendingFrame.close();
              }
              pendingFrame = frame;
              if (!drawScheduled) {
                drawScheduled = true;
                if (typeof requestAnimationFrame === 'function') {
                  requestAnimationFrame(paintLatest);
                } else {
                  paintLatest();
                }
              }
            },
            error: (err) => {
              pendingFrame?.close();
              pendingFrame = null;
              fatalError = err;
              cancel();
            },
          });
          decoder.configure(chosen);
        } else if (box.type === 'moof') {
          pendingSample = parseMoofSample(box.payload);
        } else if (box.type === 'mdat' && decoder !== null && decoder.state === 'configured') {
          const sample = pendingSample ?? { decodeTime: 0, keyframe: false };
          pendingSample = null;
          const keyframe = sample.keyframe || containsIdrNal(box.payload);
          if (!sawKeyframe && !keyframe) {
            continue;
          }

          sawKeyframe = true;
          const timestamp = Math.round((sample.decodeTime * 1_000_000) / timescale);
          decoder.decode(
            new EncodedVideoChunk({
              type: keyframe ? 'key' : 'delta',
              timestamp,
              data: box.payload.slice(),
            }),
          );
        }
      }
    }

    if (fatalError !== null) {
      throw fatalError;
    }
  } finally {
    signal.removeEventListener('abort', cancel);
    cancel();
    if (decoder !== null) {
      try {
        decoder.close();
      } catch {
        // Decoder bereits geschlossen.
      }
    }
  }
}

async function playFmp4Stream(
  Source: MediaSourceConstructor,
  body: ReadableStream<Uint8Array<ArrayBuffer>>,
  video: HTMLVideoElement,
  codec: string,
  signal: AbortSignal,
  onFrame: () => void,
  live = false,
): Promise<void> {
  const pacing = live ? LIVE : SMOOTH;
  // ManagedMediaSource oeffnet sonst nicht: Safari verlangt dafuer eine AirPlay-Quelle oder diese
  // Absage. AirPlay ergibt fuer einen Live-Strom aus dem LAN ohnehin keinen Sinn.
  video.disableRemotePlayback = true;
  const source = new Source();
  const url = URL.createObjectURL(source);
  const reader = body.getReader();
  const cancel = () => void reader.cancel().catch(() => undefined);
  signal.addEventListener('abort', cancel);
  video.src = url;
  try {
    await new Promise((resolve) => source.addEventListener('sourceopen', resolve, { once: true }));
    const buffer = source.addSourceBuffer(`video/mp4; codecs="${codec}"`);
    let started = false;
    while (!signal.aborted) {
      const { value, done } = await reader.read();
      if (done || signal.aborted) {
        return;
      }

      await append(buffer, () => buffer.appendBuffer(value));
      if (buffer.buffered.length === 0) {
        continue;
      }

      const start = buffer.buffered.start(0);
      const end = buffer.buffered.end(buffer.buffered.length - 1);
      if (!started) {
        started = true;
        video.currentTime = Math.max(start, end - pacing.edge);
      }

      onFrame();
      // Auch negativ: ohne Darstellung (verdecktes Fenster) laeuft die Uhr dem Puffer davon.
      const lag = end - video.currentTime;
      if (Math.abs(lag) > pacing.jump) {
        video.currentTime = Math.max(start, end - pacing.edge);
      }
      video.playbackRate = lag > pacing.fastCatchUp ? 2 : lag > pacing.catchUp ? GENTLE_RATE : 1;
      if (video.paused) {
        void video.play().catch(() => undefined);
      }

      if (video.currentTime - start > TRIM_SECONDS) {
        await append(buffer, () => buffer.remove(start, video.currentTime - KEEP_SECONDS));
      }
    }
  } finally {
    signal.removeEventListener('abort', cancel);
    cancel();
    // Das letzte Bild bleibt stehen, bis der naechste Strom da ist: beim Neuverbinden wuerde das
    // Video sonst leer und schrumpft auf 150 px Hoehe.
    URL.revokeObjectURL(url);
  }
}

function append(buffer: SourceBuffer, action: () => void): Promise<void> {
  return new Promise((resolve, reject) => {
    const done = () => {
      buffer.removeEventListener('updateend', done);
      buffer.removeEventListener('error', failed);
      resolve();
    };
    const failed = () => {
      buffer.removeEventListener('updateend', done);
      buffer.removeEventListener('error', failed);
      reject(new Error('SourceBuffer error'));
    };
    buffer.addEventListener('updateend', done);
    buffer.addEventListener('error', failed);
    action();
  });
}
