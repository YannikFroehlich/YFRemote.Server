import {
  AccessMessage,
  ClipboardPushMessage,
  FileOfferMessage,
  GamepadRumbleMessage,
  MediaStatusMessage,
  PcNotificationMessage,
  ShutdownTimerMessage,
  SystemStatsMessage,
  VoicemeeterMessage,
  AppVolumesMessage,
  ForegroundAppMessage,
  ObsMessage,
  ScreenCursorMessage,
} from './remote.models';

// Pruefung der Nachrichten vom Server: nur was hier durchkommt, erreicht den RemoteService.

export function parseJson(rawMessage: string): unknown {
  try {
    return JSON.parse(rawMessage);
  } catch {
    return null;
  }
}

export function isRumbleMessage(value: unknown): value is GamepadRumbleMessage {
  const message = value as Partial<GamepadRumbleMessage> | null;
  return (
    message?.type === 'rumble' &&
    typeof message.largeMotor === 'number' &&
    typeof message.smallMotor === 'number'
  );
}

export function isMediaStatusMessage(value: unknown): value is MediaStatusMessage {
  const message = value as Partial<MediaStatusMessage> | null;
  const optional = (field: unknown, type: string) => field === undefined || typeof field === type;
  return (
    message?.type === 'media' &&
    optional(message.volume, 'number') &&
    typeof message.muted === 'boolean' &&
    optional(message.title, 'string') &&
    optional(message.artist, 'string') &&
    typeof message.playing === 'boolean' &&
    optional(message.position, 'number') &&
    optional(message.duration, 'number') &&
    optional(message.canSeek, 'boolean') &&
    optional(message.coverId, 'string')
  );
}

// Data-URL statt Blob-URL: nichts freizugeben, wenn das Cover wechselt. In Stuecken, weil
// String.fromCharCode nur begrenzt viele Argumente nimmt.
export async function toDataUrl(response: Response): Promise<string> {
  const bytes = new Uint8Array(await response.arrayBuffer());
  let binary = '';
  for (let offset = 0; offset < bytes.length; offset += 0x8000) {
    binary += String.fromCharCode(...bytes.subarray(offset, offset + 0x8000));
  }
  return `data:${response.headers.get('Content-Type') ?? 'image/png'};base64,${btoa(binary)}`;
}

export function isAccessMessage(value: unknown): value is AccessMessage {
  const message = value as Partial<AccessMessage> | null;
  return (
    message?.type === 'access' &&
    typeof message.mediaOnly === 'boolean' &&
    (message.permissions === undefined || Array.isArray(message.permissions))
  );
}

export function isShutdownTimerMessage(value: unknown): value is ShutdownTimerMessage {
  const message = value as Partial<ShutdownTimerMessage> | null;
  return (
    message?.type === 'shutdownTimer' &&
    (message.remainingSeconds === undefined || typeof message.remainingSeconds === 'number') &&
    (message.action === undefined ||
      message.action === 'shutdown' ||
      message.action === 'sleep' ||
      message.action === 'displayOff')
  );
}

export function isClipboardPushMessage(value: unknown): value is ClipboardPushMessage {
  const message = value as Partial<ClipboardPushMessage> | null;
  return (
    message?.type === 'clipboard' &&
    (typeof message.text === 'string' || typeof message.imageId === 'string')
  );
}

export function isForegroundAppMessage(value: unknown): value is ForegroundAppMessage {
  const message = value as Partial<ForegroundAppMessage> | null;
  return (
    message?.type === 'foregroundApp' && (message.name === null || typeof message.name === 'string')
  );
}

export function isPcNotificationMessage(value: unknown): value is PcNotificationMessage {
  const message = value as Partial<PcNotificationMessage> | null;
  return (
    message?.type === 'notification' &&
    typeof message.id === 'number' &&
    typeof message.app === 'string' &&
    typeof message.title === 'string' &&
    typeof message.text === 'string'
  );
}

export function isSystemStatsMessage(value: unknown): value is SystemStatsMessage {
  const message = value as Partial<SystemStatsMessage> | null;
  const optionalNumber = (field: unknown) => field === undefined || typeof field === 'number';
  return (
    message?.type === 'systemStats' &&
    optionalNumber(message.cpuLoad) &&
    optionalNumber(message.cpuTemperature) &&
    optionalNumber(message.gpuLoad) &&
    optionalNumber(message.gpuTemperature) &&
    typeof message.memoryUsedMb === 'number' &&
    typeof message.memoryTotalMb === 'number' &&
    optionalNumber(message.batteryLevel) &&
    (message.batteryCharging === undefined || typeof message.batteryCharging === 'boolean') &&
    optionalNumber(message.batteryTemperature) &&
    optionalNumber(message.netDownKbps) &&
    optionalNumber(message.netUpKbps) &&
    (message.drives === undefined || Array.isArray(message.drives))
  );
}

