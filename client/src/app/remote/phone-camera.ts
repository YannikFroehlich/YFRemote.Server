/** Handykamera zum PC ueber `/camera/ws`: je Nachricht ein kurzer Kopf und ein Bild. Der Browser
 *  schickt JPEGs; in der Android-App liefert die native Bruecke die Bilder, weil `getUserMedia`
 *  HTTPS braucht, und zwar als Video, wenn der PC es versteht. */

export const CAMERA_HEIGHTS = [540, 720, 1080, 1440, 2160, 4320] as const;
export const CAMERA_RATES = [15, 24, 30, 60] as const;
/** JPEG-Qualitaet in Prozent; beim Video richtet sich die Bitrate danach. */
export const CAMERA_QUALITIES = [60, 80, 92] as const;
export const AUTO_FOCUS = -1;

export interface PhoneCameraSettings {
  /** Kennung aus `lenses` oder `front`/`back` fuer die Hauptkamera einer Seite. */
  readonly lens: string;
  readonly height: number;
  readonly fps: number;
  readonly quality: number;
  readonly zoom: number;
  readonly torch: boolean;
  /** Blendenstufen (EV), 0 = automatisch. */
  readonly exposure: number;
  readonly whiteBalance: string;
  /** Belichtung und Weissabgleich bleiben, wie sie gerade sind. */
  readonly locked: boolean;
  readonly mirror: boolean;
  /** Regler von -100 bis 100, die der PC auf das fertige Bild anwendet. */
  readonly brightness: number;
  readonly contrast: number;
  readonly saturation: number;
  /** 0 = weit weg bis 100 = ganz nah, oder `AUTO_FOCUS`. */
  readonly focus: number;
  readonly stabilize: boolean;
  /** Netzfrequenz der Lampen: `auto`, `50` oder `60`. */
  readonly antiFlicker: string;
}

export type PictureAdjustment = 'brightness' | 'contrast' | 'saturation';
export const PICTURE_ADJUSTMENTS: readonly PictureAdjustment[] = [
  'brightness',
  'contrast',
  'saturation',
];

export const DEFAULT_CAMERA_SETTINGS: PhoneCameraSettings = {
  lens: 'front',
  height: 720,
  fps: 30,
  quality: 80,
  zoom: 1,
  torch: false,
  exposure: 0,
  whiteBalance: 'auto',
  locked: false,
  mirror: false,
  brightness: 0,
  contrast: 0,
  saturation: 0,
  focus: AUTO_FOCUS,
  stabilize: false,
  antiFlicker: 'auto',
};

export interface PhoneCameraLens {
  readonly id: string;
  readonly front: boolean;
  readonly kind: 'main' | 'wide' | 'tele';
  /** Bildwinkel ueber die Diagonale, 0 = unbekannt. */
  readonly degrees: number;
  /** Name aus dem Browser, der Bildwinkel und Art nicht kennt. */
  readonly label?: string;
}

/** Was die offene Kamera kann; gleiche Unter- und Obergrenze: nicht einstellbar. */
export interface PhoneCameraCapabilities {
  readonly lens: string;
  readonly lenses: readonly PhoneCameraLens[];
  readonly torch: boolean;
  readonly minZoom: number;
  readonly maxZoom: number;
  readonly minExposure: number;
  readonly maxExposure: number;
  readonly whiteBalances: readonly string[];
  readonly lock: boolean;
  /** Aufloesungen, die Kamera, Handy und PC zusammen schaffen. */
  readonly heights: readonly number[];
  readonly maxFps: number;
  readonly manualFocus: boolean;
  readonly stabilization: boolean;
  readonly antiFlicker: readonly string[];
  /** Helligkeit, Kontrast und Saettigung am fertigen Bild. */
  readonly adjust: boolean;
  /** Android-App bis v2.93: schickt noch Einzelbilder und kennt nicht alle Einstellungen. */
  readonly outdatedApp: boolean;
}

export interface PhoneCameraRate {
  readonly width: number;
  readonly height: number;
  readonly fps: number;
  readonly codec: string;
}

