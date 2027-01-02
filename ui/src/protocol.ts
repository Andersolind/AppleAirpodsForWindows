import type { IconName } from './icons';

export type DeviceId = string;
export type Battery = { pct: number; charging: boolean } | null;
export type Batteries = {
  left: Battery;
  right: Battery;
  case: Battery;
  headphone: Battery;
};
export type Ear = 'inEar' | 'out' | 'inCase' | 'disconnected' | null;
export type EarState = { left: Ear; right: Ear };
export type Art = 'pro' | 'airpods4' | 'airpods' | 'max';
export type Capability =
  | 'listeningMode'
  | 'adaptive'
  | 'earDetection'
  | 'conversationAwareness'
  | 'oneBudAnc'
  | 'personalizedVolume'
  | 'allowOff'
  | 'micSide'
  | 'pressSpeed'
  | 'holdDuration'
  | 'toneVolume'
  | 'hearingAid'
  | 'mediaAssist'
  | 'heartRate'
  | 'singleBattery'
  | 'noStereoMic'
  | 'hdVoice';
export type Conn =
  | 'connected'
  | 'connecting'
  | 'reconnecting'
  | 'notConnected'
  | 'elsewhere'
  | 'attachFailed';
export type MicMode = 'standard' | 'voiceIsolation' | 'wideSpectrum';
type HostSettings = {
  disableHandsFree: boolean;
  // Low audio latency (sound) and low mic latency.
  lowLatency: boolean;
  lowLatencyMic: boolean;
  micMode: MicMode;
  duckPercent: number;
  // Applies only where the caps contain 'hdVoice'.
  hdVoice: boolean;
};
export type MicSlot = 'mode' | 'enhancement';
type StageLoad = 'loading' | 'ready' | 'failed';
export type Weight = 'light' | 'medium' | 'heavy' | 'veryHeavy';
export type MicOption = {
  id: string;
  name: string;
  weight: Weight;
  threads: number;
  mmacs: number;
  latencyMs: number;
};
export type MicCatalog = {
  standard: MicOption[];
  voiceIsolation: MicOption[];
  wideSpectrum: MicOption[];
  enhancement: MicOption[];
};
export type MicConfig = {
  modes: MicMode[];
  models: Record<MicMode, string>;
  enhancement: string | null;
  // Wide Spectrum lets static through instead of muting it.
  keepStatic: boolean;
};
export type StemMode =
  'off' | 'noiseCancellation' | 'transparency' | 'adaptive';
export type Device = {
  id: DeviceId;
  name: string;
  model: string;
  art: Art;
  caps: Capability[];
  conn: Conn;
  hasKeys: boolean;
  batteries: Batteries | null;
  host: HostSettings;
  stemModes: StemMode[];
  saved: Saved;
};
export type ListeningMode =
  'off' | 'noiseCancellation' | 'transparency' | 'adaptive';
export type MicSide = 'automatic' | 'left' | 'right';
export type PressSpeed = 'default' | 'slower' | 'slowest';
export type HoldDuration = 'default' | 'shorter' | 'shortest';
export type HeartRate =
  'off' | 'starting' | 'streaming' | 'noReading' | 'failed';
type Settings = {
  earDetection: boolean | null;
  conversationAwareness: boolean | null;
  personalizedVolume: boolean | null;
  oneBudAnc: boolean | null;
  allowOff: boolean | null;
  micSide: MicSide | null;
  pressSpeed: PressSpeed | null;
  holdDuration: HoldDuration | null;
  toneVolume: number | null;
  hearingAidEnrolled: boolean | null;
  hearingAidEnabled: boolean;
  mediaAssistCalls: boolean | null;
  mediaAssistMedia: boolean | null;
};
type Saved = Settings & { listeningMode: ListeningMode | null };
export type State = Settings & {
  battery: Batteries;
  ear: EarState;
  listeningMode: ListeningMode | null;
  heartRate: HeartRate;
  heartRateBpm: number | null;
  caps: Capability[];
  checking: boolean;
  ready: boolean;
};
export type ToggleName =
  | 'earDetection'
  | 'conversationAwareness'
  | 'personalizedVolume'
  | 'oneBudAnc'
  | 'allowOff';
