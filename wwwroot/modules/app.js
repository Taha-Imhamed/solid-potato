/* Settings view: start with Windows, app info. Host module: Modules/Core/AppModule.cs */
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
    note.className = 'status-line ' + (s.startWithWindows ? 'ok' : '');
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
    subtitle: 'Startup and app information',
    icon: 'sliders',
    order: 99,
    mount(el) {
      root = el;
      el.innerHTML = `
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
        <section class="section">
          <div class="section-head"><div><h3>About</h3></div></div>
          <div id="appInfo" class="list"></div>
        </section>`;
      el.querySelector('#appStartToggle').addEventListener('change', (e) =>
        MK.send('app.setStartWithWindows', { enabled: e.target.checked }));
    },
    onShow() { MK.send('app.get'); renderTabsCard(); }
  });

  /* ----- Hide tabs: the sidebar shows only the tabs the user keeps ----- */
  const alwaysVisible = ['dashboard', 'settings'];

  function hiddenViews() {
    return (settings && Array.isArray(settings.hiddenViews)) ? settings.hiddenViews : [];
  }

  function applyHiddenTabs() {
    const hidden = hiddenViews();
    document.querySelectorAll('#nav .nav-item').forEach((button) => {
      button.classList.toggle('hidden', hidden.includes(button.dataset.view) && !alwaysVisible.includes(button.dataset.view));
    });
    if (hidden.includes(MK.currentView)) MK.showView('dashboard');
  }

  function renderTabsCard() {
    const list = root && root.querySelector('#appTabsList');
    if (!list) return;
    const hidden = hiddenViews();
    const items = Array.from(document.querySelectorAll('#nav .nav-item'));
    list.innerHTML = items.map((button) => {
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
    }).join('');
    list.querySelectorAll('input[data-view]').forEach((input) => input.addEventListener('change', () => {
      const views = Array.from(list.querySelectorAll('input[data-view]'))
        .filter((i) => !i.checked).map((i) => i.dataset.view);
      settings = Object.assign({}, settings, { hiddenViews: views });
      applyHiddenTabs();
      MK.send('app.setHiddenViews', { views });
    }));
  }

  // Module tabs are added as their scripts load, so re-apply whenever the sidebar changes.
  new MutationObserver(() => applyHiddenTabs()).observe(document.querySelector('#nav'), { childList: true });

  MK.on('app.settings', (payload) => {
    settings = payload;
    applyHiddenTabs();
    render();
    renderTabsCard();
  });
  MK.send('app.get');
})();
