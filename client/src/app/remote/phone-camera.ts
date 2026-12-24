/** Handykamera zum PC ueber `/camera/ws`: je Nachricht ein Byte Drehung und ein JPEG. In der
 *  Android-App liefert die native Bruecke die Bilder, weil `getUserMedia` HTTPS braucht. */

export interface PhoneCameraCapabilities {
  readonly front: boolean;
  readonly torch: boolean;
  /** 1: kein Zoom. */
  readonly maxZoom: number;
}

export interface PhoneCameraCallbacks {
  onCapabilities(capabilities: PhoneCameraCapabilities): void;
  /** Vorschau der App; im Browser zeigt `stream` das Bild. */
  onPreview(image: string, quarterTurns: number): void;
  onStream(stream: MediaStream): void;
  onClose(reason: string): void;
}

export interface PhoneCameraSession {
  switchCamera(): void;
  setTorch(on: boolean): void;
  setZoom(zoom: number): void;
  stop(): void;
}

interface NativeCameraBridge {
  isAvailable(): boolean;
  start(token: string, front: boolean): boolean;
  switchCamera(): void;
  setTorch(on: boolean): void;
  setZoom(zoom: number): void;
  stop(): void;
}

interface NativeCameraEvent {
  readonly type?: string;
  readonly reason?: string;
  readonly front?: boolean;
  readonly torch?: boolean;
  readonly maxZoom?: number;
  readonly data?: string;
  readonly turns?: number;
}

/** `torch` und `zoom` fehlen in den DOM-Typen, Chrome auf Android kennt beide. */
interface CameraTrackCapabilities extends MediaTrackCapabilities {
  readonly torch?: boolean;
  readonly zoom?: { readonly min: number; readonly max: number };
}

const MAX_SIDE = 1280;
const FRAME_INTERVAL_MS = 33;
const JPEG_QUALITY = 0.8;
/** Bei Rueckstau im Netz Bild verwerfen statt Verzoegerung aufzustauen. */
const MAX_BUFFERED_BYTES = 300_000;
const MAX_ZOOM = 8;

/** Wirft einen `Error` mit einem der Codes, fuer die `PhoneCameraService` Texte hat. */
export function startPhoneCamera(
  wsUrl: string,
  front: boolean,
  callbacks: PhoneCameraCallbacks,
): Promise<PhoneCameraSession> {
  const bridge = (window as unknown as { YFRemoteCamera?: NativeCameraBridge }).YFRemoteCamera;
  return bridge?.isAvailable() === true
    ? startNativeCamera(bridge, new URL(wsUrl).searchParams.get('token') ?? '', front, callbacks)
    : startBrowserCamera(wsUrl, front, callbacks);
}

function startNativeCamera(
  bridge: NativeCameraBridge,
  token: string,
  front: boolean,
  callbacks: PhoneCameraCallbacks,
): Promise<PhoneCameraSession> {
  return new Promise((resolve, reject) => {
    let started = false;
    const onEvent = (event: Event): void => {
      const detail = (event as CustomEvent<NativeCameraEvent>).detail;
      if (detail.type === 'started') {
        started = true;
        resolve(session);
        callbacks.onCapabilities({
          front: detail.front === true,
          torch: detail.torch === true,
          maxZoom: detail.maxZoom ?? 1,
        });
      } else if (detail.type === 'preview' && typeof detail.data === 'string') {
        callbacks.onPreview(`data:image/jpeg;base64,${detail.data}`, detail.turns ?? 0);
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
      switchCamera: () => bridge.switchCamera(),
      setTorch: (on) => bridge.setTorch(on),
      setZoom: (zoom) => bridge.setZoom(zoom),
      stop: () => {
        window.removeEventListener('yfremote-camera', onEvent);
        bridge.stop();
      },
    };

    window.addEventListener('yfremote-camera', onEvent);
    if (!bridge.start(token, front)) {
      window.removeEventListener('yfremote-camera', onEvent);
      reject(new Error('camera-failed'));
    }
  });
}

async function openCamera(front: boolean): Promise<MediaStream> {
  try {
    return await navigator.mediaDevices.getUserMedia({
      video: {
        facingMode: front ? 'user' : 'environment',
        width: { ideal: 1280 },
        height: { ideal: 720 },
        frameRate: { ideal: 30 },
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

async function startBrowserCamera(
  wsUrl: string,
  initialFront: boolean,
  callbacks: PhoneCameraCallbacks,
): Promise<PhoneCameraSession> {
  if (!navigator.mediaDevices?.getUserMedia) {
    throw new Error('https-required');
  }

  let front = initialFront;
  let stream = await openCamera(front);
  let stopped = false;
  let switching = false;
  let encoding = false;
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
  const attach = (): void => {
    video.srcObject = stream;
    void video.play().catch(() => undefined);
    const current = track();
    current.addEventListener('ended', () => {
      if (current === track() && !switching) {
        fail('camera-in-use');
      }
    });
    const capabilities = (current.getCapabilities?.() ?? {}) as CameraTrackCapabilities;
    callbacks.onStream(stream);
    callbacks.onCapabilities({
      front,
      torch: capabilities.torch === true,
      maxZoom: Math.min(capabilities.zoom?.max ?? 1, MAX_ZOOM),
    });
  };
  const sendFrame = (): void => {
    if (
      encoding ||
      context === null ||
      video.videoWidth === 0 ||
      socket.readyState !== WebSocket.OPEN ||
      socket.bufferedAmount > MAX_BUFFERED_BYTES
    ) {
      return;
    }

    const scale = Math.min(1, MAX_SIDE / Math.max(video.videoWidth, video.videoHeight));
    canvas.width = Math.round(video.videoWidth * scale);
    canvas.height = Math.round(video.videoHeight * scale);
    context.drawImage(video, 0, 0, canvas.width, canvas.height);
    encoding = true;
    canvas.toBlob(
      (blob) => {
        encoding = false;
        if (blob !== null && socket.readyState === WebSocket.OPEN) {
          // Der Browser dreht das Videobild schon selbst aufrecht.
          socket.send(new Blob([new Uint8Array([0]), blob]));
        }
      },
      'image/jpeg',
      JPEG_QUALITY,
    );
  };
  const timer = setInterval(sendFrame, FRAME_INTERVAL_MS);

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
  attach();

  return {
    switchCamera: () => {
      if (switching || stopped) {
        return;
      }
      switching = true;
      // iOS gibt die zweite Kamera erst her, wenn die erste aus ist.
      stream.getTracks().forEach((entry) => entry.stop());
      openCamera(!front).then(
        (next) => {
          switching = false;
          if (stopped) {
            next.getTracks().forEach((entry) => entry.stop());
            return;
          }
          front = !front;
          stream = next;
          attach();
        },
        (error: Error) => fail(error.message),
      );
    },
    setTorch: (on) => applyConstraint(track(), { torch: on }),
    setZoom: (zoom) => applyConstraint(track(), { zoom }),
    stop: release,
  };
}

function applyConstraint(track: MediaStreamTrack, constraint: object): void {
  void track
    .applyConstraints({ advanced: [constraint as MediaTrackConstraintSet] })
    .catch(() => undefined);
}
