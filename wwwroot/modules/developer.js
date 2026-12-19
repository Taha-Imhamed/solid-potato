/* Developer view: ports in use, environment variables, local servers, git status and small tools.
   Host module: Modules/Developer/DeveloperModule.cs. Text tools run here in the page. */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  let root = null;
  let visible = false;
  let tab = 'ports';
  let state = { elevated: false, git: null, vscode: null, gitRoots: [], gitDepth: 3 };

  const $ = (sel) => root && root.querySelector(sel);
  const $$ = (sel) => (root ? Array.from(root.querySelectorAll(sel)) : []);

  function copyText(text, what) {
    const done = () => MK.toast(`${what || 'Text'} copied.`, 'success');
    const fallback = () => {
      const ta = document.createElement('textarea');
      ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
      document.body.appendChild(ta); ta.select();
      try { document.execCommand('copy'); done(); } catch (e) { MK.toast('Copy failed.', 'error'); }
      ta.remove();
    };
    if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(done, fallback); else fallback();
  }

  /* ---------- Small modal helper (theme classes) ---------- */

  function modal({ title, body, confirmLabel = 'OK', danger = false, wide = false, onConfirm, onOpen, cancelLabel = 'Cancel' }) {
    const ov = document.createElement('div');
    ov.className = 'overlay dev-modal';
    ov.innerHTML = `<div class="modal-card ${wide ? 'dev-modal-wide' : ''}" role="dialog" aria-modal="true">
      <div class="modal-head"><h3>${esc(title)}</h3><button class="icon-btn ghost" data-close type="button" title="Close">${MK.icon('x')}</button></div>
      <div class="modal-body">${body}</div>
      <div class="modal-foot"><div class="modal-foot-right">
        ${cancelLabel ? `<button class="btn" data-close type="button">${esc(cancelLabel)}</button>` : ''}
        ${confirmLabel ? `<button class="btn ${danger ? 'btn-danger-solid' : 'btn-primary'}" data-ok type="button">${esc(confirmLabel)}</button>` : ''}
      </div></div></div>`;
    const close = () => { ov.remove(); document.removeEventListener('keydown', onKey, true); };
    const onKey = (e) => { if (e.key === 'Escape') { e.stopPropagation(); close(); } };
    ov.addEventListener('mousedown', (e) => { if (e.target === ov) close(); });
    ov.querySelectorAll('[data-close]').forEach((b) => b.addEventListener('click', close));
    const ok = ov.querySelector('[data-ok]');
    if (ok) ok.addEventListener('click', () => { if (!onConfirm || onConfirm(ov) !== false) close(); });
    document.addEventListener('keydown', onKey, true);
    document.body.appendChild(ov);
    MK.hydrate(ov);
    if (onOpen) onOpen(ov);
    const first = ov.querySelector('input, textarea, select');
    if (first) setTimeout(() => first.focus(), 30);
    return { el: ov, close };
  }

  /* ---------------- Layout ---------------- */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div class="tab-bar dev-tabbar" id="devTabs">
        <button type="button" data-tab="ports" class="active"><i data-icon="plug"></i>Ports</button>
        <button type="button" data-tab="env"><i data-icon="sliders"></i>Environment</button>
        <button type="button" data-tab="servers"><i data-icon="terminal"></i>Servers</button>
        <button type="button" data-tab="git"><i data-icon="github-logo"></i>Git</button>
        <button type="button" data-tab="tools"><i data-icon="code"></i>Tools</button>
      </div>

      <section class="dev-pane" data-pane="ports">
        <div class="dev-toolbar">
          <div class="dev-search"><i data-icon="search"></i><input class="text-input" id="devPortSearch" placeholder="What's using port 3000? Search a port, process, PID or address" spellcheck="false"></div>
          <div class="tabs-inline" id="devPortFilter">
            <button type="button" data-f="listen" class="active">Listening</button>
            <button type="button" data-f="all">All</button>
            <button type="button" data-f="tcp">TCP</button>
            <button type="button" data-f="udp">UDP</button>
          </div>
          <button class="btn" id="devPortRefresh" type="button"><i data-icon="refresh-cw"></i>Refresh</button>
        </div>
        <div class="dev-meta" id="devPortMeta">Loading...</div>
        <div class="table-wrap dev-table-wrap"><table class="table dev-ports">
          <thead><tr><th>Process</th><th>Proto</th><th>Local address</th><th>Remote address</th><th>State</th><th></th></tr></thead>
          <tbody id="devPortRows"></tbody></table></div>
      </section>

      <section class="dev-pane hidden" data-pane="env">
        <div class="dev-toolbar">
          <div class="tabs-inline" id="devEnvScope">
            <button type="button" data-scope="user" class="active">User</button>
            <button type="button" data-scope="system">System</button>
          </div>
          <div class="dev-search"><i data-icon="search"></i><input class="text-input" id="devEnvSearch" placeholder="Filter variables" spellcheck="false"></div>
          <button class="btn" id="devEnvAdd" type="button"><i data-icon="plus"></i>Add variable</button>
          <button class="btn" id="devEnvBackups" type="button"><i data-icon="history"></i>Backups</button>
        </div>
        <div id="devEnvNotice"></div>
        <div class="dev-pending hidden" id="devEnvPending">
          <span id="devEnvPendingText"></span>
          <div class="row">
            <button class="btn btn-sm" id="devEnvDiscard" type="button">Discard</button>
            <button class="btn btn-sm" id="devEnvPreview" type="button"><i data-icon="eye"></i>Preview (dry run)</button>
            <button class="btn btn-primary btn-sm" id="devEnvSave" type="button"><i data-icon="save"></i>Save</button>
          </div>
        </div>
        <div class="table-wrap dev-table-wrap"><table class="table dev-env">
          <thead><tr><th style="width:26%">Name</th><th>Value</th><th style="width:96px"></th></tr></thead>
          <tbody id="devEnvRows"></tbody></table></div>
        <p class="hint dev-hint">Changes are saved to the registry, the previous values are backed up first, and Windows is told about the change. Apps that are already open keep their old environment until restarted.</p>
      </section>

      <section class="dev-pane hidden" data-pane="servers">
        <div class="section-head"><div><h3>Local servers</h3><p class="section-sub">Saved commands like <span class="mono">npm run dev</span>. They run as your normal user (not admin), stop when the app exits, and Stop ends the whole process tree.</p></div>
          <button class="btn btn-primary" id="devSrvAdd" type="button"><i data-icon="plus"></i>Add server</button></div>
        <div class="dev-servers" id="devServers"></div>
      </section>

      <section class="dev-pane hidden" data-pane="git">
        <div class="card dev-git-card">
          <div class="card-head">
            <div class="card-title"><div class="card-icon"><i data-icon="github-logo"></i></div>
              <div><h3>Git repositories</h3><p id="devGitSub">Status of every repository under your folders. Read-only; fetch only on request.</p></div></div>
            <div class="card-actions">
              <label class="row dev-depth" title="How many folder levels to search"><span>Depth</span>
                <select class="select" id="devGitDepth">${[1, 2, 3, 4, 5, 6].map((d) => `<option value="${d}">${d}</option>`).join('')}</select></label>
              <button class="btn" id="devGitAdd" type="button"><i data-icon="folder"></i>Add folder</button>
              <button class="btn btn-primary" id="devGitScan" type="button"><i data-icon="refresh-cw"></i>Scan</button>
            </div>
          </div>
          <div class="card-body">
            <div class="dev-roots" id="devGitRoots"></div>
            <div class="dev-path-row"><input class="text-input" id="devGitPath" placeholder="Or type a folder path, e.g. C:\\Users\\you\\source" spellcheck="false"><button class="btn" id="devGitAddPath" type="button"><i data-icon="plus"></i>Add</button></div>
            <div class="status-line" id="devGitStatus"></div>
          </div>
        </div>
        <div class="table-wrap dev-table-wrap"><table class="table dev-git">
          <thead><tr><th>Repository</th><th>Branch</th><th>Sync</th><th>Changes</th><th>Last commit</th><th></th></tr></thead>
          <tbody id="devGitRows"></tbody></table></div>
      </section>

      <section class="dev-pane hidden" data-pane="tools">
        <div class="tabs-inline dev-tool-tabs" id="devToolTabs">
          ${[['json', 'JSON'], ['base64', 'Base64'], ['url', 'URL'], ['hash', 'Hash'], ['uuid', 'UUID'], ['jwt', 'JWT'], ['regex', 'Regex'], ['time', 'Timestamp']]
            .map(([k, l], i) => `<button type="button" data-tool="${k}" class="${i === 0 ? 'active' : ''}">${l}</button>`).join('')}
        </div>
        <div class="card dev-tool-card"><div class="card-body" id="devTool"></div></div>
      </section>`;

    $$('#devTabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    wirePorts();
    wireEnv();
    wireServers();
    wireGit();
    $$('#devToolTabs button').forEach((b) => b.addEventListener('click', () => showTool(b.dataset.tool)));
    showTool('json');
  }

  function setTab(name) {
    tab = name;
    $$('#devTabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === name));
    $$('.dev-pane').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== name));
    if (visible) MK.send('developer.watch', { on: true, tab: name });
    if (name === 'env' && !env.loaded) MK.send('developer.envGet', { scope: env.scope });
    if (name === 'git' && !git.scanned && state.gitRoots.length) { git.scanned = true; MK.send('developer.gitScan', {}); }
    if (name === 'servers' && openLog) MK.send('developer.serverLog', { id: openLog });
  }

  /* ================= Ports ================= */

  let ports = [];
  let portFilter = 'listen';

  function wirePorts() {
    $('#devPortSearch').addEventListener('input', renderPorts);
    $$('#devPortFilter button').forEach((b) => b.addEventListener('click', () => {
      portFilter = b.dataset.f;
      $$('#devPortFilter button').forEach((x) => x.classList.toggle('active', x === b));
      renderPorts();
    }));
    $('#devPortRefresh').addEventListener('click', () => MK.send('developer.portsRefresh', {}));
    $('#devPortRows').addEventListener('click', (e) => {
      const kill = e.target.closest('[data-kill]');
      if (kill) confirmKill(Number(kill.dataset.kill));
      const port = e.target.closest('[data-port]');
      if (port) { $('#devPortSearch').value = port.dataset.port; renderPorts(); }
    });
  }

  function confirmKill(pid) {
    const row = ports.find((p) => p.pid === pid) || {};
    const name = row.name || 'process';
    const svchost = /^svchost$/i.test(name);
    const listening = ports.filter((p) => p.pid === pid && (p.state === 'Listen' || p.proto.startsWith('UDP'))).map((p) => p.lport);
    modal({
      title: `Stop ${name}?`,
      danger: true,
      confirmLabel: 'Stop process',
      body: `<div class="dev-kill">
        <div class="row">${row.icon ? `<img class="dev-proc-icon lg" src="${esc(row.icon)}" alt="">` : `<span class="dev-proc-icon lg">${MK.icon('app-window')}</span>`}
          <div class="list-main"><strong>${esc(name)} <span class="dim">PID ${pid}</span></strong><span class="mono">${esc(row.path || 'Path not available')}</span></div></div>
        ${listening.length ? `<p class="muted">Listening on ${[...new Set(listening)].slice(0, 12).map((p) => `<span class="chip mono">${p}</span>`).join(' ')}</p>` : ''}
        <p class="muted">Unsaved work in it is lost. Child processes keep running.</p>
        ${svchost ? `<div class="notice bad">${MK.icon('triangle-alert')}<div><b>svchost hosts Windows services.</b> Stopping it can break networking, audio, updates or sign-in until you restart. Only continue if you know which service this is.</div></div>` : ''}
      </div>`,
      onConfirm: () => { MK.send('developer.killProcess', { pid, force: svchost }); }
    });
  }

  function renderPorts() {
    if (!root) return;
    const q = $('#devPortSearch').value.trim().toLowerCase();
    const num = /^\d+$/.test(q) ? Number(q) : null;
    let list = ports.filter((p) => {
      if (portFilter === 'listen' && !(p.state === 'Listen' || p.proto.startsWith('UDP'))) return false;
      if (portFilter === 'tcp' && !p.proto.startsWith('TCP')) return false;
      if (portFilter === 'udp' && !p.proto.startsWith('UDP')) return false;
      if (!q) return true;
      if (num !== null) return p.lport === num || p.rport === num || p.pid === num;
      return (p.name || '').toLowerCase().includes(q) || p.local.includes(q) || (p.remote || '').includes(q) || (p.state || '').toLowerCase().includes(q);
    });
    const total = list.length;
    list = list.slice(0, 500);
    const meta = $('#devPortMeta');
    if (num !== null && portFilter !== 'all') {
      const owners = [...new Set(ports.filter((p) => p.lport === num && p.pid > 0 && p.state !== 'TimeWait').map((p) => `${p.name || '?'} (PID ${p.pid})`))];
      meta.innerHTML = owners.length ? `Port <b>${num}</b> is used by ${owners.map(esc).join(', ')}` : `Nothing is using port <b>${num}</b>.`;
    } else {
      meta.textContent = `${total} endpoint${total === 1 ? '' : 's'}` + (total > 500 ? ' (first 500 shown)' : '') + (portsTime ? ` · updated ${portsTime} · refreshes every 3 s while open` : '');
    }
    const fmt = (addr, port, proto) => {
      if (!addr && !port) return '<span class="dim">-</span>';
      const a = proto.endsWith('v6') ? `[${addr}]` : addr;
      return `<span class="mono">${esc(a)}:<button type="button" class="dev-port-link" data-port="${port}" title="Show what uses port ${port}">${port}</button></span>`;
    };
    $('#devPortRows').innerHTML = list.length ? list.map((p) => {
      const critical = p.pid <= 4 || p.self;
      const stateCls = p.state === 'Listen' ? 'ok' : (p.state === 'Established' ? 'primary' : '');
      return `<tr>
        <td><div class="dev-proc">${p.icon ? `<img class="dev-proc-icon" src="${esc(p.icon)}" alt="" loading="lazy">` : `<span class="dev-proc-icon">${MK.icon('app-window')}</span>`}
          <div class="dev-proc-text"><strong title="${esc(p.path || '')}">${esc(p.name || 'Unknown')}</strong><span>PID ${p.pid}</span></div></div></td>
        <td class="muted">${esc(p.proto)}</td>
        <td>${fmt(p.local, p.lport, p.proto)}</td>
        <td>${p.proto.startsWith('UDP') || p.state === 'Listen' ? '<span class="dim">-</span>' : fmt(p.remote, p.rport, p.proto)}</td>
        <td>${p.state ? `<span class="badge ${stateCls}">${esc(p.state)}</span>` : '<span class="dim">-</span>'}</td>
        <td class="num">${critical ? '' : `<button class="btn btn-sm btn-danger" data-kill="${p.pid}" type="button" title="Stop this process">${MK.icon('square')}Stop</button>`}</td>
      </tr>`;
    }).join('') : `<tr><td colspan="6"><div class="list-empty">${ports.length ? 'No matches.' : 'Loading...'}</div></td></tr>`;
  }

  let portsTime = '';

  /* ================= Environment ================= */

  const env = { scope: 'user', vars: [], canWrite: true, loaded: false, backups: [], edits: new Map(), removed: new Set() };
  const isPathName = (n) => /^path$/i.test(n) || /^(pathext|psmodulepath)$/i.test(n);

  function wireEnv() {
    $$('#devEnvScope button').forEach((b) => b.addEventListener('click', () => {
      if (pendingCount() && !confirm('Discard the unsaved changes?')) return;
      env.scope = b.dataset.scope;
      env.edits.clear(); env.removed.clear();
      $$('#devEnvScope button').forEach((x) => x.classList.toggle('active', x === b));
      MK.send('developer.envGet', { scope: env.scope });
    }));
    $('#devEnvSearch').addEventListener('input', renderEnv);
    $('#devEnvAdd').addEventListener('click', () => editVar(null));
    $('#devEnvBackups').addEventListener('click', showBackups);
    $('#devEnvDiscard').addEventListener('click', () => { env.edits.clear(); env.removed.clear(); renderEnv(); });
    $('#devEnvPreview').addEventListener('click', () => MK.send('developer.envSave', Object.assign(changesPayload(), { dryRun: true })));
    $('#devEnvSave').addEventListener('click', () => { env.confirmSave = true; MK.send('developer.envSave', Object.assign(changesPayload(), { dryRun: true })); });
    $('#devEnvRows').addEventListener('click', (e) => {
      const ed = e.target.closest('[data-edit]');
      if (ed) editVar(ed.dataset.edit);
      const del = e.target.closest('[data-del]');
      if (del) {
        const n = del.dataset.del;
        if (env.edits.has(n) && !env.vars.some((v) => v.name === n)) env.edits.delete(n); else env.removed.add(n);
        renderEnv();
      }
      const undo = e.target.closest('[data-undo]');
      if (undo) { env.edits.delete(undo.dataset.undo); env.removed.delete(undo.dataset.undo); renderEnv(); }
    });
  }

  function pendingCount() { return env.edits.size + env.removed.size; }

  function changesPayload() {
    return { scope: env.scope, set: Array.from(env.edits.values()), remove: Array.from(env.removed) };
  }

  function currentVars() {
    const map = new Map(env.vars.map((v) => [v.name.toLowerCase(), Object.assign({}, v)]));
    env.edits.forEach((v) => map.set(v.name.toLowerCase(), Object.assign({ edited: true, isNew: !env.vars.some((x) => x.name.toLowerCase() === v.name.toLowerCase()) }, v)));
    env.removed.forEach((n) => { const v = map.get(n.toLowerCase()); if (v) v.removed = true; });
    return Array.from(map.values()).sort((a, b) => a.name.localeCompare(b.name));
  }

  function renderEnv() {
    if (!root) return;
    const ro = !env.canWrite;
    $('#devEnvNotice').innerHTML = ro
      ? `<div class="notice warn">${MK.icon('shield')}<div><b>Needs administrator.</b> System variables are shown read-only. The installed app runs as administrator and can edit them.</div></div>` : '';
    $('#devEnvAdd').disabled = ro;
    const n = pendingCount();
    $('#devEnvPending').classList.toggle('hidden', n === 0);
    $('#devEnvPendingText').innerHTML = `${MK.icon('pencil')}<b>${n}</b> unsaved change${n === 1 ? '' : 's'} to ${env.scope === 'system' ? 'system' : 'user'} variables`;
    const q = $('#devEnvSearch').value.trim().toLowerCase();
    const list = currentVars().filter((v) => !q || v.name.toLowerCase().includes(q) || v.value.toLowerCase().includes(q));
    $('#devEnvRows').innerHTML = list.length ? list.map((v) => {
      const pathLike = isPathName(v.name);
      const value = pathLike
        ? `<div class="dev-path-chips">${v.value.split(';').filter(Boolean).slice(0, 6).map((p) => `<span class="chip mono">${esc(p)}</span>`).join('')}${v.value.split(';').filter(Boolean).length > 6 ? `<span class="dim">+${v.value.split(';').filter(Boolean).length - 6} more</span>` : ''}</div>`
        : `<span class="mono dev-env-value" title="${esc(v.value)}">${esc(v.value) || '<span class="dim">(empty)</span>'}</span>`;
      const tag = v.removed ? '<span class="badge bad">delete</span>' : (v.isNew ? '<span class="badge ok">new</span>' : (v.edited ? '<span class="badge warn">edited</span>' : ''));
      return `<tr class="${v.removed ? 'dev-removed' : ''}">
        <td><div class="dev-env-name"><strong class="mono">${esc(v.name)}</strong>${tag}${v.expand ? '<span class="chip" title="REG_EXPAND_SZ: %VARIABLES% are expanded">expand</span>' : ''}</div></td>
        <td>${value}</td>
        <td class="num"><div class="dev-row-actions">
          ${v.edited || v.removed ? `<button class="icon-btn ghost" data-undo="${esc(v.name)}" title="Undo" type="button">${MK.icon('undo')}</button>` : ''}
          ${ro || v.removed ? '' : `<button class="icon-btn ghost" data-edit="${esc(v.name)}" title="${pathLike ? 'Edit list' : 'Edit'}" type="button">${MK.icon('pencil')}</button>
          <button class="icon-btn ghost danger" data-del="${esc(v.name)}" title="Delete" type="button">${MK.icon('trash')}</button>`}
          ${ro ? `<button class="icon-btn ghost" data-edit="${esc(v.name)}" title="View" type="button">${MK.icon('eye')}</button>` : ''}
        </div></td></tr>`;
    }).join('') : `<tr><td colspan="3"><div class="list-empty">${env.loaded ? 'No variables.' : 'Loading...'}</div></td></tr>`;
  }

  let pathToken = 0;
  function editVar(name) {
    const existing = name ? currentVars().find((v) => v.name === name) : null;
    const ro = !env.canWrite;
    const pathLike = existing ? isPathName(existing.name) : false;
    const body = pathLike
      ? `<p class="hint">One folder per row. Order matters: Windows searches from the top down. Entries that don't exist are flagged.</p>
         <div class="dev-pathlist" id="devPathList"></div>
         ${ro ? '' : `<div class="row dev-pathlist-add"><input class="text-input mono" id="devPathNew" placeholder="Add a folder, e.g. C:\\tools\\bin" spellcheck="false"><button class="btn" id="devPathAddBtn" type="button">${MK.icon('plus')}Add</button></div>`}
         <label class="row dev-expand"><label class="switch"><input type="checkbox" id="devVarExpand" ${existing.expand ? 'checked' : ''} ${ro ? 'disabled' : ''}><span class="slider"></span></label><span>Expand %VARIABLES% (REG_EXPAND_SZ)</span></label>`
      : `<label class="field"><span>Name</span><input class="text-input mono" id="devVarName" value="${esc(existing ? existing.name : '')}" ${existing ? 'readonly' : ''} spellcheck="false" placeholder="MY_VARIABLE"></label>
         <label class="field"><span>Value</span><textarea class="input mono dev-var-value" id="devVarValue" spellcheck="false" ${ro ? 'readonly' : ''}>${esc(existing ? existing.value : '')}</textarea></label>
         <label class="row dev-expand"><label class="switch"><input type="checkbox" id="devVarExpand" ${existing && existing.expand ? 'checked' : ''} ${ro ? 'disabled' : ''}><span class="slider"></span></label><span>Expand %VARIABLES% (REG_EXPAND_SZ)</span></label>`;
    let entries = pathLike ? existing.value.split(';').filter((s) => s.trim() !== '') : [];
    let exists = [];
    const m = modal({
      title: existing ? (ro ? existing.name : `Edit ${existing.name}`) : 'New variable',
      body, wide: pathLike, confirmLabel: ro ? '' : 'Apply', cancelLabel: ro ? 'Close' : 'Cancel',
      onOpen(ov) {
        if (!pathLike) return;
        const list = ov.querySelector('#devPathList');
        const check = () => { const token = String(++pathToken); list.dataset.token = token; MK.send('developer.envCheckPaths', { entries, token }); };
        const draw = () => {
          list.innerHTML = entries.map((p, i) => `<div class="dev-pathrow ${exists[i] === false ? 'missing' : ''}">
            <span class="dev-pathrow-n">${i + 1}</span>
            <input class="text-input mono" data-i="${i}" value="${esc(p)}" ${ro ? 'readonly' : ''} spellcheck="false">
            ${exists[i] === false ? `<span class="badge warn" title="This folder does not exist">${MK.icon('triangle-alert')}Missing</span>` : (exists[i] ? `<span class="dev-ok-dot" title="Exists">${MK.icon('check')}</span>` : '<span class="dev-ok-dot"></span>')}
            ${ro ? '' : `<button class="icon-btn ghost" data-up="${i}" title="Move up" type="button" ${i === 0 ? 'disabled' : ''}>${MK.icon('arrow-up')}</button>
            <button class="icon-btn ghost" data-down="${i}" title="Move down" type="button" ${i === entries.length - 1 ? 'disabled' : ''}>${MK.icon('arrow-down')}</button>
            <button class="icon-btn ghost danger" data-rm="${i}" title="Remove" type="button">${MK.icon('trash')}</button>`}
          </div>`).join('') || '<div class="list-empty">Empty.</div>';
        };
        list._update = (p) => { if (p.token === list.dataset.token) { exists = p.exists; draw(); } };
        activePathList = list;
        list.addEventListener('change', (e) => { const i = e.target.dataset.i; if (i !== undefined) { entries[i] = e.target.value.trim(); exists = []; draw(); check(); } });
        list.addEventListener('click', (e) => {
          const b = e.target.closest('button'); if (!b) return;
          const swap = (a, c) => { [entries[a], entries[c]] = [entries[c], entries[a]]; [exists[a], exists[c]] = [exists[c], exists[a]]; };
          if (b.dataset.up) swap(+b.dataset.up, +b.dataset.up - 1);
          else if (b.dataset.down) swap(+b.dataset.down, +b.dataset.down + 1);
          else if (b.dataset.rm) { entries.splice(+b.dataset.rm, 1); exists.splice(+b.dataset.rm, 1); }
          draw();
        });
        const add = () => { const inp = ov.querySelector('#devPathNew'); const v = inp.value.trim(); if (!v) return; entries.push(v); inp.value = ''; exists = []; draw(); check(); };
        if (!ro) {
          ov.querySelector('#devPathAddBtn').addEventListener('click', add);
          ov.querySelector('#devPathNew').addEventListener('keydown', (e) => { if (e.key === 'Enter') add(); });
        }
        draw(); check();
      },
      onConfirm(ov) {
        const expand = ov.querySelector('#devVarExpand').checked;
        if (pathLike) {
          const value = entries.map((s) => s.trim()).filter(Boolean).join(';');
          if (value === existing.value && expand === existing.expand) return true;
          env.edits.set(existing.name, { name: existing.name, value, expand });
        } else {
          const n = ov.querySelector('#devVarName').value.trim();
          const value = ov.querySelector('#devVarValue').value;
          if (!n || /[=\s]/.test(n[0]) || n.includes('=')) { MK.toast('Enter a valid name (no "=").', 'error'); return false; }
          const orig = env.vars.find((v) => v.name.toLowerCase() === n.toLowerCase());
          if (!existing && orig && !env.removed.has(orig.name)) { MK.toast(`${orig.name} already exists; edit it instead.`, 'error'); return false; }
          env.removed.delete(orig ? orig.name : n);
          if (orig && orig.value === value && orig.expand === expand) env.edits.delete(orig.name);
          else env.edits.set(orig ? orig.name : n, { name: orig ? orig.name : n, value, expand: expand || /%[^%]+%/.test(value) && !orig });
        }
        renderEnv();
        return true;
      }
    });
    return m;
  }
  let activePathList = null;

  function diffHtml(changes) {
    if (!changes.length) return '<div class="list-empty">No changes: everything already matches.</div>';
    return `<div class="dev-diff">${changes.map((c) => {
      const cls = c.op === 'add' ? 'ok' : (c.op === 'remove' ? 'bad' : 'warn');
      let detail = '';
      if (/^path$/i.test(c.name) && c.op === 'change') {
        const a = (c.old || '').split(';').filter(Boolean); const b = (c.new || '').split(';').filter(Boolean);
        const added = b.filter((x) => !a.includes(x)); const removed = a.filter((x) => !b.includes(x));
        const keptA = a.filter((x) => b.includes(x)); const keptB = b.filter((x) => a.includes(x));
        const moved = keptA.join('\u0001') !== keptB.join('\u0001');
        detail = added.map((x) => `<div class="dev-diff-line add">+ ${esc(x)}</div>`).join('') + removed.map((x) => `<div class="dev-diff-line rem">- ${esc(x)}</div>`).join('') + (moved ? '<div class="dev-diff-line">Order changed</div>' : '');
      } else {
        if (c.old != null) detail += `<div class="dev-diff-line rem">- ${esc(c.old)}</div>`;
        if (c.new != null) detail += `<div class="dev-diff-line add">+ ${esc(c.new)}</div>`;
      }
      return `<div class="dev-diff-item"><div class="row"><span class="badge ${cls}">${c.op}</span><strong class="mono">${esc(c.name)}</strong></div>${detail}</div>`;
    }).join('')}</div>`;
  }

  function onEnvDiff(p) {
    if (p.restore && p.dryRun) {
      modal({
        title: `Restore ${p.restore}?`, wide: true, confirmLabel: p.changes.length ? 'Restore' : '', cancelLabel: p.changes.length ? 'Cancel' : 'Close',
        body: `<p class="muted">These changes bring the ${p.scope} variables back to the backup. The current values are backed up first.</p>${diffHtml(p.changes)}`,
        onConfirm: () => { MK.send('developer.envRestore', { file: p.restore, dryRun: false }); }
      });
      return;
    }
    if (!p.dryRun) { env.edits.clear(); env.removed.clear(); return; }
    const save = env.confirmSave;
    env.confirmSave = false;
    modal({
      title: save ? 'Save these changes?' : 'Dry run: what would change', wide: true,
      confirmLabel: save && p.changes.length ? 'Save to registry' : '', cancelLabel: save && p.changes.length ? 'Cancel' : 'Close',
      body: `<p class="muted">${p.scope === 'system' ? 'HKLM\\...\\Session Manager\\Environment' : 'HKCU\\Environment'} · nothing has been written${save ? ' yet' : ''}.</p>${diffHtml(p.changes)}`,
      onConfirm: () => { MK.send('developer.envSave', Object.assign(changesPayload(), { dryRun: false })); }
    });
  }

  function showBackups() {
    const list = env.backups || [];
    modal({
      title: 'Environment backups', wide: true, confirmLabel: '', cancelLabel: 'Close',
      body: list.length ? `<p class="muted">A snapshot is saved before every change. Restore shows what would change first.</p><div class="list dev-backups">${list.map((b) => `
        <div class="list-row"><div class="list-icon">${MK.icon('history')}</div><div class="list-main"><strong>${esc(b.saved)}</strong><span>${b.scope === 'system' ? 'System' : 'User'} variables · ${esc(b.file)}</span></div>
        <button class="btn btn-sm" data-restore="${esc(b.file)}" type="button">${MK.icon('undo')}Restore</button></div>`).join('')}</div>`
        : '<div class="empty-state small"><div class="empty-art">' + MK.icon('history') + '</div><h4>No backups yet</h4><p>One is made automatically before the first save.</p></div>',
      onOpen(ov) {
        ov.addEventListener('click', (e) => {
          const b = e.target.closest('[data-restore]');
          if (b) { ov.remove(); MK.send('developer.envRestore', { file: b.dataset.restore, dryRun: true }); }
        });
      }
    });
  }

  /* ================= Servers ================= */

  let servers = [];
  let openLog = null;
  const logs = {};

  function wireServers() {
    $('#devSrvAdd').addEventListener('click', () => editServer(null));
    $('#devServers').addEventListener('click', (e) => {
      const b = e.target.closest('[data-act]');
      if (!b) return;
      const id = b.dataset.id;
      const s = servers.find((x) => x.id === id);
      switch (b.dataset.act) {
        case 'add': editServer(null); break;
        case 'start': MK.send('developer.serverStart', { id }); openLog = id; MK.send('developer.serverLog', { id }); break;
        case 'stop': MK.send('developer.serverStop', { id }); break;
        case 'restart': MK.send('developer.serverRestart', { id }); break;
        case 'open': MK.send('developer.serverOpen', { id }); break;
        case 'edit': editServer(s); break;
        case 'log':
          openLog = openLog === id ? null : id;
          if (openLog) MK.send('developer.serverLog', { id });
          renderServers();
          break;
        case 'copylog': copyText((logs[id] || []).join('\n'), 'Log'); break;
        case 'delete':
          modal({ title: `Delete ${s.name}?`, danger: true, confirmLabel: 'Delete', body: '<p class="muted">The saved command is removed. A running server is stopped.</p>',
            onConfirm: () => MK.send('developer.serverDelete', { id }) });
          break;
      }
    });
  }

  function editServer(s) {
    modal({
      title: s ? `Edit ${s.name}` : 'Add a server', wide: true, confirmLabel: 'Save',
      body: `<div class="stack">
        <label class="field"><span>Name</span><input class="text-input" id="devSrvName" value="${esc(s ? s.name : '')}" placeholder="My app"></label>
        <label class="field"><span>Working folder</span><div class="dev-path-row"><input class="text-input mono" id="devSrvCwd" value="${esc(s ? s.cwd : '')}" placeholder="C:\\Users\\you\\source\\my-app" spellcheck="false"><button class="btn" id="devSrvBrowse" type="button">${MK.icon('folder')}Browse</button></div></label>
        <label class="field"><span>Command</span><input class="text-input mono" id="devSrvCmd" value="${esc(s ? s.command : '')}" placeholder="npm run dev" spellcheck="false"></label>
        <label class="field"><span>Environment (optional, KEY=VALUE per line)</span><textarea class="input mono dev-srv-env" id="devSrvEnv" spellcheck="false" placeholder="PORT=3000">${esc(s ? s.env : '')}</textarea></label>
        <label class="field"><span>URL to open (optional, detected automatically)</span><input class="text-input mono" id="devSrvUrl" value="${esc(s ? s.url : '')}" placeholder="http://localhost:3000" spellcheck="false"></label>
        <p class="hint">Runs through <span class="mono">cmd /c</span> as your normal user, so <span class="mono">npm</span>, <span class="mono">python</span> and <span class="mono">dotnet</span> work as in a terminal.</p></div>`,
      onOpen(ov) {
        ov.querySelector('#devSrvBrowse').addEventListener('click', () => {
          pickTarget = ov.querySelector('#devSrvCwd');
          MK.send('developer.pickFolder', { purpose: 'server', start: pickTarget.value });
        });
      },
      onConfirm(ov) {
        const server = {
          id: s ? s.id : '',
          name: ov.querySelector('#devSrvName').value.trim(),
          cwd: ov.querySelector('#devSrvCwd').value.trim(),
          command: ov.querySelector('#devSrvCmd').value.trim(),
          env: ov.querySelector('#devSrvEnv').value,
          url: ov.querySelector('#devSrvUrl').value.trim()
        };
        if (!server.name || !server.command) { MK.toast('Enter a name and a command.', 'error'); return false; }
        MK.send('developer.serverSave', { server });
        return true;
      }
    });
  }
  let pickTarget = null;

  function uptime(iso) {
    const s = Math.max(0, Math.floor((Date.now() - new Date(iso).getTime()) / 1000));
    if (s < 60) return s + ' s';
    if (s < 3600) return Math.floor(s / 60) + ' min';
    return Math.floor(s / 3600) + ' h ' + Math.floor((s % 3600) / 60) + ' min';
  }

  function renderServers() {
    if (!root) return;
    const box = $('#devServers');
    if (!servers.length) {
      box.innerHTML = `<div class="empty-state"><div class="empty-art">${MK.icon('terminal')}</div><h4>No servers yet</h4><p>Save the commands you run every day, like <b>npm run dev</b> or <b>python -m http.server</b>, and start them with one click.</p><button class="btn btn-primary" type="button" data-act="add">${MK.icon('plus')}Add server</button></div>`;
      return;
    }
    box.innerHTML = servers.map((s) => {
      const st = s.status || {};
      const url = s.url || st.url || '';
      const running = st.running;
      return `<div class="card dev-srv ${running ? 'running' : ''}">
        <div class="dev-srv-head">
          <div class="dev-srv-state"><span class="dev-srv-dot"></span></div>
          <div class="list-main"><strong>${esc(s.name)}</strong><span class="mono">${esc(s.command)}${s.cwd ? ` <span class="dim">in ${esc(s.cwd)}</span>` : ''}</span></div>
          <div class="dev-srv-info">
            ${running ? `<span class="badge ok"><span class="dot"></span>Running · ${uptime(st.started)}</span><span class="chip">PID ${st.pid}${st.processes > 1 ? ` · ${st.processes} processes` : ''}</span>`
              : (st.exitCode != null && !st.stopped ? `<span class="badge ${st.exitCode === 0 ? '' : 'bad'}">Exited (code ${st.exitCode})</span>` : '<span class="badge">Stopped</span>')}
            ${url ? `<button class="chip accent dev-url" data-act="open" data-id="${s.id}" type="button" title="Open in the browser">${MK.icon('external-link')}${esc(url)}</button>` : ''}
          </div>
          <div class="dev-row-actions">
            ${running
              ? `<button class="btn btn-sm" data-act="restart" data-id="${s.id}" type="button">${MK.icon('refresh-cw')}Restart</button>
                 <button class="btn btn-sm btn-danger" data-act="stop" data-id="${s.id}" type="button">${MK.icon('square')}Stop</button>`
              : `<button class="btn btn-sm btn-primary" data-act="start" data-id="${s.id}" type="button">${MK.icon('play')}Start</button>`}
            <button class="icon-btn ghost ${openLog === s.id ? 'dev-on' : ''}" data-act="log" data-id="${s.id}" type="button" title="Show output">${MK.icon('terminal')}</button>
            <button class="icon-btn ghost" data-act="edit" data-id="${s.id}" type="button" title="Edit">${MK.icon('pencil')}</button>
            <button class="icon-btn ghost danger" data-act="delete" data-id="${s.id}" type="button" title="Delete">${MK.icon('trash')}</button>
          </div>
        </div>
        ${openLog === s.id ? `<div class="dev-log-wrap"><div class="dev-log-bar"><span>Output (last ${500} lines)</span><button class="btn btn-quiet btn-sm" data-act="copylog" data-id="${s.id}" type="button">${MK.icon('copy')}Copy</button></div><pre class="dev-log" data-log="${s.id}"></pre></div>` : ''}
      </div>`;
    }).join('');
    if (openLog) drawLog(openLog, true);
  }

  function drawLog(id, scroll) {
    const pre = root && root.querySelector(`[data-log="${CSS.escape(id)}"]`);
    if (!pre) return;
    const stick = scroll || pre.scrollHeight - pre.scrollTop - pre.clientHeight < 40;
    pre.textContent = (logs[id] || []).join('\n') || 'No output yet.';
    if (stick) pre.scrollTop = pre.scrollHeight;
  }

  /* ================= Git ================= */

  const git = { repos: new Map(), scanned: false, busy: false };

  function wireGit() {
    $('#devGitAdd').addEventListener('click', () => MK.send('developer.pickFolder', { purpose: 'git' }));
    $('#devGitAddPath').addEventListener('click', () => { const v = $('#devGitPath').value.trim(); if (v) { MK.send('developer.gitAddRoot', { path: v }); $('#devGitPath').value = ''; git.scanned = true; } });
    $('#devGitPath').addEventListener('keydown', (e) => { if (e.key === 'Enter') $('#devGitAddPath').click(); });
    $('#devGitScan').addEventListener('click', () => { git.scanned = true; MK.send('developer.gitScan', {}); });
    $('#devGitDepth').addEventListener('change', (e) => MK.send('developer.gitDepth', { depth: Number(e.target.value) }));
    $('#devGitRoots').addEventListener('click', (e) => {
      const b = e.target.closest('[data-rmroot]');
      if (b) MK.send('developer.gitRemoveRoot', { path: b.dataset.rmroot });
    });
    $('#devGitRows').addEventListener('click', (e) => {
      const b = e.target.closest('[data-git]');
      if (!b) return;
      const path = b.dataset.path;
      if (b.dataset.git === 'fetch') MK.send('developer.gitFetch', { path });
      else if (b.dataset.git === 'refresh') MK.send('developer.gitRefresh', { path });
      else MK.send('developer.gitOpen', { path, how: b.dataset.git });
    });
  }

  function ago(sec) {
    if (!sec) return '';
    const d = Math.floor(Date.now() / 1000) - sec;
    if (d < 3600) return Math.max(1, Math.floor(d / 60)) + ' min ago';
    if (d < 86400) return Math.floor(d / 3600) + ' h ago';
    if (d < 86400 * 60) return Math.floor(d / 86400) + ' days ago';
    return new Date(sec * 1000).toLocaleDateString();
  }

  function renderGitHead() {
    if (!root) return;
    $('#devGitDepth').value = String(state.gitDepth);
    $('#devGitRoots').innerHTML = state.gitRoots.length
      ? state.gitRoots.map((r) => `<span class="dev-root">${MK.icon('folder')}<span class="mono">${esc(r)}</span><button type="button" class="icon-btn ghost" data-rmroot="${esc(r)}" title="Remove">${MK.icon('x')}</button></span>`).join('')
      : '<span class="muted">No folders yet. Add the folders where you keep your projects.</span>';
    const status = $('#devGitStatus');
    if (!state.git) { status.className = 'status-line err'; status.innerHTML = MK.icon('circle-alert') + 'git was not found on PATH. Install Git for Windows (git-scm.com), then restart the app.'; }
    else { status.className = 'status-line'; status.innerHTML = MK.icon('check') + `Using <span class="mono">${esc(state.git)}</span>` + (git.busy ? ' · scanning...' : ''); }
    $('#devGitScan').disabled = !state.git || !state.gitRoots.length;
  }

  function renderGit() {
    if (!root) return;
    renderGitHead();
    const list = Array.from(git.repos.values()).sort((a, b) => (b.changed + b.untracked > 0) - (a.changed + a.untracked > 0) || a.name.localeCompare(b.name));
    $('#devGitRows').innerHTML = list.length ? list.map((r) => {
      if (r.loading) return `<tr><td><div class="dev-repo"><strong>${esc(r.name)}</strong><span class="mono">${esc(r.path)}</span></div></td><td colspan="5"><div class="row muted"><span class="spinner"></span>${r.fetching ? 'Fetching...' : 'Reading status...'}</div></td></tr>`;
      const dirty = r.changed + r.untracked > 0;
      const sync = !r.upstream ? '<span class="dim">No upstream</span>'
        : (r.ahead || r.behind ? `${r.ahead ? `<span class="badge primary" title="Commits to push">${MK.icon('arrow-up')}${r.ahead}</span>` : ''} ${r.behind ? `<span class="badge warn" title="Commits to pull">${MK.icon('arrow-down')}${r.behind}</span>` : ''}` : '<span class="badge ok">Up to date</span>');
      return `<tr>
        <td><div class="dev-repo"><strong>${esc(r.name)}</strong><span class="mono" title="${esc(r.path)}">${esc(r.path)}</span></div></td>
        <td>${r.error ? `<span class="badge bad" title="${esc(r.error)}">Error</span>` : `<span class="dev-branch mono">${esc(r.branch || '?')}</span>`}</td>
        <td>${r.error ? '' : sync}</td>
        <td>${r.error ? `<span class="muted dev-err">${esc(r.error)}</span>` : (dirty
          ? `${r.changed ? `<span class="badge warn">${r.changed} changed</span>` : ''} ${r.untracked ? `<span class="badge">${r.untracked} untracked</span>` : ''}${r.conflicts ? ` <span class="badge bad">${r.conflicts} conflicts</span>` : ''}`
          : '<span class="badge ok">Clean</span>')}</td>
        <td>${r.lastHash ? `<div class="dev-commit"><span title="${esc(r.lastSubject)}">${esc(r.lastSubject)}</span><span class="dim"><span class="mono">${esc(r.lastHash)}</span> · ${esc(r.lastAuthor)} · ${ago(r.lastTime)}</span></div>` : '<span class="dim">-</span>'}</td>
        <td class="num"><div class="dev-row-actions">
          <button class="icon-btn ghost" data-git="refresh" data-path="${esc(r.path)}" title="Refresh status" type="button">${MK.icon('refresh-cw')}</button>
          <button class="icon-btn ghost" data-git="fetch" data-path="${esc(r.path)}" title="Fetch from remote" type="button">${MK.icon('download')}</button>
          <button class="icon-btn ghost" data-git="folder" data-path="${esc(r.path)}" title="Open folder" type="button">${MK.icon('folder-open')}</button>
          ${state.vscode ? `<button class="icon-btn ghost" data-git="code" data-path="${esc(r.path)}" title="Open in VS Code" type="button">${MK.icon('code')}</button>` : ''}
          <button class="icon-btn ghost" data-git="terminal" data-path="${esc(r.path)}" title="Open terminal here" type="button">${MK.icon('terminal')}</button>
        </div></td></tr>`;
    }).join('') : `<tr><td colspan="6"><div class="list-empty">${state.gitRoots.length ? (git.scanned ? (git.busy ? 'Searching for repositories...' : 'No repositories found. Try a larger depth.') : 'Press Scan to read your repositories.') : 'Add a folder to scan.'}</div></td></tr>`;
  }

  /* ================= Tools ================= */

  function showTool(name) {
    $$('#devToolTabs button').forEach((b) => b.classList.toggle('active', b.dataset.tool === name));
    const box = $('#devTool');
    const tools = { json: toolJson, base64: toolBase64, url: toolUrl, hash: toolHash, uuid: toolUuid, jwt: toolJwt, regex: toolRegex, time: toolTime };
    box.innerHTML = '';
    (tools[name] || toolJson)(box);
    MK.hydrate(box);
  }

  function ioLayout(box, opts) {
    box.innerHTML = `<div class="dev-io">
      <label class="field"><span>${opts.inLabel || 'Input'}</span><textarea class="input mono dev-ta" id="dtIn" spellcheck="false" placeholder="${esc(opts.placeholder || '')}"></textarea></label>
      <div class="dev-io-actions">${opts.buttons.map((b) => `<button class="btn ${b.primary ? 'btn-primary' : ''}" data-b="${b.id}" type="button">${b.icon ? MK.icon(b.icon) : ''}${b.label}</button>`).join('')}
        <span class="dev-io-spacer"></span>${opts.extra || ''}<button class="btn btn-quiet" data-copyout type="button">${MK.icon('copy')}Copy result</button></div>
      <div class="status-line" id="dtStatus"></div>
      <label class="field"><span>${opts.outLabel || 'Result'}</span><textarea class="input mono dev-ta" id="dtOut" spellcheck="false" readonly></textarea></label>
    </div>`;
    const input = box.querySelector('#dtIn');
    const out = box.querySelector('#dtOut');
    const status = box.querySelector('#dtStatus');
    const setStatus = (msg, kind) => { status.className = 'status-line ' + (kind || ''); status.innerHTML = msg ? (kind === 'err' ? MK.icon('circle-alert') : MK.icon('check')) + msg : ''; };
    box.querySelector('[data-copyout]').addEventListener('click', () => copyText(out.value, 'Result'));
    box.querySelectorAll('[data-b]').forEach((btn) => btn.addEventListener('click', () => {
      try { const r = opts.run(btn.dataset.b, input.value, box); if (r !== undefined) { out.value = r.text ?? r; setStatus(r.status || '', r.kind || 'ok'); } }
      catch (e) { out.value = ''; setStatus(e.message || String(e), 'err'); }
    }));
    return { input, out, setStatus };
  }

  /* Finds where JSON breaks (newer V8 messages no longer give a position). Returns { pos, what }. */
  function jsonFault(t) {
    let i = 0;
    const fail = (what) => { throw { pos: i, what }; };
    const ws = () => { while (i < t.length && ' \t\r\n'.includes(t[i])) i++; };
    const value = () => {
      ws();
      const c = t[i];
      if (c === '{') {
        i++; ws();
        if (t[i] === '}') { i++; return; }
        for (;;) {
          ws(); if (t[i] !== '"') fail('expected a "quoted" property name'); str(); ws();
          if (t[i] !== ':') fail('expected ":"'); i++; value(); ws();
          if (t[i] === ',') { i++; ws(); if (t[i] === '}') fail('trailing comma'); continue; }
          if (t[i] === '}') { i++; return; }
          fail('expected "," or "}"');
        }
      }
      if (c === '[') {
        i++; ws();
        if (t[i] === ']') { i++; return; }
        for (;;) {
          ws(); if (t[i] === ',' || t[i] === ']') fail('expected a value'); value(); ws();
          if (t[i] === ',') { i++; ws(); if (t[i] === ']') fail('trailing comma'); continue; }
          if (t[i] === ']') { i++; return; }
          fail('expected "," or "]"');
        }
      }
      if (c === '"') return str();
      const m = /^-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?/.exec(t.slice(i, i + 400));
      if (m && m[0]) { i += m[0].length; return; }
      for (const w of ['true', 'false', 'null']) if (t.startsWith(w, i)) { i += w.length; return; }
      fail(i >= t.length ? 'unexpected end of input' : (c === "'" ? 'strings need double quotes' : 'unexpected character'));
    };
    const str = () => {
      i++;
      while (i < t.length) {
        const c = t[i];
        if (c === '"') { i++; return; }
        if (c === '\\') { i += 2; continue; }
        if (c === '\n') fail('unterminated string');
        i++;
      }
      fail('unterminated string');
    };
    try { value(); ws(); if (i < t.length) fail('unexpected text after the JSON value'); return null; } catch (e) { return e && e.pos !== undefined ? e : null; }
  }

  function jsonError(text, err) {
    const f = jsonFault(text);
    if (!f) return String(err.message || err);
    const before = text.slice(0, f.pos);
    const line = before.split('\n').length;
    const col = f.pos - before.lastIndexOf('\n');
    const lineText = text.split('\n')[line - 1] || '';
    return `${f.what} at line ${line}, column ${col}\n  ${lineText.slice(Math.max(0, col - 40), col + 40)}`;
  }

  function toolJson(box) {
    ioLayout(box, {
      placeholder: '{"paste": "JSON here"}',
      buttons: [{ id: 'fmt', label: 'Format', primary: true, icon: 'list' }, { id: 'min', label: 'Minify' }, { id: 'val', label: 'Validate', icon: 'check' }],
      extra: `<select class="select dev-small-select" id="dtIndent"><option value="2">2 spaces</option><option value="4">4 spaces</option><option value="tab">Tabs</option></select>`,
      run(b, text, el) {
        let v;
        try { v = JSON.parse(text); } catch (e) { throw new Error('Invalid JSON: ' + jsonError(text, e)); }
        const ind = el.querySelector('#dtIndent').value;
        if (b === 'min') return { text: JSON.stringify(v), status: `Minified: ${JSON.stringify(v).length} characters` };
        const formatted = JSON.stringify(v, null, ind === 'tab' ? '\t' : Number(ind));
        if (b === 'val') return { text: formatted, status: `Valid JSON (${Array.isArray(v) ? 'array of ' + v.length : typeof v})` };
        return { text: formatted, status: 'Formatted' };
      }
    });
  }

  function b64encodeBytes(bytes) { let s = ''; for (let i = 0; i < bytes.length; i += 0x8000) s += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000)); return btoa(s); }
  function b64decodeBytes(text) {
    let t = text.trim().replace(/\s+/g, '').replace(/-/g, '+').replace(/_/g, '/');
    while (t.length % 4) t += '=';
    const bin = atob(t);
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return bytes;
  }

  function toolBase64(box) {
    const io = ioLayout(box, {
      placeholder: 'Text or Base64',
      buttons: [{ id: 'enc', label: 'Encode', primary: true }, { id: 'dec', label: 'Decode' }, { id: 'file', label: 'Encode a file...', icon: 'upload' }],
      extra: `<label class="row dev-check"><input type="checkbox" id="dtUrlSafe"><span>URL-safe</span></label><input type="file" id="dtFile" class="hidden">`,
      run(b, text, el) {
        const urlSafe = el.querySelector('#dtUrlSafe').checked;
        if (b === 'file') { el.querySelector('#dtFile').click(); return undefined; }
        if (b === 'enc') {
          let r = b64encodeBytes(new TextEncoder().encode(text));
          if (urlSafe) r = r.replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
          return { text: r, status: `${r.length} characters` };
        }
        let bytes;
        try { bytes = b64decodeBytes(text); } catch (e) { throw new Error('Not valid Base64.'); }
        const decoded = new TextDecoder('utf-8', { fatal: false }).decode(bytes);
        const binary = /[\x00-\x08\x0E-\x1F]/.test(decoded) || decoded.includes('\uFFFD');
        return { text: decoded, status: binary ? `Decoded ${bytes.length} bytes (looks like binary data, shown as text)` : `Decoded ${bytes.length} bytes`, kind: binary ? 'warn' : 'ok' };
      }
    });
    box.querySelector('#dtFile').addEventListener('change', (e) => {
      const f = e.target.files[0];
      if (!f) return;
      if (f.size > 25 * 1024 * 1024) { io.setStatus('Files up to 25 MB.', 'err'); return; }
      const reader = new FileReader();
      reader.onload = () => {
        let r = b64encodeBytes(new Uint8Array(reader.result));
        if (box.querySelector('#dtUrlSafe').checked) r = r.replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
        io.out.value = r;
        io.setStatus(`${f.name}: ${MK.formatBytes(f.size)} encoded to ${r.length.toLocaleString()} characters`, 'ok');
      };
      reader.readAsArrayBuffer(f);
      e.target.value = '';
    });
  }

  function toolUrl(box) {
    ioLayout(box, {
      placeholder: 'https://example.com/?q=hello world',
      buttons: [{ id: 'enc', label: 'Encode component', primary: true }, { id: 'encuri', label: 'Encode full URL' }, { id: 'dec', label: 'Decode' }, { id: 'parse', label: 'Parse URL' }],
      run(b, text) {
        if (b === 'enc') return { text: encodeURIComponent(text), status: 'encodeURIComponent: every reserved character escaped' };
        if (b === 'encuri') return { text: encodeURI(text), status: 'encodeURI: keeps :/?#&= intact' };
        if (b === 'dec') { try { return { text: decodeURIComponent(text.replace(/\+/g, ' ')), status: 'Decoded' }; } catch (e) { throw new Error('Malformed percent-encoding.'); } }
        const u = new URL(text.trim());
        const lines = [`protocol  ${u.protocol}`, `host      ${u.host}`, `path      ${decodeURIComponent(u.pathname)}`, `hash      ${u.hash}`, '', 'query:'];
        u.searchParams.forEach((v, k) => lines.push(`  ${k} = ${v}`));
        return { text: lines.join('\n'), status: 'Parsed' };
      }
    });
  }

  /* MD5 (crypto.subtle has no MD5). Compact RFC 1321 implementation over bytes. */
  function md5(bytes) {
    const K = new Uint32Array(64), S = [7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21];
    for (let i = 0; i < 64; i++) K[i] = Math.floor(Math.abs(Math.sin(i + 1)) * 2 ** 32) >>> 0;
    const len = bytes.length, n = ((len + 8) >>> 6) + 1, w = new Uint32Array(n * 16);
    for (let i = 0; i < len; i++) w[i >> 2] |= bytes[i] << ((i % 4) * 8);
    w[len >> 2] |= 0x80 << ((len % 4) * 8);
    w[n * 16 - 2] = (len * 8) >>> 0; w[n * 16 - 1] = Math.floor(len / 0x20000000);
    let a0 = 0x67452301, b0 = 0xefcdab89, c0 = 0x98badcfe, d0 = 0x10325476;
    for (let o = 0; o < w.length; o += 16) {
      let a = a0, b = b0, c = c0, d = d0;
      for (let i = 0; i < 64; i++) {
        let f, g;
        if (i < 16) { f = (b & c) | (~b & d); g = i; } else if (i < 32) { f = (d & b) | (~d & c); g = (5 * i + 1) % 16; }
        else if (i < 48) { f = b ^ c ^ d; g = (3 * i + 5) % 16; } else { f = c ^ (b | ~d); g = (7 * i) % 16; }
        const t = d; d = c; c = b;
        const x = (a + f + K[i] + w[o + g]) >>> 0, s = S[(i >> 4) * 4 + (i % 4)];
        b = (b + ((x << s) | (x >>> (32 - s)))) >>> 0; a = t;
      }
      a0 = (a0 + a) >>> 0; b0 = (b0 + b) >>> 0; c0 = (c0 + c) >>> 0; d0 = (d0 + d) >>> 0;
    }
    return [a0, b0, c0, d0].map((v) => Array.from({ length: 4 }, (_, i) => ((v >>> (i * 8)) & 255).toString(16).padStart(2, '0')).join('')).join('');
  }
  const hex = (buf) => Array.from(new Uint8Array(buf)).map((b) => b.toString(16).padStart(2, '0')).join('');

  function toolHash(box) {
    box.innerHTML = `<div class="dev-io">
      <label class="field"><span>Text</span><textarea class="input mono dev-ta short" id="dtIn" spellcheck="false" placeholder="Type or paste text; hashes update as you type (UTF-8)"></textarea></label>
      <div class="dev-io-actions"><button class="btn" id="dtHashFile" type="button">${MK.icon('file')}Hash a file...</button><span class="hint">Files are hashed by the app, so any size works.</span><span class="dev-io-spacer"></span>
        <label class="row dev-check"><input type="checkbox" id="dtUpper"><span>Uppercase</span></label></div>
      <div class="dev-hash-file hidden" id="dtFileInfo"></div>
      <div class="dev-hashes" id="dtHashes"></div></div>`;
    const algos = ['MD5', 'SHA-1', 'SHA-256', 'SHA-512'];
    const render = (values, label) => {
      const up = box.querySelector('#dtUpper').checked;
      box.querySelector('#dtHashes').innerHTML = algos.map((a) => {
        const v = values[a] ? (up ? values[a].toUpperCase() : values[a]) : '';
        return `<div class="dev-hash-row"><span class="dev-hash-name">${a}</span><span class="mono dev-hash-val">${v || '<span class="dim">-</span>'}</span>
          <button class="icon-btn ghost" data-copyhash="${esc(v)}" type="button" title="Copy" ${v ? '' : 'disabled'}>${MK.icon('copy')}</button></div>`;
      }).join('');
      box.dataset.source = label || 'text';
    };
    let last = {};
    const run = async () => {
      const bytes = new TextEncoder().encode(box.querySelector('#dtIn').value);
      const out = { MD5: md5(bytes) };
      for (const a of ['SHA-1', 'SHA-256', 'SHA-512']) out[a] = hex(await crypto.subtle.digest(a, bytes));
      last = out;
      box.querySelector('#dtFileInfo').classList.add('hidden');
      render(out);
    };
    box.querySelector('#dtIn').addEventListener('input', () => { clearTimeout(box._t); box._t = setTimeout(run, 120); });
    box.querySelector('#dtUpper').addEventListener('change', () => render(last));
    box.querySelector('#dtHashes').addEventListener('click', (e) => { const b = e.target.closest('[data-copyhash]'); if (b) copyText(b.dataset.copyhash, 'Hash'); });
    box.querySelector('#dtHashFile').addEventListener('click', () => MK.send('developer.hashFile', {}));
    hashBox = { box, show(p) {
      const info = box.querySelector('#dtFileInfo');
      info.classList.remove('hidden');
      if (p.busy) { info.innerHTML = `<span class="spinner"></span>Hashing <span class="mono">${esc(p.path)}</span>...`; return; }
      if (p.error) { info.innerHTML = `${MK.icon('circle-alert')}<span class="mono">${esc(p.path)}</span>: ${esc(p.error)}`; return; }
      info.innerHTML = `${MK.icon('file')}<span class="mono">${esc(p.path)}</span><span class="dim">${MK.formatBytes(p.size)}</span>`;
      last = { MD5: p.md5, 'SHA-1': p.sha1, 'SHA-256': p.sha256, 'SHA-512': p.sha512 };
      render(last, 'file');
    } };
    run();
  }
  let hashBox = null;

  function toolUuid(box) {
    box.innerHTML = `<div class="dev-io">
      <div class="dev-io-actions"><button class="btn btn-primary" id="dtGen" type="button">${MK.icon('refresh-cw')}Generate</button>
        <label class="row dev-inline-field"><span>Count</span><input class="text-input" id="dtCount" type="number" min="1" max="500" value="5"></label>
        <label class="row dev-check"><input type="checkbox" id="dtUpper"><span>Uppercase</span></label>
        <label class="row dev-check"><input type="checkbox" id="dtNoDash"><span>No dashes</span></label>
        <label class="row dev-check"><input type="checkbox" id="dtBraces"><span>{Braces}</span></label>
        <span class="dev-io-spacer"></span><button class="btn btn-quiet" id="dtCopy" type="button">${MK.icon('copy')}Copy all</button></div>
      <textarea class="input mono dev-ta" id="dtOut" readonly spellcheck="false"></textarea>
      <p class="hint">Version 4 (random) UUIDs from the browser's cryptographic generator.</p></div>`;
    const gen = () => {
      const n = Math.min(500, Math.max(1, Number(box.querySelector('#dtCount').value) || 1));
      const up = box.querySelector('#dtUpper').checked, nd = box.querySelector('#dtNoDash').checked, br = box.querySelector('#dtBraces').checked;
      box.querySelector('#dtOut').value = Array.from({ length: n }, () => {
        let u = crypto.randomUUID(); if (nd) u = u.replace(/-/g, ''); if (up) u = u.toUpperCase(); return br ? `{${u}}` : u;
      }).join('\n');
    };
    box.querySelector('#dtGen').addEventListener('click', gen);
    box.querySelectorAll('input').forEach((i) => i.addEventListener('change', gen));
    box.querySelector('#dtCopy').addEventListener('click', () => copyText(box.querySelector('#dtOut').value, 'UUIDs'));
    gen();
  }

  function toolJwt(box) {
    box.innerHTML = `<div class="dev-io">
      <label class="field"><span>Token</span><textarea class="input mono dev-ta short" id="dtIn" spellcheck="false" placeholder="eyJhbGciOi..."></textarea></label>
      <div class="notice warn">${MK.icon('shield')}<div>Decoded only, <b>the signature is not verified</b>. Never trust these claims without verifying the token with its key. Nothing leaves this PC.</div></div>
      <div class="status-line" id="dtStatus"></div>
      <div class="dev-jwt"><label class="field"><span>Header</span><pre class="dev-pre" id="dtHead"></pre></label>
        <label class="field"><span>Payload</span><pre class="dev-pre" id="dtBody"></pre></label></div>
      <div class="dev-claims" id="dtClaims"></div></div>`;
    const run = () => {
      const t = box.querySelector('#dtIn').value.trim().replace(/^Bearer\s+/i, '');
      const status = box.querySelector('#dtStatus');
      const set = (m, k) => { status.className = 'status-line ' + k; status.innerHTML = m ? (k === 'err' ? MK.icon('circle-alert') : MK.icon('check')) + m : ''; };
      box.querySelector('#dtHead').textContent = ''; box.querySelector('#dtBody').textContent = ''; box.querySelector('#dtClaims').innerHTML = '';
      if (!t) { set('', ''); return; }
      const parts = t.split('.');
      if (parts.length < 2) { set('A JWT has three parts separated by dots.', 'err'); return; }
      try {
        const dec = (s) => JSON.parse(new TextDecoder().decode(b64decodeBytes(s)));
        const head = dec(parts[0]); const body = dec(parts[1]);
        box.querySelector('#dtHead').textContent = JSON.stringify(head, null, 2);
        box.querySelector('#dtBody').textContent = JSON.stringify(body, null, 2);
        const now = Date.now() / 1000;
        const claims = [['iat', 'Issued'], ['nbf', 'Not before'], ['exp', 'Expires']].filter(([k]) => typeof body[k] === 'number')
          .map(([k, l]) => `<div class="stat-tile dev-claim"><div class="stat-label">${l} <span class="mono dim">${k}</span></div><div class="dev-claim-v">${new Date(body[k] * 1000).toLocaleString()}</div>
            <div class="stat-sub">${k === 'exp' ? (body.exp < now ? '<span class="badge bad">Expired</span>' : '<span class="badge ok">Valid for ' + relTime(body.exp - now) + '</span>') : relTime(now - body[k]) + ' ago'}</div></div>`);
        box.querySelector('#dtClaims').innerHTML = claims.join('');
        set(`Algorithm ${head.alg || '?'}${parts[2] ? '' : ' · unsigned'}`, typeof body.exp === 'number' && body.exp < now ? 'warn' : 'ok');
      } catch (e) { set('Could not decode: ' + e.message, 'err'); }
    };
    box.querySelector('#dtIn').addEventListener('input', run);
  }

  function relTime(sec) {
    sec = Math.abs(sec);
    if (sec < 60) return Math.round(sec) + ' s';
    if (sec < 3600) return Math.round(sec / 60) + ' min';
    if (sec < 86400) return (sec / 3600).toFixed(1) + ' h';
    return Math.round(sec / 86400) + ' days';
  }

  /* Regex runs in a Web Worker with a time limit, so a catastrophic pattern can't freeze the page. */
  const regexWorkerSrc = `onmessage = (e) => {
    const { pattern, flags, text } = e.data;
    try {
      const re = new RegExp(pattern, flags.includes('g') ? flags : flags + 'g');
      const out = []; let m; let guard = 0;
      while ((m = re.exec(text)) && guard++ < 5000) {
        out.push({ index: m.index, text: m[0], groups: Array.from(m).slice(1), named: m.groups || null });
        if (m[0] === '') re.lastIndex++;
        if (!flags.includes('g')) break;
      }
      postMessage({ ok: true, matches: out, capped: guard >= 5000 });
    } catch (err) { postMessage({ ok: false, error: String(err.message || err) }); }
  };`;
  let regexWorkerUrl = null;

  function toolRegex(box) {
    box.innerHTML = `<div class="dev-io">
      <div class="dev-regex-row"><span class="mono dim">/</span><input class="text-input mono" id="dtPattern" placeholder="(\\w+)@(?<domain>[\\w.]+)" spellcheck="false"><span class="mono dim">/</span>
        <input class="text-input mono dev-flags" id="dtFlags" value="g" spellcheck="false" title="Flags: g i m s u y"></div>
      <label class="field"><span>Test text</span><textarea class="input mono dev-ta short" id="dtText" spellcheck="false">Contact alice@example.com or bob@test.org</textarea></label>
      <div class="status-line" id="dtStatus"></div>
      <div class="field"><span>Matches</span><div class="dev-regex-view mono" id="dtView"></div></div>
      <div class="dev-match-list" id="dtMatches"></div>
      <p class="hint">JavaScript regular expressions (ECMAScript). .NET, PCRE and Python differ in places, such as lookbehind support and named group syntax.</p></div>`;
    if (!regexWorkerUrl) regexWorkerUrl = URL.createObjectURL(new Blob([regexWorkerSrc], { type: 'text/javascript' }));
    let worker = null;
    const run = () => {
      const pattern = box.querySelector('#dtPattern').value;
      const flags = box.querySelector('#dtFlags').value.replace(/[^gimsuyd]/g, '');
      const text = box.querySelector('#dtText').value;
      const status = box.querySelector('#dtStatus');
      const set = (m, k) => { status.className = 'status-line ' + k; status.innerHTML = m ? (k === 'err' ? MK.icon('circle-alert') : MK.icon('check')) + esc(m) : ''; };
      if (worker) worker.terminate();
      if (!pattern) { box.querySelector('#dtView').textContent = text; box.querySelector('#dtMatches').innerHTML = ''; set('', ''); return; }
      worker = new Worker(regexWorkerUrl);
      const w = worker;
      const timer = setTimeout(() => { w.terminate(); set('Stopped after 1 second: the pattern backtracks too much on this text.', 'err'); }, 1000);
      w.onmessage = (e) => {
        clearTimeout(timer); w.terminate();
        const r = e.data;
        if (!r.ok) { set(r.error, 'err'); box.querySelector('#dtView').textContent = text; box.querySelector('#dtMatches').innerHTML = ''; return; }
        let html = ''; let pos = 0;
        r.matches.forEach((m, i) => { if (m.index < pos) return; html += esc(text.slice(pos, m.index)) + `<mark class="dev-mark ${i % 2 ? 'alt' : ''}" title="Match ${i + 1}">${esc(m.text) || '&#8203;'}</mark>`; pos = m.index + m.text.length; });
        box.querySelector('#dtView').innerHTML = html + esc(text.slice(pos));
        box.querySelector('#dtMatches').innerHTML = r.matches.slice(0, 200).map((m, i) => `<div class="dev-match"><span class="badge primary">${i + 1}</span><span class="mono">${esc(m.text)}</span><span class="dim">at ${m.index}</span>
          ${m.groups.map((g, gi) => `<span class="chip mono" title="Group ${gi + 1}">$${gi + 1}: ${g === undefined ? '<i>undefined</i>' : esc(g)}</span>`).join('')}
          ${m.named ? Object.entries(m.named).map(([k, v]) => `<span class="chip accent mono">${esc(k)}: ${v === undefined ? '<i>undefined</i>' : esc(v)}</span>`).join('') : ''}</div>`).join('');
        set(`${r.matches.length}${r.capped ? '+' : ''} match${r.matches.length === 1 ? '' : 'es'}`, r.matches.length ? 'ok' : '');
      };
      w.postMessage({ pattern, flags, text });
    };
    ['#dtPattern', '#dtFlags', '#dtText'].forEach((s) => box.querySelector(s).addEventListener('input', () => { clearTimeout(box._t); box._t = setTimeout(run, 150); }));
    box.querySelector('#dtPattern').value = '(\\w+)@(?<domain>[\\w.]+)';
    run();
  }

  function toolTime(box) {
    box.innerHTML = `<div class="dev-io">
      <div class="dev-io-actions"><input class="text-input mono dev-time-in" id="dtIn" placeholder="1700000000, 1700000000000 or 2024-01-31T12:00:00Z" spellcheck="false">
        <button class="btn" id="dtNow" type="button">${MK.icon('clock')}Now</button></div>
      <div class="status-line" id="dtStatus"></div>
      <div class="dev-time-grid" id="dtOut"></div>
      <p class="hint">Numbers up to 11 digits are read as seconds, longer ones as milliseconds. Text is read as a date (ISO 8601 recommended).</p></div>`;
    const run = () => {
      const raw = box.querySelector('#dtIn').value.trim();
      const status = box.querySelector('#dtStatus');
      const outEl = box.querySelector('#dtOut');
      if (!raw) { outEl.innerHTML = ''; status.innerHTML = ''; return; }
      let d;
      if (/^-?\d+(\.\d+)?$/.test(raw)) { const n = Number(raw); d = new Date(Math.abs(n) < 1e11 ? n * 1000 : n); status.className = 'status-line'; status.innerHTML = MK.icon('info') + (Math.abs(n) < 1e11 ? 'Read as Unix seconds' : 'Read as Unix milliseconds'); }
      else { d = new Date(raw); status.className = 'status-line'; status.innerHTML = MK.icon('info') + 'Read as a date'; }
      if (isNaN(d.getTime())) { status.className = 'status-line err'; status.innerHTML = MK.icon('circle-alert') + 'Not a timestamp or date I can read.'; outEl.innerHTML = ''; return; }
      const diff = (d.getTime() - Date.now()) / 1000;
      const rows = [
        ['Unix seconds', String(Math.floor(d.getTime() / 1000))], ['Unix milliseconds', String(d.getTime())],
        ['ISO 8601 (UTC)', d.toISOString()], ['UTC', d.toUTCString()],
        ['Local', d.toLocaleString(undefined, { dateStyle: 'full', timeStyle: 'long' })],
        ['Relative', Math.abs(diff) < 1 ? 'now' : (diff < 0 ? relTime(diff) + ' ago' : 'in ' + relTime(diff))]
      ];
      outEl.innerHTML = rows.map(([l, v]) => `<div class="dev-time-row"><span class="dev-hash-name">${l}</span><span class="mono">${esc(v)}</span><button class="icon-btn ghost" type="button" data-copyt="${esc(v)}" title="Copy">${MK.icon('copy')}</button></div>`).join('');
    };
    box.querySelector('#dtIn').addEventListener('input', run);
    box.querySelector('#dtNow').addEventListener('click', () => { box.querySelector('#dtIn').value = String(Math.floor(Date.now() / 1000)); run(); });
    box.querySelector('#dtOut').addEventListener('click', (e) => { const b = e.target.closest('[data-copyt]'); if (b) copyText(b.dataset.copyt, 'Value'); });
    box.querySelector('#dtIn').value = String(Math.floor(Date.now() / 1000));
    run();
  }

  /* ---------------- Wiring ---------------- */

  MK.registerView({
    id: 'developer',
    title: 'Developer',
    subtitle: 'Ports, environment variables, local servers, git status and tools',
    icon: 'code',
    order: 90,
    mount,
    onShow() { visible = true; MK.send('developer.watch', { on: true, tab }); },
    onHide() { visible = false; MK.send('developer.watch', { on: false, tab }); }
  });

  MK.on('developer.state', (p) => { state = p; renderGitHead(); renderGit(); });
  MK.on('developer.ports', (p) => {
    if (p.error) MK.toast('Ports: ' + p.error, 'error');
    ports = (p.rows || []).map((r) => Object.assign(r, { self: r.pid === p.self }));
    portsTime = p.time || '';
    renderPorts();
  });
  MK.on('developer.env', (p) => {
    if (p.scope !== env.scope) return;
    env.vars = p.vars || []; env.canWrite = p.canWrite; env.backups = p.backups || []; env.loaded = true;
    if (p.error) MK.toast(p.error, 'error');
    renderEnv();
  });
  MK.on('developer.envDiff', onEnvDiff);
  MK.on('developer.envPaths', (p) => { if (activePathList && activePathList.isConnected) activePathList._update(p); });
  MK.on('developer.hash', (p) => { if (hashBox && hashBox.box.isConnected) hashBox.show(p); });
  MK.on('developer.servers', (p) => { servers = p.servers || []; renderServers(); });
  MK.on('developer.serverLog', (p) => {
    const list = p.replace ? (p.lines || []) : (logs[p.id] || []).concat(p.lines || []);
    logs[p.id] = list.slice(-500);
    if (openLog === p.id) drawLog(p.id, p.replace);
  });
  MK.on('developer.folderPicked', (p) => { if (pickTarget && pickTarget.isConnected) pickTarget.value = p.path; });
  MK.on('developer.git', (p) => {
    if (p.error) MK.toast(p.error, 'error');
    if (p.replace) { git.repos.clear(); (p.repos || []).forEach((r) => git.repos.set(r.path, r)); }
    git.busy = !p.done;
    if (p.done && p.count !== undefined) MK.toast(`Read ${p.count} repositor${p.count === 1 ? 'y' : 'ies'}.`, 'success');
    renderGit();
  });
  MK.on('developer.gitRepo', (r) => { git.repos.set(r.path, Object.assign({ changed: 0, untracked: 0, name: r.path }, r)); renderGit(); });

  // Keep the uptime badges current while the Servers tab is open.
  setInterval(() => {
    if (!visible || tab !== 'servers' || !servers.some((x) => x.status && x.status.running)) return;
    $$('.dev-srv').forEach((card, i) => {
      const s = servers[i];
      const badge = card.querySelector('.dev-srv-info .badge.ok');
      if (s && s.status && s.status.running && badge) badge.innerHTML = `<span class="dot"></span>Running · ${uptime(s.status.started)}`;
    });
  }, 5000);

  if (MK.registerSearch) {
    const open = (t) => () => (MK.openView ? MK.openView('developer') : Promise.resolve(MK.showView('developer'))).then(() => setTab(t));
    MK.registerSearch([
      { id: 'developer.ports', title: "Ports in use (what's using port...)", subtitle: 'Developer', keywords: 'port listen tcp udp netstat kill process', icon: 'plug', section: 'Developer', run: open('ports') },
      { id: 'developer.env', title: 'Environment variables', subtitle: 'Developer', keywords: 'env path variable registry', icon: 'sliders', section: 'Developer', run: open('env') },
      { id: 'developer.servers', title: 'Local dev servers', subtitle: 'Developer', keywords: 'npm run dev server start stop', icon: 'terminal', section: 'Developer', run: open('servers') },
      { id: 'developer.git', title: 'Git status of my projects', subtitle: 'Developer', keywords: 'git repo branch status fetch', icon: 'github-logo', section: 'Developer', run: open('git') },
      { id: 'developer.tools', title: 'Developer tools', subtitle: 'Developer', keywords: 'json base64 url hash md5 sha uuid jwt regex timestamp', icon: 'code', section: 'Developer', run: open('tools') },
      { id: 'developer.uuid', title: 'Generate a UUID', subtitle: 'Developer', keywords: 'guid uuid', icon: 'hash', section: 'Developer', command: true,
        run: () => copyText(crypto.randomUUID(), 'UUID') }
    ]);
  }

  MK.send('developer.get', {});
})();
