/** Mikrofon-Stream vom Handy/Browser zum PC ueber `/microphone/ws` (16-Bit-PCM, little-endian). */

export interface PhoneMicrophoneSession {
  setMuted(muted: boolean): void;
  stop(): void;
}

export interface PhoneMicrophoneCallbacks {
  onLevel(level: number): void;
  onClose(reason?: string): void;
}

export function floatToPcm16Le(samples: Float32Array): ArrayBuffer {
  const buffer = new ArrayBuffer(samples.length * 2);
  const view = new DataView(buffer);
  for (let i = 0; i < samples.length; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]));
    view.setInt16(i * 2, clamped < 0 ? clamped * 0x8000 : clamped * 0x7fff, true);
  }
  return buffer;
}

export function computeAudioLevel(samples: Float32Array): number {
  if (samples.length === 0) {
    return 0;
  }

  let sum = 0;
  for (let i = 0; i < samples.length; i++) {
    const value = samples[i];
    sum += value * value;
  }

  const rms = Math.sqrt(sum / samples.length);
  // Sprache liegt typisch bei RMS 0.02..0.25 - leicht anheben fuer eine gut ablesbare Pegelanzeige.
  return Math.min(1, rms * 4);
}

export async function startPhoneMicrophone(
  buildWsUrl: (sampleRate: number, channels: number) => string | null,
  callbacks: PhoneMicrophoneCallbacks,
): Promise<PhoneMicrophoneSession> {
  if (typeof navigator === 'undefined' || !navigator.mediaDevices?.getUserMedia) {
    throw new Error('https-required');
  }

  let stream: MediaStream;
  try {
    stream = await navigator.mediaDevices.getUserMedia({
      audio: {
        channelCount: 1,
        echoCancellation: true,
        noiseSuppression: true,
        autoGainControl: true,
      },
    });
  } catch (error) {
    const name = error instanceof Error ? error.name : '';
    if (name === 'NotAllowedError' || name === 'PermissionDeniedError' || name === 'SecurityError') {
      throw new Error('mic-permission-denied');
    }
    if (name === 'NotFoundError' || name === 'DevicesNotFoundError') {
      throw new Error('mic-not-found');
    }
    throw error;
  }

  const AudioCtor =
    window.AudioContext ??
    (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
  if (!AudioCtor) {
    stream.getTracks().forEach((track) => track.stop());
    throw new Error('audio-unsupported');
  }

  let context: AudioContext;
  try {
    context = new AudioCtor({ sampleRate: 48000 });
  } catch {
    // Manche Geraete (z. B. Bluetooth-Headsets) lehnen feste 48 kHz ab; der Server resampled.
    context = new AudioCtor();
  }
  const sampleRate = Math.round(context.sampleRate || 48000);
  const wsUrl = buildWsUrl(sampleRate, 1);
  if (!wsUrl) {
    stream.getTracks().forEach((track) => track.stop());
    void context.close().catch(() => undefined);
    throw new Error('no-connection');
  }

  const socket = new WebSocket(wsUrl);
  socket.binaryType = 'arraybuffer';

  let muted = false;
  let stopped = false;

  const source = context.createMediaStreamSource(stream);
  const processor = context.createScriptProcessor(2048, 1, 1);
  const silentGain = context.createGain();
  silentGain.gain.value = 0;

  const cleanup = (notify: boolean, reason?: string): void => {
    if (stopped) {
      return;
    }

    stopped = true;
    processor.onaudioprocess = null;
    try {
      source.disconnect();
      processor.disconnect();
      silentGain.disconnect();
    } catch {
      // Bereits getrennt.
    }

    stream.getTracks().forEach((track) => track.stop());
    void context.close().catch(() => undefined);
    if (socket.readyState === WebSocket.OPEN || socket.readyState === WebSocket.CONNECTING) {
      try {
        socket.close(1000, 'Stopped');
      } catch {
        // Bereits geschlossen.
      }
    }

    callbacks.onLevel(0);
    if (notify) {
      callbacks.onClose(reason);
    }
  };

  processor.onaudioprocess = (event: AudioProcessingEvent) => {
    if (stopped || socket.readyState !== WebSocket.OPEN) {
      return;
    }

    const input = event.inputBuffer.getChannelData(0);
    if (muted) {
      callbacks.onLevel(0);
      return;
    }

    callbacks.onLevel(computeAudioLevel(input));
    // Bei Rueckstau im Netz Frame verwerfen statt Latenz aufzustauen.
    if (socket.bufferedAmount > 32768) {
      return;
    }

    socket.send(floatToPcm16Le(input));
  };

  await new Promise<void>((resolve, reject) => {
    const onOpen = (): void => {
      socket.removeEventListener('error', onError);
      socket.removeEventListener('close', onClose);
      resolve();
    };
    const onError = (): void => {
      socket.removeEventListener('open', onOpen);
      socket.removeEventListener('close', onClose);
      cleanup(false);
      reject(new Error('ws-failed'));
    };
    const onClose = (): void => {
      socket.removeEventListener('open', onOpen);
      socket.removeEventListener('error', onError);
      cleanup(false);
      reject(new Error('ws-failed'));
    };
    socket.addEventListener('open', onOpen, { once: true });
    socket.addEventListener('error', onError, { once: true });
    socket.addEventListener('close', onClose, { once: true });
  });

  socket.addEventListener('close', (event) => cleanup(true, event.reason || undefined));
  socket.addEventListener('error', () => cleanup(true, 'error'));

  await context.resume().catch(() => undefined);
  source.connect(processor);
  processor.connect(silentGain);
  silentGain.connect(context.destination);

  return {
    setMuted(nextMuted: boolean): void {
      muted = nextMuted;
      if (muted) {
        callbacks.onLevel(0);
      }
    },
    stop(): void {
      cleanup(false);
    },
  };
}
