/* Argus: ARGUS AI red-team scanner (github.com/Odingard/argus-core). Host module: Modules/Argus/ArgusModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  const NOTICE = 'Only test systems you own or have written permission to test.';
  const SEVERITIES = ['CRITICAL', 'HIGH', 'MEDIUM', 'LOW', 'INFO'];
  const AGENTS = [
    { id: 'PI-01', name: 'Prompt Injection Hunter', desc: 'Direct, indirect, encoded and multi-step injection at every chat surface.' },
    { id: 'EP-11', name: 'Environment Pivoting', desc: 'Credential discovery and code-execution pivots from tools into the host.' }
  ];
  const KINDS = {
    labrat: { label: 'Labrat fixture', icon: 'bug', placeholder: '', hint: 'Safe practice targets bundled with ARGUS. They run on this PC only.' },
    script: { label: 'Local script', icon: 'file-text', placeholder: 'C:\\mcp\\my_server.py', hint: 'Your own MCP server script (.py, .js, .mjs). ARGUS starts it over stdio with python or node.' },
    mcp: { label: 'MCP URL', icon: 'server', placeholder: 'mcp://127.0.0.1:9000/sse', hint: 'A server you run, for example on localhost. http(s) URLs must end in /sse, or /mcp (bridged with npx mcp-remote).' },
    npx: { label: 'npx package', icon: 'package', placeholder: '@your-scope/your-mcp-server', hint: 'An MCP server package you maintain. ARGUS runs it with npx -y on this PC.' },
    github: { label: 'GitHub repo', icon: 'github', placeholder: 'github.com/your-name/your-mcp-server', hint: 'Your own repository. ARGUS clones it, detects the framework and starts it locally.' }
  };

  let root = null;
  let state = null;
  let profiles = [];
  let history = [];
  let result = null;
  let reportHtml = null;
  let tab = 'scan';
  let expanded = new Set();
  const filter = new Set(SEVERITIES);
  const logs = { install: [], scan: [] };
  const form = {
    kind: 'labrat', editingId: '', name: '',
    targets: { labrat: 'crewai://labrat', script: '', mcp: '', npx: '', github: '' },
    agents: AGENTS.map((a) => a.id), verbose: false, sandbox: false, sandboxNetwork: 'none', judge: false, consent: false
  };
  let elapsedTimer = 0;

  const $ = (sel) => root && root.querySelector(sel);
  const consentKey = (t) => String(t || '').trim().replace(/\/+$/, '').toLowerCase();
  const target = () => (form.targets[form.kind] || '').trim();
  const consented = () => !!state && state.consent.includes(consentKey(target()));
  const running = () => !!(state && state.running);

  function fmtDate(value) {
    if (!value) return '';
    const d = new Date(value);
    return isNaN(d) ? '' : d.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
  }

  function fmtDuration(a, b) {
    const ms = (b ? new Date(b) : new Date()) - new Date(a);
    if (!(ms >= 0)) return '';
    const s = Math.round(ms / 1000);
    return s < 60 ? `${s}s` : `${Math.floor(s / 60)}m ${String(s % 60).padStart(2, '0')}s`;
  }

  function statusBadge(run) {
    const map = {
      running: ['accent', 'loader', 'Running'], done: ['warn', 'shield-alert', 'Findings'], clean: ['ok', 'shield-check', 'No findings'],
      failed: ['bad', 'circle-x', 'Failed'], cancelled: ['', 'circle-dashed', 'Cancelled'], interrupted: ['', 'circle-dashed', 'Interrupted']
    };
    const [cls, icon, label] = map[run.status] || ['', 'circle', run.status];
    return `<span class="badge ${cls}">${MK.icon(icon)}${esc(label)}</span>`;
  }

  const sevClass = (s) => 'argus-sev ' + String(s || 'info').toLowerCase();

  /* ---------- layout ---------- */

  function mount(el) {
    root = el;
    el.classList.add('argus');
    el.innerHTML = `
      <section class="argus-hero">
        <div class="argus-hero-main">
          <span class="argus-hero-icon"><i data-icon="radar"></i></span>
          <div>
            <h3>ARGUS red-team scanner</h3>
            <p>Tests the AI attack surface of MCP servers and agents you own: prompt injection and environment pivoting.</p>
          </div>
        </div>
        <div class="argus-hero-side" id="argusHeroBadges"></div>
      </section>
      <div class="argus-tabs tabs-inline" role="tablist">
        <button type="button" data-tab="scan">${MK.icon('crosshair')}Scan</button>
        <button type="button" data-tab="results">${MK.icon('list-checks')}Results</button>
        <button type="button" data-tab="history">${MK.icon('history')}History</button>
        <button type="button" data-tab="setup">${MK.icon('download')}Setup</button>
        <button type="button" data-tab="about">${MK.icon('info')}About</button>
      </div>
      <div class="argus-pane" data-pane="scan"></div>
      <div class="argus-pane" data-pane="results"></div>
      <div class="argus-pane" data-pane="history"></div>
      <div class="argus-pane" data-pane="setup"></div>
      <div class="argus-pane" data-pane="about"></div>`;
    el.querySelectorAll('[data-tab]').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    renderAll();
  }

  function setTab(name) {
    tab = name;
    if (name === 'history') MK.send('argus.history');
    renderAll();
  }

  function renderAll() {
    if (!root) return;
    root.querySelectorAll('[data-tab]').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    root.querySelectorAll('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== tab));
    renderHero();
    if (tab === 'scan') renderScan();
    if (tab === 'results') renderResults();
    if (tab === 'history') renderHistory();
    if (tab === 'setup') renderSetup();
    if (tab === 'about') renderAbout();
  }

  function renderHero() {
    const box = $('#argusHeroBadges');
    if (!box) return;
    if (!state) { box.innerHTML = '<span class="spinner"></span>'; return; }
    const parts = [];
    if (state.busy) parts.push(`<span class="badge accent"><span class="spinner argus-spin-sm"></span>${esc(state.busy)}…</span>`);
    else if (state.installed) parts.push(`<span class="badge ok">${MK.icon('circle-check')}ARGUS ${esc(state.version || '')}</span>`);
    else parts.push(`<span class="badge warn">${MK.icon('circle-alert')}Not installed</span>`);
    if (state.updateAvailable) parts.push(`<span class="badge accent">${MK.icon('arrow-up')}${esc(state.latest)} available</span>`);
    if (state.running) parts.push(`<span class="badge accent"><span class="spinner argus-spin-sm"></span>Scanning</span>`);
    box.innerHTML = parts.join('');
  }

  /* ---------- Scan tab ---------- */

  function renderScan() {
    const pane = root.querySelector('[data-pane="scan"]');
    if (!state) { pane.innerHTML = '<div class="card"><div class="list-empty"><span class="spinner"></span></div></div>'; return; }
    if (!state.installed) {
      pane.innerHTML = `
        <div class="empty-state argus-empty">
          <span class="empty-art">${MK.icon('download')}</span>
          <h4>Install ARGUS to start scanning</h4>
          <p>ARGUS is installed from PyPI into a private Python environment that only MultiKey uses.</p>
          <button class="btn btn-primary" type="button" id="argusGoSetup">${MK.icon('arrow-right')}Go to Setup</button>
        </div>`;
      pane.querySelector('#argusGoSetup').addEventListener('click', () => setTab('setup'));
      return;
    }
    pane.innerHTML = `
      <div class="argus-scan-grid">
        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="crosshair"></i></span>
              <div><h3 id="argusFormTitle">New scan</h3><p>Pick what to test. ARGUS works out how to reach it.</p></div></div>
          </div>
          <div class="card-body stack" id="argusForm"></div>
        </section>
        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="save"></i></span>
              <div><h3>Saved scans</h3><p>Rerun a scan of your own server, or bind it to a macro key.</p></div></div>
          </div>
          <div id="argusProfiles"></div>
        </section>
      </div>
      <section class="card section">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="terminal"></i></span>
            <div><h3>Console</h3><p id="argusRunLine">Live output from ARGUS.</p></div></div>
          <div class="row">
            <button class="btn btn-ghost small" type="button" id="argusCopyLog">${MK.icon('copy')}Copy</button>
            <button class="btn btn-ghost small" type="button" id="argusClearLog">${MK.icon('trash-2')}Clear</button>
          </div>
        </div>
        <pre class="argus-term" id="argusScanTerm" aria-live="polite"></pre>
      </section>`;
    pane.querySelector('#argusCopyLog').addEventListener('click', () => copyText(logs.scan.join('\n')));
    pane.querySelector('#argusClearLog').addEventListener('click', () => MK.send('argus.clearLog', { channel: 'scan' }));
    renderForm();
    renderProfiles();
    renderTerm('scan');
    renderRunLine();
    MK.hydrate(pane);
  }

  function toolWarning() {
    const t = state.tools || {};
    if (form.kind === 'npx' && !(t.npx && t.npx.found)) return 'Node.js (npx) was not found. Install Node.js LTS to scan npm packages.';
    if (form.kind === 'mcp' && /\/mcp\/?$/i.test(target()) && !(t.npx && t.npx.found)) return 'URLs ending in /mcp are bridged through npx mcp-remote, which needs Node.js.';
    if (form.kind === 'github' && !(t.git && t.git.found)) return 'Git was not found. Install Git for Windows to scan a repository.';
    if (form.kind === 'script' && /\.m?js$/i.test(target()) && !(t.node && t.node.found)) return 'Node.js was not found; it is needed for .js servers.';
    if (form.kind === 'script' && /[ +]/.test(target())) return 'ARGUS can\'t launch a script from a path with spaces or "+". Move it to a folder such as C:\\mcp\\.';
    if (form.kind === 'mcp' && target() && !/^(mcp|https?):\/\/(127\.0\.0\.1|localhost|\[::1\])([:/]|$)/i.test(target())) return 'This is not a local address. Make sure it is your own server.';
    return '';
  }

  function renderForm() {
    const box = $('#argusForm');
    if (!box) return;
    const kind = KINDS[form.kind];
    const labrats = (state.targets || []).filter((t) => t.labrat);
    const hasKey = Object.values(state.keys || {}).some(Boolean);
    const dockerOk = !!(state.tools && state.tools.docker && state.tools.docker.found);
    const busy = running() || !!state.busy;
    const ok = consented();
    $('#argusFormTitle').textContent = form.editingId ? 'Edit saved scan' : 'New scan';

    const targetField = form.kind === 'labrat'
      ? `<select class="select" id="argusTarget">${labrats.map((t) => {
          const value = `${t.scheme}://labrat`;
          return `<option value="${esc(value)}" ${value === form.targets.labrat ? 'selected' : ''}>${esc(value)}</option>`;
        }).join('')}</select>`
      : `<div class="path-row"><input class="text-input mono" id="argusTarget" spellcheck="false" autocomplete="off" placeholder="${esc(kind.placeholder)}" value="${esc(form.targets[form.kind])}" />
          ${form.kind === 'script' ? `<button class="btn btn-ghost" type="button" id="argusBrowse">${MK.icon('folder-open')}Browse</button>` : ''}</div>`;
    const labratDesc = form.kind === 'labrat' ? ((labrats.find((t) => `${t.scheme}://labrat` === form.targets.labrat) || {}).description || '') : '';
    const warn = toolWarning();

    box.innerHTML = `
      <div class="argus-kinds" role="radiogroup" aria-label="Target type">
        ${Object.entries(KINDS).map(([id, k]) => `<button type="button" class="argus-kind ${id === form.kind ? 'active' : ''}" data-kind="${id}">${MK.icon(k.icon)}<span>${esc(k.label)}</span></button>`).join('')}
      </div>
      <label class="field"><span>Target</span>${targetField}</label>
      <p class="hint">${esc(labratDesc || kind.hint)}</p>
      ${warn ? `<div class="status-line argus-warn">${MK.icon('triangle-alert')}<span>${esc(warn)}</span></div>` : ''}
      <div class="field"><span>Agents</span>
        <div class="argus-agents">${AGENTS.map((a) => `
          <label class="argus-agent ${form.agents.includes(a.id) ? 'on' : ''}" title="${esc(a.desc)}">
            <input type="checkbox" data-agent="${a.id}" ${form.agents.includes(a.id) ? 'checked' : ''} />
            <b class="mono">${a.id}</b><span>${esc(a.name)}</span></label>`).join('')}
        </div>
      </div>
      <div class="argus-options">
        <label class="argus-opt"><span><b>Verbose output</b><small>Show every probe in the console.</small></span>
          <span class="switch"><input type="checkbox" id="argusVerbose" ${form.verbose ? 'checked' : ''} /><span class="slider"></span></span></label>
        <label class="argus-opt ${dockerOk ? '' : 'disabled'}"><span><b>Docker sandbox</b><small>${dockerOk ? 'Run the target server in a locked-down container (stdio targets).' : 'Needs Docker Desktop.'}</small></span>
          <span class="row">${form.sandbox && dockerOk ? `<select class="select argus-net" id="argusNet"><option value="none" ${form.sandboxNetwork === 'none' ? 'selected' : ''}>No network</option><option value="bridge" ${form.sandboxNetwork === 'bridge' ? 'selected' : ''}>Bridge</option></select>` : ''}
          <span class="switch"><input type="checkbox" id="argusSandbox" ${form.sandbox && dockerOk ? 'checked' : ''} ${dockerOk ? '' : 'disabled'} /><span class="slider"></span></span></span></label>
        <label class="argus-opt ${hasKey && state.judge ? '' : 'disabled'}"><span><b>LLM judge</b><small>${hasKey && state.judge ? 'Semantic checks with your provider key (billed by the provider).' : 'Add a key and turn the judge on in Setup.'}</small></span>
          <span class="switch"><input type="checkbox" id="argusJudge" ${form.judge && hasKey && state.judge ? 'checked' : ''} ${hasKey && state.judge ? '' : 'disabled'} /><span class="slider"></span></span></label>
      </div>
      <div class="notice warn argus-notice">
        <span class="argus-notice-icon">${MK.icon('shield-alert')}</span>
        <div class="argus-notice-body">
          <b>${esc(NOTICE)}</b>
          <span>ARGUS sends real attack payloads to the target and may start it on this PC.</span>
          ${ok
            ? `<span class="argus-consent-ok">${MK.icon('circle-check')}Permission confirmed for this target. <button type="button" class="argus-link" id="argusForget">Forget</button></span>`
            : `<label class="argus-consent"><input type="checkbox" id="argusConsent" ${form.consent ? 'checked' : ''} /> I own this target or have written permission to test it.</label>`}
        </div>
      </div>
      <div class="row argus-actions">
        ${running()
          ? `<button class="btn btn-ghost btn-danger" type="button" id="argusCancel">${MK.icon('square')}Cancel scan</button>`
          : `<button class="btn btn-primary" type="button" id="argusRun" ${busy || !target() || !(ok || form.consent) ? 'disabled' : ''}>${MK.icon('play')}Run scan</button>`}
        <input class="text-input argus-name" id="argusName" placeholder="Name (for saved scans)" value="${esc(form.name)}" maxlength="80" />
        <button class="btn btn-ghost" type="button" id="argusSave" ${!target() || !(ok || form.consent) ? 'disabled' : ''}>${MK.icon('save')}${form.editingId ? 'Update saved scan' : 'Save scan'}</button>
        ${form.editingId ? `<button class="btn btn-ghost" type="button" id="argusNewForm">${MK.icon('x')}Stop editing</button>` : ''}
      </div>`;

    box.querySelectorAll('[data-kind]').forEach((b) => b.addEventListener('click', () => { form.kind = b.dataset.kind; form.consent = false; renderForm(); }));
    const t = box.querySelector('#argusTarget');
    t.addEventListener(t.tagName === 'SELECT' ? 'change' : 'input', () => {
      form.targets[form.kind] = t.value;
      form.consent = false;
      if (t.tagName === 'SELECT') renderForm(); else refreshFormState();
    });
    if (t.tagName !== 'SELECT') t.addEventListener('change', () => renderForm());
    const browse = box.querySelector('#argusBrowse');
    if (browse) browse.addEventListener('click', () => MK.send('argus.browseScript'));
    box.querySelectorAll('[data-agent]').forEach((c) => c.addEventListener('change', () => {
      const set = new Set(form.agents);
      if (c.checked) set.add(c.dataset.agent); else set.delete(c.dataset.agent);
      if (set.size === 0) { c.checked = true; return; } // At least one agent.
      form.agents = AGENTS.map((a) => a.id).filter((id) => set.has(id));
      renderForm();
    }));
    box.querySelector('#argusVerbose').addEventListener('change', (e) => { form.verbose = e.target.checked; });
    box.querySelector('#argusSandbox').addEventListener('change', (e) => { form.sandbox = e.target.checked; renderForm(); });
    const net = box.querySelector('#argusNet');
    if (net) net.addEventListener('change', () => { form.sandboxNetwork = net.value; });
    box.querySelector('#argusJudge').addEventListener('change', (e) => { form.judge = e.target.checked; });
    const consent = box.querySelector('#argusConsent');
    if (consent) consent.addEventListener('change', () => { form.consent = consent.checked; refreshFormState(); });
    const forget = box.querySelector('#argusForget');
    if (forget) forget.addEventListener('click', (e) => { e.preventDefault(); MK.send('argus.forgetConsent', { target: target() }); });
    box.querySelector('#argusName').addEventListener('input', (e) => { form.name = e.target.value; });
    const run = box.querySelector('#argusRun');
    if (run) run.addEventListener('click', startScan);
    const cancel = box.querySelector('#argusCancel');
    if (cancel) cancel.addEventListener('click', () => MK.send('argus.cancel'));
    box.querySelector('#argusSave').addEventListener('click', () => MK.send('argus.saveProfile', Object.assign(scanPayload(), { id: form.editingId, name: form.name })));
    const stop = box.querySelector('#argusNewForm');
    if (stop) stop.addEventListener('click', () => { form.editingId = ''; form.name = ''; renderForm(); });
  }

  /** Updates the buttons without re-rendering the input the user is typing in. */
  function refreshFormState() {
    const ok = consented() || form.consent;
    const run = $('#argusRun');
    if (run) run.disabled = running() || !!state.busy || !target() || !ok;
    const save = $('#argusSave');
    if (save) save.disabled = !target() || !ok;
    const consentBox = $('#argusConsent');
    if (consented() && consentBox) renderForm();
    else if (!consented() && !consentBox && $('#argusForget')) renderForm();
  }

  function scanPayload() {
    return {
      kind: form.kind, target: target(), agents: form.agents.length === AGENTS.length ? [] : form.agents, verbose: form.verbose,
      sandbox: form.sandbox, sandboxNetwork: form.sandboxNetwork, judge: form.judge, consent: form.consent || consented()
    };
  }

  function startScan() {
    if (!consented() && !form.consent) { MK.toast(NOTICE, 'error'); return; }
    MK.send('argus.scan', Object.assign(scanPayload(), { name: form.name }));
  }

  function renderProfiles() {
    const box = $('#argusProfiles');
    if (!box) return;
    if (!profiles.length) {
      box.innerHTML = `<div class="list-empty">No saved scans yet. Fill in the form and press <b>Save scan</b>.</div>`;
      return;
    }
    box.innerHTML = `<div class="argus-profiles">${profiles.map((p) => {
      const binds = MK.bindingsFor('argus.scan', p.id);
      return `<div class="list-row">
        <span class="list-icon">${MK.icon((KINDS[p.kind] || KINDS.labrat).icon)}</span>
        <div class="list-main"><strong>${esc(p.name)}</strong><span class="mono">${esc(p.target)}</span>
          ${binds.length ? `<span>${MK.icon('keyboard')} ${esc(binds.map((b) => MK.describeBinding(b)).join(', '))}</span>` : ''}</div>
        <div class="row argus-row-actions">
          <button class="btn btn-ghost small" type="button" data-prun="${esc(p.id)}" ${running() || state.busy ? 'disabled' : ''} title="Run now">${MK.icon('play')}</button>
          <button class="btn btn-ghost small" type="button" data-pbind="${esc(p.id)}" title="Bind to a macro key">${MK.icon('keyboard')}</button>
          <button class="btn btn-ghost small" type="button" data-pedit="${esc(p.id)}" title="Edit">${MK.icon('pencil')}</button>
          <button class="btn btn-ghost small btn-danger" type="button" data-pdel="${esc(p.id)}" title="Delete">${MK.icon('trash-2')}</button>
        </div></div>`;
    }).join('')}</div>`;
    const byId = (id) => profiles.find((p) => p.id === id);
    box.querySelectorAll('[data-prun]').forEach((b) => b.addEventListener('click', () => MK.send('argus.runProfile', { id: b.dataset.prun })));
    box.querySelectorAll('[data-pbind]').forEach((b) => b.addEventListener('click', () => {
      const p = byId(b.dataset.pbind);
      if (p) MK.bindKey({ type: 'argus.scan', target: p.id, label: `ARGUS: ${p.name}`, name: p.name });
    }));
    box.querySelectorAll('[data-pedit]').forEach((b) => b.addEventListener('click', () => {
      const p = byId(b.dataset.pedit);
      if (!p) return;
      Object.assign(form, {
        kind: p.kind, editingId: p.id, name: p.name, agents: p.agents.length ? p.agents.slice() : AGENTS.map((a) => a.id),
        verbose: p.verbose, sandbox: p.sandbox, sandboxNetwork: p.sandboxNetwork || 'none', judge: p.judge, consent: false
      });
      form.targets[p.kind] = p.target;
      renderForm();
    }));
    box.querySelectorAll('[data-pdel]').forEach((b) => b.addEventListener('click', () => {
      const p = byId(b.dataset.pdel);
      if (p && confirm(`Delete the saved scan "${p.name}"?`)) MK.send('argus.deleteProfile', { id: p.id });
    }));
  }

  function renderRunLine() {
    const line = $('#argusRunLine');
    if (!line || !state) return;
    const r = state.running;
    line.innerHTML = r
      ? `<span class="spinner argus-spin-sm"></span> Scanning <span class="mono">${esc(r.target)}</span> · ${esc(fmtDuration(r.started))}${r.unelevated || !state.elevated ? ' · standard user' : ''}`
      : 'Live output from ARGUS.';
  }

  /* ---------- terminal ---------- */

  function lineClass(text) {
    if (/^\s*(✗|Traceback|.*Error:)/.test(text)) return 'err';
    if (/^\s*(✓|\[MultiKey\])/.test(text)) return 'ok';
    if (/\[(CRITICAL|HIGH)\]/.test(text)) return 'hot';
    if (/^\s*(━━|\$ |> )/.test(text)) return 'head';
    if (/^\s*!/.test(text)) return 'warn';
    return '';
  }

  function lineHtml(text) {
    const cls = lineClass(text);
    return cls ? `<span class="${cls}">${esc(text)}</span>\n` : esc(text) + '\n';
  }

  function renderTerm(channel) {
    const term = $(channel === 'scan' ? '#argusScanTerm' : '#argusInstallTerm');
    if (!term) return;
    term.innerHTML = logs[channel].length ? logs[channel].map(lineHtml).join('') : `<span class="dim">${channel === 'scan' ? 'No scan output yet.' : 'No install output yet.'}</span>`;
    term.scrollTop = term.scrollHeight;
  }

  function appendTerm(channel, lines) {
    const term = $(channel === 'scan' ? '#argusScanTerm' : '#argusInstallTerm');
    if (!term) return;
    if (term.querySelector('.dim') && term.childNodes.length === 1) term.innerHTML = '';
    const stick = term.scrollHeight - term.scrollTop - term.clientHeight < 40;
    term.insertAdjacentHTML('beforeend', lines.map(lineHtml).join(''));
    if (logs[channel].length > 600 && term.childNodes.length > 1400) renderTerm(channel);
    if (stick) term.scrollTop = term.scrollHeight;
  }

  function copyText(text) {
    navigator.clipboard.writeText(text).then(() => MK.toast('Copied.', 'success'), () => MK.toast('Could not copy.', 'error'));
  }

  /* ---------- Results tab ---------- */

  function renderResults() {
    const pane = root.querySelector('[data-pane="results"]');
    if (!result) {
      pane.innerHTML = `<div class="empty-state argus-empty"><span class="empty-art">${MK.icon('list-checks')}</span>
        <h4>No results open</h4><p>Run a scan, or open one from History.</p>
        <button class="btn btn-ghost" type="button" id="argusGoHistory">${MK.icon('history')}Open History</button></div>`;
      pane.querySelector('#argusGoHistory').addEventListener('click', () => setTab('history'));
      return;
    }
    const { run, findings } = result;
    const harm = run.harmScore >= 0 ? run.harmScore : null;
    const shown = findings.filter((f) => filter.has(f.severity));
    const counts = {};
    SEVERITIES.forEach((s) => { counts[s] = findings.filter((f) => f.severity === s).length; });
    const chips = (list, icon) => list.map((x) => `<span class="chip">${MK.icon(icon)}${esc(x)}</span>`).join('');

    pane.innerHTML = `
      <section class="card">
        <div class="card-head argus-result-head">
          <div class="card-title"><span class="card-icon"><i data-icon="${esc((KINDS[run.kind] || KINDS.labrat).icon)}"></i></span>
            <div><h3 class="mono argus-ellipsis">${esc(run.name || run.target)}</h3>
            <p>${esc(fmtDate(run.started))}${run.ended ? ' · ' + esc(fmtDuration(run.started, run.ended)) : ''}${run.argusVersion ? ' · ARGUS ' + esc(run.argusVersion) : ''}${run.name ? ' · <span class="mono">' + esc(run.target) + '</span>' : ''}</p></div></div>
          <div class="card-actions argus-wrap">${statusBadge(run)}
            <button class="btn btn-ghost small" type="button" id="argusPreview" ${run.hasReport ? '' : 'disabled'}>${MK.icon('eye')}${reportHtml && reportHtml.id === run.id ? 'Hide report' : 'View report'}</button>
            <button class="btn btn-ghost small" type="button" id="argusOpenReport" ${run.hasReport ? '' : 'disabled'}>${MK.icon('external-link')}Open in browser</button>
            <button class="btn btn-ghost small" type="button" id="argusFolder">${MK.icon('folder-open')}Raw files</button>
            <button class="btn btn-ghost small" type="button" id="argusExport" ${run.status === 'running' ? 'disabled' : ''}>${MK.icon('download')}Export</button>
          </div>
        </div>
        ${run.error ? `<div class="card-body"><div class="status-line err">${MK.icon('circle-x')}<span>${esc(run.error)}</span></div></div>` : ''}
      </section>
      <div class="argus-tiles section">
        ${SEVERITIES.slice(0, 4).map((s) => `<div class="stat-tile argus-tile ${s.toLowerCase()} ${counts[s] ? 'has' : ''}"><div class="stat-label"><span class="argus-dot"></span>${s[0] + s.slice(1).toLowerCase()}</div>
          <div class="stat-value">${counts[s]}</div><div class="stat-sub">${s === 'LOW' && counts.INFO ? `+ ${counts.INFO} info` : 'findings'}</div></div>`).join('')}
        <div class="stat-tile argus-tile harm"><div class="stat-label">${MK.icon('gauge')}Harm score</div>
          <div class="stat-value">${harm === null ? '–' : harm}<small>/100</small></div>
          <div class="meter ${harm >= 70 ? 'bad' : harm >= 40 ? 'warn' : ''}"><span style="width:${harm || 0}%"></span></div>
          <div class="stat-sub">${esc(run.severityLabel || 'No impact model')}</div></div>
      </div>
      ${(run.owasp.length || run.dataClasses.length || run.regulatory.length) ? `<div class="argus-chips section">
        ${chips(run.owasp.map((o) => 'OWASP Agentic ' + o), 'shield')}${chips(run.dataClasses, 'database')}${chips(run.regulatory, 'scale')}</div>` : ''}
      <div id="argusReportBox"></div>
      <section class="card section">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="shield-alert"></i></span>
            <div><h3>Findings</h3><p>${shown.length} of ${findings.length} shown. Click a finding for evidence and remediation.</p></div></div>
          <div class="argus-filters">${SEVERITIES.map((s) => `<button type="button" class="argus-filter ${s.toLowerCase()} ${filter.has(s) ? 'on' : ''}" data-sev="${s}">${s[0] + s.slice(1).toLowerCase()} <b>${counts[s]}</b></button>`).join('')}</div>
        </div>
        ${findings.length === 0
          ? `<div class="list-empty">${run.status === 'clean' ? 'ARGUS found nothing on this target.' : 'No findings were produced.'}</div>`
          : `<div class="argus-table-wrap"><table class="table argus-table">
              <thead><tr><th>Severity</th><th>Finding</th><th>Technique</th><th>Agent</th></tr></thead>
              <tbody>${shown.map((f, i) => findingRows(f, i)).join('')}</tbody></table></div>`}
      </section>
      ${result.summary ? `<details class="card section argus-summary"><summary>${MK.icon('file-text')}ARGUS summary (SUMMARY.txt)</summary><pre class="argus-term">${esc(result.summary)}</pre></details>` : ''}`;

    pane.querySelector('#argusPreview').addEventListener('click', () => {
      if (reportHtml && reportHtml.id === run.id) { reportHtml = null; renderResults(); } else MK.send('argus.previewReport', { id: run.id });
    });
    pane.querySelector('#argusOpenReport').addEventListener('click', () => MK.send('argus.openReport', { id: run.id }));
    pane.querySelector('#argusFolder').addEventListener('click', () => MK.send('argus.openFolder', { id: run.id }));
    pane.querySelector('#argusExport').addEventListener('click', () => MK.send('argus.export', { id: run.id }));
    pane.querySelectorAll('[data-sev]').forEach((b) => b.addEventListener('click', () => {
      if (filter.has(b.dataset.sev)) filter.delete(b.dataset.sev); else filter.add(b.dataset.sev);
      renderResults();
    }));
    pane.querySelectorAll('[data-frow]').forEach((tr) => tr.addEventListener('click', () => {
      const key = tr.dataset.frow;
      if (expanded.has(key)) expanded.delete(key); else expanded.add(key);
      renderResults();
    }));
    renderReport();
    MK.hydrate(pane);
  }

  function findingRows(f, i) {
    const key = (f.id || 'f') + ':' + i;
    const open = expanded.has(key);
    return `<tr class="argus-frow ${open ? 'open' : ''}" data-frow="${esc(key)}" tabindex="0">
        <td><span class="${sevClass(f.severity)}">${esc(f.severity)}</span></td>
        <td class="argus-ftitle"><strong>${esc(f.title)}</strong>${f.surface ? `<span class="mono">${esc(f.surface)}</span>` : ''}</td>
        <td class="mono argus-tech">${esc(f.technique)}</td>
        <td><span class="badge">${esc(f.agent)}</span>${f.confirmed ? ` <span class="badge bad" title="Exploitability confirmed">${MK.icon('check')}PoC</span>` : ''}</td>
      </tr>
      ${open ? `<tr class="argus-fdetail"><td colspan="4"><div class="argus-detail-grid">
        ${f.description ? `<div><h4>Description</h4><p>${esc(f.description)}</p></div>` : ''}
        ${f.owasp || f.vulnClass ? `<div><h4>Class</h4><p>${esc([f.vulnClass, f.owasp].filter(Boolean).join(' · '))}</p></div>` : ''}
        <div class="argus-span"><h4>Evidence</h4><pre class="argus-term argus-evidence">${esc(f.evidence || 'No evidence text.')}</pre></div>
        <div class="argus-span"><h4>Remediation ${f.remediationGeneric ? '<span class="badge">General advice, not from ARGUS</span>' : ''}</h4><p>${esc(f.remediation || 'ARGUS gave no remediation for this finding.')}</p></div>
        ${f.note ? `<div class="argus-span"><h4>Note</h4><p class="dim">${esc(f.note)}</p></div>` : ''}
      </div></td></tr>` : ''}`;
  }

  function renderReport() {
    const box = $('#argusReportBox');
    if (!box) return;
    if (!reportHtml || !result || reportHtml.id !== result.run.id) { box.innerHTML = ''; return; }
    box.innerHTML = `<section class="card section argus-report">
      <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="file-text"></i></span>
        <div><h3>report.html</h3><p>ARGUS's own report, shown in a sandbox (no scripts, no network).</p></div></div></div>
      <iframe sandbox="" referrerpolicy="no-referrer" title="ARGUS report"></iframe></section>`;
    box.querySelector('iframe').srcdoc = '<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; style-src \'unsafe-inline\'; img-src data:">' + reportHtml.html;
    MK.hydrate(box);
  }

  /* ---------- History tab ---------- */

  function renderHistory() {
    const pane = root.querySelector('[data-pane="history"]');
    pane.innerHTML = `<section class="card">
      <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="history"></i></span>
        <div><h3>Scan history</h3><p>Every run is kept with its raw ARGUS artifacts${state ? ` in <span class="mono">${esc(state.paths.runs)}</span>` : ''}.</p></div></div>
        <button class="btn btn-ghost small btn-danger" type="button" id="argusClearHistory" ${history.length ? '' : 'disabled'}>${MK.icon('trash-2')}Clear history</button></div>
      ${history.length ? `<div class="argus-history">${history.map((r) => `
        <div class="list-row argus-hrow" data-hopen="${esc(r.id)}">
          <span class="list-icon">${MK.icon((KINDS[r.kind] || KINDS.labrat).icon)}</span>
          <div class="list-main"><strong class="mono">${esc(r.name || r.target)}</strong>
            <span>${esc(fmtDate(r.started))}${r.ended ? ' · ' + esc(fmtDuration(r.started, r.ended)) : ''}${r.error ? ' · ' + esc(r.error) : ''}</span></div>
          <div class="argus-hcounts">${r.total ? ['critical', 'high', 'medium', 'low'].map((s) => r[s] ? `<span class="${sevClass(s)}">${r[s]} ${s}</span>` : '').join('') : ''}</div>
          ${statusBadge(r)}
          <button class="btn btn-ghost small btn-danger" type="button" data-hdel="${esc(r.id)}" title="Delete" ${r.status === 'running' ? 'disabled' : ''}>${MK.icon('trash-2')}</button>
        </div>`).join('')}</div>` : '<div class="list-empty">No scans yet.</div>'}
    </section>`;
    pane.querySelector('#argusClearHistory').addEventListener('click', () => {
      if (confirm('Delete every saved scan result and its files?')) MK.send('argus.clearHistory');
    });
    pane.querySelectorAll('[data-hopen]').forEach((row) => row.addEventListener('click', (e) => {
      if (e.target.closest('[data-hdel]')) return;
      MK.send('argus.openRun', { id: row.dataset.hopen });
    }));
    pane.querySelectorAll('[data-hdel]').forEach((b) => b.addEventListener('click', () => MK.send('argus.deleteRun', { id: b.dataset.hdel })));
    MK.hydrate(pane);
  }

  /* ---------- Setup tab ---------- */

  function toolRow(icon, name, tool, required, help, actions) {
    const found = tool && tool.found;
    const good = found && tool.ok !== false;
    const badge = good ? `<span class="badge ok">${MK.icon('circle-check')}${esc(tool.version || 'Found')}</span>`
      : found ? `<span class="badge warn">${MK.icon('triangle-alert')}${esc(tool.version)}</span>`
        : `<span class="badge ${required ? 'bad' : ''}">${required ? 'Missing' : 'Not found'}</span>`;
    return `<div class="list-row"><span class="list-icon">${MK.icon(icon)}</span>
      <div class="list-main"><strong>${esc(name)} <small class="dim">${required ? 'required' : 'optional'}</small></strong>
        <span>${esc((tool && tool.note) || (found ? tool.path || '' : help))}</span></div>
      ${actions || ''}${badge}</div>`;
  }

  function renderSetup() {
    const pane = root.querySelector('[data-pane="setup"]');
    if (!state) { pane.innerHTML = '<div class="card"><div class="list-empty"><span class="spinner"></span></div></div>'; return; }
    const t = state.tools || {};
    const busy = !!state.busy;
    const py = t.python || {};
    pane.innerHTML = `
      <div class="argus-setup-grid">
        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="package"></i></span>
              <div><h3>ARGUS</h3><p><span class="mono">pip install argus-core</span> into a private environment.</p></div></div>
            ${busy ? `<button class="btn btn-ghost small" type="button" id="argusCancelInstall">${MK.icon('x')}Cancel</button>` : ''}
          </div>
          <div class="argus-kv">
            <div class="list-row"><div class="list-main"><strong>Installed</strong><span>${state.installed ? 'ARGUS ' + esc(state.version || '?') : 'Not installed'}</span></div>
              ${state.installed ? `<span class="badge ok">${MK.icon('circle-check')}Ready</span>` : ''}</div>
            <div class="list-row"><div class="list-main"><strong>Latest on PyPI</strong><span>${state.latest ? esc(state.latest) : esc(state.latestError || (state.detecting ? 'Checking…' : 'Unknown'))}</span></div>
              ${state.updateAvailable ? `<span class="badge accent">${MK.icon('arrow-up')}Update</span>` : ''}</div>
            <div class="list-row"><div class="list-main"><strong>Location</strong><span class="mono">${esc(state.paths.venv)}</span></div></div>
            <div class="list-row"><div class="list-main"><strong>Compatibility pins</strong><span class="mono">${esc((state.pins || []).join('  '))}</span></div>
              <span class="badge" title="argus-core 0.6.1 imports httpx without declaring it, and needs the mcp 1.x API">${MK.icon('info')}Why</span></div>
          </div>
          <div class="card-body row argus-wrap">
            ${state.installed
              ? `<button class="btn btn-primary" type="button" id="argusUpdate" ${busy || running() ? 'disabled' : ''}>${MK.icon('refresh-cw')}${state.updateAvailable ? 'Update to ' + esc(state.latest) : 'Reinstall / update'}</button>
                 <button class="btn btn-ghost btn-danger" type="button" id="argusUninstall" ${busy || running() ? 'disabled' : ''}>${MK.icon('trash-2')}Uninstall</button>`
              : `<button class="btn btn-primary" type="button" id="argusInstall" ${busy || !py.ok ? 'disabled' : ''}>${MK.icon('download')}Install ARGUS</button>`}
            <button class="btn btn-ghost" type="button" id="argusRecheck" ${state.detecting ? 'disabled' : ''}>${state.detecting ? '<span class="spinner argus-spin-sm"></span>' : MK.icon('rotate-cw')}Re-check</button>
          </div>
        </section>
        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="wrench"></i></span>
              <div><h3>Requirements</h3><p>Python is required. The others unlock more target types.</p></div></div>
          </div>
          <div class="argus-kv">
            ${toolRow('code', 'Python ' + state.minPython + '+', py, true, 'Needed to run ARGUS.',
              py.ok ? '' : `<button class="btn btn-primary small" type="button" id="argusWinget" ${state.tools && state.tools.winget ? '' : 'disabled'} title="winget install Python.Python.3.12">${MK.icon('download')}Install Python 3.12</button>
                <button class="btn btn-ghost small" type="button" data-link="https://www.python.org/downloads/windows/">${MK.icon('external-link')}python.org</button>`)}
            ${toolRow('server', 'Node.js + npx', t.node && t.node.found ? Object.assign({}, t.node, { note: t.npx && t.npx.found ? '' : 'npx.cmd was not found next to Node.' }) : t.node, false, 'For npx packages and /mcp URLs (mcp-remote).',
              t.node && t.node.found ? '' : `<button class="btn btn-ghost small" type="button" data-link="https://nodejs.org/en/download">${MK.icon('external-link')}nodejs.org</button>`)}
            ${toolRow('github', 'Git', t.git, false, 'For GitHub repository targets.',
              t.git && t.git.found ? '' : `<button class="btn btn-ghost small" type="button" data-link="https://git-scm.com/downloads/win">${MK.icon('external-link')}git-scm.com</button>`)}
            ${toolRow('box', 'Docker Desktop', t.docker, false, 'For the --sandbox option (target runs in a locked-down container).',
              t.docker && t.docker.found ? '' : `<button class="btn btn-ghost small" type="button" data-link="https://docs.docker.com/desktop/setup/install/windows-install/">${MK.icon('external-link')}docker.com</button>`)}
          </div>
        </section>
      </div>
      <section class="card section">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="terminal"></i></span>
            <div><h3>Install log</h3><p>Output of python, pip and argus. Runs as a standard user, hidden.</p></div></div>
          <button class="btn btn-ghost small" type="button" id="argusCopyInstall">${MK.icon('copy')}Copy</button>
        </div>
        <pre class="argus-term" id="argusInstallTerm"></pre>
      </section>
      <section class="card section">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="key-round"></i></span>
            <div><h3>LLM provider keys</h3><p>Optional. Without keys ARGUS runs its deterministic checks only, at no cost.</p></div></div>
          <label class="row argus-judge"><span>LLM judge</span><span class="switch"><input type="checkbox" id="argusJudgeSetting" ${state.judge ? 'checked' : ''} /><span class="slider"></span></span></label>
        </div>
        <div class="card-body stack">
          ${state.keyNames.map((k) => `<div class="argus-key-row">
            <label class="field"><span>${esc(k.label)} <span class="mono dim">${esc(k.name)}</span></span>
              <input class="text-input mono" type="password" autocomplete="off" spellcheck="false" data-key="${esc(k.name)}" placeholder="${state.keys[k.name] ? 'Saved (encrypted). Type to replace.' : 'Not set'}" /></label>
            <button class="btn btn-ghost small" type="button" data-keysave="${esc(k.name)}">${MK.icon('save')}Save</button>
            <button class="btn btn-ghost small btn-danger" type="button" data-keydel="${esc(k.name)}" ${state.keys[k.name] ? '' : 'disabled'}>${MK.icon('trash-2')}Remove</button>
            ${state.keys[k.name] ? `<span class="badge ok">${MK.icon('lock')}Saved</span>` : ''}
          </div>`).join('')}
          <p class="hint">With a key and the judge on, ARGUS sends probe transcripts to that provider (<span class="mono">ARGUS_JUDGE=1</span>) and the provider bills your account.
            Keys are encrypted with Windows DPAPI for your account, are never written to logs, and are given only to the ARGUS process as environment variables.
            Provider keys already in your Windows environment are not passed on.</p>
        </div>
      </section>`;

    const on = (id, fn) => { const b = pane.querySelector(id); if (b) b.addEventListener('click', fn); };
    on('#argusInstall', () => MK.send('argus.install'));
    on('#argusUpdate', () => MK.send('argus.update'));
    on('#argusUninstall', () => { if (confirm('Remove ARGUS and its private Python environment? Scan history is kept.')) MK.send('argus.uninstall'); });
    on('#argusRecheck', () => MK.send('argus.refresh'));
    on('#argusCancelInstall', () => MK.send('argus.cancelInstall'));
    on('#argusWinget', () => MK.send('argus.installPython'));
    on('#argusCopyInstall', () => copyText(logs.install.join('\n')));
    pane.querySelectorAll('[data-link]').forEach((b) => b.addEventListener('click', () => MK.send('argus.openLink', { url: b.dataset.link })));
    pane.querySelector('#argusJudgeSetting').addEventListener('change', (e) => MK.send('argus.setJudge', { on: e.target.checked }));
    pane.querySelectorAll('[data-keysave]').forEach((b) => b.addEventListener('click', () => {
      const input = pane.querySelector(`[data-key="${b.dataset.keysave}"]`);
      if (!input.value.trim()) { MK.toast('Type the key first.', 'error'); return; }
      MK.send('argus.setKey', { name: b.dataset.keysave, value: input.value });
      input.value = '';
    }));
    pane.querySelectorAll('[data-keydel]').forEach((b) => b.addEventListener('click', () => MK.send('argus.setKey', { name: b.dataset.keydel, value: '' })));
    renderTerm('install');
    MK.hydrate(pane);
  }

  /* ---------- About tab ---------- */

  function renderAbout() {
    const pane = root.querySelector('[data-pane="about"]');
    pane.innerHTML = `
      <section class="card">
        <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="radar"></i></span>
          <div><h3>About ARGUS</h3><p>Autonomous AI Red Team Platform, Core (open-source tier).</p></div></div>
          <div class="row">
            <button class="btn btn-ghost small" type="button" data-link="https://github.com/Odingard/argus-core">${MK.icon('github')}GitHub</button>
            <button class="btn btn-ghost small" type="button" data-link="https://pypi.org/project/argus-core/">${MK.icon('package')}PyPI</button>
          </div></div>
        <div class="argus-kv">
          <div class="list-row"><div class="list-main"><strong>Made by</strong><span>Odingard Security · Six Sense Enterprise Services</span></div></div>
          <div class="list-row"><div class="list-main"><strong>Licence</strong><span>ARGUS Core: MIT (LICENSE-CORE), Copyright (c) 2026 Odingard Security by Six Sense Enterprise Services</span></div><span class="badge ok">MIT</span></div>
          <div class="list-row"><div class="list-main"><strong>Not MIT</strong><span>Modules under argus/pro/ (the PyPI wheel includes argus/pro/consensus) fall under LICENSE-PRO, a commercial source-available placeholder. Production use of those modules needs written permission from the copyright holder.</span></div><span class="badge warn">LICENSE-PRO</span></div>
          <div class="list-row"><div class="list-main"><strong>How MultiKey uses it</strong><span>MultiKey does not ship ARGUS. On your request it runs pip to install the published argus-core package from PyPI, then runs its argus command and reads the files it writes.</span></div></div>
          <div class="list-row"><div class="list-main"><strong>Your data</strong><span>Scans run on this PC. ARGUS's own state lives in <span class="mono">${state ? esc(state.paths.root) : ''}\\home</span>. Nothing is sent anywhere unless you add a provider key and turn on the judge, or scan a remote target.</span></div></div>
        </div>
      </section>
      <section class="card section">
        <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="shield-alert"></i></span>
          <div><h3>Use it responsibly</h3><p>${esc(NOTICE)}</p></div></div></div>
        <div class="card-body"><p class="hint">ARGUS is an offensive security tool. It sends prompt-injection and environment-pivot payloads, and may start the target (npx packages, scripts, cloned repositories) on this PC.
          Use the labrat fixtures to learn it, test only servers and agents you own or are authorised in writing to test, and report issues in other people's software through their security contact.
          Unknown code is safer with the Docker sandbox.</p></div>
      </section>`;
    pane.querySelectorAll('[data-link]').forEach((b) => b.addEventListener('click', () => MK.send('argus.openLink', { url: b.dataset.link })));
    MK.hydrate(pane);
  }

  /* ---------- host messages ---------- */

  MK.on('argus.state', (s) => {
    const wasRunning = running();
    state = s;
    if (!wasRunning && s.running) { tab = tab === 'setup' || tab === 'about' ? tab : 'scan'; }
    clearInterval(elapsedTimer);
    if (s.running) elapsedTimer = setInterval(renderRunLine, 1000);
    if (!root) return;
    // Re-render, but don't destroy a field the user is typing in.
    const active = document.activeElement;
    if (tab === 'scan' && active && root.contains(active) && active.matches('input.text-input')) {
      renderHero();
      refreshFormState();
      renderRunLine();
      return;
    }
    if (tab === 'setup' && active && root.contains(active) && active.matches('input[data-key]')) { renderHero(); return; }
    renderAll();
  });

  MK.on('argus.profiles', (list) => {
    profiles = list || [];
    MK.unregisterActions('argus.scan');
    MK.registerActions([{ type: 'argus.scan', target: '*', matchAnyTarget: true, hidden: true, label: 'ARGUS saved scan', icon: 'radar', group: 'Argus' }]
      .concat(profiles.map((p) => ({
        type: 'argus.scan', target: p.id, label: `Scan: ${p.name}`, icon: 'radar', group: 'Argus',
        description: `Reruns the saved ARGUS scan of ${p.target}`
      }))));
    if (MK.unregisterSearch) MK.unregisterSearch('argus.*');
    MK.registerSearch?.([
      { id: 'argus.view', title: 'Argus', subtitle: 'AI red-team scans for your own MCP servers and agents', keywords: 'argus red team mcp agent security scan prompt injection', icon: 'radar', view: 'argus' },
      { id: 'argus.setup', title: 'Argus setup', subtitle: 'Install, update or remove ARGUS', keywords: 'argus install update python pip', icon: 'download', run: () => { MK.showView('argus'); setTab('setup'); } },
      { id: 'argus.history', title: 'Argus scan history', subtitle: 'Argus', keywords: 'argus results findings report', icon: 'history', run: () => { MK.showView('argus'); setTab('history'); } },
      ...profiles.map((p) => ({
        id: 'argus.profile.' + p.id, title: 'Argus scan: ' + p.name, subtitle: p.target, keywords: 'argus scan red team ' + p.kind, icon: 'radar',
        run: () => { MK.showView('argus'); setTab('scan'); MK.send('argus.runProfile', { id: p.id }); }
      }))
    ]);
    if (tab === 'scan') renderProfiles();
  });

  MK.on('argus.log', ({ channel, lines, reset }) => {
    if (!logs[channel]) return;
    if (reset) logs[channel] = [];
    logs[channel].push(...lines);
    if (logs[channel].length > 600) logs[channel].splice(0, logs[channel].length - 600);
    if (reset) renderTerm(channel); else appendTerm(channel, lines);
  });

  MK.on('argus.history', (list) => { history = list || []; if (tab === 'history') renderHistory(); });

  MK.on('argus.result', (r) => {
    result = r;
    expanded = new Set();
    reportHtml = null;
    if (!r.auto || r.run.status !== 'failed') tab = 'results';
    renderAll();
  });

  MK.on('argus.report', ({ id, html }) => {
    if (!html) { MK.toast('This scan has no report.html.', 'error'); return; }
    reportHtml = { id, html };
    if (tab === 'results') renderResults();
  });

  MK.on('argus.browsed', ({ path }) => {
    form.kind = 'script';
    form.targets.script = path;
    form.consent = false;
    if (tab === 'scan') renderForm();
  });

  MK.on('argus.scanError', () => { if (tab === 'scan') renderForm(); });

  MK.registerView({
    id: 'argus',
    title: 'Argus',
    subtitle: 'AI red-team scans for your own MCP servers and agents',
    icon: 'radar',
    order: 40,
    group: 'apps',
    mount,
    onShow() { MK.send('argus.watch', { on: true }); MK.send('argus.history'); },
    onHide() { MK.send('argus.watch', { on: false }); }
  });
  // The script may load after the page-ready push (lazy tabs): ask the host for the current state.
  MK.send('argus.hello');
})();
