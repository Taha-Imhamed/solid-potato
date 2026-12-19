/* ShareX space: screenshots, screen recording and tools (ShareX/ShareX, GPL-3.0, run as a separate program). Host module: Modules/ShareX/ */
(() => {
  'use strict';
  const MK = window.MK;
  /* ---------- Apps kit: shared by the LocalSend, Syncthing, Flow Launcher, ShareX and RustDesk tabs.
     The same block is in each of their files; the first one loaded defines window.MKAppsKit and the others reuse it.
     Host side: Modules/AppsCommon (ManagedApp, ManagedAppModule). ---------- */
  const Kit = window.MKAppsKit || (window.MKAppsKit = (() => {
    const MKr = window.MK;
    const esc = (s) => MKr.escapeHtml(String(s ?? ''));
    const pct = (v) => Math.max(0, Math.min(100, Math.round((Number(v) || 0) * 100)));
    const BUSY = ['downloading', 'verifying', 'installing'];

    const css = `
.apx-root .card + .card { margin-top: 0; }
.apx-hero { display: flex; align-items: center; justify-content: space-between; gap: var(--space-5); flex-wrap: wrap; padding: var(--space-6);
  background: radial-gradient(120% 140% at 0% 0%, var(--primary-soft) 0%, transparent 55%), var(--surface-1); box-shadow: var(--shadow-xs); }
.apx-hero-main { display: flex; align-items: center; gap: var(--space-4); min-width: 0; flex: 1 1 380px; }
.apx-logo { width: 56px; height: 56px; flex: none; display: grid; place-items: center; border-radius: var(--radius-xl);
  color: var(--primary-contrast); background: var(--primary); box-shadow: var(--shadow-sm); }
.apx-logo .ic, .apx-logo svg { width: 28px; height: 28px; }
.apx-hero-text { min-width: 0; }
.apx-hero-text h2 { margin: 0; font: 650 var(--text-xl)/1.2 var(--font-display); letter-spacing: -0.2px; }
.apx-hero-text p { margin: 4px 0 0; color: var(--muted); font-size: var(--text-base); line-height: 1.5; }
.apx-badges { display: flex; flex-wrap: wrap; gap: 6px; margin-top: 10px; }
.apx-actions-row { display: flex; flex-wrap: wrap; gap: var(--space-2); }
.apx-two { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-4); align-items: start; }
.apx-two > .card { height: 100%; }
@media (max-width: 980px) { .apx-two { grid-template-columns: 1fr; } }
.apx-versions { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: var(--space-3); }
.apx-versions .stat-tile { box-shadow: none; background: var(--surface-0); }
.apx-job { margin-top: var(--space-4); display: flex; flex-direction: column; gap: 8px; }
.apx-progress { margin-top: 0; height: 6px; }
.apx-kvs { display: flex; flex-direction: column; margin-top: var(--space-4); border: 1px solid var(--border-soft); border-radius: var(--radius); overflow: hidden; }
.apx-kv { display: flex; gap: var(--space-4); align-items: baseline; padding: 9px 12px; border-bottom: 1px solid var(--border-soft); font-size: var(--text-sm); min-width: 0; }
.apx-kv:last-child { border-bottom: 0; }
.apx-kv > span { flex: 0 0 130px; color: var(--dim); }
.apx-kv > b { flex: 1; min-width: 0; font-weight: 550; color: var(--text); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; user-select: text; }
.card-body > .apx-kvs:first-child { margin-top: 0; }
.apx-bar { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap; margin-top: var(--space-4); }
.apx-check { display: inline-flex; align-items: center; gap: 10px; font-size: var(--text-sm); color: var(--muted); cursor: pointer; }
.apx-check input[type="checkbox"]:not(.switch input) { accent-color: var(--primary); width: 15px; height: 15px; margin: 0; }
.apx-uninstall { display: flex; align-items: center; justify-content: space-between; gap: var(--space-3); flex-wrap: wrap;
  margin-top: var(--space-4); padding-top: var(--space-4); border-top: 1px solid var(--border-soft); }
.apx-note { display: flex; gap: 10px; align-items: flex-start; padding: 10px 12px; margin-bottom: var(--space-3); border: 1px solid var(--border);
  border-radius: var(--radius); background: var(--surface-0); color: var(--muted); font-size: var(--text-sm); line-height: 1.5; }
.apx-note .ic, .apx-note svg { width: 15px; height: 15px; margin-top: 2px; flex: none; color: var(--primary-text); }
.apx-note.warn { border-color: color-mix(in srgb, var(--warning) 40%, transparent); background: var(--warning-soft); color: var(--text); }
.apx-note.warn .ic, .apx-note.warn svg { color: var(--warning-text); }
.card-body > .apx-note:last-child { margin-bottom: 0; }
.apx-link { display: inline-flex; align-items: center; gap: 5px; padding: 0; border: 0; background: transparent; color: var(--primary-text);
  font-size: var(--text-sm); font-weight: 550; cursor: pointer; }
.apx-link:hover { text-decoration: underline; }
.apx-link .ic, .apx-link svg { width: 14px; height: 14px; }
.apx-tiles { display: grid; grid-template-columns: repeat(auto-fill, minmax(190px, 1fr)); gap: var(--space-3); }
.apx-tile { display: flex; align-items: center; gap: var(--space-3); padding: 12px 14px; border: 1px solid var(--border); border-radius: var(--radius-lg);
  background: var(--surface-1); box-shadow: var(--shadow-xs); text-align: left; color: var(--text); min-width: 0; cursor: pointer;
  transition: border-color .15s var(--ease), box-shadow .15s var(--ease); position: relative; }
.apx-tile:hover:not(:disabled) { border-color: var(--primary-line); box-shadow: var(--shadow-sm); }
.apx-tile:disabled { opacity: .55; cursor: default; }
.apx-tile-icon { width: 34px; height: 34px; flex: none; display: grid; place-items: center; border-radius: var(--radius); color: var(--primary-text); background: var(--primary-soft); }
.apx-tile-icon .ic, .apx-tile-icon svg { width: 18px; height: 18px; }
.apx-tile-text { min-width: 0; display: flex; flex-direction: column; }
.apx-tile-text strong { font-size: var(--text-base); font-weight: 600; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.apx-tile-text span { font-size: var(--text-xs); color: var(--dim); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; margin-top: 2px; }
.apx-tile-key { position: absolute; top: 8px; right: 8px; width: 24px; height: 24px; display: grid; place-items: center; border: 0; border-radius: var(--radius-sm);
  background: transparent; color: var(--dim); opacity: 0; cursor: pointer; }
.apx-tile:hover .apx-tile-key, .apx-tile-key:focus-visible { opacity: 1; }
.apx-tile-key:hover { color: var(--text); background: var(--surface-2); }
.apx-tile-key .ic, .apx-tile-key svg { width: 13px; height: 13px; }
.apx-row { display: flex; align-items: center; gap: var(--space-3); padding: 10px 16px; border-bottom: 1px solid var(--border-soft); min-width: 0; }
.apx-row:last-child { border-bottom: 0; }
.apx-row .list-main { flex: 1; min-width: 0; }
.apx-row .list-main strong, .apx-row .list-main span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; display: block; }
.apx-list { display: flex; flex-direction: column; max-height: 380px; overflow: auto; }
.apx-list .list-empty { padding: 22px 20px; }
.apx-inline { display: flex; gap: var(--space-2); align-items: center; flex-wrap: wrap; }
.apx-inline .input, .apx-inline .text-input { flex: 1 1 200px; min-width: 0; }
.apx-mono { font-family: var(--font-mono); letter-spacing: .3px; }
`;

    function ensureCss() {
      if (document.getElementById('mk-appskit-css')) return;
      const style = document.createElement('style');
      style.id = 'mk-appskit-css';
      style.textContent = css;
      document.head.appendChild(style);
    }

    function create(def) {
      ensureCss();
      const send = (type, payload) => MKr.send(def.id + '.' + type, payload || {});
      const shortSha = (s) => (s ? s.slice(0, 16) + '…' : '');

      function heroBadges(s, extra = '') {
        if (!s) return '<span class="badge">Loading…</span>';
        const a = s.app;
        let b = '';
        if (a.installed) b += `<span class="badge ok">${MKr.icon('circle-check')}Installed ${esc(a.version)}</span>`;
        else if (s.system && s.system.found) b += `<span class="badge accent">Using your own install ${esc(s.system.version)}</span>`;
        else b += '<span class="badge">Not installed</span>';
        if (s.running) b += '<span class="badge ok"><span class="dot"></span>Running</span>';
        if (a.updateAvailable) b += `<span class="badge warn">Update ${esc(a.latest.version)}</span>`;
        return b + extra;
      }

      function hero(el, s, { tagline, actions, extraBadges = '' }) {
        if (!el) return;
        const a = s && s.app;
        const busy = a && BUSY.includes(a.job.state);
        const installBtns = `<button class="btn btn-primary" type="button" data-ak="install" ${busy || !s ? 'disabled' : ''}>${MKr.icon('download')}${busy ? 'Installing…' : 'Install ' + esc(def.name)}</button>
          <button class="btn" type="button" data-ak="url" data-arg="${esc(def.repo)}">${MKr.icon('github')}View on GitHub</button>`;
        el.innerHTML = `
          <div class="apx-hero-main">
            <div class="apx-logo">${MKr.icon(def.logo)}</div>
            <div class="apx-hero-text">
              <h2>${esc(def.name)}</h2>
              <p>${esc(tagline || def.tagline)}</p>
              <div class="apx-badges">${heroBadges(s, extraBadges)}</div>
            </div>
          </div>
          <div class="apx-actions-row">${s && actions ? actions : installBtns}</div>`;
      }

      function install(el, s, { blurb, keepLabel }) {
        if (!el) return;
        if (!s) { el.innerHTML = ''; return; }
        const a = s.app;
        const busy = BUSY.includes(a.job.state);
        const latest = a.latest;
        let primary;
        if (!a.installed) primary = `<button class="btn btn-primary btn-sm" type="button" data-ak="install" ${busy ? 'disabled' : ''}>${MKr.icon('download')}Install ${latest ? esc(latest.version) : ''}</button>`;
        else if (a.updateAvailable) primary = `<button class="btn btn-primary btn-sm" type="button" data-ak="install" ${busy ? 'disabled' : ''}>${MKr.icon('download')}Update to ${esc(latest.version)}</button>`;
        else primary = `<button class="btn btn-sm" type="button" data-ak="install" ${busy ? 'disabled' : ''}>${MKr.icon('refresh-cw')}Reinstall</button>`;
        const st = a.job.state;
        const job = busy || st === 'done' || st === 'error'
          ? `<div class="apx-job">
               ${busy ? `<div class="meter apx-progress"><span style="width:${pct(a.job.progress)}%"></span></div>` : ''}
               <div class="status-line ${st === 'done' ? 'ok' : st === 'error' ? 'err' : ''}">${MKr.icon(st === 'done' ? 'circle-check' : st === 'error' ? 'circle-alert' : 'download')}
                 <span>${esc(a.job.message)}${st === 'downloading' ? ` · ${pct(a.job.progress)}%` : ''}</span></div>
             </div>` : '';
        const verified = a.installed && a.verified.sha256
          ? `<div class="apx-kv"><span>Verified</span><b class="mono" title="${esc(a.verified.sha256)}">SHA-256 ${esc(shortSha(a.verified.sha256))} · ${esc(a.verified.tag)}</b></div>
             <div class="apx-kv"><span>Signature</span><b title="${esc(a.verified.signature)}">${esc(a.verified.signature)}</b></div>` : '';
        el.innerHTML = `
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="package"></i></span>
              <div><h3>Install and updates</h3><p>${esc(blurb)}</p></div>
            </div>
            <div class="card-actions row">${busy ? `<button class="btn btn-sm" type="button" data-ak="cancel">${MKr.icon('x')}Cancel</button>` : ''}${primary}</div>
          </div>
          <div class="card-body">
            <div class="apx-versions">
              <div class="stat-tile"><div class="stat-label">${MKr.icon('monitor')}Installed</div>
                <div class="stat-value">${a.installed ? esc(a.version || '?') : '—'}</div>
                <div class="stat-sub">${a.installed ? 'Official build, managed by MultiKey' : s.system && s.system.found ? `Your own install: ${esc(s.system.version)}` : 'Not installed'}</div></div>
              <div class="stat-tile"><div class="stat-label">${MKr.icon('github')}Latest release</div>
                <div class="stat-value">${latest ? esc(latest.version) : a.checking ? '<span class="spinner"></span>' : '—'}</div>
                <div class="stat-sub">${latest ? `${latest.prerelease ? 'Pre-release · ' : ''}${latest.published ? new Date(latest.published).toLocaleDateString() : ''} · ${MKr.formatBytes(latest.size)}` : esc(a.checkError || 'Not checked yet')}</div></div>
            </div>
            ${job}
            <div class="apx-kvs">
              ${verified}
              <div class="apx-kv"><span>Location</span><b class="mono" title="${esc(a.installDir)}">${esc(a.installDir)}</b></div>
              ${s.testInstance ? '<div class="apx-kv"><span>Test copy</span><b>Installs into the test data folder only</b></div>' : ''}
            </div>
            <div class="apx-bar">
              <label class="apx-check"><label class="switch"><input type="checkbox" data-ak-change="beta" ${a.beta ? 'checked' : ''}><span class="slider"></span></label><span>Include pre-releases</span></label>
              <div class="row">
                <button class="btn btn-sm" type="button" data-ak="check" ${a.checking ? 'disabled' : ''}>${MKr.icon('refresh-cw')}${a.checking ? 'Checking…' : 'Check now'}</button>
                ${latest ? `<button class="btn btn-sm" type="button" data-ak="url" data-arg="${esc(latest.url)}">${MKr.icon('external-link')}Release notes</button>` : ''}
                ${a.installed ? `<button class="btn btn-sm" type="button" data-ak="folder">${MKr.icon('folder')}Folder</button>` : ''}
              </div>
            </div>
            ${a.installed ? `
            <div class="apx-uninstall">
              ${keepLabel === false ? `<span class="apx-check">${esc(def.dataNote || '')}</span>` : `<label class="apx-check"><input type="checkbox" data-ak-keep checked><span>${esc(keepLabel || `Keep ${def.name}'s settings`)}</span></label>`}
              <button class="btn btn-sm btn-danger" type="button" data-ak="uninstall" ${busy ? 'disabled' : ''}>${MKr.icon('trash')}Uninstall</button>
            </div>` : ''}
          </div>`;
      }

      function about(el, { rows, note }) {
        if (!el) return;
        el.innerHTML = `
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="info"></i></span>
              <div><h3>About and credits</h3><p>${esc(def.name)} is made by ${esc(def.author)} and released under the ${esc(def.license)}.</p></div>
            </div>
            <div class="card-actions"><button class="btn btn-sm" type="button" data-ak="url" data-arg="${esc(def.repo)}">${MKr.icon('github')}GitHub</button></div>
          </div>
          <div class="card-body">
            <div class="apx-kvs" style="margin-top:0">
              <div class="apx-kv"><span>Project</span><b><button class="apx-link" type="button" data-ak="url" data-arg="${esc(def.repo)}">${esc(def.repo.replace('https://', ''))}</button></b></div>
              <div class="apx-kv"><span>Author</span><b>${esc(def.author)}</b></div>
              <div class="apx-kv"><span>Licence</span><b><button class="apx-link" type="button" data-ak="url" data-arg="${esc(def.licenseUrl)}">${esc(def.license)}</button></b></div>
              ${def.website ? `<div class="apx-kv"><span>Website</span><b><button class="apx-link" type="button" data-ak="url" data-arg="${esc(def.website)}">${esc(def.website.replace('https://', ''))}</button></b></div>` : ''}
              ${(rows || []).map(([k, v]) => `<div class="apx-kv"><span>${esc(k)}</span><b>${esc(v)}</b></div>`).join('')}
            </div>
            <div class="apx-note" style="margin-top:var(--space-4)">${MKr.icon('shield-check')}<span>${esc(note || `This is the official ${def.name} build, downloaded unchanged from the project's GitHub releases, checked against GitHub's SHA-256 and run as a separate program. MultiKey Dashboard is not affiliated with the ${def.name} project.`)}</span></div>
          </div>`;
      }

      /** Common clicks and toggles inside the tab: install, cancel, check, uninstall, folder, url, beta. */
      function bind(root, onOther) {
        root.addEventListener('click', (e) => {
          const t = e.target.closest('[data-ak]');
          if (!t || t.disabled) return;
          const act = t.dataset.ak;
          const arg = t.dataset.arg || '';
          switch (act) {
            case 'install': send('install'); break;
            case 'cancel': send('cancel'); break;
            case 'check': send('check'); break;
            case 'folder': send('openFolder'); break;
            case 'close': send('close'); break;
            case 'url': send('openUrl', { url: arg }); break;
            case 'uninstall': {
              const keep = root.querySelector('[data-ak-keep]');
              const keepData = !keep || keep.checked;
              if (!window.confirm(`Remove ${def.name} from MultiKey Dashboard?` + (keepData ? '\nIts settings are kept.' : '\nIts settings are removed too.'))) return;
              send('uninstall', { keepData });
              break;
            }
            default: if (onOther) onOther(act, arg, t, e);
          }
        });
        root.addEventListener('change', (e) => {
          const t = e.target;
          if (t.dataset && t.dataset.akChange === 'beta') send('setBeta', { on: t.checked });
        });
      }

      function view(extra) {
        return Object.assign({
          id: def.id, title: def.name, subtitle: def.subtitle, icon: def.navIcon || def.logo, group: 'apps', order: def.order,
          onShow() { send('watch', { on: true }); },
          onHide() { send('watch', { on: false }); }
        }, extra);
      }

      return { send, hero, install, about, bind, view, esc, pct };
    }

    return { create, esc, pct, BUSY };
  })());
  const REPO = 'https://github.com/ShareX/ShareX';
  MK.addIcons({
    // Camera aperture (24x24 stroke).
    'sx-logo': '<circle cx="12" cy="12" r="9"/><path d="m14.3 3.3-4 7"/><path d="M20.7 9.5h-8"/><path d="m18.7 18-4-7"/><path d="m9.7 20.7 4-7"/><path d="M3.3 14.5h8"/><path d="m5.3 6 4 7"/>'
  });
  const k = Kit.create({
    id: 'sharex', navIcon: 'camera', name: 'ShareX', logo: 'sx-logo', order: 80,
    subtitle: 'Screenshots, screen recording and capture tools',
    tagline: 'Capture a region, window or the whole screen, record video or GIF, read text from the screen.',
    repo: REPO, author: 'ShareX Team (Jaex and contributors)', license: 'GNU General Public License v3.0',
    licenseUrl: REPO + '/blob/develop/LICENSE.txt', website: 'https://getsharex.com'
  });
  const esc = k.esc;
  let root = null;
  let state = null;
  const q = (sel) => root && root.querySelector(sel);

  // Targets (host: ShareXModule.Captures) with labels and icons for the tab and the macro list.
  const CAPTURES = [
    ['region', 'Capture region', 'scan', 'Capture'],
    ['fullscreen', 'Capture full screen', 'monitor', 'Capture'],
    ['window', 'Capture active window', 'app-window', 'Capture'],
    ['monitor', 'Capture active monitor', 'monitor', 'Capture'],
    ['last-region', 'Capture last region', 'scan', 'Capture'],
    ['scrolling', 'Scrolling capture', 'arrows-left-right', 'Capture'],
    ['record', 'Record screen (video)', 'video', 'Record'],
    ['record-gif', 'Record screen (GIF)', 'image', 'Record'],
    ['record-window', 'Record active window', 'video', 'Record'],
    ['stop-recording', 'Stop recording', 'stop', 'Record'],
    ['abort-recording', 'Abort recording', 'x', 'Record'],
    ['ocr', 'Text from screen (OCR)', 'magnifying-glass', 'Tools'],
    ['color-picker', 'Screen color picker', 'palette', 'Tools'],
    ['qr-scan', 'Scan QR code on screen', 'qr-code', 'Tools'],
    ['pin', 'Pin region to screen', 'push-pin', 'Tools'],
    ['ruler', 'Ruler', 'scan', 'Tools']
  ];
  const FLAGS = {
    region: 'RectangleRegion', fullscreen: 'PrintScreen', window: 'ActiveWindow', monitor: 'ActiveMonitor', 'last-region': 'LastRegion',
    scrolling: 'ScrollingCapture', record: 'ScreenRecorder', 'record-gif': 'ScreenRecorderGIF', 'record-window': 'ScreenRecorderActiveWindow',
    'stop-recording': 'StopScreenRecording', 'abort-recording': 'AbortScreenRecording', ocr: 'OCR', 'color-picker': 'ScreenColorPicker',
    'qr-scan': 'QRCodeDecodeFromScreen', pin: 'PinToScreenFromScreen', ruler: 'Ruler'
  };

  function mount(el) {
    root = el;
    el.classList.add('apx-root', 'sx-root');
    el.innerHTML = `
      <section class="section card apx-hero" id="sxHero"></section>
      <section class="section" id="sxQuick"></section>
      <section class="section apx-two">
        <div class="card" id="sxFolder"></div>
        <div class="card" id="sxNotes"></div>
      </section>
      <section class="section card" id="sxInstall"></section>
      <section class="section card" id="sxAbout"></section>`;
    k.bind(el, onAction);
    el.addEventListener('change', (e) => {
      if (e.target.id === 'sxSilent') k.send('setSilent', { on: e.target.checked });
    });
    k.about(q('#sxAbout'), {
      rows: [['How it is used', 'A separate program. MultiKey starts ShareX.exe with its documented switches (-RectangleRegion, -ScreenRecorder, ...) and contains no ShareX code']],
      note: 'This is the official ShareX portable build, downloaded unchanged from the project\'s GitHub releases, checked against GitHub\'s SHA-256 and run as a separate program under its own GPL-3.0 licence. MultiKey Dashboard is not affiliated with the ShareX project.'
    });
    render();
  }

  function onAction(act, arg) {
    switch (act) {
      case 'open': k.send('open'); break;
      case 'cap': k.send('capture', { target: arg }); break;
      case 'shots': k.send('screenshots'); break;
      case 'bind': {
        const c = CAPTURES.find((x) => x[0] === arg);
        MK.bindKey({ type: 'sharex.capture', target: arg, label: 'ShareX: ' + (c ? c[1] : arg), name: 'ShareX' });
        break;
      }
    }
  }

  function render() {
    if (!root) return;
    const s = state;
    const can = s && s.canLaunch;
    k.hero(q('#sxHero'), s, {
      actions: can ? `
        <button class="btn btn-primary" type="button" data-ak="cap" data-arg="region">${MK.icon('scan')}Capture region</button>
        <button class="btn" type="button" data-ak="open">${MK.icon('play')}Open ShareX</button>
        <button class="btn" type="button" data-ak="shots">${MK.icon('folder-open')}Screenshots</button>
        ${s.running && s.app.installed ? `<button class="btn btn-danger" type="button" data-ak="close">${MK.icon('x')}Close</button>` : ''}` : null,
      extraBadges: (s && s.portable ? '<span class="badge outline">Portable</span>' : '') + (s && s.otherRunning ? '<span class="badge warn"><span class="dot"></span>Another ShareX is running</span>' : '')
    });
    renderQuick();
    renderFolder();
    renderNotes();
    k.install(q('#sxInstall'), s, { blurb: 'The official portable zip from ShareX\'s GitHub releases, checked against GitHub\'s SHA-256 digest. Updates keep your settings, history and screenshots.', keepLabel: 'Keep ShareX\'s settings, history and screenshots (ShareX folder)' });
    MK.hydrate(root);
  }

  function renderQuick() {
    const el = q('#sxQuick');
    const can = state && state.canLaunch;
    const groups = ['Capture', 'Record', 'Tools'];
    el.innerHTML = `
      <div class="section-head"><div><h3>Quick actions</h3><p class="section-sub">Each tile runs the ShareX task of the same name. Hover a tile to put it on a macro key.</p></div></div>
      ${groups.map((g) => `
        <h4 class="sx-group">${esc(g)}</h4>
        <div class="apx-tiles">${CAPTURES.filter((c) => c[3] === g).map(([id, label, icon]) => `
          <button class="apx-tile" type="button" data-ak="cap" data-arg="${id}" ${can ? '' : 'disabled'} title="ShareX -${FLAGS[id]}">
            <span class="apx-tile-icon">${MK.icon(icon)}</span>
            <span class="apx-tile-text"><strong>${esc(label)}</strong><span class="mono">-${FLAGS[id]}</span></span>
            <span class="apx-tile-key" role="button" tabindex="0" data-ak="bind" data-arg="${id}" title="Bind to a macro key">${MK.icon('keyboard')}</span>
          </button>`).join('')}</div>`).join('')}`;
  }

  function renderFolder() {
    const el = q('#sxFolder');
    const s = state;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="image"></i></span><div><h3>Screenshots folder</h3><p>Where ShareX saves captures (its own setting).</p></div></div>
      </div>
      <div class="card-body">
        <div class="apx-kvs" style="margin-top:0"><div class="apx-kv"><span>Folder</span><b class="mono" title="${esc(s ? s.screenshots : '')}">${esc(s && s.screenshots ? s.screenshots : '—')}</b></div></div>
        <div class="setting-row" style="margin-top:var(--space-3)">
          <div><strong>Open ShareX in the tray</strong><span>"Open ShareX" starts it hidden (its -silent switch).</span></div>
          <label class="switch"><input id="sxSilent" type="checkbox" ${s && s.silent ? 'checked' : ''}><span class="slider"></span></label>
        </div>
        <div class="apx-bar"><div class="row"><button class="btn btn-sm" type="button" data-ak="shots" ${s && s.canLaunch ? '' : 'disabled'}>${MK.icon('folder-open')}Open folder</button></div></div>
      </div>`;
  }

  function renderNotes() {
    const el = q('#sxNotes');
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="shield"></i></span><div><h3>Good to know</h3><p>What happens after a capture is up to ShareX's settings.</p></div></div>
      </div>
      <div class="card-body">
        ${state && state.otherRunning ? `<div class="apx-note warn">${MK.icon('warning')}<span>Another ShareX is running (${esc(state.otherRunning)}). ShareX runs once per user, so these actions go to that ShareX and use its settings. Close it to use the copy installed here.</span></div>` : ''}
        <div class="apx-note">${MK.icon('info')}<span>By default ShareX copies a capture to the clipboard and saves it to the folder. It uploads only if you turned uploading on in ShareX › After capture tasks. Check that before sharing your screen.</span></div>
        <div class="apx-note">${MK.icon('keyboard')}<span>ShareX registers its own hotkeys (Print Screen and others) while it runs. If a macro key and a ShareX hotkey clash, change one of them.</span></div>
      </div>`;
  }

  MK.on('sharex.state', (p) => { state = p; render(); });

  MK.registerView(k.view({ mount }));

  MK.registerActions([
    { type: 'sharex.open', target: '', label: 'Open ShareX', icon: 'sx-logo', group: 'ShareX' },
    { type: 'sharex.open', target: 'screenshots', label: 'ShareX: open screenshots folder', icon: 'folder-open', group: 'ShareX' },
    ...CAPTURES.map(([id, label, icon]) => ({ type: 'sharex.capture', target: id, label: 'ShareX: ' + label.charAt(0).toLowerCase() + label.slice(1), icon, group: 'ShareX' }))
  ]);

  MK.registerSearch?.(CAPTURES.slice(0, 8).map(([id, label, icon]) => ({
    id: 'sharex.' + id, title: label, subtitle: 'ShareX', keywords: 'screenshot screen capture record sharex', icon, section: 'Apps', command: true,
    run: () => MK.send('sharex.capture', { target: id })
  })));

  MK.send('sharex.get', {});
})();
