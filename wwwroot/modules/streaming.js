/* Streaming view: OBS control (obs-websocket v5), overlays for OBS browser sources and Twitch chat.
   Host module: Modules/Streaming/StreamingModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;


  const st = { obs: null, overlay: null, chat: null };
  let obs = { connected: false, scenes: [], program: '', preview: '', studio: false, record: {}, stream: {}, replay: {}, inputs: [] };
  let root = null;
  let visible = false;
  let tab = 'obs';
  let timerTick = 0;
  const meters = {};
  let previewSample = { nowplaying: true, keys: true, chat: true };

  const $ = (sel) => root && root.querySelector(sel);
  const $$ = (sel) => (root ? Array.from(root.querySelectorAll(sel)) : []);

  function fmtDuration(ms) {
    const s = Math.max(0, Math.floor((ms || 0) / 1000));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const sec = s % 60;
    return `${String(h).padStart(2, '0')}:${String(m).padStart(2, '0')}:${String(sec).padStart(2, '0')}`;
  }

  function copyText(text, what) {
    const done = () => MK.toast(`${what || 'Text'} copied to the clipboard.`, 'success');
    const fallback = () => {
      const ta = document.createElement('textarea');
      ta.value = text;
      ta.style.position = 'fixed';
      ta.style.opacity = '0';
      document.body.appendChild(ta);
      ta.select();
      try { document.execCommand('copy'); done(); } catch (e) { MK.toast('Copy failed.', 'error'); }
      ta.remove();
    };
    if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(done, fallback);
    else fallback();
  }

  /* ---------------- Layout ---------------- */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div class="strm-top row-between">
        <div class="tab-bar strm-tabbar" id="strmTabs">
          <button type="button" data-tab="obs" class="active"><i data-icon="clapperboard"></i>OBS</button>
          <button type="button" data-tab="overlays"><i data-icon="layers"></i>Overlays</button>
          <button type="button" data-tab="chat"><i data-icon="message-square"></i>Chat</button>
        </div>
        <div class="row strm-status" id="strmStatus"></div>
      </div>

      <section class="strm-pane" data-pane="obs">
        <div class="card strm-conn" id="strmConn">
          <div class="card-head">
            <div class="card-title">
              <div class="card-icon"><i data-icon="clapperboard"></i></div>
              <div><h3>OBS Studio</h3><p id="strmConnSub">obs-websocket v5 (built into OBS 28 and newer)</p></div>
            </div>
            <div class="card-actions">
              <span class="badge" id="strmConnBadge">Disconnected</span>
              <button class="btn btn-ghost small" id="strmConnSettings" type="button"><i data-icon="sliders"></i>Connection</button>
              <button class="btn btn-primary small" id="strmConnBtn" type="button"><i data-icon="plug"></i>Connect</button>
            </div>
          </div>
          <div class="card-body strm-conn-form" id="strmConnForm">
            <div class="strm-form-grid">
              <label class="field"><span>Host</span><input class="text-input" id="strmHost" placeholder="127.0.0.1" spellcheck="false"></label>
              <label class="field"><span>Port</span><input class="text-input" id="strmPort" type="number" min="1" max="65535" placeholder="4455"></label>
              <label class="field"><span>Password</span><input class="text-input" id="strmPass" type="password" autocomplete="off" placeholder="Leave empty to keep"></label>
              <div class="field strm-form-actions"><span>&nbsp;</span>
                <div class="row"><button class="btn btn-primary" id="strmSaveConn" type="button"><i data-icon="plug"></i>Save and connect</button>
                <button class="btn btn-ghost" id="strmClearPass" type="button" title="Forget the saved password">Clear password</button></div>
              </div>
            </div>
            <p class="hint">In OBS open <b>Tools &gt; WebSocket Server Settings</b>, tick <b>Enable WebSocket server</b> and copy the port and password with <b>Show Connect Info</b>. The password is stored encrypted for your Windows account.</p>
            <div class="status-line err" id="strmConnErr"></div>
          </div>
        </div>

        <div id="strmObsBody">
          <div class="grid-3 strm-outputs">
            <div class="strm-output" id="strmRecord">
              <div class="row-between"><div class="stat-label"><i data-icon="circle-dot"></i>Recording</div><span class="badge" data-role="phase">Off</span></div>
              <div class="strm-timer" data-role="timer">00:00:00</div>
              <div class="row strm-output-actions">
                <button class="btn btn-primary small" data-act="toggle" type="button"><i data-icon="circle-dot"></i><span>Start</span></button>
                <button class="icon-btn" data-act="pause" type="button" title="Pause / resume recording"><i data-icon="pause"></i></button>
                <button class="icon-btn" data-bind="streaming.record" type="button" title="Bind to a macro key"><i data-icon="keyboard"></i></button>
              </div>
            </div>
            <div class="strm-output" id="strmStream">
              <div class="row-between"><div class="stat-label"><i data-icon="radio"></i>Streaming</div><span class="badge" data-role="phase">Off</span></div>
              <div class="strm-timer" data-role="timer">00:00:00</div>
              <div class="row strm-output-actions">
                <button class="btn btn-primary small" data-act="toggle" type="button"><i data-icon="radio"></i><span>Go live</span></button>
                <button class="icon-btn" data-bind="streaming.stream" type="button" title="Bind to a macro key"><i data-icon="keyboard"></i></button>
              </div>
            </div>
            <div class="strm-output" id="strmReplay">
              <div class="row-between"><div class="stat-label"><i data-icon="history"></i>Replay buffer</div><span class="badge" data-role="phase">Off</span></div>
              <div class="strm-replay-note" data-role="note">Saves the last seconds of gameplay.</div>
              <div class="row strm-output-actions">
                <button class="btn btn-primary small" data-act="save" type="button"><i data-icon="save"></i><span>Save replay</span></button>
                <button class="btn btn-ghost small" data-act="toggle" type="button"><i data-icon="power"></i><span>Start</span></button>
                <button class="icon-btn" data-bind="streaming.replay" type="button" title="Bind 'save replay' to a macro key"><i data-icon="keyboard"></i></button>
              </div>
            </div>
          </div>

          <div class="strm-obs-grid">
            <div class="card">
              <div class="card-head">
                <div class="card-title"><div class="card-icon"><i data-icon="layers"></i></div>
                  <div><h3>Scenes</h3><p id="strmSceneSub">Click a scene to switch to it.</p></div></div>
                <div class="card-actions">
                  <label class="row strm-switch-label" title="Studio mode: clicks pick the preview, Transition sends it live"><span>Studio mode</span>
                    <span class="switch"><input type="checkbox" id="strmStudio"><span class="slider"></span></span></label>
                  <button class="btn btn-primary small" id="strmTransition" type="button"><i data-icon="arrow-right-left"></i>Transition</button>
                </div>
              </div>
              <div class="card-body"><div class="strm-scenes" id="strmScenes"></div></div>
            </div>
            <div class="card">
              <div class="card-head">
                <div class="card-title"><div class="card-icon"><i data-icon="sliders"></i></div>
                  <div><h3>Audio mixer</h3><p>Mute, volume and live levels of OBS audio sources.</p></div></div>
              </div>
              <div class="card-body"><div class="strm-mixer" id="strmMixer"></div></div>
            </div>
          </div>
        </div>
      </section>

      <section class="strm-pane hidden" data-pane="overlays">
        <div class="card">
          <div class="card-head">
            <div class="card-title"><div class="card-icon"><i data-icon="server"></i></div>
              <div><h3>Overlay server</h3><p id="strmSrvSub">Serves overlays to OBS on this PC only (127.0.0.1).</p></div></div>
            <div class="card-actions">
              <label class="field strm-port-field"><input class="text-input" id="strmSrvPort" type="number" min="1024" max="65535" title="Port"></label>
              <span class="switch" title="Run the overlay server"><input type="checkbox" id="strmSrvOn"><span class="slider"></span></span>
            </div>
          </div>
          <div class="card-body">
            <div class="strm-theme">
              <label class="field"><span>Accent</span><div class="row"><input type="color" id="strmAccent" class="strm-color"><span class="mono dim" id="strmAccentHex"></span></div></label>
              <label class="field"><span>Card style</span><select class="select" id="strmNpStyle"><option value="card">Card</option><option value="minimal">Minimal</option><option value="bar">Bar</option></select></label>
              <label class="field"><span>Card position</span><select class="select" id="strmNpPos"></select></label>
              <label class="field"><span>Keys position</span><select class="select" id="strmKeysPos"></select></label>
              <label class="field"><span>Chat fade</span><select class="select" id="strmChatFade"><option value="0">Keep messages</option><option value="15">15 seconds</option><option value="30">30 seconds</option><option value="60">1 minute</option><option value="120">2 minutes</option></select></label>
              <div class="field"><span>Options</span>
                <div class="row strm-opts">
                  <label class="row strm-switch-label"><span class="switch"><input type="checkbox" id="strmNpHide"><span class="slider"></span></span><span>Hide when paused</span></label>
                  <label class="row strm-switch-label"><span class="switch"><input type="checkbox" id="strmChatBubbles"><span class="slider"></span></span><span>Chat bubbles</span></label>
                </div>
              </div>
            </div>
            <div class="status-line err" id="strmSrvErr"></div>
          </div>
        </div>
        <div class="strm-overlays" id="strmOverlays"></div>
        <p class="hint strm-obs-hint">In OBS: <b>Sources</b> &gt; <b>+</b> &gt; <b>Browser</b>, paste the URL, set width 1920 and height 1080, and leave the background transparent. Previews use sample data unless you switch them to Live.</p>
      </section>

      <section class="strm-pane hidden" data-pane="chat">
        <div class="strm-chat-grid">
          <div class="card strm-chat-card">
            <div class="card-head">
              <div class="card-title"><div class="card-icon strm-twitch-icon"><i data-icon="twitch"></i></div>
                <div><h3>Twitch chat</h3><p id="strmChatSub">Read-only, anonymous. No login needed.</p></div></div>
              <div class="card-actions">
                <input class="text-input strm-channel" id="strmChannel" placeholder="channel name" spellcheck="false">
                <button class="btn btn-primary small" id="strmChatBtn" type="button"><i data-icon="plug"></i>Join</button>
              </div>
            </div>
            <div class="strm-chat-list" id="strmChatList"></div>
          </div>
          <div class="stack">
            <div class="stat-tile">
              <div class="stat-label"><i data-icon="users"></i>Viewers</div>
              <div class="stat-value" id="strmViewers">-</div>
              <div class="stat-sub" id="strmViewersSub">Needs Twitch API credentials</div>
            </div>
            <div class="card">
              <div class="card-head"><div class="card-title"><div class="card-icon"><i data-icon="key"></i></div>
                <div><h3>Twitch API (optional)</h3><p>Adds the viewer count and badge images.</p></div></div></div>
              <div class="card-body stack">
                <ol class="strm-steps">
                  <li>Open <a href="https://dev.twitch.tv/console/apps" class="strm-link" data-open>dev.twitch.tv/console/apps</a> and sign in.</li>
                  <li><b>Register Your Application</b>: any name, OAuth redirect <span class="mono">http://localhost</span>, category <b>Other</b>, client type <b>Confidential</b>.</li>
                  <li>Open <b>Manage</b>, copy the <b>Client ID</b>, then <b>New Secret</b> and copy it.</li>
                  <li>Paste both here. They are stored encrypted and only used for an app access token.</li>
                </ol>
                <label class="field"><span>Client ID</span><input class="text-input mono" id="strmClientId" spellcheck="false" autocomplete="off"></label>
                <label class="field"><span>Client secret</span><input class="text-input mono" id="strmClientSecret" type="password" autocomplete="off"></label>
                <div class="row"><button class="btn btn-primary small" id="strmTwitchSave" type="button"><i data-icon="save"></i>Save</button>
                  <button class="btn btn-ghost small btn-danger" id="strmTwitchClear" type="button"><i data-icon="trash"></i>Remove</button></div>
                <div class="status-line" id="strmHelixStatus"></div>
              </div>
            </div>
            <div class="notice warn strm-yt"><i data-icon="youtube"></i><div><b>YouTube live chat is not included.</b> It needs a Google API key plus the stream's live chat id, and polling it uses up the default daily API quota within hours. Add YouTube's pop-out chat as a browser source instead.</div></div>
          </div>
        </div>
      </section>`;

    const positions = [['tl', 'Top left'], ['tc', 'Top center'], ['tr', 'Top right'], ['bl', 'Bottom left'], ['bc', 'Bottom center'], ['br', 'Bottom right']];
    ['#strmNpPos', '#strmKeysPos'].forEach((sel) => { $(sel).innerHTML = positions.map(([v, l]) => `<option value="${v}">${l}</option>`).join(''); });

    $$('#strmTabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));

    // OBS connection
    $('#strmConnSettings').addEventListener('click', () => $('#strmConn').classList.toggle('open'));
    $('#strmConnBtn').addEventListener('click', () => {
      const s = st.obs && st.obs.state;
      if (s === 'connected' || s === 'connecting') MK.send('streaming.obsDisconnect', {});
      else MK.send('streaming.obsConnect', {});
    });
    $('#strmSaveConn').addEventListener('click', () => {
      MK.send('streaming.obsSave', { host: $('#strmHost').value.trim(), port: Number($('#strmPort').value) || 4455, password: $('#strmPass').value });
      $('#strmPass').value = '';
    });
    $('#strmClearPass').addEventListener('click', () => {
      MK.send('streaming.obsSave', { host: $('#strmHost').value.trim(), port: Number($('#strmPort').value) || 4455, clearPassword: true });
    });

    // Outputs
    $('#strmRecord [data-act="toggle"]').addEventListener('click', () => MK.send('streaming.record', { mode: 'toggle' }));
    $('#strmRecord [data-act="pause"]').addEventListener('click', () => MK.send('streaming.record', { mode: obs.record.paused ? 'resume' : 'pause' }));
    $('#strmStream [data-act="toggle"]').addEventListener('click', () => {
      if (!obs.stream.active && !confirm('Start streaming now? This goes live on your configured service.')) return;
      MK.send('streaming.stream', { mode: 'toggle' });
    });
    $('#strmReplay [data-act="save"]').addEventListener('click', () => MK.send('streaming.replay', { mode: 'save' }));
    $('#strmReplay [data-act="toggle"]').addEventListener('click', () => MK.send('streaming.replay', { mode: obs.replay.active ? 'stop' : 'start' }));
    $$('[data-bind]').forEach((b) => b.addEventListener('click', () => {
      const type = b.dataset.bind;
      const target = type === 'streaming.replay' ? 'save' : 'toggle';
      const label = { 'streaming.record': 'Toggle recording', 'streaming.stream': 'Toggle streaming', 'streaming.replay': 'Save replay' }[type];
      MK.bindKey({ type, target, label, name: label });
    }));

    // Scenes
    $('#strmStudio').addEventListener('change', (e) => MK.send('streaming.studio', { on: e.target.checked }));
    $('#strmTransition').addEventListener('click', () => MK.send('streaming.transition', {}));
    $('#strmScenes').addEventListener('click', (e) => {
      const bind = e.target.closest('[data-bind-scene]');
      if (bind) {
        e.stopPropagation();
        const name = bind.dataset.bindScene;
        MK.bindKey({ type: 'streaming.scene', target: name, label: 'Scene: ' + name, name });
        return;
      }
      const btn = e.target.closest('[data-scene]');
      if (btn) MK.send('streaming.scene', { name: btn.dataset.scene });
    });

    // Mixer
    $('#strmMixer').addEventListener('click', (e) => {
      const mute = e.target.closest('[data-mute]');
      if (mute) {
        const input = obs.inputs.find((i) => i.name === mute.dataset.mute);
        MK.send('streaming.mute', { name: mute.dataset.mute, muted: input ? !input.muted : undefined });
        return;
      }
      const bind = e.target.closest('[data-bind-input]');
      if (bind) {
        const name = bind.dataset.bindInput;
        MK.bindKey({ type: 'streaming.mute', target: name, label: 'Mute ' + name, name: 'Mute ' + name });
      }
    });
    $('#strmMixer').addEventListener('input', (e) => {
      const range = e.target.closest('input[data-volume]');
      if (!range) return;
      MK.setRangeFill(range);
      const label = range.parentElement.querySelector('.range-value');
      if (label) label.textContent = dbLabel(Number(range.value));
      clearTimeout(range._t);
      range._t = setTimeout(() => MK.send('streaming.volume', { name: range.dataset.volume, db: Number(range.value) }), 80);
    });

    // Overlays
    $('#strmSrvOn').addEventListener('change', saveOverlay);
    $('#strmSrvPort').addEventListener('change', saveOverlay);
    ['#strmNpStyle', '#strmNpPos', '#strmKeysPos', '#strmChatFade', '#strmNpHide', '#strmChatBubbles'].forEach((sel) => $(sel).addEventListener('change', saveOverlay));
    $('#strmAccent').addEventListener('input', () => { $('#strmAccentHex').textContent = $('#strmAccent').value; });
    $('#strmAccent').addEventListener('change', saveOverlay);
    $('#strmOverlays').addEventListener('click', (e) => {
      const copy = e.target.closest('[data-copy]');
      if (copy) { copyText(overlayUrl(copy.dataset.copy, false), 'Overlay URL'); return; }
      const open = e.target.closest('[data-open-overlay]');
      if (open) { window.open(overlayUrl(open.dataset.openOverlay, previewSample[open.dataset.openOverlay]), '_blank'); return; }
      const mode = e.target.closest('[data-sample]');
      if (mode) {
        previewSample[mode.dataset.sample] = mode.dataset.value === 'sample';
        renderOverlays(true);
      }
    });

    // Chat
    $('#strmChatBtn').addEventListener('click', () => {
      const s = st.chat && st.chat.state;
      if (s === 'connected' || s === 'connecting' || (s === 'error' && st.chat.channel)) MK.send('streaming.chatDisconnect', {});
      else MK.send('streaming.chatConnect', { channel: $('#strmChannel').value });
    });
    $('#strmChannel').addEventListener('keydown', (e) => { if (e.key === 'Enter') MK.send('streaming.chatConnect', { channel: $('#strmChannel').value }); });
    $('#strmTwitchSave').addEventListener('click', () => {
      MK.send('streaming.twitchSave', { clientId: $('#strmClientId').value, clientSecret: $('#strmClientSecret').value });
      $('#strmClientSecret').value = '';
    });
    $('#strmTwitchClear').addEventListener('click', () => {
      if (confirm('Remove the saved Twitch client ID and secret?')) MK.send('streaming.twitchSave', { clear: true });
    });
    root.addEventListener('click', (e) => {
      const a = e.target.closest('a[data-open]');
      if (a) { e.preventDefault(); window.open(a.href, '_blank'); }
    });

    const ro = new ResizeObserver(() => fitPreviews());
    ro.observe($('#strmOverlays'));

    renderObs();
    renderChatEmpty();
  }

  function setTab(name) {
    tab = name;
    $$('#strmTabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === name));
    $$('.strm-pane').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== name));
    if (name === 'overlays') { renderOverlays(false); fitPreviews(); }
    if (name === 'chat') scrollChat(true);
  }

  /* ---------------- State ---------------- */

  function renderState() {
    if (!root || !st.obs) return;
    const o = st.obs;
    const badge = $('#strmConnBadge');
    const states = { connected: ['ok', 'Connected'], connecting: ['warn', 'Connecting'], error: ['bad', 'Not connected'], disconnected: ['', 'Disconnected'] };
    const [cls, label] = states[o.state] || states.disconnected;
    badge.className = 'badge ' + cls;
    badge.textContent = label;
    const btn = $('#strmConnBtn');
    const live = o.state === 'connected' || o.state === 'connecting';
    btn.innerHTML = live ? MK.icon('unplug') + 'Disconnect' : MK.icon('plug') + 'Connect';
    btn.className = 'btn small ' + (live ? 'btn-ghost' : 'btn-primary');
    $('#strmConnSub').textContent = o.state === 'connected'
      ? `ws://${o.host}:${o.port}` + (o.obsVersion ? ` · OBS ${o.obsVersion}` : '') + (o.wsVersion ? ` · websocket ${o.wsVersion}` : '')
      : `ws://${o.host}:${o.port} · obs-websocket v5 (OBS 28 and newer)`;
    const err = $('#strmConnErr');
    err.innerHTML = o.error && o.state !== 'connected' ? MK.icon('circle-alert') + esc(o.error) : '';
    if (document.activeElement !== $('#strmHost')) $('#strmHost').value = o.host;
    if (document.activeElement !== $('#strmPort')) $('#strmPort').value = o.port;
    $('#strmPass').placeholder = o.hasPassword ? 'Saved (leave empty to keep)' : 'No password';
    $('#strmClearPass').classList.toggle('hidden', !o.hasPassword);
    // Show the form until connected once.
    if (o.state !== 'connected' && !$('#strmConn').dataset.touched) $('#strmConn').classList.add('open');
    if (o.state === 'connected' && !$('#strmConn').dataset.touched) { $('#strmConn').classList.remove('open'); $('#strmConn').dataset.touched = '1'; }
    $('#strmObsBody').classList.toggle('strm-disabled', o.state !== 'connected');

    renderStatusChips();
    renderOverlayState();
    renderChatState();
    MK.hydrate(root);
  }

  function renderStatusChips() {
    const o = st.obs || {};
    const c = st.chat || {};
    const v = st.overlay || {};
    const chip = (on, icon, text, title) => `<span class="strm-chip ${on ? 'on' : ''}" title="${esc(title)}">${MK.icon(icon)}${esc(text)}</span>`;
    $('#strmStatus').innerHTML =
      chip(o.state === 'connected', 'clapperboard', o.state === 'connected' ? 'OBS' : 'OBS offline', 'OBS connection') +
      chip(v.running, 'server', v.running ? `Overlays :${v.port}` : 'Overlays off', 'Overlay server') +
      chip(c.state === 'connected', 'twitch', c.state === 'connected' ? '#' + c.channel : 'Chat off', 'Twitch chat');
  }

  /* ---------------- OBS ---------------- */

  function dbLabel(db) { return db <= -60 ? '-inf' : (db > 0 ? '+' : '') + db.toFixed(1); }

  function renderObs() {
    if (!root) return;
    const connected = obs.connected;
    // Scenes
    const scenesEl = $('#strmScenes');
    if (!connected) scenesEl.innerHTML = `<div class="list-empty">Connect to OBS to see its scenes.</div>`;
    else if (!obs.scenes.length) scenesEl.innerHTML = `<div class="list-empty">OBS has no scenes.</div>`;
    else {
      scenesEl.innerHTML = obs.scenes.map((name) => {
        const live = name === obs.program;
        const prev = obs.studio && name === obs.preview;
        return `<button type="button" class="strm-scene ${live ? 'live' : ''} ${prev ? 'preview' : ''}" data-scene="${esc(name)}">
          <span class="strm-scene-name">${esc(name)}</span>
          ${live ? '<span class="strm-tag live">LIVE</span>' : ''}${prev ? '<span class="strm-tag preview">PREVIEW</span>' : ''}
          <span class="strm-scene-bind" data-bind-scene="${esc(name)}" title="Bind this scene to a macro key">${MK.icon('keyboard')}</span>
        </button>`;
      }).join('');
    }
    $('#strmStudio').checked = Boolean(obs.studio);
    $('#strmStudio').disabled = !connected;
    $('#strmTransition').classList.toggle('hidden', !obs.studio);
    $('#strmSceneSub').textContent = obs.studio ? 'Studio mode: click picks the preview, Transition sends it live.' : 'Click a scene to switch to it.';

    // Mixer (rebuild only when the input set changes, so sliders keep focus)
    const mixer = $('#strmMixer');
    const sig = obs.inputs.map((i) => i.name).join('\u0001') + '|' + connected;
    if (mixer.dataset.sig !== sig) {
      mixer.dataset.sig = sig;
      if (!connected) mixer.innerHTML = `<div class="list-empty">Connect to OBS to see its audio sources.</div>`;
      else if (!obs.inputs.length) mixer.innerHTML = `<div class="list-empty">No audio sources in OBS.</div>`;
      else {
        mixer.innerHTML = obs.inputs.map((i) => `
          <div class="strm-input" data-input="${esc(i.name)}">
            <button type="button" class="icon-btn strm-mute" data-mute="${esc(i.name)}" title="Mute / unmute"></button>
            <div class="strm-input-main">
              <div class="row-between"><strong>${esc(i.name)}</strong>
                <span class="strm-input-bind" data-bind-input="${esc(i.name)}" title="Bind mute to a macro key">${MK.icon('keyboard')}</span></div>
              <div class="strm-meter"><span data-ch="0"></span><span data-ch="1"></span></div>
              <div class="range-row"><input type="range" class="range" min="-60" max="0" step="0.5" data-volume="${esc(i.name)}"><span class="range-value"></span></div>
            </div>
          </div>`).join('');
      }
    }
    obs.inputs.forEach((i) => {
      const row = mixer.querySelector(`[data-input="${CSS.escape(i.name)}"]`);
      if (!row) return;
      const mute = row.querySelector('[data-mute]');
      mute.classList.toggle('is-muted', i.muted);
      mute.innerHTML = MK.icon(i.muted ? 'volume-x' : 'volume-2');
      row.classList.toggle('muted', i.muted);
      const range = row.querySelector('input[data-volume]');
      if (document.activeElement !== range) {
        range.value = Math.max(-60, Math.min(0, i.volumeDb));
        MK.setRangeFill(range);
        row.querySelector('.range-value').textContent = dbLabel(Number(range.value));
      }
    });

    // Outputs
    renderOutputs();
    const replay = $('#strmReplay');
    const rp = obs.replay || {};
    const rpBadge = replay.querySelector('[data-role="phase"]');
    rpBadge.className = 'badge ' + (rp.active ? 'ok' : '');
    rpBadge.textContent = !connected ? 'Off' : (!rp.available ? 'Not set up' : (rp.active ? 'Running' : 'Stopped'));
    replay.querySelector('[data-role="note"]').textContent = !rp.available && connected
      ? 'Turn it on in OBS: Settings > Output > Replay Buffer.'
      : (rp.last ? 'Last saved: ' + rp.last.split(/[\\/]/).pop() : 'Saves the last seconds of gameplay.');
    replay.querySelector('[data-act="save"]').disabled = !connected || !rp.active;
    const rpToggle = replay.querySelector('[data-act="toggle"]');
    rpToggle.disabled = !connected || !rp.available;
    rpToggle.querySelector('span').textContent = rp.active ? 'Stop' : 'Start';
    $$('.strm-outputs button').forEach((b) => { if (!connected && !b.dataset.bind) b.disabled = true; });

    registerDynamicActions();
  }

  function outputElapsed(o) {
    if (!o || !o.active) return 0;
    let ms = o.durationMs || 0;
    if (!o.paused && o.sampledAt) ms += Math.max(0, Date.now() - o.sampledAt);
    return ms;
  }

  function renderOutputs() {
    if (!root) return;
    const connected = obs.connected;
    [['#strmRecord', obs.record || {}, 'Start', 'Stop', 'circle-dot'], ['#strmStream', obs.stream || {}, 'Go live', 'End stream', 'radio']].forEach(([sel, o, startLabel, stopLabel, icon]) => {
      const el = $(sel);
      el.classList.toggle('active', Boolean(o.active));
      el.classList.toggle('paused', Boolean(o.paused));
      const phase = el.querySelector('[data-role="phase"]');
      const labels = { starting: 'Starting', stopping: 'Stopping', reconnecting: 'Reconnecting', paused: 'Paused' };
      phase.textContent = labels[o.phase] || (o.active ? (sel === '#strmStream' ? 'Live' : 'Recording') : 'Off');
      phase.className = 'badge ' + (o.active ? (o.paused || o.phase === 'reconnecting' ? 'warn' : 'bad') : '');
      el.querySelector('[data-role="timer"]').textContent = fmtDuration(outputElapsed(o));
      const toggle = el.querySelector('[data-act="toggle"]');
      toggle.disabled = !connected || o.phase === 'starting' || o.phase === 'stopping';
      toggle.className = 'btn small ' + (o.active ? 'btn-ghost btn-danger' : 'btn-primary');
      toggle.innerHTML = MK.icon(o.active ? 'square' : icon) + `<span>${o.active ? stopLabel : startLabel}</span>`;
      const pause = el.querySelector('[data-act="pause"]');
      if (pause) {
        pause.disabled = !connected || !o.active;
        pause.innerHTML = MK.icon(o.paused ? 'play' : 'pause');
      }
    });
  }

  function renderMeters() {
    const mixer = $('#strmMixer');
    if (!mixer) return;
    Object.keys(meters).forEach((name) => {
      const row = mixer.querySelector(`[data-input="${CSS.escape(name)}"]`);
      if (!row) return;
      const levels = meters[name] || [];
      row.querySelectorAll('.strm-meter span').forEach((bar, i) => {
        const mul = levels[i] ?? levels[0] ?? 0;
        const db = mul > 0 ? 20 * Math.log10(mul) : -100;
        const pct = Math.max(0, Math.min(100, ((db + 60) / 60) * 100));
        bar.style.width = pct.toFixed(1) + '%';
        bar.className = db > -9 ? 'hot' : (db > -20 ? 'warm' : '');
      });
    });
  }

  let registeredScenes = '';
  function registerDynamicActions() {
    const sig = obs.scenes.join('\u0001') + '|' + obs.inputs.map((i) => i.name).join('\u0001');
    if (sig === registeredScenes) return;
    registeredScenes = sig;
    MK.unregisterActions('streaming.scene');
    MK.unregisterActions('streaming.mute');
    MK.registerActions([
      { type: 'streaming.scene', target: '', label: 'OBS: switch scene', icon: 'layers', group: 'Streaming', matchAnyTarget: true, hidden: true },
      { type: 'streaming.mute', target: '', label: 'OBS: mute input', icon: 'volume-x', group: 'Streaming', matchAnyTarget: true, hidden: true }
    ].concat(obs.scenes.slice(0, 40).map((name) => ({ type: 'streaming.scene', target: name, label: 'Scene: ' + name, icon: 'layers', group: 'OBS scenes' })))
      .concat(obs.inputs.slice(0, 30).map((i) => ({ type: 'streaming.mute', target: i.name, label: 'Mute ' + i.name, icon: 'volume-x', group: 'OBS audio' }))));
  }

  /* ---------------- Overlays ---------------- */

  function overlayUrl(kind, sample) {
    const v = st.overlay || {};
    const base = `http://127.0.0.1:${v.port || 8790}/overlay/${kind}`;
    const q = new URLSearchParams();
    if (kind === 'nowplaying') {
      q.set('style', v.npStyle || 'card');
      q.set('pos', v.npPosition || 'bl');
      if (v.npHidePaused === false) q.set('hide', '0');
    } else if (kind === 'keys') {
      q.set('pos', v.keysPosition || 'bc');
    } else if (kind === 'chat') {
      q.set('fade', String(v.chatFade ?? 30));
      if (v.chatBubbles === false) q.set('bubbles', '0');
    }
    q.set('accent', (v.accent || '6c7bff').replace('#', ''));
    if (sample) q.set('demo', '1');
    return base + '?' + q.toString();
  }

  function renderOverlayState() {
    const v = st.overlay;
    if (!v) return;
    if (document.activeElement !== $('#strmSrvPort')) $('#strmSrvPort').value = v.port;
    $('#strmSrvOn').checked = v.enabled;
    $('#strmAccent').value = '#' + v.accent;
    $('#strmAccentHex').textContent = '#' + v.accent;
    $('#strmNpStyle').value = v.npStyle;
    $('#strmNpPos').value = v.npPosition;
    $('#strmKeysPos').value = v.keysPosition;
    $('#strmChatFade').value = String(v.chatFade);
    if ($('#strmChatFade').value !== String(v.chatFade)) {
      $('#strmChatFade').insertAdjacentHTML('beforeend', `<option value="${v.chatFade}">${v.chatFade} seconds</option>`);
      $('#strmChatFade').value = String(v.chatFade);
    }
    $('#strmNpHide').checked = v.npHidePaused;
    $('#strmChatBubbles').checked = v.chatBubbles;
    $('#strmSrvSub').innerHTML = v.running
      ? `Running on <b>127.0.0.1:${v.port}</b> (this PC only)` + (v.clients ? ` · ${v.clients} live source${v.clients === 1 ? '' : 's'}` : '')
      : 'Off. Turn it on to serve overlays to OBS on this PC only (127.0.0.1).';
    $('#strmSrvErr').innerHTML = v.error ? MK.icon('circle-alert') + esc(v.error) : '';
    renderOverlays(false);
  }

  function saveOverlay() {
    MK.send('streaming.overlaySave', {
      enabled: $('#strmSrvOn').checked,
      port: Number($('#strmSrvPort').value) || 8790,
      accent: $('#strmAccent').value.replace('#', ''),
      npStyle: $('#strmNpStyle').value,
      npPosition: $('#strmNpPos').value,
      keysPosition: $('#strmKeysPos').value,
      chatFade: Number($('#strmChatFade').value),
      npHidePaused: $('#strmNpHide').checked,
      chatBubbles: $('#strmChatBubbles').checked
    });
  }

  const overlayDefs = [
    { kind: 'nowplaying', title: 'Now playing', icon: 'music', text: 'Cover, title and artist of what is playing (Spotify, browsers, players), live.' },
    { kind: 'keys', title: 'Key presses', icon: 'keyboard', text: 'Shows the keys you press, for tutorials and speedruns.' },
    { kind: 'chat', title: 'Chat', icon: 'message-square', text: 'Twitch chat with badges, colours and emotes. Join a channel in the Chat tab.' }
  ];

  let overlaySig = '';
  function renderOverlays(force) {
    if (!root || tab !== 'overlays' || !st.overlay) return;
    const v = st.overlay;
    const sig = JSON.stringify([v.running, v.port, v.accent, v.npStyle, v.npPosition, v.npHidePaused, v.keysPosition, v.chatFade, v.chatBubbles, v.keysAvailable, v.mediaAvailable, previewSample]);
    if (!force && sig === overlaySig) return;
    overlaySig = sig;
    $('#strmOverlays').innerHTML = overlayDefs.map((d) => {
      const url = overlayUrl(d.kind, false);
      const sample = previewSample[d.kind];
      let note = '';
      if (d.kind === 'keys' && !v.keysAvailable) note = '<span class="badge warn">Key source not installed</span>';
      if (d.kind === 'nowplaying' && !v.mediaAvailable) note = '<span class="badge warn">Media module off</span>';
      return `<div class="card strm-ov">
        <div class="strm-ov-head">
          <div class="row"><div class="list-icon">${MK.icon(d.icon)}</div><div class="list-main"><strong>${d.title}</strong><span>${d.text}</span></div></div>
          ${note}
        </div>
        <div class="strm-url-row">
          <input class="text-input mono" readonly value="${esc(url)}" title="${esc(url)}">
          <button class="btn btn-primary small" type="button" data-copy="${d.kind}">${MK.icon('copy')}Copy URL for OBS</button>
        </div>
        <div class="strm-preview" data-preview="${d.kind}">
          ${v.running
            ? `<iframe src="${esc(overlayUrl(d.kind, sample))}" title="${d.title} preview" tabindex="-1"></iframe>`
            : `<div class="strm-preview-off">${MK.icon('server')}<span>Turn on the overlay server to preview</span></div>`}
        </div>
          <div class="strm-preview-foot">
            <div class="tabs-inline">
              <button type="button" class="${sample ? 'active' : ''}" data-sample="${d.kind}" data-value="sample">Sample</button>
              <button type="button" class="${sample ? '' : 'active'}" data-sample="${d.kind}" data-value="live">Live</button>
            </div>
            <button class="icon-btn" type="button" data-open-overlay="${d.kind}" title="Open in the browser" ${v.running ? '' : 'disabled'}>${MK.icon('external-link')}</button>
          </div>
      </div>`;
    }).join('');
    fitPreviews();
  }

  function fitPreviews() {
    $$('.strm-preview').forEach((box) => {
      const frame = box.querySelector('iframe');
      if (!frame) return;
      const scale = box.clientWidth / 800;
      frame.style.transform = `scale(${scale})`;
    });
  }

  /* ---------------- Chat ---------------- */

  function renderChatState() {
    const c = st.chat;
    if (!c) return;
    const btn = $('#strmChatBtn');
    const active = c.state === 'connected' || c.state === 'connecting' || (c.state === 'error' && c.channel && c.error && !/does not exist|suspended/i.test(c.error));
    btn.innerHTML = active ? MK.icon('unplug') + 'Leave' : MK.icon('plug') + 'Join';
    btn.className = 'btn small ' + (active ? 'btn-ghost' : 'btn-primary');
    if (document.activeElement !== $('#strmChannel') && c.channel) $('#strmChannel').value = c.channel;
    const sub = $('#strmChatSub');
    if (c.state === 'connected') sub.innerHTML = `Connected to <b>#${esc(c.channel)}</b>` + (c.live ? ' · <span class="strm-live-dot"></span>Live' : '');
    else if (c.state === 'connecting') sub.textContent = 'Connecting to #' + c.channel + '...';
    else if (c.error) sub.innerHTML = `<span class="strm-err-text">${esc(c.error)}</span>`;
    else sub.textContent = 'Read-only, anonymous. No login needed.';

    $('#strmViewers').textContent = c.viewers >= 0 ? Number(c.viewers).toLocaleString() : '-';
    $('#strmViewersSub').textContent = !c.hasCredentials ? 'Add Twitch API credentials below'
      : (c.helixError ? c.helixError : (c.state !== 'connected' && c.viewers < 0 ? 'Join a channel' : (c.live ? (c.title || 'Live now') : 'Offline')));
    $('#strmClientId').placeholder = c.hasCredentials ? 'Saved: ' + c.clientIdHint : 'e.g. abcd1234...';
    $('#strmClientSecret').placeholder = c.hasCredentials ? 'Saved (leave empty to keep)' : '';
    $('#strmTwitchClear').classList.toggle('hidden', !c.hasCredentials);
    const hs = $('#strmHelixStatus');
    hs.className = 'status-line ' + (c.helixError ? 'err' : (c.hasCredentials ? 'ok' : ''));
    hs.innerHTML = c.helixError ? MK.icon('circle-alert') + esc(c.helixError) : (c.hasCredentials ? MK.icon('circle-check') + 'Credentials saved, encrypted for your Windows account.' : '');
  }

  const shortBadge = { broadcaster: 'HOST', moderator: 'MOD', vip: 'VIP', subscriber: 'SUB', founder: 'SUB', partner: 'OK', premium: 'PRIME', turbo: 'TURBO', staff: 'STAFF' };

  function chatHtml(m) {
    const color = /^#[0-9a-f]{6}$/i.test(m.color || '') ? m.color : '#b3bbff';
    const badges = (m.badges || []).map((b) => b.image
      ? `<img class="strm-badge-img" src="${esc(b.image)}" alt="" title="${esc(b.title || b.set)}">`
      : (shortBadge[b.set] ? `<span class="strm-badge strm-badge-${esc(b.set)}" title="${esc(b.set)}">${shortBadge[b.set]}</span>` : '')).join('');
    const text = (m.parts || []).map((p) => p.emote ? `<img class="strm-emote" src="${esc(p.emote)}" alt="${esc(p.text)}" title="${esc(p.text)}">` : esc(p.text)).join('');
    const time = new Date(m.time || Date.now()).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    return `<div class="strm-msg ${m.highlight ? 'hl' : ''}" data-id="${esc(m.id)}" data-user="${esc(m.userId || '')}">
      <span class="strm-msg-time">${time}</span>${badges}<span class="strm-msg-name" style="color:${color}">${esc(m.name)}</span>${m.action ? ' ' : '<span class="dim">:</span> '}<span class="strm-msg-text ${m.action ? 'act' : ''}" ${m.action ? `style="color:${color}"` : ''}>${text}</span></div>`;
  }

  function renderChatEmpty() {
    const list = $('#strmChatList');
    if (list && !list.querySelector('.strm-msg')) {
      list.innerHTML = `<div class="empty-state small strm-chat-empty"><div class="empty-art">${MK.icon('message-square')}</div><h4>No messages yet</h4><p>Join a Twitch channel to see its chat here and in the chat overlay.</p></div>`;
    }
  }

  function nearBottom(list) { return list.scrollHeight - list.scrollTop - list.clientHeight < 60; }
  function scrollChat(force) {
    const list = $('#strmChatList');
    if (list && (force || nearBottom(list))) list.scrollTop = list.scrollHeight;
  }

  function addChat(messages, replace) {
    const list = $('#strmChatList');
    if (!list) return;
    const stick = replace || nearBottom(list);
    if (replace) list.innerHTML = '';
    const empty = list.querySelector('.strm-chat-empty');
    if (empty && messages.length) empty.remove();
    list.insertAdjacentHTML('beforeend', messages.map(chatHtml).join(''));
    while (list.children.length > 200) list.firstElementChild.remove();
    if (stick) list.scrollTop = list.scrollHeight;
    if (!list.children.length) renderChatEmpty();
  }

  /* ---------------- Wiring ---------------- */

  MK.registerView({
    id: 'streaming',
    title: 'Streaming',
    subtitle: 'OBS control, overlays for browser sources and Twitch chat',
    icon: 'radio',
    order: 38,
    mount,
    onShow() {
      visible = true;
      MK.send('streaming.watch', { on: true });
      clearInterval(timerTick);
      timerTick = setInterval(renderOutputs, 500);
      fitPreviews();
    },
    onHide() {
      visible = false;
      MK.send('streaming.watch', { on: false });
      clearInterval(timerTick);
    }
  });

  MK.on('streaming.state', (p) => {
    st.obs = p.obs;
    st.overlay = p.overlay;
    st.chat = p.chat;
    renderState();
  });
  MK.on('streaming.obs', (p) => {
    obs = Object.assign({ scenes: [], inputs: [], record: {}, stream: {}, replay: {} }, p);
    renderObs();
  });
  MK.on('streaming.meters', (p) => {
    if (!visible) return;
    Object.assign(meters, p);
    renderMeters();
  });
  MK.on('streaming.chatBacklog', (list) => { addChat(list || [], true); renderChatEmpty(); });
  MK.on('streaming.chatMessage', (m) => addChat([m], false));
  MK.on('streaming.chatRemove', (p) => {
    const list = $('#strmChatList');
    if (!list) return;
    const key = p.key || '';
    Array.from(list.querySelectorAll('.strm-msg')).forEach((el) => {
      if (key === '*' || el.dataset.id === key || (key.startsWith('user:') && el.dataset.user === key.slice(5))) el.remove();
    });
    renderChatEmpty();
  });

  MK.registerActions([
    { type: 'streaming.record', target: 'toggle', label: 'OBS: toggle recording', icon: 'circle-dot', group: 'Streaming' },
    { type: 'streaming.record', target: 'start', label: 'OBS: start recording', icon: 'circle-dot', group: 'Streaming' },
    { type: 'streaming.record', target: 'stop', label: 'OBS: stop recording', icon: 'square', group: 'Streaming' },
    { type: 'streaming.stream', target: 'toggle', label: 'OBS: toggle stream', icon: 'radio', group: 'Streaming' },
    { type: 'streaming.stream', target: 'start', label: 'OBS: start stream', icon: 'radio', group: 'Streaming' },
    { type: 'streaming.stream', target: 'stop', label: 'OBS: stop stream', icon: 'square', group: 'Streaming' },
    { type: 'streaming.replay', target: 'save', label: 'OBS: save replay', icon: 'history', group: 'Streaming' },
    { type: 'streaming.scene', target: '', label: 'OBS: switch scene', icon: 'layers', group: 'Streaming', matchAnyTarget: true, hidden: true },
    { type: 'streaming.mute', target: '', label: 'OBS: mute input', icon: 'volume-x', group: 'Streaming', matchAnyTarget: true, hidden: true }
  ]);

  if (MK.registerSearch) {
    MK.registerSearch([
      { id: 'streaming.obs', title: 'OBS control', subtitle: 'Streaming', keywords: 'obs scenes record stream websocket', icon: 'clapperboard', view: 'streaming', section: 'Streaming' },
      { id: 'streaming.overlays', title: 'Stream overlays', subtitle: 'Streaming', keywords: 'obs browser source now playing keys chat overlay', icon: 'layers', section: 'Streaming',
        run: () => MK.openView ? MK.openView('streaming').then(() => setTab('overlays')) : MK.showView('streaming') },
      { id: 'streaming.chat', title: 'Twitch chat', subtitle: 'Streaming', keywords: 'twitch chat viewers', icon: 'twitch', section: 'Streaming',
        run: () => MK.openView ? MK.openView('streaming').then(() => setTab('chat')) : MK.showView('streaming') },
      { id: 'streaming.record.toggle', title: 'OBS: toggle recording', subtitle: 'Streaming', icon: 'circle-dot', section: 'Streaming', command: true,
        run: () => MK.send('streaming.record', { mode: 'toggle' }) },
      { id: 'streaming.replay.save', title: 'OBS: save replay', subtitle: 'Streaming', icon: 'history', section: 'Streaming', command: true,
        run: () => MK.send('streaming.replay', { mode: 'save' }) }
    ]);
  }

  MK.send('streaming.get', {});
})();
