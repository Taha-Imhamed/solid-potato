/* ============================================================
   Command palette: Ctrl+K / Ctrl+P, the sidebar search box, the tray's "Search..." item
   and the optional global shortcut. Finds tabs, settings, actions, macro shortcuts,
   launcher favourites, quick commands and anything modules add with MK.registerSearch.
   ============================================================ */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;
  const USAGE_KEY = 'mk.palette.usage.v1';
  const INDEX_KEY = 'mk.searchIndex.v1';
  const SECTION_ORDER = ['Recent', 'Commands', 'Tabs', 'Settings', 'Shortcuts', 'Actions', 'Launcher'];
  const EMPTY_ORDER = ['Recent', 'Tabs', 'Commands'];
  const KIND_WEIGHT = { view: 8, command: 5, launcher: 3, binding: 2, setting: 0, action: 0, custom: 2 };

  /* ---------- storage ---------- */

  function readJson(key, fallback) {
    try { return Object.assign(fallback, JSON.parse(localStorage.getItem(key) || 'null') || {}); } catch (err) { return fallback; }
  }
  const usage = readJson(USAGE_KEY, {});
  const searchIndex = readJson(INDEX_KEY, {});
  let saveTimer = null;
  function saveLater() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
      try {
        // Keep the 200 most recent usage records.
        const keys = Object.keys(usage).sort((a, b) => usage[b].t - usage[a].t);
        keys.slice(200).forEach((k) => delete usage[k]);
        localStorage.setItem(USAGE_KEY, JSON.stringify(usage));
        localStorage.setItem(INDEX_KEY, JSON.stringify(searchIndex));
      } catch (err) { /* storage full or blocked */ }
    }, 500);
  }
  function recordUse(id) {
    const u = usage[id] || { n: 0, t: 0 };
    usage[id] = { n: u.n + 1, t: Date.now() };
    saveLater();
  }
  function usageBoost(id) {
    const u = usage[id];
    if (!u) return 0;
    const ageHours = (Date.now() - u.t) / 3600000;
    const recency = ageHours < 1 ? 16 : ageHours < 24 ? 11 : ageHours < 24 * 7 ? 6 : 2;
    return Math.min(24, Math.log2(1 + u.n) * 7) + recency;
  }

  /* ---------- settings index: built from each view's cards ---------- */

  const INDEX_SELECTORS = [
    ['.card-head h3', 'card'],
    ['.section-head h3', 'section'],
    ['.setting-row strong', 'setting'],
    ['label.field > span:first-child', 'field'],
    ['[data-search]', 'custom']
  ];

  function viewEl(id) {
    if (id === 'dashboard') return document.getElementById('dashboardView');
    if (id === 'audio') return document.getElementById('audioView');
    return document.getElementById('view-' + id);
  }

  const clean = (text) => String(text || '').replace(/\s+/g, ' ').trim();

  /** Scans a mounted view for headings, setting titles and field labels. */
  function indexView(view) {
    const root = viewEl(view.id);
    if (!root || !view.loaded || root.classList.contains('mk-module-off')) return;
    const seen = new Set();
    const entries = [];
    INDEX_SELECTORS.forEach(([selector, kind]) => {
      root.querySelectorAll(selector).forEach((el) => {
        if (el.closest('.overlay, .modal-card, [role="dialog"], .mk-lazy-loading, .mk-off-state, template')) return;
        const title = clean(el.dataset && el.dataset.searchTitle ? el.dataset.searchTitle : el.textContent);
        if (title.length < 2 || title.length > 70 || seen.has(title.toLowerCase())) return;
        seen.add(title.toLowerCase());
        const card = el.closest('.card');
        const cardTitleEl = card && card.querySelector('.card-head h3');
        const cardTitle = cardTitleEl ? clean(cardTitleEl.textContent) : '';
        const hint = kind === 'card' || kind === 'section'
          ? clean((el.parentElement && el.parentElement.querySelector('p')) ? el.parentElement.querySelector('p').textContent : '')
          : '';
        entries.push({ t: title, c: cardTitle && cardTitle !== title ? cardTitle : '', k: kind, s: selector, h: hint.slice(0, 90), w: el.dataset ? (el.dataset.search || '') : '' });
      });
    });
    searchIndex[view.id] = entries;
    saveLater();
  }

  let indexTimer = null;
  function indexSoon(id, delay) {
    clearTimeout(indexTimer);
    indexTimer = setTimeout(() => {
      const view = MK.listViews().find((v) => v.id === id);
      if (view) indexView(view);
    }, delay);
  }
  window.addEventListener('mk-view-mounted', (e) => indexSoon(e.detail.id, 900));
  window.addEventListener('mk-view-shown', (e) => indexSoon(e.detail.id, 1200));

  /** Finds an indexed element again after its view is open (modules may render it a moment later). */
  function revealSetting(viewId, entry) {
    MK.openView(viewId).then((root) => {
      let tries = 0;
      const attempt = () => {
        const container = root || viewEl(viewId);
        const el = container && Array.from(container.querySelectorAll(entry.s))
          .find((node) => clean(node.dataset && node.dataset.searchTitle ? node.dataset.searchTitle : node.textContent) === entry.t);
        if (!el) {
          if (++tries < 25) setTimeout(attempt, 120);
          return;
        }
        const target = el.closest('.setting-row, .field, .card, .section') || el;
        target.scrollIntoView({ block: 'center', behavior: 'smooth' });
        target.classList.remove('mk-search-flash');
        void target.offsetWidth;
        target.classList.add('mk-search-flash');
        setTimeout(() => target.classList.remove('mk-search-flash'), 2000);
        // Keyboard users land on the setting's control.
        const control = target.querySelector('input:not([type="hidden"]):not([disabled]), select:not([disabled]), button:not([disabled]), textarea');
        if (control) control.focus({ preventScroll: true });
      };
      requestAnimationFrame(attempt);
    });
  }

  /* ---------- sources ---------- */

  const GROUP_LABEL = { main: 'Tab', apps: 'App', bottom: 'Tab', tools: 'Tool', system: 'System' };

  function hiddenViews() {
    const s = MK.appSettings;
    return s && Array.isArray(s.hiddenViews) ? s.hiddenViews.slice() : [];
  }

  function viewItems() {
    return MK.listViews().map((v) => ({
      id: 'view:' + v.id,
      kind: 'view',
      section: 'Tabs',
      title: v.title,
      subtitle: v.subtitle,
      keywords: [v.id, v.group === 'apps' ? 'app apps' : ''].join(' '),
      icon: v.icon,
      badges: [v.hidden ? 'Hidden' : '', v.off ? 'Off' : ''].filter(Boolean),
      kindLabel: GROUP_LABEL[v.group] || 'Tab',
      run: () => MK.openView(v.id),
      actions: [
        { label: 'Open', icon: 'arrow-right', run: () => MK.openView(v.id) },
        v.id !== 'dashboard' && v.id !== 'settings' ? {
          label: v.hidden ? 'Show in sidebar' : 'Hide from sidebar',
          icon: v.hidden ? 'eye' : 'eye-off',
          run: () => {
            const list = hiddenViews().filter((x) => x !== v.id);
            if (!v.hidden) list.push(v.id);
            MK.send('app.setHiddenViews', { views: list });
            MK.toast(v.hidden ? `${v.title} is back in the sidebar.` : `${v.title} is hidden. It keeps working in the background.`, 'success');
          }
        } : null,
        v.module && v.module !== 'app' ? {
          label: v.off ? 'Turn on' : 'Turn off (stop it completely)',
          icon: 'power',
          run: () => MK.send('app.setModuleEnabled', { id: v.module, enabled: v.off })
        } : null
      ].filter(Boolean)
    }));
  }

  function settingItems() {
    const views = MK.listViews();
    const items = [];
    views.forEach((v) => {
      (searchIndex[v.id] || []).forEach((entry, i) => {
        items.push({
          id: `setting:${v.id}:${entry.t}`,
          kind: 'setting',
          section: 'Settings',
          title: entry.t,
          subtitle: [v.title, entry.c].filter(Boolean).join('  \u203a  ') + (entry.h ? '  \u00b7  ' + entry.h : ''),
          keywords: [v.title, entry.c, entry.w].join(' '),
          icon: entry.k === 'card' || entry.k === 'section' ? 'layout-grid' : 'sliders',
          badges: v.hidden ? ['Hidden tab'] : [],
          kindLabel: 'Setting',
          order: i,
          run: () => revealSetting(v.id, entry)
        });
      });
    });
    return items;
  }

  function needsTarget(a) {
    return !a.target || /[:=]$/.test(a.target);
  }

  function actionItems() {
    return MK.listActions().filter((a) => !a.hidden && !a.matchAnyTarget).map((a) => {
      const run = (target) => MK.runAction({ type: a.type, target: target === undefined ? a.target : target, label: a.label });
      return {
        id: `action:${a.type}:${a.target}`,
        kind: 'action',
        section: 'Actions',
        command: true,
        title: a.label,
        subtitle: [a.group, a.description].filter(Boolean).join('  \u00b7  '),
        keywords: [a.group, a.type, a.description].join(' '),
        icon: a.icon || 'sparkles',
        kindLabel: 'Action',
        prompt: needsTarget(a) ? { label: a.label, placeholder: a.target ? `Finish "${a.target}"...` : 'Type the target (a name, path or value)', prefix: a.target || '' } : null,
        run: () => run(),
        runWith: (value) => run((a.target || '') + value),
        actions: [
          { label: 'Run now', icon: 'play', run: () => run() },
          { label: 'Bind to key...', icon: 'keyboard', run: () => MK.bindKey({ type: a.type, target: a.target, label: a.label, name: a.label }) },
          { label: 'Copy action id', icon: 'copy', run: () => copyText(`${a.type}:${a.target}`) }
        ]
      };
    });
  }

  function bindingItems() {
    const st = MK.state;
    return (st.bindings || []).map((b) => {
      const device = (st.devices || []).find((d) => d.hardwareId === b.hardwareId);
      const name = b.name || (b.action && b.action.label) || 'Shortcut';
      return {
        id: 'binding:' + b.id,
        kind: 'binding',
        section: 'Shortcuts',
        command: true,
        title: name,
        subtitle: [MK.describeBinding(b), b.action && (b.action.label || b.action.target)].filter(Boolean).join('  \u00b7  '),
        keywords: [b.keyName, device && device.name, b.action && b.action.type, b.action && b.action.target, 'macro key shortcut'].join(' '),
        icon: 'keyboard',
        hint: b.keyName,
        kindLabel: 'Macro key',
        run: () => MK.runAction(b.action || {}),
        actions: [
          { label: 'Run now', icon: 'play', run: () => MK.runAction(b.action || {}) },
          { label: 'Edit shortcut...', icon: 'pencil', run: () => MK.editBinding(b.id) }
        ]
      };
    });
  }

  /* Launcher favourites: until the launcher registers its own entries (MK.registerSearch with ids
     starting "launcher."), the palette lists the items from the launcher's state message. */
  let launcherItems = [];
  MK.on('launcher.state', (p) => { launcherItems = Array.isArray(p && p.items) ? p.items : []; });

  function launcherSearchItems() {
    if (MK.listSearch().some((e) => String(e.id).startsWith('launcher.'))) return [];
    return launcherItems.filter((i) => i && i.id && i.name).map((i) => ({
      id: 'launcher:' + i.id,
      kind: 'launcher',
      section: 'Launcher',
      title: i.name,
      subtitle: ({ app: 'App', website: 'Website', folder: 'Folder', file: 'File' }[i.type] || 'Favourite') + (i.target ? '  \u00b7  ' + i.target : ''),
      keywords: [i.type, i.target, 'launch open favourite'].join(' '),
      icon: i.type === 'website' ? 'globe' : i.type === 'folder' ? 'folder' : 'app-window',
      image: i.iconUrl || '',
      kindLabel: 'Launch',
      run: () => MK.send('launcher.open', { id: i.id }),
      actions: [
        { label: 'Open', icon: 'arrow-right', run: () => MK.send('launcher.open', { id: i.id }) },
        i.target ? { label: 'Bind to key...', icon: 'keyboard', run: () => MK.bindKey({ type: 'launcher.open', target: i.target, label: i.name, name: i.name }) } : null
      ].filter(Boolean)
    }));
  }

  function registeredItems() {
    return MK.listSearch().map((e) => ({
      id: 'custom:' + e.id,
      kind: 'custom',
      section: e.section || 'More',
      title: e.title,
      subtitle: e.subtitle || '',
      keywords: Array.isArray(e.keywords) ? e.keywords.join(' ') : (e.keywords || ''),
      icon: e.icon || 'sparkles',
      kindLabel: e.kindLabel || '',
      command: Boolean(e.command),
      run: () => {
        if (typeof e.run === 'function') e.run();
        else if (e.view) MK.openView(e.view);
      },
      actions: Array.isArray(e.actions) ? e.actions : null
    }));
  }

  function copyText(text) {
    const done = () => MK.toast('Copied.', 'success');
    if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(done, () => MK.toast('Could not copy.', 'error'));
  }

  function openPerformance() {
    MK.openView('settings').then(() => {
      let tries = 0;
      const go = () => {
        const card = document.getElementById('appPerfCard');
        if (!card) { if (++tries < 20) setTimeout(go, 100); return; }
        card.scrollIntoView({ block: 'start', behavior: 'smooth' });
        card.classList.add('mk-search-flash');
        setTimeout(() => card.classList.remove('mk-search-flash'), 2000);
      };
      go();
    });
  }

  function commandItems() {
    const st = MK.state;
    const theme = MK.theme.mode;
    const cmd = (id, title, iconName, run, extra) => Object.assign({ id: 'cmd:' + id, kind: 'command', section: 'Commands', command: true, title, icon: iconName, kindLabel: 'Command', run }, extra || {});
    return [
      cmd('theme-light', 'Switch to light theme', 'sun', () => MK.setTheme('light'), { keywords: 'appearance white mode colour', badges: theme === 'light' ? ['Current'] : [] }),
      cmd('theme-dark', 'Switch to dark theme', 'moon', () => MK.setTheme('dark'), { keywords: 'appearance black mode night colour', badges: theme === 'dark' ? ['Current'] : [] }),
      cmd('theme-system', 'Follow the Windows theme', 'monitor', () => MK.setTheme('system'), { keywords: 'appearance system auto theme', badges: theme === 'system' ? ['Current'] : [] }),
      st.paused
        ? cmd('resume', 'Resume interception', 'play', () => MK.send('setPaused', { paused: false }), { keywords: 'keyboard macro keys on start unpause', hint: 'Ctrl+Alt+Esc' })
        : cmd('pause', 'Pause interception', 'pause', () => MK.send('setPaused', { paused: true }), { keywords: 'keyboard macro keys off stop', hint: 'Ctrl+Alt+Esc' }),
      cmd('detect', 'Detect a keyboard', 'crosshair', () => { MK.openView('dashboard').then(() => { const b = document.getElementById('detectBtn'); if (b) b.click(); }); }, { keywords: 'add device keyboard numpad macro second' }),
      cmd('data', 'Open the data folder', 'folder-open', () => MK.send('app.openDataFolder'), { keywords: 'config settings files appdata backup' }),
      cmd('updates', 'Check for updates', 'download', checkForUpdates, { keywords: 'update new version release upgrade' }),
      cmd('performance', 'Performance settings', 'gauge', openPerformance, { keywords: 'memory cpu speed light modules turn off lazy' }),
      cmd('wizard', 'Run the setup wizard', 'wand', () => { if (MK.openWizard) MK.openWizard(); }, { keywords: 'first run setup welcome onboarding start' }),
      cmd('sidebar', 'Collapse or expand the sidebar', 'panel-left', () => { const b = document.getElementById('sidebarCollapseBtn'); if (b) b.click(); }, { keywords: 'menu navigation compact' }),
      cmd('minimize', 'Hide to tray', 'minus', () => MK.send('minimize'), { keywords: 'minimize close window background' }),
      cmd('restart', 'Restart the app', 'refresh-cw', () => { MK.toast('Restarting...', 'info'); setTimeout(() => MK.send('app.restart'), 200); }, { keywords: 'reload reboot relaunch' })
    ];
  }

  /** Stub until an updater exists: a module that handles "mk-check-updates" sets event.detail.handled. */
  function checkForUpdates() {
    const detail = { handled: false, source: 'palette' };
    window.dispatchEvent(new CustomEvent('mk-check-updates', { detail }));
    if (!detail.handled) MK.toast('Update checks are not available in this build yet. Get new versions from the GitHub releases page.', 'info');
  }

  function allItems() {
    const groups = [commandItems, viewItems, settingItems, bindingItems, actionItems, launcherSearchItems, registeredItems];
    const items = [];
    groups.forEach((fn) => { try { items.push(...fn()); } catch (err) { console.error(err); } });
    return items;
  }

  /* ---------- fuzzy matching ---------- */

  const BOUNDARY = /[\s\-_/.\u00b7>(:&,]/;
  const isBoundary = (t, j) => j === 0 || BOUNDARY.test(t[j - 1]) || (t[j - 1] === t[j - 1].toLowerCase() && t[j] !== t[j].toLowerCase());

  /** Matches one lowercase token against text: { score, pos } or null. */
  function matchToken(token, text, substringOnly) {
    const raw = String(text || '');
    const t = raw.toLowerCase();
    if (!token || !t) return null;
    const idx = t.indexOf(token);
    if (idx >= 0) {
      // Prefer an occurrence at a word start.
      let best = idx;
      for (let j = idx; j >= 0 && j < t.length; j = t.indexOf(token, j + 1)) { if (isBoundary(raw, j)) { best = j; break; } }
      const boundary = isBoundary(raw, best);
      const score = 50 + token.length * 6 + (best === 0 ? 30 : 0) + (boundary ? 18 : 0) - Math.min(best, 24) * 0.6 - Math.max(0, t.length - token.length) * 0.12;
      const pos = [];
      for (let k = best; k < best + token.length; k++) pos.push(k);
      return { score, pos };
    }
    if (substringOnly) return null;
    const attempt = (preferBoundary) => {
      let ti = 0;
      let last = -2;
      let score = 0;
      const pos = [];
      for (let qi = 0; qi < token.length; qi++) {
        const c = token[qi];
        let found = -1;
        let boundaryFound = -1;
        for (let j = ti; j < t.length; j++) {
          if (t[j] !== c) continue;
          if (found < 0) found = j;
          if (!preferBoundary || isBoundary(raw, j)) { boundaryFound = j; break; }
        }
        let j = found;
        if (preferBoundary && boundaryFound >= 0 && found !== last + 1) j = boundaryFound;
        if (j < 0) return null;
        score += 3 + (j === last + 1 ? 7 : 0) + (isBoundary(raw, j) ? 9 : 0) - Math.min(j - ti, 12) * 0.4;
        pos.push(j);
        last = j;
        ti = j + 1;
      }
      const spread = pos[pos.length - 1] - pos[0] + 1;
      if (token.length > 1 && spread > Math.max(14, token.length * 5)) return null;
      return { score: score - t.length * 0.05, pos };
    };
    return attempt(true) || attempt(false);
  }

  /** Scores an item for the query tokens. Returns null when a token matches nowhere. */
  function scoreItem(item, tokens) {
    let total = 0;
    const pos = new Set();
    for (const token of tokens) {
      const inTitle = matchToken(token, item.title);
      // Keywords and subtitles match only as substrings: scattered letters there are noise.
      const inKeywords = matchToken(token, item.keywords, true);
      const inSubtitle = matchToken(token, item.subtitle, true);
      const best = Math.max(inTitle ? inTitle.score : -Infinity, inKeywords ? inKeywords.score * 0.55 : -Infinity, inSubtitle ? inSubtitle.score * 0.4 : -Infinity);
      if (best === -Infinity) return null;
      total += best;
      if (inTitle && inTitle.score >= best) inTitle.pos.forEach((p) => pos.add(p));
    }
    return { score: total, pos };
  }

  function highlight(text, pos) {
    const s = String(text || '');
    if (!pos || !pos.size) return esc(s);
    let html = '';
    let open = false;
    for (let i = 0; i < s.length; i++) {
      const on = pos.has(i);
      if (on && !open) { html += '<mark>'; open = true; }
      if (!on && open) { html += '</mark>'; open = false; }
      html += esc(s[i]);
    }
    return html + (open ? '</mark>' : '');
  }

  /* ---------- UI ---------- */

  let el = null;
  let input = null;
  let list = null;
  let chip = null;
  let countEl = null;
  let lastFocus = null;
  let rows = [];
  let active = 0;
  let mode = null; // null | { kind: 'actions' | 'prompt', item }
  let cached = null;

  function build() {
    el = document.createElement('div');
    el.className = 'pal-overlay hidden';
    el.innerHTML = `
      <div class="pal" role="dialog" aria-modal="true" aria-label="Command palette">
        <div class="pal-search">
          <span class="pal-search-icon">${MK.icon('search')}</span>
          <span class="pal-chip hidden"></span>
          <input class="pal-input" type="text" role="combobox" aria-expanded="true" aria-controls="palList" aria-autocomplete="list"
            spellcheck="false" autocomplete="off" placeholder="Search tabs, settings, actions and apps..." />
          <kbd class="pal-kbd">Esc</kbd>
        </div>
        <div class="pal-list" id="palList" role="listbox" aria-label="Results"></div>
        <div class="pal-foot" aria-hidden="true">
          <span><kbd class="pal-kbd">\u2191</kbd><kbd class="pal-kbd">\u2193</kbd>Move</span>
          <span><kbd class="pal-kbd">Enter</kbd>Open</span>
          <span><kbd class="pal-kbd">Tab</kbd>More actions</span>
          <span><kbd class="pal-kbd">&gt;</kbd>Commands only</span>
          <span class="pal-count"></span>
        </div>
      </div>`;
    document.body.appendChild(el);
    input = el.querySelector('.pal-input');
    list = el.querySelector('.pal-list');
    chip = el.querySelector('.pal-chip');
    countEl = el.querySelector('.pal-count');
    el.addEventListener('mousedown', (e) => { if (e.target === el) close(); });
    input.addEventListener('input', () => { active = 0; render(); });
    input.addEventListener('keydown', onKey);
    list.addEventListener('mousemove', (e) => {
      const row = e.target.closest('.pal-item');
      if (row && Number(row.dataset.index) !== active) setActive(Number(row.dataset.index), false);
    });
    list.addEventListener('click', (e) => {
      const row = e.target.closest('.pal-item');
      if (row) { setActive(Number(row.dataset.index), false); runActive(); }
    });
  }

  function isOpen() { return el && !el.classList.contains('hidden'); }

  function open(query) {
    if (!el) build();
    if (MK.wizardOpen && MK.wizardOpen()) return;
    if (!isOpen()) lastFocus = document.activeElement;
    // Refresh the index of every mounted view, so new settings are found.
    try { MK.listViews().forEach(indexView); } catch (err) { console.error(err); }
    cached = allItems();
    mode = null;
    chip.classList.add('hidden');
    input.value = query || '';
    input.placeholder = 'Search tabs, settings, actions and apps...';
    el.classList.remove('hidden');
    document.documentElement.classList.add('pal-open');
    active = 0;
    render();
    input.focus();
    input.select();
    if (MK.state && !launcherItems.length && MK.listModules().some((m) => m.id === 'launcher' && m.running)) MK.send('launcher.get');
  }

  function close() {
    if (!isOpen()) return;
    el.classList.add('hidden');
    document.documentElement.classList.remove('pal-open');
    mode = null;
    if (lastFocus && document.contains(lastFocus) && lastFocus.focus) lastFocus.focus({ preventScroll: true });
    lastFocus = null;
  }

  function setMode(next) {
    mode = next;
    if (!mode) {
      chip.classList.add('hidden');
      input.placeholder = 'Search tabs, settings, actions and apps...';
    } else {
      chip.classList.remove('hidden');
      chip.innerHTML = `${MK.icon(mode.item.icon || 'sparkles')}<span>${esc(mode.item.title)}</span>`;
      input.placeholder = mode.kind === 'prompt' ? (mode.item.prompt.placeholder || 'Type a value') : 'Choose an action...';
    }
    input.value = '';
    active = 0;
    render();
  }

  function compute() {
    const raw = input.value;
    if (mode && mode.kind === 'actions') {
      const tokens = raw.trim().toLowerCase().split(/\s+/).filter(Boolean);
      return (mode.item.actions || []).map((a, i) => ({ item: Object.assign({ id: 'sub:' + i, section: 'Actions for ' + mode.item.title, icon: a.icon || 'arrow-right', title: a.label, subtitle: '', kind: 'sub' }, { run: a.run }), score: 0, pos: new Set() }))
        .map((r) => {
          if (!tokens.length) return r;
          const m = scoreItem(r.item, tokens);
          return m ? Object.assign(r, { score: m.score, pos: m.pos }) : null;
        }).filter(Boolean);
    }
    if (mode && mode.kind === 'prompt') {
      const value = raw;
      return [{ item: { id: 'prompt', section: mode.item.title, icon: 'arrow-right', title: value ? `Run with "${(mode.item.prompt.prefix || '') + value}"` : 'Type a value, then press Enter', subtitle: mode.item.subtitle, kind: 'sub', run: () => { if (value) mode.item.runWith(value); } }, score: 0, pos: new Set(), disabled: !value }];
    }

    const commandsOnly = raw.trimStart().startsWith('>');
    const query = (commandsOnly ? raw.trimStart().slice(1) : raw).trim().toLowerCase();
    const tokens = query.split(/\s+/).filter(Boolean);
    let items = cached || [];
    if (commandsOnly) items = items.filter((i) => i.command);

    if (!tokens.length) {
      // No query: recent first, then commands (when ">") or tabs.
      const byId = new Map(items.map((i) => [i.id, i]));
      const recent = Object.keys(usage).filter((id) => byId.has(id)).sort((a, b) => usage[b].t - usage[a].t).slice(0, 5)
        .map((id) => ({ item: Object.assign({}, byId.get(id), { section: 'Recent' }), score: 1000 - 0, pos: new Set() }));
      const recentIds = new Set(recent.map((r) => r.item.id));
      const rest = items.filter((i) => !recentIds.has(i.id) && (commandsOnly ? true : (i.kind === 'view' ? !i.badges.includes('Hidden') : i.kind === 'command')))
        .map((i) => ({ item: i, score: 0, pos: new Set() }));
      return recent.concat(rest);
    }

    const results = [];
    items.forEach((item) => {
      const m = scoreItem(item, tokens);
      if (!m) return;
      results.push({ item, score: m.score + (KIND_WEIGHT[item.kind] || 0) + usageBoost(item.id), pos: m.pos });
    });
    return results;
  }

  function group(results, limited) {
    const sections = new Map();
    results.forEach((r) => {
      const name = r.item.section || 'More';
      if (!sections.has(name)) sections.set(name, []);
      sections.get(name).push(r);
    });
    const typed = input.value.replace(/^\s*>/, '').trim().length > 0;
    const ordered = Array.from(sections.entries()).map(([name, items]) => {
      items.sort((a, b) => b.score - a.score || (a.item.order || 0) - (b.item.order || 0));
      const cap = !typed && name === 'Tabs' ? 40 : name === 'Settings' || name === 'Actions' ? 8 : 6;
      return { name, items: limited ? items.slice(0, cap) : items, best: items[0] ? items[0].score : 0 };
    });
    ordered.sort((a, b) => {
      if (a.name === 'Recent') return -1;
      if (b.name === 'Recent') return 1;
      if (typed && Math.abs(b.best - a.best) > 0.01) return b.best - a.best;
      const order = typed ? SECTION_ORDER : EMPTY_ORDER;
      return (order.indexOf(a.name) + 1 || 99) - (order.indexOf(b.name) + 1 || 99);
    });
    return ordered;
  }

  function render() {
    if (!el) return;
    const results = compute();
    const sections = group(results, !mode);
    rows = [];
    let html = '';
    sections.forEach((section, si) => {
      const headId = `palSec${si}`;
      html += `<div class="pal-section" role="group" aria-labelledby="${headId}"><div class="pal-section-head" id="${headId}">${esc(section.name)}</div>`;
      section.items.forEach((r) => {
        const index = rows.length;
        rows.push(r);
        const item = r.item;
        const art = item.image ? `<img src="${esc(item.image)}" alt="" />` : MK.icon(item.icon || 'sparkles');
        const badges = (item.badges || []).map((b) => `<span class="badge ${b === 'Off' ? 'warn' : b === 'Current' ? 'accent' : ''}">${esc(b)}</span>`).join('');
        const hint = item.hint ? `<span class="pal-hint">${esc(item.hint)}</span>` : '';
        const more = item.actions && item.actions.length > 1 ? `<span class="pal-more" title="More actions (Tab)">${MK.icon('dots-three')}</span>` : '';
        html += `<div class="pal-item${r.disabled ? ' disabled' : ''}" role="option" id="palOpt${index}" data-index="${index}" aria-selected="false">
            <span class="pal-item-icon">${art}</span>
            <span class="pal-item-text"><span class="pal-item-title">${highlight(item.title, r.pos)}</span>${item.subtitle ? `<span class="pal-item-sub">${esc(item.subtitle)}</span>` : ''}</span>
            <span class="pal-item-meta">${badges}${hint}${item.kindLabel ? `<span class="pal-kind">${esc(item.kindLabel)}</span>` : ''}${more}</span>
          </div>`;
      });
      html += '</div>';
    });
    if (!rows.length) {
      const q = input.value.replace(/^\s*>/, '').trim();
      html = `<div class="pal-empty">${MK.icon('search')}<strong>No results${q ? ` for "${esc(q)}"` : ''}</strong><span>Try a tab name, a setting, an action like "mute", or start with &gt; for commands.</span></div>`;
    }
    list.innerHTML = html;
    countEl.textContent = rows.length ? `${rows.length} result${rows.length === 1 ? '' : 's'}` : '';
    setActive(Math.min(active, Math.max(0, rows.length - 1)), true);
  }

  function setActive(index, scroll) {
    active = index;
    list.querySelectorAll('.pal-item').forEach((row) => {
      const on = Number(row.dataset.index) === index;
      row.classList.toggle('active', on);
      row.setAttribute('aria-selected', String(on));
      if (on && scroll) row.scrollIntoView({ block: 'nearest' });
    });
    if (rows.length) input.setAttribute('aria-activedescendant', 'palOpt' + index);
    else input.removeAttribute('aria-activedescendant');
  }

  function runActive() {
    const r = rows[active];
    if (!r || r.disabled) return;
    const item = r.item;
    if (!mode && item.prompt) { setMode({ kind: 'prompt', item }); return; }
    const source = mode ? mode.item : item;
    if (source.id && !String(source.id).startsWith('sub:')) recordUse(source.id);
    close();
    try { item.run(); } catch (err) { console.error(err); MK.toast(String(err && err.message || err), 'error'); }
  }

  function onKey(e) {
    if (e.key === 'ArrowDown') { e.preventDefault(); if (rows.length) setActive((active + 1) % rows.length, true); return; }
    if (e.key === 'ArrowUp') { e.preventDefault(); if (rows.length) setActive((active - 1 + rows.length) % rows.length, true); return; }
    if (e.key === 'PageDown') { e.preventDefault(); setActive(Math.min(rows.length - 1, active + 6), true); return; }
    if (e.key === 'PageUp') { e.preventDefault(); setActive(Math.max(0, active - 6), true); return; }
    if (e.key === 'Home' && e.ctrlKey) { e.preventDefault(); setActive(0, true); return; }
    if (e.key === 'End' && e.ctrlKey) { e.preventDefault(); setActive(rows.length - 1, true); return; }
    if (e.key === 'Enter') { e.preventDefault(); runActive(); return; }
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      if (mode) setMode(null); else close();
      return;
    }
    if (e.key === 'Tab') {
      // Tab shows the selected item's actions; Shift+Tab goes back. Focus stays in the box.
      e.preventDefault();
      if (e.shiftKey) { if (mode) setMode(null); return; }
      const r = rows[active];
      if (!mode && r && r.item.actions && r.item.actions.length) setMode({ kind: 'actions', item: r.item });
      return;
    }
    if (e.key === 'Backspace' && mode && !input.value) { e.preventDefault(); setMode(null); }
  }

  /* ---------- opening ---------- */

  document.addEventListener('keydown', (e) => {
    const key = e.key.toLowerCase();
    if (!e.ctrlKey || e.altKey || e.shiftKey || e.metaKey || (key !== 'k' && key !== 'p')) return;
    if (MK.dialogOpen || (MK.wizardOpen && MK.wizardOpen())) return;
    e.preventDefault();
    e.stopPropagation();
    if (isOpen()) close(); else open();
  }, true);

  MK.on('app.openPalette', () => open());
  window.addEventListener('mk-search-changed', () => { if (isOpen() && !mode) { cached = allItems(); render(); } });

  const sidebarButton = document.getElementById('sidebarSearchBtn');
  if (sidebarButton) sidebarButton.addEventListener('click', () => open());

  /** Opens the command palette, optionally with a query (">" for commands only). */
  MK.openPalette = open;
  MK.closePalette = close;
})();
