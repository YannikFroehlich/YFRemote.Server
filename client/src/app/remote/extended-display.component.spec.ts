import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ExtendedDisplayComponent } from './extended-display.component';
import { USB_BRIDGE_PORT } from './pairing.service';
import { REMOTE_STORAGE, RemoteService } from './remote.service';
import { SERVER_LOCATION } from './server-config';
import { StartVirtualDisplayOptions, VirtualDisplayStatus } from './remote.models';

describe('ExtendedDisplayComponent', () => {
  const createRemoteMock = (driverInstalled = true) => {
    const startCalls: StartVirtualDisplayOptions[] = [];
    let stopCalls = 0;
    const driverSignal = signal(driverInstalled);
    const service = {
      virtualDisplayDriverInstalled: driverSignal.asReadonly(),
      screenAvailable: signal(true).asReadonly(),
      audioAvailable: signal(false).asReadonly(),
      touchAvailable: signal(false).asReadonly(),
      screenQuality: signal<'performance' | 'balanced' | 'quality'>('balanced').asReadonly(),
      screenTouch: signal(false).asReadonly(),
      screenMonitor: signal<string | null>(null).asReadonly(),
      screenCursor: signal('default').asReadonly(),
      clipboardSync: signal(false).asReadonly(),
      clipboardSyncSupported: signal(false).asReadonly(),
      pcClipboard: signal(null).asReadonly(),
      status: signal('connected').asReadonly(),
      serverPlatform: signal<'windows' | 'linux' | 'android' | null>('windows').asReadonly(),
      scrollSpeed: signal(1).asReadonly(),
      invertScroll: signal(false).asReadonly(),
      readVirtualDisplayStatus: async (): Promise<VirtualDisplayStatus | null> => ({
        driverInstalled: driverSignal(),
        active: false,
        monitorId: null,
        width: 0,
        height: 0,
        refreshRate: 0,
        position: 'right',
        supportedModes: [],
      }),
      startVirtualDisplay: async (options: StartVirtualDisplayOptions) => {
        startCalls.push(options);
        if (!driverSignal()) {
          return { ok: false as const, driverMissing: true };
        }
        return {
          ok: true as const,
          status: {
            driverInstalled: true,
            active: true,
            monitorId: '\\\\.\\DISPLAY3',
            width: options.width,
            height: options.height,
            refreshRate: options.refreshRate,
            position: options.position,
            supportedModes: [],
          },
        };
      },
      heartbeatVirtualDisplay: async () => true,
      stopVirtualDisplay: async () => {
        stopCalls++;
      },
      readScreenMonitors: async () => [],
      openScreenVideo: async () => 'unsupported' as const,
      readScreen: async () => null,
      watchScreenCursor: () => undefined,
      sendAction: () => undefined,
    };

    return { service, startCalls, getStopCalls: () => stopCalls };
  };

  it('defaults to 60 Hz over Wi-Fi and starts a virtual display on click', async () => {
    const mock = createRemoteMock(true);
    TestBed.configureTestingModule({
      imports: [ExtendedDisplayComponent],
      providers: [
        { provide: RemoteService, useValue: mock.service },
        { provide: REMOTE_STORAGE, useValue: null },
        {
          provide: SERVER_LOCATION,
          useValue: { protocol: 'http:', hostname: '192.168.178.20', port: '5050' },
        },
      ],
    });

    const fixture = TestBed.createComponent(ExtendedDisplayComponent);
    fixture.detectChanges();
    await fixture.whenStable();

    const startBtn = fixture.nativeElement.querySelector(
      '.extended-display__cta',
    ) as HTMLButtonElement;
    startBtn.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(mock.startCalls.length).toBe(1);
    expect(mock.startCalls[0].refreshRate).toBe(60);
    expect(mock.startCalls[0].position).toBe('right');

    fixture.destroy();
    expect(mock.getStopCalls()).toBe(1);
  });

  it('defaults to 120 Hz over USB cable', async () => {
    const mock = createRemoteMock(true);
    TestBed.configureTestingModule({
      imports: [ExtendedDisplayComponent],
      providers: [
        { provide: RemoteService, useValue: mock.service },
        { provide: REMOTE_STORAGE, useValue: null },
        {
          provide: SERVER_LOCATION,
          useValue: { protocol: 'http:', hostname: '127.0.0.1', port: USB_BRIDGE_PORT },
        },
      ],
    });

    const fixture = TestBed.createComponent(ExtendedDisplayComponent);
    fixture.detectChanges();
    await fixture.whenStable();

    const startBtn = fixture.nativeElement.querySelector(
      '.extended-display__cta',
    ) as HTMLButtonElement;
    startBtn.click();
    await fixture.whenStable();

    expect(mock.startCalls.length).toBe(1);
    expect(mock.startCalls[0].refreshRate).toBe(120);
    fixture.destroy();
  });

  it('shows driver missing notice when Parsec VDD is not installed', () => {
    const mock = createRemoteMock(false);
    TestBed.configureTestingModule({
      imports: [ExtendedDisplayComponent],
      providers: [
        { provide: RemoteService, useValue: mock.service },
        { provide: REMOTE_STORAGE, useValue: null },
        {
          provide: SERVER_LOCATION,
          useValue: { protocol: 'http:', hostname: '192.168.178.20', port: '5050' },
        },
      ],
    });

    const fixture = TestBed.createComponent(ExtendedDisplayComponent);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.extended-display__notice')).not.toBeNull();
    expect(fixture.nativeElement.querySelector('.extended-display__cta')).toBeNull();
  });
});