export type Theme = 'light' | 'dark' | 'auto';
export type AccentRamp = {
  accent: string;
  dark1: string;
  dark2: string;
  dark3: string;
  light1: string;
  light2: string;
  light3: string;
};
export type Language = { code: string; originalName: string; engName: string };
export type MicStatus =
  'notActive' | 'starting' | 'live' | 'problem' | 'unsupported';
export type ToastId =
  | 'noResponse'
  | 'connectFailed'
  | 'bluetoothOff'
  | 'micFailed'
  | 'liveListenFailed'
  | 'recordingFailed'
  | 'lowLatencyFailed'
  | 'handsFreeFailed'
  | 'disconnectFailed'
  | 'micModelFailed'
  | 'micModeStopped'
  | 'settingsReset'
  | 'serviceDown'
  | 'restartToFinish'
  | 'bluetoothNative'
  | 'updateFailed';
/* `ready` means downloaded, installed on the next WPods start; `checked` is true once one check has finished;
   `dismissed` is the version whose update note the user hid. */
export type UpdateInfo = {
  version: string;
  available: string | null;
  status: 'idle' | 'checking' | 'downloading' | 'ready' | 'installing';
  checked: boolean;
  auto: boolean;
  dismissed: string | null;
};
// battery: no offer, the case of a connected pair was opened.
export type OfferState =
  'offer' | 'connecting' | 'connected' | 'failed' | 'battery';
export type Offer = {
  id: DeviceId;
  name: string;
  art: Art;
  batteries: Batteries;
  state: OfferState;
};

type Labels = { labels: Record<string, string>; lang: string; rtl: boolean };
type Prefs = {
  theme: Theme;
  useAccent: boolean;
  accent: AccentRamp | null;
  visible: boolean;
};

// file: the one being written, or the last saved. raw: as captured, without 0.4.7's noise reduction.
export type Recording = {
  state: 'off' | 'starting' | 'on';
  seconds: number;
  file: string | null;
  failed: boolean;
  raw: boolean;
  format: SampleFormat;
};
export type SampleFormat = 'pcm16' | 'pcm24' | 'float32';
type RecordingFile = {
  file: string;
  samples: number;
  format: SampleFormat;
  bytes: number;
};
// Levels in dBFS (-120: silence), dc in percent of full scale.
export type RecordingInfo = RecordingFile & {
  peak: number;
  rms: number;
  lufs: number | null;
  floor: number;
  clipped: number;
  dc: number;
};
// The studio page's data. Waveforms and audio are base64 of 16-bit little-endian values; a waveform has lowest and
// highest value per column.
export type StudioMessage =
  | {
      type: 'levels';
      columns: string;
      rms: number;
      peak: number;
      clipped: number;
    }
  | { type: 'recordings'; recordings: RecordingFile[] }
  // null: the file is gone or not one of WPods' formats.
  | { type: 'recordingInfo'; file: string; info: RecordingInfo | null }
  | { type: 'peaks'; file: string; from: number; to: number; data: string }
  | { type: 'audio'; code: string; data: string };

export type SpectrumSource = 'mic' | 'processed' | 'playback';
// bands: base64, one byte per logarithmic band from 50 Hz to 24 kHz, half dB steps from -100 dBFS. static: detected and muted.
export type SpectrumReading = {
  source: SpectrumSource;
  bands: string;
  rms: number;
  peak: number;
  hz: number;
  static: boolean;
};

type MixerFlow = 'input' | 'output';
type MixerState = 'active' | 'disabled' | 'notPresent' | 'unplugged';
export type MixerDevice = {
  id: string;
  name: string;
  flow: MixerFlow;
  state: MixerState;
  on: boolean;
  // 0..100, kept while not picked.
  volume: number;
};
// Devices: inputs first, then outputs; in each, active ones first, then by name. Off: nothing plays, picks stay.
export type Mixer = {
  devices: MixerDevice[];
  enabled: boolean;
  hideDisconnected: boolean;
  hideDisabled: boolean;
  liveListen: boolean;
  // The mic Live Listen plays or would play.
  liveListenMic: string | null;
};

