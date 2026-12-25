import { TestBed } from '@angular/core/testing';
import {
  REMOTE_AUTO_CONNECT,
  REMOTE_STORAGE,
  REMOTE_VIBRATE,
  REMOTE_WEBSOCKET_FACTORY,
  RemoteService,
  RemoteSocket,
} from './remote.service';
import { PAIRING_FETCH, PairingService } from './pairing.service';
import { PAIRING_TOKEN_STORAGE_KEY } from './pairing';
import {
  HAPTICS_STORAGE_KEY,
  INVERT_SCROLL_STORAGE_KEY,
  LIVE_TYPING_STORAGE_KEY,
  MOUSE_SENSITIVITY_STORAGE_KEY,
  POINTER_ACCELERATION_STORAGE_KEY,
  SCROLL_SPEED_STORAGE_KEY,
  SERVER_LOCATION,
  ServerLocation,
} from './server-config';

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

  constructor(url = 'http://localhost:5050/') {
    const parsedUrl = new URL(url);
    this.protocol = parsedUrl.protocol;
    this.hostname = parsedUrl.hostname;
    this.port = parsedUrl.port;
    this.origin = parsedUrl.origin;
  }

  assign(url: string): void {
    this.assignments.push(url);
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
  throwOnSend = false;

  constructor(readonly url: string) {}

  open(): void {
    this.readyState = 1;
    this.onopen?.(new Event('open'));
  }

  receive(message: string): void {
    this.onmessage?.(new MessageEvent<string>('message', { data: message }));
  }

  fail(): void {
    this.onerror?.(new Event('error'));
  }

  closeFromServer(): void {
    this.readyState = 3;
    this.onclose?.(new Event('close') as CloseEvent);
  }

  send(data: string): void {
    if (this.throwOnSend) {
      throw new Error('socket blocked');
    }

    this.sentMessages.push(data);
  }

  close(): void {
    this.closed = true;
    this.readyState = 3;
  }
}

interface RemoteServiceHarness {
  readonly remote: RemoteService;
  readonly sockets: MockRemoteSocket[];
  readonly storage: MemoryStorage;
  readonly serverLocation: FakeServerLocation;
  readonly vibrations: number[];
}

interface RemoteServiceSetup {
  readonly autoConnect?: boolean;
  readonly storedPairingToken?: string;
  readonly serverUrl?: string;
  /** Antwort von `GET /health`; ohne bleibt die Plattform unbekannt. */
  readonly health?: object;
  /** Ersetzt PAIRING_FETCH ganz, z. B. fuer `GET /media/cover`. */
  readonly fetch?: typeof fetch;
  /** Speicher einer frueheren Sitzung, fuer "Seite neu geladen". */
  readonly storage?: MemoryStorage;
}

/** `RemoteService`-Tests testen kein Pairing-HTTP-Verhalten; falls ein gespeichertes
 *  Token `PairingService` beim Start zu einem Verify-Aufruf veranlasst, wird dessen
 *  Fehlschlag von `PairingService.verify()` ohnehin abgefangen und ignoriert. */
const unusedPairingFetch = async (): Promise<Response> => {
  throw new Error('PAIRING_FETCH is not exercised by RemoteService tests.');
};

