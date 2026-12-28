import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import {
  DEFAULT_CAMERA_SETTINGS,
  parseStoredCameraSettings,
  PhoneCameraCallbacks,
  PhoneCameraSettings,
  pictureHeader,
  startPhoneCamera,
} from './phone-camera';
import { PHONE_CAMERA_STARTER, PhoneCameraService } from './phone-camera.service';
import { RemoteService } from './remote.service';
import { REMOTE_STORAGE } from './remote-tokens';

describe('PhoneCameraService', () => {
  function setup(status: { available: boolean; active: boolean; codecs?: string[] } | null) {
    const session = { configure: vi.fn(), stop: vi.fn() };
    const stored = new Map<string, string>();
    let callbacks: PhoneCameraCallbacks | undefined;
    let resolve: () => void = () => undefined;
    const start = vi.fn(
      (
        _url: string,
        _settings: PhoneCameraSettings,
        given: PhoneCameraCallbacks,
        _cancel: AbortSignal,
        _codecs?: readonly string[],
      ) => {
        callbacks = given;
        return new Promise<typeof session>((done) => (resolve = () => done(session)));
      },
    );
    TestBed.configureTestingModule({
      providers: [
        {
          provide: RemoteService,
          useValue: {
            readCameraStatus: () => Promise.resolve(status),
            cameraWsUrl: (height: number, fps: number) =>
              `ws://pc/camera/ws?token=t&${height}&${fps}`,
          },
        },
        { provide: PHONE_CAMERA_STARTER, useValue: start },
        {
          provide: REMOTE_STORAGE,
          useValue: {
            getItem: (key: string) => stored.get(key) ?? null,
            setItem: (key: string, value: string) => stored.set(key, value),
          },
        },
      ],
    });
    return {
      camera: TestBed.inject(PhoneCameraService),
      session,
      start,
      stored,
      callbacks: () => callbacks!,
      finish: () => resolve(),
    };
  }

  it('names the reason when the PC has no virtual camera or it is taken', async () => {
    const { camera, start } = setup({ available: false, active: false });
    await camera.toggle();
    expect(camera.errorKey()).toBe('camera.error.camera-missing');
    expect(camera.state()).toBe('off');
    expect(start).not.toHaveBeenCalled();
  });

  it('streams until the PC closes the connection', async () => {
    const { camera, callbacks, finish } = setup({ available: true, active: false });
    const started = camera.toggle();
    await vi.waitFor(() => expect(callbacks()).toBeDefined());
    finish();
    await started;
    expect(camera.state()).toBe('on');

    callbacks().onClose('closed');
    expect(camera.state()).toBe('off');
    expect(camera.errorKey()).toBe('camera.error.failed');
  });

  it('shows no error when the notification of the app ended the camera', async () => {
    const { camera, callbacks, finish } = setup({ available: true, active: false });
    const started = camera.toggle();
    await vi.waitFor(() => expect(callbacks()).toBeDefined());
    finish();
    await started;

    callbacks().onClose('stopped');
    expect(camera.state()).toBe('off');
    expect(camera.errorKey()).toBeNull();
  });

  it('stops a camera that starts only after the switch was turned off', async () => {
    const { camera, session, callbacks, finish } = setup({ available: true, active: false });
    const started = camera.toggle();
    await vi.waitFor(() => expect(callbacks()).toBeDefined());
    await camera.toggle();
    finish();
    await started;
    expect(session.stop).toHaveBeenCalledOnce();
    expect(camera.state()).toBe('off');
    expect(camera.errorKey()).toBeNull();
  });

  it('changes the picture in the running stream and restarts only for size and frame rate', async () => {
    const { camera, session, start, stored, callbacks, finish } = setup({
      available: true,
      active: false,
      codecs: ['h264'],
    });
    camera.update({ mirror: true });
    expect(session.configure).not.toHaveBeenCalled();
    const started = camera.toggle();
    await vi.waitFor(() => expect(callbacks()).toBeDefined());
    finish();
    await started;

    camera.update({ zoom: 3, torch: true });
    expect(session.configure).toHaveBeenLastCalledWith(
      expect.objectContaining({ zoom: 3, torch: true, mirror: true }),
    );
    camera.update({ lens: '2' });
    expect(session.configure).toHaveBeenLastCalledWith(
      expect.objectContaining({ lens: '2', zoom: 1, torch: false }),
    );
    expect(start).toHaveBeenCalledOnce();

    camera.update({ locked: true });
    camera.update({ height: 1080 });
    expect(session.stop).toHaveBeenCalledOnce();
    // Sonst hielte die Kamera die Helligkeit fest, bevor sie sie gemessen hat.
    expect(start.mock.lastCall?.[1]).toMatchObject({ height: 1080, locked: false });
    expect(camera.state()).toBe('starting');
    // Waehrend des Neustarts verstellt: kommt hinterher.
    camera.update({ exposure: 1 });
    finish();
    await vi.waitFor(() => expect(camera.state()).toBe('on'));
    expect(start.mock.lastCall?.[0]).toBe('ws://pc/camera/ws?token=t&1080&30');
    expect(session.configure).toHaveBeenLastCalledWith(expect.objectContaining({ exposure: 1 }));

    camera.update({ zoom: 2 });
    await camera.toggle();
    expect(camera.settings()).toMatchObject({ lens: '2', height: 1080, exposure: 1, zoom: 1 });
    expect(start.mock.lastCall?.[4]).toEqual(['h264']);
    expect(parseStoredCameraSettings([...stored.values()][0])).toMatchObject({
      lens: '2',
      height: 1080,
      exposure: 1,
      mirror: true,
      zoom: 1,
      torch: false,
    });
  });

  it('survives off and on again while the native camera still starts', async () => {
    const bridge = {
      isAvailable: () => true,
      startWith: vi.fn(() => true),
      configure: vi.fn(),
      stop: vi.fn(),
    };
    vi.stubGlobal('YFRemoteCamera', bridge);
    try {
      const { camera, start } = setup({ available: true, active: false });
      start.mockImplementation(startPhoneCamera as never);
      const first = camera.toggle();
      await vi.waitFor(() => expect(bridge.startWith).toHaveBeenCalledOnce());
      await camera.toggle();
      expect(bridge.stop).toHaveBeenCalledOnce();
      const second = camera.toggle();
      await vi.waitFor(() => expect(bridge.startWith).toHaveBeenCalledTimes(2));

      dispatchEvent(
        new CustomEvent('yfremote-camera', { detail: { type: 'started', lens: '1', lenses: [] } }),
      );
      await Promise.all([first, second]);
      expect(camera.state()).toBe('on');
      expect(camera.capabilities()?.lens).toBe('1');
      expect(bridge.stop).toHaveBeenCalledOnce();
      await camera.toggle();
      expect(bridge.stop).toHaveBeenCalledTimes(2);
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('tells the PC how to adjust the picture', () => {
    expect([...pictureHeader(DEFAULT_CAMERA_SETTINGS)]).toEqual([0]);
    expect([...pictureHeader({ ...DEFAULT_CAMERA_SETTINGS, mirror: true })]).toEqual([4]);
    // Negative Werte als Zweierkomplement in einem Byte.
    expect([
      ...pictureHeader({
        ...DEFAULT_CAMERA_SETTINGS,
        mirror: true,
        brightness: 100,
        contrast: -50,
      }),
    ]).toEqual([12, 100, 206, 0]);
  });

  it('drops unusable stored settings', () => {
    expect(parseStoredCameraSettings(null)).toEqual(DEFAULT_CAMERA_SETTINGS);
    expect(parseStoredCameraSettings('{kaputt')).toEqual(DEFAULT_CAMERA_SETTINGS);
    expect(
      parseStoredCameraSettings(
        '{"lens":7,"height":4000,"fps":"60","quality":1,"exposure":"x","brightness":101,"focus":3}',
      ),
    ).toEqual(DEFAULT_CAMERA_SETTINGS);
  });

  it('uses the native camera of the Android app', async () => {
    const bridge = {
      isAvailable: () => true,
      startWith: vi.fn(() => true),
      configure: vi.fn(),
      start: vi.fn(() => true),
      switchCamera: vi.fn(),
      setTorch: vi.fn(),
      setZoom: vi.fn(),
      stop: vi.fn(),
    };
    vi.stubGlobal('YFRemoteCamera', bridge);
    const callbacks = {
      onCapabilities: vi.fn(),
      onPreview: vi.fn(),
      onStream: vi.fn(),
      onRate: vi.fn(),
      onClose: vi.fn(),
    };
    const send = (detail: object) => dispatchEvent(new CustomEvent('yfremote-camera', { detail }));
    const settings = { ...DEFAULT_CAMERA_SETTINGS, lens: '2', height: 1080 };
    try {
      const starting = startPhoneCamera(
        'ws://pc/camera/ws?token=abc',
        settings,
        callbacks,
        new AbortController().signal,
        ['h264'],
      );
      expect(bridge.startWith).toHaveBeenCalledWith(
        'abc',
        JSON.stringify({ ...settings, codecs: ['h264'] }),
      );
      expect(bridge.start).not.toHaveBeenCalled();
      const wide = { id: '2', front: false, kind: 'wide', degrees: 120 };
      send({
        type: 'started',
        lens: '2',
        lenses: [wide],
        minZoom: 0.5,
        maxZoom: 8,
        maxFps: 60,
        heights: [720, 1080, 2160],
        adjust: true,
        manualFocus: true,
      });
      const session = await starting;
      expect(callbacks.onCapabilities).toHaveBeenCalledWith(
        expect.objectContaining({
          lens: '2',
          lenses: [wide],
          minZoom: 0.5,
          heights: [720, 1080, 2160],
          adjust: true,
          manualFocus: true,
          outdatedApp: false,
        }),
      );
      send({ type: 'preview', data: 'AAAA', turns: 1, width: 1920, height: 1080, fps: 29 });
      expect(callbacks.onRate).toHaveBeenCalledWith({
        width: 1920,
        height: 1080,
        fps: 29,
        codec: 'jpeg',
      });
      // Ohne Vorschau kommt nur die Bildrate.
      send({ type: 'preview', turns: 0, width: 7680, height: 4320, fps: 24, codec: 'hevc' });
      expect(callbacks.onPreview).toHaveBeenCalledOnce();
      expect(callbacks.onRate).toHaveBeenLastCalledWith({
        width: 7680,
        height: 4320,
        fps: 24,
        codec: 'hevc',
      });
      session.configure({ ...settings, exposure: 1 });
      expect(bridge.configure).toHaveBeenCalledWith(
        JSON.stringify({ ...settings, exposure: 1, codecs: ['h264'] }),
      );
    } finally {
      vi.unstubAllGlobals();
    }
  });

  it('still works with an Android app that only knows front and back', async () => {
    const bridge = {
      isAvailable: () => true,
      start: vi.fn(() => true),
      switchCamera: vi.fn(),
      setTorch: vi.fn(),
      setZoom: vi.fn(),
      stop: vi.fn(),
    };
    vi.stubGlobal('YFRemoteCamera', bridge);
    const callbacks = {
      onCapabilities: vi.fn(),
      onPreview: vi.fn(),
      onStream: vi.fn(),
      onRate: vi.fn(),
      onClose: vi.fn(),
    };
    const send = (detail: object) => dispatchEvent(new CustomEvent('yfremote-camera', { detail }));
    const settings = DEFAULT_CAMERA_SETTINGS;
    try {
      const starting = startPhoneCamera(
        'ws://pc/camera/ws?token=abc',
        settings,
        callbacks,
        new AbortController().signal,
      );
      expect(bridge.start).toHaveBeenCalledWith('abc', true);
      send({ type: 'started', front: true, torch: false, maxZoom: 4 });
      const session = await starting;
      session.configure({ ...settings, zoom: 2 });
      expect(bridge.setZoom).toHaveBeenCalledWith(2);
      session.configure({ ...settings, zoom: 1, lens: 'back' });
      expect(bridge.switchCamera).toHaveBeenCalledOnce();
      send({ type: 'preview', data: 'AAAA', turns: 3 });
      send({ type: 'close', reason: 'camera-in-use' });

      expect(callbacks.onCapabilities).toHaveBeenCalledWith(
        expect.objectContaining({ lens: 'front', torch: false, maxZoom: 4, outdatedApp: true }),
      );
      expect(callbacks.onPreview).toHaveBeenCalledWith('data:image/jpeg;base64,AAAA', 3);
      expect(callbacks.onClose).toHaveBeenCalledWith('camera-in-use');
    } finally {
      vi.unstubAllGlobals();
    }
  });
});
