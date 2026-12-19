import { computed, effect, inject, Injectable, OnDestroy, signal } from '@angular/core';
import { ButtonLayoutService } from './button-layout.service';
import { DOWNLOAD_BRIDGE } from './file-transfer.service';
import { RemoteService } from './remote.service';
import { isTrustworthyOrigin, SERVER_LOCATION } from './server-config';
import { SPEECH_BRIDGE, SPEECH_RECOGNIZER_FACTORY, SpeechRecognizer } from './speech';
import { TranslationService } from './translation.service';
import type { matchVoiceCommand, VoiceCommandMatch } from './voice-commands';

type VoiceMatcher = typeof matchVoiceCommand;

export type VoiceCommandState =
  | { readonly kind: 'listening'; readonly transcript: string }
  | { readonly kind: 'matched'; readonly label: string; readonly transcript: string }
  | { readonly kind: 'unmatched'; readonly transcript: string }
  | { readonly kind: 'error'; readonly errorKey: string };

const STATUS_VISIBLE_MS = 4200;
const LAUNCH_APPS_CACHE_MS = 60_000;

@Injectable({
  providedIn: 'root',
})
export class VoiceCommandService implements OnDestroy {
  private readonly remote = inject(RemoteService);
  private readonly layout = inject(ButtonLayoutService);
  private readonly i18n = inject(TranslationService);
  private readonly createRecognizer = inject(SPEECH_RECOGNIZER_FACTORY);
  private readonly speechBridge = inject(SPEECH_BRIDGE);
  private readonly inAndroidApp = inject(DOWNLOAD_BRIDGE) !== null;
  private readonly location = inject(SERVER_LOCATION);

  // Wie im Touchpad: ueber http://<LAN-IP> bleibt der Knopf sichtbar, damit ein Tipp den
  // HTTPS-Hinweis zeigt statt spurlos zu fehlen.
  readonly supported = this.createRecognizer() !== null || !isTrustworthyOrigin(this.location);

  private readonly stateSignal = signal<VoiceCommandState | null>(null);
  readonly state = this.stateSignal.asReadonly();
  readonly listening = computed(() => this.stateSignal()?.kind === 'listening');

  private recognizer: SpeechRecognizer | null = null;
  private statusTimer: ReturnType<typeof setTimeout> | null = null;
  private sessionId = 0;

  private launchAppsCache: readonly string[] = [];
  private launchAppsLoadedAt = 0;
  private pendingLaunchApps: Promise<readonly string[]> | null = null;
  // Matcher erst beim ersten Sprachbefehl nachladen, damit Synonym-Tabellen das erste Laden klein halten.
  private matcher: VoiceMatcher | null = null;
  private pendingMatcher: Promise<VoiceMatcher> | null = null;

  // Bei Verbindungswechsel App-Liste verwerfen, damit kein alter Stand eines anderen PCs bleibt.
  private readonly resetCacheEffect = effect(() => {
    const status = this.remote.status();
    const platform = this.remote.serverPlatform();
    if (status !== 'connected' || platform === null) {
      this.launchAppsCache = [];
      this.launchAppsLoadedAt = 0;
      this.pendingLaunchApps = null;
    }
  });

  toggle(): void {
    if (this.listening()) {
      this.stop();
    } else {
      this.start();
    }
  }

  start(): void {
    // Ueber http://<LAN-IP> gibt der Browser das Mikrofon nicht frei; die Android-App-Bruecke
    // braucht kein HTTPS.
    if (this.speechBridge === null && !isTrustworthyOrigin(this.location)) {
      this.showError(this.inAndroidApp ? 'voice.error.appUpdate' : 'voice.error.insecureOrigin');
      return;
    }

    const recognizer = this.createRecognizer();
    if (recognizer === null) {
      return;
    }

    this.stopRecognizerOnly();
    this.clearStatusTimer();
    const session = ++this.sessionId;
    const appsPromise = this.prefetchLaunchApps();
    const matcherPromise = this.preloadMatcher();

    recognizer.lang = this.i18n.language() === 'en' ? 'en-US' : 'de-DE';
    recognizer.continuous = false;
    recognizer.interimResults = true;

    let latestTranscript = '';
    let handled = false;

    recognizer.onresult = (event) => {
      if (session !== this.sessionId || handled) {
        return;
      }

      const result = event.results[event.results.length - 1];
      const transcript = result?.[0]?.transcript?.trim() ?? '';
      if (transcript.length > 0) {
        latestTranscript = transcript;
        this.stateSignal.set({ kind: 'listening', transcript });
      }

      if (result?.isFinal === true && latestTranscript.length > 0) {
        handled = true;
        this.stopRecognizerOnly();
        this.handleTranscript(session, latestTranscript, appsPromise, matcherPromise);
      }
    };

    recognizer.onerror = (event) => {
      if (session !== this.sessionId || handled) {
        return;
      }
      handled = true;
      this.recognizer = null;
      this.showError(describeVoiceError(event.error));
    };

    recognizer.onend = () => {
      if (session !== this.sessionId || handled) {
        return;
      }
      handled = true;
      this.recognizer = null;

      if (latestTranscript.length > 0) {
        this.handleTranscript(session, latestTranscript, appsPromise, matcherPromise);
      } else {
        this.showError('voice.error.noSpeech');
      }
    };

    this.recognizer = recognizer;
    this.stateSignal.set({ kind: 'listening', transcript: '' });

    try {
      recognizer.start();
    } catch {
      handled = true;
      this.recognizer = null;
      this.showError('voice.error.failed');
    }
  }

