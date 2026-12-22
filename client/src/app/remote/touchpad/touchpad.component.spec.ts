import { TestBed } from '@angular/core/testing';
import {
  CLIPBOARD_FETCH,
  DEVICE_CLIPBOARD_IMAGE_WRITER,
  DEVICE_CLIPBOARD_WRITER,
  DeviceClipboardWriter,
} from '../clipboard.service';
import { PAIRING_TOKEN_STORAGE_KEY } from '../pairing';
import { PAIRING_FETCH } from '../pairing.service';
import { ServerPlatform } from '../remote.models';
import {
  REMOTE_AUTO_CONNECT,
  REMOTE_STORAGE,
  REMOTE_WEBSOCKET_FACTORY,
  RemoteService,
  RemoteSocket,
} from '../remote.service';
import {
  INVERT_SCROLL_STORAGE_KEY,
  LIVE_TYPING_STORAGE_KEY,
  MOUSE_SENSITIVITY_STORAGE_KEY,
  POINTER_ACCELERATION_STORAGE_KEY,
  SCROLL_SPEED_STORAGE_KEY,
  SERVER_LOCATION,
  ServerLocation,
} from '../server-config';
import { DOWNLOAD_BRIDGE, FILE_SAVER } from '../file-transfer.service';
import {
  APP_SPEECH_EVENT,
  AppSpeechEvent,
  SPEECH_BRIDGE,
  SPEECH_RECOGNIZER_FACTORY,
  SpeechBridge,
  SpeechRecognitionResultEvent,
  SpeechRecognizer,
  TouchpadComponent,
} from './touchpad.component';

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

  send(data: string): void {
    this.sentMessages.push(data);
  }

  close(): void {
    this.closed = true;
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

  start(): void {
    this.startCount++;
  }

  stop(): void {
    this.stopped = true;
  }

  result(transcript: string): void {
    this.onresult?.({ results: { length: 1, 0: { 0: { transcript } } } });
  }

  error(error: string): void {
    this.onerror?.({ error });
  }

  end(): void {
    this.onend?.();
  }
}

interface TouchpadHarness {
  readonly fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>;
  readonly surface: HTMLElement;
  readonly sockets: MockRemoteSocket[];
  readonly flushRaf: () => void;
}