export interface PhoneCameraCallbacks {
  onCapabilities(capabilities: PhoneCameraCapabilities): void;
  /** Vorschau der App; im Browser zeigt `stream` das Bild. */
  onPreview(image: string, quarterTurns: number): void;
  onStream(stream: MediaStream): void;
  /** Was das Handy wirklich schickt. */
  onRate(rate: PhoneCameraRate): void;
  onClose(reason: string): void;
}

export interface PhoneCameraSession {
  /** Aufloesung und Bildrate gelten erst nach einem Neustart: der PC legt sie beim Verbinden fest. */
  configure(settings: PhoneCameraSettings): void;
  stop(): void;
}

interface NativeCameraBridge {
  isAvailable(): boolean;
  startWith?(token: string, settings: string): boolean;
  configure?(settings: string): void;
  start(token: string, front: boolean): boolean;
  switchCamera(): void;
  setTorch(on: boolean): void;
  setZoom(zoom: number): void;
  stop(): void;
}

interface NativeCameraEvent extends Partial<PhoneCameraCapabilities> {
  readonly maxHeight?: number;
  readonly type?: string;
  readonly reason?: string;
  readonly front?: boolean;
  readonly data?: string;
  readonly turns?: number;
  readonly width?: number;
  readonly height?: number;
  readonly fps?: number;
  readonly codec?: string;
}

/** Diese Felder fehlen in den DOM-Typen, Chrome auf Android kennt sie. */
interface CameraTrackCapabilities extends MediaTrackCapabilities {
  readonly torch?: boolean;
  readonly zoom?: { readonly min: number; readonly max: number };
  readonly exposureCompensation?: { readonly min: number; readonly max: number };
}

/** Bei Rueckstau im Netz Bild verwerfen statt Verzoegerung aufzustauen; bei 720p. */
const MAX_BUFFERED_BYTES = 300_000;
const MAX_ZOOM = 8;
/** Im ersten Byte jeder Nachricht: der PC vertauscht links und rechts. */
const MIRROR_FLAG = 4;
/** Im ersten Byte jeder Nachricht: es folgen drei Bytes Helligkeit, Kontrast und Saettigung. */
const ADJUSTED_FLAG = 8;

/** Kopf einer Nachricht (`CameraPicture.Read` im Server); der Browser dreht das Bild selbst. */
export function pictureHeader(settings: PhoneCameraSettings): Uint8Array<ArrayBuffer> {
  const flags = settings.mirror ? MIRROR_FLAG : 0;
  const levels = PICTURE_ADJUSTMENTS.map((key) => settings[key]);
  return levels.every((level) => level === 0)
    ? new Uint8Array([flags])
    : new Uint8Array([flags | ADJUSTED_FLAG, ...levels]);
}

/** Wirft einen `Error` mit einem der Codes, fuer die `PhoneCameraService` Texte hat. `cancel` bricht
 *  einen Start ab, der noch laeuft; danach gilt `stop()` der Sitzung. `codecs`: Videoformate, die
 *  der PC dekodieren kann. */
export function startPhoneCamera(
  wsUrl: string,
  settings: PhoneCameraSettings,
  callbacks: PhoneCameraCallbacks,
  cancel: AbortSignal,
  codecs: readonly string[] = [],
): Promise<PhoneCameraSession> {
  const bridge = (window as unknown as { YFRemoteCamera?: NativeCameraBridge }).YFRemoteCamera;
  return bridge?.isAvailable() === true
    ? startNativeCamera(
        bridge,
        new URL(wsUrl).searchParams.get('token') ?? '',
        settings,
        callbacks,
        cancel,
        codecs,
      )
    : startBrowserCamera(wsUrl, settings, callbacks);
}

