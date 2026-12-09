import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ButtonLayoutService } from './button-layout.service';
import { LAYOUT_SYNC_FETCH, LayoutSyncService } from './layout-sync.service';
import { PairingService } from './pairing.service';
import { ConnectionStatus, DEVICE_PERMISSIONS, ServerPlatform } from './remote.models';
import { REMOTE_STORAGE, RemoteService } from './remote.service';

/** Verhaelt sich wie LayoutEndpoints.cs. */
class FakePc {
  content: string | null = null;
  puts = 0;
  beforePut: (() => void) | null = null;
  private version = 0;

  readonly fetch = (async (_url: string, init: RequestInit) => {
    if (init.method === 'GET') {
      return this.content === null
        ? new Response(null, { status: 204 })
        : new Response(this.content, { headers: { ETag: `"${this.version}"` } });
    }

    this.puts++;
    this.beforePut?.();
    this.beforePut = null;
    const ifMatch = (init.headers as Record<string, string>)['If-Match'];
    if (ifMatch !== (this.content === null ? undefined : `"${this.version}"`)) {
      return new Response(null, { status: 412 });
    }
    this.store(init.body as string);
    return new Response(null, { status: 204, headers: { ETag: `"${this.version}"` } });
  }) as unknown as typeof fetch;

  store(content: string): void {
    this.content = content;
    this.version++;
  }

  names(): string[] {
    return (JSON.parse(this.content ?? '') as { profiles: { name: string }[] }).profiles.map(
      (profile) => profile.name,
    );
  }
}

describe('LayoutSyncService', () => {
  afterEach(() => TestBed.resetTestingModule());

  function device(pc: FakePc, values = new Map<string, string>()) {
    TestBed.resetTestingModule();
    const permissions = signal<readonly string[]>(DEVICE_PERMISSIONS);
    const layoutsChanged = signal(0);
    TestBed.configureTestingModule({
      providers: [
        {
          provide: RemoteService,
          useValue: {
            serverPlatform: signal<ServerPlatform | null>('windows'),
            status: signal<ConnectionStatus>('connected'),
            permissions,
            layoutsChanged,
          },
        },
        { provide: PairingService, useValue: { token: signal('token') } },
        { provide: LAYOUT_SYNC_FETCH, useValue: pc.fetch },
        {
          provide: REMOTE_STORAGE,
          useValue: {
            getItem: (key: string) => values.get(key) ?? null,
            setItem: (key: string, value: string) => values.set(key, value),
            removeItem: (key: string) => values.delete(key),
          },
        },
      ],
    });
    const layout = TestBed.inject(ButtonLayoutService);
    const sync = TestBed.inject(LayoutSyncService);
    const names = () => layout.profiles().map((profile) => profile.name);
    return { layout, sync, values, names, permissions, layoutsChanged };
  }

  it('does nothing until it is turned on, and nothing without full access', async () => {
    const pc = new FakePc();
    const { sync, permissions } = device(pc);
    await sync.sync();
    expect(pc.content).toBeNull();

    sync.setEnabled(true);
    permissions.set(['media', 'input']);
    await sync.sync();
    expect(sync.supported()).toBe(false);
    expect(pc.content).toBeNull();
  });

  it('brings a change on one device to the other and keeps its active profile', async () => {
    const pc = new FakePc();
    const phone = device(pc);
    phone.layout.createProfile('Film');
    phone.sync.setEnabled(true);
    await phone.sync.sync();
    expect(pc.names()).toEqual(['Standard', 'Film']);

    const tablet = device(pc);
    tablet.sync.setEnabled(true);
    await tablet.sync.sync();
    expect(tablet.sync.conflict()).toBe(true);
    await tablet.sync.usePcLayouts();
    expect(tablet.names()).toEqual(['Standard', 'Film']);
    expect(tablet.layout.activeProfileId()).toBe('profile:standard');
    tablet.layout.createProfile('Musik');
    await tablet.sync.sync();

    const phoneAgain = device(pc, phone.values);
    const active = phoneAgain.layout.activeProfileId();
    await phoneAgain.sync.sync();
    expect(phoneAgain.sync.conflict()).toBe(false);
    expect(phoneAgain.names()).toEqual(['Standard', 'Film', 'Musik']);
    expect(active).not.toBe('profile:standard');
    expect(phoneAgain.layout.activeProfileId()).toBe(active);
  });

  it('fetches at once when the PC reports layouts saved by another device', async () => {
    const pc = new FakePc();
    const phone = device(pc);
    phone.sync.setEnabled(true);
    TestBed.tick();
    await phone.sync.sync();
    const saved = JSON.parse(pc.content ?? '') as { profiles: { name: string }[] };
    saved.profiles[0].name = 'Vom Tablet';
    pc.store(JSON.stringify(saved));

    phone.layoutsChanged.set(1);
    TestBed.tick();

    await vi.waitFor(() => expect(phone.names()).toEqual(['Vom Tablet']), { timeout: 500 });
  });

  it('does not upload again when nothing but the active profile changed', async () => {
    const pc = new FakePc();
    const { layout, sync } = device(pc);
    layout.createProfile('Film');
    sync.setEnabled(true);
    await sync.sync();

    layout.switchProfile('profile:standard');
    await sync.sync();

    expect(pc.puts).toBe(1);
  });

  it('asks when both sides changed, and can keep the layouts of the device', async () => {
    const pc = new FakePc();
    const phone = device(pc);
    phone.sync.setEnabled(true);
    await phone.sync.sync();
    const tablet = device(pc);
    tablet.sync.setEnabled(true);
    await tablet.sync.sync();
    expect(tablet.sync.conflict()).toBe(false);
    tablet.layout.createProfile('Tablet');
    await tablet.sync.sync();

    const phoneAgain = device(pc, phone.values);
    phoneAgain.layout.createProfile('Handy');
    await phoneAgain.sync.sync();
    expect(phoneAgain.sync.conflict()).toBe(true);
    expect(phoneAgain.names()).toEqual(['Standard', 'Handy']);
    expect(pc.names()).toEqual(['Standard', 'Tablet']);

    await phoneAgain.sync.useDeviceLayouts();
    expect(phoneAgain.sync.conflict()).toBe(false);
    expect(pc.names()).toEqual(['Standard', 'Handy']);
  });

  it('asks instead of overwriting when another device saves in between', async () => {
    const pc = new FakePc();
    const { layout, sync } = device(pc);
    sync.setEnabled(true);
    await sync.sync();
    const other = (pc.content ?? '').replace('Standard', 'Anders');

    layout.createProfile('Film');
    pc.beforePut = () => pc.store(other);
    await sync.sync();
    await sync.sync();

    expect(pc.names()).toEqual(['Anders']);
    expect(sync.conflict()).toBe(true);
  });

  it('leaves layouts it cannot read alone', async () => {
    const pc = new FakePc();
    pc.store('{"schemaVersion":99}');
    const { sync, names } = device(pc);
    sync.setEnabled(true);
    await sync.sync();

    expect(sync.failed()).toBe(true);
    expect(names()).toEqual(['Standard']);
    expect(pc.content).toBe('{"schemaVersion":99}');
  });
});
