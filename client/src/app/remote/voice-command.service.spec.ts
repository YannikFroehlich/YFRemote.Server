import { TestBed } from '@angular/core/testing';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ButtonLayoutService } from './button-layout.service';
import { DOWNLOAD_BRIDGE } from './file-transfer.service';
import { PAIRING_TOKEN_STORAGE_KEY } from './pairing';
import { PAIRING_FETCH } from './pairing.service';
import {
  REMOTE_AUTO_CONNECT,
  REMOTE_STORAGE,
  REMOTE_WEBSOCKET_FACTORY,
  RemoteService,
  RemoteSocket,
} from './remote.service';
import { SERVER_LOCATION, ServerLocation } from './server-config';
import {
  APP_SPEECH_EVENT,
  AppSpeechEvent,
  SPEECH_BRIDGE,
  SPEECH_RECOGNIZER_FACTORY,
  SpeechBridge,
  SpeechRecognitionResultEvent,
  SpeechRecognizer,
} from './speech';
import { TranslationService } from './translation.service';
import { VoiceCommandService } from './voice-command.service';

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

class MockSocket implements RemoteSocket {
  readonly url = 'ws://localhost:5050/ws';
  readonly sentMessages: string[] = [];
  readyState = 1;
  onopen: ((event: Event) => void) | null = null;
  onmessage: ((event: MessageEvent<string>) => void) | null = null;
  onerror: ((event: Event) => void) | null = null;
  onclose: ((event: CloseEvent) => void) | null = null;

  open(): void {
    this.readyState = 1;
    this.onopen?.(new Event('open'));
  }

  send(data: string): void {
    this.sentMessages.push(data);
  }

  close(): void {
    this.readyState = 3;
  }
}

class MockSpeechRecognizer implements SpeechRecognizer {
  lang = '';
  continuous = false;
  interimResults = false;
  onresult: ((event: SpeechRecognitionResultEvent) => void) | null = null;
  onerror: ((event: { readonly error: string }) => void) | null = null;
  onend: (() => void) | null = null;

  startCount = 0;
  stopped = false;
  throwOnStart = false;

  start(): void {
    if (this.throwOnStart) {
      throw new Error('busy');
    }
    this.startCount += 1;
    this.stopped = false;
  }

  stop(): void {
    this.stopped = true;
  }

  emitResult(transcript: string, isFinal?: boolean): void {
    this.onresult?.({
      results: {
        length: 1,
        0: { isFinal, 0: { transcript } },
      },
    });
  }

  emitError(error: string): void {
    this.onerror?.({ error });
  }

  emitEnd(): void {
    this.onend?.();
  }
}

function createLocation(url = 'http://localhost:5050/'): ServerLocation {
  const parsed = new URL(url);
  return {
    protocol: parsed.protocol,
    hostname: parsed.hostname,
    port: parsed.port,
    origin: parsed.origin,
    pathname: parsed.pathname,
    search: parsed.search,
    hash: parsed.hash,
    assign: () => undefined,
  };
}

interface SetupOptions {
  readonly recognizer?: MockSpeechRecognizer | null;
  readonly speechBridge?: SpeechBridge;
  readonly inAndroidApp?: boolean;
  readonly pageUrl?: string;
  readonly launchApps?: readonly string[];
  readonly connected?: boolean;
}

