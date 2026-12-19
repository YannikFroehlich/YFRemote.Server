import { inject, InjectionToken } from '@angular/core';

/** Minimale eigene Abbildung der Web-Speech-API - es gibt keine offiziellen TypeScript-Typen
 *  dafuer, und wir brauchen ohnehin nur diesen Ausschnitt. */
export interface SpeechRecognizer {
  lang: string;
  continuous: boolean;
  interimResults: boolean;
  onresult: ((event: SpeechRecognitionResultEvent) => void) | null;
  onerror: ((event: { readonly error: string }) => void) | null;
  onend: (() => void) | null;
  start(): void;
  stop(): void;
}

export interface SpeechRecognitionResultEvent {
  readonly results: {
    readonly length: number;
    readonly [index: number]: {
      readonly isFinal?: boolean;
      readonly [index: number]: { readonly transcript: string };
    };
  };
}

export type SpeechRecognizerFactory = () => SpeechRecognizer | null;

/** Haengt die Android-App (remote/RemoteWebActivity.kt) als window.YFRemoteSpeech ein: Ueber
 *  http://<LAN-IP> gibt das WebView kein Mikrofon heraus (nur in sicheren Kontexten), die App
 *  erkennt deshalb selbst und meldet sich mit APP_SPEECH_EVENT-Ereignissen zurueck. */
export interface SpeechBridge {
  start(lang: string): void;
  stop(): void;
}

export const SPEECH_BRIDGE = new InjectionToken<SpeechBridge | null>('SPEECH_BRIDGE', {
  providedIn: 'root',
  factory: () => (globalThis as { YFRemoteSpeech?: SpeechBridge }).YFRemoteSpeech ?? null,
});

export const APP_SPEECH_EVENT = 'yfremote-speech';

export type AppSpeechEvent =
  | { readonly type: 'result'; readonly text: string }
  | { readonly type: 'error'; readonly error: string }
  | { readonly type: 'end' };

/** Wie REMOTE_WEBSOCKET_FACTORY/REMOTE_VIBRATE in remote.service.ts: jede Browser-API hinter
 *  einem Token, damit Tests eine Fake-Erkennung einsetzen koennen. null bedeutet "Browser kann
 *  das nicht" (z. B. Firefox) - Mikrofon-Knoepfe bleiben dann einfach unsichtbar. */
export const SPEECH_RECOGNIZER_FACTORY = new InjectionToken<SpeechRecognizerFactory>(
  'SPEECH_RECOGNIZER_FACTORY',
  {
    providedIn: 'root',
    factory: () => {
      const bridge = inject(SPEECH_BRIDGE);
      return bridge ? () => new AppSpeechRecognizer(bridge) : createBrowserSpeechRecognizer;
    },
  },
);

let activeAppRecognizer: AppSpeechRecognizer | null = null;

/** Bildet die App-Bruecke auf dieselbe Schnittstelle ab wie die Web-Speech-API, damit Diktat und
 *  Sprachbefehle nur einen Weg kennen. */
class AppSpeechRecognizer implements SpeechRecognizer {
  lang = '';
  continuous = false;
  interimResults = false;
  onresult: ((event: SpeechRecognitionResultEvent) => void) | null = null;
  onerror: ((event: { readonly error: string }) => void) | null = null;
  onend: (() => void) | null = null;

  private readonly listener = (event: Event): void => {
    const detail = (event as CustomEvent<AppSpeechEvent>).detail;

    switch (detail.type) {
      case 'result':
        this.onresult?.({ results: { length: 1, 0: { 0: { transcript: detail.text } } } });
        break;
      case 'error':
        this.onerror?.({ error: detail.error });
        break;
      case 'end':
        // Vor onend abmelden: onend startet beim Diktat die naechste Aeusserung und meldet neu an.
        this.detach();
        this.onend?.();
        break;
    }
  };

  constructor(private readonly bridge: SpeechBridge) {}

  start(): void {
    // Nur eine App-Erkennung gleichzeitig am gemeinsamen Fenster-Ereignis.
    if (activeAppRecognizer !== null && activeAppRecognizer !== this) {
      activeAppRecognizer.detach();
    }
    activeAppRecognizer = this;
    globalThis.addEventListener(APP_SPEECH_EVENT, this.listener);
    this.bridge.start(this.lang);
  }

  stop(): void {
    this.detach();
    this.bridge.stop();
  }

  private detach(): void {
    globalThis.removeEventListener(APP_SPEECH_EVENT, this.listener);
    if (activeAppRecognizer === this) {
      activeAppRecognizer = null;
    }
  }
}

function createBrowserSpeechRecognizer(): SpeechRecognizer | null {
  const globalWithSpeech = globalThis as unknown as {
    SpeechRecognition?: new () => SpeechRecognizer;
    webkitSpeechRecognition?: new () => SpeechRecognizer;
  };
  const RecognizerCtor =
    globalWithSpeech.SpeechRecognition ?? globalWithSpeech.webkitSpeechRecognition;

  return RecognizerCtor ? new RecognizerCtor() : null;
}
