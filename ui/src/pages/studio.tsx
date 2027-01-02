// Recorder studio: transport, meters and live waveform while recording; the saved recordings with playback, a zoomable
// waveform, measurements and clips. Sample positions are exact; the host reads the files.
import { createSegmented } from '../components/segmented';
import { setDisabled, setHidden, setText } from '../dom';
import { post } from '../host';
import { type LabelKey, t } from '../i18n';
import type { RecordingInfo, SampleFormat } from '../protocol';
import { current, live, store } from '../state';
import { createCheck } from './enhancement';
import type { Ctx, Page } from './page';

const RATE = 48_000;
const LIVE_HEIGHT = 90;
const WAVE_HEIGHT = 150;
const RULER = 18;
const METER_HEIGHT = 30;
const METER_LOW = -60;
// 10 ms each: what the live waveform shows at most.
const LIVE_COLUMNS = 1000;
const MIN_SPAN = 20;
const CHUNK = 2 * RATE;
const AHEAD = 6 * RATE;
const HEIGHTS = [1, 4, 16, 64];

const number = (v: number, digits: number): string =>
  new Intl.NumberFormat(document.documentElement.lang, {
    minimumFractionDigits: digits,
    maximumFractionDigits: digits,
  }).format(v);
const pad = (v: number, n = 2): string => String(v).padStart(n, '0');
/** 1:02.345, from samples. */
export const clock = (samples: number): string => {
  const ms = Math.floor((samples * 1000) / RATE);
  const s = Math.floor(ms / 1000);

  return `${Math.floor(s / 60)}:${pad(s % 60)}.${pad(ms % 1000, 3)}`;
};
const dbText = (v: number): string =>
  v <= -120 ? t('studio.silence') : t('spectrum.db', { db: number(v, 1) });
const formatText = (f: SampleFormat): string => t(`studio.${f}`);
const bytesText = (v: number): string =>
  t('studio.mb', { mb: number(v / 1_048_576, 2) });
const shorts = (base64: string): Int16Array => {
  const text = atob(base64);
  const bytes = new Uint8Array(text.length);
  for (let i = 0; i < text.length; i++) {
    bytes[i] = text.codePointAt(i) ?? 0;
  }

  return new Int16Array(bytes.buffer);
};

const begin = (
  canvas: HTMLCanvasElement,
  height: number,
): { g: CanvasRenderingContext2D; width: number } | null => {
  const width = canvas.clientWidth;
  const g = canvas.getContext('2d');
  if (width === 0 || !g) {
    return null;
  }
  const scale = window.devicePixelRatio;
  const w = Math.round(width * scale);
  const h = Math.round(height * scale);
  if (canvas.width !== w || canvas.height !== h) {
    canvas.width = w;
    canvas.height = h;
  }
  g.setTransform(scale, 0, 0, scale, 0, 0);
  g.clearRect(0, 0, width, height);
  g.font = `11px ${getComputedStyle(canvas).fontFamily}`;
  g.textBaseline = 'middle';

  return { g, width };
};
const canvas = (height: number, label: LabelKey): HTMLCanvasElement => {
  const el = document.createElement('canvas');
  el.className = 'wp-spectrum__canvas';
  el.style.height = `${height}px`;
  el.setAttribute('role', 'img');
  el.setAttribute('aria-label', t(label));

  return el;
};