function startNativeCamera(
  bridge: NativeCameraBridge,
  token: string,
  initial: PhoneCameraSettings,
  callbacks: PhoneCameraCallbacks,
  cancel: AbortSignal,
  codecs: readonly string[],
): Promise<PhoneCameraSession> {
  const payload = (value: PhoneCameraSettings): string => JSON.stringify({ ...value, codecs });
  return new Promise((resolve, reject) => {
    let started = false;
    let settings = initial;
    const onEvent = (event: Event): void => {
      const detail = (event as CustomEvent<NativeCameraEvent>).detail;
      if (detail.type === 'started') {
        started = true;
        resolve(session);
        callbacks.onCapabilities(nativeCapabilities(detail));
      } else if (detail.type === 'preview') {
        // Nicht jedes Handy schafft neben dem Video noch eine Vorschau.
        if (typeof detail.data === 'string') {
          callbacks.onPreview(`data:image/jpeg;base64,${detail.data}`, detail.turns ?? 0);
        }
        if (detail.width && detail.height && detail.fps) {
          callbacks.onRate({
            width: detail.width,
            height: detail.height,
            fps: detail.fps,
            codec: detail.codec ?? 'jpeg',
          });
        }
      } else if (detail.type === 'close') {
        window.removeEventListener('yfremote-camera', onEvent);
        const reason = detail.reason ?? 'camera-failed';
        if (started) {
          callbacks.onClose(reason);
        } else {
          reject(new Error(reason));
        }
      }
    };
    const session: PhoneCameraSession = {
      configure: (next) => {
        const previous = settings;
        settings = next;
        if (bridge.configure !== undefined) {
          bridge.configure(payload(next));
        } else if (next.lens !== previous.lens) {
          bridge.switchCamera();
        } else if (next.torch !== previous.torch) {
          bridge.setTorch(next.torch);
        } else if (next.zoom !== previous.zoom) {
          bridge.setZoom(next.zoom);
        }
      },
      stop: () => {
        window.removeEventListener('yfremote-camera', onEvent);
        bridge.stop();
      },
    };

    // Die Bruecke kennt nur eine Kamera: ein abgebrochener Start, der weiter zuhoert, hielte das
    // "started" des naechsten fuer seins und schaltete ihn ab.
    cancel.addEventListener('abort', () => {
      if (!started) {
        session.stop();
        reject(new Error('cancelled'));
      }
    });
    window.addEventListener('yfremote-camera', onEvent);
    const accepted =
      bridge.startWith === undefined
        ? bridge.start(token, initial.lens !== 'back')
        : bridge.startWith(token, payload(initial));
    if (!accepted) {
      window.removeEventListener('yfremote-camera', onEvent);
      reject(new Error('camera-failed'));
    }
  });
}

function nativeCapabilities(detail: NativeCameraEvent): PhoneCameraCapabilities {
  const maxHeight = detail.maxHeight ?? 720;
  return {
    lens: detail.lens ?? (detail.front === true ? 'front' : 'back'),
    lenses: detail.lenses ?? [
      { id: 'back', front: false, kind: 'main', degrees: 0 },
      { id: 'front', front: true, kind: 'main', degrees: 0 },
    ],
    torch: detail.torch === true,
    minZoom: detail.minZoom ?? 1,
    maxZoom: detail.maxZoom ?? 1,
    minExposure: detail.minExposure ?? 0,
    maxExposure: detail.maxExposure ?? 0,
    whiteBalances: detail.whiteBalances ?? [],
    lock: detail.lock === true,
    heights: detail.heights ?? CAMERA_HEIGHTS.filter((height) => height <= maxHeight),
    maxFps: detail.maxFps ?? 30,
    manualFocus: detail.manualFocus === true,
    stabilization: detail.stabilization === true,
    antiFlicker: detail.antiFlicker ?? [],
    adjust: detail.adjust === true,
    outdatedApp: detail.adjust === undefined,
  };
}

async function openCamera(settings: PhoneCameraSettings): Promise<MediaStream> {
  const facing =
    settings.lens === 'front' ? 'user' : settings.lens === 'back' ? 'environment' : null;
  try {
    return await navigator.mediaDevices.getUserMedia({
      video: {
        // Ohne `exact`: eine nicht mehr vorhandene Kennung faellt auf irgendeine Kamera zurueck.
        ...(facing === null ? { deviceId: { ideal: settings.lens } } : { facingMode: facing }),
        width: { ideal: (settings.height * 16) / 9 },
        height: { ideal: settings.height },
        frameRate: { ideal: settings.fps },
      },
    });
  } catch (error) {
    const name = error instanceof DOMException ? error.name : '';
    throw new Error(
      name === 'NotAllowedError'
        ? 'camera-denied'
        : name === 'NotFoundError'
          ? 'camera-not-found'
          : name === 'NotReadableError'
            ? 'camera-in-use'
            : 'camera-failed',
    );
  }
}

