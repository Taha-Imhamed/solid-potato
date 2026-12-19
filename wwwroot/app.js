/* ============================================================
   MultiKey Dashboard - frontend controller
   Talks to the C# host through the WebView2 postMessage bridge.
   ============================================================ */

(() => {
  'use strict';

  const bridge = window.chrome && window.chrome.webview ? window.chrome.webview : null;
  const send = (type, payload = {}) => { if (bridge) bridge.postMessage({ type, payload }); };

  const $ = (selector) => document.querySelector(selector);
  const $$ = (selector) => Array.from(document.querySelectorAll(selector));
  const icon = (name, cls) => window.mkIcon(name, cls);

  const state = {
    devices: [],
    bindings: [],
    paused: false,
    driverReady: false,
    driverMessage: null,
    configPath: '',
    selectedDeviceId: null,
    currentView: 'dashboard',
    keyLayout: 'full',
    audio: { available: null, outputs: [], inputs: [], config: null, running: {}, errors: {}, cableFound: false },
    quickAppIcons: {},
    /** Last "app.settings" from the host (theme, hidden tabs, wizardDone, performance, ...). */
    appSettings: null,
    /** True once the first "state" message arrived. */
    stateLoaded: false
  };

  const views = {
    dashboard: { title: 'Dashboard', subtitle: 'Per-device keyboard and numpad macros', el: '#dashboardView' },
    audio: { title: 'Audio', subtitle: 'Outputs, headsets, mic monitoring and soundboard', el: '#audioView' }
  };

  /** Macro-key actions added by modules: { type, target, label, icon, group }. */
  const moduleActions = [];
  /** Host message listeners added by modules: type -> [handler]. */
  const listeners = {};

  const mediaLabels = {
    playpause: 'Play / Pause', next: 'Next track', prev: 'Previous track',
    volup: 'Volume up', voldown: 'Volume down', mute: 'Mute speakers', micmute: 'Mute microphone'
  };
  const mediaIcons = {
    playpause: 'play-pause', next: 'skip-forward', prev: 'skip-back',
    volup: 'volume-2', voldown: 'volume-1', mute: 'volume-x', micmute: 'mic-off'
  };

  /** Icons the user can pick for a shortcut. */
  const pickableIcons = ['zap', 'rocket', 'gamepad-2', 'headphones', 'mic', 'camera', 'video', 'globe',
    'message-circle', 'code', 'terminal', 'monitor', 'folder', 'music', 'audio-lines', 'star', 'heart',
    'flame', 'bell', 'coffee', 'mail', 'lightbulb', 'wrench', 'box', 'sparkles'];

  /** Older configs stored emojis; show them as the matching icon. ⚡ was the old default, so it means Auto. */
  const legacyEmoji = {
    '⚡': 'auto', '🚀': 'rocket', '🎮': 'gamepad-2', '🎧': 'headphones', '🎙': 'mic', '🎙️': 'mic',
    '📸': 'camera', '🎥': 'video', '🌐': 'globe', '💬': 'message-circle', '🧩': 'box', '🔗': 'link',
    '🛠': 'wrench', '🛠️': 'wrench', '💡': 'lightbulb', '📁': 'folder', '🎵': 'music', '⭐': 'star'
  };

  const quickApps = {
    discord: { label: 'Discord', site: 'https://discord.com' },
    spotify: { label: 'Spotify', site: 'https://www.spotify.com' },
    chrome: { label: 'Google Chrome', site: 'https://www.google.com/chrome/' },
    obs: { label: 'OBS Studio', site: 'https://obsproject.com' },
    vscode: { label: 'VS Code', site: 'https://code.visualstudio.com' }
  };

  const modal = {
    open: false,
    editingId: null,
    deviceId: null,
    scanCode: null,
    e0: false,
    keyName: '',
    actionType: 'launch',
    target: '',
    label: '',
    name: '',
    icon: 'auto',
    customIconUrl: null,
    autoIconUrl: null,
    category: 'general',
    block: true,
    recording: false
  };

  let detectedDevice = null;
  let comboRecording = false;

  /* ---------- keyboard layouts (grid positions in key units) ---------- */

  const K = (label, scanCode, w = 1, e0 = false, h = 1) => ({ label, scanCode, w, e0, h });
  const G = (w) => ({ gap: w });

  const layouts = {
    full: {
      units: 23,
      rows: [
        [K('Esc', 1), G(1), K('F1', 59), K('F2', 60), K('F3', 61), K('F4', 62), G(0.5), K('F5', 63), K('F6', 64), K('F7', 65), K('F8', 66), G(0.5), K('F9', 67), K('F10', 68), K('F11', 87), K('F12', 88), G(0.5), K('PrtSc', 55, 1, true), K('ScrLk', 70), K('Pause', 70, 1, true)],
        [K('`', 41), K('1', 2), K('2', 3), K('3', 4), K('4', 5), K('5', 6), K('6', 7), K('7', 8), K('8', 9), K('9', 10), K('0', 11), K('-', 12), K('=', 13), K('Backspace', 14, 2), G(0.5), K('Insert', 82, 1, true), K('Home', 71, 1, true), K('PgUp', 73, 1, true), G(0.5), K('Num', 69), K('/', 53, 1, true), K('*', 55), K('-', 74)],
        [K('Tab', 15, 1.5), K('Q', 16), K('W', 17), K('E', 18), K('R', 19), K('T', 20), K('Y', 21), K('U', 22), K('I', 23), K('O', 24), K('P', 25), K('[', 26), K(']', 27), K('\\', 43, 1.5), G(0.5), K('Delete', 83, 1, true), K('End', 79, 1, true), K('PgDn', 81, 1, true), G(0.5), K('7', 71), K('8', 72), K('9', 73), K('+', 78, 1, false, 2)],
        [K('Caps', 58, 1.75), K('A', 30), K('S', 31), K('D', 32), K('F', 33), K('G', 34), K('H', 35), K('J', 36), K('K', 37), K('L', 38), K(';', 39), K("'", 40), K('Enter', 28, 2.25), G(4), K('4', 75), K('5', 76), K('6', 77)],
        [K('Shift', 42, 2.25), K('Z', 44), K('X', 45), K('C', 46), K('V', 47), K('B', 48), K('N', 49), K('M', 50), K(',', 51), K('.', 52), K('/', 53), K('Shift', 54, 2.75), G(1.5), K('↑', 72, 1, true), G(1.5), K('1', 79), K('2', 80), K('3', 81), K('Enter', 28, 1, true, 2)],
        [K('Ctrl', 29, 1.25), K('Win', 91, 1.25, true), K('Alt', 56, 1.25), K('Space', 57, 7.5), K('Alt', 56, 1.25, true), K('Menu', 93, 1.25, true), K('Ctrl', 29, 1.25, true), G(0.5), K('←', 75, 1, true), K('↓', 80, 1, true), K('→', 77, 1, true), G(0.5), K('0', 82, 2), K('.', 83)]
      ]
    },
    numpad: {
      units: 4,
      rows: [
        [K('Num', 69), K('/', 53, 1, true), K('*', 55), K('-', 74)],
        [K('7', 71), K('8', 72), K('9', 73), K('+', 78, 1, false, 2)],
        [K('4', 75), K('5', 76), K('6', 77)],
        [K('1', 79), K('2', 80), K('3', 81), K('Enter', 28, 1, true, 2)],
        [K('0', 82, 2), K('.', 83)]
      ]
    }
  };

  /* ---------- small helpers ---------- */

  function escapeHtml(value) {
    return String(value ?? '').replace(/[&<>"']/g, (ch) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[ch]));
  }

  function basename(path) {
    const parts = String(path || '').split(/[\\/]/);
    return parts[parts.length - 1] || path || '';
  }

  function toast(message, kind = 'info') {
    const el = document.createElement('div');
    el.className = 'toast ' + kind;
    const glyph = kind === 'error' ? 'circle-alert' : kind === 'success' ? 'circle-check' : 'info';
    el.innerHTML = icon(glyph) + `<span>${escapeHtml(message)}</span>`;
    $('#toasts').appendChild(el);
    setTimeout(() => {
      el.classList.add('leaving');
      setTimeout(() => el.remove(), 220);
    }, 3400);
  }

  function selectedDevice() {
    return state.devices.find((d) => d.hardwareId === state.selectedDeviceId) || null;
  }

  function sounds() {
    return (state.audio.config && state.audio.config.soundboard && state.audio.config.soundboard.sounds) || [];
  }

  function soundName(id) {
    const sound = sounds().find((s) => s.id === id);
    return sound ? sound.name : 'Missing sound';
  }

  function isWebUrl(target) {
    return /^(https?:\/\/|www\.)/i.test(String(target || '').trim());
  }

  function actionSummary(action) {
    if (!action) return '';
    if (action.type === 'media') return mediaLabels[action.target] || action.target;
    if (action.type === 'shortcut') return action.target;
    if (action.type === 'launch') return basename(action.target);
    if (action.type === 'sound') return 'Sound · ' + soundName(action.target);
    const moduleAction = findModuleAction(action);
    if (moduleAction) return (moduleAction.group ? moduleAction.group + ' · ' : '') + (moduleAction.matchAnyTarget ? action.label || action.target : moduleAction.label);
    return action.target;
  }

  function findModuleAction(action) {
    return moduleActions.find((a) => a.type === action.type && a.target === action.target)
      || moduleActions.find((a) => a.type === action.type && a.matchAnyTarget);
  }

  function defaultGlyph(action) {
    if (!action) return 'zap';
    const moduleAction = findModuleAction(action);
    if (moduleAction) return moduleAction.icon || 'sparkles';
    switch (action.type) {
      case 'launch': return 'app-window';
      case 'open': return isWebUrl(action.target) ? 'globe' : 'folder';
      case 'media': return mediaIcons[action.target] || 'sliders';
      case 'shortcut': return 'command';
      case 'sound': return 'audio-lines';
      default: return 'zap';
    }
  }

  function imgHtml(url, fallback) {
    return `<img class="icon-img" src="${escapeHtml(url)}" alt="" draggable="false" data-fallback="${escapeHtml(fallback)}" />`;
  }

  /** The icon for a shortcut: uploaded picture > chosen icon > site/app logo > action icon. */
  function bindingIconHtml(item) {
    let value = item.icon || 'auto';
    if (legacyEmoji[value]) value = legacyEmoji[value];
    const fallback = defaultGlyph(item.action);
    if (value.startsWith('img:')) {
      if (item.customIconUrl) return { html: imgHtml(item.customIconUrl, fallback), image: true };
      value = 'auto';
    }
    if (value !== 'auto' && window.MK_ICONS[value]) return { html: icon(value), image: false };
    if (item.autoIconUrl) return { html: imgHtml(item.autoIconUrl, fallback), image: true };
    return { html: icon(fallback), image: false };
  }

  // Broken images (offline favicon, deleted picture) fall back to an icon.
  document.addEventListener('error', (event) => {
    const img = event.target;
    if (img && img.classList && img.classList.contains('icon-img')) {
      const holder = document.createElement('span');
      holder.innerHTML = icon(img.dataset.fallback || 'zap');
      img.replaceWith(holder.firstChild);
    }
  }, true);

  function setRangeFill(input) {
    const min = Number(input.min || 0);
    const max = Number(input.max || 100);
    input.style.setProperty('--fill', ((Number(input.value) - min) / (max - min)) * 100 + '%');
  }

  /* ---------- rendering: shell ---------- */

  function render() {
    renderStatus();
    renderDevices();
    renderBindings();
    renderSoundTiles();
    setCurrentView(state.currentView);
  }

  function renderStatus() {
    const pill = $('#driverPill');
    pill.classList.toggle('ok', state.driverReady);
    pill.classList.toggle('bad', !state.driverReady);
    $('#driverPillText').textContent = state.driverReady ? 'Driver ready' : 'Driver missing';
    $('#driverBanner').classList.toggle('hidden', state.driverReady);
    if (!state.driverReady && state.driverMessage) $('#driverBannerText').textContent = state.driverMessage;

    const pauseBtn = $('#pauseBtn');
    pauseBtn.classList.toggle('paused', state.paused);
    pauseBtn.setAttribute('aria-pressed', String(state.paused));
    $('#pauseLabel').textContent = state.paused ? 'Interception paused' : 'Interception on';
  }

  function setCurrentView(view) {
    const previous = state.currentView;
    state.currentView = views[view] ? view : 'dashboard';
    Object.entries(views).forEach(([id, info]) => {
      const el = typeof info.el === 'string' ? $(info.el) : info.el;
      if (el) el.classList.toggle('hidden', id !== state.currentView);
    });
    $$('.nav-item').forEach((button) => {
      const on = button.dataset.view === state.currentView;
      button.classList.toggle('active', on);
      if (on) button.setAttribute('aria-current', 'page'); else button.removeAttribute('aria-current');
    });
    const info = views[state.currentView];
    $('#pageTitle').textContent = info.title;
    $('#pageSubtitle').textContent = info.subtitle || '';
    if (previous !== state.currentView) {
      const old = views[previous];
      if (old && old.onHide) safe(() => old.onHide());
      if (info.onShow) safe(() => info.onShow());
      if (state.currentView === 'audio') send('getAudio', {});
      window.dispatchEvent(new CustomEvent('mk-view-shown', { detail: { id: state.currentView } }));
    }
    // Lazy tabs: the first visit loads the module's script (its registerView fills this view in).
    if (info.lazyModule) loadModule(info.lazyModule);
    (viewTriggers[state.currentView] || []).forEach((id) => loadModule(id));
  }

  function safe(fn) {
    try { return fn(); } catch (err) { console.error(err); toast(String(err && err.message || err), 'error'); }
    return undefined;
  }

  /* ---------- rendering: devices + shortcuts ---------- */

  function renderDevices() {
    const grid = $('#deviceGrid');
    grid.innerHTML = '';
    $('#deviceEmpty').classList.toggle('hidden', state.devices.length > 0);

    state.devices.forEach((device) => {
      const card = document.createElement('div');
      const isMain = device.role === 'main';
      card.className = 'device-card' + (device.hardwareId === state.selectedDeviceId ? ' selected' : '');
      card.dataset.role = device.role;

      card.innerHTML = `
        <div class="device-top">
          <div class="device-icon">${icon(isMain ? 'keyboard' : 'zap')}</div>
          <div class="device-title">
            <input class="device-name-input" type="text" maxlength="40" value="${escapeHtml(device.name)}" title="${escapeHtml(device.name)}" spellcheck="false" />
            <div class="device-id mono">${escapeHtml(device.displayId)}</div>
          </div>
          <span class="device-badge ${isMain ? 'badge-main' : 'badge-macro'}">${isMain ? 'Main' : 'Macro'}</span>
        </div>
        <div class="device-meta">
          <span class="device-status"><span class="status-dot ${device.connected ? 'online' : ''}"></span>${device.connected ? 'Connected' : 'Not seen yet'}</span>
          <span class="device-count">${device.bindingCount} ${device.bindingCount === 1 ? 'shortcut' : 'shortcuts'}</span>
        </div>
        <div class="device-actions">
          <button class="btn btn-ghost small" data-action="toggle-role" type="button">${isMain ? 'Use as macro' : 'Set as main'}</button>
          <button class="btn btn-ghost small btn-danger" data-action="remove" type="button">${icon('trash')}Remove</button>
        </div>`;

      const nameInput = card.querySelector('.device-name-input');

      card.addEventListener('click', (event) => {
        if (event.target.closest('.device-name-input') || event.target.closest('button')) return;
        state.selectedDeviceId = device.hardwareId;
        render();
      });

      const commitName = () => {
        const newName = nameInput.value.trim() || 'Unnamed device';
        if (newName !== device.name) send('saveDevice', { hardwareId: device.hardwareId, name: newName, role: device.role });
      };
      nameInput.addEventListener('blur', commitName);
      nameInput.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') { event.preventDefault(); nameInput.blur(); }
      });

      card.querySelector('[data-action="toggle-role"]').addEventListener('click', (event) => {
        event.stopPropagation();
        send('saveDevice', { hardwareId: device.hardwareId, name: nameInput.value.trim() || device.name, role: isMain ? 'macro' : 'main' });
      });

      card.querySelector('[data-action="remove"]').addEventListener('click', (event) => {
        event.stopPropagation();
        if (confirm(`Remove "${device.name}" and all of its shortcuts?`)) send('removeDevice', { hardwareId: device.hardwareId });
      });

      grid.appendChild(card);
    });
  }

  function renderBindings() {
    const section = $('#bindingsSection');
    let device = selectedDevice();

    if (!device && state.devices.length > 0) {
      device = state.devices.find((d) => d.role === 'macro') || state.devices[0];
      state.selectedDeviceId = device.hardwareId;
    }
    if (!device) {
      section.classList.add('hidden');
      return;
    }

    section.classList.remove('hidden');
    $('#bindingsTitle').textContent = 'Shortcuts · ' + device.name;
    $('#bindingsSubtitle').textContent = device.role === 'main'
      ? 'This keyboard types normally on every key.'
      : 'Each key on this device can launch an app, open a site, send keys or play a sound.';
    $('#mainRoleNotice').classList.toggle('hidden', device.role !== 'main');
    $('#addBindingBtn').classList.toggle('hidden', device.role === 'main');

    const grid = $('#bindingGrid');
    grid.innerHTML = '';
    const bindings = state.bindings.filter((b) => b.hardwareId === device.hardwareId);
    $('#bindingEmpty').classList.toggle('hidden', bindings.length > 0 || device.role === 'main');

    bindings.forEach((binding) => {
      const card = document.createElement('div');
      const art = bindingIconHtml(binding);
      card.className = 'binding-card';
      card.innerHTML = `
        <div class="binding-card-top">
          <div class="binding-icon ${art.image ? 'has-img' : ''}">${art.html}</div>
          <div class="binding-text">
            <strong>${escapeHtml(binding.name || binding.action.label || binding.action.target)}</strong>
            <span>${escapeHtml(binding.action.type === 'sound' ? actionSummary(binding.action) : (binding.action.label || actionSummary(binding.action)))}</span>
          </div>
          <button class="delete-btn" type="button" title="Delete shortcut">${icon('trash')}</button>
        </div>
        <div class="binding-foot">
          <span class="keycap">${escapeHtml(binding.keyName)}</span>
          <span class="chip ${binding.block ? 'blocked' : ''}">${icon(binding.block ? 'ban' : 'arrow-right')}${binding.block ? 'Key blocked' : 'Key passes through'}</span>
          ${binding.category === 'games' ? `<span class="chip accent">${icon('gamepad-2')}Games</span>` : ''}
        </div>`;

      card.querySelector('.delete-btn').addEventListener('click', (event) => {
        event.stopPropagation();
        if (confirm(`Delete the shortcut for "${binding.keyName}"?`)) send('deleteBinding', { id: binding.id });
      });
      card.addEventListener('click', () => openBindingModal(device, binding));
      grid.appendChild(card);
    });
  }

  /* ---------- shortcut editor ---------- */

  function renderIconPicker() {
    const autoArt = modal.autoIconUrl ? imgHtml(modal.autoIconUrl, defaultGlyph({ type: modal.actionType, target: modal.target })) : icon('wand');
    const hasCustom = modal.icon.startsWith('img:') && modal.customIconUrl;
    const uploadArt = hasCustom ? imgHtml(modal.customIconUrl, 'image') : icon('upload');

    const parts = [
      `<button class="icon-choice wide ${modal.icon === 'auto' ? 'selected' : ''}" data-icon="auto" type="button" title="Use the website's logo or the app's icon">${autoArt}<span>Auto</span></button>`,
      `<button class="icon-choice wide ${hasCustom ? 'selected' : ''}" data-icon="upload" type="button" title="Upload a picture">${uploadArt}<span>${hasCustom ? 'Picture' : 'Upload'}</span></button>`
    ];
    pickableIcons.forEach((name) => {
      parts.push(`<button class="icon-choice ${modal.icon === name ? 'selected' : ''}" data-icon="${name}" type="button" title="${name}">${icon(name)}</button>`);
    });
    $('#iconPicker').innerHTML = parts.join('');

    $$('.icon-choice').forEach((button) => button.addEventListener('click', () => {
      const value = button.dataset.icon;
      if (value === 'upload') {
        send('pickIcon', {});
        return;
      }
      modal.icon = value;
      renderIconPicker();
      renderKeyboard();
    }));
  }

  /** Current modal state as a binding-like object, for previewing its icon on the keyboard. */
  function modalPreview() {
    return {
      icon: modal.icon,
      customIconUrl: modal.customIconUrl,
      autoIconUrl: modal.autoIconUrl,
      action: { type: modal.actionType, target: modal.target }
    };
  }

  function renderKeyboard() {
    const layout = layouts[state.keyLayout] || layouts.full;
    const deviceBindings = state.bindings.filter((b) => b.hardwareId === modal.deviceId);
    const keyboard = $('#visualKeyboard');
    keyboard.dataset.layout = state.keyLayout;
    keyboard.style.setProperty('--units', layout.units);
    keyboard.style.gridTemplateColumns = `repeat(${layout.units * 4}, minmax(0, 1fr))`;

    const html = [];
    layout.rows.forEach((row, rowIndex) => {
      let x = 0;
      row.forEach((item) => {
        if (item.gap) {
          x += item.gap;
          return;
        }
        const assigned = deviceBindings.find((b) => b.scanCode === item.scanCode && Boolean(b.e0) === item.e0);
        const isSelected = modal.scanCode === item.scanCode && Boolean(modal.e0) === item.e0;
        const editingThis = isSelected && (!assigned || assigned.id === modal.editingId);
        const shown = editingThis && modal.target ? modalPreview() : assigned;
        const title = assigned
          ? `${item.label} · ${assigned.name || assigned.action.label} → ${actionSummary(assigned.action)}`
          : item.label;
        const style = `grid-column:${Math.round(x * 4) + 1} / span ${Math.round(item.w * 4)};grid-row:${rowIndex + 1} / span ${item.h}`;
        const art = shown ? `<span class="visual-key-icon">${bindingIconHtml(shown).html}</span>` : '';
        html.push(`<button class="visual-key ${shown ? 'assigned' : ''} ${isSelected ? 'chosen' : ''}" style="${style}" data-scan="${item.scanCode}" data-e0="${item.e0}" data-label="${escapeHtml(item.label)}" type="button" title="${escapeHtml(title)}"><span class="visual-key-label">${escapeHtml(item.label)}</span>${art}</button>`);
        x += item.w;
      });
    });
    keyboard.innerHTML = html.join('');

    $$('.visual-key').forEach((button) => button.addEventListener('click', () => {
      const scanCode = Number(button.dataset.scan);
      const e0 = button.dataset.e0 === 'true';
      const assigned = deviceBindings.find((b) => b.scanCode === scanCode && Boolean(b.e0) === e0);
      if (assigned && assigned.id !== modal.editingId) {
        const device = state.devices.find((d) => d.hardwareId === modal.deviceId);
        if (device) openBindingModal(device, assigned);
        return;
      }
      if (modal.recording) send('cancelRecord', {});
      modal.recording = false;
      modal.scanCode = scanCode;
      modal.e0 = e0;
      modal.keyName = button.dataset.label;
      updateKeyStatus('Selected on layout');
      renderKeyboard();
      updateSaveButton();
    }));

    updateAssignmentDetail(deviceBindings);
  }

  function updateKeyStatus(prefix) {
    $('#recordKeycap').textContent = modal.keyName || '—';
    $('#recordStatus').textContent = modal.keyName ? `${prefix}: ${modal.keyName}` : 'Choose a key below.';
  }

  function updateAssignmentDetail(deviceBindings) {
    const detail = $('#keyAssignmentDetail');
    if (modal.scanCode === null) {
      detail.textContent = 'Click a key. Assigned keys show their icon; clicking one edits it.';
      return;
    }
    const assigned = deviceBindings.find((b) => b.scanCode === modal.scanCode && Boolean(b.e0) === Boolean(modal.e0));
    detail.textContent = assigned && assigned.id === modal.editingId
      ? `Editing ${modal.keyName}: “${assigned.name || assigned.action.label}”. Pick a different free key to move it.`
      : `${modal.keyName} is free on this device. Save to assign it.`;
  }

  function openBindingModal(device, binding = null, preset = null) {
    modal.open = true;
    modal.editingId = binding ? binding.id : null;
    modal.deviceId = device.hardwareId;
    modal.scanCode = binding ? binding.scanCode : null;
    modal.e0 = binding ? Boolean(binding.e0) : false;
    modal.keyName = binding ? binding.keyName : '';
    modal.actionType = binding ? binding.action.type : (preset ? preset.type : 'launch');
    modal.target = binding ? binding.action.target : (preset ? preset.target : '');
    modal.label = binding ? binding.action.label : (preset ? preset.label : '');
    modal.name = binding ? (binding.name || binding.action.label || '') : (preset ? preset.name : '');
    let iconValue = binding ? (binding.icon || 'auto') : 'auto';
    if (legacyEmoji[iconValue]) iconValue = legacyEmoji[iconValue];
    if (!iconValue.startsWith('img:') && iconValue !== 'auto' && !window.MK_ICONS[iconValue]) iconValue = 'auto';
    modal.icon = iconValue;
    modal.customIconUrl = binding ? binding.customIconUrl : null;
    modal.autoIconUrl = binding ? binding.autoIconUrl : null;
    modal.category = binding ? (binding.category || 'general') : 'general';
    modal.block = binding ? binding.block : true;

    $('#bindingModalTitle').textContent = binding ? 'Edit shortcut' : 'Add shortcut';
    $('#bindingDeviceName').textContent = device.name;
    $('#shortcutName').value = modal.name;
    $('#shortcutCategory').value = modal.category;
    updateKeyStatus('Selected');
    $('#blockToggle').checked = modal.block;
    $('#launchPath').value = modal.actionType === 'launch' ? modal.target : '';
    $('#openTarget').value = modal.actionType === 'open' ? modal.target : '';
    $('#shortcutCombo').value = modal.actionType === 'shortcut' ? modal.target : '';
    $('#bindingModal').classList.remove('hidden');

    setActionTab(modal.actionType);
    renderIconPicker();
    renderKeyboard();
    renderQuickApps();
    updateMediaSelection();
    renderSoundPicker();
    updateSaveButton();
    requestAutoIcon(true);
  }

  function closeBindingModal() {
    if (!modal.open) return;
    modal.open = false;
    if (modal.recording) send('cancelRecord', {});
    modal.recording = false;
    $('#bindingModal').classList.add('hidden');
  }

  function startRecording() {
    modal.recording = true;
    $('#recordKeycap').textContent = '…';
    $('#recordStatus').textContent = 'Waiting for a key on this device…';
    send('recordKey', { hardwareId: modal.deviceId });
  }

  function onKeyCaptured(payload) {
    if (!modal.open) return;
    modal.recording = false;
    modal.scanCode = payload.scanCode;
    modal.e0 = Boolean(payload.e0);
    modal.keyName = payload.keyName || 'Key';
    updateKeyStatus('Captured');
    renderKeyboard();
    updateSaveButton();
  }

  const builtinActionTypes = ['launch', 'open', 'media', 'shortcut', 'sound'];

  function setActionTab(type) {
    modal.actionType = type;
    const tab = builtinActionTypes.includes(type) ? type : 'more';
    $$('#actionTabs .tab').forEach((t) => t.classList.toggle('active', t.dataset.action === tab));
    $$('[data-panel]').forEach((panel) => panel.classList.toggle('hidden', panel.dataset.panel !== tab));
    renderModuleActions();
    updateSaveButton();
  }

  /** The "More" tab: actions that modules registered (PC controls, game mode, ...). */
  function renderModuleActions() {
    const list = $('#moduleActionList');
    if (!list) return;
    const pickable = moduleActions.filter((a) => !a.hidden);
    if (pickable.length === 0) {
      list.innerHTML = '<div class="sound-pick-empty">No extra actions available.</div>';
      return;
    }
    const groups = {};
    pickable.forEach((a) => { (groups[a.group || 'Other'] = groups[a.group || 'Other'] || []).push(a); });
    list.innerHTML = Object.entries(groups).map(([group, items]) => `
      <div class="module-action-group">
        <h5>${escapeHtml(group)}</h5>
        <div class="module-action-grid">${items.map((a) => {
          const index = moduleActions.indexOf(a);
          const selected = modal.actionType === a.type && modal.target === a.target;
          return `<button class="module-action ${selected ? 'selected' : ''}" data-index="${index}" type="button" title="${escapeHtml(a.description || a.label)}">${icon(a.icon || 'sparkles')}<span>${escapeHtml(a.label)}</span></button>`;
        }).join('')}</div>
      </div>`).join('');
    list.querySelectorAll('.module-action').forEach((button) => button.addEventListener('click', () => {
      const a = moduleActions[Number(button.dataset.index)];
      modal.actionType = a.type;
      modal.target = a.target;
      modal.label = a.label;
      if (!String(modal.name || '').trim()) {
        modal.name = a.label;
        $('#shortcutName').value = a.label;
      }
      renderModuleActions();
      targetChanged();
    }));
  }

  /** Call whenever the action or its target changes. */
  function targetChanged() {
    updateSaveButton();
    requestAutoIcon();
    renderKeyboard();
  }

  let autoIconTimer = null;
  function requestAutoIcon(immediate = false) {
    clearTimeout(autoIconTimer);
    const type = modal.actionType;
    const target = String(modal.target || '').trim();
    if (!target || (type !== 'open' && type !== 'launch')) {
      if (modal.autoIconUrl) {
        modal.autoIconUrl = null;
        renderIconPicker();
      }
      return;
    }
    autoIconTimer = setTimeout(() => send('resolveIcon', { type, target }), immediate ? 0 : 450);
  }

  function onIconResolved(payload) {
    const quick = Object.entries(quickApps).find(([, app]) => app.site === payload.target);
    if (quick && payload.type === 'open') {
      if (payload.url) {
        state.quickAppIcons[quick[0]] = payload.url;
        renderQuickApps();
      }
      return;
    }
    if (!modal.open || payload.type !== modal.actionType || payload.target !== String(modal.target || '').trim()) return;
    modal.autoIconUrl = payload.url || null;
    renderIconPicker();
    renderKeyboard();
  }

  function onFaviconReady() {
    // A website logo finished downloading: refresh anything still waiting for one.
    Object.entries(quickApps).forEach(([key, app]) => {
      if (!state.quickAppIcons[key]) send('resolveIcon', { type: 'open', target: app.site });
    });
    if (modal.open && modal.actionType === 'open' && !modal.autoIconUrl) requestAutoIcon(true);
  }

  function onIconPicked(payload) {
    if (!modal.open || !payload.icon) return;
    modal.icon = payload.icon;
    modal.customIconUrl = payload.url || null;
    renderIconPicker();
    renderKeyboard();
  }

  function renderQuickApps() {
    $$('.quick-app').forEach((button) => {
      const key = button.dataset.app;
      const holder = button.querySelector('.quick-app-icon');
      const url = state.quickAppIcons[key];
      holder.innerHTML = url ? imgHtml(url, holder.dataset.fallback) : icon(holder.dataset.fallback);
      button.classList.toggle('selected', modal.actionType === 'launch' && modal.label === quickApps[key].label);
    });
  }

  function updateMediaSelection() {
    $$('.media-btn').forEach((button) => {
      button.classList.toggle('selected', modal.actionType === 'media' && button.dataset.media === modal.target);
    });
  }

  function renderSoundPicker() {
    const list = $('#soundPickList');
    const items = sounds();
    if (items.length === 0) {
      list.innerHTML = '<div class="sound-pick-empty">No sounds yet. Add some in Audio → Soundboard.</div>';
      return;
    }
    list.innerHTML = items.map((sound) =>
      `<button class="sound-pick ${modal.actionType === 'sound' && modal.target === sound.id ? 'selected' : ''}" data-sound="${escapeHtml(sound.id)}" type="button">${icon(soundIconName(sound))}<span>${escapeHtml(sound.name)}</span></button>`).join('');
    list.querySelectorAll('.sound-pick').forEach((button) => button.addEventListener('click', () => {
      const sound = items.find((s) => s.id === button.dataset.sound);
      if (!sound) return;
      modal.target = sound.id;
      modal.label = sound.name;
      if (!String(modal.name || '').trim()) {
        modal.name = sound.name;
        $('#shortcutName').value = sound.name;
      }
      renderSoundPicker();
      targetChanged();
    }));
  }

  function updateSaveButton() {
    const hasKey = modal.scanCode !== null && modal.scanCode !== undefined;
    const hasTarget = Boolean(String(modal.target || '').trim());
    const hasName = Boolean(String(modal.name || '').trim());
    $('#saveBindingBtn').disabled = !(hasKey && hasTarget && hasName);
  }

  function buildCombo(event) {
    const parts = [];
    if (event.ctrlKey) parts.push('Ctrl');
    if (event.shiftKey) parts.push('Shift');
    if (event.altKey) parts.push('Alt');
    if (event.metaKey) parts.push('Win');

    const key = event.key;
    if (['Control', 'Shift', 'Alt', 'Meta'].includes(key)) return null;

    const named = {
      ' ': 'Space', ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right',
      Escape: 'Esc', Enter: 'Enter', Tab: 'Tab', Backspace: 'Backspace', Delete: 'Delete',
      Home: 'Home', End: 'End', PageUp: 'PageUp', PageDown: 'PageDown', Insert: 'Insert',
      CapsLock: 'CapsLock', NumLock: 'NumLock', ScrollLock: 'ScrollLock', PrintScreen: 'PrintScreen',
      Pause: 'Pause', ContextMenu: 'Menu', '+': 'Plus'
    };

    parts.push(named[key] || (key.length === 1 ? key.toUpperCase() : key));
    return parts.join('+');
  }

  function onComboKeydown(event) {
    if (!comboRecording) return;
    event.preventDefault();
    event.stopPropagation();

    if (event.key === 'Escape') {
      comboRecording = false;
      $('#recordComboBtn').textContent = 'Record combination';
      $('#shortcutCombo').value = modal.target;
      return;
    }

    if (['Control', 'Shift', 'Alt', 'Meta'].includes(event.key)) {
      const preview = [];
      if (event.ctrlKey) preview.push('Ctrl');
      if (event.shiftKey) preview.push('Shift');
      if (event.altKey) preview.push('Alt');
      if (event.metaKey) preview.push('Win');
      $('#shortcutCombo').value = preview.length ? preview.join('+') + '+…' : '…';
      return;
    }

    const combo = buildCombo(event);
    if (!combo) return;

    comboRecording = false;
    $('#recordComboBtn').textContent = 'Record combination';
    modal.target = combo;
    modal.label = combo;
    $('#shortcutCombo').value = combo;
    targetChanged();
  }

  function onAppResolved(payload) {
    if (!modal.open || !payload.path) return;
    modal.target = payload.path;
    modal.label = (quickApps[payload.app] && quickApps[payload.app].label) || basename(payload.path);
    $('#launchPath').value = payload.path;
    renderQuickApps();
    targetChanged();
  }

  function onFilePicked(payload) {
    if (!modal.open || !payload.path) return;
    modal.target = payload.path;
    modal.label = basename(payload.path) || payload.path;
    if (payload.kind === 'folder') {
      $('#openTarget').value = payload.path;
    } else {
      $('#launchPath').value = payload.path;
      renderQuickApps();
    }
    targetChanged();
  }

  /* ---------- detect device overlay ---------- */

  function openDetect() {
    detectedDevice = null;
    $('#detectListening').classList.remove('hidden');
    $('#detectResult').classList.add('hidden');
    $('#detectOverlay').classList.remove('hidden');
    send('detect');
  }

  function closeDetect() {
    $('#detectOverlay').classList.add('hidden');
    send('cancelDetect');
  }

  function onDeviceDetected(payload) {
    detectedDevice = payload;
    $('#detectListening').classList.add('hidden');
    $('#detectResult').classList.remove('hidden');
    $('#detectDeviceId').textContent = payload.displayId || payload.hardwareId;
    $('#detectName').value = payload.suggestedName || 'Keyboard';
    const role = payload.existingRole === 'main' ? 'main' : 'macro';
    $$('input[name="detectRole"]').forEach((radio) => { radio.checked = radio.value === role; });
    $('#detectName').focus();
    $('#detectName').select();
  }

  function saveDetectedDevice() {
    if (!detectedDevice) return;
    const name = $('#detectName').value.trim() || 'Unnamed device';
    const roleInput = document.querySelector('input[name="detectRole"]:checked');
    const role = roleInput ? roleInput.value : 'macro';
    send('saveDevice', { hardwareId: detectedDevice.hardwareId, name, role });
    if (role === 'macro') state.selectedDeviceId = detectedDevice.hardwareId;
    closeDetect();
  }

  /* ============================================================
     Audio
     ============================================================ */

  const NONE = '';

  function deviceGlyph(name, kind) {
    if (/cable|vb-audio|voicemeeter|virtual/i.test(name)) return 'plug';
    if (kind === 'input') return 'mic';
    if (/head(phone|set)|earbud|airpods|buds|earphone/i.test(name)) return 'headphones';
    if (/monitor|display|hdmi|displayport|tv/i.test(name)) return 'monitor';
    return 'speaker';
  }

  /** Fill a <select> with devices, keeping a disconnected saved choice visible. */
  function fillSelect(select, devices, value, placeholder) {
    const options = [`<option value="${NONE}">${escapeHtml(placeholder)}</option>`];
    devices.forEach((d) => options.push(`<option value="${escapeHtml(d.id)}">${escapeHtml(d.name)}${d.isDefault ? ' (default)' : ''}</option>`));
    if (value && !devices.some((d) => d.id === value)) options.push(`<option value="${escapeHtml(value)}">Disconnected device</option>`);
    select.innerHTML = options.join('');
    select.value = value || NONE;
  }

  function setRange(id, value) {
    const input = $('#' + id);
    if (document.activeElement !== input) input.value = value;
    $('#' + id + 'Label').textContent = Math.round(Number(input.value)) + '%';
    setRangeFill(input);
  }

  function setStatus(el, ok, err, okText) {
    el.className = 'status-line';
    if (err) {
      el.classList.add('err');
      el.innerHTML = icon('circle-alert') + `<span>${escapeHtml(err)}</span>`;
    } else if (ok) {
      el.classList.add('ok');
      el.innerHTML = icon('circle-check') + `<span>${escapeHtml(okText)}</span>`;
    } else {
      el.innerHTML = '';
    }
  }

  function findDevice(id) {
    return state.audio.outputs.concat(state.audio.inputs).find((d) => d.id === id) || null;
  }

  function renderAudio() {
    const audio = state.audio;
    $('#audioUnavailable').classList.toggle('hidden', audio.available !== false);
    $('#audioContent').classList.toggle('hidden', audio.available === false);
    if (!audio.available || !audio.config) return;

    const cfg = audio.config;
    const outputs = audio.outputs;
    const inputs = audio.inputs;
    const errors = audio.errors || {};
    const running = audio.running || {};
    const defaultOut = outputs.find((d) => d.isDefault);

    // Output list
    const list = $('#outputList');
    if (outputs.length === 0) {
      list.innerHTML = '<div class="audio-device-empty">No output devices are connected. Plug in headphones or speakers, or connect your Bluetooth headset, and they appear here automatically.</div>';
    } else {
      list.innerHTML = outputs.map((d) => `
        <div class="audio-device ${d.isDefault ? 'is-default' : ''}" data-id="${escapeHtml(d.id)}">
          <span class="audio-device-icon">${icon(deviceGlyph(d.name, 'output'))}</span>
          <div class="audio-device-name"><strong>${escapeHtml(d.name)}</strong><span>${d.isDefault ? 'Windows plays sound here' : 'Available'}</span></div>
          <div class="range-row"><input class="range device-volume" type="range" min="0" max="100" value="${d.volume}" /><span class="range-value">${d.volume}%</span></div>
          <button class="icon-btn device-mute ${d.muted ? 'is-muted' : ''}" type="button" title="${d.muted ? 'Unmute' : 'Mute'}">${icon(d.muted ? 'volume-x' : 'volume-2')}</button>
          ${d.isDefault
            ? `<span class="default-badge">${icon('check')}Output</span>`
            : '<button class="btn btn-ghost small make-default" type="button">Use this</button>'}
        </div>`).join('');

      list.querySelectorAll('.audio-device').forEach((row) => {
        const id = row.dataset.id;
        const device = outputs.find((d) => d.id === id);
        const volume = row.querySelector('.device-volume');
        setRangeFill(volume);
        volume.addEventListener('input', () => {
          row.querySelector('.range-value').textContent = volume.value + '%';
          setRangeFill(volume);
          throttle('vol:' + id, () => send('setDeviceVolume', { id, volume: Number(volume.value) }));
        });
        row.querySelector('.device-mute').addEventListener('click', () => send('setMute', { id, mute: !device.muted }));
        const makeDefault = row.querySelector('.make-default');
        if (makeDefault) makeDefault.addEventListener('click', () => send('setDefaultOutput', { id }));
      });
    }

    // Dual output
    $('#dualPrimaryName').textContent = defaultOut ? defaultOut.name : 'your main output';
    $('#dualToggle').checked = cfg.dualOutputEnabled;
    fillSelect($('#dualSecondary'), outputs.filter((d) => !d.isDefault), cfg.secondaryOutputId, 'Choose a second device…');
    setStatus($('#dualStatus'), cfg.dualOutputEnabled && running.dual, errors.dual,
      `Playing on ${defaultOut ? defaultOut.name : 'the main output'} and ${(findDevice(cfg.secondaryOutputId) || {}).name || 'the second device'}.`);

    // Headsets
    fillSelect($('#hs1Output'), outputs, cfg.headset1.outputId, 'Choose headphones…');
    fillSelect($('#hs1Input'), inputs, cfg.headset1.inputId, 'Choose a microphone…');
    fillSelect($('#hs2Output'), outputs, cfg.headset2.outputId, 'Choose headphones…');
    fillSelect($('#hs2Input'), inputs, cfg.headset2.inputId, 'Choose a microphone…');
    $$('.mute-btn').forEach((button) => {
      const device = findDevice($('#' + button.dataset.deviceSelect).value);
      const isInput = button.dataset.kind === 'input';
      const muted = Boolean(device && device.muted);
      button.disabled = !device;
      button.classList.toggle('is-muted', muted);
      button.title = !device ? 'Choose a device first' : (muted ? 'Unmute' : 'Mute');
      button.innerHTML = icon(isInput ? (muted ? 'mic-off' : 'mic') : (muted ? 'volume-x' : 'volume-2'));
    });

    $('#route21Toggle').checked = cfg.route2To1.enabled;
    $('#route12Toggle').checked = cfg.route1To2.enabled;
    setRange('route21Volume', cfg.route2To1.volume);
    setRange('route12Volume', cfg.route1To2.volume);
    setStatus($('#route21Status'), cfg.route2To1.enabled && running.route2to1, errors.route2to1, 'Live');
    setStatus($('#route12Status'), cfg.route1To2.enabled && running.route1to2, errors.route1to2, 'Live');

    // Soundboard
    const board = cfg.soundboard;
    $('#boardToggle').checked = board.enabled;
    fillSelect($('#boardMic'), inputs.filter((d) => !/cable output|vb-audio|voicemeeter/i.test(d.name)), board.micId, 'No mic (sounds only)');
    fillSelect($('#boardCable'), outputs, board.cableId, 'Choose the virtual cable…');
    setRange('boardMicVolume', board.micVolume);
    setRange('boardVolume', board.volume);
    $('#boardMonitorToggle').checked = board.monitorEnabled;
    fillSelect($('#boardMonitor'), outputs, board.monitorId, 'Default output');
    $('#boardMonitor').disabled = !board.monitorEnabled;
    $('#cableNotice').classList.toggle('hidden', audio.cableFound);
    const cableName = (findDevice(board.cableId) || {}).name || 'the cable';
    setStatus($('#boardStatus'), board.enabled && running.soundboard, errors.soundboard,
      `Live: your mic and sounds go to ${cableName}. In Discord or your game, choose the cable's output (e.g. "CABLE Output") as your microphone.`);

    renderSoundTiles();
    if (modal.open) renderSoundPicker();
  }

  function soundBindings(soundId) {
    return state.bindings.filter((b) => b.action.type === 'sound' && b.action.target === soundId);
  }

  /* ---------- Soundboard: pages, tiles, editor, drag and drop ---------- */

  // Lucide icons used by the soundboard (also offered as sound icons).
  Object.assign(window.MK_ICONS, {
    'search': '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    'repeat': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
    'scissors': '<circle cx="6" cy="6" r="3"/><path d="M8.12 8.12 12 12"/><path d="M20 4 8.12 15.88"/><circle cx="6" cy="18" r="3"/><path d="M14.8 14.8 20 20"/>',
    'megaphone': '<path d="m3 11 18-5v12L3 14v-3z"/><path d="M11.6 16.8a3 3 0 1 1-5.8-1.6"/>',
    'laugh': '<circle cx="12" cy="12" r="10"/><path d="M18 13a6 6 0 0 1-6 5 6 6 0 0 1-6-5h12Z"/><line x1="9" x2="9.01" y1="9" y2="9"/><line x1="15" x2="15.01" y1="9" y2="9"/>',
    'smile': '<circle cx="12" cy="12" r="10"/><path d="M8 14s1.5 2 4 2 4-2 4-2"/><line x1="9" x2="9.01" y1="9" y2="9"/><line x1="15" x2="15.01" y1="9" y2="9"/>',
    'frown': '<circle cx="12" cy="12" r="10"/><path d="M16 16s-1.5-2-4-2-4 2-4 2"/><line x1="9" x2="9.01" y1="9" y2="9"/><line x1="15" x2="15.01" y1="9" y2="9"/>',
    'skull': '<path d="m12.5 17-.5-1-.5 1h1z"/><path d="M15 22a1 1 0 0 0 1-1v-1a2 2 0 0 0 1.56-3.25 8 8 0 1 0-11.12 0A2 2 0 0 0 8 20v1a1 1 0 0 0 1 1z"/><circle cx="15" cy="12" r="1"/><circle cx="9" cy="12" r="1"/>',
    'ghost': '<path d="M9 10h.01"/><path d="M15 10h.01"/><path d="M12 2a8 8 0 0 0-8 8v12l3-3 2.5 2.5L12 19l2.5 2.5L17 19l3 3V10a8 8 0 0 0-8-8z"/>',
    'trophy': '<path d="M6 9H4.5a2.5 2.5 0 0 1 0-5H6"/><path d="M18 9h1.5a2.5 2.5 0 0 0 0-5H18"/><path d="M4 22h16"/><path d="M10 14.66V17c0 .55-.47.98-.97 1.21C7.85 18.75 7 20.24 7 22"/><path d="M14 14.66V17c0 .55.47.98.97 1.21C16.15 18.75 17 20.24 17 22"/><path d="M18 2H6v7a6 6 0 0 0 12 0V2Z"/>',
    'thumbs-up': '<path d="M7 10v12"/><path d="M15 5.88 14 10h5.83a2 2 0 0 1 1.92 2.56l-2.33 8A2 2 0 0 1 17.5 22H4a2 2 0 0 1-2-2v-8a2 2 0 0 1 2-2h2.76a2 2 0 0 0 1.79-1.11L12 2a3.13 3.13 0 0 1 3 3.88Z"/>',
    'siren': '<path d="M7 18v-6a5 5 0 1 1 10 0v6"/><path d="M5 21a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-1a2 2 0 0 0-2-2H7a2 2 0 0 0-2 2z"/><path d="M21 12h1"/><path d="M18.5 4.5 18 5"/><path d="M2 12h1"/><path d="M12 2v1"/><path d="m4.929 4.929.707.707"/><path d="M12 12v6"/>',
    'drum': '<path d="m2 2 8 8"/><path d="m22 2-8 8"/><ellipse cx="12" cy="9" rx="10" ry="5"/><path d="M7 13.4v7.9"/><path d="M12 14v8"/><path d="M17 13.4v7.9"/><path d="M2 9v8a10 5 0 0 0 20 0V9"/>',
    'bomb': '<circle cx="11" cy="13" r="9"/><path d="M14.35 4.65 16.3 2.7a2.41 2.41 0 0 1 3.4 0l1.6 1.6a2.4 2.4 0 0 1 0 3.4l-1.95 1.95"/><path d="m22 2-1.5 1.5"/>',
    'crown': '<path d="M11.562 3.266a.5.5 0 0 1 .876 0L15.39 8.87a1 1 0 0 0 1.516.294L21.183 5.5a.5.5 0 0 1 .798.519l-2.834 10.246a1 1 0 0 1-.956.734H5.81a1 1 0 0 1-.957-.734L2.02 6.02a.5.5 0 0 1 .798-.519l4.276 3.664a1 1 0 0 0 1.516-.294z"/><path d="M5 21h14"/>',
    'target': '<circle cx="12" cy="12" r="10"/><circle cx="12" cy="12" r="6"/><circle cx="12" cy="12" r="2"/>',
    'swords': '<polyline points="14.5 17.5 3 6 3 3 6 3 17.5 14.5"/><line x1="13" x2="19" y1="19" y2="13"/><line x1="16" x2="20" y1="16" y2="20"/><line x1="19" x2="21" y1="21" y2="19"/><polyline points="14.5 6.5 18 3 21 3 21 6 17.5 9.5"/><line x1="5" x2="9" y1="14" y2="18"/><line x1="7" x2="4" y1="17" y2="20"/><line x1="3" x2="5" y1="19" y2="21"/>'
  });

  const SOUND_ICONS = ['audio-lines', 'music', 'megaphone', 'bell', 'siren', 'zap', 'flame', 'bomb', 'star', 'heart',
    'laugh', 'smile', 'frown', 'skull', 'ghost', 'trophy', 'crown', 'thumbs-up', 'target', 'swords', 'drum',
    'gamepad-2', 'rocket', 'sparkles', 'mic', 'headphones', 'coffee'];
  const SOUND_COLORS = ['', '#8f7bff', '#4aa8ff', '#2bd4bd', '#3ddc97', '#f4b740', '#f28c38', '#f26b6b', '#ec5fa8', '#9aa2b4'];
  const SOUND_EXTS = ['mp3', 'wav', 'm4a', 'aac', 'wma', 'flac', 'aiff', 'aif', 'ogg', 'opus', 'mp4'];
  const MAX_DROP_BYTES = 25 * 1024 * 1024; // Only for the base64 fallback.

  const sb = { page: null, search: '', playing: new Set(), dragId: null, dragPage: null, editingId: null, renaming: null, flash: new Set() };

  function boardCfg() {
    return (state.audio.config && state.audio.config.soundboard) || null;
  }

  /** Pages in order. Older configs have none: everything is on one "General" page. */
  function soundPages() {
    const board = boardCfg();
    return board && Array.isArray(board.categories) && board.categories.length ? board.categories : [{ id: 'general', name: 'General' }];
  }

  function currentPage() {
    const pages = soundPages();
    if (!pages.some((p) => p.id === sb.page)) sb.page = pages[0].id;
    return sb.page;
  }

  function pageOf(sound) {
    const pages = soundPages();
    return pages.some((p) => p.id === sound.category) ? sound.category : pages[0].id;
  }

  function formatMs(ms) {
    const total = Math.max(0, Number(ms) || 0) / 1000;
    const m = Math.floor(total / 60);
    const s = total - m * 60;
    return `${m}:${s < 10 ? '0' : ''}${s.toFixed(1)}`;
  }

  function soundIconName(sound) {
    return sound.icon && window.MK_ICONS[sound.icon] ? sound.icon : 'audio-lines';
  }

  function soundColor(sound) {
    return /^#[0-9a-f]{6}$/i.test(sound.color || '') ? sound.color : '';
  }

  function soundKeys(soundId) {
    return soundBindings(soundId).map((b) => {
      const device = state.devices.find((d) => d.hardwareId === b.hardwareId);
      return `${b.keyName}${device ? ' · ' + device.name : ''}`;
    });
  }

  function renderSoundTabs() {
    const box = $('#soundTabs');
    if (!box || sb.renaming) return;
    const pages = soundPages();
    const page = currentPage();
    const all = sounds();
    const searching = sb.search.trim().length > 0;
    box.innerHTML = pages.map((p) => {
      const count = all.filter((s) => pageOf(s) === p.id).length;
      const active = !searching && p.id === page;
      return `
        <div class="sb-tab ${active ? 'active' : ''}" data-page="${escapeHtml(p.id)}" role="tab" aria-selected="${active}" draggable="true" title="${escapeHtml(p.name)}: double-click to rename, drag to reorder">
          <span class="sb-tab-name">${escapeHtml(p.name)}</span>
          <span class="sb-tab-count">${count}</span>
          ${active && pages.length > 1 ? `<button class="sb-tab-x" type="button" title="Delete this page">${icon('x')}</button>` : ''}
        </div>`;
    }).join('');

    box.querySelectorAll('.sb-tab').forEach((tab) => {
      const id = tab.dataset.page;
      tab.addEventListener('click', (event) => {
        if (event.target.closest('.sb-tab-x')) return;
        if (sb.search) { sb.search = ''; $('#soundSearch').value = ''; }
        sb.page = id;
        renderSoundTiles();
      });
      tab.addEventListener('dblclick', () => startRenamePage(id));
      const del = tab.querySelector('.sb-tab-x');
      if (del) del.addEventListener('click', () => deletePage(id));

      // Drag tabs to reorder pages; drop a sound on a tab to move it to that page.
      tab.addEventListener('dragstart', (event) => {
        sb.dragPage = id;
        event.dataTransfer.effectAllowed = 'move';
        event.dataTransfer.setData('application/x-mk-page', id);
        tab.classList.add('dragging');
      });
      tab.addEventListener('dragend', () => {
        sb.dragPage = null;
        tab.classList.remove('dragging');
        box.querySelectorAll('.drop-before, .drop-after, .drop-into').forEach((t) => t.classList.remove('drop-before', 'drop-after', 'drop-into'));
      });
      tab.addEventListener('dragover', (event) => {
        if (sb.dragId) {
          event.preventDefault();
          event.dataTransfer.dropEffect = 'move';
          tab.classList.add('drop-into');
        } else if (sb.dragPage && sb.dragPage !== id) {
          event.preventDefault();
          const r = tab.getBoundingClientRect();
          const after = event.clientX > r.left + r.width / 2;
          tab.classList.toggle('drop-after', after);
          tab.classList.toggle('drop-before', !after);
        }
      });
      tab.addEventListener('dragleave', () => tab.classList.remove('drop-before', 'drop-after', 'drop-into'));
      tab.addEventListener('drop', (event) => {
        const after = tab.classList.contains('drop-after');
        tab.classList.remove('drop-before', 'drop-after', 'drop-into');
        if (sb.dragId) {
          event.preventDefault();
          event.stopPropagation();
          moveSoundToPage(sb.dragId, id);
        } else if (sb.dragPage && sb.dragPage !== id) {
          event.preventDefault();
          const ids = soundPages().map((p) => p.id).filter((x) => x !== sb.dragPage);
          let index = ids.indexOf(id);
          if (after) index++;
          ids.splice(index, 0, sb.dragPage);
          const board = boardCfg();
          if (board && board.categories) board.categories.sort((a, b) => ids.indexOf(a.id) - ids.indexOf(b.id));
          send('reorderSoundCategories', { ids });
          renderSoundTabs();
        }
      });
    });
  }

  function startRenamePage(id) {
    const tab = document.querySelector(`#soundTabs .sb-tab[data-page="${CSS.escape(id)}"]`);
    const page = soundPages().find((p) => p.id === id);
    if (!tab || !page) return;
    sb.renaming = id;
    tab.draggable = false;
    tab.classList.add('renaming');
    tab.innerHTML = `<input class="sb-tab-input" type="text" maxlength="32" value="${escapeHtml(page.name)}" spellcheck="false" aria-label="Page name" />`;
    const input = tab.querySelector('input');
    input.focus();
    input.select();
    let done = false;
    const finish = (save) => {
      if (done) return;
      done = true;
      const value = input.value.trim();
      sb.renaming = null;
      if (save && value && value !== page.name) {
        page.name = value;
        send('renameSoundCategory', { id, name: value });
      }
      renderSoundTiles();
    };
    input.addEventListener('keydown', (event) => {
      if (event.key === 'Enter') finish(true);
      else if (event.key === 'Escape') { event.stopPropagation(); finish(false); }
    });
    input.addEventListener('blur', () => finish(true));
  }

  function deletePage(id) {
    const pages = soundPages();
    const page = pages.find((p) => p.id === id);
    if (!page || pages.length < 2) return;
    const count = sounds().filter((s) => pageOf(s) === id).length;
    const target = pages.find((p) => p.id !== id);
    const message = count > 0
      ? `Delete the page "${page.name}"?\n\nIts ${count} ${count === 1 ? 'sound moves' : 'sounds move'} to "${target.name}". No sounds are deleted.`
      : `Delete the empty page "${page.name}"?`;
    if (!confirm(message)) return;
    send('deleteSoundCategory', { id });
  }

  function moveSoundToPage(soundId, pageId) {
    const board = boardCfg();
    const sound = sounds().find((s) => s.id === soundId);
    if (!board || !sound || pageOf(sound) === pageId) return;
    // Optimistic: it goes to the end of that page; the host confirms with the audio state.
    sound.category = pageId;
    board.sounds = board.sounds.filter((s) => s !== sound).concat([sound]);
    send('updateSound', { id: soundId, category: pageId });
    const page = soundPages().find((p) => p.id === pageId);
    toast(`Moved "${sound.name}" to ${page ? page.name : 'that page'}.`, 'success');
    renderSoundTiles();
  }

  function visibleSounds() {
    const all = sounds();
    const q = sb.search.trim().toLowerCase();
    if (q) {
      const pages = soundPages();
      return all.filter((s) => {
        const page = pages.find((p) => p.id === pageOf(s));
        return s.name.toLowerCase().includes(q) || (page && page.name.toLowerCase().includes(q))
          || soundKeys(s.id).some((k) => k.toLowerCase().includes(q));
      });
    }
    const page = currentPage();
    return all.filter((s) => pageOf(s) === page);
  }

  function soundTileHtml(sound, showPage) {
    const keys = soundKeys(sound.id);
    const playing = sb.playing.has(sound.id);
    const color = soundColor(sound);
    const trimmed = (sound.trimStartMs || 0) > 0 || (sound.trimEndMs || 0) > 0;
    const page = showPage ? soundPages().find((p) => p.id === pageOf(sound)) : null;
    const playMs = sound.durationMs > 0 ? (sound.trimEndMs || sound.durationMs) - (sound.trimStartMs || 0) : 0;
    // Short clips: "0.6 s"; longer ones: "1:05".
    const length = playMs <= 0 ? '' : playMs < 10000 ? (playMs / 1000).toFixed(1) + ' s' : formatMs(playMs).replace(/\.\d$/, '');
    const badges = [
      page ? `<span class="sb-badge">${escapeHtml(page.name)}</span>` : '',
      sound.loop ? `<span class="sb-badge accent" title="Loops until you press it again">${icon('repeat')}Loop</span>` : '',
      trimmed ? `<span class="sb-badge" title="Trimmed">${icon('scissors')}Trim</span>` : '',
      length ? `<span class="sb-len" title="Length">${length}</span>` : ''
    ].join('');
    return `
      <div class="sound-tile ${playing ? 'playing' : ''} ${color ? 'tinted' : ''} ${sb.flash.has(sound.id) ? 'flash' : ''}" data-id="${escapeHtml(sound.id)}" draggable="true"${color ? ` style="--tile:${color}"` : ''}>
        <div class="sound-tile-top">
          <button class="sound-play" type="button" title="${playing ? 'Stop' : 'Play'}">
            <span class="sound-glyph">${icon(soundIconName(sound))}</span>
            <span class="sound-state">${icon(playing ? 'square' : 'play')}</span>
          </button>
          <div class="sound-info">
            <strong class="sound-title" title="${escapeHtml(sound.name)}">${escapeHtml(sound.name)}</strong>
            <span class="sound-key ${keys.length ? 'bound' : ''}" title="${escapeHtml(keys.join(', '))}">${keys.length ? escapeHtml(keys.join(', ')) : 'Not on a key yet'}</span>
          </div>
          <button class="icon-btn sound-edit" type="button" title="Edit: name, icon, colour, trim, loop, key">${icon('pencil')}</button>
        </div>
        <div class="sound-tile-foot">
          <div class="range-row"><input class="range sound-volume" type="range" min="0" max="150" value="${sound.volume}" title="Volume" /><span class="range-value">${sound.volume}%</span></div>
          <div class="sb-badges">${badges}</div>
        </div>
        <span class="sound-progress"></span>
      </div>`;
  }

  function renderSoundTiles() {
    if (!state.audio.config) return;
    const grid = $('#soundGrid');
    const active = document.activeElement;
    if (grid.contains(active) && active.matches('input')) return; // Don't disturb a volume drag.

    renderSoundTabs();
    const all = sounds();
    const items = visibleSounds();
    const searching = sb.search.trim().length > 0;
    const page = soundPages().find((p) => p.id === currentPage());
    $('#soundCount').textContent = all.length ? `${all.length} ${all.length === 1 ? 'sound' : 'sounds'}` : '';
    $('#soundEmpty').classList.toggle('hidden', items.length > 0);
    $('#soundEmptyText').innerHTML = searching
      ? `No sounds match <b>${escapeHtml(sb.search.trim())}</b>.`
      : all.length
        ? `<b>${escapeHtml(page ? page.name : 'This page')}</b> is empty. Click <b>Add sounds</b>, drag audio files here from File Explorer, or drop a sound on this page's tab.`
        : 'No sounds yet. Click <b>Add sounds</b> or drag MP3, WAV, M4A or OGG files here from File Explorer, then bind each one to a key.';
    $('#soundDropTarget').textContent = `to ${page ? page.name : 'this page'}`;

    grid.innerHTML = items.map((sound) => soundTileHtml(sound, searching)).join('');
    sb.flash.clear();

    grid.querySelectorAll('.sound-tile').forEach((tile) => {
      const id = tile.dataset.id;
      const sound = items.find((s) => s.id === id);
      const volume = tile.querySelector('.sound-volume');
      setRangeFill(volume);

      tile.querySelector('.sound-play').addEventListener('click', (event) => {
        event.currentTarget.blur();
        if (sb.playing.has(id)) {
          send('stopSound', { id });
          return;
        }
        send('playSound', { id });
        tile.classList.remove('flash');
        void tile.offsetWidth; // restart the animation
        tile.classList.add('flash');
      });
      tile.querySelector('.sound-edit').addEventListener('click', () => openSoundEditor(id));
      tile.addEventListener('dblclick', (event) => { if (!event.target.closest('button, input')) openSoundEditor(id); });
      volume.addEventListener('input', () => {
        tile.querySelector('.range-value').textContent = volume.value + '%';
        setRangeFill(volume);
      });
      volume.addEventListener('change', () => {
        sound.volume = Number(volume.value);
        send('updateSound', { id, volume: sound.volume });
        volume.blur();
      });

      // Drag to reorder (but not from the volume slider).
      tile.addEventListener('pointerdown', (event) => { tile.draggable = !event.target.closest('input'); });
      tile.addEventListener('dragstart', (event) => {
        sb.dragId = id;
        event.dataTransfer.effectAllowed = 'move';
        event.dataTransfer.setData('application/x-mk-sound', id);
        requestAnimationFrame(() => tile.classList.add('dragging'));
      });
      tile.addEventListener('dragend', () => {
        sb.dragId = null;
        tile.classList.remove('dragging');
        $$('#soundBoard .drop-before, #soundBoard .drop-after, #soundBoard .drop-into').forEach((t) => t.classList.remove('drop-before', 'drop-after', 'drop-into'));
      });
      tile.addEventListener('dragover', (event) => {
        if (!sb.dragId || sb.dragId === id) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = 'move';
        const r = tile.getBoundingClientRect();
        const after = event.clientX > r.left + r.width / 2;
        tile.classList.toggle('drop-after', after);
        tile.classList.toggle('drop-before', !after);
      });
      tile.addEventListener('dragleave', () => tile.classList.remove('drop-before', 'drop-after'));
      tile.addEventListener('drop', (event) => {
        if (!sb.dragId) return;
        event.preventDefault();
        event.stopPropagation();
        const after = tile.classList.contains('drop-after');
        tile.classList.remove('drop-before', 'drop-after');
        reorderSound(sb.dragId, id, after);
      });
    });
  }

  /** Puts a dragged sound next to another one (on that sound's page) and sends the page's new order. */
  function reorderSound(dragId, targetId, after) {
    const board = boardCfg();
    if (!board || dragId === targetId) return;
    const dragged = board.sounds.find((s) => s.id === dragId);
    const target = board.sounds.find((s) => s.id === targetId);
    if (!dragged || !target) return;
    const page = pageOf(target);
    dragged.category = page;
    const list = board.sounds.filter((s) => s !== dragged);
    list.splice(list.indexOf(target) + (after ? 1 : 0), 0, dragged);
    board.sounds = list;
    send('reorderSounds', { category: page, ids: list.filter((s) => pageOf(s) === page).map((s) => s.id) });
    renderSoundTiles();
  }

  function updatePlayingTiles() {
    $$('#soundGrid .sound-tile').forEach((tile) => {
      const playing = sb.playing.has(tile.dataset.id);
      if (tile.classList.contains('playing') === playing) return;
      tile.classList.toggle('playing', playing);
      tile.querySelector('.sound-play').title = playing ? 'Stop' : 'Play';
      tile.querySelector('.sound-state').innerHTML = icon(playing ? 'square' : 'play');
    });
    if (sb.editingId) {
      const playing = sb.playing.has(sb.editingId);
      $('#sbEditPreview').innerHTML = icon(playing ? 'square' : 'play') + (playing ? 'Stop' : 'Preview');
    }
  }

  function setPlaying(ids) {
    sb.playing = new Set(ids || []);
    updatePlayingTiles();
  }

  /* ----- Sound editor ----- */

  function editingSound() {
    return sb.editingId ? sounds().find((s) => s.id === sb.editingId) || null : null;
  }

  function openSoundEditor(id) {
    if (!sounds().some((s) => s.id === id)) return;
    sb.editingId = id;
    $('#soundEditor').classList.remove('hidden');
    renderSoundEditor(true);
  }

  function closeSoundEditor() {
    if (!sb.editingId) return;
    commitEditorName();
    sb.editingId = null;
    $('#soundEditor').classList.add('hidden');
    renderSoundTiles();
  }

  function sendSoundUpdate(patch) {
    const sound = editingSound();
    if (!sound) return;
    Object.assign(sound, patch);
    send('updateSound', Object.assign({ id: sound.id }, patch));
  }

  function commitEditorName() {
    const sound = editingSound();
    const value = $('#sbEditName').value.trim();
    if (sound && value && value !== sound.name) {
      sendSoundUpdate({ name: value.slice(0, 40) });
      $('#sbEditTitle').textContent = sound.name;
    }
  }

  function renderSoundEditor(full) {
    const sound = editingSound();
    if (!sound) {
      if (sb.editingId) {
        sb.editingId = null;
        $('#soundEditor').classList.add('hidden');
      }
      return;
    }
    const color = soundColor(sound);
    const badge = $('#sbEditBadge');
    badge.style.setProperty('--tile', color || 'var(--accent)');
    badge.innerHTML = icon(soundIconName(sound));
    $('#sbEditTitle').textContent = sound.name;
    $('#sbEditSub').textContent = [sound.file ? sound.file.split('.').pop().toUpperCase() + ' file' : '', sound.durationMs > 0 ? formatMs(sound.durationMs) : '']
      .filter(Boolean).join(' · ');

    const name = $('#sbEditName');
    if (full || document.activeElement !== name) name.value = sound.name;

    const pageSelect = $('#sbEditPage');
    pageSelect.innerHTML = soundPages().map((p) => `<option value="${escapeHtml(p.id)}">${escapeHtml(p.name)}</option>`).join('');
    pageSelect.value = pageOf(sound);

    $('#sbEditIcons').innerHTML = SOUND_ICONS.map((n) =>
      `<button class="sb-icon-pick ${soundIconName(sound) === n ? 'selected' : ''}" data-icon-name="${n}" type="button" title="${n.replace(/-/g, ' ')}">${icon(n)}</button>`).join('');
    $('#sbEditColors').innerHTML = SOUND_COLORS.map((c) =>
      `<button class="sb-color ${color === c ? 'selected' : ''} ${c ? '' : 'theme'}" data-color="${c}" type="button" title="${c ? c : 'Theme colour'}"${c ? ` style="--swatch:${c}"` : ''}>${color === c ? icon('check') : ''}</button>`).join('');

    const volume = $('#sbEditVolume');
    if (document.activeElement !== volume) volume.value = sound.volume;
    $('#sbEditVolumeLabel').textContent = volume.value + '%';
    setRangeFill(volume);

    $('#sbEditLoop').checked = Boolean(sound.loop);
    const keys = soundKeys(sound.id);
    $('#sbEditKeys').textContent = keys.length ? keys.join(', ') : 'Not on a key yet';
    $('#sbEditKeys').classList.toggle('bound', keys.length > 0);
    $('#sbEditBind').innerHTML = icon('keyboard') + (keys.length ? 'Add another key' : 'Bind to key');
    renderTrim(sound);
    updatePlayingTiles();
  }

  function renderTrim(sound) {
    const duration = sound.durationMs || 0;
    const start = $('#sbTrimStart');
    const end = $('#sbTrimEnd');
    const ok = duration > 0;
    $('#sbTrim').classList.toggle('disabled', !ok);
    start.disabled = !ok;
    end.disabled = !ok;
    if (!ok) {
      $('#sbTrimInfo').textContent = 'Measuring the length…';
      $('#sbTrimStartLabel').textContent = '';
      $('#sbTrimEndLabel').textContent = '';
      $('#sbTrimFill').style.cssText = 'left:0;right:0';
      return;
    }
    start.max = String(duration);
    end.max = String(duration);
    if (document.activeElement !== start) start.value = String(sound.trimStartMs || 0);
    if (document.activeElement !== end) end.value = String(sound.trimEndMs > 0 ? sound.trimEndMs : duration);
    paintTrim(duration);
  }

  function paintTrim(duration) {
    const s = Number($('#sbTrimStart').value);
    const e = Number($('#sbTrimEnd').value);
    $('#sbTrimFill').style.cssText = `left:${(s / duration) * 100}%;right:${100 - (e / duration) * 100}%`;
    $('#sbTrimStartLabel').textContent = 'Start ' + formatMs(s);
    $('#sbTrimEndLabel').textContent = 'End ' + formatMs(e);
    const trimmed = s > 0 || e < duration;
    $('#sbTrimInfo').textContent = trimmed ? `Plays ${formatMs(Math.max(0, e - s))} of ${formatMs(duration)}` : 'Drag the handles to cut silence or keep just one part';
  }

  function onTrimInput(which) {
    const sound = editingSound();
    if (!sound || !sound.durationMs) return;
    const start = $('#sbTrimStart');
    const end = $('#sbTrimEnd');
    const gap = Math.min(100, sound.durationMs / 10);
    if (which === 'start' && Number(start.value) > Number(end.value) - gap) start.value = String(Math.max(0, Number(end.value) - gap));
    if (which === 'end' && Number(end.value) < Number(start.value) + gap) end.value = String(Math.min(sound.durationMs, Number(start.value) + gap));
    paintTrim(sound.durationMs);
  }

  function commitTrim() {
    const sound = editingSound();
    if (!sound || !sound.durationMs) return;
    const s = Math.round(Number($('#sbTrimStart').value));
    let e = Math.round(Number($('#sbTrimEnd').value));
    if (e >= sound.durationMs - 5) e = 0; // 0 = to the end
    sendSoundUpdate({ trimStartMs: s, trimEndMs: e });
  }

  /* ----- Adding files: dialog and drops from File Explorer ----- */

  function isAudioFile(file) {
    return SOUND_EXTS.includes(String(file.name || '').split('.').pop().toLowerCase());
  }

  function dropFiles(fileList) {
    const files = Array.from(fileList || []);
    const audio = files.filter(isAudioFile);
    const skipped = files.filter((f) => !isAudioFile(f));
    if (skipped.length) toast(skipped.length === 1 ? `${skipped[0].name} is not an audio file.` : `${skipped.length} files are not audio files and were skipped.`, 'error');
    if (!audio.length) return;
    const category = currentPage();
    if (bridge && typeof bridge.postMessageWithAdditionalObjects === 'function') {
      // The host receives the real file paths: no size limit, nothing copied through the page.
      bridge.postMessageWithAdditionalObjects({ type: 'dropSounds', payload: { category } }, audio);
      return;
    }
    // Older WebView2 runtimes: send each file's bytes (capped).
    audio.forEach((file) => {
      if (file.size > MAX_DROP_BYTES) {
        toast(`${file.name} is larger than 25 MB. Use Add sounds for big files.`, 'error');
        return;
      }
      const reader = new FileReader();
      reader.onload = () => send('importSoundData', { name: file.name, category, data: String(reader.result || '') });
      reader.onerror = () => toast(`${file.name} could not be read.`, 'error');
      reader.readAsDataURL(file);
    });
  }

  function hasFiles(event) {
    const types = event.dataTransfer && event.dataTransfer.types;
    return Boolean(types && Array.from(types).includes('Files'));
  }

  function wireSoundboard() {
    const boardEl = $('#soundBoard');
    const drop = $('#soundDrop');
    let depth = 0;
    const hideDrop = () => { depth = 0; drop.classList.add('hidden'); boardEl.classList.remove('sb-dropping'); };

    boardEl.addEventListener('dragenter', (event) => {
      if (!hasFiles(event)) return;
      event.preventDefault();
      depth++;
      drop.classList.remove('hidden');
      boardEl.classList.add('sb-dropping');
    });
    boardEl.addEventListener('dragover', (event) => {
      if (!hasFiles(event)) return;
      event.preventDefault();
      event.dataTransfer.dropEffect = 'copy';
    });
    boardEl.addEventListener('dragleave', (event) => {
      if (!hasFiles(event)) return;
      depth = Math.max(0, depth - 1);
      if (depth === 0) hideDrop();
    });
    boardEl.addEventListener('drop', (event) => {
      if (!hasFiles(event)) return;
      event.preventDefault();
      hideDrop();
      dropFiles(event.dataTransfer.files);
    });
    // A file dropped next to the soundboard must not make the dashboard navigate to it.
    window.addEventListener('dragover', (event) => {
      if (hasFiles(event) && !event.defaultPrevented) { event.preventDefault(); event.dataTransfer.dropEffect = 'none'; }
    });
    window.addEventListener('drop', (event) => {
      if (hasFiles(event)) { event.preventDefault(); hideDrop(); }
    });

    $('#addSoundsBtn').addEventListener('click', (event) => { event.currentTarget.blur(); send('addSounds', { category: currentPage() }); });
    $('#stopSoundsBtn').addEventListener('click', () => send('stopSounds', {}));
    $('#addSoundPageBtn').addEventListener('click', () => send('addSoundCategory', { name: '' }));
    $('#soundSearch').addEventListener('input', (event) => {
      sb.search = event.target.value;
      renderSoundTiles();
    });
    $('#soundSearch').addEventListener('keydown', (event) => {
      if (event.key === 'Escape' && event.target.value) {
        event.stopPropagation();
        event.target.value = '';
        sb.search = '';
        renderSoundTiles();
      }
    });

    // Editor
    $('#sbEditClose').addEventListener('click', closeSoundEditor);
    $('#sbEditDone').addEventListener('click', closeSoundEditor);
    $('#soundEditor').addEventListener('mousedown', (event) => { if (event.target === $('#soundEditor')) closeSoundEditor(); });
    $('#soundEditor').addEventListener('keydown', (event) => {
      if (event.key === 'Escape') { event.stopPropagation(); closeSoundEditor(); }
    });
    $('#sbEditName').addEventListener('keydown', (event) => { if (event.key === 'Enter') event.target.blur(); });
    $('#sbEditName').addEventListener('blur', commitEditorName);
    $('#sbEditPage').addEventListener('change', (event) => {
      const sound = editingSound();
      if (!sound) return;
      moveSoundToPage(sound.id, event.target.value);
      renderSoundEditor(false);
    });
    $('#sbEditIcons').addEventListener('click', (event) => {
      const button = event.target.closest('.sb-icon-pick');
      if (!button) return;
      sendSoundUpdate({ icon: button.dataset.iconName === 'audio-lines' ? '' : button.dataset.iconName });
      renderSoundEditor(false);
    });
    $('#sbEditColors').addEventListener('click', (event) => {
      const button = event.target.closest('.sb-color');
      if (!button) return;
      sendSoundUpdate({ color: button.dataset.color });
      renderSoundEditor(false);
    });
    $('#sbEditVolume').addEventListener('input', (event) => {
      $('#sbEditVolumeLabel').textContent = event.target.value + '%';
      setRangeFill(event.target);
    });
    $('#sbEditVolume').addEventListener('change', (event) => { sendSoundUpdate({ volume: Number(event.target.value) }); event.target.blur(); });
    $('#sbTrimStart').addEventListener('input', () => onTrimInput('start'));
    $('#sbTrimEnd').addEventListener('input', () => onTrimInput('end'));
    $('#sbTrimStart').addEventListener('change', (event) => { commitTrim(); event.target.blur(); });
    $('#sbTrimEnd').addEventListener('change', (event) => { commitTrim(); event.target.blur(); });
    $('#sbEditLoop').addEventListener('change', (event) => sendSoundUpdate({ loop: event.target.checked }));
    $('#sbEditPreview').addEventListener('click', () => {
      const sound = editingSound();
      if (sound) send(sb.playing.has(sound.id) ? 'stopSound' : 'playSound', { id: sound.id });
    });
    $('#sbEditBind').addEventListener('click', () => {
      const sound = editingSound();
      if (!sound) return;
      closeSoundEditor();
      bindSoundToKey(sound);
    });
    $('#sbEditDelete').addEventListener('click', () => {
      const sound = editingSound();
      if (!sound || !confirm(`Remove "${sound.name}" from the soundboard?`)) return;
      send('removeSound', { id: sound.id });
      sb.editingId = null;
      $('#soundEditor').classList.add('hidden');
    });

    // Host messages for the soundboard (listeners run after the built-in handling).
    const on = (type, fn) => { (listeners[type] = listeners[type] || []).push(fn); };
    on('soundsPlaying', (p) => setPlaying(p.ids));
    on('audio', (p) => {
      if (Array.isArray(p.playing)) setPlaying(p.playing);
      if (sb.editingId) renderSoundEditor(false);
    });
    on('state', () => { if (sb.editingId) renderSoundEditor(false); });
    on('soundCategoryAdded', (p) => {
      sb.page = p.id;
      sb.search = '';
      $('#soundSearch').value = '';
      renderSoundTiles();
      startRenamePage(p.id);
    });
    on('soundsAdded', (p) => {
      const ids = p.ids || [];
      ids.forEach((id) => sb.flash.add(id));
      const first = sounds().find((s) => ids.includes(s.id));
      if (first && !sb.search) sb.page = pageOf(first);
      renderSoundTiles();
    });
  }

  function bindSoundToKey(sound) {
    const device = (selectedDevice() && selectedDevice().role === 'macro' ? selectedDevice() : null)
      || state.devices.find((d) => d.role === 'macro');
    if (!device) {
      toast('Detect a keyboard and set it as a Macro device first (Dashboard → Detect device).', 'error');
      return;
    }
    openBindingModal(device, null, { type: 'sound', target: sound.id, label: sound.name, name: sound.name });
  }

  /** Collects the Audio form into the settings object the host stores. */
  function readAudioForm() {
    const cfg = state.audio.config;
    return {
      dualOutputEnabled: $('#dualToggle').checked,
      secondaryOutputId: $('#dualSecondary').value,
      headset1: { outputId: $('#hs1Output').value, inputId: $('#hs1Input').value },
      headset2: { outputId: $('#hs2Output').value, inputId: $('#hs2Input').value },
      route2To1: { enabled: $('#route21Toggle').checked, volume: Number($('#route21Volume').value) },
      route1To2: { enabled: $('#route12Toggle').checked, volume: Number($('#route12Volume').value) },
      soundboard: {
        enabled: $('#boardToggle').checked,
        micId: $('#boardMic').value,
        cableId: $('#boardCable').value,
        micVolume: Number($('#boardMicVolume').value),
        volume: Number($('#boardVolume').value),
        monitorEnabled: $('#boardMonitorToggle').checked,
        monitorId: $('#boardMonitor').value,
        sounds: cfg ? cfg.soundboard.sounds : []
      }
    };
  }

  function saveAudio() {
    if (!state.audio.config) return;
    const form = readAudioForm();
    if (form.dualOutputEnabled && !form.secondaryOutputId) {
      toast('Choose the second output device first.', 'error');
      $('#dualToggle').checked = false;
      form.dualOutputEnabled = false;
    }
    if (form.soundboard.enabled && !form.soundboard.cableId) {
      toast('Choose the virtual cable to send sounds to first.', 'error');
      $('#boardToggle').checked = false;
      form.soundboard.enabled = false;
    }
    state.audio.config = Object.assign({}, state.audio.config, form);
    send('saveAudio', form);
  }

  const throttles = {};
  function throttle(key, fn, wait = 120) {
    if (throttles[key]) {
      throttles[key].pending = fn;
      return;
    }
    fn();
    throttles[key] = { pending: null };
    setTimeout(() => {
      const pending = throttles[key].pending;
      delete throttles[key];
      if (pending) pending();
    }, wait);
  }

  /* ---------- state from host ---------- */

  function applyState(payload) {
    state.devices = payload.devices || [];
    state.bindings = payload.bindings || [];
    state.paused = Boolean(payload.paused);
    state.driverReady = Boolean(payload.driverReady);
    state.driverMessage = payload.driverMessage || null;
    state.configPath = payload.configPath || '';
    state.stateLoaded = true;
    $('#configPath').textContent = state.configPath ? 'Config: ' + state.configPath : '';

    if (!state.devices.some((d) => d.hardwareId === state.selectedDeviceId)) {
      const macro = state.devices.find((d) => d.role === 'macro');
      state.selectedDeviceId = macro ? macro.hardwareId : (state.devices[0] ? state.devices[0].hardwareId : null);
    }

    render();
    if (modal.open) renderKeyboard();
  }

  function applyAudio(payload) {
    state.audio = Object.assign({ outputs: [], inputs: [], running: {}, errors: {} }, payload);
    renderAudio();
  }

  function handleMessage(event) {
    const data = event.data;
    if (!data || !data.type) return;
    const payload = data.payload || {};

    switch (data.type) {
      case 'state': applyState(payload); break;
      case 'audio': applyAudio(payload); break;
      case 'deviceDetected': onDeviceDetected(payload); break;
      case 'keyCaptured': onKeyCaptured(payload); break;
      case 'appResolved': onAppResolved(payload); break;
      case 'filePicked': onFilePicked(payload); break;
      case 'iconResolved': onIconResolved(payload); break;
      case 'faviconReady': onFaviconReady(payload); break;
      case 'iconPicked': onIconPicked(payload); break;
      case 'toast': toast(payload.message || '', payload.kind || 'info'); break;
      case 'modules': loadModules(payload); break;
      case 'navigate': if (payload.view) setCurrentView(payload.view); break;
      // The saved app setting wins over the local copy (e.g. after a reinstall or a fresh profile).
      case 'app.settings':
        state.appSettings = payload;
        if (payload.theme) applyTheme(payload.theme);
        syncDisabledModules(payload.disabledModules);
        break;
      default: break;
    }
    bufferForLazyModule(data.type, payload);

    (listeners[data.type] || []).forEach((handler) => safe(() => handler(payload)));
  }

  /* ============================================================
     Module API (window.MK) - used by wwwroot/modules/*.js
     ============================================================ */

  /* ---------- module loading: eager, lazy (on first open) and turned off ---------- */

  /**
   * Built-in manifest for the bundled modules. A module can ship its own
   * wwwroot/modules/<id>.manifest.json with the same fields, which wins over this table:
   *   eager        true: load at start (once the page has painted). Needed for sidebar widgets,
   *                sections added to always-present views, or code that must run before the tab opens.
   *   view         { id, title, subtitle, icon, order, group }: the sidebar entry shown before the
   *                script loads. Without view (and views) the module always loads at start.
   *   views        other view ids whose first opening loads the module (e.g. ["audio"]).
   *   title, description, icon: shown in Settings > Performance.
   * Modules not listed here load at start, as before.
   */
  const MODULE_MANIFEST = {
    app: { eager: true, title: 'App & settings', icon: 'settings', description: 'Settings, theme, start with Windows and the setup wizard.' },
    audioplus: { views: ['audio'], title: 'Audio extras', icon: 'sliders', description: 'Volume mixer, app recorder, push-to-talk, voice effects, mic booster and Duo cam on the Audio tab.' },
    devices: { eager: true, view: { id: 'devices', title: 'Devices', subtitle: 'Bluetooth, mouse, controllers, webcam, printers and USB drives', icon: 'bluetooth', order: 60 }, description: 'Bluetooth, battery levels, pointer speed, webcam, printers and USB drives. Shows a battery widget in the sidebar.' },
    discord: { view: { id: 'discord', title: 'Chat & calls', subtitle: 'Discord mute, deafen, push-to-talk and voice channels', icon: 'brand-discord', order: 45 }, description: 'Discord mute, deafen, push-to-talk and voice channel keys.' },
    games: { view: { id: 'games', title: 'Games', subtitle: 'Your game library and Game mode', icon: 'gamepad-2', order: 40 }, description: 'Game library, launching games and Game mode.' },
    launcher: { view: { id: 'launcher', title: 'Launcher', subtitle: 'Your home screen: favourites, groups and quick search', icon: 'rocket', order: 10 }, description: 'Favourites, app groups and the quick search popup.' },
    media: { eager: true, view: { id: 'media', title: 'Media', subtitle: 'Now playing, lyrics, history and Spotify', icon: 'disc', order: 35 }, description: 'Now playing, lyrics, history and Spotify. Shows a now-playing widget in the sidebar.' },
    network: { view: { id: 'network', title: 'Network', subtitle: 'Connection, speed test, ping monitor, devices on your network and Wi-Fi sharing', icon: 'wifi', order: 70 }, description: 'Speed test, ping monitor, devices on your network and Wi-Fi QR codes.' },
    remote: { view: { id: 'remote', title: 'Phone remote', subtitle: 'Your phone as a touchscreen button deck', icon: 'smartphone', order: 80 }, description: 'Use your phone as a touchscreen button deck and remote control.' },
    rgb: { view: { id: 'rgb', title: 'RGB lighting', subtitle: 'Keyboard, mouse, memory and fan lighting through OpenRGB', icon: 'brand-openrgb', order: 55 }, description: 'Lighting profiles through OpenRGB.' },
    security: { view: { id: 'security', title: 'Security', subtitle: 'Antivirus, firewall, camera and microphone use, and sign-in protection', icon: 'shield', order: 65 }, description: 'Antivirus, firewall, camera and microphone use, sign-in protection.' },
    system: { eager: true, view: { id: 'system', title: 'System', subtitle: 'Performance, controls, apps, services and alerts', icon: 'gauge', order: 50 }, description: 'Performance, PC controls, apps, services and alerts. Shows a stats widget in the sidebar.' },
    files: { view: { id: 'files', title: 'Files & downloads', subtitle: 'See what fills your drives, remove duplicate files and manage downloads', icon: 'hard-drive', order: 75 }, description: 'Disk usage, duplicate files and downloads.' },
    privacy: { view: { id: 'privacy', title: 'Ad block & Privacy', subtitle: 'Windows privacy settings, filtering DNS and blocking apps from the internet', icon: 'shield-ban', order: 66 }, description: 'Windows privacy settings, filtering DNS and app firewall rules.' },
    streaming: { view: { id: 'streaming', title: 'Streaming', subtitle: 'OBS control, overlays for browser sources and Twitch chat', icon: 'radio', order: 38 }, description: 'OBS control, browser-source overlays and Twitch chat.' },
    rustyfiles: { view: { id: 'rustyfiles', title: 'RustyFiles', subtitle: 'Fast file manager: install, open folders, add-ons', icon: 'folder', order: 10, group: 'apps' }, description: 'RustyFiles file manager (bundled app).' },
    phonebox: { view: { id: 'phonebox', title: 'PhoneBox', subtitle: 'Turn an old Android phone into a desk panel and touch deck', icon: 'monitor-smartphone', order: 20, group: 'apps' }, description: 'PhoneBox desk panel for an old Android phone (bundled app).' },
    pihole: { view: { id: 'pihole', title: 'Pi-hole', subtitle: 'Ad and tracker blocking for this PC, or the dashboard of your own Pi-hole', icon: 'shield-ban', order: 30, group: 'apps' }, description: 'Pi-hole style ad blocking, or your own Pi-hole (bundled app).' },
    argus: { view: { id: 'argus', title: 'Argus', subtitle: 'AI red-team scans for your own MCP servers and agents', icon: 'radar', order: 40, group: 'apps' }, description: 'Argus red-team scans for your own MCP servers and agents (bundled app).' }
  };

  /** id -> { id, scripts, styles, manifest, loaded, loading, disabled, running, eager } */
  const moduleRegistry = {};
  /** view id -> module ids that load when that view first opens (manifest "views"). */
  const viewTriggers = {};
  /** Host messages for modules whose script has not loaded yet: type -> last payload. */
  const pendingMessages = {};
  const perf = { lazy: true, version: '' };
  let modulesLoaded = false;

  const ACTION_CACHE_KEY = 'mk.actionCache.v1';
  let actionCache = { version: '', modules: {} };
  try { actionCache = Object.assign(actionCache, JSON.parse(localStorage.getItem(ACTION_CACHE_KEY) || '{}')); } catch (err) { /* start fresh */ }
  let actionCacheTimer = null;

  function moduleOfType(type) {
    const i = String(type || '').indexOf('.');
    return i > 0 ? type.slice(0, i) : '';
  }

  /** Remember each module's actions, so they are listed (palette, shortcut editor) before its script loads. */
  function saveActionCache(moduleId) {
    if (!moduleId || !moduleRegistry[moduleId] || !moduleRegistry[moduleId].loaded) return;
    actionCache.modules[moduleId] = moduleActions.filter((a) => moduleOfType(a.type) === moduleId && !a.cached)
      .map((a) => { const copy = Object.assign({}, a); delete copy.cached; return copy; });
    clearTimeout(actionCacheTimer);
    actionCacheTimer = setTimeout(() => {
      try { localStorage.setItem(ACTION_CACHE_KEY, JSON.stringify(actionCache)); } catch (err) { /* full or blocked */ }
    }, 400);
  }

  function bufferForLazyModule(type, payload) {
    const id = moduleOfType(type);
    const entry = id && moduleRegistry[id];
    if (entry && !entry.loaded) pendingMessages[type] = payload;
  }

  function loadStyle(name) {
    if (document.querySelector(`link[data-module-style="${CSS.escape(name)}"]`)) return;
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = `modules/${name}.css`;
    link.dataset.moduleStyle = name;
    document.head.appendChild(link);
  }

  function loadScript(name) {
    return new Promise((resolve) => {
      const script = document.createElement('script');
      script.src = `modules/${name}.js`;
      script.async = false;
      script.onload = () => resolve(true);
      script.onerror = () => { console.error('Module script failed to load: ' + name); resolve(false); };
      document.body.appendChild(script);
    });
  }

  /** Loads a module's styles and scripts once. Resolves (true) when its scripts have run. */
  function loadModule(id) {
    const entry = moduleRegistry[id];
    if (!entry || entry.disabled) return Promise.resolve(false);
    if (entry.loading) return entry.loading;
    // The cached stand-ins go; the module registers its real actions.
    for (let i = moduleActions.length - 1; i >= 0; i--) {
      if (moduleActions[i].cached && moduleOfType(moduleActions[i].type) === id) moduleActions.splice(i, 1);
    }
    const listenerCounts = {};
    Object.keys(pendingMessages).forEach((type) => { listenerCounts[type] = (listeners[type] || []).length; });
    entry.styles.forEach(loadStyle);
    const t0 = performance.now();
    entry.loading = Promise.all(entry.scripts.map(loadScript)).then(() => {
      entry.loaded = true;
      entry.loadMs = Math.round(performance.now() - t0);
      // Replay host messages that came before the script, to the listeners it just added.
      Object.keys(pendingMessages).forEach((type) => {
        if (moduleOfType(type) !== id) return;
        const payload = pendingMessages[type];
        delete pendingMessages[type];
        (listeners[type] || []).slice(listenerCounts[type] || 0).forEach((handler) => safe(() => handler(payload)));
      });
      saveActionCache(id);
      window.dispatchEvent(new CustomEvent('mk-module-loaded', { detail: { id } }));
      return true;
    });
    return entry.loading;
  }

  function idle(fn, timeout = 600) {
    if (window.requestIdleCallback) window.requestIdleCallback(fn, { timeout });
    else setTimeout(fn, 1);
  }

  function loadModules(payload) {
    state.elevated = Boolean(payload.elevated);
    (payload.errors || []).forEach((error) => toast('Module failed to start: ' + error, 'error'));
    if (modulesLoaded) return;
    modulesLoaded = true;

    perf.lazy = payload.lazy !== false;
    perf.version = String(payload.version || '');
    if (actionCache.version !== perf.version) actionCache = { version: perf.version, modules: {} };
    const manifests = payload.manifests || {};
    const disabled = new Set(payload.disabled || []);
    const running = new Set(payload.running || []);

    (payload.scripts || []).forEach((name) => {
      const id = name.split('.')[0];
      const entry = moduleRegistry[id] || (moduleRegistry[id] = { id, scripts: [], styles: [], loaded: false, loading: null });
      entry.scripts.push(name);
    });
    (payload.styles || []).forEach((name) => {
      const entry = moduleRegistry[name.split('.')[0]];
      if (entry) entry.styles.push(name); else loadStyle(name); // A style sheet without a script loads at start.
    });

    const eager = [];
    const warmup = [];
    Object.values(moduleRegistry).forEach((entry) => {
      entry.manifest = Object.assign({}, MODULE_MANIFEST[entry.id] || {}, manifests[entry.id] || {});
      const m = entry.manifest;
      entry.disabled = disabled.has(entry.id);
      entry.running = running.has(entry.id);
      const hasPlaceholder = Boolean(m.view && m.view.id) || (Array.isArray(m.views) && m.views.length > 0);
      entry.eager = !perf.lazy || m.eager === true || !hasPlaceholder;
      if (m.view && m.view.id) addPlaceholderView(m.view, entry.id, entry.disabled);
      (m.views || []).forEach((viewId) => { (viewTriggers[viewId] = viewTriggers[viewId] || []).push(entry.id); });
      if (entry.disabled) return;
      if (entry.eager) { eager.push(entry.id); return; }
      const cached = actionCache.modules[entry.id];
      if (cached) {
        cached.forEach((a) => {
          if (!moduleActions.some((x) => x.type === a.type && x.target === a.target)) moduleActions.push(Object.assign({}, a, { cached: true }));
        });
      } else {
        // Never loaded with this version: load it once in the background, so its actions and settings can be listed and searched.
        warmup.push(entry.id);
      }
    });
    renderBindings();

    // Styles of eager modules right away (no unstyled widgets); scripts once the page has painted.
    eager.forEach((id) => moduleRegistry[id].styles.forEach(loadStyle));
    requestAnimationFrame(() => {
      send('app.perfMark', { name: 'firstPaint', ms: performance.now() });
      Promise.all(eager.map(loadModule)).then(() => {
        send('app.perfMark', { name: 'eagerLoaded', ms: performance.now() });
        const current = views[state.currentView];
        if (current && current.lazyModule) loadModule(current.lazyModule);
        (viewTriggers[state.currentView] || []).forEach((id) => loadModule(id));
        const next = () => {
          const id = warmup.shift();
          if (!id) {
            send('app.perfMark', { name: 'allLoaded', ms: performance.now() });
            window.dispatchEvent(new CustomEvent('mk-modules-ready'));
            return;
          }
          idle(() => loadModule(id).then(next), 2000);
        };
        next();
      });
    });
  }

  /** A sidebar entry and an empty view for a module whose script loads later (or that is turned off). */
  function addPlaceholderView(meta, moduleId, disabled) {
    if (views[meta.id]) return;
    const container = document.createElement('div');
    container.id = 'view-' + meta.id;
    container.className = 'module-view hidden';
    container.dataset.module = moduleId;
    container.innerHTML = `<div class="mk-lazy-loading" aria-busy="true" aria-label="Loading">
        <div class="skeleton line" style="width:34%;height:18px"></div>
        <div class="mk-lazy-grid"><div class="skeleton mk-lazy-block"></div><div class="skeleton mk-lazy-block"></div><div class="skeleton mk-lazy-block"></div></div>
        <div class="skeleton mk-lazy-block tall"></div>
      </div>`;
    $('#moduleViews').appendChild(container);
    views[meta.id] = { title: meta.title || meta.id, subtitle: meta.subtitle || '', el: container, lazyModule: moduleId, placeholder: true, icon: meta.icon, group: meta.group };
    const button = addNavItem(meta.id, meta.navLabel || meta.title || meta.id, meta.icon, meta.order ?? 50, null, meta.group);
    button.dataset.module = moduleId;
    if (disabled) setViewOff(meta.id, true);
  }

  function viewElement(id) {
    const info = views[id];
    return info ? (typeof info.el === 'string' ? $(info.el) : info.el) : null;
  }

  /** Shows or removes the "turned off" state of a module's view. */
  function setViewOff(viewId, off) {
    const info = views[viewId];
    const container = viewElement(viewId);
    if (!container) return;
    container.classList.toggle('mk-module-off', off);
    const nav = document.querySelector(`.nav-item[data-view="${CSS.escape(viewId)}"]`);
    if (nav) nav.classList.toggle('is-off', off);
    let panel = container.querySelector(':scope > .mk-off-state');
    if (!off) { if (panel) panel.remove(); return; }
    if (panel) return;
    const moduleId = container.dataset.module || viewId;
    const entry = moduleRegistry[moduleId];
    const description = (entry && entry.manifest && entry.manifest.description) || info.subtitle || '';
    panel = document.createElement('div');
    panel.className = 'mk-off-state empty-state';
    panel.innerHTML = `<div class="empty-art">${icon('power')}</div>
      <h4>${escapeHtml(info.title)} is turned off</h4>
      <p>${escapeHtml(description)} While it is off it doesn't run at all, so it uses no memory or CPU, and its macro-key actions do nothing.</p>
      <div class="mk-off-actions">
        <button class="btn btn-primary" type="button" data-turn-on>${icon('power')}Turn on</button>
        <button class="btn" type="button" data-open-performance>${icon('gauge')}Performance settings</button>
      </div>`;
    panel.querySelector('[data-turn-on]').addEventListener('click', (event) => {
      event.currentTarget.disabled = true;
      send('app.setModuleEnabled', { id: moduleId, enabled: true });
    });
    panel.querySelector('[data-open-performance]').addEventListener('click', () => openView('settings').then(() => {
      const card = document.getElementById('appPerfCard');
      if (card) card.scrollIntoView({ block: 'start', behavior: 'smooth' });
    }));
    container.prepend(panel);
  }

  /** Applies the host's list of turned-off modules (at start, and after changes in Settings). */
  function syncDisabledModules(list) {
    if (!Array.isArray(list) || !modulesLoaded) return;
    const off = new Set(list);
    Object.values(moduleRegistry).forEach((entry) => {
      const was = entry.disabled;
      entry.disabled = off.has(entry.id);
      entry.running = !entry.disabled;
      Object.keys(views).forEach((v) => {
        const el = viewElement(v);
        if (el && el.dataset.module === entry.id) setViewOff(v, entry.disabled);
      });
      if (was && !entry.disabled) {
        // Turned on: load its script now if it is eager or its tab is open.
        const current = views[state.currentView];
        if (entry.eager || (current && current.lazyModule === entry.id) || (viewTriggers[state.currentView] || []).includes(entry.id)) loadModule(entry.id);
      }
    });
  }

  /** Opens a view and loads its module first if needed. Resolves with the view's element. */
  function openView(id) {
    setCurrentView(id);
    const info = views[state.currentView];
    const wait = [];
    if (info && info.lazyModule) wait.push(loadModule(info.lazyModule));
    (viewTriggers[state.currentView] || []).forEach((m) => wait.push(loadModule(m)));
    return Promise.all(wait).then(() => viewElement(state.currentView));
  }

  /* ---------- search entries registered by modules (command palette) ---------- */

  const searchEntries = new Map();

  /* ---------- sidebar navigation groups ---------- */

  /** Labelled sidebar sections. A view with { group: 'apps' } goes under "Apps", below the main tabs. */
  const navGroupLabels = { apps: 'Apps', tools: 'Tools', system: 'System' };
  /** Section order: known groups first, then others in the order they were first used. */
  const navGroupOrder = ['apps', 'tools', 'system'];

  function navGroupList(group) {
    if (!group || group === 'main') return $('#navMain');
    if (group === 'bottom') return $('#navBottom');
    const key = String(group).toLowerCase().replace(/[^a-z0-9-]/g, '') || 'apps';
    let section = document.querySelector(`#nav .nav-group[data-group="${key}"]`);
    if (!section) {
      section = document.createElement('div');
      section.className = 'nav-group';
      section.dataset.group = key;
      const label = navGroupLabels[key] || (key.charAt(0).toUpperCase() + key.slice(1));
      section.innerHTML = `<div class="nav-label" id="navLabel-${key}">${escapeHtml(label)}</div><div class="nav-list" role="group" aria-labelledby="navLabel-${key}"></div>`;
      const rank = (k) => { const i = navGroupOrder.indexOf(k); return i < 0 ? 100 : i; };
      const before = $$('#nav .nav-group').find((g) => rank(g.dataset.group) > rank(key));
      $('#nav').insertBefore(section, before || null);
    }
    return section.querySelector('.nav-list');
  }

  function addNavItem(id, label, iconName, order, badge, group) {
    const list = navGroupList(group);
    const button = document.createElement('button');
    button.className = 'nav-item';
    button.type = 'button';
    button.dataset.view = id;
    button.dataset.order = String(order);
    if (group && group !== 'main') button.dataset.group = String(group).toLowerCase();
    button.title = label;
    button.innerHTML = icon(iconName || 'box', '', { dual: true }) + `<span>${escapeHtml(label)}</span>` + (badge ? `<span class="nav-badge">${escapeHtml(badge)}</span>` : '');
    button.addEventListener('click', () => setCurrentView(id));
    const after = Array.from(list.children).find((item) => Number(item.dataset.order) > order);
    list.insertBefore(button, after || null);
    return button;
  }

  /* ---------- theme: light / dark / system ---------- */

  const THEME_KEY = 'mk.theme';
  const darkQuery = window.matchMedia ? window.matchMedia('(prefers-color-scheme: dark)') : null;
  const theme = { mode: document.documentElement.getAttribute('data-theme-mode') || 'light', resolved: document.documentElement.getAttribute('data-theme') || 'light' };

  function normalizeThemeMode(mode) {
    return mode === 'dark' || mode === 'system' ? mode : 'light';
  }

  /** Apply a theme mode. Returns true when the visible theme changed. */
  function applyTheme(mode) {
    mode = normalizeThemeMode(mode);
    const resolved = mode === 'dark' || (mode === 'system' && darkQuery && darkQuery.matches) ? 'dark' : 'light';
    const root = document.documentElement;
    const changed = resolved !== theme.resolved;
    theme.mode = mode;
    theme.resolved = resolved;
    try { localStorage.setItem(THEME_KEY, mode); } catch (err) { /* storage blocked */ }
    if (changed) {
      root.classList.add('theme-switching');
      root.setAttribute('data-theme', resolved);
      requestAnimationFrame(() => requestAnimationFrame(() => root.classList.remove('theme-switching')));
    }
    root.setAttribute('data-theme-mode', mode);
    $$('#themeToggle [data-theme-mode]').forEach((button) => {
      const on = button.dataset.themeMode === mode;
      button.classList.toggle('active', on);
      button.setAttribute('aria-checked', String(on));
    });
    if (changed || theme.announcedMode !== mode) {
      theme.announcedMode = mode;
      // Charts and anything else that reads colours in JS redraw on this event.
      window.dispatchEvent(new CustomEvent('mk-theme', { detail: { theme: resolved, mode } }));
    }
    return changed;
  }

  /** Change the theme and save it in the app settings (also used by Settings > Appearance). */
  function setTheme(mode) {
    applyTheme(mode);
    send('app.setTheme', { theme: theme.mode });
  }

  /** Read a design token, e.g. cssVar('--primary') -> "#2563eb". */
  function cssVar(name, el) {
    return getComputedStyle(el || document.documentElement).getPropertyValue(name).trim();
  }

  if (darkQuery) {
    const onSystemChange = () => { if (theme.mode === 'system') applyTheme('system'); };
    if (darkQuery.addEventListener) darkQuery.addEventListener('change', onSystemChange);
    else if (darkQuery.addListener) darkQuery.addListener(onSystemChange);
  }

  /* ---------- sidebar collapse (icons only, remembered) ---------- */

  function setSidebarCollapsed(collapsed) {
    document.documentElement.classList.toggle('sidebar-collapsed', collapsed);
    const button = $('#sidebarCollapseBtn');
    if (button) {
      const label = collapsed ? 'Expand sidebar' : 'Collapse sidebar';
      button.title = label;
      button.setAttribute('aria-label', label);
      button.setAttribute('aria-expanded', String(!collapsed));
    }
    try { localStorage.setItem('mk.sidebarCollapsed', collapsed ? '1' : '0'); } catch (err) { /* ignore */ }
  }

  window.MK = {
    /** Send a message to the host. Module messages are "<moduleId>.<name>". */
    send,
    /** Listen for a host message type (e.g. "system.stats"). Returns an unsubscribe function. */
    on(type, handler) {
      (listeners[type] = listeners[type] || []).push(handler);
      return () => { listeners[type] = (listeners[type] || []).filter((h) => h !== handler); };
    },
    icon,
    /**
     * Add icons: { name: '<svg inner markup, 24x24 viewBox, stroke-based>' } (Lucide style), or
     * { name: { regular: '<path/>', fill: '<path/>' } } for 256x256 Phosphor icons.
     * Bundled Phosphor names and aliases (see icons.js) take precedence over strings.
     */
    addIcons(map) { Object.assign(window.MK_ICONS, map); },
    /** True when an icon name renders as a bundled or module-added icon. */
    hasIcon: (name) => window.mkHasIcon(name),
    escapeHtml,
    toast,
    setRangeFill,
    /** Replace <i data-icon="name"> placeholders inside an element. */
    hydrate(el) { window.mkHydrateIcons(el); },
    /**
     * Add a sidebar view: { id, title, subtitle, icon, order, badge, group, mount(el), onShow(), onHide() }.
     * Order: dashboard 0, launcher 10, audio 30, media 35, games 40, system 50, devices 60,
     * network 70, remote 80, settings 99. mount() runs once with the view's container element.
     * group (optional): "apps" puts the tab in the labelled "Apps" section below the main tabs
     * (any other name makes its own labelled section); "bottom" pins it to the sidebar footer.
     */
    registerView(def) {
      const existing = views[def.id];
      let container = existing && existing.placeholder ? viewElement(def.id) : null;
      if (container) {
        container.innerHTML = '';
      } else {
        container = document.createElement('div');
        container.id = 'view-' + def.id;
        container.className = 'module-view hidden';
        $('#moduleViews').appendChild(container);
      }
      const moduleId = container.dataset.module || def.module || def.id;
      container.dataset.module = moduleId;
      views[def.id] = { title: def.title, subtitle: def.subtitle || '', el: container, onShow: def.onShow, onHide: def.onHide, icon: def.icon, group: def.group };
      const label = def.navLabel || def.title;
      let navButton = document.querySelector(`.nav-item[data-view="${CSS.escape(def.id)}"]`);
      if (navButton) {
        // The placeholder entry becomes the real one, with the module's own label and icon.
        navButton.title = label;
        navButton.innerHTML = icon(def.icon || 'box', '', { dual: true }) + `<span>${escapeHtml(label)}</span>` + (def.badge ? `<span class="nav-badge">${escapeHtml(def.badge)}</span>` : '');
      } else {
        navButton = addNavItem(def.id, label, def.icon, def.order ?? 50, def.badge, def.group);
      }
      navButton.dataset.module = moduleId;
      if (def.mount) safe(() => def.mount(container));
      window.mkHydrateIcons(container);
      const entry = moduleRegistry[moduleId];
      if (entry && entry.disabled) setViewOff(def.id, true);
      window.dispatchEvent(new CustomEvent('mk-view-mounted', { detail: { id: def.id, module: moduleId } }));
      if (state.currentView === def.id) {
        // The tab was opened before its script loaded: show it now.
        container.classList.remove('hidden');
        $('#pageTitle').textContent = def.title;
        $('#pageSubtitle').textContent = def.subtitle || '';
        if (def.onShow) safe(() => def.onShow());
        window.dispatchEvent(new CustomEvent('mk-view-shown', { detail: { id: def.id } }));
      }
      return container;
    },
    /** Append a section element to an existing view ("dashboard" or "audio"). */
    addSection(viewId, element) {
      const info = views[viewId];
      const host = info && (typeof info.el === 'string' ? $(info.el) : info.el);
      if (!host) return;
      const target = viewId === 'audio' ? ($('#audioContent') || host) : host;
      target.appendChild(element);
      window.mkHydrateIcons(element);
    },
    /** Add a small widget to the sidebar (above the driver status). */
    addSidebarWidget(element) {
      $('#sidebarWidgets').appendChild(element);
      window.mkHydrateIcons(element);
    },
    /**
     * Offer macro-key actions in the shortcut editor's "More" tab:
     * [{ type, target, label, icon, group, description }]. Re-registering the same type+target replaces it.
     * Use matchAnyTarget: true (with hidden: true) to describe actions whose targets are created elsewhere.
     */
    registerActions(list) {
      list.forEach((a) => {
        const i = moduleActions.findIndex((m) => m.type === a.type && m.target === a.target);
        if (i >= 0) moduleActions[i] = a; else moduleActions.push(a);
      });
      new Set(list.map((a) => moduleOfType(a.type))).forEach(saveActionCache);
      if (modal.open) renderModuleActions();
      renderBindings();
    },
    /** Every action modules registered: [{ type, target, label, icon, group, description, hidden }]. */
    listActions() {
      return moduleActions.map((a) => { const copy = Object.assign({}, a); delete copy.cached; return copy; });
    },
    /** Remove module actions of a type (optionally only some targets). */
    unregisterActions(type, targets) {
      for (let i = moduleActions.length - 1; i >= 0; i--) {
        if (moduleActions[i].type === type && (!targets || targets.includes(moduleActions[i].target))) moduleActions.splice(i, 1);
      }
      saveActionCache(moduleOfType(type));
      if (modal.open) renderModuleActions();
    },
    /** Open the shortcut editor on a macro keyboard with an action preset: { type, target, label, name }. */
    bindKey(preset) {
      const device = (selectedDevice() && selectedDevice().role === 'macro' ? selectedDevice() : null)
        || state.devices.find((d) => d.role === 'macro');
      if (!device) {
        toast('Detect a keyboard and set it as a Macro device first (Dashboard → Detect device).', 'error');
        return;
      }
      openBindingModal(device, null, preset);
    },
    /** Read-only app state: devices, bindings, audio, elevated. */
    get state() { return state; },
    /** Bindings (shortcuts) that use an action. */
    bindingsFor(type, target) {
      return state.bindings.filter((b) => b.action.type === type && (target === undefined || b.action.target === target));
    },
    /** Describe a binding's key, e.g. "F1 · Side Macro Keyboard". */
    describeBinding(b) {
      const device = state.devices.find((d) => d.hardwareId === b.hardwareId);
      return `${b.keyName}${device ? ' · ' + device.name : ''}`;
    },
    showView: (id) => setCurrentView(id),
    get currentView() { return state.currentView; },
    formatBytes(bytes, digits = 1) {
      const n = Number(bytes) || 0;
      const units = ['B', 'KB', 'MB', 'GB', 'TB'];
      let i = 0;
      let v = n;
      while (v >= 1024 && i < units.length - 1) { v /= 1024; i++; }
      return `${v.toFixed(i === 0 ? 0 : digits)} ${units[i]}`;
    },
    /** Image tag with icon fallback, like the shortcut logos. */
    img: imgHtml,
    /** Current theme: { mode: 'light' | 'dark' | 'system', resolved: 'light' | 'dark' }. Listen to window "mk-theme". */
    get theme() { return { mode: theme.mode, resolved: theme.resolved }; },
    /** Switch theme ('light', 'dark' or 'system') and save it in the app settings. */
    setTheme,
    /** Read a design token from CSS, e.g. MK.cssVar('--primary'). Use it for canvas/SVG colours. */
    cssVar,
    /** Run fn now and again whenever the theme changes (for charts). Returns an unsubscribe function. */
    onTheme(fn) {
      const handler = (event) => safe(() => fn(event.detail));
      window.addEventListener('mk-theme', handler);
      safe(() => fn({ theme: theme.resolved, mode: theme.mode }));
      return () => window.removeEventListener('mk-theme', handler);
    },

    /* ----- Command palette, lazy loading, performance ----- */

    /**
     * Add entries to the command palette (Ctrl+K): { id, title, subtitle, keywords, icon, view, run, section }.
     * id must be unique (prefix it with your module id). Enter calls run(); without run it opens `view`.
     * Pass an array to add several. Re-registering an id replaces it. Returns a function that removes them.
     */
    registerSearch(entry) {
      const list = (Array.isArray(entry) ? entry : [entry]).filter((e) => e && e.id && e.title);
      list.forEach((e) => searchEntries.set(String(e.id), Object.assign({}, e)));
      window.dispatchEvent(new CustomEvent('mk-search-changed'));
      return () => {
        list.forEach((e) => searchEntries.delete(String(e.id)));
        window.dispatchEvent(new CustomEvent('mk-search-changed'));
      };
    },
    /** Remove palette entries by id, or all ids starting with a prefix that ends in "*" (e.g. "launcher.*"). */
    unregisterSearch(id) {
      const s = String(id || '');
      Array.from(searchEntries.keys()).forEach((k) => { if (s.endsWith('*') ? k.startsWith(s.slice(0, -1)) : k === s) searchEntries.delete(k); });
      window.dispatchEvent(new CustomEvent('mk-search-changed'));
    },
    /** Entries added with registerSearch (copies). */
    listSearch() { return Array.from(searchEntries.values()).map((e) => Object.assign({}, e)); },
    /** Every view: [{ id, title, subtitle, icon, group, order, hidden, loaded, off, module }]. */
    listViews() {
      return Object.entries(views).map(([id, info]) => {
        const nav = document.querySelector(`.nav-item[data-view="${CSS.escape(id)}"]`);
        const el = viewElement(id);
        const moduleId = id === 'dashboard' || id === 'audio' ? null : ((el && el.dataset.module) || id);
        const entry = moduleId && moduleRegistry[moduleId];
        return {
          id,
          title: info.title,
          subtitle: info.subtitle || '',
          icon: info.icon || (id === 'dashboard' ? 'layout-dashboard' : id === 'audio' ? 'audio-lines' : 'box'),
          group: nav && nav.closest('#navBottom') ? 'bottom' : ((nav && nav.dataset.group) || 'main'),
          order: nav ? Number(nav.dataset.order) : 50,
          hidden: Boolean(nav && nav.classList.contains('hidden')),
          loaded: !info.placeholder,
          off: Boolean(entry && entry.disabled),
          module: moduleId
        };
      });
    },
    /** Opens a view, loading its module first if needed. Resolves with the view's element. */
    openView,
    /** Loads a module's page script now (normally done when its tab first opens). Resolves true when loaded. */
    loadModule,
    /** Page-side module info: [{ id, loaded, eager, disabled, running, loadMs, manifest, scripts }]. */
    listModules() {
      return Object.values(moduleRegistry).map((e) => ({
        id: e.id, loaded: e.loaded, eager: e.eager, disabled: e.disabled, running: e.running,
        loadMs: e.loadMs || 0, manifest: Object.assign({}, e.manifest), scripts: e.scripts.slice()
      }));
    },
    /** True when tabs load only when first opened (Settings > Performance). */
    get lazyLoading() { return perf.lazy; },
    /** The last app settings from the host, or null until they arrive. */
    get appSettings() { return state.appSettings; },
    /** Runs an action now, like a macro key tap: { type, target, label }. Failures show as a toast. */
    runAction(action) { send('runAction', { type: action.type, target: action.target || '', label: action.label || '' }); },
    /** Opens the shortcut editor on a saved shortcut (binding id). */
    editBinding(id) {
      const binding = state.bindings.find((b) => b.id === id);
      const device = binding && state.devices.find((d) => d.hardwareId === binding.hardwareId);
      if (binding && device) openBindingModal(device, binding);
    },
    /** True while the shortcut editor or another dashboard dialog has the keyboard. */
    get dialogOpen() {
      return modal.open || comboRecording || !$('#detectOverlay').classList.contains('hidden') || !$('#soundEditor').classList.contains('hidden');
    }
  };


  /* ---------- event wiring ---------- */

  window.mkHydrateIcons();

  applyTheme(theme.mode);
  $$('#themeToggle [data-theme-mode]').forEach((button) => button.addEventListener('click', () => setTheme(button.dataset.themeMode)));
  setSidebarCollapsed(document.documentElement.classList.contains('sidebar-collapsed'));
  $('#sidebarCollapseBtn').addEventListener('click', () => setSidebarCollapsed(!document.documentElement.classList.contains('sidebar-collapsed')));

  $('#pauseBtn').addEventListener('click', () => send('setPaused', { paused: !state.paused }));
  $('#minimizeBtn').addEventListener('click', () => send('minimize', {}));
  $$('.nav-item').forEach((button) => button.addEventListener('click', () => {
    setCurrentView(button.dataset.view);
    if (button.dataset.view === 'audio') send('getAudio', {});
  }));
  $('#detectBtn').addEventListener('click', openDetect);
  $('#cancelDetectBtn').addEventListener('click', closeDetect);
  $('#detectAgainBtn').addEventListener('click', () => {
    $('#detectListening').classList.remove('hidden');
    $('#detectResult').classList.add('hidden');
    send('detect');
  });
  $('#saveDetectBtn').addEventListener('click', saveDetectedDevice);
  $('#retryDriverBtn').addEventListener('click', () => send('retryDriver', {}));

  $('#addBindingBtn').addEventListener('click', () => {
    const device = selectedDevice();
    if (device && device.role !== 'main') openBindingModal(device);
  });

  $$('.close-modal').forEach((button) => button.addEventListener('click', closeBindingModal));
  $('#bindingModal').addEventListener('mousedown', (event) => {
    if (event.target === $('#bindingModal')) closeBindingModal();
  });

  $('#rerecordBtn').addEventListener('click', startRecording);
  $('#shortcutName').addEventListener('input', (event) => {
    modal.name = event.target.value.trim();
    updateSaveButton();
  });
  $('#shortcutCategory').addEventListener('change', (event) => { modal.category = event.target.value; });
  $$('.layout-btn').forEach((button) => button.addEventListener('click', () => {
    state.keyLayout = button.dataset.layout;
    $$('.layout-btn').forEach((item) => item.classList.toggle('active', item === button));
    renderKeyboard();
  }));

  $$('#actionTabs .tab').forEach((tab) => tab.addEventListener('click', () => {
    const currentTab = builtinActionTypes.includes(modal.actionType) ? modal.actionType : 'more';
    if (tab.dataset.action === currentTab) return;
    setActionTab(tab.dataset.action);
    // Each action type has its own target; start clean when switching.
    const inputs = { launch: '#launchPath', open: '#openTarget', shortcut: '#shortcutCombo' };
    modal.target = inputs[modal.actionType] ? $(inputs[modal.actionType]).value.trim() : '';
    modal.label = modal.actionType === 'launch' ? basename(modal.target) : modal.target;
    updateMediaSelection();
    renderSoundPicker();
    targetChanged();
  }));

  $$('.quick-app').forEach((button) => button.addEventListener('click', () => send('resolveApp', { app: button.dataset.app })));

  $('#launchPath').addEventListener('input', (event) => {
    modal.target = event.target.value.trim();
    modal.label = basename(modal.target);
    renderQuickApps();
    targetChanged();
  });

  $('#openTarget').addEventListener('input', (event) => {
    modal.target = event.target.value.trim();
    modal.label = isWebUrl(modal.target) ? modal.target : (basename(modal.target) || modal.target);
    targetChanged();
  });

  $('#browseExeBtn').addEventListener('click', () => send('pickFile', { kind: 'exe' }));
  $('#browseFolderBtn').addEventListener('click', () => send('pickFile', { kind: 'folder' }));

  $$('.media-btn').forEach((button) => button.addEventListener('click', () => {
    modal.target = button.dataset.media;
    modal.label = mediaLabels[button.dataset.media] || button.dataset.media;
    updateMediaSelection();
    targetChanged();
  }));

  $('#recordComboBtn').addEventListener('click', () => {
    comboRecording = true;
    $('#recordComboBtn').textContent = 'Press keys… (Esc cancels)';
    $('#shortcutCombo').value = '…';
  });

  $('#testActionBtn').addEventListener('click', () => {
    const target = String(modal.target || '').trim();
    if (!target) {
      toast('Choose an action first.', 'error');
      return;
    }
    send('testAction', { type: modal.actionType, target, label: modal.label || target });
  });

  $('#saveBindingBtn').addEventListener('click', () => {
    if (!modal.open || modal.scanCode === null) return;
    const target = String(modal.target || '').trim();
    if (!target) return;
    const name = String(modal.name || '').trim();
    if (!name) {
      toast('Enter a name for this shortcut.', 'error');
      $('#shortcutName').focus();
      return;
    }

    send('saveBinding', {
      id: modal.editingId,
      hardwareId: modal.deviceId,
      scanCode: modal.scanCode,
      e0: modal.e0,
      block: $('#blockToggle').checked,
      name,
      icon: modal.icon,
      category: modal.category,
      action: {
        type: modal.actionType,
        target,
        label: modal.actionType === 'sound' ? soundName(target) : (modal.label || actionSummary({ type: modal.actionType, target }))
      }
    });
    closeBindingModal();
  });

  // Audio controls
  ['#dualToggle', '#dualSecondary', '#hs1Output', '#hs1Input', '#hs2Output', '#hs2Input',
    '#route21Toggle', '#route12Toggle', '#boardToggle', '#boardMic', '#boardCable', '#boardMonitorToggle', '#boardMonitor']
    .forEach((selector) => $(selector).addEventListener('change', saveAudio));

  ['route21Volume', 'route12Volume', 'boardMicVolume', 'boardVolume'].forEach((id) => {
    const input = $('#' + id);
    input.addEventListener('input', () => {
      $('#' + id + 'Label').textContent = input.value + '%';
      setRangeFill(input);
      throttle('audio-form', saveAudio, 200);
    });
    input.addEventListener('change', () => input.blur());
  });

  $$('.mute-btn').forEach((button) => button.addEventListener('click', (event) => {
    event.preventDefault();
    const device = findDevice($('#' + button.dataset.deviceSelect).value);
    if (device) send('setMute', { id: device.id, mute: !device.muted });
  }));

  $('#refreshAudioBtn').addEventListener('click', () => send('getAudio', {}));
  wireSoundboard();

  document.addEventListener('keydown', onComboKeydown);
  document.addEventListener('keydown', (event) => {
    if (event.key !== 'Escape' || comboRecording) return;
    if (!$('#bindingModal').classList.contains('hidden')) closeBindingModal();
    else if (!$('#detectOverlay').classList.contains('hidden')) closeDetect();
  });

  /* ---------- boot ---------- */

  if (bridge) {
    bridge.addEventListener('message', handleMessage);
    send('ready');
    send('getAudio', {});
    Object.values(quickApps).forEach((app) => send('resolveIcon', { type: 'open', target: app.site }));
  } else {
    // Standalone preview in a normal browser: show sample data.
    state.driverReady = true;
    state.configPath = 'C:\\Users\\you\\AppData\\Roaming\\MultiKeyDashboard\\config.json';
    state.devices = [
      { hardwareId: 'demo-main', name: 'Main Keyboard', role: 'main', connected: true, displayId: 'VID 046D · PID C31C', bindingCount: 0 },
      { hardwareId: 'demo-macro', name: 'Side Macro Keyboard', role: 'macro', connected: true, displayId: 'VID 1234 · PID 5678', bindingCount: 4 }
    ];
    state.bindings = [
      { id: 'b1', hardwareId: 'demo-macro', scanCode: 32, e0: false, keyName: 'D', block: true, name: 'Discord', icon: 'message-circle', action: { type: 'launch', target: 'C:\\Discord\\Discord.exe', label: 'Discord' } },
      { id: 'b2', hardwareId: 'demo-macro', scanCode: 47, e0: false, keyName: 'V', block: true, name: 'Play / Pause', icon: 'auto', action: { type: 'media', target: 'playpause', label: 'Play / Pause' } },
      { id: 'b3', hardwareId: 'demo-macro', scanCode: 49, e0: false, keyName: 'N', block: false, name: 'Mute in Teams', icon: '⚡', action: { type: 'shortcut', target: 'Ctrl+Shift+M', label: 'Ctrl+Shift+M' } },
      { id: 'b4', hardwareId: 'demo-macro', scanCode: 59, e0: false, keyName: 'F1', block: true, name: 'Airhorn', icon: 'auto', action: { type: 'sound', target: 's1', label: 'Airhorn' } }
    ];
    state.selectedDeviceId = 'demo-macro';
    $('#configPath').textContent = 'Config: ' + state.configPath;
    applyAudio({
      available: true,
      cableFound: false,
      outputs: [
        { id: 'o1', name: 'Headphones (HyperX Cloud II)', isDefault: true, muted: false, volume: 64 },
        { id: 'o2', name: 'Headphones (Logitech G435)', isDefault: false, muted: false, volume: 80 },
        { id: 'o3', name: 'Speakers (Realtek Audio)', isDefault: false, muted: true, volume: 40 }
      ],
      inputs: [
        { id: 'i1', name: 'Microphone (HyperX Cloud II)', isDefault: true, muted: false, volume: 90 },
        { id: 'i2', name: 'Microphone (Logitech G435)', isDefault: false, muted: false, volume: 75 }
      ],
      running: { dual: true },
      errors: {},
      config: {
        dualOutputEnabled: true, secondaryOutputId: 'o2',
        headset1: { outputId: 'o1', inputId: 'i1' }, headset2: { outputId: 'o2', inputId: 'i2' },
        route2To1: { enabled: false, volume: 80 }, route1To2: { enabled: false, volume: 80 },
        soundboard: { enabled: false, micId: 'i1', cableId: '', micVolume: 100, volume: 80, monitorEnabled: true, monitorId: '',
          categories: [{ id: 'general', name: 'General' }, { id: 'memes', name: 'Memes' }, { id: 'game', name: 'In-game' }],
          sounds: [
            { id: 's1', name: 'Airhorn', file: 'a.mp3', volume: 100, category: 'general', icon: 'megaphone', color: '#f28c38', durationMs: 2400 },
            { id: 's2', name: 'Applause', file: 'b.mp3', volume: 90, category: 'general', icon: 'thumbs-up', color: '', durationMs: 5200, trimStartMs: 300 },
            { id: 's3', name: 'Drum roll', file: 'c.wav', volume: 80, category: 'general', icon: 'drum', color: '#4aa8ff', durationMs: 4100, loop: true },
            { id: 's4', name: 'Sad trombone', file: 'd.mp3', volume: 100, category: 'memes', icon: 'frown', color: '#8f7bff', durationMs: 3000 },
            { id: 's5', name: 'Victory', file: 'e.m4a', volume: 70, category: 'general', icon: 'trophy', color: '#f4b740', durationMs: 6400 }
          ] }
      }
    });
    render();
  }
})();
