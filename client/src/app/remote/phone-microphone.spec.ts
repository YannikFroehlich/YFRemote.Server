import { computeAudioLevel, floatToPcm16Le } from './phone-microphone';

describe('phone-microphone helpers', () => {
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
});
