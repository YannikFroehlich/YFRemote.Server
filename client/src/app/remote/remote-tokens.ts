import { InjectionToken } from '@angular/core';

export interface RemoteSocket {
  readonly url: string;
  readonly readyState: number;
  onopen: ((event: Event) => void) | null;
  onmessage: ((event: MessageEvent<string>) => void) | null;
  onerror: ((event: Event) => void) | null;
  onclose: ((event: CloseEvent) => void) | null;
  send(data: string): void;
  close(): void;
}

export type RemoteSocketFactory = (url: string) => RemoteSocket;

export const REMOTE_STORAGE = new InjectionToken<Storage | null>('REMOTE_STORAGE', {
  providedIn: 'root',
  factory: () => getBrowserStorage(),
});

export const REMOTE_WEBSOCKET_FACTORY = new InjectionToken<RemoteSocketFactory>(
  'REMOTE_WEBSOCKET_FACTORY',
  {
    providedIn: 'root',
    factory: () => (url: string) => new WebSocket(url),
  },
);

export const REMOTE_AUTO_CONNECT = new InjectionToken<boolean>('REMOTE_AUTO_CONNECT', {
  providedIn: 'root',
  factory: () => true,
});

export const REMOTE_VIBRATE = new InjectionToken<(pattern: VibratePattern) => void>(
  'REMOTE_VIBRATE',
  {
    providedIn: 'root',
    // iOS kennt navigator.vibrate nicht; dort bleibt es einfach still.
    factory: () => (pattern: VibratePattern) => void globalThis.navigator?.vibrate?.(pattern),
  },
);

/** Ohne Vibration (iOS) ist der Schalter "Vibration bei Tastendruck" sinnlos und wird ausgeblendet. */
export const REMOTE_CAN_VIBRATE = new InjectionToken<boolean>('REMOTE_CAN_VIBRATE', {
  providedIn: 'root',
  factory: () => typeof globalThis.navigator?.vibrate === 'function',
});

function getBrowserStorage(): Storage | null {
  try {
    return globalThis.localStorage ?? null;
  } catch {
    return null;
  }
}
