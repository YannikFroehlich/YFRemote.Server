import { computed, inject, Injectable, InjectionToken, signal } from '@angular/core';
import { REMOTE_STORAGE } from './remote.service';
import { getServerHttpBaseUrl, SERVER_LOCATION } from './server-config';
import { PAIRING_TOKEN_STORAGE_KEY, parseStoredPairingToken } from './pairing';
import { ServerPlatform } from './remote.models';
import { TranslationService } from './translation.service';

export const PAIRING_FETCH = new InjectionToken<typeof fetch>('PAIRING_FETCH', {
  providedIn: 'root',
  factory: () => globalThis.fetch.bind(globalThis),
});

/** Fester Lokalport des automatischen ADB-USB-Tunnels (WindowsUsbBridgeService.UsbDevicePort). */
export const USB_BRIDGE_PORT = '15050';

interface PairResponseBody {
  readonly success: boolean;
  readonly token?: string | null;
  readonly error?: string | null;
}

interface PairStatusResponseBody {
  readonly valid: boolean;
}

interface UnpairResponseBody {
  readonly error?: string | null;
}

@Injectable({
  providedIn: 'root',
})
export class PairingService {
  private readonly storage = inject(REMOTE_STORAGE);
  private readonly fetchFn = inject(PAIRING_FETCH);
  private readonly serverLocation = inject(SERVER_LOCATION);
  private readonly i18n = inject(TranslationService);

  private readonly tokenSignal = signal<string | null>(this.loadToken());
  private readonly errorSignal = signal<string | null>(null);

  readonly token = this.tokenSignal.asReadonly();
  readonly isPaired = computed(() => this.tokenSignal() !== null);
  readonly lastError = this.errorSignal.asReadonly();
  readonly isUsbOrigin =
    this.serverLocation.hostname === '127.0.0.1' && this.serverLocation.port === USB_BRIDGE_PORT;

  private readonly serverPlatformSignal = signal<ServerPlatform | null>(null);
  readonly serverPlatform = this.serverPlatformSignal.asReadonly();

  constructor() {
    if (this.tokenSignal() !== null) {
      void this.verify();
    }
  }

  /** Die Kopplungsseite steht vor dem WebSocket, /health ist aber schon offen - so kann sie
   *  Windows-PC, Linux-PC und Android-Gerät unterscheiden. Schlägt der Aufruf fehl, bleibt die
   *  Plattform unbekannt und die Seite zeigt den Windows-Text. */
  async detectServerPlatform(): Promise<void> {
    try {
      const response = await this.fetchFn(`${this.getHttpBaseUrl()}/health`);
      const body = (await response.json()) as { readonly platform?: unknown };
      const platform = body.platform;
      this.serverPlatformSignal.set(
        platform === 'windows' || platform === 'linux' || platform === 'android' ? platform : null,
      );
    } catch {
      this.serverPlatformSignal.set(null);
    }
  }

  async pair(pin: string, deviceName: string, remember: boolean): Promise<boolean> {
    this.errorSignal.set(null);

    let body: PairResponseBody;
    try {
      const response = await this.fetchFn(`${this.getHttpBaseUrl()}/pair`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ pin, deviceName }),
      });
      body = (await response.json()) as PairResponseBody;
    } catch (error) {
      this.errorSignal.set(
        this.i18n.t('pairingService.error.connectFailed', { message: this.getErrorMessage(error) }),
      );
      return false;
    }

    if (!body.success || !body.token) {
      this.errorSignal.set(body.error?.trim() || this.i18n.t('pairingService.error.pinRejected'));
      return false;
    }

    this.tokenSignal.set(body.token);

    if (remember) {
      this.storage?.setItem(PAIRING_TOKEN_STORAGE_KEY, body.token);
    }

    return true;
  }

  /** PIN-freie automatische Kopplung ueber den ADB-USB-Tunnel (127.0.0.1:15050). Schlaegt sie
   *  fehl (aelterer Server oder kein aktiver USB-Tunnel), bleibt still das normale PIN-Formular. */
  async pairOverUsb(deviceName: string): Promise<boolean> {
    try {
      const response = await this.fetchFn(`${this.getHttpBaseUrl()}/pair/usb`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ deviceName }),
      });
      if (!response.ok) {
        return false;
      }

      const body = (await response.json()) as PairResponseBody;
      if (!body.success || !body.token) {
        return false;
      }

      this.tokenSignal.set(body.token);
      this.storage?.setItem(PAIRING_TOKEN_STORAGE_KEY, body.token);
      return true;
    } catch {
      return false;
    }
  }

  /** Prueft ein vorhandenes Token beim Start, bevor ueberhaupt ein WebSocket
   *  geoeffnet wird. Loescht das Token nur bei einer expliziten Ablehnung durch
   *  den Server - ein Netzwerkfehler darf ein gueltiges Token nicht wegwerfen. */
  async verify(): Promise<boolean> {
    const token = this.tokenSignal();
    if (token === null) {
      return false;
    }

    try {
      const response = await this.fetchFn(
        `${this.getHttpBaseUrl()}/pair/status?token=${encodeURIComponent(token)}`,
      );
      const body = (await response.json()) as PairStatusResponseBody;

      if (body.valid === false) {
        this.clearToken();
        return false;
      }

      return true;
    } catch {
      return true;
    }
  }

  async unpair(): Promise<boolean> {
    const token = this.tokenSignal();
    if (token === null) {
      return true;
    }

    this.errorSignal.set(null);

    let response: Response;
    try {
      response = await this.fetchFn(`${this.getHttpBaseUrl()}/pair`, {
        method: 'DELETE',
        headers: { Authorization: `Bearer ${token}` },
      });
    } catch (error) {
      this.errorSignal.set(
        this.i18n.t('pairingService.error.unpairFailed', { message: this.getErrorMessage(error) }),
      );
      return false;
    }

    if (response.ok || response.status === 401) {
      this.clearToken();
      return true;
    }

    let body: UnpairResponseBody | null = null;
    try {
      body = (await response.json()) as UnpairResponseBody;
    } catch {
      // Fehlerantworten ohne JSON verwenden den stabilen Fallback unten.
    }

    this.errorSignal.set(body?.error?.trim() || this.i18n.t('pairingService.error.unpairRejected'));
    return false;
  }

  private clearToken(): void {
    this.tokenSignal.set(null);
    this.storage?.removeItem(PAIRING_TOKEN_STORAGE_KEY);
  }

  private loadToken(): string | null {
    return parseStoredPairingToken(this.storage?.getItem(PAIRING_TOKEN_STORAGE_KEY) ?? null);
  }

  private getHttpBaseUrl(): string {
    return getServerHttpBaseUrl(this.serverLocation);
  }

  private getErrorMessage(error: unknown): string {
    return error instanceof Error && error.message.length > 0
      ? error.message
      : this.i18n.t('common.unknownError');
  }
}
