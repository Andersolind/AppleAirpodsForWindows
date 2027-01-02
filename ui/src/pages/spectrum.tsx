// Live spectrum: level readings, spectrum and spectrogram of the AirPods' mic or playback, and the Wide Spectrum strength.
import { Choice } from '../components/choiceList';
import { Note } from '../components/common';
import { createSegmented } from '../components/segmented';
import { setChecked, setHidden, setText } from '../dom';
import { post } from '../host';
import { bindText, type LabelKey, t } from '../i18n';
import type { SpectrumReading, SpectrumSource } from '../protocol';
import { applyMicConfig, current, effectiveMode, live, store } from '../state';
import { createCheck } from './enhancement';
import type { Ctx, Page } from './page';

// As SpectrumAnalyzer: bands are logarithmic.
const LOW_HZ = 50;
const HIGH_HZ = 24_000;
const BANDS = 96;
const PER_SECOND = 48_000 / 2048;
const SECONDS = 12;
const COLUMNS = Math.round(PER_SECOND * SECONDS);
const TOP_DB = 0;
const BOTTOM_DB = -100;
const GRID_DB = [-20, -40, -60, -80];
const GRID_HZ = [100, 1000, 10_000];
// Colours run over this part of the range.
const COLOR_LOW = -90;
const COLOR_HIGH = -15;
const PLOT_HEIGHT = 130;
const HISTORY_HEIGHT = 170;
const AXIS_LEFT = 34;
const AXIS_BOTTOM = 18;
const STALE_MS = 1000;

// One blue hue; near zero recedes into the card.
const RAMP = ['#cce3fd', '#84b9f3', '#338ced', '#1b64be', '#0e3d7e'];

const TUNE: { id: string; label: LabelKey }[] = [
  { id: 'webrtc-ns', label: 'spectrum.webrtc-ns' },
  { id: 'webrtc-ns-high', label: 'spectrum.webrtc-ns-high' },
  { id: 'webrtc-ns-moderate', label: 'spectrum.webrtc-ns-moderate' },
  { id: 'webrtc-ns-low', label: 'spectrum.webrtc-ns-low' },
  { id: 'wiener', label: 'spectrum.wiener' },
  { id: 'raw', label: 'spectrum.raw' },
];

const toDb = (value: number): number => value / 2 + BOTTOM_DB;
const position = (hz: number): number =>
  Math.log(hz / LOW_HZ) / Math.log(HIGH_HZ / LOW_HZ);
const frequency = (at: number): number =>
  LOW_HZ * Math.pow(HIGH_HZ / LOW_HZ, at);
const clamp = (v: number): number => Math.min(Math.max(v, 0), 1);

const number = (v: number, digits: number): string =>
  new Intl.NumberFormat(document.documentElement.lang, {
    maximumFractionDigits: digits,
  }).format(v);
const hzText = (hz: number): string =>
  hz >= 1000
    ? t('spectrum.khz', { khz: number(hz / 1000, hz < 10_000 ? 2 : 1) })
    : t('spectrum.hz', { hz: number(hz, 0) });
const dbText = (db: number): string =>
  t('spectrum.db', { db: number(db, 0) });
const shortHz = (hz: number): string =>
  hz >= 1000 ? `${hz / 1000}k` : String(hz);

const rgb = (hex: string): [number, number, number] => {
  const v = parseInt(hex.slice(1), 16);

  return [v >> 16, (v >> 8) & 255, v & 255];
};
const colors = (surface: string, dark: boolean): Uint32Array => {
  const stops = [surface, ...(dark ? [...RAMP].reverse() : RAMP)].map((c) => rgb(c));
  const lut = new Uint32Array(256);
  for (let i = 0; i < 256; i++) {
    const at =
      clamp((toDb(i) - COLOR_LOW) / (COLOR_HIGH - COLOR_LOW)) *
      (stops.length - 1);
    const from = Math.min(Math.floor(at), stops.length - 2);
    const mix = (c: 0 | 1 | 2): number =>
      Math.round(
        stops[from]![c] + (stops[from + 1]![c] - stops[from]![c]) * (at - from),
      );
    // ImageData is RGBA in memory order (little-endian words).
    lut[i] = (0xff000000 | (mix(2) << 16) | (mix(1) << 8) | mix(0)) >>> 0;
  }

  return lut;
};

type Surface = { ctx: CanvasRenderingContext2D; width: number };
// Sizes the canvas to its box in device pixels; null while it has no box.
const begin = (
  canvas: HTMLCanvasElement,
  height: number,
): Surface | null => {
  const width = canvas.clientWidth;
  const ctx = canvas.getContext('2d');
  if (width === 0 || !ctx) {
    return null;
  }
  const scale = window.devicePixelRatio;
  const w = Math.round(width * scale);
  const h = Math.round(height * scale);
  if (canvas.width !== w || canvas.height !== h) {
    canvas.width = w;
    canvas.height = h;
  }
  ctx.setTransform(scale, 0, 0, scale, 0, 0);
  ctx.clearRect(0, 0, width, height);
  ctx.font = `11px ${getComputedStyle(canvas).fontFamily}`;
  ctx.textBaseline = 'middle';

  return { ctx, width };
};

