import {
  Component,
  computed,
  inject,
  input,
  OnDestroy,
  OnInit,
  output,
  signal,
  ChangeDetectionStrategy,
} from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { FormControl, FormGroup, ReactiveFormsModule, Validators } from '@angular/forms';
import {
  holdableAction,
  isCustomButtonId,
  MAX_APP_NAME_LENGTH,
  MAX_AUDIO_OUTPUT_NAME_LENGTH,
  MAX_LABEL_LENGTH,
  MAX_MACRO_DELAY_MS,
  MAX_MACRO_STEPS,
  MAX_MACRO_TEXT_LENGTH,
  MAX_OBS_NAME_LENGTH,
  normalizeLaunchUrl,
  resolveButtonSteps,
  VOICEMEETER_MAX_GAIN,
  VOICEMEETER_MIN_GAIN,
} from './button-layout';
import { ColorPickerComponent } from './color-picker.component';
import { ButtonLayoutService } from './button-layout.service';
import { keyGroups, keyLabel, keysToAction, MAX_HOTKEY_KEYS } from './keyboard-keys';
import { REMOTE_ICON_PATHS, REMOTE_ICONS } from './remote-icons';
import {
  DISPLAY_MODES,
  DisplayMode,
  HomeAssistantEntity,
  MacroStep,
  POWER_MODES,
  PowerMode,
  RemoteAction,
  RemoteIcon,
} from './remote.models';
import { RemoteService } from './remote.service';
import { TranslationService } from './translation.service';

const MAX_TEXT_STEP_PREVIEW_LENGTH = 24;
const DEFAULT_CUSTOM_COLOR = '#38bdf8';

type StepType =
  'keys' | 'text' | 'mouseClick' | 'voicemeeter' | 'app' | 'launch' | 'obs' | 'pc' | 'home';
type SwitchMode = 'toggle' | 'on' | 'off';
type PcCommand =
  | 'audioOutput'
  | 'displayMode'
  | 'brightness'
  | 'powerMode'
  | 'micMute'
  | 'lock'
  | 'displayOff'
  | 'notifyDevices';
type ObsCommand = 'scene' | 'stream' | 'record' | 'replay' | 'mute';

@Component({
  selector: 'app-button-editor-dialog',
  imports: [ColorPickerComponent, NgTemplateOutlet, ReactiveFormsModule],
  changeDetection: ChangeDetectionStrategy.Eager,
  templateUrl: './button-editor-dialog.component.html',
})
export class ButtonEditorDialogComponent implements OnInit, OnDestroy {
  private readonly layout = inject(ButtonLayoutService);
  private readonly remote = inject(RemoteService);
  protected readonly i18n = inject(TranslationService);

  readonly targetId = input<string | null>(null);
  /** Vorbelegung eines neuen Buttons, z. B. aus einer Makro-Aufnahme. */
  readonly initialSteps = input<readonly MacroStep[]>([]);
  readonly closed = output<void>();

  protected readonly icons = REMOTE_ICONS;
  protected readonly iconPaths = REMOTE_ICON_PATHS;
  protected readonly keyGroups = computed(() => keyGroups(this.i18n.language()));
  protected readonly keyLabel = keyLabel;
  protected readonly maxKeysPerStep = MAX_HOTKEY_KEYS;
  protected readonly maxSteps = MAX_MACRO_STEPS;
  protected readonly maxDelayMs = MAX_MACRO_DELAY_MS;
  protected readonly maxLabelLength = MAX_LABEL_LENGTH;
  protected readonly maxAppNameLength = MAX_APP_NAME_LENGTH;
  protected readonly minGain = VOICEMEETER_MIN_GAIN;
  protected readonly maxGain = VOICEMEETER_MAX_GAIN;

  protected readonly isEditing = signal(false);
  /** true, wenn ein eingebauter Button nur betrachtet wird: Icon/Ablauf sind fest im Code
   *  definiert und lassen sich hier nicht speichern. */
  protected readonly isReadOnly = signal(false);
  protected readonly steps = signal<readonly MacroStep[]>([]);

