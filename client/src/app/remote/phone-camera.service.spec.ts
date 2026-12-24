import { TestBed } from '@angular/core/testing';
import { describe, expect, it, vi } from 'vitest';
import { PhoneCameraCallbacks, startPhoneCamera } from './phone-camera';
import { PHONE_CAMERA_STARTER, PhoneCameraService } from './phone-camera.service';
import { RemoteService } from './remote.service';

describe('PhoneCameraService', () => {
  function setup(status: { available: boolean; active: boolean } | null) {
    const session = { switchCamera: vi.fn(), setTorch: vi.fn(), setZoom: vi.fn(), stop: vi.fn() };
    let callbacks: PhoneCameraCallbacks | undefined;
    let resolve: () => void = () => undefined;
    const start = vi.fn((_url: string, _front: boolean, given: PhoneCameraCallbacks) => {
      callbacks = given;
      return new Promise<typeof session>((done) => (resolve = () => done(session)));
    });
    TestBed.configureTestingModule({
      providers: [
        {
          provide: RemoteService,
          useValue: {
            readCameraStatus: () => Promise.resolve(status),
            cameraWsUrl: () => 'ws://pc/camera/ws?token=t',
          },
        },
        { provide: PHONE_CAMERA_STARTER, useValue: start },
      ],
    });
    return {
      camera: TestBed.inject(PhoneCameraService),
      session,
      start,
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

  it('uses the native camera of the Android app', async () => {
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
      onClose: vi.fn(),
    };
    const send = (detail: object) => dispatchEvent(new CustomEvent('yfremote-camera', { detail }));
    try {
      const starting = startPhoneCamera('ws://pc/camera/ws?token=abc', true, callbacks);
      expect(bridge.start).toHaveBeenCalledWith('abc', true);
      send({ type: 'started', front: true, torch: false, maxZoom: 4 });
      await starting;
      send({ type: 'preview', data: 'AAAA', turns: 3 });
      send({ type: 'close', reason: 'camera-in-use' });

      expect(callbacks.onCapabilities).toHaveBeenCalledWith({
        front: true,
        torch: false,
        maxZoom: 4,
      });
      expect(callbacks.onPreview).toHaveBeenCalledWith('data:image/jpeg;base64,AAAA', 3);
      expect(callbacks.onClose).toHaveBeenCalledWith('camera-in-use');
    } finally {
      vi.unstubAllGlobals();
    }
  });
});
