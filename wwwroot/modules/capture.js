/* Capture view: instant replay, screen recorder, GIF maker, recordings library and key overlay.
   Host module: Modules/Capture/CaptureModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  const TABS = [
    { id: 'replay', label: 'Instant replay', icon: 'clock-counter-clockwise' },
    { id: 'record', label: 'Recorder', icon: 'record' },
    { id: 'gif', label: 'GIF maker', icon: 'film-slate' },
    { id: 'library', label: 'Library', icon: 'folder-open' },
    { id: 'overlay', label: 'Key overlay', icon: 'keyboard' }
  ];

  const ui = {
    tab: 'replay',
    state: null,
    stats: null,
    devices: { mics: [], webcams: [], webcamsListed: false },
    windows: [],
    library: { folder: '', items: [], totalSize: 0 },
    gif: null,
    gifSource: '',
    gifStart: 0,
    gifEnd: 0,
    keys: [],
    visible: false
  };
  let root = null;

  /* ---------- helpers ---------- */

  const $ = (sel) => root && root.querySelector(sel);
  const $$ = (sel) => (root ? Array.from(root.querySelectorAll(sel)) : []);

  function fmtTime(sec) {
    const s = Math.max(0, Math.floor(Number(sec) || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const r = String(s % 60).padStart(2, '0');
    return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${r}` : `${m}:${r}`;
  }

  function fmtPct(v) {
    const n = Number(v) || 0;
    return (n < 10 ? n.toFixed(1) : n.toFixed(0)) + '%';
  }

  function fmtDate(iso) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    return d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }) + ', ' +
      d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  }

  const settings = () => (ui.state && ui.state.settings) || {};
  const ffReady = () => ui.state && ui.state.ffmpeg && ui.state.ffmpeg.state === 'ready';

  function setSetting(key, value) {
    if (ui.state) ui.state.settings[key] = value;
    MK.send('capture.settings', { [key]: value });
  }

  function bindButton(type, target, label, name, text = 'Bind to key') {
    return `<button class="btn btn-sm" type="button" data-bind="${type}|${target}|${esc(label)}|${esc(name)}" title="Bind &quot;${esc(label)}&quot; to a macro key"><i data-icon="keyboard"></i>${esc(text)}</button>`;
  }

  function bindingNote(type, target) {
    const list = MK.bindingsFor ? MK.bindingsFor(type, target) : [];
    if (!list.length) return '';
    return `<span class="cap-bound"><i data-icon="keyboard"></i>${esc(list.map((b) => MK.describeBinding(b)).join(', '))}</span>`;
  }

  function segmented(key, options, value) {
    return `<div class="segmented cap-seg" data-seg="${key}">${options.map(([v, label]) =>
      `<button type="button" data-v="${esc(String(v))}" class="${String(v) === String(value) ? 'active' : ''}">${esc(label)}</button>`).join('')}</div>`;
  }

  function settingRow(title, sub, control, extra = '') {
    return `<div class="setting-row cap-row" ${extra}><div><strong>${esc(title)}</strong>${sub ? `<span>${sub}</span>` : ''}</div><div class="cap-row-control">${control}</div></div>`;
  }

  function switchHtml(key, checked, attrs = '') {
    return `<label class="switch"><input type="checkbox" data-set="${key}" ${checked ? 'checked' : ''} ${attrs} /><span class="slider"></span></label>`;
  }

  function displayOptions(selected) {
    const displays = (ui.state && ui.state.displays) || [];
    if (!displays.length) return '<option value="">No display found</option>';
    const primary = displays.find((d) => d.primary) || displays[0];
    const sel = displays.some((d) => d.id === selected) ? selected : primary.id;
    return displays.map((d) => `<option value="${esc(d.id)}" ${d.id === sel ? 'selected' : ''}>${esc(d.label)}</option>`).join('');
  }

  function micOptions(selected) {
    const mics = ui.devices.mics || [];
    return `<option value="" ${!selected ? 'selected' : ''}>Default microphone</option>` +
      mics.map((m) => `<option value="${esc(m.id)}" ${m.id === selected ? 'selected' : ''}>${esc(m.name)}</option>`).join('');
  }

  function meterLevel(v) {
    if (v == null || v < 0) return '';
    const pct = Math.min(100, Math.round(Math.sqrt(Math.max(0, v)) * 100));
    return `<div class="cap-level" title="Level"><span style="width:${pct}%"></span></div>`;
  }

  /* ---------- ffmpeg card (shown until ffmpeg is installed) ---------- */

  function renderFfmpeg() {
    const host = $('#capFfmpeg');
    if (!host || !ui.state) return;
    const f = ui.state.ffmpeg;
    if (f.state === 'ready') {
      host.innerHTML = '';
      host.classList.add('hidden');
      return;
    }
    host.classList.remove('hidden');
    const busy = ['downloading', 'verifying', 'extracting'].includes(f.state);
    const pct = Math.round((f.progress || 0) * 100);
    let body;
    if (f.state === 'checking') {
      body = '<div class="status-line"><span class="spinner"></span><span>Checking ffmpeg…</span></div>';
    } else if (busy) {
      const label = f.state === 'downloading'
        ? `Downloading ${MK.formatBytes(f.downloaded)}${f.total ? ' of ' + MK.formatBytes(f.total) : ''}`
        : f.state === 'verifying' ? 'Checking the SHA-256 against the release checksums' : 'Extracting ffmpeg.exe and ffprobe.exe';
      body = `<div class="cap-dl"><div class="row-between"><span class="muted">${esc(label)}</span><span class="cap-num">${f.state === 'downloading' ? pct + '%' : ''}</span></div>
        <div class="meter"><span style="width:${f.state === 'downloading' ? pct : 100}%"></span></div></div>`;
    } else {
      body = f.state === 'error' && f.error ? `<div class="notice bad"><i data-icon="warning-circle"></i><div>${esc(f.error)}</div></div>` : '';
    }
    host.innerHTML = `
      <div class="card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="download-simple"></i></span>
          <div><h3>Get ffmpeg to start capturing</h3>
            <p>Capture uses ffmpeg, a free separate program (GPL). About 200 MB from the official BtbN builds on GitHub, checked against the release's SHA-256 before it is installed.</p></div>
        </div>
        <div class="card-actions">
          ${busy ? '<button class="btn" type="button" data-act="cancelInstall"><i data-icon="x"></i>Cancel</button>'
            : `<button class="btn btn-primary" type="button" data-act="${f.state === 'error' ? 'reinstallFfmpeg' : 'installFfmpeg'}"><i data-icon="download-simple"></i>${f.state === 'error' ? 'Download again' : 'Download ffmpeg'}</button>`}
        </div>
      </div>
      ${body ? `<div class="card-body">${body}</div>` : ''}`;
    MK.hydrate(host);
  }

  function renderToolsLine() {
    const host = $('#capTools');
    if (!host || !ui.state) return;
    const f = ui.state.ffmpeg;
    const e = ui.state.encoders;
    if (f.state !== 'ready') { host.innerHTML = ''; return; }
    const version = (f.build.match(/ffmpeg-(n[\d.]+|master)/) || [])[1] || 'installed';
    host.innerHTML = `
      <span class="badge ok"><span class="dot"></span>ffmpeg ${esc(version)}</span>
      ${e.detecting ? '<span class="badge"><span class="spinner cap-spin-xs"></span>Testing encoders…</span>'
        : e.label ? `<span class="badge ${e.hardware ? 'primary' : 'warn'}"><i data-icon="${e.hardware ? 'graphics-card' : 'cpu'}"></i>${esc(e.label)}${e.hardware ? ' · GPU' : ' · CPU'}</span>` : ''}
      <button class="btn btn-quiet btn-sm" type="button" data-act="detectEncoders" ${e.detecting ? 'disabled' : ''}><i data-icon="arrows-clockwise"></i>Test encoders</button>`;
    MK.hydrate(host);
  }

  /* ---------- Instant replay ---------- */

  function replayStatus() {
    const r = ui.state.replay;
    const st = ui.stats && ui.stats.replay;
    const s = settings();
    const buffered = st ? st.buffered : r.buffered;
    const seconds = r.seconds || s.replaySeconds;
    const on = s.replayEnabled;
    let line;
    let cls = '';
    if (!on) line = 'Off. Turn it on to keep the last moments of your screen ready to save.';
    else if (r.state === 'running') { line = buffered >= seconds - 0.5 ? `Buffering · last ${seconds} s ready to save` : `Filling the buffer · ${Math.floor(buffered)} of ${seconds} s`; cls = 'ok'; }
    else if (r.state === 'starting') line = 'Starting the capture…';
    else if (r.state === 'restarting') { line = r.error || 'Restarting…'; cls = 'warn'; }
    else if (r.state === 'error') { line = r.error || 'Stopped with an error.'; cls = 'err'; }
    else line = 'Starting…';
    const pct = on && r.state === 'running' ? Math.min(100, (buffered / seconds) * 100) : 0;
    const cpu = st ? (st.ffmpegCpu || 0) : 0;
    const appCpu = ui.stats ? ui.stats.appCpu || 0 : 0;
    return `
      <div class="cap-replay-status">
        <div class="status-line ${cls}"><span class="cap-dot ${on && r.state === 'running' ? 'live' : ''}"></span><span>${esc(line)}</span></div>
        <div class="meter cap-buffer"><span style="width:${pct}%"></span></div>
      </div>
      <div class="grid-4 cap-stats">
        <div class="stat-tile"><div class="stat-label"><i data-icon="clock"></i>Buffer</div>
          <div class="stat-value">${on && r.state === 'running' ? Math.floor(buffered) : 0}<small> / ${seconds} s</small></div><div class="stat-sub">${esc(r.area || 'Full display')}</div></div>
        <div class="stat-tile"><div class="stat-label"><i data-icon="hard-drive"></i>Ring on disk</div>
          <div class="stat-value">${st && st.disk ? MK.formatBytes(st.disk) : '0 B'}</div><div class="stat-sub">Fixed size, overwritten in place</div></div>
        <div class="stat-tile"><div class="stat-label"><i data-icon="cpu"></i>CPU cost</div>
          <div class="stat-value">${on && r.state === 'running' ? fmtPct(cpu + appCpu) : '0%'}</div><div class="stat-sub">ffmpeg ${fmtPct(cpu)} · app ${fmtPct(appCpu)}</div></div>
        <div class="stat-tile"><div class="stat-label"><i data-icon="graphics-card"></i>Encoder</div>
          <div class="stat-value cap-enc">${esc(r.encoder || ui.state.encoders.label || '–')}</div><div class="stat-sub">${r.gpu ? 'GPU capture and encode (zero-copy)' : r.encoder ? (r.encoder.includes('CPU') ? 'CPU encode: higher cost' : 'GPU encode') : 'Chosen when it starts'}</div></div>
      </div>
      ${r.audioWarning ? `<div class="notice warn"><i data-icon="warning"></i><div>${esc(r.audioWarning)}</div></div>` : ''}`;
  }

  function renderReplay(panel) {
    const s = settings();
    const r = ui.state.replay;
    panel.innerHTML = `
      <section class="card section">
        <div class="card-head">
          <div class="card-title">
            <span class="card-icon"><i data-icon="clock-counter-clockwise"></i></span>
            <div><h3>Instant replay</h3><p>Records continuously into a small rolling buffer. Press your key to save the last <b>${s.replaySeconds} seconds</b> as an MP4.</p></div>
          </div>
          <div class="card-actions"><label class="switch" title="Instant replay"><input type="checkbox" id="capReplayOn" ${s.replayEnabled ? 'checked' : ''} ${ffReady() ? '' : 'disabled'} /><span class="slider"></span></label></div>
        </div>
        <div class="card-body stack">
          <div id="capReplayStatus">${replayStatus()}</div>
          <div class="cap-actions">
            <button class="btn btn-primary btn-lg" type="button" data-act="replaySave" ${r.state === 'running' && !r.saving ? '' : 'disabled'}>
              ${r.saving ? '<span class="spinner cap-spin-xs"></span>Saving…' : '<i data-icon="floppy-disk"></i>Save replay'}</button>
            ${bindButton('capture.replay', 'save', 'Save replay', 'Save replay', 'Save key')}
            ${bindButton('capture.replay', 'toggle', 'Instant replay on/off', 'Replay on/off', 'On/off key')}
            ${bindingNote('capture.replay', 'save')}
          </div>
        </div>
      </section>
      <section class="card section">
        <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="sliders-horizontal"></i></span><div><h3>Replay settings</h3><p>Changes restart the buffer.</p></div></div></div>
        <div class="card-body cap-rows">
          ${settingRow('Display', 'Captured with Desktop Duplication on the GPU.', `<select class="select" data-set="replayDisplay">${displayOptions(s.replayDisplay)}</select>`)}
          ${settingRow('Capture area', r.customArea ? `Custom area: ${esc(r.customArea)}` : 'The whole display.',
            `<button class="btn btn-sm" type="button" data-act="replayArea"><i data-icon="scan"></i>Choose area</button>${r.customArea ? '<button class="btn btn-sm btn-quiet" type="button" data-act="replayAreaClear">Whole display</button>' : ''}`)}
          ${settingRow('Replay length', 'How much is kept and saved.', `<div class="range-row cap-range"><input class="range" type="range" min="15" max="120" step="5" value="${s.replaySeconds}" data-set="replaySeconds" data-num="1" /><span class="range-value" data-out="replaySeconds">${s.replaySeconds} s</span></div>`)}
          ${settingRow('Frame rate', '', segmented('replayFps', [[30, '30 fps'], [60, '60 fps']], s.replayFps))}
          ${settingRow('Quality', 'Higher quality uses more disk for the ring.', segmented('replayQuality', [[0, 'Small'], [1, 'Balanced'], [2, 'High']], s.replayQuality))}
          ${settingRow('System sound', 'What you hear (WASAPI loopback).', switchHtml('replaySystemAudio', s.replaySystemAudio))}
          ${settingRow('Microphone', 'Mixed into the same track.', `${s.replayMic ? `<select class="select cap-mic" data-set="micId">${micOptions(s.micId)}</select>` : ''}${switchHtml('replayMic', s.replayMic)}`)}
        </div>
      </section>`;
  }

  /* ---------- Screen recorder ---------- */

  function recorderBusyHtml() {
    const rec = ui.state.recorder;
    const st = ui.stats && ui.stats.recorder;
    const elapsed = st ? st.elapsed : rec.elapsed;
    const paused = rec.state === 'paused' || rec.state === 'pausing';
    const label = rec.state === 'countdown' ? 'Starting soon…' : rec.state === 'saving' ? 'Saving…' : paused ? 'Paused' : rec.kind === 'gif' ? 'Recording GIF' : 'Recording';
    return `
      <div class="cap-live">
        <span class="cap-rec-dot ${paused ? 'paused' : ''}"></span>
        <div class="cap-live-main"><strong>${esc(label)}</strong><span>${esc(rec.label || '')}${rec.encoder ? ' · ' + esc(rec.encoder) : ''}</span></div>
        <div class="cap-timer">${fmtTime(elapsed)}</div>
        ${rec.kind === 'video' && (rec.state === 'recording' || paused) ? `<button class="btn" type="button" data-act="recordPause"><i data-icon="${paused ? 'play' : 'pause'}"></i>${paused ? 'Resume' : 'Pause'}</button>` : ''}
        ${rec.state !== 'saving' ? '<button class="btn btn-danger-solid" type="button" data-act="recordStop"><i data-icon="stop"></i>Stop</button>' : '<span class="spinner"></span>'}
      </div>
      ${st && rec.state === 'recording' ? `<div class="cap-live-meta"><span>ffmpeg CPU ${fmtPct(st.ffmpegCpu)}</span>${st.system >= 0 ? `<span class="cap-meter-label">System ${meterLevel(st.system)}</span>` : ''}${st.mic >= 0 ? `<span class="cap-meter-label">Mic ${meterLevel(st.mic)}</span>` : ''}</div>` : ''}
      ${rec.audioWarning ? `<div class="notice warn"><i data-icon="warning"></i><div>${esc(rec.audioWarning)}</div></div>` : ''}`;
  }

  function renderRecord(panel) {
    const s = settings();
    const busy = ui.state.recorder.state !== 'idle';
    const mode = s.recMode;
    const cams = ui.devices.webcams || [];
    const camControl = !ui.devices.webcamsListed && !ffReady() ? '<span class="dim">Needs ffmpeg</span>'
      : cams.length === 0 ? '<span class="badge outline">No camera found</span>'
        : `${s.webcam ? `<select class="select" data-set="webcamName"><option value="">Choose a camera</option>${cams.map((c) => `<option value="${esc(c)}" ${c === s.webcamName ? 'selected' : ''}>${esc(c)}</option>`).join('')}</select>` : ''}${switchHtml('webcam', s.webcam)}`;
    panel.innerHTML = `
      <section class="card section">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="record"></i></span>
            <div><h3>Screen recorder</h3><p>Record a display, a window or an area to MP4 (H.264 + AAC). A small timer with pause and stop stays on top, hidden from the recording.</p></div></div>
        </div>
        <div class="card-body stack">
          <div id="capRecLive" class="${busy ? '' : 'hidden'}">${busy ? recorderBusyHtml() : ''}</div>
          <div id="capRecSetup" class="stack ${busy ? 'hidden' : ''}">
            <div class="cap-sources">
              ${[['display', 'monitor', 'Display', 'A whole screen'], ['window', 'app-window', 'Window', 'One app window'], ['region', 'scan', 'Area', 'Drag to select']].map(([id, icon, label, sub]) =>
                `<button type="button" class="toggle-tile cap-source ${mode === id ? 'on' : ''}" data-mode="${id}"><i data-icon="${icon}"></i><span>${label}</span><small>${sub}</small></button>`).join('')}
            </div>
            <div class="cap-source-detail">
              ${mode === 'display' ? `<label class="field"><span>Display</span><select class="select" data-set="recDisplay">${displayOptions(s.recDisplay)}</select></label>` : ''}
              ${mode === 'window' ? `<label class="field"><span>Window</span><div class="select-row"><select class="select" id="capWindow">${ui.windows.length ? ui.windows.map((w) => `<option value="${esc(w.id)}">${esc(w.title)}${w.process ? ' · ' + esc(w.process) : ''}</option>`).join('') : '<option value="">Loading windows…</option>'}</select><button class="icon-btn" type="button" data-act="windows" title="Refresh"><i data-icon="arrows-clockwise"></i></button></div><span class="hint">The window's area is recorded where it is when you start; keep it in place.</span></label>` : ''}
              ${mode === 'region' ? '<p class="hint">When you press Record, drag over the area you want. Esc cancels.</p>' : ''}
            </div>
            <div class="cap-actions">
              <button class="btn btn-primary btn-lg" type="button" data-act="recordStart" ${ffReady() ? '' : 'disabled'}><i data-icon="record"></i>${s.countdown ? `Record in ${s.countdown} s` : 'Record'}</button>
              ${bindButton('capture.record', 'toggle', 'Start/stop recording', 'Record', 'Record key')}
              ${bindButton('capture.record', 'region', 'Record an area', 'Record area', 'Area key')}
              ${bindButton('capture.record', 'window', 'Record the active window', 'Record window', 'Active window key')}
            </div>
            <p class="hint">The same key stops the recording. "Record the active window" records whatever window is in front when you press it.</p>
          </div>
        </div>
      </section>
      <div class="grid-2 cap-grid">
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="microphone"></i></span><div><h3>Sound and camera</h3></div></div></div>
          <div class="card-body cap-rows">
            ${settingRow('System sound', 'What you hear.', switchHtml('recSystemAudio', s.recSystemAudio))}
            ${settingRow('Microphone', '', `${s.recMic ? `<select class="select cap-mic" data-set="micId">${micOptions(s.micId)}</select>` : ''}${switchHtml('recMic', s.recMic)}`)}
            ${settingRow('Webcam bubble', 'A round camera picture in a corner.', camControl)}
            ${s.webcam && cams.length ? settingRow('Bubble', '', `<select class="select" data-set="webcamPosition">${[['bottom-right', 'Bottom right'], ['bottom-left', 'Bottom left'], ['top-right', 'Top right'], ['top-left', 'Top left']].map(([v, l]) => `<option value="${v}" ${s.webcamPosition === v ? 'selected' : ''}>${l}</option>`).join('')}</select><div class="range-row cap-range-sm"><input class="range" type="range" min="120" max="480" step="20" value="${s.webcamSize}" data-set="webcamSize" data-num="1" /><span class="range-value" data-out="webcamSize">${s.webcamSize}px</span></div>`) : ''}
            ${settingRow('Show the mouse pointer', '', switchHtml('recCursor', s.recCursor))}
          </div>
        </section>
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="gear"></i></span><div><h3>Output</h3></div></div></div>
          <div class="card-body cap-rows">
            ${settingRow('Countdown', '', segmented('countdown', [[0, 'Off'], [3, '3 s'], [5, '5 s'], [10, '10 s']], s.countdown))}
            ${settingRow('Frame rate', '', segmented('recFps', [[30, '30'], [60, '60']], s.recFps))}
            ${settingRow('Quality', '', segmented('recQuality', [[0, 'Small'], [1, 'Balanced'], [2, 'High']], s.recQuality))}
            ${settingRow('Encoder', 'Auto picks the GPU encoder that passed the test.', `<select class="select" data-set="encoder"><option value="auto" ${s.encoder === 'auto' ? 'selected' : ''}>Auto${ui.state.encoders.label ? ' (' + esc(ui.state.encoders.label) + ')' : ''}</option>${(ui.state.encoders.working || []).map((e) => `<option value="${e}" ${s.encoder === e ? 'selected' : ''}>${esc(encoderLabel(e))}</option>`).join('')}</select>`)}
          </div>
        </section>
      </div>`;
    if (mode === 'window' && !ui.windows.length) MK.send('capture.windows');
  }

  function encoderLabel(e) {
    return { h264_qsv: 'Intel Quick Sync', h264_nvenc: 'NVIDIA NVENC', h264_amf: 'AMD AMF', libx264: 'x264 (CPU)' }[e] || e;
  }

  /* ---------- GIF maker ---------- */

  function gifSourceOptions() {
    const items = (ui.library.items || []).filter((i) => i.kind === 'video');
    const browsed = ui.gifBrowsedName;
    return `<option value="">Choose a recording…</option>` +
      (browsed ? `<option value="browsed" ${ui.gifSource === 'browsed' ? 'selected' : ''}>${esc(browsed)} (picked file)</option>` : '') +
      items.map((i) => `<option value="${esc(i.id)}" ${ui.gifSource === i.id ? 'selected' : ''}>${esc(i.name)}${i.duration ? ' · ' + fmtTime(i.duration) : ''}</option>`).join('');
  }

  function gifStatusHtml() {
    const g = ui.gif || {};
    const len = Math.max(0, ui.gifEnd - ui.gifStart);
    if (g.busy) {
      return `<div class="cap-dl"><div class="row-between"><span class="muted">${esc(g.stage || 'Working')}…</span><span class="cap-num">${Math.round((g.progress || 0) * 100)}%</span></div><div class="meter"><span style="width:${Math.round((g.progress || 0) * 100)}%"></span></div></div>`;
    }
    const est = g.estimate > 0 ? `About <b>${MK.formatBytes(g.estimate)}</b> for ${len.toFixed(1)} s` : g.estimate === -1 && ui.gifSource ? 'Estimating size…' : '';
    return `<div class="status-line">${est ? MK.icon('info') + `<span>${est}</span>` : ''}</div>${g.error ? `<div class="notice bad"><i data-icon="warning-circle"></i><div>${esc(g.error)}</div></div>` : ''}`;
  }

  function gifPreviewHtml() {
    const g = ui.gif || {};
    if (!g.preview) {
      return `<div class="empty-state small"><div class="empty-art"><i data-icon="image"></i></div><h4>No GIF yet</h4><p>Your latest GIF shows here.</p></div>`;
    }
    return `<div class="cap-gif-preview"><img src="${esc(g.preview)}" alt="" /></div>
      <div class="row-between cap-gif-meta"><div class="list-main"><strong>${esc(g.previewName)}</strong><span>${MK.formatBytes(g.previewSize)}</span></div>
      <button class="btn btn-sm" type="button" data-act="openFolder"><i data-icon="folder-open"></i>Open folder</button></div>`;
  }

  function renderGif(panel) {
    const s = settings();
    const g = ui.gif || {};
    const dur = g.sourceDuration || 0;
    const fpsOpts = [10, 15, 20, 24, 30].map((v) => `<option value="${v}" ${s.gifFps === v ? 'selected' : ''}>${v} fps</option>`).join('');
    const widthOpts = [[320, '320 px'], [480, '480 px'], [640, '640 px'], [800, '800 px'], [1024, '1024 px'], [0, 'Original']].map(([v, l]) => `<option value="${v}" ${s.gifWidth === v ? 'selected' : ''}>${l}</option>`).join('');
    panel.innerHTML = `
      <div class="grid-2 cap-grid">
        <div class="stack cap-gif-left">
          <section class="card">
            <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="scan"></i></span><div><h3>Record a GIF</h3><p>Drag over an area and record up to ${s.gifMaxSeconds} s; it becomes a GIF when you stop.</p></div></div></div>
            <div class="card-body stack">
              ${settingRow('Longest recording', '', `<div class="range-row cap-range"><input class="range" type="range" min="3" max="30" step="1" value="${s.gifMaxSeconds}" data-set="gifMaxSeconds" data-num="1" /><span class="range-value" data-out="gifMaxSeconds">${s.gifMaxSeconds} s</span></div>`)}
              <div class="grid-2"><label class="field"><span>Frame rate</span><select class="select" data-set="gifFps" data-num="1">${fpsOpts}</select></label>
                <label class="field"><span>Width</span><select class="select" data-set="gifWidth" data-num="1">${widthOpts}</select></label></div>
              <div><button class="btn btn-primary" type="button" data-act="gifRecord" ${ffReady() && ui.state.recorder.state === 'idle' ? '' : 'disabled'}><i data-icon="record"></i>Select area and record</button></div>
            </div>
          </section>
          <section class="card">
            <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="scissors"></i></span><div><h3>Convert a clip</h3><p>Trim a recording and turn it into a high-quality GIF (two-pass palette).</p></div></div></div>
            <div class="card-body stack">
              <label class="field"><span>Clip</span><div class="select-row"><select class="select" id="capGifSource">${gifSourceOptions()}</select>
                <button class="btn" type="button" data-act="gifBrowse"><i data-icon="folder-open"></i>Browse</button></div>
                ${g.sourceName && ui.gifSource ? `<span class="hint">${esc(g.sourceName)} · ${fmtTime(dur)}${g.sourceSize ? ' · ' + esc(g.sourceSize) : ''}</span>` : ''}</label>
              <div class="grid-2">
                <label class="field"><span>Start (s)</span><input class="input cap-num" type="number" id="capGifStart" min="0" step="0.1" value="${ui.gifStart.toFixed(1)}" ${dur ? '' : 'disabled'} /></label>
                <label class="field"><span>End (s)</span><input class="input cap-num" type="number" id="capGifEnd" min="0" step="0.1" value="${ui.gifEnd.toFixed(1)}" ${dur ? '' : 'disabled'} /></label>
              </div>
              ${dur ? `<div class="cap-trim"><div class="cap-trim-track"><span style="left:${(ui.gifStart / dur) * 100}%;width:${Math.max(0, (ui.gifEnd - ui.gifStart) / dur) * 100}%"></span></div><div class="cap-trim-labels"><span>0:00</span><span>${fmtTime(dur)}</span></div></div>` : ''}
              <div id="capGifStatus">${gifStatusHtml()}</div>
              <div><button class="btn btn-primary" type="button" data-act="gifConvert" ${dur && !g.busy ? '' : 'disabled'}><i data-icon="film-slate"></i>Create GIF</button></div>
            </div>
          </section>
        </div>
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="image"></i></span><div><h3>Preview</h3></div></div></div>
          <div class="card-body" id="capGifPreview">${gifPreviewHtml()}</div>
        </section>
      </div>`;
  }

  function gifPayload() {
    const s = settings();
    return { id: ui.gifSource, start: ui.gifStart, end: ui.gifEnd, fps: s.gifFps, width: s.gifWidth };
  }

  let estimateTimer = 0;
  function requestEstimate() {
    clearTimeout(estimateTimer);
    if (!ui.gifSource || ui.gifEnd - ui.gifStart <= 0.1) return;
    estimateTimer = setTimeout(() => MK.send('capture.gifEstimate', gifPayload()), 500);
  }

  /* ---------- Library ---------- */

  function renderLibrary(panel) {
    const lib = ui.library;
    const s = ui.state;
    const items = lib.items || [];
    panel.innerHTML = `
      <div class="cap-lib-bar">
        <div class="cap-lib-folder"><i data-icon="folder"></i><span class="mono" title="${esc(s.folder)}">${esc(s.folder)}</span></div>
        <div class="cap-lib-actions">
          <span class="dim">${items.length} file${items.length === 1 ? '' : 's'} · ${MK.formatBytes(lib.totalSize || 0)}</span>
          <button class="btn btn-sm" type="button" data-act="library"><i data-icon="arrows-clockwise"></i>Refresh</button>
          <button class="btn btn-sm" type="button" data-act="chooseFolder"><i data-icon="folder-plus"></i>Change folder</button>
          ${s.settings.folder ? '<button class="btn btn-sm btn-quiet" type="button" data-act="resetFolder">Use default</button>' : ''}
          <button class="btn btn-sm btn-primary" type="button" data-act="openFolder"><i data-icon="folder-open"></i>Open folder</button>
        </div>
      </div>
      ${items.length === 0 ? `<div class="empty-state"><div class="empty-art"><i data-icon="film-slate"></i></div><h4>No recordings yet</h4><p>Saved replays, recordings and GIFs appear here.</p></div>` : `
      <div class="cap-lib-grid">${items.map((i) => `
        <article class="cap-clip" data-id="${esc(i.id)}">
          <button class="cap-thumb" type="button" data-play="${esc(i.id)}" title="Play">
            ${i.thumb ? `<img src="${esc(i.thumb)}" alt="" loading="lazy" />` : `<span class="cap-thumb-ph">${i.probed ? MK.icon(i.kind === 'gif' ? 'image' : 'film-slate') : '<span class="skeleton cap-thumb-skel"></span>'}</span>`}
            <span class="cap-thumb-play">${MK.icon('play')}</span>
            ${i.duration ? `<span class="cap-dur">${fmtTime(i.duration)}</span>` : ''}
            ${i.kind === 'gif' ? '<span class="cap-kind">GIF</span>' : ''}
          </button>
          <div class="cap-clip-body">
            <strong title="${esc(i.name)}">${esc(i.name)}</strong>
            <span>${MK.formatBytes(i.size)} · ${esc(fmtDate(i.modified))}${i.width ? ` · ${i.width}×${i.height}` : ''}</span>
          </div>
          <div class="cap-clip-actions">
            ${i.kind === 'video' ? `<button class="icon-btn ghost" type="button" data-gif="${esc(i.id)}" title="Make a GIF"><i data-icon="film-slate"></i></button>` : ''}
            <button class="icon-btn ghost" type="button" data-rename="${esc(i.id)}" title="Rename"><i data-icon="pencil-simple"></i></button>
            <button class="icon-btn ghost danger" type="button" data-delete="${esc(i.id)}" title="Move to the Recycle Bin"><i data-icon="trash"></i></button>
          </div>
        </article>`).join('')}</div>`}`;
  }

  function dialog(title, bodyHtml, okLabel, danger, onOk) {
    const el = document.createElement('div');
    el.className = 'overlay cap-dialog';
    el.innerHTML = `<div class="modal-card" role="dialog" aria-modal="true">
      <div class="modal-head"><h3>${esc(title)}</h3><button class="icon-btn ghost" type="button" data-x="1" title="Close">${MK.icon('x')}</button></div>
      <div class="modal-body">${bodyHtml}</div>
      <div class="modal-foot"><span></span><div class="modal-foot-right"><button class="btn" type="button" data-x="1">Cancel</button>
        <button class="btn ${danger ? 'btn-danger-solid' : 'btn-primary'}" type="button" data-ok="1">${esc(okLabel)}</button></div></div></div>`;
    const close = () => el.remove();
    el.addEventListener('click', (e) => {
      if (e.target === el || e.target.closest('[data-x]')) close();
      else if (e.target.closest('[data-ok]')) { if (onOk(el) !== false) close(); }
    });
    el.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') close();
      if (e.key === 'Enter' && e.target.tagName === 'INPUT') { if (onOk(el) !== false) close(); }
    });
    document.body.appendChild(el);
    const input = el.querySelector('input');
    (input || el.querySelector('[data-ok]')).focus();
    if (input) input.select();
  }

  /* ---------- Key overlay ---------- */

  function renderOverlay(panel) {
    const s = settings();
    const on = ui.state.overlay.on;
    const positions = [['bottom-center', 'Bottom centre'], ['bottom-left', 'Bottom left'], ['bottom-right', 'Bottom right'], ['top-left', 'Top left'], ['top-right', 'Top right']];
    panel.innerHTML = `
      <section class="card section">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="keyboard"></i></span>
            <div><h3>Key overlay</h3><p>Shows the keys and clicks you press on screen, for tutorials and streams. It is visible in recordings. Keys are only displayed, never logged or saved.</p></div></div>
          <div class="card-actions"><label class="switch" title="Key overlay"><input type="checkbox" id="capOverlayOn" ${on ? 'checked' : ''} /><span class="slider"></span></label></div>
        </div>
        <div class="card-body stack">
          <div class="cap-stage ${on ? 'on' : ''}" id="capStage">${stageHtml()}</div>
          <div class="cap-actions">
            <button class="btn" type="button" data-act="overlayDemo"><i data-icon="play"></i>Preview on screen</button>
            ${bindButton('capture.keyoverlay', 'toggle', 'Key overlay on/off', 'Key overlay')}
            ${bindingNote('capture.keyoverlay', 'toggle')}
          </div>
        </div>
      </section>
      <section class="card section">
        <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="sliders-horizontal"></i></span><div><h3>Overlay settings</h3></div></div></div>
        <div class="card-body cap-rows">
          ${settingRow('Position', '', `<select class="select" data-set="overlayPosition">${positions.map(([v, l]) => `<option value="${v}" ${s.overlayPosition === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`)}
          ${settingRow('Display', '', `<select class="select" data-set="overlayDisplay">${displayOptions(s.overlayDisplay)}</select>`)}
          ${settingRow('Size', '', `<div class="range-row cap-range"><input class="range" type="range" min="70" max="200" step="10" value="${s.overlayScale}" data-set="overlayScale" data-num="1" /><span class="range-value" data-out="overlayScale">${s.overlayScale}%</span></div>`)}
          ${settingRow('Hide typing', 'Show only shortcuts (Ctrl, Alt or Win combos, F-keys, Esc) and clicks, never plain letters.', switchHtml('overlayHideTyping', s.overlayHideTyping))}
          ${settingRow('Show mouse clicks', '', switchHtml('overlayMouse', s.overlayMouse))}
        </div>
      </section>`;
  }

  function stageHtml() {
    const on = ui.state && ui.state.overlay.on;
    if (!ui.keys.length) {
      return `<span class="cap-stage-hint">${on ? 'Press a shortcut to see it here and on screen.' : 'Turn the overlay on, or preview it, to see your keys here.'}</span>`;
    }
    return ui.keys.map((k) => `<span class="cap-chip">${k.text.split(' + ').map((p) => `<kbd>${esc(p)}</kbd>`).join('<i>+</i>')}${k.count > 1 ? `<b>×${k.count}</b>` : ''}</span>`).join('');
  }

  /* ---------- Saved toast with "Open folder" ---------- */

  function savedToast(p) {
    const el = document.createElement('div');
    el.className = 'cap-toast';
    const title = p.kind === 'replay' ? 'Replay saved' : p.kind === 'gif' ? 'GIF saved' : 'Recording saved';
    el.innerHTML = `<span class="cap-toast-icon">${MK.icon('check-circle')}</span>
      <div class="cap-toast-text"><strong>${esc(title)}</strong><span>${esc(p.name)}</span></div>
      <button class="btn btn-sm" type="button" data-open="1">${MK.icon('folder-open')}Open folder</button>
      <button class="icon-btn ghost" type="button" data-x="1" title="Dismiss">${MK.icon('x')}</button>`;
    el.addEventListener('click', (e) => {
      if (e.target.closest('[data-open]')) { MK.send('capture.openFolder'); el.remove(); }
      if (e.target.closest('[data-x]')) el.remove();
    });
    document.querySelectorAll('.cap-toast').forEach((t) => t.remove());
    document.body.appendChild(el);
    setTimeout(() => { el.classList.add('leaving'); setTimeout(() => el.remove(), 250); }, 7000);
  }

  /* ---------- Rendering ---------- */

  function renderTab() {
    const panel = $('#capPanel');
    if (!panel || !ui.state) return;
    const fn = { replay: renderReplay, record: renderRecord, gif: renderGif, library: renderLibrary, overlay: renderOverlay }[ui.tab];
    fn(panel);
    $$('.cap-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === ui.tab));
    panel.querySelectorAll('.range').forEach((r) => MK.setRangeFill(r));
    MK.hydrate(panel);
  }

  /** Re-render unless the user is interacting with a control in the panel (then patch live parts only). */
  function refresh() {
    renderFfmpeg();
    renderToolsLine();
    const panel = $('#capPanel');
    const active = document.activeElement;
    const editing = panel && active && panel.contains(active) && (active.tagName === 'INPUT' || active.tagName === 'SELECT');
    if (!editing) { renderTab(); return; }
    patchLive();
  }

  function patchLive() {
    if (!ui.state) return;
    if (ui.tab === 'replay') {
      const el = $('#capReplayStatus');
      if (el) { el.innerHTML = replayStatus(); MK.hydrate(el); }
    } else if (ui.tab === 'record') {
      const live = $('#capRecLive');
      const busy = ui.state.recorder.state !== 'idle';
      if (live && busy && !live.classList.contains('hidden')) { live.innerHTML = recorderBusyHtml(); MK.hydrate(live); }
      else if (live && busy !== !live.classList.contains('hidden')) renderTab();
    } else if (ui.tab === 'gif') {
      const st = $('#capGifStatus');
      if (st) { st.innerHTML = gifStatusHtml(); MK.hydrate(st); }
    }
  }

  function wire(el) {
    el.addEventListener('click', (e) => {
      const tab = e.target.closest('.cap-tabs button');
      if (tab) {
        ui.tab = tab.dataset.tab;
        renderTab();
        if (ui.tab === 'library' || ui.tab === 'gif') MK.send('capture.library');
        return;
      }
      const act = e.target.closest('[data-act]');
      if (act && !act.disabled) {
        const a = act.dataset.act;
        if (a === 'recordStart') {
          const s = settings();
          const payload = { mode: s.recMode };
          if (s.recMode === 'window') {
            const w = $('#capWindow');
            if (!w || !w.value) { MK.toast('Pick a window first.', 'error'); return; }
            payload.window = w.value;
          }
          MK.send('capture.recordStart', payload);
        } else if (a === 'gifConvert') {
          MK.send('capture.gifConvert', gifPayload());
        } else {
          MK.send('capture.' + a, {});
        }
        return;
      }
      const bind = e.target.closest('[data-bind]');
      if (bind) {
        const [type, target, label, name] = bind.dataset.bind.split('|');
        MK.bindKey({ type, target, label, name });
        return;
      }
      const seg = e.target.closest('[data-seg] button');
      if (seg) {
        const key = seg.parentElement.dataset.seg;
        const v = Number(seg.dataset.v);
        seg.parentElement.querySelectorAll('button').forEach((b) => b.classList.toggle('active', b === seg));
        setSetting(key, v);
        return;
      }
      const mode = e.target.closest('[data-mode]');
      if (mode) {
        setSetting('recMode', mode.dataset.mode);
        renderTab();
        return;
      }
      const play = e.target.closest('[data-play]');
      if (play) { MK.send('capture.play', { id: play.dataset.play }); return; }
      const gif = e.target.closest('[data-gif]');
      if (gif) {
        ui.gifSource = gif.dataset.gif;
        ui.gifStart = 0;
        ui.gifEnd = 0;
        ui.tab = 'gif';
        MK.send('capture.gifSource', { id: ui.gifSource });
        renderTab();
        return;
      }
      const ren = e.target.closest('[data-rename]');
      if (ren) {
        const item = ui.library.items.find((i) => i.id === ren.dataset.rename);
        if (!item) return;
        const base = item.name.replace(/\.[^.]+$/, '');
        dialog('Rename', `<label class="field"><span>Name</span><input class="input" id="capRenameInput" maxlength="150" value="${esc(base)}" /></label>`, 'Rename', false, (d) => {
          const v = d.querySelector('#capRenameInput').value.trim();
          if (!v) return false;
          MK.send('capture.rename', { id: item.id, name: v });
          return true;
        });
        return;
      }
      const del = e.target.closest('[data-delete]');
      if (del) {
        const item = ui.library.items.find((i) => i.id === del.dataset.delete);
        if (!item) return;
        dialog('Move to the Recycle Bin?', `<p class="muted">${esc(item.name)} will be moved to the Recycle Bin. You can restore it from there.</p>`, 'Move to Recycle Bin', true, () => {
          MK.send('capture.delete', { id: item.id });
          return true;
        });
      }
    });

    el.addEventListener('input', (e) => {
      const t = e.target;
      if (t.matches('.range')) {
        MK.setRangeFill(t);
        const out = el.querySelector(`[data-out="${t.dataset.set}"]`);
        if (out) out.textContent = t.value + (t.dataset.set === 'overlayScale' ? '%' : t.dataset.set === 'webcamSize' ? 'px' : ' s');
      }
    });

    el.addEventListener('change', (e) => {
      const t = e.target;
      if (t.id === 'capReplayOn') { MK.send('capture.replay', { on: t.checked }); return; }
      if (t.id === 'capOverlayOn') { MK.send('capture.overlay', { on: t.checked }); return; }
      if (t.id === 'capGifSource') {
        ui.gifSource = t.value;
        ui.gifStart = 0;
        ui.gifEnd = 0;
        if (ui.gif) { ui.gif.sourceDuration = 0; ui.gif.estimate = 0; }
        MK.send('capture.gifSource', { id: t.value });
        renderTab();
        return;
      }
      if (t.id === 'capGifStart' || t.id === 'capGifEnd') {
        const dur = (ui.gif && ui.gif.sourceDuration) || 0;
        let start = Number($('#capGifStart').value) || 0;
        let end = Number($('#capGifEnd').value) || 0;
        start = Math.max(0, Math.min(start, dur));
        end = Math.max(start, Math.min(end, dur));
        ui.gifStart = start;
        ui.gifEnd = end;
        t.blur();
        renderTab();
        requestEstimate();
        return;
      }
      const key = t.dataset.set;
      if (!key) return;
      let value = t.type === 'checkbox' ? t.checked : t.value;
      if (t.dataset.num) value = Number(value);
      setSetting(key, value);
      if (t.type === 'checkbox' || t.tagName === 'SELECT') { t.blur(); renderTab(); }
      if (key === 'gifFps' || key === 'gifWidth') requestEstimate();
    });
  }

  MK.registerView({
    id: 'capture',
    title: 'Capture',
    subtitle: 'Instant replay, screen recorder, GIFs, recordings and a key overlay',
    icon: 'record',
    order: 36,
    mount(el) {
      root = el;
      el.innerHTML = `
        <section class="card section cap-ffmpeg hidden" id="capFfmpeg"></section>
        <div class="cap-head">
          <div class="tab-bar cap-tabs">${TABS.map((t) => `<button type="button" data-tab="${t.id}" class="${t.id === ui.tab ? 'active' : ''}"><i data-icon="${t.icon}"></i>${t.label}</button>`).join('')}</div>
          <div class="cap-tools" id="capTools"></div>
        </div>
        <div id="capPanel" class="cap-panel"><div class="cap-loading"><span class="spinner"></span>Loading…</div></div>`;
      wire(el);
      if (ui.state) refresh();
    },
    onShow() {
      ui.visible = true;
      MK.send('capture.watch', { on: true });
      if (ui.tab === 'library' || ui.tab === 'gif') MK.send('capture.library');
    },
    onHide() {
      ui.visible = false;
      MK.send('capture.watch', { on: false });
    }
  });

  /* ---------- Host messages ---------- */

  MK.on('capture.state', (p) => {
    const firstState = !ui.state;
    ui.state = p;
    if (firstState || ui.visible || MK.currentView === 'capture') refresh();
  });

  MK.on('capture.stats', (p) => {
    ui.stats = p;
    if (!ui.state || MK.currentView !== 'capture') return;
    patchLive();
  });

  MK.on('capture.devices', (p) => {
    ui.devices = p;
    if (ui.state && (ui.tab === 'record' || ui.tab === 'replay')) refresh();
  });

  MK.on('capture.windows', (list) => {
    ui.windows = list || [];
    if (ui.tab === 'record') refresh();
  });

  MK.on('capture.library', (p) => {
    ui.library = p;
    if (ui.state && (ui.tab === 'library' || ui.tab === 'gif')) refresh();
  });

  MK.on('capture.gif', (p) => {
    const prevDur = ui.gif ? ui.gif.sourceDuration : 0;
    ui.gif = p;
    if (p.sourceDuration && p.sourceDuration !== prevDur && ui.gifEnd === 0) {
      ui.gifStart = 0;
      ui.gifEnd = Math.min(p.sourceDuration, 10);
      requestEstimate();
    }
    if (ui.state && ui.tab === 'gif') refresh();
  });

  MK.on('capture.gifBrowsed', (p) => {
    ui.gifBrowsedName = p.name;
    ui.gifSource = 'browsed';
    ui.gifStart = 0;
    ui.gifEnd = 0;
    if (ui.state && ui.tab === 'gif') refresh();
  });

  MK.on('capture.saved', (p) => savedToast(p));

  MK.on('capture.key', (p) => {
    const last = ui.keys[ui.keys.length - 1];
    if (last && last.text === p.text && Date.now() - last.at < 1500) { last.count++; last.at = Date.now(); }
    else ui.keys.push({ text: p.text, count: 1, at: Date.now() });
    if (ui.keys.length > 6) ui.keys.shift();
    const stage = $('#capStage');
    if (stage) stage.innerHTML = stageHtml();
  });

  /* ---------- Macro actions and command palette ---------- */

  MK.registerActions([
    { type: 'capture.replay', target: 'save', label: 'Save instant replay', icon: 'floppy-disk', group: 'Capture', description: 'Save the last seconds of the replay buffer' },
    { type: 'capture.replay', target: 'toggle', label: 'Instant replay on/off', icon: 'clock-counter-clockwise', group: 'Capture' },
    { type: 'capture.record', target: 'toggle', label: 'Start/stop recording', icon: 'record', group: 'Capture' },
    { type: 'capture.record', target: 'region', label: 'Record an area', icon: 'scan', group: 'Capture' },
    { type: 'capture.record', target: 'window', label: 'Record the active window', icon: 'app-window', group: 'Capture' },
    { type: 'capture.keyoverlay', target: 'toggle', label: 'Key overlay on/off', icon: 'keyboard', group: 'Capture' }
  ]);

  MK.registerSearch?.([
    { id: 'capture.replay.save', title: 'Save instant replay', subtitle: 'Capture', keywords: 'clip replay save last seconds', icon: 'floppy-disk', section: 'Capture', command: true, run: () => MK.send('capture.replaySave', {}) },
    { id: 'capture.record.toggle', title: 'Start or stop screen recording', subtitle: 'Capture', keywords: 'record screen video capture', icon: 'record', section: 'Capture', command: true, run: () => MK.runAction ? MK.runAction({ type: 'capture.record', target: 'toggle', label: 'Record' }) : MK.send('capture.recordStart', {}) },
    { id: 'capture.keyoverlay.toggle', title: 'Key overlay on/off', subtitle: 'Capture', keywords: 'keys keystrokes show shortcuts tutorial stream', icon: 'keyboard', section: 'Capture', command: true, run: () => MK.send('capture.overlay', { on: !(ui.state && ui.state.overlay.on) }) },
    { id: 'capture.gif', title: 'Make a GIF', subtitle: 'Capture', keywords: 'gif animation convert', icon: 'film-slate', view: 'capture' }
  ]);

  MK.send('capture.get', {});
})();