export type HotkeyAction =
  | 'noise.cycle'
  | 'noise.off'
  | 'noise.transparency'
  | 'noise.adaptive'
  | 'noise.noiseCancellation'
  | 'mic.cycle'
  | 'mic.standard'
  | 'mic.voiceIsolation'
  | 'mic.wideSpectrum'
  | 'mixer.on'
  | 'mixer.off'
  | 'lowLatency.on'
  | 'lowLatency.off'
  | 'lowLatencyMic.on'
  | 'lowLatencyMic.off'
  | 'handsFree.on'
  | 'handsFree.off'
  | 'conversation.on'
  | 'conversation.off'
  | 'hearingAid.on'
  | 'hearingAid.off'
  | 'mediaAssist.on'
  | 'mediaAssist.off'
  | 'connection.on'
  | 'connection.off'
  | 'record.toggle'
  | 'window.toggle';
export type HotkeyStatus = 'ok' | 'toggle' | 'conflict' | 'taken' | 'reserved';
// vk: Windows virtual-key code; mods: Alt 1, Ctrl 2, Shift 4, Win 8. `char` labels layout-dependent punctuation keys.
export type Shortcut = { vk: number; mods: number };
export type HotkeyItem = Shortcut & {
  action: HotkeyAction;
  char: string | null;
  status: HotkeyStatus;
  with: HotkeyAction[];
};
export type Hotkeys = { sounds: boolean; items: HotkeyItem[] };

export type OsdTone = 'on' | 'off' | 'mode' | 'fail' | 'pending';
export type OsdItem = {
  icon: IconName;
  title: string;
  detail: string;
  tone: OsdTone;
};

type CommonMessage =
  | ({ type: 'labels' } & Labels)
  | { type: 'prefs'; startup?: boolean; theme?: Theme; useAccent?: boolean }
  | { type: 'accent'; accent: AccentRamp | null }
  | { type: 'visibility'; visible: boolean };

type MainInit = { type: 'init' } & Labels &
  Prefs & {
    languages: Language[];
    language: string;
    windowsLanguageName: string;
    startup: boolean;
    showCasePopup: boolean;
    firstRun: boolean;
    adapterUnsupported: boolean;
    restartPending: boolean;
    update: UpdateInfo;
    devices: Device[];
    attached: DeviceId | null;
    selected: DeviceId | null;
    state: State | null;
    mic: MicStatus;
    micCatalog: MicCatalog;
    micConfig: MicConfig;
    mixer: Mixer;
    recording: Recording;
    hotkeys: Hotkeys;
  };

export type HostToMain =
  | CommonMessage
  | MainInit
  | { type: 'devices'; devices: Device[]; attached: DeviceId | null }
  | { type: 'state'; state: State | null }
  | { type: 'battery'; battery: Batteries }
  | { type: 'ear'; ear: EarState }
  | { type: 'listeningMode'; listeningMode: ListeningMode | null }
  | { type: 'settings'; settings: Partial<Settings> }
  | { type: 'heartRate'; heartRate: HeartRate; heartRateBpm: number | null }
  | { type: 'caps'; caps: Capability[] }
  | { type: 'checking'; checking: boolean; ready: boolean }
  | {
      type: 'hostSettings';
      id: DeviceId;
      host: HostSettings;
      handsFreeApplying: boolean;
    }
  | { type: 'mic'; status: MicStatus }
  | { type: 'micConfig'; config: MicConfig }
  | { type: 'micStage'; slot: MicSlot; id: string | null; state: StageLoad }
  | { type: 'mixer'; mixer: Mixer }
  | { type: 'recording'; recording: Recording }
  | StudioMessage
  | ({ type: 'spectrum' } & SpectrumReading)
  | { type: 'hotkeys'; hotkeys: Hotkeys }
  | { type: 'update'; update: UpdateInfo }
  | { type: 'adapter'; unsupported: boolean }
  | { type: 'restart'; pending: boolean }
  | { type: 'toast'; toast: ToastId; device: DeviceId | null; code?: string };

export type HostToPopup =
  | CommonMessage
  | ({ type: 'init' } & Labels & Prefs & { offers: Offer[] })
  | { type: 'offers'; offers: Offer[] }
  | { type: 'focus' };

