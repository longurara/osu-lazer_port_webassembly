// Browser-side glue for osu.Framework's web platform (osu.Framework/Platform/Web).
// Installs `globalThis.osuWeb`, which the C# side calls through [JSImport("globalThis.osuWeb.*")].

const safeGet = (key) => { try { return localStorage.getItem(key); } catch { return null; } };
const safeSet = (key, value) => { try { localStorage.setItem(key, value); } catch { } };

export function installOsuWeb(canvas) {
  // Render scale (fraction of native resolution). Lower values reduce GPU fill cost; the canvas is still shown full size.
  // Set with ?scale=0.75 or window.__setRenderScale(0.75) (remembered per browser).
  let renderScale = Number(new URLSearchParams(location.search).get('scale')) || Number(safeGet('osuWeb.renderScale')) || 1;

  function resizeCanvas() {
    const dpr = (window.devicePixelRatio || 1) * Math.min(1, Math.max(0.25, renderScale));
    canvas.width = Math.max(1, Math.round(canvas.clientWidth * dpr));
    canvas.height = Math.max(1, Math.round(canvas.clientHeight * dpr));
  }

  window.__setRenderScale = (scale) => {
    renderScale = scale;
    safeSet('osuWeb.renderScale', String(scale));
    resizeCanvas();
  };
  resizeCanvas();
  window.addEventListener('resize', resizeCanvas);

  function syncText(method, url, body) {
    const xhr = new XMLHttpRequest();
    xhr.open(method, url, false); // synchronous: called from synchronous C# code paths
    if (body) xhr.setRequestHeader('Content-Type', 'application/json');
    xhr.send(body ?? null);
    return xhr.status === 200 ? xhr.responseText : null;
  }

  // ---- input -------------------------------------------------------------
  // Events are queued as text lines and drained once per frame by WebInputQueue.Process().
  const queue = [];
  const toCanvas = (e) => {
    const r = canvas.getBoundingClientRect();
    const sx = canvas.width / r.width, sy = canvas.height / r.height;
    return `${((e.clientX - r.left) * sx).toFixed(2)} ${((e.clientY - r.top) * sy).toFixed(2)}`;
  };

  canvas.tabIndex = 0; // focusable, so keyboard events reach us
  canvas.style.outline = 'none';
  canvas.addEventListener('contextmenu', (e) => e.preventDefault());

  // pointerrawupdate delivers moves at the device's polling rate where supported.
  const moveEvent = 'onpointerrawupdate' in window ? 'pointerrawupdate' : 'pointermove';
  canvas.addEventListener(moveEvent, (e) => { if (e.pointerType === 'mouse') queue.push(`m ${toCanvas(e)}`); });
  canvas.addEventListener('pointerdown', (e) => {
    if (e.pointerType !== 'mouse') return;
    canvas.focus();
    canvas.setPointerCapture(e.pointerId);
    queue.push(`m ${toCanvas(e)}`, `d ${e.button}`);
    e.preventDefault();
  });
  canvas.addEventListener('pointerup', (e) => {
    if (e.pointerType !== 'mouse') return;
    queue.push(`m ${toCanvas(e)}`, `u ${e.button}`);
    e.preventDefault();
  });
  canvas.addEventListener('wheel', (e) => {
    // Normalise to "notches": pixel deltas are ~100 per notch in most browsers.
    const scale = e.deltaMode === 1 ? 1 / 3 : e.deltaMode === 2 ? 1 : 1 / 100;
    queue.push(`w ${(-e.deltaX * scale).toFixed(3)} ${(-e.deltaY * scale).toFixed(3)}`);
    e.preventDefault();
  }, { passive: false });

  // Keys the browser would otherwise act on (scrolling, find, tab focus, etc.).
  const swallow = new Set(['Tab', 'Space', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Backspace', 'PageUp', 'PageDown', 'Home', 'End', 'F1', 'F2', 'F3', 'F4', 'F5', 'F6', 'F7', 'F8', 'F9', 'F10', 'F12', 'Quote', 'Slash']);
  // Track held keys so modifier state can be reconciled with each event's flags. Modifier key events can be missed
  // (e.g. pressed while the page was unfocused, or released during alt-tab), which would leave them stuck or unseen.
  const held = new Set();
  const modifiers = [['ctrlKey', 'ControlLeft', 'ControlRight'], ['shiftKey', 'ShiftLeft', 'ShiftRight'], ['altKey', 'AltLeft', 'AltRight'], ['metaKey', 'MetaLeft', 'MetaRight']];
  const reconcileModifiers = (e) => {
    for (const [flag, left, right] of modifiers) {
      const down = held.has(left) || held.has(right);
      if (e[flag] && !down) { held.add(left); queue.push(`k ${left}`); }
      if (!e[flag] && down) {
        for (const code of [left, right]) if (held.delete(code)) queue.push(`K ${code}`);
      }
    }
  };
  canvas.addEventListener('pointerdown', reconcileModifiers, { capture: true });

  window.addEventListener('keydown', (e) => {
    reconcileModifiers(e); // modifiers first, so e.g. ctrl+enter arrives as ctrl down -> enter down
    if (!e.repeat && !held.has(e.code)) { held.add(e.code); queue.push(`k ${e.code}`); }
    if (e.key.length === 1 && !e.ctrlKey && !e.metaKey) queue.push(`t ${encodeURIComponent(e.key)}`);
    if (swallow.has(e.code) || e.ctrlKey) e.preventDefault();
  });
  window.addEventListener('keyup', (e) => {
    if (held.delete(e.code)) queue.push(`K ${e.code}`);
    reconcileModifiers(e);
  });
  window.addEventListener('blur', () => { held.clear(); queue.push('b'); });

  globalThis.osuWeb = {
    audio: createAudio(),
    video: createVideo(),
    getCanvasWidth: () => canvas.width,
    getCanvasHeight: () => canvas.height,
    getDevicePixelRatio: () => window.devicePixelRatio || 1,
    getRefreshRate: () => 60,
    hasFocus: () => document.hasFocus(),
    setTitle: (t) => { document.title = t; },
    openUrl: (url) => { window.open(url, '_blank', 'noopener'); },
    takeInputEvents: () => {
      if (queue.length === 0) return null;
      const s = queue.join('\n');
      queue.length = 0;
      return s;
    },
    fetchShaderSync: (filename, vertex, fragment, target) =>
      syncText('GET', 'shader-cache/' + filename.replaceAll('#', '_') + '.b64')
      ?? syncText('POST', '__shader', JSON.stringify({ filename, vertex, fragment, target })),
  };
}

// ---- audio ----------------------------------------------------------------
// Web Audio backend used by osu.Framework.Audio.Web (TrackWeb / SampleWeb).
// Buffers hold decoded audio; voices are playable instances (source -> gain -> panner -> destination).
function createAudio() {
  const ctx = new AudioContext({ latencyHint: 'interactive' });

  // All voices go through a master gain; ?mute=1 silences the page (useful for automated testing).
  const master = ctx.createGain();
  master.gain.value = new URLSearchParams(location.search).get('mute') === '1' ? 0 : 1;
  master.connect(ctx.destination);

  // Autoplay policy: the context starts suspended until a user gesture.
  const resume = () => { if (ctx.state !== 'running') ctx.resume(); };
  for (const ev of ['pointerdown', 'keydown', 'touchstart'])
    window.addEventListener(ev, resume, { capture: true });

  const buffers = new Map(); // id -> { state: 0 loading | 1 ready | -1 failed, buffer }
  const voices = new Map();  // id -> voice
  let nextId = 1;

  function stopSource(v) {
    if (!v.source) return;
    v.source.onended = null;
    try { v.source.stop(); } catch { /* already stopped */ }
    v.source.disconnect();
    v.source = null;
  }

  return {
    now: () => ctx.currentTime,
    // Time between scheduling audio and it being heard (seconds).
    outputLatency: () => (ctx.outputLatency || 0) + (ctx.baseLatency || 0),
    isRunning: () => ctx.state === 'running',

    createBuffer: (bytes) => {
      const id = nextId++;
      const entry = { state: 0, buffer: null };
      buffers.set(id, entry);
      // bytes is a MemoryView over managed memory; copy it before the call returns.
      const copy = bytes.slice();
      // Beatmaps often ship tiny/empty .wav files to silence hitsounds: treat anything too small to decode as silence.
      if (copy.length < 128) {
        entry.buffer = ctx.createBuffer(1, 1, ctx.sampleRate);
        entry.state = 1;
        return id;
      }
      const length = copy.length; // decodeAudioData detaches the buffer
      ctx.decodeAudioData(copy.buffer).then(
        (b) => { entry.buffer = b; entry.state = 1; },
        (e) => {
          // Small undecodable files (header-only .wav used to mute hitsounds) are silence; anything bigger is a real failure.
          if (length < 4096) {
            entry.buffer = ctx.createBuffer(1, 1, ctx.sampleRate);
            entry.state = 1;
          } else {
            console.warn('[audio] decode failed', e);
            entry.state = -1;
          }
        });
      return id;
    },
    // Returns a buffer id holding `id`'s audio time-stretched by `tempo` (pitch preserved), computing it once per tempo.
    // Returns `id` itself for tempo 1, and -1 if the source isn't decoded yet.
    stretchedBuffer: (id, tempo) => {
      const source = buffers.get(id);
      if (!source || source.state !== 1) return -1;
      if (Math.abs(tempo - 1) < 1e-3) return id;

      source.stretched ??= new Map();
      const key = tempo.toFixed(3);
      let stretchedId = source.stretched.get(key);

      if (stretchedId === undefined) {
        stretchedId = nextId++;
        const t0 = performance.now();
        buffers.set(stretchedId, { state: 1, buffer: timeStretch(ctx, source.buffer, tempo) });
        console.log(`[audio] time-stretched ${source.buffer.duration.toFixed(1)}s by ${key} in ${(performance.now() - t0).toFixed(0)} ms`);
        source.stretched.set(key, stretchedId);
      }

      return stretchedId;
    },
    voiceSetBuffer: (id, bufferId) => { const v = voices.get(id); if (v) v.bufferId = bufferId; },
    bufferState: (id) => buffers.get(id)?.state ?? -1,
    bufferDuration: (id) => buffers.get(id)?.buffer?.duration ?? 0,
    disposeBuffer: (id) => {
      for (const stretchedId of buffers.get(id)?.stretched?.values() ?? []) buffers.delete(stretchedId);
      buffers.delete(id);
    },

    createVoice: (bufferId) => {
      const id = nextId++;
      const gain = ctx.createGain();
      const panner = ctx.createStereoPanner();
      gain.connect(panner).connect(master);
      voices.set(id, { bufferId, gain, panner, source: null, playing: false, rate: 1, loop: false });
      return id;
    },
    // Starts playback at `offset` seconds into the buffer. Returns the context time playback was scheduled at.
    voicePlay: (id, offset, rate, loop) => {
      const v = voices.get(id);
      const b = buffers.get(v?.bufferId);
      if (!v || !b || b.state !== 1) return -1;
      stopSource(v);
      const src = ctx.createBufferSource();
      src.buffer = b.buffer;
      src.playbackRate.value = rate;
      src.loop = loop;
      src.connect(v.gain);
      src.onended = () => { if (v.source === src) { v.playing = false; v.source = null; } };
      const when = ctx.currentTime;
      src.start(when, Math.max(0, Math.min(offset, b.buffer.duration)));
      v.source = src;
      v.playing = true;
      v.rate = rate;
      v.loop = loop;
      return when;
    },
    voiceStop: (id) => {
      const v = voices.get(id);
      if (!v) return;
      stopSource(v);
      v.playing = false;
    },
    voiceIsPlaying: (id) => voices.get(id)?.playing ?? false,
    voiceSetVolume: (id, volume) => { const v = voices.get(id); if (v) v.gain.gain.value = volume; },
    voiceSetPan: (id, pan) => { const v = voices.get(id); if (v) v.panner.pan.value = pan; },
    voiceSetRate: (id, rate) => {
      const v = voices.get(id);
      if (!v) return;
      v.rate = rate;
      if (v.source) v.source.playbackRate.value = rate;
    },
    voiceSetLoop: (id, loop) => {
      const v = voices.get(id);
      if (!v) return;
      v.loop = loop;
      if (v.source) v.source.loop = loop;
    },
    disposeVoice: (id) => {
      const v = voices.get(id);
      if (!v) return;
      stopSource(v);
      v.panner.disconnect();
      v.gain.disconnect();
      voices.delete(id);
    },
  };
}

// ---- video ----------------------------------------------------------------
// Backing for osu.Framework's WebVideo. Two kinds of source, both exposed through the same API:
//  - <video> element: whatever the browser plays natively (mp4/webm).
//  - AVI containing H.264 (common in older beatmaps, unsupported by <video>): demuxed here and decoded with
//    WebCodecs' VideoDecoder.
// Frames are copied into a GL texture by web_gl_upload_video (webgl_shim.c) via source(id).
// Videos are silent — audio comes from the beatmap track.
function createVideo() {
  const videos = new Map();
  let nextId = 1;

  function elementSource(bytes) {
    const element = document.createElement('video');
    element.muted = true;
    element.playsInline = true;
    element.preload = 'auto';
    const url = URL.createObjectURL(new Blob([bytes]));
    element.src = url;
    let failed = false;
    element.addEventListener('error', () => { failed = true; console.warn('[video] cannot play this format in the browser', element.error); });

    return {
      state: () => failed ? -1 : (element.readyState >= 2 && element.videoWidth > 0 ? 1 : 0),
      width: () => element.videoWidth,
      height: () => element.videoHeight,
      duration: () => Number.isFinite(element.duration) ? element.duration : 0,
      source: () => element.readyState >= 2 ? element : null,
      sync: (seconds, rate, playing) => {
        if (failed) return;
        if (Math.abs(element.currentTime - seconds) > 0.15) element.currentTime = seconds;
        const r = Math.min(16, Math.max(0.0625, rate || 1));
        if (element.playbackRate !== r) element.playbackRate = r;
        if (playing && element.paused) element.play().catch(() => { });
        if (!playing && !element.paused) element.pause();
      },
      dispose: () => {
        element.pause();
        element.removeAttribute('src');
        element.load();
        URL.revokeObjectURL(url);
      },
    };
  }

  const lastFrameKey = new Map();

  function freshSource(id) {
    const v = videos.get(id);
    const src = v?.source();
    if (!src) return null;
    // A VideoFrame is a new object per decoded frame; an element advances its currentTime.
    const key = src instanceof HTMLVideoElement ? src.currentTime : src;
    if (lastFrameKey.get(id) === key) return null;
    lastFrameKey.set(id, key);
    return src;
  }

  return {
    create: (bytes) => {
      const id = nextId++;
      const data = bytes.slice(); // copy out of managed memory
      let source = null;
      try {
        source = aviH264Source(data);
      } catch (e) {
        console.warn('[video] AVI/H.264 path failed, falling back to <video>', e);
      }
      videos.set(id, source ?? elementSource(data));
      return id;
    },
    // Returns the frame source only when it holds a frame not yet handed out (videos run at ~24-60 fps, rendering at up to
    // the display rate), so the GL upload is skipped when nothing changed.
    source: (id) => freshSource(id),
    element: (id) => freshSource(id), // name used by older builds of webgl_shim.c
    // 0 = loading, 1 = has a frame, -1 = failed
    state: (id) => videos.get(id)?.state() ?? -1,
    width: (id) => videos.get(id)?.width() ?? 0,
    height: (id) => videos.get(id)?.height() ?? 0,
    duration: (id) => videos.get(id)?.duration() ?? 0,
    sync: (id, seconds, rate, playing) => videos.get(id)?.sync(seconds, rate, playing),
    dispose: (id) => { videos.get(id)?.dispose(); videos.delete(id); lastFrameKey.delete(id); },
  };
}

// Demuxes an AVI file with an H.264 video stream and decodes it on demand with WebCodecs.
// Returns null if the data isn't AVI/H.264 (or WebCodecs is unavailable), so the caller can fall back.
function aviH264Source(data) {
  if (typeof VideoDecoder === 'undefined') return null;
  const ascii = (o, n = 4) => String.fromCharCode(...data.subarray(o, o + n));
  if (data.length < 64 || ascii(0) !== 'RIFF' || ascii(8) !== 'AVI ') return null;

  const view = new DataView(data.buffer, data.byteOffset, data.byteLength);
  const u32 = (o) => view.getUint32(o, true);

  // Walk RIFF chunks/lists to find avih, the video strh/strf, movi and idx1.
  let microSecPerFrame = 0, width = 0, height = 0, handler = '', moviStart = -1, idx1 = -1, idx1Size = 0;
  let videoStream = -1, streamIndex = 0;
  const walk = (start, end) => {
    let o = start;
    while (o + 8 <= end) {
      const id = ascii(o), size = u32(o + 4), body = o + 8;
      if (id === 'LIST') {
        const type = ascii(body);
        if (type === 'movi') moviStart = body; // idx1 offsets are relative to the 'movi' fourcc
        else walk(body + 4, body + size);
      } else if (id === 'avih') {
        microSecPerFrame = u32(body);
      } else if (id === 'strh') {
        if (ascii(body) === 'vids' && videoStream < 0) { videoStream = streamIndex; handler = ascii(body + 4).toUpperCase(); }
        streamIndex++;
      } else if (id === 'strf' && videoStream === streamIndex - 1 && width === 0) {
        width = view.getInt32(body + 4, true);
        height = Math.abs(view.getInt32(body + 8, true));
        const compression = ascii(body + 16).toUpperCase();
        if (!/^[A-Z0-9]{4}$/.test(handler)) handler = compression;
      } else if (id === 'idx1') {
        idx1 = body;
        idx1Size = size;
      }
      o = body + size + (size & 1);
    }
  };
  walk(12, data.length);

  if (!['H264', 'AVC1', 'X264'].includes(handler) || moviStart < 0 || idx1 < 0 || !width || !height || !microSecPerFrame) return null;

  // Video chunk index entries: "NNdc"/"NNdb" for our stream.
  const prefix = String(videoStream).padStart(2, '0');
  const frames = [];
  for (let o = idx1; o + 16 <= idx1 + idx1Size; o += 16) {
    const ckid = ascii(o);
    if (ckid !== prefix + 'dc' && ckid !== prefix + 'db') continue;
    const offset = u32(o + 8);
    const size = u32(o + 12);
    // Offsets are usually relative to 'movi', but some writers use absolute file offsets.
    const absolute = ascii(offset) === ckid ? offset : moviStart + offset;
    if (size === 0) { frames.push(null); continue; } // dropped frame: previous frame stays
    frames.push({ start: absolute + 8, size, key: (u32(o + 4) & 0x10) !== 0 });
  }
  if (frames.length === 0) return null;

  // Codec string from the first SPS (AVI H.264 is stored as an Annex B byte stream).
  const first = frames.find(f => f && f.key);
  if (!first) return null;
  const firstData = data.subarray(first.start, first.start + first.size);
  let codec = null;
  for (let i = 0; i + 6 < firstData.length; i++) {
    if (firstData[i] === 0 && firstData[i + 1] === 0 && firstData[i + 2] === 1 && (firstData[i + 3] & 0x1f) === 7) {
      const hex = (b) => b.toString(16).padStart(2, '0');
      codec = `avc1.${hex(firstData[i + 4])}${hex(firstData[i + 5])}${hex(firstData[i + 6])}`;
      break;
    }
  }
  if (!codec) return null;

  // SPS/PPS (NAL types 7/8) from the first keyframe. Many AVI muxers only store them once, so they're re-sent ahead of
  // the first keyframe after every decoder (re)configuration, otherwise seeking to a later keyframe fails to decode.
  const parameterSets = (() => {
    const parts = [];
    const starts = [];
    for (let i = 0; i + 3 < firstData.length; i++)
      if (firstData[i] === 0 && firstData[i + 1] === 0 && firstData[i + 2] === 1) starts.push(i);
    for (let n = 0; n < starts.length; n++) {
      const begin = starts[n] > 0 && firstData[starts[n] - 1] === 0 ? starts[n] - 1 : starts[n];
      const end = n + 1 < starts.length ? (firstData[starts[n + 1] - 1] === 0 ? starts[n + 1] - 1 : starts[n + 1]) : firstData.length;
      const type = firstData[starts[n] + 3] & 0x1f;
      if (type === 7 || type === 8) parts.push(firstData.subarray(begin, end));
    }
    const total = parts.reduce((a, p) => a + p.length, 0);
    const out = new Uint8Array(total);
    let o = 0;
    for (const p of parts) { out.set(p, o); o += p.length; }
    return out;
  })();
  const hasSps = (bytes) => {
    for (let i = 0; i + 3 < bytes.length && i < 256; i++)
      if (bytes[i] === 0 && bytes[i + 1] === 0 && bytes[i + 2] === 1 && (bytes[i + 3] & 0x1f) === 7) return true;
    return false;
  };
  let needsParameterSets = false;

  const frameUs = microSecPerFrame;
  const duration = frames.length * frameUs / 1e6;
  let failed = false;
  let current = null;   // newest decoded VideoFrame not beyond the target
  let target = 0;       // target frame index
  let nextToDecode = 0; // next chunk index to feed to the decoder
  let decoder = null;

  const keyFrameAtOrBefore = (index) => {
    for (let i = Math.min(index, frames.length - 1); i >= 0; i--) if (frames[i]?.key) return i;
    return frames.indexOf(first);
  };

  const createDecoder = () => {
    if (decoder && decoder.state !== 'closed') decoder.close();
    decoder = new VideoDecoder({
      output: (frame) => {
        const index = Math.round(frame.timestamp / frameUs);
        if (index <= target + 1 && (!current || frame.timestamp >= current.timestamp)) {
          current?.close();
          current = frame;
        } else {
          frame.close();
        }
      },
      error: (e) => { console.warn('[video] decode error', e); failed = true; },
    });
    decoder.configure({ codec, codedWidth: width, codedHeight: height, optimizeForLatency: true });
    needsParameterSets = true;
  };

  const seekTo = (index) => {
    createDecoder();
    current?.close();
    current = null;
    nextToDecode = keyFrameAtOrBefore(index);
  };

  createDecoder();

  // Decode the first frame right away: the game only starts syncing once a frame (and the size) is available.
  queueMicrotask(() => source.sync(0, 1, false));

  console.log(`[video] AVI ${width}x${height} ${codec}, ${frames.length} frames @ ${(1e6 / frameUs).toFixed(3)} fps (WebCodecs)`);

  const source = {
    state: () => failed ? -1 : (current ? 1 : 0),
    width: () => width,
    height: () => height,
    duration: () => duration,
    source: () => current,
    sync: (seconds, rate, playing) => {
      if (failed || !decoder || decoder.state === 'closed') return;
      const wanted = Math.max(0, Math.min(frames.length - 1, Math.floor(seconds * 1e6 / frameUs)));
      // Restart from a keyframe when jumping backwards or far ahead.
      if (wanted < target - 1 || wanted > nextToDecode + 90) seekTo(wanted);
      target = wanted;
      // Feed frames up to a little past the target, keeping the decoder queue shallow.
      while (nextToDecode <= Math.min(frames.length - 1, target + 2) && decoder.decodeQueueSize < 8) {
        const f = frames[nextToDecode];
        if (f) {
          let chunk = data.subarray(f.start, f.start + f.size);
          if (f.key && needsParameterSets) {
            if (!hasSps(chunk) && parameterSets.length > 0) {
              const joined = new Uint8Array(parameterSets.length + chunk.length);
              joined.set(parameterSets, 0);
              joined.set(chunk, parameterSets.length);
              chunk = joined;
            }
            needsParameterSets = false;
          }
          decoder.decode(new EncodedVideoChunk({
            type: f.key ? 'key' : 'delta',
            timestamp: nextToDecode * frameUs,
            data: chunk,
          }));
        }
        nextToDecode++;
      }
    },
    dispose: () => {
      current?.close();
      current = null;
      if (decoder && decoder.state !== 'closed') decoder.close();
    },
  };

  return source;
}

// Pitch-preserving time stretch (WSOLA: waveform-similarity overlap-add).
// Output duration = input duration / tempo. Segments of ~40 ms are overlap-added with a Hann window at 50% overlap;
// each segment's read position is nudged (±6 ms) to best match the continuation of the previous segment, which avoids
// phasing artifacts. Correlation is computed on a decimated mono mix to keep a full song to roughly 100–200 ms of work.
function timeStretch(ctx, input, tempo) {
  const sampleRate = input.sampleRate;
  const channels = input.numberOfChannels;
  const inLength = input.length;
  const frame = Math.round(sampleRate * 0.04) & ~1;
  const synthesisHop = frame / 2;
  const analysisHop = synthesisHop * tempo;
  const searchRadius = Math.round(sampleRate * 0.006);
  const outLength = Math.max(1, Math.ceil(inLength / tempo));

  const window = new Float32Array(frame);
  for (let i = 0; i < frame; i++) window[i] = 0.5 - 0.5 * Math.cos((2 * Math.PI * i) / frame);

  const inData = [];
  for (let c = 0; c < channels; c++) inData.push(input.getChannelData(c));

  // mono mix for similarity search
  const mono = new Float32Array(inLength);
  for (let c = 0; c < channels; c++) {
    const d = inData[c];
    for (let i = 0; i < inLength; i++) mono[i] += d[i] / channels;
  }

  const output = ctx.createBuffer(channels, outLength, sampleRate);
  const outData = [];
  for (let c = 0; c < channels; c++) outData.push(output.getChannelData(c));

  const compareLength = synthesisHop;
  const compareStep = 4;
  const searchStep = 2;

  let previousRead = 0;

  for (let k = 0; ; k++) {
    const outPos = k * synthesisHop;
    if (outPos >= outLength) break;

    const nominal = Math.round(k * analysisHop);
    let best = nominal;

    if (k > 0) {
      // what the previous segment would naturally continue with
      const natural = previousRead + synthesisHop;
      let bestScore = -Infinity;

      for (let d = -searchRadius; d <= searchRadius; d += searchStep) {
        const candidate = nominal + d;
        if (candidate < 0 || candidate + compareLength >= inLength || natural + compareLength >= inLength) continue;

        let score = 0;
        for (let i = 0; i < compareLength; i += compareStep)
          score += mono[candidate + i] * mono[natural + i];

        if (score > bestScore) { bestScore = score; best = candidate; }
      }
    }

    previousRead = best;

    for (let c = 0; c < channels; c++) {
      const src = inData[c];
      const dst = outData[c];
      for (let i = 0; i < frame; i++) {
        const o = outPos + i;
        const s = best + i;
        if (o >= outLength || s >= inLength) break;
        dst[o] += src[s] * window[i];
      }
    }
  }

  return output;
}

// ---- profiling (development) ----------------------------------------------
// window.__profile(seconds) samples JS+wasm stacks with the JS Self-Profiling API (needs the
// "Document-Policy: js-profiling" header, sent by tools/DevServer) and resolves wasm function indices
// through dotnet.native.*.js.symbols (WasmEmitSymbolMap). Returns the top functions by self and total time.
window.__profile = async (seconds = 5, top = 40) => {
  if (typeof Profiler === 'undefined') return 'Profiler API unavailable (missing Document-Policy: js-profiling?)';

  let symbols = new Map();
  const wasmEntry = performance.getEntriesByType('resource').find(e => /dotnet\.native\.[^/]*\.wasm/.test(e.name));
  if (wasmEntry) {
    const symbolsUrl = wasmEntry.name.replace(/\.wasm$/, '.js.symbols');
    const response = await fetch(symbolsUrl);
    if (response.ok) {
      for (const line of (await response.text()).split('\n')) {
        const i = line.indexOf(':');
        if (i > 0) symbols.set(Number(line.slice(0, i)), line.slice(i + 1));
      }
    }
  }

  const resolve = (name) => {
    const m = /wasm-function\[(\d+)\]|^\$?func(\d+)$/.exec(name || '');
    const index = m ? Number(m[1] ?? m[2]) : NaN;
    return Number.isNaN(index) ? (name || '(anonymous)') : (symbols.get(index) ?? name);
  };

  const profiler = new Profiler({ sampleInterval: 1, maxBufferSize: 200000 });
  await new Promise(r => setTimeout(r, seconds * 1000));
  const trace = await profiler.stop();

  const self = new Map(), total = new Map();
  let counted = 0;
  for (const sample of trace.samples) {
    if (sample.stackId === undefined) continue;
    counted++;
    const seen = new Set();
    let stackId = sample.stackId, first = true;
    while (stackId !== undefined) {
      const stack = trace.stacks[stackId];
      const name = resolve(trace.frames[stack.frameId].name);
      if (first) { self.set(name, (self.get(name) ?? 0) + 1); first = false; }
      if (!seen.has(name)) { total.set(name, (total.get(name) ?? 0) + 1); seen.add(name); }
      stackId = stack.parentId;
    }
  }

  const fmt = (map) => [...map.entries()].sort((a, b) => b[1] - a[1]).slice(0, top)
    .map(([n, c]) => `${(100 * c / Math.max(1, counted)).toFixed(1).padStart(5)}%  ${n.slice(0, 160)}`).join('\n');
  const idle = trace.samples.length - counted;
  return `samples: ${trace.samples.length} (idle ${idle}), symbols: ${symbols.size}\n--- self ---\n${fmt(self)}\n--- total ---\n${fmt(total)}`;
};

// window.__measure(frames): per-frame CPU time (around the C# frame call) and GPU time (EXT_disjoint_timer_query_webgl2),
// measured one frame at a time so GPU work doesn't overlap. Development aid for frame-rate work.
window.__measure = async (frames = 40) => {
  const gl = document.getElementById('canvas').getContext('webgl2');
  const ext = gl.getExtension('EXT_disjoint_timer_query_webgl2');
  const cpu = [], gpu = [];

  for (let i = 0; i < frames; i++) {
    const q = ext ? gl.createQuery() : null;
    if (q) gl.beginQuery(ext.TIME_ELAPSED_EXT, q);
    const start = performance.now();
    window.__bench(1);
    cpu.push(performance.now() - start);
    if (!q) continue;
    gl.endQuery(ext.TIME_ELAPSED_EXT);
    let tries = 0;
    while (!gl.getQueryParameter(q, gl.QUERY_RESULT_AVAILABLE) && tries++ < 100) await new Promise(r => setTimeout(r, 2));
    if (tries < 100 && !gl.getParameter(ext.GPU_DISJOINT_EXT)) gpu.push(gl.getQueryParameter(q, gl.QUERY_RESULT) / 1e6);
    gl.deleteQuery(q);
  }

  const summary = (values) => {
    if (values.length === 0) return null;
    const sorted = [...values].sort((a, b) => a - b);
    const avg = sorted.reduce((a, b) => a + b, 0) / sorted.length;
    return { avg: +avg.toFixed(2), p90: +sorted[Math.floor(sorted.length * 0.9)].toFixed(2), max: +sorted[sorted.length - 1].toFixed(2) };
  };

  return { resolution: [gl.drawingBufferWidth, gl.drawingBufferHeight], cpu: summary(cpu), gpu: summary(gpu) };
};

// Drives frames from requestAnimationFrame and exposes a benchmark hook (window.__bench).
export function runFrameLoop(frame, statusElement) {
  window.__bench = (frames = 300) => {
    const times = [];
    for (let i = 0; i < frames; i++) {
      const s = performance.now();
      frame();
      times.push(performance.now() - s);
    }
    times.sort((a, b) => a - b);
    const avg = times.reduce((a, b) => a + b, 0) / times.length;
    const pct = (p) => times[Math.min(times.length - 1, Math.floor(times.length * p))];
    return { frames, avg: +avg.toFixed(2), p50: +pct(0.5).toFixed(2), p95: +pct(0.95).toFixed(2), p99: +pct(0.99).toFixed(2), max: +times[times.length - 1].toFixed(2) };
  };

  // Which GPU the browser is rendering with (hybrid laptops may pick the integrated one).
  let gpu = '';
  try {
    const gl = document.getElementById('canvas')?.getContext('webgl2');
    const info = gl?.getExtension('WEBGL_debug_renderer_info');
    if (info) gpu = gl.getParameter(info.UNMASKED_RENDERER_WEBGL);
  } catch { }
  window.__gpu = gpu;

  let frames = 0, last = performance.now(), worst = 0, totalCost = 0;
  function tick(t) {
    const start = performance.now();
    frame();
    const cost = performance.now() - start;
    worst = Math.max(worst, cost);
    totalCost += cost;
    frames++;
    if (t - last >= 1000) {
      const fps = Math.round(frames * 1000 / (t - last));
      const avg = totalCost / Math.max(1, frames);
      if (statusElement) statusElement.textContent = `${driver} fps: ${fps} | cpu avg ${avg.toFixed(1)} ms, worst ${worst.toFixed(1)} ms`;
      window.__stats = { fps, avg: +avg.toFixed(2), worst: +worst.toFixed(1), gpu };
      frames = 0; worst = 0; totalCost = 0; last = t;
    }
  }

  // ?driver=timer paces frames with a MessageChannel instead of requestAnimationFrame.
  // Only for testing: browsers throttle rAF heavily for hidden/occluded pages.
  const driver = new URLSearchParams(location.search).get('driver') === 'timer' ? 'timer' : 'rAF';

  if (driver === 'timer') {
    const channel = new MessageChannel();
    let next = performance.now();
    channel.port1.onmessage = () => {
      const now = performance.now();
      if (now >= next) {
        next = Math.max(next + 1000 / 60, now);
        tick(now);
      }
      // Not setTimeout: timers are throttled to ~1/s (or less) in background pages, MessageChannel tasks are not.
      channel.port2.postMessage(0);
    };
    channel.port2.postMessage(0);
  } else {
    const loop = (t) => { tick(t); requestAnimationFrame(loop); };
    requestAnimationFrame(loop);
  }
}