describe('TouchpadComponent', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    vi.unstubAllGlobals();
    vi.useRealTimers();
  });

  it('batches one-finger movement per animation frame and applies sensitivity', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad({ sensitivity: 2 });

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 102, clientY: 101 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 105, clientY: 99 });

    expect(sockets[0].sentMessages).toEqual([]);

    flushRaf();

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseMove","deltaX":10,"deltaY":-2}']);
  });

  it('turns a short tap into left click but does not click after a drag', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();
    useFakeTapTimers();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 10, clientY: 10 });

    // Der Klick wartet das Tippen-Halten-Ziehen-Fenster ab.
    expect(sockets[0].sentMessages).toEqual([]);
    vi.advanceTimersByTime(180);
    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseClick","button":"left"}']);

    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 20, clientY: 20 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 45, clientY: 20 });
    flushRaf();
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 45, clientY: 20 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseClick","button":"left"}',
      '{"type":"mouseMove","deltaX":25,"deltaY":0}',
    ]);
  });

  it('uses two fingers for scroll instead of pointer movement', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 140, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 100, clientY: 90 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 140, clientY: 90 });
    flushRaf();

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseScroll","delta":-60}']);
  });

  it('scrolls horizontally so the content follows the fingers', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 100, clientY: 140 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 90, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 90, clientY: 140 });
    flushRaf();

    // Finger nach links -> Inhalt nach links -> nach rechts scrollen (positives deltaX, wie das
    // horizontale Mausrad unter Windows).
    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseScroll","deltaX":60}']);
  });

  it('applies the stored scroll speed and inverted direction', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad({
      stored: { [SCROLL_SPEED_STORAGE_KEY]: '2', [INVERT_SCROLL_STORAGE_KEY]: 'true' },
    });

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 140, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 100, clientY: 90 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 140, clientY: 90 });
    flushRaf();

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseScroll","delta":120}']);
  });

  it('turns a short two-finger tap into right click without scrolling the jitter', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 140, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 101, clientY: 102 });
    flushRaf();
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 101, clientY: 102 });
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 140, clientY: 100 });

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseClick","button":"right"}']);
  });

  it('does not right click after a two-finger scroll', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 140, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 100, clientY: 90 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 140, clientY: 90 });
    flushRaf();
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 100, clientY: 90 });
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 140, clientY: 90 });

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseScroll","delta":-60}']);
  });

  it('does not right click when the second finger joins after the first one moved', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 120, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 170, clientY: 100 });
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 170, clientY: 100 });
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 120, clientY: 100 });
    flushRaf();

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseMove","deltaX":20,"deltaY":0}']);
  });

  it('turns a short three-finger tap into middle click', async () => {
    const { surface, sockets } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 140, clientY: 100 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 3, clientX: 180, clientY: 100 });
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 140, clientY: 100 });
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 100, clientY: 100 });
    dispatchPointer(surface, 'pointerup', { pointerId: 3, clientX: 180, clientY: 100 });

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseClick","button":"middle"}']);
  });

  it('accelerates fast finger movement but keeps slow movement 1:1', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', {
      pointerId: 1,
      clientX: 0,
      clientY: 0,
      timeStamp: 1000,
    });
    dispatchPointer(surface, 'pointermove', {
      pointerId: 1,
      clientX: 20,
      clientY: 0,
      timeStamp: 1100,
    });
    flushRaf();
    dispatchPointer(surface, 'pointermove', {
      pointerId: 1,
      clientX: 60,
      clientY: 0,
      timeStamp: 1120,
    });
    flushRaf();

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseMove","deltaX":20,"deltaY":0}',
      '{"type":"mouseMove","deltaX":120,"deltaY":0}',
    ]);
  });

  it('keeps fast movement 1:1 when pointer acceleration is switched off', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad({
      stored: { [POINTER_ACCELERATION_STORAGE_KEY]: 'false' },
    });

    dispatchPointer(surface, 'pointerdown', {
      pointerId: 1,
      clientX: 0,
      clientY: 0,
      timeStamp: 1000,
    });
    dispatchPointer(surface, 'pointermove', {
      pointerId: 1,
      clientX: 40,
      clientY: 0,
      timeStamp: 1020,
    });
    flushRaf();

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseMove","deltaX":40,"deltaY":0}']);
  });

  it('drags with the left button held after tap, then touch and move', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();
    useFakeTapTimers();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 30, clientY: 10 });
    flushRaf();
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 30, clientY: 10 });
    vi.advanceTimersByTime(1000);

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"left"}',
      '{"type":"mouseMove","deltaX":20,"deltaY":0}',
      '{"type":"mouseUp","button":"left"}',
    ]);
  });

  it('turns two quick taps into a double click', async () => {
    const { surface, sockets } = await setupTouchpad();
    useFakeTapTimers();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 11, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 11, clientY: 10 });
    vi.advanceTimersByTime(1000);

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"left"}',
      '{"type":"mouseUp","button":"left"}',
      '{"type":"mouseClick","button":"left"}',
    ]);
  });

  it('releases a tap-drag when a second finger joins', async () => {
    const { surface, sockets } = await setupTouchpad();
    useFakeTapTimers();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 1, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointerdown', { pointerId: 3, clientX: 50, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 3, clientX: 50, clientY: 10 });
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 10, clientY: 10 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"left"}',
      '{"type":"mouseUp","button":"left"}',
    ]);
  });

  it('clears pending movement on pointercancel', async () => {
    const { surface, sockets, flushRaf } = await setupTouchpad();

    dispatchPointer(surface, 'pointerdown', { pointerId: 1, clientX: 0, clientY: 0 });
    dispatchPointer(surface, 'pointermove', { pointerId: 1, clientX: 40, clientY: 0 });
    dispatchPointer(surface, 'pointercancel', { pointerId: 1, clientX: 40, clientY: 0 });
    flushRaf();

    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('holds and releases the right-click button like a real mouse button', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const rightClickButton = mouseButton(fixture, 'Rechtsklick');

    dispatchPointer(rightClickButton, 'pointerdown', { pointerId: 5, clientX: 0, clientY: 0 });

    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseDown","button":"right"}']);

    dispatchPointer(rightClickButton, 'pointerup', { pointerId: 5, clientX: 0, clientY: 0 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"right"}',
      '{"type":"mouseUp","button":"right"}',
    ]);
  });

  it('holds and releases the middle-click button like a real mouse button', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const middleClickButton = mouseButton(fixture, 'Mittelklick');

    dispatchPointer(middleClickButton, 'pointerdown', { pointerId: 7, clientX: 0, clientY: 0 });
    dispatchPointer(middleClickButton, 'pointerup', { pointerId: 7, clientX: 0, clientY: 0 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"middle"}',
      '{"type":"mouseUp","button":"middle"}',
    ]);
  });

  it('keeps the left button held while dragging on the touchpad surface, then releases it', async () => {
    const { fixture, surface, sockets, flushRaf } = await setupTouchpad();
    const leftClickButton = mouseButton(fixture, 'Linksklick');

    dispatchPointer(leftClickButton, 'pointerdown', { pointerId: 1, clientX: 0, clientY: 0 });
    expect(sockets[0].sentMessages).toEqual(['{"type":"mouseDown","button":"left"}']);

    dispatchPointer(surface, 'pointerdown', { pointerId: 2, clientX: 10, clientY: 10 });
    dispatchPointer(surface, 'pointermove', { pointerId: 2, clientX: 30, clientY: 10 });
    flushRaf();
    dispatchPointer(surface, 'pointerup', { pointerId: 2, clientX: 30, clientY: 10 });

    dispatchPointer(leftClickButton, 'pointerup', { pointerId: 1, clientX: 0, clientY: 0 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"left"}',
      '{"type":"mouseMove","deltaX":20,"deltaY":0}',
      '{"type":"mouseUp","button":"left"}',
    ]);
  });

  it('releases a held button on pointercancel so it never stays stuck down', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const leftClickButton = mouseButton(fixture, 'Linksklick');

    dispatchPointer(leftClickButton, 'pointerdown', { pointerId: 1, clientX: 0, clientY: 0 });
    dispatchPointer(leftClickButton, 'pointercancel', { pointerId: 1, clientX: 0, clientY: 0 });

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"left"}',
      '{"type":"mouseUp","button":"left"}',
    ]);
  });

  it('releases any held button when the component is destroyed', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const leftClickButton = mouseButton(fixture, 'Linksklick');

    dispatchPointer(leftClickButton, 'pointerdown', { pointerId: 1, clientX: 0, clientY: 0 });
    fixture.destroy();

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"mouseDown","button":"left"}',
      '{"type":"mouseUp","button":"left"}',
    ]);
  });

  it('sends typed text and clears the input', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const root = fixture.nativeElement as HTMLElement;
    const textInput = root.querySelector<HTMLInputElement>('.touchpad-text__input');
    const form = root.querySelector<HTMLFormElement>('.touchpad-text');

    expect(textInput).not.toBeNull();
    expect(form).not.toBeNull();

    textInput!.value = 'Hallo Welt!';
    form!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(sockets[0].sentMessages).toEqual(['{"type":"text","text":"Hallo Welt!"}']);
    expect(textInput!.value).toBe('');
  });

  it('splits text over the server limit without cutting an emoji', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const { textInput, form } = textControls(fixture);
    const text = `${'a'.repeat(499)}\u{1F642}${'b'.repeat(600)}`;

    textInput.value = text;
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    const parts = sockets[0].sentMessages.map((message) => JSON.parse(message).text as string);
    expect(parts.map((part) => part.length)).toEqual([499, 500, 102]);
    expect(parts.join('')).toBe(text);
    expect(textInput.value).toBe('');
  });

  it('keeps the text in the field when the connection is gone', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const { textInput, form } = textControls(fixture);

    sockets[0].readyState = 3;
    textInput.value = 'Hallo Welt!';
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(textInput.value).toBe('Hallo Welt!');
  });

  it('sends live typing as a diff, including autocorrect rewrites', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const { textInput, liveSwitch, form } = textControls(fixture);

    liveSwitch.click();
    fixture.detectChanges();

    typeInto(textInput, 'Halo');
    typeInto(textInput, 'Hallo');
    typeInto(textInput, 'Hallo \u{1F642}');
    typeInto(textInput, 'Hallo');
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(sockets[0].sentMessages).toEqual([
      '{"type":"text","text":"Halo"}',
      '{"type":"key","keys":["BACKSPACE"]}',
      '{"type":"text","text":"lo"}',
      JSON.stringify({ type: 'text', text: ' \u{1F642}' }),
      '{"type":"key","keys":["BACKSPACE"]}',
      '{"type":"key","keys":["BACKSPACE"]}',
      '{"type":"key","keys":["ENTER"]}',
    ]);
    expect(textInput.value).toBe('');
  });

  it('restores the stored live-typing switch', async () => {
    const { fixture, sockets } = await setupTouchpad({
      stored: { [LIVE_TYPING_STORAGE_KEY]: 'true' },
    });
    const { textInput, liveSwitch } = textControls(fixture);

    expect(liveSwitch.getAttribute('aria-checked')).toBe('true');
    typeInto(textInput, 'x');
    expect(sockets[0].sentMessages).toEqual(['{"type":"text","text":"x"}']);
  });

  it('sends backspace for an empty live field and nothing when live typing is off', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const { textInput, liveSwitch } = textControls(fixture);

    textInput.dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace', cancelable: true }));
    typeInto(textInput, 'abc');

    liveSwitch.click();
    fixture.detectChanges();
    textInput.dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace', cancelable: true }));

    expect(sockets[0].sentMessages).toEqual(['{"type":"key","keys":["BACKSPACE"]}']);
  });

  it('does not send anything when submitting an empty text field', async () => {
    const { fixture, sockets } = await setupTouchpad();
    const root = fixture.nativeElement as HTMLElement;
    const form = root.querySelector<HTMLFormElement>('.touchpad-text');

    form!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('hides the dictation button when the browser has no speech recognition', async () => {
    const { fixture } = await setupTouchpad();

    expect(micButton(fixture)).toBeNull();
  });

  it('starts and stops recognition when the dictation button is toggled', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });
    const button = micButton(fixture)!;

    button.click();
    fixture.detectChanges();
    expect(recognizer.startCount).toBe(1);
    expect(button.getAttribute('aria-checked')).toBe('true');

    button.click();
    fixture.detectChanges();
    expect(recognizer.stopped).toBe(true);
    expect(button.getAttribute('aria-checked')).toBe('false');
  });

  it('explains that dictation needs HTTPS instead of starting it on a plain-HTTP LAN address', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({
      dictationRecognizer: recognizer,
      pageUrl: 'http://192.168.178.41:5050/',
    });
    const button = micButton(fixture)!;

    button.click();
    fixture.detectChanges();

    expect(recognizer.startCount).toBe(0);
    expect(button.getAttribute('aria-checked')).toBe('false');
    expect(fixture.nativeElement.textContent).toContain('Diktieren geht nur über HTTPS');
  });

  it('keeps the dictation button on plain HTTP even without speech recognition, to show the HTTPS hint', async () => {
    const { fixture } = await setupTouchpad({ pageUrl: 'http://192.168.178.41:5050/' });

    micButton(fixture)!.click();
    fixture.detectChanges();

    expect(fixture.nativeElement.textContent).toContain('Diktieren geht nur über HTTPS');
  });

  it('dictates through the Android app bridge on a plain-HTTP LAN address', async () => {
    const started: string[] = [];
    let stopped = false;
    const bridge: SpeechBridge = {
      start: (lang) => started.push(lang),
      stop: () => (stopped = true),
    };
    const appEvent = (detail: AppSpeechEvent) =>
      globalThis.dispatchEvent(new CustomEvent(APP_SPEECH_EVENT, { detail }));
    const { fixture } = await setupTouchpad({
      speechBridge: bridge,
      pageUrl: 'http://192.168.178.41:5050/',
    });
    const { textInput } = textControls(fixture);

    micButton(fixture)!.click();
    expect(started).toEqual(['de-DE']);

    appEvent({ type: 'result', text: 'erster satz' });
    appEvent({ type: 'end' });
    appEvent({ type: 'result', text: 'zweiter satz' });
    expect(started).toEqual(['de-DE', 'de-DE']);
    expect(textInput.value).toBe('erster satz zweiter satz');

    micButton(fixture)!.click();
    appEvent({ type: 'result', text: 'nach dem stopp' });
    expect(stopped).toBe(true);
    expect(textInput.value).toBe('erster satz zweiter satz');
  });

  it('asks for a newer app instead of HTTPS in an app without the speech bridge', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({
      dictationRecognizer: recognizer,
      pageUrl: 'http://192.168.178.41:5050/',
      inAndroidApp: true,
    });

    micButton(fixture)!.click();
    fixture.detectChanges();

    expect(recognizer.startCount).toBe(0);
    expect(fixture.nativeElement.textContent).toContain('neuere YFRemote-App');
  });

  it('sends dictated text immediately when live typing is on', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture, sockets } = await setupTouchpad({ dictationRecognizer: recognizer });
    const { liveSwitch } = textControls(fixture);

    liveSwitch.click();
    micButton(fixture)!.click();
    recognizer.result('hallo welt');

    expect(sockets[0].sentMessages).toEqual(['{"type":"text","text":"hallo welt"}']);
  });

  it('only fills the field, without sending, when live typing is off', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture, sockets } = await setupTouchpad({ dictationRecognizer: recognizer });
    const { textInput } = textControls(fixture);

    micButton(fixture)!.click();
    recognizer.result('hallo welt');

    expect(textInput.value).toBe('hallo welt');
    expect(sockets[0].sentMessages).toEqual([]);
  });

  it('appends the next utterance instead of overwriting when still dictating', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });
    const { textInput } = textControls(fixture);

    micButton(fixture)!.click();
    recognizer.result('erster satz');
    recognizer.end();
    expect(recognizer.startCount).toBe(2);

    recognizer.result('zweiter satz');
    expect(textInput.value).toBe('erster satz zweiter satz');
  });

  it('does not restart recognition after the dictation button stopped it', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });

    micButton(fixture)!.click();
    expect(recognizer.startCount).toBe(1);

    micButton(fixture)!.click();
    recognizer.end();

    expect(recognizer.startCount).toBe(1);
  });

  it('shows an error and stops dictating when recognition fails', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });
    const button = micButton(fixture)!;

    button.click();
    recognizer.error('not-allowed');
    fixture.detectChanges();

    expect(button.getAttribute('aria-checked')).toBe('false');
    expect(dictationErrorMessage(fixture)).toBe('Mikrofonzugriff wurde verweigert.');
  });

  it('stops a running dictation when the text is submitted', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });
    const { form } = textControls(fixture);

    micButton(fixture)!.click();
    form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

    expect(recognizer.stopped).toBe(true);
  });

  it('stops a running dictation when live typing is toggled', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });
    const { liveSwitch } = textControls(fixture);

    micButton(fixture)!.click();
    liveSwitch.click();

    expect(recognizer.stopped).toBe(true);
  });

  it('stops a running dictation when the component is destroyed', async () => {
    const recognizer = new MockSpeechRecognizer();
    const { fixture } = await setupTouchpad({ dictationRecognizer: recognizer });

    micButton(fixture)!.click();
    fixture.destroy();

    expect(recognizer.stopped).toBe(true);
  });

  it('opens the paste field directly while the server platform is unknown', async () => {
    const { fixture } = await setupTouchpad();
    const root = fixture.nativeElement as HTMLElement;

    root.querySelector<HTMLButtonElement>('button[aria-label="Zwischenablage senden"]')!.click();
    fixture.detectChanges();

    expect(root.querySelector('.clipboard-menu')).toBeNull();
    expect(root.querySelector('.clipboard-paste-target')).not.toBeNull();
  });

  it('asks for the direction on Windows and sends via the paste field', async () => {
    const { fixture } = await setupTouchpad({ serverPlatform: 'windows' });
    const root = fixture.nativeElement as HTMLElement;
    const clipboardButton = root.querySelector<HTMLButtonElement>(
      'button[aria-label="Zwischenablage"]',
    )!;

    clipboardButton.click();
    fixture.detectChanges();

    expect(clipboardButton.getAttribute('aria-expanded')).toBe('true');
    expect(root.querySelector('.clipboard-paste-target')).toBeNull();

    menuOption(fixture, 'An PC senden').click();
    fixture.detectChanges();

    expect(root.querySelector('.clipboard-menu')).toBeNull();
    expect(root.querySelector('.clipboard-paste-target')).not.toBeNull();
  });

  it('offers both directions with device wording on Android', async () => {
    const { fixture } = await setupTouchpad({ serverPlatform: 'android' });
    const root = fixture.nativeElement as HTMLElement;

    root.querySelector<HTMLButtonElement>('button[aria-label="Zwischenablage"]')!.click();
    fixture.detectChanges();

    expect(menuOption(fixture, 'An Gerät senden')).toBeTruthy();
    expect(menuOption(fixture, 'Vom Gerät holen')).toBeTruthy();
  });

  it('shows the PC clipboard text and copies it to the device clipboard', async () => {
    const writes: string[] = [];
    const { fixture } = await setupTouchpad({
      serverPlatform: 'windows',
      pcClipboardResponse: { success: true, text: 'Hallo vom PC' },
      deviceClipboardWriter: async (text) => {
        writes.push(text);
      },
    });

    await fetchPcClipboard(fixture);

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector<HTMLTextAreaElement>('.pc-clipboard__text')!.value).toBe(
      'Hallo vom PC',
    );
    expect(root.querySelector('.pc-clipboard__hint')).toBeNull();

    root.querySelector<HTMLButtonElement>('.pc-clipboard .primary-button')!.click();
    await settle(fixture);

    expect(writes).toEqual(['Hallo vom PC']);
    expect(root.querySelector('.pc-clipboard')).toBeNull();
    expect(root.querySelector('.settings-message')!.textContent!.trim()).toBe(
      'In die Zwischenablage kopiert.',
    );
    expect(root.querySelector('.settings-message--success')).not.toBeNull();
  });

  it('keeps the PC clipboard texts as a history to open or send again', async () => {
    const { fixture, sockets } = await setupTouchpad({
      serverPlatform: 'windows',
      pcClipboardResponse: { success: true, text: 'Hallo vom PC' },
    });
    const root = fixture.nativeElement as HTMLElement;
    await fetchPcClipboard(fixture);
    root.querySelector<HTMLButtonElement>('.pc-clipboard .secondary-button')!.click();
    sockets[0].onmessage?.(
      new MessageEvent('message', { data: '{"type":"clipboard","text":"gepusht"}' }),
    );
    fixture.detectChanges();

    root.querySelector<HTMLButtonElement>('button[aria-label="Zwischenablage"]')!.click();
    fixture.detectChanges();
    menuOption(fixture, 'Verlauf (2)').click();
    fixture.detectChanges();
    const entries = () =>
      Array.from(root.querySelectorAll<HTMLButtonElement>('.clipboard-history__text'));
    expect(entries().map((entry) => entry.textContent?.trim())).toEqual([
      'gepusht',
      'Hallo vom PC',
    ]);

    entries()[1].click();
    fixture.detectChanges();
    expect(root.querySelector<HTMLTextAreaElement>('.pc-clipboard__text')!.value).toBe(
      'Hallo vom PC',
    );
  });

  it('offers only manual copying where the device clipboard is not writable', async () => {
    const { fixture } = await setupTouchpad({
      serverPlatform: 'windows',
      pcClipboardResponse: { success: true, text: 'Hallo vom PC' },
      deviceClipboardWriter: null,
    });

    await fetchPcClipboard(fixture);

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.pc-clipboard__hint')).not.toBeNull();
    expect(root.querySelector('.pc-clipboard .primary-button')).toBeNull();
  });

  it('tells the user when the PC clipboard holds no text', async () => {
    const { fixture } = await setupTouchpad({
      serverPlatform: 'windows',
      pcClipboardResponse: { success: true, text: null },
    });

    await fetchPcClipboard(fixture);

    const root = fixture.nativeElement as HTMLElement;
    expect(root.querySelector('.pc-clipboard')).toBeNull();
    expect(root.querySelector('.settings-message')!.textContent!.trim()).toBe(
      'Die Zwischenablage am PC enthält weder Text noch Bild.',
    );
    expect(root.querySelector('.settings-message--success')).toBeNull();
  });

  describe('with an image in the PC clipboard', () => {
    const png = new Uint8Array([0x89, 0x50, 0x4e, 0x47]);
    const createObjectURL = URL.createObjectURL;
    const revokeObjectURL = URL.revokeObjectURL;
    let revoked: string[];

    beforeEach(() => {
      revoked = [];
      // jsdom kennt keine Object-URLs.
      URL.createObjectURL = () => 'blob:pc-clipboard';
      URL.revokeObjectURL = (url: string) => void revoked.push(url);
    });

    afterEach(() => {
      URL.createObjectURL = createObjectURL;
      URL.revokeObjectURL = revokeObjectURL;
    });

    it('shows it when there is no text and saves it as PNG', async () => {
      const saved: { blob: Blob; fileName: string }[] = [];
      const { fixture } = await setupTouchpad({
        serverPlatform: 'windows',
        pcClipboardResponse: { success: true, text: null },
        pcClipboardImage: png,
        fileSaver: async (blob, fileName) => saved.push({ blob, fileName }) > 0,
      });

      await fetchPcClipboard(fixture);

      const root = fixture.nativeElement as HTMLElement;
      expect(root.querySelector<HTMLImageElement>('.pc-clipboard__image')!.src).toBe(
        'blob:pc-clipboard',
      );
      // Kopieren nur, wo das Geraet Bilder in die Zwischenablage schreiben kann.
      expect(root.querySelector('.pc-clipboard .primary-button')).toBeNull();

      Array.from(root.querySelectorAll<HTMLButtonElement>('.pc-clipboard button'))
        .find((button) => button.textContent?.trim() === 'Speichern')!
        .click();
      await settle(fixture);

      expect(saved).toHaveLength(1);
      expect(saved[0].fileName).toMatch(/^zwischenablage-[\d-]+\.png$/);
      expect(new Uint8Array(await saved[0].blob.arrayBuffer())).toEqual(png);
      expect(root.querySelector('.pc-clipboard')).toBeNull();
      expect(revoked).toEqual(['blob:pc-clipboard']);
      expect(root.querySelector('.settings-message')!.textContent!.trim()).toBe(
        'Bild gespeichert.',
      );
    });

    it('copies it to the device clipboard where that is possible', async () => {
      const copied: Blob[] = [];
      const { fixture } = await setupTouchpad({
        serverPlatform: 'windows',
        pcClipboardResponse: { success: true, text: null },
        pcClipboardImage: png,
        deviceClipboardImageWriter: async (image) => {
          copied.push(image);
        },
      });

      await fetchPcClipboard(fixture);
      const root = fixture.nativeElement as HTMLElement;
      root.querySelector<HTMLButtonElement>('.pc-clipboard .primary-button')!.click();
      await settle(fixture);

      expect(copied.map((image) => image.type)).toEqual(['image/png']);
      expect(root.querySelector('.settings-message')!.textContent!.trim()).toBe(
        'In die Zwischenablage kopiert.',
      );
    });
  });
});