/** Namen und Kennungen gibt der Browser erst nach der Erlaubnis fuer die Kamera heraus. */
async function readBrowserLenses(): Promise<PhoneCameraLens[]> {
  const devices = await navigator.mediaDevices.enumerateDevices().catch(() => []);
  return devices
    .filter((device) => device.kind === 'videoinput' && device.deviceId !== '')
    .map((device) => ({
      id: device.deviceId,
      front: /front|user|vorder/i.test(device.label),
      kind: 'main',
      degrees: 0,
      label: device.label,
    }));
}

async function startBrowserCamera(
  wsUrl: string,
  initial: PhoneCameraSettings,
  callbacks: PhoneCameraCallbacks,
): Promise<PhoneCameraSession> {
  if (!navigator.mediaDevices?.getUserMedia) {
    throw new Error('https-required');
  }

  let settings = initial;
  let stream = await openCamera(settings);
  let stopped = false;
  let switching = false;
  let encoding = false;
  let frames = 0;
  let ratedAt = performance.now();
  const video = document.createElement('video');
  video.muted = true;
  video.playsInline = true;
  const canvas = document.createElement('canvas');
  const context = canvas.getContext('2d', { alpha: false });
  const socket = new WebSocket(wsUrl);

  const release = (): void => {
    stopped = true;
    clearInterval(timer);
    stream.getTracks().forEach((track) => track.stop());
    video.srcObject = null;
    socket.close();
  };
  const fail = (reason: string): void => {
    if (!stopped) {
      release();
      callbacks.onClose(reason);
    }
  };
  const track = (): MediaStreamTrack => stream.getVideoTracks()[0];
  const attach = async (): Promise<void> => {
    video.srcObject = stream;
    void video.play().catch(() => undefined);
    const current = track();
    current.addEventListener('ended', () => {
      if (current === track() && !switching) {
        fail('camera-in-use');
      }
    });
    const capabilities = (current.getCapabilities?.() ?? {}) as CameraTrackCapabilities;
    applyTrackSettings(current, settings);
    callbacks.onStream(stream);
    // Hochkant gehalten meldet der Browser Breite und Hoehe vertauscht.
    const maxHeight = Math.min(
      capabilities.height?.max ?? settings.height,
      capabilities.width?.max ?? settings.height,
    );
    const lenses = await readBrowserLenses();
    if (stopped || current !== track()) {
      return;
    }
    callbacks.onCapabilities({
      lens: current.getSettings?.().deviceId ?? settings.lens,
      lenses,
      torch: capabilities.torch === true,
      minZoom: capabilities.zoom?.min ?? 1,
      maxZoom: Math.min(capabilities.zoom?.max ?? 1, MAX_ZOOM),
      minExposure: capabilities.exposureCompensation?.min ?? 0,
      maxExposure: capabilities.exposureCompensation?.max ?? 0,
      whiteBalances: [],
      lock: false,
      heights: CAMERA_HEIGHTS.filter((height) => height <= maxHeight),
      maxFps: Math.round(capabilities.frameRate?.max ?? 30),
      manualFocus: false,
      stabilization: false,
      antiFlicker: [],
      adjust: true,
      outdatedApp: false,
    });
  };
  const sendFrame = (): void => {
    if (
      encoding ||
      context === null ||
      video.videoWidth === 0 ||
      socket.readyState !== WebSocket.OPEN ||
      socket.bufferedAmount > (MAX_BUFFERED_BYTES * settings.height) / 720
    ) {
      return;
    }

    const maxSide = (settings.height * 16) / 9;
    const scale = Math.min(1, maxSide / Math.max(video.videoWidth, video.videoHeight));
    canvas.width = Math.round(video.videoWidth * scale);
    canvas.height = Math.round(video.videoHeight * scale);
    context.drawImage(video, 0, 0, canvas.width, canvas.height);
    encoding = true;
    canvas.toBlob(
      (blob) => {
        encoding = false;
        if (blob !== null && socket.readyState === WebSocket.OPEN) {
          socket.send(new Blob([pictureHeader(settings), blob]));
          frames++;
        }
      },
      'image/jpeg',
      settings.quality / 100,
    );
    const now = performance.now();
    if (now - ratedAt >= 1000) {
      callbacks.onRate({
        width: canvas.width,
        height: canvas.height,
        fps: Math.round((frames * 1000) / (now - ratedAt)),
        codec: 'jpeg',
      });
      frames = 0;
      ratedAt = now;
    }
  };
  const timer = setInterval(sendFrame, 1000 / settings.fps);

  await new Promise<void>((resolve, reject) => {
    socket.addEventListener('open', () => resolve(), { once: true });
    socket.addEventListener(
      'close',
      () => {
        release();
        reject(new Error('ws-failed'));
      },
      { once: true },
    );
  });
  socket.addEventListener('close', () => fail('closed'));
  await attach();

  return {
    configure: (next) => {
      const previous = settings;
      settings = next;
      if (stopped || switching) {
        return;
      }
      if (next.lens === previous.lens) {
        applyTrackSettings(track(), next, previous);
        return;
      }
      switching = true;
      // iOS gibt die zweite Kamera erst her, wenn die erste aus ist.
      stream.getTracks().forEach((entry) => entry.stop());
      openCamera(next).then(
        (opened) => {
          switching = false;
          if (stopped) {
            opened.getTracks().forEach((entry) => entry.stop());
            return;
          }
          stream = opened;
          void attach();
        },
        (error: Error) => fail(error.message),
      );
    },
    stop: release,
  };
}

