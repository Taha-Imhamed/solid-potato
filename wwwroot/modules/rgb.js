/* RGB lighting through OpenRGB's SDK server. Host module: Modules/Rgb/RgbModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    // Simple mark drawn for this app: three overlapping light circles (not the OpenRGB logo).
    'brand-openrgb': '<circle cx="12" cy="8.5" r="4.5"/><circle cx="8.5" cy="14.5" r="4.5"/><circle cx="15.5" cy="14.5" r="4.5"/>',
    'power': '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
    'palette': '<circle cx="13.5" cy="6.5" r=".5" fill="currentColor"/><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"/><circle cx="8.5" cy="7.5" r=".5" fill="currentColor"/><circle cx="6.5" cy="12.5" r=".5" fill="currentColor"/><path d="M12 2C6.5 2 2 6.5 2 12s4.5 10 10 10c.926 0 1.648-.746 1.648-1.688 0-.437-.18-.835-.437-1.125-.29-.289-.438-.652-.438-1.125a1.64 1.64 0 0 1 1.668-1.668h1.996c3.051 0 5.555-2.503 5.555-5.554C21.965 6.012 17.461 2 12 2z"/>',
    'sun': '<circle cx="12" cy="12" r="4"/><path d="M12 2v2"/><path d="M12 20v2"/><path d="m4.93 4.93 1.41 1.41"/><path d="m17.66 17.66 1.41 1.41"/><path d="M2 12h2"/><path d="M20 12h2"/><path d="m6.34 17.66-1.41 1.41"/><path d="m19.07 4.93-1.41 1.41"/>',
    'mouse': '<rect x="5" y="2" width="14" height="20" rx="7"/><path d="M12 6v4"/>',
    'fan': '<path d="M10.827 16.379a6.082 6.082 0 0 1-8.618-7.002l5.412 1.45a6.082 6.082 0 0 1 7.002-8.618l-1.45 5.412a6.082 6.082 0 0 1 8.618 7.002l-5.412-1.45a6.082 6.082 0 0 1-7.002 8.618l1.45-5.412Z"/><path d="M12 12v.01"/>',
    'cpu': '<rect width="16" height="16" x="4" y="4" rx="2"/><rect width="6" height="6" x="9" y="9" rx="1"/><path d="M15 2v2"/><path d="M15 20v2"/><path d="M2 15h2"/><path d="M2 9h2"/><path d="M20 15h2"/><path d="M20 9h2"/><path d="M9 2v2"/><path d="M9 20v2"/>',
    'memory-stick': '<path d="M6 19v-3"/><path d="M10 19v-3"/><path d="M14 19v-3"/><path d="M18 19v-3"/><path d="M8 11V9"/><path d="M16 11V9"/><path d="M12 11V9"/><path d="M2 15h20"/><path d="M2 7a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v1.1a2 2 0 0 0 0 3.837V17a2 2 0 0 1-2 2H4a2 2 0 0 1-2-2v-5.1a2 2 0 0 0 0-3.837Z"/>',
    'gpu': '<path d="M2 21V3"/><path d="M2 5h18a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H2.26"/><path d="M7 17v3a1 1 0 0 0 1 1h5a1 1 0 0 0 1-1v-3"/><circle cx="16" cy="11" r="2"/><circle cx="8" cy="11" r="2"/>',
    'save': '<path d="M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"/><path d="M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7"/><path d="M7 3v4a1 1 0 0 0 1 1h7"/>',
    'rainbow': '<path d="M22 17a10 10 0 0 0-20 0"/><path d="M6 17a6 6 0 0 1 12 0"/><path d="M10 17a2 2 0 0 1 4 0"/>',
    'wind': '<path d="M12.8 19.6A2 2 0 1 0 14 16H2"/><path d="M17.5 8a2.5 2.5 0 1 1 2 4H2"/><path d="M9.8 4.4A2 2 0 1 1 11 8H2"/>',
    'repeat': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
    'download': '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" x2="12" y1="15" y2="3"/>',
    'unplug': '<path d="m19 5 3-3"/><path d="m2 22 3-3"/><path d="M6.3 20.3a2.4 2.4 0 0 0 3.4 0L12 18l-6-6-2.3 2.3a2.4 2.4 0 0 0 0 3.4Z"/><path d="M7.5 13.5 10 11"/><path d="M10.5 16.5 13 14"/><path d="m12 6 6 6 2.3-2.3a2.4 2.4 0 0 0 0-3.4l-2.6-2.6a2.4 2.4 0 0 0-3.4 0Z"/>',
    'undo': '<path d="M3 7v6h6"/><path d="M21 17a9 9 0 0 0-9-9 9 9 0 0 0-6 2.3L3 13"/>'
  });

  const EFFECTS = [
    { id: 'static', label: 'Static', icon: 'square', sub: 'One steady colour' },
    { id: 'breathing', label: 'Breathing', icon: 'wind', sub: 'Fades in and out' },
    { id: 'rainbow', label: 'Rainbow wave', icon: 'rainbow', sub: 'Hues flow across LEDs' },
    { id: 'cycle', label: 'Colour cycle', icon: 'repeat', sub: 'All LEDs change hue' }
  ];
  const PRESETS = ['#ff2a2a', '#ff7a00', '#ffc400', '#2bff5a', '#00e5c0', '#00b7ff', '#2a5bff', '#6c7bff', '#a64dff', '#ff3dbd', '#ffd9a0', '#ffffff'];
  const TYPE_ICONS = { 0: 'cpu', 1: 'memory-stick', 2: 'gpu', 3: 'fan', 4: 'lightbulb', 5: 'keyboard', 6: 'mouse', 7: 'square', 8: 'headphones', 9: 'headphones', 10: 'gamepad-2', 11: 'lightbulb', 12: 'speaker', 14: 'box', 15: 'box', 16: 'mic', 18: 'keyboard' };

  let root = null;
  let s = null; // last rgb.state
  let preview = {};
  let registeredProfiles = [];

  MK.registerActions([
    { type: 'rgb.off', target: 'off', label: 'Lights off', icon: 'power', group: 'RGB', description: 'Turn all RGB lights off' },
    { type: 'rgb.off', target: 'toggle', label: 'Lights on / off', icon: 'power', group: 'RGB', description: 'Toggle the lights, restoring the last colours' },
    ...EFFECTS.map((e) => ({ type: 'rgb.effect', target: e.id, label: e.label, icon: e.icon, group: 'RGB', description: 'RGB effect: ' + e.sub.toLowerCase() })),
    { type: 'rgb.effect', target: 'music', label: 'Music sync on / off', icon: 'music', group: 'RGB', description: 'Pulse the lights to what is playing' },
    { type: 'rgb.color', target: '', label: 'Set colour', icon: 'palette', group: 'RGB', hidden: true, matchAnyTarget: true },
    { type: 'rgb.profile', target: '', label: 'RGB profile', icon: 'palette', group: 'RGB', hidden: true, matchAnyTarget: true }
  ]);

  function syncProfileActions() {
    const ids = s.profiles.map((p) => p.id);
    const gone = registeredProfiles.filter((id) => !ids.includes(id));
    if (gone.length) MK.unregisterActions('rgb.profile', gone);
    MK.registerActions(s.profiles.map((p) => ({ type: 'rgb.profile', target: p.id, label: 'Profile: ' + p.name, icon: 'palette', group: 'RGB' })));
    registeredProfiles = ids;
  }

  // ---------- rendering ----------

  function renderConnection() {
    const c = root.querySelector('#rgbConn');
    const badge = s.connected
      ? `<span class="badge ok">${MK.icon('circle-check')}Connected</span>`
      : (s.connecting ? '<span class="badge accent"><span class="spinner rgb-spin"></span>Connecting</span>' : '<span class="badge warn">Not connected</span>');
    const detail = s.connected
      ? `${s.devices.length} device${s.devices.length === 1 ? '' : 's'} · ${esc(s.host)}:${s.port} · SDK protocol ${s.protocol}${s.serverProtocol > s.protocol ? ` (server ${s.serverProtocol})` : ''}`
      : (s.error ? esc(s.error) : `Looking for OpenRGB at ${esc(s.host)}:${s.port}…`);
    c.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon rgb-brand">${MK.icon('brand-openrgb')}</span>
          <div><h3>OpenRGB ${badge}</h3><p>${detail}</p></div></div>
        <div class="row">
          <button class="btn btn-ghost small" type="button" data-act="connect">${MK.icon('refresh-cw')}${s.connected ? 'Reconnect' : 'Connect now'}</button>
          ${s.connected ? `<button class="btn btn-ghost small" type="button" data-act="release" title="Put every device back into the mode it had in OpenRGB">${MK.icon('undo')}Hand back to OpenRGB</button>
          <button class="btn btn-ghost small" type="button" data-act="disconnect">${MK.icon('unplug')}Disconnect</button>` : ''}
        </div>
      </div>
      ${s.connected ? '' : `
      <div class="card-body rgb-setup">
        <ol class="rgb-steps">
          <li><strong>Install OpenRGB</strong>
            <p>Free and open source. It controls most keyboards, mice, memory, fans and motherboards in one place.</p>
            <button class="btn btn-primary small" type="button" data-act="openDownload">${MK.icon('download')}Get OpenRGB</button></li>
          <li><strong>Start the SDK server</strong>
            <p>In OpenRGB open the <i>SDK Server</i> tab and click <i>Start Server</i> (port 6742). In <i>Settings</i>, tick
            <i>Start at login</i>, <i>Start minimized</i> and <i>Start server</i> so it's always ready.</p></li>
          <li><strong>That's it</strong>
            <p>This page connects by itself and keeps retrying in the background. If a device doesn't respond, close its vendor app (iCUE, Armoury Crate, Synapse).</p></li>
        </ol>
        <div class="rgb-endpoint">
          <label class="field"><span>Host</span><input id="rgbHost" class="text-input mono" value="${esc(s.host)}" spellcheck="false" /></label>
          <label class="field rgb-port"><span>Port</span><input id="rgbPort" class="text-input mono" type="number" min="1" max="65535" value="${s.port}" /></label>
          <button class="btn btn-ghost" type="button" data-act="saveEndpoint">${MK.icon('check')}Use</button>
        </div>
        ${!s.autoConnect ? `<div class="status-line">${MK.icon('info')}<span>Automatic connection is off. Press Connect now to turn it back on.</span></div>` : ''}
      </div>`}`;
  }

  function lookColor() { return (s && s.look && s.look.color) || '#6c7bff'; }

  function renderLighting() {
    const el = root.querySelector('#rgbLighting');
    const look = s.look;
    const isOff = look.mode === 'off';
    el.innerHTML = `
      <div class="card-head">
        <div class="card-title"><span class="card-icon"><i data-icon="palette"></i></span>
          <div><h3>All devices</h3><p>${modeText()}</p></div></div>
        <button class="btn ${isOff ? 'btn-primary' : 'btn-ghost'} small" type="button" data-act="${isOff ? 'on' : 'off'}">${MK.icon('power')}${isOff ? 'Turn on' : 'Turn off'}</button>
      </div>
      <div class="card-body rgb-light-body">
        <div class="rgb-color-row">
          <label class="rgb-main-swatch" style="--sw:${esc(lookColor())}" title="Pick a colour for all devices">
            <input type="color" id="rgbAllColor" value="${esc(lookColor())}" />
          </label>
          <div class="rgb-presets">
            ${PRESETS.map((c) => `<button type="button" class="rgb-preset ${c === lookColor() ? 'active' : ''}" style="--sw:${c}" data-preset="${c}" title="${c}"></button>`).join('')}
          </div>
        </div>
        <div class="rgb-effects">
          ${EFFECTS.map((e) => `<button type="button" class="toggle-tile rgb-effect ${look.mode === e.id ? 'on' : ''}" data-mode="${e.id}">
            ${MK.icon(e.icon)}<span>${e.label}<small>${e.sub}</small></span></button>`).join('')}
        </div>
        <div class="rgb-sliders">
          <div class="field"><span>Brightness</span><div class="range-row">${MK.icon('sun', 'rgb-range-ic')}
            <input type="range" class="range" id="rgbBright" min="0" max="100" value="${look.brightness}" /><span class="range-value" id="rgbBrightVal">${look.brightness}%</span></div></div>
          <div class="field ${look.mode === 'static' || look.mode === 'none' || isOff ? 'rgb-dim' : ''}"><span>Effect speed</span><div class="range-row">${MK.icon('timer', 'rgb-range-ic')}
            <input type="range" class="range" id="rgbSpeed" min="1" max="100" value="${look.speed}" /><span class="range-value" id="rgbSpeedVal">${look.speed}</span></div></div>
        </div>
      </div>`;
    el.querySelectorAll('.range').forEach(MK.setRangeFill);
  }

  function modeText() {
    const m = s.look.mode;
    const effect = EFFECTS.find((e) => e.id === m);
    let text = m === 'off' ? 'Lights are off.'
      : m === 'none' ? 'The app is not controlling the lights. Pick a colour or effect.'
        : `${effect ? effect.label : m}${m === 'static' || m === 'breathing' ? ' · ' + lookColor().toUpperCase() : ''}`;
    if (s.music.enabled && m !== 'off') text += ' · music sync on';
    if (s.gameApplied) text += ' · Game mode colours';
    return text;
  }

  function deviceStrip(key, fallback) {
    const colors = preview[key];
    if (!colors || !colors.length) return `<span class="rgb-strip"><i style="background:${esc(fallback)}"></i></span>`;
    return `<span class="rgb-strip">${colors.map((c) => `<i style="background:${c}"></i>`).join('')}</span>`;
  }

  function renderDevices() {
    const el = root.querySelector('#rgbDevices');
    if (!s.connected) {
      el.innerHTML = `<div class="list-empty">${s.connecting ? 'Connecting to OpenRGB…' : 'Devices appear here once OpenRGB is connected.'}</div>`;
      return;
    }
    if (!s.devices.length) {
      el.innerHTML = '<div class="list-empty">OpenRGB is connected but reports no devices. Rescan devices in OpenRGB (Settings → Rescan).</div>';
      return;
    }
    el.innerHTML = s.devices.map((d) => {
      const color = d.color || lookColor();
      return `
        <div class="list-row rgb-device ${d.enabled ? '' : 'rgb-disabled'}" data-key="${esc(d.key)}">
          <div class="list-icon">${MK.icon(TYPE_ICONS[d.type] || 'lightbulb')}</div>
          <div class="list-main"><strong>${esc(d.name)}</strong>
            <span>${esc([d.vendor, d.typeName, d.leds + ' LED' + (d.leds === 1 ? '' : 's'), d.zones.length > 1 ? d.zones.length + ' zones' : ''].filter(Boolean).join(' · '))}</span></div>
          ${deviceStrip(d.key, color)}
          <label class="rgb-swatch ${d.color ? 'own' : ''}" style="--sw:${esc(color)}" title="${d.color ? 'Own colour' : 'Follows the all-devices colour'}">
            <input type="color" data-devcolor value="${esc(color)}" /></label>
          <button class="btn btn-ghost small rgb-follow" type="button" data-follow ${d.color ? '' : 'disabled'} title="Follow the all-devices colour">${MK.icon('link')}</button>
          <div class="range-row rgb-dev-range">${MK.icon('sun', 'rgb-range-ic')}<input type="range" class="range" data-devbright min="0" max="100" value="${d.brightness}" /><span class="range-value">${d.brightness}%</span></div>
          <label class="switch" title="${d.enabled ? 'Controlled by the app' : 'Left alone'}"><input type="checkbox" data-devon ${d.enabled ? 'checked' : ''} /><span class="slider"></span></label>
        </div>`;
    }).join('');
    el.querySelectorAll('.range').forEach(MK.setRangeFill);
  }

  function updateStrips() {
    if (!root || !s || !s.connected) return;
    root.querySelectorAll('.rgb-device').forEach((row) => {
      const colors = preview[row.dataset.key];
      const strip = row.querySelector('.rgb-strip');
      if (!colors || !strip) return;
      if (strip.children.length !== colors.length) {
        strip.innerHTML = colors.map((c) => `<i style="background:${c}"></i>`).join('');
      } else {
        colors.forEach((c, i) => { strip.children[i].style.background = c; });
      }
    });
  }

  function renderSync() {
    const el = root.querySelector('#rgbSync');
    const g = s.gameSync;
    const m = s.music;
    el.innerHTML = `
      <div class="card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="gamepad-2"></i></span>
            <div><h3>Game mode sync</h3><p>Switch colours when Game mode turns on, restore them when it ends.</p></div></div>
          <label class="switch"><input type="checkbox" id="rgbGameOn" ${g.enabled ? 'checked' : ''} /><span class="slider"></span></label>
        </div>
        <div class="card-body rgb-sync-body ${g.enabled ? '' : 'rgb-dim'}">
          <div class="rgb-sync-row">
            <label class="field"><span>Effect</span>
              <select class="select" id="rgbGameMode">
                ${EFFECTS.map((e) => `<option value="${e.id}" ${g.mode === e.id ? 'selected' : ''}>${e.label}</option>`).join('')}
                <option value="off" ${g.mode === 'off' ? 'selected' : ''}>Lights off</option>
              </select></label>
            <label class="field rgb-color-field"><span>Colour</span>
              <span class="rgb-swatch own" style="--sw:${esc(g.color)}"><input type="color" id="rgbGameColor" value="${esc(g.color)}" /></span></label>
          </div>
          <div class="status-line ${s.gameActive ? 'ok' : ''}">${MK.icon(s.gameActive ? 'zap' : 'info')}<span>${s.gameActive
            ? (s.gameApplied ? 'Game mode is on: game colours applied.' : 'Game mode is on.')
            : 'Game mode is off. Turn it on in Games or with a macro key.'}</span></div>
        </div>
      </div>
      <div class="card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="music"></i></span>
            <div><h3>Music sync</h3><p>Pulses the lights to what your speakers or headset play.</p></div></div>
          <label class="switch"><input type="checkbox" id="rgbMusicOn" ${m.enabled ? 'checked' : ''} /><span class="slider"></span></label>
        </div>
        <div class="card-body rgb-sync-body ${m.enabled ? '' : 'rgb-dim'}">
          <div class="field"><span>Beat sensitivity</span><div class="range-row">
            <input type="range" class="range" id="rgbSens" min="1" max="100" value="${m.sensitivity}" /><span class="range-value" id="rgbSensVal">${m.sensitivity}</span></div></div>
          <label class="rgb-check"><input type="checkbox" id="rgbHue" ${m.hueOnBeat ? 'checked' : ''} /><span>Change hue on every beat (off: pulse the chosen colour)</span></label>
          <div class="rgb-level"><span id="rgbLevel"></span></div>
          <div class="status-line" id="rgbMusicNote"></div>
        </div>
      </div>`;
    el.querySelectorAll('.range').forEach(MK.setRangeFill);
  }

  function renderProfiles() {
    const el = root.querySelector('#rgbProfiles');
    const list = s.profiles.length
      ? s.profiles.map((p) => {
        const swatches = (p.colors && p.colors.length ? p.colors : [p.color]).slice(0, 4);
        const effect = EFFECTS.find((e) => e.id === p.mode);
        const binds = MK.bindingsFor('rgb.profile', p.id);
        return `
          <div class="list-row">
            <div class="rgb-prof-sw ${p.mode === 'rainbow' || p.mode === 'cycle' ? 'rainbow' : ''}">${swatches.map((c) => `<i style="background:${esc(c)}"></i>`).join('')}</div>
            <div class="list-main"><strong>${esc(p.name)}</strong><span>${p.mode === 'off' ? 'Lights off' : (effect ? effect.label : p.mode)}${binds.length ? ' · key ' + esc(MK.describeBinding(binds[0])) : ''}</span></div>
            <button class="btn btn-ghost small" type="button" data-apply="${esc(p.id)}">${MK.icon('play')}Apply</button>
            <button class="btn btn-ghost small" type="button" data-bindp="${esc(p.id)}">${MK.icon('plus')}Bind to key</button>
            <button class="btn btn-ghost small btn-danger" type="button" data-delp="${esc(p.id)}" title="Delete">${MK.icon('trash')}</button>
          </div>`;
      }).join('')
      : '<div class="list-empty">No profiles yet. Set up colours you like, then save them here to recall with one click or a macro key.</div>';
    el.innerHTML = list;
  }

  function renderAll() {
    if (!root || !s) return;
    renderConnection();
    renderLighting();
    renderDevices();
    renderSync();
    renderProfiles();
    MK.hydrate(root);
  }

  // ---------- events ----------

  let throttleTimers = {};
  function throttled(key, fn, ms = 60) {
    if (throttleTimers[key]) return;
    throttleTimers[key] = setTimeout(() => { throttleTimers[key] = null; fn(); }, ms);
  }

  function setLocalColor(color) {
    if (!s) return;
    s.look.color = color;
    const sw = root.querySelector('.rgb-main-swatch');
    if (sw) sw.style.setProperty('--sw', color);
    root.querySelectorAll('.rgb-swatch:not(.own)').forEach((el) => el.style.setProperty('--sw', color));
  }

  function onClick(e) {
    const btn = e.target.closest('button');
    if (!btn || !root.contains(btn)) return;
    const d = btn.dataset;
    if (d.act === 'saveEndpoint') {
      MK.send('rgb.setEndpoint', { host: root.querySelector('#rgbHost').value.trim(), port: Number(root.querySelector('#rgbPort').value), autoConnect: true });
    } else if (d.act === 'on') {
      MK.send('rgb.setMode', { mode: 'static' });
    } else if (d.act) {
      MK.send('rgb.' + d.act);
    } else if (d.preset) {
      setLocalColor(d.preset);
      MK.send('rgb.setColor', { color: d.preset });
    } else if (d.mode) {
      MK.send('rgb.setMode', { mode: d.mode });
    } else if (d.follow !== undefined) {
      const row = btn.closest('[data-key]');
      MK.send('rgb.setDevice', { key: row.dataset.key, color: null });
    } else if (d.apply) MK.send('rgb.applyProfile', { id: d.apply });
    else if (d.delp) MK.send('rgb.deleteProfile', { id: d.delp });
    else if (d.bindp) {
      const p = s.profiles.find((x) => x.id === d.bindp);
      if (p) MK.bindKey({ type: 'rgb.profile', target: p.id, label: 'Profile: ' + p.name, name: 'RGB ' + p.name });
    } else if (btn.id === 'rgbSaveProfile') saveProfile();
  }

  function saveProfile() {
    const input = root.querySelector('#rgbProfileName');
    const name = input.value.trim();
    if (!name) { MK.toast('Give the profile a name.', 'error'); input.focus(); return; }
    MK.send('rgb.saveProfile', { name });
    input.value = '';
  }

  function onInput(e) {
    const t = e.target;
    if (t.id === 'rgbAllColor') {
      setLocalColor(t.value);
      throttled('all', () => MK.send('rgb.setColor', { color: s.look.color }), 50);
    } else if (t.id === 'rgbBright') {
      MK.setRangeFill(t);
      root.querySelector('#rgbBrightVal').textContent = t.value + '%';
      s.look.brightness = Number(t.value);
      throttled('bright', () => MK.send('rgb.setBrightness', { brightness: s.look.brightness }));
    } else if (t.id === 'rgbSpeed') {
      MK.setRangeFill(t);
      root.querySelector('#rgbSpeedVal').textContent = t.value;
      s.look.speed = Number(t.value);
      throttled('speed', () => MK.send('rgb.setSpeed', { speed: s.look.speed }));
    } else if (t.dataset.devcolor !== undefined) {
      const row = t.closest('[data-key]');
      const sw = t.closest('.rgb-swatch');
      sw.style.setProperty('--sw', t.value);
      sw.classList.add('own');
      throttled('dev' + row.dataset.key, () => MK.send('rgb.setDevice', { key: row.dataset.key, color: t.value }), 50);
    } else if (t.dataset.devbright !== undefined) {
      const row = t.closest('[data-key]');
      MK.setRangeFill(t);
      t.nextElementSibling.textContent = t.value + '%';
      throttled('devb' + row.dataset.key, () => MK.send('rgb.setDevice', { key: row.dataset.key, brightness: Number(t.value) }));
    } else if (t.id === 'rgbSens') {
      MK.setRangeFill(t);
      root.querySelector('#rgbSensVal').textContent = t.value;
    }
  }

  function onChange(e) {
    const t = e.target;
    if (t.dataset.devon !== undefined) {
      MK.send('rgb.setDevice', { key: t.closest('[data-key]').dataset.key, enabled: t.checked });
    } else if (['rgbGameOn', 'rgbGameMode', 'rgbGameColor'].includes(t.id)) {
      MK.send('rgb.setGameSync', {
        enabled: root.querySelector('#rgbGameOn').checked,
        mode: root.querySelector('#rgbGameMode').value,
        color: root.querySelector('#rgbGameColor').value,
        speed: s.gameSync.speed
      });
    } else if (['rgbMusicOn', 'rgbSens', 'rgbHue'].includes(t.id)) {
      MK.send('rgb.setMusic', {
        enabled: root.querySelector('#rgbMusicOn').checked,
        sensitivity: Number(root.querySelector('#rgbSens').value),
        hueOnBeat: root.querySelector('#rgbHue').checked
      });
    } else if (t.id === 'rgbAllColor') {
      MK.send('rgb.setColor', { color: t.value });
    } else if (t.type === 'range') {
      t.blur();
    }
  }

  function mount(el) {
    root = el;
    el.innerHTML = `
      <section class="section card" id="rgbConn"></section>
      <section class="section rgb-top">
        <div class="card" id="rgbLighting"></div>
      </section>
      <section class="section">
        <div class="section-head"><div><h3>Devices</h3><p class="section-sub">Give a device its own colour, dim it, or leave it to OpenRGB with the switch.</p></div></div>
        <div class="list" id="rgbDevices"></div>
      </section>
      <section class="section grid-2 rgb-sync" id="rgbSync"></section>
      <section class="section">
        <div class="section-head"><div><h3>Profiles</h3><p class="section-sub">Saved colours and effects. Bind them to macro keys.</p></div>
          <div class="row rgb-save-row"><input id="rgbProfileName" class="text-input" maxlength="40" placeholder="Profile name" />
            <button id="rgbSaveProfile" class="btn btn-primary" type="button">${MK.icon('save')}Save current</button></div></div>
        <div class="list" id="rgbProfiles"></div>
      </section>`;
    el.addEventListener('click', onClick);
    el.addEventListener('input', onInput);
    el.addEventListener('change', onChange);
    el.addEventListener('keydown', (e) => { if (e.target.id === 'rgbProfileName' && e.key === 'Enter') saveProfile(); });
    renderAll();
  }

  // Avoid re-rendering while the user drags a slider or has a colour picker open.
  function busy() {
    const a = document.activeElement;
    return a && root && root.contains(a) && (a.type === 'range' || a.type === 'color' || a.id === 'rgbHost' || a.id === 'rgbPort' || a.id === 'rgbProfileName');
  }

  MK.registerView({
    id: 'rgb',
    title: 'RGB lighting',
    subtitle: 'Keyboard, mouse, memory and fan lighting through OpenRGB',
    icon: 'brand-openrgb',
    order: 55,
    mount,
    onShow() { MK.send('rgb.watch', { on: true }); MK.send('rgb.get'); },
    onHide() { MK.send('rgb.watch', { on: false }); }
  });

  let pending = false;
  MK.on('rgb.state', (p) => {
    s = p;
    syncProfileActions();
    if (!root) return;
    if (busy()) {
      // Refresh the parts that don't hold the focused control.
      const a = document.activeElement;
      ['#rgbConn', '#rgbDevices', '#rgbSync', '#rgbProfiles', '#rgbLighting'].forEach((sel) => {
        const part = root.querySelector(sel);
        if (part && !part.contains(a)) {
          ({ '#rgbConn': renderConnection, '#rgbDevices': renderDevices, '#rgbSync': renderSync, '#rgbProfiles': renderProfiles, '#rgbLighting': renderLighting })[sel]();
          MK.hydrate(part);
        }
      });
      if (!pending) {
        pending = true;
        document.activeElement.addEventListener('blur', () => { pending = false; renderAll(); }, { once: true });
      }
      return;
    }
    renderAll();
  });

  MK.on('rgb.preview', (p) => {
    preview = p.devices || {};
    updateStrips();
    if (!root || !s) return;
    const bar = root.querySelector('#rgbLevel');
    if (bar) bar.style.width = (s.music.enabled ? Math.round((p.level || 0) * 100) : 0) + '%';
    const note = root.querySelector('#rgbMusicNote');
    if (note) {
      const msg = p.musicError || '';
      note.className = 'status-line' + (msg ? ' err' : '');
      note.innerHTML = msg ? MK.icon('circle-alert') + '<span>' + esc(msg) + '</span>' : '';
    }
  });

  MK.on('state', () => { if (root && s && !busy()) { renderProfiles(); MK.hydrate(root.querySelector('#rgbProfiles')); } });
  MK.send('rgb.get');
})();
