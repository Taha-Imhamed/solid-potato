/* Chat & calls: Discord mute / deafen / push-to-talk via Discord's own keybinds, call status and
   favourite voice channels. Host module: Modules/Discord/DiscordModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    // Simple monochrome mark drawn for this app (not the official logo).
    'brand-discord': '<path d="M8.6 5.6a16 16 0 0 1 6.8 0l.9 1.2A15 15 0 0 1 20 16.4a11 11 0 0 1-4.2 2.1l-1-1.7"/><path d="M8.6 5.6l-.9 1.2A15 15 0 0 0 4 16.4a11 11 0 0 0 4.2 2.1l1-1.7"/><path d="M8.3 15.6a9 9 0 0 0 7.4 0"/><circle cx="9.4" cy="12" r="1.2"/><circle cx="14.6" cy="12" r="1.2"/>',
    'phone-off': '<path d="M10.1 13.9a14 14 0 0 0 3.732 2.668 1 1 0 0 0 1.213-.303l.355-.465A2 2 0 0 1 17 15h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2 18 18 0 0 1-12.728-5.272"/><path d="M22 2 2 22"/><path d="M4.76 13.582A18 18 0 0 1 2 4a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-.8 1.6l-.468.351a1 1 0 0 0-.292 1.233 14 14 0 0 0 .244.473"/>',
    'phone': '<path d="M13.832 16.568a1 1 0 0 0 1.213-.303l.355-.465A2 2 0 0 1 17 15h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2A18 18 0 0 1 2 4a2 2 0 0 1 2-2h3a2 2 0 0 1 2 2v3a2 2 0 0 1-.8 1.6l-.468.351a1 1 0 0 0-.292 1.233 14 14 0 0 0 6.392 6.384"/>',
    'headphone-off': '<path d="M21 14h-1.343"/><path d="M9.128 3.47A9 9 0 0 1 21 12v3.343"/><path d="m2 2 20 20"/><path d="M20.414 20.414A2 2 0 0 1 19 21h-1a2 2 0 0 1-2-2v-3"/><path d="M3 14h3a2 2 0 0 1 2 2v3a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-7a9 9 0 0 1 2.636-6.364"/>',
    'hash': '<line x1="4" x2="20" y1="9" y2="9"/><line x1="4" x2="20" y1="15" y2="15"/><line x1="10" x2="8" y1="3" y2="21"/><line x1="16" x2="14" y1="3" y2="21"/>',
    'radio': '<path d="M16.247 7.761a6 6 0 0 1 0 8.478"/><path d="M19.075 4.933a10 10 0 0 1 0 14.134"/><path d="M4.925 19.067a10 10 0 0 1 0-14.134"/><path d="M7.753 16.239a6 6 0 0 1 0-8.478"/><circle cx="12" cy="12" r="2"/>',
    'timer': '<line x1="10" x2="14" y1="2" y2="2"/><line x1="12" x2="15" y1="14" y2="11"/><circle cx="12" cy="14" r="8"/>',
    'settings-2': '<path d="M20 7h-9"/><path d="M14 17H5"/><circle cx="17" cy="17" r="3"/><circle cx="7" cy="7" r="3"/>'
  });

  const KEYS = [
    { which: 'mute', label: 'Toggle mute', icon: 'mic-off', discord: 'Toggle Mute', action: 'discord.mute',
      hint: 'Mutes or unmutes your microphone in Discord.' },
    { which: 'deafen', label: 'Toggle deafen', icon: 'headphone-off', discord: 'Toggle Deafen', action: 'discord.deafen',
      hint: 'Deafens you (no sound in or out).' },
    { which: 'ptt', label: 'Push to talk', icon: 'radio', discord: 'Push to Talk (Normal)', action: 'discord.ptt', optional: true,
      hint: 'Held down while the macro key is held. Discord: Voice & Video → Input mode → Push to Talk.' },
    { which: 'disconnect', label: 'Disconnect', icon: 'phone-off', discord: 'Disconnect From Voice Channel', action: 'discord.disconnect', optional: true,
      hint: 'Leaves the voice channel you are in.' }
  ];

  let root = null;
  let state = null;
  let status = null;
  let recording = null; // which combo is being recorded
  let teach = null;     // { which, left }

  MK.registerActions([
    { type: 'discord.mute', target: 'toggle', label: 'Toggle mute', icon: 'mic-off', group: 'Discord', description: 'Sends your Discord "Toggle mute" keybind' },
    { type: 'discord.deafen', target: 'toggle', label: 'Toggle deafen', icon: 'headphone-off', group: 'Discord', description: 'Sends your Discord "Toggle deafen" keybind' },
    { type: 'discord.ptt', target: 'hold', label: 'Push to talk (hold)', icon: 'radio', group: 'Discord', description: 'Holds your Discord push-to-talk keybind while the key is held' },
    { type: 'discord.disconnect', target: 'voice', label: 'Disconnect from voice', icon: 'phone-off', group: 'Discord', description: 'Sends your Discord "Disconnect from voice" keybind' },
    { type: 'discord.channel', target: '', label: 'Open voice channel', icon: 'hash', group: 'Discord', hidden: true, matchAnyTarget: true }
  ]);

  // ---------- key recorder ----------

  const CODE_NAMES = {
    Space: 'Space', Enter: 'Enter', Tab: 'Tab', Backspace: 'Backspace', Delete: 'Delete', Insert: 'Insert', Home: 'Home', End: 'End',
    PageUp: 'PageUp', PageDown: 'PageDown', ArrowUp: 'Up', ArrowDown: 'Down', ArrowLeft: 'Left', ArrowRight: 'Right',
    Minus: 'Minus', Equal: 'Plus', Comma: 'Comma', Period: 'Period', Slash: 'Slash', Semicolon: 'Semicolon', Quote: 'Quote',
    Backquote: 'Backtick', BracketLeft: 'BracketLeft', BracketRight: 'BracketRight', Backslash: 'Backslash',
    Pause: 'Pause', ScrollLock: 'ScrollLock', PrintScreen: 'PrintScreen', ContextMenu: 'Menu', CapsLock: 'CapsLock',
    NumpadAdd: 'NumpadAdd', NumpadSubtract: 'NumpadSubtract', NumpadMultiply: 'NumpadMultiply', NumpadDivide: 'NumpadDivide',
    NumpadDecimal: 'NumpadDecimal', NumpadEnter: 'Enter'
  };

  function keyFromCode(code) {
    if (/^Key[A-Z]$/.test(code)) return code.slice(3);
    if (/^Digit\d$/.test(code)) return code.slice(5);
    if (/^F\d{1,2}$/.test(code)) return code;
    if (/^Numpad\d$/.test(code)) return code;
    return CODE_NAMES[code] || null;
  }

  function modifiers(e) {
    const parts = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.shiftKey) parts.push('Shift');
    if (e.altKey) parts.push('Alt');
    if (e.metaKey) parts.push('Win');
    return parts;
  }

  function onRecordKey(e) {
    if (!recording) return;
    e.preventDefault();
    e.stopPropagation();
    const input = root.querySelector(`[data-combo="${recording}"]`);
    if (e.code === 'Escape' && !e.ctrlKey && !e.shiftKey && !e.altKey) {
      stopRecording(true);
      return;
    }
    if (['ControlLeft', 'ControlRight', 'ShiftLeft', 'ShiftRight', 'AltLeft', 'AltRight', 'MetaLeft', 'MetaRight'].includes(e.code)) {
      const mods = modifiers(e);
      input.value = mods.length ? mods.join('+') + '+…' : '…';
      return;
    }
    const key = keyFromCode(e.code);
    if (!key) return;
    const combo = [...modifiers(e), key].join('+');
    const which = recording;
    stopRecording(false);
    input.value = combo;
    MK.send('discord.setCombo', { which, combo });
  }

  function startRecording(which) {
    if (recording) stopRecording(true);
    recording = which;
    const row = root.querySelector(`[data-key-row="${which}"]`);
    row.classList.add('dc-recording');
    const input = row.querySelector('[data-combo]');
    input.value = 'Press keys… (Esc cancels)';
    row.querySelector('[data-record]').innerHTML = MK.icon('x') + 'Cancel';
  }

  function stopRecording(restore) {
    if (!recording) return;
    const row = root.querySelector(`[data-key-row="${recording}"]`);
    row.classList.remove('dc-recording');
    row.querySelector('[data-record]').innerHTML = MK.icon('keyboard') + 'Record';
    if (restore && state) row.querySelector('[data-combo]').value = comboOf(recording);
    recording = null;
  }

  document.addEventListener('keydown', onRecordKey, true);

  // ---------- rendering ----------

  function comboOf(which) {
    if (!state) return '';
    return { mute: state.muteCombo, deafen: state.deafenCombo, ptt: state.pttCombo, disconnect: state.disconnectCombo }[which] || '';
  }

  function bindingChips(type, target) {
    const list = MK.bindingsFor(type, target);
    if (!list.length) return '';
    return list.slice(0, 2).map((b) => `<span class="badge accent">${MK.icon('keyboard')}${esc(MK.describeBinding(b))}</span>`).join('')
      + (list.length > 2 ? `<span class="badge">+${list.length - 2}</span>` : '');
  }

  function chBinding(link) {
    const b = MK.bindingsFor('discord.channel', link)[0];
    return b ? ' · key ' + esc(MK.describeBinding(b)) : '';
  }

  function renderStatus() {
    if (!root) return;
    const s = status || { known: false };
    const tiles = root.querySelector('#dcTiles');
    const running = s.known ? (s.running ? 'Running' : 'Not running') : 'Checking…';
    let call = 'Unknown';
    let callSub = 'No Windows mic record for Discord';
    let callState = '';
    if (s.known && !s.running) { call = 'Not in a call'; callSub = 'Discord is closed'; }
    else if (s.micInUse === true) {
      call = 'In a call';
      callState = 'live';
      callSub = s.micSince ? 'Microphone open since ' + new Date(s.micSince * 1000).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : 'Discord has the microphone open';
    } else if (s.micInUse === false) { call = 'Not in a call'; callSub = 'Discord is not using the microphone'; }

    const muted = state && (state.muted || state.deafened);
    const deaf = state && state.deafened;
    tiles.innerHTML = `
      <div class="stat-tile dc-tile ${s.running ? 'ok' : (s.known ? 'off' : '')}">
        <div class="stat-label">${MK.icon('brand-discord')}Discord</div>
        <div class="stat-value">${running}</div>
        <div class="stat-sub">${s.running ? esc(s.flavor || 'Discord') : (s.known ? 'Start Discord to use the keybinds' : '&nbsp;')}</div>
      </div>
      <div class="stat-tile dc-tile ${callState}">
        <div class="stat-label">${MK.icon('phone')}Call</div>
        <div class="stat-value">${call}</div>
        <div class="stat-sub" title="${esc(callSub)}">${esc(callSub)}</div>
      </div>
      <div class="stat-tile dc-tile ${muted ? 'warn' : ''}">
        <div class="stat-label">${MK.icon(muted ? 'mic-off' : 'mic')}Microphone</div>
        <div class="stat-value">${state ? (muted ? 'Muted' : 'Live') : '—'}</div>
        <div class="stat-sub">As far as the app knows</div>
      </div>
      <div class="stat-tile dc-tile ${deaf ? 'warn' : ''}">
        <div class="stat-label">${MK.icon(deaf ? 'headphone-off' : 'headphones')}Sound</div>
        <div class="stat-value">${state ? (deaf ? 'Deafened' : 'On') : '—'}</div>
        <div class="stat-sub">As far as the app knows</div>
      </div>`;

    const banner = root.querySelector('#dcBanner');
    if (s.known && !s.running) {
      banner.className = 'dc-banner';
      banner.innerHTML = `${MK.icon('circle-alert')}<span>Discord isn't running. The mute, deafen and push-to-talk keys only work while it's open.</span>
        <button class="btn btn-primary small" type="button" data-act="openDiscord">${MK.icon('brand-discord')}Open Discord</button>`;
    } else {
      banner.className = 'dc-banner hidden';
      banner.innerHTML = '';
    }
    MK.hydrate(tiles);
  }

  function renderSync() {
    if (!root || !state) return;
    const sync = root.querySelector('#dcSync');
    const mic = state.muted && !state.deafened ? 'muted' : (state.deafened ? 'deafened' : 'live');
    sync.innerHTML = `
      <span class="dc-sync-label">${MK.icon('refresh-cw')}Out of sync? Set what Discord shows:</span>
      <div class="tabs-inline">
        <button type="button" data-sync="live" class="${mic === 'live' ? 'active' : ''}">Live</button>
        <button type="button" data-sync="muted" class="${mic === 'muted' ? 'active' : ''}">Muted</button>
        <button type="button" data-sync="deafened" class="${mic === 'deafened' ? 'active' : ''}">Deafened</button>
      </div>`;
  }

  function renderKeys() {
    if (!root || !state) return;
    const list = root.querySelector('#dcKeys');
    list.innerHTML = KEYS.map((k) => {
      const combo = comboOf(k.which);
      const suggested = state.defaults[k.which];
      const counting = teach && teach.which === k.which;
      return `
        <div class="dc-key-row" data-key-row="${k.which}">
          <div class="list-icon">${MK.icon(k.icon)}</div>
          <div class="dc-key-main">
            <div class="dc-key-title"><strong>${k.label}</strong>${k.optional ? '<span class="badge">Optional</span>' : ''}</div>
            <span class="dc-key-hint">Discord keybind: <b>${esc(k.discord)}</b>. ${esc(k.hint)}</span>
            <span class="dc-key-binds">${bindingChips(k.action)}</span>
          </div>
          <div class="dc-key-controls">
            <div class="dc-combo-wrap">
              <input class="text-input dc-combo mono" data-combo="${k.which}" value="${esc(combo)}" placeholder="${!combo && suggested ? '' : 'Not set'}" spellcheck="false" />
              ${!combo && suggested ? `<button class="dc-suggest" type="button" data-suggest="${k.which}" title="Use the suggested combination">Use ${esc(suggested)}</button>` : ''}
            </div>
            <button class="btn btn-ghost small" type="button" data-record="${k.which}">${MK.icon('keyboard')}Record</button>
            <button class="btn btn-ghost small dc-teach" type="button" data-teach="${k.which}" ${combo ? '' : 'disabled'}
              title="Click Record Keybind in Discord, then this sends the combination to it after 3 seconds">
              ${MK.icon('timer')}${counting ? `Sending in ${teach.left}…` : 'Send in 3 s'}</button>
            <button class="btn btn-ghost small" type="button" data-test="${k.which}" ${combo ? '' : 'disabled'}>${MK.icon('play')}Test</button>
            <button class="btn btn-ghost small" type="button" data-bind="${k.which}" ${combo ? '' : 'disabled'}>${MK.icon('plus')}Bind to key</button>
          </div>
        </div>`;
    }).join('');
  }

  function renderChannels() {
    if (!root || !state) return;
    const list = root.querySelector('#dcChannels');
    if (!state.channels.length) {
      list.innerHTML = `<div class="list-empty">${MK.icon('hash')}<span>No saved channels yet.</span></div>`;
      return;
    }
    list.innerHTML = state.channels.map((c) => {
      const m = /channels\/([^/]+)\/(\d+)/.exec(c.link) || [];
      return `
        <div class="list-row">
          <div class="list-icon">${MK.icon('hash')}</div>
          <div class="list-main"><strong>${esc(c.name)}</strong>
            <span>${m[1] === '@me' ? 'Direct messages' : 'Server …' + esc((m[1] || '?').slice(-6))} · channel …${esc((m[2] || '?').slice(-6))}${chBinding(c.link)}</span></div>
          ${c.valid ? '' : '<span class="badge bad">Invalid link</span>'}
          <button class="btn btn-ghost small" type="button" data-open="${esc(c.id)}">${MK.icon('external-link')}Open</button>
          <button class="btn btn-ghost small" type="button" data-bindch="${esc(c.id)}" title="Bind to a macro key">${MK.icon('plus')}Bind</button>
          <button class="btn btn-ghost small btn-danger" type="button" data-remove="${esc(c.id)}" title="Remove">${MK.icon('trash')}</button>
        </div>`;
    }).join('');
  }

  function renderAll() {
    renderStatus();
    renderSync();
    renderKeys();
    renderChannels();
    renderSetup();
    if (root) MK.hydrate(root);
  }

  function renderSetup() {
    if (!root || !state) return;
    const mute = state.muteCombo || state.defaults.mute;
    const deafen = state.deafenCombo || state.defaults.deafen;
    root.querySelector('#dcSteps').innerHTML = `
      <li><div><b>Open Discord's keybinds.</b> User Settings (gear icon) → <b>Keybinds</b> → <b>Add a Keybind</b>.</div>
        <button class="btn btn-ghost small" type="button" data-act="openSettings">${MK.icon('settings-2')}Open Discord settings</button></li>
      <li><div><b>Toggle mute</b>: set the action to <i>Toggle Mute</i>, click <i>Record Keybind</i> and press <kbd>${esc(mute)}</kbd>.</div></li>
      <li><div><b>Toggle deafen</b>: add another keybind, <i>Toggle Deafen</i>, and press <kbd>${esc(deafen)}</kbd>.</div></li>
      <li><div><b>Optional</b>: <i>Push to Talk (Normal)</i> and <i>Disconnect From Voice Channel</i>. For keys your keyboard doesn't have (F13–F24),
        use <b>Send in 3 s</b> above and click <i>Record Keybind</i> in Discord while it counts down.</div></li>
      <li><div><b>Test it.</b> Join a voice channel, then press Test: Discord's microphone icon should turn red. Press it again to undo.</div>
        <button class="btn btn-primary small" type="button" data-test="mute">${MK.icon('play')}Test mute</button></li>`;
  }

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div id="dcBanner" class="dc-banner hidden"></div>
      <section class="section">
        <div id="dcTiles" class="grid-4"></div>
        <div id="dcSync" class="dc-sync"></div>
      </section>

      <section class="section">
        <div class="section-head"><div><h3>Quick controls</h3><p class="section-sub">Send Discord's keybinds now, or open Discord.</p></div></div>
        <div class="dc-quick">
          <button class="toggle-tile" type="button" data-send="mute">${MK.icon('mic-off')}<span>Toggle mute</span></button>
          <button class="toggle-tile" type="button" data-send="deafen">${MK.icon('headphone-off')}<span>Toggle deafen</span></button>
          <button class="toggle-tile" type="button" data-send="disconnect">${MK.icon('phone-off')}<span>Disconnect</span></button>
          <button class="toggle-tile" type="button" data-act="openDiscord">${MK.icon('brand-discord')}<span>Open Discord</span></button>
          <button class="toggle-tile" type="button" data-act="openSettings">${MK.icon('settings-2')}<span>Discord settings</span></button>
        </div>
      </section>

      <section class="section">
        <div class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="keyboard"></i></span>
            <div><h3>Keybinds</h3><p>Use the same combinations as in Discord. The app presses them for you when a macro key is used.</p></div></div></div>
          <div id="dcKeys" class="dc-keys"></div>
        </div>
      </section>

      <section class="section dc-columns">
        <div class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="wand"></i></span>
            <div><h3>Set up in Discord</h3><p>One-time setup, about a minute.</p></div></div></div>
          <div class="card-body"><ol id="dcSteps" class="dc-steps"></ol></div>
        </div>
        <div class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="hash"></i></span>
            <div><h3>Favourite voice channels</h3><p>Opens the channel in Discord. Whether it also joins voice is up to Discord; usually you click <b>Join Voice</b> once it opens.</p></div></div></div>
          <div class="card-body dc-add">
            <div class="dc-add-row">
              <label class="field dc-add-name"><span>Name</span><input id="dcChName" class="text-input" maxlength="60" placeholder="Squad voice" /></label>
              <label class="field dc-add-link"><span>Channel link</span><input id="dcChLink" class="text-input mono" placeholder="https://discord.com/channels/…" spellcheck="false" /></label>
            </div>
            <div class="row-between"><span class="dc-add-help">Right-click a voice channel in Discord → <b>Copy Link</b>.</span>
              <button id="dcChAdd" class="btn btn-primary small" type="button">${MK.icon('plus')}Save channel</button></div>
          </div>
          <div id="dcChannels" class="dc-channels"></div>
        </div>
      </section>

      <section class="section">
        <div class="dc-note">
          ${MK.icon('info')}
          <div><b>Why keybinds?</b> Discord only lets approved apps control voice directly (its RPC <span class="mono">rpc.voice.write</span> permission),
          so this app presses the keybinds you set up in Discord instead. Mute state can't be read back from Discord, so the
          microphone and sound tiles show what the app last sent; fix them with the buttons above if you also mute inside Discord.
          “In a call” comes from Windows' record of which apps are using the microphone.</div>
        </div>
      </section>`;

    el.addEventListener('click', onClick);
    el.addEventListener('change', (e) => {
      const which = e.target.dataset && e.target.dataset.combo;
      if (which && !recording) MK.send('discord.setCombo', { which, combo: e.target.value.trim() });
    });
    el.addEventListener('keydown', (e) => {
      if (e.target.id === 'dcChLink' && e.key === 'Enter') addChannel();
      if (e.target.dataset && e.target.dataset.combo && e.key === 'Enter') e.target.blur();
    });
    renderAll();
  }

  function addChannel() {
    const link = root.querySelector('#dcChLink').value.trim();
    const name = root.querySelector('#dcChName').value.trim();
    if (!link) {
      MK.toast('Paste a channel link first (right-click a voice channel → Copy Link).', 'error');
      return;
    }
    MK.send('discord.addChannel', { name, link });
  }

  function onClick(e) {
    const btn = e.target.closest('button');
    if (!btn || !root.contains(btn)) return;
    const d = btn.dataset;
    if (d.send) MK.send('discord.send', { which: d.send });
    else if (d.act) MK.send('discord.' + d.act);
    else if (d.record) {
      if (recording === d.record) stopRecording(true); else startRecording(d.record);
    } else if (d.suggest) MK.send('discord.setCombo', { which: d.suggest, combo: state.defaults[d.suggest] });
    else if (d.teach) {
      if (teach && teach.which === d.teach) MK.send('discord.cancelTeach');
      else MK.send('discord.teach', { which: d.teach, delay: 3 });
    } else if (d.test) MK.send('discord.send', { which: d.test });
    else if (d.bind) {
      const k = KEYS.find((x) => x.which === d.bind);
      const targets = { mute: 'toggle', deafen: 'toggle', ptt: 'hold', disconnect: 'voice' };
      MK.bindKey({ type: k.action, target: targets[k.which], label: k.label, name: 'Discord ' + k.label.toLowerCase() });
    } else if (d.sync) {
      MK.send('discord.setState', { muted: d.sync !== 'live', deafened: d.sync === 'deafened' });
    } else if (d.open) MK.send('discord.openChannel', { id: d.open });
    else if (d.bindch) {
      const c = state.channels.find((x) => x.id === d.bindch);
      if (c) MK.bindKey({ type: 'discord.channel', target: c.link, label: c.name, name: c.name });
    } else if (d.remove) MK.send('discord.removeChannel', { id: d.remove });
    else if (btn.id === 'dcChAdd') addChannel();
  }

  MK.registerView({
    id: 'discord',
    title: 'Chat & calls',
    subtitle: 'Discord mute, deafen, push-to-talk and voice channels',
    icon: 'brand-discord',
    order: 45,
    mount,
    onShow() { MK.send('discord.watch', { on: true }); MK.send('discord.get'); renderAll(); },
    onHide() { MK.send('discord.watch', { on: false }); if (recording) stopRecording(true); }
  });

  MK.on('discord.state', (p) => {
    const hadChannels = state ? state.channels.length : -1;
    state = p;
    if (recording) { renderStatus(); renderSync(); renderChannels(); MK.hydrate(root); return; }
    renderAll();
    if (root && hadChannels >= 0 && p.channels.length > hadChannels) {
      root.querySelector('#dcChLink').value = '';
      root.querySelector('#dcChName').value = '';
    }
  });
  MK.on('discord.status', (p) => { status = p; renderStatus(); });
  MK.on('discord.teach', (p) => {
    teach = p.left > 0 ? p : null;
    if (p.sent) MK.toast(`Sent ${p.combo}. Discord's recorder should now show it.`, 'success');
    if (!recording) { renderKeys(); MK.hydrate(root); }
  });
  MK.on('state', () => { if (root && !recording && state) { renderKeys(); renderChannels(); MK.hydrate(root); } });
  MK.send('discord.get');
})();
