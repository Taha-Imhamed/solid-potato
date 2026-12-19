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
    root.addEventListener('keydown', (e) => {
      if (e.key === 'Escape') closeModal();
      const tab = e.target.closest('.cr-tabs [data-tab]');
      if (tab && ['ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key)) {
        e.preventDefault();
        const at = TABS.findIndex(t => t.id === tab.dataset.tab);
        const to = e.key === 'Home' ? 0 : e.key === 'End' ? TABS.length - 1 : (at + (e.key === 'ArrowRight' ? 1 : -1) + TABS.length) % TABS.length;
        setTab(TABS[to].id); $(`.cr-tabs [data-tab="${TABS[to].id}"]`).focus();
      }
    });
    setTab(ui.tab);
    send('get');
  }

  function setTab(id) {
    ui.tab = id;
    $$('.cr-tabs button').forEach((b) => { const active = b.dataset.tab === id; b.classList.toggle('active', active); b.setAttribute('aria-selected', String(active)); b.tabIndex = active ? 0 : -1; });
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
    else if (purpose === 'markAdd') { if (!ui.mk.extra.some((x) => x.path === path)) ui.mk.extra.unshift({ path, name: path.split('\\').pop(), markers: [] }); ui.mk.open[path] = true; renderMarkers(); }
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
    ui.cap.requested = path;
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
        if (!Number.isInteger(from) || from < 0 || from >= ui.ed.segs.length || from === to) return;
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
      ${row('Cutting', e.fast ? 'No re-encode. Each cut starts at the keyframe before it: up to 2 s early on MultiKey recordings, more on files with few keyframes.' : 'Frame-exact, re-encoded with ' + esc(ui.state ? ui.state.encoder.label : 'the encoder'),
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

  /* ================= Thumbnail maker ================= */

  const TH_SIZES = { wide: [1280, 720], tall: [1080, 1920] };
  const TH_LIMIT = 2 * 1024 * 1024;
  let layerSeq = 1;
  const newId = () => 'l' + Date.now().toString(36) + (layerSeq++);
  const newDoc = (w, h) => ({ w, h, bg: { color: '#14171c', asset: null, mode: 'fill' }, layers: [] });

  ui.th = { doc: newDoc(1280, 720), assets: {}, sel: null, hist: [], hi: -1, fonts: ['Arial', 'Arial Black', 'Impact', 'Segoe UI', 'Verdana'], projects: null,
    name: '', clip: null, sizes: null, guides: [], imgs: {}, fontsAsked: false };

  const TEMPLATES = [
    ['title-left', 'Big title left'], ['title-face', 'Title + face cut-out'], ['versus', 'Versus split']
  ];

  function templateLayers(id, w, h) {
    const text = (o) => Object.assign({ id: newId(), type: 'text', rot: 0, opacity: 1, font: 'Arial Black', bold: true, italic: false, align: 'left', color: '#ffffff',
      stroke: Math.round(h * 0.011), strokeColor: '#000000', shadow: true }, o);
    const shape = (type, o) => Object.assign({ id: newId(), type, rot: 0, opacity: 1, fill: '#ffcc00', stroke: 0, strokeColor: '#000000', radius: 0 }, o);
    const hole = (o) => Object.assign({ id: newId(), type: 'placeholder', rot: 0, opacity: 1, shape: 'ellipse', label: 'Face cut-out' }, o);
    const tall = h > w;
    const side = Math.min(w, h);
    if (id === 'title-left') {
      return { bg: '#101622', layers: [
        shape('rect', { x: w * 0.055, y: h * 0.47, w: Math.round(w * 0.012), h: h * (tall ? 0.2 : 0.46) }),
        text({ x: w * (tall ? 0.5 : 0.36), y: h * 0.42, text: 'YOUR BIG\nTITLE', size: Math.round(side * 0.2) }),
        text({ x: w * (tall ? 0.5 : 0.3), y: h * (tall ? 0.56 : 0.73), text: 'A short line under it', size: Math.round(side * 0.06), font: 'Segoe UI', color: '#ffcc00', stroke: 0 })
      ] };
    }
    if (id === 'title-face') {
      const d = side * 0.78;
      return { bg: '#1b1030', layers: [
        hole({ x: tall ? w * 0.5 : w * 0.74, y: tall ? h * 0.66 : h * 0.52, w: d, h: d }),
        text({ x: tall ? w * 0.5 : w * 0.3, y: tall ? h * 0.24 : h * 0.36, text: 'TITLE\nHERE', size: Math.round(side * 0.19), color: '#ffe14d' }),
        text({ x: tall ? w * 0.5 : w * 0.3, y: tall ? h * 0.4 : h * 0.68, text: 'what happens next', size: Math.round(side * 0.065), font: 'Segoe UI', stroke: Math.round(h * 0.005) })
      ] };
    }
    const d = side * 0.5;
    return { bg: '#101010', layers: tall ? [
      shape('rect', { x: w / 2, y: h / 4, w, h: h / 2, fill: '#c62828' }), shape('rect', { x: w / 2, y: h * 0.75, w, h: h / 2, fill: '#1565c0' }),
      hole({ x: w / 2, y: h * 0.24, w: d, h: d, label: 'Left side' }), hole({ x: w / 2, y: h * 0.76, w: d, h: d, label: 'Right side' }),
      shape('ellipse', { x: w / 2, y: h / 2, w: w * 0.3, h: w * 0.3, fill: '#ffffff', stroke: 10, strokeColor: '#000000' }),
      text({ x: w / 2, y: h / 2, text: 'VS', size: Math.round(w * 0.15), color: '#111111', stroke: 0, shadow: false, align: 'center' })
    ] : [
      shape('rect', { x: w / 4, y: h / 2, w: w / 2, h, fill: '#c62828' }), shape('rect', { x: w * 0.75, y: h / 2, w: w / 2, h, fill: '#1565c0' }),
      hole({ x: w * 0.24, y: h * 0.45, w: d, h: d, label: 'Left side' }), hole({ x: w * 0.76, y: h * 0.45, w: d, h: d, label: 'Right side' }),
      shape('ellipse', { x: w / 2, y: h / 2, w: h * 0.32, h: h * 0.32, fill: '#ffffff', stroke: 10, strokeColor: '#000000' }),
      text({ x: w / 2, y: h / 2, text: 'VS', size: Math.round(h * 0.17), color: '#111111', stroke: 0, shadow: false, align: 'center' }),
      text({ x: w * 0.25, y: h * 0.88, text: 'PLAYER ONE', size: Math.round(h * 0.08), align: 'center' }),
      text({ x: w * 0.75, y: h * 0.88, text: 'PLAYER TWO', size: Math.round(h * 0.08), align: 'center' })
    ] };
  }

  function mountThumb() {
    setHtml('#crPanel-thumb', `
      <div class="cr-th-bar">
        <div class="cr-th-group">${segmented('thSize', [['wide', '1280 × 720'], ['tall', '1080 × 1920']], 'wide')}
          <select class="select cr-select-sm" data-th="template" aria-label="Layout template"><option value="">Layout template…</option>${TEMPLATES.map(([v, l]) => `<option value="${v}">${esc(l)}</option>`).join('')}</select></div>
        <div class="cr-th-group">
          <button class="btn btn-sm" type="button" data-act="thAdd" data-kind="text"><i data-icon="cr-text"></i>Text</button>
          <button class="btn btn-sm" type="button" data-act="thAdd" data-kind="rect"><i data-icon="square"></i>Box</button>
          <button class="btn btn-sm" type="button" data-act="thAdd" data-kind="ellipse"><i data-icon="circle"></i>Circle</button>
          <button class="btn btn-sm" type="button" data-act="thImage"><i data-icon="image"></i>Image</button></div>
        <div class="cr-th-group">
          <button class="icon-btn" type="button" data-act="thUndo" title="Undo (Ctrl+Z)">${MK.icon('arrow-counter-clockwise')}</button>
          <button class="icon-btn" type="button" data-act="thRedo" title="Redo (Ctrl+Y)">${MK.icon('arrow-clockwise')}</button></div>
        <span class="cr-spacer"></span>
        <div class="cr-th-group"><span class="hint" id="crThSizes"></span>
          <button class="btn btn-sm btn-primary" type="button" data-act="thExport" data-format="png"><i data-icon="download"></i>Export PNG</button>
          <button class="btn btn-sm" type="button" data-act="thExport" data-format="jpg">Export JPG</button></div>
      </div>
      <div class="cr-th-main">
        <div class="cr-th-stagewrap"><div class="cr-th-stage" id="crThStage" tabindex="0" aria-label="Thumbnail canvas">
          <canvas id="crThCanvas"></canvas><canvas id="crThOverlay"></canvas></div>
          <p class="hint">Drag to move (it snaps to the centre and edges; hold Alt to move freely), drag the corner to resize, Delete removes, arrow keys nudge.</p></div>
        <div class="cr-th-side">
          <div class="card"><div class="card-head"><div class="card-title"><div><h3>Background</h3></div></div></div><div class="card-body" id="crThBg"></div></div>
          <div class="card"><div class="card-head"><div class="card-title"><div><h3>Layers</h3></div></div></div><div class="card-body" id="crThLayers"></div></div>
          <div class="card"><div class="card-head"><div class="card-title"><div><h3>Selected layer</h3></div></div></div><div class="card-body" id="crThProps"></div></div>
          <div class="card"><div class="card-head"><div class="card-title"><div><h3>Project</h3><p>Saved in the app's data folder</p></div></div></div><div class="card-body" id="crThProject"></div></div>
        </div>
      </div>`);
    bindThumbCanvas();
    MK.onTheme(() => { thDraw(); });
    thCommit(true);
    renderThumbSide();
  }

  function thumbShown() {
    if (!ui.th.fontsAsked) { ui.th.fontsAsked = true; send('fonts'); }
    if (!ui.th.projects) send('projects');
    thDraw();
    thSizesSoon();
  }

  const th = () => ui.th;
  const thLayer = () => th().doc.layers.find((l) => l.id === th().sel) || null;
  const fontOf = (l) => `${l.italic ? 'italic ' : ''}${l.bold ? '800' : '400'} ${l.size}px "${String(l.font).replace(/"/g, '')}", "Segoe UI", sans-serif`;

  function thImage(assetId) {
    if (!assetId || !th().assets[assetId]) return null;
    let img = th().imgs[assetId];
    if (!img) {
      img = new Image();
      img.onload = () => { thDraw(); thSizesSoon(); };
      img.src = th().assets[assetId];
      th().imgs[assetId] = img;
    }
    return img.complete && img.naturalWidth ? img : null;
  }

  function layerBox(ctx, l) {
    if (l.type !== 'text') return [l.w, l.h];
    ctx.font = fontOf(l);
    const lines = String(l.text || ' ').split('\n');
    return [Math.max(20, ...lines.map((s) => ctx.measureText(s).width)) + (l.stroke || 0) * 2, lines.length * l.size * 1.16];
  }

  function drawBackground(ctx, doc) {
    ctx.fillStyle = doc.bg.color || '#000000';
    ctx.fillRect(0, 0, doc.w, doc.h);
    const img = thImage(doc.bg.asset);
    if (!img) return;
    const cover = Math.max(doc.w / img.naturalWidth, doc.h / img.naturalHeight);
    const contain = Math.min(doc.w / img.naturalWidth, doc.h / img.naturalHeight);
    const put = (s) => ctx.drawImage(img, (doc.w - img.naturalWidth * s) / 2, (doc.h - img.naturalHeight * s) / 2, img.naturalWidth * s, img.naturalHeight * s);
    if (doc.bg.mode === 'fit') put(contain);
    else if (doc.bg.mode === 'blur') {
      ctx.save();
      ctx.filter = `blur(${Math.round(doc.w / 45)}px)`;
      put(cover * 1.15);
      ctx.restore();
      put(contain);
    } else put(cover);
  }

  function drawLayer(ctx, l, forExport) {
    if (l.hidden || (forExport && l.type === 'placeholder')) return;
    const [w, h] = layerBox(ctx, l);
    ctx.save();
    ctx.translate(l.x, l.y);
    ctx.rotate((l.rot || 0) * Math.PI / 180);
    ctx.globalAlpha = l.opacity === undefined ? 1 : l.opacity;
    if (l.type === 'text') {
      ctx.font = fontOf(l);
      ctx.textBaseline = 'middle';
      ctx.textAlign = l.align || 'center';
      ctx.lineJoin = 'round';
      const lines = String(l.text || '').split('\n');
      const lineH = l.size * 1.16;
      const inner = w - (l.stroke || 0) * 2;
      const ax = l.align === 'left' ? -inner / 2 : l.align === 'right' ? inner / 2 : 0;
      lines.forEach((line, i) => {
        const y = (i - (lines.length - 1) / 2) * lineH;
        if (l.shadow) { ctx.shadowColor = 'rgba(0,0,0,0.6)'; ctx.shadowBlur = l.size * 0.12; ctx.shadowOffsetX = l.size * 0.04; ctx.shadowOffsetY = l.size * 0.05; }
        if (l.stroke > 0) { ctx.lineWidth = l.stroke * 2; ctx.strokeStyle = l.strokeColor || '#000000'; ctx.strokeText(line, ax, y); ctx.shadowColor = 'transparent'; }
        ctx.fillStyle = l.color || '#ffffff';
        ctx.fillText(line, ax, y);
        ctx.shadowColor = 'transparent';
      });
    } else if (l.type === 'image') {
      const img = thImage(l.asset);
      if (img) ctx.drawImage(img, -w / 2, -h / 2, w, h);
    } else {
      ctx.beginPath();
      const round = l.type === 'ellipse' || (l.type === 'placeholder' && l.shape === 'ellipse');
      if (round) ctx.ellipse(0, 0, w / 2, h / 2, 0, 0, Math.PI * 2);
      else ctx.roundRect(-w / 2, -h / 2, w, h, Math.min(l.radius || 0, w / 2, h / 2));
      if (l.type === 'placeholder') {
        // Editor only: shows where a cut-out photo goes. Not part of the exported picture.
        const tone = MK.cssVar('--primary') || '#888888';
        ctx.globalAlpha = 0.16; ctx.fillStyle = tone; ctx.fill();
        ctx.globalAlpha = 1; ctx.setLineDash([18, 12]); ctx.lineWidth = 5; ctx.strokeStyle = tone; ctx.stroke();
        ctx.setLineDash([]); ctx.fillStyle = tone; ctx.font = `600 ${Math.max(18, Math.min(w, h) * 0.09)}px "Segoe UI", sans-serif`;
        ctx.textAlign = 'center'; ctx.textBaseline = 'middle';
        ctx.fillText(l.label || 'Image here', 0, 0);
      } else {
        ctx.fillStyle = l.fill || '#ffffff';
        ctx.fill();
        if (l.stroke > 0) { ctx.lineWidth = l.stroke; ctx.strokeStyle = l.strokeColor || '#000000'; ctx.stroke(); }
      }
    }
    ctx.restore();
  }

  function renderDoc(ctx, doc, forExport) {
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.clearRect(0, 0, doc.w, doc.h);
    drawBackground(ctx, doc);
    doc.layers.forEach((l) => drawLayer(ctx, l, forExport));
  }

  function thDraw() {
    const canvas = $('#crThCanvas');
    const over = $('#crThOverlay');
    if (!canvas || !over) return;
    const doc = th().doc;
    if (canvas.width !== doc.w || canvas.height !== doc.h) {
      canvas.width = over.width = doc.w;
      canvas.height = over.height = doc.h;
      const stage = $('#crThStage');
      stage.style.aspectRatio = `${doc.w}/${doc.h}`;
      stage.classList.toggle('tall', doc.h > doc.w);
    }
    const ctx = canvas.getContext('2d');
    renderDoc(ctx, doc, false);
    const o = over.getContext('2d');
    o.clearRect(0, 0, doc.w, doc.h);
    const scale = doc.w / (over.getBoundingClientRect().width || doc.w);
    const primary = MK.cssVar('--primary') || '#888888';
    o.lineWidth = 1.5 * scale;
    o.strokeStyle = primary;
    o.setLineDash([6 * scale, 5 * scale]);
    th().guides.forEach((g) => {
      o.beginPath();
      if (g.x !== undefined) { o.moveTo(g.x, 0); o.lineTo(g.x, doc.h); } else { o.moveTo(0, g.y); o.lineTo(doc.w, g.y); }
      o.stroke();
    });
    o.setLineDash([]);
    const l = thLayer();
    if (!l) return;
    const [w, h] = layerBox(ctx, l);
    o.save();
    o.translate(l.x, l.y);
    o.rotate((l.rot || 0) * Math.PI / 180);
    o.lineWidth = 2 * scale;
    o.strokeRect(-w / 2, -h / 2, w, h);
    const k = 7 * scale;
    o.fillStyle = MK.cssVar('--surface-1') || '#ffffff';
    o.fillRect(w / 2 - k, h / 2 - k, k * 2, k * 2);
    o.strokeRect(w / 2 - k, h / 2 - k, k * 2, k * 2);
    o.restore();
  }

  /** History holds the document without picture data (assets are kept beside it). */
  function thCommit(reset) {
    const t = th();
    const snap = JSON.stringify(t.doc);
    if (reset) { t.hist = [snap]; t.hi = 0; }
    else if (t.hist[t.hi] !== snap) {
      t.hist = t.hist.slice(0, t.hi + 1);
      t.hist.push(snap);
      if (t.hist.length > 80) t.hist.shift();
      t.hi = t.hist.length - 1;
    }
    thDraw();
    thSizesSoon();
  }

  function thStep(dir) {
    const t = th();
    const next = t.hi + dir;
    if (next < 0 || next >= t.hist.length) return;
    t.hi = next;
    t.doc = JSON.parse(t.hist[next]);
    if (!thLayer()) t.sel = null;
    renderThumbSide();
    thDraw();
    thSizesSoon();
  }

  function toLocal(l, x, y) {
    const a = -(l.rot || 0) * Math.PI / 180;
    const dx = x - l.x, dy = y - l.y;
    return [dx * Math.cos(a) - dy * Math.sin(a), dx * Math.sin(a) + dy * Math.cos(a)];
  }

  function bindThumbCanvas() {
    const stage = $('#crThStage');
    const over = $('#crThOverlay');
    const ctx = $('#crThCanvas').getContext('2d');
    let drag = null;
    const point = (e) => {
      const r = over.getBoundingClientRect();
      const doc = th().doc;
      return [(e.clientX - r.left) * doc.w / r.width, (e.clientY - r.top) * doc.h / r.height, doc.w / r.width];
    };
    over.addEventListener('pointerdown', (e) => {
      stage.focus({ preventScroll: true });
      const [x, y, scale] = point(e);
      const doc = th().doc;
      const current = thLayer();
      if (current) {
        const [w, h] = layerBox(ctx, current);
        const [lx, ly] = toLocal(current, x, y);
        if (Math.abs(lx - w / 2) < 12 * scale && Math.abs(ly - h / 2) < 12 * scale) {
          drag = { mode: 'resize', l: current, w, h, size: current.size, d: Math.hypot(lx, ly) || 1 };
        }
      }
      if (!drag) {
        const hit = doc.layers.slice().reverse().find((l) => {
          if (l.hidden) return false;
          const [w, h] = layerBox(ctx, l);
          const [lx, ly] = toLocal(l, x, y);
          return Math.abs(lx) <= w / 2 && Math.abs(ly) <= h / 2;
        });
        th().sel = hit ? hit.id : null;
        if (hit) drag = { mode: 'move', l: hit, ox: x - hit.x, oy: y - hit.y, moved: false };
        renderThumbLayers();
        renderThumbProps();
      }
      if (drag) over.setPointerCapture(e.pointerId);
      thDraw();
    });
    over.addEventListener('pointermove', (e) => {
      if (!drag) return;
      const [x, y, scale] = point(e);
      const doc = th().doc;
      const l = drag.l;
      if (drag.mode === 'move') {
        let nx = x - drag.ox, ny = y - drag.oy;
        const [w, h] = layerBox(ctx, l);
        const snap = 9 * scale;
        const guides = [];
        if (!e.altKey) {
          const others = doc.layers.filter((o) => o !== l && !o.hidden);
          // [layer centre that snaps, where the guide line is drawn]
          let xs = [[doc.w / 2, doc.w / 2]];
          let ys = [[doc.h / 2, doc.h / 2]];
          if (!((l.rot || 0) % 180)) {
            xs = xs.concat([[w / 2, 0], [doc.w - w / 2, doc.w]]);
            ys = ys.concat([[h / 2, 0], [doc.h - h / 2, doc.h]]);
          }
          xs = xs.concat(others.map((o) => [o.x, o.x]));
          ys = ys.concat(others.map((o) => [o.y, o.y]));
          const sx = xs.find(([c]) => Math.abs(nx - c) < snap);
          const sy = ys.find(([c]) => Math.abs(ny - c) < snap);
          if (sx) { nx = sx[0]; guides.push({ x: sx[1] }); }
          if (sy) { ny = sy[0]; guides.push({ y: sy[1] }); }
        }
        l.x = Math.round(nx); l.y = Math.round(ny);
        th().guides = guides;
        drag.moved = true;
      } else {
        const [lx, ly] = toLocal(l, x, y);
        if (l.type === 'text') {
          l.size = Math.round(clamp(drag.size * Math.hypot(lx, ly) / drag.d, 8, 600));
        } else if (l.type === 'image' || e.shiftKey) {
          const k = Math.max(0.03, Math.hypot(lx, ly) / drag.d);
          l.w = Math.round(drag.w * k); l.h = Math.round(drag.h * k);
        } else {
          l.w = Math.round(Math.max(10, Math.abs(lx) * 2)); l.h = Math.round(Math.max(10, Math.abs(ly) * 2));
        }
        drag.moved = true;
      }
      thDraw();
    });
    const end = () => {
      if (!drag) return;
      const moved = drag.moved;
      drag = null;
      th().guides = [];
      if (moved) { thCommit(); renderThumbProps(); } else thDraw();
    };
    over.addEventListener('pointerup', end);
    over.addEventListener('pointercancel', end);
    stage.addEventListener('keydown', (e) => {
      const l = thLayer();
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'z') { e.preventDefault(); thStep(e.shiftKey ? 1 : -1); return; }
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'y') { e.preventDefault(); thStep(1); return; }
      if (!l) return;
      const step = e.shiftKey ? 10 : 1;
      if (e.key === 'Delete' || e.key === 'Backspace') { e.preventDefault(); thRemove(l.id); return; }
      if (e.key === 'ArrowLeft') l.x -= step;
      else if (e.key === 'ArrowRight') l.x += step;
      else if (e.key === 'ArrowUp') l.y -= step;
      else if (e.key === 'ArrowDown') l.y += step;
      else return;
      e.preventDefault();
      thCommit();
      renderThumbProps();
    });
  }

  function thRemove(id) {
    const t = th();
    t.doc.layers = t.doc.layers.filter((l) => l.id !== id);
    if (t.sel === id) t.sel = null;
    thCommit();
    renderThumbSide();
  }

  function thAdd(kind, extra) {
    const doc = th().doc;
    const base = { id: newId(), type: kind, x: Math.round(doc.w / 2), y: Math.round(doc.h / 2), rot: 0, opacity: 1 };
    let layer;
    if (kind === 'text') layer = Object.assign(base, { text: 'Your text', font: 'Arial Black', size: Math.round(Math.min(doc.w, doc.h) * 0.14), color: '#ffffff', bold: true, italic: false, align: 'center', stroke: 6, strokeColor: '#000000', shadow: true });
    else if (kind === 'image') layer = Object.assign(base, extra);
    else layer = Object.assign(base, { w: Math.round(doc.w * 0.3), h: Math.round(kind === 'ellipse' ? doc.w * 0.3 : doc.h * 0.25), fill: '#ffcc00', stroke: 0, strokeColor: '#000000', radius: 0 });
    doc.layers.push(layer);
    th().sel = layer.id;
    thCommit();
    renderThumbSide();
  }

  /** Stores a picture for the canvas, scaled down to at most 1920 pixels a side. */
  function thAddAsset(dataUrl, done) {
    const img = new Image();
    img.onload = () => {
      const max = 1920;
      const k = Math.min(1, max / Math.max(img.naturalWidth, img.naturalHeight));
      let url = dataUrl;
      if (k < 1) {
        const c = document.createElement('canvas');
        c.width = Math.round(img.naturalWidth * k);
        c.height = Math.round(img.naturalHeight * k);
        c.getContext('2d').drawImage(img, 0, 0, c.width, c.height);
        url = /^data:image\/jpe?g/.test(dataUrl) ? c.toDataURL('image/jpeg', 0.92) : c.toDataURL('image/png');
      }
      const id = 'a' + Date.now().toString(36) + (layerSeq++);
      th().assets[id] = url;
      done(id, Math.round(img.naturalWidth * k), Math.round(img.naturalHeight * k));
    };
    img.onerror = () => MK.toast('That image could not be read.', 'error');
    img.src = dataUrl;
  }

  function thApplyTemplate(id) {
    const doc = th().doc;
    const t = templateLayers(id, doc.w, doc.h);
    doc.layers = t.layers;
    if (!doc.bg.asset) doc.bg.color = t.bg;
    th().sel = null;
    thCommit();
    renderThumbSide();
  }

  function thResize(key) {
    const [w, h] = TH_SIZES[key];
    const doc = th().doc;
    if (doc.w === w && doc.h === h) return;
    const kx = w / doc.w, ky = h / doc.h, k = Math.min(kx, ky);
    doc.layers.forEach((l) => {
      l.x = Math.round(l.x * kx); l.y = Math.round(l.y * ky);
      if (l.type === 'text') { l.size = Math.max(8, Math.round(l.size * k)); l.stroke = Math.round((l.stroke || 0) * k); }
      else { l.w = Math.round(l.w * k); l.h = Math.round(l.h * k); }
    });
    doc.w = w; doc.h = h;
    thCommit();
  }

  function renderThumbSide() {
    renderThumbBg();
    renderThumbLayers();
    renderThumbProps();
    renderThumbProject();
    const seg = $('[data-seg="thSize"]');
    if (seg) seg.querySelectorAll('button').forEach((b) => b.classList.toggle('active', b.dataset.v === (th().doc.h > th().doc.w ? 'tall' : 'wide')));
  }

  function renderThumbBg() {
    const bg = th().doc.bg;
    setHtml('#crThBg', `<div class="cr-actions">
        <button class="btn btn-sm" type="button" data-act="thBgImage"><i data-icon="image"></i>Import image</button>
        <button class="btn btn-sm" type="button" data-act="thBgClip"><i data-icon="video"></i>Frame from a clip</button>
        ${bg.asset ? `<button class="icon-btn ghost" type="button" data-act="thBgClear" title="Remove the background picture">${MK.icon('trash')}</button>` : ''}</div>
      <div id="crThClip"></div>
      ${row('Picture', '', segmented('thBgMode', [['fill', 'Fill'], ['fit', 'Fit'], ['blur', 'Blur']], bg.mode))}
      ${row('Colour', 'Behind the picture', `<input type="color" class="cr-color" data-th="bgColor" value="${esc(bg.color)}" aria-label="Background colour" />`)}`);
    renderThumbClip();
  }

  function renderThumbClip() {
    const el = $('#crThClip');
    if (!el) return;
    const c = th().clip;
    if (!c) { el.innerHTML = ''; el.dataset.path = ''; return; }
    if (c.opening) {
      el.dataset.path = '';
      setHtml(el, `<div class="cr-opening"><span class="spinner"></span><div class="list-main"><strong>${esc(c.opening.name)}</strong><span>Making a preview… ${Math.round((c.opening.progress || 0) * 100)}%</span></div></div>`);
      return;
    }
    if (el.querySelector('video') && el.dataset.path === c.path) return;
    el.dataset.path = c.path;
    setHtml(el, `<div class="cr-stage cr-th-clip" style="aspect-ratio:${c.width}/${c.height}"><video id="crThVideo" src="${esc(c.proxy)}" controls preload="metadata"></video></div>
      <div class="cr-actions"><button class="btn btn-sm btn-primary" type="button" data-act="thGrab"><i data-icon="image"></i>Grab this frame</button>
        <button class="btn btn-sm" type="button" data-act="thClipClose">Close</button><span class="hint cr-ellipsis">${esc(c.name)}</span></div>`);
  }

  function renderThumbLayers() {
    const t = th();
    const layers = t.doc.layers.slice().reverse();
    const name = (l) => l.type === 'text' ? (String(l.text).split('\n')[0] || 'Text') : l.type === 'image' ? 'Image' : l.type === 'placeholder' ? (l.label || 'Placeholder') : l.type === 'ellipse' ? 'Circle' : 'Box';
    const icon = (l) => l.type === 'text' ? 'cr-text' : l.type === 'image' ? 'image' : l.type === 'ellipse' ? 'circle' : l.type === 'placeholder' ? 'user' : 'square';
    setHtml('#crThLayers', layers.length ? `<div class="list cr-layers">${layers.map((l) => `<div class="list-row cr-layer ${l.id === t.sel ? 'active' : ''}" data-act="thSelect" data-id="${l.id}">
        <span class="list-icon">${MK.icon(icon(l))}</span><span class="list-main"><strong class="cr-ellipsis">${esc(name(l))}</strong></span>
        <button class="icon-btn ghost" type="button" data-act="thOrder" data-id="${l.id}" data-dir="1" title="Bring forward">${MK.icon('arrow-up')}</button>
        <button class="icon-btn ghost" type="button" data-act="thOrder" data-id="${l.id}" data-dir="-1" title="Send back">${MK.icon('arrow-down')}</button>
        <button class="icon-btn ghost" type="button" data-act="thHide" data-id="${l.id}" title="${l.hidden ? 'Show' : 'Hide'}">${MK.icon(l.hidden ? 'eye-slash' : 'eye')}</button>
        <button class="icon-btn ghost" type="button" data-act="thDelete" data-id="${l.id}" title="Delete">${MK.icon('trash')}</button></div>`).join('')}</div>`
      : '<div class="list-empty">No layers yet. Add text, a shape or an image, or pick a layout template.</div>');
  }

  function renderThumbProps() {
    const l = thLayer();
    const el = $('#crThProps');
    if (!el) return;
    if (!l) { setHtml(el, '<div class="list-empty">Click a layer on the canvas to change it.</div>'); return; }
    const color = (key, value, label) => `<input type="color" class="cr-color" data-prop="${key}" value="${esc(value || '#000000')}" aria-label="${label}" />`;
    const num = (key, value, min, max, label) => `<input class="text-input cr-num" type="number" data-prop="${key}" min="${min}" max="${max}" value="${Math.round(value)}" aria-label="${label}" />`;
    let html = '';
    if (l.type === 'text') {
      const fonts = th().fonts.includes(l.font) ? th().fonts : [l.font].concat(th().fonts);
      html += `<label class="field"><span>Text</span><textarea class="input" rows="2" data-prop="text">${esc(l.text)}</textarea></label>
        ${row('Font', '', `<select class="select cr-select" data-prop="font">${fonts.map((f) => `<option ${f === l.font ? 'selected' : ''}>${esc(f)}</option>`).join('')}</select>`)}
        ${row('Size and colour', '', num('size', l.size, 8, 600, 'Font size') + color('color', l.color, 'Text colour'))}
        ${row('Outline', '', num('stroke', l.stroke || 0, 0, 60, 'Outline width') + color('strokeColor', l.strokeColor, 'Outline colour'))}
        ${row('Align', '', segmented('propAlign', [['left', 'Left'], ['center', 'Centre'], ['right', 'Right']], l.align || 'center'))}
        ${row('Bold', '', toggle('propBold', l.bold))}
        ${row('Shadow', '', toggle('propShadow', l.shadow))}`;
    } else if (l.type === 'rect' || l.type === 'ellipse') {
      html += `${row('Fill', '', color('fill', l.fill, 'Fill colour'))}
        ${row('Outline', '', num('stroke', l.stroke || 0, 0, 80, 'Outline width') + color('strokeColor', l.strokeColor, 'Outline colour'))}
        ${l.type === 'rect' ? row('Rounded corners', '', num('radius', l.radius || 0, 0, 400, 'Corner radius')) : ''}`;
    } else if (l.type === 'placeholder') {
      html += `<p class="hint">A guide for a cut-out photo. It is not part of the exported picture.</p>
        <div class="cr-actions"><button class="btn btn-sm btn-primary" type="button" data-act="thFillPlaceholder"><i data-icon="image"></i>Put an image here</button></div>`;
    }
    if (l.type !== 'text') html += row('Width and height', '', num('w', l.w, 4, 8000, 'Width') + num('h', l.h, 4, 8000, 'Height'));
    const opacity = Math.round((l.opacity === undefined ? 1 : l.opacity) * 100);
    html += `${row('Position', 'Centre of the layer', num('x', l.x, -4000, 8000, 'X') + num('y', l.y, -4000, 8000, 'Y'))}
      ${row('Rotation', '', range('propRot', l.rot || 0, -180, 180, 1, (l.rot || 0) + '°'))}
      ${row('Opacity', '', range('propOpacity', opacity, 5, 100, 5, opacity + '%'))}
      <div class="cr-actions"><button class="btn btn-sm" type="button" data-act="thCentre">Centre on canvas</button>
        <button class="btn btn-sm" type="button" data-act="thDuplicate"><i data-icon="copy"></i>Duplicate</button></div>`;
    setHtml(el, html);
  }

  function renderThumbProject() {
    const t = th();
    const list = t.projects || [];
    setHtml('#crThProject', `<div class="cr-actions"><input class="text-input cr-grow" data-th="name" placeholder="Project name" value="${esc(t.name)}" maxlength="60" />
        <button class="btn btn-sm btn-primary" type="button" data-act="thSave"><i data-icon="floppy-disk"></i>Save</button>
        <button class="btn btn-sm" type="button" data-act="thNew">New</button></div>
      ${list.length ? `<div class="list cr-layers">${list.map((p) => `<div class="list-row cr-layer" data-act="thOpen" data-name="${esc(p.name)}">
        <span class="list-icon">${MK.icon('image')}</span><span class="list-main"><strong class="cr-ellipsis">${esc(p.name)}</strong><span>${esc(fmtDate(p.modified))} · ${MK.formatBytes(p.size)}</span></span>
        <button class="icon-btn ghost" type="button" data-act="thProjectDelete" data-name="${esc(p.name)}" title="Delete project">${MK.icon('trash')}</button></div>`).join('')}</div>` : '<p class="hint">Saved projects appear here.</p>'}`);
  }

  function thUsedAssets() {
    const doc = th().doc;
    const used = {};
    [doc.bg.asset].concat(doc.layers.map((l) => l.asset)).filter(Boolean).forEach((id) => { if (th().assets[id]) used[id] = th().assets[id]; });
    return used;
  }

  function thRenderBlob(format, quality) {
    const doc = th().doc;
    const c = document.createElement('canvas');
    c.width = doc.w; c.height = doc.h;
    renderDoc(c.getContext('2d'), doc, true);
    return new Promise((resolve) => c.toBlob(resolve, format === 'jpg' ? 'image/jpeg' : 'image/png', quality));
  }

  /** JPEG at the best quality that stays under YouTube's 2 MB. */
  async function thJpeg() {
    let blob = null;
    for (const q of [0.95, 0.9, 0.84, 0.76, 0.66, 0.55, 0.42]) {
      blob = await thRenderBlob('jpg', q);
      if (blob && blob.size <= TH_LIMIT) return { blob, quality: q };
    }
    return { blob, quality: 0.42 };
  }

  let sizesTimer = 0;
  function thSizesSoon() {
    clearTimeout(sizesTimer);
    sizesTimer = setTimeout(async () => {
      if (ui.tab !== 'thumb' || !root) return;
      const png = await thRenderBlob('png');
      const jpg = await thJpeg();
      th().sizes = { png: png ? png.size : 0, jpg: jpg.blob ? jpg.blob.size : 0 };
      const el = $('#crThSizes');
      if (!el) return;
      const over = th().sizes.png > TH_LIMIT;
      el.innerHTML = `<span class="${over ? 'cr-over' : ''}">PNG ${MK.formatBytes(th().sizes.png)}</span> · JPG ${MK.formatBytes(th().sizes.jpg)} · limit 2 MB`;
      el.title = over ? 'The PNG is over YouTube\'s 2 MB limit. Export JPG instead.' : 'YouTube accepts thumbnails up to 2 MB.';
    }, 600);
  }

  async function thExport(format) {
    const result = format === 'jpg' ? await thJpeg() : { blob: await thRenderBlob('png') };
    const blob = result.blob;
    if (!blob) { MK.toast('The picture could not be made.', 'error'); return; }
    if (blob.size > TH_LIMIT) {
      MK.toast(format === 'png' ? `The PNG is ${MK.formatBytes(blob.size)}, over YouTube's 2 MB limit. Use Export JPG.` : 'The picture is still over 2 MB. Use a smaller background image.', 'error');
      return;
    }
    const reader = new FileReader();
    reader.onload = () => send('thumbExport', { data: String(reader.result).split(',')[1], format, name: th().name });
    reader.readAsDataURL(blob);
  }

  function thLoadProject(name, json) {
    try {
      const p = JSON.parse(json);
      if (!p || !p.doc || !Array.isArray(p.doc.layers)) throw new Error('bad');
      const t = th();
      t.assets = p.assets || {};
      t.imgs = {};
      t.doc = p.doc;
      t.doc.bg = Object.assign({ color: '#14171c', asset: null, mode: 'fill' }, t.doc.bg);
      t.name = name;
      t.sel = null;
      thCommit(true);
      renderThumbSide();
    } catch (e) {
      MK.toast('That project file could not be read.', 'error');
    }
  }

  /* ================= Markers ================= */

  function mountMarkers() {
    setHtml('#crPanel-markers', `<div class="cr-cols">
      <div class="cr-col">
        <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('cr-flag')}</div><div><h3>Mark moments while you record</h3><p>Press a macro key to remember a moment. Each marker is a time in the recording.</p></div></div></div>
          <div class="card-body" id="crMkSession"></div></div>
        <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('scissors')}</div><div><h3>Cut around a marker</h3><p>How much to keep before and after</p></div></div></div>
          <div class="card-body" id="crMkCut"></div></div>
      </div>
      <div class="cr-col cr-col-wide">
        <div id="crMkPending"></div>
        <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('list-numbers')}</div><div><h3>Recordings with markers</h3><p>Stored as "name.markers.json" next to each video</p></div></div>
          <div class="card-actions"><button class="btn btn-sm" type="button" data-act="mkAddRecording"><i data-icon="plus"></i>Add markers to a recording</button></div></div>
          <div class="card-body" id="crMkList"></div></div>
      </div></div>`);
    renderMarkerSession();
    renderMarkerCut();
    renderMarkers();
  }

  function renderMarkerSession() {
    const el = $('#crMkSession');
    if (!el) return;
    const s = ui.state && ui.state.session;
    const bound = MK.bindingsFor ? MK.bindingsFor('creator.marker', '') : [];
    const kind = s ? (s.kind === 'manual' ? 'Marker session' : s.kind === 'obs' ? 'OBS recording' : 'Capture recording') : '';
    const text = s ? `${kind}: ${s.count} marker${s.count === 1 ? '' : 's'}` : 'No session running';
    const key = (s ? s.id : '') + '|' + bound.length + '|' + (ui.prefs.markNotify ? 1 : 0);
    if (el.dataset.key === key) {
      // Same layout: only the count changes, so a label being typed is kept.
      const status = el.querySelector('.cr-mk-status');
      if (status) status.textContent = text;
      return;
    }
    el.dataset.key = key;
    const label = $('#crMkLabel') ? $('#crMkLabel').value : '';
    setHtml(el, `
      <div class="status-line ${s ? 'ok' : ''}"><span class="cr-dot ${s ? 'live' : ''}"></span><span class="cr-mk-status">${esc(text)}</span></div>
      <p class="hint">A marker lands in the recording when the Capture tab is recording, when OBS is recording (with the Streaming tab connected), or in the next instant replay you save. For any other recorder, start a session here at the moment you start recording.</p>
      <div class="cr-actions"><input class="text-input cr-grow" id="crMkLabel" placeholder="Label (optional)" maxlength="80" value="${esc(label)}" />
        <button class="btn btn-primary" type="button" data-act="mkMark"><i data-icon="cr-flag"></i>Add marker</button></div>
      <div class="cr-actions">
        ${s && s.kind === 'manual' ? '<button class="btn danger" type="button" data-act="mkSessionStop"><i data-icon="stop"></i>Stop session</button>' : '<button class="btn" type="button" data-act="mkSessionStart"><i data-icon="record"></i>Start session</button>'}
        <button class="btn" type="button" data-act="mkBind"><i data-icon="keyboard"></i>Bind to key</button>
        ${bound.length ? `<span class="hint">${esc(bound.map((b) => MK.describeBinding(b)).join(', '))}</span>` : ''}</div>
      ${row('Windows notification on mark', 'When the dashboard is hidden. Off by default, so it does not show up in the recording.', toggle('markNotify', ui.prefs.markNotify))}`);
  }

  function renderMarkerCut() {
    const p = ui.prefs;
    setHtml('#crMkCut', `${row('Seconds before', '', `<input class="text-input cr-num" type="number" min="0" max="600" data-pref="cutBefore" value="${p.cutBefore}" aria-label="Seconds before" />`)}
      ${row('Seconds after', '', `<input class="text-input cr-num" type="number" min="0" max="600" data-pref="cutAfter" value="${p.cutAfter}" aria-label="Seconds after" />`)}
      ${row('Cutting', p.cutFast ? 'No re-encode: the start may be up to a second early' : 'Frame-exact, re-encoded', segmented('cutFast', [['0', 'Exact'], ['1', 'Fast']], p.cutFast ? '1' : '0'))}`);
  }

  function markerRecordings() {
    const d = ui.mk.data;
    const list = d ? d.recordings.slice() : [];
    ui.mk.extra.forEach((item) => { if (!list.some((r) => r.path === item.path)) list.unshift(item); });
    return list;
  }

  function renderMarkers() {
    const el = $('#crMkList');
    if (!el) return;
    const d = ui.mk.data;
    const pending = d ? d.pending : [];
    setHtml('#crMkPending', pending.length ? `<div class="card cr-pending"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('clock')}</div><div><h3>Waiting for a video</h3><p>Choose the recording these markers belong to</p></div></div></div>
      <div class="card-body"><div class="list">${pending.map((p) => `<div class="list-row"><span class="list-icon">${MK.icon('cr-flag')}</span>
        <span class="list-main"><strong>${esc(p.label || (p.kind === 'manual' ? 'Marker session' : 'Recording'))} · ${p.markers.length} marker${p.markers.length === 1 ? '' : 's'}</strong><span>Started ${esc(fmtDate(p.started))} · ${esc(p.markers.slice(0, 4).map((m) => fmtClock(m.t)).join(', '))}${p.markers.length > 4 ? '…' : ''}</span></span>
        <button class="btn btn-sm btn-primary" type="button" data-act="mkAttach" data-id="${esc(p.id)}">Choose video</button>
        <button class="icon-btn ghost" type="button" data-act="mkPendingDelete" data-id="${esc(p.id)}" title="Delete these markers">${MK.icon('trash')}</button></div>`).join('')}</div></div></div>` : '');
    if (!d) { setHtml(el, '<div class="cr-loading"><span class="spinner"></span>Loading…</div>'); return; }
    const list = markerRecordings();
    if (!list.length) {
      setHtml(el, `<div class="empty-state small"><div class="empty-art">${MK.icon('cr-flag')}</div><h4>No markers yet</h4><p>Bind <b>Add marker</b> to a macro key and press it while you record. The markers show up here with the recording.</p></div>`);
      return;
    }
    setHtml(el, list.map((r) => {
      const open = !!ui.mk.open[r.path];
      return `<div class="cr-rec ${open ? 'open' : ''}" data-path="${esc(r.path)}">
        <button type="button" class="cr-rec-head" data-act="mkToggle"><i data-icon="${open ? 'caret-down' : 'caret-right'}"></i>
          <span class="list-main"><strong class="cr-ellipsis">${esc(r.name)}</strong><span>${r.markers.length} marker${r.markers.length === 1 ? '' : 's'}${r.modified ? ' · ' + esc(fmtDate(r.modified)) : ''}</span></span></button>
        ${open ? `<div class="cr-rec-body">
          ${r.markers.map((m, i) => `<div class="cr-mk-row" data-i="${i}">
            <input class="text-input cr-time" data-mk="t" value="${fmtClock(m.t, true)}" aria-label="Time" />
            <input class="text-input cr-grow" data-mk="label" value="${esc(m.label)}" placeholder="Label" maxlength="120" aria-label="Label" />
            <button class="btn btn-sm" type="button" data-act="mkJump" title="Open in the clip editor at this moment"><i data-icon="play"></i>Jump to</button>
            <button class="btn btn-sm" type="button" data-act="mkCut" title="Export a clip around this marker"><i data-icon="scissors"></i>Cut ±</button>
            <button class="icon-btn ghost" type="button" data-act="mkDelete" title="Delete marker">${MK.icon('trash')}</button></div>`).join('')}
          <div class="cr-actions"><button class="btn btn-sm" type="button" data-act="mkAddRow"><i data-icon="plus"></i>Add marker</button>
            <span class="cr-spacer"></span>
            <button class="btn btn-sm" type="button" data-act="mkExport" data-format="chapters"><i data-icon="youtube-logo"></i>YouTube chapters</button>
            <button class="btn btn-sm" type="button" data-act="mkExport" data-format="csv">CSV</button>
            <button class="btn btn-sm" type="button" data-act="mkExport" data-format="edl">EDL</button>
            <button class="icon-btn ghost" type="button" data-act="reveal" data-path="${esc(r.path)}" title="Show in folder">${MK.icon('folder-open')}</button></div>
        </div>` : ''}</div>`;
    }).join(''));
  }

  function saveMarkers(rec) {
    rec.markers.sort((a, b) => a.t - b.t);
    send('markersSave', { path: rec.path, markers: rec.markers });
  }

  function renderExportText() {
    const t = ui.mk.text;
    if (!t) return;
    const title = t.format === 'chapters' ? 'YouTube chapters' : t.format === 'edl' ? 'EDL for editors' : 'CSV';
    setHtml('#crModal', `<div class="overlay" data-act="modalBackdrop"><div class="modal-card cr-modal" role="dialog" aria-modal="true">
      <div class="modal-head"><h3>${title}</h3><button class="icon-btn ghost" type="button" data-act="modalClose" title="Close">${MK.icon('x')}</button></div>
      <div class="modal-body">
        ${t.format === 'chapters' ? '<p class="hint">Paste these lines into the video description. YouTube needs the first chapter at 00:00, at least three chapters, and each at least 10 seconds long.</p>' : `<p class="hint">Saved as ${esc(t.name || '')} next to the video.</p>`}
        ${(t.warnings || []).map((w) => `<div class="notice warn cr-notice"><i data-icon="warning"></i><div>${esc(w)}</div></div>`).join('')}
        <textarea class="input mono cr-export-text" id="crExportText" rows="10" readonly>${esc(t.text)}</textarea></div>
      <div class="modal-foot"><span></span><div class="modal-foot-right"><button class="btn btn-primary" type="button" data-act="copyText"><i data-icon="copy"></i>Copy</button>
        <button class="btn" type="button" data-act="modalClose">Close</button></div></div></div></div>`);
  }

  /* ================= Events from the page ================= */

  function reselect(index) {
    const video = $('#crEdVideo');
    ui.ed.sel = index;
    ui.ed.seek = index >= 0 && ui.ed.segs[index] ? ui.ed.segs[index].start : null;
    const same = !!video && index >= 0 && ui.ed.segs[index] && video.dataset.path === ui.ed.segs[index].path;
    renderEditor();
    if (same) applySeek();
  }

  function onClick(e) {
    const tabButton = e.target.closest('.cr-tabs button');
    if (tabButton) { setTab(tabButton.dataset.tab); return; }
    const segButton = e.target.closest('[data-seg] button');
    if (segButton) { if (!segButton.disabled) onSegment(segButton.closest('[data-seg]').dataset.seg, segButton.dataset.v); return; }
    const target = e.target.closest('[data-act]');
    if (!target || target.disabled) return;
    const act = target.dataset.act;
    const d = target.dataset;
    switch (act) {
      case 'modalBackdrop': if (e.target === target) closeModal(); break;
      case 'modalClose': closeModal(); break;
      case 'openFolder': send('reveal', { path: ui.state ? ui.state.folder : '' }); break;
      case 'reveal': send('reveal', { path: d.path }); break;
      case 'play': send('play', { path: d.path }); break;
      case 'ffmpegInstall': send('ffmpegInstall'); break;
      case 'jobCancel': send('jobCancel', { id: d.id || '' }); break;
      case 'libraryPick': { const f = ui.libraryFor; closeModal(); if (f) useFile(f.purpose, d.path); break; }
      case 'libraryFile': { const f = ui.libraryFor; closeModal(); if (f) send('pick', { purpose: f.purpose, kind: f.videoOnly ? 'video' : 'media' }); break; }

      case 'capLibrary': openLibrary('captions', 'Choose a recording to caption', false); break;
      case 'capFile': send('pick', { purpose: 'captions', kind: 'media' }); break;
      case 'whisperInstall': case 'modelInstall': send('whisperInstall', { model: ui.prefs.model }); break;
      case 'whisperCancel': send('whisperCancel'); break;
      case 'modelDelete': send('modelDelete', { model: ui.prefs.model }); break;
      case 'transcribe': startTranscribe(); break;
      case 'capAdd': {
        const video = $('#crCapVideo');
        const t = video ? video.currentTime : 0;
        ui.cap.items.push({ start: t, end: t + 2, text: 'New caption' });
        ui.cap.items.sort((a, b) => a.start - b.start);
        ui.cap.active = -1;
        renderCapList(); renderCapExport(); syncCaption();
        break;
      }
      case 'capSeek': case 'capDelete': {
        const i = Number(target.closest('.cr-cap-row').dataset.i);
        if (act === 'capDelete') { ui.cap.items.splice(i, 1); ui.cap.active = -1; renderCapList(); renderCapExport(); syncCaption(); }
        else { const video = $('#crCapVideo'); if (video && ui.cap.items[i]) { video.currentTime = ui.cap.items[i].start + 0.01; video.play().catch(() => {}); } }
        break;
      }
      case 'capSave': if (ui.cap.media) send('captionsSave', { path: ui.cap.media.path, items: ui.cap.items, srt: d.format !== 'vtt', vtt: d.format !== 'srt' }); break;
      case 'burn': if (ui.cap.media) send('burn', { path: ui.cap.media.path, items: ui.cap.items, style: ui.prefs.style, quality: ui.prefs.burnQuality }); break;

      case 'edLibrary': openLibrary('editor', 'Add a recording to the timeline', true); break;
      case 'edFile': send('pick', { purpose: 'editor', kind: 'video' }); break;
      case 'edSelect': {
        if (e.target.closest('button')) break;
        const i = Number(target.dataset.i);
        if (i !== ui.ed.sel) { ui.ed.playAll = false; reselect(i); }
        break;
      }
      case 'edMove': {
        const i = Number(target.closest('.cr-clip').dataset.i);
        const to = i + Number(d.dir);
        if (to < 0 || to >= ui.ed.segs.length) break;
        const [moved] = ui.ed.segs.splice(i, 1);
        ui.ed.segs.splice(to, 0, moved);
        ui.ed.sel = ui.ed.sel === i ? to : ui.ed.sel === to ? i : ui.ed.sel;
        renderEdClips(); renderEdExport();
        break;
      }
      case 'edPlay': case 'edPlayAll': {
        let video = $('#crEdVideo');
        const seg = edSeg();
        if (!video || !seg) break;
        if (act === 'edPlayAll') {
          ui.ed.playAll = true;
          if (ui.ed.sel !== 0) reselect(0); else video.currentTime = seg.start;
          video = $('#crEdVideo');
          video.play().catch(() => {});
        } else if (video.paused) {
          ui.ed.playAll = false;
          if (video.currentTime < seg.start - 0.05 || video.currentTime >= seg.end - 0.05) video.currentTime = seg.start;
          video.play().catch(() => {});
        } else video.pause();
        break;
      }
      case 'edSetIn': case 'edSetOut': case 'edSplit': {
        const video = $('#crEdVideo');
        const seg = edSeg();
        if (!video || !seg) break;
        const t = video.currentTime;
        if (act === 'edSetIn') { if (t < seg.end - 0.1) seg.start = t; }
        else if (act === 'edSetOut') { if (t > seg.start + 0.1) seg.end = t; }
        else if (t > seg.start + 0.1 && t < seg.end - 0.1) {
          ui.ed.segs.splice(ui.ed.sel, 1, { path: seg.path, start: seg.start, end: t }, { path: seg.path, start: t, end: seg.end });
          ui.ed.sel++;
        } else { MK.toast('Move the playhead inside the clip to split it.', 'info'); break; }
        renderEdStrip(); renderEdClips(); renderEdExport();
        break;
      }
      case 'edDelete': {
        if (!edSeg()) break;
        ui.ed.segs.splice(ui.ed.sel, 1);
        reselect(Math.min(ui.ed.sel, ui.ed.segs.length - 1));
        renderEdExport();
        break;
      }
      case 'edExport': editorExport(); break;

      case 'thAdd': thAdd(d.kind); break;
      case 'thImage': th().fill = null; send('pick', { purpose: 'thumbImg', kind: 'image' }); break;
      case 'thBgImage': send('pick', { purpose: 'thumbBg', kind: 'image' }); break;
      case 'thBgClip': openLibrary('thumb', 'Choose a clip to take a frame from', true); break;
      case 'thBgClear': th().doc.bg.asset = null; thCommit(); renderThumbBg(); break;
      case 'thGrab': { const v = $('#crThVideo'); const c = th().clip; if (v && c) { v.pause(); send('frame', { path: c.path, time: v.currentTime, purpose: 'thumbBg' }); } break; }
      case 'thClipClose': th().clip = null; renderThumbClip(); break;
      case 'thUndo': thStep(-1); break;
      case 'thRedo': thStep(1); break;
      case 'thExport': thExport(d.format); break;
      case 'thSelect': if (!e.target.closest('button')) { th().sel = d.id; renderThumbLayers(); renderThumbProps(); thDraw(); } break;
      case 'thDelete': thRemove(d.id); break;
      case 'thHide': { const l = th().doc.layers.find((x) => x.id === d.id); if (l) { l.hidden = !l.hidden; thCommit(); renderThumbLayers(); } break; }
      case 'thOrder': {
        const layers = th().doc.layers;
        const i = layers.findIndex((x) => x.id === d.id);
        const to = i + Number(d.dir);
        if (i < 0 || to < 0 || to >= layers.length) break;
        const [moved] = layers.splice(i, 1);
        layers.splice(to, 0, moved);
        thCommit(); renderThumbLayers();
        break;
      }
      case 'thCentre': { const l = thLayer(); if (l) { l.x = Math.round(th().doc.w / 2); l.y = Math.round(th().doc.h / 2); thCommit(); renderThumbProps(); } break; }
      case 'thDuplicate': {
        const l = thLayer();
        if (!l) break;
        const copy = Object.assign(JSON.parse(JSON.stringify(l)), { id: newId(), x: l.x + 30, y: l.y + 30 });
        th().doc.layers.push(copy);
        th().sel = copy.id;
        thCommit(); renderThumbSide();
        break;
      }
      case 'thFillPlaceholder': th().fill = th().sel; send('pick', { purpose: 'thumbImg', kind: 'image' }); break;
      case 'thSave': {
        const name = (th().name || '').trim();
        if (!name) { MK.toast('Give the project a name first.', 'info'); const input = $('[data-th="name"]'); if (input) input.focus(); break; }
        send('projectSave', { name, json: JSON.stringify({ version: 1, doc: th().doc, assets: thUsedAssets() }) });
        break;
      }
      case 'thNew': { const doc = th().doc; th().doc = newDoc(doc.w, doc.h); th().name = ''; th().sel = null; thCommit(true); renderThumbSide(); break; }
      case 'thOpen': if (!e.target.closest('button')) send('projectLoad', { name: d.name }); break;
      case 'thProjectDelete': send('projectDelete', { name: d.name }); break;

      case 'mkMark': { const input = $('#crMkLabel'); send('mark', { label: input ? input.value : '' }); if (input) input.value = ''; break; }
      case 'mkSessionStart': send('sessionStart', { label: '' }); break;
      case 'mkSessionStop': send('sessionStop'); break;
      case 'mkBind': MK.bindKey({ type: 'creator.marker', target: '', label: 'Add recording marker', name: 'Marker' }); break;
      case 'mkAddRecording': openLibrary('markAdd', 'Choose a recording', true); break;
      case 'mkAttach': openLibrary('attach:' + d.id, 'Choose the video for these markers', true); break;
      case 'mkPendingDelete': send('pendingDelete', { id: d.id }); break;
      case 'mkToggle': { const path = target.closest('.cr-rec').dataset.path; ui.mk.open[path] = !ui.mk.open[path]; renderMarkers(); break; }
      case 'mkJump': case 'mkCut': case 'mkDelete': case 'mkAddRow': case 'mkExport': {
        const path = target.closest('.cr-rec').dataset.path;
        const rec = markerRecordings().find((r) => r.path === path);
        if (!rec) break;
        const rowEl = target.closest('.cr-mk-row');
        const m = rowEl ? rec.markers[Number(rowEl.dataset.i)] : null;
        if (act === 'mkJump' && m) openInEditor(path, m.t, null);
        else if (act === 'mkCut' && m) send('markerCut', { path, t: m.t, label: m.label, before: Number(ui.prefs.cutBefore) || 0, after: Number(ui.prefs.cutAfter) || 0, fast: !!ui.prefs.cutFast });
        else if (act === 'mkDelete' && m) { rec.markers.splice(Number(rowEl.dataset.i), 1); saveMarkers(rec); renderMarkers(); }
        else if (act === 'mkAddRow') { rec.markers.push({ t: rec.markers.length ? rec.markers[rec.markers.length - 1].t + 10 : 0, label: '' }); saveMarkers(rec); renderMarkers(); }
        else if (act === 'mkExport') send('markersExport', { path, format: d.format, markers: rec.markers });
        break;
      }
      case 'copyText': {
        const area = $('#crExportText');
        if (!area) break;
        const done = () => MK.toast('Copied.', 'success');
        const fallback = () => { area.select(); document.execCommand('copy'); done(); };
        if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(area.value).then(done, fallback);
        else fallback();
        break;
      }
    }
  }

  function startTranscribe() {
    const m = ui.cap.media;
    if (!m) return;
    send('transcribe', { path: m.path, model: ui.prefs.model, language: ui.prefs.language, translate: !!ui.prefs.translate, maxLen: Number(ui.prefs.maxLen) || 0 });
  }

  function onSegment(key, value) {
    const p = ui.prefs;
    switch (key) {
      case 'stylePreset': p.style = Object.assign({}, STYLE_PRESETS[value] || STYLE_PRESETS.clean); renderCapExport(); break;
      case 'stylePosition': p.style.position = value; renderCapExport(); break;
      case 'styleColor': p.style.color = value; renderCapExport(); break;
      case 'expPreset': p.exp.preset = value; if (value !== 'original') p.exp.fast = false; renderEdExport(); renderEdCrop(); break;
      case 'expMode': p.exp.mode = value; renderEdExport(); renderEdCrop(); break;
      case 'expFast': p.exp.fast = value === '1'; renderEdExport(); break;
      case 'cutFast': p.cutFast = value === '1'; renderMarkerCut(); break;
      case 'thSize': thResize(value); renderThumbSide(); return;
      case 'thBgMode': th().doc.bg.mode = value; thCommit(); renderThumbBg(); return;
      case 'propAlign': { const l = thLayer(); if (l) { l.align = value; thCommit(); renderThumbProps(); } return; }
      default: return;
    }
    savePrefs();
  }

  function onInput(e) {
    const t = e.target;
    if (t.dataset.range) {
      MK.setRangeFill(t);
      const v = Number(t.value);
      const label = t.parentElement.querySelector('.range-value');
      const p = ui.prefs;
      switch (t.dataset.range) {
        case 'styleSize': p.style.size = v; label.textContent = v + '%'; applyOverlayStyle(); savePrefs(); break;
        case 'styleOutline': p.style.outline = v; label.textContent = String(v); applyOverlayStyle(); savePrefs(); break;
        case 'expVolume': p.exp.volume = v; label.textContent = v + '%'; savePrefs(); break;
        case 'propRot': { const l = thLayer(); if (l) { l.rot = v; label.textContent = v + '°'; thDraw(); } break; }
        case 'propOpacity': { const l = thLayer(); if (l) { l.opacity = v / 100; label.textContent = v + '%'; thDraw(); } break; }
      }
      return;
    }
    if (t.dataset.cap === 'text') {
      const i = Number(t.closest('.cr-cap-row').dataset.i);
      if (ui.cap.items[i]) {
        ui.cap.items[i].text = t.value;
        const overlay = $('#crCapOverlay');
        if (i === ui.cap.active && overlay) overlay.textContent = t.value;
      }
      return;
    }
    if (t.dataset.prop) {
      const l = thLayer();
      if (!l) return;
      const key = t.dataset.prop;
      l[key] = t.type === 'number' ? (Number(t.value) || 0) : t.value;
      thDraw();
      if (key === 'text') renderThumbLayers();
      return;
    }
    if (t.dataset.th === 'bgColor') { th().doc.bg.color = t.value; thDraw(); return; }
    if (t.dataset.th === 'name') th().name = t.value;
  }

  function onChange(e) {
    const t = e.target;
    const p = ui.prefs;
    if (t.dataset.range) {
      if (t.dataset.range === 'expVolume') renderEdExport();
      if (t.dataset.range.startsWith('prop')) thCommit();
      return;
    }
    if (t.dataset.pref) {
      const key = t.dataset.pref;
      p[key] = t.type === 'number' ? clamp(Number(t.value) || 0, 0, 600) : key === 'maxLen' ? Number(t.value) : t.value;
      savePrefs();
      if (key === 'model' || key === 'language' || key === 'maxLen') renderCapSetup();
      return;
    }
    if (t.dataset.switch) {
      const on = t.checked;
      switch (t.dataset.switch) {
        case 'translate': p.translate = on; break;
        case 'styleBold': p.style.bold = on; applyOverlayStyle(); break;
        case 'styleUpper': p.style.uppercase = on; applyOverlayStyle(); break;
        case 'expMute': p.exp.mute = on; renderEdExport(); break;
        case 'expNormalize': p.exp.normalize = on; renderEdExport(); break;
        case 'markNotify': p.markNotify = on; break;
        case 'propBold': { const l = thLayer(); if (l) { l.bold = on; thCommit(); } return; }
        case 'propShadow': { const l = thLayer(); if (l) { l.shadow = on; thCommit(); } return; }
        default: return;
      }
      savePrefs();
      return;
    }
    if (t.dataset.exp) {
      p.exp[t.dataset.exp] = Number(t.value) || 0;
      savePrefs();
      renderEdExport();
      return;
    }
    if (t.dataset.cap === 'start' || t.dataset.cap === 'end') {
      const i = Number(t.closest('.cr-cap-row').dataset.i);
      const item = ui.cap.items[i];
      const v = parseClock(t.value);
      if (item && !isNaN(v)) {
        item[t.dataset.cap] = Math.max(0, v);
        if (item.end <= item.start) item.end = item.start + 0.5;
      }
      if (item) { ui.cap.items.sort((a, b) => a.start - b.start); ui.cap.active = -1; renderCapList(); syncCaption(); }
      return;
    }
    if (t.dataset.mk) {
      const recEl = t.closest('.cr-rec');
      const rec = markerRecordings().find((r) => r.path === recEl.dataset.path);
      const m = rec && rec.markers[Number(t.closest('.cr-mk-row').dataset.i)];
      if (!m) return;
      if (t.dataset.mk === 't') { const v = parseClock(t.value); if (!isNaN(v)) m.t = Math.max(0, v); }
      else m.label = t.value;
      saveMarkers(rec);
      if (t.dataset.mk === 't') renderMarkers();
      return;
    }
    if (t.dataset.prop) { thCommit(); if (t.dataset.prop !== 'text') renderThumbProps(); return; }
    if (t.dataset.th === 'bgColor') { thCommit(); return; }
    if (t.dataset.th === 'template') { if (t.value) thApplyTemplate(t.value); t.value = ''; }
  }

  /* ================= Messages from the host ================= */

  MK.on('creator.state', (s) => {
    ui.state = s;
    const first = !ui.prefsLoaded;
    if (first) {
      ui.prefsLoaded = true;
      const saved = s.prefs || {};
      ui.prefs = Object.assign({}, ui.prefs, saved, {
        style: Object.assign({}, DEFAULTS.style, saved.style || {}),
        exp: Object.assign({}, DEFAULTS.exp, saved.exp || {})
      });
    }
    if (!root) return;
    renderShell();
    renderCapSetup();
    renderMarkerSession();
    if (first) { renderCapExport(); renderEdExport(); renderMarkerCut(); }
  });

  MK.on('creator.jobs', (j) => {
    const before = JSON.stringify([ui.jobs.current && ui.jobs.current.kind, (ui.jobs.queued || []).length]);
    ui.jobs = j || { current: null, queued: [] };
    if (!root) return;
    renderJobs();
    if (before !== JSON.stringify([ui.jobs.current && ui.jobs.current.kind, (ui.jobs.queued || []).length])) renderCapSetup();
  });

  MK.on('creator.jobDone', (p) => {
    if (p.kind === 'captions') {
      if (p.ok && p.data) {
        if (ui.cap.media && ui.cap.media.path === p.data.path) {
          ui.cap.items = p.data.items || [];
          ui.cap.info = p.data;
          ui.cap.active = -1;
          if (root) { renderCapList(); renderCapExport(); syncCaption(); }
        }
        MK.toast(`${(p.data.items || []).length} captions in ${p.data.seconds} s (${p.data.speed}× real time).`, 'success');
      } else if (!p.cancelled) MK.toast(p.error || 'Transcription failed.', 'error');
      else MK.toast('Cancelled.', 'info');
      if (root) renderCapSetup();
      return;
    }
    if (p.ok) {
      MK.toast(`${p.name} is ready (${MK.formatBytes(p.size)}).`, 'success');
      if (p.tag === 'editor') { ui.ed.last = p; if (root) renderEdExport(); }
    } else if (!p.cancelled) MK.toast(p.error || 'The job failed.', 'error');
    else MK.toast('Cancelled.', 'info');
  });

  MK.on('creator.opening', (p) => {
    if (!root) return;
    if (p.purpose === 'captions' && ui.cap.opening) { ui.cap.opening.progress = p.progress; renderCapPlayer(); }
    else if (p.purpose === 'editor' && ui.ed.opening) { ui.ed.opening.progress = p.progress; renderEditor(); }
    else if (p.purpose === 'thumb' && th().clip && th().clip.opening) { th().clip.opening.progress = p.progress; renderThumbClip(); }
  });

  MK.on('creator.media', (m) => {
    if (m.purpose === 'captions') {
      ui.cap.opening = null;
      if (m.error) { ui.cap.media = null; ui.cap.error = m.error; MK.toast(m.error, 'error'); }
      else {
        ui.cap.media = m;
        ui.cap.items = m.captions || [];
        ui.cap.active = -1;
        ui.cap.info = null;
      }
      if (!root) return;
      renderCapPlayer(); renderCapSetup(); renderCapList(); renderCapExport();
      if (!m.error && ui.cap.auto) {
        ui.cap.auto = false;
        const w = whisper();
        const model = w.models.find((x) => x.id === ui.prefs.model);
        if (w.state === 'ready' && model && model.installed && m.hasAudio) startTranscribe();
        else MK.toast('Install whisper.cpp and a model here, then press Transcribe.', 'info');
      }
    } else if (m.purpose === 'editor') {
      ui.ed.opening = null;
      if (m.error || !m.hasVideo) { MK.toast(m.error || 'The clip editor needs a video file.', 'error'); if (root) renderEditor(); return; }
      ui.ed.sources[m.path] = m;
      ui.ed.segs.push({ path: m.path, start: 0, end: m.duration });
      ui.ed.sel = ui.ed.segs.length - 1;
      if (root) { renderEditor(); renderEdExport(); }
    } else if (m.purpose === 'thumb') {
      if (m.error || !m.hasVideo) { th().clip = null; MK.toast(m.error || 'Choose a video file.', 'error'); }
      else th().clip = m;
      if (root) renderThumbClip();
    }
  });

  MK.on('creator.picked', (p) => useFile(p.purpose, p.path));
  MK.on('creator.library', (lib) => { ui.library = lib; if (root) renderLibrary(); });

  MK.on('creator.image', (p) => {
    if (p.error || !p.dataUrl) return;
    thAddAsset(p.dataUrl, (id, w, h) => {
      const doc = th().doc;
      if (p.purpose === 'thumbBg') {
        doc.bg.asset = id;
        thCommit();
        renderThumbBg();
        return;
      }
      const hole = th().fill ? doc.layers.find((l) => l.id === th().fill && l.type === 'placeholder') : null;
      th().fill = null;
      if (hole) {
        // The image takes the placeholder's place, covering its box.
        const k = Math.max(hole.w / w, hole.h / h);
        const layer = { id: newId(), type: 'image', asset: id, x: hole.x, y: hole.y, w: Math.round(w * k), h: Math.round(h * k), rot: hole.rot || 0, opacity: 1 };
        doc.layers.splice(doc.layers.indexOf(hole), 1, layer);
        th().sel = layer.id;
        thCommit();
        renderThumbSide();
        return;
      }
      const k = Math.min(1, doc.w * 0.5 / w, doc.h * 0.6 / h);
      thAdd('image', { asset: id, w: Math.round(w * k), h: Math.round(h * k) });
    });
  });

  MK.on('creator.fonts', (p) => { if (p.names && p.names.length) { th().fonts = p.names; if (root) renderThumbProps(); } });
  MK.on('creator.projects', (p) => { th().projects = p.items || []; if (root && !($('#crThProject').contains(document.activeElement) && document.activeElement.tagName === 'INPUT')) renderThumbProject(); });
  MK.on('creator.project', (p) => thLoadProject(p.name, p.json));
  MK.on('creator.projectSaved', (p) => { th().name = p.name; });
  MK.on('creator.thumbSaved', (p) => { th().lastExport = p; });

  MK.on('creator.markers', (d) => {
    ui.mk.data = d;
    ui.mk.extra = ui.mk.extra.filter((item) => !d.recordings.some((r) => r.path === item.path));
    if (!root) return;
    const typing = $('#crMkList').contains(document.activeElement) && document.activeElement.tagName === 'INPUT';
    if (!typing) renderMarkers();
  });
  MK.on('creator.marked', () => { if (root && ui.tab === 'markers') send('markers'); });
  MK.on('creator.exportText', (t) => { ui.mk.text = t; if (root) renderExportText(); });

  let lastCommand = 0;
  MK.on('creator.command', (c) => {
    if (!c || !c.path || c.at === lastCommand || Date.now() - c.at > 120000) return;
    lastCommand = c.at;
    const run = () => {
      if (c.command === 'captions') { setTab('captions'); openCaptions(c.path, true); }
      else if (c.command === 'shorts') openInEditor(c.path, 0, 'shorts');
    };
    // The message can arrive while this script is still loading, before the view is mounted.
    if (root) run(); else setTimeout(() => MK.openView('creator').then(run, () => {}), 0);
  });

  /* ================= Registration ================= */

  MK.registerView({
    id: 'creator', title: 'Creator', subtitle: 'Auto captions, clip editor, thumbnails and recording markers', icon: 'scissors', order: 37,
    mount,
    onShow() { ui.visible = true; send('get'); if (ui.tab === 'markers') send('markers'); if (ui.tab === 'thumb') thumbShown(); },
    onHide() { ui.visible = false; ['#crCapVideo', '#crEdVideo', '#crThVideo'].forEach(pauseVideo); }
  });

  MK.registerActions([
    { type: 'creator.marker', target: '', label: 'Add recording marker', icon: 'cr-flag', group: 'Creator' },
    { type: 'creator.captions', target: 'last', label: 'Caption the newest recording', icon: 'cr-captions', group: 'Creator' },
    { type: 'creator.shorts', target: 'last', label: 'Newest recording to 9:16 Shorts', icon: 'device-mobile', group: 'Creator' }
  ]);

  const openTab = (tab) => () => MK.openView('creator').then(() => setTab(tab), () => {});
  if (MK.registerSearch) {
    MK.registerSearch([
      { id: 'creator.captions', title: 'Auto captions', subtitle: 'Creator', keywords: 'subtitles srt vtt whisper transcribe speech to text burn in', icon: 'cr-captions', section: 'Creator', run: openTab('captions') },
      { id: 'creator.editor', title: 'Clip editor', subtitle: 'Creator', keywords: 'trim cut split join video shorts tiktok reels 9:16 export', icon: 'scissors', section: 'Creator', run: openTab('editor') },
      { id: 'creator.thumbnail', title: 'Thumbnail maker', subtitle: 'Creator', keywords: 'youtube thumbnail image canvas text template', icon: 'image', section: 'Creator', run: openTab('thumb') },
      { id: 'creator.markers', title: 'Recording markers', subtitle: 'Creator', keywords: 'chapters youtube timestamps edl csv stream marker', icon: 'cr-flag', section: 'Creator', run: openTab('markers') },
      { id: 'creator.mark', title: 'Add a recording marker now', subtitle: 'Creator', keywords: 'mark moment timestamp chapter', icon: 'cr-flag', section: 'Creator', command: true,
        run: () => MK.runAction({ type: 'creator.marker', target: '', label: 'Marker' }) },
      { id: 'creator.captionLast', title: 'Caption the newest recording', subtitle: 'Creator', keywords: 'subtitles whisper last recording', icon: 'cr-captions', section: 'Creator', command: true,
        run: () => MK.runAction({ type: 'creator.captions', target: 'last', label: 'Captions' }) },
      { id: 'creator.shortsLast', title: 'Turn the newest recording into a Short', subtitle: 'Creator', keywords: '9:16 vertical tiktok reels shorts last recording', icon: 'device-mobile', section: 'Creator', command: true,
        run: () => MK.runAction({ type: 'creator.shorts', target: 'last', label: 'Shorts' }) }
    ]);
  }
})();
