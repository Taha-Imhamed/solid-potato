/* MultiKey phone remote: button deck (pages + folders), all shortcuts, power, wake-on-LAN,
   send files and text, shared clipboard, Find my PC, now playing and volume.
   Served by Modules/Remote/RemoteServer.cs. */
(() => {
  'use strict';

  const TOKEN = document.querySelector('meta[name="mk-token"]').content;
  const $ = (id) => document.getElementById(id);

  // Icons the phone needs beyond the shared icons.js (Lucide, ISC licence).
  Object.assign(window.MK_ICONS, {
    'shuffle': '<path d="m18 14 4 4-4 4"/><path d="m18 2 4 4-4 4"/><path d="M2 18h1.973a4 4 0 0 0 3.3-1.7l5.454-8.6a4 4 0 0 1 3.3-1.7H22"/><path d="M2 6h1.972a4 4 0 0 1 3.6 2.2"/><path d="M22 18h-6.041a4 4 0 0 1-3.3-1.8l-.359-.45"/>',
    'repeat': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
    'smartphone': '<rect width="14" height="20" x="5" y="2" rx="2" ry="2"/><path d="M12 18h.01"/>',
    'power': '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
    'moon': '<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/>',
    'lock': '<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
    'lock-keyhole': '<circle cx="12" cy="16" r="1"/><rect x="3" y="10" width="18" height="12" rx="2"/><path d="M7 10V7a5 5 0 0 1 10 0v3"/>',
    'log-out': '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/>',
    'hard-drive': '<line x1="22" x2="2" y1="12" y2="12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><line x1="6" x2="6.01" y1="16" y2="16"/><line x1="10" x2="10.01" y1="16" y2="16"/>',
    'chevron-left': '<path d="m15 18-6-6 6-6"/>',
    'layout-grid': '<rect width="7" height="7" x="3" y="3" rx="1"/><rect width="7" height="7" x="14" y="3" rx="1"/><rect width="7" height="7" x="14" y="14" rx="1"/><rect width="7" height="7" x="3" y="14" rx="1"/>',
    'sunrise': '<path d="M12 2v8"/><path d="m4.93 10.93 1.41 1.41"/><path d="M2 18h2"/><path d="M20 18h2"/><path d="m19.07 10.93-1.41 1.41"/><path d="M22 22H2"/><path d="m8 6 4-4 4 4"/><path d="M16 18a4 4 0 0 0-8 0"/>',
    'timer': '<line x1="10" x2="14" y1="2" y2="2"/><line x1="12" x2="15" y1="14" y2="11"/><circle cx="12" cy="14" r="8"/>',
    'globe': '<circle cx="12" cy="12" r="10"/><path d="M12 2a14.5 14.5 0 0 0 0 20 14.5 14.5 0 0 0 0-20"/><path d="M2 12h20"/>',
    'monitor': '<rect width="20" height="14" x="2" y="3" rx="2"/><line x1="8" x2="16" y1="21" y2="21"/><line x1="12" x2="12" y1="17" y2="21"/>'
  });
  const icon = (name, cls) => window.mkIcon(name, cls);
  // Bundled (Phosphor) names live in icons.js; MK_ICONS only holds icons added at runtime.
  const hasIcon = (name) => Boolean(window.mkHasIcon ? window.mkHasIcon(name) : window.MK_ICONS[name]);

  const legacyEmoji = {
    '⚡': 'auto', '🚀': 'rocket', '🎮': 'gamepad-2', '🎧': 'headphones', '🎙': 'mic', '🎙️': 'mic',
    '📸': 'camera', '🎥': 'video', '🌐': 'globe', '💬': 'message-circle', '🧩': 'box', '🔗': 'link',
    '🛠': 'wrench', '🛠️': 'wrench', '💡': 'lightbulb', '📁': 'folder', '🎵': 'music', '⭐': 'star'
  };

  const POWER = {
    shutdown: { label: 'Shut down', verb: 'shut down', icon: 'power', danger: true },
    restart: { label: 'Restart', verb: 'restart', icon: 'refresh-cw', danger: true },
    sleep: { label: 'Sleep', verb: 'go to sleep', icon: 'moon' },
    hibernate: { label: 'Hibernate', verb: 'hibernate', icon: 'hard-drive' },
    lock: { label: 'Lock', verb: 'lock', icon: 'lock' },
    logoff: { label: 'Sign out', verb: 'sign out of Windows', icon: 'log-out', danger: true },
    cancel: { label: 'Cancel', verb: 'cancel', icon: 'ban' }
  };
  const DELAYS = [0, 30, 60, 300, 600];

  const esc = (v) => String(v ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const safeColor = (c) => (/^#[0-9a-f]{6}$/i.test(c || '') ? c : '');

  let st = { bindings: [], deck: null, power: null, wake: [], remote: false, share: { files: false, clipboard: false, find: false } };
  const view = { tab: localStorage.getItem('mk.tab') || '', folders: [] };
  let powerDelay = Number(localStorage.getItem('mk.delay') || 0);
  if (!DELAYS.includes(powerDelay)) powerDelay = 0;
  let media = null;
  let mediaAt = performance.now();
  let volume = { available: false, volume: 0, muted: false };
  let volumeDragging = false;
  let locked = false;
  let pinShown = false;

  function hydrate(root) {
    root.querySelectorAll('[data-icon]').forEach((el) => {
      el.innerHTML = icon(el.dataset.icon);
      el.removeAttribute('data-icon');
    });
  }

  function buzz(pattern) {
    try { if (navigator.vibrate) navigator.vibrate(pattern); } catch (e) { /* not supported (iOS) */ }
  }

  let toastTimer = null;
  function toast(message, kind) {
    const el = $('toast');
    el.className = 'toast ' + (kind || '');
    el.innerHTML = icon(kind === 'error' ? 'circle-alert' : 'circle-check') + `<span>${esc(message)}</span>`;
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => el.classList.add('hidden'), kind === 'error' ? 4200 : 2200);
  }

  async function api(path, body) {
    const res = await fetch(path, {
      method: body ? 'POST' : 'GET',
      headers: Object.assign({ 'X-MK-Token': TOKEN }, body ? { 'Content-Type': 'application/json' } : {}),
      body: body ? JSON.stringify(body) : undefined,
      cache: 'no-store',
      // Same-origin cookies: the PIN session when the phone comes in through the internet link.
      credentials: 'same-origin'
    });
    if (res.status === 401) {
      if (res.headers.get('X-MK-Auth') === 'pin') {
        showPin();
        throw new Error('PIN required');
      }
      lock();
      throw new Error('Not authorized');
    }
    if (res.status === 403 && !(res.headers.get('Content-Type') || '').startsWith('application/json')) {
      lock('Not available from outside', 'Access from anywhere was turned off in MultiKey Dashboard on the PC.');
      throw new Error('Turned off');
    }
    if (!res.ok) throw new Error(await errorText(res));
    return res.json();
  }

  // The PC answers errors in plain text. An HTML page comes from the tunnel relay (Dev Tunnels or
  // Cloudflare) when the PC side is offline: say that instead of showing the page's markup.
  async function errorText(res) {
    const type = res.headers.get('Content-Type') || '';
    let text = '';
    try { text = (await res.text()).trim(); } catch (e) { /* body unreadable */ }
    if (type.startsWith('application/json')) {
      try {
        const data = JSON.parse(text);
        if (data && typeof data.error === 'string' && data.error) return data.error;
      } catch (e) { /* not JSON after all */ }
    }
    if (!type.startsWith('text/plain') || text.length > 200 || /<html|<!doctype/i.test(text)) {
      return res.status >= 500
        ? `The PC can't be reached right now (HTTP ${res.status}). It may be off or asleep, or its internet link is down.`
        : 'HTTP ' + res.status;
    }
    return text || ('HTTP ' + res.status);
  }

  /** Dev Tunnels links stay the same; Cloudflare quick tunnel links change on every start. */
  const stableLink = /\.devtunnels\.ms$/i.test(location.hostname);

  function lock(title, text) {
    locked = true;
    if (title) $('blockerTitle').textContent = title;
    if (text) $('blockerText').textContent = text;
    $('blocker').classList.remove('hidden');
    if (events) events.close();
  }

  /* ---------- PIN (internet access) ---------- */

  function showPin(message) {
    if (events) events.close();
    pinShown = true;
    $('pinScreen').classList.remove('hidden');
    $('pinError').textContent = message || '';
    setLink(false);
    setTimeout(() => $('pinInput').focus(), 50);
  }

  $('pinForm').addEventListener('submit', async (e) => {
    e.preventDefault();
    const pin = $('pinInput').value.trim();
    if (!/^\d{6,12}$/.test(pin)) {
      $('pinError').textContent = 'The PIN has 6 to 12 digits.';
      return;
    }
    $('pinSubmit').disabled = true;
    $('pinError').textContent = '';
    try {
      const res = await fetch('/api/pin', {
        method: 'POST',
        headers: { 'X-MK-Token': TOKEN, 'Content-Type': 'application/json' },
        body: JSON.stringify({ pin }),
        cache: 'no-store',
        credentials: 'same-origin'
      });
      let data = {};
      try { data = await res.json(); } catch (err) { /* not JSON */ }
      if (res.ok && data.ok) {
        $('pinInput').value = '';
        $('pinScreen').classList.add('hidden');
        pinShown = false;
        buzz(12);
        load();
      } else {
        buzz([40, 60, 40]);
        $('pinInput').value = '';
        $('pinError').textContent = data.error || (res.status === 429 ? 'Too many attempts. Try again later.' : 'Wrong PIN.');
        const box = document.querySelector('.pin-box');
        box.classList.remove('shake');
        void box.offsetWidth;
        box.classList.add('shake');
      }
    } catch (err) {
      $('pinError').textContent = 'PC not reachable.';
    } finally {
      $('pinSubmit').disabled = false;
    }
  });

  $('signOutBtn').addEventListener('click', async () => {
    if (!confirm('Sign this phone out? You will need the PIN to connect from outside again.')) return;
    try { await api('/api/signout', {}); } catch (err) { /* already out */ }
    showPin();
  });

  /* ---------- tiles ---------- */

  function art(name, img, glyph) {
    let value = name || '';
    if (legacyEmoji[value]) value = legacyEmoji[value];
    if (img) return `<img src="${esc(img)}" alt="" draggable="false" data-glyph="${esc(glyph || 'zap')}" />`;
    if (value && value !== 'auto' && hasIcon(value)) return icon(value);
    return icon(glyph || 'zap');
  }

  function bindingArt(item) {
    const value = item.icon || 'auto';
    if (value.startsWith('img:')) return art('', item.customUrl, item.glyph);
    if (value !== 'auto' && (hasIcon(value) || legacyEmoji[value])) return art(value, '', item.glyph);
    return art('', item.autoUrl, item.glyph);
  }

  function wireImages(root) {
    root.querySelectorAll('.tile img').forEach((img) => img.addEventListener('error', () => {
      const span = document.createElement('span');
      span.innerHTML = icon(img.dataset.glyph || 'zap');
      img.replaceWith(span.firstChild);
    }));
  }

  async function press(tile, path, body) {
    if (tile.classList.contains('busy')) return;
    buzz(12);
    tile.classList.remove('ok', 'bad');
    tile.classList.add('busy');
    try {
      const result = await api(path, body);
      if (result.ok) {
        tile.classList.add('ok');
      } else {
        tile.classList.add('bad');
        buzz([40, 60, 40]);
        toast(result.error || 'That did not work.', 'error');
      }
    } catch (err) {
      tile.classList.add('bad');
      buzz([40, 60, 40]);
      if (!locked && !pinShown) toast('PC not reachable: ' + err.message, 'error');
    } finally {
      tile.classList.remove('busy');
      setTimeout(() => tile.classList.remove('ok', 'bad'), 900);
    }
  }

  /* ---------- tabs ---------- */

  function deckPages() {
    return st.deck && Array.isArray(st.deck.pages) ? st.deck.pages : [];
  }

  function deckHasButtons() {
    return deckPages().some((p) => p.buttons && p.buttons.length > 0);
  }

  function tabList() {
    const list = [];
    const hasDeck = deckHasButtons();
    if (hasDeck) deckPages().filter((p) => !p.folder).forEach((p) => list.push({ id: 'p:' + p.id, name: p.name, icon: 'layout-grid', kind: 'page', page: p }));
    if (!hasDeck || (st.deck && st.deck.showAll)) list.push({ id: 'all', name: 'Shortcuts', icon: 'keyboard', kind: 'all' });
    if (st.power && st.power.enabled) list.push({ id: 'power', name: 'Power', icon: 'power', kind: 'power' });
    if (st.wake && st.wake.length) list.push({ id: 'wake', name: 'Wake', icon: 'sunrise', kind: 'wake' });
    if (st.share.files) list.push({ id: 'send', name: 'Send', icon: 'upload', kind: 'send' });
    if (st.share.clipboard) list.push({ id: 'clip', name: 'Clipboard', icon: 'clipboard', kind: 'clip' });
    if (st.share.find) list.push({ id: 'find', name: 'Find PC', icon: 'locate-fixed', kind: 'find' });
    return list;
  }

  function setTab(id) {
    if (view.tab === id && view.folders.length === 0) return;
    view.tab = id;
    view.folders = [];
    localStorage.setItem('mk.tab', id);
    render();
    window.scrollTo({ top: 0 });
  }

  function renderTabs(list) {
    const nav = $('tabs');
    nav.classList.toggle('hidden', list.length < 2);
    nav.innerHTML = list.map((t) => `
      <button class="tab ${t.id === view.tab ? 'active' : ''} ${t.kind === 'power' ? 'tab-power' : ''}" type="button" data-tab="${esc(t.id)}">
        ${icon(t.icon)}<span>${esc(t.name)}</span>
      </button>`).join('');
    nav.querySelectorAll('.tab').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    const active = nav.querySelector('.tab.active');
    if (active) active.scrollIntoView({ block: 'nearest', inline: 'center' });
  }

  function currentFolder() {
    const id = view.folders[view.folders.length - 1];
    return id ? deckPages().find((p) => p.id === id && p.folder) : null;
  }

  // Text typed in the Send, Clipboard and Find tabs survives re-renders (live updates redraw the page).
  const DRAFTS = ['sendText', 'clipPaste', 'findMsg'];

  function render() {
    const drafts = {};
    DRAFTS.forEach((id) => { const el = document.getElementById(id); if (el && el.value) drafts[id] = el.value; });
    renderPage();
    Object.keys(drafts).forEach((id) => { const el = document.getElementById(id); if (el) el.value = drafts[id]; });
    if (drafts.clipPaste) { const form = document.getElementById('clipPasteForm'); if (form) form.classList.remove('hidden'); }
  }

  function renderPage() {
    const list = tabList();
    if (!list.find((t) => t.id === view.tab)) {
      view.tab = list[0].id;
      view.folders = [];
    }
    renderTabs(list);
    const tab = list.find((t) => t.id === view.tab);
    let folder = tab.kind === 'page' ? currentFolder() : null;
    if (view.folders.length && !folder) view.folders = [];
    $('crumb').classList.toggle('hidden', !folder);
    if (folder) $('crumbName').textContent = folder.name;
    if (tab.kind === 'page') renderDeckPage(folder || tab.page);
    else if (tab.kind === 'all') renderAll(st.bindings);
    else if (tab.kind === 'power') renderPower();
    else if (tab.kind === 'send') renderSend();
    else if (tab.kind === 'clip') renderClip();
    else if (tab.kind === 'find') renderFind();
    else renderWake();
  }

  $('crumbBack').addEventListener('click', () => {
    view.folders.pop();
    buzz(8);
    render();
  });

  // Swipe left/right between pages (and back out of a folder).
  let touch = null;
  $('pads').addEventListener('touchstart', (e) => {
    if (e.touches.length !== 1) { touch = null; return; }
    touch = { x: e.touches[0].clientX, y: e.touches[0].clientY, t: Date.now() };
  }, { passive: true });
  $('pads').addEventListener('touchend', (e) => {
    if (!touch || !e.changedTouches.length) return;
    const dx = e.changedTouches[0].clientX - touch.x;
    const dy = e.changedTouches[0].clientY - touch.y;
    const quick = Date.now() - touch.t < 700;
    touch = null;
    if (!quick || Math.abs(dx) < 60 || Math.abs(dx) < Math.abs(dy) * 1.4) return;
    const list = tabList();
    const i = list.findIndex((t) => t.id === view.tab);
    const next = list[i + (dx < 0 ? 1 : -1)];
    if (!next) return;
    buzz(6);
    const main = $('pads');
    main.classList.remove('slide-left', 'slide-right');
    void main.offsetWidth;
    main.classList.add(dx < 0 ? 'slide-left' : 'slide-right');
    setTab(next.id);
  }, { passive: true });

  /* ---------- deck page ---------- */

  function renderDeckPage(page) {
    const main = $('pads');
    const cols = st.deck.cols || 4;
    const rows = st.deck.rows || 5;
    const bySlot = {};
    (page.buttons || []).forEach((b) => { bySlot[b.slot] = b; });
    let cells = '';
    for (let slot = 0; slot < cols * rows; slot++) {
      const b = bySlot[slot];
      if (!b) { cells += '<div class="slot-empty" aria-hidden="true"></div>'; continue; }
      const color = safeColor(b.color);
      cells += `
        <button class="tile deck-tile kind-${esc(b.kind)} ${b.missing ? 'missing' : ''} ${color ? 'colored' : ''}" type="button" data-id="${esc(b.id)}" ${color ? `style="--c:${color}"` : ''}>
          <span class="tile-art">${art(b.icon, b.img, b.glyph)}</span>
          <span class="tile-name">${esc(b.label)}</span>
          ${b.kind === 'folder' ? `<span class="tile-badge">${icon('folder')}</span>` : ''}
          ${b.kind === 'power' && b.delay ? `<span class="tile-badge">${icon('timer')}</span>` : ''}
        </button>`;
    }
    main.innerHTML = `<div class="deck" data-cols="${cols}" style="--cols:${cols}">${cells}</div>`;
    wireImages(main);
    main.querySelectorAll('.deck-tile').forEach((tile) => tile.addEventListener('click', () => {
      const b = (page.buttons || []).find((x) => x.id === tile.dataset.id);
      if (!b) return;
      if (b.kind === 'folder') {
        if (!b.folderId || !deckPages().some((p) => p.id === b.folderId)) { toast('This folder is empty.', 'error'); return; }
        buzz(8);
        view.folders.push(b.folderId);
        render();
        return;
      }
      if (b.kind === 'power') {
        if (!st.power || !st.power.enabled) { toast('Power controls are turned off on the PC.', 'error'); return; }
        if (b.power === 'cancel') { press(tile, '/api/deck/press', { id: b.id }); return; }
        confirmPower(b.power, b.delay || 0, () => press(tile, '/api/deck/press', { id: b.id }));
        return;
      }
      press(tile, '/api/deck/press', { id: b.id });
    }));
  }

  /* ---------- all shortcuts (automatic page) ---------- */

  function renderAll(groups) {
    const main = $('pads');
    const total = (groups || []).reduce((n, g) => n + g.items.length, 0);
    if (total === 0) {
      main.innerHTML = `
        <div class="empty">
          <span class="empty-icon">${icon('keyboard')}</span>
          <h2>No shortcuts yet</h2>
          <p>Add shortcuts in MultiKey Dashboard on your PC, or build a button deck in Phone remote. They show up here as buttons.</p>
        </div>`;
      return;
    }
    main.innerHTML = groups.map((g) => `
      <section class="group">
        ${groups.length > 1 ? `<h2>${esc(g.name)}<span>${g.items.length}</span></h2>` : ''}
        <div class="grid">
          ${g.items.map((item) => `
            <button class="tile" type="button" data-id="${esc(item.id)}">
              <span class="tile-art">${bindingArt(item)}</span>
              <span class="tile-name">${esc(item.name)}</span>
            </button>`).join('')}
        </div>
      </section>`).join('');
    wireImages(main);
    main.querySelectorAll('.tile').forEach((tile) => tile.addEventListener('click', () => press(tile, '/api/run', { id: tile.dataset.id })));
  }

  /* ---------- power ---------- */

  function fmtDelay(s) {
    if (!s) return 'Now';
    if (s < 60) return s + ' s';
    return (s % 60 === 0) ? (s / 60) + ' min' : Math.floor(s / 60) + ' min ' + (s % 60) + ' s';
  }

  function fmtClock(s) {
    s = Math.max(0, Math.round(s));
    return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
  }

  let pendingBase = null;
  function pendingLeft() {
    const p = st.power && st.power.pending;
    if (!p || !p.action || !pendingBase) return 0;
    // Count down from what the PC said, on this phone's clock (the two clocks may differ).
    return Math.max(0, (pendingBase.dueIn * 1000 - (performance.now() - pendingBase.at)) / 1000);
  }

  function pendingHtml() {
    const p = st.power && st.power.pending;
    if (!p || !p.action) return '';
    const info = POWER[p.action] || { label: p.action, icon: 'timer' };
    return `
      <div class="pending">
        <span class="pending-icon">${icon(info.icon)}</span>
        <div class="pending-text"><strong>${esc(info.label)} in <span class="pending-left">${fmtClock(pendingLeft())}</span></strong><span>Requested on the PC or a phone.</span></div>
        <button class="pending-cancel" type="button">Cancel</button>
      </div>`;
  }

  function wirePending(root) {
    const cancel = root.querySelector('.pending-cancel');
    if (cancel) cancel.addEventListener('click', () => cancelPower(cancel));
  }

  async function cancelPower(button) {
    buzz(12);
    button.disabled = true;
    try {
      const result = await api('/api/power', { action: 'cancel', delay: 0 });
      if (!result.ok) toast(result.error || 'Nothing to cancel.', 'error');
      else toast('Cancelled.');
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
    } finally {
      button.disabled = false;
    }
  }

  function renderPower() {
    const main = $('pads');
    const p = st.power || {};
    const actions = ['shutdown', 'restart', 'sleep'].concat(p.hibernate ? ['hibernate'] : []).concat(['lock', 'logoff']);
    main.innerHTML = `
      <section class="power">
        <div id="pendingSlot">${pendingHtml()}</div>
        <div class="delay-row">
          <span class="delay-label">${icon('timer')}Delay</span>
          <div class="chips">${DELAYS.map((d) => `<button class="chip ${d === powerDelay ? 'active' : ''}" type="button" data-delay="${d}">${fmtDelay(d)}</button>`).join('')}</div>
        </div>
        <div class="power-grid">
          ${actions.map((a) => `
            <button class="power-btn ${POWER[a].danger ? 'danger' : ''}" type="button" data-action="${a}">
              <span class="power-icon">${icon(POWER[a].icon)}</span>
              <span>${esc(POWER[a].label)}</span>
            </button>`).join('')}
        </div>
        ${p.dryRun ? `<p class="note test">${icon('info')}<span>Test mode: power actions are only logged on the PC.</span></p>` : ''}
        <p class="note">${icon('info')}<span>With a delay, Windows shows a warning on the PC and shutdown closes open apps without asking to save. A PC that is off or asleep can't be reached from this page.</span></p>
      </section>`;
    wirePending(main);
    main.querySelectorAll('.chip').forEach((c) => c.addEventListener('click', () => {
      powerDelay = Number(c.dataset.delay);
      localStorage.setItem('mk.delay', String(powerDelay));
      main.querySelectorAll('.chip').forEach((x) => x.classList.toggle('active', x === c));
      buzz(6);
    }));
    main.querySelectorAll('.power-btn').forEach((b) => b.addEventListener('click', () => {
      const action = b.dataset.action;
      confirmPower(action, powerDelay, async () => {
        try {
          const result = await api('/api/power', { action, delay: powerDelay });
          if (result.ok) toast(powerDelay ? `${POWER[action].label} in ${fmtDelay(powerDelay)}.` : `${POWER[action].label}: sent.`);
          else toast(result.error || 'The PC refused.', 'error');
        } catch (err) {
          if (!locked && !pinShown) toast(err.message, 'error');
        }
      });
    }));
  }

  function updatePending() {
    const slot = document.getElementById('pendingSlot');
    const left = document.querySelector('.pending-left');
    if (left) left.textContent = fmtClock(pendingLeft());
    const want = Boolean(st.power && st.power.pending && st.power.pending.action);
    if (slot && Boolean(slot.innerHTML.trim()) !== want) {
      slot.innerHTML = pendingHtml();
      wirePending(slot);
    }
  }

  // Hold-to-confirm sheet.
  let sheetAction = null;
  let holdStart = 0;
  let holdFrame = 0;
  const HOLD_MS = 900;

  function confirmPower(action, delay, run) {
    const info = POWER[action] || { label: action, verb: action, icon: 'power' };
    confirmSheet(info, delay
      ? `Your PC will ${info.verb} in ${fmtDelay(delay)}. You can cancel until then.`
      : `Your PC will ${info.verb} right away.`, run);
  }

  function confirmSheet(info, text, run) {
    sheetAction = run;
    $('sheetIcon').innerHTML = icon(info.icon);
    $('sheetIcon').classList.toggle('danger', Boolean(info.danger));
    $('sheetTitle').textContent = `${info.label}?`;
    $('sheetText').textContent = text;
    $('holdLabel').textContent = `Hold to ${info.label.toLowerCase()}`;
    $('holdFill').style.width = '0%';
    $('holdBtn').classList.toggle('danger', Boolean(info.danger));
    $('sheet').classList.remove('hidden');
    buzz(8);
  }

  function closeSheet() {
    cancelAnimationFrame(holdFrame);
    holdStart = 0;
    sheetAction = null;
    $('sheet').classList.add('hidden');
  }

  function holdTick() {
    const pct = Math.min(1, (performance.now() - holdStart) / HOLD_MS);
    $('holdFill').style.width = (pct * 100) + '%';
    if (pct >= 1) {
      const run = sheetAction;
      buzz([20, 40, 60]);
      closeSheet();
      if (run) run();
      return;
    }
    holdFrame = requestAnimationFrame(holdTick);
  }

  function holdDown(e) {
    e.preventDefault();
    if (!sheetAction) return;
    holdStart = performance.now();
    buzz(10);
    cancelAnimationFrame(holdFrame);
    holdFrame = requestAnimationFrame(holdTick);
  }

  function holdUp() {
    if (!holdStart) return;
    cancelAnimationFrame(holdFrame);
    holdStart = 0;
    $('holdFill').style.width = '0%';
    if (sheetAction) $('holdLabel').textContent = 'Keep holding to confirm';
  }

  $('holdBtn').addEventListener('pointerdown', holdDown);
  ['pointerup', 'pointerleave', 'pointercancel'].forEach((t) => $('holdBtn').addEventListener(t, holdUp));
  $('holdBtn').addEventListener('contextmenu', (e) => e.preventDefault());
  $('sheetCancel').addEventListener('click', closeSheet);
  $('sheet').addEventListener('click', (e) => { if (e.target === $('sheet')) closeSheet(); });

  /* ---------- wake ---------- */

  function renderWake() {
    const main = $('pads');
    const list = st.wake || [];
    main.innerHTML = `
      <section class="wake">
        <div class="wake-list">
          ${list.map((d) => `
            <div class="wake-row">
              <span class="wake-icon">${icon('monitor')}</span>
              <div class="wake-main"><strong>${esc(d.name)}</strong><span>${esc(d.mac)}</span></div>
              <button class="wake-btn" type="button" data-id="${esc(d.id)}">${icon('sunrise')}<span>Wake</span></button>
            </div>`).join('')}
        </div>
        <p class="note">${icon('info')}<span>The PC that runs MultiKey sends the wake packet, so it must be on. This page can't wake that PC itself: a PC that is off or asleep serves nothing. To wake it, use your router's Wake-on-LAN feature or another always-on device at home.</span></p>
      </section>`;
    main.querySelectorAll('.wake-btn').forEach((b) => b.addEventListener('click', async () => {
      if (b.disabled) return;
      buzz(12);
      b.disabled = true;
      try {
        const result = await api('/api/wake', { id: b.dataset.id });
        if (result.ok) {
          b.classList.add('sent');
          toast('Wake packet sent.');
        } else {
          toast(result.error || 'Could not send.', 'error');
        }
      } catch (err) {
        if (!locked && !pinShown) toast(err.message, 'error');
      } finally {
        setTimeout(() => { b.disabled = false; b.classList.remove('sent'); }, 1500);
      }
    }));
  }

  /* ---------- helpers for send / clipboard / find ---------- */

  function fmtBytes(n) {
    if (n >= 1073741824) return (n / 1073741824).toFixed(n % 1073741824 === 0 ? 0 : 1) + ' GB';
    if (n >= 1048576) return (n / 1048576).toFixed(n >= 10485760 ? 0 : 1) + ' MB';
    if (n >= 1024) return Math.round(n / 1024) + ' KB';
    return n + ' B';
  }

  function fmtAgo(iso) {
    const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
    if (s < 60) return 'just now';
    if (s < 3600) return Math.floor(s / 60) + ' min ago';
    if (s < 86400) return Math.floor(s / 3600) + ' h ago';
    return new Date(iso).toLocaleDateString();
  }

  function fmtLeft(iso) {
    const s = (new Date(iso).getTime() - Date.now()) / 1000;
    if (s <= 0) return 'expired';
    if (s < 3600) return 'expires in ' + Math.max(1, Math.floor(s / 60)) + ' min';
    return 'expires in ' + Math.floor(s / 3600) + ' h';
  }

  const isWebLink = (t) => /^https?:\/\/\S+$/i.test(t || '') && t.length <= 2048;

  /** Copies text on the phone. navigator.clipboard needs https (the internet link); the home link uses the old way. */
  async function copyText(text) {
    try {
      if (navigator.clipboard && window.isSecureContext) {
        await navigator.clipboard.writeText(text);
        return true;
      }
    } catch (e) { /* fall back */ }
    const ta = document.createElement('textarea');
    ta.value = text;
    ta.setAttribute('readonly', '');
    ta.style.cssText = 'position:fixed;top:0;left:0;opacity:0;user-select:text;-webkit-user-select:text';
    document.body.appendChild(ta);
    ta.select();
    ta.setSelectionRange(0, text.length);
    let ok = false;
    try { ok = document.execCommand('copy'); } catch (e) { ok = false; }
    ta.remove();
    return ok;
  }

  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

  /* ---------- send (files and text, both ways) ---------- */

  let share = null;           // GET /api/share
  const uploads = [];         // this page's uploads, newest first
  let uploadSeq = 0;
  const pendingUploads = [];
  let activeUploads = 0;

  async function loadShare() {
    try {
      share = await api('/api/share');
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
      return;
    }
    if (view.tab === 'send') renderSendLists();
  }

  function renderSend() {
    const main = $('pads');
    const max = share && share.maxBytes ? fmtBytes(share.maxBytes) : '';
    main.innerHTML = `
      <section class="share">
        <div class="panel">
          <div class="panel-head">${icon('upload')}<div><h2>Send to your PC</h2><p>Files go to the MultiKey Received folder in Downloads on the PC.</p></div></div>
          <label class="drop" for="fileInput">
            <span class="drop-icon">${icon('file-plus')}</span>
            <strong>Choose files</strong>
            <span id="sendLimit">${max ? 'Up to ' + esc(max) + ' each' : 'Photos, videos, documents'}</span>
          </label>
          <input id="fileInput" type="file" multiple hidden />
          <div id="uploadList" class="up-list"></div>
          <form id="textForm" class="text-form" autocomplete="off">
            <textarea id="sendText" rows="3" maxlength="20000" placeholder="Text or a link for the PC"></textarea>
            <button class="primary-btn" id="sendTextBtn" type="submit">${icon('arrow-up-right')}<span>Send text</span></button>
          </form>
        </div>
        <div class="panel">
          <div class="panel-head">${icon('download')}<div><h2>From your PC</h2><p id="outboxSub">Files and text the PC put up for you.</p></div></div>
          <div id="outboxList" class="item-list"><div class="loading small"><span class="spinner"></span></div></div>
        </div>
      </section>`;
    $('fileInput').addEventListener('change', (e) => {
      const files = Array.from(e.target.files || []);
      e.target.value = '';
      files.forEach(queueUpload);
    });
    $('textForm').addEventListener('submit', sendText);
    renderUploads();
    if (share) renderSendLists();
    loadShare();
  }

  async function sendText(e) {
    e.preventDefault();
    const box = $('sendText');
    const text = box.value.trim();
    if (!text) { toast('Type something first.', 'error'); return; }
    $('sendTextBtn').disabled = true;
    try {
      const result = await api('/api/text', { text });
      if (result.ok) {
        box.value = '';
        buzz(12);
        toast('Sent to the PC.');
      } else {
        toast(result.error || 'The PC refused.', 'error');
      }
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
    } finally {
      const btn = $('sendTextBtn');
      if (btn) btn.disabled = false;
    }
  }

  function renderSendLists() {
    const list = $('outboxList');
    if (!list || !share) return;
    if (!share.enabled) {
      list.innerHTML = `<p class="muted-line">Sending files is turned off on the PC.</p>`;
      return;
    }
    const limit = $('sendLimit');
    if (limit && share.maxBytes) limit.textContent = 'Up to ' + fmtBytes(share.maxBytes) + ' each';
    const items = share.outbox || [];
    $('outboxSub').textContent = items.length
      ? `${items.length} waiting. They disappear after ${share.lifetimeHours || 24} hours.`
      : 'Files and text the PC put up for you.';
    if (!items.length) {
      list.innerHTML = `<p class="muted-line">Nothing yet. On the PC: Phone remote, Send &amp; share, Send to phone.</p>`;
      return;
    }
    list.innerHTML = items.map((it) => {
      if (it.kind === 'file') {
        return `
          <div class="item">
            <span class="item-icon">${icon('file')}</span>
            <div class="item-main"><strong>${esc(it.name)}</strong><span>${fmtBytes(it.size)} · ${fmtLeft(it.expires)}</span></div>
            <a class="item-btn primary" href="${esc(it.url)}" download="${esc(it.name)}">${icon('download')}<span>Save</span></a>
          </div>`;
      }
      const link = it.kind === 'link' && isWebLink(it.text);
      return `
        <div class="item">
          <span class="item-icon">${icon(link ? 'link' : 'file-text')}</span>
          <div class="item-main"><strong class="item-text">${esc(it.text)}</strong><span>${link ? 'Link' : 'Text'} · ${fmtLeft(it.expires)}</span></div>
          <div class="item-actions">
            ${link ? `<a class="item-btn" href="${esc(it.text)}" target="_blank" rel="noopener noreferrer">${icon('external-link')}<span>Open</span></a>` : ''}
            <button class="item-btn" type="button" data-copy="${esc(it.id)}">${icon('copy')}<span>Copy</span></button>
          </div>
        </div>`;
    }).join('');
    list.querySelectorAll('[data-copy]').forEach((b) => b.addEventListener('click', async () => {
      const it = items.find((x) => x.id === b.dataset.copy);
      if (!it) return;
      buzz(10);
      toast(await copyText(it.text) ? 'Copied.' : 'Could not copy. Long-press the text to copy it.', 'info');
    }));
  }

  function renderUploads() {
    const el = $('uploadList');
    if (!el) return;
    el.innerHTML = uploads.slice(0, 8).map((u) => {
      const pct = u.size ? Math.min(100, Math.round((u.sent / u.size) * 100)) : 100;
      const status = u.state === 'done' ? `Saved on the PC${u.savedAs && u.savedAs !== u.name ? ' as ' + esc(u.savedAs) : ''}`
        : u.state === 'error' ? esc(u.error || 'Failed')
          : u.state === 'canceled' ? 'Canceled'
            : u.state === 'waiting' ? 'Waiting…'
              : `${fmtBytes(u.sent)} of ${fmtBytes(u.size)} · ${pct}%`;
      return `
        <div class="up ${u.state}">
          <span class="item-icon">${icon(u.state === 'done' ? 'circle-check' : u.state === 'error' ? 'circle-alert' : 'upload')}</span>
          <div class="up-main">
            <strong>${esc(u.name)}</strong>
            <span>${status}</span>
            ${u.state === 'up' || u.state === 'waiting' ? `<div class="bar"><span style="width:${pct}%"></span></div>` : ''}
          </div>
          ${u.state === 'up' || u.state === 'waiting' ? `<button class="icon-btn small" type="button" data-cancel="${u.key}" aria-label="Cancel">${icon('x')}</button>` : ''}
        </div>`;
    }).join('');
    el.querySelectorAll('[data-cancel]').forEach((b) => b.addEventListener('click', () => {
      const u = uploads.find((x) => String(x.key) === b.dataset.cancel);
      if (!u) return;
      u.abort = true;
      if (u.xhr) u.xhr.abort();
      if (u.state === 'waiting') { u.state = 'canceled'; renderUploads(); }
    }));
  }

  function queueUpload(file) {
    const u = { key: ++uploadSeq, name: file.name || 'file', size: file.size, sent: 0, state: 'waiting', abort: false, id: null, xhr: null };
    uploads.unshift(u);
    renderUploads();
    pendingUploads.push({ file, u });
    pumpUploads();
  }

  // Two at a time: the PC allows three per phone.
  function pumpUploads() {
    while (activeUploads < 2 && pendingUploads.length) {
      const next = pendingUploads.shift();
      activeUploads++;
      uploadFile(next.file, next.u).finally(() => { activeUploads--; pumpUploads(); });
    }
  }

  /** One chunk with XHR (fetch has no upload progress). Resolves with the JSON answer. */
  function postChunk(u, offset, blob) {
    return new Promise((resolve, reject) => {
      const xhr = new XMLHttpRequest();
      u.xhr = xhr;
      xhr.open('POST', `/api/files/chunk?id=${encodeURIComponent(u.id)}&offset=${offset}`);
      xhr.setRequestHeader('X-MK-Token', TOKEN);
      xhr.setRequestHeader('Content-Type', 'application/octet-stream');
      xhr.timeout = 150000;
      xhr.upload.onprogress = (e) => {
        if (!e.lengthComputable) return;
        u.sent = offset + e.loaded;
        renderUploadProgress(u);
      };
      xhr.onload = () => {
        u.xhr = null;
        let data = {};
        try { data = JSON.parse(xhr.responseText); } catch (e) { /* not JSON */ }
        if (xhr.status === 200) resolve(data);
        else if (xhr.status === 409 && typeof data.received === 'number') resolve({ resync: data.received });
        else if (xhr.status === 401 && xhr.getResponseHeader('X-MK-Auth') === 'pin') { showPin(); reject(Object.assign(new Error('PIN required'), { fatal: true })); }
        else reject(Object.assign(new Error(data.error || (xhr.status >= 500 && xhr.status !== 507 ? `The PC can't be reached right now (HTTP ${xhr.status}).` : 'HTTP ' + xhr.status)), { fatal: xhr.status > 0 && xhr.status < 500 || xhr.status === 507 }));
      };
      xhr.onerror = () => { u.xhr = null; reject(new Error('Connection lost.')); };
      xhr.ontimeout = () => { u.xhr = null; reject(new Error('The PC took too long to answer.')); };
      xhr.onabort = () => { u.xhr = null; reject(Object.assign(new Error('Canceled'), { fatal: true, canceled: true })); };
      xhr.send(blob);
    });
  }

  let progressFrame = 0;
  function renderUploadProgress() {
    if (progressFrame) return;
    progressFrame = requestAnimationFrame(() => { progressFrame = 0; renderUploads(); });
  }

  async function uploadFile(file, u) {
    if (u.abort) { u.state = 'canceled'; renderUploads(); return; }
    u.state = 'up';
    renderUploads();
    try {
      const start = await api('/api/files/start', { name: u.name, size: file.size });
      if (!start.ok) throw new Error(start.error || 'The PC refused the file.');
      u.id = start.id;
      if (start.done) {
        u.state = 'done';
        u.savedAs = start.name;
      } else {
        const chunk = start.chunk || 4194304;
        let offset = 0;
        while (offset < file.size) {
          if (u.abort) throw Object.assign(new Error('Canceled'), { canceled: true });
          const blob = file.slice(offset, Math.min(file.size, offset + chunk));
          let result = null;
          for (let attempt = 0; ; attempt++) {
            try {
              result = await postChunk(u, offset, blob);
              break;
            } catch (err) {
              if (err.fatal || u.abort || attempt >= 4) throw err;
              await sleep(1500 * (attempt + 1));
            }
          }
          if (typeof result.resync === 'number') { offset = result.resync; continue; }
          offset = result.received;
          u.sent = offset;
          renderUploads();
          if (result.done) {
            u.state = 'done';
            u.savedAs = result.name;
            break;
          }
        }
      }
      buzz(12);
    } catch (err) {
      if (u.id) api('/api/files/cancel', { id: u.id }).catch(() => {});
      u.state = err.canceled || u.abort ? 'canceled' : 'error';
      u.error = err.message;
      if (u.state === 'error' && !locked && !pinShown) buzz([40, 60, 40]);
    }
    renderUploads();
  }

  /* ---------- shared clipboard ---------- */

  let clip = null;

  async function loadClip() {
    try {
      clip = await api('/api/clipboard');
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
      return;
    }
    if (view.tab === 'clip') renderClipList();
  }

  function renderClip() {
    const main = $('pads');
    main.innerHTML = `
      <section class="share">
        <div class="panel">
          <div class="panel-head">${icon('clipboard')}<div><h2>Shared clipboard</h2><p>Tap an item to copy it on this phone. Only text and links are shared, never images or files.</p></div></div>
          <button class="primary-btn wide" id="clipSend" type="button">${icon('arrow-up-right')}<span>Send my clipboard to PC</span></button>
          <form id="clipPasteForm" class="text-form hidden" autocomplete="off">
            <p class="hint-line">This browser doesn't let the page read your clipboard here. Long-press the box, choose Paste, then Send.</p>
            <textarea id="clipPaste" rows="3" maxlength="20000" placeholder="Paste here"></textarea>
            <button class="primary-btn" type="submit">${icon('arrow-up-right')}<span>Send to PC</span></button>
          </form>
          <div id="clipList" class="item-list"><div class="loading small"><span class="spinner"></span></div></div>
        </div>
      </section>`;
    $('clipSend').addEventListener('click', sendClipboard);
    $('clipPasteForm').addEventListener('submit', (e) => {
      e.preventDefault();
      const text = $('clipPaste').value;
      if (!text) { toast('Paste something first.', 'error'); return; }
      postClipboard(text).then((ok) => { if (ok) { $('clipPaste').value = ''; $('clipPasteForm').classList.add('hidden'); } });
    });
    if (clip) renderClipList();
    loadClip();
  }

  async function sendClipboard() {
    let text = null;
    try {
      if (navigator.clipboard && navigator.clipboard.readText && window.isSecureContext) text = await navigator.clipboard.readText();
    } catch (e) { text = null; }
    if (text === null) {
      $('clipPasteForm').classList.remove('hidden');
      setTimeout(() => $('clipPaste').focus(), 50);
      return;
    }
    if (!text) { toast('Your clipboard is empty or not text.', 'error'); return; }
    postClipboard(text);
  }

  async function postClipboard(text) {
    try {
      const result = await api('/api/clipboard', { text });
      if (result.ok) { buzz(12); toast('Now on the PC clipboard.'); return true; }
      toast(result.error || 'The PC refused.', 'error');
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
    }
    return false;
  }

  function renderClipList() {
    const list = $('clipList');
    if (!list || !clip) return;
    const send = $('clipSend');
    if (!clip.enabled || !clip.available) {
      if (send) send.disabled = true;
      list.innerHTML = clip.enabled
        ? `<div class="notice">${icon('info')}<div><strong>Turn on the Clipboard tab</strong><span>On the PC, turn on the Clipboard tab (Settings, Performance) to share clipboard text with this phone.</span></div></div>`
        : `<p class="muted-line">Clipboard sharing is turned off on the PC.</p>`;
      return;
    }
    if (send) send.disabled = false;
    const items = clip.items || [];
    if (!items.length) {
      list.innerHTML = `<p class="muted-line">Nothing copied on the PC yet.</p>`;
      return;
    }
    list.innerHTML = items.map((it) => `
      <button class="item clip-item" type="button" data-id="${esc(it.id)}">
        <span class="item-icon">${icon(it.kind === 'link' ? 'link' : it.fromPhone ? 'smartphone' : 'file-text')}</span>
        <div class="item-main"><strong class="item-text">${esc(it.text)}</strong><span>${fmtAgo(it.time)}${it.fromPhone ? ' · from a phone' : ''}${it.truncated ? ' · shortened' : ''}</span></div>
        <span class="item-copy">${icon('copy')}</span>
      </button>`).join('');
    list.querySelectorAll('.clip-item').forEach((b) => b.addEventListener('click', async () => {
      const it = items.find((x) => x.id === b.dataset.id);
      if (!it) return;
      buzz(10);
      const ok = await copyText(it.text);
      b.classList.add(ok ? 'ok' : 'bad');
      setTimeout(() => b.classList.remove('ok', 'bad'), 900);
      toast(ok ? 'Copied.' : 'Could not copy. Long-press the text to copy it.', ok ? 'info' : 'error');
    }));
  }

  /* ---------- Find my PC ---------- */

  let find = null;
  let findAt = 0;
  let findTimer = null;

  async function loadFind() {
    try {
      find = await api('/api/find');
      findAt = performance.now();
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
      return;
    }
    if (view.tab === 'find') renderFindStatus();
  }

  function fmtUptime(s) {
    s = Math.max(0, Math.floor(s));
    const d = Math.floor(s / 86400);
    const h = Math.floor((s % 86400) / 3600);
    const m = Math.floor((s % 3600) / 60);
    if (d) return `${d} d ${h} h`;
    if (h) return `${h} h ${m} min`;
    return `${m} min`;
  }

  function renderFind() {
    const main = $('pads');
    main.innerHTML = `
      <section class="share">
        <div class="panel" id="findStatus"><div class="loading small"><span class="spinner"></span></div></div>
        <div class="find-grid">
          <button class="power-btn" type="button" id="findRing"><span class="power-icon">${icon('bell-ring')}</span><span>Ring</span></button>
          <button class="power-btn" type="button" id="findLock"><span class="power-icon">${icon('lock')}</span><span>Lock PC</span></button>
        </div>
        <div class="panel">
          <div class="panel-head">${icon('message-square')}<div><h2>Show message on screen</h2><p>Covers the PC screen until someone taps Dismiss there.</p></div></div>
          <form id="findMsgForm" class="text-form" autocomplete="off">
            <textarea id="findMsg" rows="2" maxlength="300" placeholder="This PC belongs to… call me at…"></textarea>
            <button class="primary-btn" type="submit">${icon('monitor')}<span>Show on PC</span></button>
          </form>
        </div>
        <p class="note" id="findNote">${icon('info')}<span>Ring plays a loud sound for 10 seconds, even when the PC is muted, then puts the volume back.</span></p>
      </section>`;
    $('findRing').addEventListener('click', () => {
      const ringing = find && find.ringing;
      findAction(ringing ? 'stop' : 'ring', '', $('findRing'));
    });
    $('findLock').addEventListener('click', () => confirmSheet({ label: 'Lock PC', icon: 'lock' }, 'The PC goes to the Windows lock screen. Unlocking needs the Windows password or PIN.', () => findAction('lock', '', $('findLock'))));
    $('findMsgForm').addEventListener('submit', (e) => {
      e.preventDefault();
      const text = $('findMsg').value.trim();
      if (!text) { toast('Type a message first.', 'error'); return; }
      findAction('message', text, null).then((ok) => { if (ok) $('findMsg').value = ''; });
    });
    if (find) renderFindStatus();
    loadFind();
    clearInterval(findTimer);
    findTimer = setInterval(() => { if (view.tab === 'find' && document.visibilityState === 'visible') loadFind(); else clearInterval(findTimer); }, 30000);
  }

  async function findAction(action, text, button) {
    if (button) { button.disabled = true; buzz(12); }
    try {
      const result = await api('/api/find', { action, text });
      if (!result.ok) { toast(result.error || 'The PC refused.', 'error'); return false; }
      toast(action === 'ring' ? 'Ringing for 10 seconds.' : action === 'stop' ? 'Stopped.' : action === 'lock' ? 'PC locked.' : action === 'message' ? 'Shown on the PC screen.' : 'Done.');
      loadFind();
      return true;
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
      return false;
    } finally {
      if (button) button.disabled = false;
    }
  }

  function tickFind() {
    const el = document.getElementById('findUptime');
    if (el && find && find.uptimeSeconds != null) el.textContent = fmtUptime(find.uptimeSeconds + (performance.now() - findAt) / 1000);
  }

  function renderFindStatus() {
    const el = $('findStatus');
    if (!el || !find) return;
    if (!find.enabled) {
      el.innerHTML = `<p class="muted-line">Find my PC is turned off on the PC.</p>`;
      ['findRing', 'findLock'].forEach((id) => { const b = $(id); if (b) b.disabled = true; });
      return;
    }
    const b = find.battery;
    const battery = b ? `${b.percent != null ? b.percent + '%' : 'Unknown'}${b.charging ? ', charging' : ''}` : 'No battery';
    const lockText = find.locked === true ? 'Locked' : find.locked === false ? 'Unlocked' : 'Unknown';
    el.innerHTML = `
      <div class="find-head">
        <span class="find-dot"></span>
        <div><h2>${esc(find.computer || 'Your PC')} is online</h2><p>${find.message ? 'A message is on the PC screen.' : 'Answering right now.'}</p></div>
      </div>
      <div class="facts">
        <div class="fact">${icon('clock')}<span>Up for</span><strong id="findUptime">${fmtUptime(find.uptimeSeconds + (performance.now() - findAt) / 1000)}</strong></div>
        <div class="fact">${icon(b ? (b.charging ? 'battery-charging' : 'battery-medium') : 'plug')}<span>Battery</span><strong>${esc(battery)}</strong></div>
        <div class="fact">${icon(find.locked ? 'lock' : 'lock-open')}<span>Screen</span><strong>${lockText}</strong></div>
        <div class="fact">${icon('user')}<span>Signed in</span><strong>${esc(find.user || 'Unknown')}</strong></div>
        <div class="fact">${icon('wifi')}<span>Network</span><strong>${esc(find.network || 'Unknown')}</strong></div>
      </div>
      ${find.dryRun ? `<p class="note test">${icon('info')}<span>Test mode: ring and lock are only logged on the PC.</span></p>` : ''}`;
    const ring = $('findRing');
    if (ring) {
      ring.disabled = false;
      ring.classList.toggle('active', Boolean(find.ringing));
      ring.querySelector('span:last-child').textContent = find.ringing ? 'Stop ringing' : 'Ring';
    }
    const lockBtn = $('findLock');
    if (lockBtn) lockBtn.disabled = false;
  }

  /* ---------- player ---------- */

  let artKey = '';
  function renderMedia() {
    const m = media && media.current;
    const player = $('player');
    player.classList.toggle('idle', !m);
    $('playerTitle').textContent = m ? (m.title || 'Unknown title') : 'Nothing playing';
    $('playerArtist').textContent = m ? [m.artist, m.appName].filter(Boolean).join(' · ') : 'Start music on your PC';
    const key = m ? m.cover || '' : '-';
    if (key !== artKey) {
      artKey = key;
      $('playerArt').innerHTML = m && m.cover
        ? `<img src="${esc(m.cover)}" alt="" draggable="false" />`
        : icon('music');
      player.style.setProperty('--cover', m && m.cover ? `url("${m.cover}")` : 'none');
    }
    const pp = player.querySelector('[data-cmd="playpause"]');
    pp.innerHTML = icon(m && m.playing ? 'pause' : 'play');
    pp.disabled = !m || !m.canPlayPause;
    player.querySelector('[data-cmd="prev"]').disabled = !m || !m.canPrev;
    player.querySelector('[data-cmd="next"]').disabled = !m || !m.canNext;
    updateProgress();
  }

  function updateProgress() {
    const m = media && media.current;
    let pct = 0;
    if (m && m.durationMs > 0) {
      let pos = m.positionMs + (m.playing ? (performance.now() - mediaAt) * (m.rate || 1) : 0);
      pct = Math.max(0, Math.min(100, (pos / m.durationMs) * 100));
    }
    $('playerProgress').style.width = pct + '%';
  }

  function renderVolume() {
    const wrap = $('playerVolume');
    wrap.classList.toggle('hidden', !volume.available);
    if (!volumeDragging) {
      $('volume').value = volume.volume;
      setFill($('volume'));
      $('volumeValue').textContent = volume.volume;
    }
    $('muteBtn').innerHTML = icon(volume.muted || volume.volume === 0 ? 'volume-x' : volume.volume < 50 ? 'volume-1' : 'volume-2');
    $('muteBtn').classList.toggle('muted', Boolean(volume.muted));
  }

  function setFill(input) {
    input.style.setProperty('--fill', input.value + '%');
  }

  /* ---------- live updates ---------- */

  let events = null;
  function setLink(online) {
    $('linkState').classList.toggle('online', online);
    $('linkText').textContent = online ? (st.remote ? 'Online' : 'Connected') : (pinShown ? 'Locked' : 'Reconnecting');
  }

  function applyDeckIcons(deck) {
    if (!deck || !deck.icons) return;
    Object.keys(deck.icons).forEach((name) => {
      if (!window.MK_ICONS[name]) window.MK_ICONS[name] = deck.icons[name];
    });
  }

  function setPower(power) {
    st.power = power;
    pendingBase = power && power.pending && power.pending.action ? { dueIn: power.pending.dueIn, at: performance.now() } : null;
  }

  function connect() {
    if (locked || pinShown) return;
    if (events) events.close();
    events = new EventSource('events?t=' + encodeURIComponent(TOKEN));
    events.onopen = () => setLink(true);
    events.onerror = () => {
      setLink(false);
      // A changed token (or a signed-out session) makes the stream fail for good: check once with a normal request.
      api('/api/state').then(applyState).catch(() => {});
    };
    events.addEventListener('media', (e) => { media = JSON.parse(e.data); mediaAt = performance.now(); renderMedia(); });
    events.addEventListener('volume', (e) => { volume = JSON.parse(e.data); renderVolume(); });
    events.addEventListener('bindings', (e) => { st.bindings = JSON.parse(e.data); if (view.tab === 'all') render(); });
    events.addEventListener('deck', (e) => { st.deck = JSON.parse(e.data); applyDeckIcons(st.deck); render(); });
    events.addEventListener('power', (e) => {
      const before = st.power && st.power.enabled;
      setPower(JSON.parse(e.data));
      if (before !== st.power.enabled || view.tab === 'power') render(); else updatePending();
    });
    events.addEventListener('wake', (e) => { st.wake = JSON.parse(e.data); render(); });
    events.addEventListener('share', (e) => {
      const before = JSON.stringify(st.share);
      st.share = Object.assign({ files: false, clipboard: false, find: false }, JSON.parse(e.data));
      if (before !== JSON.stringify(st.share)) render();
      else if (view.tab === 'send') loadShare();
    });
    events.addEventListener('clipboard', () => { if (view.tab === 'clip') loadClip(); });
    events.addEventListener('find', () => { if (view.tab === 'find') loadFind(); });
  }

  function applyState(state) {
    if (state.computer) $('computer').textContent = state.computer;
    st.bindings = state.bindings || [];
    st.deck = state.deck || null;
    applyDeckIcons(st.deck);
    setPower(state.power || null);
    st.wake = state.wake || [];
    st.share = Object.assign({ files: false, clipboard: false, find: false }, state.share || {});
    st.remote = Boolean(state.remote);
    $('signOutBtn').classList.toggle('hidden', !st.remote);
    render();
    media = state.media;
    mediaAt = performance.now();
    renderMedia();
    volume = state.volume;
    renderVolume();
  }

  async function load() {
    try {
      applyState(await api('/api/state'));
      connect();
    } catch (err) {
      if (!locked && !pinShown) {
        $('pads').innerHTML = `<div class="empty"><span class="empty-icon">${icon('circle-alert')}</span><h2>Can't reach your PC</h2><p>${esc(err.message)}</p><p class="small">${stableLink
          ? 'Your internet link stays the same. Check that the PC is on and awake and that access from anywhere is on in MultiKey Dashboard.'
          : 'If you use the internet link: it changes each time the app or tunnel restarts. Scan the QR code on the PC again. Nothing works while the PC is off or asleep.'}</p><button class="retry" type="button">Try again</button></div>`;
        $('pads').querySelector('.retry').addEventListener('click', load);
        setLink(false);
      }
    }
  }

  /* ---------- wiring ---------- */

  hydrate(document);

  document.querySelectorAll('.pbtn').forEach((b) => b.addEventListener('click', async () => {
    buzz(10);
    try {
      const result = await api('/api/media', { cmd: b.dataset.cmd });
      if (!result.ok) toast(result.error || 'The player did not respond.', 'error');
    } catch (err) {
      if (!locked && !pinShown) toast(err.message, 'error');
    }
  }));

  let lastVolumeSend = 0;
  let volumeTimer = null;
  const vol = $('volume');
  const sendVolume = () => api('/api/volume', { volume: Number(vol.value) }).catch(() => {});
  vol.addEventListener('input', () => {
    volumeDragging = true;
    setFill(vol);
    $('volumeValue').textContent = vol.value;
    const now = performance.now();
    clearTimeout(volumeTimer);
    if (now - lastVolumeSend > 90) {
      lastVolumeSend = now;
      sendVolume();
    } else {
      volumeTimer = setTimeout(sendVolume, 100);
    }
  });
  vol.addEventListener('change', () => {
    volumeDragging = false;
    clearTimeout(volumeTimer);
    sendVolume();
  });
  $('muteBtn').addEventListener('click', () => {
    buzz(10);
    api('/api/volume', { mute: !volume.muted }).catch(() => {});
  });

  // Phones pause pages in the background; refresh when coming back.
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible' && !locked && !pinShown) {
      api('/api/state').then(applyState).catch(() => {});
      if (!events || events.readyState === 2) connect();
    }
  });

  setInterval(() => {
    if (document.visibilityState !== 'visible') return;
    if (media && media.current && media.current.playing) updateProgress();
    if (st.power && st.power.pending && st.power.pending.action) updatePending();
    if (view.tab === 'find') tickFind();
  }, 1000);

  load();
})();