  protected readonly stepType = signal<StepType>('keys');
  protected readonly pendingKeys = signal<readonly string[]>([]);
  protected readonly pendingText = signal('');
  protected readonly pendingMouseButton = signal<'left' | 'right'>('left');
  protected readonly pendingDelayMs = signal(0);

  // Voicemeeter-Schritte gibt es nur, wenn der PC es installiert hat; die Kanalnamen kommen aus
  // derselben Meldung wie im Tab "Mixer", solange der Editor offen ist.
  protected readonly voicemeeterAvailable = this.remote.voicemeeterAvailable;
  protected readonly voicemeeterChannels = computed(
    () => this.remote.voicemeeter()?.channels ?? [],
  );
  protected readonly pendingVoicemeeterChannel = signal('');
  protected readonly pendingVoicemeeterSwitch = signal('Mute');
  protected readonly pendingVoicemeeterGain = signal(0);
  protected readonly voicemeeterSwitches = computed(() =>
    this.pendingVoicemeeterChannel().startsWith('Strip[')
      ? ['Mute', 'Gain', ...(this.remote.voicemeeter()?.routes ?? [])]
      : ['Mute', 'Gain'],
  );
  private watchingVoicemeeter = false;

  // App-Schritte treffen die App per Name; die Vorschlaege sind die Apps, die gerade Ton ausgeben.
  protected readonly appStepsSupported = this.remote.mixerSupported;
  // "Oeffnen" kann auch der Android-Server, nur die Lautstaerke einzelner Apps nicht.
  protected readonly launchSupported = computed(() => this.remote.serverPlatform() !== null);
  protected readonly launchNameKey = computed(() =>
    this.remote.serverPlatform() === 'android'
      ? 'buttonEditor.launch.name.android'
      : 'buttonEditor.launch.name',
  );
  protected readonly appNames = computed(() => [
    ...new Set(
      (this.remote.apps()?.apps ?? []).filter((app) => app.id !== 'system').map((app) => app.name),
    ),
  ]);
  protected readonly pendingAppName = signal('');
  protected readonly appSettings = ['Mute', 'Volume'] as const;
  protected readonly pendingAppSetting = signal<'Mute' | 'Volume'>('Mute');
  protected readonly pendingAppVolume = signal(50);
  private watchingApps = false;

  // Starten: eine App aus der Liste des PCs (Startmenue bzw. .desktop-Dateien) oder eine Webseite.
  protected readonly launchApps = signal<readonly string[]>([]);
  protected readonly pendingLaunchKind = signal<'app' | 'url'>('app');
  protected readonly pendingLaunchName = signal('');
  protected readonly pendingLaunchUrl = signal('');

  // OBS-Schritte gibt es nur, wo /health OBS meldet; Szenen- und Quellennamen kommen aus derselben
  // Meldung wie im Tab "OBS", solange der Editor offen ist. Getippt werden darf trotzdem, falls
  // OBS gerade nicht laeuft.
  protected readonly obsAvailable = this.remote.obsAvailable;
  protected readonly obsCommands: readonly ObsCommand[] = [
    'scene',
    'stream',
    'record',
    'replay',
    'mute',
  ];
  protected readonly pendingObsCommand = signal<ObsCommand>('scene');
  protected readonly pendingObsName = signal('');
  protected readonly maxObsNameLength = MAX_OBS_NAME_LENGTH;
  protected readonly obsNames = computed(() =>
    this.pendingObsCommand() === 'scene'
      ? (this.remote.obs()?.scenes ?? [])
      : (this.remote.obs()?.inputs ?? []).map((input) => input.name),
  );
  private watchingObs = false;

  // Home-Assistant-Schritte gibt es nur, wo der PC damit verbunden ist. null: antwortet nicht.
  protected readonly homeAvailable = this.remote.homeAssistantAvailable;
  protected readonly homeEntities = signal<readonly HomeAssistantEntity[] | null | undefined>(
    undefined,
  );
  protected readonly pendingHomeId = signal('');
  protected readonly homeModes = computed<readonly (SwitchMode | 'brightness')[]>(() =>
    this.pendingHomeId().startsWith('light.')
      ? [...this.switchModes, 'brightness']
      : this.switchModes,
  );
  protected readonly pendingHomeMode = signal<SwitchMode | 'brightness'>('toggle');
  /** Szenen und Skripte werden nur gestartet. */
  protected readonly homeStartsOnly = computed(() => startsOnly(this.pendingHomeId()));

