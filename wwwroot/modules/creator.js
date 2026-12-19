/* Creator view: auto captions (local whisper.cpp), clip editor with Shorts export, thumbnail maker and
   recording markers. Host module: Modules/Creator/CreatorModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    'cr-captions': '<rect x="3" y="5" width="18" height="14" rx="2"/><path d="M7 15h4M15 15h2M7 11h2M13 11h4"/>',
    'cr-text': '<path d="M4 7V5h16v2M12 5v14M9 19h6"/>',
    'cr-flag': '<path d="M5 21V4M5 4h11l-2 4 2 4H5"/>',
    'cr-crop': '<path d="M6 2v14a2 2 0 0 0 2 2h14M2 6h14a2 2 0 0 1 2 2v14"/>',
    'cr-split': '<path d="M12 3v18M5 8l-3 4 3 4M19 8l3 4-3 4"/>'
  });

  const TABS = [
    { id: 'captions', label: 'Captions', icon: 'cr-captions' },
    { id: 'editor', label: 'Clip editor', icon: 'scissors' },
    { id: 'thumb', label: 'Thumbnail', icon: 'image' },
    { id: 'markers', label: 'Markers', icon: 'cr-flag' }
  ];

  const LANGUAGES = [
    ['auto', 'Detect automatically'], ['en', 'English'], ['ar', 'Arabic'], ['zh', 'Chinese'], ['nl', 'Dutch'], ['fr', 'French'],
    ['de', 'German'], ['hi', 'Hindi'], ['id', 'Indonesian'], ['it', 'Italian'], ['ja', 'Japanese'], ['ko', 'Korean'],
    ['pl', 'Polish'], ['pt', 'Portuguese'], ['ru', 'Russian'], ['es', 'Spanish'], ['sv', 'Swedish'], ['tr', 'Turkish'],
    ['uk', 'Ukrainian'], ['ur', 'Urdu'], ['vi', 'Vietnamese']
  ];

  const STYLE_PRESETS = {
    clean: { preset: 'clean', size: 4.5, outline: 2, position: 'bottom', bold: false, uppercase: false, color: 'white' },
    boxed: { preset: 'boxed', size: 4.5, outline: 1, position: 'bottom', bold: false, uppercase: false, color: 'white' },
    shorts: { preset: 'shorts', size: 7, outline: 4, position: 'bottom', bold: true, uppercase: true, color: 'white' }
  };

  const DEFAULTS = {
    model: 'base', language: 'auto', translate: false, maxLen: 0,
    style: Object.assign({}, STYLE_PRESETS.clean), burnQuality: 2,
    exp: { preset: 'original', mode: 'crop', fps: 0, quality: 2, fast: false, volume: 100, mute: false, fadeIn: 0, fadeOut: 0, normalize: false },
    cutBefore: 15, cutAfter: 15, cutFast: false, markNotify: false
  };

  const EXPORT_PRESETS = [
    ['original', 'Original'], ['1080p', '16:9 1080p'], ['shorts', '9:16 Shorts'], ['square', '1:1 Square']
  ];
  const PRESET_SIZE = { '1080p': [1920, 1080], shorts: [1080, 1920], square: [1080, 1080] };

  const ui = {
    tab: 'captions',
    state: null,
    prefs: JSON.parse(JSON.stringify(DEFAULTS)),
    prefsLoaded: false,
    jobs: { current: null, queued: [] },
    library: null,
    libraryFor: null,
    visible: false,
    cap: { media: null, opening: null, items: [], active: -1, auto: false, info: null, error: '' },
    ed: { segs: [], sel: -1, sources: {}, opening: null, seek: null, playAll: false, last: null, cropX: 0.5, cropY: 0.5 },
    mk: { data: null, open: {}, text: null, extra: [] }
  };
  let root = null;

  /* ---------- helpers ---------- */

  const $ = (sel) => root && root.querySelector(sel);
  const $$ = (sel) => (root ? Array.from(root.querySelectorAll(sel)) : []);
  const send = (type, payload) => MK.send('creator.' + type, payload || {});
  const clamp = (v, lo, hi) => Math.min(hi, Math.max(lo, v));

  function fmtClock(sec, ms) {
    const t = Math.max(0, Number(sec) || 0);
    const h = Math.floor(t / 3600);
    const m = Math.floor((t % 3600) / 60);
    const s = Math.floor(t % 60);
    const tail = ms ? '.' + String(Math.floor((t * 1000) % 1000)).padStart(3, '0') : '';
    return (h > 0 ? `${h}:${String(m).padStart(2, '0')}` : String(m)) + ':' + String(s).padStart(2, '0') + tail;
  }

  /** "1:02.5", "62.5" or "0:01:02" as seconds; NaN when it is not a time. */
  function parseClock(text) {
    const parts = String(text).trim().replace(',', '.').split(':');
    if (!parts.length || parts.length > 3 || parts.some((p) => p === '' || isNaN(Number(p)))) return NaN;
    return parts.reduce((total, p) => total * 60 + Number(p), 0);
  }

  function fmtDate(iso) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    return d.toLocaleDateString(undefined, { day: 'numeric', month: 'short' }) + ', ' + d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  }

  function fmtEta(sec) {
    if (!(sec >= 0)) return '';
    if (sec < 60) return `about ${Math.max(1, Math.round(sec))} s left`;
    return `about ${Math.round(sec / 60)} min left`;
  }

  const ffReady = () => ui.state && ui.state.ffmpeg && ui.state.ffmpeg.state === 'ready';
  const whisper = () => (ui.state && ui.state.whisper) || { state: 'checking', models: [] };

  let prefsTimer = 0;
  function savePrefs() {
    clearTimeout(prefsTimer);
    prefsTimer = setTimeout(() => send('prefs', { prefs: ui.prefs }), 400);
  }

  function segmented(key, options, value, cls = '') {
    return `<div class="segmented ${cls}" data-seg="${key}">${options.map(([v, label, disabled]) =>
      `<button type="button" data-v="${esc(String(v))}" class="${String(v) === String(value) ? 'active' : ''}" ${disabled ? 'disabled' : ''}>${esc(label)}</button>`).join('')}</div>`;
  }

  function range(key, value, min, max, step, text) {
    return `<div class="range-row cr-range"><input type="range" data-range="${key}" min="${min}" max="${max}" step="${step}" value="${value}" /><span class="range-value">${esc(text)}</span></div>`;
  }

  function toggle(key, on) {
    return `<label class="switch"><input type="checkbox" data-switch="${key}" ${on ? 'checked' : ''} /><span class="slider"></span></label>`;
  }

  function row(title, sub, control) {
    return `<div class="setting-row cr-row"><div><strong>${esc(title)}</strong>${sub ? `<span>${sub}</span>` : ''}</div><div class="cr-row-control">${control}</div></div>`;
  }

  function fillRanges(el) {
    (el || root).querySelectorAll('input[type=range]').forEach((r) => MK.setRangeFill(r));
  }

  function setHtml(sel, html) {
    const el = typeof sel === 'string' ? $(sel) : sel;
    if (!el) return null;
    el.innerHTML = html;
    MK.hydrate(el);
    fillRanges(el);
    return el;
  }

  /* ---------- shell ---------- */

  function mount(el) {
    root = el;
    root.classList.add('cr-view');
    root.innerHTML = `
      <div class="cr-head">
        <div class="tabs-inline cr-tabs" role="tablist">${TABS.map((t) =>
          `<button type="button" role="tab" data-tab="${t.id}"><i data-icon="${t.icon}"></i>${esc(t.label)}</button>`).join('')}</div>
        <div class="cr-tools" id="crTools"></div>
      </div>
      <div id="crFfmpeg"></div>
      <div id="crJobs"></div>
      <div class="cr-panel" id="crPanel-captions"></div>
      <div class="cr-panel hidden" id="crPanel-editor"></div>
      <div class="cr-panel hidden" id="crPanel-thumb"></div>
      <div class="cr-panel hidden" id="crPanel-markers"></div>
      <div id="crModal"></div>`;
    mountCaptions();
    mountEditor();
    mountThumb();
    mountMarkers();
    root.addEventListener('click', onClick);
    root.addEventListener('input', onInput);
    root.addEventListener('change', onChange);
    setTab(ui.tab);
    send('get');
  }

  function setTab(id) {
    ui.tab = id;
    $$('.cr-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === id));
    TABS.forEach((t) => { const p = $('#crPanel-' + t.id); if (p) p.classList.toggle('hidden', t.id !== id); });
    if (id !== 'captions') pauseVideo('#crCapVideo');
    if (id !== 'editor') pauseVideo('#crEdVideo');
    if (id !== 'thumb') pauseVideo('#crThVideo');
    if (id === 'markers') send('markers');
    if (id === 'thumb') thumbShown();
  }

  function pauseVideo(sel) {
    const v = $(sel);
    if (v && !v.paused) v.pause();
  }

  function renderShell() {
    const s = ui.state;
    if (!root || !s) return;
    setHtml('#crTools', `<span class="badge outline" title="Exports use this encoder (from the Capture tab's encoder test)"><i data-icon="lightning"></i>${esc(s.encoder.label)}</span>
      <button class="btn btn-sm" type="button" data-act="openFolder" title="${esc(s.folder)}"><i data-icon="folder-open"></i>Open folder</button>`);
    const ff = s.ffmpeg;
    let html = '';
    if (ff.state !== 'ready') {
      const busy = ff.installing;
      html = `<div class="notice ${ff.state === 'error' ? 'bad' : ''} cr-notice"><i data-icon="${ff.state === 'error' ? 'warning' : 'info'}"></i><div>
        <b>ffmpeg is needed for captions, the clip editor and frame grabs.</b>
        <div>${ff.state === 'checking' ? 'Checking…' : busy ? `Downloading… ${Math.round((ff.progress || 0) * 100)}%` : esc(ff.error || 'It is downloaded once from the official builds (about 150 MB), checked against its SHA-256, and shared with the Capture tab.')}</div>
        ${busy ? `<div class="meter cr-meter"><span style="width:${Math.round((ff.progress || 0) * 100)}%"></span></div>` : ff.state === 'checking' ? '' : '<button class="btn btn-primary btn-sm cr-top" type="button" data-act="ffmpegInstall"><i data-icon="download"></i>Download ffmpeg</button>'}
      </div></div>`;
    }
    setHtml('#crFfmpeg', html);
  }

  function renderJobs() {
    const j = ui.jobs.current;
    const q = ui.jobs.queued || [];
    if (!j && !q.length) { setHtml('#crJobs', ''); return; }
    const pct = j ? Math.round(clamp(j.progress || 0, 0, 1) * 100) : 0;
    setHtml('#crJobs', `<div class="card cr-job"><div class="card-body">
      ${j ? `<div class="row-between cr-job-top"><div class="list-main"><strong>${esc(j.label)}</strong><span>${esc(j.stage || 'Starting')} · ${pct}%${j.eta >= 0 ? ' · ' + fmtEta(j.eta) : ''}</span></div>
        <button class="btn btn-sm danger" type="button" data-act="jobCancel" data-id=""><i data-icon="x"></i>Cancel</button></div>
        <div class="meter cr-meter"><span style="width:${pct}%"></span></div>` : ''}
      ${q.length ? `<div class="cr-queue">${q.map((x) => `<span class="chip">${esc(x.label)}<button type="button" class="cr-chip-x" data-act="jobCancel" data-id="${esc(x.id)}" title="Remove from the queue">${MK.icon('x')}</button></span>`).join('')}<span class="hint">Waiting: one job runs at a time.</span></div>` : ''}
    </div></div>`);
  }

  /* ---------- recordings picker ---------- */

  function openLibrary(purpose, title, videoOnly) {
    ui.libraryFor = { purpose, title, videoOnly };
    ui.library = null;
    renderLibrary();
    send('library');
  }

  function closeModal() {
    ui.libraryFor = null;
    ui.mk.text = null;
    setHtml('#crModal', '');
  }

  function renderLibrary() {
    const f = ui.libraryFor;
    if (!f) return;
    const lib = ui.library;
    const items = lib ? lib.items.filter((i) => !f.videoOnly || i.kind === 'video') : [];
    const body = !lib ? '<div class="cr-loading"><span class="spinner"></span>Loading…</div>'
      : !items.length ? `<div class="empty-state small"><div class="empty-art">${MK.icon('film-slate')}</div><h4>No recordings yet</h4><p>Recordings from the Capture tab appear here. You can also choose any file.</p></div>`
      : `<div class="list cr-lib">${items.map((i) => `<button type="button" class="list-row cr-lib-row" data-act="libraryPick" data-path="${esc(i.path)}">
          <span class="list-icon">${MK.icon(i.kind === 'audio' ? 'waveform' : 'video')}</span>
          <span class="list-main"><strong>${esc(i.name)}</strong><span>${esc(fmtDate(i.modified))} · ${MK.formatBytes(i.size)}</span></span>
          ${i.captions ? '<span class="chip">.srt</span>' : ''}${i.markers ? '<span class="chip accent">markers</span>' : ''}</button>`).join('')}</div>`;
    setHtml('#crModal', `<div class="overlay" data-act="modalBackdrop"><div class="modal-card cr-modal" role="dialog" aria-modal="true">
      <div class="modal-head"><h3>${esc(f.title)}</h3><button class="icon-btn ghost" type="button" data-act="modalClose" title="Close">${MK.icon('x')}</button></div>
      <div class="modal-body">${body}</div>
      <div class="modal-foot"><span class="hint cr-ellipsis">${lib ? esc(lib.folder) : ''}</span><div class="modal-foot-right">
        <button class="btn" type="button" data-act="libraryFile"><i data-icon="folder-open"></i>Choose a file…</button></div></div>
    </div></div>`);
  }

  /** A file chosen for a purpose (from the picker, the file dialog or a macro key). */
  function useFile(purpose, path) {
    if (purpose === 'captions') openCaptions(path, false);
    else if (purpose === 'editor') addClip(path);
    else if (purpose === 'thumb') { ui.th.clip = { opening: { name: path.split('\\').pop(), progress: 0 } }; renderThumbClip(); send('open', { path, purpose: 'thumb' }); }
    else if (purpose === 'thumbBg' || purpose === 'thumbImg') send('image', { path, purpose });
    else if (purpose === 'markAdd') { if (!ui.mk.extra.includes(path)) ui.mk.extra.unshift(path); ui.mk.open[path] = true; renderMarkers(); }
    else if (purpose.startsWith('attach:')) send('markerAttach', { id: purpose.slice(7), path });
  }

  /* ================= Captions ================= */

  function mountCaptions() {
    setHtml('#crPanel-captions', `
      <div class="cr-cols">
        <div class="cr-col">
          <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('video')}</div><div><h3>Video or audio</h3><p>Captions are made on this PC. Nothing is uploaded.</p></div></div>
            <div class="card-actions"><button class="btn btn-sm" type="button" data-act="capLibrary"><i data-icon="film-slate"></i>Recordings</button>
              <button class="btn btn-sm" type="button" data-act="capFile"><i data-icon="folder-open"></i>Choose file</button></div></div>
            <div class="card-body" id="crCapPlayer"></div></div>
          <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('microphone')}</div><div><h3>Transcribe</h3><p>whisper.cpp speech recognition, running locally</p></div></div></div>
            <div class="card-body" id="crCapSetup"></div></div>
        </div>
        <div class="cr-col">
          <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('cr-captions')}</div><div><h3>Captions</h3><p id="crCapCount">Click a caption to jump to it. Edit the times and the text.</p></div></div>
            <div class="card-actions"><button class="btn btn-sm" type="button" data-act="capAdd"><i data-icon="plus"></i>Add</button></div></div>
            <div class="card-body cr-cap-listwrap" id="crCapList"></div></div>
          <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('download')}</div><div><h3>Export</h3><p>Subtitle files next to the video, or burned into a copy</p></div></div></div>
            <div class="card-body" id="crCapExport"></div></div>
        </div>
      </div>`);
    renderCapPlayer();
    renderCapSetup();
    renderCapList();
    renderCapExport();
  }

  function openCaptions(path, auto) {
    ui.cap.auto = !!auto;
    ui.cap.error = '';
    ui.cap.opening = { name: path.split('\\').pop(), progress: 0 };
    renderCapPlayer();
    send('open', { path, purpose: 'captions' });
  }

  function renderCapPlayer() {
    const c = ui.cap;
    const el = $('#crCapPlayer');
    if (!el) return;
    if (c.opening) {
      setHtml(el, `<div class="cr-opening"><span class="spinner"></span><div class="list-main"><strong>${esc(c.opening.name)}</strong><span>Making a preview… ${Math.round((c.opening.progress || 0) * 100)}%</span></div></div>
        <div class="meter cr-meter"><span style="width:${Math.round((c.opening.progress || 0) * 100)}%"></span></div>`);
      return;
    }
    if (!c.media) {
      setHtml(el, `<div class="empty-state small"><div class="empty-art">${MK.icon('cr-captions')}</div><h4>Choose a video to caption</h4>
        <p>${c.error ? esc(c.error) : 'Pick one of your recordings or any video or audio file.'}</p></div>`);
      return;
    }
    const m = c.media;
    setHtml(el, `<div class="cr-stage ${m.hasVideo ? '' : 'audio'}" style="${m.hasVideo ? `aspect-ratio:${m.width}/${m.height}` : ''}">
        <video id="crCapVideo" src="${esc(m.proxy)}" controls preload="metadata"></video>
        <div class="cr-cap-overlay" id="crCapOverlay"></div></div>
      <div class="row-between cr-file"><div class="list-main"><strong class="cr-ellipsis">${esc(m.name)}</strong>
        <span>${fmtClock(m.duration)}${m.hasVideo ? ` · ${m.width} × ${m.height}` : ' · audio'} · ${MK.formatBytes(m.size)}${m.hasAudio ? '' : ' · no sound'}</span></div>
        <button class="icon-btn ghost" type="button" data-act="reveal" data-path="${esc(m.path)}" title="Show in folder">${MK.icon('folder-open')}</button></div>`);
    const video = $('#crCapVideo');
    video.addEventListener('timeupdate', syncCaption);
    video.addEventListener('seeked', syncCaption);
  }

  function syncCaption() {
    const video = $('#crCapVideo');
    if (!video) return;
    const t = video.currentTime;
    const index = ui.cap.items.findIndex((i) => t >= i.start && t < i.end);
    const overlay = $('#crCapOverlay');
    if (overlay) overlay.textContent = index >= 0 ? ui.cap.items[index].text : '';
    if (index === ui.cap.active) return;
    ui.cap.active = index;
    $$('.cr-cap-row').forEach((r) => r.classList.toggle('active', Number(r.dataset.i) === index));
    const rowEl = index >= 0 ? $(`.cr-cap-row[data-i="${index}"]`) : null;
    if (rowEl && !video.paused && !rowEl.contains(document.activeElement)) rowEl.scrollIntoView({ block: 'nearest' });
  }

  function renderCapSetup() {
    const el = $('#crCapSetup');
    if (!el || !ui.state) return;
    const w = whisper();
    const p = ui.prefs;
    const model = w.models.find((x) => x.id === p.model) || w.models[0];
    const dl = w.downloading;
    const pct = Math.round((w.progress || 0) * 100);
    let install = '';
    if (w.state !== 'ready') {
      const busy = w.busy && dl === 'program';
      install = `<div class="notice ${w.state === 'error' ? 'bad' : ''} cr-notice"><i data-icon="${w.state === 'error' ? 'warning' : 'download'}"></i><div>
        <b>${w.state === 'checking' ? 'Checking whisper.cpp…' : busy ? `Downloading whisper.cpp… ${pct}%` : w.state === 'verifying' ? 'Checking the download…' : w.state === 'extracting' ? 'Installing…' : 'whisper.cpp is not installed yet'}</b>
        <div>${esc(w.error || 'The official Windows build (about 9 MB, MIT licence) is downloaded from GitHub, checked against its published SHA-256 and kept in the app\'s data folder.')}</div>
        ${busy ? `<div class="meter cr-meter"><span style="width:${pct}%"></span></div><button class="btn btn-sm cr-top" type="button" data-act="whisperCancel">Cancel</button>`
          : w.busy || w.state === 'checking' ? '' : `<button class="btn btn-primary btn-sm cr-top" type="button" data-act="whisperInstall"><i data-icon="download"></i>Install whisper.cpp and the ${esc(model ? model.label : 'Base')} model</button>`}
      </div></div>`;
    }
    const modelBusy = w.busy && dl && dl !== 'program';
    const options = w.models.map((x) => `<option value="${x.id}" ${x.id === p.model ? 'selected' : ''}>${esc(x.label)} · ${MK.formatBytes(x.bytes, 0)}${x.installed ? ' · downloaded' : ''}</option>`).join('');
    let modelControl = `<select class="select cr-select" data-pref="model">${options}</select>`;
    if (model && w.state === 'ready') {
      if (modelBusy && dl === model.id) modelControl += `<button class="btn btn-sm" type="button" data-act="whisperCancel">Cancel ${pct}%</button>`;
      else if (!model.installed) modelControl += `<button class="btn btn-sm btn-primary" type="button" data-act="modelInstall" ${w.busy ? 'disabled' : ''}><i data-icon="download"></i>Download</button>`;
      else modelControl += `<button class="icon-btn ghost" type="button" data-act="modelDelete" title="Delete this model from disk">${MK.icon('trash')}</button>`;
    }
    const ready = w.state === 'ready' && model && model.installed && ffReady() && ui.cap.media && ui.cap.media.hasAudio;
    const running = (ui.jobs.current && ui.jobs.current.kind === 'captions') || (ui.jobs.queued || []).some((q) => q.kind === 'captions');
    const why = !ui.cap.media ? 'Choose a video first.' : !ui.cap.media.hasAudio ? 'This file has no sound.' : w.state !== 'ready' ? 'Install whisper.cpp first.' : model && !model.installed ? 'Download the model first.' : '';
    setHtml(el, `${install}
      ${row('Model', model ? esc(model.note) + (modelBusy && dl === model.id ? ` · ${MK.formatBytes(w.downloaded)} of ${MK.formatBytes(w.total)}` : '') : '', modelControl)}
      ${w.modelError ? `<div class="status-line err">${esc(w.modelError)}</div>` : ''}
      ${row('Spoken language', 'Tiny and Base guess well for common languages', `<select class="select cr-select" data-pref="language">${LANGUAGES.map(([v, l]) => `<option value="${v}" ${v === p.language ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select>`)}
      ${row('Translate to English', 'Write English captions for speech in another language', toggle('translate', p.translate))}
      ${row('Caption length', 'Short lines suit Shorts and Reels', `<select class="select cr-select" data-pref="maxLen">${[[0, 'Automatic (sentences)'], [42, 'Up to 42 characters'], [28, 'Up to 28 characters'], [16, 'Up to 16 characters']].map(([v, l]) => `<option value="${v}" ${Number(p.maxLen) === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`)}
      <div class="cr-actions">
        <button class="btn btn-primary" type="button" data-act="transcribe" ${ready && !running ? '' : 'disabled'}><i data-icon="sparkle"></i>${running ? 'Transcribing…' : 'Transcribe'}</button>
        <span class="hint">${esc(why || (ui.cap.info ? `Last run: ${ui.cap.info.audioSeconds.toFixed(0)} s of audio in ${ui.cap.info.seconds} s (${ui.cap.info.speed}× real time), language ${ui.cap.info.language || '?'}.` : w.build ? `whisper.cpp ${w.build}` : ''))}</span>
      </div>`);
  }

  function renderCapList() {
    const el = $('#crCapList');
    if (!el) return;
    const items = ui.cap.items;
    const count = $('#crCapCount');
    if (count) count.textContent = items.length ? `${items.length} caption${items.length === 1 ? '' : 's'}. Click one to jump to it.` : 'Click a caption to jump to it. Edit the times and the text.';
    if (!items.length) {
      setHtml(el, `<div class="list-empty">No captions yet. Transcribe the video, or add captions by hand.</div>`);
      return;
    }
    setHtml(el, items.map((c, i) => `<div class="cr-cap-row ${i === ui.cap.active ? 'active' : ''}" data-i="${i}">
      <div class="cr-cap-times"><input class="text-input cr-time" data-cap="start" value="${fmtClock(c.start, true)}" aria-label="Start" />
        <input class="text-input cr-time" data-cap="end" value="${fmtClock(c.end, true)}" aria-label="End" /></div>
      <textarea class="input cr-cap-text" data-cap="text" rows="2" aria-label="Caption text">${esc(c.text)}</textarea>
      <div class="cr-cap-btns"><button class="icon-btn ghost" type="button" data-act="capSeek" title="Play from here">${MK.icon('play')}</button>
        <button class="icon-btn ghost" type="button" data-act="capDelete" title="Delete">${MK.icon('trash')}</button></div></div>`).join(''));
  }

  function renderCapExport() {
    const el = $('#crCapExport');
    if (!el) return;
    const st = ui.prefs.style;
    const has = ui.cap.items.length > 0 && ui.cap.media;
    const video = has && ui.cap.media.hasVideo;
    setHtml(el, `<div class="cr-actions">
        <button class="btn" type="button" data-act="capSave" data-format="srt" ${has ? '' : 'disabled'}><i data-icon="file-text"></i>Save .srt</button>
        <button class="btn" type="button" data-act="capSave" data-format="vtt" ${has ? '' : 'disabled'}><i data-icon="file-text"></i>Save .vtt</button>
        <button class="btn" type="button" data-act="capSave" data-format="both" ${has ? '' : 'disabled'}>Both</button>
      </div>
      <div class="cr-sub">Burn into the video</div>
      ${row('Style', '', segmented('stylePreset', [['clean', 'Clean'], ['boxed', 'Boxed'], ['shorts', 'Shorts style']], st.preset))}
      ${row('Text size', '', range('styleSize', st.size, 2.5, 12, 0.5, st.size + '%'))}
      ${row('Outline', '', range('styleOutline', st.outline, 0, 8, 0.5, String(st.outline)))}
      ${row('Position', '', segmented('stylePosition', [['top', 'Top'], ['middle', 'Middle'], ['bottom', 'Bottom']], st.position))}
      ${row('Colour', '', segmented('styleColor', [['white', 'White'], ['yellow', 'Yellow']], st.color))}
      ${row('Bold', '', toggle('styleBold', st.bold))}
      ${row('All capitals', '', toggle('styleUpper', st.uppercase))}
      <div class="cr-actions"><button class="btn btn-primary" type="button" data-act="burn" ${video && ffReady() ? '' : 'disabled'}><i data-icon="fire"></i>Burn in</button>
        <span class="hint">Makes a new file "… - captioned.mp4" next to the video. The original is not changed.</span></div>`);
    applyOverlayStyle();
  }

  /** The preview overlay imitates the burn-in style. */
  function applyOverlayStyle() {
    const overlay = $('#crCapOverlay');
    const stage = overlay && overlay.parentElement;
    if (!overlay || !stage) return;
    const st = ui.prefs.style;
    const m = ui.cap.media;
    const shortSide = m && m.hasVideo ? Math.min(stage.clientWidth, stage.clientHeight) : 200;
    overlay.className = `cr-cap-overlay ${st.preset} pos-${st.position} ${st.color}`;
    overlay.style.fontSize = Math.max(10, shortSide * st.size / 100) + 'px';
    overlay.style.fontWeight = st.bold || st.preset === 'shorts' ? '800' : '500';
    overlay.style.textTransform = st.uppercase || st.preset === 'shorts' ? 'uppercase' : 'none';
    overlay.style.setProperty('--cr-outline', Math.max(0, st.outline * shortSide / 1080) + 'px');
  }

  /* ================= Clip editor ================= */

  function mountEditor() {
    setHtml('#crPanel-editor', `
      <div class="cr-cols">
        <div class="cr-col cr-col-wide">
          <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('scissors')}</div><div><h3>Timeline</h3><p>Trim, split, delete, reorder and join clips</p></div></div>
            <div class="card-actions"><button class="btn btn-sm" type="button" data-act="edLibrary"><i data-icon="film-slate"></i>Add recording</button>
              <button class="btn btn-sm" type="button" data-act="edFile"><i data-icon="folder-open"></i>Add file</button></div></div>
            <div class="card-body" id="crEdBody"></div></div>
        </div>
        <div class="cr-col">
          <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('download')}</div><div><h3>Export</h3><p id="crEdSummary">Add a clip to start</p></div></div></div>
            <div class="card-body" id="crEdExport"></div></div>
        </div>
      </div>`);
    renderEditor();
    renderEdExport();
  }

  const edSeg = () => ui.ed.segs[ui.ed.sel] || null;
  const edSource = (seg) => (seg ? ui.ed.sources[seg.path] : null);
  const edTotal = () => ui.ed.segs.reduce((t, s) => t + (s.end - s.start), 0);

  function addClip(path, seek) {
    ui.ed.seek = seek === undefined ? null : seek;
    if (ui.ed.sources[path]) {
      const src = ui.ed.sources[path];
      ui.ed.segs.push({ path, start: 0, end: src.duration });
      ui.ed.sel = ui.ed.segs.length - 1;
      renderEditor();
      renderEdExport();
      applySeek();
      return;
    }
    ui.ed.opening = { name: path.split('\\').pop(), progress: 0 };
    renderEditor();
    send('open', { path, purpose: 'editor' });
  }

  function applySeek() {
    const t = ui.ed.seek;
    ui.ed.seek = null;
    const video = $('#crEdVideo');
    if (t === null || !video) return;
    const go = () => { video.currentTime = t; };
    if (video.readyState >= 1) go(); else video.addEventListener('loadedmetadata', go, { once: true });
  }

  function exportTarget() {
    const first = edSource(ui.ed.segs[0]);
    const e = ui.prefs.exp;
    if (e.preset !== 'original') return PRESET_SIZE[e.preset];
    return first ? [first.width, first.height] : [0, 0];
  }

  /** Why "fast" (stream copy) is not possible, or '' when it is. */
  function fastBlocked() {
    const e = ui.prefs.exp;
    if (e.preset !== 'original') return 'Fast mode keeps the original picture size.';
    if (Number(e.fps)) return 'Fast mode keeps the original frame rate.';
    if (e.mute || e.normalize || Number(e.fadeIn) > 0 || Number(e.fadeOut) > 0 || Number(e.volume) !== 100) return 'Fast mode can\'t change the sound.';
    const sources = ui.ed.segs.map(edSource).filter(Boolean);
    const a = sources[0];
    if (a && sources.some((s) => s.videoCodec !== a.videoCodec || s.audioCodec !== a.audioCodec || s.width !== a.width || s.height !== a.height || Math.abs(s.fps - a.fps) > 0.01)) return 'Fast mode can only join clips of the same kind.';
    return '';
  }

  function renderEditor() {
    const el = $('#crEdBody');
    if (!el) return;
    const ed = ui.ed;
    const opening = ed.opening ? `<div class="cr-opening"><span class="spinner"></span><div class="list-main"><strong>${esc(ed.opening.name)}</strong><span>Making a preview… ${Math.round((ed.opening.progress || 0) * 100)}%</span></div></div>` : '';
    if (!ed.segs.length) {
      setHtml(el, opening || `<div class="empty-state small"><div class="empty-art">${MK.icon('scissors')}</div><h4>Add a clip</h4><p>Open a recording or any video. Add more clips to join them into one.</p></div>`);
      return;
    }
    if (ed.sel < 0 || ed.sel >= ed.segs.length) ed.sel = 0;
    const seg = edSeg();
    const src = edSource(seg);
    const video = $('#crEdVideo');
    const keep = video && video.dataset.path === seg.path;
    if (!keep) {
      setHtml(el, `<div class="cr-stage" id="crEdStage" style="aspect-ratio:${src.width}/${src.height}">
          <video id="crEdVideo" data-path="${esc(seg.path)}" src="${esc(src.proxy)}" preload="auto"></video>
          <div class="cr-crop hidden" id="crEdCrop"></div></div>
        <div class="cr-transport" id="crEdTransport"></div>
        <div class="cr-strip" id="crEdStrip"></div>
        <div id="crEdOpening"></div>
        <div class="cr-clips" id="crEdClips"></div>`);
      const v = $('#crEdVideo');
      v.addEventListener('timeupdate', edTick);
      v.addEventListener('seeked', edTick);
      v.addEventListener('play', renderEdTransport);
      v.addEventListener('pause', renderEdTransport);
      v.addEventListener('loadedmetadata', () => { if (ui.ed.seek === null && v.currentTime < edSeg().start) v.currentTime = edSeg().start; });
      bindStrip();
      bindCrop();
      if (ed.seek === null) ed.seek = seg.start;
      applySeek();
    }
    setHtml('#crEdOpening', opening);
    renderEdTransport();
    renderEdStrip();
    renderEdClips();
    renderEdCrop();
  }

  function renderEdTransport() {
    const video = $('#crEdVideo');
    const seg = edSeg();
    if (!video || !seg) return;
    const t = video.currentTime || 0;
    setHtml('#crEdTransport', `<button class="btn btn-sm btn-primary" type="button" data-act="edPlay"><i data-icon="${video.paused ? 'play' : 'pause'}"></i>${video.paused ? 'Play' : 'Pause'}</button>
      <button class="btn btn-sm" type="button" data-act="edPlayAll" title="Play the whole timeline in order"><i data-icon="list-numbers"></i>Play all</button>
      <span class="cr-time-now mono" id="crEdNow">${fmtClock(t, true)}</span>
      <span class="cr-spacer"></span>
      <button class="btn btn-sm" type="button" data-act="edSetIn" title="Start the clip here"><i data-icon="caret-right"></i>Set start</button>
      <button class="btn btn-sm" type="button" data-act="edSetOut" title="End the clip here"><i data-icon="caret-left"></i>Set end</button>
      <button class="btn btn-sm" type="button" data-act="edSplit" title="Cut the clip in two at the playhead"><i data-icon="cr-split"></i>Split</button>
      <button class="btn btn-sm danger" type="button" data-act="edDelete" title="Remove this clip from the timeline"><i data-icon="trash"></i>Delete</button>`);
  }

  function edTick() {
    const video = $('#crEdVideo');
    const seg = edSeg();
    if (!video || !seg) return;
    const t = video.currentTime;
    const now = $('#crEdNow');
    if (now) now.textContent = fmtClock(t, true);
    const head = $('#crEdHead');
    const src = edSource(seg);
    if (head && src) head.style.left = (clamp(t / src.duration, 0, 1) * 100) + '%';
    if (!video.paused && t >= seg.end - 0.02) {
      if (ui.ed.playAll && ui.ed.sel < ui.ed.segs.length - 1) {
        ui.ed.sel++;
        ui.ed.seek = ui.ed.segs[ui.ed.sel].start;
        const same = ui.ed.segs[ui.ed.sel].path === seg.path;
        renderEditor();
        if (same) applySeek();
        const v = $('#crEdVideo');
        if (v) v.play().catch(() => {});
      } else {
        video.pause();
        ui.ed.playAll = false;
      }
    }
  }

  function renderEdStrip() {
    const seg = edSeg();
    const src = edSource(seg);
    const el = $('#crEdStrip');
    if (!el || !src) return;
    const a = seg.start / src.duration * 100;
    const b = seg.end / src.duration * 100;
    const video = $('#crEdVideo');
    const head = clamp((video ? video.currentTime : seg.start) / src.duration, 0, 1) * 100;
    const marks = (src.markers || []).map((m) => `<span class="cr-strip-mark" style="left:${clamp(m.t / src.duration, 0, 1) * 100}%" title="${esc(m.label || 'Marker')} · ${fmtClock(m.t)}"></span>`).join('');
    el.innerHTML = `<div class="cr-strip-img" style="${src.strip ? `background-image:url('${src.strip}')` : ''}"></div>
      <div class="cr-strip-dim" style="left:0;width:${a}%"></div><div class="cr-strip-dim" style="left:${b}%;right:0"></div>
      <div class="cr-strip-sel" style="left:${a}%;width:${Math.max(0, b - a)}%"></div>${marks}
      <div class="cr-handle in" data-handle="in" style="left:${a}%" title="Drag to set the start"></div>
      <div class="cr-handle out" data-handle="out" style="left:${b}%" title="Drag to set the end"></div>
      <div class="cr-playhead" id="crEdHead" style="left:${head}%"></div>
      <div class="cr-strip-times"><span>${fmtClock(seg.start, true)}</span><span>${fmtClock(seg.end - seg.start, true)} kept of ${fmtClock(src.duration)}</span><span>${fmtClock(seg.end, true)}</span></div>`;
  }

  function bindStrip() {
    const el = $('#crEdStrip');
    if (!el) return;
    let drag = null;
    const at = (e) => {
      const r = el.getBoundingClientRect();
      const src = edSource(edSeg());
      return clamp((e.clientX - r.left) / r.width, 0, 1) * (src ? src.duration : 0);
    };
    el.addEventListener('pointerdown', (e) => {
      const seg = edSeg();
      const video = $('#crEdVideo');
      if (!seg || !video) return;
      drag = e.target.dataset.handle || 'seek';
      el.setPointerCapture(e.pointerId);
      video.pause();
      move(e);
    });
    const move = (e) => {
      if (!drag) return;
      const seg = edSeg();
      const video = $('#crEdVideo');
      const t = at(e);
      if (drag === 'in') seg.start = clamp(t, 0, seg.end - 0.1);
      else if (drag === 'out') seg.end = clamp(t, seg.start + 0.1, edSource(seg).duration);
      if (video) video.currentTime = drag === 'out' ? Math.max(seg.start, seg.end - 0.05) : drag === 'in' ? seg.start : t;
      if (drag !== 'seek') renderEdStrip();
    };
    el.addEventListener('pointermove', move);
    const end = () => {
      if (drag && drag !== 'seek') { renderEdClips(); renderEdExport(); }
      drag = null;
    };
    el.addEventListener('pointerup', end);
    el.addEventListener('pointercancel', end);
  }

  function renderEdClips() {
    const el = $('#crEdClips');
    if (!el) return;
    const segs = ui.ed.segs;
    setHtml(el, segs.map((s, i) => {
      const src = edSource(s);
      const frame = src && src.strip ? Math.min(src.stripCount - 1, Math.floor(s.start / src.duration * src.stripCount)) : 0;
      return `<div class="cr-clip ${i === ui.ed.sel ? 'active' : ''}" data-i="${i}" draggable="true" data-act="edSelect">
        <span class="cr-clip-thumb" style="${src && src.strip ? `background-image:url('${src.strip}');background-size:${src.stripCount * 100}% 100%;background-position:${src.stripCount > 1 ? frame / (src.stripCount - 1) * 100 : 0}% 0` : ''}"></span>
        <span class="list-main"><strong class="cr-ellipsis">${i + 1}. ${esc(src ? src.name : '')}</strong><span>${fmtClock(s.start, true)} to ${fmtClock(s.end, true)} · ${fmtClock(s.end - s.start, true)}</span></span>
        <span class="cr-clip-btns"><button class="icon-btn ghost" type="button" data-act="edMove" data-dir="-1" title="Move earlier" ${i === 0 ? 'disabled' : ''}>${MK.icon('arrow-left')}</button>
          <button class="icon-btn ghost" type="button" data-act="edMove" data-dir="1" title="Move later" ${i === segs.length - 1 ? 'disabled' : ''}>${MK.icon('arrow-right')}</button></span></div>`;
    }).join(''));
    el.querySelectorAll('.cr-clip').forEach((clip) => {
      clip.addEventListener('dragstart', (e) => { e.dataTransfer.setData('text/plain', clip.dataset.i); e.dataTransfer.effectAllowed = 'move'; });
      clip.addEventListener('dragover', (e) => { e.preventDefault(); clip.classList.add('drop'); });
      clip.addEventListener('dragleave', () => clip.classList.remove('drop'));
      clip.addEventListener('drop', (e) => {
        e.preventDefault();
        const from = Number(e.dataTransfer.getData('text/plain'));
        const to = Number(clip.dataset.i);
        if (isNaN(from) || from === to) return;
        const [moved] = ui.ed.segs.splice(from, 1);
        ui.ed.segs.splice(to, 0, moved);
        ui.ed.sel = to;
        renderEditor();
        renderEdExport();
      });
    });
    const summary = $('#crEdSummary');
    if (summary) summary.textContent = segs.length ? `${segs.length} clip${segs.length === 1 ? '' : 's'} · ${fmtClock(edTotal(), true)} in total` : 'Add a clip to start';
  }

  /** The crop frame over the preview: what the export keeps when the shape changes. */
  function cropBox() {
    const src = edSource(edSeg());
    const e = ui.prefs.exp;
    if (!src || e.preset === 'original' || e.mode !== 'crop') return null;
    const [w, h] = PRESET_SIZE[e.preset];
    const sa = src.width / src.height;
    const ta = w / h;
    if (Math.abs(sa - ta) < 0.01) return null;
    return sa > ta ? { w: ta / sa, h: 1, axis: 'x' } : { w: 1, h: sa / ta, axis: 'y' };
  }

  function renderEdCrop() {
    const el = $('#crEdCrop');
    if (!el) return;
    const box = cropBox();
    el.classList.toggle('hidden', !box);
    if (!box) return;
    el.style.width = box.w * 100 + '%';
    el.style.height = box.h * 100 + '%';
    el.style.left = (1 - box.w) * ui.ed.cropX * 100 + '%';
    el.style.top = (1 - box.h) * ui.ed.cropY * 100 + '%';
    el.title = 'Drag to choose what stays in the picture';
  }

  function bindCrop() {
    const el = $('#crEdCrop');
    const stage = $('#crEdStage');
    if (!el || !stage) return;
    let drag = null;
    el.addEventListener('pointerdown', (e) => {
      drag = { x: e.clientX, y: e.clientY, cx: ui.ed.cropX, cy: ui.ed.cropY };
      el.setPointerCapture(e.pointerId);
      e.preventDefault();
    });
    el.addEventListener('pointermove', (e) => {
      const box = cropBox();
      if (!drag || !box) return;
      const r = stage.getBoundingClientRect();
      if (box.w < 1) ui.ed.cropX = clamp(drag.cx + (e.clientX - drag.x) / (r.width * (1 - box.w)), 0, 1);
      if (box.h < 1) ui.ed.cropY = clamp(drag.cy + (e.clientY - drag.y) / (r.height * (1 - box.h)), 0, 1);
      renderEdCrop();
    });
    const end = () => { drag = null; };
    el.addEventListener('pointerup', end);
    el.addEventListener('pointercancel', end);
  }

  function renderEdExport() {
    const el = $('#crEdExport');
    if (!el) return;
    const e = ui.prefs.exp;
    const has = ui.ed.segs.length > 0;
    const blocked = fastBlocked();
    if (blocked && e.fast) e.fast = false;
    const [tw, th] = exportTarget();
    const reshape = e.preset !== 'original';
    const last = ui.ed.last;
    setHtml(el, `
      <div class="cr-presets" data-seg="expPreset">${EXPORT_PRESETS.map(([v, l]) => `<button type="button" class="cr-preset ${e.preset === v ? 'active' : ''}" data-v="${v}">
        <span class="cr-shape ${v}"></span><span>${esc(l)}</span></button>`).join('')}</div>
      ${reshape ? row('Fill the frame', e.mode === 'crop' ? 'Drag the frame on the preview to choose what stays' : e.mode === 'blur' ? 'The whole picture, over a blurred copy of itself' : 'The whole picture, with black bars',
        segmented('expMode', [['crop', 'Crop'], ['blur', 'Blur-fill'], ['fit', 'Fit']], e.mode)) : ''}
      ${row('Cutting', e.fast ? 'No re-encode. Cuts land on keyframes, so the start may be up to about a second early.' : 'Frame-exact, re-encoded with ' + esc(ui.state ? ui.state.encoder.label : 'the encoder'),
        segmented('expFast', [['0', 'Exact (re-encode)'], ['1', 'Fast (may be off by <1 s)', !!blocked]], e.fast ? '1' : '0'))}
      ${blocked ? `<p class="hint cr-hint-row">${esc(blocked)}</p>` : ''}
      ${row('Frame rate', '', `<select class="select cr-select-sm" data-exp="fps" ${e.fast ? 'disabled' : ''}>${[[0, 'Same as source'], [24, '24'], [25, '25'], [30, '30'], [50, '50'], [60, '60']].map(([v, l]) => `<option value="${v}" ${Number(e.fps) === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`)}
      ${row('Quality', '', `<select class="select cr-select-sm" data-exp="quality" ${e.fast ? 'disabled' : ''}>${[[0, 'Small file'], [1, 'Balanced'], [2, 'High'], [3, 'Best']].map(([v, l]) => `<option value="${v}" ${Number(e.quality) === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`)}
      <div class="cr-sub">Sound</div>
      ${row('Volume', '', range('expVolume', e.volume, 0, 200, 5, e.volume + '%'))}
      ${row('Mute', 'Export without sound', toggle('expMute', e.mute))}
      ${row('Fade in / out', 'Seconds', `<input class="text-input cr-num" type="number" min="0" max="30" step="0.5" data-exp="fadeIn" value="${e.fadeIn}" aria-label="Fade in seconds" />
        <input class="text-input cr-num" type="number" min="0" max="30" step="0.5" data-exp="fadeOut" value="${e.fadeOut}" aria-label="Fade out seconds" />`)}
      ${row('Normalise loudness', 'Even out the level to −14 LUFS, the level YouTube and TikTok use', toggle('expNormalize', e.normalize))}
      <div class="cr-actions"><button class="btn btn-primary" type="button" data-act="edExport" ${has && ffReady() ? '' : 'disabled'}><i data-icon="download"></i>Export${has && tw ? ` ${tw} × ${th}` : ''}</button>
        <span class="hint">Saved in your captures folder with a clear name.</span></div>
      ${last ? `<div class="status-line ok cr-last"><span class="cr-ellipsis">${esc(last.name)} · ${MK.formatBytes(last.size)} · made in ${last.seconds} s</span>
        <button class="btn btn-sm" type="button" data-act="reveal" data-path="${esc(last.output)}">Show in folder</button>
        <button class="btn btn-sm" type="button" data-act="play" data-path="${esc(last.output)}">Play</button></div>` : ''}`);
  }

  function editorExport() {
    const e = ui.prefs.exp;
    send('export', {
      segments: ui.ed.segs.map((s) => ({ path: s.path, start: s.start, end: s.end })),
      preset: e.preset, mode: e.mode, cropX: ui.ed.cropX, cropY: ui.ed.cropY, fps: Number(e.fps) || 0, quality: Number(e.quality),
      fast: !!e.fast && !fastBlocked(), volume: Number(e.volume), mute: !!e.mute, fadeIn: Number(e.fadeIn) || 0, fadeOut: Number(e.fadeOut) || 0,
      normalize: !!e.normalize, tag: 'editor'
    });
  }

  function openInEditor(path, seek, preset) {
    ui.ed.segs = [];
    ui.ed.sel = -1;
    if (preset) { ui.prefs.exp.preset = preset; ui.prefs.exp.fast = false; if (preset !== 'original' && ui.prefs.exp.mode === 'fit') ui.prefs.exp.mode = 'crop'; }
    setTab('editor');
    addClip(path, seek);
    renderEdExport();
  }

  // The Creator frontend is still under development. Register its view only once
  // the thumbnail, markers, event handlers and message routing are implemented.
})();