export function isVoicemeeterMessage(value: unknown): value is VoicemeeterMessage {
  const message = value as Partial<VoicemeeterMessage> | null;
  if (message?.type !== 'voicemeeter') {
    return false;
  }

  const channels = message.channels as unknown;
  const routes = message.routes as unknown;
  return (
    (channels === undefined ||
      (Array.isArray(channels) &&
        channels.every(
          (channel) =>
            typeof channel?.id === 'string' &&
            typeof channel.name === 'string' &&
            typeof channel.muted === 'boolean' &&
            typeof channel.gain === 'number',
        ))) &&
    (routes === undefined ||
      (Array.isArray(routes) && routes.every((route) => typeof route === 'string')))
  );
}

const OBS_STATES: ReadonlySet<unknown> = new Set([
  'connected',
  'offline',
  'disabled',
  'authFailed',
]);

// Die Formen, die der Windows-Server meldet (WindowsScreenCapture.CursorShapes); nur sie landen in
// `cursor`, nichts wie url(...).
const SCREEN_CURSOR_SHAPES: ReadonlySet<string> = new Set([
  'default',
  'text',
  'wait',
  'crosshair',
  'nwse-resize',
  'nesw-resize',
  'ew-resize',
  'ns-resize',
  'move',
  'not-allowed',
  'pointer',
  'progress',
  'help',
]);

export function isScreenCursorMessage(value: unknown): value is ScreenCursorMessage {
  const message = value as Partial<ScreenCursorMessage> | null;
  return (
    message?.type === 'screenCursor' &&
    typeof message.shape === 'string' &&
    SCREEN_CURSOR_SHAPES.has(message.shape)
  );
}

export function isObsMessage(value: unknown): value is ObsMessage {
  const message = value as Partial<ObsMessage> | null;
  const scenes = message?.scenes as unknown;
  const inputs = message?.inputs as unknown;
  const sources = message?.sources as unknown;
  return (
    message?.type === 'obs' &&
    OBS_STATES.has(message.state) &&
    typeof message.streaming === 'boolean' &&
    typeof message.recording === 'boolean' &&
    typeof message.recordPaused === 'boolean' &&
    (message.currentScene === undefined || typeof message.currentScene === 'string') &&
    [message.streamSeconds, message.recordSeconds].every(
      (seconds) => seconds === undefined || typeof seconds === 'number',
    ) &&
    [message.replayBuffer, message.virtualCam].every(
      (active) => active === undefined || typeof active === 'boolean',
    ) &&
    (scenes === undefined ||
      (Array.isArray(scenes) && scenes.every((scene) => typeof scene === 'string'))) &&
    (inputs === undefined ||
      (Array.isArray(inputs) &&
        inputs.every(
          (input) =>
            typeof input?.name === 'string' &&
            typeof input.muted === 'boolean' &&
            typeof input.volume === 'number',
        ))) &&
    (sources === undefined ||
      (Array.isArray(sources) &&
        sources.every(
          (source) =>
            typeof source?.id === 'number' &&
            typeof source.name === 'string' &&
            typeof source.enabled === 'boolean',
        )))
  );
}

export function isAppVolumesMessage(value: unknown): value is AppVolumesMessage {
  const message = value as Partial<AppVolumesMessage> | null;
  const apps = message?.apps as unknown;
  const outputs = message?.outputs as unknown;
  return (
    message?.type === 'apps' &&
    Array.isArray(apps) &&
    apps.every(
      (app) =>
        typeof app?.id === 'string' &&
        typeof app.name === 'string' &&
        typeof app.volume === 'number' &&
        typeof app.muted === 'boolean',
    ) &&
    (outputs === undefined ||
      (Array.isArray(outputs) &&
        outputs.every(
          (output) =>
            typeof output?.id === 'string' &&
            typeof output.name === 'string' &&
            typeof output.default === 'boolean',
        )))
  );
}

export function isFileOfferMessage(value: unknown): value is FileOfferMessage {
  const message = value as Partial<FileOfferMessage> | null;
  return (
    message?.type === 'fileOffer' &&
    typeof message.id === 'string' &&
    typeof message.name === 'string' &&
    typeof message.size === 'number'
  );
}
