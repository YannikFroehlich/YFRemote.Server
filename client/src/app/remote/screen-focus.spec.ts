import { focusTransform } from './screen-focus';

describe('focusTransform', () => {
  const phone = { stage: { width: 400, height: 225 }, media: { width: 400, height: 225 } };

  it('zooms in on the text field and keeps it in the middle', () => {
    const { scale, x, y } = focusTransform({ ...phone, aspect: 16 / 9, spot: { x: 0.5, y: 0.6 } });

    expect(scale).toBeCloseTo(2.2);
    expect(0.5 * 400 * scale + x).toBeCloseTo(200);
    expect(0.6 * 225 * scale + y).toBeCloseTo(112.5);
  });

  it('never shows anything beside the picture', () => {
    const corner = focusTransform({ ...phone, aspect: 16 / 9, spot: { x: 1, y: 1 } });
    expect(corner.x).toBeCloseTo(400 - 400 * corner.scale);
    expect(corner.y).toBeCloseTo(225 - 225 * corner.scale);

    const start = focusTransform({ ...phone, aspect: 16 / 9, spot: { x: 0, y: 0 } });
    expect(start.x).toBeCloseTo(0);
    expect(start.y).toBeCloseTo(0);
  });

  it('fills a flat strip in fullscreen instead of a tiny picture', () => {
    const { scale, x, y } = focusTransform({
      stage: { width: 800, height: 90 },
      media: { width: 800, height: 90 },
      aspect: 16 / 9,
      spot: { x: 0.5, y: 0.9 },
    });

    expect(160 * scale).toBeCloseTo(1600);
    // Das Bild ist 160 breit und steht mit 320 Rand im Element.
    expect((320 + 0.5 * 160) * scale + x).toBeCloseTo(400);
    expect(0.9 * 90 * scale + y).toBeCloseTo(45);
  });

  it('shows the lower part of a picture that is taller than the free space', () => {
    const { scale, y } = focusTransform({
      stage: { width: 1600, height: 300 },
      media: { width: 1600, height: 900 },
      aspect: 16 / 9,
      spot: { x: 0.5, y: 0.95 },
    });

    expect(scale).toBe(1);
    expect(y).toBeCloseTo(-600);
  });
});
