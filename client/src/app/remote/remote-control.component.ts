import {
  Component,
  computed,
  effect,
  inject,
  OnDestroy,
  signal,
  untracked,
  ChangeDetectionStrategy,
} from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { ButtonCanvasComponent } from './button-canvas.component';
import { ButtonEditorDialogComponent } from './button-editor-dialog.component';
import { ButtonLayoutService } from './button-layout.service';
import { ANDROID_PROFILE_ID, ProfileView } from './button-layout-profiles';
import { ClipboardSyncService } from './clipboard-sync.service';
import { MediaBridgeService } from './media-bridge.service';
import { FileTransferService } from './file-transfer.service';
import { GamepadComponent } from './gamepad/gamepad.component';
import { KeyboardPadComponent } from './keyboard-pad.component';
import { REMOTE_ICON_PATHS } from './remote-icons';
import { MAX_MACRO_STEPS } from './button-layout';
import { formatDuration } from './duration';
import { ConnectionStatus, FileOfferMessage, MacroStep } from './remote.models';
import { ProfileBarComponent } from './profile-bar.component';
import { ReloadHintComponent } from './reload-hint.component';
import { REMOTE_STORAGE, RemoteService } from './remote.service';
import { IS_IOS, IS_STANDALONE, PAGE_RELOAD } from './device';
import { HOME_SCREEN_HINT_STORAGE_KEY } from './server-config';
import { SettingsDialogComponent } from './settings-dialog.component';
import { PhoneCameraComponent } from './phone-camera.component';
import { SystemStatsComponent } from './system-stats.component';
import { TouchpadComponent } from './touchpad/touchpad.component';
import { LayoutSyncService } from './layout-sync.service';
import { TranslationService } from './translation.service';
import { MixerComponent } from './mixer.component';
import { ObsComponent } from './obs.component';
import { PresentationComponent } from './presentation.component';
import { ScreenViewComponent } from './screen-view.component';
import { ExtendedDisplayComponent } from './extended-display.component';
import { DrawingTabletComponent } from './drawing-tablet.component';
import { RING_PLAYER } from './ring-player';
import { VIEW_TAB_DETAILS } from './view-tabs';
import { VoiceCommandService } from './voice-command.service';

type RemoteView = ProfileView;

// Etwas laenger als der Sekundentakt der Medienmeldung, damit die neue Position schon da ist.
const SEEK_SETTLE_MS = 1500;

@Component({
  selector: 'app-remote-control',
  imports: [
    SettingsDialogComponent,
    TouchpadComponent,
    ButtonCanvasComponent,
    ButtonEditorDialogComponent,
    KeyboardPadComponent,
    GamepadComponent,
    PhoneCameraComponent,
    SystemStatsComponent,
    MixerComponent,
    ObsComponent,
    PresentationComponent,
    ProfileBarComponent,
    ReloadHintComponent,
    ScreenViewComponent,
    ExtendedDisplayComponent,
    DrawingTabletComponent,
  ],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './remote-control.component.html',
})
export class RemoteControlComponent implements OnDestroy {
  private readonly remote = inject(RemoteService);
  protected readonly i18n = inject(TranslationService);
  protected readonly voice = inject(VoiceCommandService);

  protected readonly layout = inject(ButtonLayoutService);

