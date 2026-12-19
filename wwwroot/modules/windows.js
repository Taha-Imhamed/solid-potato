/* Windows view: saved window layouts, pin on top and transparency, keyboard snap zones, the panic button
   and the privacy screen. Host module: Modules/WindowTools/WindowsModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  let root = null;
  let state = null;
  let windows = null;
  let tab = localStorage.getItem('win.tab') || 'layouts';
  let filter = '';
  let editor = null;          // { id, name, columns, rows } while editing a zone layout
  let panicResult = null;
  let tryTarget = '';
  const openLayouts = new Set();
  const dragging = new Set();  // opacity sliders being dragged (skip re-render)

  const $ = (sel) => (root ? root.querySelector(sel) : null);
  const TABS = [
    { id: 'layouts', label: 'Layouts', icon: 'grid-four' },
    { id: 'pin', label: 'Pin & opacity', icon: 'push-pin' },
    { id: 'zones', label: 'Snap zones', icon: 'columns-2' },
    { id: 'panic', label: 'Panic & privacy', icon: 'siren' }
  ];
  const PANIC_STEPS = [
    { key: 'pauseMedia', step: 'media', label: 'Pause media', sub: 'Only if something is playing', icon: 'pause' },
    { key: 'mute', step: 'mute', label: 'Mute sound', sub: 'Mutes the default speakers', icon: 'volume-x' },
    { key: 'minimizeAll', step: 'minimize', label: 'Minimize all windows', sub: 'Shows the desktop', icon: 'app-window' },
    { key: 'lock', step: 'lock', label: 'Lock the PC', sub: 'Goes to the lock screen', icon: 'lock' }
  ];

  const plural = (n, w) => `${n} ${w}${n === 1 ? '' : 's'}`;
  const ago = (iso) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '');

  /* ---------- Zone preview (SVG, CSS-coloured) ---------- */

  function zonesSvg(layout, opts = {}) {
    const w = 160, h = 90, g = 2;
    const rects = (layout.zones || []).map((z, i) => {
      const x = (z.x / 100) * w + g, y = (z.y / 100) * h + g, rw = (z.w / 100) * w - g * 2, rh = (z.h / 100) * h - g * 2;
      return `<g class="win-zone${opts.clickable ? ' clickable' : ''}" data-zone="${i + 1}">
        <rect x="${x}" y="${y}" width="${Math.max(rw, 1)}" height="${Math.max(rh, 1)}" rx="3"/>
        <text x="${x + rw / 2}" y="${y + rh / 2}">${i + 1}</text></g>`;
    }).join('');
    return `<svg class="win-zones-svg" viewBox="0 0 ${w} ${h}" role="img" aria-label="${esc(layout.name)} zones">${rects}</svg>`;
  }

  /* Same zone maths as the host, for the editor preview. */
  function buildZones(columns, rows) {
    let widths = String(columns || '').split(',').map((s) => parseFloat(s)).filter((v) => v > 0).slice(0, 6);
    if (!widths.length) widths = [100];
    const total = widths.reduce((a, b) => a + b, 0);
    const counts = String(rows || '').split(',').map((s) => Math.min(4, Math.max(1, parseInt(s, 10) || 1)));
    const zones = [];
    let x = 0;
    widths.forEach((wv, c) => {
      const w = (wv * 100) / total;
      const n = counts[c] || 1;
      for (let r = 0; r < n; r++) zones.push({ x, y: (100 * r) / n, w, h: 100 / n });
      x += w;
    });
    return zones.sort((a, b) => a.y - b.y || a.x - b.x);
  }

  /* ---------- Markup ---------- */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div id="winElevNote"></div>
      <div class="tab-bar win-tabs">${TABS.map((t) => `<button type="button" data-tab="${t.id}">${MK.icon(t.icon)}<span>${t.label}</span></button>`).join('')}</div>
      ${TABS.map((t) => `<div data-pane="${t.id}" class="hidden"></div>`).join('')}
      <div id="winModal"></div>`;
    el.querySelectorAll('.win-tabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    el.addEventListener('click', onClick);
    el.addEventListener('change', onChange);
    el.addEventListener('input', onInput);
    setTab(tab);
  }

  function setTab(id) {
    tab = TABS.some((t) => t.id === id) ? id : 'layouts';
    localStorage.setItem('win.tab', tab);
    root.querySelectorAll('.win-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    root.querySelectorAll('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== tab));
    render();
  }

  function render() {
    if (!root) return;
    const note = $('#winElevNote');
    if (note) {
      note.innerHTML = state && !state.elevated
        ? `<div class="notice warn win-note">${MK.icon('info')}<div><b>Not running as administrator.</b> Windows of apps that run as administrator can't be moved, pinned or faded from here. The installed app runs as administrator and can manage every window.</div></div>`
        : '';
    }
    ({ layouts: renderLayouts, pin: renderPin, zones: renderZones, panic: renderPanic })[tab]();
  }

  function pane(id) { return root.querySelector(`[data-pane="${id}"]`); }

  function loading() {
    return `<div class="win-loading">${'<div class="skeleton win-sk-row"></div>'.repeat(4)}</div>`;
  }

  function bindHint(type, target) {
    const b = MK.bindingsFor(type, target);
    return b.length ? `<span class="chip">${MK.icon('keyboard')}${esc(MK.describeBinding(b[0]))}</span>` : '';
  }

  /* ----- Layouts ----- */

  function renderLayouts() {
    const p = pane('layouts');
    if (!state) { p.innerHTML = loading(); return; }
    const layouts = state.layouts || [];
    p.innerHTML = `
      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon">${MK.icon('grid-four')}</span>
            <div><h3>Save current layout</h3><p>Remembers every open window: app, title, monitor, position and size, and whether it is maximized or minimized.</p></div></div>
        </div>
        <div class="card-body stack">
          <div class="row">
            <input class="text-input win-grow" id="winLayoutName" maxlength="60" placeholder="Layout name, e.g. Coding or Streaming" />
            <button class="btn btn-primary" type="button" data-act="save-layout">${MK.icon('plus')}Save current layout</button>
          </div>
          <div class="setting-row"><div><strong>Start missing apps</strong><span>When applying, open apps that aren't running and place their windows when they appear.</span></div>
            <label class="switch"><input type="checkbox" id="winLaunch" ${state.launchMissing ? 'checked' : ''}><span class="slider"></span></label></div>
        </div>
      </section>
      <section class="section">
        <div class="section-head"><div><h3>Saved layouts</h3><p class="section-sub">Windows are matched by app and title, and placed correctly even across monitors with different scaling.</p></div></div>
        <div class="list">${layouts.length ? layouts.map((l) => `
          <div class="list-row win-layout-row">
            <span class="list-icon">${MK.icon('grid-four')}</span>
            <div class="list-main"><strong>${esc(l.name)}</strong><span>${plural(l.windows.length, 'window')} · saved ${esc(ago(l.saved))}</span></div>
            ${bindHint('windows.layout', l.id)}
            <button class="btn btn-sm btn-quiet" type="button" data-act="toggle-layout" data-id="${esc(l.id)}">${MK.icon(openLayouts.has(l.id) ? 'chevron-up' : 'chevron-down')}Windows</button>
            <button class="btn btn-primary btn-sm" type="button" data-act="apply-layout" data-id="${esc(l.id)}">Apply</button>
            <button class="icon-btn ghost" type="button" data-act="bind" data-type="windows.layout" data-target="${esc(l.id)}" data-label="${esc(l.name)}" title="Bind to a key" aria-label="Bind to a key">${MK.icon('keyboard')}</button>
            <button class="icon-btn ghost danger" type="button" data-act="delete-layout" data-id="${esc(l.id)}" title="Delete" aria-label="Delete">${MK.icon('trash')}</button>
          </div>
          ${openLayouts.has(l.id) ? `<div class="win-layout-detail">${l.windows.map((w) => `
            <div class="win-layout-win"><span class="badge outline">${esc(w.state)}</span><b>${esc(w.processName || 'App')}</b><span>${esc(w.title)}</span><span class="mono">${w.rect[2] - w.rect[0]}×${w.rect[3] - w.rect[1]} at ${w.rect[0]}, ${w.rect[1]}</span></div>`).join('')}</div>` : ''}`).join('')
          : '<div class="list-empty">No layouts yet. Arrange your windows, then save them above.</div>'}</div>
      </section>`;
    MK.hydrate(p);
  }

  /* ----- Pin & opacity ----- */

  function renderPin() {
    const p = pane('pin');
    if (!windows) { p.innerHTML = loading(); return; }
    const q = filter.toLowerCase();
    const list = windows.filter((w) => !q || w.title.toLowerCase().includes(q) || (w.processName || '').toLowerCase().includes(q));
    const blocked = (w) => w.elevated && state && !state.elevated;
    p.innerHTML = `
      <section class="section">
        <div class="section-head">
          <div><h3>Open windows</h3><p class="section-sub">Keep a window above all others and make it see-through. Back at 100%, the window gets its original style back.</p></div>
          <div class="row">
            <input class="text-input win-search" id="winFilter" placeholder="Filter windows" value="${esc(filter)}" />
            <button class="btn btn-sm" type="button" data-act="bind" data-type="windows.pin" data-target="active" data-label="Pin active window">${MK.icon('keyboard')}Key: pin active</button>
            <button class="btn btn-sm" type="button" data-act="bind" data-type="windows.opacity" data-target="active:cycle" data-label="Cycle window opacity">${MK.icon('keyboard')}Key: cycle opacity</button>
          </div>
        </div>
        <div class="list win-list">${list.length ? list.map((w) => `
          <div class="list-row win-row${w.topmost ? ' pinned' : ''}" data-hwnd="${w.hwnd}">
            <span class="list-icon win-icon">${w.icon ? MK.img(w.icon, 'app-window') : MK.icon('app-window')}</span>
            <div class="list-main"><strong title="${esc(w.title)}">${esc(w.title)}</strong>
              <span>${esc(w.processName || 'Unknown app')}${w.state !== 'normal' ? ' · ' + w.state : ''}${w.elevated ? ' · administrator' : ''}</span></div>
            ${blocked(w) ? '<span class="badge warn">Needs admin</span>' : `
            <div class="win-opacity" title="Opacity">
              ${MK.icon('eye')}
              <input class="range" type="range" min="10" max="100" step="5" value="${w.opacity}" data-act-range="opacity" data-hwnd="${w.hwnd}" aria-label="Opacity of ${esc(w.title)}" />
              <span class="range-value">${w.opacity}%</span>
            </div>
            <label class="win-pin" title="Pin on top"><span>${MK.icon('push-pin')}</span><label class="switch"><input type="checkbox" data-act-pin="${w.hwnd}" ${w.topmost ? 'checked' : ''} aria-label="Pin ${esc(w.title)} on top"><span class="slider"></span></label></label>`}
          </div>`).join('') : `<div class="list-empty">${windows.length ? 'No window matches the filter.' : 'No open windows.'}</div>`}</div>
      </section>`;
    MK.hydrate(p);
    p.querySelectorAll('input.range').forEach((r) => MK.setRangeFill(r));
  }

  /* ----- Snap zones ----- */

  function renderZones() {
    const p = pane('zones');
    if (!state) { p.innerHTML = loading(); return; }
    const layouts = state.zoneLayouts || [];
    const wins = windows || [];
    p.innerHTML = `
      <section class="section">
        <div class="section-head"><div><h3>Monitors</h3><p class="section-sub">Each monitor has a zone layout. <span class="mono">windows.zone monitor:2</span> moves the active window to zone 2 of the monitor it is on.</p></div>
          <label class="field win-gap"><span>Gap between zones</span><select class="select" id="winGap">${[0, 4, 8, 12, 16, 24].map((g) => `<option value="${g}" ${state.zoneGap === g ? 'selected' : ''}>${g}px</option>`).join('')}</select></label></div>
        <div class="grid-${Math.min(3, Math.max(1, state.monitors.length))} win-monitors">${state.monitors.map((m) => {
          const lay = layouts.find((l) => l.id === m.layout) || layouts[0];
          return `
          <div class="card win-monitor">
            <div class="card-head"><div class="card-title"><span class="card-icon">${MK.icon('monitor')}</span>
              <div><h3>Monitor ${m.number}${m.primary ? ' · Primary' : ''}</h3><p>${m.bounds[2] - m.bounds[0]}×${m.bounds[3] - m.bounds[1]} · ${Math.round(m.dpi / 0.96)}%</p></div></div></div>
            <div class="card-body stack">
              <div class="win-monitor-art">${lay ? zonesSvg(lay) : ''}</div>
              <select class="select" data-monitor="${esc(m.device)}">${layouts.map((l) => `<option value="${esc(l.id)}" ${l.id === m.layout ? 'selected' : ''}>${esc(l.name)}</option>`).join('')}</select>
            </div>
          </div>`;
        }).join('')}</div>
      </section>

      <section class="section">
        <div class="section-head"><div><h3>Zone layouts</h3><p class="section-sub">Bind keys to zones: <span class="mono">&lt;layout&gt;:&lt;zone&gt;</span>. Zones are numbered top to bottom, then left to right. Try one on a window:</p></div>
          <select class="select win-try" id="winTry"><option value="">Choose a window to try zones on</option>${wins.map((w) => `<option value="${w.hwnd}" ${String(w.hwnd) === tryTarget ? 'selected' : ''}>${esc((w.processName ? w.processName + ': ' : '') + w.title).slice(0, 80)}</option>`).join('')}</select></div>
        <div class="win-zone-grid">${layouts.map((l) => `
          <div class="card win-zone-card">
            <div class="win-zone-art">${zonesSvg(l, { clickable: true })}</div>
            <div class="win-zone-foot">
              <div class="list-main"><strong>${esc(l.name)}</strong><span class="mono">${esc(l.id)} · ${plural(l.zones.length, 'zone')}</span></div>
              <button class="icon-btn ghost" type="button" data-act="bind-zone" data-id="${esc(l.id)}" data-name="${esc(l.name)}" title="Bind a zone to a key" aria-label="Bind a zone to a key">${MK.icon('keyboard')}</button>
              ${l.builtin ? '' : `
              <button class="icon-btn ghost" type="button" data-act="edit-zone" data-id="${esc(l.id)}" title="Edit" aria-label="Edit">${MK.icon('pencil')}</button>
              <button class="icon-btn ghost danger" type="button" data-act="delete-zone" data-id="${esc(l.id)}" title="Delete" aria-label="Delete">${MK.icon('trash')}</button>`}
            </div>
          </div>`).join('')}
          <button class="win-zone-new" type="button" data-act="new-zone">${MK.icon('plus')}<span>New zone layout</span></button>
        </div>
      </section>

      ${editor ? zoneEditor() : ''}

      <section class="section card">
        <div class="card-head"><div class="card-title"><span class="card-icon">${MK.icon('arrows-left-right')}</span>
          <div><h3>Move between monitors</h3><p>Sends the active window to the next monitor, keeping its relative size and position.</p></div></div>
          <div class="card-actions">
            <button class="btn btn-sm" type="button" data-act="bind" data-type="windows.move" data-target="next-monitor" data-label="Move window to next monitor">${MK.icon('keyboard')}Key: next monitor</button>
            <button class="btn btn-sm" type="button" data-act="bind" data-type="windows.move" data-target="prev-monitor" data-label="Move window to previous monitor">${MK.icon('keyboard')}Key: previous monitor</button>
          </div></div>
        <div class="card-body"><p class="hint">Dragging with Shift to show zones (like FancyZones) is not included: snap with keys instead.</p></div>
      </section>`;
    MK.hydrate(p);
  }

  function zoneEditor() {
    const zones = buildZones(editor.columns, editor.rows);
    return `
      <section class="section card win-editor">
        <div class="card-head"><div class="card-title"><span class="card-icon">${MK.icon('pencil')}</span>
          <div><h3>${editor.id ? 'Edit zone layout' : 'New zone layout'}</h3><p>Set column widths in percent, and how many rows each column has.</p></div></div>
          <div class="card-actions"><button class="icon-btn ghost" type="button" data-act="close-editor" aria-label="Close">${MK.icon('x')}</button></div></div>
        <div class="card-body win-editor-body">
          <div class="stack">
            <label class="field"><span>Name</span><input class="text-input" id="winZName" maxlength="40" value="${esc(editor.name)}" placeholder="e.g. Ultrawide" /></label>
            <label class="field"><span>Column widths (%)</span><input class="text-input mono" id="winZCols" value="${esc(editor.columns)}" placeholder="25,50,25" /></label>
            <label class="field"><span>Rows per column</span><input class="text-input mono" id="winZRows" value="${esc(editor.rows)}" placeholder="2,1,2" /></label>
            <p class="hint">Example: widths <span class="mono">25,50,25</span> with rows <span class="mono">2,1,2</span> gives a big centre zone with two zones on each side.</p>
          </div>
          <div class="win-editor-preview">${zonesSvg({ name: editor.name, zones })}<span class="hint">${plural(zones.length, 'zone')}</span></div>
        </div>
        <div class="card-foot row"><span class="win-grow"></span>
          <button class="btn" type="button" data-act="close-editor">Cancel</button>
          <button class="btn btn-primary" type="button" data-act="save-zone">Save layout</button></div>
      </section>`;
  }

  /* ----- Panic & privacy ----- */

  function renderPanic() {
    const p = pane('panic');
    if (!state) { p.innerHTML = loading(); return; }
    const s = state.panic;
    const pr = state.privacy;
    const results = panicResult ? Object.fromEntries(panicResult.steps.map((x) => [x.step, x])) : {};
    p.innerHTML = `
      <div class="grid-2 section">
        <section class="card win-panic">
          <div class="card-head"><div class="card-title"><span class="card-icon win-danger-icon">${MK.icon('siren')}</span>
            <div><h3>Panic button</h3><p>One key to get everything off screen and quiet.</p></div></div>
            <div class="card-actions">${bindHint('windows.panic', 'run')}<button class="btn btn-sm" type="button" data-act="bind" data-type="windows.panic" data-target="run" data-label="Panic button">${MK.icon('keyboard')}Bind to key</button></div></div>
          <div class="card-body stack">
            <button class="win-panic-btn" type="button" data-act="panic">${MK.icon('siren')}<span>Panic</span><small>${esc(PANIC_STEPS.filter((x) => s[x.key]).map((x) => x.label).join(', ') || 'No steps turned on')}</small></button>
            <div class="win-steps">${PANIC_STEPS.map((x) => {
              const r = results[x.step];
              return `
              <div class="setting-row">
                <div class="win-step"><span class="win-step-icon">${MK.icon(x.icon)}</span><div><strong>${x.label}</strong><span>${r && panicResult.dryRun && r.enabled ? `<span class="${r.ok ? 'win-ok' : 'win-bad'}">${esc(r.detail)}</span>` : x.sub}</span></div></div>
                <label class="switch"><input type="checkbox" data-panic="${x.key}" ${s[x.key] ? 'checked' : ''}><span class="slider"></span></label>
              </div>`;
            }).join('')}</div>
            <div class="row"><button class="btn btn-sm" type="button" data-act="panic-test">${MK.icon('circle-check')}Check steps (changes nothing)</button>
              ${panicResult && panicResult.dryRun ? '<span class="status-line ok">Checked. Results are shown next to each step.</span>' : ''}</div>
          </div>
        </section>

        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon">${MK.icon('eye-off')}</span>
            <div><h3>Privacy screen</h3><p>Covers every monitor at once. Press the same key again, or Esc, to return.</p></div></div>
            <div class="card-actions">${bindHint('windows.privacy', 'toggle')}<button class="btn btn-sm" type="button" data-act="bind" data-type="windows.privacy" data-target="toggle" data-label="Privacy screen">${MK.icon('keyboard')}Bind to key</button></div></div>
          <div class="card-body stack">
            <div class="win-privacy-styles">
              ${[['blur', 'Blurred screen', 'A blurred snapshot of what was on screen'], ['black', 'Solid black', 'Nothing visible at all']].map(([v, l, d]) => `
                <button class="toggle-tile ${pr.style === v ? 'on' : ''}" type="button" data-act="privacy-style" data-style="${v}">
                  <span class="win-privacy-swatch ${v}"></span><span>${l}</span><small>${d}</small></button>`).join('')}
            </div>
            ${pr.style === 'blur' ? `<label class="field"><span>Blur strength</span><div class="range-row"><input class="range" type="range" min="1" max="10" value="${pr.blur}" id="winBlur" /><span class="range-value">${pr.blur}</span></div></label>` : ''}
            <div class="setting-row"><div><strong>Show how to return</strong><span>"Press the key again or Esc to return" at the bottom of the main screen.</span></div>
              <label class="switch"><input type="checkbox" id="winHint" ${pr.hint ? 'checked' : ''}><span class="slider"></span></label></div>
            <div class="row"><button class="btn btn-primary" type="button" data-act="privacy">${MK.icon('eye-off')}Show privacy screen</button><span class="hint">Esc closes it.</span></div>
          </div>
        </section>
      </div>`;
    MK.hydrate(p);
    p.querySelectorAll('input.range').forEach((r) => MK.setRangeFill(r));
  }

  /* ---------- Modal (panic confirm) ---------- */

  function confirmPanic() {
    const s = state.panic;
    const host = $('#winModal');
    host.innerHTML = `
      <div class="overlay win-overlay" data-act="modal-close">
        <div class="modal-card win-modal" role="dialog" aria-modal="true" aria-labelledby="winPanicTitle">
          <div class="modal-head"><h3 id="winPanicTitle">Run the panic button?</h3><button class="icon-btn ghost" type="button" data-act="modal-close" aria-label="Close">${MK.icon('x')}</button></div>
          <div class="modal-body"><div class="list">${PANIC_STEPS.filter((x) => s[x.key]).map((x) => `
            <div class="list-row"><span class="list-icon">${MK.icon(x.icon)}</span><div class="list-main"><strong>${x.label}</strong><span>${x.sub}</span></div></div>`).join('') || '<div class="list-empty">No steps are turned on.</div>'}</div></div>
          <div class="modal-foot"><span></span><div class="modal-foot-right">
            <button class="btn" type="button" data-act="modal-close">Cancel</button>
            <button class="btn btn-danger-solid" type="button" data-act="panic-run">${MK.icon('siren')}Run now</button></div></div>
        </div>
      </div>`;
    MK.hydrate(host);
    host.querySelector('[data-act="panic-run"]').focus();
  }

  /* ---------- Events ---------- */

  function onClick(e) {
    const zoneEl = e.target.closest('.win-zone.clickable');
    if (zoneEl) {
      const card = zoneEl.closest('.win-zone-card');
      const id = card.querySelector('[data-act="bind-zone"]').dataset.id;
      if (!tryTarget) { MK.toast('Choose a window to try zones on first.', 'info'); $('#winTry').focus(); return; }
      MK.send('windows.zoneTry', { hwnd: Number(tryTarget), layout: id, zone: Number(zoneEl.dataset.zone) });
      return;
    }
    const b = e.target.closest('[data-act]');
    if (!b) return;
    if (b.dataset.act === 'modal-close' && e.target !== b && b.classList.contains('overlay')) return;
    switch (b.dataset.act) {
      case 'save-layout': {
        const input = $('#winLayoutName');
        if (!input.value.trim()) { input.classList.add('invalid'); input.focus(); return; }
        MK.send('windows.saveLayout', { name: input.value.trim() });
        input.value = '';
        break;
      }
      case 'apply-layout': MK.send('windows.applyLayout', { id: b.dataset.id }); break;
      case 'toggle-layout':
        if (openLayouts.has(b.dataset.id)) openLayouts.delete(b.dataset.id); else openLayouts.add(b.dataset.id);
        renderLayouts();
        break;
      case 'delete-layout': {
        const l = state.layouts.find((x) => x.id === b.dataset.id);
        if (l && confirm(`Delete the window layout "${l.name}"?`)) MK.send('windows.deleteLayout', { id: l.id });
        break;
      }
      case 'bind': MK.bindKey({ type: b.dataset.type, target: b.dataset.target, label: b.dataset.label, name: b.dataset.label }); break;
      case 'bind-zone': MK.bindKey({ type: 'windows.zone', target: b.dataset.id + ':1', label: `${b.dataset.name}: zone 1`, name: `Zone 1 (${b.dataset.name})` }); break;
      case 'new-zone': editor = { id: '', name: '', columns: '50,50', rows: '1,2' }; renderZones(); break;
      case 'edit-zone': {
        const l = state.zoneLayouts.find((x) => x.id === b.dataset.id);
        if (l) { editor = { id: l.id, name: l.name, columns: l.columns, rows: l.rows }; renderZones(); }
        break;
      }
      case 'delete-zone': {
        const l = state.zoneLayouts.find((x) => x.id === b.dataset.id);
        if (l && confirm(`Delete the zone layout "${l.name}"?`)) MK.send('windows.deleteZoneLayout', { id: l.id });
        break;
      }
      case 'close-editor': editor = null; renderZones(); break;
      case 'save-zone':
        if (!editor.name.trim()) { $('#winZName').classList.add('invalid'); $('#winZName').focus(); return; }
        MK.send('windows.saveZoneLayout', editor);
        editor = null;
        break;
      case 'panic': confirmPanic(); break;
      case 'panic-run': $('#winModal').innerHTML = ''; MK.send('windows.panic', { dryRun: false }); break;
      case 'panic-test': MK.send('windows.panic', { dryRun: true }); break;
      case 'modal-close': $('#winModal').innerHTML = ''; break;
      case 'privacy-style': savePrivacy({ style: b.dataset.style }); break;
      case 'privacy': MK.send('windows.privacy'); break;
    }
  }

  function savePrivacy(patch) {
    state.privacy = Object.assign({}, state.privacy, patch);
    MK.send('windows.setPrivacy', state.privacy);
  }

  function onChange(e) {
    const t = e.target;
    if (t.id === 'winLaunch') MK.send('windows.setLaunchMissing', { on: t.checked });
    else if (t.dataset.actPin) MK.send('windows.pin', { hwnd: Number(t.dataset.actPin), on: t.checked });
    else if (t.dataset.actRange === 'opacity') { dragging.delete(t.dataset.hwnd); MK.send('windows.opacity', { hwnd: Number(t.dataset.hwnd), percent: Number(t.value) }); }
    else if (t.dataset.monitor) MK.send('windows.setMonitorZone', { monitor: t.dataset.monitor, layout: t.value });
    else if (t.id === 'winGap') MK.send('windows.setGap', { gap: Number(t.value) });
    else if (t.id === 'winTry') tryTarget = t.value;
    else if (t.dataset.panic) { state.panic = Object.assign({}, state.panic, { [t.dataset.panic]: t.checked }); panicResult = null; MK.send('windows.setPanic', state.panic); }
    else if (t.id === 'winBlur') savePrivacy({ blur: Number(t.value) });
    else if (t.id === 'winHint') savePrivacy({ hint: t.checked });
  }

  function onInput(e) {
    const t = e.target;
    if (t.id === 'winLayoutName') t.classList.remove('invalid');
    if (t.id === 'winFilter') {
      filter = t.value;
      const pos = t.selectionStart;
      renderPin();
      const f = $('#winFilter');
      f.focus();
      f.setSelectionRange(pos, pos);
    } else if (t.dataset.actRange === 'opacity') {
      dragging.add(t.dataset.hwnd);
      MK.setRangeFill(t);
      t.parentElement.querySelector('.range-value').textContent = t.value + '%';
      clearTimeout(onInput['t' + t.dataset.hwnd]);
      onInput['t' + t.dataset.hwnd] = setTimeout(() => MK.send('windows.opacity', { hwnd: Number(t.dataset.hwnd), percent: Number(t.value) }), 60);
    } else if (t.id === 'winBlur') {
      MK.setRangeFill(t);
      t.parentElement.querySelector('.range-value').textContent = t.value;
    } else if (editor && (t.id === 'winZName' || t.id === 'winZCols' || t.id === 'winZRows')) {
      t.classList.remove('invalid');
      if (t.id === 'winZName') editor.name = t.value;
      if (t.id === 'winZCols') editor.columns = t.value;
      if (t.id === 'winZRows') editor.rows = t.value;
      const prev = root.querySelector('.win-editor-preview');
      const zones = buildZones(editor.columns, editor.rows);
      if (prev) prev.innerHTML = `${zonesSvg({ name: editor.name, zones })}<span class="hint">${plural(zones.length, 'zone')}</span>`;
    }
  }

  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && root && $('#winModal') && $('#winModal').innerHTML) $('#winModal').innerHTML = '';
  });

  /* ---------- Host messages ---------- */

  MK.on('windows.state', (s) => {
    state = s;
    registerActions();
    if (root && !(tab === 'zones' && editor) && !(tab === 'pin' && dragging.size)) render();
    else if (root && tab === 'zones' && editor) { /* keep the editor's inputs */ }
  });
  MK.on('windows.list', (list) => {
    windows = list || [];
    if (!root) return;
    if (tab === 'pin' && !dragging.size && document.activeElement?.id !== 'winFilter') renderPin();
    if (tab === 'pin' && document.activeElement?.id === 'winFilter') {
      const pos = document.activeElement.selectionStart;
      renderPin();
      const f = $('#winFilter');
      f.focus();
      f.setSelectionRange(pos, pos);
    }
    if (tab === 'zones' && !editor && document.activeElement?.id !== 'winTry') {
      const sel = $('#winTry');
      if (sel) renderZones();
    }
  });
  MK.on('windows.panicResult', (r) => {
    panicResult = r;
    if (tab === 'panic') renderPanic();
  });
  MK.on('windows.privacy', (p) => { if (state) state.privacyShown = p.shown; });

  /* ---------- Shortcut editor + command palette ---------- */

  let lastKey = '';
  function registerActions() {
    const layouts = (state && state.layouts) || [];
    const zoneLayouts = (state && state.zoneLayouts) || [];
    const key = JSON.stringify([layouts.map((l) => [l.id, l.name]), zoneLayouts.map((z) => [z.id, z.name, z.zones.length])]);
    if (key === lastKey) return;
    lastKey = key;
    MK.unregisterActions('windows.layout');
    MK.unregisterActions('windows.zone');
    MK.registerActions([
      ...layouts.map((l) => ({ type: 'windows.layout', target: l.id, label: 'Window layout: ' + l.name, icon: 'grid-four', group: 'Windows' })),
      { type: 'windows.layout', target: '*', matchAnyTarget: true, hidden: true, label: 'Window layout', icon: 'grid-four', group: 'Windows' },
      { type: 'windows.pin', target: 'active', label: 'Pin active window on top', icon: 'push-pin', group: 'Windows', description: 'Toggles always-on-top for the active window' },
      { type: 'windows.opacity', target: 'active:cycle', label: 'Cycle window opacity', icon: 'eye', group: 'Windows', description: '100, 85, 70, 55%' },
      { type: 'windows.opacity', target: 'active:100', label: 'Window opacity 100%', icon: 'eye', group: 'Windows' },
      { type: 'windows.opacity', target: '*', matchAnyTarget: true, hidden: true, label: 'Window opacity', icon: 'eye', group: 'Windows' },
      ...zoneLayouts.flatMap((z) => z.zones.map((_, i) => ({ type: 'windows.zone', target: `${z.id}:${i + 1}`, label: `${z.name}: zone ${i + 1}`, icon: 'columns-2', group: 'Windows' }))),
      { type: 'windows.zone', target: 'monitor:1', label: "Monitor's layout: zone 1", icon: 'columns-2', group: 'Windows' },
      { type: 'windows.zone', target: 'monitor:2', label: "Monitor's layout: zone 2", icon: 'columns-2', group: 'Windows' },
      { type: 'windows.zone', target: '*', matchAnyTarget: true, hidden: true, label: 'Snap to zone', icon: 'columns-2', group: 'Windows' },
      { type: 'windows.move', target: 'next-monitor', label: 'Move window to next monitor', icon: 'arrows-left-right', group: 'Windows' },
      { type: 'windows.move', target: 'prev-monitor', label: 'Move window to previous monitor', icon: 'arrows-left-right', group: 'Windows' },
      { type: 'windows.panic', target: 'run', label: 'Panic button', icon: 'siren', group: 'Windows', description: 'Pause media, mute, minimize all, lock (as set in Windows > Panic)' },
      { type: 'windows.privacy', target: 'toggle', label: 'Privacy screen', icon: 'eye-off', group: 'Windows' }
    ]);
    if (MK.unregisterSearch) MK.unregisterSearch('windows.*');
    MK.registerSearch?.([
      { id: 'windows.view', title: 'Windows', subtitle: 'Layouts, pin on top, snap zones', keywords: 'window layout pin topmost opacity zones snap fancyzones', icon: 'app-window', view: 'windows' },
      ...layouts.map((l) => ({ id: 'windows.layout.' + l.id, title: 'Window layout: ' + l.name, subtitle: 'Windows', keywords: 'layout arrange windows', icon: 'grid-four', run: () => MK.send('windows.applyLayout', { id: l.id }) })),
      { id: 'windows.panic', title: 'Panic button', subtitle: 'Windows', keywords: 'panic boss key mute lock hide', icon: 'siren', run: () => { MK.showView('windows'); setTab('panic'); if (state) confirmPanic(); } },
      { id: 'windows.privacy', title: 'Privacy screen', subtitle: 'Cover all monitors (Esc to return)', keywords: 'privacy blur hide screen', icon: 'eye-off', run: () => MK.send('windows.privacy') }
    ]);
  }

  MK.registerView({
    id: 'windows',
    title: 'Windows',
    subtitle: 'Layouts, pin on top, snap zones, panic button and privacy screen',
    icon: 'app-window',
    order: 53,
    mount,
    onShow() { MK.send('windows.watch', { on: true }); },
    onHide() { MK.send('windows.watch', { on: false }); }
  });
})();
