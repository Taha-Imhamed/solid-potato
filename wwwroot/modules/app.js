/* Settings view: appearance (theme), start with Windows, sidebar tabs, command palette, setup wizard,
   performance (modules on/off, lazy loading), app info. Host module: Modules/Core/AppModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  let settings = null;
  let root = null;

  function render() {
    if (!root || !settings) return;
    const s = settings;
    root.querySelector('#appStartToggle').checked = s.startWithWindows;
    root.querySelector('#appStartToggle').disabled = !s.elevated;
    const note = root.querySelector('#appStartNote');
    note.className = 'status-line ' + (!s.elevated ? 'warn' : s.startWithWindows ? 'ok' : '');
    note.innerHTML = !s.elevated
      ? MK.icon('circle-alert') + '<span>Run the app as administrator to change this.</span>'
      : !s.installed
        ? MK.icon('info') + '<span>This is a development build. Start with Windows is managed by the installed copy.</span>'
        : s.startWithWindows
          ? MK.icon('circle-check') + '<span>Starts in the tray when you sign in, with admin rights and no prompt.</span>'
          : '';
    root.querySelector('#appInfo').innerHTML = `
      <div class="list-row"><div class="list-main"><strong>Version</strong><span>${MK.escapeHtml(s.version)}</span></div></div>
      <div class="list-row"><div class="list-main"><strong>Running as administrator</strong><span>${s.elevated ? 'Yes' : 'No'}</span></div>
        <span class="badge ${s.elevated ? 'ok' : 'warn'}">${s.elevated ? 'Admin' : 'Standard'}</span></div>
      <div class="list-row"><div class="list-main"><strong>App location</strong><span class="mono">${MK.escapeHtml(s.exePath)}</span></div></div>
      <div class="list-row"><div class="list-main"><strong>Settings, icons and sounds</strong><span class="mono">${MK.escapeHtml(s.dataDirectory)}</span></div>
        <button class="btn btn-ghost small" id="appOpenData" type="button">${MK.icon('folder')}Open</button></div>`;
    root.querySelector('#appOpenData').addEventListener('click', () => MK.send('app.openDataFolder'));
  }

  MK.registerView({
    id: 'settings',
    title: 'Settings',
    subtitle: 'Appearance, startup and app information',
    icon: 'settings',
    order: 99,
    group: 'bottom',
    mount(el) {
      root = el;
      el.innerHTML = `
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="palette"></i></span>
              <div><h3>Appearance</h3><p>Light, dark, or follow the Windows app theme. You can also switch it at the bottom of the sidebar.</p></div>
            </div>
          </div>
          <div class="card-body">
            <div id="appThemePicker" class="theme-picker" role="radiogroup" aria-label="Theme">
              <button class="theme-option" type="button" role="radio" data-theme-pick="light">
                <span class="theme-preview light"><i class="tp-side"></i><i class="tp-main"><i class="tp-line" style="width:70%"></i><i class="tp-line" style="width:45%"></i><i class="tp-btn"></i></i></span>
                <span class="theme-option-label"><i data-icon="sun"></i>Light</span>
              </button>
              <button class="theme-option" type="button" role="radio" data-theme-pick="dark">
                <span class="theme-preview dark"><i class="tp-side"></i><i class="tp-main"><i class="tp-line" style="width:70%"></i><i class="tp-line" style="width:45%"></i><i class="tp-btn"></i></i></span>
                <span class="theme-option-label"><i data-icon="moon"></i>Dark</span>
              </button>
              <button class="theme-option" type="button" role="radio" data-theme-pick="system">
                <span class="theme-preview system"><i class="tp-btn l"></i><i class="tp-btn d"></i></span>
                <span class="theme-option-label"><i data-icon="monitor"></i>System</span>
              </button>
            </div>
          </div>
        </section>
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="rocket"></i></span>
              <div><h3>Start with Windows</h3><p>Open MultiKey Dashboard in the tray when you sign in.</p></div>
            </div>
            <label class="switch"><input id="appStartToggle" type="checkbox" /><span class="slider"></span></label>
          </div>
          <div class="card-body"><div id="appStartNote" class="status-line"></div></div>
        </section>
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="layout-dashboard"></i></span>
              <div><h3>Sidebar tabs</h3><p>Turn off the tabs you don't use. They keep working in the background (macro keys, alerts).</p></div>
            </div>
          </div>
          <div class="card-body"><div id="appTabsList" class="app-tabs-list"></div></div>
        </section>
        <section id="appPerfCard" class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="gauge"></i></span>
              <div><h3>Performance</h3><p>Turn off what you never use. A turned-off feature doesn't start at all, so it uses no memory or CPU.</p></div>
            </div>
            <div class="card-actions"><button class="btn btn-sm" id="appPerfRefresh" type="button"><i data-icon="refresh-cw"></i>Refresh</button></div>
          </div>
          <div class="card-body">
            <div id="appPerfStats" class="grid-4 app-perf-stats"></div>
            <div class="notice app-perf-note"><i data-icon="info"></i><div><b>Hide or turn off?</b> Hiding a tab (above) only removes it from the sidebar: its background features, like macro keys, alerts and the tray tooltip, keep running. <b>Off</b> stops the feature completely, including its macro-key actions.</div></div>
            <div class="setting-row">
              <div><strong>Load tabs only when opened</strong><span>A tab's page code loads the first time you open it. Applies the next time the window loads.</span></div>
              <label class="switch"><input id="appLazyToggle" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="setting-row">
              <div><strong>Pause background work when the window is hidden</strong><span>Features slow down their polling while the app is in the tray. Macro keys keep working.</span></div>
              <label class="switch"><input id="appPauseToggle" type="checkbox" /><span class="slider"></span></label>
            </div>
            <h5 class="app-perf-h">Features</h5>
            <div id="appPerfList" class="list app-perf-list"></div>
          </div>
        </section>
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="search"></i></span>
              <div><h3>Command palette</h3><p>Search tabs, settings, actions and apps. Press <span class="kbd">Ctrl</span> <span class="kbd">K</span> inside the app.</p></div>
            </div>
            <div class="card-actions"><button class="btn btn-sm" id="appPaletteOpen" type="button"><i data-icon="search"></i>Open</button></div>
          </div>
          <div class="card-body">
            <div class="setting-row">
              <div><strong>Global shortcut</strong><span>Opens the app with the palette from anywhere in Windows. Off by default.</span></div>
              <div class="app-hotkey">
                <button id="appHotkeyKeys" class="btn btn-sm app-hotkey-keys" type="button" title="Click, then press the new shortcut"></button>
                <label class="switch"><input id="appHotkeyToggle" type="checkbox" /><span class="slider"></span></label>
              </div>
            </div>
            <div id="appHotkeyNote" class="status-line"></div>
          </div>
        </section>
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="wand"></i></span>
              <div><h3>Setup wizard</h3><p>Theme, keyboards, headset, tabs and startup, step by step.</p></div>
            </div>
            <div class="card-actions"><button class="btn btn-sm" id="appWizardRun" type="button"><i data-icon="wand"></i>Run setup again</button></div>
          </div>
        </section>
        <section class="section">
          <div class="section-head"><div><h3>About</h3></div></div>
          <div id="appInfo" class="list"></div>
        </section>`;
      el.querySelector('#appStartToggle').addEventListener('change', (e) =>
        MK.send('app.setStartWithWindows', { enabled: e.target.checked }));
      el.querySelectorAll('[data-theme-pick]').forEach((button) =>
        button.addEventListener('click', () => MK.setTheme(button.dataset.themePick)));
      renderThemePicker();
      wireExtras(el);
    },
    onShow() { MK.send('app.get'); MK.send('app.getModules'); renderTabsCard(); renderThemePicker(); },
    onHide() { stopHotkeyRecording(); }
  });

  /* ----- Command palette, setup wizard, performance ----- */

  let modulesInfo = null;
  let recordingHotkey = false;

  function wireExtras(el) {
    el.querySelector('#appPaletteOpen').addEventListener('click', () => MK.openPalette && MK.openPalette());
    el.querySelector('#appWizardRun').addEventListener('click', () => MK.openWizard && MK.openWizard());
    el.querySelector('#appPerfRefresh').addEventListener('click', () => MK.send('app.getModules'));
    el.querySelector('#appLazyToggle').addEventListener('change', (e) => {
      MK.send('app.setLazyLoad', { enabled: e.target.checked });
      MK.toast(e.target.checked ? 'Tabs load when first opened, from the next start.' : 'Every tab loads at start, from the next start.', 'success');
    });
    el.querySelector('#appPauseToggle').addEventListener('change', (e) => MK.send('app.setPauseWhenHidden', { enabled: e.target.checked }));
    el.querySelector('#appHotkeyToggle').addEventListener('change', (e) => {
      const keys = settings && settings.paletteHotkey ? settings.paletteHotkey.keys : '';
      MK.send('app.setPaletteHotkey', { enabled: e.target.checked, keys });
    });
    const keysButton = el.querySelector('#appHotkeyKeys');
    keysButton.addEventListener('click', () => {
      recordingHotkey = !recordingHotkey;
      renderHotkey();
    });
    keysButton.addEventListener('keydown', onHotkeyKey);
    keysButton.addEventListener('blur', stopHotkeyRecording);
  }

  function stopHotkeyRecording() {
    if (!recordingHotkey) return;
    recordingHotkey = false;
    renderHotkey();
  }

  function onHotkeyKey(e) {
    if (!recordingHotkey) return;
    if (['Control', 'Shift', 'Alt', 'Meta'].includes(e.key)) { e.preventDefault(); return; }
    e.preventDefault();
    e.stopPropagation();
    if (e.key === 'Escape') { stopHotkeyRecording(); return; }
    const parts = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.altKey) parts.push('Alt');
    if (e.shiftKey) parts.push('Shift');
    if (e.metaKey) parts.push('Win');
    const named = { ' ': 'Space', ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right' };
    parts.push(named[e.key] || (e.key.length === 1 ? e.key.toUpperCase() : e.key));
    recordingHotkey = false;
    MK.send('app.setPaletteHotkey', { enabled: true, keys: parts.join('+') });
  }

  function renderHotkey() {
    if (!root || !settings) return;
    const h = settings.paletteHotkey || { enabled: false, keys: 'Ctrl+Alt+K' };
    const button = root.querySelector('#appHotkeyKeys');
    button.classList.toggle('recording', recordingHotkey);
    button.innerHTML = recordingHotkey
      ? 'Press the new shortcut...'
      : String(h.keys || '').split('+').map((k) => `<span class="kbd">${MK.escapeHtml(k)}</span>`).join('');
    button.setAttribute('aria-label', recordingHotkey ? 'Recording: press the new shortcut, or Escape to cancel' : `Change the global shortcut, now ${h.keys}`);
    root.querySelector('#appHotkeyToggle').checked = Boolean(h.enabled);
    const note = root.querySelector('#appHotkeyNote');
    note.className = 'status-line ' + (h.enabled ? (h.error ? 'err' : h.registered ? 'ok' : '') : '');
    note.innerHTML = !h.enabled ? ''
      : h.error ? MK.icon('circle-alert') + `<span>${MK.escapeHtml(h.error)}</span>`
        : h.registered ? MK.icon('circle-check') + `<span>${MK.escapeHtml(h.keys)} opens the palette from anywhere. Also in the tray menu: Search.</span>` : '';
  }

  const fmtMB = (bytes) => (bytes / 1048576).toFixed(bytes >= 1048576 * 100 ? 0 : 1) + ' MB';

  function renderPerf() {
    if (!root || !settings) return;
    root.querySelector('#appLazyToggle').checked = settings.lazyLoad !== false;
    root.querySelector('#appPauseToggle').checked = Boolean(settings.pauseWhenHidden);
    const info = modulesInfo;
    const stats = root.querySelector('#appPerfStats');
    const list = root.querySelector('#appPerfList');
    if (!info) {
      stats.innerHTML = '<div class="skeleton" style="height:76px"></div>'.repeat(4);
      list.innerHTML = '';
      return;
    }
    const page = {};
    (MK.listModules ? MK.listModules() : []).forEach((m) => { page[m.id] = m; });
    const running = info.modules.filter((m) => m.state === 'running').length;
    const marks = (info.startup && info.startup.marks) || {};
    const startup = info.startup && info.startup.pageReadyMs ? (info.startup.pageReadyMs / 1000).toFixed(1) + ' s' : '-';
    const loadedTabs = Object.values(page).filter((m) => m.loaded).length;
    const tile = (iconName, label, value, sub) => `<div class="stat-tile"><div class="stat-label"><i data-icon="${iconName}"></i>${label}</div><div class="stat-value">${value}</div><div class="stat-sub">${sub}</div></div>`;
    stats.innerHTML = [
      tile('cpu', 'App memory', fmtMB(info.memory.appWorkingSet), `${fmtMB(info.memory.managed)} managed`),
      tile('monitor', 'Page memory', fmtMB(info.memory.webView), `${info.memory.webViewProcesses} WebView2 processes`),
      tile('clock', 'Startup', startup, marks.eagerLoaded ? `Page ready in ${(marks.eagerLoaded / 1000).toFixed(1)} s` : 'Process start to page ready'),
      tile('layers', 'Running', `${running} / ${info.modules.length}`, `${loadedTabs} of ${Object.keys(page).length} tab scripts loaded`)
    ].join('');
    MK.hydrate(stats);

    const locked = [
      { name: 'Keyboard interception', icon: 'keyboard', text: 'Tells your keyboards apart and runs macro keys.' },
      { name: 'Audio basics', icon: 'audio-lines', text: 'Outputs, headsets, mic monitoring and the soundboard.' }
    ];
    const rows = info.modules.slice().sort((a, b) => (a.locked === b.locked ? 0 : a.locked ? -1 : 1) || a.id.localeCompare(b.id)).map((m) => {
      const p = page[m.id];
      const manifest = (p && p.manifest) || {};
      const view = MK.listViews().find((v) => v.module === m.id);
      const name = manifest.title || (manifest.view && manifest.view.title) || (view && view.title) || m.id;
      const iconName = manifest.icon || (manifest.view && manifest.view.icon) || (view && view.icon) || 'box';
      const description = manifest.description || (view && view.subtitle) || '';
      const hints = [];
      if (m.state === 'running') hints.push(`Started in ${m.startMs < 1 ? '<1' : Math.round(m.startMs)} ms`, `${MK.formatBytes(m.startAllocBytes)} at start`);
      if (p) hints.push(p.disabled ? 'Page code not loaded' : p.loaded ? (p.eager ? 'Page code loaded at start' : `Page code loaded in ${p.loadMs} ms`) : 'Page code loads when opened');
      if (view && view.hidden) hints.push('Tab hidden');
      const badge = m.locked ? '<span class="badge">Always on</span>'
        : m.state === 'failed' ? `<span class="badge bad" title="${MK.escapeHtml(m.error || '')}">Failed</span>` : '';
      return `<div class="list-row app-perf-row${m.state === 'off' ? ' off' : ''}">
          <span class="list-icon">${MK.icon(iconName)}</span>
          <span class="list-main"><strong>${MK.escapeHtml(name)}</strong><span>${MK.escapeHtml(description)}</span>
            <span class="app-perf-hints">${hints.map((h) => `<span>${MK.escapeHtml(h)}</span>`).join('')}</span></span>
          ${badge}
          <label class="switch" title="${m.locked ? 'Always on' : m.state === 'off' ? 'Turn on' : 'Turn off'}"><input type="checkbox" data-module="${MK.escapeHtml(m.id)}" aria-label="${MK.escapeHtml(name)}" ${m.state !== 'off' ? 'checked' : ''} ${m.locked ? 'disabled' : ''} /><span class="slider"></span></label>
        </div>`;
    });
    list.innerHTML = locked.map((l) => `<div class="list-row app-perf-row">
        <span class="list-icon">${MK.icon(l.icon)}</span>
        <span class="list-main"><strong>${l.name}</strong><span>${l.text}</span></span>
        <span class="badge">Always on</span>
        <label class="switch"><input type="checkbox" checked disabled aria-label="${l.name}" /><span class="slider"></span></label>
      </div>`).join('') + rows.join('');
    list.querySelectorAll('input[data-module]').forEach((input) => input.addEventListener('change', () => {
      input.disabled = true;
      MK.send('app.setModuleEnabled', { id: input.dataset.module, enabled: input.checked });
    }));
  }

  MK.on('app.modules', (payload) => {
    modulesInfo = payload;
    renderPerf();
  });
  window.addEventListener('mk-module-loaded', () => { if (MK.currentView === 'settings') renderPerf(); });

  /* ----- Appearance ----- */
  function renderThemePicker() {
    if (!root) return;
    const mode = MK.theme.mode;
    root.querySelectorAll('[data-theme-pick]').forEach((button) => {
      const on = button.dataset.themePick === mode;
      button.classList.toggle('active', on);
      button.setAttribute('aria-checked', String(on));
    });
  }
  window.addEventListener('mk-theme', renderThemePicker);

  /* ----- Hide tabs: the sidebar shows only the tabs the user keeps ----- */
  const alwaysVisible = ['dashboard', 'settings'];

  function hiddenViews() {
    return (settings && Array.isArray(settings.hiddenViews)) ? settings.hiddenViews : [];
  }

  function applyHiddenTabs() {
    const hidden = hiddenViews();
    document.querySelectorAll('.sidebar .nav-item').forEach((button) => {
      button.classList.toggle('hidden', hidden.includes(button.dataset.view) && !alwaysVisible.includes(button.dataset.view));
    });
    if (hidden.includes(MK.currentView)) MK.showView('dashboard');
  }

  function renderTabsCard() {
    const list = root && root.querySelector('#appTabsList');
    if (!list) return;
    const hidden = hiddenViews();
    const row = (button) => {
      const id = button.dataset.view;
      const label = button.querySelector('span') ? button.querySelector('span').textContent : id;
      const svg = button.querySelector('svg') ? button.querySelector('svg').outerHTML : MK.icon('box');
      const locked = alwaysVisible.includes(id);
      return `<label class="app-tab-row${locked ? ' locked' : ''}">
          <span class="app-tab-icon">${svg}</span>
          <span class="app-tab-name">${MK.escapeHtml(label)}</span>
          ${locked ? '<span class="badge">Always shown</span>' : ''}
          <span class="switch"><input type="checkbox" data-view="${MK.escapeHtml(id)}" ${hidden.includes(id) ? '' : 'checked'} ${locked ? 'disabled' : ''} /><span class="slider"></span></span>
        </label>`;
    };
    // One block per sidebar section: main tabs, then each labelled group (Apps, ...), then the footer.
    const sections = [{ label: 'Main', items: Array.from(document.querySelectorAll('#navMain .nav-item')) }];
    document.querySelectorAll('#nav .nav-group').forEach((group) => {
      const label = group.querySelector('.nav-label');
      sections.push({ label: label ? label.textContent : group.dataset.group, items: Array.from(group.querySelectorAll('.nav-item')) });
    });
    sections.push({ label: 'Footer', items: Array.from(document.querySelectorAll('#navBottom .nav-item')) });
    const shown = sections.filter((section) => section.items.length);
    list.classList.remove('app-tabs-list');
    list.innerHTML = shown.map((section) => `<div class="app-tabs-group">
        ${shown.length > 1 ? `<h5>${MK.escapeHtml(section.label)}</h5>` : ''}
        <div class="app-tabs-list">${section.items.map(row).join('')}</div>
      </div>`).join('');
    list.querySelectorAll('input[data-view]').forEach((input) => input.addEventListener('change', () => {
      const views = Array.from(list.querySelectorAll('input[data-view]'))
        .filter((i) => !i.checked).map((i) => i.dataset.view);
      settings = Object.assign({}, settings, { hiddenViews: views });
      applyHiddenTabs();
      MK.send('app.setHiddenViews', { views });
    }));
  }

  // Module tabs are added as their scripts load (also inside nav groups), so re-apply whenever the sidebar changes.
  const navObserver = new MutationObserver((records) => {
    if (records.some((r) => Array.from(r.addedNodes).some((n) => n.nodeType === 1 && (n.matches('.nav-item, .nav-group') || n.querySelector('.nav-item'))))) applyHiddenTabs();
  });
  navObserver.observe(document.querySelector('#nav'), { childList: true, subtree: true });
  navObserver.observe(document.querySelector('#navBottom'), { childList: true });

  MK.on('app.settings', (payload) => {
    settings = payload;
    applyHiddenTabs();
    render();
    renderTabsCard();
    renderHotkey();
    renderPerf();
  });
  MK.send('app.get');
})();