export type MainToHost =
  | { type: 'ready'; page: 'main' }
  | { type: 'connect' | 'cancel' | 'disconnect' | 'reconnect'; id: DeviceId }
  | { type: 'setListeningMode'; mode: ListeningMode }
  | { type: 'setToggle'; name: ToggleName; value: boolean }
  | {
      type:
        | 'setHeartRate'
        | 'setHearingAid'
        | 'setLiveListen'
        | 'setKeepStatic'
        | 'setRecording'
        | 'setRecordRaw'
        // true while the studio page shows: levels are sent meanwhile.
        | 'setStudio'
        | 'setAccent'
        | 'setStartup'
        | 'setCasePopup'
        | 'setAutoUpdate'
        | 'setMixerEnabled'
        | 'setHotkeySounds'
        // true while a hotkey is being recorded: the host lets go of every hotkey meanwhile.
        | 'recordHotkey';
      value: boolean;
    }
  // The welcome page's content height in DIPs: the window opens at it.
  | { type: 'fitHeight'; height: number }
  // null clears the hotkey.
  | { type: 'setHotkey'; name: HotkeyAction; value: Shortcut | null }
  | { type: 'setMediaAssist'; name: 'calls' | 'media'; value: boolean }
  | { type: 'setMicSide'; side: MicSide }
  | { type: 'setPressSpeed'; value: PressSpeed }
  | { type: 'setHoldDuration'; value: HoldDuration }
  | { type: 'setToneVolume'; value: number }
  | {
      type: 'setHostSetting';
      id: DeviceId;
      name: 'disableHandsFree' | 'lowLatency' | 'lowLatencyMic' | 'hdVoice';
      value: boolean;
    }
  | { type: 'setHostSetting'; id: DeviceId; name: 'micMode'; value: MicMode }
  | { type: 'setHostSetting'; id: DeviceId; name: 'duckPercent'; value: number }
  | { type: 'setStemModes'; id: DeviceId; modes: StemMode[] }
  | { type: 'setMicModes'; modes: MicMode[] }
  | { type: 'setMicModel'; mode: MicMode; name: string }
  | { type: 'setEnhancement'; value: string | null }
  | { type: 'listRecordings' }
  | { type: 'setRecordFormat'; value: SampleFormat }
  | {
      type: 'openRecording' | 'showRecording' | 'deleteRecording';
      name: string;
    }
  // [from, to, columns]
  | { type: 'readPeaks'; name: string; value: [number, number, number] }
  // [from, count]; the answer carries `code`.
  | {
      type: 'readAudio';
      name: string;
      code: string;
      value: [number, number];
    }
  // [from, to]
  | { type: 'saveClip'; name: string; value: [number, number] }
  // null: the page is left or paused.
  | { type: 'setSpectrum'; value: SpectrumSource | null }
  | { type: 'setMixerSource'; id: string; value: boolean }
  // preview: live while dragging, not saved; set: on release, saved.
  | { type: 'previewMixerVolume' | 'setMixerVolume'; id: string; value: number }
  // value = show.
  | {
      type: 'setMixerFilter';
      name: 'disconnected' | 'disabled';
      value: boolean;
    }
  | { type: 'setTheme'; theme: Theme }
  | { type: 'setLanguage'; code: string }
  | { type: 'openLegal'; name: 'license' | 'notices' }
  | {
      type:
        | 'openBluetoothSettings'
        | 'retryBluetooth'
        | 'checkUpdate'
        | 'updateNow'
        | 'dismissUpdate'
        | 'openReleaseNotes'
        | 'openSupport'
        | 'openAddDevice'
        | 'getStarted'
        | 'restartWindows'
        | 'minimize'
        | 'close'
        | 'beginDrag';
    };

export type PopupToHost =
  | { type: 'ready'; page: 'popup' }
  | { type: 'popupConnect'; id: DeviceId }
  | { type: 'popupCancel' }
  | { type: 'popupOpenMain' }
  | { type: 'popupDismiss'; ids: DeviceId[] }
  | { type: 'popupSize'; height: number };

export type HostToOsd =
  | CommonMessage
  | ({ type: 'init' } & Labels & Prefs)
  | { type: 'osd'; seq: number; items: OsdItem[] }
  // The window has the reported size; the page answers osdReady once it painted.
  | { type: 'osdPlaced' };

// osdHidden carries the seq of the notification that faded out.
export type OsdToHost =
  | { type: 'ready'; page: 'osd' }
  | { type: 'osdSize'; width: number; height: number }
  | { type: 'osdReady' }
  | { type: 'osdHidden'; value: number };
