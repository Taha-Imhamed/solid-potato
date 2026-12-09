/* Devices view: Bluetooth devices + batteries + one-key connect, USB devices, mouse settings and
   pointer-speed presets, controller tester (Gamepad API), webcam preview and settings, printers and
   queues, and safe eject for USB drives.
   Host module: Modules/Devices/DevicesModule.cs (+ DevicesModule.Tools.cs) */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    'bluetooth': '<path d="m7 7 10 10-5 5V2l5 5L7 17"/>',
    'bluetooth-connected': '<path d="m7 7 10 10-5 5V2l5 5L7 17"/><line x1="18" x2="21" y1="12" y2="12"/><line x1="3" x2="6" y1="12" y2="12"/>',
    'bluetooth-off': '<path d="m17 17-5 5V12l-5 5"/><path d="m2 2 20 20"/><path d="M14.5 9.5 17 7l-5-5v4.5"/>',
    'battery': '<rect width="16" height="10" x="2" y="7" rx="2" ry="2"/><line x1="22" x2="22" y1="11" y2="13"/>',
    'battery-low': '<rect width="16" height="10" x="2" y="7" rx="2" ry="2"/><line x1="22" x2="22" y1="11" y2="13"/><line x1="6" x2="6" y1="11" y2="13"/>',
    'battery-medium': '<rect width="16" height="10" x="2" y="7" rx="2" ry="2"/><line x1="22" x2="22" y1="11" y2="13"/><line x1="6" x2="6" y1="11" y2="13"/><line x1="10" x2="10" y1="11" y2="13"/>',
    'battery-full': '<rect width="16" height="10" x="2" y="7" rx="2" ry="2"/><line x1="22" x2="22" y1="11" y2="13"/><line x1="6" x2="6" y1="11" y2="13"/><line x1="10" x2="10" y1="11" y2="13"/><line x1="14" x2="14" y1="11" y2="13"/>',
    'battery-warning': '<path d="M10 17h.01"/><path d="M10 7v6"/><path d="M14 7h2a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2h-2"/><path d="M22 11v2"/><path d="M6 7H4a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h2"/>',
    'battery-charging': '<path d="M15 7h1a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2h-2"/><path d="M6 7H4a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h1"/><path d="m11 7-3 5h4l-3 5"/><line x1="22" x2="22" y1="11" y2="13"/>',
    'usb': '<circle cx="10" cy="7" r="1"/><circle cx="4" cy="20" r="1"/><path d="M4.7 19.3 19 5"/><path d="m21 3-3 1 2 2Z"/><path d="M9.26 7.68 5 12l2 5"/><path d="m10 14 5 2 3.5-3.5"/><path d="m18 12 1-1 1 1-1 1Z"/>',
    'mouse': '<rect x="5" y="2" width="14" height="20" rx="7"/><path d="M12 6v4"/>',
    'gamepad': '<line x1="6" x2="10" y1="12" y2="12"/><line x1="8" x2="8" y1="10" y2="14"/><line x1="15" x2="15.01" y1="13" y2="13"/><line x1="18" x2="18.01" y1="11" y2="11"/><rect width="20" height="12" x="2" y="6" rx="2"/>',
    'smartphone': '<rect width="14" height="20" x="5" y="2" rx="2" ry="2"/><path d="M12 18h.01"/>',
    'laptop': '<path d="M20 16V7a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v9m16 0H4m16 0 1.28 2.55a1 1 0 0 1-.9 1.45H3.62a1 1 0 0 1-.9-1.45L4 16"/>',
    'watch': '<circle cx="12" cy="12" r="6"/><polyline points="12 10 12 12 13 13"/><path d="m16.13 7.66-.81-4.05a2 2 0 0 0-2-1.61h-2.68a2 2 0 0 0-2 1.61l-.78 4.05"/><path d="m7.88 16.36.8 4a2 2 0 0 0 2 1.61h2.72a2 2 0 0 0 2-1.61l.81-4.05"/>',
    'hard-drive': '<line x1="22" x2="2" y1="12" y2="12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><line x1="6" x2="6.01" y1="16" y2="16"/><line x1="10" x2="10.01" y1="16" y2="16"/>',
    'printer': '<path d="M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2"/><path d="M6 9V3a1 1 0 0 1 1-1h10a1 1 0 0 1 1 1v6"/><rect x="6" y="14" width="12" height="8" rx="1"/>',
    'network': '<rect x="16" y="16" width="6" height="6" rx="1"/><rect x="2" y="16" width="6" height="6" rx="1"/><rect x="9" y="2" width="6" height="6" rx="1"/><path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/><path d="M12 12V8"/>',
    'key': '<path d="m15.5 7.5 2.3 2.3a1 1 0 0 0 1.4 0l2.1-2.1a1 1 0 0 0 0-1.4L19 4"/><path d="m21 2-9.6 9.6"/><circle cx="7.5" cy="15.5" r="5.5"/>',
    'unplug': '<path d="m19 5 3-3"/><path d="m2 22 3-3"/><path d="M6.3 20.3a2.4 2.4 0 0 0 3.4 0L12 18l-6-6-2.3 2.3a2.4 2.4 0 0 0 0 3.4Z"/><path d="M7.5 13.5 10 11"/><path d="M10.5 16.5 13 14"/><path d="m12 6 6 6 2.3-2.3a2.4 2.4 0 0 0 0-3.4l-2.6-2.6a2.4 2.4 0 0 0-3.4 0Z"/>',
    'keyboard-key': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M8 13h8"/>',
    'mouse-pointer-2': '<path d="M4.037 4.688a.495.495 0 0 1 .651-.651l16 6.5a.5.5 0 0 1-.063.947l-6.124 1.58a2 2 0 0 0-1.438 1.435l-1.579 6.126a.5.5 0 0 1-.947.063z"/>',
    'mouse-pointer-click': '<path d="M14 4.1 12 6"/><path d="m5.1 8-2.9-.8"/><path d="m6 12-1.9 2"/><path d="M7.2 2.2 8 5.1"/><path d="M9.037 9.69a.498.498 0 0 1 .653-.653l11 4.5a.5.5 0 0 1-.074.949l-4.349 1.041a1 1 0 0 0-.74.739l-1.04 4.35a.5.5 0 0 1-.95.074z"/>',
    'move-vertical': '<path d="M12 2v20"/><path d="m8 18 4 4 4-4"/><path d="m8 6 4-4 4 4"/>',
    'move-horizontal': '<path d="m18 8 4 4-4 4"/><path d="M2 12h20"/><path d="m6 8-4 4 4 4"/>',
    'sun': '<circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/>',
    'contrast': '<circle cx="12" cy="12" r="10"/><path d="M12 18a6 6 0 0 0 0-12v12z"/>',
    'droplet': '<path d="M12 22a7 7 0 0 0 7-7c0-2-1-3.9-3-5.5s-3.5-4-4-6.5c-.5 2.5-2 4.9-4 6.5C6 11.1 5 13 5 15a7 7 0 0 0 7 7z"/>',
    'diamond': '<path d="M2.7 10.3a2.41 2.41 0 0 0 0 3.41l7.59 7.59a2.41 2.41 0 0 0 3.41 0l7.59-7.59a2.41 2.41 0 0 0 0-3.41l-7.59-7.59a2.41 2.41 0 0 0-3.41 0Z"/>',
    'thermometer': '<path d="M14 4v10.54a4 4 0 1 1-4 0V4a2 2 0 0 1 4 0Z"/>',
    'aperture': '<circle cx="12" cy="12" r="10"/><path d="m14.31 8 5.74 9.94"/><path d="M9.69 8h11.48"/><path d="m7.38 12 5.74-9.94"/><path d="M9.69 16 3.95 6.06"/><path d="M14.31 16H2.83"/><path d="m16.62 12-5.74 9.94"/>',
    'focus': '<circle cx="12" cy="12" r="3"/><path d="M3 7V5a2 2 0 0 1 2-2h2"/><path d="M17 3h2a2 2 0 0 1 2 2v2"/><path d="M21 17v2a2 2 0 0 1-2 2h-2"/><path d="M7 21H5a2 2 0 0 1-2-2v-2"/>',
    'zoom-in': '<circle cx="11" cy="11" r="8"/><line x1="21" x2="16.65" y1="21" y2="16.65"/><line x1="11" x2="11" y1="8" y2="14"/><line x1="8" x2="14" y1="11" y2="11"/>',
    'palette': '<circle cx="13.5" cy="6.5" r=".5" fill="currentColor"/><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"/><circle cx="8.5" cy="7.5" r=".5" fill="currentColor"/><circle cx="6.5" cy="12.5" r=".5" fill="currentColor"/><path d="M12 2C6.5 2 2 6.5 2 12s4.5 10 10 10c.926 0 1.648-.746 1.648-1.688 0-.437-.18-.835-.437-1.125-.29-.289-.438-.652-.438-1.125a1.64 1.64 0 0 1 1.668-1.668h1.996c3.051 0 5.555-2.503 5.555-5.554C21.965 6.012 17.461 2 12 2z"/>',
    'vibrate': '<path d="m2 8 2 2-2 2 2 2-2 2"/><path d="m22 8-2 2 2 2-2 2 2 2"/><rect width="8" height="14" x="8" y="5" rx="1"/>',
    'video-off': '<path d="M10.66 6H14a2 2 0 0 1 2 2v2.5l5.248-3.062A.5.5 0 0 1 22 7.87v8.196"/><path d="M16 16a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h2"/><path d="m2 2 20 20"/>',
    'eject': '<path d="m18 9-6-6-6 6"/><path d="M12 3v14"/><path d="M5 21h14"/>',
    'file-text': '<path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M10 9H8"/><path d="M16 13H8"/><path d="M16 17H8"/>',
    'list': '<path d="M3 12h.01"/><path d="M3 18h.01"/><path d="M3 6h.01"/><path d="M8 12h13"/><path d="M8 18h13"/><path d="M8 6h13"/>',
    'rotate-ccw': '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/>',
    'chevron-down': '<path d="m6 9 6 6 6-6"/>',
    'chevron-right': '<path d="m9 18 6-6-6-6"/>',
    'folder-open': '<path d="m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2"/>',
    'sd-card': '<path d="M6 22a2 2 0 0 1-2-2V6l4-4h10a2 2 0 0 1 2 2v16a2 2 0 0 1-2 2Z"/><path d="M8 10V7.5"/><path d="M12 6v4"/><path d="M16 6v4"/>',
    'gauge': '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
    'repeat': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
    'shield-check': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="m9 12 2 2 4-4"/>'
  });

  const TABS = [
    { id: 'wireless', label: 'Bluetooth & USB', icon: 'bluetooth' },
    { id: 'mouse', label: 'Mouse', icon: 'mouse' },
    { id: 'controllers', label: 'Controllers', icon: 'gamepad' },
    { id: 'webcam', label: 'Webcam', icon: 'camera' },
    { id: 'printers', label: 'Printers', icon: 'printer' },
    { id: 'drives', label: 'USB drives', icon: 'hard-drive' }
  ];

  const KIND = {
    headset: { icon: 'headphones', label: 'Headset' },
    speaker: { icon: 'speaker', label: 'Speaker' },
    mouse: { icon: 'mouse', label: 'Mouse' },
    keyboard: { icon: 'keyboard', label: 'Keyboard' },
    controller: { icon: 'gamepad', label: 'Controller' },
    phone: { icon: 'smartphone', label: 'Phone' },
    computer: { icon: 'laptop', label: 'Computer' },
    watch: { icon: 'watch', label: 'Watch' },
    other: { icon: 'bluetooth', label: 'Bluetooth device' }
  };

  const USB_KIND = {
    keyboard: 'Keyboard', mouse: 'Mouse', camera: 'Camera', headphones: 'Audio', 'hard-drive': 'Storage',
    bluetooth: 'Bluetooth adapter', network: 'Network adapter', printer: 'Printer', plug: 'Serial port',
    gamepad: 'Game controller', key: 'Security device', usb: 'USB device'
  };

  const state = {
    bt: { ready: false, devices: [], controllers: [] },
    usb: { ready: false, devices: [] },
    settings: null,
    failures: {},
    showBuiltIn: false,
    actionSig: '',
    tab: 'wireless',
    visible: false,
    mouse: null,
    presetSig: null,
    printers: null,       // { printers, jobs, error }
    openQueues: {},       // printer name -> expanded
    drives: null,         // { drives, error }
    ejecting: null,       // drive letter or 'all'
    ejectResult: {},      // letter -> { ok, message }
    cams: null,           // DirectShow cameras [{ index, name, vidPid, path }]
    camId: '',            // selected DirectShow path (or 'b:<deviceId>' when only the browser lists it)
    camProps: null,       // { path, properties, error }
    stream: null,
    streamBusy: false,
    lastSnapshot: null,
    padIndex: null,
    deadZone: Number(localStorage.getItem('mk.dev.deadzone') || 10)
  };
  let root = null;
  let widget = null;
  const edited = {};      // control key -> time of the user's last change (host updates wait a moment)
  const timers = {};

  function throttle(key, fn, ms) {
    const t = timers[key];
    if (t && t.pending) { t.fn = fn; return; }
    const run = () => { const x = timers[key]; timers[key] = null; x.fn(); };
    timers[key] = { pending: true, fn };
    setTimeout(run, ms);
  }

  function recentlyEdited(key) { return Date.now() - (edited[key] || 0) < 1500; }

  /* ---------- helpers ---------- */

  function batteryIcon(p, charging) {
    if (charging) return 'battery-charging';
    if (p == null) return 'battery';
    if (p <= 15) return 'battery-warning';
    if (p <= 40) return 'battery-low';
    if (p <= 75) return 'battery-medium';
    return 'battery-full';
  }

  function batteryClass(p) {
    const low = state.settings ? state.settings.lowBatteryLevel : 20;
    if (p == null) return '';
    if (p <= low) return 'bad';
    if (p <= Math.max(low + 20, 40)) return 'warn';
    return 'ok';
  }

  function batteryHtml(p, charging, title) {
    return `<div class="dev-batt ${batteryClass(p)}" title="${esc(title || 'Battery')}">
      ${MK.icon(batteryIcon(p, charging))}
      <div class="dev-batt-bar"><span style="width:${Math.max(4, p)}%"></span></div>
      <b>${p}%</b>
    </div>`;
  }

  function bindingChip(deviceId) {
    const bindings = ['devices.btconnect', 'devices.bttoggle', 'devices.btdisconnect']
      .flatMap((type) => MK.bindingsFor(type, deviceId));
    if (bindings.length === 0) return '';
    const b = bindings[0];
    const more = bindings.length > 1 ? ` +${bindings.length - 1}` : '';
    return `<span class="dev-keychip" title="${esc(MK.describeBinding(b))}">${MK.icon('keyboard')}<span>${esc(b.keyName)}${more}</span></span>`;
  }

  /* ---------- Bluetooth ---------- */

  function renderBluetooth() {
    if (!root) return;
    const list = root.querySelector('#devBtList');
    const bt = state.bt;
    root.querySelector('#devBtCount').textContent = bt.ready
      ? `${bt.devices.length} paired · ${bt.devices.filter((d) => d.connected).length} connected`
      : 'Looking for paired devices…';

    if (bt.error) {
      list.innerHTML = `<div class="list-empty">${MK.icon('bluetooth-off')} ${esc(bt.error)}</div>`;
      return;
    }
    if (!bt.ready && bt.devices.length === 0) {
      list.innerHTML = '<div class="list-empty dev-loading"><span class="spinner"></span>Reading paired Bluetooth devices…</div>';
      return;
    }
    if (bt.devices.length === 0) {
      list.innerHTML = `<div class="list-empty">No paired Bluetooth devices. Pair one in Windows Bluetooth settings.</div>`;
      return;
    }

    list.innerHTML = bt.devices.map((d) => {
      const kind = KIND[d.kind] || KIND.other;
      const failure = state.failures[d.id];
      const sub = [
        `<span class="dev-state ${d.connected ? 'on' : ''}"><i></i>${d.connected ? 'Connected' : 'Not connected'}</span>`,
        esc(kind.label),
        d.isLe ? 'Bluetooth LE' : 'Classic'
      ].join('<span class="dev-sep">·</span>');
      const battery = d.connected && d.battery != null
        ? batteryHtml(d.battery, false, d.batterySource === 'gatt' ? 'Battery (GATT Battery Service)' : 'Battery reported by Windows')
        : '';
      let actions;
      if (d.hasAudio) {
        const label = d.busy ? (d.connected ? 'Disconnecting…' : 'Connecting…') : (d.connected ? 'Disconnect' : 'Connect');
        actions = `
          <button class="btn btn-ghost small" data-act="bind" type="button" title="Bind a macro key that connects ${esc(d.name)}">${MK.icon('keyboard')}Bind to key</button>
          <button class="btn ${d.connected ? 'btn-ghost' : 'btn-primary'} small dev-connect" data-act="${d.connected ? 'disconnect' : 'connect'}" type="button" ${d.busy ? 'disabled' : ''}>
            ${d.busy ? '<span class="spinner"></span>' : MK.icon(d.connected ? 'unplug' : 'bluetooth-connected')}${label}</button>`;
      } else {
        actions = `<button class="btn btn-ghost small" data-act="settings" type="button" title="Windows connects this device itself. Manage it in Bluetooth settings.">${MK.icon('external-link')}Settings</button>`;
      }
      return `
        <div class="list-row dev-bt-row ${d.connected ? 'connected' : ''}" data-id="${esc(d.id)}">
          <div class="list-icon dev-icon ${d.connected ? '' : 'off'}">${MK.icon(kind.icon)}</div>
          <div class="list-main">
            <strong>${esc(d.name)}</strong>
            <span class="dev-sub">${sub}</span>
            ${failure ? `<span class="dev-fail">${MK.icon('circle-alert')}${esc(failure)}</span>` : ''}
          </div>
          ${bindingChip(d.id)}
          ${battery}
          <div class="dev-actions">${actions}</div>
        </div>`;
    }).join('');

    list.querySelectorAll('.dev-bt-row').forEach((row) => {
      const device = bt.devices.find((d) => d.id === row.dataset.id);
      row.querySelectorAll('button[data-act]').forEach((button) => button.addEventListener('click', () => {
        const act = button.dataset.act;
        delete state.failures[device.id];
        if (act === 'connect' || act === 'disconnect') {
          device.busy = true;
          renderBluetooth();
          MK.send('devices.' + act, { id: device.id });
        } else if (act === 'bind') {
          MK.bindKey({ type: 'devices.btconnect', target: device.id, label: 'Connect ' + device.name, name: 'Connect ' + device.name });
        } else if (act === 'settings') {
          MK.send('devices.openSettings');
        }
      }));
    });
  }

  function renderBatteries() {
    if (!root) return;
    const items = [];
    state.bt.devices.filter((d) => d.connected && d.battery != null).forEach((d) => {
      items.push({ name: d.name, icon: (KIND[d.kind] || KIND.other).icon, pct: d.battery, sub: d.batterySource === 'gatt' ? 'Bluetooth LE battery service' : 'Bluetooth' });
    });
    (state.bt.controllers || []).forEach((c) => {
      items.push({ name: c.name, icon: 'gamepad', pct: c.percent, charging: c.charging, sub: c.charging ? 'Charging' : 'Game controller' });
    });
    const section = root.querySelector('#devBattSection');
    section.classList.toggle('hidden', items.length === 0);
    root.querySelector('#devBattGrid').innerHTML = items.map((it) => `
      <div class="stat-tile dev-batt-tile">
        <div class="stat-label">${MK.icon(it.icon)}<span>${esc(it.name)}</span></div>
        <div class="dev-batt-value ${batteryClass(it.pct)}">${MK.icon(batteryIcon(it.pct, it.charging))}<span>${it.pct}<small>%</small></span></div>
        <div class="meter ${batteryClass(it.pct) === 'bad' ? 'bad' : batteryClass(it.pct) === 'warn' ? 'warn' : ''}"><span style="width:${it.pct}%"></span></div>
        <div class="stat-sub">${esc(it.sub)}</div>
      </div>`).join('');
  }

  /** Shortcut-editor actions for each paired audio device. */
  function registerDeviceActions() {
    const audio = state.bt.devices.filter((d) => d.hasAudio);
    const sig = audio.map((d) => d.id + '|' + d.name).sort().join('\n');
    if (sig === state.actionSig) return;
    state.actionSig = sig;
    ['devices.btconnect', 'devices.btdisconnect', 'devices.bttoggle'].forEach((t) => MK.unregisterActions(t));
    const list = [];
    audio.forEach((d) => {
      const icon = (KIND[d.kind] || KIND.other).icon;
      list.push({ type: 'devices.btconnect', target: d.id, label: 'Connect ' + d.name, icon: 'bluetooth-connected', group: 'Devices', description: `Connect ${d.name} and show its battery` });
      list.push({ type: 'devices.bttoggle', target: d.id, label: 'Connect / disconnect ' + d.name, icon, group: 'Devices' });
      list.push({ type: 'devices.btdisconnect', target: d.id, label: 'Disconnect ' + d.name, icon: 'bluetooth-off', group: 'Devices' });
    });
    if (list.length) MK.registerActions(list);
  }

  /* ---------- sidebar widget ---------- */

  function renderWidget() {
    if (!widget) return;
    const candidates = state.bt.devices.filter((d) => d.connected && d.battery != null);
    const pick = candidates.find((d) => d.kind === 'headset') || candidates.find((d) => d.hasAudio) || candidates[0];
    widget.classList.toggle('hidden', !pick);
    if (!pick) return;
    const cls = batteryClass(pick.battery);
    widget.title = `${pick.name}: battery ${pick.battery}%`;
    widget.innerHTML = `
      <span class="dev-widget-icon">${MK.icon((KIND[pick.kind] || KIND.other).icon)}</span>
      <span class="dev-widget-main">
        <strong>${esc(pick.name)}</strong>
        <span class="dev-widget-bar ${cls}"><span style="width:${pick.battery}%"></span></span>
      </span>
      <b class="dev-widget-pct ${cls}">${pick.battery}%</b>`;
  }

  /* ---------- USB ---------- */

  function renderUsb() {
    if (!root) return;
    const list = root.querySelector('#devUsbList');
    const usb = state.usb;
    const external = usb.devices.filter((d) => !d.builtIn);
    const builtIn = usb.devices.filter((d) => d.builtIn);
    root.querySelector('#devUsbCount').textContent = usb.ready
      ? `${external.length} plugged in${builtIn.length ? ` · ${builtIn.length} built in` : ''}`
      : 'Reading USB devices…';
    const toggle = root.querySelector('#devUsbBuiltIn');
    toggle.classList.toggle('hidden', builtIn.length === 0);
    toggle.innerHTML = state.showBuiltIn ? `${MK.icon('minus')}Hide built-in` : `${MK.icon('plus')}Show built-in (${builtIn.length})`;

    if (usb.error) {
      list.innerHTML = `<div class="list-empty">${esc(usb.error)}</div>`;
      return;
    }
    if (!usb.ready) {
      list.innerHTML = '<div class="list-empty dev-loading"><span class="spinner"></span>Reading USB devices…</div>';
      return;
    }
    const shown = state.showBuiltIn ? external.concat(builtIn) : external;
    if (shown.length === 0) {
      list.innerHTML = '<div class="list-empty">No external USB devices are plugged in.</div>';
      return;
    }
    list.innerHTML = shown.map((d) => {
      const sub = [USB_KIND[d.kind] || d.className || 'USB device'];
      if (d.name !== d.deviceName && d.deviceName) sub.push(d.deviceName);
      if (d.vidPid) sub.push(d.vidPid);
      return `
        <div class="list-row dev-usb-row ${d.builtIn ? 'builtin' : ''}">
          <div class="list-icon">${MK.icon(d.kind || 'usb')}</div>
          <div class="list-main"><strong>${esc(d.name)}</strong><span>${sub.map(esc).join(' · ')}</span></div>
          ${d.builtIn ? '<span class="badge">Built-in</span>' : '<span class="badge ok">Connected</span>'}
        </div>`;
    }).join('');
  }

  /* ---------- settings ---------- */

  function renderSettings() {
    if (!root || !state.settings) return;
    const s = state.settings;
    root.querySelector('#devLowToggle').checked = s.lowBatteryAlert;
    root.querySelector('#devLowLevel').value = String(s.lowBatteryLevel);
    root.querySelector('#devLowLevel').disabled = !s.lowBatteryAlert;
    root.querySelector('#devDefaultToggle').checked = s.setDefaultOnConnect;
    root.querySelector('#devDefaultToggle').disabled = !s.audioAvailable;
    root.querySelector('#devUsbPageToggle').checked = s.usbPageAlerts;
    root.querySelector('#devUsbTrayToggle').checked = s.usbTrayAlerts;
  }

  function saveSettings() {
    const s = {
      lowBatteryAlert: root.querySelector('#devLowToggle').checked,
      lowBatteryLevel: Number(root.querySelector('#devLowLevel').value),
      setDefaultOnConnect: root.querySelector('#devDefaultToggle').checked,
      usbPageAlerts: root.querySelector('#devUsbPageToggle').checked,
      usbTrayAlerts: root.querySelector('#devUsbTrayToggle').checked
    };
    MK.send('devices.setSettings', s);
  }

  function settingRow(id, iconName, title, text, extra = '') {
    return `
      <div class="dev-setting">
        <span class="dev-setting-icon">${MK.icon(iconName)}</span>
        <div class="dev-setting-text"><strong>${title}</strong><span>${text}</span></div>
        ${extra}
        <label class="switch"><input id="${id}" type="checkbox" /><span class="slider"></span></label>
      </div>`;
  }

  /* ---------- mouse ---------- */

  function rangeCtl(id, key, title, min, max, step, scale) {
    return `
      <div class="dev-ctl">
        <div class="dev-ctl-head"><strong>${title}</strong><span class="dev-ctl-val" id="${id}Val">–</span></div>
        <input class="range" type="range" id="${id}" data-key="${key}" min="${min}" max="${max}" step="${step}" value="${min}" />
        ${scale ? `<div class="dev-ctl-scale">${scale.map((t) => `<span>${t}</span>`).join('')}</div>` : ''}
      </div>`;
  }

  function mouseMarkup() {
    return `
      <div class="notice dev-dpi-note">${MK.icon('info')}<div><b>DPI and pointer speed are not the same.</b> A mouse's hardware DPI (sensor resolution) is set by its own software or a DPI button on the mouse. Windows only scales how far the pointer moves, for every mouse at once. The speed presets below switch that scaling from a macro key, which works like a DPI switch.</div></div>
      <div class="dev-mouse-grid">
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="mouse-pointer-2"></i></span><div><h3>Pointer</h3><p id="devMouseHw">How far the pointer moves.</p></div></div></div>
          <div class="card-body stack">
            ${rangeCtl('devSpeed', 'speed', 'Pointer speed', 1, 20, 1, ['Slow', 'Default 10', 'Fast'])}
            ${settingRow('devPrecision', 'crosshair', 'Enhance pointer precision', 'Acceleration: quick flicks move further. Gamers often turn it off.')}
          </div>
        </section>
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="move-vertical"></i></span><div><h3>Scrolling</h3><p>What one notch of the wheel does.</p></div></div></div>
          <div class="card-body stack">
            ${rangeCtl('devScrollLines', 'scrollLines', 'Lines per notch', 1, 100, 1, ['1', '100'])}
            ${settingRow('devScrollPage', 'file-text', 'One screen at a time', 'Each notch scrolls a whole page.')}
            ${rangeCtl('devScrollChars', 'scrollChars', 'Horizontal scrolling (tilt)', 1, 100, 1, ['1', '100'])}
          </div>
        </section>
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="mouse-pointer-click"></i></span><div><h3>Buttons</h3><p>Double-click timing and handedness.</p></div></div></div>
          <div class="card-body stack">
            ${rangeCtl('devDblClick', 'doubleClick', 'Double-click speed', 200, 900, 10, ['Fast', 'Slow'])}
            <button class="dev-dbl-test" id="devDblTest" type="button">${MK.icon('folder')}<span>Double-click here to test</span></button>
            ${settingRow('devSwap', 'arrow-left-right', 'Swap primary button', 'Left-handed: the right button becomes the main click.')}
          </div>
        </section>
      </div>
      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="gauge"></i></span>
            <div><h3>Speed presets</h3><p>Bind presets to keys to switch pointer speed like a DPI button, or bind one key that cycles through them.</p></div></div>
          <div class="row">
            <span id="devCycleChip"></span>
            <button class="btn btn-primary small" id="devBindCycle" type="button">${MK.icon('repeat')}Bind cycle to key</button>
          </div>
        </div>
        <div class="card-body stack">
          <div id="devPresetList" class="dev-preset-list"></div>
          <div class="row-between dev-preset-foot">
            <button class="btn btn-ghost small" id="devPresetAdd" type="button">${MK.icon('plus')}Add preset</button>
            <label class="dev-inline-switch"><span>Notify when a key changes the speed</span><label class="switch"><input id="devPresetNotify" type="checkbox" /><span class="slider"></span></label></label>
          </div>
        </div>
      </section>`;
  }

  function sendMouse(key, value, on) {
    MK.send('devices.mouseSet', on === undefined ? { key, value } : { key, on });
  }

  function mouseLabel(key, v) {
    if (key === 'speed') return `${v} / 20`;
    if (key === 'scrollLines') return v < 0 ? 'One screen' : `${v} ${v === 1 ? 'line' : 'lines'}`;
    if (key === 'scrollChars') return `${v} ${v === 1 ? 'character' : 'characters'}`;
    if (key === 'doubleClick') return `${v} ms`;
    return String(v);
  }

  function setRange(id, key, value) {
    const input = root.querySelector('#' + id);
    if (!recentlyEdited(key)) input.value = String(value);
    MK.setRangeFill(input);
    root.querySelector('#' + id + 'Val').textContent = mouseLabel(key, recentlyEdited(key) ? Number(input.value) : value);
  }

  function renderMouse() {
    if (!root || !state.mouse) return;
    const m = state.mouse;
    if (m.error) {
      root.querySelector('#devMouseHw').textContent = m.error;
      return;
    }
    setRange('devSpeed', 'speed', m.speed);
    root.querySelector('#devPrecision').checked = m.precision;
    const page = m.scrollLines < 0;
    root.querySelector('#devScrollPage').checked = page;
    root.querySelector('#devScrollLines').disabled = page;
    setRange('devScrollLines', 'scrollLines', page ? 3 : m.scrollLines);
    if (page) root.querySelector('#devScrollLinesVal').textContent = 'One screen';
    setRange('devScrollChars', 'scrollChars', m.scrollChars);
    setRange('devDblClick', 'doubleClick', m.doubleClickMs);
    root.querySelector('#devSwap').checked = m.swapped;
    const hw = [];
    if (!m.mousePresent) hw.push('No mouse detected');
    else {
      hw.push(`${m.buttons} buttons`);
      if (m.hasWheel) hw.push('wheel');
      if (m.hasHWheel) hw.push('tilt wheel');
    }
    root.querySelector('#devMouseHw').textContent = 'This mouse: ' + hw.join(' · ');
    renderPresets();
  }

  function presets() { return (state.settings && state.settings.speedPresets) || []; }

  function savePresets(list) {
    state.settings.speedPresets = list;
    edited.presets = Date.now();
    throttle('presets', () => MK.send('devices.setPresets', {
      speedPresets: state.settings.speedPresets,
      presetNotify: root.querySelector('#devPresetNotify').checked
    }), 400);
  }

  function keyChip(type, target) {
    const bindings = MK.bindingsFor(type, target);
    if (bindings.length === 0) return '';
    const b = bindings[0];
    const more = bindings.length > 1 ? ` +${bindings.length - 1}` : '';
    return `<span class="dev-keychip" title="${esc(MK.describeBinding(b))}">${MK.icon('keyboard')}<span>${esc(b.keyName)}${more}</span></span>`;
  }

  function renderPresets() {
    if (!root || !state.settings) return;
    const list = root.querySelector('#devPresetList');
    const current = state.mouse ? state.mouse.speed : null;
    root.querySelector('#devPresetNotify').checked = state.settings.presetNotify !== false;
    root.querySelector('#devCycleChip').innerHTML = keyChip('devices.mousespeed', 'cycle');
    // Do not rebuild while the user is typing a name or dragging a slider.
    if (list.contains(document.activeElement) && recentlyEdited('presets')) {
      list.querySelectorAll('.dev-preset').forEach((row, i) => {
        const p = presets()[i];
        if (p) row.classList.toggle('active', p.speed === current);
      });
      return;
    }
    const items = presets();
    if (items.length === 0) {
      list.innerHTML = '<div class="list-empty">No presets. Add one to switch pointer speed with a key.</div>';
      return;
    }
    list.innerHTML = items.map((p, i) => `
      <div class="dev-preset ${p.speed === current ? 'active' : ''}" data-i="${i}">
        <span class="dev-preset-num">${i + 1}</span>
        <input class="text-input dev-preset-name" value="${esc(p.name)}" maxlength="24" spellcheck="false" aria-label="Preset name" />
        <input class="range dev-preset-range" type="range" min="1" max="20" step="1" value="${p.speed}" aria-label="Pointer speed" />
        <span class="dev-preset-speed">${p.speed}</span>
        <span class="dev-preset-key">${keyChip('devices.mousespeed', String(p.speed))}</span>
        <div class="dev-actions">
          <button class="btn btn-ghost small dev-preset-apply" data-act="apply" type="button">${MK.icon(p.speed === current ? 'check' : 'mouse-pointer-2')}${p.speed === current ? 'Active' : 'Apply'}</button>
          <button class="btn btn-ghost small" data-act="bind" type="button">${MK.icon('keyboard')}Bind to key</button>
          <button class="icon-btn danger" data-act="remove" type="button" title="Remove preset">${MK.icon('trash')}</button>
        </div>
      </div>`).join('');
    list.querySelectorAll('.dev-preset-range').forEach((r) => MK.setRangeFill(r));
    list.querySelectorAll('.dev-preset').forEach((row) => {
      const i = Number(row.dataset.i);
      const range = row.querySelector('.dev-preset-range');
      range.addEventListener('input', () => {
        MK.setRangeFill(range);
        row.querySelector('.dev-preset-speed').textContent = range.value;
        const next = presets().map((p) => Object.assign({}, p));
        next[i].speed = Number(range.value);
        savePresets(next);
      });
      range.addEventListener('change', () => { range.blur(); registerMouseActions(); edited.presets = 0; renderPresets(); });
      row.querySelector('.dev-preset-name').addEventListener('input', (e) => {
        const next = presets().map((p) => Object.assign({}, p));
        next[i].name = e.target.value;
        savePresets(next);
      });
      row.querySelector('.dev-preset-name').addEventListener('change', () => registerMouseActions());
      row.querySelectorAll('button[data-act]').forEach((b) => b.addEventListener('click', () => {
        const p = presets()[i];
        if (!p) return;
        if (b.dataset.act === 'apply') {
          edited.speed = 0;
          sendMouse('speed', p.speed);
        } else if (b.dataset.act === 'bind') {
          MK.bindKey({ type: 'devices.mousespeed', target: String(p.speed), label: `Pointer speed: ${p.name} (${p.speed})`, name: `Mouse ${p.name}` });
        } else if (b.dataset.act === 'remove') {
          savePresets(presets().filter((_, j) => j !== i));
          edited.presets = 0;
          renderPresets();
          registerMouseActions();
        }
      }));
    });
  }

  function registerMouseActions() {
    const sig = presets().map((p) => p.name + '|' + p.speed).join('\n');
    if (sig === state.presetSig) return;
    state.presetSig = sig;
    MK.unregisterActions('devices.mousespeed');
    const list = [
      { type: 'devices.mousespeed', target: 'cycle', label: 'Cycle pointer speed presets', icon: 'repeat', group: 'Mouse', description: 'Switches to the next speed preset, like a DPI button' },
      { type: 'devices.mousespeed', target: 'up', label: 'Pointer speed up', icon: 'mouse-pointer-2', group: 'Mouse' },
      { type: 'devices.mousespeed', target: 'down', label: 'Pointer speed down', icon: 'mouse-pointer-2', group: 'Mouse' },
      { type: 'devices.mousespeed', target: '*', label: 'Pointer speed', icon: 'mouse-pointer-2', group: 'Mouse', matchAnyTarget: true, hidden: true }
    ];
    const seen = new Set();
    presets().forEach((p) => {
      if (seen.has(p.speed)) return;
      seen.add(p.speed);
      list.push({ type: 'devices.mousespeed', target: String(p.speed), label: `Pointer speed: ${p.name} (${p.speed})`, icon: 'gauge', group: 'Mouse' });
    });
    MK.registerActions(list);
  }

  function wireMouse(el) {
    el.querySelectorAll('.dev-ctl .range[data-key]').forEach((input) => {
      const key = input.dataset.key;
      input.addEventListener('input', () => {
        edited[key] = Date.now();
        MK.setRangeFill(input);
        el.querySelector('#' + input.id + 'Val').textContent = mouseLabel(key, Number(input.value));
        throttle('mouse-' + key, () => sendMouse(key, Number(input.value)), 150);
      });
      input.addEventListener('change', () => { edited[key] = Date.now(); sendMouse(key, Number(input.value)); input.blur(); });
    });
    el.querySelector('#devPrecision').addEventListener('change', (e) => sendMouse('precision', 0, e.target.checked));
    el.querySelector('#devScrollPage').addEventListener('change', (e) => {
      edited.scrollLines = 0;
      sendMouse('scrollLines', e.target.checked ? -1 : 3);
    });
    el.querySelector('#devSwap').addEventListener('change', (e) => {
      const on = e.target.checked;
      if (on && !confirm('Swap the mouse buttons? The right button becomes the main (click) button right away.')) {
        e.target.checked = false;
        return;
      }
      sendMouse('swap', 0, on);
    });
    const test = el.querySelector('#devDblTest');
    test.addEventListener('dblclick', () => {
      test.classList.toggle('open');
      test.innerHTML = test.classList.contains('open')
        ? `${MK.icon('folder-open')}<span>Opened. Double-click again to close.</span>`
        : `${MK.icon('folder')}<span>Double-click here to test</span>`;
    });
    el.querySelector('#devPresetAdd').addEventListener('click', () => {
      const list = presets().map((p) => Object.assign({}, p));
      if (list.length >= 8) { MK.toast('Up to 8 presets.', 'error'); return; }
      list.push({ name: 'Preset ' + (list.length + 1), speed: state.mouse ? state.mouse.speed : 10 });
      savePresets(list);
      edited.presets = 0;
      renderPresets();
      registerMouseActions();
    });
    el.querySelector('#devPresetNotify').addEventListener('change', () => savePresets(presets()));
    el.querySelector('#devBindCycle').addEventListener('click', () => {
      if (presets().length === 0) { MK.toast('Add a preset first.', 'error'); return; }
      MK.bindKey({ type: 'devices.mousespeed', target: 'cycle', label: 'Cycle pointer speed presets', name: 'Mouse speed' });
    });
  }

  /* ---------- controllers (Gamepad API) ---------- */

  const PAD_NAMES = ['A', 'B', 'X', 'Y', 'LB', 'RB', 'LT', 'RT', 'View', 'Menu', 'Left stick', 'Right stick', 'Up', 'Down', 'Left', 'Right', 'Guide'];
  let padRaf = 0;
  let padSig = null;
  let padStamp = -1;

  function gamepads() {
    try { return Array.from(navigator.getGamepads ? navigator.getGamepads() : []).filter(Boolean); } catch { return []; }
  }

  function controllersMarkup() {
    return `
      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="gamepad"></i></span>
            <div><h3>Controller tester</h3><p>Live buttons, triggers and sticks. Works with Xbox, PlayStation and most USB or Bluetooth pads.</p></div></div>
          <div class="dev-pad-tabs" id="devPadTabs"></div>
        </div>
        <div class="card-body" id="devPadBody"></div>
      </section>
      <section class="section">
        <div class="section-head"><div><h3>Controller batteries</h3><p class="section-sub">Reported by Windows for Xbox and compatible wireless controllers</p></div></div>
        <div id="devPadBatt" class="dev-batt-grid"></div>
      </section>`;
  }

  function padSvg() {
    const dir = (b, x, y, w, h) => `<rect data-b="${b}" x="${x}" y="${y}" width="${w}" height="${h}" rx="4" class="dev-pad-dir"/>`;
    const face = (b, cx, cy, label, cls) => `<g class="dev-pad-face ${cls}" data-b="${b}"><circle cx="${cx}" cy="${cy}" r="14"/><text x="${cx}" y="${cy + 4.5}">${label}</text></g>`;
    return `
      <svg viewBox="0 0 520 320" class="dev-pad-svg" aria-label="Controller">
        <g class="dev-pad-trig" data-b="6"><rect x="116" y="6" width="88" height="24" rx="8" class="dev-pad-trig-bg"/><rect x="116" y="6" width="0" height="24" rx="8" class="dev-pad-trig-fill" id="devTrigL"/><text x="160" y="22.5">LT</text></g>
        <g class="dev-pad-trig" data-b="7"><rect x="316" y="6" width="88" height="24" rx="8" class="dev-pad-trig-bg"/><rect x="316" y="6" width="0" height="24" rx="8" class="dev-pad-trig-fill" id="devTrigR"/><text x="360" y="22.5">RT</text></g>
        <g class="dev-pad-key" data-b="4"><rect x="100" y="40" width="120" height="22" rx="11"/><text x="160" y="55.5">LB</text></g>
        <g class="dev-pad-key" data-b="5"><rect x="300" y="40" width="120" height="22" rx="11"/><text x="360" y="55.5">RB</text></g>
        <path class="dev-pad-body" d="M150 70 H370 C425 70 452 92 468 136 L500 246 C512 288 480 312 450 298 C426 288 410 270 392 258 H128 C110 270 94 288 70 298 C40 312 8 288 20 246 L52 136 C68 92 95 70 150 70 Z"/>
        <circle cx="150" cy="140" r="34" class="dev-pad-well"/>
        <circle cx="150" cy="140" r="20" class="dev-pad-stick" id="devStickL" data-b="10"/>
        <circle cx="318" cy="208" r="34" class="dev-pad-well"/>
        <circle cx="318" cy="208" r="20" class="dev-pad-stick" id="devStickR" data-b="11"/>
        <rect x="192" y="198" width="20" height="20" class="dev-pad-dcenter"/>
        ${dir(12, 192, 176, 20, 22)}
        ${dir(13, 192, 218, 20, 22)}
        ${dir(14, 170, 198, 22, 20)}
        ${dir(15, 212, 198, 22, 20)}
        ${face(3, 370, 110, 'Y', 'y')}
        ${face(1, 400, 140, 'B', 'b')}
        ${face(0, 370, 170, 'A', 'a')}
        ${face(2, 340, 140, 'X', 'x')}
        <g class="dev-pad-key small" data-b="8"><rect x="218" y="130" width="26" height="14" rx="7"/></g>
        <g class="dev-pad-key small" data-b="9"><rect x="276" y="130" width="26" height="14" rx="7"/></g>
        <g class="dev-pad-key home" data-b="16"><circle cx="260" cy="100" r="13"/></g>
      </svg>`;
  }

  function stickPlot(id, label) {
    return `
      <div class="dev-stick">
        <svg viewBox="-55 -55 110 110" class="dev-stick-svg">
          <rect x="-50" y="-50" width="100" height="100" rx="12" class="dev-stick-bg"/>
          <circle r="50" class="dev-stick-ring"/>
          <circle r="5" class="dev-stick-dz" id="${id}Dz"/>
          <line x1="-50" x2="50" y1="0" y2="0" class="dev-stick-axis"/><line y1="-50" y2="50" x1="0" x2="0" class="dev-stick-axis"/>
          <circle r="5.5" class="dev-stick-dot" id="${id}Dot"/>
        </svg>
        <div class="dev-stick-info"><strong>${label}</strong><span class="mono" id="${id}Xy">X 0.00 · Y 0.00</span><span id="${id}State" class="dev-stick-state">–</span></div>
      </div>`;
  }

  function padBodyMarkup(pad) {
    const standard = pad.mapping === 'standard';
    const canRumble = Boolean(pad.vibrationActuator && pad.vibrationActuator.playEffect);
    return `
      <div class="dev-pad-layout">
        <div class="dev-pad-stage">
          ${standard ? padSvg() : '<div class="dev-pad-generic" id="devPadGeneric"></div>'}
          <div class="dev-pad-pressed" id="devPadPressed"></div>
          <div class="dev-pad-id" title="${esc(pad.id)}"><strong>${esc(pad.id)}</strong><span>${standard ? 'Standard layout' : 'Non-standard layout: raw buttons and axes'} · ${pad.buttons.length} buttons · ${pad.axes.length} axes</span></div>
        </div>
        <div class="dev-pad-side">
          <div class="dev-pad-block">
            <div class="dev-pad-block-head">${MK.icon('crosshair')}<strong>Sticks</strong></div>
            <div class="dev-sticks">${stickPlot('devPlotL', 'Left')}${stickPlot('devPlotR', 'Right')}</div>
            <div class="dev-ctl">
              <div class="dev-ctl-head"><span>Dead zone</span><span class="dev-ctl-val" id="devDzVal">${state.deadZone}%</span></div>
              <input class="range" type="range" id="devDz" min="0" max="40" step="1" value="${state.deadZone}" />
            </div>
            <p class="hint">Games ignore movement inside the dead zone (shaded). A stick that rests outside it after you let go is drifting.</p>
          </div>
          <div class="dev-pad-block">
            <div class="dev-pad-block-head">${MK.icon('gauge')}<strong>Triggers</strong></div>
            <div class="dev-trig-row"><span>LT</span><div class="meter"><span id="devTrigLBar"></span></div><b id="devTrigLVal">0%</b></div>
            <div class="dev-trig-row"><span>RT</span><div class="meter"><span id="devTrigRBar"></span></div><b id="devTrigRVal">0%</b></div>
          </div>
          <div class="dev-pad-block">
            <div class="dev-pad-block-head">${MK.icon('vibrate')}<strong>Vibration</strong></div>
            <div class="row dev-rumble">
              <button class="btn btn-ghost small" data-rumble="weak" type="button" ${canRumble ? '' : 'disabled'}>Light</button>
              <button class="btn btn-ghost small" data-rumble="strong" type="button" ${canRumble ? '' : 'disabled'}>Heavy</button>
              <button class="btn btn-primary small" data-rumble="both" type="button" ${canRumble ? '' : 'disabled'}>${MK.icon('vibrate')}Both motors</button>
            </div>
            <p class="hint" id="devRumbleNote">${canRumble ? 'Plays a short dual-rumble effect.' : 'This controller does not offer vibration to the page.'}</p>
          </div>
        </div>
      </div>`;
  }

  function renderPadShell(list) {
    const tabs = root.querySelector('#devPadTabs');
    const body = root.querySelector('#devPadBody');
    if (list.length === 0) {
      tabs.innerHTML = '';
      body.innerHTML = `
        <div class="dev-pad-empty">
          <span class="dev-pad-empty-icon">${MK.icon('gamepad')}</span>
          <strong>No controller detected</strong>
          <span>Connect a controller and press any button. For privacy, the page only sees a controller after a button press.</span>
        </div>`;
      return;
    }
    if (!list.some((p) => p.index === state.padIndex)) state.padIndex = list[0].index;
    tabs.innerHTML = list.length > 1 ? `<div class="tabs-inline">${list.map((p) => `<button type="button" data-pad="${p.index}" class="${p.index === state.padIndex ? 'active' : ''}">${MK.icon('gamepad')}Pad ${p.index + 1}</button>`).join('')}</div>` : '';
    tabs.querySelectorAll('[data-pad]').forEach((b) => b.addEventListener('click', () => {
      state.padIndex = Number(b.dataset.pad);
      padSig = null;
    }));
    const pad = list.find((p) => p.index === state.padIndex);
    body.innerHTML = padBodyMarkup(pad);
    const dz = body.querySelector('#devDz');
    MK.setRangeFill(dz);
    dz.addEventListener('input', () => {
      state.deadZone = Number(dz.value);
      localStorage.setItem('mk.dev.deadzone', String(state.deadZone));
      body.querySelector('#devDzVal').textContent = state.deadZone + '%';
      MK.setRangeFill(dz);
      padStamp = -1;
    });
    body.querySelectorAll('[data-rumble]').forEach((b) => b.addEventListener('click', () => rumble(b.dataset.rumble)));
    if (pad.mapping !== 'standard') {
      body.querySelector('#devPadGeneric').innerHTML = `
        <div class="dev-gen-buttons">${pad.buttons.map((_, i) => `<span class="dev-gen-btn" data-gb="${i}">${i}</span>`).join('')}</div>
        <div class="dev-gen-axes">${pad.axes.map((_, i) => `<div class="dev-gen-axis"><span>Axis ${i}</span><div class="dev-gen-track"><i data-ga="${i}"></i></div><b class="mono" data-gv="${i}">0.00</b></div>`).join('')}</div>`;
    }
  }

  function rumble(kind) {
    const pad = gamepads().find((p) => p.index === state.padIndex);
    const note = root.querySelector('#devRumbleNote');
    if (!pad || !pad.vibrationActuator) return;
    const m = { weak: [0, 0.8], strong: [0.9, 0], both: [0.8, 0.8] }[kind] || [0.8, 0.8];
    pad.vibrationActuator.playEffect('dual-rumble', { startDelay: 0, duration: 700, strongMagnitude: m[0], weakMagnitude: m[1] })
      .then((result) => { if (note) note.textContent = result === 'complete' ? 'Vibration played. Did you feel it?' : 'Vibration was ' + result + '.'; })
      .catch((err) => { if (note) note.textContent = 'Vibration failed: ' + (err && err.message || err); });
  }

  function stickState(prefix, x, y) {
    const mag = Math.min(1, Math.hypot(x, y));
    const dz = state.deadZone / 100;
    const dot = root.querySelector(`#${prefix}Dot`);
    if (!dot) return;
    dot.setAttribute('cx', (x * 50).toFixed(1));
    dot.setAttribute('cy', (y * 50).toFixed(1));
    root.querySelector(`#${prefix}Dz`).setAttribute('r', (dz * 50).toFixed(1));
    root.querySelector(`#${prefix}Xy`).textContent = `X ${x >= 0 ? '+' : ''}${x.toFixed(2)} · Y ${y >= 0 ? '+' : ''}${y.toFixed(2)}`;
    const st = root.querySelector(`#${prefix}State`);
    const inside = mag <= dz;
    st.textContent = inside ? `${Math.round(mag * 100)}% · inside dead zone` : `${Math.round(mag * 100)}% tilt`;
    st.classList.toggle('active', !inside);
    dot.classList.toggle('active', !inside);
  }

  function renderPadFrame() {
    padRaf = 0;
    if (!root || state.tab !== 'controllers' || !state.visible) return;
    const list = gamepads();
    const sig = list.map((p) => p.index + ':' + p.id + ':' + p.mapping).join('|') + '#' + state.padIndex;
    if (sig !== padSig) {
      padSig = sig;
      padStamp = -1;
      renderPadShell(list);
    }
    const pad = list.find((p) => p.index === state.padIndex);
    if (pad && pad.timestamp !== padStamp) {
      padStamp = pad.timestamp;
      const standard = pad.mapping === 'standard';
      const pressed = [];
      pad.buttons.forEach((b, i) => {
        const on = b.pressed || b.value > 0.5;
        if (on) pressed.push(standard && PAD_NAMES[i] ? PAD_NAMES[i] : 'Button ' + i);
        root.querySelectorAll(`#devPadBody [data-b="${i}"]`).forEach((n) => n.classList.toggle('on', on));
        const g = root.querySelector(`[data-gb="${i}"]`);
        if (g) g.classList.toggle('on', on);
      });
      const ax = (i) => (pad.axes[i] || 0);
      const lt = standard && pad.buttons[6] ? pad.buttons[6].value : 0;
      const rt = standard && pad.buttons[7] ? pad.buttons[7].value : 0;
      if (standard) {
        root.querySelector('#devStickL').setAttribute('cx', (150 + ax(0) * 14).toFixed(1));
        root.querySelector('#devStickL').setAttribute('cy', (140 + ax(1) * 14).toFixed(1));
        root.querySelector('#devStickR').setAttribute('cx', (318 + ax(2) * 14).toFixed(1));
        root.querySelector('#devStickR').setAttribute('cy', (208 + ax(3) * 14).toFixed(1));
        root.querySelector('#devTrigL').setAttribute('width', (88 * lt).toFixed(1));
        root.querySelector('#devTrigR').setAttribute('width', (88 * rt).toFixed(1));
      } else {
        pad.axes.forEach((v, i) => {
          const bar = root.querySelector(`[data-ga="${i}"]`);
          if (bar) bar.style.left = ((v + 1) * 50).toFixed(1) + '%';
          const val = root.querySelector(`[data-gv="${i}"]`);
          if (val) val.textContent = v.toFixed(2);
        });
      }
      root.querySelector('#devTrigLBar').style.width = (lt * 100).toFixed(0) + '%';
      root.querySelector('#devTrigRBar').style.width = (rt * 100).toFixed(0) + '%';
      root.querySelector('#devTrigLVal').textContent = Math.round(lt * 100) + '%';
      root.querySelector('#devTrigRVal').textContent = Math.round(rt * 100) + '%';
      stickState('devPlotL', ax(0), ax(1));
      stickState('devPlotR', ax(2), ax(3));
      root.querySelector('#devPadPressed').innerHTML = pressed.length
        ? pressed.map((n) => `<span class="dev-pressed-chip">${esc(n)}</span>`).join('')
        : '<span class="dim">Press buttons and move the sticks to test them.</span>';
    }
    padRaf = requestAnimationFrame(renderPadFrame);
  }

  function startPadLoop() {
    if (!padRaf) { padSig = null; padRaf = requestAnimationFrame(renderPadFrame); }
  }

  function stopPadLoop() {
    if (padRaf) cancelAnimationFrame(padRaf);
    padRaf = 0;
  }

  function renderPadBatteries() {
    if (!root) return;
    const el = root.querySelector('#devPadBatt');
    if (!el) return;
    const items = state.bt.controllers || [];
    if (items.length === 0) {
      el.innerHTML = '<div class="list-empty dev-span-all">No controller reports a battery to Windows. Wired controllers and many third-party pads do not.</div>';
      return;
    }
    el.innerHTML = items.map((c) => `
      <div class="stat-tile dev-batt-tile">
        <div class="stat-label">${MK.icon('gamepad')}<span>${esc(c.name)}</span></div>
        <div class="dev-batt-value ${batteryClass(c.percent)}">${MK.icon(batteryIcon(c.percent, c.charging))}<span>${c.percent}<small>%</small></span></div>
        <div class="meter ${batteryClass(c.percent) === 'bad' ? 'bad' : batteryClass(c.percent) === 'warn' ? 'warn' : ''}"><span style="width:${c.percent}%"></span></div>
        <div class="stat-sub">${c.charging ? 'Charging' : 'On battery'}</div>
      </div>`).join('');
  }

  /* ---------- webcam ---------- */

  const CAM_ICONS = {
    p0: 'sun', p1: 'contrast', p2: 'palette', p3: 'droplet', p4: 'diamond', p5: 'sliders', p7: 'thermometer', p8: 'sun', p9: 'sliders',
    c0: 'move-horizontal', c1: 'move-vertical', c3: 'zoom-in', c4: 'aperture', c6: 'focus'
  };
  const AUTO_BY_DEFAULT = ['p7', 'c4', 'c6'];

  function webcamMarkup() {
    return `
      <div class="dev-cam-layout">
        <section class="card dev-cam-card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="video"></i></span><div><h3>Preview</h3><p>The camera is on only while the preview runs.</p></div></div>
            <select class="select dev-cam-select" id="devCamSelect" aria-label="Camera"></select>
          </div>
          <div class="card-body stack">
            <div class="dev-cam-stage" id="devCamStage">
              <video id="devCamVideo" autoplay muted playsinline></video>
              <div class="dev-cam-off" id="devCamOff">
                <span class="dev-cam-off-icon">${MK.icon('video-off')}</span>
                <strong>Preview is off</strong>
                <span>Windows may ask once to allow camera access.</span>
                <button class="btn btn-primary small" id="devCamStart" type="button">${MK.icon('video')}Start preview</button>
              </div>
              <div class="dev-cam-flash" id="devCamFlash"></div>
              <span class="dev-cam-live hidden" id="devCamLive"><i></i>Live</span>
            </div>
            <div class="row-between dev-cam-foot">
              <span class="dim mono-num" id="devCamRes"></span>
              <div class="row">
                <button class="btn btn-ghost small" id="devCamFolder" type="button">${MK.icon('folder-open')}Snapshots</button>
                <button class="btn btn-ghost small hidden" id="devCamStop" type="button">${MK.icon('video-off')}Stop</button>
                <button class="btn btn-primary small" id="devCamSnap" type="button" disabled>${MK.icon('camera')}Take snapshot</button>
              </div>
            </div>
          </div>
        </section>
        <section class="card dev-cam-settings">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="sliders"></i></span><div><h3>Camera settings</h3><p>Stored in the camera driver, so every app sees them.</p></div></div>
            <div class="row">
              <button class="icon-btn" id="devCamRefresh" type="button" title="Read the settings again">${MK.icon('refresh-cw')}</button>
              <button class="btn btn-ghost small" id="devCamReset" type="button">${MK.icon('rotate-ccw')}Defaults</button>
            </div>
          </div>
          <div class="card-body" id="devCamProps"></div>
        </section>
      </div>`;
  }

  function camKey(c) { return c.browser ? 'b' + c.index : (c.path || 'i' + c.index); }

  /* Cameras without a DirectShow filter: list them from the page and use track constraints instead. */
  const TRACK_CAPS = [
    { id: 'brightness', label: 'Brightness', icon: 'sun' },
    { id: 'contrast', label: 'Contrast', icon: 'contrast' },
    { id: 'saturation', label: 'Saturation', icon: 'droplet' },
    { id: 'sharpness', label: 'Sharpness', icon: 'diamond' },
    { id: 'colorTemperature', label: 'White balance', icon: 'thermometer', mode: 'whiteBalanceMode', unit: ' K' },
    { id: 'exposureTime', label: 'Exposure', icon: 'aperture', mode: 'exposureMode' },
    { id: 'focusDistance', label: 'Focus', icon: 'focus', mode: 'focusMode' },
    { id: 'zoom', label: 'Zoom', icon: 'zoom-in' }
  ];

  async function listBrowserCams() {
    try {
      const list = (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === 'videoinput');
      return list.map((d, i) => ({ index: i, name: d.label || `Camera ${i + 1}`, path: '', vidPid: '', browser: true, browserId: d.deviceId }));
    } catch {
      return [];
    }
  }

  function renderTrackProps(el, cam) {
    const track = state.stream && state.stream.getVideoTracks()[0];
    if (!track || !track.getCapabilities) {
      el.innerHTML = `<div class="list-empty dev-cam-none">${MK.icon('info')}<span>Windows offers no driver controls for ${esc(cam.name)}. Start the preview to adjust it; changes then apply to this preview only.</span></div>`;
      return;
    }
    const caps = track.getCapabilities();
    const settings = track.getSettings();
    const items = TRACK_CAPS.filter((c) => caps[c.id] && caps[c.id].max > caps[c.id].min);
    if (!items.length) { el.innerHTML = '<div class="list-empty">This camera offers no adjustable settings to the page.</div>'; return; }
    el.innerHTML = '<div class="dev-cam-group">Preview only</div>' + items.map((c) => {
      const r = caps[c.id];
      const auto = c.mode && caps[c.mode] && caps[c.mode].includes('continuous') ? settings[c.mode] === 'continuous' : null;
      const v = settings[c.id] != null ? settings[c.id] : r.min;
      return `
        <div class="dev-cam-prop ${auto ? 'is-auto' : ''}" data-id="${c.id}">
          <span class="dev-cam-prop-icon">${MK.icon(c.icon)}</span>
          <div class="dev-cam-prop-main">
            <div class="dev-ctl-head"><strong>${c.label}</strong><span class="dev-ctl-val">${auto ? 'Auto' : esc(String(Math.round(v * 100) / 100) + (c.unit || ''))}</span></div>
            <input class="range" type="range" min="${r.min}" max="${r.max}" step="${r.step || 1}" value="${v}" ${auto ? 'disabled' : ''} aria-label="${c.label}" />
          </div>
          ${auto != null ? `<label class="dev-auto"><input type="checkbox" ${auto ? 'checked' : ''} /><span>Auto</span></label>` : '<span class="dev-auto-gap"></span>'}
        </div>`;
    }).join('');
    el.querySelectorAll('.dev-cam-prop').forEach((row) => {
      const c = TRACK_CAPS.find((x) => x.id === row.dataset.id);
      const range = row.querySelector('.range');
      MK.setRangeFill(range);
      const apply = (constraint) => track.applyConstraints({ advanced: [constraint] }).catch((err) => MK.toast('The camera refused: ' + (err && err.message || err), 'error'));
      range.addEventListener('input', () => {
        MK.setRangeFill(range);
        row.querySelector('.dev-ctl-val').textContent = String(Math.round(Number(range.value) * 100) / 100) + (c.unit || '');
        const constraint = { [c.id]: Number(range.value) };
        if (c.mode && caps[c.mode] && caps[c.mode].includes('manual')) constraint[c.mode] = 'manual';
        throttle('track-' + c.id, () => apply(constraint), 80);
      });
      const auto = row.querySelector('.dev-auto input');
      if (auto) auto.addEventListener('change', () => apply({ [c.mode]: auto.checked ? 'continuous' : 'manual' }).then(() => renderCamProps()));
    });
  }

  function selectedCam() {
    const cams = state.cams || [];
    return cams.find((c) => camKey(c) === state.camId) || cams[0] || null;
  }

  function renderCamList() {
    if (!root) return;
    const sel = root.querySelector('#devCamSelect');
    const cams = state.cams || [];
    if (!cams.some((c) => camKey(c) === state.camId) && cams.length) state.camId = camKey(cams[0]);
    sel.innerHTML = cams.length ? cams.map((c) => `<option value="${esc(camKey(c))}">${esc(c.name)}</option>`).join('')
      : `<option value="">${state.cams ? 'No camera found' : 'Looking for cameras…'}</option>`;
    sel.value = state.camId;
    sel.disabled = cams.length < 2;
  }

  async function browserDeviceFor(cam) {
    const list = (await navigator.mediaDevices.enumerateDevices()).filter((d) => d.kind === 'videoinput');
    if (cam && cam.browser) {
      const same = list[cam.index];
      return (same && same.deviceId) || cam.browserId || undefined;
    }
    if (!list.some((d) => d.label)) return undefined; // No permission yet: labels are hidden.
    if (!cam) return list[0] && list[0].deviceId;
    const name = cam.name.toLowerCase();
    let match = cam.vidPid && list.find((d) => d.label.toLowerCase().includes('(' + cam.vidPid + ')'));
    match = match || list.find((d) => d.label.toLowerCase().replace(/\s*\([0-9a-f]{4}:[0-9a-f]{4}\)\s*$/, '') === name)
      || list.find((d) => d.label.toLowerCase().startsWith(name));
    if (!match && state.cams && state.cams.length === list.length) match = list[cam.index];
    return match ? match.deviceId : undefined;
  }

  function camError(err) {
    const name = err && err.name;
    if (name === 'NotAllowedError') return 'Camera access was blocked. Allow it when asked, and check Windows Settings > Privacy > Camera (desktop apps).';
    if (name === 'NotReadableError') return 'The camera is busy in another app (or turned off with a privacy switch).';
    if (name === 'NotFoundError' || name === 'OverconstrainedError') return 'That camera is not available.';
    return 'Could not start the camera: ' + (err && err.message || err);
  }

  function openStream(deviceId) {
    const video = { width: { ideal: 1280 }, height: { ideal: 720 } };
    if (deviceId) video.deviceId = { exact: deviceId };
    return navigator.mediaDevices.getUserMedia({ video, audio: false });
  }

  function stillWanted() { return state.tab === 'webcam' && state.visible && !document.hidden; }

  async function startPreview() {
    if (state.stream || state.streamBusy) return;
    if (!navigator.mediaDevices || !navigator.mediaDevices.getUserMedia) { MK.toast('This WebView has no camera support.', 'error'); return; }
    state.streamBusy = true;
    renderCamStage();
    let stream = null;
    try {
      const cam = selectedCam();
      const deviceId = await browserDeviceFor(cam);
      stream = await openStream(deviceId);
      if (!deviceId && cam && !cam.browser) {
        // Labels show up only after the first grant: match again and switch cameras if needed.
        const id2 = await browserDeviceFor(cam);
        const first = stream.getVideoTracks()[0];
        const current = first && first.getSettings().deviceId;
        if (id2 && id2 !== current) {
          stream.getTracks().forEach((t) => t.stop());
          stream = await openStream(id2);
        }
      }
      if (!stillWanted()) { stream.getTracks().forEach((t) => t.stop()); return; }
      state.stream = stream;
      const video = root.querySelector('#devCamVideo');
      video.srcObject = stream;
      const track = stream.getVideoTracks()[0];
      if (track) track.addEventListener('ended', () => { if (state.stream === stream) stopPreview(); });
      video.onloadedmetadata = () => renderCamStage();
      if (cam && cam.browser) {
        // Labels are known now: name the cameras properly and show the track's controls.
        const named = await listBrowserCams();
        if (named.length === state.cams.length) { state.cams = named; renderCamList(); }
        renderCamProps();
      }
    } catch (err) {
      if (stream) stream.getTracks().forEach((t) => t.stop());
      MK.toast(camError(err), 'error');
    } finally {
      state.streamBusy = false;
      renderCamStage();
    }
  }

  function stopPreview() {
    const s = state.stream;
    state.stream = null;
    if (s) s.getTracks().forEach((t) => t.stop());
    if (root) {
      const video = root.querySelector('#devCamVideo');
      if (video) video.srcObject = null;
      renderCamStage();
      const cam = selectedCam();
      if (s && cam && cam.browser) renderCamProps();
    }
  }

  function renderCamStage() {
    if (!root) return;
    const on = Boolean(state.stream);
    const video = root.querySelector('#devCamVideo');
    root.querySelector('#devCamOff').classList.toggle('hidden', on);
    root.querySelector('#devCamLive').classList.toggle('hidden', !on);
    root.querySelector('#devCamStop').classList.toggle('hidden', !on);
    root.querySelector('#devCamSnap').disabled = !on;
    const start = root.querySelector('#devCamStart');
    start.disabled = state.streamBusy || Boolean(state.cams && state.cams.length === 0);
    start.innerHTML = state.streamBusy ? '<span class="spinner"></span>Starting…' : `${MK.icon('video')}Start preview`;
    const track = state.stream && state.stream.getVideoTracks()[0];
    const set = track ? track.getSettings() : {};
    root.querySelector('#devCamRes').textContent = on && video.videoWidth
      ? `${video.videoWidth} × ${video.videoHeight}${set.frameRate ? ' · ' + Math.round(set.frameRate) + ' fps' : ''}`
      : (state.lastSnapshot ? 'Saved ' + state.lastSnapshot : '');
  }

  function takeSnapshot() {
    const video = root.querySelector('#devCamVideo');
    if (!state.stream || !video.videoWidth) return;
    const canvas = document.createElement('canvas');
    canvas.width = video.videoWidth;
    canvas.height = video.videoHeight;
    canvas.getContext('2d').drawImage(video, 0, 0);
    MK.send('devices.snapshot', { data: canvas.toDataURL('image/png') });
    const flash = root.querySelector('#devCamFlash');
    flash.classList.remove('go');
    void flash.offsetWidth;
    flash.classList.add('go');
  }

  function camValue(p, v) {
    if (p.id === 'c4') return v >= 0 ? `${Math.pow(2, v)} s` : `1/${Math.round(Math.pow(2, -v))} s`;
    if (p.id === 'p7') return `${v} K`;
    return String(v);
  }

  function requestCamProps() {
    const cam = selectedCam();
    if (!cam) return;
    if (cam.browser) { renderCamProps(); return; }
    state.camProps = null;
    renderCamProps();
    MK.send('devices.camGet', { path: cam.path, index: cam.index });
  }

  function renderCamProps() {
    if (!root) return;
    const el = root.querySelector('#devCamProps');
    const cam = selectedCam();
    root.querySelector('#devCamReset').disabled = true;
    if (!state.cams) { el.innerHTML = '<div class="list-empty dev-loading"><span class="spinner"></span>Looking for cameras…</div>'; return; }
    if (state.camsError) { el.innerHTML = `<div class="list-empty">${esc(state.camsError)}</div>`; return; }
    if (!cam) { el.innerHTML = `<div class="list-empty dev-cam-none">${MK.icon('video-off')}<span>No camera is connected.</span></div>`; return; }
    if (cam.browser) { renderTrackProps(el, cam); return; }
    const p = state.camProps;
    if (!p || p.path !== cam.path) { el.innerHTML = '<div class="list-empty dev-loading"><span class="spinner"></span>Reading camera settings…</div>'; return; }
    if (p.error) { el.innerHTML = `<div class="list-empty">${MK.icon('circle-alert')} ${esc(p.error)}</div>`; return; }
    if (!p.properties.length) { el.innerHTML = '<div class="list-empty">This camera has no adjustable settings.</div>'; return; }
    root.querySelector('#devCamReset').disabled = false;
    const group = (title, items) => (items.length ? `<div class="dev-cam-group">${title}</div>` + items.map((x) => `
      <div class="dev-cam-prop ${x.auto ? 'is-auto' : ''}" data-id="${x.id}">
        <span class="dev-cam-prop-icon">${MK.icon(CAM_ICONS[x.id] || 'sliders')}</span>
        <div class="dev-cam-prop-main">
          <div class="dev-ctl-head"><strong>${esc(x.label)}</strong><span class="dev-ctl-val">${esc(x.auto ? 'Auto' : camValue(x, x.value))}</span></div>
          <input class="range" type="range" min="${x.min}" max="${x.max}" step="${x.step}" value="${x.value}" ${x.auto || !x.canManual ? 'disabled' : ''} aria-label="${esc(x.label)}" />
        </div>
        ${x.canAuto ? `<label class="dev-auto" title="Let the camera adjust ${esc(x.label.toLowerCase())}"><input type="checkbox" ${x.auto ? 'checked' : ''} /><span>Auto</span></label>` : '<span class="dev-auto-gap"></span>'}
      </div>`).join('') : '');
    el.innerHTML = group('Image', p.properties.filter((x) => x.id[0] === 'p')) + group('Camera', p.properties.filter((x) => x.id[0] === 'c'));
    el.querySelectorAll('.dev-cam-prop').forEach((row) => {
      const prop = p.properties.find((x) => x.id === row.dataset.id);
      const range = row.querySelector('.range');
      MK.setRangeFill(range);
      const send = () => MK.send('devices.camSet', { path: cam.path, index: cam.index, id: prop.id, value: Number(range.value), auto: false, refresh: false });
      range.addEventListener('input', () => {
        MK.setRangeFill(range);
        prop.value = Number(range.value);
        row.querySelector('.dev-ctl-val').textContent = camValue(prop, prop.value);
        throttle('cam-' + prop.id, send, 80);
      });
      range.addEventListener('change', () => { send(); range.blur(); });
      const auto = row.querySelector('.dev-auto input');
      if (auto) auto.addEventListener('change', () => {
        MK.send('devices.camSet', { path: cam.path, index: cam.index, id: prop.id, value: prop.value, auto: auto.checked, refresh: true });
      });
    });
  }

  function resetCamera() {
    const cam = selectedCam();
    const p = state.camProps;
    if (!cam || !p || !p.properties.length) return;
    if (!confirm(`Reset every setting of ${cam.name} to the driver defaults? This affects all apps.`)) return;
    p.properties.forEach((x, i) => MK.send('devices.camSet', {
      path: cam.path, index: cam.index, id: x.id, value: x.default,
      auto: x.canAuto && AUTO_BY_DEFAULT.includes(x.id), refresh: i === p.properties.length - 1
    }));
  }

  function wireWebcam(el) {
    el.querySelector('#devCamStart').addEventListener('click', startPreview);
    el.querySelector('#devCamStop').addEventListener('click', stopPreview);
    el.querySelector('#devCamSnap').addEventListener('click', takeSnapshot);
    el.querySelector('#devCamFolder').addEventListener('click', () => MK.send('devices.openSnapshots'));
    el.querySelector('#devCamRefresh').addEventListener('click', () => { MK.send('devices.camList'); requestCamProps(); });
    el.querySelector('#devCamReset').addEventListener('click', resetCamera);
    el.querySelector('#devCamSelect').addEventListener('change', (e) => {
      state.camId = e.target.value;
      const wasOn = Boolean(state.stream);
      stopPreview();
      requestCamProps();
      if (wasOn) startPreview();
    });
  }

  /* ---------- printers ---------- */

  function printersMarkup() {
    return `
      <section class="section">
        <div class="section-head">
          <div><h3>Printers</h3><p class="section-sub" id="devPrnSub">Reading printers…</p></div>
          <div class="row">
            <button class="btn btn-ghost small" id="devPrnRefresh" type="button">${MK.icon('refresh-cw')}Refresh</button>
            <button class="btn btn-ghost small" id="devPrnSettings" type="button">${MK.icon('external-link')}Printer settings</button>
          </div>
        </div>
        <div id="devPrnList" class="dev-prn-list"></div>
      </section>`;
  }

  function fmtTime(iso) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    const time = d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
    return new Date().toDateString() === d.toDateString() ? time : d.toLocaleDateString(undefined, { day: 'numeric', month: 'short' }) + ' ' + time;
  }

  function queueOpen(name, jobs) {
    const set = state.openQueues[name];
    return set === undefined ? jobs.length > 0 : set;
  }

  function jobRow(j) {
    const pages = j.pages ? (j.pagesPrinted ? `${j.pagesPrinted}/${j.pages} pages` : `${j.pages} ${j.pages === 1 ? 'page' : 'pages'}`) : '';
    const meta = [j.owner, pages, j.size ? MK.formatBytes(j.size) : '', j.submitted ? fmtTime(j.submitted) : ''].filter(Boolean);
    return `
      <div class="dev-job" data-job="${j.id}">
        <span class="dev-job-icon">${MK.icon('file-text')}</span>
        <div class="dev-job-main"><strong title="${esc(j.document)}">${esc(j.document || 'Untitled document')}</strong><span>${esc(meta.join(' · '))}</span></div>
        <span class="badge ${j.error ? 'bad' : j.paused ? 'warn' : 'accent'}">${esc(j.status)}</span>
        <button class="icon-btn" data-act="${j.paused ? 'resumeJob' : 'pauseJob'}" type="button" title="${j.paused ? 'Resume' : 'Pause'}">${MK.icon(j.paused ? 'play' : 'pause')}</button>
        <button class="icon-btn danger" data-act="cancelJob" type="button" title="Cancel this document">${MK.icon('x')}</button>
      </div>`;
  }

  function renderPrinters() {
    if (!root) return;
    const list = root.querySelector('#devPrnList');
    const d = state.printers;
    if (!d) { list.innerHTML = '<div class="list-empty dev-loading"><span class="spinner"></span>Reading printers…</div>'; return; }
    const printers = d.printers || [];
    const jobs = d.jobs || [];
    const def = printers.find((p) => p.isDefault);
    root.querySelector('#devPrnSub').textContent = d.error ? d.error
      : `${printers.length} ${printers.length === 1 ? 'printer' : 'printers'}${def ? ' · default: ' + def.name : ''} · ${jobs.length ? jobs.length + ' in the queue' : 'nothing in the queue'}`;
    if (printers.length === 0) {
      list.innerHTML = `<div class="list-empty">${d.error ? esc(d.error) : 'No printers are installed.'}</div>`;
      return;
    }
    list.innerHTML = printers.map((p) => {
      const mine = jobs.filter((j) => j.printer === p.name);
      const open = queueOpen(p.name, mine);
      const kind = p.virtual ? 'Virtual printer' : p.network ? 'Network printer' : 'Local printer';
      const sub = [
        `<span class="dev-prn-state ${p.level}"><i></i>${esc(p.status)}</span>`,
        esc(kind),
        p.shared ? 'Shared' : '',
        p.location ? esc(p.location) : ''
      ].filter(Boolean).join('<span class="dev-sep">·</span>');
      const alerts = (p.alerts || []).filter((a) => a !== p.status).map((a) => `<span class="badge warn">${MK.icon('triangle-alert')}${esc(a)}</span>`).join('');
      return `
        <div class="dev-prn ${open ? 'open' : ''}" data-name="${esc(p.name)}">
          <div class="dev-prn-row">
            <div class="list-icon dev-prn-icon ${p.level}">${MK.icon(p.virtual ? 'file-text' : 'printer')}</div>
            <div class="list-main">
              <strong>${esc(p.name)}${p.isDefault ? ` <span class="badge accent">${MK.icon('star')}Default</span>` : ''}</strong>
              <span class="dev-sub">${sub}</span>
              ${alerts ? `<span class="dev-prn-alerts">${alerts}</span>` : ''}
            </div>
            <div class="dev-actions">
              <button class="btn btn-ghost small dev-prn-qbtn" data-act="queue" type="button" title="Show the print queue">${MK.icon('list')}Queue<b>${mine.length}</b>${MK.icon(open ? 'chevron-down' : 'chevron-right')}</button>
              ${p.isDefault ? '' : `<button class="btn btn-ghost small" data-act="setDefault" type="button">${MK.icon('star')}Set as default</button>`}
              <button class="btn btn-ghost small" data-act="testPage" type="button" ${p.offline ? 'disabled title="The printer is offline"' : ''}>${MK.icon('file-text')}Test page</button>
            </div>
          </div>
          ${open ? `<div class="dev-prn-queue">${mine.length ? mine.map(jobRow).join('') : '<div class="dev-prn-empty">No documents waiting.</div>'}</div>` : ''}
        </div>`;
    }).join('');

    list.querySelectorAll('.dev-prn').forEach((card) => {
      const printer = printers.find((p) => p.name === card.dataset.name);
      card.querySelectorAll('button[data-act]').forEach((b) => b.addEventListener('click', () => {
        const act = b.dataset.act;
        const row = b.closest('.dev-job');
        const jobId = row ? Number(row.dataset.job) : 0;
        if (act === 'queue') {
          state.openQueues[printer.name] = !queueOpen(printer.name, jobs.filter((j) => j.printer === printer.name));
          renderPrinters();
          return;
        }
        if (act === 'testPage' && !confirm(`Print a Windows test page on ${printer.name}?`)) return;
        if (act === 'setDefault' && !confirm(`Make ${printer.name} the default printer?`)) return;
        if (act === 'cancelJob') {
          const job = jobs.find((j) => j.id === jobId && j.printer === printer.name);
          if (!confirm(`Cancel "${job ? job.document : 'this document'}"? It is removed from the queue.`)) return;
        }
        b.disabled = true;
        MK.send('devices.printerAction', { action: act, printer: printer.name, jobId });
      }));
    });
  }

  /* ---------- USB drives ---------- */

  function drivesMarkup() {
    return `
      <section class="section">
        <div class="section-head">
          <div><h3>USB drives</h3><p class="section-sub" id="devDrvSub">Reading drives…</p></div>
          <div class="row">
            <span id="devEjectAllChip"></span>
            <button class="btn btn-ghost small" id="devDrvBindAll" type="button">${MK.icon('keyboard')}Bind eject all</button>
            <button class="btn btn-ghost small" id="devDrvAll" type="button">${MK.icon('eject')}Eject all</button>
          </div>
        </div>
        <div id="devDrvGrid" class="dev-drv-grid"></div>
        <p class="hint dev-hint">${MK.icon('info')}<span>Eject asks Windows to stop the drive, like <b>Safely Remove Hardware</b>. If a program still has files open, Windows refuses and the message names it. Drives on the same stick or disk are ejected together.</span></p>
      </section>`;
  }

  function renderDrives() {
    if (!root) return;
    const grid = root.querySelector('#devDrvGrid');
    const d = state.drives;
    root.querySelector('#devEjectAllChip').innerHTML = keyChip('devices.eject', 'all');
    if (!d) { grid.innerHTML = '<div class="list-empty dev-loading dev-span-all"><span class="spinner"></span>Reading drives…</div>'; return; }
    const drives = d.drives || [];
    root.querySelector('#devDrvSub').textContent = d.error ? d.error
      : drives.length ? `${drives.length} removable ${drives.length === 1 ? 'drive' : 'drives'} plugged in` : 'Removable drives you can safely eject';
    root.querySelector('#devDrvAll').disabled = drives.length === 0 || Boolean(state.ejecting);
    if (drives.length === 0) {
      grid.innerHTML = `<div class="list-empty dev-span-all dev-drv-empty">${MK.icon('usb')}<span>No USB drives or memory cards are plugged in.</span></div>`;
      return;
    }
    const ej = (state.ejecting || '').toUpperCase();
    grid.innerHTML = drives.map((x) => {
      const used = x.total > 0 ? (x.total - x.free) / x.total : 0;
      const busy = ej && (ej === 'ALL' || ej === x.letter || x.siblings.includes(ej));
      const result = state.ejectResult[x.letter];
      const card = x.bus === 'SD card' || x.bus === 'MMC';
      return `
        <div class="dev-drv" data-letter="${x.letter}">
          <div class="dev-drv-head">
            <span class="dev-drv-icon">${MK.icon(card ? 'sd-card' : 'usb')}</span>
            <div class="dev-drv-title"><strong>${esc(x.label || (card ? 'Memory card' : 'USB drive'))}</strong><span>${esc([x.model, x.bus].filter(Boolean).join(' · '))}</span></div>
            <span class="dev-drv-letter">${x.letter}:</span>
          </div>
          ${x.ready ? `
            <div class="meter ${used > 0.92 ? 'bad' : used > 0.8 ? 'warn' : ''}"><span style="width:${(used * 100).toFixed(1)}%"></span></div>
            <div class="dev-drv-space"><span><b>${MK.formatBytes(x.free)}</b> free of ${MK.formatBytes(x.total)}</span><span>${esc(x.fileSystem)}</span></div>`
            : '<div class="dev-drv-space"><span class="dim">No media inserted</span></div>'}
          ${x.siblings.length ? `<div class="dev-drv-note">${MK.icon('info')}<span>Ejecting also removes ${x.siblings.map((l) => l + ':').join(', ')}</span></div>` : ''}
          ${result ? `<div class="dev-drv-result ${result.ok ? 'ok' : 'bad'}">${MK.icon(result.ok ? 'circle-check' : 'circle-alert')}<span>${esc(result.message)}</span></div>` : ''}
          <div class="dev-drv-actions">
            <button class="btn btn-ghost small" data-act="open" type="button" ${x.ready ? '' : 'disabled'}>${MK.icon('folder-open')}Open</button>
            <button class="btn btn-ghost small" data-act="bind" type="button" title="Bind a macro key that ejects ${x.letter}:">${MK.icon('keyboard')}Bind</button>
            ${keyChip('devices.eject', x.letter)}
            <button class="btn btn-primary small dev-drv-eject" data-act="eject" type="button" ${!x.canEject || ej ? 'disabled' : ''} title="${x.canEject ? 'Safely remove' : 'Windows does not offer eject for this drive'}">
              ${busy ? '<span class="spinner"></span>Ejecting…' : MK.icon('eject') + 'Eject'}</button>
          </div>
        </div>`;
    }).join('');
    grid.querySelectorAll('.dev-drv').forEach((cardEl) => {
      const letter = cardEl.dataset.letter;
      const drive = drives.find((x) => x.letter === letter);
      cardEl.querySelectorAll('button[data-act]').forEach((b) => b.addEventListener('click', () => {
        const act = b.dataset.act;
        if (act === 'open') MK.send('devices.openDrive', { letter });
        else if (act === 'bind') MK.bindKey({ type: 'devices.eject', target: letter, label: `Eject ${letter}:${drive.label ? ' (' + drive.label + ')' : ''}`, name: `Eject ${letter}:` });
        else if (act === 'eject') {
          delete state.ejectResult[letter];
          state.ejecting = letter;
          renderDrives();
          MK.send('devices.eject', { letter });
        }
      }));
    });
  }

  function registerDriveActions() {
    const drives = (state.drives && state.drives.drives) || [];
    const sig = drives.map((x) => x.letter + '|' + x.label).join(',');
    if (sig === state.driveSig) return;
    state.driveSig = sig;
    MK.unregisterActions('devices.eject');
    const list = [
      { type: 'devices.eject', target: 'all', label: 'Eject all USB drives', icon: 'eject', group: 'Devices', description: 'Safely removes every removable drive' },
      { type: 'devices.eject', target: '*', label: 'Eject drive', icon: 'eject', group: 'Devices', matchAnyTarget: true, hidden: true }
    ];
    drives.forEach((x) => list.push({
      type: 'devices.eject', target: x.letter, label: `Eject ${x.letter}:${x.label ? ' (' + x.label + ')' : ''}`, icon: 'eject', group: 'Devices'
    }));
    MK.registerActions(list);
  }

  function wireDrives(el) {
    el.querySelector('#devDrvAll').addEventListener('click', () => {
      if (!confirm('Eject every USB drive and memory card?')) return;
      state.ejectResult = {};
      state.ejecting = 'all';
      renderDrives();
      MK.send('devices.eject', { letter: 'all' });
    });
    el.querySelector('#devDrvBindAll').addEventListener('click', () => MK.bindKey({ type: 'devices.eject', target: 'all', label: 'Eject all USB drives', name: 'Eject USB drives' }));
  }

  /* ---------- tabs ---------- */

  function enterTab(id) {
    if (id === 'controllers') { startPadLoop(); renderPadBatteries(); }
    if (id === 'webcam') {
      if (!state.cams) MK.send('devices.camList');
      else if (!state.camProps) requestCamProps();
      renderCamStage();
    }
    if (id === 'mouse') renderPresets();
    if (id === 'printers') renderPrinters();
    if (id === 'drives') renderDrives();
  }

  function leaveTab(id) {
    if (id === 'webcam') stopPreview();
    if (id === 'controllers') stopPadLoop();
  }

  function setTab(id) {
    if (id === state.tab) return;
    leaveTab(state.tab);
    state.tab = id;
    root.querySelectorAll('.dev-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === id));
    root.querySelectorAll('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== id));
    MK.send('devices.tab', { tab: id });
    enterTab(id);
  }

  /* ---------- view ---------- */

  MK.registerView({
    id: 'devices',
    title: 'Devices',
    subtitle: 'Bluetooth, mouse, controllers, webcam, printers and USB drives',
    icon: 'bluetooth',
    order: 60,
    mount(el) {
      root = el;
      el.innerHTML = `
        <div class="dev-tabbar">
          <div class="tabs-inline dev-tabs">${TABS.map((t) => `<button type="button" data-tab="${t.id}" class="${t.id === state.tab ? 'active' : ''}">${MK.icon(t.icon)}${t.label}</button>`).join('')}</div>
        </div>

        <div data-pane="wireless">
          <section class="section">
            <div class="section-head">
              <div><h3>Bluetooth</h3><p class="section-sub" id="devBtCount">Looking for paired devices…</p></div>
              <div class="row">
                <button class="btn btn-ghost small" id="devRefresh" type="button">${MK.icon('refresh-cw')}Refresh</button>
                <button class="btn btn-ghost small" id="devOpenBt" type="button">${MK.icon('external-link')}Open Bluetooth settings</button>
              </div>
            </div>
            <div id="devBtList" class="list"></div>
            <p class="hint dev-hint">${MK.icon('info')}<span>Connect and disconnect work for Bluetooth audio devices. Use <b>Bind to key</b> to connect your headset with one macro key; a notification then shows its battery.</span></p>
          </section>

          <section class="section hidden" id="devBattSection">
            <div class="section-head"><div><h3>Batteries</h3><p class="section-sub">Wireless devices that report their charge to Windows</p></div></div>
            <div id="devBattGrid" class="dev-batt-grid"></div>
          </section>

          <section class="section">
            <div class="section-head">
              <div><h3>USB devices</h3><p class="section-sub" id="devUsbCount">Reading USB devices…</p></div>
              <div class="row">
                <button class="btn btn-ghost small hidden" id="devUsbBuiltIn" type="button"></button>
                <button class="btn btn-ghost small" id="devOpenDm" type="button">${MK.icon('external-link')}Device Manager</button>
              </div>
            </div>
            <div id="devUsbList" class="list"></div>
          </section>

          <section class="section card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="bell"></i></span>
                <div><h3>Alerts and behaviour</h3><p>Notifications for low batteries and USB changes.</p></div>
              </div>
            </div>
            <div class="card-body dev-settings">
              ${settingRow('devLowToggle', 'battery-low', 'Low battery notification', 'Tray notification when a connected device runs low.',
                `<select id="devLowLevel" class="select dev-level">${[10, 15, 20, 25, 30, 40].map((v) => `<option value="${v}">${v}%</option>`).join('')}</select>`)}
              ${settingRow('devDefaultToggle', 'headphones', 'Use headset as default output', 'After connecting a Bluetooth audio device, make it the Windows default output.')}
              ${settingRow('devUsbPageToggle', 'usb', 'USB alerts in the dashboard', 'Show a message when a USB device is plugged in or removed.')}
              ${settingRow('devUsbTrayToggle', 'bell', 'USB tray notifications', 'Also notify from the tray while the dashboard is hidden.')}
            </div>
          </section>
        </div>

        <div data-pane="mouse" class="hidden">${mouseMarkup()}</div>
        <div data-pane="controllers" class="hidden">${controllersMarkup()}</div>
        <div data-pane="webcam" class="hidden">${webcamMarkup()}</div>
        <div data-pane="printers" class="hidden">${printersMarkup()}</div>
        <div data-pane="drives" class="hidden">${drivesMarkup()}</div>`;

      el.querySelectorAll('.dev-tabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
      el.querySelector('#devRefresh').addEventListener('click', () => MK.send('devices.refresh'));
      el.querySelector('#devOpenBt').addEventListener('click', () => MK.send('devices.openSettings'));
      el.querySelector('#devOpenDm').addEventListener('click', () => MK.send('devices.openDeviceManager'));
      el.querySelector('#devUsbBuiltIn').addEventListener('click', () => { state.showBuiltIn = !state.showBuiltIn; renderUsb(); });
      ['#devLowToggle', '#devLowLevel', '#devDefaultToggle', '#devUsbPageToggle', '#devUsbTrayToggle']
        .forEach((sel) => el.querySelector(sel).addEventListener('change', saveSettings));
      el.querySelector('#devPrnRefresh').addEventListener('click', () => { state.printers = null; renderPrinters(); MK.send('devices.printersGet'); });
      el.querySelector('#devPrnSettings').addEventListener('click', () => MK.send('devices.openPrinters'));
      wireMouse(el);
      wireWebcam(el);
      wireDrives(el);
      renderAll();
    },
    onShow() {
      state.visible = true;
      MK.send('devices.watch', { on: true });
      MK.send('devices.tab', { tab: state.tab });
      enterTab(state.tab);
    },
    onHide() {
      state.visible = false;
      leaveTab(state.tab);
      MK.send('devices.watch', { on: false });
    }
  });

  function renderAll() {
    renderSettings();
    renderBluetooth();
    renderBatteries();
    renderUsb();
    renderWidget();
    renderMouse();
    renderPresets();
    renderPadBatteries();
    renderCamList();
    renderCamProps();
    renderCamStage();
    renderPrinters();
    renderDrives();
  }

  // The camera must never stay on while the dashboard is hidden or minimised.
  document.addEventListener('visibilitychange', () => {
    if (document.hidden) { stopPreview(); stopPadLoop(); }
    else if (state.visible && state.tab === 'controllers') startPadLoop();
  });
  window.addEventListener('gamepadconnected', () => { padSig = null; });
  window.addEventListener('gamepaddisconnected', () => { padSig = null; });

  // Sidebar: connected headset battery.
  widget = document.createElement('button');
  widget.type = 'button';
  widget.className = 'dev-widget hidden';
  widget.addEventListener('click', () => MK.showView('devices'));
  MK.addSidebarWidget(widget);

  MK.on('devices.bt', (p) => {
    // Keep the local "busy" flag until the host reports it finished.
    state.bt = Object.assign({ devices: [], controllers: [] }, p);
    registerDeviceActions();
    renderBluetooth();
    renderBatteries();
    renderPadBatteries();
    renderWidget();
  });
  MK.on('devices.usb', (p) => { state.usb = Object.assign({ devices: [] }, p); renderUsb(); });
  MK.on('devices.settings', (p) => {
    // While the user edits presets, keep the local copy (the host echo may be older).
    if (state.settings && recentlyEdited('presets')) p.speedPresets = state.settings.speedPresets;
    state.settings = p;
    registerMouseActions();
    renderSettings();
    renderBluetooth();
    renderBatteries();
    renderWidget();
    renderPresets();
  });
  MK.on('devices.connectFailed', (p) => { state.failures[p.id] = p.message; renderBluetooth(); });
  MK.on('devices.mouse', (p) => { state.mouse = p; renderMouse(); });
  MK.on('devices.cams', async (p) => {
    let cams = p.cameras || [];
    // No DirectShow camera: fall back to the cameras the page itself can see.
    if (cams.length === 0) cams = await listBrowserCams();
    state.cams = cams;
    state.camsError = cams.length ? null : (p.error || null);
    renderCamList();
    const cam = selectedCam();
    if (cam && !cam.browser && (!state.camProps || state.camProps.path !== cam.path)) requestCamProps();
    else renderCamProps();
    renderCamStage();
  });
  MK.on('devices.camProps', (p) => {
    const cam = selectedCam();
    if (cam && p.path !== cam.path) return;
    state.camProps = p;
    renderCamProps();
  });
  MK.on('devices.snapshotSaved', (p) => { if (!p.error) { state.lastSnapshot = p.name; renderCamStage(); } });
  MK.on('devices.printers', (p) => { state.printers = p; renderPrinters(); });
  MK.on('devices.drives', (p) => {
    state.drives = p;
    const letters = (p.drives || []).map((x) => x.letter);
    Object.keys(state.ejectResult).forEach((l) => { if (!letters.includes(l)) delete state.ejectResult[l]; });
    registerDriveActions();
    renderDrives();
  });
  MK.on('devices.ejecting', (p) => { state.ejecting = p.target; renderDrives(); });
  MK.on('devices.ejectDone', (p) => {
    state.ejecting = null;
    if (p.target && p.target.length === 1) state.ejectResult[p.target.toUpperCase()] = { ok: p.ok, message: p.message };
    renderDrives();
  });
  // Bindings change when a key is bound: refresh the key chips.
  MK.on('state', () => {
    if (MK.currentView !== 'devices') return;
    renderBluetooth();
    renderPresets();
    renderDrives();
  });

  registerMouseActions();
  registerDriveActions();
  MK.send('devices.get');
})();
