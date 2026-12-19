/* RustDesk space: remote control of your PC (rustdesk/rustdesk, AGPL-3.0, run as a separate program). Host module: Modules/RustDesk/ */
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
  const REPO = 'https://github.com/rustdesk/rustdesk';
  MK.addIcons({
    // Monitor with an arrow pointing in (24x24 stroke).
    'rd-logo': '<rect x="2" y="3" width="20" height="14" rx="2"/><path d="M8 21h8"/><path d="M12 17v4"/><path d="m9 7 5 3-5 3Z"/>'
  });
  const k = Kit.create({
    id: 'rustdesk', navIcon: 'arrows-left-right', name: 'RustDesk', logo: 'rd-logo', order: 90,
    subtitle: 'Remote desktop: control another PC or get help',
    tagline: 'Open-source remote desktop. Connect to another computer by its ID, or let someone you trust connect to this one.',
    repo: REPO, author: 'Purslane Ltd. and the RustDesk contributors', license: 'GNU Affero General Public License v3.0',
    licenseUrl: REPO + '/blob/master/LICENCE', website: 'https://rustdesk.com',
    dataNote: 'RustDesk keeps its ID and settings in %APPDATA%\\RustDesk; uninstall here leaves them.'
  });
  const esc = k.esc;
  let root = null;
  let state = null;
  const q = (sel) => root && root.querySelector(sel);

  function mount(el) {
    root = el;
    el.classList.add('apx-root', 'rd-root');
    el.innerHTML = `
      <section class="section card apx-hero" id="rdHero"></section>
      <section class="section card rd-safety" id="rdSafety"></section>
      <section class="section apx-two">
        <div class="card" id="rdConnect"></div>
        <div class="card" id="rdThis"></div>
      </section>
      <section class="section card" id="rdServer"></section>
      <section class="section card" id="rdInstall"></section>
      <section class="section card" id="rdAbout"></section>`;
    k.bind(el, onAction);
    el.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && e.target.id === 'rdId') connect();
      if (e.key === 'Enter' && e.target.id === 'rdHost') k.send('setServer', { host: e.target.value });
    });
    renderSafety();
    k.about(q('#rdAbout'), {
      rows: [['How it is used', 'A separate program. MultiKey starts rustdesk.exe (portable, no service installed) and contains no RustDesk code'], ['Its data', '%APPDATA%\\RustDesk\\config (ID, keys, settings), kept by RustDesk itself']],
      note: 'This is the official RustDesk build, downloaded unchanged from the project\'s GitHub releases, checked against GitHub\'s SHA-256 and run as a separate program under its own AGPL-3.0 licence. MultiKey Dashboard is not affiliated with the RustDesk project.'
    });
    render();
  }

  function connect() {
    const input = q('#rdId');
    const id = (input && input.value || '').replace(/\s+/g, '');
    if (!/^[A-Za-z0-9_-]{3,40}$/.test(id)) { MK.toast('Enter the other computer\'s RustDesk ID.', 'error'); return; }
    k.send('connect', { id });
  }

  function onAction(act, arg) {
    switch (act) {
      case 'open': k.send('open'); break;
      case 'connect': connect(); break;
      case 'recent': { const i = q('#rdId'); if (i) i.value = arg; connect(); break; }
      case 'forget': k.send('forgetRecent'); break;
      case 'copyId': k.send('copyId'); break;
      case 'saveServer': k.send('setServer', { host: (q('#rdHost') || {}).value || '' }); break;
      case 'clearServer': k.send('setServer', { host: '' }); break;
      case 'bind': MK.bindKey({ type: 'rustdesk.open', target: '', label: 'Open RustDesk', name: 'RustDesk' }); break;
    }
  }

  function keepInput(id, fn) {
    const el = q('#' + id);
    const focused = el && document.activeElement === el;
    const value = el ? el.value : null;
    fn();
    const again = q('#' + id);
    if (again && value !== null) { again.value = value; if (focused) again.focus(); }
  }

  function render() {
    if (!root) return;
    const s = state;
    const can = s && s.canLaunch;
    k.hero(q('#rdHero'), s, {
      actions: can ? `
        <button class="btn btn-primary" type="button" data-ak="open">${MK.icon('play')}Open RustDesk</button>
        ${s.running && s.app.installed ? `<button class="btn btn-danger" type="button" data-ak="close">${MK.icon('x')}Close</button>` : ''}` : null,
      extraBadges: s && s.effectiveServer ? `<span class="badge outline">${MK.icon('globe')}ID server ${esc(s.effectiveServer)}</span>` : ''
    });
    keepInput('rdId', renderConnect);
    renderThis();
    keepInput('rdHost', renderServer);
    k.install(q('#rdInstall'), s, { blurb: 'The official Windows exe from RustDesk\'s GitHub releases, checked against GitHub\'s SHA-256 digest and its code signature. It runs portable: no service is installed.', keepLabel: false });
    MK.hydrate(root);
  }

  function renderSafety() {
    q('#rdSafety').innerHTML = `
      <div class="rd-safety-inner">
        <div class="rd-safety-icon">${MK.icon('shield')}</div>
        <div>
          <h3>Stay safe with remote access</h3>
          <ul>
            <li>Only give your ID and password to people you know and trust. Anyone with both can see and control this PC.</li>
            <li>Nobody genuine (banks, Microsoft, "support") calls you and asks you to install remote-control software. Hang up.</li>
            <li>Close RustDesk when you are done. While it is closed, nobody can connect.</li>
          </ul>
        </div>
      </div>`;
  }

  function renderConnect() {
    const el = q('#rdConnect');
    const s = state;
    const can = s && s.canLaunch;
    const recent = s && s.recent && s.recent.length ? `
      <div class="rd-recent">
        <span class="hint">Recent</span>
        ${s.recent.map((id) => `<button class="chip mono" type="button" data-ak="recent" data-arg="${esc(id)}">${esc(id)}</button>`).join('')}
        <button class="apx-link" type="button" data-ak="forget">Clear</button>
      </div>` : '';
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="arrows-left-right"></i></span><div><h3>Connect to another computer</h3><p>Enter its RustDesk ID. RustDesk asks for the password in its own window.</p></div></div>
      </div>
      <div class="card-body">
        <div class="apx-inline">
          <input class="input apx-mono" id="rdId" type="text" inputmode="numeric" autocomplete="off" maxlength="40" placeholder="123 456 789" ${can ? '' : 'disabled'}>
          <button class="btn btn-primary" type="button" data-ak="connect" ${can ? '' : 'disabled'}>${MK.icon('arrow-right')}Connect</button>
        </div>
        ${recent}
        <p class="hint">Runs <span class="mono">rustdesk.exe --connect &lt;id&gt;</span>. Passwords are never stored by MultiKey.</p>
      </div>`;
  }

  function renderThis() {
    const el = q('#rdThis');
    const s = state;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="monitor"></i></span><div><h3>This PC</h3><p>What the other person needs to connect here.</p></div></div>
      </div>
      <div class="card-body">
        ${s && s.myId ? `
          <div class="rd-id mono">${esc(s.myId)}</div>
          <div class="row" style="margin-top:var(--space-3)"><button class="btn btn-sm" type="button" data-ak="copyId">${MK.icon('copy')}Copy ID</button></div>`
        : `<div class="apx-note" style="margin-bottom:0">${MK.icon('info')}<span>Open RustDesk to see this PC's ID and one-time password. Current RustDesk versions store the ID encrypted, so MultiKey does not read it.</span></div>`}
        <div class="apx-bar"><div class="row"><button class="btn btn-sm" type="button" data-ak="bind">${MK.icon('keyboard')}Bind "Open RustDesk" to a key</button></div></div>
      </div>`;
  }

  function renderServer() {
    const el = q('#rdServer');
    const s = state;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="globe"></i></span><div><h3>Self-hosted server (optional)</h3><p>Use your own RustDesk server (hbbs/hbbr) instead of RustDesk's public ones.</p></div></div>
      </div>
      <div class="card-body">
        <div class="apx-inline">
          <input class="input apx-mono" id="rdHost" type="text" maxlength="260" autocomplete="off" placeholder="rustdesk.example.com or 192.168.1.10:21116" value="${esc(s ? s.idServer : '')}">
          <button class="btn btn-sm btn-primary" type="button" data-ak="saveServer">${MK.icon('circle-check')}Save</button>
          ${s && s.idServer ? `<button class="btn btn-sm" type="button" data-ak="clearServer">${MK.icon('x')}Use public servers</button>` : ''}
        </div>
        <p class="hint">MultiKey starts RustDesk under the name RustDesk reads its ID server from (rustdesk-host=…). Enter the server's public key in RustDesk › Settings › Network › ID/Relay server.</p>
        ${s && s.testInstance ? `<div class="apx-note" style="margin-top:var(--space-3);margin-bottom:0">${MK.icon('info')}<span>Test copy: RustDesk is pointed at 127.0.0.1, so it never contacts public servers.</span></div>` : ''}
      </div>`;
  }

  MK.on('rustdesk.state', (p) => { state = p; render(); });

  MK.registerView(k.view({ mount }));

  MK.registerActions([
    { type: 'rustdesk.open', target: '', label: 'Open RustDesk', icon: 'rd-logo', group: 'RustDesk' },
    { type: 'rustdesk.open', target: '*', matchAnyTarget: true, hidden: true, label: 'RustDesk: connect to ID', icon: 'arrows-left-right', group: 'RustDesk', description: 'Target: the remote computer\'s RustDesk ID' }
  ]);

  MK.registerSearch?.([
    { id: 'rustdesk.open', title: 'Open RustDesk', subtitle: 'RustDesk', keywords: 'remote desktop control support teamviewer anydesk', icon: 'rd-logo', section: 'Apps', command: true, run: () => MK.send('rustdesk.open', {}) },
    { id: 'rustdesk.connect', title: 'Connect to a computer with RustDesk', subtitle: 'RustDesk', keywords: 'remote id connect', icon: 'arrows-left-right', view: 'rustdesk' }
  ]);

  MK.send('rustdesk.get', {});
})();