export const createStudio = (ctx: Ctx): Page => {
  let open = false;
  let wasOn = false;
  // Live: pairs of lowest and highest per 10 ms.
  let liveColumns: number[] = [];
  let hold = METER_LOW;
  let rms = METER_LOW;
  let clipped = 0;
  // The open recording, its visible range and its selection, in samples.
  let info: RecordingInfo | null = null;
  let from = 0;
  let to = 0;
  let cursor = 0;
  let mark: [number, number] | null = null;
  let height = 1;
  let peaks: { from: number; to: number; data: Int16Array } | null = null;
  let asked = '';
  // Playback.
  let audio: AudioContext | null = null;
  let token = 0;
  let playFrom = 0;
  let playTo = 0;
  let next = 0;
  let waiting = false;
  let startedAt = 0;
  let timer = 0;

  const meter = canvas(METER_HEIGHT, 'studio.meter');
  const liveWave = canvas(LIVE_HEIGHT, 'studio.live');
  const wave = canvas(WAVE_HEIGHT, 'studio.waveform');
  wave.tabIndex = 0;
  wave.classList.add('wp-studio__wave');

  const redraw = (): void => {
    ctx.update('studio');
  };
  const playhead = (): number =>
    audio && startedAt > 0
      ? Math.min(
          playFrom + Math.max(audio.currentTime - startedAt, 0) * RATE,
          playTo,
        )
      : playFrom;
  const stop = (): void => {
    if (!audio) {
      return;
    }
    cursor = Math.round(playhead());
    clearInterval(timer);
    token++;
    void audio.close();
    audio = null;
    redraw();
  };
  const pump = (): void => {
    if (!audio || !info) {
      return;
    }
    if (playhead() >= playTo) {
      stop();
      // Ready to hear the same part again.
      cursor = playFrom;

      return;
    }
    if (!waiting && next < playTo && next - playhead() < AHEAD) {
      waiting = true;
      post({
        type: 'readAudio',
        name: info.file,
        code: String(token),
        value: [next, Math.min(CHUNK, playTo - next)],
      });
    }
    redraw();
  };
  const play = (): void => {
    if (!info || info.samples === 0) {
      return;
    }
    [playFrom, playTo] = mark ?? [
      cursor >= info.samples ? 0 : cursor,
      info.samples,
    ];
    next = playFrom;
    waiting = false;
    startedAt = 0;
    audio = new AudioContext({ sampleRate: RATE });
    timer = window.setInterval(pump, 40);
    pump();
  };
  const takeAudio = (code: string, pcm: string): void => {
    if (!audio || code !== String(token)) {
      return;
    }
    waiting = false;
    const data = shorts(pcm);
    if (data.length === 0) {
      stop();

      return;
    }
    const buffer = audio.createBuffer(1, data.length, RATE);
    const channel = buffer.getChannelData(0);
    for (let i = 0; i < data.length; i++) {
      channel[i] = data[i]! / 32_767;
    }
    if (startedAt === 0) {
      startedAt = audio.currentTime + 0.05;
    }
    const node = audio.createBufferSource();
    node.buffer = buffer;
    node.connect(audio.destination);
    const at = startedAt + (next - playFrom) / RATE;
    if (at < audio.currentTime) {
      // The file came too late: what follows moves back, nothing is skipped.
      startedAt += audio.currentTime - at;
    }
    node.start(Math.max(at, audio.currentTime));
    next += data.length;
  };

  const show = (a: number, b: number): void => {
    if (!info) {
      return;
    }
    const span = Math.min(Math.max(Math.round(b - a), MIN_SPAN), info.samples);
    from = Math.round(Math.min(Math.max(a, 0), info.samples - span));
    to = from + span;
    redraw();
  };
  const zoom = (factor: number, around: number): void => {
    const span = (to - from) * factor;
    const start = around - ((around - from) / (to - from)) * span;
    show(start, start + span);
  };
  const middle = (): number =>
    mark ? (mark[0] + mark[1]) / 2 : cursor > from && cursor < to ? cursor : (from + to) / 2;
  const openFile = (name: string): void => {
    stop();
    post({ type: 'openRecording', name });
  };

  let time!: HTMLSpanElement;
  let recordText!: HTMLSpanElement;
  let recordDot!: HTMLSpanElement;
  let status!: HTMLParagraphElement;
  let clip!: HTMLSpanElement;
  let editor!: HTMLElement;
  let title!: HTMLHeadingElement;
  let readout!: HTMLParagraphElement;
  let details!: HTMLDListElement;
  let list!: HTMLDivElement;
  let none!: HTMLParagraphElement;

  const button = (
    label: LabelKey,
    onclick: () => void,
    primary = false,
  ): HTMLButtonElement =>
    (
      <button
        type="button"
        class={`wp-btn ${primary ? 'wp-btn--primary' : 'wp-btn--secondary'}`}
        l:text={label}
        onclick={onclick}
      />
    ) as HTMLButtonElement;
  const record = (
    <button
      type="button"
      class="wp-btn wp-btn--secondary wp-record__btn"
      onclick={() => {
        stop();
        post({ type: 'setRecording', value: store.recording.state === 'off' });
      }}
    >
      <span class="wp-record__dot" ref={recordDot} />
      <span ref={recordText} />
    </button>
  ) as HTMLButtonElement;
  const playBtn = button(
    'studio.play',
    () => {
      if (audio) {
        stop();
      } else {
        play();
      }
    },
    true,
  );
  const zoomIn = button('studio.zoomIn', () => {
    zoom(0.5, middle());
  });
  const zoomOut = button('studio.zoomOut', () => {
    zoom(2, middle());
  });
  const fit = button('studio.fit', () => {
    show(0, info?.samples ?? 0);
  });
  const toMark = button('studio.toSelection', () => {
    if (mark) {
      show(mark[0], mark[1]);
    }
  });
  const tall = button('studio.height', () => {
    height = HEIGHTS[(HEIGHTS.indexOf(height) + 1) % HEIGHTS.length]!;
    redraw();
  });
  const saveClip = button('studio.saveClip', () => {
    if (info && mark) {
      post({ type: 'saveClip', name: info.file, value: [mark[0], mark[1]] });
    }
  });
  const sound = createSegmented<'like047' | 'raw'>({
    name: 'recordSound',
    legend: 'record.sound',
    items: [
      { value: 'like047', label: 'record.like047' },
      { value: 'raw', label: 'record.raw' },
    ],
    onChange: (value) => {
      store.recording.raw = value === 'raw';
      post({ type: 'setRecordRaw', value: value === 'raw' });
    },
  });
  const format = createSegmented<SampleFormat>({
    name: 'recordFormat',
    legend: 'studio.format',
    items: [
      { value: 'pcm16', label: 'studio.pcm16' },
      { value: 'pcm24', label: 'studio.pcm24' },
      { value: 'float32', label: 'studio.float32' },
    ],
    onChange: (value) => {
      store.recording.format = value;
      post({ type: 'setRecordFormat', value });
    },
  });

  const el = (
    <div class="wp-page">
      <section class="wp-group">
        <div class="wp-list">
          <div class="wp-row wp-row--stack">
            <div class="wp-row__head">
              <span class="wp-studio__time" ref={time} />
              {record}
            </div>
            <p class="wp-row__desc" role="status" ref={status} />
            {meter}
            <span class="wp-row__desc" ref={clip} />
            {liveWave}
          </div>
          <div class="wp-row wp-row--stack">
            <span class="wp-row__title" l:text="record.sound" />
            {sound.el}
            <span class="wp-row__title" l:text="studio.format" />
            {format.el}
          </div>
        </div>
        <p class="wp-group__foot" l:text="studio.formatNote" />
      </section>
      <section class="wp-group" ref={editor}>
        <h2 class="wp-group__title" ref={title} />
        <div class="wp-list">
          <div class="wp-row wp-row--stack">
            {wave}
            <p class="wp-row__desc wp-studio__readout" ref={readout} />
            <div class="wp-studio__tools">
              {playBtn}
              {zoomIn}
              {zoomOut}
              {fit}
              {toMark}
              {tall}
              {saveClip}
            </div>
          </div>
          <div class="wp-row">
            <dl class="wp-studio__details" ref={details} />
          </div>
          <div class="wp-row wp-studio__tools">
            {button('studio.show', () => {
              if (info) {
                post({ type: 'showRecording', name: info.file });
              }
            })}
            {button('studio.delete', () => {
              if (info) {
                stop();
                post({ type: 'deleteRecording', name: info.file });
              }
            })}
          </div>
        </div>
        <p class="wp-group__foot" l:text="studio.hint" />
      </section>
      <section class="wp-group">
        <h2
          class="wp-group__title"
          id="studioListTitle"
          l:text="studio.recordings"
        />
        <div
          class="wp-list"
          role="radiogroup"
          aria-labelledby="studioListTitle"
          ref={list}
        />
        <p class="wp-group__foot" l:text="studio.none" ref={none} />
      </section>
    </div>
  ) as HTMLDivElement;

  // ---- Waveform: click sets the cursor, dragging selects, the wheel zooms and Shift+wheel scrolls.
  const sampleAt = (x: number): number =>
    Math.round(
      Math.min(
        Math.max(from + (x / wave.clientWidth) * (to - from), 0),
        info?.samples ?? 0,
      ),
    );
  let anchor: { x: number; sample: number } | null = null;
  wave.addEventListener('pointerdown', (e) => {
    if (!info || e.button !== 0) {
      return;
    }
    stop();
    wave.setPointerCapture(e.pointerId);
    anchor = { x: e.offsetX, sample: sampleAt(e.offsetX) };
    cursor = anchor.sample;
    mark = null;
    redraw();
  });
  wave.addEventListener('pointermove', (e) => {
    if (!anchor) {
      return;
    }
    const at = sampleAt(e.offsetX);
    mark =
      Math.abs(e.offsetX - anchor.x) > 3 && at !== anchor.sample
        ? [Math.min(anchor.sample, at), Math.max(anchor.sample, at)]
        : null;
    redraw();
  });
  const release = (): void => {
    anchor = null;
  };
  wave.addEventListener('pointerup', release);
  wave.addEventListener('pointercancel', release);
  wave.addEventListener(
    'wheel',
    (e) => {
      if (!info) {
        return;
      }
      e.preventDefault();
      if (e.shiftKey) {
        const step = ((to - from) * Math.sign(e.deltaY || e.deltaX)) / 8;
        show(from + step, to + step);
      } else {
        zoom(e.deltaY > 0 ? 1.25 : 0.8, sampleAt(e.offsetX));
      }
    },
    { passive: false },
  );
  wave.addEventListener('keydown', (e) => {
    const step = Math.max(Math.round((to - from) / 100), 1);
    if (e.key === ' ') {
      playBtn.click();
    } else if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
      const before = cursor;
      cursor = Math.min(
        Math.max(cursor + (e.key === 'ArrowLeft' ? -step : step), 0),
        info?.samples ?? 0,
      );
      // With Shift the cursor pulls the selection along.
      if (e.shiftKey) {
        const other = mark ? (mark[0] === before ? mark[1] : mark[0]) : before;
        mark =
          other === cursor
            ? null
            : [Math.min(other, cursor), Math.max(other, cursor)];
      } else {
        mark = null;
      }
    } else if (e.key === '+' || e.key === '-') {
      zoom(e.key === '+' ? 0.5 : 2, middle());
    } else {
      return;
    }
    e.preventDefault();
    redraw();
  });

  const colors = (): Record<
    'line' | 'ink' | 'grid' | 'danger' | 'fill',
    string
  > => {
    const style = getComputedStyle(document.documentElement);
    const color = (name: string): string => style.getPropertyValue(name).trim();

    return {
      line:
        document.documentElement.dataset.theme === 'dark'
          ? '#338ced'
          : '#257de0',
      ink: color('--text-secondary'),
      grid: color('--separator'),
      danger: color('--danger'),
      fill: color('--fill-control'),
    };
  };

  const drawLive = (): void => {
    const c = colors();
    const m = begin(meter, METER_HEIGHT);
    if (m) {
      const x = (db: number): number =>
        (1 - Math.min(Math.max(db, METER_LOW), 0) / METER_LOW) * m.width;
      m.g.fillStyle = c.fill;
      m.g.fillRect(0, 0, m.width, 10);
      m.g.fillStyle = c.line;
      m.g.fillRect(0, 0, x(rms), 10);
      if (hold > METER_LOW) {
        m.g.fillStyle = hold >= -0.1 ? c.danger : c.ink;
        m.g.fillRect(Math.min(x(hold), m.width - 2), 0, 2, 10);
      }
      m.g.fillStyle = c.ink;
      for (const db of [-60, -48, -36, -24, -12, 0]) {
        m.g.textAlign = db === METER_LOW ? 'left' : db === 0 ? 'right' : 'center';
        m.g.fillText(String(db), x(db), 21);
      }
    }
    const w = begin(liveWave, LIVE_HEIGHT);
    if (w) {
      const mid = LIVE_HEIGHT / 2;
      w.g.fillStyle = c.grid;
      w.g.fillRect(0, mid, w.width, 1);
      w.g.fillStyle = c.line;
      const count = liveColumns.length / 2;
      const size = w.width / LIVE_COLUMNS;
      for (let i = 0; i < count; i++) {
        const low = liveColumns[2 * i]! / 32_767;
        const high = liveColumns[2 * i + 1]! / 32_767;
        w.g.fillRect(
          w.width - (count - i) * size,
          mid - high * mid,
          Math.max(size, 0.5),
          Math.max((high - low) * mid, 1),
        );
      }
    }
  };

  const drawWave = (): void => {
    const w = begin(wave, WAVE_HEIGHT);
    if (!w || !info) {
      return;
    }
    const { g, width } = w;
    const columns = Math.round(width);
    const key = `${info.file} ${from} ${to} ${columns}`;
    if (key !== asked && to > from) {
      asked = key;
      post({
        type: 'readPeaks',
        name: info.file,
        value: [from, to, columns],
      });
    }
    const c = colors();
    const h = WAVE_HEIGHT - RULER;
    const mid = h / 2;
    const x = (sample: number): number =>
      ((sample - from) / (to - from)) * width;
    if (mark) {
      g.fillStyle = c.line;
      g.globalAlpha = 0.18;
      g.fillRect(x(mark[0]), 0, Math.max(x(mark[1]) - x(mark[0]), 1), h);
      g.globalAlpha = 1;
    }
    g.fillStyle = c.grid;
    g.fillRect(0, mid, width, 1);
    if (peaks) {
      // Peaks of the range before stay, moved into place, until the new ones come.
      const n = peaks.data.length / 2;
      const size = ((peaks.to - peaks.from) / n / (to - from)) * width;
      const y = (v: number): number =>
        mid - Math.min(Math.max((v / 32_767) * height, -1), 1) * (mid - 1);
      g.fillStyle = c.line;
      for (let i = 0; i < n; i++) {
        const left = x(peaks.from + (i * (peaks.to - peaks.from)) / n);
        if (left > width || left + size < 0) {
          continue;
        }
        const top = y(peaks.data[2 * i + 1]!);
        g.fillRect(
          left,
          top,
          Math.max(size, 0.75),
          Math.max(y(peaks.data[2 * i]!) - top, 1),
        );
      }
    }
    g.fillStyle = c.ink;
    const ticks = 4;
    for (let i = 0; i <= ticks; i++) {
      g.textAlign = i === 0 ? 'left' : i === ticks ? 'right' : 'center';
      g.fillText(
        // Up close the times would all read the same.
        to - from < RATE / 50
          ? number(Math.round(from + ((to - from) * i) / ticks), 0)
          : clock(from + ((to - from) * i) / ticks),
        (width * i) / ticks,
        h + 11,
      );
    }
    const at = audio ? playhead() : cursor;
    if (at >= from && at <= to) {
      g.fillStyle = audio ? c.danger : c.ink;
      g.fillRect(Math.min(x(at), width - 1), 0, 1.5, h);
    }
  };

  const check = createCheck();
  let rows = new Map<string, HTMLButtonElement>();
  const renderList = (): void => {
    rows = new Map();
    list.replaceChildren(
      ...store.recordings.map((r) => {
        const row = (
          <button
            type="button"
            class="wp-row wp-choice"
            role="radio"
            aria-checked="false"
            onclick={() => {
              openFile(r.file);
            }}
          >
            <span class="wp-row__text">
              <span class="wp-row__title wp-studio__name">{r.file}</span>
              <span class="wp-row__desc">
                {`${clock(r.samples)} · ${formatText(r.format)} · ${bytesText(r.bytes)}`}
              </span>
            </span>
          </button>
        ) as HTMLButtonElement;
        rows.set(r.file, row);

        return row;
      }),
    );
    setHidden(list, store.recordings.length === 0);
    setHidden(none, store.recordings.length > 0);
    check(null);
    check(info ? (rows.get(info.file) ?? null) : null);
  };

  const renderDetails = (): void => {
    if (!info) {
      return;
    }
    const i = info;
    const facts: [LabelKey, string][] = [
      ['studio.length', clock(i.samples)],
      ['studio.samples', number(i.samples, 0)],
      ['studio.rate', t('spectrum.khz', { khz: number(RATE / 1000, 0) })],
      ['studio.format', formatText(i.format)],
      ['studio.channels', t('studio.mono')],
      ['studio.size', bytesText(i.bytes)],
      ['studio.peak', dbText(i.peak)],
      ['studio.rms', dbText(i.rms)],
      [
        'studio.loudness',
        i.lufs === null
          ? t('studio.silence')
          : t('studio.lufs', { lufs: number(i.lufs, 1) }),
      ],
      ['studio.floor', dbText(i.floor)],
      ['studio.clipped', number(i.clipped, 0)],
      ['studio.dc', t('battery.pct', { pct: number(i.dc, 3) })],
    ];
    details.replaceChildren(
      ...facts.map(([label, value]) => (
        <div>
          <dt class="wp-row__desc">{t(label)}</dt>
          <dd>{value}</dd>
        </div>
      )),
    );
  };

  const adopt = (opened: RecordingInfo): void => {
    info = opened;
    cursor = 0;
    mark = null;
    peaks = null;
    asked = '';
    from = 0;
    to = opened.samples;
    // Quiet recordings are drawn taller, so there is something to see.
    height =
      HEIGHTS.findLast((h) => opened.peak + 20 * Math.log10(h) < -3) ?? 1;
    renderDetails();
  };

  const render = (): void => {
    if (!open) {
      open = true;
      liveColumns = [];
      post({ type: 'setStudio', value: true });
      post({ type: 'listRecordings' });
    }
    for (const m of store.studio.splice(0)) {
      switch (m.type) {
        case 'levels':
          liveColumns.push(...shorts(m.columns));
          if (liveColumns.length > 2 * LIVE_COLUMNS) {
            liveColumns.splice(0, liveColumns.length - 2 * LIVE_COLUMNS);
          }
          ({ rms, clipped } = m);
          hold = Math.max(m.peak, hold - 0.6);
          break;
        case 'recordings':
          renderList();
          break;
        case 'recordingInfo':
          if (m.info) {
            adopt(m.info);
          } else if (m.file === info?.file) {
            info = null;
          }
          check(info ? (rows.get(info.file) ?? null) : null);
          break;
        case 'peaks':
          if (m.file === info?.file) {
            peaks = { from: m.from, to: m.to, data: shorts(m.data) };
          }
          break;
        case 'audio':
          takeAudio(m.code, m.data);
          break;
        // no default
      }
    }
    const r = store.recording;
    const on = r.state !== 'off';
    const d = current();
    const connected = !!d && !!live(d);
    if (on && !wasOn) {
      liveColumns = [];
      hold = METER_LOW;
      clipped = 0;
    }
    if (!on) {
      rms = METER_LOW;
      hold = METER_LOW;
    }
    if (!on && wasOn) {
      post({ type: 'listRecordings' });
      if (r.file) {
        openFile(r.file);
      }
    }
    wasOn = on;
    setText(
      time,
      `${pad(Math.floor(r.seconds / 60))}:${pad(r.seconds % 60)}`,
    );
    setText(recordText, t(on ? 'record.stop' : 'record.start'));
    recordDot.classList.toggle('is-on', on);
    setDisabled(record, !on && !connected);
    setText(
      status,
      r.state === 'starting'
        ? t('record.starting')
        : on
          ? t('record.osdOn')
          : r.failed
            ? t('record.failed')
            : t(connected ? 'studio.ready' : 'record.notConnected'),
    );
    setHidden(clip, !on || clipped === 0);
    setText(clip, t('studio.clipping', { n: number(clipped, 0) }));
    sound.set(r.raw ? 'raw' : 'like047');
    format.set(r.format);
    // A running recording keeps what it started with.
    sound.lock(on);
    format.lock(on);
    drawLive();

    setHidden(editor, !info);
    if (info) {
      setText(title, info.file);
      setText(playBtn, t(audio ? 'studio.stop' : 'studio.play'));
      setText(tall, t('studio.height', { n: height }));
      setDisabled(playBtn, info.samples === 0);
      setDisabled(toMark, !mark);
      setDisabled(saveClip, !mark);
      const at = Math.round(audio ? playhead() : cursor);
      setText(
        readout,
        mark && !audio
          ? t('studio.selection', {
              from: clock(mark[0]),
              to: clock(mark[1]),
              length: clock(mark[1] - mark[0]),
              n: number(mark[1] - mark[0], 0),
            })
          : t('studio.cursor', { time: clock(at), n: number(at, 0) }),
      );
      drawWave();
    }
  };

  return {
    el,
    sections: { studio: render, recording: render },
    leave: () => {
      open = false;
      stop();
      post({ type: 'setStudio', value: false });
    },
  };
};
