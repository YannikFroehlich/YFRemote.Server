import { Provider } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { SwUpdate, VersionEvent } from '@angular/service-worker';
import { Subject } from 'rxjs';
import { vi } from 'vitest';
import { App } from './app';
import { PAGE_RELOAD } from './remote/device';
import {
  REMOTE_AUTO_CONNECT,
  REMOTE_STORAGE,
  REMOTE_WEBSOCKET_FACTORY,
  RemoteService,
  RemoteSocket,
} from './remote/remote.service';
import { DEVICE_NAME_BRIDGE } from './remote/pairing-gate.component';
import { PAIRING_FETCH } from './remote/pairing.service';
import { PAIRING_HISTORY, PAIRING_TOKEN_STORAGE_KEY, PairingHistory } from './remote/pairing';
import { BUTTON_LAYOUT_STORAGE_KEY } from './remote/button-layout';
import { BUTTON_LAYOUT_PROFILES_STORAGE_KEY, PROFILE_VIEWS } from './remote/button-layout-profiles';
import { ButtonLayoutService } from './remote/button-layout.service';
import { VIEW_TABS_STORAGE_KEY } from './remote/view-tabs';
import {
  MOUSE_SENSITIVITY_STORAGE_KEY,
  SERVER_LOCATION,
  ServerLocation,
} from './remote/server-config';
import {
  SPEECH_RECOGNIZER_FACTORY,
  SpeechRecognitionResultEvent,
  SpeechRecognizer,
} from './remote/speech';

async function alwaysValidPairingFetch(): Promise<Response> {
  return new Response(JSON.stringify({ valid: true }), { status: 200 });
}

class MemoryStorage implements Storage {
  private readonly values = new Map<string, string>();

  get length(): number {
    return this.values.size;
  }

  clear(): void {
    this.values.clear();
  }

  getItem(key: string): string | null {
    return this.values.get(key) ?? null;
  }

  key(index: number): string | null {
    return Array.from(this.values.keys())[index] ?? null;
  }

  removeItem(key: string): void {
    this.values.delete(key);
  }

  setItem(key: string, value: string): void {
    this.values.set(key, value);
  }
}

class FakeServerLocation implements ServerLocation {
  readonly assignments: string[] = [];
  readonly protocol: string;
  readonly hostname: string;
  readonly port: string;
  readonly origin: string;
  readonly pathname: string;
  readonly search: string;
  readonly hash: string;

  constructor(url = 'http://localhost:5050/') {
    const parsedUrl = new URL(url);
    this.protocol = parsedUrl.protocol;
    this.hostname = parsedUrl.hostname;
    this.port = parsedUrl.port;
    this.origin = parsedUrl.origin;
    this.pathname = parsedUrl.pathname;
    this.search = parsedUrl.search;
    this.hash = parsedUrl.hash;
  }

  assign(url: string): void {
    this.assignments.push(url);
  }
}

class RecordingPairingHistory implements PairingHistory {
  readonly replacements: string[] = [];

  replaceState(_data: unknown, _unused: string, url?: string | URL | null): void {
    if (url !== undefined && url !== null) {
      this.replacements.push(String(url));
    }
  }
}

class MockRemoteSocket implements RemoteSocket {
  readonly sentMessages: string[] = [];