  stop(): void {
    this.sessionId++;
    this.stopRecognizerOnly();
    if (this.listening()) {
      this.clearStatusTimer();
      this.stateSignal.set(null);
    }
  }

  ngOnDestroy(): void {
    this.sessionId++;
    this.stopRecognizerOnly();
    this.clearStatusTimer();
  }

  private handleTranscript(
    session: number,
    transcript: string,
    appsPromise: Promise<readonly string[]> | null,
    matcherPromise: Promise<VoiceMatcher> | null,
  ): void {
    const resolveWith = (matcher: VoiceMatcher): void => {
      if (session !== this.sessionId) {
        return;
      }

      const immediate = this.match(matcher, transcript, this.launchAppsCache);
      if (immediate !== null) {
        this.executeMatch(immediate, transcript);
        return;
      }

      if (appsPromise === null) {
        this.showUnmatched(transcript);
        return;
      }

      void appsPromise.then((apps) => {
        if (session !== this.sessionId) {
          return;
        }
        const delayed = this.match(matcher, transcript, apps);
        if (delayed !== null) {
          this.executeMatch(delayed, transcript);
        } else {
          this.showUnmatched(transcript);
        }
      });
    };

    if (this.matcher !== null) {
      resolveWith(this.matcher);
      return;
    }

    void (matcherPromise ?? this.preloadMatcher())?.then(resolveWith).catch(() => {
      if (session === this.sessionId) {
        this.showError('voice.error.failed');
      }
    });
  }

  private match(
    matcher: VoiceMatcher,
    transcript: string,
    launchApps: readonly string[],
  ): VoiceCommandMatch | null {
    return matcher(transcript, {
      customButtons: this.layout.allCustomButtons(),
      builtInButtons: this.layout.builtInButtons(),
      launchApps,
      platform: this.remote.serverPlatform(),
      translate: (key, params) => this.i18n.t(key, params),
    });
  }

  private preloadMatcher(): Promise<VoiceMatcher> | null {
    if (this.matcher !== null) {
      return null;
    }

    if (this.pendingMatcher === null) {
      this.pendingMatcher = import('./voice-commands').then((module) => {
        this.matcher = module.matchVoiceCommand;
        this.pendingMatcher = null;
        return module.matchVoiceCommand;
      });
    }

    return this.pendingMatcher;
  }

  private executeMatch(match: VoiceCommandMatch, transcript: string): void {
    if (match.confirm !== undefined && !globalThis.confirm(this.i18n.t(match.confirm))) {
      this.clearStatusTimer();
      this.stateSignal.set(null);
      return;
    }

    void this.remote.runSteps(match.steps);
    this.setTransientState({ kind: 'matched', label: match.label, transcript });
  }

  private showUnmatched(transcript: string): void {
    this.setTransientState({ kind: 'unmatched', transcript });
  }

  private showError(errorKey: string): void {
    this.setTransientState({ kind: 'error', errorKey });
  }

  private setTransientState(state: VoiceCommandState): void {
    this.clearStatusTimer();
    this.stateSignal.set(state);
    this.statusTimer = setTimeout(() => {
      this.statusTimer = null;
      if (this.stateSignal() === state) {
        this.stateSignal.set(null);
      }
    }, STATUS_VISIBLE_MS);
  }

  private prefetchLaunchApps(): Promise<readonly string[]> | null {
    if (
      this.remote.status() !== 'connected' ||
      this.remote.serverPlatform() === null ||
      !this.remote.isAllowed('system')
    ) {
      return null;
    }

    if (this.pendingLaunchApps !== null) {
      return this.pendingLaunchApps;
    }

    if (
      this.launchAppsLoadedAt > 0 &&
      Date.now() - this.launchAppsLoadedAt < LAUNCH_APPS_CACHE_MS
    ) {
      return null;
    }

    const request = this.remote
      .readLaunchApps()
      .then((apps) => {
        this.launchAppsCache = apps;
        this.launchAppsLoadedAt = Date.now();
        return apps;
      })
      .catch(() => this.launchAppsCache)
      .finally(() => {
        if (this.pendingLaunchApps === request) {
          this.pendingLaunchApps = null;
        }
      });

    this.pendingLaunchApps = request;
    return request;
  }

  private stopRecognizerOnly(): void {
    const active = this.recognizer;
    this.recognizer = null;
    active?.stop();
  }

  private clearStatusTimer(): void {
    if (this.statusTimer !== null) {
      clearTimeout(this.statusTimer);
      this.statusTimer = null;
    }
  }
}

function describeVoiceError(error: string | null): string {
  switch (error) {
    case 'not-allowed':
    case 'permission-denied':
      return 'voice.error.notAllowed';
    case 'no-speech':
      return 'voice.error.noSpeech';
    default:
      return 'voice.error.failed';
  }
}
