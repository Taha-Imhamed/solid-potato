/* Games view: cover-art library (Steam, Epic, Xbox, manual) and Game mode, plus a tab host for the extras
   (games.deals.js: Free games, Price watch; games.tools.js: Crosshair, FPS limit, Controller).
   Host module: Modules/Games/GamesModule.cs (+ GamesModule.Extras.cs) */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = (s) => MK.escapeHtml(String(s ?? ''));

  MK.addIcons({
    'search': '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    'folder-open': '<path d="m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2"/>',
    'gamepad': '<line x1="6" x2="10" y1="12" y2="12"/><line x1="8" x2="8" y1="10" y2="14"/><line x1="15" x2="15.01" y1="13" y2="13"/><line x1="18" x2="18.01" y1="11" y2="11"/><rect width="20" height="12" x="2" y="6" rx="2"/>',
    'trophy': '<path d="M6 9H4.5a2.5 2.5 0 0 1 0-5H6"/><path d="M18 9h1.5a2.5 2.5 0 0 0 0-5H18"/><path d="M4 22h16"/><path d="M10 14.66V17c0 .55-.47.98-.97 1.21C7.85 18.75 7 20.24 7 22"/><path d="M14 14.66V17c0 .55.47.98.97 1.21C16.15 18.75 17 20.24 17 22"/><path d="M18 2H6v7a6 6 0 0 0 12 0V2Z"/>',
    'hard-drive': '<line x1="22" x2="2" y1="12" y2="12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><line x1="6" x2="6.01" y1="16" y2="16"/><line x1="10" x2="10.01" y1="16" y2="16"/>',
    'bell-off': '<path d="M8.7 3A6 6 0 0 1 18 8a21.3 21.3 0 0 0 .6 5"/><path d="M17 17H3s3-2 3-9a4.67 4.67 0 0 1 .3-1.7"/><path d="M10.3 21a1.94 1.94 0 0 0 3.4 0"/><path d="m2 2 20 20"/>',
    'gauge': '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
    'circle-x': '<circle cx="12" cy="12" r="10"/><path d="m15 9-6 6"/><path d="m9 9 6 6"/>',
    'power': '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
    'shield': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/>',
    'library': '<path d="m16 6 4 14"/><path d="M12 6v14"/><path d="M8 8v12"/><path d="M4 4v16"/>',
    'arrow-down-up': '<path d="m3 16 4 4 4-4"/><path d="M7 20V4"/><path d="m21 8-4-4-4 4"/><path d="M17 4v16"/>',
    'list-checks': '<path d="m3 17 2 2 4-4"/><path d="m3 7 2 2 4-4"/><path d="M13 6h8"/><path d="M13 12h8"/><path d="M13 18h8"/>'
  });

  const PLATFORMS = [
    { id: 'all', label: 'All games' },
    { id: 'steam', label: 'Steam' },
    { id: 'epic', label: 'Epic Games' },
    { id: 'xbox', label: 'Xbox' },
    { id: 'manual', label: 'Other' }
  ];
  const PLATFORM_SHORT = { steam: 'Steam', epic: 'Epic', xbox: 'Xbox', manual: 'PC' };

  let root = null;
  let lib = { games: [], scanned: false, scanning: true, platforms: {}, sort: 'recent' };
  let gm = null;
  let ui = { q: '', platform: 'all', sort: null, showSettings: false };
  let running = { apps: [], loading: false, q: '', picked: new Set() };

  /* ---------- tab host (extras register here) ---------- */

  const tabs = [{ id: 'library', label: 'Library', icon: 'library', order: 0 }];
  let currentTab = 'library';
  let viewVisible = false;
  try { currentTab = localStorage.getItem('mk.games.tab') || 'library'; } catch { /* storage off */ }

  /** Extras call MKGames.register({ id, label, icon, order, mount(el), onShow(), onHide() }). */
  window.MKGames = {
    register(def) {
      if (tabs.some((t) => t.id === def.id)) return;
      tabs.push(def);
      tabs.sort((a, b) => (a.order || 0) - (b.order || 0));
      if (root) renderTabs();
    },
    open(id) { setTab(id); },
    get visible() { return viewVisible && !document.hidden; },
    get currentTab() { return currentTab; }
  };

  function renderTabs() {
    const bar = root.querySelector('#gmTabs');
    const host = root.querySelector('#gmPanels');
    // A remembered extras tab whose script has not registered yet: show the library meanwhile.
    const shown = tabs.some((t) => t.id === currentTab) ? currentTab : 'library';
    bar.innerHTML = tabs.map((t) => `<button type="button" role="tab" data-tab="${esc(t.id)}" class="${t.id === shown ? 'active' : ''}" aria-selected="${t.id === shown}">${MK.icon(t.icon)}<span>${esc(t.label)}</span></button>`).join('');
    bar.querySelectorAll('[data-tab]').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    tabs.forEach((t) => {
      if (t.id === 'library' || host.querySelector(`[data-panel="${t.id}"]`)) return;
      const panel = document.createElement('div');
      panel.className = 'gm-panel hidden';
      panel.dataset.panel = t.id;
      host.appendChild(panel);
      try { t.mount(panel); } catch (e) { console.error(e); }
      MK.hydrate(panel);
    });
    host.querySelectorAll('[data-panel]').forEach((p) => p.classList.toggle('hidden', p.dataset.panel !== shown));
    if (viewVisible && shown === currentTab && tabs.length > 1) tabEvent(currentTab, 'onShow');
  }

  function setTab(id) {
    if (!tabs.some((t) => t.id === id)) return;
    if (id !== currentTab) tabEvent(currentTab, 'onHide');
    currentTab = id;
    try { localStorage.setItem('mk.games.tab', id); } catch { /* storage off */ }
    if (!root) return;
    root.querySelectorAll('#gmTabs [data-tab]').forEach((b) => {
      b.classList.toggle('active', b.dataset.tab === id);
      b.setAttribute('aria-selected', String(b.dataset.tab === id));
    });
    root.querySelectorAll('#gmPanels [data-panel]').forEach((p) => p.classList.toggle('hidden', p.dataset.panel !== id));
    if (viewVisible) tabEvent(id, 'onShow');
  }

  function tabEvent(id, name) {
    const t = tabs.find((x) => x.id === id);
    if (t && typeof t[name] === 'function') { try { t[name](); } catch (e) { console.error(e); } }
  }

  /* ---------- helpers ---------- */

  function hue(name) {
    let h = 0;
    for (const c of String(name)) h = (h * 31 + c.charCodeAt(0)) | 0;
    return Math.abs(h) % 360;
  }

  function initials(name) {
    const words = String(name).replace(/[^\p{L}\p{N} ]/gu, ' ').split(/\s+/).filter(Boolean);
    return (words.length > 1 ? words[0][0] + words[1][0] : (words[0] || '?').slice(0, 2)).toUpperCase();
  }

  function playedText(g) {
    if (!g.lastPlayed) return g.playtimeMinutes ? hours(g.playtimeMinutes) : 'Not played yet';
    const days = Math.floor((Date.now() / 1000 - g.lastPlayed) / 86400);
    const when = days <= 0 ? 'Today' : days === 1 ? 'Yesterday' : days < 30 ? `${days} days ago` : new Date(g.lastPlayed * 1000).toLocaleDateString(undefined, { month: 'short', day: 'numeric', year: 'numeric' });
    return g.playtimeMinutes ? `${when} \u00B7 ${hours(g.playtimeMinutes)}` : when;
  }

  function hours(min) {
    return min < 60 ? `${min} min played` : `${Math.round(min / 6) / 10} h played`;
  }

  function bindingBadge(type, target) {
    const list = MK.bindingsFor(type, target);
    return list.length ? `<span class="gm-keycap" title="${esc(MK.describeBinding(list[0]))}">${MK.icon('keyboard')}${esc(list[0].keyName)}</span>` : '';
  }

  function sortedGames() {
    const sort = ui.sort || lib.sort || 'recent';
    const q = ui.q.trim().toLowerCase();
    const list = lib.games.filter((g) => (ui.platform === 'all' || g.platform === ui.platform) && (!q || g.name.toLowerCase().includes(q)));
    const byName = (a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
    if (sort === 'name') list.sort(byName);
    else if (sort === 'size') list.sort((a, b) => (b.sizeBytes - a.sizeBytes) || byName(a, b));
    else list.sort((a, b) => (b.lastPlayed - a.lastPlayed) || byName(a, b));
    return list;
  }

  /* ---------- mount ---------- */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div class="tab-bar gm-tabs" id="gmTabs" role="tablist"></div>
      <div id="gmPanels">
      <div class="gm-panel" data-panel="library">
      <div id="gmRestore"></div>
      <section class="section gm-mode" id="gmMode"></section>
      <section class="section">
        <div class="section-head">
          <div>
            <h3>Library</h3>
            <p class="section-sub" id="gmSummary">Looking for games\u2026</p>
          </div>
          <div class="row">
            <button class="btn btn-ghost" id="gmRefresh" type="button">${MK.icon('refresh-cw')}Refresh library</button>
            <button class="btn btn-ghost" id="gmAdd" type="button">${MK.icon('plus')}Add game</button>
          </div>
        </div>
        <div class="gm-toolbar">
          <div class="gm-search">${MK.icon('search')}<input id="gmQuery" type="text" placeholder="Search your games" spellcheck="false" autocomplete="off" /></div>
          <div class="gm-chips" id="gmChips"></div>
          <label class="gm-sort">${MK.icon('arrow-down-up')}
            <select class="select" id="gmSort">
              <option value="recent">Recently played</option>
              <option value="name">Name</option>
              <option value="size">Size on disk</option>
            </select>
          </label>
        </div>
        <div id="gmGrid"></div>
      </section>
      </div>
      </div>
      <div class="overlay hidden" id="gmModal"></div>`;

    el.querySelector('#gmQuery').addEventListener('input', (e) => { ui.q = e.target.value; renderGrid(); });
    el.querySelector('#gmSort').addEventListener('change', (e) => {
      ui.sort = e.target.value;
      MK.send('games.setSort', { sort: ui.sort });
      renderGrid();
    });
    el.querySelector('#gmRefresh').addEventListener('click', () => MK.send('games.refresh'));
    el.querySelector('#gmAdd').addEventListener('click', openAddGame);
    el.querySelector('#gmModal').addEventListener('mousedown', (e) => { if (e.target.id === 'gmModal') closeModal(); });
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && root && !root.querySelector('#gmModal').classList.contains('hidden')) closeModal();
    });
    // Covers that fail to load turn into styled placeholders.
    el.querySelector('#gmGrid').addEventListener('error', (e) => {
      const img = e.target;
      if (img.classList && img.classList.contains('gm-ph-icon')) {
        const card = img.closest('.gm-card');
        const game = card && lib.games.find((g) => g.id === card.dataset.id);
        img.outerHTML = `<div class="gm-ph-initials">${esc(initials(game ? game.name : '?'))}</div>`;
        return;
      }
      if (!img.classList || !img.classList.contains('gm-art')) return;
      const card = img.closest('.gm-card');
      const game = card && lib.games.find((g) => g.id === card.dataset.id);
      if (game) {
        game.coverUrl = null;
        game.coverKind = game.iconUrl ? 'icon' : 'none';
        card.querySelector('.gm-cover-art').innerHTML = coverArt(game);
      }
    }, true);
    renderTabs();
    render();
  }

  function render() {
    if (!root) return;
    renderMode();
    renderLibrary();
  }

  /* ---------- Game mode ---------- */

  function renderMode() {
    const host = root.querySelector('#gmMode');
    const restore = root.querySelector('#gmRestore');
    if (!gm) { host.innerHTML = ''; return; }
    const o = gm.options || {};

    restore.innerHTML = gm.pendingRestore ? `
      <div class="notice warn gm-restore">
        ${MK.icon('triangle-alert')}
        <div><b>Game mode was still on when the app closed.</b> Its changes (power plan, notifications) are still in effect.</div>
        <div class="row">
          <button class="btn btn-primary small" type="button" data-gm="restore">${MK.icon('refresh-cw')}Restore my settings</button>
          <button class="btn btn-ghost small" type="button" data-gm="keep">Keep Game mode on</button>
        </div>
      </div>` : '';

    const details = [];
    if (gm.active) {
      const since = gm.since ? new Date(gm.since * 1000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : '';
      details.push(`On since ${since}${gm.reason === 'auto' && gm.autoGame ? ` \u00B7 started with ${esc(gm.autoGame)}` : ''}`);
      if (gm.closedApps && gm.closedApps.length) details.push('Closed ' + gm.closedApps.map(esc).join(', '));
    }
    const plan = o.powerPlan === 'none' ? 'Power plan unchanged'
      : o.powerPlan === 'auto' || !o.powerPlan ? 'Ultimate / High performance power plan'
        : ((gm.powerPlans || []).find((p) => p.guid === o.powerPlan) || {}).name || 'Custom power plan';
    const apps = (o.closeApps || []).length;

    host.innerHTML = `
      <div class="gm-mode-card ${gm.active ? 'on' : ''}">
        <div class="gm-mode-main">
          <div class="gm-mode-art">${MK.icon('zap')}</div>
          <div class="gm-mode-text">
            <div class="row"><h3>Game mode</h3><span class="badge ${gm.active ? 'ok' : ''}">${gm.busy ? 'Working\u2026' : gm.active ? 'On' : 'Off'}</span>${bindingBadge('games.gamemode', 'toggle')}</div>
            <p>${gm.active ? details.join(' \u00B7 ') : 'One switch before you play: quiet notifications, full performance, fewer background apps.'}</p>
            <div class="gm-mode-pills">
              <span class="gm-pill ${apps ? 'set' : ''}">${MK.icon('circle-x')}${apps ? `Closes ${apps} app${apps === 1 ? '' : 's'}${o.forceClose ? ' (force)' : ''}` : 'Closes no apps'}</span>
              <span class="gm-pill ${o.powerPlan !== 'none' ? 'set' : ''}">${MK.icon('gauge')}${esc(plan)}</span>
              <span class="gm-pill ${o.silenceNotifications ? 'set' : ''}">${MK.icon('bell-off')}${o.silenceNotifications ? 'Silences notifications' : 'Notifications unchanged'}</span>
              <span class="gm-pill ${o.autoOnGameStart && gm.watching ? 'set' : ''}">${MK.icon('gamepad-2')}${o.autoOnGameStart ? (gm.watching ? 'Starts with your games' : 'Auto-start inactive') : 'Auto-start off'}</span>
            </div>
          </div>
          <div class="gm-mode-side">
            <button class="gm-power ${gm.active ? 'on' : ''}" type="button" id="gmToggle" ${gm.busy ? 'disabled' : ''} title="${gm.active ? 'Turn Game mode off' : 'Turn Game mode on'}">
              ${gm.busy ? '<span class="spinner"></span>' : MK.icon('power')}<span>${gm.active ? 'Turn off' : 'Turn on'}</span>
            </button>
            <div class="row">
              <button class="btn btn-ghost small" type="button" id="gmBind">${MK.icon('keyboard')}Bind to key</button>
              <button class="btn btn-ghost small" type="button" id="gmSettingsBtn">${MK.icon('sliders')}${ui.showSettings ? 'Hide settings' : 'Settings'}</button>
            </div>
          </div>
        </div>
        ${ui.showSettings ? settingsHtml(o) : ''}
      </div>`;

    host.querySelector('#gmToggle').addEventListener('click', () => MK.send('games.gameMode', { action: gm.active ? 'off' : 'on' }));
    host.querySelector('#gmBind').addEventListener('click', () => MK.bindKey({ type: 'games.gamemode', target: 'toggle', label: 'Toggle Game mode', name: 'Game mode' }));
    host.querySelector('#gmSettingsBtn').addEventListener('click', () => {
      ui.showSettings = !ui.showSettings;
      if (ui.showSettings && !gm.powerPlans) MK.send('games.powerPlans');
      renderMode();
    });
    restore.querySelectorAll('[data-gm]').forEach((b) => b.addEventListener('click', () => MK.send('games.gameMode', { action: b.dataset.gm })));
    if (ui.showSettings) wireSettings(host);
  }

  function settingsHtml(o) {
    const plans = gm.powerPlans || [];
    const apps = o.closeApps || [];
    return `
      <div class="gm-settings">
        <div class="gm-set-block gm-set-apps">
          <div class="gm-set-head">
            <div><strong>Close these apps</strong><span>Asked to close politely first. None are chosen for you.</span></div>
            <button class="btn btn-ghost small" type="button" id="gmPickApps">${MK.icon('list-checks')}Pick from running apps</button>
          </div>
          <div class="gm-app-chips">${apps.length ? apps.map((a) => `<span class="gm-app-chip">${esc(a)}<button type="button" data-rm="${esc(a)}" title="Remove">${MK.icon('x')}</button></span>`).join('') : '<span class="dim gm-none">No apps selected.</span>'}</div>
          <label class="gm-switch-row">
            <div><strong>Force close after 5 seconds</strong><span>Ends apps that ignore the close request (unsaved work in them is lost).</span></div>
            <span class="switch"><input type="checkbox" id="gmForce" ${o.forceClose ? 'checked' : ''} /><span class="slider"></span></span>
          </label>
        </div>
        <div class="gm-set-block">
          <label class="field"><span>Power plan while Game mode is on</span>
            <select class="select" id="gmPlan">
              <option value="auto">Best available (Ultimate, else High performance)</option>
              <option value="none">Don't change the power plan</option>
              ${plans.map((p) => `<option value="${esc(p.guid)}">${esc(p.name)}${p.active ? ' (current)' : ''}</option>`).join('')}
            </select>
          </label>
          <p class="hint">Your current plan is remembered and restored when Game mode turns off.</p>
          <label class="gm-switch-row">
            <div><strong>Silence notifications</strong><span>Turns off Windows toast notifications, restored afterwards. Some Windows builds apply it only after Explorer restarts.</span></div>
            <span class="switch"><input type="checkbox" id="gmToasts" ${o.silenceNotifications ? 'checked' : ''} /><span class="slider"></span></span>
          </label>
          <label class="gm-switch-row ${gm.elevated ? '' : 'disabled'}">
            <div><strong>Turn on automatically when a game starts</strong>
              <span>${gm.elevated ? (gm.watcherError ? esc(gm.watcherError) : 'Detects library games as they launch and switches off when they exit.') : 'Needs the app to run as administrator (the installed app does).'}</span></div>
            ${gm.elevated ? '' : `<span class="badge warn">${MK.icon('shield')}Admin</span>`}
            <span class="switch"><input type="checkbox" id="gmAuto" ${o.autoOnGameStart ? 'checked' : ''} ${gm.elevated ? '' : 'disabled'} /><span class="slider"></span></span>
          </label>
        </div>
      </div>`;
  }

  function saveOptions(patch) {
    const o = Object.assign({}, gm.options, patch);
    gm.options = o;
    MK.send('games.gameModeOptions', o);
    renderMode();
  }

  function wireSettings(host) {
    const plan = host.querySelector('#gmPlan');
    plan.value = gm.options.powerPlan || 'auto';
    if (!plan.value) plan.value = 'auto';
    plan.addEventListener('change', () => saveOptions({ powerPlan: plan.value }));
    host.querySelector('#gmForce').addEventListener('change', (e) => saveOptions({ forceClose: e.target.checked }));
    host.querySelector('#gmToasts').addEventListener('change', (e) => saveOptions({ silenceNotifications: e.target.checked }));
    host.querySelector('#gmAuto').addEventListener('change', (e) => saveOptions({ autoOnGameStart: e.target.checked }));
    host.querySelector('#gmPickApps').addEventListener('click', openRunningApps);
    host.querySelectorAll('[data-rm]').forEach((b) => b.addEventListener('click', () =>
      saveOptions({ closeApps: (gm.options.closeApps || []).filter((a) => a !== b.dataset.rm) })));
  }

  /* ---------- Library ---------- */

  function renderLibrary() {
    const counts = { all: lib.games.length };
    lib.games.forEach((g) => { counts[g.platform] = (counts[g.platform] || 0) + 1; });
    root.querySelector('#gmSort').value = ui.sort || lib.sort || 'recent';
    root.querySelector('#gmRefresh').disabled = lib.scanning;
    root.querySelector('#gmRefresh').innerHTML = lib.scanning ? '<span class="spinner"></span>Scanning\u2026' : MK.icon('refresh-cw') + 'Refresh library';

    const parts = [];
    ['steam', 'epic', 'xbox', 'manual'].forEach((p) => { if (counts[p]) parts.push(`${counts[p]} ${PLATFORMS.find((x) => x.id === p).label}`); });
    root.querySelector('#gmSummary').textContent = !lib.scanned ? 'Looking for games\u2026'
      : lib.games.length ? `${lib.games.length} installed game${lib.games.length === 1 ? '' : 's'}: ${parts.join(', ')}` : 'No installed games found yet.';

    root.querySelector('#gmChips').innerHTML = PLATFORMS
      .filter((p) => p.id === 'all' || counts[p.id] || ui.platform === p.id)
      .map((p) => `<button type="button" class="gm-chip ${ui.platform === p.id ? 'active' : ''}" data-p="${p.id}">${p.id === 'all' ? MK.icon('library') : `<span class="gm-dot gm-${p.id}"></span>`}${esc(p.label)}<b>${counts[p.id] || 0}</b></button>`)
      .join('');
    root.querySelectorAll('#gmChips [data-p]').forEach((b) => b.addEventListener('click', () => { ui.platform = b.dataset.p; renderLibrary(); }));
    renderGrid();
  }

  function coverArt(g) {
    const h = hue(g.name);
    if (g.coverUrl && g.coverKind === 'portrait') {
      return `<img class="gm-art gm-art-portrait" src="${esc(g.coverUrl)}" alt="" loading="lazy" draggable="false" />`;
    }
    if (g.coverUrl && g.coverKind === 'landscape') {
      return `<div class="gm-art-blur" style="background-image:url('${esc(g.coverUrl)}')"></div>
        <img class="gm-art gm-art-landscape" src="${esc(g.coverUrl)}" alt="" loading="lazy" draggable="false" />
        <div class="gm-art-title">${esc(g.name)}</div>`;
    }
    return `<div class="gm-placeholder" style="--h:${h}">
        <div class="gm-ph-glow"></div>
        ${g.iconUrl ? `<img class="gm-ph-icon" src="${esc(g.iconUrl)}" alt="" draggable="false" />` : `<div class="gm-ph-initials">${esc(initials(g.name))}</div>`}
        <div class="gm-ph-name">${esc(g.name)}</div>
      </div>`;
  }

  function renderGrid() {
    const grid = root.querySelector('#gmGrid');
    if (!lib.scanned) {
      grid.innerHTML = `<div class="gm-grid">${Array.from({ length: 6 }, () => '<div class="gm-card gm-skeleton"><div class="gm-cover"></div><div class="gm-meta"><i></i><i></i></div></div>').join('')}</div>`;
      return;
    }
    if (!lib.games.length) {
      grid.innerHTML = emptyLibrary();
      grid.querySelector('[data-empty="add"]')?.addEventListener('click', openAddGame);
      grid.querySelector('[data-empty="refresh"]')?.addEventListener('click', () => MK.send('games.refresh'));
      return;
    }
    const games = sortedGames();
    if (!games.length) {
      grid.innerHTML = `<div class="empty-state small"><div class="empty-art">${MK.icon('search')}</div><h4>No games match</h4><p>Try another name or platform.</p></div>`;
      return;
    }
    grid.innerHTML = `<div class="gm-grid">${games.map((g) => `
      <div class="gm-card" data-id="${esc(g.id)}" title="${esc(g.name)}">
        <div class="gm-cover">
          <div class="gm-cover-art">${coverArt(g)}</div>
          <span class="gm-plat gm-${esc(g.platform)}">${esc(PLATFORM_SHORT[g.platform] || g.platform)}</span>
          ${bindingBadge(g.bind.type, g.bind.target)}
          <div class="gm-hover">
            <button class="gm-play" type="button" data-act="play" title="Play">${MK.icon('play')}</button>
            <div class="gm-hover-actions">
              <button type="button" class="gm-mini" data-act="bind" title="Bind to key">${MK.icon('keyboard')}</button>
              ${g.installDir ? `<button type="button" class="gm-mini" data-act="folder" title="Open install folder">${MK.icon('folder-open')}</button>` : ''}
              ${g.platform === 'manual' ? `<button type="button" class="gm-mini danger" data-act="remove" title="Remove from library">${MK.icon('trash')}</button>` : ''}
            </div>
          </div>
        </div>
        <div class="gm-meta">
          <strong>${esc(g.name)}</strong>
          <span>${esc(playedText(g))}${g.sizeBytes ? ` \u00B7 ${MK.formatBytes(g.sizeBytes)}` : ''}</span>
        </div>
      </div>`).join('')}</div>`;

    grid.querySelectorAll('.gm-card').forEach((card) => {
      card.addEventListener('click', (e) => {
        const act = e.target.closest('[data-act]');
        const game = lib.games.find((g) => g.id === card.dataset.id);
        if (!game) return;
        const action = act ? act.dataset.act : null;
        if (action === 'play') {
          MK.send('games.play', { id: game.id });
          card.classList.add('gm-starting');
          setTimeout(() => card.classList.remove('gm-starting'), 1500);
        } else if (action === 'bind') {
          MK.bindKey({ type: game.bind.type, target: game.bind.target, label: 'Play ' + game.name, name: game.name });
        } else if (action === 'folder') {
          MK.send('games.openFolder', { id: game.id });
        } else if (action === 'remove') {
          MK.send('games.remove', { id: game.id });
        }
      });
      card.addEventListener('dblclick', (e) => {
        if (e.target.closest('[data-act]')) return;
        MK.send('games.play', { id: card.dataset.id });
      });
    });
  }

  function emptyLibrary() {
    const status = lib.platforms || {};
    const row = (id, label) => {
      const s = status[id] || '';
      const text = s === 'ok' ? 'Installed, no games' : s === 'notInstalled' ? 'Not installed' : s.startsWith('error') ? 'Could not read' : 'Checked';
      return `<div class="gm-plat-row"><span class="gm-dot gm-${id}"></span><strong>${label}</strong><span class="dim">${esc(text)}</span></div>`;
    };
    return `
      <div class="empty-state gm-empty">
        <div class="gm-empty-art">${MK.icon('gamepad-2')}</div>
        <h4>No installed games found</h4>
        <p>Games installed with Steam, the Epic Games Launcher or the Xbox app show up here automatically with their cover art. You can also add any game by its program file.</p>
        <div class="gm-plat-list">${row('steam', 'Steam')}${row('epic', 'Epic Games')}${row('xbox', 'Xbox / Microsoft Store')}</div>
        <div class="row gm-empty-actions">
          <button class="btn btn-primary" type="button" data-empty="add">${MK.icon('plus')}Add a game</button>
          <button class="btn btn-ghost" type="button" data-empty="refresh">${MK.icon('refresh-cw')}Scan again</button>
        </div>
      </div>`;
  }

  /* ---------- Modals ---------- */

  function openModal(html) {
    const m = root.querySelector('#gmModal');
    m.innerHTML = html;
    m.classList.remove('hidden');
    MK.hydrate(m);
    return m;
  }

  function closeModal() {
    const m = root.querySelector('#gmModal');
    m.classList.add('hidden');
    m.innerHTML = '';
  }

  function openAddGame() {
    const m = openModal(`
      <div class="modal-card gm-add-modal">
        <div class="modal-head"><div><h3>Add a game</h3><p class="section-sub">For games outside Steam, Epic and Xbox.</p></div>
          <button class="icon-btn" type="button" data-x>${MK.icon('x')}</button></div>
        <div class="modal-body">
          <label class="field"><span>Program</span>
            <div class="path-row"><input class="text-input" id="gmExe" placeholder="C:\\Games\\MyGame\\game.exe" spellcheck="false" /><button class="btn btn-ghost" type="button" id="gmBrowse">${MK.icon('folder-open')}Browse\u2026</button></div></label>
          <label class="field"><span>Name</span><input class="text-input" id="gmName" maxlength="60" placeholder="Shown on the cover" /></label>
        </div>
        <div class="modal-foot"><span></span><div class="modal-foot-right">
          <button class="btn btn-ghost" type="button" data-x>Cancel</button>
          <button class="btn btn-primary" type="button" id="gmAddOk">${MK.icon('plus')}Add game</button></div></div>
      </div>`);
    m.querySelectorAll('[data-x]').forEach((b) => b.addEventListener('click', closeModal));
    m.querySelector('#gmBrowse').addEventListener('click', () => MK.send('games.browseExe'));
    m.querySelector('#gmAddOk').addEventListener('click', () => {
      const exePath = m.querySelector('#gmExe').value.trim();
      if (!exePath) { MK.toast('Choose the game\u2019s .exe first.', 'error'); return; }
      MK.send('games.addManual', { exePath, name: m.querySelector('#gmName').value.trim() });
      closeModal();
    });
  }

  function openRunningApps() {
    running.picked = new Set((gm.options.closeApps || []).map((a) => a.toLowerCase()));
    running.loading = true;
    running.q = '';
    const m = openModal(`
      <div class="modal-card gm-apps-modal">
        <div class="modal-head"><div><h3>Apps to close in Game mode</h3><p class="section-sub">Running apps on this PC. Pick the ones that slow your games down.</p></div>
          <button class="icon-btn" type="button" data-x>${MK.icon('x')}</button></div>
        <div class="gm-apps-bar"><div class="gm-search">${MK.icon('search')}<input id="gmAppsQ" placeholder="Filter apps" spellcheck="false" /></div></div>
        <div class="modal-body gm-apps-body"><div class="list" id="gmAppsList"></div></div>
        <div class="modal-foot"><span class="hint" id="gmAppsCount"></span><div class="modal-foot-right">
          <button class="btn btn-ghost" type="button" data-x>Cancel</button>
          <button class="btn btn-primary" type="button" id="gmAppsSave">${MK.icon('check')}Save</button></div></div>
      </div>`);
    m.querySelectorAll('[data-x]').forEach((b) => b.addEventListener('click', closeModal));
    m.querySelector('#gmAppsQ').addEventListener('input', (e) => { running.q = e.target.value; renderRunning(); });
    m.querySelector('#gmAppsSave').addEventListener('click', () => {
      const known = new Map(running.apps.map((a) => [a.name.toLowerCase(), a.name]));
      const list = Array.from(running.picked).map((n) => known.get(n) || (gm.options.closeApps || []).find((a) => a.toLowerCase() === n) || n);
      saveOptions({ closeApps: list });
      closeModal();
    });
    renderRunning();
    MK.send('games.runningApps');
  }

  function renderRunning() {
    const list = root.querySelector('#gmAppsList');
    if (!list) return;
    root.querySelector('#gmAppsCount').textContent = `${running.picked.size} selected`;
    if (running.loading) { list.innerHTML = '<div class="list-empty"><span class="spinner"></span></div>'; return; }
    const q = running.q.trim().toLowerCase();
    const apps = running.apps.filter((a) => !q || a.title.toLowerCase().includes(q) || a.name.toLowerCase().includes(q));
    // Keep chosen apps that are not running right now.
    const extra = Array.from(running.picked).filter((n) => !running.apps.some((a) => a.name.toLowerCase() === n));
    list.innerHTML = extra.map((n) => row({ name: n, title: n, window: false, memory: 0, iconUrl: null }, true)).join('')
      + (apps.length ? apps.map((a) => row(a, running.picked.has(a.name.toLowerCase()))).join('') : '<div class="list-empty">No apps match.</div>');
    list.querySelectorAll('[data-app]').forEach((r) => r.addEventListener('change', (e) => {
      const n = r.dataset.app;
      if (e.target.checked) running.picked.add(n); else running.picked.delete(n);
      root.querySelector('#gmAppsCount').textContent = `${running.picked.size} selected`;
    }));

    function row(a, checked) {
      return `
        <label class="list-row gm-app-row" data-app="${esc(a.name.toLowerCase())}">
          <input type="checkbox" ${checked ? 'checked' : ''} />
          <span class="list-icon">${a.iconUrl ? MK.img(a.iconUrl, 'app-window') : MK.icon('app-window')}</span>
          <span class="list-main"><strong>${esc(a.title)}</strong><span>${esc(a.name)}.exe${a.memory ? ' \u00B7 ' + MK.formatBytes(a.memory, 0) : ''}${a.memory === 0 && !a.window ? ' \u00B7 not running' : ''}</span></span>
          ${a.window ? '<span class="badge">Window</span>' : '<span class="badge">Background</span>'}
        </label>`;
    }
  }

  /* ---------- host messages ---------- */

  MK.on('games.library', (p) => {
    lib = Object.assign({ games: [], platforms: {} }, p);
    if (root) renderLibrary();
  });
  MK.on('games.scanning', (p) => {
    lib.scanning = Boolean(p.scanning);
    if (root) renderLibrary();
  });
  MK.on('games.gamemode', (p) => {
    gm = p;
    if (root) renderMode();
  });
  MK.on('games.runningApps', (p) => {
    running.apps = p.apps || [];
    running.loading = false;
    renderRunning();
  });
  MK.on('games.browsed', (p) => {
    const m = root && root.querySelector('#gmModal');
    if (!m || !m.querySelector('#gmExe')) return;
    m.querySelector('#gmExe').value = p.path;
    const name = m.querySelector('#gmName');
    if (!name.value.trim()) name.value = p.name || '';
  });
  MK.on('state', () => { if (root && lib.scanned) { renderGrid(); renderMode(); } });

  MK.registerActions([
    { type: 'games.gamemode', target: 'toggle', label: 'Toggle Game mode', icon: 'zap', group: 'Games', description: 'Turn Game mode on or off' },
    { type: 'games.gamemode', target: 'on', label: 'Game mode on', icon: 'zap', group: 'Games' },
    { type: 'games.gamemode', target: 'off', label: 'Game mode off', icon: 'power', group: 'Games' },
    { type: 'games.launch', target: '', label: 'Play game', icon: 'gamepad-2', group: 'Games', hidden: true, matchAnyTarget: true }
  ]);

  MK.registerView({
    id: 'games',
    title: 'Games',
    subtitle: 'Library, Game mode, free games, price watch and gaming tools',
    icon: 'gamepad-2',
    order: 40,
    mount,
    onShow() {
      viewVisible = true;
      MK.send('games.get');
      MK.send('games.extrasGet');
      tabEvent(currentTab, 'onShow');
    },
    onHide() {
      viewVisible = false;
      tabEvent(currentTab, 'onHide');
    }
  });
  MK.send('games.get');

  MK.registerSearch?.([
    { id: 'games.tab.library', title: 'Game library', subtitle: 'Games', icon: 'library', keywords: 'steam epic xbox installed', section: 'Games', run: () => { MK.showView('games'); setTab('library'); } },
    { id: 'games.gamemode.toggle', title: 'Toggle Game mode', subtitle: 'Games', icon: 'zap', keywords: 'performance notifications', section: 'Games', command: true,
      run: () => MK.send('games.gameMode', { action: gm && gm.active ? 'off' : 'on' }) }
  ]);
})();
