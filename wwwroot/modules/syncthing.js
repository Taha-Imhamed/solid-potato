/* Syncthing space: sync folders between your devices (syncthing/syncthing, MPL-2.0, run as a separate program). Host module: Modules/Syncthing/ */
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
  const REPO = 'https://github.com/syncthing/syncthing';
  MK.addIcons({
    // Two arcs with arrowheads around a dot (24x24 stroke).
    'st-logo': '<path d="M20 12a8 8 0 0 1-13.7 5.7"/><path d="M4 12a8 8 0 0 1 13.7-5.7"/><path d="M17.5 2.8v3.9h-3.9"/><path d="M6.5 21.2v-3.9h3.9"/><circle cx="12" cy="12" r="2.2"/>'
  });
  const k = Kit.create({
    id: 'syncthing', navIcon: 'arrows-clockwise', name: 'Syncthing', logo: 'st-logo', order: 60,
    subtitle: 'Keep folders in sync between your devices',
    tagline: 'Continuous, private folder sync between your own devices. No cloud account, encrypted end to end.',
    repo: REPO, author: 'The Syncthing Authors', license: 'Mozilla Public License 2.0',
    licenseUrl: REPO + '/blob/main/LICENSE', website: 'https://syncthing.net'
  });
  const esc = k.esc;
  let root = null;
  let state = null;
  const q = (sel) => root && root.querySelector(sel);

  function rate(v) { return MK.formatBytes(Math.round(v || 0)) + '/s'; }
  function uptime(sec) {
    const s = Math.round(sec || 0);
    if (s < 60) return s + ' s';
    if (s < 3600) return Math.round(s / 60) + ' min';
    if (s < 86400) return (s / 3600).toFixed(1) + ' h';
    return (s / 86400).toFixed(1) + ' days';
  }

  function mount(el) {
    root = el;
    el.classList.add('apx-root', 'st-root');
    el.innerHTML = `
      <section class="section card apx-hero" id="stHero"></section>
      <section class="section" id="stStats"></section>
      <section class="section apx-two">
        <div class="card" id="stFolders"></div>
        <div class="card" id="stDevices"></div>
      </section>
      <section class="section apx-two">
        <div class="card" id="stRun"></div>
        <div class="card" id="stGui"></div>
      </section>
      <section class="section card" id="stInstall"></section>
      <section class="section card" id="stAbout"></section>`;
    k.bind(el, onAction);
    el.addEventListener('change', (e) => {
      if (e.target.id === 'stWithApp') k.send('setStartWithApp', { on: e.target.checked });
    });
    k.about(q('#stAbout'), {
      rows: [['Runs as', 'syncthing.exe serve --no-browser --no-upgrade, hidden, as the normal user'], ['Its data', 'config.xml, keys and database in the home folder below']],
      note: 'This is the official Syncthing build, downloaded unchanged from the project\'s GitHub releases, checked against GitHub\'s SHA-256 and run as its own program. MultiKey only starts and stops it and reads its local API. MultiKey Dashboard is not affiliated with the Syncthing project.'
    });
    render();
  }

  function onAction(act, arg) {
    switch (act) {
      case 'start': k.send('start'); break;
      case 'stop': k.send('stop'); break;
      case 'gui': k.send('openGui'); break;
      case 'refresh': k.send('refresh'); break;
      case 'addFolder': k.send('addFolder', { label: (q('#stLabel') || {}).value || '' }); break;
      case 'copyId': k.send('copyId'); break;
      case 'openPath': k.send('openFolderPath', { path: arg }); break;
      case 'tray': k.send('openSyncTrayzor'); break;
      case 'bind': MK.bindKey({ type: 'syncthing.agent', target: arg, label: 'Syncthing: ' + arg, name: 'Syncthing' }); break;
    }
  }

  function render() {
    if (!root) return;
    const s = state;
    const agent = s ? s.agent : { state: 'stopped' };
    const can = s && s.app.installed;
    const running = agent.state === 'running' || agent.own;
    const external = agent.state === 'external';
    let badges = '';
    if (agent.state === 'starting') badges += '<span class="badge accent"><span class="spinner"></span>Starting</span>';
    if (external) badges += '<span class="badge accent"><span class="dot"></span>Another Syncthing is running</span>';
    if (s && s.status) badges += `<span class="badge outline">Syncthing ${esc(s.status.version)}</span>`;
    k.hero(q('#stHero'), s, {
      actions: can || external ? `
        ${can && !running ? `<button class="btn btn-primary" type="button" data-ak="start" ${agent.state === 'starting' ? 'disabled' : ''}>${MK.icon('play')}Start</button>` : ''}
        ${running && can ? `<button class="btn" type="button" data-ak="stop">${MK.icon('stop')}Stop</button>` : ''}
        <button class="btn ${running || external ? 'btn-primary' : ''}" type="button" data-ak="gui" ${running || external ? '' : 'disabled'}>${MK.icon('globe')}Open web page</button>` : null,
      extraBadges: badges
    });
    renderStats();
    renderFolders();
    renderDevices();
    renderRun();
    renderGui();
    k.install(q('#stInstall'), s, { blurb: 'The official Windows zip (syncthing.exe) from Syncthing\'s GitHub releases, checked against GitHub\'s SHA-256 digest. Updates keep its keys, settings and database.', keepLabel: 'Keep Syncthing\'s keys, settings and database (home folder)' });
    MK.hydrate(root);
  }

  function renderStats() {
    const el = q('#stStats');
    const st = state && state.status;
    if (!st) {
      const msg = state && state.statusError ? esc(state.statusError) : state && state.agent.state === 'starting' ? 'Starting Syncthing…' : 'Start Syncthing to see folders, devices and transfer speed here.';
      el.innerHTML = `<div class="empty-state small"><div class="empty-art">${MK.icon('st-logo')}</div><h4>Not running</h4><p>${msg}</p></div>`;
      return;
    }
    const connected = st.devices.filter((d) => d.connected).length;
    const comp = st.completion < 0 ? '—' : Math.round(st.completion) + '%';
    el.innerHTML = `
      <div class="grid-4">
        <div class="stat-tile"><div class="stat-label">${MK.icon('arrows-clockwise')}In sync</div><div class="stat-value">${comp}</div>
          <div class="meter ${st.completion >= 0 && st.completion < 100 ? 'warn' : ''}"><span style="width:${Math.max(0, st.completion)}%"></span></div></div>
        <div class="stat-tile"><div class="stat-label">${MK.icon('download')}Download</div><div class="stat-value">${rate(st.inRate)}</div><div class="stat-sub">${MK.formatBytes(st.inTotal)} this session</div></div>
        <div class="stat-tile"><div class="stat-label">${MK.icon('upload')}Upload</div><div class="stat-value">${rate(st.outRate)}</div><div class="stat-sub">${MK.formatBytes(st.outTotal)} this session</div></div>
        <div class="stat-tile"><div class="stat-label">${MK.icon('devices')}Devices</div><div class="stat-value">${connected} / ${st.devices.length}</div><div class="stat-sub">connected · up ${uptime(st.uptime)}</div></div>
      </div>`;
  }

  function folderState(f) {
    if (f.paused) return '<span class="badge">Paused</span>';
    if (f.error) return `<span class="badge bad" title="${esc(f.error)}">Error</span>`;
    const map = { idle: ['ok', 'Up to date'], scanning: ['accent', 'Scanning'], syncing: ['warn', 'Syncing'], 'sync-preparing': ['warn', 'Preparing'], 'scan-waiting': ['accent', 'Waiting to scan'], 'sync-waiting': ['accent', 'Waiting to sync'], error: ['bad', 'Error'] };
    const [cls, label] = map[f.state] || ['', f.state || 'Unknown'];
    return `<span class="badge ${cls}">${esc(label)}</span>`;
  }

  function renderFolders() {
    const el = q('#stFolders');
    const st = state && state.status;
    const live = !!st;
    const rows = !st ? '<div class="list-empty">Folders appear here while Syncthing runs.</div>'
      : !st.folders.length ? '<div class="list-empty">No folders yet. Add one below.</div>'
        : st.folders.map((f) => `
          <div class="apx-row">
            <span class="list-icon">${MK.icon('folder')}</span>
            <div class="list-main"><strong>${esc(f.label)}</strong><span title="${esc(f.path)}">${esc(f.path)}</span>
              ${f.percent < 100 ? `<div class="meter st-meter"><span style="width:${f.percent}%"></span></div>` : ''}</div>
            ${folderState(f)}
            <button class="icon-btn ghost" type="button" data-ak="openPath" data-arg="${esc(f.path)}" title="Open folder">${MK.icon('folder-open')}</button>
          </div>`).join('');
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="folder"></i></span><div><h3>Folders</h3><p>What this PC syncs, and how far along it is.</p></div></div>
        <div class="card-actions"><button class="btn btn-sm btn-quiet" type="button" data-ak="refresh" ${live ? '' : 'disabled'}>${MK.icon('refresh-cw')}</button></div>
      </div>
      <div class="apx-list">${rows}</div>
      <div class="card-foot">
        <div class="apx-inline">
          <input class="input" id="stLabel" type="text" maxlength="80" placeholder="Folder name (optional)" ${live ? '' : 'disabled'}>
          <button class="btn btn-primary btn-sm" type="button" data-ak="addFolder" ${live ? '' : 'disabled'}>${MK.icon('plus')}Add folder</button>
        </div>
        <p class="hint">Then share it with a device in Syncthing's web page.</p>
      </div>`;
  }

  function renderDevices() {
    const el = q('#stDevices');
    const st = state && state.status;
    const rows = !st ? '<div class="list-empty">Devices appear here while Syncthing runs.</div>'
      : !st.devices.length ? '<div class="list-empty">No other devices yet. Add one in Syncthing\'s web page with its device ID.</div>'
        : st.devices.map((d) => `
          <div class="apx-row">
            <span class="list-icon">${MK.icon('monitor')}</span>
            <div class="list-main"><strong>${esc(d.name)}</strong><span class="mono" title="${esc(d.id)}">${esc(d.connected ? (d.address || d.clientVersion || '') : d.id.slice(0, 23) + '…')}</span></div>
            ${d.paused ? '<span class="badge">Paused</span>' : d.connected ? '<span class="badge ok"><span class="dot"></span>Connected</span>' : '<span class="badge">Offline</span>'}
          </div>`).join('');
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="devices"></i></span><div><h3>Devices</h3><p>Your other computers and phones running Syncthing.</p></div></div>
      </div>
      ${st ? `<div class="card-body st-myid">
        <div class="apx-kvs" style="margin-top:0"><div class="apx-kv"><span>This device's ID</span><b class="mono" title="${esc(st.myId)}">${esc(st.myId)}</b></div></div>
        <div class="row" style="margin-top:var(--space-2)"><button class="btn btn-sm" type="button" data-ak="copyId">${MK.icon('copy')}Copy ID</button></div>
      </div>` : ''}
      <div class="apx-list">${rows}</div>`;
  }

  function renderRun() {
    const el = q('#stRun');
    const s = state;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="power"></i></span><div><h3>Running it</h3><p>Hidden in the background, as the normal user, with its own home folder.</p></div></div>
      </div>
      <div class="card-body">
        <div class="setting-row">
          <div><strong>Start with MultiKey</strong><span>Starts Syncthing when MultiKey starts. It stops when MultiKey exits.</span></div>
          <label class="switch"><input id="stWithApp" type="checkbox" ${s && s.startWithApp ? 'checked' : ''} ${s && s.app.installed ? '' : 'disabled'}><span class="slider"></span></label>
        </div>
        <div class="apx-kvs"><div class="apx-kv"><span>Home folder</span><b class="mono" title="${esc(s ? s.home : '')}">${esc(s ? s.home : '')}</b></div></div>
        <div class="apx-bar"><div class="row">
          <button class="btn btn-sm" type="button" data-ak="bind" data-arg="toggle">${MK.icon('keyboard')}Bind start/stop to a key</button>
        </div></div>
        ${s && s.syncTrayzor ? `<div class="apx-note" style="margin-top:var(--space-4)">${MK.icon('info')}<span>SyncTrayzor is installed. Its Syncthing uses %LOCALAPPDATA%\\Syncthing; while it runs, this tab shows its status. Run one Syncthing at a time.</span><button class="btn btn-sm" type="button" data-ak="tray">Open SyncTrayzor</button></div>` : ''}
        ${s && s.agent.message ? `<div class="status-line ${s.agent.state === 'stopped' ? 'err' : ''}" style="margin-top:var(--space-3)">${MK.icon('info')}<span>${esc(s.agent.message)}</span></div>` : ''}
      </div>`;
  }

  function renderGui() {
    const el = q('#stGui');
    const s = state;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="globe"></i></span><div><h3>Web page</h3><p>Syncthing's full settings: share folders, add devices, versioning, ignore patterns.</p></div></div>
      </div>
      <div class="card-body">
        <div class="apx-kvs" style="margin-top:0"><div class="apx-kv"><span>Address</span><b class="mono">${esc(s && s.guiUrl ? s.guiUrl : 'Available while Syncthing runs')}</b></div></div>
        <div class="apx-bar"><div class="row"><button class="btn btn-sm btn-primary" type="button" data-ak="gui" ${s && s.guiUrl ? '' : 'disabled'}>${MK.icon('external-link')}Open in browser</button></div></div>
        <div class="apx-note" style="margin-top:var(--space-4)">${MK.icon('shield-check')}<span>It opens in your browser rather than inside MultiKey: Syncthing refuses to be shown in a frame (a protection against clickjacking), and MultiKey leaves that on. The page only listens on this PC. Set a GUI password in it if other people use this PC.</span></div>
      </div>`;
  }

  MK.on('syncthing.state', (p) => {
    state = p;
    const focused = root && document.activeElement && document.activeElement.id === 'stLabel';
    const label = focused ? q('#stLabel').value : null;
    render();
    if (focused) { const i = q('#stLabel'); if (i) { i.value = label; i.focus(); } }
  });

  MK.registerView(k.view({ mount }));

  MK.registerActions([
    { type: 'syncthing.agent', target: 'toggle', label: 'Syncthing: start or stop', icon: 'st-logo', group: 'Syncthing' },
    { type: 'syncthing.agent', target: 'start', label: 'Syncthing: start', icon: 'play', group: 'Syncthing' },
    { type: 'syncthing.agent', target: 'stop', label: 'Syncthing: stop', icon: 'stop', group: 'Syncthing' }
  ]);

  MK.registerSearch?.([
    { id: 'syncthing.toggle', title: 'Start or stop Syncthing', subtitle: 'Syncthing', keywords: 'sync folders devices', icon: 'st-logo', section: 'Apps', command: true, run: () => MK.runAction ? MK.runAction({ type: 'syncthing.agent', target: 'toggle', label: 'Syncthing' }) : MK.send('syncthing.start', {}) },
    { id: 'syncthing.gui', title: 'Open Syncthing web page', subtitle: 'Syncthing', keywords: 'sync settings share folder', icon: 'globe', section: 'Apps', command: true, run: () => MK.send('syncthing.openGui', {}) }
  ]);

  MK.send('syncthing.get', {});
})();