function menuOption(
  fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>,
  label: string,
): HTMLButtonElement {
  const option = Array.from(
    (fixture.nativeElement as HTMLElement).querySelectorAll<HTMLButtonElement>(
      '.clipboard-menu button',
    ),
  ).find((button) => button.textContent?.trim() === label);

  if (option === undefined) {
    throw new Error(`Clipboard menu option "${label}" not found`);
  }

  return option;
}

async function fetchPcClipboard(
  fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>,
): Promise<void> {
  (fixture.nativeElement as HTMLElement)
    .querySelector<HTMLButtonElement>('button[aria-label="Zwischenablage"]')!
    .click();
  fixture.detectChanges();
  menuOption(fixture, 'Vom PC holen').click();
  await settle(fixture);
}

async function settle(
  fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>,
): Promise<void> {
  await new Promise((resolve) => setTimeout(resolve));
  fixture.detectChanges();
  await fixture.whenStable();
}

function fakeLocation(url: string): ServerLocation {
  const parsedUrl = new URL(url);

  return {
    protocol: parsedUrl.protocol,
    hostname: parsedUrl.hostname,
    port: parsedUrl.port,
    origin: parsedUrl.origin,
    assign: () => undefined,
  };
}

async function setupTouchpad(
  options: {
    readonly sensitivity?: number;
    readonly stored?: Readonly<Record<string, string>>;
    readonly dictationRecognizer?: MockSpeechRecognizer;
    readonly speechBridge?: SpeechBridge;
    readonly inAndroidApp?: boolean;
    readonly pageUrl?: string;
    readonly serverPlatform?: ServerPlatform;
    readonly pcClipboardResponse?: { readonly success: boolean; readonly text?: string | null };
    readonly deviceClipboardWriter?: DeviceClipboardWriter | null;
    readonly pcClipboardImage?: Uint8Array<ArrayBuffer>;
    readonly deviceClipboardImageWriter?: ((image: Blob) => Promise<void>) | null;
    readonly fileSaver?: (blob: Blob, fileName: string) => Promise<boolean>;
  } = {},
): Promise<TouchpadHarness> {
  const sockets: MockRemoteSocket[] = [];
  const storage = new MemoryStorage();
  const rafCallbacks: FrameRequestCallback[] = [];

  if (options.pcClipboardResponse !== undefined) {
    storage.setItem(PAIRING_TOKEN_STORAGE_KEY, 'tok-123');
  }

  if (options.sensitivity !== undefined) {
    storage.setItem(MOUSE_SENSITIVITY_STORAGE_KEY, String(options.sensitivity));
  }

  for (const [key, value] of Object.entries(options.stored ?? {})) {
    storage.setItem(key, value);
  }

  vi.stubGlobal('requestAnimationFrame', (callback: FrameRequestCallback): number => {
    rafCallbacks.push(callback);
    return rafCallbacks.length;
  });
  vi.stubGlobal('cancelAnimationFrame', () => undefined);

  await TestBed.configureTestingModule({
    imports: [TouchpadComponent],
    providers: [
      RemoteService,
      { provide: REMOTE_STORAGE, useValue: storage },
      { provide: REMOTE_AUTO_CONNECT, useValue: false },
      {
        provide: REMOTE_WEBSOCKET_FACTORY,
        useValue: (url: string) => {
          const socket = new MockRemoteSocket(url);
          sockets.push(socket);
          return socket;
        },
      },
      // Mit Bruecke bleibt die echte Factory, damit der App-Adapter mitgetestet wird.
      options.speechBridge
        ? { provide: SPEECH_BRIDGE, useValue: options.speechBridge }
        : {
            provide: SPEECH_RECOGNIZER_FACTORY,
            useValue: () => options.dictationRecognizer ?? null,
          },
      {
        provide: DOWNLOAD_BRIDGE,
        useValue: options.inAndroidApp ? { download: () => true } : null,
      },
      {
        provide: SERVER_LOCATION,
        useValue: fakeLocation(options.pageUrl ?? 'http://localhost:5050/'),
      },
      {
        provide: PAIRING_FETCH,
        useValue: async () =>
          options.serverPlatform
            ? new Response(JSON.stringify({ platform: options.serverPlatform }))
            : new Response(null, { status: 500 }),
      },
      {
        provide: CLIPBOARD_FETCH,
        useValue: async (input: RequestInfo | URL) => {
          if (!String(input).endsWith('/clipboard/image')) {
            return new Response(JSON.stringify(options.pcClipboardResponse ?? {}));
          }
          return options.pcClipboardImage
            ? new Response(options.pcClipboardImage, { headers: { 'Content-Type': 'image/png' } })
            : new Response(null, { status: 204 });
        },
      },
      {
        provide: DEVICE_CLIPBOARD_WRITER,
        useValue: options.deviceClipboardWriter ?? null,
      },
      {
        provide: DEVICE_CLIPBOARD_IMAGE_WRITER,
        useValue: options.deviceClipboardImageWriter ?? null,
      },
      ...(options.fileSaver ? [{ provide: FILE_SAVER, useValue: options.fileSaver }] : []),
    ],
  }).compileComponents();

  const remote = TestBed.inject(RemoteService);
  remote.connect();
  sockets[0].open();

  const fixture = TestBed.createComponent(TouchpadComponent);
  fixture.detectChanges();
  await fixture.whenStable();
  // Die Plattformerkennung (/health) laeuft asynchron nach dem Verbindungsaufbau.
  await new Promise((resolve) => setTimeout(resolve));
  fixture.detectChanges();

  const surface = fixture.nativeElement.querySelector('.touchpad-surface') as HTMLElement | null;

  if (surface === null) {
    throw new Error('Touchpad surface not found');
  }

  stubPointerCapture(surface);

  return {
    fixture,
    surface,
    sockets,
    flushRaf: () => {
      const callbacks = rafCallbacks.splice(0, rafCallbacks.length);

      for (const callback of callbacks) {
        callback(performance.now());
      }

      fixture.detectChanges();
    },
  };
}

