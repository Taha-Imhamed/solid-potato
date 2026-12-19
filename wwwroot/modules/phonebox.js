/* PhoneBox tab: install, run and pair the PhoneBox agent (github.com/ersinkoc/phonebox, MIT).
   Host module: Modules/PhoneBox/PhoneBoxModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = (s) => MK.escapeHtml(String(s ?? ''));
  let root = null;
  let st = null;
  let pair = null;
  let pairTimer = null;

  const REPO = 'https://github.com/ersinkoc/phonebox';

  MK.registerView({
    id: 'phonebox',
    title: 'PhoneBox',
    subtitle: 'Turn an old Android phone into a desk panel and touch deck',
    icon: 'monitor-smartphone',
    group: 'apps',
    order: 20,
    mount(el) {
      root = el;
      el.classList.add('pbx');
      el.innerHTML = skeleton();
      wire();
      render();
    },
    onShow() { MK.send('phonebox.watch', { on: true }); },
    onHide() {
      MK.send('phonebox.watch', { on: false });
      clearPair();
    }
  });

  MK.on('phonebox.state', (p) => { st = p; render(); });
  MK.on('phonebox.pair', (p) => { pair = p; renderPair(); });
  // Duo cam status for the phone panel (AudioPlus posts it; nothing happens when that module is absent).
  MK.on('audioplus.duo', (p) => MK.send('phonebox.duo', { running: Boolean(p && p.running) }));

  MK.registerActions([
    { type: 'phonebox.agent', target: 'toggle', label: 'PhoneBox on / off', icon: 'monitor-smartphone', group: 'PhoneBox', description: 'Start or stop the PhoneBox agent' },
    { type: 'phonebox.agent', target: 'start', label: 'Start PhoneBox', icon: 'play', group: 'PhoneBox', description: 'Start the PhoneBox agent' },
    { type: 'phonebox.agent', target: 'stop', label: 'Stop PhoneBox', icon: 'power', group: 'PhoneBox', description: 'Stop the PhoneBox agent MultiKey started' }
  ]);

  /* ---------- static layout ---------- */

  function skeleton() {
    return `
      <section class="section card pbx-hero">
        <div class="pbx-hero-main">
          <span class="pbx-hero-icon"><i data-icon="monitor-smartphone"></i></span>
          <div class="pbx-hero-text">
            <div class="row"><h2>PhoneBox</h2><span id="pbxStatus" class="badge"></span></div>
            <p>A desk panel and touch deck on an old Android phone: PC stats, media, AI sessions and shortcuts, over USB or Wi-Fi. 165 widgets, 35 templates and a visual editor.</p>
          </div>
        </div>
        <div id="pbxHeroActions" class="pbx-hero-actions"></div>
        <div id="pbxProgress" class="pbx-progress hidden"><div class="row-between"><span id="pbxPhase"></span><span id="pbxPct"></span></div><div class="pbx-bar"><span></span></div></div>
        <div id="pbxError" class="status-line bad pbx-hero-error"></div>
      </section>

      <div class="grid-2 pbx-grid">
        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="activity"></i></span>
              <div><h3>Agent</h3><p>Runs hidden as your normal user, and stops with MultiKey.</p></div></div>
          </div>
          <div class="card-body stack">
            <div id="pbxAgentRows" class="pbx-kv"></div>
            <label class="row-between pbx-toggle-row">
              <span><strong>Start with MultiKey</strong><small>Start PhoneBox when MultiKey starts.</small></span>
              <span class="switch"><input id="pbxAutoStart" type="checkbox" /><span class="slider"></span></span>
            </label>
            <div class="row pbx-wrap">
              <button class="btn btn-ghost small" data-act="openLogs" type="button"><i data-icon="file-text"></i>Logs</button>
              <button class="btn btn-ghost small" data-act="openFolder" type="button"><i data-icon="folder-open"></i>Program folder</button>
            </div>
          </div>
        </section>

        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="download"></i></span>
              <div><h3>Install and updates</h3><p>The official Windows agent from GitHub releases.</p></div></div>
            <div class="card-actions"><button class="btn btn-quiet small" data-act="check" type="button" title="Check GitHub now"><i data-icon="refresh-cw"></i>Check</button></div>
          </div>
          <div class="card-body stack">
            <div id="pbxInstallRows" class="pbx-kv"></div>
            <div id="pbxInstallNote" class="status-line"></div>
            <div id="pbxInstallActions" class="row pbx-wrap"></div>
          </div>
        </section>
      </div>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="layout-grid"></i></span>
            <div><h3>Panel editor</h3><p>Build pages, pick templates, drag widgets and preview live.</p></div></div>
          <div class="card-actions"><button class="btn btn-primary small" data-act="openEditor" type="button" id="pbxEditorBtn"><i data-icon="external-link"></i>Open editor</button></div>
        </div>
        <div class="card-body">
          <div class="pbx-editor-note">
            <i data-icon="info"></i>
            <p>PhoneBox's editor only allows itself to be shown in its own browser tab (it sends <span class="mono">X-Frame-Options: DENY</span> so no other page can frame its settings), so it opens in your default browser at <span id="pbxEditorUrl" class="mono"></span>.</p>
          </div>
        </div>
      </section>

      <div class="grid-2 pbx-grid">
        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="smartphone"></i></span>
              <div><h3>Get the phone app</h3><p>Android 5 or newer. It is not in any app store.</p></div></div>
          </div>
          <div class="card-body" id="pbxApk"></div>
        </section>

        <section class="card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="qr-code"></i></span>
              <div><h3>Pair a phone</h3><p>USB needs nothing here. For Wi-Fi, scan the pairing code.</p></div></div>
          </div>
          <div class="card-body" id="pbxPair"></div>
        </section>
      </div>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="list-checks"></i></span>
            <div><h3>Phone setup guide</h3><p>Connect over USB (recommended) or Wi-Fi only.</p></div></div>
          <div class="tabs-inline pbx-tabs" id="pbxGuideTabs">
            <button class="tab active" data-guide="usb" type="button"><i data-icon="usb"></i>USB</button>
            <button class="tab" data-guide="wifi" type="button"><i data-icon="wifi"></i>Wi-Fi</button>
            <button class="tab" data-guide="trouble" type="button"><i data-icon="wrench"></i>Troubleshooting</button>
          </div>
        </div>
        <div class="card-body">${guideHtml()}</div>
      </section>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="cast"></i></span>
            <div><h3>MultiKey on the phone</h3><p>Send now playing, your macro keys and mic and Duo status to the panel.</p></div></div>
          <span class="switch"><input id="pbxBridge" type="checkbox" /><span class="slider"></span></span>
        </div>
        <div class="card-body stack">
          <div class="pbx-checks">
            <label class="pbx-check"><input type="checkbox" data-bridge="bridgeNowPlaying" /><span><strong>Now playing</strong><small>Title, artist, app and progress</small></span></label>
            <label class="pbx-check"><input type="checkbox" data-bridge="bridgeMacros" /><span><strong>Macro keys</strong><small>Your shortcuts and their keys, as a list</small></span></label>
            <label class="pbx-check"><input type="checkbox" data-bridge="bridgeAudio" /><span><strong>Mic and Duo</strong><small>Mic muted or live, Duo cam on or off</small></span></label>
          </div>
          <div class="pbx-keys" id="pbxKeys"></div>
          <p class="pbx-help">In the PhoneBox editor, add a <b>Pushed value</b> widget for each key above (use the <b>list</b> style for macro keys). Values come through PhoneBox's webhook push API on this PC only and disappear from the phone three minutes after MultiKey stops sending.</p>
          <div class="row-between">
            <div id="pbxBridgeStatus" class="status-line"></div>
            <button class="btn btn-ghost small" data-act="pushNow" type="button"><i data-icon="upload"></i>Send now</button>
          </div>
        </div>
      </section>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="info"></i></span>
            <div><h3>About PhoneBox</h3><p>Open-source software by Ersin Koç, used here without changes.</p></div></div>
          <div class="card-actions"><button class="btn btn-ghost small" data-url="${REPO}" type="button"><i data-icon="github"></i>GitHub</button></div>
        </div>
        <div class="card-body">
          <div class="pbx-kv">
            <div><span>Project</span><b><a href="#" data-url="${REPO}">github.com/ersinkoc/phonebox</a></b></div>
            <div><span>Author</span><b><span>Ersin Koç</span><a href="#" data-url="https://github.com/ersinkoc">@ersinkoc</a></b></div>
            <div><span>Licence</span><b><a href="#" data-url="${REPO}/blob/main/LICENSE">MIT</a></b></div>
            <div><span>Privacy</span><b><a href="#" data-url="${REPO}/blob/main/PRIVACY.md">PhoneBox privacy policy</a></b></div>
          </div>
          <p class="pbx-help">MultiKey downloads the official release zip, checks its SHA-256 against the release and runs the agent as it is. PhoneBox has no telemetry or accounts; optional widgets contact services such as weather and GitHub. Its settings live in <span class="mono" id="pbxConfigDir"></span>.</p>
        </div>
      </section>`;
  }

  function guideHtml() {
    return `
      <div class="pbx-guide" data-guide-panel="usb">
        <ol class="pbx-steps">
          <li><b>Turn on Developer options.</b> On the phone open <i>Settings › About phone</i> and tap <i>Build number</i> seven times (Xiaomi, Redmi, POCO: <i>MIUI version</i> or <i>OS version</i>).</li>
          <li><b>Turn on USB debugging</b> in <i>Developer options</i>. On Xiaomi (MIUI / HyperOS) also turn on <i>Install via USB</i> and <i>USB debugging (Security settings)</i>, then restart the phone.</li>
          <li><b>Plug the phone in</b> with a data cable (not a charge-only one) and tap <i>Allow</i> on <i>Allow USB debugging?</i></li>
          <li><b>Install the app.</b> Use <b>Install over USB</b> below, or install the APK from the card above. PhoneBox needs <span class="mono">adb</span> on this PC: <span class="mono">winget install Google.PlatformTools</span>.</li>
          <li><b>Done.</b> The phone wakes and opens the panel whenever it is plugged in. Build your pages in the editor.</li>
        </ol>
        <div class="row pbx-wrap"><button class="btn btn-ghost small" data-act="installPhoneApp" type="button" id="pbxUsbInstall"><i data-icon="usb"></i>Install over USB</button></div>
      </div>
      <div class="pbx-guide hidden" data-guide-panel="wifi">
        <ol class="pbx-steps">
          <li><b>Install the app</b> on the phone from the APK (scan the download code in <i>Get the phone app</i>). No developer options or adb needed.</li>
          <li><b>Turn on Wi-Fi in PhoneBox.</b> Open the editor, go to <i>General › Wi-Fi &amp; Tailscale</i>, switch it on and save. The agent restarts for a moment.</li>
          <li><b>Allow the firewall prompt</b> for <i>Private</i> networks only. PhoneBox uses HTTPS on port 8766 with a pinned certificate and a paired key.</li>
          <li><b>Pair.</b> Click <b>Show pairing code</b> in <i>Pair a phone</i> and scan it with the PhoneBox app. Check that the code on the phone matches.</li>
          <li><b>Tip:</b> connect over USB once as well, and the phone falls back between USB and Wi-Fi by itself.</li>
        </ol>
      </div>
      <div class="pbx-guide hidden" data-guide-panel="trouble">
        <ul class="pbx-checklist">
          <li><b>The phone never shows up over USB:</b> try another cable and port, check <span class="mono">adb devices</span>, and install the phone maker's USB driver (Google phones: Google USB Driver).</li>
          <li><b>"Unauthorized":</b> unlock the phone and accept <i>Allow USB debugging?</i>. If no prompt appears, revoke USB debugging authorisations in Developer options and replug.</li>
          <li><b>adb not found:</b> <span class="mono">winget install Google.PlatformTools</span>, then restart PhoneBox.</li>
          <li><b>Install fails with INSTALL_FAILED_USER_RESTRICTED</b> (Xiaomi): turn on <i>Install via USB</i> and answer the prompt on the phone in time.</li>
          <li><b>Wi-Fi pairing won't connect:</b> both devices on the same network, the firewall prompt allowed for Private networks, and Wi-Fi switched on in PhoneBox (restart the agent after switching it on).</li>
          <li><b>Windows blocks the agent:</b> PhoneBox releases are not code-signed yet, so Smart App Control or an antivirus may block <span class="mono">PhoneBoxAgent.exe</span>. MultiKey only installs a file that matches the release checksum.</li>
          <li><b>Port 8765 is taken:</b> pick another port in the editor under <i>System › Local port</i>.</li>
          <li><b>Still stuck:</b> open the logs from the Agent card, or read PhoneBox's <a href="#" data-url="${REPO}/blob/main/docs/SETUP.md#faq--troubleshooting">troubleshooting guide</a>.</li>
        </ul>
      </div>`;
  }

  function wire() {
    root.addEventListener('click', (e) => {
      const link = e.target.closest('[data-url]');
      if (link) {
        e.preventDefault();
        MK.send('phonebox.openUrl', { url: link.dataset.url });
        return;
      }
      const btn = e.target.closest('[data-act]');
      if (btn && !btn.disabled) {
        const act = btn.dataset.act;
        if (act === 'uninstall' && !confirm('Remove PhoneBox from MultiKey? Its settings and pairings stay on this PC.')) return;
        if (act === 'pair') { pair = { loading: true }; renderPair(); }
        MK.send('phonebox.' + act, {});
        return;
      }
      const copy = e.target.closest('[data-copy]');
      if (copy) {
        copyText(copy.dataset.copy);
        return;
      }
      const tab = e.target.closest('[data-guide]');
      if (tab) {
        root.querySelectorAll('[data-guide]').forEach((t) => t.classList.toggle('active', t === tab));
        root.querySelectorAll('[data-guide-panel]').forEach((p) => p.classList.toggle('hidden', p.dataset.guidePanel !== tab.dataset.guide));
      }
    });
    root.querySelector('#pbxAutoStart').addEventListener('change', (e) => saveSettings({ startWithMultiKey: e.target.checked }));
    root.querySelector('#pbxBridge').addEventListener('change', (e) => saveSettings({ bridge: e.target.checked }));
    root.querySelectorAll('[data-bridge]').forEach((box) => box.addEventListener('change', () => saveSettings({ [box.dataset.bridge]: box.checked })));
  }

  function saveSettings(change) {
    if (!st) return;
    st.settings = Object.assign({}, st.settings, change);
    MK.send('phonebox.setSettings', st.settings);
  }

  function copyText(text) {
    const done = () => MK.toast('Copied ' + text, 'success');
    if (navigator.clipboard && navigator.clipboard.writeText) navigator.clipboard.writeText(text).then(done, () => fallbackCopy(text, done));
    else fallbackCopy(text, done);
  }

  function fallbackCopy(text, done) {
    const area = document.createElement('textarea');
    area.value = text;
    document.body.appendChild(area);
    area.select();
    try { document.execCommand('copy'); done(); } catch { /* ignore */ }
    area.remove();
  }

  /* ---------- rendering ---------- */

  function render() {
    if (!root) return;
    if (!st) {
      root.querySelector('#pbxStatus').textContent = 'Loading';
      return;
    }
    renderHero();
    renderAgent();
    renderInstall();
    renderEditor();
    renderApk();
    renderPair();
    renderBridge();
    root.querySelector('#pbxConfigDir').textContent = st.paths.config;
    MK.hydrate(root);
  }

  function statusInfo() {
    if (st.busy === 'installing') return { text: 'Installing', cls: 'accent' };
    if (st.busy === 'uninstalling') return { text: 'Removing', cls: 'warn' };
    if (st.busy === 'starting') return { text: 'Starting', cls: 'accent' };
    if (st.busy === 'stopping') return { text: 'Stopping', cls: 'warn' };
    if (!st.installed && !st.running) return { text: 'Not installed', cls: '' };
    if (st.running) {
      const phones = st.live && st.live.connected;
      return { text: phones ? 'Running · phone connected' : 'Running', cls: 'ok' };
    }
    return { text: 'Stopped', cls: 'warn' };
  }

  function renderHero() {
    const s = statusInfo();
    const badge = root.querySelector('#pbxStatus');
    badge.className = 'badge ' + s.cls;
    badge.innerHTML = '<span class="dot"></span>' + esc(s.text);

    const busy = Boolean(st.busy);
    const parts = [];
    if (!st.installed) {
      parts.push(`<button class="btn btn-primary" data-act="install" type="button" ${busy || !st.latest ? 'disabled' : ''}>${MK.icon('download')}Install PhoneBox${st.latest ? ' ' + esc(st.latest.version) : ''}</button>`);
    } else if (st.running) {
      parts.push(`<button class="btn btn-primary" data-act="openEditor" type="button">${MK.icon('external-link')}Open editor</button>`);
      parts.push(`<button class="btn" data-act="stop" type="button" ${busy || !st.ownProcess ? 'disabled' : ''} title="${st.ownProcess ? '' : 'Started outside MultiKey: quit it from its tray icon'}">${MK.icon('power')}Stop</button>`);
    } else {
      parts.push(`<button class="btn btn-primary" data-act="start" type="button" ${busy ? 'disabled' : ''}>${MK.icon('play')}Start PhoneBox</button>`);
    }
    if (st.installed && st.updateAvailable) {
      parts.push(`<button class="btn" data-act="install" type="button" ${busy ? 'disabled' : ''}>${MK.icon('download')}Update to ${esc(st.latest.version)}</button>`);
    }
    if (st.installed) parts.push(`<button class="btn btn-ghost" type="button" id="pbxBindBtn">${MK.icon('keyboard')}Bind to key</button>`);
    const actions = root.querySelector('#pbxHeroActions');
    actions.innerHTML = parts.join('');
    const bind = actions.querySelector('#pbxBindBtn');
    if (bind) bind.addEventListener('click', () => MK.bindKey({ type: 'phonebox.agent', target: 'toggle', label: 'PhoneBox on / off', name: 'PhoneBox' }));

    const progress = root.querySelector('#pbxProgress');
    const showProgress = st.busy === 'installing';
    progress.classList.toggle('hidden', !showProgress);
    if (showProgress) {
      root.querySelector('#pbxPhase').textContent = st.phase || 'Working';
      root.querySelector('#pbxPct').textContent = st.progress > 0 ? Math.round(st.progress * 100) + '%' : '';
      progress.querySelector('.pbx-bar span').style.width = Math.round((st.progress || 0) * 100) + '%';
    }
    const err = root.querySelector('#pbxError');
    err.innerHTML = st.error ? MK.icon('circle-alert') + '<span>' + esc(st.error) + '</span>' : '';
  }

  function kv(rows) {
    return rows.map(([k, v]) => `<div><span>${esc(k)}</span><b>${v}</b></div>`).join('');
  }

  function renderAgent() {
    const live = st.live;
    let phones = '—';
    if (live) {
      if (live.phones && live.phones.length) phones = esc(live.phones.join(', ')) + (live.via ? ` <span class="badge ok">${esc(live.via)}</span>` : '');
      else if (live.connected) phones = `Connected <span class="badge ok">${esc(live.via || 'Wi-Fi')}</span>`;
      else phones = 'None connected';
      if (live.unauthorized) phones += ` <span class="badge warn">${live.unauthorized} waiting for Allow</span>`;
    }
    const rows = [
      ['Status', st.running ? (st.ownProcess ? `Running <span class="pbx-sub">PID ${st.pid}</span>` : 'Running <span class="pbx-sub">started outside MultiKey</span>') : (st.installed ? 'Stopped' : 'Not installed')],
      ['Local port', `<span class="mono">127.0.0.1:${st.port}</span>`],
      ['Phones', phones],
      ['Wi-Fi pairing', live ? (live.wifiActive ? `On <span class="pbx-sub">port ${live.wifiPort}</span>` : (live.wifiConfigured ? 'Restart PhoneBox to apply' : 'Off')) : '—'],
      ['USB (adb)', live ? (live.adbFound ? 'adb found' : '<span class="pbx-warn">adb not found</span>') : '—']
    ];
    if (live && live.usbProblem) rows.push(['USB problem', `<span class="pbx-warn">${esc(live.usbProblem)}</span>`]);
    root.querySelector('#pbxAgentRows').innerHTML = kv(rows);
    const auto = root.querySelector('#pbxAutoStart');
    auto.checked = Boolean(st.settings && st.settings.startWithMultiKey);
    auto.disabled = !st.installed;
    root.querySelector('[data-act="openFolder"]').disabled = !st.installed;
  }

  function renderInstall() {
    const i = st.installed;
    const l = st.latest;
    const rows = [
      ['Installed', i ? `${esc(i.version)} <span class="pbx-sub">${esc(i.installedAt)}</span>` : 'Not installed'],
      ['Latest', l ? `${esc(l.version)} <span class="pbx-sub">${esc(l.published)}</span>` + (st.updateAvailable ? ' <span class="badge accent">Update</span>' : (i ? ' <span class="badge ok">Up to date</span>' : '')) : (st.latestError ? '—' : 'Checking…')],
      ['Package', l && l.asset ? `<span class="mono">${esc(l.asset)}</span> <span class="pbx-sub">${MK.formatBytes(l.size)}</span>` : `<span class="mono">${esc(st.rid)}</span> zip`]
    ];
    if (i) {
      rows.push(['Checksum', `<span class="badge ok">${MK.icon('shield-check')}SHA-256 verified</span>`]);
      rows.push(['Signature', i.signed ? `<span class="badge ok">${esc(i.signature)}</span>` : `<span class="badge warn">${MK.icon('circle-alert')}Not code-signed</span>`]);
      rows.push(['.NET', esc(i.runtime)]);
    }
    root.querySelector('#pbxInstallRows').innerHTML = kv(rows);

    const note = root.querySelector('#pbxInstallNote');
    if (st.latestError) {
      note.className = 'status-line bad';
      note.innerHTML = MK.icon('circle-alert') + '<span>' + esc(st.latestError) + '</span>';
    } else if (i && /Needs /.test(i.runtime)) {
      note.className = 'status-line warn';
      note.innerHTML = MK.icon('circle-alert') + `<span>This agent needs a .NET runtime that isn't installed. <a href="#" data-url="${esc(st.runtimeUrl)}">Get .NET 10</a></span>`;
    } else if (i && !i.signed) {
      note.className = 'status-line';
      note.innerHTML = MK.icon('info') + '<span>PhoneBox releases are not code-signed yet (signing through SignPath Foundation is pending). The download matched the release checksum.</span>';
    } else if (!i) {
      note.className = 'status-line';
      note.innerHTML = MK.icon('info') + '<span>Self-contained: no .NET install needed. Installs for your user into MultiKey\'s folder.</span>';
    } else {
      note.className = 'status-line';
      note.innerHTML = '';
    }

    const busy = Boolean(st.busy);
    const parts = [];
    if (!i) parts.push(`<button class="btn btn-primary small" data-act="install" type="button" ${busy || !l ? 'disabled' : ''}>${MK.icon('download')}Install</button>`);
    else if (st.updateAvailable) parts.push(`<button class="btn btn-primary small" data-act="install" type="button" ${busy ? 'disabled' : ''}>${MK.icon('download')}Update to ${esc(l.version)}</button>`);
    else parts.push(`<button class="btn btn-ghost small" data-act="install" type="button" ${busy || !l ? 'disabled' : ''} title="Download and install the latest release again">${MK.icon('refresh-cw')}Reinstall</button>`);
    if (l) parts.push(`<button class="btn btn-quiet small" data-url="${esc(l.url)}" type="button">${MK.icon('external-link')}Release notes</button>`);
    if (i) parts.push(`<button class="btn btn-quiet small danger" data-act="uninstall" type="button" ${busy ? 'disabled' : ''}>${MK.icon('trash-2')}Uninstall</button>`);
    root.querySelector('#pbxInstallActions').innerHTML = parts.join('');
  }

  function renderEditor() {
    root.querySelector('#pbxEditorUrl').textContent = st.settingsUrl;
    root.querySelector('#pbxEditorBtn').disabled = !st.running;
    root.querySelector('#pbxEditorBtn').title = st.running ? '' : 'Start PhoneBox first';
  }

  function renderApk() {
    const l = st.latest;
    const box = root.querySelector('#pbxApk');
    if (!l || !l.apkUrl) {
      box.innerHTML = `<div class="list-empty">${st.latestError ? esc(st.latestError) : 'Looking up the latest release…'}</div>`;
      return;
    }
    box.innerHTML = `
      <div class="pbx-qr-row">
        ${l.apkQr ? `<img class="pbx-qr" src="${esc(l.apkQr)}" alt="QR code to download the PhoneBox app" />` : ''}
        <div class="stack">
          <p class="pbx-help">Scan with the phone's camera to download <span class="mono">${esc(l.apkName)}</span> (${MK.formatBytes(l.apkSize)}) from GitHub, then open it to install. Allow installs from your browser if Android asks.</p>
          <div class="row pbx-wrap">
            <button class="btn btn-ghost small" data-url="${esc(l.apkUrl)}" type="button">${MK.icon('download')}Download APK</button>
            <button class="btn btn-quiet small" data-copy="${esc(l.apkUrl)}" type="button">${MK.icon('copy')}Copy link</button>
          </div>
          <p class="pbx-sub">With USB debugging on, <b>Install over USB</b> in the guide below does it for you.</p>
        </div>
      </div>`;
  }

  function renderPair() {
    if (!root || !st) return;
    const box = root.querySelector('#pbxPair');
    const usbBtn = root.querySelector('#pbxUsbInstall');
    if (usbBtn) usbBtn.disabled = !st.running;
    if (!st.running) {
      box.innerHTML = `<div class="list-empty">${MK.icon('circle-dashed')} Start PhoneBox to pair a phone.</div>`;
      return;
    }
    if (pair && pair.loading) {
      box.innerHTML = '<div class="list-empty">Asking PhoneBox for a pairing code…</div>';
      return;
    }
    if (pair && pair.enabled && pair.qr) {
      const left = Math.max(0, Math.round((pair.expiresAt - Date.now()) / 1000));
      box.innerHTML = `
        <div class="pbx-qr-row">
          <img class="pbx-qr" src="${esc(pair.qr)}" alt="PhoneBox Wi-Fi pairing code" />
          <div class="stack">
            <p class="pbx-help">In the PhoneBox app tap <b>Pair over Wi-Fi</b> and scan this code. Check that the phone shows <b class="mono">${esc(pair.check)}</b>.</p>
            <div class="pbx-kv">
              <div><span>Computer</span><b>${esc(pair.pc)}</b></div>
              <div><span>Addresses</span><b class="mono">${esc((pair.hosts || []).join(', '))} : ${esc(pair.port)}</b></div>
              <div><span>Expires in</span><b id="pbxPairLeft">${left}s</b></div>
            </div>
            <div class="row"><button class="btn btn-quiet small" data-act="pairCancel" type="button" id="pbxPairDone">${MK.icon('x')}Done</button></div>
          </div>
        </div>`;
      box.querySelector('#pbxPairDone').addEventListener('click', () => { pair = null; clearPair(); renderPair(); });
      clearInterval(pairTimer);
      pairTimer = setInterval(() => {
        const el = root.querySelector('#pbxPairLeft');
        const s = Math.max(0, Math.round((pair && pair.expiresAt ? pair.expiresAt - Date.now() : 0) / 1000));
        if (el) el.textContent = s + 's';
        if (s <= 0) { clearPair(); pair = { expired: true }; renderPair(); }
      }, 1000);
      return;
    }
    const wifi = st.live && st.live.wifiActive;
    const message = pair && pair.error && (wifi || pair.configured) ? `<div class="status-line warn">${MK.icon('circle-alert')}<span>${esc(pair.error)}</span></div>`
      : pair && pair.expired ? `<div class="status-line">${MK.icon('clock')}<span>The code expired. Show a new one.</span></div>` : '';
    box.innerHTML = `
      <div class="stack">
        <div class="pbx-pair-modes">
          <div class="pbx-mode"><span class="list-icon"><i data-icon="usb"></i></span><div><strong>USB</strong><span>Plug in with USB debugging on: pairing is automatic.</span></div></div>
          <div class="pbx-mode"><span class="list-icon"><i data-icon="wifi"></i></span><div><strong>Wi-Fi</strong><span>${wifi ? 'Wi-Fi is on. Show a one-time code to scan.' : 'Turn on Wi-Fi in the editor first (General › Wi-Fi &amp; Tailscale).'}</span></div></div>
        </div>
        ${message}
        <div class="row pbx-wrap">
          <button class="btn btn-primary small" data-act="pair" type="button" ${wifi ? '' : 'disabled title="Turn on Wi-Fi in PhoneBox first"'}>${MK.icon('qr-code')}Show pairing code</button>
          ${wifi ? '' : `<button class="btn btn-ghost small" data-act="openEditor" type="button">${MK.icon('external-link')}Open Wi-Fi settings</button>`}
        </div>
      </div>`;
    MK.hydrate(box);
  }

  function clearPair() {
    clearInterval(pairTimer);
    pairTimer = null;
  }

  function renderBridge() {
    const s = st.settings || {};
    root.querySelector('#pbxBridge').checked = Boolean(s.bridge);
    root.querySelectorAll('[data-bridge]').forEach((box) => {
      box.checked = Boolean(s[box.dataset.bridge]);
      box.disabled = !s.bridge;
    });
    const labels = { 'multikey.nowplaying': 'Now playing', 'multikey.macros': 'Macro keys (list)', 'multikey.mic': 'Microphone', 'multikey.duo': 'Duo cam' };
    root.querySelector('#pbxKeys').innerHTML = (st.bridge.keys || []).map((k) => `
      <div class="pbx-key"><span>${esc(labels[k] || k)}</span><code class="mono">${esc(k)}</code>
        <button class="btn btn-quiet small" data-copy="${esc(k)}" type="button" title="Copy key">${MK.icon('copy')}</button></div>`).join('');
    const status = root.querySelector('#pbxBridgeStatus');
    if (!s.bridge) { status.className = 'status-line'; status.innerHTML = MK.icon('info') + '<span>Off</span>'; }
    else if (!st.running) { status.className = 'status-line warn'; status.innerHTML = MK.icon('circle-alert') + '<span>Waiting for PhoneBox to run</span>'; }
    else if (st.bridge.lastError) { status.className = 'status-line bad'; status.innerHTML = MK.icon('circle-alert') + '<span>' + esc(st.bridge.lastError) + '</span>'; }
    else { status.className = 'status-line ok'; status.innerHTML = MK.icon('circle-check') + '<span>' + (st.bridge.lastPush ? 'Sending · last update ' + esc(st.bridge.lastPush) : 'Sending') + '</span>'; }
    root.querySelector('[data-act="pushNow"]').disabled = !s.bridge || !st.running;
  }
})();