  readyState = 0;
  onopen: ((event: Event) => void) | null = null;
  onmessage: ((event: MessageEvent<string>) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  onclose: ((event: CloseEvent) => void) | null = null;
  closed = false;

  constructor(readonly url: string) {}

  open(): void {
    this.readyState = 1;
    this.onopen?.(new Event('open'));
  }

  receive(message: string): void {
    this.onmessage?.(new MessageEvent<string>('message', { data: message }));
  }

  send(data: string): void {
    this.sentMessages.push(data);
  }

  close(): void {
    this.closed = true;
    this.readyState = 3;
  }
}

interface AppHarness {
  readonly fixture: ReturnType<typeof TestBed.createComponent<App>>;
  readonly sockets: MockRemoteSocket[];
  readonly storage: MemoryStorage;
  readonly serverLocation: FakeServerLocation;
  readonly pairingHistory: RecordingPairingHistory;
}

describe('App', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
  });

  it('offers a reload once the service worker has a new version ready', async () => {
    const versionUpdates = new Subject<VersionEvent>();
    let reloads = 0;
    const { fixture } = await setupApp({
      providers: [
        { provide: SwUpdate, useValue: { isEnabled: true, versionUpdates } },
        { provide: PAGE_RELOAD, useValue: () => reloads++ },
      ],
    });
    const compiled = fixture.nativeElement as HTMLElement;

    versionUpdates.next({ type: 'VERSION_DETECTED', version: { hash: 'new' } });
    fixture.detectChanges();
    expect(compiled.querySelector('.update-banner')).toBeNull();

    versionUpdates.next({
      type: 'VERSION_READY',
      currentVersion: { hash: 'old' },
      latestVersion: { hash: 'new' },
    });
    fixture.detectChanges();
    queryButtonByText(compiled, 'Neu laden').click();

    expect(compiled.querySelector('.update-banner')?.textContent).toContain(
      'Neue Version verfügbar',
    );
    expect(reloads).toBe(1);
  });

  it('creates the remote shell', async () => {
    const { fixture } = await setupApp();
    const app = fixture.componentInstance;
    const compiled = fixture.nativeElement as HTMLElement;

    expect(app).toBeTruthy();
    expect(compiled.querySelector('.brand-name')?.textContent?.trim()).toBe('YFRemote');
    expect(compiled.querySelector('.connection-menu')).toBeNull();

    // Die Adresse steht nicht mehr in einer eigenen Zeile, sondern im Menue der Statusanzeige.
    const pill = compiled.querySelector<HTMLButtonElement>('button.status-pill');
    expect(pill?.getAttribute('aria-label')).toContain('localhost:5050');
    pill?.click();
    fixture.detectChanges();

    expect(compiled.querySelector('.connection-menu')?.textContent).toContain('localhost:5050');
    expect(pill?.getAttribute('aria-expanded')).toBe('true');
  });

  it('slides a new tab in from the side its tab is on', async () => {
    const { fixture } = await setupApp();
    const compiled = fixture.nativeElement as HTMLElement;
    const panel = compiled.querySelector('.remote-panel--app') as HTMLElement;

    // Beim Start noch keine Richtung: dann laufen die Tasten als Welle ein.
    expect(panel.hasAttribute('data-enter')).toBe(false);

    queryButtonByText(compiled, 'Touchpad').click();
    fixture.detectChanges();
    expect(panel.getAttribute('data-enter')).toBe('forward');

    queryButtonByText(compiled, 'Remote').click();
    fixture.detectChanges();
    expect(panel.getAttribute('data-enter')).toBe('back');
  });

  it('reconnects from the connection menu and closes it', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();
    compiled.querySelector<HTMLButtonElement>('button.status-pill')?.click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Neu verbinden').click();
    fixture.detectChanges();

    expect(compiled.querySelector('.connection-menu')).toBeNull();
    expect(sockets.length).toBe(2);
  });

  it('sends the next-tab hotkey from the UI', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();

    queryButton(compiled, 'Nächster Tab').click();

    expect(sockets[0].sentMessages).toEqual(['{"type":"hotkey","keys":["CTRL","TAB"]}']);
    expect(compiled.querySelector('.status-pill')?.textContent).toContain('Verbunden');
  });

  it('sends Windows media keys from the media controls', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    sockets[0].receive('{"type":"media","volume":40,"muted":false,"title":"Song","playing":true}');
    fixture.detectChanges();

    // Die Medientasten sitzen in der Medienleiste, nicht mehr im Raster.
    expect(compiled.querySelector('.layout-slot [aria-label="Play Pause"]')).toBeNull();
    const strip = compiled.querySelector('.media-strip') as HTMLElement;
    queryButton(strip, 'Vorheriger Titel').click();
    queryButton(strip, 'Play Pause').click();
    queryButton(strip, 'Nächster Titel').click();
    queryButton(strip, 'Stumm').click();

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"key","keys":["MEDIA_PREVIOUS"]}',
      '{"type":"key","keys":["MEDIA_PLAY_PAUSE"]}',
      '{"type":"key","keys":["MEDIA_NEXT"]}',
      '{"type":"key","keys":["VOLUME_MUTE"]}',
    ]);
  });

  it('switches to touchpad and sends mouse clicks through the existing socket', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Touchpad').click();
    fixture.detectChanges();

    expect(queryButtonByText(compiled, 'Touchpad').getAttribute('aria-selected')).toBe('true');

    const rightClickButton = queryButton(compiled, 'Rechtsklick');
    stubPointerCapture(rightClickButton);

    dispatchPointer(rightClickButton, 'pointerdown', { pointerId: 1, clientX: 0, clientY: 0 });
    dispatchPointer(rightClickButton, 'pointerup', { pointerId: 1, clientX: 0, clientY: 0 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"right"}',
      '{"type":"mouseUp","button":"right"}',
    ]);
  });

  it('switches to the keyboard tab and sends a hotkey through the existing socket', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Tastatur').click();
    fixture.detectChanges();

    expect(queryButtonByText(compiled, 'Tastatur').getAttribute('aria-selected')).toBe('true');

    keyChip(compiled, 'CTRL').click();
    fixture.detectChanges();
    keyChip(compiled, 'S').click();

    expect(sockets[0].sentMessages).toEqual(['{"type":"hotkey","keys":["CTRL","S"]}']);
  });

  it('switches to touchpad and sends typed text through the existing socket', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Touchpad').click();
    fixture.detectChanges();

    const textInput = compiled.querySelector<HTMLInputElement>('.touchpad-text__input');
    const form = compiled.querySelector<HTMLFormElement>('.touchpad-text');

    expect(textInput).not.toBeNull();

    textInput!.value = 'Guten Tag';
    form!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(sockets[0].sentMessages).toEqual(['{"type":"text","text":"Guten Tag"}']);
  });

  it('validates settings and navigates to a new server endpoint', async () => {
    const { fixture, sockets, storage, serverLocation } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    queryButton(compiled, 'Einstellungen').click();
    fixture.detectChanges();

    const hostInput = queryInput(compiled, '#server-host');
    const portInput = queryInput(compiled, '#server-port');
    const saveButton = compiled.querySelector<HTMLButtonElement>('button[type="submit"]');

    expect(saveButton).not.toBeNull();

    hostInput.value = 'http://192.168.1.20';
    hostInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(saveButton?.disabled).toBe(true);
    expect(queryButtonByText(compiled, 'Verbindung').classList).toContain('view-tab--invalid');

    hostInput.value = '192.168.1.20';
    hostInput.dispatchEvent(new Event('input'));
    portInput.value = '5050';
    portInput.dispatchEvent(new Event('input'));
    queryButtonByText(compiled, 'Bedienung').click();
    fixture.detectChanges();
    const sensitivityInput = queryInput(compiled, '#mouse-sensitivity');
    sensitivityInput.value = '1.5';
    sensitivityInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    saveButton?.click();
    fixture.detectChanges();

    expect(storage.getItem(MOUSE_SENSITIVITY_STORAGE_KEY)).toBe('1.5');
    expect(serverLocation.assignments).toEqual(['http://192.168.1.20:5050/']);
    expect(sockets).toHaveLength(1);
    expect(sockets[0].closed).toBe(false);
  });

  it('creates a named layout profile from the settings dialog', async () => {
    const { fixture, storage } = await setupApp();
    const compiled = fixture.nativeElement as HTMLElement;

    queryButton(compiled, 'Einstellungen').click();
    fixture.detectChanges();
    queryButtonByText(compiled, 'Layouts').click();
    fixture.detectChanges();

    const nameInput = queryInput(compiled, '#profile-name');
    nameInput.value = 'Präsentation';
    nameInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    queryButtonByText(compiled, 'Erstellen').click();
    fixture.detectChanges();

    const profileNames = Array.from(
      compiled.querySelectorAll<HTMLOptionElement>('#layout-profile option'),
    ).map((option) => option.textContent?.trim());
    expect(profileNames).toEqual(['Standard', 'Präsentation']);
    expect(storage.getItem(BUTTON_LAYOUT_PROFILES_STORAGE_KEY)).toContain('Präsentation');
  });

  it('hides and reorders tabs from the settings dialog', async () => {
    const { fixture, sockets, storage } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;
    sockets[0].open();
    fixture.detectChanges();
    const mainTabs = (): (string | undefined)[] =>
      Array.from(compiled.querySelectorAll('.view-tabs--main .view-tab')).map((tab) =>
        tab.textContent?.trim(),
      );
    const before = mainTabs();
    // Folien, Controller und OBS sind ohne eigene Einstellung aus.
    expect(before).not.toContain('Folien');
    queryButtonByText(compiled, 'Tastatur').click();
    fixture.detectChanges();

    queryButton(compiled, 'Einstellungen').click();
    fixture.detectChanges();
    queryButtonByText(compiled, 'Tabs').click();
    fixture.detectChanges();
    const tabOrder = compiled.querySelector<HTMLElement>('.tab-order')!;
    queryButtonByText(tabOrder, 'Tastatur').click();
    queryButtonByText(tabOrder, 'Folien').click();
    for (let step = 0; step < 5; step++) {
      queryButton(compiled, 'Folien nach oben').click();
      fixture.detectChanges();
    }
    queryButtonByText(compiled, 'Speichern').click();
    fixture.detectChanges();

    expect(mainTabs()).toEqual([
      'Remote',
      'Folien',
      ...before.filter((name) => name !== 'Remote' && name !== 'Tastatur'),
    ]);
    expect(compiled.querySelector('.view-tabs--main .view-tab--active')?.textContent?.trim()).toBe(
      'Remote',
    );
    expect(JSON.parse(storage.getItem(VIEW_TABS_STORAGE_KEY) ?? '{}').hidden).toEqual([
      'display',
      'tablet',
      'gamepad',
      'obs',
      'keyboard',
    ]);
  });

  it('hides PC-only tabs from settings on an Android server and reorders remaining tabs', async () => {
    const pairingFetch = async (input: RequestInfo | URL): Promise<Response> => {
      if (String(input).endsWith('/health')) {
        return new Response(
          JSON.stringify({
            status: 'ok',
            service: 'YFRemote.Server',
            platform: 'android',
            name: 'Galaxy Tab',
            screen: true,
          }),
          { status: 200 },
        );
      }
      return new Response(JSON.stringify({ valid: true }), { status: 200 });
    };
    const { fixture, sockets } = await setupApp({ autoConnect: true, pairingFetch });
    const compiled = fixture.nativeElement as HTMLElement;
    sockets[0].open();
    await fixture.whenStable();
    fixture.detectChanges();

    queryButton(compiled, 'Einstellungen').click();
    fixture.detectChanges();
    queryButtonByText(compiled, 'Tabs').click();
    fixture.detectChanges();

    const tabOrder = compiled.querySelector<HTMLElement>('.tab-order')!;
    const rowNames = (): string[] =>
      Array.from(tabOrder.querySelectorAll<HTMLElement>('.tab-order__name')).map(
        (element) => element.childNodes[0]?.textContent?.trim() ?? '',
      );

    expect(rowNames()).toEqual(['Remote', 'Touchpad', 'Bildschirm', 'Tastatur', 'Folien', 'Gerät']);

    // Verschieben muss trotz ausgeblendeter PC-Tabs direkt am sichtbaren Nachbarn tauschen.
    queryButton(compiled, 'Gerät nach oben').click();
    fixture.detectChanges();
    expect(rowNames()).toEqual(['Remote', 'Touchpad', 'Bildschirm', 'Tastatur', 'Gerät', 'Folien']);

    queryButton(compiled, 'Gerät nach oben').click();
    fixture.detectChanges();
    expect(rowNames()).toEqual(['Remote', 'Touchpad', 'Bildschirm', 'Gerät', 'Tastatur', 'Folien']);

    queryButtonByText(compiled, 'Speichern').click();
    fixture.detectChanges();

    const mainTabs = Array.from(compiled.querySelectorAll('.view-tabs--main .view-tab')).map(
      (tab) => tab.textContent?.trim(),
    );
    expect(mainTabs).toEqual(['Remote', 'Touchpad', 'Bildschirm', 'Gerät', 'Tastatur']);
  });

  it('opens the tab of the matching profile for the app in front and goes back without one', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;
    const layout = TestBed.inject(ButtonLayoutService);
    layout.createProfile('Folien');
    const slides = layout.activeProfileId();
    layout.setProfileApps(slides, ['PowerPoint']);
    layout.setProfileView(slides, 'presentation');
    layout.switchProfile('profile:standard');
    TestBed.inject(RemoteService).saveViewTabs({ order: PROFILE_VIEWS, hidden: [] });
    TestBed.inject(RemoteService).saveAutoProfile(true);
    sockets[0].open();
    const activeTab = (): string | undefined =>
      compiled.querySelector('.view-tab--active')?.textContent?.trim();

    sockets[0].receive('{"type":"foregroundApp","name":"PowerPoint"}');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(activeTab()).toBe('Folien');
    expect(layout.activeProfileId()).toBe(slides);

    sockets[0].receive('{"type":"foregroundApp","name":"Explorer"}');
    fixture.detectChanges();
    await fixture.whenStable();
    expect(activeTab()).toBe('Remote');
    expect(layout.activeProfileId()).toBe('profile:standard');
  });

  it('revokes and clears the current device from the settings dialog', async () => {
    const fetchCalls: { readonly url: string; readonly method: string }[] = [];
    const pairingFetch = async (
      input: RequestInfo | URL,
      init?: RequestInit,
    ): Promise<Response> => {
      const method = init?.method ?? 'GET';
      fetchCalls.push({ url: String(input), method });
      return method === 'DELETE'
        ? new Response(null, { status: 204 })
        : new Response(JSON.stringify({ valid: true }), { status: 200 });
    };
    const { fixture, sockets, storage } = await setupApp({
      autoConnect: true,
      pairingFetch,
    });
    const compiled = fixture.nativeElement as HTMLElement;

    queryButton(compiled, 'Einstellungen').click();
    fixture.detectChanges();
    queryButtonByText(compiled, 'Dieses Gerät entkoppeln').click();
    fixture.detectChanges();
    queryButtonByText(compiled, 'Entkoppeln').click();
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fetchCalls.some((call) => call.method === 'DELETE')).toBe(true);
    expect(storage.getItem(PAIRING_TOKEN_STORAGE_KEY)).toBeNull();
    expect(sockets[0].closed).toBe(true);
    expect(compiled.querySelector('#pairing-pin')).not.toBeNull();
  });

  it('creates a custom hotkey button through the editor and sends it exactly once done', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();

    queryButton(compiled, 'Layout bearbeiten').click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Hinzufügen').click();
    fixture.detectChanges();
    // Der Editor wird erst beim Oeffnen nachgeladen (@defer).
    await fixture.whenStable();
    fixture.detectChanges();

    const labelInput = queryInput(compiled, '#button-label');
    labelInput.value = 'Speichern';
    labelInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    keyChip(compiled, 'CTRL').click();
    keyChip(compiled, 'S').click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Schritt hinzufügen').click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Speichern').click();
    fixture.detectChanges();

    queryButton(compiled, 'Layout bearbeiten').click();
    fixture.detectChanges();

    queryButton(compiled, 'Speichern').click();

    expect(sockets[0].sentMessages).toEqual(['{"type":"hotkey","keys":["CTRL","S"]}']);
  });

  it('creates a two-step macro button through the editor and runs both steps in order', async () => {
    const { fixture, sockets } = await setupApp({ autoConnect: true });
    const compiled = fixture.nativeElement as HTMLElement;

    sockets[0].open();
    fixture.detectChanges();

    queryButton(compiled, 'Layout bearbeiten').click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Hinzufügen').click();
    fixture.detectChanges();
    // Der Editor wird erst beim Oeffnen nachgeladen (@defer).
    await fixture.whenStable();
    fixture.detectChanges();

    const labelInput = queryInput(compiled, '#button-label');
    labelInput.value = 'Makro';
    labelInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    keyChip(compiled, 'WIN').click();
    fixture.detectChanges();
    queryButtonByText(compiled, 'Schritt hinzufügen').click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Text').click();
    fixture.detectChanges();
    const textInput = compiled.querySelector<HTMLInputElement>('.macro-text-input');
    if (textInput === null) throw new Error('text input not found');
    textInput.value = 'notepad';
    textInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    queryButtonByText(compiled, 'Schritt hinzufügen').click();
    fixture.detectChanges();

    queryButtonByText(compiled, 'Speichern').click();
    fixture.detectChanges();

    queryButton(compiled, 'Layout bearbeiten').click();
    fixture.detectChanges();

    queryButton(compiled, 'Makro').click();

    expect(sockets[0].sentMessages).toEqual(['{"requestId":"1","type":"key","keys":["WIN"]}']);

    sockets[0].receive('{"requestId":"1","success":true}');
    await Promise.resolve();

    expect(sockets[0].sentMessages).toEqual([
      '{"requestId":"1","type":"key","keys":["WIN"]}',
      '{"requestId":"2","type":"text","text":"notepad"}',
    ]);

    sockets[0].receive('{"requestId":"2","success":true}');
    await Promise.resolve();
  });

  it('hides a built-in button and persists the change across a reload', async () => {
    const { fixture, storage } = await setupApp();
    const compiled = fixture.nativeElement as HTMLElement;

    queryButton(compiled, 'Layout bearbeiten').click();
    fixture.detectChanges();

    const slot = queryButton(compiled, 'Vollbild umschalten').closest('.layout-slot');
    const removeButton = slot?.querySelector<HTMLButtonElement>('.slot-remove');

    expect(removeButton).not.toBeNull();
    removeButton?.click();
    fixture.detectChanges();

    expect(
      compiled.querySelector('.layout-slot button[aria-label="Vollbild umschalten"]'),
    ).toBeNull();

    const persisted = JSON.parse(storage.getItem(BUTTON_LAYOUT_STORAGE_KEY) ?? '{}');
    expect(persisted.hiddenBuiltInIds).toContain('fullscreen');
  });

  it('falls back to the default layout when stored data is malformed', async () => {
    const storage = new MemoryStorage();
    storage.setItem(BUTTON_LAYOUT_STORAGE_KEY, '{not valid json');
    storage.setItem(PAIRING_TOKEN_STORAGE_KEY, 'test-token');

    await TestBed.configureTestingModule({
      imports: [App],
      providers: [
        { provide: REMOTE_STORAGE, useValue: storage },
        { provide: REMOTE_AUTO_CONNECT, useValue: false },
        { provide: SERVER_LOCATION, useValue: new FakeServerLocation() },
        {
          provide: REMOTE_WEBSOCKET_FACTORY,
          useValue: (url: string) => new MockRemoteSocket(url),
        },
        { provide: PAIRING_FETCH, useValue: alwaysValidPairingFetch },
      ],
    }).compileComponents();

    const fixture = TestBed.createComponent(App);
    expect(() => fixture.detectChanges()).not.toThrow();

    const compiled = fixture.nativeElement as HTMLElement;
    expect(queryButton(compiled, 'Nächster Tab')).not.toBeNull();
  });

  it('shows the pairing gate when no device token is stored', async () => {
    const { fixture } = await setupApp({ paired: false });
    const compiled = fixture.nativeElement as HTMLElement;

    expect(compiled.querySelector('#pairing-pin')).not.toBeNull();
    expect(compiled.querySelector('.status-pill')).toBeNull();
  });

  it.each([
    ['windows', 'Mit deinem PC verbinden', 'Infobereich'],
    ['linux', 'Mit deinem PC verbinden', 'Terminal'],
    ['android', 'Mit deinem Android-Gerät verbinden', 'YFRemote-App'],
  ])('shows the pairing text for a %s server', async (platform, title, hint) => {
    const healthFetch = async (input: RequestInfo | URL): Promise<Response> =>
      String(input).endsWith('/health')
        ? new Response(JSON.stringify({ status: 'ok', platform }), { status: 200 })
        : new Response('{}', { status: 200 });

    const { fixture } = await setupApp({ paired: false, pairingFetch: healthFetch });
    const compiled = fixture.nativeElement as HTMLElement;
    await new Promise((resolve) => setTimeout(resolve));
    fixture.detectChanges();

    expect(compiled.querySelector('h1')?.textContent).toContain(title);
    expect(compiled.querySelector('.pairing-copy')?.textContent).toContain(hint);
  });

  it('prefills the pairing PIN from a QR-code fragment', async () => {
    const { fixture, pairingHistory } = await setupApp({
      paired: false,
      serverUrl: 'http://localhost:5050/#pin=123456',
    });
    const compiled = fixture.nativeElement as HTMLElement;

    expect(queryInput(compiled, '#pairing-pin').value).toBe('123456');
    expect(pairingHistory.replacements).toEqual(['/']);
  });

  it('prefills the device name from the Android app bridge', async () => {
    const { fixture } = await setupApp({
      paired: false,
      providers: [{ provide: DEVICE_NAME_BRIDGE, useValue: { name: () => ' Pixel 9 von Alex ' } }],
    });
    const compiled = fixture.nativeElement as HTMLElement;

    expect(queryInput(compiled, '#pairing-device-name').value).toBe('Pixel 9 von Alex');
  });

  it('pairs successfully through the gate and reveals the remote control', async () => {
    const fetchCalls: string[] = [];
    const pairFetch = async (input: RequestInfo | URL, init?: RequestInit): Promise<Response> => {
      fetchCalls.push(String(input));
      return new Response(JSON.stringify({ success: true, token: 'fresh-token' }), {
        status: 200,
      });
    };

    const { fixture, storage } = await setupApp({ paired: false, pairingFetch: pairFetch });
    const compiled = fixture.nativeElement as HTMLElement;

    const pinInput = queryInput(compiled, '#pairing-pin');
    pinInput.value = '123456';
    pinInput.dispatchEvent(new Event('input'));

    const deviceNameInput = queryInput(compiled, '#pairing-device-name');
    deviceNameInput.value = 'Test-Handy';
    deviceNameInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    compiled
      .querySelector<HTMLFormElement>('form')
      ?.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(fetchCalls).toEqual(['http://localhost:5050/health', 'http://localhost:5050/pair']);
    expect(compiled.querySelector('#pairing-pin')).toBeNull();
    expect(queryButton(compiled, 'Nächster Tab')).not.toBeNull();
    expect(storage.getItem(PAIRING_TOKEN_STORAGE_KEY)).toBe('fresh-token');
  });

  it('shows an error and stays gated on a wrong PIN', async () => {
    const pairFetch = async (): Promise<Response> =>
      new Response(JSON.stringify({ success: false, error: 'PIN ungültig.' }), { status: 200 });

    const { fixture } = await setupApp({ paired: false, pairingFetch: pairFetch });
    const compiled = fixture.nativeElement as HTMLElement;

    const pinInput = queryInput(compiled, '#pairing-pin');
    pinInput.value = '000000';
    pinInput.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    compiled
      .querySelector<HTMLFormElement>('form')
      ?.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await fixture.whenStable();
    fixture.detectChanges();

    expect(compiled.querySelector('.toast')?.textContent).toContain('PIN ungültig.');
    expect(compiled.querySelector('#pairing-pin')).not.toBeNull();
  });

  it('hides the voice command button when the browser has no speech recognition', async () => {
    const { fixture } = await setupApp();
    const compiled = fixture.nativeElement as HTMLElement;

    expect(compiled.querySelector('button[aria-label="Sprachbefehl"]')).toBeNull();
  });

  it('executes a spoken command from the header mic button and ignores unknown speech', async () => {
    const recognizer: SpeechRecognizer = {
      lang: '',
      continuous: false,
      interimResults: false,
      onresult: null,
      onerror: null,
      onend: null,
      start: () => undefined,
      stop: () => undefined,
    };
    const { fixture, sockets } = await setupApp({
      autoConnect: true,
      providers: [{ provide: SPEECH_RECOGNIZER_FACTORY, useValue: () => recognizer }],
    });
    sockets[0].open();
    await fixture.whenStable();
    fixture.detectChanges();

    const compiled = fixture.nativeElement as HTMLElement;
    queryButton(compiled, 'Sprachbefehl').click();
    fixture.detectChanges();

    expect(compiled.querySelector('.voice-strip')?.textContent).toContain('Sprich einen Befehl');

    recognizer.onresult?.({
      results: { length: 1, 0: { isFinal: true, 0: { transcript: 'Lauter' } } },
    } as SpeechRecognitionResultEvent);
    await vi.waitFor(() =>
      expect(sockets[0].sentMessages.map((msg) => JSON.parse(msg))).toEqual([
        { type: 'key', keys: ['VOLUME_UP'] },
      ]),
    );
    fixture.detectChanges();
    expect(compiled.querySelector('.voice-strip')?.textContent).toContain('Ausgeführt: Lauter');

    // Unbekannter Befehl loest nichts aus.
    queryButton(compiled, 'Sprachbefehl').click();
    fixture.detectChanges();
    recognizer.onresult?.({
      results: { length: 1, 0: { isFinal: true, 0: { transcript: 'Mach Kaffee' } } },
    } as SpeechRecognitionResultEvent);
    await vi.waitFor(() => {
      fixture.detectChanges();
      expect(compiled.querySelector('.voice-strip')?.textContent).toContain(
        'Kein Befehl erkannt: „Mach Kaffee“',
      );
    });

    expect(sockets[0].sentMessages).toHaveLength(1);
  });
});