  // PC-Schritte wie im Tab "PC"; der Linux-Server kann davon nur das Ausgabegeraet, Sperren und die
  // Meldung ans Handy.
  protected readonly pcStepsSupported = this.remote.mixerSupported;
  protected readonly pcCommands = computed<readonly PcCommand[]>(() =>
    this.remote.serverPlatform() === 'windows'
      ? [
          'audioOutput',
          'displayMode',
          'brightness',
          'powerMode',
          'micMute',
          'lock',
          'displayOff',
          'notifyDevices',
        ]
      : ['audioOutput', 'lock', 'notifyDevices'],
  );
  protected readonly pendingPcCommand = signal<PcCommand>('audioOutput');
  protected readonly outputNames = computed(() => [
    ...new Set((this.remote.apps()?.outputs ?? []).map((output) => output.name)),
  ]);
  protected readonly pendingOutputName = signal('');
  protected readonly maxOutputNameLength = MAX_AUDIO_OUTPUT_NAME_LENGTH;
  protected readonly maxTextLength = MAX_MACRO_TEXT_LENGTH;
  protected readonly displayModes = DISPLAY_MODES;
  protected readonly pendingDisplayMode = signal<DisplayMode>('extend');
  protected readonly powerModes = POWER_MODES;
  protected readonly pendingPowerMode = signal<PowerMode>('balanced');
  protected readonly pendingBrightness = signal(50);

  // Stumm-Schalter von Voicemeeter, Apps, OBS und Mikrofon teilen sich die Auswahl.
  protected readonly pendingSwitchMode = signal<SwitchMode>('toggle');
  protected readonly switchModes: readonly SwitchMode[] = ['toggle', 'on', 'off'];

  protected readonly form = new FormGroup({
    label: new FormControl('', {
      nonNullable: true,
      validators: [Validators.required, Validators.maxLength(MAX_LABEL_LENGTH)],
    }),
    icon: new FormControl<RemoteIcon>('key', { nonNullable: true }),
  });

  protected readonly holdEnabled = signal(false);
  /** Halten geht nur mit genau einem Tastenschritt und nur am PC, nicht am Android-Server. */
  protected readonly holdPossible = computed(
    () =>
      !this.isReadOnly() &&
      this.remote.serverPlatform() !== 'android' &&
      (this.steps().length === 0
        ? this.stepType() === 'keys'
        : holdableAction(this.steps()) !== null),
  );
  protected readonly colorEnabled = signal(false);
  protected readonly colorValue = signal(DEFAULT_CUSTOM_COLOR);

  ngOnInit(): void {
    if (this.voicemeeterAvailable()) {
      this.watchingVoicemeeter = true;
      this.remote.watchVoicemeeter(true);
    }
    if (this.appStepsSupported()) {
      this.watchingApps = true;
      this.remote.watchApps(true);
    }
    if (this.launchSupported()) {
      void this.remote.readLaunchApps().then((apps) => this.launchApps.set(apps));
    }
    if (this.obsAvailable()) {
      this.watchingObs = true;
      this.remote.watchObs(true);
    }

    const id = this.targetId();

    if (id === null) {
      this.steps.set(this.initialSteps());
      return;
    }

    const button = this.layout.getButton(id);

    if (button === undefined) {
      return;
    }

    this.form.patchValue({ label: this.i18n.t(button.label), icon: button.icon });
    this.steps.set(resolveButtonSteps(button));
    this.holdEnabled.set(button.hold === true);

    const color = this.layout.getButtonColor(id);
    if (color !== null) {
      this.colorEnabled.set(true);
      this.colorValue.set(color);
    }

    if (isCustomButtonId(id)) {
      this.isEditing.set(true);
    } else {
      this.isReadOnly.set(true);
      this.form.disable();
    }
  }

  ngOnDestroy(): void {
    if (this.watchingVoicemeeter) {
      this.remote.watchVoicemeeter(false);
    }
    if (this.watchingApps) {
      this.remote.watchApps(false);
    }
    if (this.watchingObs) {
      this.remote.watchObs(false);
    }
  }

