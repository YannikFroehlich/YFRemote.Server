import { vi } from 'vitest';
import {
  computeAudioLevel,
  floatToPcm16Le,
  NativeMicBridge,
  startPhoneMicrophone,
} from './phone-microphone';

describe('phone-microphone helpers', () => {
  afterEach(() => {
    delete (window as unknown as { YFRemoteMic?: NativeMicBridge }).YFRemoteMic;
  });

  it('converts float32 samples to little-endian int16 PCM', () => {
    const buffer = floatToPcm16Le(new Float32Array([0, 1, -1, 0.5]));
    const view = new DataView(buffer);

    expect(view.byteLength).toBe(8);
    expect(view.getInt16(0, true)).toBe(0);
    expect(view.getInt16(2, true)).toBe(32767);
    expect(view.getInt16(4, true)).toBe(-32768);
    expect(view.getInt16(6, true)).toBeGreaterThan(16000);
  });

  it('computes bounded RMS audio levels', () => {
    expect(computeAudioLevel(new Float32Array([0, 0, 0, 0]))).toBe(0);
    expect(computeAudioLevel(new Float32Array([0.1, -0.1, 0.1, -0.1]))).toBeCloseTo(0.4, 3);
    expect(computeAudioLevel(new Float32Array([1, -1, 1, -1]))).toBe(1);
  });

  it('maps getUserMedia permission and device errors (including DOMException-like objects)', async () => {
    const originalMediaDevices = navigator.mediaDevices;
    const setGetUserMedia = (fn: () => Promise<MediaStream>) => {
      Object.defineProperty(navigator, 'mediaDevices', {
        configurable: true,
        value: { getUserMedia: fn },
      });
    };

    try {
      setGetUserMedia(async () => {
        throw { name: 'NotAllowedError', message: 'Permission denied' };
      });
      await expect(
        startPhoneMicrophone(() => 'wss://localhost:5443/microphone/ws?token=t', {
          onLevel: () => undefined,
          onClose: () => undefined,
        }),
      ).rejects.toThrow('mic-permission-denied');

      setGetUserMedia(async () => {
        const error = new Error('No mic');
        error.name = 'NotFoundError';
        throw error;
      });
      await expect(
        startPhoneMicrophone(() => 'wss://localhost:5443/microphone/ws?token=t', {
          onLevel: () => undefined,
          onClose: () => undefined,
        }),
      ).rejects.toThrow('mic-not-found');
    } finally {
      Object.defineProperty(navigator, 'mediaDevices', {
        configurable: true,
        value: originalMediaDevices,
      });
    }
  });

  it('retries getUserMedia with plain audio constraints when constrained capture fails', async () => {
    const originalMediaDevices = navigator.mediaDevices;
    const calls: MediaStreamConstraints[] = [];
    Object.defineProperty(navigator, 'mediaDevices', {
      configurable: true,
      value: {
        getUserMedia: async (constraints: MediaStreamConstraints) => {
          calls.push(constraints);
          if (calls.length === 1) {
            throw { name: 'OverconstrainedError' };
          }
          throw { name: 'NotFoundError' };
        },
      },
    });

    try {
      await expect(
        startPhoneMicrophone(() => 'wss://localhost:5443/microphone/ws?token=t', {
          onLevel: () => undefined,
          onClose: () => undefined,
        }),
      ).rejects.toThrow('mic-not-found');
      expect(calls).toHaveLength(2);
      expect(calls[1]).toEqual({ audio: true });
    } finally {
      Object.defineProperty(navigator, 'mediaDevices', {
        configurable: true,
        value: originalMediaDevices,
      });
    }
  });

  it('uses the native Android YFRemoteMic bridge when available', async () => {
    const start = vi.fn(() => {
      queueMicrotask(() => {
        window.dispatchEvent(new CustomEvent('yfremote-mic', { detail: { type: 'started' } }));
      });
      return true;
    });
    const setMuted = vi.fn();
    const stop = vi.fn();
    (window as unknown as { YFRemoteMic?: NativeMicBridge }).YFRemoteMic = {
      isAvailable: () => true,
      start,
      setMuted,
      stop,
    };

    const levels: number[] = [];
    const closes: (string | undefined)[] = [];
    const session = await startPhoneMicrophone(
      () =>
        'wss://192.168.178.50:5443/microphone/ws?token=secret-token&sampleRate=48000&channels=1',
      {
        onLevel: (level) => levels.push(level),
        onClose: (reason) => closes.push(reason),
      },
    );

    expect(start).toHaveBeenCalledWith('secret-token', 48000);
    window.dispatchEvent(
      new CustomEvent('yfremote-mic', { detail: { type: 'level', level: 0.65 } }),
    );
    expect(levels).toEqual([0.65]);

    session.setMuted(true);
    expect(setMuted).toHaveBeenCalledWith(true);
    expect(levels).toEqual([0.65, 0]);

    window.dispatchEvent(
      new CustomEvent('yfremote-mic', { detail: { type: 'close', reason: 'Closed' } }),
    );
    expect(closes).toEqual(['Closed']);

    session.stop();
    expect(stop).not.toHaveBeenCalled();
  });

  it('surfaces errors from the native Android YFRemoteMic bridge', async () => {
    (window as unknown as { YFRemoteMic?: NativeMicBridge }).YFRemoteMic = {
      isAvailable: () => true,
      start: () => {
        queueMicrotask(() => {
          window.dispatchEvent(
            new CustomEvent('yfremote-mic', {
              detail: { type: 'error', error: 'mic-permission-denied' },
            }),
          );
        });
        return true;
      },
      setMuted: vi.fn(),
      stop: vi.fn(),
    };

    await expect(
      startPhoneMicrophone(
        () => 'wss://192.168.178.50:5443/microphone/ws?token=tok&sampleRate=48000&channels=1',
        { onLevel: () => undefined, onClose: () => undefined },
      ),
    ).rejects.toThrow('mic-permission-denied');
  });
});