  // Ein Android-Server kann andere Aktionen als ein PC, deshalb haengt das Button-Profil an der
  // Plattform der Gegenstelle (siehe ButtonLayoutService.applyServerPlatform).
  private readonly platformEffect = effect(() =>
    this.layout.applyServerPlatform(this.remote.serverPlatform()),
  );
  protected readonly config = this.remote.config;
  protected readonly status = this.remote.status;
  protected readonly lastError = this.remote.lastError;
  private readonly fileTransfer = inject(FileTransferService);
  protected readonly fileOffers = this.remote.fileOffers;
  protected readonly ringing = this.remote.ringing;
  private readonly ringPlayer = inject(RING_PLAYER);
  private readonly ringStopped = this.ringPlayer.onStopped(() => this.remote.stopRinging());
  private readonly ringEffect = effect((onCleanup) => {
    if (!this.remote.ringing()) {
      return;
    }

    this.ringPlayer.start();
    onCleanup(() => this.ringPlayer.stop());
  });
  protected readonly pcNotification = this.remote.pcNotification;
  protected readonly connectionStuck = this.remote.connectionStuck;
  protected readonly reloadPage = inject(PAGE_RELOAD);
  private readonly storage = inject(REMOTE_STORAGE);
  // Safari loescht die Kopplung nach 7 Tagen ohne Besuch, die Home-Bildschirm-App nicht. iOS fragt
  // nie von selbst nach der Installation, deshalb einmal ein Hinweis, bis er weggeklickt wird.
  protected readonly homeScreenHint = signal(
    inject(IS_IOS) &&
      !inject(IS_STANDALONE) &&
      this.storage?.getItem(HOME_SCREEN_HINT_STORAGE_KEY) !== 'dismissed',
  );
  protected readonly mediaStatus = this.remote.mediaStatus;
  protected readonly mediaCover = this.remote.mediaCover;
  protected readonly formatTime = formatDuration;
  // Waehrend des Ziehens und kurz danach zeigt die Zeitleiste die Zielstelle: die sekuendliche
  // Meldung setzte den Regler sonst mitten im Ziehen zurueck, und die neue Position kommt erst mit
  // der naechsten Meldung.
  protected readonly seekPreview = signal<number | null>(null);
  private seekSettleTimer: ReturnType<typeof setTimeout> | undefined;
  private readonly now = signal(Date.now());
  // Tickt nur, solange am PC ein Herunterfahren geplant ist.
  private readonly shutdownTickEffect = effect((onCleanup) => {
    if (this.remote.shutdownDeadline() === null) {
      return;
    }

    this.now.set(Date.now());
    const interval = setInterval(() => this.now.set(Date.now()), 1000);
    onCleanup(() => clearInterval(interval));
  });
  protected readonly shutdownTimerKey = computed(() => {
    const power = this.remote.shutdownTimerPower();
    return power === 'shutdown' ? 'shutdownTimer.remaining' : `shutdownTimer.remaining.${power}`;
  });
  protected readonly shutdownCountdown = computed(() => {
    const deadline = this.remote.shutdownDeadline();
    const seconds = deadline === null ? 0 : Math.ceil((deadline - this.now()) / 1000);
    return seconds > 0 ? formatDuration(seconds) : null;
  });
  // Lebt, solange die Fernbedienung offen ist - sonst haette niemand die Zwischenablage im Blick.
  private readonly clipboardSync = inject(ClipboardSyncService);
  protected readonly layoutSync = inject(LayoutSyncService);
  // Media-Benachrichtigung der Android-App; ausserhalb der App tut der Dienst nichts.
  private readonly mediaBridge = inject(MediaBridgeService);
  protected dismissHomeScreenHint(): void {
    this.homeScreenHint.set(false);
    this.storage?.setItem(HOME_SCREEN_HINT_STORAGE_KEY, 'dismissed');
  }