  protected setStepType(type: StepType): void {
    this.stepType.set(type);
    if (type === 'home' && !this.homeEntities()) {
      this.homeEntities.set(undefined);
      void this.remote
        .readHomeAssistantEntities()
        .then((entities) => this.homeEntities.set(entities));
    }
  }

  protected onVoicemeeterChannelChange(event: Event): void {
    this.pendingVoicemeeterChannel.set((event.target as HTMLSelectElement).value);
    this.pendingVoicemeeterSwitch.set('Mute');
  }

  protected voicemeeterSwitchLabel(name: string): string {
    return name === 'Mute' || name === 'Gain'
      ? this.i18n.t(`buttonEditor.voicemeeter.${name.toLowerCase()}`)
      : name;
  }

  protected onVoicemeeterGainInput(event: Event): void {
    const raw = (event.target as HTMLInputElement).valueAsNumber;
    this.pendingVoicemeeterGain.set(
      Number.isFinite(raw) ? clamp(Math.round(raw * 2) / 2, this.minGain, this.maxGain) : 0,
    );
  }

  protected selectObsCommand(command: ObsCommand): void {
    this.pendingObsCommand.set(command);
    this.pendingObsName.set('');
  }

  protected onObsNameInput(event: Event): void {
    this.pendingObsName.set((event.target as HTMLInputElement).value);
  }

  protected onHomeEntityChange(event: Event): void {
    this.pendingHomeId.set((event.target as HTMLSelectElement).value);
    this.pendingHomeMode.set('toggle');
  }

  protected homeModeLabel(mode: SwitchMode | 'brightness'): string {
    return this.i18n.t(
      mode === 'brightness' ? 'buttonEditor.home.brightness' : `buttonEditor.voicemeeter.${mode}`,
    );
  }

  protected onOutputNameInput(event: Event): void {
    this.pendingOutputName.set((event.target as HTMLInputElement).value);
  }

  protected onBrightnessInput(event: Event): void {
    const raw = (event.target as HTMLInputElement).valueAsNumber;
    this.pendingBrightness.set(Number.isFinite(raw) ? clamp(Math.round(raw), 0, 100) : 0);
  }

  protected onAppNameInput(event: Event): void {
    this.pendingAppName.set((event.target as HTMLInputElement).value);
  }

  protected onLaunchNameInput(event: Event): void {
    this.pendingLaunchName.set((event.target as HTMLInputElement).value);
  }

  protected onLaunchUrlInput(event: Event): void {
    this.pendingLaunchUrl.set((event.target as HTMLInputElement).value);
  }

  protected onAppVolumeInput(event: Event): void {
    const raw = (event.target as HTMLInputElement).valueAsNumber;
    this.pendingAppVolume.set(Number.isFinite(raw) ? clamp(Math.round(raw), 0, 100) : 0);
  }

  protected togglePendingKey(key: string): void {
    const current = this.pendingKeys();

    if (current.includes(key)) {
      this.pendingKeys.set(current.filter((selected) => selected !== key));
      return;
    }

    if (current.length >= this.maxKeysPerStep) {
      return;
    }

    this.pendingKeys.set([...current, key]);
  }

  protected isPendingKeySelected(key: string): boolean {
    return this.pendingKeys().includes(key);
  }

  protected isPendingKeyDisabled(key: string): boolean {
    return !this.isPendingKeySelected(key) && this.pendingKeys().length >= this.maxKeysPerStep;
  }

  protected toggleColorEnabled(): void {
    this.colorEnabled.update((enabled) => !enabled);
  }

  protected onPendingTextInput(event: Event): void {
    this.pendingText.set((event.target as HTMLInputElement).value);
  }

  protected onPendingDelayInput(event: Event): void {
    const raw = Number((event.target as HTMLInputElement).value);
    const clamped = Number.isFinite(raw)
      ? Math.min(Math.max(Math.round(raw), 0), this.maxDelayMs)
      : 0;
    this.pendingDelayMs.set(clamped);
  }