interface SetupAppOptions {
  readonly autoConnect?: boolean;
  readonly paired?: boolean;
  readonly pairingFetch?: (input: RequestInfo | URL, init?: RequestInit) => Promise<Response>;
  readonly serverUrl?: string;
  readonly providers?: readonly Provider[];
}

async function setupApp(options: SetupAppOptions = {}): Promise<AppHarness> {
  const sockets: MockRemoteSocket[] = [];
  const storage = new MemoryStorage();
  const serverLocation = new FakeServerLocation(options.serverUrl);
  const pairingHistory = new RecordingPairingHistory();

  if (options.paired ?? true) {
    storage.setItem(PAIRING_TOKEN_STORAGE_KEY, 'test-token');
  }

  await TestBed.configureTestingModule({
    imports: [App],
    providers: [
      { provide: REMOTE_STORAGE, useValue: storage },
      { provide: REMOTE_AUTO_CONNECT, useValue: options.autoConnect ?? false },
      { provide: SERVER_LOCATION, useValue: serverLocation },
      { provide: PAIRING_HISTORY, useValue: pairingHistory },
      {
        provide: REMOTE_WEBSOCKET_FACTORY,
        useValue: (url: string) => {
          const socket = new MockRemoteSocket(url);
          sockets.push(socket);
          return socket;
        },
      },
      { provide: PAIRING_FETCH, useValue: options.pairingFetch ?? alwaysValidPairingFetch },
      ...(options.providers ?? []),
    ],
  }).compileComponents();

  const fixture = TestBed.createComponent(App);
  fixture.detectChanges();
  await fixture.whenStable();

  return {
    fixture,
    sockets,
    storage,
    serverLocation,
    pairingHistory,
  };
}