describe('RemoteService', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.clearAllTimers();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('derives the active config and socket URL from the page origin', () => {
    const { remote } = setupRemoteService();
    expect(remote.config()).toEqual({ host: 'localhost', port: 5050 });
    expect(remote.socketUrl()).toBe('ws://localhost:5050/ws');
  });

  it('uses the page protocol and configured page port for secure sockets', () => {
    const { remote } = setupRemoteService({ serverUrl: 'https://remote.example:7443/' });

    expect(remote.config()).toEqual({ host: 'remote.example', port: 7443 });
    expect(remote.socketUrl()).toBe('wss://remote.example:7443/ws');
  });

  it('loads a stored mouse sensitivity', () => {
    const storage = new MemoryStorage();
    storage.setItem(MOUSE_SENSITIVITY_STORAGE_KEY, '1.5');
    vi.useFakeTimers();

    TestBed.configureTestingModule({
      providers: [
        RemoteService,
        { provide: REMOTE_STORAGE, useValue: storage },
        { provide: REMOTE_AUTO_CONNECT, useValue: false },
        { provide: SERVER_LOCATION, useValue: new FakeServerLocation() },
        {
          provide: REMOTE_WEBSOCKET_FACTORY,
          useValue: (url: string) => new MockRemoteSocket(url),
        },
        { provide: PAIRING_FETCH, useValue: unusedPairingFetch },
      ],
    });

    const remote = TestBed.inject(RemoteService);

    expect(remote.mouseSensitivity()).toBe(1.5);
  });

  it('appends the pairing token to the socket URL when one is stored', () => {
    const { remote } = setupRemoteService({
      storedPairingToken: 'abc 123',
    });

    expect(remote.socketUrl()).toBe('ws://localhost:5050/ws?token=abc%20123');
  });

  it('re-verifies pairing on a socket close and clears a token the server has revoked', async () => {
    const storage = new MemoryStorage();
    storage.setItem(PAIRING_TOKEN_STORAGE_KEY, 'revoked-token');
    vi.useFakeTimers();

    const sockets: MockRemoteSocket[] = [];
    let verifyCallCount = 0;
    const verifyFetch = async (): Promise<Response> => {
      verifyCallCount += 1;
      // Erster Aufruf: PairingServices eigener Start-Check, der noch erfolgreich
      // ist. Erst der zweite Aufruf (ausgeloest durch den Socket-Close unten)
      // simuliert die Ablehnung durch den Server.
      return new Response(JSON.stringify({ valid: verifyCallCount === 1 }), { status: 200 });
    };

    TestBed.configureTestingModule({
      providers: [
        RemoteService,
        { provide: REMOTE_STORAGE, useValue: storage },
        { provide: REMOTE_AUTO_CONNECT, useValue: false },
        { provide: SERVER_LOCATION, useValue: new FakeServerLocation() },
        {
          provide: REMOTE_WEBSOCKET_FACTORY,
          useValue: (url: string) => {
            const socket = new MockRemoteSocket(url);
            sockets.push(socket);
            return socket;
          },
        },
        { provide: PAIRING_FETCH, useValue: verifyFetch },
      ],
    });

    const remote = TestBed.inject(RemoteService);
    const pairing = TestBed.inject(PairingService);

    // Den Start-Check des Konstruktors abwarten, bevor wir den eigentlichen Fall
    // (Ablehnung nach einem Verbindungsabbruch) provozieren.
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
    expect(pairing.isPaired()).toBe(true);
    expect(remote.socketUrl()).toBe('ws://localhost:5050/ws?token=revoked-token');

    // Ab hier auf die konkrete, vom Socket-Close ausgeloeste verify()-Promise warten,
    // statt Microtask-Ticks zu erraten (Response.json() kann intern mehrere brauchen).
    const verifySpy = vi.spyOn(pairing, 'verify');

    remote.connect();
    expect(sockets).toHaveLength(1);

    sockets[0].closeFromServer();

    expect(verifySpy).toHaveBeenCalledTimes(1);
    await verifySpy.mock.results[0].value;

    expect(pairing.isPaired()).toBe(false);
    expect(pairing.token()).toBeNull();
  });

  it('auto-connects and tracks open state', () => {
    const { remote, sockets } = setupRemoteService({ autoConnect: true });

    expect(remote.status()).toBe('connecting');
    expect(sockets).toHaveLength(1);
    expect(sockets[0].url).toBe('ws://localhost:5050/ws');

    sockets[0].open();

    expect(remote.status()).toBe('connected');
    expect(remote.lastError()).toBeNull();
  });

  it('sends exact JSON for keys, hotkeys and mouse actions', () => {
    const { remote, sockets } = setupRemoteService();

    remote.connect();
    sockets[0].open();

    expect(remote.sendAction({ type: 'hotkey', keys: ['CTRL', 'TAB'] })).toBe(true);
    expect(remote.sendAction({ type: 'key', keys: ['F11'] })).toBe(true);
    expect(remote.sendAction({ type: 'mouseMove', deltaX: 15, deltaY: -6 })).toBe(true);
    expect(remote.sendAction({ type: 'mouseClick', button: 'right' })).toBe(true);
    expect(remote.sendAction({ type: 'mouseScroll', delta: -120 })).toBe(true);
    expect(sockets[0].sentMessages).toEqual([
      '{"type":"hotkey","keys":["CTRL","TAB"]}',
      '{"type":"key","keys":["F11"]}',
      '{"type":"mouseMove","deltaX":15,"deltaY":-6}',
      '{"type":"mouseClick","button":"right"}',
      '{"type":"mouseScroll","delta":-120}',
    ]);
  });

  it('waits for each correlated macro response and stops after a rejection', async () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    const macro = remote.runSteps([
      { action: { type: 'key', keys: ['F5'] }, delayMs: 0 },
      { action: { type: 'key', keys: ['F11'] }, delayMs: 0 },
      { action: { type: 'key', keys: ['ESC'] }, delayMs: 0 },
    ]);

    expect(sockets[0].sentMessages).toHaveLength(1);
    const firstRequest = JSON.parse(sockets[0].sentMessages[0]) as { requestId: string };

    sockets[0].receive('{"requestId":"unrelated","success":true}');
    await Promise.resolve();
    expect(sockets[0].sentMessages).toHaveLength(1);

    sockets[0].receive(JSON.stringify({ requestId: firstRequest.requestId, success: true }));
    await Promise.resolve();
    expect(sockets[0].sentMessages).toHaveLength(2);

    const secondRequest = JSON.parse(sockets[0].sentMessages[1]) as { requestId: string };
    sockets[0].receive(
      JSON.stringify({
        requestId: secondRequest.requestId,
        success: false,
        error: 'Taste nicht erlaubt',
      }),
    );
    await macro;

    expect(sockets[0].sentMessages).toHaveLength(2);
    expect(remote.lastError()).toBe('Taste nicht erlaubt');
  });

  it('runs a second macro only after the first one, single steps at once', async () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();
    const run = (...keys: string[]) =>
      remote.runSteps(keys.map((key) => ({ action: { type: 'key', keys: [key] }, delayMs: 0 })));
    const sent = () =>
      sockets[0].sentMessages.map(
        (message) => JSON.parse(message) as { requestId?: string; keys: string[] },
      );
    const sentKeys = () => sent().map((message) => message.keys[0]);
    const answer = async (key: string, success = true) => {
      const requestId = sent().find((message) => message.keys[0] === key)?.requestId;
      sockets[0].receive(JSON.stringify({ requestId, success }));
      await vi.advanceTimersByTimeAsync(0);
    };

    void run('F1', 'F2');
    void run('F3', 'F4');
    void run('F5', 'F6');
    void run('ESC');
    expect(sentKeys()).toEqual(['F1', 'ESC']);

    await answer('F1');
    await answer('F2');
    expect(sentKeys()).toEqual(['F1', 'ESC', 'F2', 'F3']);

    // Auch ein abgelehnter Schritt gibt das naechste Makro frei.
    await answer('F3', false);
    expect(sentKeys()).toEqual(['F1', 'ESC', 'F2', 'F3', 'F5']);

    await answer('F5');
    await answer('F6');
    void run('F7', 'F8');
    expect(sentKeys().at(-1)).toBe('F7');
  });

  it('explains input blocked by the UAC prompt instead of showing the raw server error', () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    sockets[0].receive(
      JSON.stringify({
        success: false,
        error: 'Input is blocked by a secure desktop (UAC prompt or lock screen).',
      }),
    );

    expect(remote.lastError()).toBe(
      'Der PC zeigt gerade die Benutzerkontensteuerung oder den Sperrbildschirm. Bedienen lässt sich das mit dem Schalter „Sperrbildschirm und UAC vom Handy bedienen“ im YFRemote-Fenster am PC, sonst bitte am PC bestätigen.',
    );
    expect(remote.status()).toBe('connected');
  });

  it('explains input dropped by an administrator window', () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    sockets[0].receive(
      JSON.stringify({
        success: false,
        error: 'Input to an administrator window needs the lock screen and UAC service.',
      }),
    );

    expect(remote.lastError()).toContain('läuft als Administrator');
  });

  it('takes the access push out of the response path and keeps it across reconnects', () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    sockets[0].receive(JSON.stringify({ type: 'access', mediaOnly: true }));
    expect(remote.permissions()).toEqual(['media']);
    expect(remote.lastError()).toBeNull();

    sockets[0].close();
    expect(remote.permissions()).toEqual(['media']);
  });

  it('offers only the tabs the PC granted', () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();
    expect(remote.viewAvailable('touchpad')).toBe(true);

    sockets[0].receive(JSON.stringify({ type: 'access', mediaOnly: true, permissions: [] }));
    expect(remote.viewAvailable('touchpad')).toBe(false);
    expect(remote.viewAvailable('system')).toBe(false);

    sockets[0].receive(JSON.stringify({ type: 'access', mediaOnly: true, permissions: ['input'] }));
    expect(remote.viewAvailable('touchpad')).toBe(true);
    expect(remote.viewAvailable('mixer')).toBe(false);

    sockets[0].receive(JSON.stringify({ type: 'access', mediaOnly: false }));
    expect(remote.isAllowed('system')).toBe(true);
  });

  it('explains a missing permission instead of showing the raw server error', () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    sockets[0].receive(JSON.stringify({ success: false, error: 'Not allowed for this device.' }));

    expect(remote.lastError()).toContain('Das darf dieses Gerät nicht');
  });

  it('waits longer for the confirmation of a long text step', async () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    void remote.runSteps([
      { action: { type: 'text', text: 'a'.repeat(400) }, delayMs: 0 },
      { action: { type: 'key', keys: ['ENTER'] }, delayMs: 0 },
    ]);
    vi.advanceTimersByTime(12_500);

    expect(remote.lastError()).toBeNull();
  });

  it('stops a macro when the server confirmation times out', async () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    const macro = remote.runSteps([
      { action: { type: 'key', keys: ['F5'] }, delayMs: 0 },
      { action: { type: 'key', keys: ['F11'] }, delayMs: 0 },
    ]);

    expect(sockets[0].sentMessages).toHaveLength(1);
    vi.advanceTimersByTime(4999);
    expect(sockets[0].sentMessages).toHaveLength(1);

    vi.advanceTimersByTime(1);
    await macro;

    // Der Ping nach 5 s Stille zaehlt nicht als Makroschritt.
    expect(sockets[0].sentMessages.filter((m) => !m.includes('"ping"'))).toHaveLength(1);
    expect(remote.lastError()).toBe('Keine Bestätigung vom Server erhalten.');
  });

  it('shows a short error instead of sending while disconnected', () => {
    const { remote } = setupRemoteService();

    expect(remote.sendAction({ type: 'key', keys: ['ENTER'] })).toBe(false);
    expect(remote.lastError()).toBe('Keine Verbindung zum Server.');

    vi.advanceTimersByTime(4200);

    expect(remote.lastError()).toBeNull();
  });

  it('handles failed and invalid server responses without crashing', () => {
    const warnSpy = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const { remote, sockets } = setupRemoteService();

    remote.connect();
    sockets[0].open();
    sockets[0].receive('{"success":false,"error":"Taste nicht erlaubt"}');

    expect(remote.lastError()).toBe('Taste nicht erlaubt');

    sockets[0].receive('kein json');

    expect(remote.lastError()).toBe('Ungültige Serverantwort.');
    expect(warnSpy).toHaveBeenCalledWith('YFRemote: invalid server response', 'kein json');

    sockets[0].receive('{"success":true}');

    expect(remote.lastError()).toBeNull();
  });

  it('shows a file offer and keeps a dismissed one hidden when the server resends it', () => {
    const { remote, sockets } = setupRemoteService();
    const offer = { type: 'fileOffer', id: 'o1', name: 'bild.png', size: 2048 };

    remote.connect();
    sockets[0].open();
    sockets[0].receive(JSON.stringify(offer));

    expect(remote.fileOffers()).toEqual([offer]);
    expect(remote.lastError()).toBeNull();

    remote.dismissFileOffer();
    sockets[0].receive(JSON.stringify(offer));

    expect(remote.fileOffers()).toEqual([]);

    sockets[0].receive(JSON.stringify({ ...offer, id: 'o2' }));

    expect(remote.fileOffers().map(({ id }) => id)).toEqual(['o2']);
  });

  it('collects several file offers and removes only the handled one', () => {
    const { remote, sockets, storage } = setupRemoteService();
    const offer = (id: string, name: string) => ({ type: 'fileOffer', id, name, size: 2048 });
    const ids = () => remote.fileOffers().map(({ id }) => id);

    remote.connect();
    sockets[0].open();
    for (const message of [offer('o1', 'a.png'), offer('o2', 'b.png'), offer('o3', 'c.png')]) {
      sockets[0].receive(JSON.stringify(message));
    }
    expect(ids()).toEqual(['o1', 'o2', 'o3']);

    remote.dismissFileOffer('o2');
    expect(ids()).toEqual(['o1', 'o3']);

    // Dieselbe Datei noch einmal geschickt: das neue Angebot ersetzt das alte.
    sockets[0].receive(JSON.stringify(offer('o4', 'a.png')));
    expect(ids()).toEqual(['o3', 'o4']);

    remote.dismissFileOffer();
    expect(ids()).toEqual([]);
    expect(storage.getItem('yfremote.dismissedFileOffer')).toBe('o2,o3,o4');
  });

  it('keeps a handled file offer hidden after the page is reloaded', () => {
    const first = setupRemoteService();
    const offer = { type: 'fileOffer', id: 'o1', name: 'bild.png', size: 2048 };
    first.remote.connect();
    first.sockets[0].open();
    first.sockets[0].receive(JSON.stringify(offer));
    first.remote.dismissFileOffer();
    TestBed.resetTestingModule();

    // Die Android-App baut die Seite bei jedem Oeffnen neu auf; das Angebot gilt am PC noch.
    const reloaded = setupRemoteService({ storage: first.storage });
    reloaded.remote.connect();
    reloaded.sockets[0].open();
    reloaded.sockets[0].receive(JSON.stringify(offer));

    expect(reloaded.remote.fileOffers()).toEqual([]);
  });

  it('rings on the PC request until stopped, also across a lost connection', () => {
    const { remote, sockets } = setupRemoteService();

    remote.connect();
    sockets[0].open();
    sockets[0].receive('{"type":"ring"}');

    expect(remote.ringing()).toBe(true);
    expect(remote.lastError()).toBeNull();

    sockets[0].close();

    expect(remote.ringing()).toBe(true);

    remote.stopRinging();

    expect(remote.ringing()).toBe(false);
  });

  it('shows the pushed media status until the connection ends', () => {
    const { remote, sockets } = setupRemoteService();
    const media = { type: 'media', volume: 40, muted: false, title: 'Song', playing: true };

    remote.connect();
    sockets[0].open();
    sockets[0].receive(JSON.stringify(media));

    expect(remote.mediaStatus()).toEqual(media);
    expect(remote.lastError()).toBeNull();

    sockets[0].closeFromServer();

    expect(remote.mediaStatus()).toBeNull();
  });

  it('tracks the pushed shutdown timer until it is cancelled or the connection ends', () => {
    const { remote, sockets } = setupRemoteService();
    const before = Date.now();

    remote.connect();
    sockets[0].open();
    sockets[0].receive('{"type":"shutdownTimer","remainingSeconds":90}');

    expect(remote.shutdownDeadline()).toBeGreaterThanOrEqual(before + 90_000);
    expect(remote.shutdownDeadline()).toBeLessThanOrEqual(Date.now() + 90_000);
    expect(remote.lastError()).toBeNull();

    sockets[0].receive('{"type":"shutdownTimer"}');

    expect(remote.shutdownDeadline()).toBeNull();

    sockets[0].receive('{"type":"shutdownTimer","remainingSeconds":60}');
    sockets[0].closeFromServer();

    expect(remote.shutdownDeadline()).toBeNull();
  });

  it('turns clipboard sync on after connecting to a PC and off when the setting changes', async () => {
    const { remote, sockets, storage } = setupRemoteService({ health: { platform: 'windows' } });
    remote.saveClipboardSync(true);

    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));

    expect(sockets[0].sentMessages).toEqual(['{"type":"clipboardSync","enabled":true}']);

    sockets[0].receive('{"type":"clipboard","text":"vom PC"}');
    expect(remote.pcClipboard()?.text).toBe('vom PC');

    remote.saveClipboardSync(false);

    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"clipboardSync","enabled":false}');
    expect(storage.getItem('yfremote.clipboardSync')).toBe('false');
  });

  it('forwards Windows notifications from a Windows PC and hides each after a while', async () => {
    const { remote, sockets, storage } = setupRemoteService({ health: { platform: 'windows' } });
    remote.savePcNotifications(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));
    expect(sockets[0].sentMessages).toEqual(['{"type":"notifications","enabled":true}']);
    expect(storage.getItem('yfremote.pcNotifications')).toBe('true');

    vi.useFakeTimers();
    try {
      sockets[0].receive(
        '{"type":"notification","id":7,"app":"Teams","title":"Anna","text":"Kommst du?"}',
      );
      expect(remote.pcNotification()?.title).toBe('Anna');
      vi.advanceTimersByTime(8000);
      expect(remote.pcNotification()).toBeNull();
    } finally {
      vi.useRealTimers();
    }

    remote.savePcNotifications(false);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"notifications","enabled":false}');
  });

  it('reads the HTTPS port from /health, and none while the PC offers plain HTTP only', async () => {
    const withHttps = setupRemoteService({ health: { platform: 'windows', httpsPort: 5443 } });
    withHttps.remote.connect();
    withHttps.sockets[0].open();
    await vi.waitFor(() => expect(withHttps.remote.httpsPort()).toBe(5443));
    TestBed.resetTestingModule();

    const plain = setupRemoteService({ health: { platform: 'windows', httpsPort: null } });
    plain.remote.connect();
    plain.sockets[0].open();
    await vi.waitFor(() => expect(plain.remote.serverPlatform()).toBe('windows'));
    expect(plain.remote.httpsPort()).toBeNull();
  });

  it('gives up a handshake that never answers and tries again', () => {
    vi.useFakeTimers();
    try {
      const { remote, sockets } = setupRemoteService();
      remote.connect();

      vi.advanceTimersByTime(7999);
      expect(remote.status()).toBe('connecting');
      vi.advanceTimersByTime(1);
      expect(remote.status()).toBe('disconnected');
      expect(sockets[0].closed).toBe(true);

      expect(remote.connectionStuck()).toBe(false);

      vi.advanceTimersByTime(2000);
      expect(sockets.length).toBe(2);
      vi.advanceTimersByTime(8000);
      expect(remote.connectionStuck()).toBe(true);

      vi.advanceTimersByTime(4000);
      sockets[2].open();
      vi.advanceTimersByTime(10000);
      expect(remote.status()).toBe('connected');
      expect(remote.connectionStuck()).toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  it('does not call a PC that refuses the connection stuck', () => {
    vi.useFakeTimers();
    try {
      const { remote, sockets } = setupRemoteService();
      remote.connect();
      vi.advanceTimersByTime(8000);
      vi.advanceTimersByTime(2000);
      sockets[1].closeFromServer();
      vi.advanceTimersByTime(4000);
      vi.advanceTimersByTime(8000);

      expect(remote.connectionStuck()).toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  it('reconnects at once when the app comes back to the foreground', () => {
    vi.useFakeTimers();
    try {
      const { remote, sockets } = setupRemoteService();
      remote.connect();
      sockets[0].open();
      sockets[0].closeFromServer();
      expect(sockets.length).toBe(1);

      document.dispatchEvent(new Event('visibilitychange'));

      expect(sockets.length).toBe(2);
      expect(remote.status()).toBe('connecting');
    } finally {
      vi.useRealTimers();
    }
  });

  describe('connection check', () => {
    const PING = JSON.stringify({ requestId: 'ping', type: 'ping' });

    afterEach(() => {
      vi.restoreAllMocks();
      vi.useRealTimers();
    });

    it('opens a new connection when the server stays silent after a ping', () => {
      const { remote, sockets } = setupRemoteService();
      remote.connect();
      sockets[0].open();

      vi.advanceTimersByTime(5000);
      expect(sockets[0].sentMessages).toEqual([PING]);
      vi.advanceTimersByTime(7999);
      expect(remote.status()).toBe('connected');
      vi.advanceTimersByTime(1);

      expect(sockets[0].closed).toBe(true);
      expect(sockets.length).toBe(2);
      expect(remote.status()).toBe('connecting');
    });

    it('keeps the connection while the server answers, even if it does not know the ping', () => {
      const { remote, sockets } = setupRemoteService();
      remote.connect();
      sockets[0].open();

      for (let i = 0; i < 5; i++) {
        vi.advanceTimersByTime(5000);
        sockets[0].receive(
          JSON.stringify({ success: false, error: 'Unsupported action type.', requestId: 'ping' }),
        );
      }

      expect(sockets[0].sentMessages.length).toBe(5);
      expect(sockets.length).toBe(1);
      expect(remote.lastError()).toBeNull();
    });

    it('pauses in the background and checks at once on return', () => {
      const { remote, sockets } = setupRemoteService();
      const visibility = vi.spyOn(document, 'visibilityState', 'get');
      remote.connect();
      sockets[0].open();

      visibility.mockReturnValue('hidden');
      document.dispatchEvent(new Event('visibilitychange'));
      vi.advanceTimersByTime(60000);
      expect(sockets[0].sentMessages).toEqual([]);

      visibility.mockReturnValue('visible');
      document.dispatchEvent(new Event('visibilitychange'));
      expect(sockets[0].sentMessages).toEqual([PING]);
      expect(sockets.length).toBe(1);
    });
  });

  it('watches the app in front only after the profile switch is turned on', async () => {
    const { remote, sockets, storage } = setupRemoteService({ health: { platform: 'windows' } });
    expect(remote.autoProfile()).toBe(false);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));
    expect(sockets[0].sentMessages).toEqual([]);

    sockets[0].receive('{"type":"foregroundApp","name":"VLC media player"}');
    expect(remote.foregroundApp()).toBeNull();

    remote.saveAutoProfile(true);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"foregroundApp","enabled":true}');
    expect(storage.getItem('yfremote.autoProfile')).toBe('true');
    sockets[0].receive('{"type":"foregroundApp","name":"VLC media player"}');
    expect(remote.foregroundApp()).toBe('VLC media player');

    remote.saveAutoProfile(false);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"foregroundApp","enabled":false}');
    expect(remote.foregroundApp()).toBeNull();
  });

  it('removes a forwarded notification on the PC too', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows' } });
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));

    sockets[0].receive('{"type":"notification","id":42,"app":"Teams","title":"Anna","text":"Hi"}');
    remote.removePcNotification();

    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"dismissNotification","id":"42"}');
    expect(remote.pcNotification()).toBeNull();
  });

  it('keeps the action of a pending timer from the push', () => {
    const { remote, sockets } = setupRemoteService();
    remote.connect();
    sockets[0].open();

    sockets[0].receive('{"type":"shutdownTimer","remainingSeconds":60,"action":"sleep"}');
    expect(remote.shutdownTimerPower()).toBe('sleep');

    // Ein aelterer Server schickt keine Aktion: dann ist es Herunterfahren.
    sockets[0].receive('{"type":"shutdownTimer","remainingSeconds":60}');
    expect(remote.shutdownTimerPower()).toBe('shutdown');
  });

  it('does not ask an Android server for clipboard sync', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'android' } });
    remote.saveClipboardSync(true);

    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('android'));

    expect(remote.clipboardSyncSupported()).toBe(false);
    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('asks the Android server for system stats too, but not for the mixer', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'android' } });

    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('android'));

    expect(remote.systemStatsSupported()).toBe(true);
    expect(remote.mixerSupported()).toBe(false);
    remote.watchSystemStats(true);
    remote.watchApps(true);
    expect(sockets[0].sentMessages).toEqual(['{"type":"systemStats","enabled":true}']);
  });

  it('asks the PC for system stats only while they are watched, also after reconnecting', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows' } });
    const stats = {
      type: 'systemStats',
      cpuLoad: 12,
      gpuTemperature: 60,
      memoryUsedMb: 4096,
      memoryTotalMb: 16384,
    };

    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));
    expect(sockets[0].sentMessages).toEqual([]);

    remote.watchSystemStats(true);
    expect(sockets[0].sentMessages).toEqual(['{"type":"systemStats","enabled":true}']);
    sockets[0].receive(JSON.stringify(stats));
    expect(remote.systemStats()).toEqual(stats);

    sockets[0].closeFromServer();
    expect(remote.systemStats()).toBeNull();
    vi.advanceTimersByTime(2000);
    sockets[1].open();
    await vi.waitFor(() =>
      expect(sockets[1].sentMessages).toEqual(['{"type":"systemStats","enabled":true}']),
    );

    remote.watchSystemStats(false);
    expect(sockets[1].sentMessages.at(-1)).toBe('{"type":"systemStats","enabled":false}');
    sockets[1].receive(JSON.stringify(stats));
    expect(remote.systemStats()).toBeNull();
  });

  it('loads the album cover once per coverId with the pairing token', async () => {
    const coverRequests: (RequestInit | undefined)[] = [];
    const { remote, sockets } = setupRemoteService({
      storedPairingToken: 'tok',
      fetch: async (input, init) => {
        if (!String(input).endsWith('/media/cover')) {
          return new Response('{}');
        }
        coverRequests.push(init);
        return new Response(new Uint8Array([1, 2, 3]), {
          headers: { 'Content-Type': 'image/jpeg' },
        });
      },
    });
    const media = {
      type: 'media',
      muted: false,
      playing: true,
      position: 10,
      duration: 200,
      canSeek: true,
      coverId: 'abc',
    };

    remote.connect();
    sockets[0].open();
    sockets[0].receive(JSON.stringify(media));
    sockets[0].receive(JSON.stringify({ ...media, position: 11 }));

    await vi.waitFor(() => expect(remote.mediaCover()).toBe('data:image/jpeg;base64,AQID'));
    expect(coverRequests).toHaveLength(1);
    expect(coverRequests[0]?.headers).toEqual({ Authorization: 'Bearer tok' });
    expect(remote.mediaStatus()?.position).toBe(11);

    sockets[0].receive(JSON.stringify({ ...media, coverId: undefined }));
    expect(remote.mediaCover()).toBeNull();
  });

  it('offers the screen only where /health reports it', async () => {
    const { remote, sockets } = setupRemoteService({
      health: { platform: 'windows', screen: true },
    });

    remote.connect();
    sockets[0].open();

    await vi.waitFor(() => expect(remote.screenAvailable()).toBe(true));
  });

  it('watches Voicemeeter only where /health reports it and shows set values at once', async () => {
    const { remote, sockets } = setupRemoteService({
      health: { platform: 'windows', voicemeeter: true },
    });
    const state = {
      type: 'voicemeeter',
      channels: [
        { id: 'Strip[3]', name: 'Voicemeeter VAIO', muted: false, gain: -6 },
        { id: 'Bus[0]', name: 'A1', muted: false, gain: 0 },
      ],
      routes: ['A1', 'B1'],
    };

    remote.watchVoicemeeter(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.voicemeeterAvailable()).toBe(true));
    expect(sockets[0].sentMessages).toEqual(['{"type":"voicemeeter","enabled":true}']);

    sockets[0].receive(JSON.stringify(state));
    expect(remote.voicemeeter()).toEqual(state);

    remote.setVoicemeeterParameter('Strip[3].Mute');
    remote.setVoicemeeterParameter('Bus[0].Gain', -12.5);
    expect(sockets[0].sentMessages.slice(-2)).toEqual([
      '{"type":"voicemeeterParameter","parameter":"Strip[3].Mute"}',
      '{"type":"voicemeeterParameter","parameter":"Bus[0].Gain","value":-12.5}',
    ]);
    expect(remote.voicemeeter()?.channels).toEqual([
      { id: 'Strip[3]', name: 'Voicemeeter VAIO', muted: true, gain: -6 },
      { id: 'Bus[0]', name: 'A1', muted: false, gain: -12.5 },
    ]);

    remote.watchVoicemeeter(false);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"voicemeeter","enabled":false}');
    sockets[0].receive(JSON.stringify(state));
    expect(remote.voicemeeter()).toBeNull();
  });

  it('watches the app volumes on a PC and shows changes at once', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows' } });
    const state = {
      type: 'apps',
      apps: [{ id: '4711', name: 'Spotify', volume: 80, muted: false }],
      outputs: [
        { id: 'speakers', name: 'Lautsprecher', default: true },
        { id: 'headset', name: 'Headset', default: false },
      ],
    };

    remote.watchApps(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() =>
      expect(sockets[0].sentMessages).toEqual(['{"type":"apps","enabled":true}']),
    );

    sockets[0].receive(JSON.stringify(state));
    remote.setApp('4711', { volume: 35 });
    remote.setApp('4711', { muted: true });
    remote.setAudioOutput('headset');

    expect(sockets[0].sentMessages.slice(-3)).toEqual([
      '{"type":"appVolume","id":"4711","volume":35}',
      '{"type":"appVolume","id":"4711","muted":true}',
      '{"type":"audioOutput","id":"headset"}',
    ]);
    expect(remote.apps()?.apps).toEqual([{ id: '4711', name: 'Spotify', volume: 35, muted: true }]);
    expect(remote.apps()?.outputs?.map((output) => output.default)).toEqual([false, true]);

    remote.watchApps(false);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"apps","enabled":false}');
    expect(remote.apps()).toBeNull();
  });

  it('watches OBS only where /health reports it and shows scene and mute changes at once', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows', obs: true } });
    const state = {
      type: 'obs',
      state: 'connected',
      scenes: ['Live', 'Pause'],
      currentScene: 'Live',
      streaming: false,
      recording: true,
      recordPaused: false,
      inputs: [{ name: 'Mic/Aux', muted: false, volume: -6 }],
      sources: [{ id: 7, name: 'Kamera', enabled: true }],
    };

    remote.watchObs(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.obsAvailable()).toBe(true));
    expect(sockets[0].sentMessages).toEqual(['{"type":"obs","enabled":true}']);

    sockets[0].receive(JSON.stringify(state));
    expect(remote.obs()).toEqual(state);
    // Unvollstaendige Meldungen fallen nicht in den Tab, sondern gelten als ungueltige Antwort.
    sockets[0].receive(JSON.stringify({ type: 'obs', state: 'connected' }));
    expect(remote.obs()).toEqual(state);

    remote.setObsSource(7, false);
    remote.setObsScene('Pause');
    remote.toggleObsMute('Mic/Aux');
    remote.setObsVolume('Mic/Aux', -20.5);
    expect(sockets[0].sentMessages.slice(-4)).toEqual([
      '{"type":"obsSource","name":"Live","id":"7","enabled":false}',
      '{"type":"obsScene","name":"Pause"}',
      '{"type":"obsMute","name":"Mic/Aux"}',
      '{"type":"obsVolume","name":"Mic/Aux","value":-20.5}',
    ]);
    expect(remote.obs()?.currentScene).toBe('Pause');
    expect(remote.obs()?.sources).toEqual([{ id: 7, name: 'Kamera', enabled: false }]);
    expect(remote.obs()?.inputs).toEqual([{ name: 'Mic/Aux', muted: true, volume: -20.5 }]);

    remote.watchObs(false);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"obs","enabled":false}');
    sockets[0].receive(JSON.stringify(state));
    expect(remote.obs()).toBeNull();
  });

  it('takes the PC pointer shape while the mouse is over the picture, only known shapes', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows' } });

    remote.watchScreenCursor(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() =>
      expect(sockets[0].sentMessages).toEqual(['{"type":"screenCursor","enabled":true}']),
    );
    remote.watchScreenCursor(true);
    expect(sockets[0].sentMessages).toHaveLength(1);

    sockets[0].receive(JSON.stringify({ type: 'screenCursor', shape: 'text' }));
    expect(remote.screenCursor()).toBe('text');
    sockets[0].receive(JSON.stringify({ type: 'screenCursor', shape: 'url(x.png), auto' }));
    expect(remote.screenCursor()).toBe('text');

    remote.watchScreenCursor(false);
    expect(sockets[0].sentMessages.at(-1)).toBe('{"type":"screenCursor","enabled":false}');
    expect(remote.screenCursor()).toBeNull();
    sockets[0].receive(JSON.stringify({ type: 'screenCursor', shape: 'pointer' }));
    expect(remote.screenCursor()).toBeNull();
  });

  it('does not watch OBS on a PC without it', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows' } });

    remote.watchObs(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));

    expect(remote.obsAvailable()).toBe(false);
    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('does not watch Voicemeeter on a PC without it', async () => {
    const { remote, sockets } = setupRemoteService({ health: { platform: 'windows' } });

    remote.watchVoicemeeter(true);
    remote.connect();
    sockets[0].open();
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));

    expect(remote.voicemeeterAvailable()).toBe(false);
    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('reconnects with increasing capped delays', () => {
    const { remote, sockets } = setupRemoteService();

    remote.connect();
    sockets[0].closeFromServer();

    expect(remote.status()).toBe('disconnected');

    vi.advanceTimersByTime(1999);
    expect(sockets).toHaveLength(1);

    vi.advanceTimersByTime(1);
    expect(sockets).toHaveLength(2);

    sockets[1].closeFromServer();
    vi.advanceTimersByTime(3999);
    expect(sockets).toHaveLength(2);

    vi.advanceTimersByTime(1);
    expect(sockets).toHaveLength(3);

    sockets[2].closeFromServer();
    vi.advanceTimersByTime(6000);
    expect(sockets).toHaveLength(4);

    sockets[3].closeFromServer();
    vi.advanceTimersByTime(8000);
    expect(sockets).toHaveLength(5);

    sockets[4].closeFromServer();
    vi.advanceTimersByTime(10000);
    expect(sockets).toHaveLength(6);

    sockets[5].closeFromServer();
    vi.advanceTimersByTime(10000);
    expect(sockets).toHaveLength(7);
  });

  it('does not auto-reconnect after a manual disconnect', () => {
    const { remote, sockets } = setupRemoteService();

    remote.connect();
    remote.disconnect();
    vi.advanceTimersByTime(20000);

    expect(remote.status()).toBe('disconnected');
    expect(remote.manuallyDisconnected()).toBe(true);
    expect(sockets).toHaveLength(1);
    expect(sockets[0].closed).toBe(true);
  });

  it('closes the active socket after the server confirms self-unpairing', async () => {
    const storage = new MemoryStorage();
    storage.setItem(PAIRING_TOKEN_STORAGE_KEY, 'paired-token');
    vi.useFakeTimers();

    const sockets: MockRemoteSocket[] = [];
    const pairingFetch = async (
      _input: RequestInfo | URL,
      init?: RequestInit,
    ): Promise<Response> =>
      init?.method === 'DELETE'
        ? new Response(null, { status: 204 })
        : new Response(JSON.stringify({ valid: true }), { status: 200 });

    TestBed.configureTestingModule({
      providers: [
        RemoteService,
        { provide: REMOTE_STORAGE, useValue: storage },
        { provide: REMOTE_AUTO_CONNECT, useValue: false },
        { provide: SERVER_LOCATION, useValue: new FakeServerLocation() },
        {
          provide: REMOTE_WEBSOCKET_FACTORY,
          useValue: (url: string) => {
            const socket = new MockRemoteSocket(url);
            sockets.push(socket);
            return socket;
          },
        },
        { provide: PAIRING_FETCH, useValue: pairingFetch },
      ],
    });

    const remote = TestBed.inject(RemoteService);
    remote.connect();
    sockets[0].open();

    expect(await remote.unpair()).toBe(true);
    expect(remote.status()).toBe('disconnected');
    expect(remote.manuallyDisconnected()).toBe(true);
    expect(sockets[0].closed).toBe(true);
    expect(storage.getItem(PAIRING_TOKEN_STORAGE_KEY)).toBeNull();
  });

  it('navigates the page when switching to a different server', () => {
    const { remote, sockets, serverLocation } = setupRemoteService();

    remote.connect();

    expect(remote.saveConfig({ host: '  laptop.local ', port: 5050 })).toBe(true);

    expect(remote.config()).toEqual({ host: 'localhost', port: 5050 });
    expect(serverLocation.assignments).toEqual(['http://laptop.local:5050/']);
    expect(sockets).toHaveLength(1);
    expect(sockets[0].closed).toBe(false);
  });

  it('reconnects in place when the active server address is unchanged', () => {
    const { remote, sockets, serverLocation } = setupRemoteService();

    remote.connect();

    expect(remote.saveConfig({ host: '  localhost ', port: 5050 })).toBe(true);

    expect(serverLocation.assignments).toEqual([]);
    expect(sockets[0].closed).toBe(true);
    expect(sockets[1].url).toBe('ws://localhost:5050/ws');
  });

  it('keeps an open connection when the settings are saved with the same address', () => {
    const { remote, sockets } = setupRemoteService();

    remote.connect();
    sockets[0].open();

    expect(remote.saveConfig({ host: 'localhost', port: 5050 })).toBe(true);

    expect(sockets).toHaveLength(1);
    expect(sockets[0].closed).toBe(false);
  });

  it('persists and rejects mouse sensitivity settings', () => {
    const { remote, storage } = setupRemoteService();

    expect(remote.saveMouseSensitivity(4)).toBe(true);
    expect(remote.mouseSensitivity()).toBe(4);
    expect(storage.getItem(MOUSE_SENSITIVITY_STORAGE_KEY)).toBe('4');

    expect(remote.saveMouseSensitivity(4.25)).toBe(false);
    expect(remote.mouseSensitivity()).toBe(4);
    expect(storage.getItem(MOUSE_SENSITIVITY_STORAGE_KEY)).toBe('4');
  });

  it('persists scroll, haptics and live-typing preferences', () => {
    const { remote, storage } = setupRemoteService();

    expect(remote.scrollSpeed()).toBe(1);
    expect(remote.invertScroll()).toBe(false);
    expect(remote.haptics()).toBe(true);
    expect(remote.pointerAcceleration()).toBe(true);
    expect(remote.liveTyping()).toBe(false);

    expect(remote.saveScrollSettings(2.5, true)).toBe(true);
    remote.saveHaptics(false);
    remote.savePointerAcceleration(false);
    remote.saveLiveTyping(true);

    expect(remote.scrollSpeed()).toBe(2.5);
    expect(remote.invertScroll()).toBe(true);
    expect(storage.getItem(SCROLL_SPEED_STORAGE_KEY)).toBe('2.5');
    expect(storage.getItem(INVERT_SCROLL_STORAGE_KEY)).toBe('true');
    expect(storage.getItem(HAPTICS_STORAGE_KEY)).toBe('false');
    expect(remote.pointerAcceleration()).toBe(false);
    expect(storage.getItem(POINTER_ACCELERATION_STORAGE_KEY)).toBe('false');
    expect(storage.getItem(LIVE_TYPING_STORAGE_KEY)).toBe('true');

    expect(remote.saveScrollSettings(5, false)).toBe(false);
    expect(remote.scrollSpeed()).toBe(2.5);
    expect(remote.invertScroll()).toBe(true);
  });

  it('vibrates for taps and macros but not for movement, scrolling or text', async () => {
    const { remote, sockets, vibrations } = setupRemoteService();

    remote.connect();
    sockets[0].open();

    remote.sendAction({ type: 'key', keys: ['ENTER'] });
    remote.sendAction({ type: 'mouseClick', button: 'left' });
    remote.sendAction({ type: 'mouseMove', deltaX: 1, deltaY: 1 });
    remote.sendAction({ type: 'mouseScroll', delta: 6 });
    remote.sendAction({ type: 'text', text: 'a' });
    await remote.runSteps([{ action: { type: 'key', keys: ['F5'] }, delayMs: 0 }]);
    expect(vibrations).toEqual([10, 10, 10]);

    remote.saveHaptics(false);
    remote.sendAction({ type: 'key', keys: ['ENTER'] });
    expect(vibrations).toHaveLength(3);
  });

  it('records repeatable actions with the pause between them', async () => {
    vi.useFakeTimers();
    try {
      const { remote, sockets } = setupRemoteService();
      remote.connect();
      sockets[0].open();

      remote.sendAction({ type: 'key', keys: ['F5'] });
      expect(remote.recordedSteps()).toBeNull();

      remote.startRecording();
      remote.sendAction({ type: 'hotkey', keys: ['CTRL', 'C'] });
      remote.sendAction({ type: 'mouseMove', deltaX: 3, deltaY: 1 });
      vi.advanceTimersByTime(700);
      await remote.runSteps([{ action: { type: 'text', text: 'hallo' }, delayMs: 0 }]);
      vi.advanceTimersByTime(9000);
      remote.sendAction({ type: 'mouseClick', button: 'left' });

      expect(remote.stopRecording()).toEqual([
        { action: { type: 'hotkey', keys: ['CTRL', 'C'] }, delayMs: 0 },
        { action: { type: 'text', text: 'hallo' }, delayMs: 700 },
        { action: { type: 'mouseClick', button: 'left' }, delayMs: 5000 },
      ]);
      expect(remote.recordedSteps()).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('rejects invalid settings without changing the active config', () => {
    const { remote, sockets, serverLocation } = setupRemoteService();

    expect(remote.saveConfig({ host: 'http://bad-host', port: 5050 })).toBe(false);

    expect(remote.config()).toEqual({ host: 'localhost', port: 5050 });
    expect(serverLocation.assignments).toEqual([]);
    expect(sockets).toHaveLength(0);
  });
});

function setupRemoteService(options: RemoteServiceSetup = {}): RemoteServiceHarness {
  vi.useFakeTimers();

  const sockets: MockRemoteSocket[] = [];
  const storage = options.storage ?? new MemoryStorage();
  const serverLocation = new FakeServerLocation(options.serverUrl);
  const vibrations: number[] = [];

  if (options.storedPairingToken !== undefined) {
    storage.setItem(PAIRING_TOKEN_STORAGE_KEY, options.storedPairingToken);
  }

  TestBed.configureTestingModule({
    providers: [
      RemoteService,
      { provide: REMOTE_STORAGE, useValue: storage },
      { provide: REMOTE_AUTO_CONNECT, useValue: options.autoConnect ?? false },
      { provide: SERVER_LOCATION, useValue: serverLocation },
      {
        provide: REMOTE_WEBSOCKET_FACTORY,
        useValue: (url: string) => {
          const socket = new MockRemoteSocket(url);
          sockets.push(socket);
          return socket;
        },
      },
      {
        provide: PAIRING_FETCH,
        useValue:
          options.fetch ??
          (options.health === undefined
            ? unusedPairingFetch
            : async () => new Response(JSON.stringify(options.health))),
      },
      { provide: REMOTE_VIBRATE, useValue: (durationMs: number) => vibrations.push(durationMs) },
    ],
  });

  return {
    remote: TestBed.inject(RemoteService),
    sockets,
    storage,
    serverLocation,
    vibrations,
  };
}