  protected pendingAction(): RemoteAction | null {
    switch (this.stepType()) {
      case 'keys':
        return keysToAction(this.pendingKeys());

      case 'text': {
        const text = this.pendingText().trim();
        return text.length > 0 ? { type: 'text', text } : null;
      }

      case 'mouseClick':
        return { type: 'mouseClick', button: this.pendingMouseButton() };

      case 'voicemeeter': {
        const channel = this.pendingVoicemeeterChannel();
        const name = this.pendingVoicemeeterSwitch();
        const parameter = `${channel}.${name}`;
        const mode = this.pendingSwitchMode();
        if (channel === '' || !this.voicemeeterSwitches().includes(name)) {
          return null;
        }
        if (name === 'Gain') {
          return { type: 'voicemeeterParameter', parameter, value: this.pendingVoicemeeterGain() };
        }
        return mode === 'toggle'
          ? { type: 'voicemeeterParameter', parameter }
          : { type: 'voicemeeterParameter', parameter, value: mode === 'on' ? 1 : 0 };
      }

      case 'app': {
        const name = this.pendingAppName().trim();
        const mode = this.pendingSwitchMode();
        if (name === '' || name.length > this.maxAppNameLength) {
          return null;
        }
        if (this.pendingAppSetting() === 'Volume') {
          return { type: 'appVolume', name, volume: this.pendingAppVolume() };
        }
        return mode === 'toggle'
          ? { type: 'appVolume', name }
          : { type: 'appVolume', name, muted: mode === 'on' };
      }

      case 'launch': {
        if (this.pendingLaunchKind() === 'url') {
          const url = normalizeLaunchUrl(this.pendingLaunchUrl());
          return url === null ? null : { type: 'launch', url };
        }
        const name = this.pendingLaunchName().trim();
        return name === '' || name.length > this.maxAppNameLength ? null : { type: 'launch', name };
      }

      case 'obs':
        return this.pendingObsAction();

      case 'pc':
        return this.pendingPcAction();

      case 'home':
        return this.pendingHomeAction();
    }
  }

  private pendingHomeAction(): RemoteAction | null {
    const entity = this.homeEntities()?.find((known) => known.id === this.pendingHomeId());
    if (entity === undefined) {
      return null;
    }
    const target = {
      type: 'homeAssistant' as const,
      id: entity.id,
      name: entity.name.slice(0, MAX_APP_NAME_LENGTH),
    };
    const mode = this.pendingHomeMode();
    if (mode === 'brightness') {
      return { ...target, value: Math.max(1, this.pendingBrightness()) };
    }
    return mode === 'toggle' || startsOnly(entity.id) ? target : { ...target, mode };
  }

  private pendingPcAction(): RemoteAction | null {
    const command = this.pendingPcCommand();

    switch (command) {
      case 'audioOutput': {
        const name = this.pendingOutputName().trim();
        return name === '' || name.length > this.maxOutputNameLength
          ? null
          : { type: command, name };
      }
      case 'displayMode':
        return { type: command, mode: this.pendingDisplayMode() };
      case 'powerMode':
        return { type: command, mode: this.pendingPowerMode() };
      case 'brightness':
        return { type: command, value: this.pendingBrightness() };
      case 'micMute': {
        const mode = this.pendingSwitchMode();
        return mode === 'toggle' ? { type: command } : { type: command, muted: mode === 'on' };
      }
      case 'lock':
      case 'displayOff':
        return { type: command };
      case 'notifyDevices': {
        const text = this.pendingText().trim();
        return text === '' ? null : { type: command, text };
      }
    }
  }

  // An/Aus heisst bei Stream und Aufnahme Starten/Stoppen; Umschalten laesst den Modus weg.
  private pendingObsAction(): RemoteAction | null {
    const mode = this.pendingSwitchMode();
    const outputMode = mode === 'toggle' ? undefined : mode === 'on' ? 'start' : 'stop';
    const name = this.pendingObsName().trim();
    const validName = name !== '' && name.length <= this.maxObsNameLength;

    switch (this.pendingObsCommand()) {
      case 'scene':
        return validName ? { type: 'obsScene', name } : null;
      case 'stream':
        return outputMode === undefined
          ? { type: 'obsStream' }
          : { type: 'obsStream', mode: outputMode };
      case 'record':
        return outputMode === undefined
          ? { type: 'obsRecord' }
          : { type: 'obsRecord', mode: outputMode };
      case 'replay':
        return { type: 'obsReplay', mode: 'save' };
      case 'mute':
        if (!validName) {
          return null;
        }
        return mode === 'toggle'
          ? { type: 'obsMute', name }
          : { type: 'obsMute', name, muted: mode === 'on' };
    }
  }