/** Nur was sich geaendert hat: eine Kamera ohne Licht lehnt sonst auch den Zoom ab. */
function applyTrackSettings(
  track: MediaStreamTrack,
  next: PhoneCameraSettings,
  previous: PhoneCameraSettings = DEFAULT_CAMERA_SETTINGS,
): void {
  const changes: object[] = [];
  if (next.torch !== previous.torch) {
    changes.push({ torch: next.torch });
  }
  if (next.zoom !== previous.zoom) {
    changes.push({ zoom: next.zoom });
  }
  if (next.exposure !== previous.exposure) {
    changes.push({ exposureCompensation: next.exposure });
  }
  if (changes.length > 0) {
    void track
      .applyConstraints({ advanced: changes as MediaTrackConstraintSet[] })
      .catch(() => undefined);
  }
}

/** Gespeicherte Einstellungen; Licht, Zoom, Schaerfe und Festhalten beginnen immer neu. */
export function parseStoredCameraSettings(rawValue: string | null): PhoneCameraSettings {
  let value: Partial<Record<keyof PhoneCameraSettings, unknown>> | null;
  try {
    value = JSON.parse(rawValue ?? 'null');
  } catch {
    value = null;
  }
  const pick = (options: readonly number[], candidate: unknown, fallback: number): number =>
    options.find((option) => option === candidate) ?? fallback;
  const level = (candidate: unknown): number =>
    Number.isInteger(candidate) && Math.abs(candidate as number) <= 100 ? (candidate as number) : 0;
  const defaults = DEFAULT_CAMERA_SETTINGS;
  return {
    ...defaults,
    lens: typeof value?.lens === 'string' && value.lens !== '' ? value.lens : defaults.lens,
    height: pick(CAMERA_HEIGHTS, value?.height, defaults.height),
    fps: pick(CAMERA_RATES, value?.fps, defaults.fps),
    quality: pick(CAMERA_QUALITIES, value?.quality, defaults.quality),
    exposure: Number.isFinite(value?.exposure) ? (value?.exposure as number) : defaults.exposure,
    whiteBalance:
      typeof value?.whiteBalance === 'string' ? value.whiteBalance : defaults.whiteBalance,
    mirror: value?.mirror === true,
    brightness: level(value?.brightness),
    contrast: level(value?.contrast),
    saturation: level(value?.saturation),
    stabilize: value?.stabilize === true,
    antiFlicker: typeof value?.antiFlicker === 'string' ? value.antiFlicker : defaults.antiFlicker,
  };
}