async function setup(options: SetupOptions = {}) {
  const storage = new MemoryStorage();
  storage.setItem(PAIRING_TOKEN_STORAGE_KEY, 'test-token');
  const socket = new MockSocket();
  const launchApps = options.launchApps ?? ['Spotify', 'Google Chrome'];

  const fetchMock = async (input: string | URL | Request): Promise<Response> => {
    const url = String(input);
    if (url.endsWith('/health')) {
      return new Response(JSON.stringify({ platform: 'windows' }), { status: 200 });
    }
    if (url.endsWith('/launch/apps')) {
      return new Response(JSON.stringify({ apps: launchApps }), { status: 200 });
    }
    return new Response(JSON.stringify({ valid: true }), { status: 200 });
  };

  TestBed.configureTestingModule({
    providers: [
      { provide: REMOTE_STORAGE, useValue: storage },
      { provide: SERVER_LOCATION, useValue: createLocation(options.pageUrl) },
      { provide: REMOTE_AUTO_CONNECT, useValue: false },
      { provide: REMOTE_WEBSOCKET_FACTORY, useValue: () => socket },
      { provide: PAIRING_FETCH, useValue: fetchMock },
      {
        provide: DOWNLOAD_BRIDGE,
        useValue: options.inAndroidApp ? { download: () => true } : null,
      },
      options.speechBridge
        ? { provide: SPEECH_BRIDGE, useValue: options.speechBridge }
        : {
            provide: SPEECH_RECOGNIZER_FACTORY,
            useValue: () => options.recognizer ?? null,
          },
    ],
  });

  const remote = TestBed.inject(RemoteService);
  const layout = TestBed.inject(ButtonLayoutService);
  const i18n = TestBed.inject(TranslationService);
  const service = TestBed.inject(VoiceCommandService);

  if (options.connected !== false) {
    remote.connect();
    socket.open();
    // /health aufloesen lassen, damit serverPlatform bekannt ist.
    await vi.waitFor(() => expect(remote.serverPlatform()).toBe('windows'));
  }

  return { service, remote, layout, i18n, socket };
}

