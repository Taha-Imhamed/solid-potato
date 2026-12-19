/* Displays view: monitor details and arrangement, resolution / refresh rate with a 15 s safety revert,
   HDR, scaling, display profiles, Win+P modes, automatic dark mode at sunset and the night light state.
   Host module: Modules/Displays/DisplaysModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  /* Cities for the sunset schedule (no online lookup: nothing leaves the PC). */
  const CITIES = [
    ['Amsterdam', 52.37, 4.9], ['Athens', 37.98, 23.73], ['Auckland', -36.85, 174.76], ['Bangkok', 13.76, 100.5], ['Barcelona', 41.39, 2.17],
    ['Beijing', 39.9, 116.41], ['Berlin', 52.52, 13.4], ['Bogota', 4.71, -74.07], ['Brussels', 50.85, 4.35], ['Budapest', 47.5, 19.04],
    ['Buenos Aires', -34.6, -58.38], ['Cairo', 30.04, 31.24], ['Cape Town', -33.92, 18.42], ['Casablanca', 33.57, -7.59], ['Chicago', 41.88, -87.63],
    ['Copenhagen', 55.68, 12.57], ['Delhi', 28.61, 77.21], ['Dubai', 25.2, 55.27], ['Dublin', 53.35, -6.26], ['Helsinki', 60.17, 24.94],
    ['Hong Kong', 22.32, 114.17], ['Istanbul', 41.01, 28.98], ['Jakarta', -6.21, 106.85], ['Johannesburg', -26.2, 28.05], ['Lagos', 6.52, 3.38],
    ['Lisbon', 38.72, -9.14], ['London', 51.51, -0.13], ['Los Angeles', 34.05, -118.24], ['Madrid', 40.42, -3.7], ['Manila', 14.6, 120.98],
    ['Melbourne', -37.81, 144.96], ['Mexico City', 19.43, -99.13], ['Miami', 25.76, -80.19], ['Milan', 45.46, 9.19], ['Montreal', 45.5, -73.57],
    ['Moscow', 55.76, 37.62], ['Mumbai', 19.08, 72.88], ['Nairobi', -1.29, 36.82], ['New York', 40.71, -74.01], ['Oslo', 59.91, 10.75],
    ['Paris', 48.86, 2.35], ['Prague', 50.08, 14.44], ['Reykjavik', 64.15, -21.94], ['Riyadh', 24.71, 46.68], ['Rome', 41.9, 12.5],
    ['San Francisco', 37.77, -122.42], ['Santiago', -33.45, -70.67], ['Sao Paulo', -23.55, -46.63], ['Seattle', 47.61, -122.33], ['Seoul', 37.57, 126.98],
    ['Singapore', 1.35, 103.82], ['Stockholm', 59.33, 18.07], ['Sydney', -33.87, 151.21], ['Taipei', 25.03, 121.57], ['Tokyo', 35.68, 139.69],
    ['Toronto', 43.65, -79.38], ['Tripoli', 32.89, 13.19], ['Tunis', 36.81, 10.18], ['Vancouver', 49.28, -123.12], ['Vienna', 48.21, 16.37],
    ['Warsaw', 52.23, 21.01], ['Zurich', 47.38, 8.54]
  ];

  let root = null;
  let state = null;
  let profiles = [];
  let theme = null;
  let draft = null;           // auto dark mode settings being edited
  let preview = null;         // host-computed preview for the draft
  let selected = localStorage.getItem('dsp.selected') || '';
  let tab = localStorage.getItem('dsp.tab') || 'monitors';
  let validateOnly = false;
  let modeSel = { res: '', hz: '' };
  let pending = null;
  let lastResult = null;

  const $ = (sel) => (root ? root.querySelector(sel) : null);
  const TABS = [
    { id: 'monitors', label: 'Monitors', icon: 'monitor' },
    { id: 'profiles', label: 'Profiles & modes', icon: 'layers' },
    { id: 'theme', label: 'Dark mode & night light', icon: 'moon' }
  ];
  const TOPOLOGIES = [
    { id: 'internal', label: 'Only main screen', sub: 'PC screen only', icon: 'monitor' },
    { id: 'extend', label: 'Extend', sub: 'One big desktop', icon: 'columns-2' },
    { id: 'clone', label: 'Duplicate', sub: 'Same picture on all', icon: 'copy' },
    { id: 'external', label: 'Only second screen', sub: 'Second screen only', icon: 'monitor-play' }
  ];

  const fmtHz = (m) => (Math.abs(m.refreshRate - Math.round(m.refreshRate)) < 0.05 ? Math.round(m.refreshRate) : m.refreshRate.toFixed(2)) + ' Hz';
  const monitors = () => (state && state.monitors) || [];
  const current = () => monitors().find((m) => m.id === selected) || monitors().find((m) => m.primary) || monitors()[0];
  const timeOf = (iso) => (iso ? new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }) : '');
  function dayOf(iso) {
    if (!iso) return '';
    const d = new Date(iso);
    const today = new Date();
    const tomorrow = new Date(); tomorrow.setDate(today.getDate() + 1);
    if (d.toDateString() === today.toDateString()) return 'today';
    if (d.toDateString() === tomorrow.toDateString()) return 'tomorrow';
    return d.toLocaleDateString([], { weekday: 'long' });
  }

  /* ---------- Arrangement preview (SVG, coloured by CSS classes so it follows the theme) ---------- */

  function arrangementSvg(list, opts = {}) {
    const items = list.filter((m) => !m.cloneOf);
    if (!items.length) return '';
    const minX = Math.min(...items.map((m) => m.x)), minY = Math.min(...items.map((m) => m.y));
    const maxX = Math.max(...items.map((m) => m.x + m.width)), maxY = Math.max(...items.map((m) => m.y + m.height));
    const w = maxX - minX, h = maxY - minY;
    const pad = w * 0.03;
    const gap = Math.max(w, h) * 0.006;
    const mini = Boolean(opts.mini);
    // One text scale for every monitor, so labels match in size.
    const base = Math.min(...items.map((m) => Math.min(m.width, m.height)));
    const rects = items.map((m, i) => {
      const x = m.x - minX + gap, y = m.y - minY + gap, rw = m.width - gap * 2, rh = m.height - gap * 2;
      const fs = base;
      const clones = list.filter((c) => c.cloneOf === m.id).length;
      const sel = !mini && m.id === (current() || {}).id;
      return `<g class="dsp-mon${sel ? ' selected' : ''}${m.primary ? ' primary' : ''}" data-id="${esc(m.id || '')}">
        <rect x="${x}" y="${y}" width="${rw}" height="${rh}" rx="${fs * 0.035}"/>
        ${mini ? `<text class="dsp-mon-num" x="${x + rw / 2}" y="${y + rh / 2}" font-size="${fs * 0.42}">${i + 1}</text>` : `
        <text class="dsp-mon-num" x="${x + rw / 2}" y="${y + rh * 0.42}" font-size="${fs * 0.26}">${m.number || i + 1}</text>
        <text class="dsp-mon-name" x="${x + rw / 2}" y="${y + rh * 0.62}" font-size="${fs * 0.075}">${esc((m.name || '').slice(0, 28))}${clones ? ' +' + clones : ''}</text>
        <text class="dsp-mon-sub" x="${x + rw / 2}" y="${y + rh * 0.75}" font-size="${fs * 0.062}">${m.width}×${m.height} · ${m.refreshRate ? fmtHz(m) : m.hz + ' Hz'}</text>
        ${m.primary ? `<text class="dsp-mon-tag" x="${x + rw / 2}" y="${y + rh * 0.88}" font-size="${fs * 0.055}">PRIMARY</text>` : ''}`}
      </g>`;
    }).join('');
    return `<svg class="dsp-arr${mini ? ' mini' : ''}" viewBox="${-pad} ${-pad} ${w + pad * 2} ${h + pad * 2}" preserveAspectRatio="xMidYMid meet" role="img" aria-label="Monitor arrangement">${rects}</svg>`;
  }

  /* ---------- Markup ---------- */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div id="dspPending"></div>
      <div class="tab-bar dsp-tabs">${TABS.map((t) => `<button type="button" data-tab="${t.id}">${MK.icon(t.icon)}<span>${t.label}</span></button>`).join('')}</div>
      <div data-pane="monitors"></div>
      <div data-pane="profiles" class="hidden"></div>
      <div data-pane="theme" class="hidden"></div>`;
    el.querySelectorAll('.dsp-tabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    el.addEventListener('click', onClick);
    el.addEventListener('change', onChange);
    el.addEventListener('input', onInput);
    setTab(tab, true);
    MK.onTheme(() => renderMonitors());
  }

  function setTab(id, quiet) {
    tab = TABS.some((t) => t.id === id) ? id : 'monitors';
    localStorage.setItem('dsp.tab', tab);
    root.querySelectorAll('.dsp-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    root.querySelectorAll('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== tab));
    if (!quiet) render();
  }

  function render() {
    if (!root) return;
    renderPending();
    if (tab === 'monitors') renderMonitors();
    else if (tab === 'profiles') renderProfiles();
    else renderTheme();
  }

  function renderPending() {
    const host = $('#dspPending');
    if (!host) return;
    if (!pending) { host.innerHTML = ''; return; }
    host.innerHTML = `
      <div class="notice warn dsp-pending">
        ${MK.icon('timer')}
        <div class="dsp-pending-text"><b>Keep these display settings?</b><span>${esc(pending.description)} Reverting in ${pending.secondsLeft} s.</span></div>
        <div class="dsp-pending-actions">
          <button class="btn btn-sm" type="button" data-act="revert">Revert</button>
          <button class="btn btn-primary btn-sm" type="button" data-act="keep">${MK.icon('check')}Keep changes</button>
        </div>
      </div>`;
  }

  function loadingPane() {
    return `<div class="dsp-loading"><div class="skeleton dsp-sk-arr"></div><div class="grid-4">${'<div class="skeleton dsp-sk-tile"></div>'.repeat(4)}</div></div>`;
  }

  function resultLine() {
    if (!lastResult) return '';
    return `<div class="status-line ${lastResult.ok ? 'ok' : 'err'}">${MK.icon(lastResult.ok ? 'circle-check' : 'circle-alert')}<span>${esc(lastResult.message)}</span></div>`;
  }

  function renderMonitors() {
    const pane = root && root.querySelector('[data-pane="monitors"]');
    if (!pane || tab !== 'monitors') return;
    if (!state) { pane.innerHTML = loadingPane(); return; }
    const m = current();
    if (!m) {
      pane.innerHTML = `<div class="empty-state"><div class="empty-art">${MK.icon('monitor')}</div><h4>No displays found</h4><p>Windows reported no active display paths.</p></div>`;
      return;
    }
    const group = m.modes.find((g) => g.width === m.width && g.height === m.height);
    if (!modeSel.res || !m.modes.some((g) => `${g.width}x${g.height}` === modeSel.res)) modeSel = { res: `${m.width}x${m.height}`, hz: String(m.refreshInt) };
    const selGroup = m.modes.find((g) => `${g.width}x${g.height}` === modeSel.res) || group || m.modes[0];
    if (selGroup && !selGroup.rates.includes(Number(modeSel.hz))) modeSel.hz = String(selGroup.rates[0]);
    const changed = selGroup && (selGroup.width !== m.width || selGroup.height !== m.height || Number(modeSel.hz) !== m.refreshInt);
    const hdr = m.hdr || {};
    const hdrBadge = hdr.api === 0 ? '<span class="badge outline">Unknown</span>'
      : !hdr.supported ? '<span class="badge outline">Not supported</span>'
        : `<span class="badge ${hdr.enabled ? 'ok' : ''}"><span class="dot"></span>${hdr.enabled ? 'On' : 'Off'}</span>`;

    pane.innerHTML = `
      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon">${MK.icon('monitor')}</span>
            <div><h3>Arrangement</h3><p>${monitors().length} display${monitors().length === 1 ? '' : 's'} · ${esc(topologyLabel(state.topology))}. Click a display to see its settings.</p></div></div>
          <div class="card-actions">
            <button class="btn btn-sm" type="button" data-act="identify-settings">${MK.icon('external-link')}Display settings</button>
            <button class="icon-btn" type="button" data-act="reload" title="Refresh" aria-label="Refresh">${MK.icon('refresh-cw')}</button>
          </div>
        </div>
        <div class="card-body dsp-arr-wrap">${arrangementSvg(monitors())}</div>
      </section>

      <section class="section">
        <div class="section-head"><div><h3>${esc(m.name)}</h3><p class="section-sub">Display ${m.number || ''} · ${esc(m.connection)}${m.primary ? ' · Primary display' : ''}${m.cloneOf ? ' · Duplicate of another display' : ''}</p></div></div>
        <div class="grid-4">
          <div class="stat-tile"><div class="stat-label">${MK.icon('monitor')}Resolution</div><div class="stat-value">${m.width}×${m.height}</div><div class="stat-sub">${m.bitsPerPixel ? m.bitsPerPixel + '-bit colour' : ''}${m.orientation ? ' · rotated' : ''}</div></div>
          <div class="stat-tile"><div class="stat-label">${MK.icon('activity')}Refresh rate</div><div class="stat-value">${fmtHz(m)}</div><div class="stat-sub">${group ? group.rates.length + ' rate' + (group.rates.length === 1 ? '' : 's') + ' at this resolution' : ''}</div></div>
          <div class="stat-tile"><div class="stat-label">${MK.icon('search')}Scale</div><div class="stat-value">${m.scalePercent || '?'}%</div><div class="stat-sub">${m.recommendedScale ? 'Recommended ' + m.recommendedScale + '%' : 'Effective DPI scale'}</div></div>
          <div class="stat-tile"><div class="stat-label">${MK.icon('sun')}HDR</div><div class="stat-value dsp-hdr-val">${hdr.supported ? (hdr.enabled ? 'On' : 'Off') : 'No'}</div><div class="stat-sub">${hdr.supported ? esc(hdr.mode) + (hdr.bitsPerColor ? ' · ' + hdr.bitsPerColor + ' bits per channel' : '') : 'Not supported by this display'}</div></div>
        </div>
      </section>

      <div class="grid-2 section">
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon">${MK.icon('activity')}</span>
            <div><h3>Resolution and refresh rate</h3><p>Checked with Windows first. You get ${state.confirmSeconds || 15} s to keep it, or it changes back.</p></div></div></div>
          <div class="card-body stack">
            <div class="grid-2">
              <label class="field"><span>Resolution</span><select class="select" id="dspRes">${m.modes.map((g) => {
                const v = `${g.width}x${g.height}`;
                return `<option value="${v}" ${v === modeSel.res ? 'selected' : ''}>${g.width} × ${g.height}${g.width === m.width && g.height === m.height ? ' (current)' : ''}</option>`;
              }).join('')}</select></label>
              <label class="field"><span>Refresh rate</span><select class="select" id="dspHz">${(selGroup ? selGroup.rates : []).map((r) =>
                `<option value="${r}" ${String(r) === modeSel.hz ? 'selected' : ''}>${r} Hz${selGroup.width === m.width && selGroup.height === m.height && r === m.refreshInt ? ' (current)' : ''}</option>`).join('')}</select></label>
            </div>
            <div class="row dsp-btn-row">
              <button class="btn" type="button" data-act="test-mode" ${selGroup ? '' : 'disabled'}>${MK.icon('circle-check')}Check</button>
              <button class="btn btn-primary" type="button" data-act="apply-mode" ${changed ? '' : 'disabled'}>Apply</button>
              <span class="dsp-flex"></span>
              <button class="btn btn-quiet btn-sm" type="button" data-act="bind" data-type="displays.refresh" data-target="cycle${m.primary ? '' : '@' + m.number}" data-label="Cycle refresh rate">${MK.icon('keyboard')}Key: cycle rate</button>
            </div>
            ${resultLine()}
          </div>
        </section>

        <div class="stack">
          <section class="card">
            <div class="card-head"><div class="card-title"><span class="card-icon">${MK.icon('search')}</span>
              <div><h3>Scaling</h3><p>Size of text, apps and other items on this display.</p></div></div></div>
            <div class="card-body">
              ${m.scaleSupported ? `
                <div class="select-row">
                  <select class="select" id="dspScale">${m.scaleOptions.map((p) => `<option value="${p}" ${p === m.scalePercent ? 'selected' : ''}>${p}%${p === m.recommendedScale ? ' (recommended)' : ''}</option>`).join('')}</select>
                  <button class="btn" type="button" data-act="test-scale">Check</button>
                  <button class="btn btn-primary" type="button" data-act="apply-scale">Apply</button>
                </div>
                <p class="hint">Some apps update after you sign out and back in.</p>`
                : `<div class="status-line">${MK.icon('info')}<span>Scaling can't be read for this display. Use Windows display settings.</span></div>`}
            </div>
          </section>
          <section class="card">
            <div class="card-head">
              <div class="card-title"><span class="card-icon">${MK.icon('sun')}</span>
                <div><h3>HDR</h3><p>${hdr.supported ? 'High dynamic range for games and video.' : 'This display does not report HDR support.'}</p></div></div>
              <div class="card-actions">${hdr.supported
                ? `<label class="switch" title="HDR"><input type="checkbox" id="dspHdr" ${hdr.enabled ? 'checked' : ''} ${hdr.limitedByPolicy ? 'disabled' : ''}><span class="slider"></span></label>`
                : hdrBadge}</div>
            </div>
            ${hdr.supported ? `<div class="card-body row"><span class="hint">${hdr.limitedByPolicy ? 'Blocked by a policy such as battery saver.' : 'Turns on instantly; no restart needed.'}</span><span class="dsp-flex"></span>
              <button class="btn btn-quiet btn-sm" type="button" data-act="bind" data-type="displays.hdr" data-target="toggle" data-label="Toggle HDR">${MK.icon('keyboard')}Key: toggle HDR</button></div>` : ''}
          </section>
        </div>
      </div>

      <section class="section">
        <div class="section-head"><div><h3>Details</h3></div></div>
        <div class="list">
          ${detailRow('Name', esc(m.name))}
          ${detailRow('Connection', esc(m.connection) + (m.internal ? ' (built-in)' : ''))}
          ${detailRow('Position', `${m.x}, ${m.y}`)}
          ${detailRow('Primary', m.primary ? 'Yes' : 'No')}
          ${detailRow('Windows device', `<span class="mono">${esc(m.gdiName)}</span>`)}
          ${detailRow('Supported modes', m.modes.length + ' resolutions')}
        </div>
      </section>`;
    MK.hydrate(pane);
  }

  function detailRow(label, value) {
    return `<div class="list-row dsp-detail"><div class="list-main"><strong>${label}</strong></div><span class="dsp-detail-val">${value}</span></div>`;
  }

  function topologyLabel(t) {
    const x = TOPOLOGIES.find((o) => o.id === t);
    return x ? x.label : 'Custom layout';
  }

  function renderProfiles() {
    const pane = root && root.querySelector('[data-pane="profiles"]');
    if (!pane || tab !== 'profiles') return;
    if (!state) { pane.innerHTML = loadingPane(); return; }
    pane.innerHTML = `
      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon">${MK.icon('layers')}</span>
            <div><h3>Quick modes</h3><p>Like Win+P. You get ${state.confirmSeconds || 15} s to keep a new mode.</p></div></div>
          <div class="card-actions"><label class="dsp-check"><span>Check only</span><label class="switch"><input type="checkbox" id="dspValidate" ${validateOnly ? 'checked' : ''}><span class="slider"></span></label></label></div>
        </div>
        <div class="card-body">
          <div class="grid-4">${TOPOLOGIES.map((t) => `
            <button class="toggle-tile dsp-topo ${state.topology === t.id ? 'on' : ''}" type="button" data-act="topology" data-mode="${t.id}">
              ${MK.icon(t.icon)}<span>${t.label}</span><small>${state.topology === t.id ? 'Current' : t.sub}</small>
            </button>`).join('')}</div>
          ${resultLine()}
        </div>
      </section>

      <section class="section">
        <div class="section-head">
          <div><h3>Display profiles</h3><p class="section-sub">Save the whole setup (which displays are on, resolutions, refresh rates, positions) and switch back with one key.</p></div>
        </div>
        <div class="card dsp-save-card"><div class="card-body row">
          <input class="text-input" id="dspProfileName" maxlength="60" placeholder="Profile name, e.g. Gaming or Desk" />
          <button class="btn btn-primary" type="button" data-act="save-profile">${MK.icon('plus')}Save current setup</button>
        </div></div>
        <div class="list dsp-profiles">${profiles.length ? profiles.map((p) => {
          const bindings = MK.bindingsFor('displays.profile', p.id);
          return `
          <div class="list-row">
            <div class="dsp-profile-art">${arrangementSvg((p.monitors || []).map((m, i) => Object.assign({ id: 'p' + i, hz: m.hz }, m)), { mini: true })}</div>
            <div class="list-main"><strong>${esc(p.name)}</strong>
              <span>${(p.monitors || []).map((m) => `${esc(m.name)} ${m.width}×${m.height} ${m.hz} Hz`).join(' · ')}${bindings.length ? ' · Key: ' + esc(MK.describeBinding(bindings[0])) : ''}</span></div>
            <button class="btn btn-sm" type="button" data-act="check-profile" data-id="${esc(p.id)}">Check</button>
            <button class="btn btn-primary btn-sm" type="button" data-act="apply-profile" data-id="${esc(p.id)}">Apply</button>
            <button class="icon-btn ghost" type="button" data-act="bind" data-type="displays.profile" data-target="${esc(p.id)}" data-label="${esc(p.name)}" title="Bind to a key" aria-label="Bind to a key">${MK.icon('keyboard')}</button>
            <button class="icon-btn ghost danger" type="button" data-act="delete-profile" data-id="${esc(p.id)}" title="Delete" aria-label="Delete">${MK.icon('trash')}</button>
          </div>`;
        }).join('') : `<div class="list-empty">No profiles yet. Set up your displays the way you like, then save them here.</div>`}</div>
      </section>`;
    MK.hydrate(pane);
  }

  function renderTheme() {
    const pane = root && root.querySelector('[data-pane="theme"]');
    if (!pane || tab !== 'theme') return;
    if (!theme) { pane.innerHTML = loadingPane(); return; }
    if (!draft) draft = Object.assign({}, theme.settings);
    const p = preview || theme;
    const d = draft;
    const nl = state ? state.nightLight : null;
    const nextText = p.next ? `${p.next.dark ? 'Dark' : 'Light'} at ${timeOf(p.next.at)} ${dayOf(p.next.at)}` : (d.mode === 'off' ? 'Off' : 'Set a location');
    const city = CITIES.find((c) => c[0] === d.place);
    pane.innerHTML = `
      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon">${MK.icon('sunset')}</span>
            <div><h3>Automatic dark mode</h3><p>Switches the Windows app and taskbar theme. A manual change stays until the next switch.</p></div></div>
          <div class="card-actions"><span class="badge ${p.dark ? 'primary' : 'outline'}">${MK.icon(p.dark ? 'moon' : 'sun')}Windows is ${p.dark ? 'dark' : 'light'}</span></div>
        </div>
        <div class="card-body stack">
          <div class="tabs-inline" role="tablist">
            ${[['off', 'Off'], ['sun', 'Sunset to sunrise'], ['fixed', 'Fixed times']].map(([v, l]) => `<button type="button" data-act="theme-mode" data-mode="${v}" class="${d.mode === v ? 'active' : ''}">${l}</button>`).join('')}
          </div>
          ${d.mode === 'sun' ? `
            <div class="grid-4 dsp-loc">
              <label class="field dsp-span-2"><span>City</span><input class="text-input" id="dspCity" list="dspCities" placeholder="Type a city" value="${esc(d.place || '')}" /></label>
              <label class="field"><span>Latitude</span><input class="text-input" id="dspLat" inputmode="decimal" value="${d.latitude ?? ''}" placeholder="52.52" /></label>
              <label class="field"><span>Longitude</span><input class="text-input" id="dspLon" inputmode="decimal" value="${d.longitude ?? ''}" placeholder="13.40" /></label>
            </div>
            <datalist id="dspCities">${CITIES.map((c) => `<option value="${c[0]}"></option>`).join('')}</datalist>
            <div class="row">
              <button class="btn btn-sm" type="button" data-act="locate">${MK.icon('crosshair')}Use Windows location</button>
              <label class="field dsp-offset"><span class="dsp-sr">Offset</span><select class="select" id="dspOffset">
                ${[-60, -30, -15, 0, 15, 30, 60].map((o) => `<option value="${o}" ${Number(d.offsetMinutes || 0) === o ? 'selected' : ''}>${o === 0 ? 'Exactly at sunset and sunrise' : (Math.abs(o) + ' min ' + (o < 0 ? 'before sunset, after sunrise' : 'after sunset, before sunrise'))}</option>`).join('')}
              </select></label>
            </div>
            <p class="hint">${city ? 'Using ' + esc(city[0]) + '. ' : ''}Sun times are calculated on this PC (NOAA algorithm); the location is not sent anywhere.</p>` : ''}
          ${d.mode === 'fixed' ? `
            <div class="grid-4">
              <label class="field"><span>Light from</span><input class="text-input" type="time" id="dspLightAt" value="${esc(d.lightAt)}" /></label>
              <label class="field"><span>Dark from</span><input class="text-input" type="time" id="dspDarkAt" value="${esc(d.darkAt)}" /></label>
            </div>` : ''}
          ${d.mode !== 'off' ? `
            <div class="setting-row"><div><strong>Apps</strong><span>Settings, Explorer and apps that follow Windows.</span></div><label class="switch"><input type="checkbox" id="dspApps" ${d.apps ? 'checked' : ''}><span class="slider"></span></label></div>
            <div class="setting-row"><div><strong>Taskbar and Start</strong><span>The Windows system theme.</span></div><label class="switch"><input type="checkbox" id="dspSystem" ${d.system ? 'checked' : ''}><span class="slider"></span></label></div>` : ''}
          <div class="grid-3">
            <div class="stat-tile"><div class="stat-label">${MK.icon('sun')}Sunrise today</div><div class="stat-value">${p.sunrise || '--:--'}</div><div class="stat-sub">${p.dayKind === 'PolarDay' ? 'Midnight sun' : p.dayKind === 'PolarNight' ? 'Polar night' : (d.latitude != null ? 'At ' + Number(d.latitude).toFixed(2) + ', ' + Number(d.longitude).toFixed(2) : 'No location set')}</div></div>
            <div class="stat-tile"><div class="stat-label">${MK.icon('sunset')}Sunset today</div><div class="stat-value">${p.sunset || '--:--'}</div><div class="stat-sub">${esc(d.place || '')}</div></div>
            <div class="stat-tile dsp-next"><div class="stat-label">${MK.icon('clock')}Next switch</div><div class="stat-value">${p.next ? timeOf(p.next.at) : '--:--'}</div><div class="stat-sub">${esc(nextText)}</div></div>
          </div>
          <div class="row"><span class="dsp-flex"></span>
            <span class="hint" id="dspThemeDirty">${JSON.stringify(stripLast(d)) !== JSON.stringify(stripLast(theme.settings)) ? 'Unsaved changes' : ''}</span>
            <button class="btn btn-primary" type="button" data-act="save-theme">Save schedule</button>
          </div>
        </div>
      </section>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon">${MK.icon('moon')}</span>
            <div><h3>Night light</h3><p>Warmer colours in the evening. Windows has its own schedule for this.</p></div></div>
          <div class="card-actions">
            <span class="badge ${nl ? 'warn' : 'outline'}"><span class="dot"></span>${nl == null ? 'Unknown' : nl ? 'On now' : 'Off now'}</span>
            <button class="btn btn-sm" type="button" data-act="night-light">${MK.icon('external-link')}Open night light settings</button>
          </div>
        </div>
        <div class="card-body"><p class="hint">The state is read from Windows. Change the schedule and strength in Settings; the dashboard does not edit it.</p></div>
      </section>`;
    MK.hydrate(pane);
  }

  function stripLast(s) {
    const c = Object.assign({}, s);
    delete c.lastApplied;
    return c;
  }

  /* ---------- Events ---------- */

  function sendPreview() {
    clearTimeout(sendPreview.t);
    sendPreview.t = setTimeout(() => MK.send('displays.themePreview', draft), 150);
  }

  function onClick(e) {
    const svgMon = e.target.closest('.dsp-arr:not(.mini) .dsp-mon');
    if (svgMon) {
      selected = svgMon.dataset.id;
      localStorage.setItem('dsp.selected', selected);
      modeSel = { res: '', hz: '' };
      lastResult = null;
      renderMonitors();
      return;
    }
    const b = e.target.closest('[data-act]');
    if (!b) return;
    const m = current();
    switch (b.dataset.act) {
      case 'keep': MK.send('displays.confirm', { keep: true }); break;
      case 'revert': MK.send('displays.confirm', { keep: false }); break;
      case 'reload': MK.send('displays.get'); break;
      case 'identify-settings': MK.send('displays.openSettings'); break;
      case 'test-mode':
      case 'apply-mode': {
        const [w, h] = modeSel.res.split('x').map(Number);
        MK.send(b.dataset.act === 'test-mode' ? 'displays.testMode' : 'displays.setMode', { id: m.id, width: w, height: h, hz: Number(modeSel.hz) });
        break;
      }
      case 'test-scale':
      case 'apply-scale':
        MK.send('displays.setScale', { id: m.id, percent: Number($('#dspScale').value), dryRun: b.dataset.act === 'test-scale' });
        break;
      case 'topology':
        MK.send('displays.topology', { mode: b.dataset.mode, dryRun: validateOnly });
        break;
      case 'save-profile': {
        const input = $('#dspProfileName');
        const name = input.value.trim();
        if (!name) { input.classList.add('invalid'); input.focus(); return; }
        MK.send('displays.saveProfile', { name });
        input.value = '';
        break;
      }
      case 'check-profile': MK.send('displays.applyProfile', { id: b.dataset.id, dryRun: true }); break;
      case 'apply-profile': MK.send('displays.applyProfile', { id: b.dataset.id, dryRun: validateOnly }); break;
      case 'delete-profile': {
        const p = profiles.find((x) => x.id === b.dataset.id);
        if (p && confirm(`Delete the display profile "${p.name}"?`)) MK.send('displays.deleteProfile', { id: p.id });
        break;
      }
      case 'bind':
        MK.bindKey({ type: b.dataset.type, target: b.dataset.target, label: b.dataset.label, name: b.dataset.label });
        break;
      case 'theme-mode':
        draft.mode = b.dataset.mode;
        preview = null;
        renderTheme();
        sendPreview();
        break;
      case 'locate':
        b.disabled = true;
        b.innerHTML = '<span class="spinner"></span>Locating…';
        MK.send('displays.locate');
        break;
      case 'save-theme':
        MK.send('displays.setTheme', draft);
        break;
      case 'night-light': MK.send('displays.openNightLight'); break;
    }
  }

  function onChange(e) {
    const t = e.target;
    const m = current();
    if (t.id === 'dspRes') { modeSel.res = t.value; modeSel.hz = ''; renderMonitors(); }
    else if (t.id === 'dspHz') { modeSel.hz = t.value; renderMonitors(); }
    else if (t.id === 'dspHdr') MK.send('displays.setHdr', { id: m.id, on: t.checked });
    else if (t.id === 'dspValidate') validateOnly = t.checked;
    else if (t.id === 'dspOffset') { draft.offsetMinutes = Number(t.value); sendPreview(); }
    else if (t.id === 'dspApps') draft.apps = t.checked;
    else if (t.id === 'dspSystem') draft.system = t.checked;
    else if (t.id === 'dspLightAt') { draft.lightAt = t.value; sendPreview(); }
    else if (t.id === 'dspDarkAt') { draft.darkAt = t.value; sendPreview(); }
    else if (t.id === 'dspCity') {
      const c = CITIES.find((x) => x[0].toLowerCase() === t.value.trim().toLowerCase());
      draft.place = t.value.trim();
      if (c) { draft.place = c[0]; draft.latitude = c[1]; draft.longitude = c[2]; renderTheme(); }
      sendPreview();
    }
    if (t.id && t.id.startsWith('dsp') && tab === 'theme') markDirty();
  }

  function onInput(e) {
    const t = e.target;
    if (t.id === 'dspProfileName') t.classList.remove('invalid');
    if (t.id === 'dspLat' || t.id === 'dspLon') {
      const v = parseFloat(t.value.replace(',', '.'));
      const ok = Number.isFinite(v) && Math.abs(v) <= (t.id === 'dspLat' ? 90 : 180);
      t.classList.toggle('invalid', t.value.trim() !== '' && !ok);
      if (ok) {
        if (t.id === 'dspLat') draft.latitude = v; else draft.longitude = v;
        if (!CITIES.some((c) => c[0] === draft.place && c[1] === draft.latitude && c[2] === draft.longitude)) draft.place = draft.place && !CITIES.some((c) => c[0] === draft.place) ? draft.place : '';
        sendPreview();
        markDirty();
      }
    }
  }

  function markDirty() {
    const el = $('#dspThemeDirty');
    if (el && theme) el.textContent = JSON.stringify(stripLast(draft)) !== JSON.stringify(stripLast(theme.settings)) ? 'Unsaved changes' : '';
  }

  /* ---------- Host messages ---------- */

  MK.on('displays.state', (p) => {
    state = p;
    pending = p.pending && p.pending.description ? p.pending : null;
    if (!monitors().some((m) => m.id === selected)) selected = (monitors().find((m) => m.primary) || monitors()[0] || {}).id || '';
    registerActions();
    if (tab !== 'theme') render(); else renderPending();
  });
  MK.on('displays.profiles', (list) => {
    profiles = list || [];
    registerActions();
    if (tab === 'profiles') renderProfiles();
  });
  MK.on('displays.theme', (t) => {
    theme = t;
    if (!draft || JSON.stringify(stripLast(draft)) === JSON.stringify(stripLast(t.settings))) { draft = Object.assign({}, t.settings); preview = null; }
    if (tab === 'theme') renderTheme();
  });
  MK.on('displays.themePreview', (t) => {
    preview = t;
    if (tab === 'theme') renderTheme();
  });
  MK.on('displays.located', (r) => {
    if (r.ok) {
      draft.latitude = r.latitude;
      draft.longitude = r.longitude;
      draft.place = 'Windows location';
      MK.toast('Location found. Save the schedule to use it.', 'success');
      sendPreview();
    } else {
      MK.toast(r.message, 'error');
    }
    renderTheme();
  });
  MK.on('displays.pending', (p) => {
    pending = p && p.description ? p : null;
    renderPending();
  });
  MK.on('displays.result', (r) => {
    lastResult = r;
    if (tab === 'monitors') renderMonitors();
    else if (tab === 'profiles') renderProfiles();
  });

  /* ---------- Shortcut editor + command palette ---------- */

  let lastActionsKey = '';
  function registerActions() {
    const primary = monitors().find((m) => m.primary);
    const group = primary && primary.modes.find((g) => g.width === primary.width && g.height === primary.height);
    const rates = group ? group.rates : [];
    const key = JSON.stringify([rates, profiles.map((p) => [p.id, p.name])]);
    if (key === lastActionsKey) return;
    lastActionsKey = key;
    MK.unregisterActions('displays.refresh');
    MK.unregisterActions('displays.profile');
    MK.registerActions([
      { type: 'displays.refresh', target: 'cycle', label: 'Cycle refresh rate', icon: 'activity', group: 'Displays', description: 'Next refresh rate on the primary display (add @2 for display 2)' },
      ...rates.map((r) => ({ type: 'displays.refresh', target: String(r), label: `Refresh rate ${r} Hz`, icon: 'activity', group: 'Displays' })),
      { type: 'displays.refresh', target: '*', matchAnyTarget: true, hidden: true, label: 'Refresh rate', icon: 'activity', group: 'Displays' },
      ...TOPOLOGIES.map((t) => ({ type: 'displays.topology', target: t.id, label: t.label, icon: t.icon, group: 'Displays' })),
      { type: 'displays.hdr', target: 'toggle', label: 'Toggle HDR', icon: 'sun', group: 'Displays' },
      ...profiles.map((p) => ({ type: 'displays.profile', target: p.id, label: 'Display profile: ' + p.name, icon: 'layers', group: 'Displays' })),
      { type: 'displays.profile', target: '*', matchAnyTarget: true, hidden: true, label: 'Display profile', icon: 'layers', group: 'Displays' }
    ]);
    if (MK.unregisterSearch) MK.unregisterSearch('displays.*');
    MK.registerSearch?.([
      { id: 'displays.view', title: 'Displays', subtitle: 'Resolution, refresh rate, HDR, scaling', keywords: 'monitor screen resolution refresh hz hdr scaling dpi', icon: 'monitor', view: 'displays' },
      { id: 'displays.cycle', title: 'Cycle refresh rate', subtitle: 'Displays', keywords: 'hz refresh monitor', icon: 'activity', run: () => MK.send('runAction', { type: 'displays.refresh', target: 'cycle', label: 'Cycle refresh rate' }) },
      ...TOPOLOGIES.map((t) => ({ id: 'displays.topo.' + t.id, title: t.label, subtitle: 'Display mode (Win+P)', keywords: 'project duplicate extend second screen topology', icon: t.icon, run: () => MK.send('displays.topology', { mode: t.id }) })),
      ...profiles.map((p) => ({ id: 'displays.profile.' + p.id, title: 'Display profile: ' + p.name, subtitle: 'Displays', keywords: 'monitor profile', icon: 'layers', run: () => MK.send('displays.applyProfile', { id: p.id }) })),
      { id: 'displays.darkmode', title: 'Automatic dark mode', subtitle: 'Dark mode at sunset', keywords: 'sunset sunrise theme night light schedule', icon: 'moon', run: () => { MK.showView('displays'); setTab('theme'); } }
    ]);
  }

  MK.registerView({
    id: 'displays',
    title: 'Displays',
    subtitle: 'Resolution, refresh rate, HDR, scaling, profiles and automatic dark mode',
    icon: 'monitor',
    order: 52,
    mount,
    onShow() { MK.send('displays.watch', { on: true }); },
    onHide() { MK.send('displays.watch', { on: false }); }
  });
  registerActions();
})();
