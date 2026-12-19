/* RustyFiles space: install, update and start RustyFiles (gelenmedya/rustyfiles, MIT). Host module: Modules/RustyFiles/ */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = (s) => MK.escapeHtml(String(s ?? ''));
  const REPO = 'https://github.com/gelenmedya/rustyfiles';

  let root = null;
  let state = null;
  let places = null;
  const buildLog = [];

  MK.addIcons({
    // RustyFiles mark: a folder with a lightning bolt (24x24, stroke).
    'rf-logo': '<path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/><path d="m13 9-3 4h4l-3 4"/>'
  });

  /* ---------- helpers ---------- */

  const send = (type, payload) => MK.send('rustyfiles.' + type, payload || {});
  const q = (sel) => root && root.querySelector(sel);
  const pct = (v) => Math.max(0, Math.min(100, Math.round((Number(v) || 0) * 100)));

  function btn(id, label, icon, cls = 'btn-ghost', extra = '') {
    return `<button class="btn ${cls} small" type="button" id="${id}" ${extra}>${icon ? MK.icon(icon) : ''}${esc(label)}</button>`;
  }

  function on(id, handler) {
    const el = q('#' + id);
    if (el) el.addEventListener('click', handler);
  }

  function shortSha(s) { return s ? s.slice(0, 16) + '…' : ''; }

  /* ---------- layout ---------- */

  function mount(el) {
    root = el;
    el.classList.add('rf-root');
    el.innerHTML = `
      <section class="section card rf-hero" id="rfHero"></section>

      <section class="section">
        <div class="section-head">
          <div><h3>Quick open</h3><p class="section-sub">Each tile opens the folder in RustyFiles.</p></div>
          <div class="row">${btn('rfRefreshPlaces', 'Refresh', 'refresh-cw')}</div>
        </div>
        <div id="rfPlaces" class="rf-places"></div>
      </section>

      <section class="section rf-two">
        <div class="stack">
          <div class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="pin"></i></span>
                <div><h3>Pinned folders</h3><p>The folders pinned in RustyFiles' sidebar.</p></div>
              </div>
            </div>
            <div id="rfPinned" class="rf-list"></div>
          </div>
        </div>
        <div class="stack">
          <div class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="history"></i></span>
                <div><h3>Recent folders</h3><p>Where you went last in RustyFiles.</p></div>
              </div>
            </div>
            <div id="rfRecent" class="rf-list"></div>
          </div>
        </div>
      </section>

      <section class="section card" id="rfInstallCard"></section>

      <section class="section rf-two">
        <div class="card" id="rfLookCard"></div>
        <div class="card" id="rfUseCard"></div>
      </section>

      <section class="section card" id="rfBuildCard"></section>

      <section class="section">
        <div class="section-head">
          <div><h3>Add-ons</h3><p class="section-sub">More apps by the RustyFiles author, from RustyFiles' own add-on list. Each download is checked against its SHA-256.</p></div>
          <div class="row">${btn('rfReloadAddons', 'Reload', 'refresh-cw')}</div>
        </div>
        <div id="rfAddons" class="rf-addons"></div>
      </section>

      <section class="section card" id="rfAbout"></section>`;

    on('rfRefreshPlaces', () => send('places'));
    on('rfReloadAddons', () => send('addons'));
    el.addEventListener('click', onClick);
    el.addEventListener('change', onChange);
    renderAbout();
    render();
  }

  /* ---------- events (delegated) ---------- */

  function onClick(e) {
    const t = e.target.closest('[data-rf]');
    if (!t || t.disabled) return;
    const act = t.dataset.rf;
    const arg = t.dataset.arg || '';
    switch (act) {
      case 'open': send('open', { target: arg }); break;
      case 'bind':
        MK.bindKey({ type: 'rustyfiles.open', target: arg, label: t.dataset.label || 'Open in RustyFiles', name: t.dataset.label || 'RustyFiles' });
        break;
      case 'command': send('command', { flag: arg }); break;
      case 'close': send('close'); break;
      case 'install': send('install'); break;
      case 'cancel': send('cancel'); break;
      case 'check': send('check'); break;
      case 'uninstall': {
        const keep = q('#rfKeepData');
        if (!window.confirm('Remove RustyFiles from MultiKey Dashboard?' + (keep && keep.checked ? '\nIts settings are kept.' : '\nIts settings, history and add-ons are removed too.'))) return;
        send('uninstall', { keepData: !keep || keep.checked });
        break;
      }
      case 'folder': send('openFolder'); break;
      case 'url': send('openUrl', { url: arg }); break;
      case 'tools': send('tools'); break;
      case 'build': buildLog.length = 0; send('buildStart'); break;
      case 'buildCancel': send('buildCancel'); break;
      case 'buildInstall': send('buildInstall'); break;
      case 'addonInstall': send('addonInstall', { id: arg }); break;
      case 'addonUninstall':
        if (window.confirm('Remove this add-on?')) send('addonUninstall', { id: arg });
        break;
      case 'addonOpen': send('addonOpen', { id: arg }); break;
    }
  }

  function onChange(e) {
    const t = e.target;
    if (t.id === 'rfBeta') send('setBeta', { on: t.checked });
    else if (t.id === 'rfTheme') send('theme', { on: t.checked });
    else if (t.dataset.use) send('setUse', { key: t.dataset.use, on: t.checked });
  }

  /* ---------- render ---------- */

  function render() {
    if (!root) return;
    renderHero();
    renderPlaces();
    renderInstall();
    renderLook();
    renderUse();
    renderBuild();
    renderAddons();
    MK.hydrate(root);
  }

  function renderHero() {
    const el = q('#rfHero');
    if (!el) return;
    const s = state;
    const installed = s && s.installed;
    const can = s && s.canLaunch;
    let badges = '';
    if (!s) badges = '<span class="badge">Loading…</span>';
    else {
      if (installed) badges += `<span class="badge ok">${MK.icon('circle-check')}Installed ${esc(s.version)}</span>`;
      else if (s.system && s.system.found) badges += `<span class="badge accent">Using your own install ${esc(s.system.version)}</span>`;
      else badges += '<span class="badge">Not installed</span>';
      if (s.kind === 'source') badges += '<span class="badge accent">Built from source</span>';
      if (s.running) badges += '<span class="badge ok"><span class="dot"></span>Running</span>';
      if (s.updateAvailable) badges += `<span class="badge warn">Update ${esc(s.latest.version)}</span>`;
    }
    el.innerHTML = `
      <div class="rf-hero-main">
        <div class="rf-hero-logo">${MK.icon('rf-logo')}</div>
        <div class="rf-hero-text">
          <h2>RustyFiles</h2>
          <p>A fast file manager that never freezes: tabs, dual panes, archives as folders, previews.</p>
          <div class="rf-badges">${badges}</div>
        </div>
      </div>
      <div class="rf-hero-actions">
        ${can
          ? `<button class="btn btn-primary" type="button" data-rf="open" data-arg="">${MK.icon('folder-open')}Open RustyFiles</button>
             <button class="btn btn-ghost" type="button" data-rf="command" data-arg="new-window">${MK.icon('app-window')}New window</button>
             <button class="btn btn-ghost" type="button" data-rf="command" data-arg="quick-search">${MK.icon('search')}Quick search</button>
             ${s.running && installed ? `<button class="btn btn-ghost btn-danger" type="button" data-rf="close">${MK.icon('x')}Close</button>` : ''}`
          : `<button class="btn btn-primary" type="button" data-rf="install" ${s && ['downloading', 'verifying', 'installing'].includes(s.job.state) ? 'disabled' : ''}>${MK.icon('download')}Install RustyFiles</button>
             <button class="btn btn-ghost" type="button" data-rf="url" data-arg="${REPO}">${MK.icon('github')}View on GitHub</button>`}
      </div>`;
  }

  function placeTile(p, icon, sub, extra = '') {
    const can = places && places.canLaunch;
    return `
      <div class="rf-tile">
        <button class="rf-tile-main" type="button" data-rf="open" data-arg="${esc(p.id || p.path)}" title="${esc(p.path)}" ${can ? '' : 'disabled'}>
          <span class="rf-tile-icon">${MK.icon(icon)}</span>
          <span class="rf-tile-text"><strong>${esc(p.name)}</strong><span>${esc(sub)}</span></span>
        </button>
        ${extra}
        ${p.id ? `<button class="rf-tile-key" type="button" data-rf="bind" data-arg="${esc(p.id)}" data-label="Open ${esc(p.name)} in RustyFiles" title="Bind to a macro key">${MK.icon('keyboard')}</button>` : ''}
      </div>`;
  }

  function renderPlaces() {
    const box = q('#rfPlaces');
    if (!box) return;
    if (!places) {
      box.innerHTML = '<div class="list-empty"><span class="spinner"></span></div>';
      return;
    }
    const hint = places.canLaunch ? '' : `<div class="rf-note">${MK.icon('info')}<span>Install RustyFiles to open these folders in it.</span></div>`;
    const known = places.known.map((p) => placeTile(p, p.icon, p.path)).join('');
    const drives = places.drives.map((d) => {
      const used = d.total > 0 ? (d.total - d.free) / d.total : 0;
      const meterCls = used > 0.92 ? 'bad' : used > 0.8 ? 'warn' : '';
      const bar = `<div class="meter rf-tile-meter ${meterCls}"><span style="width:${pct(used)}%"></span></div>`;
      return placeTile({ name: `${d.label} (${d.name})`, path: d.path }, 'hard-drive',
        `${MK.formatBytes(d.free)} free of ${MK.formatBytes(d.total)}`, bar);
    }).join('');
    box.innerHTML = hint + `<div class="rf-tiles">${known}${drives}</div>`;

    const pinned = q('#rfPinned');
    if (pinned) {
      pinned.innerHTML = !places.canLaunch
        ? '<div class="list-empty">Not installed yet.</div>'
        : places.pinnedDefault || !places.pinned.length
          ? '<div class="list-empty">RustyFiles shows its default folders. Pin folders in RustyFiles and they appear here.</div>'
          : places.pinned.map((p) => listRow(p.name, p.path, 'pin', p.path)).join('');
    }
    const recent = q('#rfRecent');
    if (recent) {
      recent.innerHTML = !places.recent.length
        ? '<div class="list-empty">No recent folders yet. Folders you open in RustyFiles show up here.</div>'
        : places.recent.map((r) => listRow(r.name, r.path, 'folder', r.path, timeAgo(r.when))).join('');
    }
  }

  function listRow(name, sub, icon, target, meta = '') {
    return `
      <button class="rf-row" type="button" data-rf="open" data-arg="${esc(target)}" title="${esc(sub)}">
        <span class="list-icon">${MK.icon(icon)}</span>
        <span class="list-main"><strong>${esc(name)}</strong><span>${esc(sub)}</span></span>
        ${meta ? `<span class="rf-meta">${esc(meta)}</span>` : ''}
        <span class="rf-row-go">${MK.icon('arrow-right')}</span>
      </button>`;
  }

  function timeAgo(when) {
    const t = new Date(when).getTime();
    if (!t) return '';
    const m = Math.round((Date.now() - t) / 60000);
    if (m < 1) return 'just now';
    if (m < 60) return `${m} min ago`;
    const h = Math.round(m / 60);
    if (h < 24) return `${h} h ago`;
    const d = Math.round(h / 24);
    return d === 1 ? 'yesterday' : `${d} days ago`;
  }

  function renderInstall() {
    const el = q('#rfInstallCard');
    if (!el) return;
    const s = state;
    if (!s) { el.innerHTML = ''; return; }
    const busy = ['downloading', 'verifying', 'installing'].includes(s.job.state);
    const latest = s.latest;
    let primary = '';
    if (!s.installed) primary = `<button class="btn btn-primary small" type="button" data-rf="install" ${busy ? 'disabled' : ''}>${MK.icon('download')}Install ${latest ? esc(latest.version) : ''}</button>`;
    else if (s.updateAvailable) primary = `<button class="btn btn-primary small" type="button" data-rf="install" ${busy ? 'disabled' : ''}>${MK.icon('download')}Update to ${esc(latest.version)}</button>`;
    else if (s.kind === 'source') primary = `<button class="btn btn-ghost small" type="button" data-rf="install" ${busy ? 'disabled' : ''}>${MK.icon('download')}Switch to the official build</button>`;
    else primary = `<button class="btn btn-ghost small" type="button" data-rf="install" ${busy ? 'disabled' : ''}>${MK.icon('refresh-cw')}Reinstall</button>`;

    const jobLine = busy || s.job.state === 'done' || s.job.state === 'error'
      ? `<div class="rf-job ${s.job.state}">
           ${busy ? `<div class="meter rf-progress"><span style="width:${pct(s.job.progress)}%"></span></div>` : ''}
           <div class="status-line ${s.job.state === 'done' ? 'ok' : s.job.state === 'error' ? 'err' : ''}">
             ${MK.icon(s.job.state === 'done' ? 'circle-check' : s.job.state === 'error' ? 'circle-alert' : 'download')}
             <span>${esc(s.job.message)}${busy && s.job.state === 'downloading' ? ` · ${pct(s.job.progress)}%` : ''}</span>
           </div>
         </div>` : '';

    const verify = s.installed && s.kind === 'release' && s.verified.sha256
      ? `<div class="rf-kv"><span>Verified</span><b class="mono" title="${esc(s.verified.sha256)}">SHA-256 ${esc(shortSha(s.verified.sha256))}</b></div>
         <div class="rf-kv"><span>Signature</span><b>${esc(s.verified.signature)}</b></div>`
      : s.installed && s.kind === 'source'
        ? `<div class="rf-kv"><span>Source</span><b>${esc(s.verified.signature || 'Built on this PC')}</b></div>` : '';

    el.innerHTML = `
      <div class="card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="package"></i></span>
          <div><h3>Install and updates</h3><p>The official portable build from RustyFiles' GitHub releases, checked against GitHub's SHA-256 digest.</p></div>
        </div>
        <div class="row">${busy ? `<button class="btn btn-ghost small" type="button" data-rf="cancel">${MK.icon('x')}Cancel</button>` : ''}${primary}</div>
      </div>
      <div class="card-body">
        <div class="rf-versions">
          <div class="stat-tile"><div class="stat-label">${MK.icon('monitor')}Installed</div>
            <div class="stat-value">${s.installed ? esc(s.version || '?') : '—'}</div>
            <div class="stat-sub">${s.installed ? (s.kind === 'source' ? 'Built from source' : 'Official build') : (s.system.found ? `Your own install: ${esc(s.system.version)}` : 'Not installed')}</div></div>
          <div class="stat-tile"><div class="stat-label">${MK.icon('github')}Latest release</div>
            <div class="stat-value">${latest ? esc(latest.version) : s.checking ? '<span class="spinner"></span>' : '—'}</div>
            <div class="stat-sub">${latest ? `${latest.prerelease ? 'Beta · ' : ''}${latest.published ? new Date(latest.published).toLocaleDateString() : ''} · ${MK.formatBytes(latest.size)}` : esc(s.checkError || 'Not checked yet')}</div></div>
        </div>
        ${jobLine}
        <div class="rf-kvs">
          ${verify}
          <div class="rf-kv"><span>Location</span><b class="mono">${esc(s.installDir)}</b></div>
          ${s.testInstance ? '<div class="rf-kv"><span>Test copy</span><b>Installs into the test data folder only</b></div>' : ''}
        </div>
        <div class="rf-actions">
          <label class="rf-check"><label class="switch"><input id="rfBeta" type="checkbox" ${s.beta ? 'checked' : ''}><span class="slider"></span></label><span>Include beta releases</span></label>
          <div class="row">
            ${btn('rfCheck', s.checking ? 'Checking…' : 'Check now', 'refresh-cw', 'btn-ghost', `data-rf="check" ${s.checking ? 'disabled' : ''}`)}
            ${latest ? `<button class="btn btn-ghost small" type="button" data-rf="url" data-arg="${esc(latest.url)}">${MK.icon('external-link')}Release notes</button>` : ''}
            ${s.installed ? `<button class="btn btn-ghost small" type="button" data-rf="folder">${MK.icon('folder')}Folder</button>` : ''}
          </div>
        </div>
        ${s.installed ? `
        <div class="rf-uninstall">
          <label class="rf-check"><input id="rfKeepData" type="checkbox" checked><span>Keep RustyFiles' settings, history and add-ons</span></label>
          <button class="btn btn-ghost btn-danger small" type="button" data-rf="uninstall" ${busy ? 'disabled' : ''}>${MK.icon('trash')}Uninstall</button>
        </div>` : ''}
      </div>`;
  }

  function renderLook() {
    const el = q('#rfLookCard');
    if (!el) return;
    const s = state;
    const t = s ? s.theme : { available: false, selected: false };
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="palette"></i></span>
          <div><h3>MultiKey look</h3><p>A RustyFiles colour theme that matches the dashboard: white and blue in light mode, black and green in dark mode.</p></div>
        </div>
        <label class="switch"><input id="rfTheme" type="checkbox" ${t.selected ? 'checked' : ''} ${t.available ? '' : 'disabled'}><span class="slider"></span></label>
      </div>
      <div class="card-body">
        <div class="status-line">${MK.icon('info')}<span>${t.available
          ? 'Uses RustyFiles\' own theme folders (Settings › Appearance › Theme folder). Turn off to go back to its colours.'
          : 'Install RustyFiles first.'}</span></div>
      </div>`;
  }

  function renderUse() {
    const el = q('#rfUseCard');
    if (!el) return;
    const s = state || {};
    const can = s.canLaunch;
    const row = (key, title, sub, checked) => `
      <div class="rf-use-row">
        <div class="list-main"><strong>${esc(title)}</strong><span>${esc(sub)}</span></div>
        <label class="switch"><input type="checkbox" data-use="${key}" ${checked ? 'checked' : ''} ${can ? '' : 'disabled'}><span class="slider"></span></label>
      </div>`;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="folder-open"></i></span>
          <div><h3>Use RustyFiles for…</h3><p>Folders opened from these MultiKey tabs go to RustyFiles instead of File Explorer.</p></div>
        </div>
      </div>
      <div class="card-body rf-use">
        ${row('launcher', 'Launcher tab', 'Folder shortcuts and search results', s.useForLauncher)}
        ${row('files', 'Files tab', 'Open folder and Show in folder', s.useForFiles)}
        <div class="status-line">${MK.icon('shield-check')}<span>Only MultiKey changes. Windows' default file manager, Win+E and Explorer's menus stay as they are. Turn off to undo.</span></div>
      </div>`;
  }

  function renderBuild() {
    const el = q('#rfBuildCard');
    if (!el) return;
    const s = state;
    const tools = s && s.tools;
    const b = s ? s.build : { state: 'idle', log: [] };
    const busy = ['downloading', 'extracting', 'building'].includes(b.state);
    let body;
    if (!tools) {
      body = '<div class="list-empty"><span class="spinner"></span> Looking for the Rust toolchain…</div>';
    } else if (!tools.cargo) {
      body = `
        <div class="rf-note">${MK.icon('info')}<span>Building needs Rust 1.95 or newer and the Visual Studio Build Tools with “Desktop development with C++”. Neither cargo nor rustup was found on this PC, so MultiKey installs the official build above instead.</span></div>
        <div class="row">
          <button class="btn btn-ghost small" type="button" data-rf="url" data-arg="https://rustup.rs">${MK.icon('external-link')}Get Rust (rustup.rs)</button>
          <button class="btn btn-ghost small" type="button" data-rf="url" data-arg="https://visualstudio.microsoft.com/visual-cpp-build-tools/">${MK.icon('external-link')}Build Tools</button>
          <button class="btn btn-ghost small" type="button" data-rf="tools">${MK.icon('refresh-cw')}Check again</button>
        </div>`;
    } else {
      const tag = (s.latest && s.latest.tag) || '';
      const log = b.log && b.log.length ? b.log : buildLog;
      body = `
        <div class="rf-kvs">
          <div class="rf-kv"><span>cargo</span><b class="mono">${esc(tools.cargoVersion || tools.cargoPath)}</b></div>
          <div class="rf-kv"><span>rustc</span><b class="mono">${esc(tools.rustcVersion || '?')}</b></div>
          <div class="rf-kv"><span>C++ Build Tools</span><b>${tools.msvc ? 'Found' : 'Not found (needed for one C dependency)'}</b></div>
          <div class="rf-kv"><span>git</span><b>${tools.git ? 'Found' : 'Not found (cargo fetches git dependencies with it)'}</b></div>
        </div>
        ${busy ? `<div class="meter rf-progress"><span style="width:${b.state === 'building' ? 100 : pct(b.progress)}%" class="${b.state === 'building' ? 'rf-indeterminate' : ''}"></span></div>` : ''}
        ${b.state === 'failed' ? `<div class="status-line err">${MK.icon('circle-alert')}<span>${esc(b.error)}</span></div>` : ''}
        ${b.state === 'done' ? `<div class="status-line ok">${MK.icon('circle-check')}<span>Build of ${esc(b.tag)} finished.</span></div>` : ''}
        <pre class="rf-log mono" id="rfLog">${esc(log.slice(-200).join('\n'))}</pre>
        <div class="row">
          ${busy
            ? `<button class="btn btn-ghost small" type="button" data-rf="buildCancel">${MK.icon('x')}Stop</button>`
            : `<button class="btn btn-ghost small" type="button" data-rf="build" ${tag ? '' : 'disabled'}>${MK.icon('wrench')}Build ${esc(tag || '(check for a release first)')}</button>`}
          ${b.state === 'done' ? `<button class="btn btn-primary small" type="button" data-rf="buildInstall">${MK.icon('download')}Install this build</button>` : ''}
        </div>
        ${s.elevated ? `<div class="status-line">${MK.icon('shield-check')}<span>The build runs as your normal user in its own window, never with administrator rights.</span></div>` : ''}`;
    }
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="code"></i></span>
          <div><h3>Build from source</h3><p>Compile the release tag yourself with upstream's own command: <span class="mono">cargo build --release --locked -p rf-app …</span></p></div>
        </div>
      </div>
      <div class="card-body stack">${body}</div>`;
    const logEl = q('#rfLog');
    if (logEl) logEl.scrollTop = logEl.scrollHeight;
  }

  function renderAddons() {
    const box = q('#rfAddons');
    if (!box) return;
    const s = state;
    if (!s) { box.innerHTML = ''; return; }
    if (s.addonsError && !s.addons.length) {
      box.innerHTML = `<div class="list"><div class="list-empty">${esc(s.addonsError)}</div></div>`;
      return;
    }
    if (!s.addons.length) {
      box.innerHTML = '<div class="list"><div class="list-empty"><span class="spinner"></span></div></div>';
      return;
    }
    box.innerHTML = s.addons.map((a) => {
      const busy = a.job.state === 'downloading';
      const installed = !!a.installedVersion;
      const actions = busy
        ? `<div class="meter rf-addon-meter"><span style="width:${pct(a.job.progress)}%"></span></div>`
        : installed
          ? `${a.update ? `<button class="btn btn-primary small" type="button" data-rf="addonInstall" data-arg="${esc(a.id)}">${MK.icon('download')}Update</button>` : ''}
             <button class="btn btn-ghost small" type="button" data-rf="addonOpen" data-arg="${esc(a.id)}" ${!a.windowed && !s.canLaunch ? 'disabled' : ''}>${MK.icon('play')}Open</button>
             <button class="btn btn-ghost btn-danger small rf-icon-btn" type="button" data-rf="addonUninstall" data-arg="${esc(a.id)}" title="Remove">${MK.icon('trash')}</button>`
          : `<button class="btn btn-ghost small" type="button" data-rf="addonInstall" data-arg="${esc(a.id)}">${MK.icon('download')}Install</button>`;
      return `
        <div class="rf-addon">
          <div class="rf-addon-head">
            <span class="list-icon">${MK.icon(a.id === 'hyperdownload' ? 'download' : a.id === 'hypertask' ? 'activity' : a.id === 'inalterm' ? 'terminal' : 'audio-lines')}</span>
            <div class="list-main"><strong>${esc(a.name)}</strong><span>${installed ? `Installed ${esc(a.installedVersion)}` : `${esc(a.version)} · ${MK.formatBytes(a.size)}`}</span></div>
            ${a.experimental ? '<span class="badge warn">Experimental</span>' : ''}
          </div>
          <p class="rf-addon-sub">${esc(/[.!?]$/.test(a.summary.trim()) ? a.summary.trim() : a.summary.trim() + '.')}${a.id === 'hyperdownload' ? ' Opens in RustyFiles’ Downloads page.' : ''}${a.id === 'rustyeq' ? ' Its audio engine asks for administrator rights when you install it from inside rustyeq.' : ''}</p>
          ${a.job.state === 'error' ? `<div class="status-line err">${MK.icon('circle-alert')}<span>${esc(a.job.message)}</span></div>` : ''}
          ${a.job.state === 'done' ? `<div class="status-line ok">${MK.icon('circle-check')}<span>${esc(a.job.message)}</span></div>` : ''}
          <div class="rf-addon-foot">
            <button class="rf-link" type="button" data-rf="url" data-arg="${esc(a.source)}">${MK.icon('github')}Source · MIT</button>
            <div class="row">${actions}</div>
          </div>
        </div>`;
    }).join('');
  }

  function renderAbout() {
    const el = q('#rfAbout');
    if (!el) return;
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="info"></i></span>
          <div><h3>About and credits</h3><p>RustyFiles is made by Özer Güzel (gelenmedya) and released under the MIT licence.</p></div>
        </div>
        <button class="btn btn-ghost small" type="button" data-rf="url" data-arg="${REPO}">${MK.icon('github')}GitHub</button>
      </div>
      <div class="card-body">
        <div class="rf-kvs">
          <div class="rf-kv"><span>Project</span><b><button class="rf-link" type="button" data-rf="url" data-arg="${REPO}">github.com/gelenmedya/rustyfiles</button></b></div>
          <div class="rf-kv"><span>Author</span><b>Özer Güzel (gelenmedya)</b></div>
          <div class="rf-kv"><span>Licence</span><b><button class="rf-link" type="button" data-rf="url" data-arg="${REPO}/blob/main/LICENSE">MIT License · Copyright (c) 2026 Özer Güzel (gelenmedya)</button></b></div>
          <div class="rf-kv"><span>Website</span><b><button class="rf-link" type="button" data-rf="url" data-arg="https://rustyfiles.com">rustyfiles.com</button></b></div>
        </div>
        <div class="rf-note">${MK.icon('shield-check')}<span>This is the official RustyFiles build, downloaded unchanged from the project's GitHub releases (or built by you from its source) and launched by MultiKey Dashboard. MultiKey is not affiliated with the RustyFiles project. Its own settings, updates and features stay inside RustyFiles.</span></div>
      </div>`;
  }

  /* ---------- host messages ---------- */

  MK.on('rustyfiles.state', (p) => {
    const wasInstalled = state && state.canLaunch;
    state = p;
    if (p.build && p.build.log) { buildLog.length = 0; buildLog.push(...p.build.log); }
    render();
    if (root && wasInstalled !== undefined && wasInstalled !== p.canLaunch) send('places');
  });

  MK.on('rustyfiles.places', (p) => {
    places = p;
    renderPlaces();
    if (root) MK.hydrate(root);
  });

  MK.on('rustyfiles.buildLog', (p) => {
    buildLog.push(...(p.lines || []));
    if (buildLog.length > 400) buildLog.splice(0, buildLog.length - 400);
    const logEl = q('#rfLog');
    if (logEl) {
      logEl.textContent = buildLog.slice(-200).join('\n');
      logEl.scrollTop = logEl.scrollHeight;
    }
  });

  /* ---------- view + actions ---------- */

  MK.registerView({
    id: 'rustyfiles',
    title: 'RustyFiles',
    subtitle: 'Fast file manager: install, open folders, add-ons',
    icon: 'rf-logo',
    group: 'apps',
    order: 10,
    mount,
    onShow() { send('watch', { on: true }); },
    onHide() { send('watch', { on: false }); }
  });

  MK.registerActions([
    { type: 'rustyfiles.open', target: '', label: 'Open RustyFiles', icon: 'folder-open', group: 'RustyFiles', description: 'Start RustyFiles or bring it to the front' },
    { type: 'rustyfiles.open', target: 'home', label: 'Home in RustyFiles', icon: 'home', group: 'RustyFiles' },
    { type: 'rustyfiles.open', target: 'downloads', label: 'Downloads in RustyFiles', icon: 'download', group: 'RustyFiles' },
    { type: 'rustyfiles.open', target: 'desktop', label: 'Desktop in RustyFiles', icon: 'monitor', group: 'RustyFiles' },
    { type: 'rustyfiles.open', target: 'documents', label: 'Documents in RustyFiles', icon: 'file-text', group: 'RustyFiles' },
    { type: 'rustyfiles.command', target: 'new-window', label: 'RustyFiles: new window', icon: 'app-window', group: 'RustyFiles' },
    { type: 'rustyfiles.command', target: 'quick-search', label: 'RustyFiles: quick search', icon: 'search', group: 'RustyFiles' },
    { type: 'rustyfiles.command', target: 'downloads', label: 'RustyFiles: downloads (HyperDownload)', icon: 'download', group: 'RustyFiles' },
    { type: 'rustyfiles.open', target: '*', matchAnyTarget: true, hidden: true, label: 'Open folder in RustyFiles', icon: 'folder-open', group: 'RustyFiles', description: 'Target: a folder path, or home, downloads, desktop, documents' }
  ]);
})();