describe('VoiceCommandService', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    vi.useRealTimers();
    TestBed.resetTestingModule();
  });

  it('reports unsupported when no recognizer exists on a trustworthy origin', async () => {
    const { service } = await setup({ recognizer: null, pageUrl: 'http://localhost:5050/' });
    expect(service.supported).toBe(false);
  });

  it('shows an HTTPS hint on plain-HTTP LAN origins without Android speech bridge', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service } = await setup({
      recognizer,
      pageUrl: 'http://192.168.178.42:5050/',
    });

    expect(service.supported).toBe(true);
    service.start();

    expect(recognizer.startCount).toBe(0);
    expect(service.state()).toEqual({ kind: 'error', errorKey: 'voice.error.insecureOrigin' });
  });

  it('shows an app-update hint inside an older Android app without speech bridge', async () => {
    const { service } = await setup({
      recognizer: null,
      inAndroidApp: true,
      pageUrl: 'http://192.168.178.42:5050/',
    });

    service.start();
    expect(service.state()).toEqual({ kind: 'error', errorKey: 'voice.error.appUpdate' });
  });

  it('executes built-in commands immediately on final result without double firing on end', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, socket } = await setup({ recognizer });

    service.start();
    expect(service.listening()).toBe(true);
    expect(recognizer.lang).toBe('de-DE');

    recognizer.emitResult('Laut', false);
    expect(service.state()).toEqual({ kind: 'listening', transcript: 'Laut' });
    expect(socket.sentMessages).toEqual([]);

    recognizer.emitResult('Lauter', true);
    recognizer.emitEnd();

    await vi.waitFor(() =>
      expect(socket.sentMessages.map((msg) => JSON.parse(msg))).toEqual([
        { type: 'key', keys: ['VOLUME_UP'] },
      ]),
    );
    expect(service.state()).toEqual({
      kind: 'matched',
      label: 'Lauter',
      transcript: 'Lauter',
    });
  });

  it('launches an installed app via GET /launch/apps on "Öffne Spotify"', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, socket } = await setup({
      recognizer,
      launchApps: ['Spotify', 'Discord'],
    });

    service.start();
    recognizer.emitResult('Öffne Spotify', true);

    await vi.waitFor(() =>
      expect(socket.sentMessages.map((msg) => JSON.parse(msg))).toEqual([
        { type: 'launch', name: 'Spotify' },
      ]),
    );
    expect(service.state()).toEqual({
      kind: 'matched',
      label: 'Spotify öffnen',
      transcript: 'Öffne Spotify',
    });
  });

  it('executes custom macros on "Makro Filmabend"', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, layout, socket } = await setup({ recognizer });

    layout.addCustomButton({
      label: 'Filmabend',
      icon: 'star',
      steps: [{ action: { type: 'key', keys: ['F11'] }, delayMs: 0 }],
    });

    service.start();
    recognizer.emitResult('Makro Filmabend');
    recognizer.emitEnd();

    await vi.waitFor(() =>
      expect(socket.sentMessages.map((msg) => JSON.parse(msg))).toEqual([
        { type: 'key', keys: ['F11'] },
      ]),
    );
    expect(service.state()).toEqual({
      kind: 'matched',
      label: 'Filmabend',
      transcript: 'Makro Filmabend',
    });
  });

  it('does nothing for unknown speech and reports unmatched status', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, socket } = await setup({ recognizer });

    service.start();
    recognizer.emitResult('Hallo Welt', true);

    await vi.waitFor(() =>
      expect(service.state()).toEqual({
        kind: 'unmatched',
        transcript: 'Hallo Welt',
      }),
    );
    expect(socket.sentMessages).toEqual([]);
  });

  it('cancels without executing when stopped mid-utterance', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, socket } = await setup({ recognizer });

    service.start();
    recognizer.emitResult('Lauter', false);
    service.stop();
    recognizer.emitEnd();

    expect(recognizer.stopped).toBe(true);
    expect(socket.sentMessages).toEqual([]);
    expect(service.state()).toBeNull();
  });

  it('asks for confirmation before irreversible power commands', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, socket } = await setup({ recognizer });
    const confirmSpy = vi.spyOn(globalThis, 'confirm').mockReturnValueOnce(false);

    service.start();
    recognizer.emitResult('Herunterfahren', true);

    await vi.waitFor(() => expect(confirmSpy).toHaveBeenCalledOnce());
    expect(socket.sentMessages).toEqual([]);
    expect(service.state()).toBeNull();

    confirmSpy.mockReturnValueOnce(true);
    service.start();
    recognizer.emitResult('Herunterfahren', true);

    await vi.waitFor(() =>
      expect(socket.sentMessages.map((msg) => JSON.parse(msg))).toEqual([{ type: 'shutdown' }]),
    );
  });

  it('works through the Android app speech bridge over plain HTTP', async () => {
    const started: string[] = [];
    let stopped = false;
    const bridge: SpeechBridge = {
      start: (lang) => started.push(lang),
      stop: () => {
        stopped = true;
      },
    };
    const { service, socket } = await setup({
      speechBridge: bridge,
      pageUrl: 'http://192.168.178.42:5050/',
    });

    service.start();
    expect(started).toEqual(['de-DE']);

    globalThis.dispatchEvent(
      new CustomEvent<AppSpeechEvent>(APP_SPEECH_EVENT, {
        detail: { type: 'result', text: 'Sperren' },
      }),
    );
    globalThis.dispatchEvent(
      new CustomEvent<AppSpeechEvent>(APP_SPEECH_EVENT, { detail: { type: 'end' } }),
    );

    await vi.waitFor(() =>
      expect(socket.sentMessages.map((msg) => JSON.parse(msg))).toEqual([{ type: 'lock' }]),
    );
    expect(service.state()).toEqual({
      kind: 'matched',
      label: 'Sperren',
      transcript: 'Sperren',
    });
    expect(stopped).toBe(false);
  });

  it('uses en-US when the UI language is switched to English', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { service, i18n } = await setup({ recognizer });
    i18n.setLanguage('en');

    service.start();
    expect(recognizer.lang).toBe('en-US');
  });

  it('auto-clears transient status after timeout', async () => {
    vi.useFakeTimers();
    const recognizer = new MockSpeechRecognizer();
    const { service } = await setup({ recognizer });

    service.start();
    recognizer.emitError('not-allowed');
    expect(service.state()).toEqual({ kind: 'error', errorKey: 'voice.error.notAllowed' });

    vi.advanceTimersByTime(4500);
    expect(service.state()).toBeNull();
  });
});
