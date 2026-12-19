/* Phone remote view: LAN server, access from anywhere (Dev Tunnels or Cloudflare + PIN), QR codes, firewall,
   button deck editor, power controls, Wake-on-LAN, send files and text, shared clipboard, Find my PC,
   connected phones.
   Host module: Modules/Remote/RemoteModule*.cs. Phone page: wwwroot/remote/. */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    'smartphone': '<rect width="14" height="20" x="5" y="2" rx="2" ry="2"/><path d="M12 18h.01"/>',
    'qr-code': '<rect width="5" height="5" x="3" y="3" rx="1"/><rect width="5" height="5" x="16" y="3" rx="1"/><rect width="5" height="5" x="3" y="16" rx="1"/><path d="M21 16h-3a2 2 0 0 0-2 2v3"/><path d="M21 21v.01"/><path d="M12 7v3a2 2 0 0 1-2 2H7"/><path d="M3 12h.01"/><path d="M12 3h.01"/><path d="M12 16v.01"/><path d="M16 12h1"/><path d="M21 12v.01"/><path d="M12 21v-1"/>',
    'wifi': '<path d="M12 20h.01"/><path d="M2 8.82a15 15 0 0 1 20 0"/><path d="M5 12.859a10 10 0 0 1 14 0"/><path d="M8.5 16.429a5 5 0 0 1 7 0"/>',
    'copy': '<rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>',
    'shield': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/>',
    'shield-check': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="m9 12 2 2 4-4"/>',
    'key-round': '<path d="M2.586 17.414A2 2 0 0 0 2 18.828V21a1 1 0 0 0 1 1h3a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h1a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h.172a2 2 0 0 0 1.414-.586l.814-.814a6.5 6.5 0 1 0-4-4z"/><circle cx="16.5" cy="7.5" r=".5" fill="currentColor"/>',
    'network': '<rect x="16" y="16" width="6" height="6" rx="1"/><rect x="2" y="16" width="6" height="6" rx="1"/><rect x="9" y="2" width="6" height="6" rx="1"/><path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/><path d="M12 12V8"/>',
    'eye': '<path d="M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0"/><circle cx="12" cy="12" r="3"/>',
    'hand-tap': '<path d="M18 11V6a2 2 0 0 0-2-2a2 2 0 0 0-2 2"/><path d="M14 10V4a2 2 0 0 0-2-2a2 2 0 0 0-2 2v2"/><path d="M10 10.5V6a2 2 0 0 0-2-2a2 2 0 0 0-2 2v8"/><path d="M18 8a2 2 0 1 1 4 0v6a8 8 0 0 1-8 8h-2c-2.8 0-4.5-.86-5.99-2.34l-3.6-3.6a2 2 0 0 1 2.83-2.82L7 15"/>',
    'power': '<path d="M12 2v10"/><path d="M18.4 6.6a9 9 0 1 1-12.77.04"/>',
    'moon': '<path d="M12 3a6 6 0 0 0 9 9 9 9 0 1 1-9-9Z"/>',
    'lock': '<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
    'lock-keyhole': '<circle cx="12" cy="16" r="1"/><rect x="3" y="10" width="18" height="12" rx="2"/><path d="M7 10V7a5 5 0 0 1 10 0v3"/>',
    'log-out': '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/>',
    'hard-drive': '<line x1="22" x2="2" y1="12" y2="12"/><path d="M5.45 5.11 2 12v6a2 2 0 0 0 2 2h16a2 2 0 0 0 2-2v-6l-3.45-6.89A2 2 0 0 0 16.76 4H7.24a2 2 0 0 0-1.79 1.11z"/><line x1="6" x2="6.01" y1="16" y2="16"/><line x1="10" x2="10.01" y1="16" y2="16"/>',
    'chevron-left': '<path d="m15 18-6-6 6-6"/>',
    'chevron-right': '<path d="m9 18 6-6-6-6"/>',
    'layout-grid': '<rect width="7" height="7" x="3" y="3" rx="1"/><rect width="7" height="7" x="14" y="3" rx="1"/><rect width="7" height="7" x="14" y="14" rx="1"/><rect width="7" height="7" x="3" y="14" rx="1"/>',
    'sunrise': '<path d="M12 2v8"/><path d="m4.93 10.93 1.41 1.41"/><path d="M2 18h2"/><path d="M20 18h2"/><path d="m19.07 10.93-1.41 1.41"/><path d="M22 22H2"/><path d="m8 6 4-4 4 4"/><path d="M16 18a4 4 0 0 0-8 0"/>',
    'timer': '<line x1="10" x2="14" y1="2" y2="2"/><line x1="12" x2="15" y1="14" y2="11"/><circle cx="12" cy="14" r="8"/>',
    'cloud': '<path d="M17.5 19H9a7 7 0 1 1 6.71-9h1.79a4.5 4.5 0 1 1 0 9Z"/>',
    'download': '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" x2="12" y1="15" y2="3"/>',
    'grip-vertical': '<circle cx="9" cy="12" r="1"/><circle cx="9" cy="5" r="1"/><circle cx="9" cy="19" r="1"/><circle cx="15" cy="12" r="1"/><circle cx="15" cy="5" r="1"/><circle cx="15" cy="19" r="1"/>',
    'palette': '<circle cx="13.5" cy="6.5" r=".5" fill="currentColor"/><circle cx="17.5" cy="10.5" r=".5" fill="currentColor"/><circle cx="8.5" cy="7.5" r=".5" fill="currentColor"/><circle cx="6.5" cy="12.5" r=".5" fill="currentColor"/><path d="M12 2C6.5 2 2 6.5 2 12s4.5 10 10 10c.926 0 1.648-.746 1.648-1.688 0-.437-.18-.835-.437-1.125-.29-.289-.438-.652-.438-1.125a1.64 1.64 0 0 1 1.668-1.668h1.996c3.051 0 5.555-2.503 5.555-5.554C21.965 6.012 17.461 2 12 2z"/>',
    'radar': '<path d="M19.07 4.93A10 10 0 0 0 6.99 3.34"/><path d="M4 6h.01"/><path d="M2.29 9.62A10 10 0 1 0 21.31 8.35"/><path d="M16.24 7.76A6 6 0 1 0 8.23 16.67"/><path d="M12 18h.01"/><path d="M17.99 11.66A6 6 0 0 1 15.77 16.67"/><circle cx="12" cy="12" r="2"/><path d="m13.41 10.59 5.66-5.66"/>',
    'ethernet-port': '<path d="m15 20 3-3h2a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h2l3 3z"/><path d="M6 8v1"/><path d="M10 8v1"/><path d="M14 8v1"/><path d="M18 8v1"/>',
    'house': '<path d="M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8"/><path d="M3 10a2 2 0 0 1 .709-1.528l7-5.999a2 2 0 0 1 2.582 0l7 5.999A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
    'folder-plus': '<path d="M12 10v6"/><path d="M9 13h6"/><path d="M20 20a2 2 0 0 0 2-2V8a2 2 0 0 0-2-2h-7.9a2 2 0 0 1-1.69-.9L9.6 3.9A2 2 0 0 0 7.93 3H4a2 2 0 0 0-2 2v13a2 2 0 0 0 2 2Z"/>',
    'search': '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    'globe-lock': '<path d="M15.686 15A14.5 14.5 0 0 1 12 22a14.5 14.5 0 0 1 0-20 10 10 0 1 0 9.542 13"/><path d="M2 12h8.5"/><path d="M20 6V4a2 2 0 1 0-4 0v2"/><rect width="8" height="5" x="14" y="6" rx="1"/>',
    'github': '<path d="M15 22v-4a4.8 4.8 0 0 0-1-3.5c3 0 6-2 6-5.5.08-1.25-.27-2.48-1-3.5.28-1.15.28-2.35 0-3.5 0 0-1 0-3 1.5-2.64-.5-5.36-.5-8 0C6 2 5 2 5 2c-.3 1.15-.3 2.35 0 3.5A5.403 5.403 0 0 0 4 9c0 3.5 3 5.5 6 5.5-.39.49-.68 1.05-.85 1.65-.17.6-.22 1.23-.15 1.85v4"/><path d="M9 18c-4.51 2-5-2-7-2"/>',
    'log-in': '<path d="M15 3h4a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2h-4"/><polyline points="10 17 15 12 10 7"/><line x1="15" x2="3" y1="12" y2="12"/>',
    'user-round': '<circle cx="12" cy="8" r="5"/><path d="M20 21a8 8 0 0 0-16 0"/>',
    'mouse-pointer-click': '<path d="M14 4.1 12 6"/><path d="m5.1 8-2.9-.8"/><path d="m6 12-1.9 2"/><path d="M7.2 2.2 8 5.1"/><path d="M9.037 9.69a.498.498 0 0 1 .653-.653l11 4.5a.5.5 0 0 1-.074.949l-4.349 1.041a1 1 0 0 0-.74.739l-1.04 4.35a.5.5 0 0 1-.95.074z"/>',
    'scroll-text': '<path d="M15 12h-5"/><path d="M15 8h-5"/><path d="M19 17V5a2 2 0 0 0-2-2H4"/><path d="M8 21h12a2 2 0 0 0 2-2v-1a1 1 0 0 0-1-1H11a1 1 0 0 0-1 1v1a2 2 0 1 1-4 0V5a2 2 0 1 0-4 0v2a1 1 0 0 0 1 1h3"/>'
  });

  /* ============================================================
     Actions catalog (for "Action" deck buttons)
     ============================================================ */

  const POWER = {
    shutdown: { label: 'Shut down', icon: 'power' },
    restart: { label: 'Restart', icon: 'refresh-cw' },
    sleep: { label: 'Sleep', icon: 'moon' },
    hibernate: { label: 'Hibernate', icon: 'hard-drive' },
    lock: { label: 'Lock', icon: 'lock' },
    logoff: { label: 'Sign out', icon: 'log-out' },
    cancel: { label: 'Cancel pending shutdown', icon: 'ban' }
  };
  const DELAYS = [[0, 'Now'], [30, '30 s'], [60, '1 min'], [300, '5 min'], [600, '10 min']];

  // Macro actions: shut down, restart, ... from any macro key ("shutdown:60" waits a minute).
  MK.registerActions(Object.keys(POWER).map((k) => ({
    type: 'remote.power', target: k, label: k === 'cancel' ? 'Cancel pending shutdown' : POWER[k].label + (k === 'lock' || k === 'logoff' ? '' : ' PC'),
    icon: POWER[k].icon, group: 'Power', description: k === 'cancel' ? 'Cancel a scheduled shutdown, restart or sleep' : 'Phone remote power control'
  })).concat([{ type: 'remote.power', target: '', label: 'Power', icon: 'power', group: 'Power', hidden: true, matchAnyTarget: true }]));

  // Actions other modules register. There is no public list in MK yet: use MK.listActions() when it
  // exists, otherwise remember registrations from here on and fall back to the known set below.
  const captured = new Map();
  const capture = (list) => (list || []).forEach((a) => a && a.type && captured.set(a.type + '|' + a.target, a));
  if (typeof MK.listActions !== 'function') {
    const reg = MK.registerActions;
    const unreg = MK.unregisterActions;
    MK.registerActions = (list) => { capture(list); return reg(list); };
    MK.unregisterActions = (type, targets) => {
      Array.from(captured.keys()).forEach((k) => {
        const a = captured.get(k);
        if (a.type === type && (!targets || targets.includes(a.target))) captured.delete(k);
      });
      return unreg(type, targets);
    };
  }
  const KNOWN_ACTIONS = [
    { type: 'system.toggle', target: 'darkmode', label: 'Toggle dark mode', icon: 'moon', group: 'System' },
    { type: 'system.toggle', target: 'wifi', label: 'Toggle Wi-Fi', icon: 'wifi', group: 'System' },
    { type: 'system.toggle', target: 'bluetooth', label: 'Toggle Bluetooth', icon: 'zap', group: 'System' },
    { type: 'system.toggle', target: 'showdesktop', label: 'Show desktop', icon: 'monitor', group: 'System' },
    { type: 'system.toggle', target: 'lock', label: 'Lock PC', icon: 'lock', group: 'System' },
    { type: 'system.toggle', target: 'sleep', label: 'Sleep', icon: 'power', group: 'System' },
    { type: 'system.powerplan', target: 'cycle', label: 'Next power plan', icon: 'refresh-cw', group: 'System' },
    { type: 'system.brightness', target: 'up', label: 'Brightness up', icon: 'zap', group: 'System' },
    { type: 'system.brightness', target: 'down', label: 'Brightness down', icon: 'zap', group: 'System' },
    { type: 'system.overlay', target: 'toggle', label: 'Toggle game overlay', icon: 'monitor', group: 'System' },
    { type: 'games.gamemode', target: 'toggle', label: 'Toggle Game mode', icon: 'zap', group: 'Games' },
    { type: 'games.gamemode', target: 'on', label: 'Game mode on', icon: 'zap', group: 'Games' },
    { type: 'games.gamemode', target: 'off', label: 'Game mode off', icon: 'power', group: 'Games' },
    { type: 'audioplus.ptt', target: 'default', label: 'Push-to-talk', icon: 'mic', group: 'Audio' },
    { type: 'audioplus.mictoggle', target: 'default', label: 'Mute / unmute mic', icon: 'mic-off', group: 'Audio' },
    { type: 'media.session', target: 'shuffle', label: 'Toggle shuffle', icon: 'shuffle', group: 'Media' },
    { type: 'media.session', target: 'repeat', label: 'Cycle repeat', icon: 'repeat', group: 'Media' },
    { type: 'media.spotify', target: 'open', label: 'Open Spotify', icon: 'music', group: 'Media' },
    { type: 'network.speedtest', target: 'run', label: 'Run speed test', icon: 'zap', group: 'Network' },
    { type: 'network.ping', target: 'toggle', label: 'Ping monitor on/off', icon: 'zap', group: 'Network' },
    { type: 'launcher.search', target: 'popup', label: 'Quick search', icon: 'search', group: 'Launcher' }
  ];
  const BUILTIN = [
    { type: 'open', label: 'Open a website, file or folder', icon: 'globe', placeholder: 'https://… or C:\\Folder' },
    { type: 'launch', label: 'Start a program', icon: 'app-window', placeholder: 'C:\\Path\\to\\program.exe' },
    { type: 'media', label: 'Media key', icon: 'play-pause' },
    { type: 'shortcut', label: 'Key combination', icon: 'command', placeholder: 'ctrl+shift+m' },
    { type: 'sound', label: 'Soundboard sound', icon: 'audio-lines' }
  ];
  const MEDIA = { playpause: 'Play / Pause', next: 'Next track', prev: 'Previous track', volup: 'Volume up', voldown: 'Volume down', mute: 'Mute speakers', micmute: 'Mute microphone' };

  function moduleActions() {
    const map = new Map();
    KNOWN_ACTIONS.forEach((a) => map.set(a.type + '|' + a.target, a));
    const live = typeof MK.listActions === 'function' ? MK.listActions() : Array.from(captured.values());
    (live || []).forEach((a) => map.set(a.type + '|' + a.target, a));
    return Array.from(map.values()).filter((a) => !a.hidden && !a.matchAnyTarget && a.type !== 'remote.power');
  }

  function findAction(type, target) {
    if (type === 'remote.power' && POWER[target.split(':')[0]]) return { label: POWER[target.split(':')[0]].label, icon: POWER[target.split(':')[0]].icon, group: 'Power' };
    return moduleActions().find((a) => a.type === type && a.target === target) || null;
  }

  /* ============================================================
     State
     ============================================================ */

  let state = null;
  let clients = [];
  let root = null;
  let ageTimer = null;
  let pane = 'connect';
  let qrMode = 'lan';
  let pinEditing = false;
  let deck = null;
  let deckSizes = [];
  const customIcons = {};
  const ed = { page: '', folders: [], selected: '', iconSearch: '', iconOpen: false, customFor: '' };
  let saveTimer = null;
  let thisPc = null;
  let arp = null;
  let wakeEdit = null;
  let share = null;
  let showAllReceived = false;

  const legacyEmoji = { '🚀': 'rocket', '🎮': 'gamepad-2', '🎧': 'headphones', '🎙': 'mic', '🎙️': 'mic', '📸': 'camera', '🎥': 'video', '🌐': 'globe', '💬': 'message-circle', '🧩': 'box', '🔗': 'link', '🛠': 'wrench', '🛠️': 'wrench', '💡': 'lightbulb', '📁': 'folder', '🎵': 'music', '⭐': 'star' };
  const SWATCHES = ['', '#6c7bff', '#8f7bff', '#38bdf8', '#2bd4bd', '#3ddc97', '#f4b740', '#ff8a3d', '#f26b6b', '#ec4899', '#64748b'];

  function bindingArt(b) {
    let v = b.icon || 'auto';
    if (legacyEmoji[v]) v = legacyEmoji[v];
    if (v.startsWith('img:') && b.customIconUrl) return MK.img(b.customIconUrl, 'zap');
    if (v !== 'auto' && window.MK_ICONS[v]) return MK.icon(v);
    if (b.autoIconUrl) return MK.img(b.autoIconUrl, 'zap');
    return MK.icon('zap');
  }

  function ago(iso) {
    const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
    if (s < 45) return 'just now';
    if (s < 3600) return Math.round(s / 60) + ' min ago';
    if (s < 86400) return Math.round(s / 3600) + ' h ago';
    return new Date(iso).toLocaleDateString();
  }

  function categoryName(id) {
    return id === 'general' ? 'General' : id === 'games' ? 'Games' : id.charAt(0).toUpperCase() + id.slice(1);
  }

  const newId = () => Math.random().toString(36).slice(2, 12) + Math.random().toString(36).slice(2, 6);
  const q = (sel) => root && root.querySelector(sel);

  /* ============================================================
     Mount
     ============================================================ */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <section class="section card remote-hero">
        <div class="card-head">
          <div class="card-title">
            <span class="card-icon"><i data-icon="smartphone"></i></span>
            <div><h3>Phone remote</h3><p>Turn your phone into a touchscreen button deck: your shortcuts, power, wake-on-LAN, now playing and volume. Works on your home network, and from anywhere if you want.</p></div>
          </div>
          <label class="switch" title="Home network access"><input id="remoteEnable" type="checkbox" /><span class="slider"></span></label>
        </div>
        <div class="card-body remote-hero-body">
          <div id="remoteStatus" class="status-line"></div>
          <div class="tabs-inline remote-tabs" id="remoteTabs">
            <button type="button" data-pane="connect">${MK.icon('qr-code')}Connect</button>
            <button type="button" data-pane="deck">${MK.icon('layout-grid')}Button deck</button>
            <button type="button" data-pane="power">${MK.icon('power')}Power &amp; wake</button>
            <button type="button" data-pane="share">${MK.icon('arrow-left-right')}Send &amp; share</button>
            <button type="button" data-pane="phones">${MK.icon('smartphone')}Phones</button>
          </div>
        </div>
      </section>

      <div class="remote-pane" data-pane="connect">
        <div id="remoteIntro" class="section remote-intro">
          <div class="remote-step"><span class="remote-step-n">1</span><i data-icon="smartphone"></i><strong>Turn it on</strong><span>The PC starts a small private web page on your network.</span></div>
          <div class="remote-step"><span class="remote-step-n">2</span><i data-icon="qr-code"></i><strong>Scan the code</strong><span>Open the camera on your phone and scan. No app to install.</span></div>
          <div class="remote-step"><span class="remote-step-n">3</span><i data-icon="hand-tap"></i><strong>Tap to run</strong><span>Every shortcut becomes a big button, like a free Stream Deck.</span></div>
        </div>

        <div id="remoteOn" class="section remote-grid hidden">
          <section class="card remote-connect">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="qr-code"></i></span>
                <div><h3>Connect your phone</h3><p id="remoteConnectSub">Scan with the phone camera.</p></div>
              </div>
              <div class="tabs-inline" id="remoteQrMode">
                <button type="button" data-mode="lan">${MK.icon('house')}Home network</button>
                <button type="button" data-mode="tunnel">${MK.icon('globe')}Anywhere</button>
              </div>
            </div>
            <div class="card-body remote-connect-body">
              <div class="remote-qr" id="remoteQrBox"><img id="remoteQr" alt="QR code for the phone remote link" /></div>
              <div class="remote-connect-side stack" id="remoteConnectSide"></div>
            </div>
          </section>

          <section class="card remote-access" id="remoteAccessCard">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="shield"></i></span>
                <div><h3>Network access</h3><p>Port and Windows Firewall.</p></div>
              </div>
            </div>
            <div class="card-body stack">
              <div class="field"><span>Port</span>
                <div class="path-row">
                  <input id="remotePort" class="text-input remote-port" type="number" min="1024" max="65535" />
                  <button class="btn btn-ghost small" id="remotePortSave" type="button">Apply</button>
                </div>
              </div>
              <div id="remoteNetwork"></div>
              <div id="remoteFirewall"></div>
            </div>
          </section>
        </div>

        <section class="section card remote-anywhere">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon rm-cloud"><i data-icon="cloud"></i></span>
              <div><h3>Access from anywhere</h3><p>Use the remote away from home through Microsoft Dev Tunnels or a Cloudflare quick tunnel, protected by a PIN.</p></div>
            </div>
            <label class="switch" title="Access from anywhere"><input id="remoteTunnel" type="checkbox" /><span class="slider"></span></label>
          </div>
          <div class="card-body" id="remoteAnywhere"></div>
        </section>
      </div>

      <div class="remote-pane hidden" data-pane="deck">
        <section class="section card rd-card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="layout-grid"></i></span>
              <div><h3>Button deck</h3><p>Pages and folders of buttons, like a Stream Deck. The phone shows each page as a tab; swipe between them.</p></div>
            </div>
            <label class="rd-size">Grid <select id="rdSize" class="select"></select></label>
          </div>
          <div class="card-body" id="rdBody"></div>
        </section>
        <section class="section">
          <div class="section-head">
            <div><h3>Shortcuts page</h3><p class="section-sub">An automatic page with all your shortcuts by category. The phone shows it when the deck is empty.</p></div>
            <label class="row rm-inline-switch"><span>Also show next to the deck</span><span class="switch"><input id="rdShowAll" type="checkbox" /><span class="slider"></span></span></label>
          </div>
          <div id="remoteFilter" class="stack"></div>
        </section>
      </div>

      <div class="remote-pane hidden" data-pane="power">
        <div class="section rm-power-grid">
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon rm-red"><i data-icon="power"></i></span>
                <div><h3>Power controls</h3><p>Shut down, restart, sleep, lock or sign out from the phone, with hold-to-confirm and an optional delay.</p></div>
              </div>
              <label class="switch" title="Allow power controls on the phone"><input id="rmPowerEnabled" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="card-body stack" id="rmPower"></div>
          </section>
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="sunrise"></i></span>
                <div><h3>Wake other devices</h3><p>The phone gets a Wake button for each device. This PC sends the magic packet on your network.</p></div>
              </div>
            </div>
            <div class="card-body stack" id="rmWake"></div>
          </section>
        </div>
        <section class="section card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="ethernet-port"></i></span>
              <div><h3>Wake this PC</h3><p>The phone page can't wake this PC: a PC that is off or asleep serves nothing. Here is what it takes to wake it with another device.</p></div>
            </div>
            <button class="btn btn-ghost small" id="rmThisPcRefresh" type="button">${MK.icon('refresh-cw')}Check again</button>
          </div>
          <div class="card-body" id="rmThisPc"></div>
        </section>
      </div>

      <div class="remote-pane hidden" data-pane="share">
        <div class="section rm-share-grid">
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="upload"></i></span>
                <div><h3>Send to phone</h3><p>Files and text wait on the phone's Send tab for 24 hours. Files are read from where they are; nothing is copied.</p></div>
              </div>
            </div>
            <div class="card-body stack">
              <div class="rm-drop" id="rmDrop">
                <span class="rm-drop-icon"><i data-icon="upload"></i></span>
                <div><strong>Drop files here</strong><span>or pick them</span></div>
                <button class="btn btn-ghost small" id="rmSharePick" type="button"><i data-icon="folder-open"></i>Choose files</button>
              </div>
              <div class="rm-send-text">
                <textarea id="rmShareText" class="input" rows="2" maxlength="20000" placeholder="Text or a link for the phone" data-search="send text link to phone"></textarea>
                <button class="btn btn-primary small" id="rmShareTextBtn" type="button"><i data-icon="arrow-up-right"></i>Send text</button>
              </div>
              <div id="rmOutbox"></div>
            </div>
          </section>
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="download"></i></span>
                <div><h3>Received from phones</h3><p>Phones send files and text with their Send tab. Turn this off to hide the tab both ways.</p></div>
              </div>
              <label class="switch" title="Allow sending files and text"><input id="rmFilesEnabled" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="card-body stack" id="rmReceived"></div>
          </section>
        </div>
        <div class="section rm-share-grid">
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="clipboard"></i></span>
                <div><h3>Shared clipboard</h3><p>The phone shows text and links you copied recently, and can send its own clipboard to this PC.</p></div>
              </div>
              <label class="switch" title="Share the clipboard with phones"><input id="rmClipShare" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="card-body stack" id="rmClip"></div>
          </section>
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="locate-fixed"></i></span>
                <div><h3>Find my PC</h3><p>From the phone: see if the PC is on, lock it, show a message on the screen, or ring it.</p></div>
              </div>
              <label class="switch" title="Find my PC on the phone"><input id="rmFindEnabled" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="card-body stack" id="rmFind"></div>
          </section>
        </div>
      </div>

      <div class="remote-pane hidden" data-pane="phones">
        <section class="section">
          <div class="section-head">
            <div><h3>Connected phones</h3><p class="section-sub">Devices that opened the remote recently.</p></div>
            <button class="btn btn-ghost small" id="remoteForget" type="button">${MK.icon('trash')}Clear list</button>
          </div>
          <div id="remoteClients" class="list"></div>
        </section>
      </div>`;

    el.querySelector('#remoteEnable').addEventListener('change', (e) => MK.send('remote.setEnabled', { enabled: e.target.checked }));
    el.querySelector('#remoteTunnel').addEventListener('change', (e) => {
      if (e.target.checked && state && !state.tunnel.pinSet) {
        e.target.checked = false;
        MK.toast('Set a PIN first. Phones that connect from outside must enter it.', 'error');
        const pin = q('#rmPinInput');
        if (pin) pin.focus();
        return;
      }
      if (e.target.checked) qrMode = 'tunnel';
      MK.send('remote.setTunnel', { enabled: e.target.checked });
    });
    el.querySelectorAll('#remoteTabs button').forEach((b) => b.addEventListener('click', () => showPane(b.dataset.pane)));
    el.querySelectorAll('#remoteQrMode button').forEach((b) => b.addEventListener('click', () => { qrMode = b.dataset.mode; render(); }));
    const savePort = () => MK.send('remote.setPort', { port: Number(el.querySelector('#remotePort').value) });
    el.querySelector('#remotePortSave').addEventListener('click', savePort);
    el.querySelector('#remotePort').addEventListener('keydown', (e) => { if (e.key === 'Enter') savePort(); });
    el.querySelector('#remoteForget').addEventListener('click', () => MK.send('remote.forgetClients'));
    el.querySelector('#rdShowAll').addEventListener('change', (e) => MK.send('remote.setDeckShowAll', { on: e.target.checked }));
    el.querySelector('#rdSize').addEventListener('change', (e) => changeSize(e.target.value));
    el.querySelector('#rmPowerEnabled').addEventListener('change', (e) => MK.send('remote.setPowerEnabled', { on: e.target.checked }));
    el.querySelector('#rmThisPcRefresh').addEventListener('click', () => { thisPc = null; renderThisPc(); MK.send('remote.wakeQuery'); });
    wireShare(el);
    showPane(pane);
    render();
  }

  function showPane(id) {
    pane = id;
    if (!root) return;
    root.querySelectorAll('#remoteTabs button').forEach((b) => b.classList.toggle('active', b.dataset.pane === id));
    root.querySelectorAll('.remote-pane').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== id));
    if (id === 'deck') renderDeck();
    if (id === 'power' && !thisPc) MK.send('remote.wakeQuery');
    if (id === 'share') MK.send('remote.shareGet');
  }

  /* ============================================================
     Connect pane
     ============================================================ */

  function render() {
    if (!root || !state) return;
    const s = state;
    const t = s.tunnel || {};
    root.querySelector('#remoteEnable').checked = s.enabled;
    root.querySelector('#remoteTunnel').checked = t.enabled;
    const cardIcon = root.querySelector('.remote-anywhere .card-icon');
    const wantIcon = t.provider === 'devtunnels' ? 'globe-lock' : 'cloud';
    if (cardIcon && cardIcon.dataset.rmIcon !== wantIcon) {
      cardIcon.innerHTML = MK.icon(wantIcon);
      cardIcon.dataset.rmIcon = wantIcon;
      cardIcon.classList.toggle('rm-cloud', wantIcon === 'cloud');
    }
    const status = root.querySelector('#remoteStatus');
    const live = clients.filter((c) => c.live).length;
    const liveText = live === 0 ? 'No phone connected.' : live === 1 ? '1 phone connected.' : live + ' phones connected.';
    const tunnelText = t.enabled ? (t.state === 'running' ? ' Reachable from anywhere.' : ' Access from anywhere: ' + tunnelStateText(t) + '.') : '';
    if (s.running) {
      status.className = 'status-line ok';
      status.innerHTML = MK.icon('circle-check') + `<span>Running on port ${s.port}${s.bindAddress ? ' (' + esc(s.bindAddress) + ' only)' : ''}. ${liveText}${esc(tunnelText)}</span>`;
    } else if (s.error) {
      status.className = 'status-line err';
      status.innerHTML = MK.icon('circle-alert') + `<span>${esc(s.error)}</span>`;
    } else if (t.enabled) {
      status.className = 'status-line ok';
      status.innerHTML = MK.icon('globe') + `<span>Home network access is off. ${liveText}${esc(tunnelText)}</span>`;
    } else {
      status.className = 'status-line';
      status.innerHTML = MK.icon('info') + '<span>Off. Nothing is listening on your network.</span>';
    }

    const anyOn = s.running || t.enabled;
    root.querySelector('#remoteIntro').classList.toggle('hidden', anyOn);
    root.querySelector('#remoteOn').classList.toggle('hidden', !anyOn);
    root.querySelector('#remoteAccessCard').classList.toggle('hidden', !s.running);
    root.querySelector('#remoteOn').classList.toggle('single', !s.running);
    if (!s.running && t.enabled) qrMode = 'tunnel';
    if (!t.enabled && qrMode === 'tunnel') qrMode = 'lan';
    if (anyOn) renderConnect();
    if (s.running) {
      const port = root.querySelector('#remotePort');
      if (document.activeElement !== port) port.value = s.port;
      renderNetwork();
      renderFirewall();
    }
    renderAnywhere();
    renderClients();
    renderFilter();
    root.querySelector('#rdShowAll').checked = s.deckShowAll;
    renderPower();
    renderWake();
    renderShare();
  }

  function tunnelStateText(t) {
    const dev = t.provider === 'devtunnels';
    const tool = dev ? 'the Dev Tunnels tool' : 'cloudflared';
    switch (t.state) {
      case 'downloading': return `downloading ${tool} ${Math.round((t.progress || 0) * 100)}%`;
      case 'verifying': return `checking the ${dev ? 'Dev Tunnels tool' : 'cloudflared'} signature`;
      case 'notdownloaded': return 'the Dev Tunnels tool is not downloaded';
      case 'checking': return 'checking the Dev Tunnels sign-in';
      case 'signedout': return 'waiting for the Dev Tunnels sign-in';
      case 'preparing': return 'preparing your tunnel';
      case 'starting': return 'starting the tunnel';
      case 'connecting':
        if (dev) return 'connecting to Microsoft Dev Tunnels';
        return t.host ? 'connecting to Cloudflare' : 'getting a link from Cloudflare';
      case 'running': return 'online';
      case 'restarting': return 'reconnecting';
      case 'error': return 'stopped after an error';
      default: return 'off';
    }
  }

  function renderConnect() {
    const s = state;
    const t = s.tunnel || {};
    root.querySelectorAll('#remoteQrMode button').forEach((b) => {
      b.classList.toggle('active', b.dataset.mode === qrMode);
      b.disabled = b.dataset.mode === 'lan' ? !s.running : !t.enabled;
    });
    const side = root.querySelector('#remoteConnectSide');
    const qr = root.querySelector('#remoteQr');
    const box = root.querySelector('#remoteQrBox');
    const sub = root.querySelector('#remoteConnectSub');

    if (qrMode === 'tunnel') {
      sub.textContent = 'Works on mobile data and other Wi-Fi networks. The phone asks for your PIN once.';
      const ready = Boolean(t.qr);
      box.classList.toggle('waiting', !ready);
      if (ready && qr.getAttribute('src') !== t.qr) qr.src = t.qr;
      if (!ready) qr.removeAttribute('src');
      side.innerHTML = ready ? `
        <div class="field"><span>Internet link</span>
          <div class="remote-url"><span class="mono" title="${esc(t.url)}">${esc(t.url)}</span>
            <button class="btn btn-ghost small" id="remoteCopyTunnel" type="button">${MK.icon('copy')}Copy</button>
          </div>
          <p class="hint">Contains your private access code. Phones also need the PIN.</p>
        </div>
        ${t.stable ? `
        <div class="remote-note ok">${MK.icon('link')}<div><strong>This link stays the same</strong><span>Dev Tunnels keeps this address when the app or the PC restarts. Scan it once; you can add it to the phone's home screen.</span></div></div>
        <div class="remote-note">${MK.icon('mouse-pointer-click')}<div><strong>The first time, tap Continue</strong><span>The first time, your phone shows a Microsoft page about dev tunnels: tap Continue. Then the remote asks for your PIN.</span></div></div>`
        : `<div class="remote-note warn">${MK.icon('refresh-cw')}<div><strong>This link changes</strong><span>Cloudflare gives a new link each time the app or the tunnel restarts. Scan the QR code again after that.</span></div></div>`}`
        : `<div class="rm-waiting">${t.state === 'error' ? MK.icon('circle-alert') : t.state === 'signedout' || t.state === 'notdownloaded' ? MK.icon('log-in') : '<span class="spinner"></span>'}<div><strong>${esc(t.state === 'error' ? 'The tunnel is not running' : t.state === 'signedout' ? 'Sign in to Dev Tunnels first' : t.state === 'notdownloaded' ? 'Download Dev Tunnels first' : 'Preparing the internet link')}</strong><span>${esc(t.state === 'error' ? (t.error || 'See below.') : t.state === 'signedout' ? 'Use the sign-in buttons under Access from anywhere. The link appears here afterwards.' : t.state === 'notdownloaded' ? 'Use the download button under Access from anywhere.' : tunnelStateText(t).replace(/^./, (c) => c.toUpperCase()) + '…')}</span>${t.stable && t.dev && t.dev.lastUrl ? `<span>Your link stays <span class="mono">${esc(t.dev.lastUrl.replace('https://', ''))}</span></span>` : ''}</div></div>`;
      const copy = side.querySelector('#remoteCopyTunnel');
      if (copy) copy.addEventListener('click', () => MK.send('remote.copy', { text: t.url }));
      return;
    }

    sub.textContent = 'Scan with the phone camera. The phone must be on the same network.';
    box.classList.remove('waiting');
    if (s.qr && qr.getAttribute('src') !== s.qr) qr.src = s.qr;
    const options = s.bindAddress
      ? [{ ip: s.bindAddress, adapter: 'only address the remote listens on', kind: 'other' }]
      : s.addresses.length ? s.addresses : [{ ip: s.selectedIp, adapter: '', kind: 'other' }];
    side.innerHTML = `
      <label class="field"><span>Network address</span>
        <select id="remoteIp" class="select" ${s.bindAddress || options.length < 2 ? 'disabled' : ''}>
          ${options.map((a) => {
            const label = `${a.ip}${a.adapter ? ' · ' + a.adapter : ''}${a.network ? ' (' + a.network + ')' : ''}`;
            return `<option value="${esc(a.ip)}" ${a.ip === s.selectedIp ? 'selected' : ''}>${esc(label)}</option>`;
          }).join('')}
        </select>
      </label>
      <div class="field"><span>Link</span>
        <div class="remote-url"><span id="remoteUrl" class="mono" title="${esc(s.url)}">${esc(s.url)}</span>
          <button class="btn btn-ghost small" id="remoteCopy" type="button">${MK.icon('copy')}Copy</button>
        </div>
        <p class="hint">The link contains a private access code. Only share it with your own devices.</p>
      </div>
      <div class="row">
        <button class="btn btn-ghost small btn-danger" id="remoteRegen" type="button">${MK.icon('key-round')}New access code</button>
      </div>`;
    side.querySelector('#remoteIp').addEventListener('change', (e) => MK.send('remote.selectIp', { ip: e.target.value }));
    side.querySelector('#remoteCopy').addEventListener('click', () => MK.send('remote.copy', { text: s.url }));
    side.querySelector('#remoteRegen').addEventListener('click', () => {
      if (confirm('Create a new access code? Phones using the old link are disconnected and need to scan again. Phones signed in from outside are signed out.')) MK.send('remote.regenerate');
    });
  }

  function renderNetwork() {
    const s = state;
    const el = root.querySelector('#remoteNetwork');
    const p = (s.network && s.network.profile) || '';
    const name = (s.network && s.network.name) || '';
    if (!p) {
      el.innerHTML = '';
      return;
    }
    if (p === 'Public') {
      el.innerHTML = `
        <div class="remote-note warn">${MK.icon('triangle-alert')}<div><strong>${esc(name || 'This network')} is set to Public</strong>
        <span>Windows blocks incoming connections on public networks, so phones can't connect. If this is your home network, set it to Private in Settings → Network &amp; internet → ${esc(name || 'your network')} → Network profile type.</span></div></div>`;
    } else {
      el.innerHTML = `<div class="remote-note ok">${MK.icon('wifi')}<div><strong>${esc(name || 'Network')}</strong><span>${p === 'DomainAuthenticated' ? 'Domain network: the firewall rule below applies to private networks only, your IT policy may block phones.' : 'Private network.'}</span></div></div>`;
    }
  }

  function renderFirewall() {
    const s = state;
    const f = s.firewall || {};
    const el = root.querySelector('#remoteFirewall');
    let html = '';
    if (!f.checked) {
      html = `<div class="status-line"><span class="spinner"></span><span>Checking Windows Firewall…</span></div>`;
    } else if (f.exists && f.matches) {
      html = `<div class="remote-note ok">${MK.icon('shield-check')}<div><strong>Allowed through Windows Firewall</strong>
        <span>Rule “${esc(f.ruleName)}”: port ${s.port}, devices on your local network only, private networks only.</span></div></div>`;
      if (s.elevated) html += `<button class="btn btn-ghost small btn-danger" id="remoteFwRemove" type="button">${MK.icon('trash')}Remove rule</button>`;
    } else {
      const stale = f.exists && !f.matches;
      html = `<div class="remote-note">${MK.icon('shield')}<div><strong>${stale ? `The firewall rule is for port ${f.port}` : 'Not allowed through Windows Firewall yet'}</strong>
        <span>Windows may block phones until a rule allows port ${s.port}. The rule only accepts devices on your local network, on private networks.</span></div></div>`;
      html += s.elevated
        ? `<button class="btn btn-primary small" id="remoteFwAdd" type="button">${MK.icon('shield-check')}Allow through Windows Firewall</button>`
        : `<div class="status-line">${MK.icon('circle-alert')}<span>Adding the rule needs administrator rights. The installed app runs as administrator; this copy doesn't.</span></div>`;
    }
    el.innerHTML = html;
    const add = el.querySelector('#remoteFwAdd');
    if (add) add.addEventListener('click', () => { add.disabled = true; MK.send('remote.firewallAdd'); });
    const remove = el.querySelector('#remoteFwRemove');
    if (remove) remove.addEventListener('click', () => { remove.disabled = true; MK.send('remote.firewallRemove'); });
  }

  /* ---------- access from anywhere ---------- */

  function renderAnywhere() {
    const t = state.tunnel || {};
    const el = root.querySelector('#remoteAnywhere');
    if (el.contains(document.activeElement) && document.activeElement.id === 'rmPinInput') {
      // Don't wipe the PIN the user is typing; refresh the rest on the next update.
      renderProvider();
      renderDevAccount();
      renderTunnelStatus();
      return;
    }
    const dev = t.provider === 'devtunnels';
    const pinBlock = t.pinSet && !pinEditing
      ? `<div class="rm-pin-set"><span class="badge ok">${MK.icon('lock-keyhole')}PIN set</span>
           <button class="btn btn-ghost small" id="rmPinChange" type="button">Change PIN</button>
           <button class="btn btn-ghost small btn-danger" id="rmPinClear" type="button">Remove</button></div>`
      : `<div class="path-row">
           <input id="rmPinInput" class="text-input rm-pin" type="password" inputmode="numeric" maxlength="12" autocomplete="new-password" placeholder="6 to 12 digits" />
           <button class="btn btn-primary small" id="rmPinSave" type="button">${MK.icon('lock-keyhole')}${t.pinSet ? 'Save new PIN' : 'Set PIN'}</button>
           ${t.pinSet ? '<button class="btn btn-ghost small" id="rmPinCancel" type="button">Cancel</button>' : ''}
         </div>
         <p class="hint">Phones that connect through the internet must enter this PIN once. Changing it signs them all out.</p>`;
    const sessions = t.sessions || [];
    el.innerHTML = `
      <div class="rm-anywhere">
        <div class="stack">
          <div class="field"><span>Connection</span><div id="rmProvider" class="stack rm-provider-wrap"></div></div>
          <div class="field"><span>PIN for phones outside your home</span>${pinBlock}</div>
          <div id="rmDevAccount" class="stack"></div>
          <div id="rmTunnelStatus" class="stack"></div>
          <label class="row rm-check"><span class="switch"><input id="rmNotify" type="checkbox" ${t.notify ? 'checked' : ''} /><span class="slider"></span></span><span>Notify me on this PC when a phone connects from outside</span></label>
        </div>
        <div class="rm-facts">
          ${dev ? `
          <div class="rm-fact">${MK.icon('link')}<div><strong>The link stays the same</strong><span>Dev Tunnels keeps one address for this PC. Scan the QR code once; it keeps working after restarts.</span></div></div>
          <div class="rm-fact">${MK.icon('mouse-pointer-click')}<div><strong>Microsoft's Continue page</strong><span>The first time, your phone shows a Microsoft page: tap Continue. It protects against phishing and appears once per phone browser.</span></div></div>
          <div class="rm-fact">${MK.icon('user-round')}<div><strong>One-time sign-in</strong><span>Dev Tunnels needs a free GitHub or Microsoft account on this PC. Phones never sign in to it; they only need your PIN.</span></div></div>`
          : `
          <div class="rm-fact">${MK.icon('refresh-cw')}<div><strong>The link changes</strong><span>Each time the app or the tunnel restarts, Cloudflare gives a new link. Scan the QR code again.</span></div></div>`}
          <div class="rm-fact">${MK.icon('power')}<div><strong>Only while the PC is on</strong><span>Nothing works while the PC is off or asleep. The remote can't wake it.</span></div></div>
          <div class="rm-fact">${MK.icon('shield-check')}<div><strong>How it is protected</strong><span>Private link code plus your PIN; then a sign-in that lasts 30 days unless you sign it out below. Wrong PINs lock out after 5 tries. Traffic is encrypted to ${dev ? 'Microsoft' : 'Cloudflare'}, which relays it.</span></div></div>
        </div>
      </div>
      <div class="rm-sessions">
        <div class="row-between rm-sessions-head">
          <div><strong>Signed in from outside</strong><span>${sessions.length === 0 ? 'No phone yet.' : sessions.length === 1 ? '1 phone' : sessions.length + ' phones'}</span></div>
          <button class="btn btn-ghost small btn-danger" id="rmSignOutAll" type="button" ${sessions.length ? '' : 'disabled'}>${MK.icon('log-out')}Sign out all</button>
        </div>
        ${sessions.length ? `<div class="list">${sessions.map((x) => `
          <div class="list-row">
            <span class="list-icon">${MK.icon('globe')}</span>
            <div class="list-main"><strong>${esc(x.device)}<em class="remote-ip mono">${esc(x.ip)}</em></strong><span title="${esc(x.userAgent)}">Signed in ${esc(new Date(x.created).toLocaleDateString())} · last seen ${esc(ago(x.lastSeen))} · expires ${esc(new Date(x.expires).toLocaleDateString())}</span></div>
            <button class="btn btn-ghost small" data-revoke="${esc(x.id)}" type="button">Sign out</button>
          </div>`).join('')}</div>` : ''}
      </div>`;
    renderProvider();
    renderDevAccount();
    renderTunnelStatus();
    const save = el.querySelector('#rmPinSave');
    if (save) {
      const input = el.querySelector('#rmPinInput');
      const submit = () => {
        const pin = input.value.trim();
        if (!/^\d{6,12}$/.test(pin)) { MK.toast('Use 6 to 12 digits.', 'error'); return; }
        MK.send('remote.setPin', { pin });
        input.value = '';
        pinEditing = false;
      };
      save.addEventListener('click', submit);
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter') submit(); });
    }
    const change = el.querySelector('#rmPinChange');
    if (change) change.addEventListener('click', () => { pinEditing = true; renderAnywhere(); const i = q('#rmPinInput'); if (i) i.focus(); });
    const cancel = el.querySelector('#rmPinCancel');
    if (cancel) cancel.addEventListener('click', () => { pinEditing = false; renderAnywhere(); });
    const clear = el.querySelector('#rmPinClear');
    if (clear) clear.addEventListener('click', () => {
      if (confirm('Remove the PIN? Access from anywhere is turned off and every phone outside is signed out.')) MK.send('remote.clearPin');
    });
    el.querySelector('#rmNotify').addEventListener('change', (e) => MK.send('remote.setNotifyRemote', { on: e.target.checked }));
    el.querySelector('#rmSignOutAll').addEventListener('click', () => {
      if (confirm('Sign out every phone connected from outside? They need the PIN again.')) MK.send('remote.revokeAllSessions');
    });
    el.querySelectorAll('[data-revoke]').forEach((b) => b.addEventListener('click', () => MK.send('remote.revokeSession', { id: b.dataset.revoke })));
  }

  const cap = (s) => s.replace(/^./, (c) => c.toUpperCase());
  const note = (kind, icon, title, body, extra = '') =>
    `<div class="remote-note ${kind}">${MK.icon(icon)}<div class="rm-note-body"><strong>${title}</strong>${body ? `<span>${body}</span>` : ''}${extra}</div></div>`;

  /** Which tunnel provider: Dev Tunnels or Cloudflare, plus the result of the port 7844 check. */
  function renderProvider() {
    const t = state.tunnel || {};
    const el = q('#rmProvider');
    if (!el) return;
    const r = t.reach || {};
    const dev = t.provider === 'devtunnels';
    const blocked = r.state === 'blocked' || (t.cloudflareBlocked && !dev);
    const checking = r.state === 'checking' || (r.state === 'unknown' && !t.providerDecided);
    const opt = (id, icon, title, sub, badge) => `
      <button type="button" class="rm-provider-opt ${t.provider === id ? 'active' : ''}" data-provider="${id}" role="radio" aria-checked="${t.provider === id}">
        <span class="rm-provider-ic">${MK.icon(icon)}</span>
        <span class="rm-provider-text"><strong>${title}${badge ? ` <em class="badge ${badge[0]}">${badge[1]}</em>` : ''}</strong><span>${sub}</span></span>
        <span class="rm-provider-dot"></span>
      </button>`;
    let reach;
    if (checking) {
      reach = `<div class="status-line"><span class="spinner"></span><span>Checking whether this network lets Cloudflare through…</span></div>`;
    } else if (blocked) {
      reach = note('warn', 'triangle-alert', 'Cloudflare is blocked on this network — use Dev Tunnels',
        esc((r.detail || 'cloudflared could not reach Cloudflare on port 7844.') + ' Dev Tunnels only needs the normal HTTPS port 443.'),
        dev ? '' : `<div class="row rm-actions"><button class="btn btn-primary small" id="rmUseDev" type="button">${MK.icon('globe-lock')}Use Dev Tunnels</button></div>`);
    } else if (r.state === 'open') {
      reach = `<div class="status-line ok rm-reach-line">${MK.icon('circle-check')}<span>Cloudflare's tunnel port (7844) is reachable from this network.</span></div>`;
    } else if (r.state === 'offline') {
      reach = `<div class="status-line rm-reach-line">${MK.icon('circle-alert')}<span>${esc(r.detail || 'Could not check the network.')}</span></div>`;
    } else {
      reach = '';
    }
    el.innerHTML = `
      <div class="rm-provider" role="radiogroup" aria-label="Connection">
        ${opt('devtunnels', 'globe-lock', 'Microsoft Dev Tunnels', 'Works over HTTPS (port 443). One-time sign-in; the link stays the same.', blocked ? ['ok', 'Recommended'] : null)}
        ${opt('cloudflare', 'cloud', 'Cloudflare quick tunnel', 'No account. Needs outbound port 7844; a new link on every start.', blocked ? ['warn', 'Blocked here'] : null)}
      </div>
      <div class="rm-reach">${reach}${checking ? '' : `<button class="btn btn-ghost small" id="rmReachAgain" type="button">${MK.icon('refresh-cw')}Check again</button>`}</div>`;
    el.querySelectorAll('[data-provider]').forEach((b) => b.addEventListener('click', () => {
      if (b.dataset.provider === t.provider && t.providerChosen) return;
      MK.send('remote.setTunnelProvider', { provider: b.dataset.provider });
    }));
    const useDev = el.querySelector('#rmUseDev');
    if (useDev) useDev.addEventListener('click', () => MK.send('remote.setTunnelProvider', { provider: 'devtunnels' }));
    const again = el.querySelector('#rmReachAgain');
    if (again) again.addEventListener('click', () => MK.send('remote.checkNetwork'));
  }

  /** Dev Tunnels tool + account: not downloaded, downloading, signed out, device code sign-in, signed in. */
  function renderDevAccount() {
    const t = state.tunnel || {};
    const d = t.dev || {};
    const el = q('#rmDevAccount');
    if (!el) return;
    if (t.provider !== 'devtunnels') {
      el.innerHTML = '';
      return;
    }
    const login = d.login || {};
    const kind = login.kind === 'github' ? 'GitHub' : 'Microsoft';
    const signInButtons = `
      <div class="row rm-actions">
        <button class="btn btn-primary small" data-login="github" type="button">${MK.icon('github')}Sign in with GitHub</button>
        <button class="btn btn-ghost small" data-login="microsoft" type="button">${MK.icon('user-round')}Sign in with Microsoft</button>
      </div>`;
    let html;
    if (t.enabled && (t.state === 'downloading' || t.state === 'verifying') && login.state !== 'waiting') {
      html = ''; // The status below shows the download.
    } else if (d.toolState === 'downloading' || d.toolState === 'verifying') {
      const pct = Math.round((d.progress || 0) * 100);
      html = note('', 'download', d.toolState === 'verifying' ? 'Checking the signature of the Dev Tunnels tool…' : `Downloading the Dev Tunnels tool from Microsoft… ${pct}%`, '',
        `<div class="meter rm-meter"><span style="width:${d.toolState === 'verifying' ? 100 : pct}%"></span></div>`);
    } else if (login.state === 'starting' || login.state === 'finishing') {
      html = `<div class="rm-waiting"><span class="spinner"></span><div><strong>${login.state === 'starting' ? 'Starting the sign-in…' : 'Finishing the sign-in…'}</strong><span>${kind} account, with a device code.</span></div></div>`;
      if (login.state === 'starting') html += `<div class="row rm-actions"><button class="btn btn-ghost small" id="rmDevCancel" type="button">${MK.icon('x')}Cancel</button></div>`;
    } else if (login.state === 'waiting') {
      html = `
        <div class="rm-device">
          <div class="rm-device-head">${MK.icon('log-in')}<div><strong>Sign in with your ${kind} account</strong><span>Open the sign-in page on this PC or any other device, enter this code and approve. This view updates by itself.</span></div></div>
          <div class="rm-device-code">
            <span class="mono" id="rmDevCode">${esc(login.code)}</span>
            <button class="btn btn-ghost small" id="rmDevCopy" type="button">${MK.icon('copy')}Copy code</button>
          </div>
          <div class="rm-device-url mono">${esc(login.url)}</div>
          <div class="row rm-actions">
            <button class="btn btn-primary small" id="rmDevOpen" type="button">${MK.icon('external-link')}Open sign-in page</button>
            <button class="btn btn-ghost small" id="rmDevCancel" type="button">${MK.icon('x')}Cancel</button>
          </div>
          <div class="status-line"><span class="spinner"></span><span>Waiting for you to finish signing in. The code is valid for about 15 minutes.</span></div>
        </div>`;
    } else if (!d.downloaded && t.enabled && t.state === 'notdownloaded' && !d.toolError) {
      html = ''; // The status below offers the download.
    } else if (!d.downloaded) {
      html = note(d.toolError ? 'bad' : '', d.toolError ? 'circle-alert' : 'download', d.toolError ? 'The Dev Tunnels tool could not be downloaded' : 'Dev Tunnels tool not downloaded',
        esc(d.toolError ? d.toolError + ' ' : '') + "Microsoft's devtunnel tool (about 23 MB) is downloaded from Microsoft when you sign in or turn this on. Its digital signature is checked before every start.",
        signInButtons);
    } else if (d.accountChecking && !d.loggedIn) {
      html = `<div class="status-line"><span class="spinner"></span><span>Checking the Dev Tunnels sign-in…</span></div>`;
    } else if (!d.accountChecked) {
      // The check could not run (see the status below): offer to retry instead of spinning.
      html = `<div class="row rm-actions"><span class="status-line">${MK.icon('circle-alert')}<span>The Dev Tunnels sign-in could not be checked.</span></span>
        <button class="btn btn-ghost small" id="rmDevRecheck" type="button">${MK.icon('refresh-cw')}Check again</button></div>`;
    } else if (!d.loggedIn) {
      html = login.state === 'error'
        ? note('bad', 'circle-alert', 'The sign-in did not finish', esc(login.error || 'Try again.'), signInButtons)
        : note('', 'log-in', 'Sign in to Dev Tunnels once', 'Dev Tunnels needs a free GitHub or Microsoft account. You sign in with a short code; this PC remembers it.', signInButtons);
    } else {
      html = `
        <div class="rm-account">
          <span class="rm-account-ic">${MK.icon('user-round')}</span>
          <div class="rm-account-main"><strong>Signed in to Dev Tunnels${d.account ? ' as ' + esc(d.account) : ''}</strong>
            <span>${d.accountProvider ? esc(d.accountProvider) + ' account' : 'Account'}${d.tunnelId ? ` · tunnel <span class="mono">${esc(d.tunnelId)}</span>` : ' · the tunnel is created when you turn this on'}</span></div>
          <div class="row rm-account-actions">
            <button class="btn btn-ghost small" id="rmDevLogout" type="button" ${d.operation ? 'disabled' : ''}>${MK.icon('log-out')}${d.operation === 'signingout' ? 'Signing out…' : 'Sign out'}</button>
            ${d.tunnelId ? `<button class="btn btn-ghost small btn-danger" id="rmDevDelete" type="button" ${t.enabled || d.operation ? 'disabled' : ''} title="${t.enabled ? 'Turn off access from anywhere first' : 'Delete the tunnel at Microsoft'}">${MK.icon('trash')}${d.operation === 'deleting' ? 'Deleting…' : 'Delete tunnel'}</button>` : ''}
            ${d.tunnelId && t.enabled ? '<span class="rm-account-hint">Turn off access from anywhere to delete the tunnel.</span>' : ''}
          </div>
        </div>`;
    }
    el.innerHTML = html;
    el.querySelectorAll('[data-login]').forEach((b) => b.addEventListener('click', () => MK.send('remote.devLogin', { github: b.dataset.login === 'github' })));
    const on = (id, fn) => { const b = el.querySelector(id); if (b) b.addEventListener('click', fn); };
    on('#rmDevCancel', () => MK.send('remote.devLoginCancel'));
    on('#rmDevRecheck', () => MK.send('remote.devRefreshAccount'));
    on('#rmDevOpen', () => MK.send('remote.devOpenLogin'));
    on('#rmDevCopy', () => MK.send('remote.devCopyCode'));
    on('#rmDevLogout', () => {
      if (confirm('Sign out of Dev Tunnels on this PC? Access from anywhere stops until you sign in again. Your tunnel and its link are kept.')) MK.send('remote.devLogout');
    });
    on('#rmDevDelete', () => {
      if (confirm(`Delete the tunnel ${d.tunnelId}? Its link stops working. Turning access from anywhere on again creates a new link, and phones need to scan the new QR code.`)) MK.send('remote.devDeleteTunnel');
    });
  }

  function logTail(t) {
    const lines = t.logTail || [];
    if (!lines.length) return '';
    return `<div class="rm-log"><div class="rm-log-head">${MK.icon('scroll-text')}<span>Last lines of remote-tunnel.log</span></div><pre>${esc(lines.join('\n'))}</pre></div>`;
  }

  function renderTunnelStatus() {
    const t = state.tunnel || {};
    const el = root.querySelector('#rmTunnelStatus');
    if (!el) return;
    const dev = t.provider === 'devtunnels';
    const service = dev ? 'Dev Tunnels' : 'Cloudflare';
    const toolName = dev ? 'devtunnel' : 'cloudflared';
    let html = '';
    if (!t.enabled) {
      html = note('', dev ? 'globe-lock' : 'cloud', 'Off', (t.pinSet ? 'Turn on the switch above.' : 'Set a PIN, then turn on the switch above.') + (dev
        ? ' Your phone link stays the same each time you turn this on.'
        : " The first time, Cloudflare's cloudflared tool (about 60 MB) is downloaded from its official GitHub release and its digital signature is checked."));
      const removes = [];
      if (t.cloudflareDownloaded) removes.push(`<button class="btn btn-ghost small btn-danger" data-remove="cloudflare" type="button">${MK.icon('trash')}Remove downloaded cloudflared</button>`);
      if (t.dev && t.dev.downloaded) removes.push(`<button class="btn btn-ghost small btn-danger" data-remove="devtunnels" type="button">${MK.icon('trash')}Remove downloaded devtunnel</button>`);
      if (removes.length) html += `<div class="row rm-actions">${removes.join('')}</div>`;
    } else if (t.state === 'notdownloaded') {
      html = note('warn', 'download', 'The Dev Tunnels tool is not downloaded',
        "Download Microsoft's devtunnel tool (about 23 MB) to continue. Its digital signature is checked before it runs.",
        `<div class="row rm-actions"><button class="btn btn-primary small" id="rmDevGet" type="button">${MK.icon('download')}Download Dev Tunnels</button></div>`);
    } else if (t.state === 'signedout') {
      html = note('', 'log-in', 'Waiting for the Dev Tunnels sign-in', 'Sign in above. The tunnel starts by itself afterwards.');
    } else if (t.state === 'connecting' && t.host && t.error) {
      html = note('warn', 'triangle-alert', `Waiting for ${service}: <span class="mono">${esc(t.host.replace('https://', ''))}</span>`, esc(t.error) + " Details: remote-tunnel.log in the app's data folder.", logTail(t));
    } else if (t.state === 'running' || (t.state === 'connecting' && t.host)) {
      html = note('ok', 'circle-check', `${t.state === 'running' ? 'Online' : 'Connecting…'}: <span class="mono">${esc(t.host.replace('https://', ''))}</span>`,
        (t.signer ? `${toolName} ${esc(t.version)}, signature verified (${esc(signerName(t.signer))}).` : '') + (dev ? ' This link stays the same.' : ''));
    } else if (t.state === 'error') {
      html = note('bad', 'circle-alert', 'The tunnel stopped', esc(t.error || 'Unknown error.') + " Turn the switch off and on to try again. Details: remote-tunnel.log in the app's data folder.", logTail(t));
    } else {
      const pct = Math.round((t.progress || 0) * 100);
      const body = t.state === 'downloading'
        ? `<div class="meter rm-meter"><span style="width:${pct}%"></span></div>`
        : `<span>${t.state === 'restarting' && t.error ? esc(t.error) : 'This takes a few seconds.'}</span>` + (t.state === 'restarting' ? logTail(t) : '');
      html = `<div class="remote-note">${MK.icon(t.state === 'downloading' ? 'download' : dev ? 'globe-lock' : 'cloud')}<div class="rm-note-body"><strong>${esc(cap(tunnelStateText(t)))}…</strong>${body}</div></div>`;
    }
    el.innerHTML = html;
    el.querySelectorAll('.rm-log pre').forEach((pre) => { pre.scrollTop = pre.scrollHeight; });
    el.querySelectorAll('[data-remove]').forEach((b) => b.addEventListener('click', () => MK.send('remote.removeTunnelTool', { provider: b.dataset.remove })));
    const get = el.querySelector('#rmDevGet');
    if (get) get.addEventListener('click', () => { get.disabled = true; MK.send('remote.setTunnel', { enabled: true }); });
  }

  function signerName(subject) {
    const m = /O="?([^",]+(?:, Inc\.)?)"?/.exec(subject || '');
    return m ? m[1] : subject;
  }

  /* ============================================================
     Button deck editor
     ============================================================ */

  function topPages() { return deck ? deck.pages.filter((p) => !p.folder) : []; }
  function pageById(id) { return deck ? deck.pages.find((p) => p.id === id) : null; }
  function currentPage() {
    const folder = ed.folders.length ? pageById(ed.folders[ed.folders.length - 1]) : null;
    if (folder) return folder;
    ed.folders = [];
    let page = pageById(ed.page);
    if (!page || page.folder) {
      page = topPages()[0] || null;
      ed.page = page ? page.id : '';
    }
    return page;
  }
  function allButtons() { return deck ? deck.pages.flatMap((p) => p.buttons) : []; }
  function selectedButton() { return allButtons().find((b) => b.id === ed.selected) || null; }
  const capacity = () => deck.cols * deck.rows;

  function scheduleSave() {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(saveNow, 350);
  }

  function saveNow() {
    clearTimeout(saveTimer);
    saveTimer = null;
    if (!deck) return;
    const icons = {};
    allButtons().forEach((b) => {
      if (b.icon && b.icon !== 'auto' && !b.icon.startsWith('img:') && window.MK_ICONS[b.icon]) icons[b.icon] = window.MK_ICONS[b.icon];
    });
    MK.send('remote.saveDeck', { deck, icons });
  }

  function changeSize(value) {
    const [cols, rows] = value.split('x').map(Number);
    if (!deck || !cols || !rows) return;
    const cap = cols * rows;
    const tooBig = deck.pages.find((p) => p.buttons.length > cap);
    if (tooBig) {
      MK.toast(`"${tooBig.name}" has ${tooBig.buttons.length} buttons, more than a ${cols} × ${rows} grid holds. Move some first.`, 'error');
      q('#rdSize').value = deck.cols + 'x' + deck.rows;
      return;
    }
    // Keep the order; buttons beyond the new size move up into free slots.
    deck.pages.forEach((p) => {
      p.buttons.sort((a, b) => a.slot - b.slot);
      const taken = new Set(p.buttons.filter((b) => b.slot < cap).map((b) => b.slot));
      p.buttons.filter((b) => b.slot >= cap).forEach((b) => {
        let s = 0;
        while (taken.has(s)) s++;
        b.slot = s;
        taken.add(s);
      });
    });
    deck.cols = cols;
    deck.rows = rows;
    scheduleSave();
    renderDeck();
  }

  function newPage(name, folder) {
    return { id: newId(), name, folder: Boolean(folder), buttons: [] };
  }

  function fillFromShortcuts() {
    const devices = MK.state.devices || [];
    const mainIds = new Set(devices.filter((d) => d.role === 'main').map((d) => d.hardwareId));
    const bindings = (MK.state.bindings || []).filter((b) => !mainIds.has(b.hardwareId));
    if (!deck) deck = { cols: 4, rows: 5, pages: [] };
    const cap = capacity();
    const groups = {};
    bindings.forEach((b) => { const c = b.category || 'general'; (groups[c] = groups[c] || []).push(b); });
    const order = Object.keys(groups).sort((a, b) => (a === 'general' ? -1 : b === 'general' ? 1 : a.localeCompare(b)));
    if (order.length === 0) {
      deck.pages.push(newPage('Main'));
    }
    order.forEach((cat) => {
      const items = groups[cat];
      for (let i = 0; i < items.length; i += cap) {
        const page = newPage(categoryName(cat) + (i ? ' ' + (i / cap + 1) : ''));
        items.slice(i, i + cap).forEach((b, slot) => page.buttons.push({ id: newId(), slot, label: '', icon: 'auto', color: '', kind: 'binding', bindingId: b.id, actionType: '', actionTarget: '', folderId: '', power: '', delay: 0 }));
        deck.pages.push(page);
      }
    });
    ed.page = topPages()[0].id;
    ed.folders = [];
    ed.selected = '';
    scheduleSave();
    renderDeck();
  }

  function renderDeck() {
    if (!root) return;
    const body = q('#rdBody');
    const size = q('#rdSize');
    if (!deck) {
      body.innerHTML = '<div class="status-line"><span class="spinner"></span><span>Loading…</span></div>';
      return;
    }
    size.innerHTML = (deckSizes.length ? deckSizes : [{ cols: 4, rows: 5 }]).map((s) => `<option value="${s.cols}x${s.rows}" ${s.cols === deck.cols && s.rows === deck.rows ? 'selected' : ''}>${s.cols} × ${s.rows}</option>`).join('');
    size.disabled = false;

    if (topPages().length === 0) {
      body.innerHTML = `
        <div class="rd-empty">
          <span class="rd-empty-icon">${MK.icon('layout-grid')}</span>
          <h4>No deck yet</h4>
          <p>Right now the phone shows all your shortcuts by category. Build a deck to choose exactly which buttons appear, on which page, in which order, with folders, power buttons and any action.</p>
          <div class="row">
            <button class="btn btn-primary" id="rdStart" type="button">${MK.icon('plus')}Start with an empty page</button>
            <button class="btn btn-ghost" id="rdFill" type="button">${MK.icon('keyboard')}Start from my shortcuts</button>
          </div>
        </div>`;
      body.querySelector('#rdStart').addEventListener('click', () => {
        const page = newPage('Main');
        deck.pages.push(page);
        ed.page = page.id;
        scheduleSave();
        renderDeck();
      });
      body.querySelector('#rdFill').addEventListener('click', fillFromShortcuts);
      return;
    }

    const page = currentPage();
    const inFolder = ed.folders.length > 0;
    const pages = topPages();
    const pageIndex = pages.indexOf(page);
    const parentName = inFolder ? (ed.folders.length > 1 ? pageById(ed.folders[ed.folders.length - 2]).name : pageById(ed.page).name) : '';

    body.innerHTML = `
      <div class="rd-pages">
        ${pages.map((p) => `<button class="rd-page ${p.id === ed.page ? 'active' : ''}" type="button" data-page="${esc(p.id)}">${esc(p.name)}<span>${p.buttons.length}</span></button>`).join('')}
        <button class="rd-page rd-add" type="button" id="rdAddPage" title="Add a page">${MK.icon('plus')}Page</button>
      </div>
      <div class="rd-toolbar">
        ${inFolder ? `<button class="btn btn-ghost small" id="rdBack" type="button">${MK.icon('chevron-left')}Back to ${esc(parentName)}</button><span class="badge accent">${MK.icon('folder')}Folder</span>` : ''}
        <input id="rdPageName" class="text-input rd-name" maxlength="40" value="${esc(page.name)}" aria-label="${inFolder ? 'Folder name' : 'Page name'}" />
        ${inFolder ? '' : `
          <button class="btn btn-ghost small icon-only" id="rdLeft" type="button" title="Move page left" ${pageIndex <= 0 ? 'disabled' : ''}>${MK.icon('chevron-left')}</button>
          <button class="btn btn-ghost small icon-only" id="rdRight" type="button" title="Move page right" ${pageIndex >= pages.length - 1 ? 'disabled' : ''}>${MK.icon('chevron-right')}</button>
          <button class="btn btn-ghost small btn-danger" id="rdDelPage" type="button">${MK.icon('trash')}Delete page</button>`}
      </div>
      <div class="rd-layout">
        <div class="rd-device">
          <div class="rd-grid" style="--cols:${deck.cols}" id="rdGrid">${gridHtml(page)}</div>
          <p class="hint rd-hint">Click an empty slot to add a button. Drag buttons to move or swap them.</p>
        </div>
        <div class="rd-inspector" id="rdInspector"></div>
      </div>`;

    body.querySelectorAll('[data-page]').forEach((b) => b.addEventListener('click', () => {
      ed.page = b.dataset.page;
      ed.folders = [];
      ed.selected = '';
      renderDeck();
    }));
    body.querySelector('#rdAddPage').addEventListener('click', () => {
      if (deck.pages.length >= 40) { MK.toast('Up to 40 pages and folders.', 'error'); return; }
      const p = newPage('Page ' + (pages.length + 1));
      deck.pages.push(p);
      ed.page = p.id;
      ed.folders = [];
      ed.selected = '';
      scheduleSave();
      renderDeck();
      const name = q('#rdPageName');
      if (name) { name.focus(); name.select(); }
    });
    const back = body.querySelector('#rdBack');
    if (back) back.addEventListener('click', () => { ed.folders.pop(); ed.selected = ''; renderDeck(); });
    body.querySelector('#rdPageName').addEventListener('input', (e) => {
      page.name = e.target.value.slice(0, 40);
      // Folder buttons without their own label show the folder name.
      const tabs = body.querySelectorAll(`[data-page="${page.id}"]`);
      tabs.forEach((t) => { t.firstChild.textContent = page.name; });
      scheduleSave();
    });
    body.querySelector('#rdPageName').addEventListener('change', () => { if (!page.name.trim()) { page.name = page.folder ? 'Folder' : 'Page'; renderDeck(); } });
    const move = (dir) => {
      const all = deck.pages;
      const i = all.indexOf(page);
      // Swap with the neighbouring top-level page (folders keep their place).
      let j = i + dir;
      while (j >= 0 && j < all.length && all[j].folder) j += dir;
      if (j < 0 || j >= all.length) return;
      [all[i], all[j]] = [all[j], all[i]];
      scheduleSave();
      renderDeck();
    };
    const left = body.querySelector('#rdLeft');
    if (left) left.addEventListener('click', () => move(-1));
    const right = body.querySelector('#rdRight');
    if (right) right.addEventListener('click', () => move(1));
    const del = body.querySelector('#rdDelPage');
    if (del) del.addEventListener('click', () => {
      if (page.buttons.length && !confirm(`Delete the page "${page.name}" and its ${page.buttons.length} button(s)?`)) return;
      removePage(page);
      ed.page = '';
      ed.selected = '';
      scheduleSave();
      renderDeck();
    });

    wireGrid(page);
    renderInspector();
  }

  function removePage(page) {
    page.buttons.filter((b) => b.kind === 'folder' && b.folderId).forEach((b) => { const f = pageById(b.folderId); if (f) removePage(f); });
    deck.pages = deck.pages.filter((p) => p !== page);
  }

  function buttonArt(b) {
    if (b.icon && b.icon.startsWith('img:')) return customIcons[b.icon] ? MK.img(customIcons[b.icon], 'image') : MK.icon('image');
    if (b.icon && b.icon !== 'auto' && window.MK_ICONS[b.icon]) return MK.icon(b.icon);
    switch (b.kind) {
      case 'binding': {
        const binding = (MK.state.bindings || []).find((x) => x.id === b.bindingId);
        return binding ? bindingArt(binding) : MK.icon('circle-alert');
      }
      case 'action': {
        const a = findAction(b.actionType, b.actionTarget);
        if (a && a.icon) return MK.icon(a.icon);
        const builtin = BUILTIN.find((x) => x.type === b.actionType);
        return MK.icon(builtin ? (b.actionType === 'media' ? ({ playpause: 'play-pause', next: 'skip-forward', prev: 'skip-back', volup: 'volume-2', voldown: 'volume-1', mute: 'volume-x', micmute: 'mic-off' }[b.actionTarget] || 'play-pause') : builtin.icon) : 'sparkles');
      }
      case 'folder': return MK.icon('folder');
      case 'power': return MK.icon((POWER[b.power] || POWER.lock).icon);
      default: return MK.icon('zap');
    }
  }

  function buttonLabel(b) {
    if (b.label) return b.label;
    switch (b.kind) {
      case 'binding': {
        const binding = (MK.state.bindings || []).find((x) => x.id === b.bindingId);
        return binding ? (binding.name || binding.action.label || binding.action.target) : 'Choose a shortcut';
      }
      case 'action': {
        const a = findAction(b.actionType, b.actionTarget);
        if (a) return a.label;
        if (b.actionType === 'media') return MEDIA[b.actionTarget] || 'Media';
        return b.actionTarget || b.actionType || 'Choose an action';
      }
      case 'folder': return (pageById(b.folderId) || {}).name || 'Folder';
      case 'power': return (POWER[b.power] || POWER.lock).label;
      default: return '';
    }
  }

  function gridHtml(page) {
    const bySlot = {};
    page.buttons.forEach((b) => { bySlot[b.slot] = b; });
    let html = '';
    for (let slot = 0; slot < capacity(); slot++) {
      const b = bySlot[slot];
      if (!b) {
        html += `<div class="rd-slot" data-slot="${slot}" title="Add a button">${MK.icon('plus')}</div>`;
        continue;
      }
      const color = /^#[0-9a-f]{6}$/i.test(b.color || '') ? b.color : '';
      html += `
        <div class="rd-slot filled" data-slot="${slot}">
          <div class="rd-btn kind-${esc(b.kind)} ${b.id === ed.selected ? 'selected' : ''} ${color ? 'colored' : ''}" draggable="true" data-id="${esc(b.id)}" ${color ? `style="--c:${color}"` : ''}>
            <span class="rd-art">${buttonArt(b)}</span>
            <span class="rd-label">${esc(buttonLabel(b))}</span>
            ${b.kind === 'folder' ? `<span class="rd-badge">${MK.icon('folder')}</span>` : ''}
            ${b.kind === 'power' && b.delay ? `<span class="rd-badge">${MK.icon('timer')}</span>` : ''}
          </div>
        </div>`;
    }
    return html;
  }

  function wireGrid(page) {
    const grid = q('#rdGrid');
    let dragId = '';
    grid.querySelectorAll('.rd-slot').forEach((slotEl) => {
      const slot = Number(slotEl.dataset.slot);
      slotEl.addEventListener('click', () => {
        const existing = page.buttons.find((b) => b.slot === slot);
        if (existing) {
          ed.selected = existing.id;
          ed.iconOpen = false;
        } else {
          const b = { id: newId(), slot, label: '', icon: 'auto', color: '', kind: 'binding', bindingId: '', actionType: '', actionTarget: '', folderId: '', power: 'lock', delay: 0 };
          page.buttons.push(b);
          ed.selected = b.id;
          ed.iconOpen = false;
          scheduleSave();
        }
        renderDeck();
      });
      slotEl.addEventListener('dragover', (e) => { if (dragId) { e.preventDefault(); slotEl.classList.add('drop'); } });
      slotEl.addEventListener('dragleave', () => slotEl.classList.remove('drop'));
      slotEl.addEventListener('drop', (e) => {
        e.preventDefault();
        slotEl.classList.remove('drop');
        const moving = page.buttons.find((b) => b.id === dragId);
        if (!moving || moving.slot === slot) return;
        const other = page.buttons.find((b) => b.slot === slot);
        if (other) other.slot = moving.slot;
        moving.slot = slot;
        ed.selected = moving.id;
        scheduleSave();
        renderDeck();
      });
    });
    grid.querySelectorAll('.rd-btn').forEach((btn) => {
      btn.addEventListener('dragstart', (e) => {
        dragId = btn.dataset.id;
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', dragId);
        btn.classList.add('dragging');
      });
      btn.addEventListener('dragend', () => { dragId = ''; btn.classList.remove('dragging'); });
      btn.addEventListener('dblclick', () => {
        const b = page.buttons.find((x) => x.id === btn.dataset.id);
        if (b && b.kind === 'folder' && b.folderId) { ed.folders.push(b.folderId); ed.selected = ''; renderDeck(); }
      });
    });
  }

  /* ---------- inspector ---------- */

  function renderInspector() {
    const el = q('#rdInspector');
    if (!el) return;
    const page = currentPage();
    const b = page && page.buttons.find((x) => x.id === ed.selected);
    if (!b) {
      el.innerHTML = `
        <div class="rd-inspector-empty">
          ${MK.icon('hand-tap')}
          <strong>Select a button</strong>
          <span>Click a button to edit it, or click an empty slot to add one. Buttons can run a shortcut, any action, open a folder or control power.</span>
        </div>`;
      return;
    }
    const kinds = [['binding', 'Shortcut', 'keyboard'], ['action', 'Action', 'sparkles'], ['folder', 'Folder', 'folder'], ['power', 'Power', 'power']];
    el.innerHTML = `
      <div class="rd-insp-head">
        <span class="rd-preview ${b.color ? 'colored' : ''}" ${b.color ? `style="--c:${b.color}"` : ''}>${buttonArt(b)}</span>
        <div><strong>${esc(buttonLabel(b))}</strong><span>Slot ${b.slot + 1} on "${esc(page.name)}"</span></div>
      </div>
      <div class="tabs-inline rd-kinds">${kinds.map(([k, label, ic]) => `<button type="button" data-kind="${k}" class="${b.kind === k ? 'active' : ''}">${MK.icon(ic)}${label}</button>`).join('')}</div>
      <label class="field"><span>Label</span><input id="rdLabel" class="text-input" maxlength="40" value="${esc(b.label)}" placeholder="${esc(buttonLabel(Object.assign({}, b, { label: '' })))}" /></label>
      <div id="rdKindFields" class="stack"></div>
      <div class="field"><span>Icon</span>
        <div class="row rd-icon-row">
          <button class="btn btn-ghost small ${b.icon === 'auto' ? 'active' : ''}" id="rdIconAuto" type="button">${MK.icon('wand')}Automatic</button>
          <button class="btn btn-ghost small ${ed.iconOpen ? 'active' : ''}" id="rdIconPick" type="button">${MK.icon('grid')}Choose icon</button>
          <button class="btn btn-ghost small" id="rdIconUpload" type="button">${MK.icon('upload')}Picture</button>
        </div>
        <div id="rdIconGrid" class="${ed.iconOpen ? '' : 'hidden'}"></div>
      </div>
      <div class="field"><span>Colour</span>
        <div class="rd-swatches">
          ${SWATCHES.map((c) => `<button type="button" class="rd-swatch ${c === (b.color || '') ? 'active' : ''} ${c ? '' : 'none'}" data-color="${c}" ${c ? `style="--c:${c}"` : ''} title="${c || 'Default'}">${c ? '' : MK.icon('ban')}</button>`).join('')}
          <label class="rd-swatch custom" title="Custom colour"><input type="color" id="rdColor" value="${esc(b.color || '#6c7bff')}" />${MK.icon('palette')}</label>
        </div>
      </div>
      <div class="row-between rd-insp-foot">
        ${b.kind === 'folder' && b.folderId ? `<button class="btn btn-ghost small" id="rdOpenFolder" type="button">${MK.icon('folder')}Open folder</button>` : '<span></span>'}
        <button class="btn btn-ghost small btn-danger" id="rdDelete" type="button">${MK.icon('trash')}Delete button</button>
      </div>`;

    el.querySelectorAll('.rd-kinds button').forEach((k) => k.addEventListener('click', () => setKind(b, k.dataset.kind)));
    el.querySelector('#rdLabel').addEventListener('input', (e) => {
      b.label = e.target.value.slice(0, 40);
      refreshButton(b);
      if (b.kind === 'folder') { const f = pageById(b.folderId); if (f && b.label.trim()) f.name = b.label.trim(); }
      scheduleSave();
    });
    el.querySelector('#rdIconAuto').addEventListener('click', () => { b.icon = 'auto'; ed.iconOpen = false; changed(b); });
    el.querySelector('#rdIconPick').addEventListener('click', () => { ed.iconOpen = !ed.iconOpen; renderInspector(); });
    el.querySelector('#rdIconUpload').addEventListener('click', () => MK.send('remote.pickIcon', { buttonId: b.id }));
    el.querySelectorAll('.rd-swatch[data-color]').forEach((s) => s.addEventListener('click', () => { b.color = s.dataset.color; changed(b); }));
    el.querySelector('#rdColor').addEventListener('change', (e) => { b.color = e.target.value; changed(b); });
    const open = el.querySelector('#rdOpenFolder');
    if (open) open.addEventListener('click', () => { ed.folders.push(b.folderId); ed.selected = ''; renderDeck(); });
    el.querySelector('#rdDelete').addEventListener('click', () => {
      if (b.kind === 'folder') {
        const f = pageById(b.folderId);
        if (f && f.buttons.length && !confirm(`Delete this folder and the ${f.buttons.length} button(s) inside?`)) return;
        if (f) removePage(f);
      }
      page.buttons = page.buttons.filter((x) => x !== b);
      ed.selected = '';
      scheduleSave();
      renderDeck();
    });
    renderKindFields(b);
    if (ed.iconOpen) renderIconGrid(b);
  }

  /** Redraws one button in the grid and the inspector header without losing input focus. */
  function refreshButton(b) {
    const tile = q(`.rd-btn[data-id="${b.id}"]`);
    if (tile) {
      tile.querySelector('.rd-label').textContent = buttonLabel(b);
      tile.querySelector('.rd-art').innerHTML = buttonArt(b);
      tile.classList.toggle('colored', Boolean(b.color));
      if (b.color) tile.style.setProperty('--c', b.color); else tile.style.removeProperty('--c');
    }
    const head = q('.rd-insp-head strong');
    if (head) head.textContent = buttonLabel(b);
    const preview = q('.rd-preview');
    if (preview) preview.innerHTML = buttonArt(b);
  }

  function changed(b) {
    scheduleSave();
    renderDeck();
    ed.selected = b.id;
  }

  function setKind(b, kind) {
    if (b.kind === kind) return;
    if (b.kind === 'folder' && b.folderId) {
      const f = pageById(b.folderId);
      if (f && f.buttons.length && !confirm('This folder has buttons. Remove the folder and its buttons?')) return;
      if (f) removePage(f);
      b.folderId = '';
    }
    b.kind = kind;
    if (kind === 'folder') {
      if (deck.pages.length >= 40) { MK.toast('Up to 40 pages and folders.', 'error'); b.kind = 'binding'; return; }
      const f = newPage(b.label || 'Folder', true);
      deck.pages.push(f);
      b.folderId = f.id;
    }
    if (kind === 'power' && !POWER[b.power]) b.power = 'lock';
    changed(b);
  }

  function renderKindFields(b) {
    const el = q('#rdKindFields');
    if (b.kind === 'binding') {
      const devices = MK.state.devices || [];
      const mainIds = new Set(devices.filter((d) => d.role === 'main').map((d) => d.hardwareId));
      const bindings = (MK.state.bindings || []).filter((x) => !mainIds.has(x.hardwareId));
      const groups = {};
      bindings.forEach((x) => { const c = x.category || 'general'; (groups[c] = groups[c] || []).push(x); });
      el.innerHTML = bindings.length === 0
        ? `<div class="remote-note">${MK.icon('info')}<div><strong>No shortcuts yet</strong><span>Add shortcuts on the Dashboard, or use an Action button instead.</span></div></div>`
        : `<label class="field"><span>Shortcut</span><select id="rdBinding" class="select">
            <option value="">Choose a shortcut…</option>
            ${Object.keys(groups).sort().map((c) => `<optgroup label="${esc(categoryName(c))}">${groups[c].map((x) => `<option value="${esc(x.id)}" ${x.id === b.bindingId ? 'selected' : ''}>${esc(x.name || x.action.label || x.action.target)} · ${esc(x.keyName || '')}</option>`).join('')}</optgroup>`).join('')}
          </select></label>
          <p class="hint">Runs the shortcut exactly like its key. The button uses the shortcut's name and icon unless you set your own.</p>`;
      const sel = el.querySelector('#rdBinding');
      if (sel) sel.addEventListener('change', () => { b.bindingId = sel.value; changed(b); });
      return;
    }
    if (b.kind === 'action') {
      const mods = moduleActions();
      const groups = {};
      mods.forEach((a) => { (groups[a.group || 'Other'] = groups[a.group || 'Other'] || []).push(a); });
      const builtin = BUILTIN.find((x) => x.type === b.actionType);
      const mod = mods.find((a) => a.type === b.actionType && a.target === b.actionTarget);
      const current = builtin ? 'b:' + b.actionType : mod ? 'm:' + b.actionType + '|' + b.actionTarget : (b.actionType || ed.customFor === b.id) ? 'custom' : '';
      el.innerHTML = `
        <label class="field"><span>Action</span><select id="rdAction" class="select">
          <option value="" ${current === '' ? 'selected' : ''}>Choose an action…</option>
          <optgroup label="Basic">${BUILTIN.map((x) => `<option value="b:${x.type}" ${current === 'b:' + x.type ? 'selected' : ''}>${esc(x.label)}</option>`).join('')}</optgroup>
          ${Object.keys(groups).sort().map((g) => `<optgroup label="${esc(g)}">${groups[g].map((a) => `<option value="m:${esc(a.type + '|' + a.target)}" ${current === 'm:' + a.type + '|' + a.target ? 'selected' : ''}>${esc(a.label)}</option>`).join('')}</optgroup>`).join('')}
          <optgroup label="Advanced"><option value="custom" ${current === 'custom' ? 'selected' : ''}>Type an action type and target…</option></optgroup>
        </select></label>
        <div id="rdActionTarget" class="stack"></div>`;
      el.querySelector('#rdAction').addEventListener('change', (e) => {
        const v = e.target.value;
        ed.customFor = v === 'custom' ? b.id : '';
        if (v.startsWith('b:')) { b.actionType = v.slice(2); b.actionTarget = b.actionType === 'media' ? 'playpause' : ''; }
        else if (v.startsWith('m:')) {
          const [type, target] = v.slice(2).split('|');
          b.actionType = type;
          b.actionTarget = target;
          const a = mods.find((x) => x.type === type && x.target === target);
          if (a && a.icon && b.icon === 'auto' && window.MK_ICONS[a.icon]) b.icon = a.icon;
          // The phone can't look up module labels: store the name with the button.
          if (a && !b.label) b.label = a.label.slice(0, 40);
        } else if (v === 'custom') { if (!b.actionType || BUILTIN.some((x) => x.type === b.actionType)) { b.actionType = ''; b.actionTarget = ''; } }
        else { b.actionType = ''; b.actionTarget = ''; }
        changed(b);
        if (v === 'custom') { const t = q('#rdType'); if (t) t.focus(); }
      });
      const target = el.querySelector('#rdActionTarget');
      if (builtin && b.actionType === 'media') {
        target.innerHTML = `<label class="field"><span>Key</span><select id="rdMedia" class="select">${Object.keys(MEDIA).map((k) => `<option value="${k}" ${k === b.actionTarget ? 'selected' : ''}>${MEDIA[k]}</option>`).join('')}</select></label>`;
        target.querySelector('#rdMedia').addEventListener('change', (e) => { b.actionTarget = e.target.value; changed(b); });
      } else if (builtin && b.actionType === 'sound') {
        const sounds = (MK.state.audio && MK.state.audio.config && MK.state.audio.config.soundboard && MK.state.audio.config.soundboard.sounds) || [];
        target.innerHTML = sounds.length
          ? `<label class="field"><span>Sound</span><select id="rdSound" class="select"><option value="">Choose a sound…</option>${sounds.map((s) => `<option value="${esc(s.id)}" ${s.id === b.actionTarget ? 'selected' : ''}>${esc(s.name)}</option>`).join('')}</select></label>`
          : '<p class="hint">Add sounds to the soundboard in Audio first (open the Audio view once so the list loads).</p>';
        const s = target.querySelector('#rdSound');
        if (s) s.addEventListener('change', (e) => { b.actionTarget = e.target.value; changed(b); });
      } else if (builtin) {
        target.innerHTML = `<label class="field"><span>${b.actionType === 'shortcut' ? 'Keys' : b.actionType === 'launch' ? 'Program' : 'Address or path'}</span><input id="rdTarget" class="text-input" maxlength="2000" value="${esc(b.actionTarget)}" placeholder="${esc(builtin.placeholder || '')}" /></label>`;
        bindTarget(b, target.querySelector('#rdTarget'));
      } else if (current === 'custom') {
        target.innerHTML = `
          <div class="grid-2">
            <label class="field"><span>Action type</span><input id="rdType" class="text-input mono" maxlength="40" value="${esc(b.actionType)}" placeholder="system.toggle" /></label>
            <label class="field"><span>Target</span><input id="rdTarget" class="text-input mono" maxlength="2000" value="${esc(b.actionTarget)}" placeholder="darkmode" /></label>
          </div>
          <p class="hint">Any macro action works, e.g. <span class="mono">games.gamemode</span> / <span class="mono">toggle</span>, <span class="mono">audioplus.ptt</span> / <span class="mono">default</span>, <span class="mono">remote.power</span> / <span class="mono">lock</span>.</p>`;
        const type = target.querySelector('#rdType');
        type.addEventListener('input', () => { b.actionType = type.value.trim().toLowerCase(); refreshButton(b); scheduleSave(); });
        bindTarget(b, target.querySelector('#rdTarget'));
      } else if (mod) {
        target.innerHTML = `<p class="hint">${esc(mod.description || (mod.group + ' action'))} <span class="mono">${esc(mod.type)} / ${esc(mod.target)}</span></p>`;
      }
      return;
    }
    if (b.kind === 'folder') {
      const f = pageById(b.folderId);
      el.innerHTML = `<div class="remote-note">${MK.icon('folder')}<div><strong>Folder with ${f ? f.buttons.length : 0} button(s)</strong><span>Opens a page of its own on the phone, with a Back button. Double-click the folder in the grid, or use "Open folder", to fill it.</span></div></div>`;
      return;
    }
    if (b.kind === 'power') {
      el.innerHTML = `
        <div class="grid-2">
          <label class="field"><span>Power action</span><select id="rdPower" class="select">${Object.keys(POWER).map((k) => `<option value="${k}" ${k === b.power ? 'selected' : ''}>${POWER[k].label}</option>`).join('')}</select></label>
          <label class="field"><span>Delay</span><select id="rdDelay" class="select" ${b.power === 'cancel' ? 'disabled' : ''}>${DELAYS.map(([s, l]) => `<option value="${s}" ${s === (b.delay || 0) ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
        </div>
        <p class="hint">The phone asks to hold the button to confirm. ${state && state.power && !state.power.enabled ? '<b>Power controls are turned off</b> in Power &amp; wake.' : ''}</p>`;
      el.querySelector('#rdPower').addEventListener('change', (e) => { b.power = e.target.value; if (b.power === 'cancel') b.delay = 0; changed(b); });
      el.querySelector('#rdDelay').addEventListener('change', (e) => { b.delay = Number(e.target.value); changed(b); });
    }
  }

  function bindTarget(b, input) {
    if (!input) return;
    input.addEventListener('input', () => { b.actionTarget = input.value; refreshButton(b); scheduleSave(); });
  }

  function renderIconGrid(b) {
    const el = q('#rdIconGrid');
    const names = Object.keys(window.MK_ICONS).sort();
    const term = ed.iconSearch.trim().toLowerCase();
    const shown = term ? names.filter((n) => n.includes(term)) : names;
    el.innerHTML = `
      <div class="rd-icon-search">${MK.icon('search')}<input id="rdIconSearch" class="text-input" placeholder="Search ${names.length} icons" value="${esc(ed.iconSearch)}" /></div>
      <div class="rd-icons">${shown.map((n) => `<button type="button" class="rd-icon ${n === b.icon ? 'active' : ''}" data-icon-name="${esc(n)}" title="${esc(n)}">${MK.icon(n)}</button>`).join('') || '<span class="hint">No icon matches.</span>'}</div>`;
    const search = el.querySelector('#rdIconSearch');
    search.addEventListener('input', () => {
      ed.iconSearch = search.value;
      renderIconGrid(b);
      const again = q('#rdIconSearch');
      again.focus();
      again.setSelectionRange(again.value.length, again.value.length);
    });
    el.querySelectorAll('.rd-icon').forEach((i) => i.addEventListener('click', () => { b.icon = i.dataset.iconName; changed(b); }));
  }

  /* ============================================================
     Power + wake panes
     ============================================================ */

  let pendingAt = 0;
  function renderPower() {
    if (!root || !state) return;
    const p = state.power || {};
    root.querySelector('#rmPowerEnabled').checked = p.enabled;
    const el = root.querySelector('#rmPower');
    const pending = p.pending && p.pending.action ? p.pending : null;
    pendingAt = performance.now();
    el.innerHTML = `
      ${pending ? `<div class="remote-note warn rm-pending">${MK.icon('timer')}<div><strong>${esc((POWER[pending.action] || {}).label || pending.action)} in <span id="rmPendingLeft" class="mono">${fmtClock(pending.dueIn)}</span></strong><span>Scheduled from a phone, a macro key or this dashboard.</span></div><button class="btn btn-primary small" id="rmPowerCancel" type="button">Cancel</button></div>` : ''}
      <div class="remote-note ${p.enabled ? 'ok' : ''}">${MK.icon(p.enabled ? 'circle-check' : 'ban')}<div><strong>${p.enabled ? 'On the phone: Power tab and power buttons' : 'Turned off: the phone has no power controls'}</strong><span>Shut down, restart, sleep${p.hibernate ? ', hibernate' : ''}, lock, sign out and cancel. Each needs a long press to confirm; shutdown and restart can wait 30 s to 10 min, cancelable.</span></div></div>
      <div class="rm-facts compact">
        <div class="rm-fact">${MK.icon('keyboard')}<div><strong>Macro keys too</strong><span>Shortcut editor → More → Power. Target <span class="mono">shutdown:60</span> waits a minute.</span></div></div>
        <div class="rm-fact">${MK.icon('triangle-alert')}<div><strong>With a delay</strong><span>Windows warns on screen, then closes apps without asking to save.</span></div></div>
      </div>
      ${p.dryRun ? `
        <div class="rm-test">
          <span class="badge warn">${MK.icon('info')}Test copy: dry run</span>
          <span class="hint">Power actions are logged to remote-power.log instead of running.</span>
          <div class="row">${['shutdown', 'restart', 'sleep', 'lock', 'logoff'].map((a) => `<button class="btn btn-ghost small" data-test="${a}" type="button">${POWER[a].label}</button>`).join('')}<button class="btn btn-ghost small" data-test="shutdown" data-delay="60" type="button">Shut down in 1 min</button></div>
        </div>` : ''}`;
    const cancel = el.querySelector('#rmPowerCancel');
    if (cancel) cancel.addEventListener('click', () => MK.send('remote.powerCancel'));
    el.querySelectorAll('[data-test]').forEach((b) => b.addEventListener('click', () => MK.send('remote.powerTest', { action: b.dataset.test, delay: Number(b.dataset.delay || 0) })));
  }

  function fmtClock(s) {
    s = Math.max(0, Math.round(s));
    return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
  }

  function tickPending() {
    const p = state && state.power && state.power.pending;
    const el = root && root.querySelector('#rmPendingLeft');
    if (!p || !p.action || !el) return;
    el.textContent = fmtClock(p.dueIn - (performance.now() - pendingAt) / 1000);
  }

  function renderWake() {
    if (!root || !state) return;
    const el = root.querySelector('#rmWake');
    if (el.contains(document.activeElement) && document.activeElement.matches('input, select')) return;
    const targets = (state.wake && state.wake.targets) || [];
    const editing = wakeEdit || { id: '', name: '', mac: '', broadcast: '', port: 9 };
    el.innerHTML = `
      <div class="list">${targets.length ? targets.map((t) => `
        <div class="list-row">
          <span class="list-icon">${MK.icon('monitor')}</span>
          <div class="list-main"><strong>${esc(t.name)}</strong><span class="mono">${esc(t.mac)}${t.broadcast ? ' · ' + esc(t.broadcast) : ''} · port ${t.port}</span></div>
          <button class="btn btn-ghost small" data-wake="${esc(t.id)}" type="button">${MK.icon('sunrise')}Wake</button>
          <button class="btn btn-ghost small icon-only" data-wedit="${esc(t.id)}" type="button" title="Edit">${MK.icon('pencil')}</button>
          <button class="btn btn-ghost small icon-only btn-danger" data-wdel="${esc(t.id)}" type="button" title="Remove">${MK.icon('trash')}</button>
        </div>`).join('') : '<div class="list-empty">No devices yet. Add one below; it gets a Wake button on the phone.</div>'}</div>
      <div class="rm-wake-form">
        <div class="rm-wake-fields">
          <label class="field"><span>Name</span><input id="rmWName" class="text-input" maxlength="40" value="${esc(editing.name)}" placeholder="Living room PC" /></label>
          <label class="field"><span>MAC address</span><input id="rmWMac" class="text-input mono" maxlength="17" value="${esc(editing.mac)}" placeholder="AA:BB:CC:DD:EE:FF" /></label>
          <label class="field"><span>Broadcast (optional)</span><input id="rmWBcast" class="text-input mono" maxlength="15" value="${esc(editing.broadcast)}" placeholder="192.168.1.255" /></label>
          <label class="field"><span>Port</span><select id="rmWPort" class="select"><option value="9" ${editing.port !== 7 ? 'selected' : ''}>9</option><option value="7" ${editing.port === 7 ? 'selected' : ''}>7</option></select></label>
        </div>
        <div class="row">
          <button class="btn btn-primary small" id="rmWSave" type="button">${MK.icon(editing.id ? 'check' : 'plus')}${editing.id ? 'Save device' : 'Add device'}</button>
          ${editing.id ? '<button class="btn btn-ghost small" id="rmWCancel" type="button">Cancel</button>' : ''}
          <button class="btn btn-ghost small" id="rmWArp" type="button">${MK.icon('radar')}Pick from devices on my network</button>
        </div>
        <div id="rmArp"></div>
        <p class="hint">The packet goes out on every network of this PC (255.255.255.255 and each subnet broadcast), plus the broadcast you enter. The device must support Wake-on-LAN and have it turned on.</p>
      </div>`;
    el.querySelectorAll('[data-wake]').forEach((b) => b.addEventListener('click', () => MK.send('remote.wakeSend', { id: b.dataset.wake })));
    el.querySelectorAll('[data-wedit]').forEach((b) => b.addEventListener('click', () => { wakeEdit = Object.assign({}, targets.find((t) => t.id === b.dataset.wedit)); renderWake(); }));
    el.querySelectorAll('[data-wdel]').forEach((b) => b.addEventListener('click', () => {
      const t = targets.find((x) => x.id === b.dataset.wdel);
      if (t && confirm(`Remove ${t.name}?`)) MK.send('remote.wakeDelete', { id: t.id });
    }));
    el.querySelector('#rmWSave').addEventListener('click', () => {
      MK.send('remote.wakeSave', {
        id: editing.id,
        name: el.querySelector('#rmWName').value,
        mac: el.querySelector('#rmWMac').value,
        broadcast: el.querySelector('#rmWBcast').value,
        port: Number(el.querySelector('#rmWPort').value)
      });
      wakeEdit = null;
    });
    const cancel = el.querySelector('#rmWCancel');
    if (cancel) cancel.addEventListener('click', () => { wakeEdit = null; renderWake(); });
    el.querySelector('#rmWArp').addEventListener('click', () => { arp = 'loading'; renderArp(); MK.send('remote.wakeArp'); });
    renderArp();
  }

  function renderArp() {
    const el = root && root.querySelector('#rmArp');
    if (!el || arp === null) return;
    if (arp === 'loading') {
      el.innerHTML = '<div class="status-line"><span class="spinner"></span><span>Reading devices this PC has seen recently…</span></div>';
      return;
    }
    el.innerHTML = arp.length === 0
      ? '<p class="hint">No devices found. Open something on the device first (so this PC sees it), or type its MAC address.</p>'
      : `<div class="rm-arp">${arp.map((a, i) => `<button type="button" class="rm-arp-item" data-arp="${i}"><strong>${esc(a.name || a.ip)}</strong><span class="mono">${a.name ? esc(a.ip) + ' · ' : ''}${esc(a.mac)}</span></button>`).join('')}</div>`;
    el.querySelectorAll('[data-arp]').forEach((b) => b.addEventListener('click', () => {
      const a = arp[Number(b.dataset.arp)];
      const parts = a.ip.split('.');
      wakeEdit = { id: (wakeEdit && wakeEdit.id) || '', name: a.name || 'Device ' + a.ip, mac: a.mac, broadcast: parts.slice(0, 3).join('.') + '.255', port: 9 };
      arp = null;
      renderWake();
    }));
  }

  function renderThisPc() {
    const el = root && root.querySelector('#rmThisPc');
    if (!el) return;
    if (!thisPc) {
      el.innerHTML = '<div class="status-line"><span class="spinner"></span><span>Checking the network adapters…</span></div>';
      return;
    }
    const p = thisPc;
    const wired = p.adapters.filter((a) => a.wired);
    const main = wired[0] || p.adapters[0];
    const yes = (v) => /^(Enabled|On|True|1)$/i.test(String(v || ''));
    const adapterRows = p.adapters.map((a) => {
      const magic = a.magicPacket || a.advancedMagic;
      const magicOk = yes(a.magicPacket) || yes(a.advancedMagic);
      const status = p.checking && !magic ? '<span class="badge">Checking…</span>'
        : !magic ? '<span class="badge">Unknown</span>'
          : magicOk ? '<span class="badge ok">Magic packet on</span>' : '<span class="badge bad">Magic packet off</span>';
      const armed = a.armed === true ? '<span class="badge ok">Can wake the PC</span>' : a.armed === false ? '<span class="badge warn">Not allowed to wake</span>' : '';
      const canEnable = p.elevated && !p.testInstance && (!magicOk || a.armed === false);
      return `
        <div class="list-row">
          <span class="list-icon">${MK.icon(a.wired ? 'ethernet-port' : 'wifi')}</span>
          <div class="list-main"><strong>${esc(a.name)} <em class="remote-ip">${esc(a.description)}</em></strong><span class="mono">${esc(a.mac)}${a.ip ? ' · ' + esc(a.ip) : ''} · ${esc(a.status)}</span></div>
          ${status}${armed}
          ${canEnable ? `<button class="btn btn-ghost small" data-enable="${esc(a.name)}" type="button">${MK.icon('zap')}Enable wake</button>` : ''}
        </div>`;
    }).join('');
    const fast = p.fastStartup === true
      ? `<div class="remote-note warn">${MK.icon('triangle-alert')}<div><strong>Fast Startup is on</strong><span>It usually stops Wake-on-LAN from a shut-down PC. Prefer Sleep, or turn it off: Control Panel → Power Options → Choose what the power buttons do → Turn on fast startup.</span></div></div>`
      : p.fastStartup === false ? `<div class="remote-note ok">${MK.icon('circle-check')}<div><strong>Fast Startup is off</strong><span>Good for waking from shutdown (if the BIOS allows it).</span></div></div>` : '';
    el.innerHTML = `
      <div class="rm-thispc">
        <div class="stack">
          ${main ? `<div class="rm-mac"><div><span>${main.wired ? 'Wired' : 'Wi-Fi'} MAC address</span><strong class="mono">${esc(main.mac)}</strong></div><div><span>IP address</span><strong class="mono">${esc(main.ip || 'not connected')}</strong></div><div><span>Broadcast</span><strong class="mono">${esc(main.broadcast || '255.255.255.255')}</strong></div></div>` : '<p class="hint">No physical network adapter found.</p>'}
          ${!wired.length && main ? `<div class="remote-note warn">${MK.icon('wifi')}<div><strong>No wired adapter</strong><span>Wake-on-LAN over Wi-Fi rarely works. Use a network cable for the PC you want to wake.</span></div></div>` : ''}
          <div class="list">${adapterRows}</div>
          ${fast}
          ${!p.elevated ? `<p class="hint rm-hint-icon">${MK.icon('info')}<span>Turning wake on for an adapter needs administrator rights. The installed app has them; this copy doesn't.</span></p>` : p.testInstance ? '<p class="hint">Changing adapter settings is disabled in test copies.</p>' : ''}
        </div>
        <div class="rm-wake-qr">
          ${p.wakeQr ? `<div class="remote-qr small"><img src="${esc(p.wakeQr)}" alt="Wake link QR code" /></div>
          <span class="hint">Scan with a phone Wake-on-LAN app. It holds this PC's MAC, broadcast address and port 9: <span class="mono">${esc(p.wakeLink)}</span></span>` : ''}
        </div>
      </div>
      <div class="rm-facts">
        <div class="rm-fact">${MK.icon('wrench')}<div><strong>1. Turn on wake in the BIOS</strong><span>Often called Wake on LAN, Power On By PCI-E or Resume by LAN. Desktop boards usually have it.</span></div></div>
        <div class="rm-fact">${MK.icon('ethernet-port')}<div><strong>2. Let the adapter wake the PC</strong><span>Device Manager → network adapter → Power Management and Advanced: Wake on Magic Packet. "Enable wake" above does this.</span></div></div>
        <div class="rm-fact">${MK.icon('moon')}<div><strong>3. Prefer Sleep</strong><span>Waking from sleep is the most reliable. From shutdown it needs Fast Startup off and BIOS support.</span></div></div>
        <div class="rm-fact">${MK.icon('globe')}<div><strong>Away from home</strong><span>Something at home must send the packet: your router's Wake-on-LAN feature, or an always-on device such as a Raspberry Pi or another PC.</span></div></div>
      </div>`;
    el.querySelectorAll('[data-enable]').forEach((b) => b.addEventListener('click', () => {
      if (confirm(`Turn on Wake on Magic Packet for ${b.dataset.enable} and allow it to wake this PC?`)) { b.disabled = true; MK.send('remote.wakeEnable', { name: b.dataset.enable }); }
    }));
  }

  /* ============================================================
     Phones pane + filter
     ============================================================ */

  function renderClients() {
    if (!root) return;
    const el = root.querySelector('#remoteClients');
    root.querySelector('#remoteForget').classList.toggle('hidden', !clients.some((c) => !c.live));
    if (clients.length === 0) {
      el.innerHTML = `<div class="list-empty">No phone has connected yet.</div>`;
      return;
    }
    el.innerHTML = clients.map((c) => `
      <div class="list-row">
        <span class="list-icon">${MK.icon(c.remote ? 'globe' : /Windows PC|Mac|Linux/.test(c.device) ? 'monitor' : 'smartphone')}</span>
        <div class="list-main"><strong>${esc(c.device)}<em class="remote-ip mono">${esc(c.ip)}</em></strong><span title="${esc(c.userAgent)}">${esc(c.userAgent || 'No browser name')}</span></div>
        ${c.remote ? '<span class="badge accent">Internet</span>' : ''}
        <span class="remote-age" data-iso="${esc(c.lastSeen)}">${esc(c.live ? 'now' : ago(c.lastSeen))}</span>
        ${c.live ? '<span class="badge ok">Live</span>' : '<span class="badge">Offline</span>'}
      </div>`).join('');
  }

  function renderFilter() {
    if (!root || !state) return;
    const el = root.querySelector('#remoteFilter');
    const devices = MK.state.devices || [];
    const mainIds = new Set(devices.filter((d) => d.role === 'main').map((d) => d.hardwareId));
    const bindings = (MK.state.bindings || []).filter((b) => !mainIds.has(b.hardwareId));
    if (bindings.length === 0) {
      el.innerHTML = `<div class="list"><div class="list-empty">No shortcuts yet. Add some on the Dashboard; they appear on the phone automatically.</div></div>`;
      return;
    }
    const hiddenCats = new Set(state.hiddenCategories || []);
    const hiddenIds = new Set(state.hiddenBindings || []);
    const groups = {};
    bindings.forEach((b) => { const c = b.category || 'general'; (groups[c] = groups[c] || []).push(b); });
    const order = Object.keys(groups).sort((a, b) => (a === 'general' ? -1 : b === 'general' ? 1 : a.localeCompare(b)));

    el.innerHTML = order.map((cat) => {
      const catHidden = hiddenCats.has(cat);
      const shown = groups[cat].filter((b) => !hiddenIds.has(b.id)).length;
      return `
        <div class="list remote-cat ${catHidden ? 'off' : ''}">
          <div class="list-row remote-cat-head">
            <span class="list-icon">${MK.icon(cat === 'games' ? 'gamepad-2' : 'grid')}</span>
            <div class="list-main"><strong>${esc(categoryName(cat))}</strong><span>${catHidden ? 'Hidden on the phone' : `${shown} of ${groups[cat].length} shown`}</span></div>
            <label class="switch" title="Show this category on the phone"><input type="checkbox" data-kind="category" data-id="${esc(cat)}" ${catHidden ? '' : 'checked'} /><span class="slider"></span></label>
          </div>
          ${groups[cat].map((b) => `
            <div class="list-row remote-bind">
              <span class="list-icon remote-bind-art">${bindingArt(b)}</span>
              <div class="list-main"><strong>${esc(b.name || b.action.label || b.action.target)}</strong><span>${esc(MK.describeBinding(b))}</span></div>
              <label class="switch"><input type="checkbox" data-kind="binding" data-id="${esc(b.id)}" ${hiddenIds.has(b.id) ? '' : 'checked'} ${catHidden ? 'disabled' : ''} /><span class="slider"></span></label>
            </div>`).join('')}
        </div>`;
    }).join('');
    el.querySelectorAll('input[data-kind]').forEach((input) => input.addEventListener('change', () => {
      MK.send('remote.setHidden', { kind: input.dataset.kind, id: input.dataset.id, hidden: !input.checked });
    }));
  }

  /* ============================================================
     Send & share pane: files and text both ways, shared clipboard, Find my PC
     ============================================================ */

  function fmtBytes(n) {
    if (n >= 1073741824) return (n / 1073741824).toFixed(n % 1073741824 === 0 ? 0 : 1) + ' GB';
    if (n >= 1048576) return (n / 1048576).toFixed(n >= 10485760 ? 0 : 1) + ' MB';
    if (n >= 1024) return Math.round(n / 1024) + ' KB';
    return n + ' bytes';
  }

  function fmtLeft(iso) {
    const s = (new Date(iso).getTime() - Date.now()) / 1000;
    if (s <= 0) return 'expired';
    if (s < 3600) return 'expires in ' + Math.max(1, Math.floor(s / 60)) + ' min';
    return 'expires in ' + Math.floor(s / 3600) + ' h';
  }

  function wireShare(el) {
    const drop = el.querySelector('#rmDrop');
    const stop = (e) => { e.preventDefault(); e.stopPropagation(); };
    ['dragenter', 'dragover'].forEach((t) => drop.addEventListener(t, (e) => { stop(e); drop.classList.add('over'); }));
    ['dragleave', 'drop'].forEach((t) => drop.addEventListener(t, (e) => { stop(e); drop.classList.remove('over'); }));
    drop.addEventListener('drop', (e) => {
      const list = Array.from((e.dataTransfer && e.dataTransfer.files) || []);
      if (!list.length) return;
      // File objects carry their real paths to the host only through postMessageWithAdditionalObjects.
      const bridge = window.chrome && window.chrome.webview;
      if (bridge && typeof bridge.postMessageWithAdditionalObjects === 'function') {
        bridge.postMessageWithAdditionalObjects({ type: 'remote.outboxDrop', payload: {} }, list);
      } else {
        MK.toast('Drag and drop needs a newer WebView2 runtime. Use Choose files.', 'error');
      }
    });
    el.querySelector('#rmSharePick').addEventListener('click', () => MK.send('remote.sharePick'));
    const text = el.querySelector('#rmShareText');
    const sendText = () => {
      const value = text.value.trim();
      if (!value) { MK.toast('Type a text or link first.', 'error'); text.focus(); return; }
      MK.send('remote.shareText', { text: value });
      text.value = '';
    };
    el.querySelector('#rmShareTextBtn').addEventListener('click', sendText);
    text.addEventListener('keydown', (e) => { if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) { e.preventDefault(); sendText(); } });
    el.querySelector('#rmFilesEnabled').addEventListener('change', (e) => MK.send('remote.setShare', { key: 'files', on: e.target.checked }));
    el.querySelector('#rmClipShare').addEventListener('change', (e) => MK.send('remote.setShare', { key: 'clipboard', on: e.target.checked }));
    el.querySelector('#rmFindEnabled').addEventListener('change', (e) => MK.send('remote.setShare', { key: 'find', on: e.target.checked }));
  }

  function renderShare() {
    if (!root || !share) return;
    root.querySelector('#rmFilesEnabled').checked = share.files;
    root.querySelector('#rmClipShare').checked = share.clipboard.enabled;
    root.querySelector('#rmFindEnabled').checked = share.find.enabled;
    renderOutbox();
    renderReceived();
    renderClipShare();
    renderFindPc();
  }

  function phoneReach() {
    const t = (state && state.tunnel) || {};
    if (!state || (!state.running && !t.enabled)) return `<div class="remote-note">${MK.icon('info')}<div><strong>The phone remote is off</strong><span>Turn it on (Connect tab) so phones can reach these items.</span></div></div>`;
    return '';
  }

  function renderOutbox() {
    const el = root.querySelector('#rmOutbox');
    const items = share.outbox || [];
    if (!share.files) {
      el.innerHTML = `<div class="remote-note">${MK.icon('ban')}<div><strong>Sending is turned off</strong><span>Turn on Received from phones to use the Send tab on the phone in both directions.</span></div></div>`;
      return;
    }
    el.innerHTML = `
      ${phoneReach()}
      <div class="list">${items.length ? items.map((it) => `
        <div class="list-row">
          <span class="list-icon">${MK.icon(it.kind === 'file' ? 'file' : it.kind === 'link' ? 'link' : 'file-text')}</span>
          <div class="list-main"><strong class="rm-clamp" title="${esc(it.kind === 'file' ? it.path : it.text)}">${esc(it.kind === 'file' ? it.name : it.text)}</strong>
            <span>${it.kind === 'file' ? fmtBytes(it.size) : it.kind === 'link' ? 'Link' : 'Text'} · ${fmtLeft(it.expires)}${it.downloads ? ` · saved ${it.downloads === 1 ? 'once' : it.downloads + ' times'}` : ''}</span></div>
          <button class="btn btn-ghost small icon-only btn-danger" data-out-del="${esc(it.id)}" type="button" title="Remove">${MK.icon('x')}</button>
        </div>`).join('') : '<div class="list-empty">Nothing waiting for the phone.</div>'}</div>
      ${items.length > 1 ? `<div class="row"><button class="btn btn-ghost small" id="rmOutClear" type="button">${MK.icon('trash')}Remove all</button></div>` : ''}`;
    el.querySelectorAll('[data-out-del]').forEach((b) => b.addEventListener('click', () => MK.send('remote.shareRemove', { id: b.dataset.outDel })));
    const clear = el.querySelector('#rmOutClear');
    if (clear) clear.addEventListener('click', () => MK.send('remote.shareClear'));
  }

  function renderReceived() {
    const el = root.querySelector('#rmReceived');
    if (el.contains(document.activeElement) && document.activeElement.matches('select')) return;
    const allReceived = share.received || [];
    const received = showAllReceived ? allReceived : allReceived.slice(0, 6);
    const uploads = share.uploads || [];
    el.innerHTML = `
      <div class="field"><span>Save files in</span>
        <div class="rm-folder">
          <span class="mono rm-folder-path" title="${esc(share.folder)}">${esc(share.folder)}</span>
          <button class="btn btn-ghost small" id="rmFolderOpen" type="button">${MK.icon('folder-open')}Open folder</button>
          <button class="btn btn-ghost small" id="rmFolderPick" type="button">Change</button>
          ${share.folderIsDefault ? '' : '<button class="btn btn-ghost small" id="rmFolderReset" type="button">Default</button>'}
        </div>
      </div>
      <label class="field"><span>Largest file a phone can send</span>
        <select id="rmMaxSize" class="select rm-max">${(share.caps || []).map((mb) => `<option value="${mb}" ${mb === share.maxMb ? 'selected' : ''}>${mb >= 1024 ? (mb / 1024) + ' GB' : mb + ' MB'}</option>`).join('')}</select>
      </label>
      ${uploads.length ? `<div class="list">${uploads.map((u) => {
        const pct = u.size ? Math.round((u.received / u.size) * 100) : 100;
        return `
        <div class="list-row">
          <span class="list-icon">${MK.icon('upload')}</span>
          <div class="list-main"><strong>${esc(u.name)}</strong><span>${esc(u.device)} · ${fmtBytes(u.received)} of ${fmtBytes(u.size)}</span><div class="meter rm-meter"><span style="width:${pct}%"></span></div></div>
        </div>`;
      }).join('')}</div>` : ''}
      <div class="list">${received.length ? received.map((r) => `
        <div class="list-row">
          <span class="list-icon">${MK.icon(r.kind === 'file' ? 'file' : r.kind === 'link' ? 'link' : 'message-square')}</span>
          <div class="list-main"><strong class="rm-clamp">${esc(r.kind === 'file' ? r.name : r.text)}</strong><span>${r.kind === 'file' ? fmtBytes(r.size) + ' · ' : ''}${esc(r.device)} · ${esc(ago(r.time))}</span></div>
          ${r.kind === 'link' ? `<button class="btn btn-ghost small" data-rcv-open="${esc(r.id)}" type="button">${MK.icon('external-link')}Open</button>` : ''}
          ${r.kind !== 'file' ? `<button class="btn btn-ghost small" data-rcv-copy="${esc(r.id)}" type="button">${MK.icon('copy')}Copy</button>` : ''}
        </div>`).join('') : `<div class="list-empty">${share.files ? 'Nothing received yet. On the phone, open the Send tab.' : 'Turned off: the phone has no Send tab.'}</div>`}</div>
      ${received.length ? `<div class="row">${allReceived.length > received.length ? `<button class="btn btn-ghost small" id="rmRcvMore" type="button">${MK.icon('chevron-down')}Show all ${allReceived.length}</button>` : ''}<button class="btn btn-ghost small" id="rmRcvClear" type="button">${MK.icon('trash')}Clear list</button><span class="hint">Kept until the app closes; files stay in the folder.</span></div>` : ''}
      <p class="hint rm-hint-icon">${MK.icon('shield-check')}<span>Phones need the private link, and the PIN from outside. File names are cleaned, and files get the "downloaded from the internet" mark, so Windows checks them like any download.</span></p>`;
    el.querySelector('#rmFolderOpen').addEventListener('click', () => MK.send('remote.receivedFolder'));
    el.querySelector('#rmFolderPick').addEventListener('click', () => MK.send('remote.pickReceiveFolder'));
    const reset = el.querySelector('#rmFolderReset');
    if (reset) reset.addEventListener('click', () => MK.send('remote.resetReceiveFolder'));
    el.querySelector('#rmMaxSize').addEventListener('change', (e) => MK.send('remote.setShare', { key: 'maxMb', value: Number(e.target.value) }));
    el.querySelectorAll('[data-rcv-copy]').forEach((b) => b.addEventListener('click', () => MK.send('remote.receivedCopy', { id: b.dataset.rcvCopy })));
    el.querySelectorAll('[data-rcv-open]').forEach((b) => b.addEventListener('click', () => MK.send('remote.receivedOpen', { id: b.dataset.rcvOpen })));
    const clear = el.querySelector('#rmRcvClear');
    if (clear) clear.addEventListener('click', () => MK.send('remote.receivedClear'));
    const more = el.querySelector('#rmRcvMore');
    if (more) more.addEventListener('click', () => { showAllReceived = true; renderReceived(); });
  }

  function renderClipShare() {
    const el = root.querySelector('#rmClip');
    const c = share.clipboard;
    let status;
    if (!c.enabled) {
      status = `<div class="remote-note">${MK.icon('ban')}<div><strong>Off: nothing from your clipboard leaves this PC</strong><span>Turn it on to see recent text and links on the phone's Clipboard tab.</span></div></div>`;
    } else if (!c.available) {
      status = `<div class="remote-note warn">${MK.icon('triangle-alert')}<div><strong>Turn on the Clipboard tab</strong><span>Clipboard sharing uses the clipboard history. Turn the Clipboard tab on in Settings, Performance.</span></div><button class="btn btn-ghost small" id="rmClipOpen" type="button">Open Clipboard</button></div>`;
    } else {
      status = `<div class="remote-note ok">${MK.icon('circle-check')}<div><strong>On: phones see your last 20 copied texts and links</strong><span>Also through the internet link, after the PIN. Tap an item on the phone to copy it there.</span></div></div>`;
    }
    el.innerHTML = `
      ${status}
      <div class="rm-facts compact">
        <div class="rm-fact">${MK.icon('file-text')}<div><strong>Text and links only</strong><span>Never images or files. Entries the clipboard history skips, such as password managers, are never shared.</span></div></div>
        <div class="rm-fact">${MK.icon('smartphone')}<div><strong>Send my clipboard to PC</strong><span>Puts the phone's clipboard text on this PC's clipboard.</span></div></div>
      </div>`;
    const open = el.querySelector('#rmClipOpen');
    if (open) open.addEventListener('click', () => (MK.openView ? MK.openView('clipboard') : MK.showView('clipboard')));
  }

  function renderFindPc() {
    const el = root.querySelector('#rmFind');
    const f = share.find;
    el.innerHTML = `
      ${f.enabled
        ? `<div class="remote-note ok">${MK.icon('circle-check')}<div><strong>On: the phone has a Find PC tab</strong><span>Online status, uptime, battery, locked or not, who is signed in and the network name.</span></div></div>`
        : `<div class="remote-note">${MK.icon('ban')}<div><strong>Off: the phone has no Find PC tab</strong><span>Turn it on to ring, lock or message this PC from the phone.</span></div></div>`}
      ${f.ringing ? `<div class="remote-note warn">${MK.icon('bell-ring')}<div><strong>Ringing now</strong><span>Requested from a phone.</span></div><button class="btn btn-primary small" id="rmFindStop" type="button">Stop</button></div>` : ''}
      ${f.message ? `<div class="remote-note warn">${MK.icon('message-square')}<div><strong>A message from a phone is on the screen</strong><span>Dismiss it on the screen or here.</span></div><button class="btn btn-ghost small" id="rmFindDismiss" type="button">Dismiss</button></div>` : ''}
      <div class="rm-facts compact">
        <div class="rm-fact">${MK.icon('bell-ring')}<div><strong>Ring</strong><span>A loud sound for ${f.ringSeconds} seconds, even when muted. The volume and mute are put back afterwards.</span></div></div>
        <div class="rm-fact">${MK.icon('lock')}<div><strong>Lock</strong><span>Goes to the Windows lock screen. Works even when power controls are off.</span></div></div>
        <div class="rm-fact">${MK.icon('monitor')}<div><strong>Message on screen</strong><span>Covers the screen until someone dismisses it on the PC.</span></div></div>
      </div>
      ${f.dryRun ? `<div class="rm-test"><span class="badge warn">${MK.icon('info')}Test copy: dry run</span><span class="hint">Ring and lock are logged (remote-find.log, remote-power.log) instead of running.</span></div>` : ''}`;
    const stopBtn = el.querySelector('#rmFindStop');
    if (stopBtn) stopBtn.addEventListener('click', () => MK.send('remote.findStop'));
    const dismiss = el.querySelector('#rmFindDismiss');
    if (dismiss) dismiss.addEventListener('click', () => MK.send('remote.findDismiss'));
  }

  /* ---------- "Received" cards (anywhere in the app) ---------- */

  function inboxHost() {
    let host = document.getElementById('rmInbox');
    if (!host) {
      host = document.createElement('div');
      host.id = 'rmInbox';
      host.className = 'rm-inbox';
      host.setAttribute('role', 'status');
      host.setAttribute('aria-live', 'polite');
      document.body.appendChild(host);
    }
    return host;
  }

  function showReceived(r) {
    if (!r || !r.id) return;
    const host = inboxHost();
    const card = document.createElement('div');
    card.className = 'rm-inbox-card';
    const title = r.kind === 'file' ? 'File from your phone' : r.kind === 'link' ? 'Link from your phone' : 'Text from your phone';
    card.innerHTML = `
      <span class="rm-inbox-icon">${MK.icon(r.kind === 'file' ? 'file' : r.kind === 'link' ? 'link' : 'message-square')}</span>
      <div class="rm-inbox-main">
        <strong>${title}</strong>
        <span class="rm-inbox-body">${esc(r.kind === 'file' ? r.name + ' · ' + fmtBytes(r.size) : r.text)}</span>
        <span class="rm-inbox-from">${esc(r.device)}</span>
        <div class="row">
          ${r.kind === 'file' ? `<button class="btn btn-primary small" data-act="folder" type="button">${MK.icon('folder-open')}Open folder</button>` : ''}
          ${r.kind === 'link' ? `<button class="btn btn-primary small" data-act="open" type="button">${MK.icon('external-link')}Open</button>` : ''}
          ${r.kind !== 'file' ? `<button class="btn ${r.kind === 'link' ? 'btn-ghost' : 'btn-primary'} small" data-act="copy" type="button">${MK.icon('copy')}Copy</button>` : ''}
        </div>
      </div>
      <button class="icon-btn ghost rm-inbox-close" type="button" aria-label="Close">${MK.icon('x')}</button>`;
    let timer = null;
    const close = () => { clearTimeout(timer); card.classList.add('leaving'); setTimeout(() => card.remove(), 180); };
    const arm = () => { clearTimeout(timer); timer = setTimeout(close, 15000); };
    card.addEventListener('mouseenter', () => clearTimeout(timer));
    card.addEventListener('mouseleave', arm);
    card.querySelector('.rm-inbox-close').addEventListener('click', close);
    card.querySelectorAll('[data-act]').forEach((b) => b.addEventListener('click', () => {
      const act = b.dataset.act;
      if (act === 'folder') MK.send('remote.receivedFolder');
      else if (act === 'open') MK.send('remote.receivedOpen', { id: r.id });
      else MK.send('remote.receivedCopy', { id: r.id });
      close();
    }));
    host.prepend(card);
    while (host.children.length > 3) host.lastElementChild.remove();
    arm();
  }

  function openSharePane() {
    pane = 'share';
    const opened = MK.openView ? MK.openView('remote') : Promise.resolve(MK.showView('remote'));
    Promise.resolve(opened).then(() => showPane('share'));
  }

  if (typeof MK.registerSearch === 'function') {
    MK.registerSearch([
      { id: 'remote.sendToPhone', title: 'Send files to phone', subtitle: 'Phone remote', keywords: 'share transfer text link upload download', icon: 'upload', section: 'Phone remote', command: true, run: openSharePane },
      { id: 'remote.receivedFolder', title: 'Open files received from phone', subtitle: 'Phone remote', keywords: 'downloads multikey received folder', icon: 'folder-open', section: 'Phone remote', command: true, run: () => MK.send('remote.receivedFolder') },
      { id: 'remote.clipboardShare', title: 'Shared clipboard with phone', subtitle: 'Phone remote', keywords: 'copy paste sync', icon: 'clipboard', section: 'Phone remote', run: openSharePane },
      { id: 'remote.findMyPc', title: 'Find my PC', subtitle: 'Phone remote', keywords: 'ring lock message lost', icon: 'locate-fixed', section: 'Phone remote', run: openSharePane }
    ]);
  }

  /* ============================================================
     Wiring
     ============================================================ */

  MK.registerView({
    id: 'remote',
    title: 'Phone remote',
    navLabel: 'Phone remote',
    subtitle: 'Your phone as a touchscreen button deck',
    icon: 'smartphone',
    order: 80,
    mount,
    onShow() {
      MK.send('remote.get', { refresh: true });
      clearInterval(ageTimer);
      ageTimer = setInterval(() => { renderClients(); tickPending(); }, 1000);
      if (pane === 'power') MK.send('remote.wakeQuery');
    },
    onHide() {
      clearInterval(ageTimer);
      ageTimer = null;
      if (saveTimer) saveNow();
    }
  });

  MK.on('remote.state', (payload) => { state = payload; render(); });
  MK.on('remote.clients', (payload) => {
    clients = Array.isArray(payload) ? payload : [];
    renderClients();
  });
  MK.on('remote.deck', (payload) => {
    if (saveTimer) return; // A local edit is about to be saved: keep it.
    deck = JSON.parse(JSON.stringify(payload.deck || { cols: 4, rows: 5, pages: [] }));
    deckSizes = payload.sizes || [];
    Object.assign(customIcons, payload.customIcons || {});
    if (ed.selected && !allButtons().some((b) => b.id === ed.selected)) ed.selected = '';
    renderDeck();
  });
  MK.on('remote.iconPicked', (p) => {
    const b = allButtons().find((x) => x.id === p.buttonId);
    if (!b) return;
    customIcons[p.icon] = p.url;
    b.icon = p.icon;
    ed.iconOpen = false;
    scheduleSave();
    renderDeck();
  });
  MK.on('remote.arp', (list) => { arp = Array.isArray(list) ? list : []; renderArp(); });
  MK.on('remote.thisPc', (p) => { thisPc = p; renderThisPc(); });
  MK.on('remote.share', (p) => { share = p; renderShare(); });
  MK.on('remote.received', showReceived);
  MK.on('state', () => { renderFilter(); if (pane === 'deck' && !document.activeElement.closest('#rdInspector')) renderDeck(); });
  MK.send('remote.get');
})();