function queryButton(root: HTMLElement, ariaLabel: string): HTMLButtonElement {
  const button = root.querySelector<HTMLButtonElement>(`button[aria-label="${ariaLabel}"]`);

  if (button === null) {
    throw new Error(`Button not found: ${ariaLabel}`);
  }

  return button;
}

function stubPointerCapture(element: HTMLElement): void {
  Object.defineProperty(element, 'setPointerCapture', {
    configurable: true,
    value: () => undefined,
  });
  Object.defineProperty(element, 'releasePointerCapture', {
    configurable: true,
    value: () => undefined,
  });
}

function dispatchPointer(
  target: HTMLElement,
  type: string,
  init: { readonly pointerId: number; readonly clientX: number; readonly clientY: number },
): void {
  const event = new Event(type, { bubbles: true, cancelable: true }) as PointerEvent;

  Object.defineProperties(event, {
    pointerId: { value: init.pointerId },
    clientX: { value: init.clientX },
    clientY: { value: init.clientY },
    pointerType: { value: 'touch' },
  });

  target.dispatchEvent(event);
}

function queryButtonByText(root: HTMLElement, text: string): HTMLButtonElement {
  const button = Array.from(root.querySelectorAll<HTMLButtonElement>('button')).find(
    (candidate) => candidate.textContent?.trim() === text,
  );

  if (button === undefined) {
    throw new Error(`Button not found: ${text}`);
  }

  return button;
}

function keyChip(root: HTMLElement, key: string): HTMLButtonElement {
  const chip = Array.from(root.querySelectorAll<HTMLButtonElement>('.key-chip')).find(
    (candidate) => candidate.textContent?.trim() === key,
  );

  if (chip === undefined) {
    throw new Error(`Key chip not found: ${key}`);
  }

  return chip;
}

function queryInput(root: HTMLElement, selector: string): HTMLInputElement {
  const input = root.querySelector<HTMLInputElement>(selector);

  if (input === null) {
    throw new Error(`Input not found: ${selector}`);
  }

  return input;
}