export const createSpectrum = (ctx: Ctx): Page => {
  let source: SpectrumSource = 'mic';
  let started = false;
  let paused = false;
  let last: SpectrumReading | null = null;
  let lastAt = 0;
  let timer = 0;
  const levels = new Uint8Array(BANDS);
  // Column by column, oldest at `head`.
  const history = new Uint8Array(COLUMNS * BANDS);
  let head = 0;
  let hover: { canvas: HTMLCanvasElement; x: number; y: number } | null = null;
  let lut: Uint32Array | null = null;
  let lutKey = '';
  const image = document.createElement('canvas');
  image.width = COLUMNS;
  image.height = BANDS;

  const plot = document.createElement('canvas');
  const spectrogram = document.createElement('canvas');
  plot.className = 'wp-spectrum__canvas';
  spectrogram.className = 'wp-spectrum__canvas';
  plot.style.height = `${PLOT_HEIGHT}px`;
  spectrogram.style.height = `${HISTORY_HEIGHT}px`;
  plot.setAttribute('role', 'img');
  spectrogram.setAttribute('role', 'img');

  const clear = (): void => {
    last = null;
    levels.fill(0);
    history.fill(0);
    store.spectrum.length = 0;
  };
  const start = (): void => {
    started = true;
    post({ type: 'setSpectrum', value: paused ? null : source });
  };

  const sources = createSegmented<SpectrumSource>({
    name: 'spectrumSource',
    legend: 'spectrum.source',
    items: [
      { value: 'mic', label: 'spectrum.mic' },
      { value: 'processed', label: 'spectrum.processed' },
      { value: 'playback', label: 'spectrum.playback' },
    ],
    onChange: (value) => {
      source = value;
      paused = false;
      clear();
      start();
      ctx.update('spectrum');
    },
  });
  sources.set(source);

  let sourceDesc!: HTMLSpanElement;
  let level!: HTMLElement;
  let peak!: HTMLElement;
  let strongest!: HTMLElement;
  let status!: HTMLParagraphElement;
  let pauseText!: HTMLSpanElement;
  let readout!: HTMLSpanElement;
  let tuneNote!: HTMLParagraphElement;
  let tuneList!: HTMLDivElement;
  let keepStaticList!: HTMLDivElement;
  const staticNote = Note({ label: 'spectrum.static', warning: true });
  staticNote.setAttribute('role', 'status');

  const tile = (label: LabelKey, ref: (el: HTMLElement) => void): Element => {
    let value!: HTMLSpanElement;
    const el = (
      <div class="wp-spectrum__tile">
        <span class="wp-row__desc" l:text={label} />
        <span class="wp-spectrum__value" ref={value} />
      </div>
    );
    ref(value);

    return el;
  };

  const el = (
    <div class="wp-page">
      <section class="wp-group">
        <div class="wp-list">
          <div class="wp-row wp-row--stack">
            {sources.el}
            <span class="wp-row__desc" ref={sourceDesc} />
          </div>
          <div class="wp-row wp-spectrum__tiles">
            {tile('spectrum.level', (e) => (level = e))}
            {tile('spectrum.peak', (e) => (peak = e))}
            {tile('spectrum.strongest', (e) => (strongest = e))}
          </div>
          <div class="wp-row wp-row--stack">
            {staticNote}
            <p class="wp-row__desc" ref={status} />
            <span class="wp-row__title" l:text="spectrum.now" />
            {plot}
            <span class="wp-row__title" l:text="spectrum.history" />
            {spectrogram}
            <div class="wp-spectrum__foot">
              <span class="wp-row__desc wp-spectrum__readout" ref={readout} />
              <span class="wp-row__desc wp-spectrum__legend">
                {bindText('spectrum.quiet')}
                <span class="wp-spectrum__ramp" />
                {bindText('spectrum.loud')}
              </span>
            </div>
          </div>
          <button
            type="button"
            class="wp-row wp-row--nav"
            onclick={() => {
              paused = !paused;
              start();
              ctx.update('spectrum');
            }}
          >
            <span class="wp-row__title" ref={pauseText} />
          </button>
        </div>
        <p class="wp-group__foot" l:text="spectrum.private" />
      </section>
      <section class="wp-group">
        <h2
          class="wp-group__title"
          id="spectrumTuneTitle"
          l:text="spectrum.tune"
        />
        <div
          class="wp-list"
          role="radiogroup"
          aria-labelledby="spectrumTuneTitle"
          ref={tuneList}
        />
        <p class="wp-group__foot" ref={tuneNote} />
      </section>
      <section class="wp-group">
        <div class="wp-list" ref={keepStaticList} />
      </section>
    </div>
  ) as HTMLDivElement;

  const keepStatic = (
    <input
      type="checkbox"
      class="wp-spectrum__check"
      aria-describedby="spectrumKeepStaticDesc"
      onchange={() => {
        store.micConfig.keepStatic = keepStatic.checked;
        post({ type: 'setKeepStatic', value: keepStatic.checked });
      }}
    />
  ) as HTMLInputElement;
  keepStaticList.append(
    <label class="wp-row">
      {keepStatic}
      <span class="wp-row__text">
        <span class="wp-row__title" l:text="spectrum.keepStatic" />
        <span
          class="wp-row__desc"
          id="spectrumKeepStaticDesc"
          l:text="spectrum.keepStaticDesc"
        />
      </span>
    </label>,
  );

  const check = createCheck();
  const rows = new Map<string, HTMLButtonElement>();
  for (const { id, label } of TUNE) {
    if (!store.micCatalog.wideSpectrum.some((o) => o.id === id)) {
      continue;
    }
    const row = Choice('radio', bindText(label), () => {
      store.micConfig.models.wideSpectrum = id;
      post({ type: 'setMicModel', mode: 'wideSpectrum', name: id });
      const d = current();
      // Picked while another mode runs: nothing would be heard or seen of it.
      if (!store.micEnabled.has('wideSpectrum')) {
        const modes = [...store.micConfig.modes, 'wideSpectrum' as const];
        applyMicConfig({ ...store.micConfig, modes });
        post({ type: 'setMicModes', modes });
      }
      if (d && d.host.micMode !== 'wideSpectrum') {
        d.host.micMode = 'wideSpectrum';
        post({
          type: 'setHostSetting',
          id: d.id,
          name: 'micMode',
          value: 'wideSpectrum',
        });
      }
      ctx.update('mic');
    });
    rows.set(id, row);
    tuneList.append(row);
  }

  const take = (reading: SpectrumReading): void => {
    const bytes = atob(reading.bands);
    for (let b = 0; b < BANDS; b++) {
      const v = bytes.codePointAt(b) ?? 0;
      history[head * BANDS + b] = v;
      // Falls gently, so the line is readable; rises at once.
      levels[b] = Math.max(v, levels[b]! - 6);
    }
    head = (head + 1) % COLUMNS;
    last = reading;
    lastAt = performance.now();
  };

  const draw = (): void => {
    const style = getComputedStyle(document.documentElement);
    const color = (name: string): string =>
      style.getPropertyValue(name).trim();
    const dark = document.documentElement.dataset.theme === 'dark';
    const line = dark ? '#338ced' : '#257de0';
    const ink = color('--text-secondary');
    const grid = color('--separator');
    const surface = color('--surface-card');
    if (!lut || lutKey !== surface) {
      lut = colors(surface, dark);
      lutKey = surface;
    }

    const p = begin(plot, PLOT_HEIGHT);
    if (p) {
      const g = p.ctx;
      const w = p.width - AXIS_LEFT;
      const h = PLOT_HEIGHT - AXIS_BOTTOM;
      const y = (db: number): number =>
        clamp((TOP_DB - db) / (TOP_DB - BOTTOM_DB)) * h;
      g.strokeStyle = grid;
      g.fillStyle = ink;
      g.lineWidth = 1;
      g.textAlign = 'right';
      for (const db of GRID_DB) {
        g.beginPath();
        g.moveTo(AXIS_LEFT, Math.round(y(db)) + 0.5);
        g.lineTo(p.width, Math.round(y(db)) + 0.5);
        g.stroke();
        g.fillText(String(db), AXIS_LEFT - 6, y(db));
      }
      g.textAlign = 'center';
      for (const hz of GRID_HZ) {
        g.fillText(shortHz(hz), AXIS_LEFT + position(hz) * w, h + 11);
      }
      const x = (b: number): number => AXIS_LEFT + ((b + 0.5) / BANDS) * w;
      g.beginPath();
      for (let b = 0; b < BANDS; b++) {
        g.lineTo(x(b), y(toDb(levels[b]!)));
      }
      g.strokeStyle = line;
      g.lineWidth = 2;
      g.lineJoin = 'round';
      g.stroke();
      g.lineTo(x(BANDS - 1), h);
      g.lineTo(x(0), h);
      g.closePath();
      g.globalAlpha = 0.12;
      g.fillStyle = line;
      g.fill();
      g.globalAlpha = 1;
      if (hover?.canvas === plot && hover.x >= AXIS_LEFT) {
        g.strokeStyle = ink;
        g.lineWidth = 1;
        g.beginPath();
        g.moveTo(Math.round(hover.x) + 0.5, 0);
        g.lineTo(Math.round(hover.x) + 0.5, h);
        g.stroke();
      }
    }

    const s = begin(spectrogram, HISTORY_HEIGHT);
    const pixels = image.getContext('2d');
    if (s && pixels) {
      const data = pixels.createImageData(COLUMNS, BANDS);
      const words = new Uint32Array(data.data.buffer);
      for (let c = 0; c < COLUMNS; c++) {
        const from = ((head + c) % COLUMNS) * BANDS;
        for (let b = 0; b < BANDS; b++) {
          words[(BANDS - 1 - b) * COLUMNS + c] = lut[history[from + b]!]!;
        }
      }
      pixels.putImageData(data, 0, 0);
      const g = s.ctx;
      const w = s.width - AXIS_LEFT;
      const h = HISTORY_HEIGHT - AXIS_BOTTOM;
      g.drawImage(image, AXIS_LEFT, 0, w, h);
      g.fillStyle = ink;
      g.textAlign = 'right';
      for (const hz of GRID_HZ) {
        g.fillText(shortHz(hz), AXIS_LEFT - 6, (1 - position(hz)) * h);
      }
      g.textAlign = 'left';
      g.fillText(t('spectrum.historyAgo', { s: SECONDS }), AXIS_LEFT, h + 11);
      g.textAlign = 'right';
      g.fillText(t('spectrum.historyNow'), s.width, h + 11);
    }
  };

  const showReadout = (): void => {
    let text = '';
    if (hover && hover.x >= AXIS_LEFT) {
      const w = hover.canvas.clientWidth - AXIS_LEFT;
      const across = clamp((hover.x - AXIS_LEFT) / w);
      const isPlot = hover.canvas === plot;
      const at = isPlot
        ? across
        : 1 - clamp(hover.y / (HISTORY_HEIGHT - AXIS_BOTTOM));
      const band = Math.min(Math.floor(at * BANDS), BANDS - 1);
      const column = Math.min(Math.floor(across * COLUMNS), COLUMNS - 1);
      const value = isPlot
        ? levels[band]!
        : history[((head + column) % COLUMNS) * BANDS + band]!;
      text = `${hzText(frequency((band + 0.5) / BANDS))} · ${dbText(toDb(value))}`;
    }
    setText(readout, text);
  };

  for (const canvas of [plot, spectrogram]) {
    canvas.addEventListener('pointermove', (e) => {
      hover = { canvas, x: e.offsetX, y: e.offsetY };
      ctx.update('spectrum');
    });
    canvas.addEventListener('pointerleave', () => {
      hover = null;
      ctx.update('spectrum');
    });
  }

  const render = (): void => {
    if (!started) {
      clear();
      start();
    }
    for (const reading of store.spectrum.splice(0)) {
      if (!paused && reading.source === source) {
        take(reading);
      }
    }
    const d = current();
    const connected = !!d && !!live(d);
    const fresh = performance.now() - lastAt < STALE_MS;
    // Nothing arrives in silence: look again once the last reading is old.
    clearTimeout(timer);
    if (!paused && fresh) {
      timer = window.setTimeout(() => {
        ctx.update('spectrum');
      }, STALE_MS);
    }
    const reading = paused || fresh ? last : null;
    const none = '–';
    setText(sourceDesc, t(`spectrum.sourceDesc.${source}`));
    setText(level, reading ? dbText(reading.rms) : none);
    setText(peak, reading ? dbText(reading.peak) : none);
    setText(strongest, reading && reading.hz > 0 ? hzText(reading.hz) : none);
    setHidden(staticNote, !reading?.static);
    setHidden(status, !!reading || paused);
    setText(
      status,
      t(connected ? 'spectrum.waiting' : 'spectrum.notConnected'),
    );
    setText(pauseText, t(paused ? 'spectrum.resume' : 'spectrum.pause'));
    plot.setAttribute('aria-label', t('spectrum.now'));
    spectrogram.setAttribute('aria-label', t('spectrum.history'));
    draw();
    showReadout();
  };

  const renderTune = (): void => {
    const d = current();
    const on =
      d !== null && effectiveMode(d.host.micMode) === 'wideSpectrum';
    check(
      on ? (rows.get(store.micConfig.models.wideSpectrum) ?? null) : null,
    );
    setChecked(keepStatic, store.micConfig.keepStatic);
    setText(tuneNote, t(on ? 'spectrum.tuneDesc' : 'spectrum.tuneOther'));
  };

  return {
    el,
    sections: { spectrum: render, mic: renderTune },
    leave: () => {
      started = false;
      paused = false;
      clearTimeout(timer);
      post({ type: 'setSpectrum', value: null });
    },
  };
};
