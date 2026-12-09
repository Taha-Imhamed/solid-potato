/* System view: live stats, temperatures, top apps, quick toggles, displays, startup apps, installed apps
   (uninstaller), services, cleanup, usage alerts, battery health and the overlay.
   Host module: Modules/SystemTools/SystemModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  /* ---------- Icons (Lucide, ISC licence) ---------- */
  MK.addIcons({
    'gauge': '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
    'activity': '<path d="M22 12h-2.48a2 2 0 0 0-1.93 1.46l-2.35 8.36a.25.25 0 0 1-.48 0L9.24 2.18a.25.25 0 0 0-.48 0l-2.35 8.36A2 2 0 0 1 4.49 12H2"/>',
    'cpu': '<rect width="16" height="16" x="4" y="4" rx="2"/><rect width="6" height="6" x="9" y="9" rx="1"/><path d="M15 2v2"/><path d="M15 20v2"/><path d="M2 15h2"/><path d="M2 9h2"/><path d="M20 15h2"/><path d="M20 9h2"/><path d="M9 2v2"/><path d="M9 20v2"/>',
    'memory-stick': '<path d="M6 19v-3"/><path d="M10 19v-3"/><path d="M14 19v-3"/><path d="M18 19v-3"/><path d="M8 11V9"/><path d="M16 11V9"/><path d="M12 11V9"/><path d="M2 15h20"/><path d="M2 7a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v1.1a2 2 0 0 0 0 3.837V17a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2v-5.1a2 2 0 0 0 0-3.837Z"/>',
    'hard-drive': '<line x1="22" x2="2" y1="12" y2="12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><line x1="6" x2="6.01" y1="16" y2="16"/><line x1="10" x2="10.01" y1="16" y2="16"/>',
    'thermometer': '<path d="M14 4v10.54a4 4 0 1 1-4 0V4a2 2 0 0 1 4 0Z"/>',
    'moon': '<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/>',
    'sun': '<circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/>',
    'sun-dim': '<circle cx="12" cy="12" r="4"/><path d="M12 4h.01"/><path d="M20 12h.01"/><path d="M12 20h.01"/><path d="M4 12h.01"/><path d="M17.657 6.343h.01"/><path d="M17.657 17.657h.01"/><path d="M6.343 17.657h.01"/><path d="M6.343 6.343h.01"/>',
    'sunset': '<path d="M12 10V2"/><path d="m4.93 10.93 1.41 1.41"/><path d="M2 18h2"/><path d="M20 18h2"/><path d="m19.07 10.93-1.41 1.41"/><path d="M22 22H2"/><path d="m16 6-4 4-4-4"/><path d="M16 18a4 4 0 0 0-8 0"/>',
    'power': '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
    'lock': '<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
    'wifi': '<path d="M12 20h.01"/><path d="M2 8.82a15 15 0 0 1 20 0"/><path d="M5 12.859a10 10 0 0 1 14 0"/><path d="M8.5 16.429a5 5 0 0 1 7 0"/>',
    'bluetooth': '<path d="m7 7 10 10-5 5V2l5 5L7 17"/>',
    'trash-2': '<path d="M3 6h18"/><path d="M19 6v14c0 1-1 2-2 2H7c-1 0-2-1-2-2V6"/><path d="M8 6V4c0-1 1-2 2-2h4c1 0 2 1 2 2v2"/><line x1="10" x2="10" y1="11" y2="17"/><line x1="14" x2="14" y1="11" y2="17"/>',
    'arrow-down': '<path d="M12 5v14"/><path d="m19 12-7 7-7-7"/>',
    'arrow-up': '<path d="m5 12 7-7 7 7"/><path d="M12 19V5"/>',
    'network': '<rect x="16" y="16" width="6" height="6" rx="1"/><rect x="2" y="16" width="6" height="6" rx="1"/><rect x="9" y="2" width="6" height="6" rx="1"/><path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/><path d="M12 12V8"/>',
    'layers': '<path d="m12.83 2.18a2 2 0 0 0-1.66 0L2.6 6.08a1 1 0 0 0 0 1.83l8.58 3.91a2 2 0 0 0 1.66 0l8.58-3.9a1 1 0 0 0 0-1.83Z"/><path d="m22 17.65-9.17 4.16a2 2 0 0 1-1.66 0L2 17.65"/><path d="m22 12.65-9.17 4.16a2 2 0 0 1-1.66 0L2 12.65"/>',
    'contrast': '<circle cx="12" cy="12" r="10"/><path d="M12 18a6 6 0 0 0 0-12v12z"/>',
    'leaf': '<path d="M11 20A7 7 0 0 1 9.8 6.1C15.5 5 17 4.48 19 2c1 2 2 4.18 2 8 0 5.5-4.78 10-10 10Z"/><path d="M2 21c0-3 1.85-5.36 5.08-6C9.5 14.52 12 13 13 12"/>',
    'scale': '<path d="m16 16 3-8 3 8c-.87.65-1.92 1-3 1s-2.13-.35-3-1Z"/><path d="m2 16 3-8 3 8c-.87.65-1.92 1-3 1s-2.13-.35-3-1Z"/><path d="M7 21h10"/><path d="M12 3v18"/><path d="M3 7h2c2 0 5-1 7-2 2 1 5 2 7 2h2"/>',
    'shield': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/>',
    'circuit-board': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M11 9h4a2 2 0 0 0 2-2V3"/><circle cx="9" cy="9" r="2"/><path d="M7 21v-4a2 2 0 0 1 2-2h4"/><circle cx="15" cy="15" r="2"/>',
    'panel-left': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M9 3v18"/>',
    'search': '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    'brush': '<path d="m9.06 11.9 8.07-8.06a2.85 2.85 0 1 1 4.03 4.03l-8.06 8.08"/><path d="M7.07 14.94c-1.66 0-3 1.35-3 3.02 0 1.33-2.5 1.52-2 2.02 1.08 1.1 2.49 2.02 4 2.02 2.2 0 4-1.8 4-4.04a3.01 3.01 0 0 0-3-3.02z"/>',
    'message-square': '<path d="M21 15a2 2 0 0 1-2 2H7l-4 4V5a2 2 0 0 1 2-2h14a2 2 0 0 1 2 2z"/>',
    'monitor-up': '<path d="m9 10 3-3 3 3"/><path d="M12 13V7"/><rect width="20" height="14" x="2" y="3" rx="2"/><path d="M12 17v4"/><path d="M8 21h8"/>',
    'cog': '<path d="M12 20a8 8 0 1 0 0-16 8 8 0 0 0 0 16Z"/><path d="M12 14a2 2 0 1 0 0-4 2 2 0 0 0 0 4Z"/><path d="M12 2v2"/><path d="M12 22v-2"/><path d="m17 20.66-1-1.73"/><path d="M11 10.27 7 3.34"/><path d="m20.66 17-1.73-1"/><path d="m3.34 7 1.73 1"/><path d="M14 12h8"/><path d="M2 12h2"/><path d="m20.66 7-1.73 1"/><path d="m3.34 17 1.73-1"/><path d="m17 3.34-1 1.73"/><path d="m11 13.73-4 6.93"/>',
    'package': '<path d="M11 21.73a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73z"/><path d="M12 22V12"/><path d="m3.3 7 7.703 4.734a2 2 0 0 0 1.994 0L20.7 7"/><path d="m7.5 4.27 9 5.15"/>',
    'battery': '<rect width="16" height="10" x="2" y="7" rx="2" ry="2"/><line x1="22" x2="22" y1="11" y2="13"/>',
    'battery-charging': '<path d="M15 7h1a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2h-2"/><path d="M6 7H4a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h1"/><path d="m11 7-3 5h4l-3 5"/><line x1="22" x2="22" y1="11" y2="13"/>',
    'bell-ring': '<path d="M10.268 21a2 2 0 0 0 3.464 0"/><path d="M22 8c0-2.3-.8-4.3-2-6"/><path d="M3.262 15.326A1 1 0 0 0 4 17h16a1 1 0 0 0 .74-1.673C19.41 13.956 18 12.499 18 8A6 6 0 0 0 6 8c0 4.499-1.411 5.956-2.738 7.326"/><path d="M4 2C2.8 3.7 2 5.7 2 8"/>',
    'shopping-bag': '<path d="M6 2 3 6v14a2 2 0 0 0 2 2h14a2 2 0 0 0 2-2V6l-3-4Z"/><path d="M3 6h18"/><path d="M16 10a4 4 0 0 1-8 0"/>',
    'user': '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
    'users': '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/>',
    'heart-pulse': '<path d="M19 14c1.49-1.46 3-3.21 3-5.5A5.5 5.5 0 0 0 16.5 3c-1.76 0-3 .5-4.5 2-1.5-1.5-2.74-2-4.5-2A5.5 5.5 0 0 0 2 8.5c0 2.3 1.5 4.05 3 5.5l7 7Z"/><path d="M3.22 12H9.5l.5-1 2 4.5 2-7 1.5 3.5h5.27"/>',
    'rotate-cw': '<path d="M21 12a9 9 0 1 1-9-9c2.52 0 4.93 1 6.74 2.74L21 8"/><path d="M21 3v5h-5"/>',
    'plug-zap': '<path d="M6.3 20.3a2.4 2.4 0 0 0 3.4 0L12 18l-6-6-2.3 2.3a2.4 2.4 0 0 0 0 3.4Z"/><path d="m2 22 3-3"/><path d="M7.5 13.5 10 11"/><path d="M10.5 16.5 13 14"/><path d="m18 3-4 4h6l-4 4"/>',
    'chevron-down': '<path d="m6 9 6 6 6-6"/>'
  });

  /* ---------- State ---------- */
  const HISTORY = 60;
  const hist = { cpu: [], gpu: [], ram: [], net: [] };
  let root = null;
  let settings = null;
  let elevated = false;
  let fpsInfo = { status: 'off' };
  let tab = localStorage.getItem('sys.tab') || 'overview';
  let appsTab = localStorage.getItem('sys.appsTab') || 'cpu';
  let lastStats = null;
  let lastDrives = null;
  let controls = null;
  let monitors = null;
  let startup = null;
  let scan = null;
  let scanning = false;
  let cleaning = false;
  let lastClean = null;
  const loaded = { controls: false, startup: false, cleanup: false, apps: false, services: false };
  // Installed apps
  let apps = null;
  let appsQuery = '';
  let appsKind = localStorage.getItem('sys.appsKind') || 'all';
  let appsSort = localStorage.getItem('sys.appsSort') || 'name';
  const uninstalling = new Set();
  // Services
  let services = null;
  let svcQuery = '';
  let svcFilter = localStorage.getItem('sys.svcFilter') || 'all';
  const svcPending = new Map();
  const svcOpen = new Set();
  // Alerts + battery
  let alertStatus = null;
  let alertDrives = null;
  let battery = null;
  let batteryTimer = 0;
  const appRows = new Map();
  let widget = null;

  const fmtPct = (v) => `${Math.round(Number(v) || 0)}`;
  const gb = (b) => (Number(b) || 0) / 1073741824;
  const fmtRate = (bps) => MK.formatBytes(bps, (bps || 0) >= 10 * 1048576 ? 0 : 1) + '/s';
  const tempClass = (t) => (t >= 85 ? 'bad' : t >= 70 ? 'warn' : '');
  const $ = (sel) => (root ? root.querySelector(sel) : null);
  const isVisible = () => MK.currentView === 'system' && !document.hidden;

  function sendWatch() {
    MK.send('system.watch', { view: isVisible(), widget: Boolean(settings && settings.sidebarWidget) && !document.hidden });
  }

  /* ---------- Markup ---------- */
  const TABS = [
    { id: 'overview', label: 'Overview', icon: 'activity' },
    { id: 'controls', label: 'Controls', icon: 'sliders' },
    { id: 'startup', label: 'Startup', icon: 'rocket' },
    { id: 'apps', label: 'Apps', icon: 'package' },
    { id: 'services', label: 'Services', icon: 'cog' },
    { id: 'cleanup', label: 'Cleanup', icon: 'brush' },
    { id: 'alerts', label: 'Alerts', icon: 'bell' },
    { id: 'battery', label: 'Battery', icon: 'battery' },
    { id: 'overlay', label: 'Overlay', icon: 'layers' }
  ];

  function tile(kind, icon, label) {
    return `
      <div class="stat-tile sys-tile ${kind}">
        <div class="sys-tile-head">
          <div class="stat-label"><i data-icon="${icon}"></i>${label}</div>
          <span class="sys-tile-badge" data-f="${kind}-badge"></span>
        </div>
        <div class="stat-value" data-f="${kind}-value">--</div>
        <div class="stat-sub" data-f="${kind}-sub">&nbsp;</div>
        <svg class="sys-spark" viewBox="0 0 100 40" preserveAspectRatio="none" aria-hidden="true">
          <path class="area" data-f="${kind}-area" d=""></path><path class="line" data-f="${kind}-line" d=""></path>
        </svg>
      </div>`;
  }

  function cardHead(icon, title, sub, right = '') {
    return `
      <div class="card-head sys-card-head-tight">
        <div class="card-title">
          <span class="card-icon"><i data-icon="${icon}"></i></span>
          <div><h3>${title}</h3>${sub ? `<p>${sub}</p>` : ''}</div>
        </div>
        ${right}
      </div>`;
  }

  function markup() {
    return `
      <div class="sys-toolbar">
        <div class="tabs-inline" id="sysTabs">
          ${TABS.map((t) => `<button type="button" data-tab="${t.id}"><i data-icon="${t.icon}"></i>${t.label}</button>`).join('')}
        </div>
        <div class="sys-toolbar-right"><span id="sysElevBadge" class="badge"></span></div>
      </div>

      <div class="sys-pane" data-pane="overview">
        <div class="grid-4">
          ${tile('cpu', 'cpu', 'Processor')}
          ${tile('gpu', 'circuit-board', 'Graphics')}
          ${tile('ram', 'memory-stick', 'Memory')}
          ${tile('net', 'network', 'Network')}
        </div>

        <div class="grid-2 sys-gap sys-cards">
          <div class="stack sys-col">
            <section class="card">
              ${cardHead('thermometer', 'Temperatures', 'Live sensor readings', '<span id="sysTempBadge" class="badge"></span>')}
              <div class="card-body sys-card-body-tight" id="sysTemps">
                <div class="sys-loading"><span class="spinner"></span>Reading sensors…</div>
              </div>
            </section>
            <section class="card">
              ${cardHead('app-window', 'Top apps', '<span id="sysAppsSub">Apps using the most resources</span>',
                `<div class="tabs-inline" id="sysAppsTabs"><button type="button" data-apps="cpu">CPU</button><button type="button" data-apps="mem">Memory</button></div>`)}
              <div class="sys-apps-head"><span></span><span>App</span><span>CPU</span><span>Memory</span><span></span></div>
              <div class="sys-apps" id="sysApps"><div class="list-empty">Measuring…</div></div>
            </section>
          </div>
          <div class="stack sys-col">
            <section class="card">
              ${cardHead('cpu', 'Processor and disk', 'Usage of every logical processor', '<span id="sysCoreCount" class="badge"></span>')}
              <div class="card-body sys-card-body-tight" style="padding-top:14px">
                <div class="sys-kv">
                  <div><span>Speed</span><b data-f="kv-speed">--</b></div>
                  <div><span>Disk active</span><b data-f="kv-disk">--</b></div>
                  <div><span>Disk read / write</span><b data-f="kv-io">--</b></div>
                </div>
                <div class="sys-cores" id="sysCores"></div>
                <p class="hint hidden" id="sysCoresOff" style="margin-top:12px">Per-core bars are off. Turn them on in <b>Overlay → Display options</b>.</p>
              </div>
            </section>
            <section class="card">
              ${cardHead('hard-drive', 'Storage', 'Space on each drive', '')}
              <div class="card-body sys-card-body-tight" id="sysDrives"><div class="list-empty">Reading drives…</div></div>
            </section>
          </div>
        </div>
      </div>

      <div class="sys-pane" data-pane="controls">
        <section class="section">
          <div class="section-head">
            <div><h3>Quick toggles</h3><p class="section-sub">Each one can also run from a macro key: hover a tile and click the keyboard button.</p></div>
            <button class="btn btn-ghost small" type="button" id="sysCtlRefresh"><i data-icon="refresh-cw"></i>Refresh</button>
          </div>
          <div class="sys-toggles" id="sysToggles"></div>
        </section>
        <div class="grid-2 sys-cards section">
          <section class="card">
            ${cardHead('zap', 'Power plan', 'How Windows balances speed and energy use', '')}
            <div class="card-body" id="sysPlans"><div class="sys-loading"><span class="spinner"></span>Reading power plans…</div></div>
          </section>
          <section class="card">
            ${cardHead('monitor', 'Displays', 'Brightness and contrast per monitor',
              '<button class="btn btn-ghost small" type="button" id="sysMonRefresh"><i data-icon="refresh-cw"></i>Rescan</button>')}
            <div class="card-body" id="sysMonitors"><div class="sys-loading"><span class="spinner"></span>Asking monitors over DDC/CI…</div></div>
          </section>
        </div>
      </div>

      <div class="sys-pane" data-pane="startup">
        <section class="section">
          <div class="section-head">
            <div><h3>Startup apps</h3><p class="section-sub" id="sysStartupSub">Apps that start when you sign in. Turning one off works like Task Manager: nothing is deleted.</p></div>
            <button class="btn btn-ghost small" type="button" id="sysStartupRefresh"><i data-icon="refresh-cw"></i>Refresh</button>
          </div>
          <div id="sysStartupNote"></div>
          <div class="list sys-startup" id="sysStartup"><div class="list-empty"><span class="spinner" style="display:inline-block;vertical-align:middle;margin-right:8px"></span>Reading startup entries…</div></div>
        </section>
      </div>

      <div class="sys-pane" data-pane="apps">
        <section class="section">
          <div class="section-head">
            <div><h3>Installed apps</h3><p class="section-sub" id="sysAppsSum">Desktop programs and Microsoft Store apps. Uninstall runs the app's own uninstaller.</p></div>
            <div class="row">
              <button class="btn btn-ghost small" type="button" data-settings="apps"><i data-icon="external-link"></i>Windows settings</button>
              <button class="btn btn-ghost small" type="button" id="sysAppsRefresh"><i data-icon="refresh-cw"></i>Refresh</button>
            </div>
          </div>
          <div class="sys-filterbar">
            <div class="sys-search"><i data-icon="search"></i><input class="text-input" id="sysAppsSearch" type="search" placeholder="Search by name or publisher" spellcheck="false" /></div>
            <div class="tabs-inline" id="sysAppsKind"><button type="button" data-kind="all">All</button><button type="button" data-kind="win32">Desktop</button><button type="button" data-kind="store">Store</button></div>
            <select class="select sys-sort" id="sysAppsSort" title="Sort">
              <option value="name">Name</option><option value="size">Size</option><option value="date">Install date</option><option value="publisher">Publisher</option>
            </select>
          </div>
          <div class="list sys-applist" id="sysAppList"><div class="list-empty"><span class="spinner sys-inline-spin"></span>Reading installed apps…</div></div>
        </section>
      </div>

      <div class="sys-pane" data-pane="services">
        <section class="section">
          <div class="section-head">
            <div><h3>Services</h3><p class="section-sub" id="sysSvcSum">Background services Windows and apps run.</p></div>
            <div class="row">
              <button class="btn btn-ghost small" type="button" data-settings="services"><i data-icon="external-link"></i>services.msc</button>
              <button class="btn btn-ghost small" type="button" id="sysSvcRefresh"><i data-icon="refresh-cw"></i>Refresh</button>
            </div>
          </div>
          <div id="sysSvcNote"></div>
          <div class="sys-filterbar">
            <div class="sys-search"><i data-icon="search"></i><input class="text-input" id="sysSvcSearch" type="search" placeholder="Search services" spellcheck="false" /></div>
            <div class="tabs-inline" id="sysSvcFilter"><button type="button" data-f="all">All</button><button type="button" data-f="running">Running</button><button type="button" data-f="stopped">Stopped</button><button type="button" data-f="auto">Automatic</button></div>
          </div>
          <div class="list sys-svclist" id="sysSvcList"><div class="list-empty"><span class="spinner sys-inline-spin"></span>Reading services…</div></div>
        </section>
      </div>

      <div class="sys-pane" data-pane="alerts">
        <section class="card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="bell-ring"></i></span>
              <div><h3>Usage alerts</h3><p>Get a notification when the PC runs hot, busy or low on space for a while.</p></div>
            </div>
            <div class="row">
              <button class="btn btn-ghost small" type="button" id="sysAlertTest"><i data-icon="bell"></i>Send a test</button>
              <label class="switch" title="Turn all alerts on or off"><input id="sysAlertsOn" type="checkbox" /><span class="slider"></span></label>
            </div>
          </div>
          <div class="sys-alert-head"><span></span><span>Watch</span><span>Now</span><span>Limit</span><span>Held for</span><span>Status</span></div>
          <div id="sysAlertRows"></div>
          <div class="sys-alert-foot">
            <label class="sys-inline-field"><span>Cooldown</span><input class="text-input sys-num" type="number" min="1" max="1440" step="1" data-alert-global="cooldownMinutes" /><em>min between repeats</em></label>
            <label class="sys-inline-field"><span>Windows notification</span><label class="switch"><input type="checkbox" data-alert-global="trayNotify" /><span class="slider"></span></label></label>
            <p class="hint" id="sysAlertHint"></p>
          </div>
        </section>
        <section class="card sys-gap">
          ${cardHead('clock', 'Recent alerts', 'Since the app started', '<button class="btn btn-ghost small" type="button" id="sysAlertClear"><i data-icon="trash-2"></i>Clear</button>')}
          <div class="card-body sys-card-body-tight" id="sysAlertHistory"></div>
        </section>
      </div>

      <div class="sys-pane" data-pane="battery">
        <div id="sysBattery"><div class="sys-loading"><span class="spinner"></span>Reading battery…</div></div>
      </div>

      <div class="sys-pane" data-pane="cleanup">
        <section class="card">
          <div class="sys-clean-total">
            <span class="card-icon"><i data-icon="brush"></i></span>
            <div>
              <b id="sysCleanTotal">--</b>
              <p id="sysCleanTotalSub">Scan to see how much space you can free.</p>
            </div>
            <div class="row">
              <button class="btn btn-ghost" type="button" id="sysScanBtn"><i data-icon="search"></i>Scan</button>
              <button class="btn btn-primary" type="button" id="sysCleanBtn" disabled><i data-icon="trash-2"></i>Clean selected</button>
            </div>
          </div>
          <div id="sysCleanRows"></div>
          <div class="sys-clean-foot">
            <div id="sysCleanStatus" class="status-line"></div>
            <p class="hint" style="margin-top:8px">Files changed in the last 24 hours and files in use are skipped. Links inside temp folders are never followed.</p>
          </div>
        </section>
      </div>

      <div class="sys-pane" data-pane="overlay">
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="layers"></i></span>
              <div><h3>Game overlay</h3><p>A small always-on-top panel with temperatures, usage and FPS. Clicks go straight through it.</p></div>
            </div>
            <div class="row">
              <button class="btn btn-ghost small" type="button" id="sysOverlayBind"><i data-icon="keyboard"></i>Bind to key</button>
              <label class="switch" title="Show the overlay"><input id="sysOverlayOn" type="checkbox" /><span class="slider"></span></label>
            </div>
          </div>
          <div class="card-body">
            <div class="sys-overlay-grid">
              <div>
                <span class="field-label">Position</span>
                <div class="sys-screen" id="sysScreen" style="margin-top:8px">
                  ${['top-left', 'top-right', 'bottom-left', 'bottom-right'].map((p) => `
                    <button type="button" class="sys-corner" data-pos="${p}" title="${p.replace('-', ' ')}">
                      <span class="sys-mini"><div><b>CPU</b>12% 48°</div><div><b>GPU</b>30% 55°</div><div><b>RAM</b>8.1/16</div><div><b>FPS</b>144</div></span>
                    </button>`).join('')}
                </div>
                <div class="sys-range-row"><span>Opacity</span><input id="sysOpacity" class="range" type="range" min="20" max="100" step="5" /><span class="range-value" id="sysOpacityVal"></span></div>
                <div class="sys-range-row"><span>Size</span><input id="sysScale" class="range" type="range" min="80" max="160" step="10" /><span class="range-value" id="sysScaleVal"></span></div>
              </div>
              <div>
                <span class="field-label">Show</span>
                <div style="margin-top:4px">
                  ${[['showCpu', 'cpu', 'CPU usage and temperature'], ['showGpu', 'circuit-board', 'GPU usage and temperature'], ['showRam', 'memory-stick', 'Memory in use'], ['showFps', 'gauge', 'FPS of the app in front']]
                    .map(([key, icon, label]) => `
                    <div class="sys-opt"><i data-icon="${icon}"></i><div class="list-main"><strong>${label}</strong>${key === 'showFps' ? '<span id="sysFpsNote"></span>' : ''}</div>
                      <label class="switch"><input type="checkbox" data-ov="${key}" /><span class="slider"></span></label></div>`).join('')}
                </div>
              </div>
            </div>
          </div>
        </section>

        <section class="section card">
          ${cardHead('sliders', 'Display options', 'Where else live stats appear', '')}
          <div class="card-body" style="padding-top:6px">
            <div class="sys-opt"><i data-icon="message-square"></i><div class="list-main"><strong>Stats in the tray tooltip</strong><span>Hover the tray icon to see CPU, GPU and RAM. Updates every 5 seconds, even while the dashboard is closed.</span></div>
              <label class="switch"><input type="checkbox" data-set="trayTooltip" /><span class="slider"></span></label></div>
            <div class="sys-opt"><i data-icon="panel-left"></i><div class="list-main"><strong>Sidebar widget</strong><span>A small CPU and memory readout under the menu while the dashboard is open.</span></div>
              <label class="switch"><input type="checkbox" data-set="sidebarWidget" /><span class="slider"></span></label></div>
            <div class="sys-opt"><i data-icon="cpu"></i><div class="list-main"><strong>Per-core CPU bars</strong><span>Show every logical processor in the Overview tab.</span></div>
              <label class="switch"><input type="checkbox" data-set="perCore" /><span class="slider"></span></label></div>
          </div>
        </section>
      </div>`;
  }

  /* ---------- Tabs ---------- */
  function setTab(id) {
    if (!TABS.some((t) => t.id === id)) id = 'overview';
    tab = id;
    localStorage.setItem('sys.tab', id);
    root.querySelectorAll('#sysTabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === id));
    root.querySelectorAll('.sys-pane').forEach((p) => p.classList.toggle('active', p.dataset.pane === id));
    loadTab();
  }

  function loadTab() {
    if (!isVisible()) return;
    if (tab === 'controls') {
      MK.send('system.controls');
      if (!loaded.controls) MK.send('system.monitors');
      loaded.controls = true;
    } else if (tab === 'startup' && !loaded.startup) {
      loaded.startup = true;
      MK.send('system.startup');
    } else if (tab === 'cleanup' && !loaded.cleanup) {
      loaded.cleanup = true;
      startScan();
    } else if (tab === 'apps' && !loaded.apps) {
      loaded.apps = true;
      MK.send('system.apps');
    } else if (tab === 'services' && !loaded.services) {
      loaded.services = true;
      MK.send('system.services');
    } else if (tab === 'alerts') {
      MK.send('system.drives');
      MK.send('system.alertStatus');
      renderAlerts();
    } else if (tab === 'battery') {
      MK.send('system.battery');
    }
    syncBatteryTimer();
  }

  function syncBatteryTimer() {
    const want = tab === 'battery' && isVisible() && battery && battery.present;
    if (want && !batteryTimer) batteryTimer = setInterval(() => MK.send('system.battery'), 15000);
    if (!want && batteryTimer) { clearInterval(batteryTimer); batteryTimer = 0; }
  }

  /* ---------- Overview: tiles ---------- */
  function push(arr, v) {
    arr.push(Number(v) || 0);
    while (arr.length > HISTORY) arr.shift();
  }

  function sparkPaths(values, max) {
    if (values.length < 2) return ['', ''];
    const n = HISTORY - 1;
    const offset = HISTORY - values.length;
    const pts = values.map((v, i) => {
      const x = ((offset + i) / n) * 100;
      const y = 40 - Math.max(0, Math.min(1, v / max)) * 36 - 1;
      return [x.toFixed(2), y.toFixed(2)];
    });
    const line = 'M' + pts.map((p) => p.join(',')).join(' L');
    const area = `${line} L${pts[pts.length - 1][0]},40 L${pts[0][0]},40 Z`;
    return [line, area];
  }

  function setText(field, text) {
    const el = root.querySelector(`[data-f="${field}"]`);
    if (el && el.textContent !== text) el.textContent = text;
  }

  function setHtml(field, html) {
    const el = root.querySelector(`[data-f="${field}"]`);
    if (el && el.innerHTML !== html) el.innerHTML = html;
  }

  function drawSpark(kind, max) {
    const [line, area] = sparkPaths(hist[kind], max);
    root.querySelector(`[data-f="${kind}-line"]`).setAttribute('d', line);
    root.querySelector(`[data-f="${kind}-area"]`).setAttribute('d', area);
  }

  function renderTiles(s) {
    const t = s.temps;
    setHtml('cpu-value', `${fmtPct(s.cpu.total)}<small>%</small>`);
    setText('cpu-sub', s.cpu.name || 'Processor');
    setText('cpu-badge', t && t.cpu != null ? `${Math.round(t.cpu)}°C` : (s.cpu.ghz ? `${s.cpu.ghz.toFixed(2)} GHz` : ''));
    drawSpark('cpu', 100);

    setHtml('gpu-value', `${fmtPct(s.gpu.total)}<small>%</small>`);
    setText('gpu-sub', (s.gpu.name || 'Graphics') + (s.gpu.dedicated > 0 ? ` · ${MK.formatBytes(s.gpu.dedicated)} VRAM` : ''));
    setText('gpu-badge', t && t.gpu != null ? `${Math.round(t.gpu)}°C` : '');
    drawSpark('gpu', 100);

    const used = gb(s.ram.used);
    const total = gb(s.ram.total);
    const pct = total > 0 ? (used / total) * 100 : 0;
    setHtml('ram-value', `${used.toFixed(1)}<small>/ ${Math.round(total)} GB</small>`);
    setText('ram-sub', `${Math.round(pct)}% in use · ${(total - used).toFixed(1)} GB free`);
    setText('ram-badge', `${Math.round(pct)}%`);
    drawSpark('ram', 100);

    const [downVal, downUnit] = fmtRate(s.net.down).split(' ');
    setHtml('net-value', `${esc(downVal)}<small>${esc(downUnit)} down</small>`);
    setHtml('net-sub', `${esc(fmtRate(s.net.up))} up` + (s.net.name ? ` · ${esc(s.net.name)}` : ''));
    setText('net-badge', '');
    const peak = Math.max(64 * 1024, ...hist.net) * 1.15;
    drawSpark('net', peak);
  }

  /* ---------- Overview: temperatures ---------- */
  function tempIcon(kind) {
    return { cpu: 'cpu', gpu: 'circuit-board', storage: 'hard-drive', board: 'circuit-board' }[kind] || 'thermometer';
  }

  function hintCard(t) {
    if (!t || t.status === 'ok') return '';
    if (t.status === 'loading') return '';
    if (t.status === 'noSensors') {
      return `<div class="sys-hint info">${MK.icon('info')}<div><strong>No CPU temperature sensor found</strong>
        <p>This processor does not report a temperature to LibreHardwareMonitor.</p></div></div>`;
    }
    if (t.status === 'error') {
      return `<div class="sys-hint">${MK.icon('triangle-alert')}<div><strong>Sensors could not be read</strong>
        <p>${esc(t.error || 'Unknown error.')}</p><div class="row"><button class="btn btn-ghost small" type="button" data-act="recheck"><i data-icon="refresh-cw"></i>Try again</button></div></div></div>`;
    }
    const pawn = !t.pawnIo
      ? `<div class="sys-hint">${MK.icon('thermometer')}<div><strong>Install PawnIO (pawnio.eu) to see CPU temperatures</strong>
          <p>CPU and motherboard sensors are read through the small, signed PawnIO driver. Graphics and NVMe temperatures work without it.</p>
          <div class="row"><button class="btn btn-primary small" type="button" data-act="pawnio"><i data-icon="external-link"></i>Open pawnio.eu</button>
          <button class="btn btn-ghost small" type="button" data-act="recheck"><i data-icon="refresh-cw"></i>Check again</button></div></div></div>`
      : '';
    const admin = t.status === 'needsAdmin'
      ? `<div class="sys-hint">${MK.icon('shield')}<div><strong>CPU temperatures need administrator</strong>
          <p>Reading CPU sensors requires running as administrator. The installed app does this automatically when it starts with Windows; this copy runs as a standard user.</p></div></div>`
      : '';
    return admin + pawn;
  }

  function renderTemps(t) {
    const host = $('#sysTemps');
    const badge = $('#sysTempBadge');
    if (!t) return;
    if (t.status === 'loading') {
      host.innerHTML = '<div class="sys-loading"><span class="spinner"></span>Opening hardware sensors…</div>';
      badge.className = 'badge';
      badge.textContent = '';
      return;
    }
    const groups = (t.groups || []).slice().sort((a, b) => ['cpu', 'gpu', 'board', 'storage'].indexOf(a.kind) - ['cpu', 'gpu', 'board', 'storage'].indexOf(b.kind));
    const rows = groups.map((g) => {
      const v = g.value;
      const cls = tempClass(v);
      const chips = g.kind === 'cpu' || g.kind === 'board'
        ? `<div class="sys-chips">${g.sensors.filter((x) => x.name !== 'CPU Package').slice(0, 8)
          .map((x) => `<span class="sys-chip">${esc(x.name)} ${Math.round(x.value)}°</span>`).join('')}</div>`
        : '';
      return `
        <div class="sys-temp-row">
          <span class="list-icon">${MK.icon(tempIcon(g.kind))}</span>
          <div class="sys-temp-main">
            <strong title="${esc(g.name)}">${esc(g.name)}</strong>
            <div class="meter ${cls}"><span style="width:${Math.min(100, Math.max(0, v || 0))}%"></span></div>
            ${chips}
          </div>
          <div class="sys-temp-value ${cls}">${v != null ? Math.round(v) + '°' : '--'}<small>${g.max != null ? 'max ' + Math.round(g.max) + '°' : ''}</small></div>
        </div>`;
    }).join('');
    const empty = !rows && t.status === 'ok' ? '<div class="list-empty">No temperature sensors found.</div>' : '';
    const noOther = !rows && t.status !== 'ok' ? '<p class="hint" style="padding:10px 0 4px">No other temperature sensors (GPU, drives) were found.</p>' : '';
    const html = hintCard(t) + rows + empty + noOther;
    if (host.dataset.html !== html) {
      host.dataset.html = html;
      host.innerHTML = html;
      MK.hydrate(host);
    }
    const hottest = Math.max(...groups.map((g) => g.value || 0), 0);
    badge.className = 'badge ' + (t.status === 'ok' ? (tempClass(hottest) === 'bad' ? 'bad' : tempClass(hottest) === 'warn' ? 'warn' : 'ok') : 'warn');
    badge.textContent = t.status === 'ok' ? (hottest >= 85 ? 'Hot' : hottest >= 70 ? 'Warm' : 'Normal') : 'CPU unavailable';
  }

  /* ---------- Overview: cores + disk ---------- */
  function renderCores(s) {
    const host = $('#sysCores');
    const cores = s.cpu.cores;
    $('#sysCoresOff').classList.toggle('hidden', Boolean(settings && settings.perCore));
    $('#sysCoreCount').textContent = `${s.cpu.logical} threads`;
    setText('kv-speed', s.cpu.ghz ? `${s.cpu.ghz.toFixed(2)} GHz` : '--');
    setText('kv-disk', `${Math.round(s.disk.active)}%`);
    setText('kv-io', `${MK.formatBytes(s.disk.read, 0)} / ${MK.formatBytes(s.disk.write, 0)}`);
    if (!cores || !cores.length) {
      if (host.childElementCount) host.innerHTML = '';
      host.classList.toggle('hidden', true);
      return;
    }
    host.classList.remove('hidden');
    if (host.childElementCount !== cores.length) {
      const perRow = cores.length <= 8 ? cores.length : cores.length <= 32 ? Math.ceil(cores.length / Math.ceil(cores.length / 12)) : 16;
      host.style.gridTemplateColumns = `repeat(${perRow}, minmax(0, 1fr))`;
      host.innerHTML = cores.map((_, i) => `<div class="sys-core"><span></span><b>0%</b><i>${i}</i></div>`).join('');
    }
    cores.forEach((v, i) => {
      const el = host.children[i];
      el.firstElementChild.style.height = `${Math.min(100, v)}%`;
      el.children[1].textContent = `${Math.round(v)}%`;
    });
  }

  function renderDrives(drives) {
    const host = $('#sysDrives');
    if (!drives) return;
    if (!drives.length) {
      host.innerHTML = '<div class="list-empty">No drives found.</div>';
      return;
    }
    host.innerHTML = drives.map((d) => {
      const used = d.total - d.free;
      const pct = d.total > 0 ? (used / d.total) * 100 : 0;
      const cls = pct >= 95 ? 'bad' : pct >= 85 ? 'warn' : '';
      return `
        <div class="sys-drive">
          <div class="row-between">
            <div class="row">${MK.icon(d.removable ? 'plug' : 'hard-drive')}<strong>${esc(d.label)} (${esc(d.name)})</strong></div>
            <span>${MK.formatBytes(d.free)} free of ${MK.formatBytes(d.total)}</span>
          </div>
          <div class="meter ${cls}"><span style="width:${pct.toFixed(1)}%"></span></div>
        </div>`;
    }).join('');
  }

  /* ---------- Overview: top apps ---------- */
  function renderApps(apps) {
    const host = $('#sysApps');
    if (!apps) return;
    const list = appsTab === 'mem' ? apps.mem : apps.cpu;
    $('#sysAppsSub').textContent = `${apps.total} processes running`;
    const empty = host.querySelector('.list-empty');
    if (empty) empty.remove();

    const seen = new Set();
    list.forEach((a, index) => {
      seen.add(a.key);
      let row = appRows.get(a.key);
      if (!row) {
        row = document.createElement('div');
        row.className = 'sys-app';
        row.dataset.key = a.key;
        row.innerHTML = `
          <span class="list-icon"></span>
          <div class="list-main"><strong></strong><span></span></div>
          <span class="sys-app-num" data-c="cpu"></span>
          <span class="sys-app-num dim" data-c="mem"></span>
          <button class="icon-btn danger" type="button" data-act="end"></button>`;
        appRows.set(a.key, row);
      }
      const iconHost = row.firstElementChild;
      const iconKey = a.iconUrl || '-';
      if (iconHost.dataset.icon !== iconKey) {
        iconHost.dataset.icon = iconKey;
        iconHost.innerHTML = a.iconUrl ? MK.img(a.iconUrl, 'app-window') : MK.icon('app-window');
      }
      const main = row.children[1];
      if (main.firstElementChild.textContent !== a.name) main.firstElementChild.textContent = a.name;
      const sub = a.count > 1 ? `${a.exe} · ${a.count} processes` : a.exe;
      if (main.lastElementChild.textContent !== sub) main.lastElementChild.textContent = sub;
      const cpu = row.querySelector('[data-c="cpu"]');
      cpu.textContent = `${a.cpu.toFixed(1)}%`;
      cpu.classList.toggle('hot', a.cpu >= 25);
      cpu.classList.toggle('dim', appsTab === 'mem');
      const mem = row.querySelector('[data-c="mem"]');
      mem.textContent = MK.formatBytes(a.memory);
      mem.classList.toggle('dim', appsTab !== 'mem');
      const btn = row.lastElementChild;
      const prot = a.protected;
      const state = prot ? 'p' : 'e';
      if (btn.dataset.state !== state) {
        btn.dataset.state = state;
        btn.disabled = prot;
        btn.innerHTML = MK.icon(prot ? 'lock' : 'x');
        btn.title = a.self ? 'This is MultiKey Dashboard' : prot ? 'Windows needs this process' : 'End task';
      }
      row._app = a;
      if (host.children[index] !== row) host.insertBefore(row, host.children[index] || null);
    });
    appRows.forEach((row, key) => {
      if (!seen.has(key)) {
        row.remove();
        appRows.delete(key);
      }
    });
  }

  /* ---------- Confirm dialog ---------- */
  let dialog = null;
  function confirmDialog({ title, body, confirm, icon = 'triangle-alert', danger = true }) {
    return new Promise((resolve) => {
      if (!dialog) {
        dialog = document.createElement('div');
        dialog.className = 'overlay sys-dialog hidden';
        document.body.appendChild(dialog);
      }
      dialog.innerHTML = `
        <div class="modal-card" role="dialog" aria-modal="true">
          <header class="modal-head"><div class="sys-dialog-head"><span class="sys-dialog-icon">${MK.icon(icon)}</span><h3>${esc(title)}</h3></div></header>
          <div class="modal-body">${body}</div>
          <footer class="sys-dialog-foot">
            <button class="btn btn-ghost" type="button" data-r="0">Cancel</button>
            <button class="btn ${danger ? 'sys-btn-danger' : 'btn-primary'}" type="button" data-r="1">${esc(confirm)}</button>
          </footer>
        </div>`;
      dialog.classList.remove('hidden');
      const close = (result) => {
        dialog.classList.add('hidden');
        document.removeEventListener('keydown', onKey, true);
        resolve(result);
      };
      const onKey = (e) => {
        if (e.key === 'Escape') { e.stopPropagation(); close(false); }
      };
      document.addEventListener('keydown', onKey, true);
      dialog.onmousedown = (e) => { if (e.target === dialog) close(false); };
      dialog.querySelectorAll('[data-r]').forEach((b) => b.addEventListener('click', () => close(b.dataset.r === '1')));
      dialog.querySelector('[data-r="0"]').focus();
    });
  }

  async function endTask(app) {
    if (!app || app.protected) return;
    const isExplorer = app.key.toLowerCase() === 'explorer';
    const ok = await confirmDialog({
      title: `End ${app.name}?`,
      body: `<p>This closes ${app.count > 1 ? `all <b>${app.count}</b> <b>${esc(app.exe)}</b> processes` : `<b>${esc(app.exe)}</b>`}. Unsaved work in it will be lost.</p>`
        + (isExplorer ? '<div class="notice warn" style="margin:4px 0 0">' + MK.icon('triangle-alert') + '<span><b>Windows Explorer</b> runs the taskbar, Start and the desktop. They disappear until Explorer restarts (Windows usually restarts it, or run <span class="mono">explorer.exe</span> from Task Manager).</span></div>' : ''),
      confirm: 'End task'
    });
    if (ok) MK.send('system.endTask', { key: app.key });
  }

  /* ---------- Controls ---------- */
  const TOGGLES = [
    { id: 'darkmode', label: 'Dark mode', icon: 'moon', state: (c) => c.darkMode, sub: (c) => (c.darkMode ? 'On · apps and Windows' : 'Off · light theme') },
    { id: 'nightlight', label: 'Night light', icon: 'sunset', state: (c) => c.nightLight === true, sub: (c) => (c.nightLight === true ? 'On · opens Settings' : c.nightLight === false ? 'Off · opens Settings' : 'Opens Settings') },
    { id: 'wifi', label: 'Wi-Fi', icon: 'wifi', radio: true },
    { id: 'bluetooth', label: 'Bluetooth', icon: 'bluetooth', radio: true },
    { id: 'showdesktop', label: 'Show desktop', icon: 'monitor', action: true, sub: () => 'Minimise all windows' },
    { id: 'lock', label: 'Lock', icon: 'lock', action: true, sub: () => 'Lock this PC now' },
    { id: 'sleep', label: 'Sleep', icon: 'power', action: true, confirm: true, sub: () => 'Put the PC to sleep' }
  ];

  function renderToggles() {
    const host = $('#sysToggles');
    const c = controls || {};
    host.innerHTML = TOGGLES.map((t) => {
      let on = false;
      let sub = '';
      let disabled = false;
      if (t.radio) {
        const r = (c.radios || []).find((x) => x.kind === t.id);
        if (!controls) sub = 'Checking…';
        else if (!r || !r.available) { sub = r && r.error ? 'Unavailable' : 'No adapter'; disabled = true; }
        else { on = r.on; sub = (r.on ? 'On' : 'Off') + (r.error ? ' · blocked' : ''); }
      } else if (t.action) {
        sub = t.sub(c);
      } else {
        on = controls ? Boolean(t.state(c)) : false;
        sub = controls ? t.sub(c) : 'Checking…';
      }
      return `
        <button type="button" class="toggle-tile sys-toggle${on ? ' on' : ''}${t.action ? ' action' : ''}${disabled ? ' disabled' : ''}" data-toggle="${t.id}" ${disabled ? 'aria-disabled="true"' : ''}>
          <span class="sys-toggle-icon">${MK.icon(t.icon)}</span>
          <span><strong>${t.label}</strong><small>${esc(sub)}</small></span>
          <span class="sys-bind" role="button" tabindex="0" data-bind="${t.id}" title="Bind to a macro key">${MK.icon('keyboard')}</span>
        </button>`;
    }).join('');
  }

  async function runToggle(id) {
    const t = TOGGLES.find((x) => x.id === id);
    if (!t) return;
    if (t.confirm) {
      const ok = await confirmDialog({ title: 'Put the PC to sleep?', body: '<p>Your apps stay open and the PC wakes when you press a key or the power button.</p>', confirm: 'Sleep', icon: 'power', danger: false });
      if (!ok) return;
    }
    MK.send('system.toggle', { target: id });
  }

  const PLAN_ICONS = { '381b4222-f694-41f0-9685-ff5bb260df2e': 'scale', '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c': 'zap', 'a1841308-3541-4fab-bc81-f71556f20b4a': 'leaf', 'e9a42b02-d5df-448d-aa00-03f14749eb61': 'rocket' };

  function renderPlans() {
    const host = $('#sysPlans');
    if (!controls) return;
    if (!controls.plans || !controls.plans.length) {
      host.innerHTML = `<div class="list-empty">${esc(controls.planError || 'No power plans found.')}</div>`;
      return;
    }
    host.innerHTML = `<div class="sys-plans">${controls.plans.map((p) => `
      <button type="button" class="sys-plan${p.active ? ' active' : ''}" data-plan="${esc(p.guid)}">
        ${MK.icon(PLAN_ICONS[p.guid] || 'gauge')}<strong>${esc(p.name)}</strong>
        ${p.active ? '<span class="badge accent">Active</span>' : ''}<span class="sys-radio"></span>
      </button>`).join('')}</div>
      <p class="hint" style="margin-top:12px">Macro keys can switch plans too: <b>Balanced</b>, <b>High performance</b>, <b>Power saver</b> or <b>Next plan</b> in the shortcut editor.</p>`;
  }

  function renderMonitors() {
    const host = $('#sysMonitors');
    if (!monitors) return;
    if (!monitors.length) {
      host.innerHTML = '<div class="list-empty">No displays found.</div>';
      return;
    }
    host.innerHTML = monitors.map((m) => {
      const badge = m.kind === 'wmi' ? '<span class="badge">Built-in</span>' : m.supported ? '<span class="badge ok">DDC/CI</span>' : '<span class="badge warn">Not supported</span>';
      const sliders = m.supported ? `
        <div class="sys-slider"><span>${MK.icon('sun')}Brightness</span>
          <div class="range-row"><input class="range" type="range" min="0" max="100" step="1" value="${m.brightness}" data-mon="${esc(m.id)}" data-what="brightness" /><span class="range-value">${m.brightness}%</span></div></div>
        ${m.contrast >= 0 ? `<div class="sys-slider"><span>${MK.icon('contrast')}Contrast</span>
          <div class="range-row"><input class="range" type="range" min="0" max="100" step="1" value="${m.contrast}" data-mon="${esc(m.id)}" data-what="contrast" /><span class="range-value">${m.contrast}%</span></div></div>` : ''}`
        : `<p class="hint">${esc(m.note || 'This display does not accept brightness commands.')}</p>`;
      return `
        <div class="sys-monitor">
          <div class="sys-monitor-head">${MK.icon('monitor')}<strong>${esc(m.name)}</strong>${m.primary ? '<span class="badge accent">Main</span>' : ''}${badge}</div>
          ${sliders}
        </div>`;
    }).join('') + `
      <div class="row" style="margin-top:14px">
        <button class="btn btn-ghost small" type="button" data-bindb="up">${MK.icon('keyboard')}Bind brightness up</button>
        <button class="btn btn-ghost small" type="button" data-bindb="down">${MK.icon('keyboard')}Bind brightness down</button>
      </div>`;
    host.querySelectorAll('input.range').forEach((input) => MK.setRangeFill(input));
  }

  /* ---------- Startup ---------- */
  function renderStartup() {
    const host = $('#sysStartup');
    if (!startup) return;
    const entries = startup.entries || [];
    const note = $('#sysStartupNote');
    const needsAdmin = entries.some((e) => e.needsAdmin);
    note.innerHTML = needsAdmin
      ? `<div class="notice warn">${MK.icon('shield')}<span>Entries for <b>all users</b> can only be changed when the app runs as administrator (the installed app does).</span></div>`
      : '';
    if (startup.error) {
      host.innerHTML = `<div class="list-empty">${esc(startup.error)}</div>`;
      return;
    }
    if (!entries.length) {
      host.innerHTML = '<div class="list-empty">No startup apps found.</div>';
      return;
    }
    const enabled = entries.filter((e) => e.enabled && !e.isSelf).length;
    $('#sysStartupSub').textContent = `${entries.length} entries · ${enabled} enabled. Turning one off works like Task Manager: nothing is deleted.`;
    host.innerHTML = entries.map((e) => {
      const icon = e.iconUrl ? MK.img(e.iconUrl, 'app-window') : MK.icon(e.isSelf ? 'keyboard' : 'app-window');
      const detail = [e.publisher, e.command].filter(Boolean).join(' · ');
      const control = e.isSelf
        ? '<span class="badge accent">This app</span>'
        : `<label class="switch" title="${e.canToggle ? (e.enabled ? 'Disable' : 'Enable') : 'Needs administrator'}"><input type="checkbox" data-startup="${esc(e.id)}" ${e.enabled ? 'checked' : ''} ${e.canToggle ? '' : 'disabled'} /><span class="slider"></span></label>`;
      return `
        <div class="list-row sys-startup-row${e.enabled ? '' : ' off'}">
          <span class="list-icon">${icon}</span>
          <div class="list-main"><strong>${esc(e.name)}</strong><span class="mono" title="${esc(e.command)}">${esc(e.note || detail)}</span></div>
          <div class="sys-startup-meta">
            <span class="badge">${esc(e.source)}</span>
            ${e.needsAdmin ? `<span class="badge warn">${MK.icon('shield')}Admin</span>` : ''}
            ${!e.isSelf && e.path ? `<button class="icon-btn" type="button" data-loc="${esc(e.id)}" title="Open file location">${MK.icon('folder')}</button>` : ''}
            ${control}
          </div>
        </div>`;
    }).join('');
  }

  /* ---------- Cleanup ---------- */
  const CLEAN_ICONS = { 'user-temp': 'folder', 'windows-temp': 'shield', 'recycle-bin': 'trash-2', 'thumbnails': 'image' };

  function startScan() {
    scanning = true;
    renderCleanup();
    MK.send('system.scan');
  }

  function renderCleanup() {
    const rows = $('#sysCleanRows');
    const chosen = new Set((settings && settings.cleanTargets) || []);
    const targets = scan ? scan.targets : [];
    $('#sysScanBtn').disabled = scanning || cleaning;
    $('#sysScanBtn').innerHTML = scanning ? '<span class="spinner"></span>Scanning…' : `${MK.icon('search')}Scan again`;
    if (!scan) {
      rows.innerHTML = scanning ? '<div class="sys-loading" style="padding:20px"><span class="spinner"></span>Measuring temp folders and the recycle bin…</div>' : '';
      $('#sysCleanBtn').disabled = true;
      return;
    }
    let total = 0;
    rows.innerHTML = targets.map((t) => {
      const usable = !t.error;
      if (usable && chosen.has(t.id)) total += t.cleanableBytes;
      const size = t.error
        ? `<b class="dim">--</b><span>${esc(t.error)}</span>`
        : `<b>${MK.formatBytes(t.cleanableBytes)}</b><span>${t.cleanableBytes !== t.bytes ? `of ${MK.formatBytes(t.bytes)} · ` : ''}${t.files.toLocaleString()} ${t.id === 'recycle-bin' ? 'items' : 'files'}</span>`;
      return `
        <div class="sys-clean-row">
          <label class="switch"><input type="checkbox" data-clean="${t.id}" ${chosen.has(t.id) && usable ? 'checked' : ''} ${usable ? '' : 'disabled'} /><span class="slider"></span></label>
          <span class="list-icon">${MK.icon(CLEAN_ICONS[t.id] || 'folder')}</span>
          <div class="list-main"><strong>${esc(t.name)}${t.needsAdmin ? ` <em class="badge warn">${MK.icon('shield')}Needs administrator</em>` : ''}</strong>
            <span>${esc(t.description)}</span>${t.path ? `<span class="mono">${esc(t.path)}</span>` : ''}</div>
          <div class="sys-clean-size">${size}</div>
        </div>`;
    }).join('');
    $('#sysCleanTotal').textContent = MK.formatBytes(total);
    $('#sysCleanTotalSub').textContent = total > 0 ? 'can be freed from the selected locations' : 'Nothing to clean in the selected locations';
    $('#sysCleanBtn').disabled = cleaning || scanning || total <= 0;
    $('#sysCleanBtn').innerHTML = cleaning ? '<span class="spinner"></span>Cleaning…' : `${MK.icon('trash-2')}Clean selected`;
    const status = $('#sysCleanStatus');
    if (lastClean) {
      const skipped = lastClean.results.reduce((n, r) => n + r.skipped, 0);
      const errors = lastClean.results.filter((r) => r.error).map((r) => r.error);
      status.className = 'status-line ' + (errors.length ? 'err' : 'ok');
      status.innerHTML = MK.icon(errors.length ? 'circle-alert' : 'circle-check')
        + `<span>${lastClean.dryRun ? 'Dry run: would free' : 'Freed'} ${MK.formatBytes(lastClean.freed)}${skipped ? ` · ${skipped.toLocaleString()} files in use or too new were skipped` : ''}${errors.length ? ' · ' + esc(errors.join(' ')) : ''}</span>`;
    } else {
      status.innerHTML = '';
    }
  }

  async function startClean() {
    const chosen = ((settings && settings.cleanTargets) || []).filter((id) => scan && scan.targets.some((t) => t.id === id && !t.error));
    if (!chosen.length) return;
    const names = scan.targets.filter((t) => chosen.includes(t.id)).map((t) => `<b>${esc(t.name)}</b>`).join(', ');
    const ok = await confirmDialog({
      title: 'Clean selected locations?',
      body: `<p>This permanently deletes files from ${names}.${chosen.includes('recycle-bin') ? ' The recycle bin is emptied and can\'t be restored.' : ''}</p>`,
      confirm: 'Clean', icon: 'trash-2'
    });
    if (!ok) return;
    cleaning = true;
    lastClean = null;
    renderCleanup();
    MK.send('system.clean', { ids: chosen, dryRun: false });
  }

  /* ---------- Installed apps (uninstaller) ---------- */
  function appMatches(a) {
    if (appsKind !== 'all' && a.kind !== appsKind) return false;
    if (!appsQuery) return true;
    const q = appsQuery.toLowerCase();
    return a.name.toLowerCase().includes(q) || (a.publisher || '').toLowerCase().includes(q);
  }

  function sortedApps() {
    const list = (apps && apps.apps ? apps.apps : []).filter(appMatches);
    const byName = (a, b) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base' });
    const sorters = {
      name: byName,
      size: (a, b) => (b.size || 0) - (a.size || 0) || byName(a, b),
      date: (a, b) => (b.installDate || '').localeCompare(a.installDate || '') || byName(a, b),
      publisher: (a, b) => (a.publisher || '￿').localeCompare(b.publisher || '￿') || byName(a, b)
    };
    return list.sort(sorters[appsSort] || byName);
  }

  function appSize(a) {
    if (a.size) return `<b>${MK.formatBytes(a.size)}</b><span${a.sharedFolder ? ' title="Several apps are installed in this folder; the size is for all of them"' : ''}>${a.sharedFolder ? 'shared folder' : a.sizeSource === 'measured' ? 'folder size' : 'reported'}</span>`;
    if (a.sizePending) return '<b class="dim"><span class="spinner sys-inline-spin"></span></b><span>measuring</span>';
    return '<b class="dim">--</b><span>unknown</span>';
  }

  function renderAppList() {
    const host = $('#sysAppList');
    if (!apps) return;
    if (apps.error) {
      host.innerHTML = `<div class="list-empty">${esc(apps.error)}</div>`;
      return;
    }
    const all = apps.apps || [];
    // Count a shared install folder once.
    const seenFolders = new Set();
    const known = all.reduce((n, a) => {
      if (!a.size) return n;
      if (a.sharedFolder) {
        const key = (a.installLocation || '').toLowerCase();
        if (seenFolders.has(key)) return n;
        seenFolders.add(key);
      }
      return n + a.size;
    }, 0);
    const storeCount = all.filter((a) => a.kind === 'store').length;
    $('#sysAppsSum').textContent = `${all.length} apps (${all.length - storeCount} desktop, ${storeCount} Store) · ${MK.formatBytes(known)} known size. Uninstall runs the app's own uninstaller.`
      + (apps.storeError ? ' ' + apps.storeError : '');
    const list = sortedApps();
    if (!list.length) {
      host.innerHTML = `<div class="list-empty">${appsQuery ? 'No apps match your search.' : 'No apps found.'}</div>`;
      return;
    }
    host.innerHTML = list.map((a) => {
      const icon = a.iconUrl ? MK.img(a.iconUrl, a.kind === 'store' ? 'shopping-bag' : 'package') : MK.icon(a.kind === 'store' ? 'shopping-bag' : 'package');
      const scope = a.kind === 'store' ? '<span class="badge accent">Store</span>'
        : a.scope === 'user' ? `<span class="badge" title="Installed for your account only">${MK.icon('user')}You</span>`
          : `<span class="badge" title="Installed for all users">${MK.icon('users')}All users</span>`;
      const sub = [a.publisher, a.version ? 'v' + a.version : '', a.installDate ? 'installed ' + a.installDate : ''].filter(Boolean).join(' · ');
      const busy = uninstalling.has(a.id);
      return `
        <div class="list-row sys-app-row" data-app="${esc(a.id)}">
          <span class="list-icon">${icon}</span>
          <div class="list-main"><strong title="${esc(a.name)}">${esc(a.name)}</strong><span title="${esc(a.command)}">${esc(sub || a.command)}</span></div>
          <span class="sys-app-scope">${scope}</span>
          <div class="sys-app-size">${appSize(a)}</div>
          <div class="sys-app-acts">
            ${a.installLocation ? `<button class="icon-btn" type="button" data-app-loc="${esc(a.id)}" title="Open install folder">${MK.icon('folder')}</button>` : '<span class="sys-icon-gap"></span>'}
            <button class="btn btn-ghost small btn-danger" type="button" data-uninstall="${esc(a.id)}" ${busy ? 'disabled' : ''}>${busy ? '<span class="spinner sys-inline-spin"></span>Starting…' : MK.icon('trash-2') + 'Uninstall'}</button>
          </div>
        </div>`;
    }).join('');
  }

  async function uninstallApp(id) {
    const a = apps && apps.apps.find((x) => x.id === id);
    if (!a) return;
    const machine = a.kind === 'win32' && a.scope === 'machine';
    const how = a.kind === 'store'
      ? `<p>This removes the Microsoft Store app <b>${esc(a.name)}</b> and its data for your account.</p>`
      : `<p>This starts <b>${esc(a.name)}</b>'s own uninstaller. Follow its steps to finish; nothing is deleted until you confirm there.</p>
         <div class="sys-cmd mono" title="Command">${esc(a.command)}</div>
         ${machine && !elevated ? `<p class="sys-dialog-note">${MK.icon('shield')}Installed for all users: Windows may ask for administrator permission.</p>` : ''}
         ${a.hasQuiet ? `<label class="sys-check"><input type="checkbox" id="sysUnQuiet" /><span><b>Quiet uninstall</b> · no wizard, removes the app straight away</span></label>` : ''}`;
    const ok = await confirmDialog({ title: `Uninstall ${a.name}?`, body: how, confirm: 'Uninstall', icon: 'trash-2' });
    if (!ok) return;
    const quiet = Boolean(dialog && dialog.querySelector('#sysUnQuiet') && dialog.querySelector('#sysUnQuiet').checked);
    uninstalling.add(id);
    renderAppList();
    MK.send('system.uninstall', { id, quiet });
  }

  /* ---------- Services ---------- */
  const START_TYPES = [['auto', 'Automatic'], ['delayed', 'Automatic (delayed)'], ['manual', 'Manual'], ['disabled', 'Disabled']];

  function svcMatches(sv) {
    if (svcFilter === 'running' && sv.state !== 'Running') return false;
    if (svcFilter === 'stopped' && sv.state !== 'Stopped') return false;
    if (svcFilter === 'auto' && sv.startType !== 'auto' && sv.startType !== 'delayed') return false;
    if (!svcQuery) return true;
    const q = svcQuery.toLowerCase();
    return sv.displayName.toLowerCase().includes(q) || sv.name.toLowerCase().includes(q) || (sv.description || '').toLowerCase().includes(q);
  }

  function renderServices() {
    const host = $('#sysSvcList');
    if (!services) return;
    $('#sysSvcNote').innerHTML = services.elevated ? ''
      : `<div class="notice warn">${MK.icon('shield')}<span>Viewing only. Starting, stopping and changing services needs administrator (the installed app runs as administrator).</span></div>`;
    if (services.error) {
      host.innerHTML = `<div class="list-empty">${esc(services.error)}</div>`;
      return;
    }
    const all = services.services || [];
    const running = all.filter((x) => x.state === 'Running').length;
    $('#sysSvcSum').textContent = `${all.length} services · ${running} running. Core Windows services are protected and can't be stopped here.`;
    const list = all.filter(svcMatches);
    if (!list.length) {
      host.innerHTML = '<div class="list-empty">No services match.</div>';
      return;
    }
    const admin = services.elevated;
    host.innerHTML = list.map((sv) => {
      const pending = svcPending.get(sv.name);
      const isRunning = sv.state === 'Running';
      const stateCls = isRunning ? 'ok' : sv.state === 'Stopped' ? '' : 'warn';
      const fixed = sv.startType === 'boot' || sv.startType === 'system';
      const lockStart = !admin || sv.protected || fixed;
      const select = fixed
        ? `<span class="badge">${sv.startType === 'boot' ? 'Boot' : 'System'}</span>`
        : `<select class="select sys-svc-type" data-svc-type="${esc(sv.name)}" ${lockStart ? 'disabled' : ''} title="${!admin ? 'Needs administrator' : sv.protected ? 'Protected Windows service' : 'Start type'}">
            ${START_TYPES.map(([v, l]) => `<option value="${v}" ${sv.startType === v ? 'selected' : ''}>${l}</option>`).join('')}</select>`;
      const can = (op) => admin && !pending && (op === 'start' ? !isRunning && sv.startType !== 'disabled' : isRunning && sv.canStop && !sv.protected);
      const why = (op) => !admin ? 'Needs administrator' : sv.protected && op !== 'start' ? 'Protected: Windows needs this service' : '';
      const btn = (op, icon, label) => `<button class="icon-btn" type="button" data-svc-op="${op}" data-svc="${esc(sv.name)}" ${can(op) ? '' : 'disabled'} title="${esc(why(op) || label)}">${MK.icon(icon)}</button>`;
      const open = svcOpen.has(sv.name);
      return `
        <div class="sys-svc${open ? ' open' : ''}${isRunning ? ' running' : ''}" data-svc-row="${esc(sv.name)}">
          <div class="sys-svc-main" data-svc-toggle="${esc(sv.name)}">
            <span class="sys-svc-dot ${stateCls}"></span>
            <div class="list-main"><strong>${esc(sv.displayName)}${sv.protected ? `<span class="sys-lock" title="Protected Windows service">${MK.icon('lock')}</span>` : ''}</strong>
              <span><b class="mono">${esc(sv.name)}</b>${sv.description ? ' · ' + esc(sv.description) : ''}</span></div>
          </div>
          <span class="badge ${stateCls}">${pending ? `<span class="spinner sys-inline-spin"></span>${esc(pending)}…` : esc(sv.state)}</span>
          ${select}
          <div class="sys-svc-acts">
            ${btn('start', 'play', 'Start')}${btn('stop', 'square', 'Stop')}${btn('restart', 'rotate-cw', 'Restart')}
            <button class="icon-btn" type="button" data-svc-bind="${esc(sv.name)}" title="Restart from a macro key">${MK.icon('keyboard')}</button>
          </div>
          ${open ? `<div class="sys-svc-detail">
            <div><span>Program</span><b class="mono" title="${esc(sv.path)}">${esc(sv.path || '--')}</b></div>
            <div><span>Runs as</span><b>${esc(sv.account || '--')}</b></div>
            <div><span>Process ID</span><b>${sv.processId || '--'}</b></div>
            ${sv.description ? `<p>${esc(sv.description)}</p>` : ''}
          </div>` : ''}
        </div>`;
    }).join('');
  }

  async function serviceOp(name, op) {
    const sv = services && services.services.find((x) => x.name === name);
    if (!sv) return;
    if (op === 'stop' || op === 'restart') {
      const ok = await confirmDialog({
        title: `${op === 'stop' ? 'Stop' : 'Restart'} ${sv.displayName}?`,
        body: `<p>${op === 'stop' ? 'The service stops until it is started again or Windows restarts.' : 'The service stops briefly and starts again.'} Apps that rely on <b>${esc(sv.displayName)}</b> may stop working or show errors meanwhile.</p>`,
        confirm: op === 'stop' ? 'Stop service' : 'Restart', icon: op === 'stop' ? 'square' : 'rotate-cw'
      });
      if (!ok) return;
    }
    svcPending.set(name, op === 'start' ? 'Starting' : op === 'stop' ? 'Stopping' : 'Restarting');
    renderServices();
    MK.send('system.service', { name, op });
  }

  async function serviceStartType(name, type, select) {
    const sv = services && services.services.find((x) => x.name === name);
    if (!sv) return;
    if (type === 'disabled') {
      const ok = await confirmDialog({
        title: `Disable ${sv.displayName}?`,
        body: `<p>Windows and apps won't be able to start <b>${esc(sv.displayName)}</b> until you change it back. Features that depend on it stop working.</p>`,
        confirm: 'Disable', icon: 'ban'
      });
      if (!ok) { select.value = sv.startType; return; }
    }
    svcPending.set(name, 'Saving');
    renderServices();
    MK.send('system.serviceStartType', { name, type });
  }

  /* ---------- Alerts ---------- */
  function alertSettings() {
    return settings && settings.alerts ? settings.alerts : null;
  }

  function driveFree(name) {
    const d = (alertDrives || []).find((x) => x.name.toUpperCase() === name.toUpperCase());
    return d ? d.free : null;
  }

  function alertRowsModel() {
    const a = alertSettings();
    if (!a) return [];
    const s = lastStats;
    const t = s && s.temps;
    const rows = [
      { key: 'cpuTemp', rule: a.cpuTemp, icon: 'thermometer', name: 'CPU temperature', unit: '°C', dir: 'Above', min: 40, max: 110,
        now: t && t.cpu != null ? `${Math.round(t.cpu)}°C` : t && t.status === 'needsAdmin' ? 'needs admin' : t && t.status === 'needsPawnIO' ? 'needs PawnIO' : (t && t.status && t.status !== 'loading' ? 'unavailable' : '--'),
        note: t && t.status === 'needsAdmin' ? 'Needs administrator' : t && t.status === 'needsPawnIO' ? 'Needs PawnIO' : '' },
      { key: 'cpu', rule: a.cpu, icon: 'cpu', name: 'CPU usage', unit: '%', dir: 'Above', min: 10, max: 100, now: s ? `${Math.round(s.cpu.total)}%` : '--' },
      { key: 'ram', rule: a.ram, icon: 'memory-stick', name: 'Memory in use', unit: '%', dir: 'Above', min: 10, max: 100,
        now: s && s.ram.total ? `${Math.round((s.ram.used / s.ram.total) * 100)}%` : '--' }
    ];
    const drives = alertDrives || [];
    drives.forEach((d) => {
      const rule = (a.disks || []).find((x) => x.drive.toUpperCase() === d.name.toUpperCase());
      rows.push({ key: 'disk:' + d.name, disk: d.name, rule: rule || { drive: d.name, enabled: false, minFreeGb: 10, holdSeconds: 60 },
        icon: d.removable ? 'plug' : 'hard-drive', name: `Free space on ${d.label} (${d.name})`, unit: 'GB', dir: 'Below', min: 0.5, max: 100000,
        now: `${(d.free / 1073741824).toFixed(d.free >= 107374182400 ? 0 : 1)} GB` });
    });
    // Rules for drives that are not connected right now stay listed.
    (a.disks || []).filter((r) => !drives.some((d) => d.name.toUpperCase() === r.drive.toUpperCase())).forEach((r) => {
      rows.push({ key: 'disk:' + r.drive, disk: r.drive, rule: r, icon: 'hard-drive', name: `Free space on ${r.drive}`, unit: 'GB', dir: 'Below', min: 0.5, max: 100000, now: 'not connected' });
    });
    return rows;
  }

  function alertBadge(row) {
    const st = alertStatus && alertStatus.rules ? alertStatus.rules[row.key] : null;
    const a = alertSettings();
    if (!row.rule.enabled || !a.enabled) return '<span class="badge">Off</span>';
    if (row.note) return `<span class="badge warn">${esc(row.note)}</span>`;
    if (!st) return '<span class="badge">Waiting</span>';
    if (st.unavailable) return '<span class="badge warn">No reading</span>';
    if (st.over) {
      const hold = row.rule.holdSeconds;
      return st.heldSeconds >= hold && st.lastFired ? `<span class="badge bad">${MK.icon('bell-ring')}Alerted</span>`
        : `<span class="badge warn">Over · ${st.heldSeconds}/${hold} s</span>`;
    }
    return `<span class="badge ok">${MK.icon('circle-check')}OK</span>`;
  }

  function renderAlerts() {
    const a = alertSettings();
    if (!root || !a) return;
    $('#sysAlertsOn').checked = a.enabled;
    root.querySelectorAll('[data-alert-global]').forEach((input) => {
      const key = input.dataset.alertGlobal;
      if (input.type === 'checkbox') input.checked = Boolean(a[key]);
      else if (document.activeElement !== input) input.value = a[key];
    });
    const any = a.enabled && (a.cpuTemp.enabled || a.cpu.enabled || a.ram.enabled || (a.disks || []).some((d) => d.enabled));
    $('#sysAlertHint').innerHTML = any
      ? `${MK.icon('info')}Checking every 5 seconds in the background, even while the dashboard is closed.`
      : `${MK.icon('info')}No alert is on, so nothing is sampled in the background.`;
    const host = $('#sysAlertRows');
    const rows = alertRowsModel();
    const focused = document.activeElement && host.contains(document.activeElement) ? document.activeElement.dataset : null;
    const html = rows.map((r) => `
      <div class="sys-alert-row${r.rule.enabled && a.enabled ? '' : ' off'}" data-alert-key="${esc(r.key)}">
        <label class="switch"><input type="checkbox" data-alert-field="enabled" ${r.rule.enabled ? 'checked' : ''} /><span class="slider"></span></label>
        <div class="sys-alert-name">${MK.icon(r.icon)}<strong>${esc(r.name)}</strong></div>
        <span class="sys-alert-now" data-alert-now="${esc(r.key)}">${esc(r.now)}</span>
        <label class="sys-alert-limit"><em>${r.dir}</em><input class="text-input sys-num" type="number" min="${r.min}" max="${r.max}" step="${r.disk ? 0.5 : 1}" data-alert-field="${r.disk ? 'minFreeGb' : 'limit'}" value="${r.disk ? r.rule.minFreeGb : r.rule.limit}" /><em>${r.unit}</em></label>
        <label class="sys-alert-limit"><input class="text-input sys-num" type="number" min="5" max="3600" step="5" data-alert-field="holdSeconds" value="${r.rule.holdSeconds}" /><em>s</em></label>
        <span class="sys-alert-status" data-alert-badge="${esc(r.key)}">${alertBadge(r)}</span>
      </div>`).join('');
    if (focused) {
      // Don't rebuild under the user's cursor: only refresh live values.
      updateAlertLive();
    } else if (host.dataset.html !== html) {
      host.dataset.html = html;
      host.innerHTML = html;
    }
    renderAlertHistory();
  }

  function updateAlertLive() {
    if (!root || tab !== 'alerts') return;
    alertRowsModel().forEach((r) => {
      const now = root.querySelector(`[data-alert-now="${CSS.escape(r.key)}"]`);
      if (now && now.textContent !== r.now) now.textContent = r.now;
      const badge = root.querySelector(`[data-alert-badge="${CSS.escape(r.key)}"]`);
      const html = alertBadge(r);
      if (badge && badge.dataset.html !== html) { badge.dataset.html = html; badge.innerHTML = html; }
    });
  }

  function renderAlertHistory() {
    const host = $('#sysAlertHistory');
    const list = (alertStatus && alertStatus.history) || [];
    const html = list.length
      ? list.map((h) => `<div class="sys-alert-hist">${MK.icon('bell-ring')}<div class="list-main"><strong>${esc(h.title)}</strong><span>${esc(h.message)}</span></div>
          <em>${new Date(h.time).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })}</em></div>`).join('')
      : '<div class="list-empty">No alerts yet.</div>';
    if (host.dataset.html !== html) { host.dataset.html = html; host.innerHTML = html; }
  }

  function updateAlertRule(key, field, value) {
    const a = alertSettings();
    if (!a) return;
    if (key.startsWith('disk:')) {
      const drive = key.slice(5);
      a.disks = a.disks || [];
      let rule = a.disks.find((d) => d.drive.toUpperCase() === drive.toUpperCase());
      if (!rule) { rule = { drive, enabled: false, minFreeGb: 10, holdSeconds: 60 }; a.disks.push(rule); }
      rule[field] = value;
    } else {
      a[key][field] = value;
    }
    saveSettings();
  }

  /* ---------- Battery ---------- */
  function renderBattery() {
    const host = $('#sysBattery');
    if (!battery) return;
    if (!battery.present) {
      host.innerHTML = `
        <section class="card sys-nobattery">
          <div class="sys-nobattery-art">${MK.icon('plug-zap')}</div>
          <h3>No battery</h3>
          <p>This PC runs on mains power, so there is no battery health to show. On a laptop this tab shows design vs. full-charge capacity, wear, cycle count and the charge rate.</p>
          ${battery.error ? `<p class="hint">${esc(battery.error)}</p>` : ''}
        </section>`;
      syncBatteryTimer();
      return;
    }
    const pct = battery.percent != null ? battery.percent : null;
    const state = battery.charging ? 'Charging' : battery.pluggedIn ? 'Plugged in' : 'On battery';
    const left = battery.secondsLeft ? `${Math.floor(battery.secondsLeft / 3600)} h ${Math.floor((battery.secondsLeft % 3600) / 60)} min left` : '';
    const packs = (battery.packs || []).map((b) => {
      const health = b.wearPercent != null ? Math.max(0, 100 - b.wearPercent) : null;
      const hcls = health == null ? '' : health < 60 ? 'bad' : health < 80 ? 'warn' : '';
      const wh = (mwh) => (mwh ? `${(mwh / 1000).toFixed(1)} Wh` : '--');
      const rate = b.rate ? `${b.rate > 0 ? '+' : ''}${(b.rate / 1000).toFixed(1)} W` : '0 W';
      return `
        <section class="card sys-batt-pack">
          ${cardHead('heart-pulse', esc(b.name || 'Battery'), esc([b.manufacturer, b.chemistry].filter(Boolean).join(' · ') || 'Battery pack'),
            health != null ? `<span class="badge ${hcls === 'bad' ? 'bad' : hcls === 'warn' ? 'warn' : 'ok'}">${health >= 80 ? 'Healthy' : health >= 60 ? 'Worn' : 'Replace soon'}</span>` : '')}
          <div class="card-body">
            <div class="sys-batt-health">
              <div><span>Health</span><b>${health != null ? health.toFixed(1) + '%' : '--'}</b><div class="meter ${hcls}"><span style="width:${health || 0}%"></span></div>
                <em>${b.wearPercent != null ? `${b.wearPercent.toFixed(1)}% wear` : 'Capacity not reported'}</em></div>
            </div>
            <div class="grid-4 sys-batt-grid">
              <div class="stat-tile"><div class="stat-label">${MK.icon('battery')}Design capacity</div><div class="stat-value">${wh(b.designCapacity)}</div><div class="stat-sub">As built</div></div>
              <div class="stat-tile"><div class="stat-label">${MK.icon('battery-charging')}Full charge</div><div class="stat-value">${wh(b.fullChargeCapacity)}</div><div class="stat-sub">What it holds now</div></div>
              <div class="stat-tile"><div class="stat-label">${MK.icon('refresh-cw')}Cycles</div><div class="stat-value">${b.cycleCount != null ? b.cycleCount : '--'}</div><div class="stat-sub">${b.cycleCount != null ? 'Charge cycles' : 'Not reported'}</div></div>
              <div class="stat-tile"><div class="stat-label">${MK.icon('zap')}Charge rate</div><div class="stat-value">${rate}</div><div class="stat-sub">${b.rate > 0 ? 'Charging' : b.rate < 0 ? 'Discharging' : 'Idle'}${b.voltage ? ` · ${(b.voltage / 1000).toFixed(2)} V` : ''}</div></div>
            </div>
          </div>
        </section>`;
    }).join('');
    host.innerHTML = `
      <section class="card sys-batt-hero">
        <div class="sys-batt-level">
          <div class="sys-batt-shell"><span style="width:${pct || 0}%" class="${pct != null && pct <= 15 ? 'low' : ''}"></span></div>
          <b>${pct != null ? pct + '%' : '--'}</b>
        </div>
        <div class="list-main"><strong>${MK.icon(battery.charging ? 'battery-charging' : 'battery')}${state}</strong><span>${[left, battery.batterySaver ? 'Battery saver on' : ''].filter(Boolean).join(' · ') || '&nbsp;'}</span></div>
        <button class="btn btn-ghost small" type="button" data-settings="battery"><i data-icon="external-link"></i>Power &amp; battery settings</button>
      </section>
      ${packs || '<div class="list-empty">Battery details are not available.</div>'}
      <p class="hint sys-batt-src">Source: ${battery.source === 'powercfg' ? 'powercfg battery report' : battery.source === 'wmi+powercfg' ? 'battery driver (WMI) and powercfg battery report' : 'battery driver (WMI)'}${battery.error ? ' · ' + esc(battery.error) : ''}</p>`;
    MK.hydrate(host);
    syncBatteryTimer();
  }

  /* ---------- Settings ---------- */
  function saveSettings() {
    MK.send('system.saveSettings', settings);
  }

  function renderSettings() {
    if (!root || !settings) return;
    const o = settings.overlay;
    $('#sysOverlayOn').checked = o.enabled;
    root.querySelectorAll('.sys-corner').forEach((b) => b.classList.toggle('active', b.dataset.pos === o.position));
    $('#sysOpacity').value = o.opacity;
    $('#sysOpacityVal').textContent = o.opacity + '%';
    MK.setRangeFill($('#sysOpacity'));
    $('#sysScale').value = o.scale;
    $('#sysScaleVal').textContent = o.scale + '%';
    MK.setRangeFill($('#sysScale'));
    root.querySelectorAll('[data-ov]').forEach((input) => { input.checked = Boolean(o[input.dataset.ov]); });
    root.querySelectorAll('[data-set]').forEach((input) => { input.checked = Boolean(settings[input.dataset.set]); });
    root.querySelectorAll('.sys-mini').forEach((mini) => {
      mini.style.opacity = '';
      const rows = mini.children;
      rows[0].style.display = o.showCpu ? '' : 'none';
      rows[1].style.display = o.showGpu ? '' : 'none';
      rows[2].style.display = o.showRam ? '' : 'none';
      rows[3].style.display = o.showFps ? '' : 'none';
    });
    $('#sysScreen').style.setProperty('--sys-op', o.opacity / 100);
    root.querySelectorAll('.sys-corner.active .sys-mini').forEach((m) => { m.style.opacity = String(o.opacity / 100); });
    renderFpsNote();
    renderAlerts();
    $('#sysElevBadge').className = 'badge ' + (elevated ? 'ok' : 'warn');
    $('#sysElevBadge').innerHTML = MK.icon('shield') + (elevated ? 'Administrator' : 'Standard user');
    $('#sysElevBadge').title = elevated ? 'All features available' : 'CPU temperatures, FPS, Windows temp files and all-users startup entries need administrator';
    renderWidget();
  }

  function renderFpsNote() {
    const note = $('#sysFpsNote');
    if (!note) return;
    const st = fpsInfo && fpsInfo.status;
    note.textContent = !elevated ? 'FPS needs administrator (the installed app runs as administrator).'
      : st === 'error' ? 'FPS unavailable: ' + (fpsInfo.error || 'the trace session could not start.')
        : 'Counts DirectX presents of the window in front, like PresentMon.';
    note.style.color = !elevated || st === 'error' ? 'var(--amber)' : '';
  }

  /* ---------- Sidebar widget ---------- */
  function buildWidget() {
    widget = document.createElement('div');
    widget.className = 'sys-widget hidden';
    widget.title = 'Open System';
    widget.innerHTML = `
      <div class="sys-wrow"><span>CPU</span><div class="sys-wbar"><span></span></div><b>--</b></div>
      <div class="sys-wrow"><span>RAM</span><div class="sys-wbar"><span></span></div><b>--</b></div>`;
    widget.addEventListener('click', () => MK.showView('system'));
    MK.addSidebarWidget(widget);
  }

  function renderWidget(s) {
    if (!widget) return;
    widget.classList.toggle('hidden', !(settings && settings.sidebarWidget));
    if (!s) return;
    const ramPct = s.ram.total > 0 ? (s.ram.used / s.ram.total) * 100 : 0;
    [[0, s.cpu.total], [1, ramPct]].forEach(([i, v]) => {
      const row = widget.children[i];
      const bar = row.children[1];
      bar.firstElementChild.style.width = `${Math.min(100, v)}%`;
      bar.className = 'sys-wbar ' + (v >= 90 ? 'bad' : v >= 75 ? 'warn' : '');
      row.children[2].textContent = `${Math.round(v)}%`;
    });
  }

  /* ---------- Events ---------- */
  function wire(el) {
    el.querySelector('#sysTabs').addEventListener('click', (e) => {
      const b = e.target.closest('[data-tab]');
      if (b) setTab(b.dataset.tab);
    });
    el.querySelector('#sysAppsTabs').addEventListener('click', (e) => {
      const b = e.target.closest('[data-apps]');
      if (!b) return;
      appsTab = b.dataset.apps;
      localStorage.setItem('sys.appsTab', appsTab);
      el.querySelectorAll('#sysAppsTabs button').forEach((x) => x.classList.toggle('active', x === b));
      if (lastStats && lastStats.apps) renderApps(lastStats.apps);
    });
    el.querySelectorAll('#sysAppsTabs button').forEach((x) => x.classList.toggle('active', x.dataset.apps === appsTab));
    el.querySelector('#sysApps').addEventListener('click', (e) => {
      const b = e.target.closest('[data-act="end"]');
      if (b) endTask(b.closest('.sys-app')._app);
    });
    el.querySelector('#sysTemps').addEventListener('click', (e) => {
      const b = e.target.closest('[data-act]');
      if (!b) return;
      if (b.dataset.act === 'pawnio') MK.send('system.openLink', { link: 'pawnio' });
      if (b.dataset.act === 'recheck') {
        MK.send('system.recheckSensors');
        MK.toast('Checking sensors again…');
      }
    });

    // Controls
    el.querySelector('#sysCtlRefresh').addEventListener('click', () => MK.send('system.controls'));
    el.querySelector('#sysToggles').addEventListener('click', (e) => {
      const bind = e.target.closest('[data-bind]');
      if (bind) {
        e.stopPropagation();
        const t = TOGGLES.find((x) => x.id === bind.dataset.bind);
        MK.bindKey({ type: 'system.toggle', target: t.id, label: actionLabel('system.toggle', t.id), name: t.label });
        return;
      }
      const tileEl = e.target.closest('[data-toggle]');
      if (tileEl && !tileEl.classList.contains('disabled')) runToggle(tileEl.dataset.toggle);
    });
    el.querySelector('#sysPlans').addEventListener('click', (e) => {
      const b = e.target.closest('[data-plan]');
      if (b && !b.classList.contains('active')) {
        el.querySelectorAll('.sys-plan').forEach((x) => x.classList.toggle('active', x === b));
        MK.send('system.powerPlan', { guid: b.dataset.plan });
      }
    });
    el.querySelector('#sysMonRefresh').addEventListener('click', () => {
      monitors = null;
      el.querySelector('#sysMonitors').innerHTML = '<div class="sys-loading"><span class="spinner"></span>Asking monitors over DDC/CI…</div>';
      MK.send('system.monitors');
    });
    const monHost = el.querySelector('#sysMonitors');
    monHost.addEventListener('input', (e) => {
      const input = e.target.closest('input[data-mon]');
      if (!input) return;
      MK.setRangeFill(input);
      input.nextElementSibling.textContent = input.value + '%';
      const m = (monitors || []).find((x) => x.id === input.dataset.mon);
      if (m) m[input.dataset.what] = Number(input.value);
      MK.send('system.setMonitor', { id: input.dataset.mon, what: input.dataset.what, value: Number(input.value) });
    });
    monHost.addEventListener('click', (e) => {
      const b = e.target.closest('[data-bindb]');
      if (!b) return;
      const dir = b.dataset.bindb;
      MK.bindKey({ type: 'system.brightness', target: dir, label: actionLabel('system.brightness', dir), name: dir === 'up' ? 'Brightness up' : 'Brightness down' });
    });

    // Startup
    el.querySelector('#sysStartupRefresh').addEventListener('click', () => MK.send('system.startup'));
    el.querySelector('#sysStartup').addEventListener('change', (e) => {
      const input = e.target.closest('[data-startup]');
      if (input) MK.send('system.setStartup', { id: input.dataset.startup, enabled: input.checked });
    });
    el.querySelector('#sysStartup').addEventListener('click', (e) => {
      const b = e.target.closest('[data-loc]');
      if (b) MK.send('system.openStartupLocation', { id: b.dataset.loc });
    });

    // Cleanup
    el.querySelector('#sysScanBtn').addEventListener('click', startScan);
    el.querySelector('#sysCleanBtn').addEventListener('click', startClean);
    el.querySelector('#sysCleanRows').addEventListener('change', (e) => {
      const input = e.target.closest('[data-clean]');
      if (!input || !settings) return;
      const set = new Set(settings.cleanTargets || []);
      if (input.checked) set.add(input.dataset.clean); else set.delete(input.dataset.clean);
      settings.cleanTargets = Array.from(set);
      saveSettings();
      renderCleanup();
    });

    // Windows settings links (only pages the host allows)
    el.addEventListener('click', (e) => {
      const b = e.target.closest('[data-settings]');
      if (b) MK.send('system.openSettings', { page: b.dataset.settings });
    });

    // Installed apps
    el.querySelector('#sysAppsRefresh').addEventListener('click', () => {
      apps = null;
      el.querySelector('#sysAppList').innerHTML = '<div class="list-empty"><span class="spinner sys-inline-spin"></span>Reading installed apps…</div>';
      MK.send('system.apps');
    });
    let appsTimer = 0;
    el.querySelector('#sysAppsSearch').addEventListener('input', (e) => {
      appsQuery = e.target.value.trim();
      clearTimeout(appsTimer);
      appsTimer = setTimeout(renderAppList, 120);
    });
    el.querySelector('#sysAppsKind').addEventListener('click', (e) => {
      const b = e.target.closest('[data-kind]');
      if (!b) return;
      appsKind = b.dataset.kind;
      localStorage.setItem('sys.appsKind', appsKind);
      el.querySelectorAll('#sysAppsKind button').forEach((x) => x.classList.toggle('active', x === b));
      renderAppList();
    });
    el.querySelectorAll('#sysAppsKind button').forEach((x) => x.classList.toggle('active', x.dataset.kind === appsKind));
    const sortSel = el.querySelector('#sysAppsSort');
    sortSel.value = appsSort;
    sortSel.addEventListener('change', () => {
      appsSort = sortSel.value;
      localStorage.setItem('sys.appsSort', appsSort);
      renderAppList();
    });
    el.querySelector('#sysAppList').addEventListener('click', (e) => {
      const un = e.target.closest('[data-uninstall]');
      if (un) { uninstallApp(un.dataset.uninstall); return; }
      const loc = e.target.closest('[data-app-loc]');
      if (loc) MK.send('system.openAppLocation', { id: loc.dataset.appLoc });
    });

    // Services
    el.querySelector('#sysSvcRefresh').addEventListener('click', () => MK.send('system.services'));
    let svcTimer = 0;
    el.querySelector('#sysSvcSearch').addEventListener('input', (e) => {
      svcQuery = e.target.value.trim();
      clearTimeout(svcTimer);
      svcTimer = setTimeout(renderServices, 120);
    });
    el.querySelector('#sysSvcFilter').addEventListener('click', (e) => {
      const b = e.target.closest('[data-f]');
      if (!b) return;
      svcFilter = b.dataset.f;
      localStorage.setItem('sys.svcFilter', svcFilter);
      el.querySelectorAll('#sysSvcFilter button').forEach((x) => x.classList.toggle('active', x === b));
      renderServices();
    });
    el.querySelectorAll('#sysSvcFilter button').forEach((x) => x.classList.toggle('active', x.dataset.f === svcFilter));
    const svcList = el.querySelector('#sysSvcList');
    svcList.addEventListener('click', (e) => {
      const op = e.target.closest('[data-svc-op]');
      if (op) { serviceOp(op.dataset.svc, op.dataset.svcOp); return; }
      const bind = e.target.closest('[data-svc-bind]');
      if (bind) {
        const sv = services.services.find((x) => x.name === bind.dataset.svcBind);
        MK.bindKey({ type: 'system.service', target: 'restart:' + sv.name, label: 'Restart ' + sv.displayName, name: 'Restart ' + sv.displayName });
        return;
      }
      const toggle = e.target.closest('[data-svc-toggle]');
      if (toggle) {
        const name = toggle.dataset.svcToggle;
        if (svcOpen.has(name)) svcOpen.delete(name); else svcOpen.add(name);
        renderServices();
      }
    });
    svcList.addEventListener('change', (e) => {
      const sel = e.target.closest('[data-svc-type]');
      if (sel) serviceStartType(sel.dataset.svcType, sel.value, sel);
    });

    // Alerts
    el.querySelector('#sysAlertsOn').addEventListener('change', (e) => {
      const a = alertSettings();
      if (!a) return;
      a.enabled = e.target.checked;
      saveSettings();
    });
    el.querySelector('#sysAlertTest').addEventListener('click', () => MK.send('system.alertTest'));
    el.querySelector('#sysAlertClear').addEventListener('click', () => MK.send('system.alertsClear'));
    el.querySelectorAll('[data-alert-global]').forEach((input) => input.addEventListener('change', () => {
      const a = alertSettings();
      if (!a) return;
      a[input.dataset.alertGlobal] = input.type === 'checkbox' ? input.checked : Number(input.value) || 1;
      saveSettings();
    }));
    el.querySelector('#sysAlertRows').addEventListener('change', (e) => {
      const input = e.target.closest('[data-alert-field]');
      const row = e.target.closest('[data-alert-key]');
      if (!input || !row) return;
      const field = input.dataset.alertField;
      let value = input.type === 'checkbox' ? input.checked : Number(input.value);
      if (input.type !== 'checkbox') {
        if (!Number.isFinite(value)) return;
        value = Math.min(Number(input.max), Math.max(Number(input.min), value));
        input.value = value;
      }
      input.blur();
      updateAlertRule(row.dataset.alertKey, field, value);
    });

    // Overlay + options
    el.querySelector('#sysOverlayOn').addEventListener('change', (e) => MK.send('system.overlay', { on: e.target.checked }));
    el.querySelector('#sysOverlayBind').addEventListener('click', () =>
      MK.bindKey({ type: 'system.overlay', target: 'toggle', label: actionLabel('system.overlay', 'toggle'), name: 'Overlay' }));
    el.querySelector('#sysScreen').addEventListener('click', (e) => {
      const b = e.target.closest('[data-pos]');
      if (!b || !settings) return;
      settings.overlay.position = b.dataset.pos;
      renderSettings();
      saveSettings();
    });
    [['#sysOpacity', 'opacity', '#sysOpacityVal'], ['#sysScale', 'scale', '#sysScaleVal']].forEach(([sel, key, label]) => {
      const input = el.querySelector(sel);
      let timer = 0;
      input.addEventListener('input', () => {
        if (!settings) return;
        settings.overlay[key] = Number(input.value);
        el.querySelector(label).textContent = input.value + '%';
        MK.setRangeFill(input);
        clearTimeout(timer);
        timer = setTimeout(saveSettings, 250);
      });
    });
    el.querySelectorAll('[data-ov]').forEach((input) => input.addEventListener('change', () => {
      if (!settings) return;
      settings.overlay[input.dataset.ov] = input.checked;
      renderSettings();
      saveSettings();
    }));
    el.querySelectorAll('[data-set]').forEach((input) => input.addEventListener('change', () => {
      if (!settings) return;
      settings[input.dataset.set] = input.checked;
      renderSettings();
      saveSettings();
      sendWatch();
    }));
  }

  /* ---------- Host messages ---------- */
  MK.on('system.settings', (p) => {
    settings = p.settings;
    elevated = Boolean(p.elevated);
    fpsInfo = p.fps || fpsInfo;
    renderSettings();
    sendWatch();
  });

  MK.on('system.stats', (s) => {
    renderWidget(s);
    if (!root || !s.full) return;
    push(hist.cpu, s.cpu.total);
    push(hist.gpu, s.gpu.total);
    push(hist.ram, s.ram.total > 0 ? (s.ram.used / s.ram.total) * 100 : 0);
    push(hist.net, s.net.down);
    if (s.drives) lastDrives = s.drives;
    lastStats = s;
    if (s.fps) {
      fpsInfo = { status: s.fps.status, error: s.fps.error };
      renderFpsNote();
    }
    renderTiles(s);
    renderTemps(s.temps);
    renderCores(s);
    if (s.drives) renderDrives(lastDrives);
    renderApps(s.apps);
    if (tab === 'alerts') updateAlertLive();
  });

  MK.on('system.controls', (c) => {
    controls = c;
    if (!root) return;
    renderToggles();
    renderPlans();
  });

  MK.on('system.monitors', (p) => {
    monitors = p.monitors || [];
    if (root) renderMonitors();
  });

  MK.on('system.startup', (p) => {
    startup = p;
    if (root) renderStartup();
  });

  MK.on('system.scan', (p) => {
    scan = p;
    scanning = false;
    if (root) renderCleanup();
  });

  MK.on('system.cleaned', (p) => {
    cleaning = false;
    lastClean = p;
    if (!p.dryRun) MK.toast(`Freed ${MK.formatBytes(p.freed)}.`, 'success');
    // Rescan to show what is left.
    scanning = true;
    if (root) renderCleanup();
    MK.send('system.scan');
  });

  MK.on('system.apps', (p) => {
    apps = p;
    uninstalling.clear();
    if (root) renderAppList();
  });

  MK.on('system.appSizes', (p) => {
    if (!apps || !apps.apps) return;
    Object.entries(p.sizes || {}).forEach(([id, size]) => {
      const a = apps.apps.find((x) => x.id === id);
      if (!a) return;
      a.sizePending = false;
      if (size) { a.size = size; a.sizeSource = 'measured'; }
    });
    if (root && tab === 'apps') renderAppList();
  });

  MK.on('system.uninstallResult', (p) => {
    uninstalling.delete(p.id);
    if (p.dryRun) MK.toast(`Dry run: ${p.plan || ''}${p.error ? ' · ' + p.error : ''}`, p.error ? 'error' : 'info');
    else if (!p.error) MK.toast('Uninstaller started. The list updates when the app is gone.', 'success');
    if (root) renderAppList();
  });

  MK.on('system.services', (p) => {
    services = p;
    svcPending.clear();
    if (root) renderServices();
  });

  MK.on('system.serviceResult', (p) => {
    if (p.dryRun) {
      svcPending.delete(p.name);
      MK.toast(`Dry run: ${p.plan || ''}${p.error ? ' · ' + p.error : ''}`, p.error ? 'error' : 'info');
      if (root) renderServices();
      return;
    }
    if (p.error) {
      svcPending.delete(p.name);
      MK.toast(p.error, 'error');
      if (root) renderServices();
    } else {
      const done = { start: 'started', stop: 'stopped', restart: 'restarted', startType: 'start type changed' }[p.op] || 'done';
      MK.toast(`${p.name}: ${done}.`, 'success');
    }
  });

  MK.on('system.drives', (p) => {
    alertDrives = p.drives || [];
    if (root && tab === 'alerts') renderAlerts();
  });

  MK.on('system.alertStatus', (p) => {
    alertStatus = p;
    if (root && tab === 'alerts') { updateAlertLive(); renderAlertHistory(); }
  });

  MK.on('system.alertFired', () => MK.send('system.alertStatus'));

  MK.on('system.battery', (p) => {
    battery = p;
    if (root) renderBattery();
  });

  MK.on('system.showTab', (p) => {
    if (!root || !p.tab) return;
    MK.showView('system');
    setTab(p.tab);
  });

  MK.on('system.dryRun', (p) => {
    MK.toast(`Dry run: ${p.plan || ''}${p.error ? ' · ' + p.error : ''}`, p.error ? 'error' : 'info');
  });

  /* ---------- View ---------- */
  MK.registerView({
    id: 'system',
    title: 'System',
    subtitle: 'Performance, controls, apps, services and alerts',
    icon: 'gauge',
    order: 50,
    mount(el) {
      root = el;
      el.innerHTML = markup();
      wire(el);
      renderToggles();
      setTab(tab);
    },
    onShow() {
      sendWatch();
      loadTab();
    },
    onHide() {
      sendWatch();
      syncBatteryTimer();
    }
  });

  document.addEventListener('visibilitychange', sendWatch);
  buildWidget();

  /* ---------- Macro actions ---------- */
  const ACTIONS = [
    { type: 'system.toggle', target: 'darkmode', label: 'Toggle dark mode', icon: 'moon', description: 'Switch apps and Windows between dark and light' },
    { type: 'system.toggle', target: 'nightlight', label: 'Night light settings', icon: 'sunset', description: 'Open Windows night light settings' },
    { type: 'system.toggle', target: 'wifi', label: 'Toggle Wi-Fi', icon: 'wifi', description: 'Turn the Wi-Fi radio on or off' },
    { type: 'system.toggle', target: 'bluetooth', label: 'Toggle Bluetooth', icon: 'bluetooth', description: 'Turn the Bluetooth radio on or off' },
    { type: 'system.toggle', target: 'showdesktop', label: 'Show desktop', icon: 'monitor', description: 'Minimise all windows' },
    { type: 'system.toggle', target: 'lock', label: 'Lock PC', icon: 'lock', description: 'Lock the workstation' },
    { type: 'system.toggle', target: 'sleep', label: 'Sleep', icon: 'power', description: 'Put the PC to sleep' },
    { type: 'system.powerplan', target: 'balanced', label: 'Balanced power plan', icon: 'scale' },
    { type: 'system.powerplan', target: 'high', label: 'High performance plan', icon: 'zap' },
    { type: 'system.powerplan', target: 'saver', label: 'Power saver plan', icon: 'leaf' },
    { type: 'system.powerplan', target: 'cycle', label: 'Next power plan', icon: 'refresh-cw', description: 'Cycle through the power plans' },
    { type: 'system.brightness', target: 'up', label: 'Brightness up', icon: 'sun', description: 'All monitors +10%' },
    { type: 'system.brightness', target: 'down', label: 'Brightness down', icon: 'sun-dim', description: 'All monitors -10%' },
    { type: 'system.overlay', target: 'toggle', label: 'Toggle game overlay', icon: 'layers', description: 'Show or hide the stats overlay' },
    { type: 'system.alerts', target: 'toggle', label: 'Pause / resume alerts', icon: 'bell', description: 'Turn all usage alerts on or off' },
    { type: 'system.show', target: 'apps', label: 'Open installed apps', icon: 'package', description: 'Show the uninstaller' },
    { type: 'system.show', target: 'services', label: 'Open services', icon: 'cog', description: 'Show the services manager' },
    { type: 'system.show', target: 'battery', label: 'Open battery health', icon: 'battery' },
    { type: 'system.service', target: '*', label: 'Service', icon: 'cog', description: 'Start, stop or restart a service', matchAnyTarget: true, hidden: true }
  ].map((a) => Object.assign({ group: 'System' }, a));

  function actionLabel(type, target) {
    const a = ACTIONS.find((x) => x.type === type && x.target === target);
    return a ? a.label : target;
  }

  MK.registerActions(ACTIONS);
  MK.send('system.get');
})();
