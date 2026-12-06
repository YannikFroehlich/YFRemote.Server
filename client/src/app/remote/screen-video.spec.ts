import {
  containsIdrNal,
  extractAvcConfig,
  findMediaSource,
  Fmp4BoxParser,
  hasWebCodecs,
  MediaSourceConstructor,
  parseMoofSample,
} from './screen-video';

function box(type: string, body: Uint8Array): Uint8Array {
  const out = new Uint8Array(8 + body.byteLength);
  const view = new DataView(out.buffer);
  view.setUint32(0, out.byteLength, false);
  for (let i = 0; i < 4; i++) {
    out[4 + i] = type.charCodeAt(i);
  }
  out.set(body, 8);
  return out;
}

function concat(...parts: Uint8Array[]): Uint8Array {
  const total = parts.reduce((sum, part) => sum + part.byteLength, 0);
  const out = new Uint8Array(total);
  let offset = 0;
  for (const part of parts) {
    out.set(part, offset);
    offset += part.byteLength;
  }
  return out;
}

describe('findMediaSource', () => {
  const source = (supported: boolean) =>
    Object.assign(function FakeSource() {}, {
      isTypeSupported: () => supported,
    }) as unknown as MediaSourceConstructor;

  it('takes MediaSource where the browser has it', () => {
    const MediaSource = source(true);
    expect(findMediaSource({ MediaSource, ManagedMediaSource: source(true) })).toBe(MediaSource);
  });

  it('falls back to ManagedMediaSource, the only one Safari on the iPhone has', () => {
    const ManagedMediaSource = source(true);
    expect(findMediaSource({ ManagedMediaSource })).toBe(ManagedMediaSource);
    expect(findMediaSource({ MediaSource: source(false), ManagedMediaSource })).toBe(
      ManagedMediaSource,
    );
  });

  it('gives up without H.264 support, so the screen view stays on JPEG', () => {
    expect(findMediaSource({})).toBeNull();
    expect(findMediaSource({ ManagedMediaSource: source(false) })).toBeNull();
  });
});

describe('WebCodecs fMP4 helpers', () => {
  it('detects WebCodecs availability', () => {
    expect(hasWebCodecs({})).toBe(false);
    expect(hasWebCodecs({ VideoDecoder: () => {}, EncodedVideoChunk: () => {} })).toBe(true);
  });

  it('parses fMP4 boxes across arbitrary chunk boundaries', () => {
    const parser = new Fmp4BoxParser();
    const stream = concat(
      box('ftyp', new Uint8Array([1, 2, 3, 4])),
      box('mdat', new Uint8Array([9, 8, 7])),
    );

    const first = parser.push(stream.subarray(0, 6));
    expect(first).toHaveLength(0);

    const second = parser.push(stream.subarray(6, 15));
    expect(second.map((entry) => entry.type)).toEqual(['ftyp']);
    expect(Array.from(second[0].payload)).toEqual([1, 2, 3, 4]);

    const third = parser.push(stream.subarray(15));
    expect(third.map((entry) => entry.type)).toEqual(['mdat']);
    expect(Array.from(third[0].payload)).toEqual([9, 8, 7]);
  });

  it('extracts avcC config and timescale from a moov init box', () => {
    const avcCBytes = new Uint8Array([1, 0x4d, 0x00, 0x28, 0xff, 0xe1]);
    const avc1Body = concat(new Uint8Array(78), box('avcC', avcCBytes));
    const stsdBody = concat(new Uint8Array([0, 0, 0, 0, 0, 0, 0, 1]), box('avc1', avc1Body));
    const mdhdBody = new Uint8Array(20);
    new DataView(mdhdBody.buffer).setUint32(12, 60000, false);

    const moov = box(
      'moov',
      box(
        'trak',
        box('mdia', concat(box('mdhd', mdhdBody), box('minf', box('stbl', box('stsd', stsdBody))))),
      ),
    );

    const parsed = extractAvcConfig(moov.subarray(8));
    expect(parsed).not.toBeNull();
    expect(parsed!.timescale).toBe(60000);
    expect(Array.from(parsed!.description)).toEqual(Array.from(avcCBytes));
  });

  it('reads decode time and keyframe flag from moof and detects IDR NALs', () => {
    const tfdt = new Uint8Array(12);
    const tfdtView = new DataView(tfdt.buffer);
    tfdt[0] = 1;
    tfdtView.setUint32(4, 0, false);
    tfdtView.setUint32(8, 2000, false);

    const trun = new Uint8Array(24);
    const trunView = new DataView(trun.buffer);
    trunView.setUint32(0, 0x000701, false);
    trunView.setUint32(4, 1, false);
    trunView.setUint32(8, 100, false);
    trunView.setUint32(12, 1000, false);
    trunView.setUint32(16, 12, false);
    trunView.setUint32(20, 0x02000000, false);

    const moof = box('moof', box('traf', concat(box('tfdt', tfdt), box('trun', trun))));
    expect(parseMoofSample(moof.subarray(8))).toEqual({ decodeTime: 2000, keyframe: true });

    const idrSample = new Uint8Array([0, 0, 0, 2, 0x65, 0x88]);
    const nonIdrSample = new Uint8Array([0, 0, 0, 2, 0x41, 0x9a]);
    expect(containsIdrNal(idrSample)).toBe(true);
    expect(containsIdrNal(nonIdrSample)).toBe(false);
  });
});