  protected canAddStep(): boolean {
    return this.pendingAction() !== null && this.steps().length < this.maxSteps;
  }

  protected addStep(): void {
    const action = this.pendingAction();

    if (action === null || this.steps().length >= this.maxSteps) {
      return;
    }

    this.steps.update((current) => [...current, { action, delayMs: this.pendingDelayMs() }]);
    this.pendingKeys.set([]);
    this.pendingText.set('');
    this.pendingDelayMs.set(0);
  }

  protected removeStep(index: number): void {
    this.steps.update((current) => current.filter((_, i) => i !== index));
  }

  protected moveStep(index: number, direction: -1 | 1): void {
    const current = this.steps();
    const target = index + direction;

    if (target < 0 || target >= current.length) {
      return;
    }

    const next = [...current];
    [next[index], next[target]] = [next[target], next[index]];
    this.steps.set(next);
  }

  protected describeStep(action: RemoteAction): string {
    switch (action.type) {
      case 'key':
        return this.i18n.t('buttonEditor.describeStep.key', {
          key: this.i18n.t(keyLabel(action.keys[0])),
        });

      case 'hotkey':
        return this.i18n.t('buttonEditor.describeStep.hotkey', {
          keys: action.keys.map((key) => this.i18n.t(keyLabel(key))).join(' + '),
        });

      case 'text':
        return `Text: "${truncate(action.text, MAX_TEXT_STEP_PREVIEW_LENGTH)}"`;

      case 'mouseClick':
        return action.button === 'left'
          ? this.i18n.t('buttonEditor.describeStep.mouseLeft')
          : this.i18n.t('buttonEditor.describeStep.mouseRight');

      case 'voicemeeterParameter': {
        const [id, name] = action.parameter.split('.');
        const value = action.value ?? 0;
        return this.i18n.t('buttonEditor.describeStep.voicemeeter', {
          channel: this.voicemeeterChannels().find((channel) => channel.id === id)?.name ?? id,
          switch: this.voicemeeterSwitchLabel(name),
          mode:
            name === 'Gain'
              ? `${value > 0 ? '+' : ''}${this.i18n.number(value)} dB`
              : this.switchModeLabel(action.value === undefined ? undefined : action.value === 1),
        });
      }

      case 'appVolume':
        return this.i18n.t('buttonEditor.describeStep.app', {
          name: action.name ?? action.id ?? '',
          change:
            action.volume !== undefined
              ? `${action.volume} %`
              : `${this.i18n.t('buttonEditor.voicemeeter.mute')} ${this.switchModeLabel(action.muted)}`,
        });

      case 'launch':
        return this.i18n.t('buttonEditor.describeStep.launch', {
          target: action.name ?? action.url ?? '',
        });

      case 'homeAssistant':
        return this.i18n.t('buttonEditor.describeStep.home', {
          name: action.name ?? action.id,
          change:
            action.value !== undefined
              ? `${action.value} %`
              : startsOnly(action.id)
                ? this.i18n.t('buttonEditor.home.start')
                : this.switchModeLabel(
                    action.mode === undefined ? undefined : action.mode === 'on',
                  ),
        });

      case 'obsScene':
        return this.i18n.t('buttonEditor.describeStep.obsScene', { name: action.name });

      case 'obsMute':
        return this.i18n.t('buttonEditor.describeStep.obsMute', {
          name: action.name,
          mode: this.switchModeLabel(action.muted),
        });

      case 'obsReplay':
        return action.mode === 'save'
          ? this.i18n.t('buttonEditor.describeStep.obsReplaySave')
          : this.i18n.t('buttonEditor.describeStep.obsOutput', {
              output: this.i18n.t('obs.replay'),
              mode: this.switchModeLabel(outputModeOn(action.mode)),
            });

      case 'obsStream':
      case 'obsRecord':
      case 'obsVirtualCam':
        return this.i18n.t('buttonEditor.describeStep.obsOutput', {
          output: this.i18n.t(
            { obsStream: 'obs.live', obsRecord: 'obs.rec', obsVirtualCam: 'obs.virtualCam' }[
              action.type
            ],
          ),
          mode:
            action.mode === 'pause' || action.mode === 'resume' || action.mode === 'togglePause'
              ? this.i18n.t(action.mode === 'resume' ? 'obs.resumeRecord' : 'obs.pauseRecord')
              : this.switchModeLabel(outputModeOn(action.mode)),
        });

      case 'lock':
      case 'displayOff':
        return this.i18n.t(`buttonEditor.pc.${action.type}`);

      case 'notifyDevices':
        return this.describePcStep(
          action.type,
          `"${truncate(action.text, MAX_TEXT_STEP_PREVIEW_LENGTH)}"`,
        );

      case 'audioOutput':
        return this.describePcStep(action.type, action.name ?? action.id ?? '');

      case 'displayMode':
        return this.describePcStep(action.type, this.i18n.t(`stats.displayMode.${action.mode}`));

      case 'powerMode':
        return this.describePcStep(action.type, this.i18n.t(`stats.powerMode.${action.mode}`));

      case 'brightness':
        return this.describePcStep(action.type, `${action.value} %`);

      case 'micMute':
        return this.describePcStep(action.type, this.switchModeLabel(action.muted));

      default:
        return '';
    }
  }