  protected readonly fileOfferTitle = computed(() => {
    const count = this.fileOffers().length;
    if (this.fileOfferError()) {
      return this.i18n.t(count > 1 ? 'fileOffer.errors' : 'fileOffer.error');
    }
    if (count > 1) {
      return this.i18n.t('fileOffer.titles', { count });
    }
    return this.i18n.t(
      this.remote.serverPlatform() === 'android' ? 'fileOffer.title.android' : 'fileOffer.title',
    );
  });
  protected readonly mediaKeySuffix = computed(() =>
    this.remote.serverPlatform() === 'android' ? '.android' : '',
  );
  protected readonly fileDownloading = this.fileTransfer.downloading;
  protected readonly failedFileOffers = signal<readonly string[]>([]);
  /** Von allem, was noch angeboten wird, liess sich nichts laden. */
  protected readonly fileOfferError = computed(() => {
    const offers = this.fileOffers();
    return offers.length > 0 && offers.every(({ id }) => this.failedFileOffers().includes(id));
  });
  protected readonly systemStatsSupported = this.remote.systemStatsSupported;
  protected readonly mixerSupported = this.remote.mixerSupported;
  protected readonly cameraAvailable = this.remote.cameraAvailable;
  protected readonly obsAvailable = this.remote.obsAvailable;
  // Bildschirmaufnahme kann nur der Windows-Server, und erst ab der Version mit GET /screen.
  protected readonly screenSupported = this.remote.screenAvailable;
  protected readonly virtualDisplaySupported = computed(
    () => this.remote.screenAvailable() && this.remote.virtualDisplayAvailable(),
  );
  protected readonly tabletSupported = this.remote.touchAvailable;
  protected readonly systemTabKey = computed(() =>
    this.remote.serverPlatform() === 'android' ? 'shell.tabSystem.android' : 'shell.tabSystem',
  );
  /** Frisch per USB gekoppelt: der PC lehnt alles ab, bis ihm dort jemand Rechte gibt. */
  protected readonly noAccess = computed(
    () => this.status() === 'connected' && this.remote.permissions().length === 0,
  );
  protected readonly iconPaths = REMOTE_ICON_PATHS;
  protected readonly settingsOpen = signal(false);
  /** Klein unter der Statusanzeige: Adresse, Neu verbinden, Trennen - frueher eine eigene Zeile. */
  protected readonly connectionMenuOpen = signal(false);
  protected readonly serverName = this.remote.serverName;
  protected readonly activeView = signal<RemoteView>('remote');
  /** Tabs der Leiste: Reihenfolge aus den Einstellungen, ohne ausgeblendete und ohne die, die
   *  dieser Server nicht hat (kein Controller-Treiber, kein OBS) oder diesem Geraet nicht erlaubt. */
  protected readonly tabs = computed(() => {
    const { order, hidden } = this.remote.viewTabs();
    return order
      .filter((view) => !hidden.includes(view) && this.remote.viewAvailable(view))
      .map((view) => ({ view, ...VIEW_TAB_DETAILS[view] }));
  });
  /** Richtung des letzten Tabwechsels fuer die Einblendung; null bis zum ersten Wechsel, dann
   *  laufen die Remote-Tasten noch als Welle ein (nur beim Start, nicht bei jeder Rueckkehr). */
  protected readonly viewEnter = signal<'forward' | 'back' | null>(null);
  // Den Mixer gibt es nur auf PC-Servern, die Systemanzeige nur mit bekanntem Server. Fallen sie weg
  // (Android-Server, /health fehlgeschlagen), sperrt der PC Eingaben oder blendet man den Tab in den
  // Einstellungen aus, verschwinden Tabs - ohne Wechsel bliebe die Ansicht leer. Den offenen
  // Controller schliesst nur ein fehlendes Recht, nicht ein kurz fehlender Treiber-Status.
  private readonly hiddenViewEffect = effect(() => {
    const view = this.activeView();
    const gone =
      view === 'gamepad'
        ? !this.remote.isAllowed('input')
        : !this.tabs().some((tab) => tab.view === view);
    if (gone) {
      untracked(() => this.showView('remote'));
    }
  });
  private readonly document = inject(DOCUMENT);
  // Das Geraetefenster der Desktop-App oeffnet mit ?view=screen&fullscreen=1. Gilt einmal; danach
  // aus der Adresse genommen, damit "Neu laden" normal oeffnet.
  private readonly startRequest = this.takeStartRequest();
  private startView: RemoteView | null = this.startRequest.view;
  /** Bis die Bildschirmansicht einmal verlassen wird - zurueck im Tab startet sie im Fenster. */
  protected readonly screenStartFullscreen = signal(this.startRequest.fullscreen);
  // Den Bildschirm-Tab gibt es erst, wenn /health ihn gemeldet hat; ohne ihn bleibt es bei "remote".
  private readonly startViewEffect = effect(() => {
    const view = this.startView;
    if (view !== null && this.tabs().some((tab) => tab.view === view)) {
      this.startView = null;
      untracked(() => this.showView(view));
    }
  });
  protected readonly editMode = signal(false);
  /** Am Android-Server gilt immer dessen eigenes Profil. */
  protected readonly profilesAvailable = computed(
    () => this.layout.activeProfileId() !== ANDROID_PROFILE_ID,
  );
  // Nur bei neuem Programm vorne, nicht bei jedem Profilwechsel (untracked): ein Wechsel von Hand
  // bleibt so stehen, bis ein anderes Programm nach vorne kommt. Beim Bearbeiten springt nichts.
  private readonly autoProfileEffect = effect(() => {
    const app = this.remote.foregroundApp();
    if (this.remote.autoProfile() && !this.editMode()) {
      untracked(() => this.applyProfileView(this.layout.applyForegroundApp(app)?.view));
    }
  });
  /** Tab von vor dem ersten automatischen Tabwechsel; ein Tabwechsel von Hand loescht ihn. */
  private viewBeforeAuto: RemoteView | null = null;
  protected readonly editorOpen = signal(false);
  protected readonly editorTargetId = signal<string | null>(null);
  protected readonly editorInitialSteps = signal<readonly MacroStep[]>([]);
  protected readonly recordedSteps = this.remote.recordedSteps;
  protected readonly maxMacroSteps = MAX_MACRO_STEPS;
  protected readonly resetPending = signal(false);

