/* Pi-hole view: a native Windows DNS ad blocker in the style of Pi-hole (local mode),
   or the dashboard of a real Pi-hole through its v6 API (remote mode).
   Host module: Modules/Privacy/PiholeModule*.cs. No Pi-hole code is used; only its ideas and list formats. */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  /* ---------- Icons: Phosphor (MIT) where the bundled set has no match ---------- */
  const PH = window.MK_PHOSPHOR || {};
  const ph = (name) => (PH[name] ? { regular: PH[name][0], fill: PH[name][1] || PH[name][0] } : null);
  const extra = {"chart-bar":{"regular":"<path d=\"M224,200h-8V40a8,8,0,0,0-8-8H152a8,8,0,0,0-8,8V80H96a8,8,0,0,0-8,8v40H48a8,8,0,0,0-8,8v64H32a8,8,0,0,0,0,16H224a8,8,0,0,0,0-16ZM160,48h40V200H160ZM104,96h40V200H104ZM56,144H88v56H56Z\"/>","fill":"<path d=\"M232,208a8,8,0,0,1-8,8H32a8,8,0,0,1,0-16h8V136a8,8,0,0,1,8-8H72a8,8,0,0,1,8,8v64H96V88a8,8,0,0,1,8-8h32a8,8,0,0,1,8,8V200h16V40a8,8,0,0,1,8-8h40a8,8,0,0,1,8,8V200h8A8,8,0,0,1,232,208Z\"/>"},"puzzle-piece":{"regular":"<path d=\"M220.27,158.54a8,8,0,0,0-7.7-.46,20,20,0,1,1,0-36.16A8,8,0,0,0,224,114.69V72a16,16,0,0,0-16-16H171.78a35.36,35.36,0,0,0,.22-4,36.11,36.11,0,0,0-11.36-26.24,36,36,0,0,0-60.55,23.62,36.56,36.56,0,0,0,.14,6.62H64A16,16,0,0,0,48,72v32.22a35.36,35.36,0,0,0-4-.22,36.12,36.12,0,0,0-26.24,11.36,35.7,35.7,0,0,0-9.69,27,36.08,36.08,0,0,0,33.31,33.6,35.68,35.68,0,0,0,6.62-.14V208a16,16,0,0,0,16,16H208a16,16,0,0,0,16-16V165.31A8,8,0,0,0,220.27,158.54ZM208,208H64V165.31a8,8,0,0,0-11.43-7.23,20,20,0,1,1,0-36.16A8,8,0,0,0,64,114.69V72h46.69a8,8,0,0,0,7.23-11.43,20,20,0,1,1,36.16,0A8,8,0,0,0,161.31,72H208v32.23a35.68,35.68,0,0,0-6.62-.14A36,36,0,0,0,204,176a35.36,35.36,0,0,0,4-.22Z\"/>","fill":"<path d=\"M165.78,224H208a16,16,0,0,0,16-16V170.35A8,8,0,0,0,212.94,163a23.37,23.37,0,0,1-8.94,1.77c-13.23,0-24-11.1-24-24.73s10.77-24.73,24-24.73a23.37,23.37,0,0,1,8.94,1.77A8,8,0,0,0,224,109.65V72a16,16,0,0,0-16-16H171.78a35.36,35.36,0,0,0,.22-4,36,36,0,0,0-72,0,35.36,35.36,0,0,0,.22,4H64A16,16,0,0,0,48,72v32.22a35.36,35.36,0,0,0-4-.22,36,36,0,0,0,0,72,35.36,35.36,0,0,0,4-.22V208a16,16,0,0,0,16,16h42.22\"/>"},"percent":{"regular":"<path d=\"M205.66,61.64l-144,144a8,8,0,0,1-11.32-11.32l144-144a8,8,0,0,1,11.32,11.31ZM50.54,101.44a36,36,0,0,1,50.92-50.91h0a36,36,0,0,1-50.92,50.91ZM56,76A20,20,0,1,0,90.14,61.84h0A20,20,0,0,0,56,76ZM216,180a36,36,0,1,1-10.54-25.46h0A35.76,35.76,0,0,1,216,180Zm-16,0a20,20,0,1,0-5.86,14.14A19.87,19.87,0,0,0,200,180Z\"/>","fill":"<path d=\"M176,172a12,12,0,1,1-12-12A12,12,0,0,1,176,172ZM92,96A12,12,0,1,0,80,84,12,12,0,0,0,92,96ZM224,48V208a16,16,0,0,1-16,16H48a16,16,0,0,1-16-16V48A16,16,0,0,1,48,32H208A16,16,0,0,1,224,48ZM64,84A28,28,0,1,0,92,56,28,28,0,0,0,64,84Zm128,88a28,28,0,1,0-28,28A28,28,0,0,0,192,172ZM189.66,66.34a8,8,0,0,0-11.32,0l-112,112a8,8,0,0,0,11.32,11.32l112-112A8,8,0,0,0,189.66,66.34Z\"/>"},"list-magnifying-glass":{"regular":"<path d=\"M32,64a8,8,0,0,1,8-8H216a8,8,0,0,1,0,16H40A8,8,0,0,1,32,64Zm8,72h72a8,8,0,0,0,0-16H40a8,8,0,0,0,0,16Zm88,48H40a8,8,0,0,0,0,16h88a8,8,0,0,0,0-16Zm109.66,13.66a8,8,0,0,1-11.32,0L206,177.36A40,40,0,1,1,217.36,166l20.3,20.3A8,8,0,0,1,237.66,197.66ZM184,168a24,24,0,1,0-24-24A24,24,0,0,0,184,168Z\"/>","fill":"<path d=\"M32,64a8,8,0,0,1,8-8H216a8,8,0,0,1,0,16H40A8,8,0,0,1,32,64Zm8,72h72a8,8,0,0,0,0-16H40a8,8,0,0,0,0,16Zm88,48H40a8,8,0,0,0,0,16h88a8,8,0,0,0,0-16Zm109.66,2.34L217.36,166A40,40,0,1,0,206,177.36l20.3,20.3a8,8,0,0,0,11.32-11.32Z\"/>"}};
  const icons = Object.assign({}, extra);
  if (ph('prohibit')) icons['shield-ban'] = ph('prohibit');
  if (ph('shield-slash')) icons['ph-shield-off'] = ph('shield-slash');
  MK.addIcons(icons);

  /* ---------- State ---------- */
  let root = null;
  let st = null;            // pihole.state
  let stats = null;         // pihole.stats
  let remoteLists = null;   // pihole.remoteLists
  let tab = 'dashboard';
  let logFilter = 'all';
  let logSearch = '';
  let preview = false;
  let customOpen = false;
  let testResult = '';
  let lastSig = '';
  const $ = (s) => (root ? root.querySelector(s) : null);
  const $$ = (s) => (root ? Array.from(root.querySelectorAll(s)) : []);
  const remote = () => st && st.mode === 'remote';
  const dry = () => preview || (st && st.dryRunForced);
  const num = (n) => (Number(n) || 0).toLocaleString();

  function ago(iso) {
    if (!iso) return 'never';
    const t = new Date(iso).getTime();
    if (!t || new Date(iso).getFullYear() < 2000) return 'never';
    const s = Math.max(0, (Date.now() - t) / 1000);
    if (s < 60) return 'just now';
    if (s < 3600) return `${Math.floor(s / 60)} min ago`;
    if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
    const d = Math.floor(s / 86400);
    return d === 1 ? 'yesterday' : `${d} days ago`;
  }
  const time = (iso) => new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit' });

  /* ---------- Markup ---------- */
  function cardHead(icon, title, sub, right = '') {
    return `<div class="card-head ph-card-head"><div class="card-title"><span class="card-icon"><i data-icon="${icon}"></i></span>
      <div><h3>${title}</h3>${sub ? `<p>${sub}</p>` : ''}</div></div>${right ? `<div class="card-actions">${right}</div>` : ''}</div>`;
  }

  function markup() {
    return `
      <div id="phNotices"></div>
      <section class="ph-hero" id="phHero">
        <div class="ph-hero-main">
          <span class="ph-hero-icon" id="phHeroIcon">${MK.icon('shield-ban')}</span>
          <div class="ph-hero-text">
            <div class="ph-hero-title"><h3 id="phTitle">Pi-hole</h3><span class="badge" id="phBadge"></span></div>
            <p id="phSub">Loading…</p>
          </div>
          <div class="segmented ph-mode" id="phMode" role="tablist" aria-label="Where Pi-hole runs">
            <button type="button" data-mode="local">${MK.icon('monitor')}This PC</button>
            <button type="button" data-mode="remote">${MK.icon('server')}My Pi-hole</button>
          </div>
        </div>
        <div class="ph-hero-actions" id="phActions"></div>
      </section>
      <div id="phPlan"></div>
      <div class="tab-bar ph-tabs" id="phTabs">
        <button type="button" data-tab="dashboard">Dashboard</button>
        <button type="button" data-tab="log">Query log</button>
        <button type="button" data-tab="adlists">Adlists</button>
        <button type="button" data-tab="domains">Domains</button>
        <button type="button" data-tab="settings">Settings</button>
      </div>
      <div id="phPage"></div>`;
  }

  /* ---------- Hero ---------- */
  function renderHero() {
    if (!st) return;
    $$('#phMode button').forEach((b) => b.classList.toggle('active', b.dataset.mode === st.mode));
    const hero = $('#phHero');
    const badge = $('#phBadge');
    let level = 'off', badgeText = 'Off', title = 'Pi-hole on this PC', sub = '', icon = 'shield-ban';
    const actions = [];
    if (remote()) {
      const r = st.remote || {};
      title = r.address ? `Pi-hole at ${hostOf(r.address)}` : 'Connect to your Pi-hole';
      if (!r.address) { level = 'off'; badgeText = 'Not connected'; sub = 'Show the dashboard of a Pi-hole running on a Raspberry Pi or server (Pi-hole v6).'; }
      else if (r.error && !r.connected) { level = 'bad'; badgeText = 'Unreachable'; sub = r.error; }
      else if (r.blocking === false) { level = 'warn'; badgeText = 'Blocking off'; sub = r.timer ? `Blocking resumes in ${fmtSecs(r.timer)}` : 'Blocking is disabled on the Pi-hole'; }
      else { level = 'ok'; badgeText = 'Blocking'; sub = `Connected${r.pointed ? ' · this PC uses it for DNS' : ''}`; icon = 'shield-check'; }
      if (r.address && r.connected) actions.push(blockingControls(r.blocking !== false, r.blocking === false && r.timer));
      if (!r.address) actions.push(`<button class="btn btn-primary" type="button" data-go="settings">${MK.icon('plug')}Connect</button>`);
      else actions.push(`<button class="btn btn-quiet" type="button" data-act="openAdmin">${MK.icon('external-link')}Open Pi-hole admin</button>`);
    } else {
      const e = st.engine || {};
      sub = e.statusText || '';
      if (e.running) {
        if (e.status === 'autopaused') { level = 'warn'; badgeText = 'Auto-paused'; }
        else if (!e.blocking) { level = 'warn'; badgeText = 'Paused'; }
        else { level = 'ok'; badgeText = 'Blocking'; icon = 'shield-check'; }
        actions.push(blockingControls(e.blocking, e.pausedUntil));
        actions.push(`<button class="btn" type="button" data-act="disable">${MK.icon('power')}Turn off</button>`);
      } else {
        if (e.status === 'error') { level = 'bad'; badgeText = 'Error'; }
        else if (e.status === 'starting') { level = 'warn'; badgeText = 'Starting'; }
        else if (e.status === 'admin') { level = 'warn'; badgeText = 'Needs administrator'; }
        const canRun = st.elevated || st.testPort || dry();
        actions.push(`<button class="btn btn-primary" type="button" data-act="enable" ${e.status === 'starting' ? 'disabled' : ''} ${canRun ? '' : 'title="Needs administrator"'}>
          ${e.status === 'starting' ? '<span class="spinner ph-spin-light"></span>Starting…' : MK.icon('power') + (dry() && !st.testPort ? 'Preview turning on' : 'Turn on')}</button>`);
      }
    }
    hero.className = 'ph-hero ' + level;
    $('#phHeroIcon').innerHTML = MK.icon(icon);
    $('#phTitle').textContent = title;
    badge.className = 'badge ' + (level === 'ok' ? 'ok' : level === 'warn' ? 'warn' : level === 'bad' ? 'bad' : '');
    badge.innerHTML = `<span class="dot"></span>${esc(badgeText)}`;
    $('#phSub').textContent = sub;
    $('#phActions').innerHTML = actions.join('');
  }

  function blockingControls(on, pausedUntil) {
    if (!on) {
      const left = pausedUntil ? (typeof pausedUntil === 'number' ? ` (${fmtSecs(pausedUntil)} left)` : ` until ${time(pausedUntil)}`) : '';
      return `<button class="btn btn-primary" type="button" data-block="on">${MK.icon('play')}Resume blocking${esc(left)}</button>`;
    }
    return `<div class="ph-pause">
      <span class="ph-pause-label">${MK.icon('pause')}Pause</span>
      <div class="segmented">
        <button type="button" data-pause="10">10 s</button>
        <button type="button" data-pause="30">30 s</button>
        <button type="button" data-pause="300">5 min</button>
        <button type="button" data-pause="custom">Custom</button>
        <button type="button" data-pause="0">Off</button>
      </div>
      <span class="ph-custom ${customOpen ? '' : 'hidden'}"><input class="input ph-custom-input" id="phCustom" type="number" min="1" max="1440" value="15" aria-label="Minutes" /><span class="dim">min</span>
        <button class="btn small" type="button" data-pause="go">Pause</button></span>
    </div>`;
  }

  function fmtSecs(s) {
    s = Math.round(s);
    if (s < 60) return `${s} s`;
    if (s < 3600) return `${Math.floor(s / 60)} min`;
    return `${(s / 3600).toFixed(1)} h`;
  }

  const clientName = (c) => (c === '127.0.0.1' || c === '::1' ? 'This PC' : c === 'test' ? 'Test box' : c || '');

  function hostOf(url) { try { return new URL(url).host; } catch { return url; } }

  function renderNotices() {
    if (!st) return;
    const n = [];
    if (st.dryRunForced) n.push(`<div class="notice">${MK.icon('info')}<span><b>Preview mode is forced for this test build.</b> Changes are only listed, never applied.</span></div>`);
    if (!remote() && st.testPort) n.push(`<div class="notice">${MK.icon('info')}<span><b>Test build:</b> the DNS engine listens on port ${st.port} and never changes your network adapters.</span></div>`);
    else if (!remote() && !st.elevated) n.push(`<div class="notice warn">${MK.icon('shield-alert')}<span><b>Needs administrator.</b> Pointing Windows at the local DNS blocker changes adapter settings. The installed app runs as administrator; until then you can preview what it would do.</span></div>`);
    if (!remote() && st.dnsMode && st.dnsMode !== 'proxy' && !(st.engine || {}).running)
      n.push(`<div class="notice">${MK.icon('info')}<span>Your DNS is currently set by <b>${esc(modeLabel(st.dnsMode))}</b>. Turning Pi-hole on keeps the saved original settings and restores them when you turn it off.</span></div>`);
    $('#phNotices').innerHTML = n.join('');
  }

  const modeLabel = (m) => m === 'pihole-remote' ? 'your Pi-hole' : m.startsWith('quick:') ? 'filtering DNS (Ad block & Privacy tab)' : m;

  function renderPlan(p) {
    const host = $('#phPlan');
    if (!p) { host.innerHTML = ''; return; }
    host.innerHTML = `
      <section class="card ph-plan ${p.error ? 'bad' : ''}">
        <div class="ph-plan-head">
          <strong>${MK.icon(p.dryRun ? 'eye' : p.error ? 'circle-alert' : 'circle-check')}${p.dryRun ? 'Preview: ' : ''}${esc(p.action)}</strong>
          <span class="dim">${p.dryRun ? 'Nothing was changed. This is what would run:' : p.error ? 'Finished with an error' : 'Done'}</span>
          <button class="icon-btn ghost" type="button" data-act="closePlan" title="Dismiss">${MK.icon('x')}</button>
        </div>
        ${p.steps && p.steps.length ? `<ol class="ph-plan-steps">${p.steps.map((s) => `<li class="mono">${esc(s)}</li>`).join('')}</ol>` : ''}
        ${p.error ? `<div class="status-line bad">${MK.icon('circle-alert')}${esc(p.error)}</div>` : ''}
      </section>`;
  }

  /* ---------- Pages ---------- */
  /** What the current page shows from the state, so periodic state pushes only re-render on a real change. */
  function pageSig() {
    if (!st) return '';
    const e = st.engine || {};
    const parts = { tab, mode: st.mode, preview: dry(), remote: st.remote, lists: remoteLists };
    if (tab === 'adlists') Object.assign(parts, { a: st.adlists, g: st.gravity });
    else if (tab === 'domains') parts.r = st.rules;
    else if (tab === 'settings') Object.assign(parts, { u: e.upstream, b: e.blockMode, br: st.browser, c: e.cacheSize, h: Math.round(e.cacheHitRate || 0) });
    else Object.assign(parts, { stats: stats && stats.stats ? stats.stats.version || JSON.stringify(stats.stats).length : 0, g: st.gravity && st.gravity.domains });
    return JSON.stringify(parts);
  }

  function renderPage() {
    lastSig = pageSig();
    $$('#phTabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    const page = $('#phPage');
    if (tab === 'dashboard') page.innerHTML = dashboardHtml();
    else if (tab === 'log') page.innerHTML = logHtml();
    else if (tab === 'adlists') page.innerHTML = adlistsHtml();
    else if (tab === 'domains') page.innerHTML = domainsHtml();
    else page.innerHTML = settingsHtml();
    MK.hydrate(page);
    if (tab === 'log') { const s = $('#phLogSearch'); if (s) { s.value = logSearch; } }
  }

  function dashboardHtml() {
    const s = stats && stats.stats;
    if (stats && stats.error) return `<div class="list-empty">${esc(stats.error)}</div>`;
    const domains = stats ? stats.domains : (st && st.gravity ? st.gravity.domains : 0);
    const tiles = `
      <div class="grid-4 ph-tiles">
        ${tile('globe', 'Total queries', s ? num(s.queries) : '--', remote() ? `${num(stats.clients)} active clients` : 'today on this PC')}
        ${tile('ph-shield-off', 'Queries blocked', s ? num(s.blocked) : '--', s && s.cached != null ? `${num(s.cached)} answered from cache` : '')}
        ${tile('percent', 'Percent blocked', s ? `${(s.blockedPercent || 0).toFixed(1)}%` : '--', '', s ? Math.min(100, s.blockedPercent || 0) : null)}
        ${tile('list-magnifying-glass', 'Domains on adlists', num(domains), gravitySub())}
      </div>`;
    if (!s) return tiles + `<div class="list-empty">${remote() ? 'Connect to your Pi-hole to see its dashboard.' : 'Turn Pi-hole on to start counting queries.'}</div>`;
    return tiles + `
      <section class="card ph-chart-card">
        ${cardHead('chart-bar', 'Queries over time', remote() ? 'Last 24 hours on the Pi-hole' : 'Last 24 hours, per hour', legend())}
        <div class="card-body ph-chart-body">${chartSvg(s.hours || [])}<div class="ph-tip hidden" id="phTip"></div></div>
      </section>
      <div class="grid-3 ph-tops">
        ${topCard('ph-shield-off', 'Top blocked domains', s.topBlocked, 'allow')}
        ${topCard('circle-check', 'Top permitted domains', s.topPermitted, 'deny')}
        ${topCard('users', 'Top clients', s.topClients, null)}
      </div>`;
  }

  function gravitySub() {
    const g = remote() ? stats && stats.gravityUpdated : st && st.gravity && st.gravity.updated;
    return g ? `gravity updated ${ago(g)}` : 'gravity not built yet';
  }

  function tile(icon, label, value, sub, meter) {
    return `<div class="stat-tile ph-tile"><div class="stat-label">${MK.icon(icon)}${label}</div>
      <div class="stat-value">${value}</div>
      ${meter != null ? `<div class="meter"><span style="width:${meter}%"></span></div>` : `<div class="stat-sub">${esc(sub || '')}</div>`}</div>`;
  }

  function legend() {
    return `<div class="ph-legend"><span><i class="ph-swatch blocked"></i>Blocked</span><span><i class="ph-swatch permitted"></i>Permitted</span></div>`;
  }

  /** Stacked bars: blocked (primary) on top of permitted (neutral context). Hover shows exact values. */
  function chartSvg(hours) {
    if (!hours.length) return '<div class="list-empty">No queries yet.</div>';
    const W = 1000, H = 190, padL = 44, padB = 22, padT = 8;
    const max = Math.max(1, ...hours.map((h) => h.total));
    const nice = niceMax(max);
    const n = hours.length;
    const slot = (W - padL) / n;
    const bw = Math.max(2, slot - 2);
    const y = (v) => padT + (H - padT - padB) * (1 - v / nice);
    let bars = '';
    hours.forEach((h, i) => {
      const x = padL + i * slot + (slot - bw) / 2;
      const permitted = Math.max(0, h.total - h.blocked);
      const yP = y(permitted), yB = y(permitted + h.blocked);
      const base = y(0);
      const label = new Date(h.start).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
      if (permitted > 0) bars += `<rect class="ph-bar-permitted" x="${x}" y="${yP}" width="${bw}" height="${Math.max(0, base - yP)}" rx="${h.blocked > 0 ? 0 : Math.min(3, bw / 2)}"/>`;
      if (h.blocked > 0) bars += `<rect class="ph-bar-blocked" x="${x}" y="${yB}" width="${bw}" height="${Math.max(0, (permitted > 0 ? yP - 2 : base) - yB)}" rx="${Math.min(3, bw / 2)}"/>`;
      bars += `<rect class="ph-hit" x="${padL + i * slot}" y="0" width="${slot}" height="${H - padB}" data-i="${i}" data-label="${esc(label)}" data-total="${h.total}" data-blocked="${h.blocked}"/>`;
    });
    let grid = '';
    for (let k = 0; k <= 4; k++) {
      const v = (nice / 4) * k;
      grid += `<line class="ph-grid" x1="${padL}" x2="${W}" y1="${y(v)}" y2="${y(v)}"/><text class="ph-axis" x="${padL - 8}" y="${y(v) + 4}" text-anchor="end">${compact(v)}</text>`;
    }
    let ticks = '';
    const step = Math.max(1, Math.round(n / 8));
    for (let i = 0; i < n; i += step) {
      const t = new Date(hours[i].start);
      ticks += `<text class="ph-axis" x="${padL + i * slot + slot / 2}" y="${H - 6}" text-anchor="middle">${t.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })}</text>`;
    }
    return `<svg class="ph-chart" viewBox="0 0 ${W} ${H}" preserveAspectRatio="none" role="img" aria-label="Queries over time">${grid}${bars}${ticks}</svg>`;
  }

  function niceMax(v) {
    const p = Math.pow(10, Math.floor(Math.log10(v)));
    for (const m of [1, 2, 2.5, 5, 10]) if (m * p >= v) return m * p;
    return 10 * p;
  }
  const compact = (v) => (v >= 1000 ? `${(v / 1000).toFixed(v >= 10000 ? 0 : 1)}k` : `${Math.round(v)}`);

  function topCard(icon, title, items, action) {
    items = items || [];
    const max = Math.max(1, ...items.map((i) => i.count));
    const rows = items.length ? items.map((i) => `
      <div class="ph-top-row">
        <div class="ph-top-main"><span class="ph-top-name" title="${esc(i.name)}">${esc(action ? i.name : clientName(i.name) + (clientName(i.name) !== i.name ? ` (${i.name})` : ''))}</span>
          <span class="ph-top-bar"><span style="width:${(i.count / max) * 100}%"></span></span></div>
        <span class="ph-top-count">${num(i.count)}</span>
        ${action ? `<button class="icon-btn ghost ph-mini" type="button" data-rule="${action}" data-domain="${esc(i.name)}" title="${action === 'allow' ? 'Allow this domain' : 'Block this domain'}">${MK.icon(action === 'allow' ? 'check' : 'ban')}</button>` : ''}
      </div>`).join('') : '<div class="ph-none">Nothing yet.</div>';
    return `<section class="card">${cardHead(icon, title, '')}<div class="card-body ph-top-body">${rows}</div></section>`;
  }

  /* ----- Query log ----- */
  function logHtml() {
    const recent = (stats && stats.stats && stats.stats.recent) || [];
    const q = logSearch.trim().toLowerCase();
    const rows = recent.filter((r) => (logFilter === 'all' || (logFilter === 'blocked' ? r.result === 'blocked' : r.result !== 'blocked'))
      && (!q || r.name.includes(q) || (r.client || '').toLowerCase().includes(q)));
    return `
      <section class="card">
        ${cardHead('list-magnifying-glass', 'Query log', remote() ? 'The Pi-hole\'s latest 200 queries' : 'Latest 200 queries on this PC (kept in memory only, never saved)',
          `<div class="segmented" id="phLogFilter">${['all', 'blocked', 'permitted'].map((f) => `<button type="button" data-filter="${f}" class="${logFilter === f ? 'active' : ''}">${f[0].toUpperCase() + f.slice(1)}</button>`).join('')}</div>
           <input class="input ph-search" id="phLogSearch" type="search" placeholder="Filter domains or clients" />`)}
        <div class="table-wrap ph-table-wrap">
          <table class="table ph-table">
            <thead><tr><th>Time</th><th>Domain</th><th>Type</th><th>Status</th><th>Client</th><th class="num">Reply</th><th></th></tr></thead>
            <tbody>${rows.length ? rows.map(logRow).join('') : `<tr><td colspan="7" class="ph-empty-cell">${recent.length ? 'No queries match.' : 'No queries yet.'}</td></tr>`}</tbody>
          </table>
        </div>
      </section>`;
  }

  function logRow(r) {
    const badge = { blocked: 'bad', cached: '', allowed: 'ok', local: 'accent', failed: 'warn' }[r.result] ?? '';
    const label = { blocked: 'Blocked', cached: 'Cached', allowed: 'Forwarded', local: 'Local network', failed: 'Failed' }[r.result] || r.result;
    const why = r.rule ? { gravity: 'adlist', deny: 'deny list', allow: 'allow list', canary: 'Firefox DoH canary' }[r.rule] || r.rule.toLowerCase() : '';
    const blocked = r.result === 'blocked';
    return `<tr class="${blocked ? 'ph-row-blocked' : ''}">
      <td class="muted ph-nowrap ph-num">${time(r.time)}</td>
      <td class="ph-domain" title="${esc(r.name)}">${esc(r.name)}</td>
      <td class="muted">${esc(r.type)}</td>
      <td><span class="badge ${badge}">${esc(label)}</span>${why && why !== label.toLowerCase() ? `<span class="ph-why">${esc(why)}</span>` : ''}</td>
      <td class="muted ph-nowrap">${esc(clientName(r.client))}</td>
      <td class="num muted">${r.result === 'blocked' ? '' : r.ms >= 0.1 ? `${r.ms} ms` : '&lt;0.1 ms'}</td>
      <td class="ph-row-act">${blocked
        ? `<button class="btn small" type="button" data-rule="allow" data-domain="${esc(r.name)}">${MK.icon('check')}Allow</button>`
        : `<button class="btn small btn-danger" type="button" data-rule="deny" data-domain="${esc(r.name)}">${MK.icon('ban')}Block</button>`}</td>
    </tr>`;
  }

  /* ----- Adlists ----- */
  function adlistsHtml() {
    const lists = remote() ? (remoteLists && remoteLists.adlists) || [] : (st && st.adlists) || [];
    const running = st && st.gravity && st.gravity.running;
    return `
      <section class="card">
        ${cardHead('list-magnifying-glass', 'Adlists (gravity)', remote() ? 'Lists on your Pi-hole' : 'Blocklists in hosts, domain or Adblock format. Updated weekly.',
          `<button class="btn btn-primary" type="button" data-act="gravity" ${running ? 'disabled' : ''}>${running ? '<span class="spinner ph-spin-light"></span>Updating…' : MK.icon('download') + 'Update gravity'}</button>`)}
        <div class="card-body ph-form">
          <input class="input ph-grow" id="phListUrl" type="url" placeholder="https://example.com/blocklist.txt" aria-label="List address" />
          <input class="input ph-comment" id="phListComment" type="text" placeholder="Comment (optional)" aria-label="Comment" />
          <button class="btn" type="button" data-act="addList">${MK.icon('plus')}Add list</button>
        </div>
        <div class="table-wrap ph-table-wrap ph-flat">
          <table class="table ph-table">
            <thead><tr><th>On</th><th>Address</th><th class="num">Domains</th><th>Updated</th><th>Status</th><th></th></tr></thead>
            <tbody>${lists.length ? lists.map((l) => `
              <tr>
                <td><label class="switch"><input type="checkbox" data-list-toggle="${esc(l.id)}" data-list-type="${esc(l.listType || 'block')}" ${l.enabled ? 'checked' : ''} /><span class="slider"></span></label></td>
                <td class="ph-url"><strong title="${esc(l.url)}">${esc(l.comment || hostOf(l.url))}</strong><span class="mono" title="${esc(l.url)}">${esc(l.url)}</span></td>
                <td class="num">${l.count ? num(l.count) : '--'}</td>
                <td class="muted ph-nowrap">${l.updated ? ago(l.updated) : 'not yet'}</td>
                <td>${l.error ? `<span class="badge bad" title="${esc(l.error)}">${MK.icon('circle-alert')}${esc(l.error.slice(0, 40))}</span>` : l.updated ? '<span class="badge ok">OK</span>' : '<span class="badge">Pending</span>'}${l.listType === 'allow' ? ' <span class="badge accent">allow list</span>' : ''}</td>
                <td class="ph-row-act"><button class="icon-btn ghost danger" type="button" data-list-remove="${esc(l.id)}" data-list-type="${esc(l.listType || 'block')}" title="Remove">${MK.icon('trash')}</button></td>
              </tr>`).join('') : '<tr><td colspan="6" class="ph-empty-cell">No adlists.</td></tr>'}</tbody>
          </table>
        </div>
      </section>`;
  }

  /* ----- Domains (allow / deny) ----- */
  function domainsHtml() {
    const rules = remote() ? (remoteLists && remoteLists.rules) || [] : (st && st.rules) || [];
    return `
      <section class="card">
        ${cardHead('funnel', 'Allow and deny lists', 'Exact: only that name. Wildcard: the name and all its subdomains. Regex: a regular expression.')}
        <div class="card-body ph-form">
          <input class="input ph-grow" id="phRuleValue" type="text" placeholder="ads.example.com or ^track[0-9]+\\." aria-label="Domain or expression" />
          <select class="select ph-kind" id="phRuleKind" aria-label="Kind">
            <option value="exact">Exact</option><option value="wildcard">Wildcard</option><option value="regex">Regex</option>
          </select>
          <input class="input ph-comment" id="phRuleComment" type="text" placeholder="Comment" aria-label="Comment" />
          <button class="btn btn-danger" type="button" data-act="addDeny">${MK.icon('ban')}Add to deny list</button>
          <button class="btn" type="button" data-act="addAllow">${MK.icon('check')}Add to allow list</button>
        </div>
        ${!remote() ? `<div class="ph-test"><input class="input ph-grow" id="phTestDomain" type="text" placeholder="Test a domain, e.g. doubleclick.net" aria-label="Domain to test" />
          <button class="btn" type="button" data-act="test">${MK.icon('search')}Test</button><span class="ph-test-result" id="phTestResult">${testResult}</span></div>` : ''}
        <div class="table-wrap ph-table-wrap ph-flat">
          <table class="table ph-table">
            <thead><tr><th>List</th><th>Kind</th><th>Domain / expression</th><th>Comment</th><th>On</th><th></th></tr></thead>
            <tbody>${rules.length ? rules.map((r) => `
              <tr>
                <td><span class="badge ${r.type === 'allow' ? 'ok' : 'bad'}">${r.type === 'allow' ? 'Allow' : 'Deny'}</span></td>
                <td class="muted">${esc(r.kind)}</td>
                <td class="mono ph-domain" title="${esc(r.value)}">${esc(r.value)}</td>
                <td class="muted">${esc(r.comment || '')}</td>
                <td><label class="switch"><input type="checkbox" data-rule-toggle="${esc(r.id)}" ${r.enabled ? 'checked' : ''} /><span class="slider"></span></label></td>
                <td class="ph-row-act"><button class="icon-btn ghost danger" type="button" data-rule-remove="${esc(r.id)}" title="Remove">${MK.icon('trash')}</button></td>
              </tr>`).join('') : '<tr><td colspan="6" class="ph-empty-cell">No entries yet. Use Allow or Block in the query log, or add one above.</td></tr>'}</tbody>
          </table>
        </div>
      </section>`;
  }

  /* ----- Settings ----- */
  function settingsHtml() {
    const previewRow = `<div class="setting-row"><div><strong>Preview changes</strong><span>Show what turning on, off or the policies would change, without changing anything.</span></div>
      <label class="switch"><input type="checkbox" id="phPreview" ${dry() ? 'checked' : ''} ${st && st.dryRunForced ? 'disabled' : ''} /><span class="slider"></span></label></div>`;
    return remote() ? remoteSettingsHtml(previewRow) : localSettingsHtml(previewRow);
  }

  function localSettingsHtml(previewRow) {
    const e = st.engine || {};
    const b = st.browser || {};
    return `
      <div class="grid-2 ph-grid">
        <section class="card">
          ${cardHead('sliders', 'DNS engine', 'Where allowed queries go and how blocked ones are answered')}
          <div class="card-body">
            <div class="setting-row"><div><strong>Upstream DNS</strong><span>${esc((st.upstreams.find((u) => u.id === e.upstream) || {}).detail || '')}</span></div>
              <select class="select ph-select" id="phUpstream">${st.upstreams.map((u) => `<option value="${u.id}" ${u.id === e.upstream ? 'selected' : ''}>${esc(u.label)}</option>`).join('')}</select></div>
            <div class="setting-row"><div><strong>Blocked answer</strong><span>0.0.0.0 is fastest; NXDOMAIN says the name does not exist.</span></div>
              <select class="select ph-select" id="phBlockMode"><option value="zero" ${e.blockMode !== 'nxdomain' ? 'selected' : ''}>0.0.0.0 and ::</option><option value="nxdomain" ${e.blockMode === 'nxdomain' ? 'selected' : ''}>NXDOMAIN</option></select></div>
            <div class="setting-row"><div><strong>Statistics</strong><span>Cache: ${num(e.cacheSize)} answers, ${e.cacheHitRate || 0}% hits${e.lastSuccess ? ` · upstream answered ${ago(e.lastSuccess)}` : ''}</span></div>
              <button class="btn small" type="button" data-act="clearStats">${MK.icon('trash')}Clear</button></div>
            ${previewRow}
          </div>
        </section>
        <section class="card">
          ${cardHead('globe', 'Browsers with their own Secure DNS', 'Chrome, Edge, Brave and Firefox can use DNS-over-HTTPS and skip the system DNS, and with it this blocker.')}
          <div class="card-body">
            <p class="hint">Turn it off in each browser: Chrome and Edge, Settings > Privacy and security > Use secure DNS. Firefox, Settings > Privacy & Security > DNS over HTTPS > Off. Or set it by policy for all of them (needs administrator; the browsers then show "managed by your organization"):</p>
            <div class="ph-browsers">${(b.items || []).map((i) => `<span class="badge ${i.on ? 'ok' : ''}">${i.on ? MK.icon('check') : ''}${esc(i.name)}${i.on ? ': off by policy' : ''}</span>`).join('')}</div>
            <div class="row ph-row-gap">
              <button class="btn btn-primary" type="button" data-act="browserOn" ${b.state === 'on' ? 'disabled' : ''}>${MK.icon('lock')}${dry() ? 'Preview policies' : 'Turn off Secure DNS by policy'}</button>
              <button class="btn" type="button" data-act="browserOff" ${b.canUndo || b.state !== 'off' ? '' : 'disabled'}>${MK.icon('rotate-ccw')}Undo</button>
            </div>
          </div>
        </section>
      </div>
      ${ubo()}`;
  }

  function ubo() {
    return `
      <section class="card ph-ubo">
        ${cardHead('youtube', 'Video ads on YouTube and Twitch', 'They come from the same servers as the videos, so DNS blocking cannot remove them. Install uBlock Origin in your browser.')}
        <div class="card-body row ph-wrap">
          <button class="btn" type="button" data-url="ubo-firefox">${MK.icon('external-link')}uBlock Origin for Firefox</button>
          <button class="btn" type="button" data-url="ubol-chrome">${MK.icon('external-link')}uBlock Origin Lite for Chrome</button>
          <button class="btn" type="button" data-url="ubo-edge">${MK.icon('external-link')}Edge Add-ons</button>
          <button class="btn btn-quiet" type="button" data-url="ubo-site">ublockorigin.com</button>
        </div>
      </section>`;
  }

  function remoteSettingsHtml(previewRow) {
    const r = st.remote || {};
    return `
      <div class="grid-2 ph-grid">
        <section class="card">
          ${cardHead('server', 'Connection', 'Pi-hole v6 API. Use the web password or an app password (Settings > Web interface / API).')}
          <div class="card-body stack">
            <label class="field"><span>Address</span><input class="input" id="phAddr" type="text" placeholder="192.168.1.2 or https://pi.hole" value="${esc(r.address || '')}" /></label>
            <label class="field"><span>Password</span><input class="input" id="phPass" type="password" placeholder="${r.hasPassword ? 'Saved (encrypted with your Windows account)' : 'App password'}" autocomplete="off" /></label>
            <label class="row ph-check"><input type="checkbox" id="phTrust" ${r.pinned ? 'checked' : ''} /> <span>Trust this Pi-hole's certificate (self-signed HTTPS; it is pinned on first connect)</span></label>
            ${r.error ? `<div class="status-line bad">${MK.icon('circle-alert')}${esc(r.error)}</div>` : r.connected ? `<div class="status-line ok">${MK.icon('circle-check')}Connected</div>` : ''}
            <div class="row">
              <button class="btn btn-primary" type="button" data-act="connect">${MK.icon('plug')}${r.connected ? 'Reconnect' : 'Connect'}</button>
              ${r.address ? `<button class="btn" type="button" data-act="disconnect">Forget</button>` : ''}
              <button class="btn btn-quiet" type="button" data-url="pihole-docs">${MK.icon('external-link')}API docs</button>
            </div>
          </div>
        </section>
        <section class="card">
          ${cardHead('monitor', 'Use it on this PC', 'Point this PC\'s DNS at your Pi-hole, even if your router does not. The original settings are saved and restored exactly.')}
          <div class="card-body">
            <div class="row ph-wrap">
              <button class="btn btn-primary" type="button" data-act="point" ${r.address ? '' : 'disabled'}>${MK.icon('arrow-right')}${dry() ? 'Preview' : 'Point this PC\'s DNS at my Pi-hole'}</button>
              <button class="btn" type="button" data-act="restorePoint" ${r.pointed || dry() ? '' : 'disabled'}>${MK.icon('rotate-ccw')}Restore original DNS</button>
            </div>
            ${r.pointed ? `<div class="status-line ok">${MK.icon('circle-check')}This PC uses your Pi-hole for DNS.</div>` : ''}
            ${!st.elevated ? `<p class="hint">Changing DNS needs administrator; the installed app runs as administrator.</p>` : ''}
            ${previewRow}
          </div>
        </section>
      </div>
      ${ubo()}`;
  }

  /* ---------- Events ---------- */
  function send(type, payload = {}) { MK.send('pihole.' + type, payload); }

  function wire() {
    root.addEventListener('click', (ev) => {
      const t = ev.target.closest('button, [data-hit]');
      if (!t) return;
      if (t.dataset.mode) { send('mode', { mode: t.dataset.mode }); return; }
      if (t.dataset.tab) { tab = t.dataset.tab; renderPage(); if (tab !== 'dashboard' && remote()) send('lists'); return; }
      if (t.dataset.go) { tab = t.dataset.go; renderPage(); return; }
      if (t.dataset.filter) { logFilter = t.dataset.filter; renderPage(); return; }
      if (t.dataset.url) { send('openUrl', { id: t.dataset.url }); return; }
      if (t.dataset.block === 'on') { send('blocking', { on: true }); return; }
      if (t.dataset.pause) {
        const p = t.dataset.pause;
        if (p === 'custom') { customOpen = !customOpen; renderHero(); return; }
        if (p === 'go') { const m = Number($('#phCustom').value) || 0; if (m > 0) { customOpen = false; send('blocking', { on: false, seconds: Math.round(m * 60) }); } return; }
        send('blocking', { on: false, seconds: Number(p) });
        return;
      }
      if (t.dataset.rule) { send('ruleAdd', { type: t.dataset.rule, kind: 'exact', value: t.dataset.domain, comment: 'From the query log' }); return; }
      if (t.dataset.listRemove) { send('adlistRemove', { id: t.dataset.listRemove, listType: t.dataset.listType }); return; }
      if (t.dataset.ruleRemove) { send('ruleRemove', { id: t.dataset.ruleRemove }); return; }
      switch (t.dataset.act) {
        case 'enable': send('enable', { dryRun: dry() }); break;
        case 'disable': send('disable', { dryRun: dry() }); break;
        case 'closePlan': renderPlan(null); break;
        case 'openAdmin': send('openUrl', { id: 'remote-admin' }); break;
        case 'gravity': send('gravity'); break;
        case 'clearStats': send('clearStats'); break;
        case 'addList': send('adlistAdd', { url: $('#phListUrl').value, comment: $('#phListComment').value }); break;
        case 'addDeny':
        case 'addAllow': {
          const value = $('#phRuleValue').value.trim();
          if (!value) { MK.toast('Enter a domain or expression.', 'error'); break; }
          send('ruleAdd', { type: t.dataset.act === 'addAllow' ? 'allow' : 'deny', kind: $('#phRuleKind').value, value, comment: $('#phRuleComment').value });
          $('#phRuleValue').value = '';
          break;
        }
        case 'test': send('test', { domain: $('#phTestDomain').value }); break;
        case 'browserOn': send('browserPolicy', { on: true, dryRun: dry() }); break;
        case 'browserOff': send('browserPolicy', { on: false, dryRun: dry() }); break;
        case 'connect': send('remoteConnect', { address: $('#phAddr').value, password: $('#phPass').value, trust: $('#phTrust').checked }); break;
        case 'disconnect': send('remoteDisconnect'); break;
        case 'point': send('remotePoint', { dryRun: dry() }); break;
        case 'restorePoint': send('remoteRestore', { dryRun: dry() }); break;
      }
    });
    root.addEventListener('change', (ev) => {
      const t = ev.target;
      if (t.dataset.listToggle) send('adlistToggle', { id: t.dataset.listToggle, listType: t.dataset.listType, on: t.checked });
      else if (t.dataset.ruleToggle) send('ruleToggle', { id: t.dataset.ruleToggle, on: t.checked });
      else if (t.id === 'phUpstream') send('setUpstream', { upstream: t.value });
      else if (t.id === 'phBlockMode') send('setBlockMode', { mode: t.value });
      else if (t.id === 'phPreview') { preview = t.checked; renderHero(); renderPage(); }
    });
    root.addEventListener('input', (ev) => {
      if (ev.target.id === 'phLogSearch') {
        logSearch = ev.target.value;
        const body = root.querySelector('.ph-table tbody');
        const keep = ev.target.selectionStart;
        renderPage();
        const s = $('#phLogSearch');
        if (s) { s.focus(); s.setSelectionRange(keep, keep); }
        void body;
      }
    });
    root.addEventListener('keydown', (ev) => {
      if (ev.key !== 'Enter') return;
      if (ev.target.id === 'phTestDomain') send('test', { domain: ev.target.value });
      if (ev.target.id === 'phListUrl') send('adlistAdd', { url: ev.target.value, comment: $('#phListComment').value });
    });
    // Chart tooltip
    root.addEventListener('mousemove', (ev) => {
      const hit = ev.target.closest && ev.target.closest('.ph-hit');
      const tip = $('#phTip');
      if (!tip) return;
      if (!hit) { tip.classList.add('hidden'); return; }
      const total = Number(hit.dataset.total), blocked = Number(hit.dataset.blocked);
      tip.innerHTML = `<strong>${esc(hit.dataset.label)}</strong><span><i class="ph-swatch blocked"></i>Blocked <b>${num(blocked)}</b></span><span><i class="ph-swatch permitted"></i>Permitted <b>${num(total - blocked)}</b></span><span class="dim">Total ${num(total)}${total ? ` · ${((blocked / total) * 100).toFixed(1)}% blocked` : ''}</span>`;
      const body = tip.parentElement.getBoundingClientRect();
      let x = ev.clientX - body.left + 14;
      if (x > body.width - 190) x = ev.clientX - body.left - 190;
      tip.style.left = `${x}px`;
      tip.style.top = `${Math.max(4, ev.clientY - body.top - 40)}px`;
      tip.classList.remove('hidden');
    });
  }

  /* ---------- Host messages ---------- */
  MK.on('pihole.state', (p) => {
    if (p.error && !p.engine) { MK.toast('Pi-hole: ' + p.error, 'error'); return; }
    const modeChanged = !st || st.mode !== p.mode;
    st = p;
    if (!root) return;
    if (modeChanged) { stats = null; remoteLists = null; }
    renderNotices();
    renderHero();
    // Do not rebuild a page while the user is typing in it.
    const active = document.activeElement;
    const typing = active && root.contains(active) && (active.tagName === 'INPUT' || active.tagName === 'SELECT') && active.type !== 'checkbox';
    if (!typing && (modeChanged || tab !== 'log') && pageSig() !== lastSig) renderPage();
  });

  MK.on('pihole.stats', (p) => {
    if ((p.source === 'remote') !== remote()) return;
    stats = p;
    if (!root) return;
    const active = document.activeElement;
    const typing = active && root.contains(active) && active.tagName === 'INPUT' && active.id !== 'phLogSearch';
    if (!typing && (tab === 'dashboard' || tab === 'log')) {
      const scroller = root.querySelector('.ph-table-wrap');
      const top = scroller ? scroller.scrollTop : 0;
      renderPage();
      const s2 = root.querySelector('.ph-table-wrap');
      if (s2) s2.scrollTop = top;
    }
  });

  MK.on('pihole.remoteLists', (p) => {
    if (p.error) { MK.toast('Pi-hole: ' + p.error, 'error'); return; }
    remoteLists = p;
    if (root && (tab === 'adlists' || tab === 'domains')) renderPage();
  });

  MK.on('pihole.plan', (p) => { if (root) renderPlan(p); });

  MK.on('pihole.test', (p) => {
    testResult = p.error ? `<span class="badge warn">${esc(p.error)}</span>`
      : `<span class="badge ${p.blocked ? 'bad' : 'ok'}">${esc(p.verdict)}</span>${p.answers ? `<span class="dim mono">${esc(p.domain)} &rarr; ${esc(p.answers.join(', ') || 'no address')}</span>` : ''}`;
    const el = $('#phTestResult');
    if (el) el.innerHTML = testResult;
  });

  /* ---------- View ---------- */
  MK.registerView({
    id: 'pihole',
    title: 'Pi-hole',
    navLabel: 'Pi-hole',
    subtitle: 'Network-wide style ad and tracker blocking for this PC, or the dashboard of your own Pi-hole',
    icon: 'shield-ban',
    order: 30,
    group: 'apps',
    mount(el) {
      root = el;
      el.innerHTML = markup();
      wire();
      if (st) { renderNotices(); renderHero(); }
      renderPage();
    },
    onShow() { send('watch', { on: true }); send('get'); },
    onHide() { send('watch', { on: false }); }
  });

  MK.registerActions([
    { type: 'pihole.blocking', target: 'toggle', label: 'Toggle Pi-hole blocking', icon: 'shield-ban', group: 'Pi-hole' },
    { type: 'pihole.blocking', target: 'on', label: 'Pi-hole blocking on', icon: 'shield-check', group: 'Pi-hole' },
    { type: 'pihole.blocking', target: 'off', label: 'Pi-hole blocking off', icon: 'ph-shield-off', group: 'Pi-hole' },
    { type: 'pihole.blocking', target: 'pause5', label: 'Pause Pi-hole for 5 minutes', icon: 'pause', group: 'Pi-hole' },
    // Older action name, still accepted by the host; hidden so the editor shows one set.
    { type: 'privacy.adblock', target: 'toggle', label: 'Toggle ad blocker', icon: 'shield-ban', group: 'Pi-hole', hidden: true, matchAnyTarget: true }
  ]);
})();