  private describePcStep(command: PcCommand, value: string): string {
    return `${this.i18n.t(`buttonEditor.pc.${command}`)}: ${value}`;
  }

  private switchModeLabel(on: boolean | undefined): string {
    const mode: SwitchMode = on === undefined ? 'toggle' : on ? 'on' : 'off';
    return this.i18n.t(`buttonEditor.voicemeeter.${mode}`);
  }

  protected canSave(): boolean {
    // Bei eingebauten Buttons ist das Formular (Beschriftung/Symbol/Schritte) gesperrt und
    // damit per Definition "invalid" - dort zaehlt nur, ob ueberhaupt etwas zu speichern da ist.
    if (this.isReadOnly()) {
      return true;
    }

    return this.steps().length > 0 && this.form.valid;
  }

  protected close(): void {
    this.closed.emit();
  }

  protected save(): void {
    const id = this.targetId();
    const color = this.colorEnabled() ? this.colorValue() : null;

    if (this.isReadOnly()) {
      // Eingebaute Buttons haben keine eigene Definition zum Bearbeiten - nur ihre Platzierung
      // trägt eine Farbe.
      if (id !== null) {
        this.layout.setButtonColor(id, color);
      }
      this.closed.emit();
      return;
    }

    this.form.markAllAsTouched();
    const steps = this.steps();

    if (this.form.invalid || steps.length === 0) {
      return;
    }

    const draft = {
      label: this.form.controls.label.value.trim(),
      icon: this.form.controls.icon.value,
      steps,
      hold: this.holdEnabled(),
      color,
    };

    const saved =
      id === null ? this.layout.addCustomButton(draft) : this.layout.updateCustomButton(id, draft);

    if (saved) {
      this.closed.emit();
    }
  }

  protected delete(): void {
    const id = this.targetId();

    if (id === null) {
      return;
    }

    this.layout.deleteCustomButton(id);
    this.closed.emit();
  }

  protected hasLabelError(): boolean {
    const control = this.form.controls.label;
    return control.invalid && (control.dirty || control.touched);
  }
}

function outputModeOn(mode: string | undefined): boolean | undefined {
  return mode === 'start' ? true : mode === 'stop' ? false : undefined;
}

function clamp(value: number, min: number, max: number): number {
  return Math.min(Math.max(value, min), max);
}

function truncate(text: string, maxLength: number): string {
  return text.length > maxLength ? `${text.slice(0, maxLength)}…` : text;
}

function startsOnly(entityId: string): boolean {
  return entityId.startsWith('scene.') || entityId.startsWith('script.');
}