  protected async downloadFileOffers(offers: readonly FileOfferMessage[]): Promise<void> {
    for (const offer of offers) {
      if (await this.fileTransfer.downloadFile(offer)) {
        this.remote.dismissFileOffer(offer.id);
      } else {
        this.failedFileOffers.update((failed) => [...failed, offer.id]);
      }
    }
  }

  protected dismissPcNotification(): void {
    this.remote.dismissPcNotification();
  }

  protected removePcNotification(): void {
    this.remote.removePcNotification();
  }

  protected stopRinging(): void {
    this.remote.stopRinging();
  }

  protected dismissFileOffers(): void {
    this.remote.dismissFileOffer();
  }

  protected formatFileSize(bytes: number): string {
    return bytes < 1024 * 1024
      ? `${Math.max(1, Math.round(bytes / 1024))} KB`
      : `${this.i18n.number(bytes / (1024 * 1024), 1)} MB`;
  }

  protected cancelShutdownTimer(): void {
    this.remote.sendAction({ type: 'shutdownTimer', minutes: 0 });
  }

  protected sendMediaKey(
    key: 'MEDIA_PREVIOUS' | 'MEDIA_PLAY_PAUSE' | 'MEDIA_NEXT' | 'VOLUME_MUTE',
  ): void {
    this.remote.sendAction({ type: 'key', keys: [key] });
  }

  protected setVolume(event: Event): void {
    const volume = (event.target as HTMLInputElement).valueAsNumber;
    this.remote.sendAction({ type: 'volume', volume });
  }

  protected previewSeek(event: Event): void {
    clearTimeout(this.seekSettleTimer);
    this.seekPreview.set((event.target as HTMLInputElement).valueAsNumber);
  }

  protected seek(event: Event): void {
    const position = (event.target as HTMLInputElement).valueAsNumber;
    this.remote.sendAction({ type: 'mediaSeek', position });
    clearTimeout(this.seekSettleTimer);
    this.seekSettleTimer = setTimeout(() => this.seekPreview.set(null), SEEK_SETTLE_MS);
  }

  protected openSettings(): void {
    this.voice.stop();
    this.editMode.set(false);
    this.settingsOpen.set(true);
  }

  protected toggleVoiceCommand(): void {
    this.connectionMenuOpen.set(false);
    this.voice.toggle();
  }

  protected stopVoiceCommand(): void {
    this.voice.stop();
  }

  ngOnDestroy(): void {
    clearTimeout(this.seekSettleTimer);
    this.voice.stop();
  }

  protected closeSettings(): void {
    this.settingsOpen.set(false);
  }

  protected reconnect(): void {
    this.connectionMenuOpen.set(false);
    this.remote.reconnect();
  }

  protected disconnect(): void {
    this.connectionMenuOpen.set(false);
    this.remote.disconnect();
  }

  protected toggleConnectionMenu(): void {
    this.connectionMenuOpen.update((open) => !open);
  }

  protected closeConnectionMenu(): void {
    this.connectionMenuOpen.set(false);
  }

  protected selectView(view: RemoteView): void {
    this.editMode.set(false);
    this.showView(view);
    this.viewBeforeAuto = null;
  }

