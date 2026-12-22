import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ExtendedDisplayComponent } from './extended-display.component';
import { USB_BRIDGE_PORT } from './pairing.service';
import { REMOTE_STORAGE, RemoteService } from './remote.service';
import { SERVER_LOCATION } from './server-config';
import { StartVirtualDisplayOptions, VirtualDisplayStatus } from './remote.models';

describe('ExtendedDisplayComponent', () => {
  const createRemoteMock = (driverInstalled = true, actualHz?: number) => {
    const startCalls: StartVirtualDisplayOptions[] = [];
    let stopCalls = 0;
    let configure120HzCalls = 0;
    const driverSignal = signal(driverInstalled);
    const service = {
      virtualDisplayDriverInstalled: driverSignal.asReadonly(),
      pairingToken: signal<string | null>('test-token').asReadonly(),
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
            refreshRate: actualHz ?? options.refreshRate,
            position: options.position,
            highRefreshConfigured: (actualHz ?? options.refreshRate) >= 120,
            supportedModes: [],
          },
        };
      },
      configureVirtualDisplay120Hz: async (): Promise<VirtualDisplayStatus | null> => {
        configure120HzCalls++;
        return {
          driverInstalled: true,
          active: true,
          monitorId: '\\\\.\\DISPLAY3',
          width: 1920,
          height: 1080,
          refreshRate: 120,
          position: 'right',
          highRefreshConfigured: true,
          supportedModes: [],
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

    return {
      service,
      startCalls,
      getStopCalls: () => stopCalls,
      getConfigure120HzCalls: () => configure120HzCalls,
    };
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

  describe('with a display that is already active', () => {
    async function open(owned: boolean) {
      const mock = createRemoteMock(true);
      const status = signal<VirtualDisplayStatus>({
        driverInstalled: true,
        active: true,
        monitorId: '\\\\.\\DISPLAY3',
        width: 1920,
        height: 1080,
        refreshRate: 60,
        position: 'right',
        supportedModes: [],
        owned,
      });
      mock.service.readVirtualDisplayStatus = async () => status();
      mock.service.heartbeatVirtualDisplay = async () => status().active;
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
      return { fixture, mock, status };
    }

    it('leaves the display of another device alone when the tab closes', async () => {
      const { fixture, mock } = await open(false);
      fixture.destroy();
      expect(mock.getStopCalls()).toBe(0);
    });

    it('removes its own display when the tab closes', async () => {
      const { fixture, mock } = await open(true);
      fixture.destroy();
      expect(mock.getStopCalls()).toBe(1);
    });

    it('notices that the PC removed the display', async () => {
      const { fixture, status } = await open(true);
      const component = fixture.componentInstance as unknown as {
        heartbeat(): Promise<void>;
        activeStatus(): VirtualDisplayStatus | null;
      };
      expect(component.activeStatus()).not.toBeNull();

      status.update((current) => ({ ...current, active: false, monitorId: null }));
      await component.heartbeat();

      expect(component.activeStatus()).toBeNull();
      fixture.destroy();
    });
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

  it('offers one-click 120 Hz PC setup when USB monitor only exposes 60 Hz', async () => {
    const mock = createRemoteMock(true, 60);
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

    (fixture.nativeElement.querySelector('.extended-display__cta') as HTMLButtonElement).click();
    await fixture.whenStable();
    fixture.detectChanges();

    const bannerBtn = fixture.nativeElement.querySelector(
      '.extended-display__hz-banner button',
    ) as HTMLButtonElement;
    expect(bannerBtn).not.toBeNull();
    bannerBtn.click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(mock.getConfigure120HzCalls()).toBe(1);
    expect(fixture.nativeElement.querySelector('.extended-display__hz-banner')).toBeNull();
    fixture.destroy();
  });
});