function mouseButton(
  fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>,
  ariaLabel: string,
): HTMLButtonElement {
  const root = fixture.nativeElement as HTMLElement;
  const button = root.querySelector<HTMLButtonElement>(`button[aria-label="${ariaLabel}"]`);

  if (button === null) {
    throw new Error(`Button with aria-label "${ariaLabel}" not found`);
  }

  stubPointerCapture(button);
  return button;
}

function micButton(
  fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>,
): HTMLButtonElement | null {
  const root = fixture.nativeElement as HTMLElement;
  return root.querySelector<HTMLButtonElement>('.touchpad-text__mic');
}

function dictationErrorMessage(
  fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>,
): string | null {
  const root = fixture.nativeElement as HTMLElement;
  return root.querySelector('.settings-message')?.textContent?.trim() ?? null;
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

// Standardmäßig 100 ms zwischen Events: langsam genug, dass die Zeiger-Beschleunigung in
// Tests ohne eigenen timeStamp nicht greift.
let pointerClock = 0;

function dispatchPointer(
  target: HTMLElement,
  type: string,
  init: {
    readonly pointerId: number;
    readonly clientX: number;
    readonly clientY: number;
    readonly timeStamp?: number;
  },
): void {
  const event = new Event(type, { bubbles: true, cancelable: true }) as PointerEvent;
  pointerClock = init.timeStamp ?? pointerClock + 100;

  Object.defineProperties(event, {
    pointerId: { value: init.pointerId },
    clientX: { value: init.clientX },
    clientY: { value: init.clientY },
    pointerType: { value: 'touch' },
    timeStamp: { value: pointerClock },
  });

  target.dispatchEvent(event);
}

function useFakeTapTimers(): void {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
}

function textControls(fixture: ReturnType<typeof TestBed.createComponent<TouchpadComponent>>): {
  readonly textInput: HTMLInputElement;
  readonly liveSwitch: HTMLButtonElement;
  readonly form: HTMLFormElement;
} {
  const root = fixture.nativeElement as HTMLElement;
  const textInput = root.querySelector<HTMLInputElement>('.touchpad-text__input');
  const liveSwitch = root.querySelector<HTMLButtonElement>(
    '.touchpad-text [role="switch"]:not(.touchpad-text__mic)',
  );
  const form = root.querySelector<HTMLFormElement>('.touchpad-text');

  if (textInput === null || liveSwitch === null || form === null) {
    throw new Error('Text controls not found');
  }

  return { textInput, liveSwitch, form };
}

function typeInto(input: HTMLInputElement, value: string): void {
  input.value = value;
  input.dispatchEvent(new Event('input', { bubbles: true }));
}