  // Erst wenn der Name aufgeklappt ist, steht fest, ob der Tab ueber den Rand der Leiste ragt.
  protected keepActiveTabVisible(event: TransitionEvent): void {
    if (event.propertyName === 'max-width') {
      (event.currentTarget as HTMLElement)
        .querySelector('.view-tab--active')
        ?.scrollIntoView({ block: 'nearest', inline: 'nearest', behavior: 'smooth' });
    }
  }

  // Der neue Inhalt kommt von der Seite herein, auf der sein Tab liegt - wie beim Wischen.
  private showView(view: RemoteView): void {
    if (this.activeView() === 'screen' && view !== 'screen') {
      this.screenStartFullscreen.set(false);
    }
    const order = this.remote.viewTabs().order;
    const from = order.indexOf(this.activeView());
    const to = order.indexOf(view);
    if (from !== to) {
      this.viewEnter.set(to > from ? 'forward' : 'back');
    }
    this.activeView.set(view);
  }

  // Wie beim Profil: Tab des passenden Profils, ohne einen zurueck zum Tab von vorher. Einen Tab, den
  // die Leiste gerade nicht zeigt (kein Controller-Treiber, kein Recht, ausgeblendet), laesst es aus.
  private applyProfileView(view: RemoteView | undefined): void {
    if (view !== undefined && this.tabs().some((tab) => tab.view === view)) {
      if (view !== this.activeView()) {
        this.viewBeforeAuto ??= this.activeView();
        this.showView(view);
      }
      return;
    }

    if (this.viewBeforeAuto !== null) {
      this.showView(this.viewBeforeAuto);
      this.viewBeforeAuto = null;
    }
  }

  private takeStartRequest(): { view: RemoteView | null; fullscreen: boolean } {
    const location = this.document.location;
    const params = new URLSearchParams(location.search);
    const request = {
      view: params.get('view') === 'screen' ? ('screen' as const) : null,
      fullscreen: params.get('fullscreen') === '1',
    };
    if (params.has('view') || params.has('fullscreen')) {
      params.delete('view');
      params.delete('fullscreen');
      const rest = params.toString();
      this.document.defaultView?.history.replaceState(
        this.document.defaultView.history.state,
        '',
        `${location.pathname}${rest === '' ? '' : `?${rest}`}${location.hash}`,
      );
    }
    return request;
  }

  protected toggleEditMode(): void {
    this.voice.stop();
    this.editMode.update((current) => !current);
    this.resetPending.set(false);
  }

  protected toggleSnapToGrid(): void {
    this.layout.setSnapToGrid(!this.layout.snapToGrid());
  }

  protected openButtonEditor(id: string | null, initialSteps: readonly MacroStep[] = []): void {
    this.editorTargetId.set(id);
    this.editorInitialSteps.set(initialSteps);
    this.editorOpen.set(true);
  }

  // Waehrend der Aufnahme bedient man die Fernbedienung ganz normal, also ohne Bearbeitungsmodus.
  protected startRecording(): void {
    this.editMode.set(false);
    this.remote.startRecording();
  }

  protected stopRecording(): void {
    const steps = this.remote.stopRecording();
    if (steps.length > 0) {
      this.openButtonEditor(null, steps);
    }
  }

  protected discardRecording(): void {
    this.remote.stopRecording();
  }

  protected onEditButtonRequested(id: string): void {
    this.openButtonEditor(id);
  }

  protected closeButtonEditor(): void {
    this.editorOpen.set(false);
  }

  protected restoreButton(id: string): void {
    this.layout.restoreButton(id);
  }

  protected requestReset(): void {
    this.resetPending.set(true);
  }

  protected cancelReset(): void {
    this.resetPending.set(false);
  }

  protected confirmReset(): void {
    this.layout.resetLayout();
    this.resetPending.set(false);
  }

  protected statusLabel(status: ConnectionStatus): string {
    switch (status) {
      case 'connected':
        return this.i18n.t('status.connected');
      case 'connecting':
        return this.i18n.t('status.connecting');
      case 'disconnected':
        return this.i18n.t('status.disconnected');
    }
  }
}
