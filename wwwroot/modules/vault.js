/* Vault view: PIN-protected 2FA codes, an encrypted private folder and an app lock.
   Host module: Modules/Vault/VaultModule.cs. Secrets never reach the page: only codes, names and sizes. */
(() => {
  'use strict';
  const MK = window.MK;
  if (!MK) return;
  const esc = MK.escapeHtml;
  const icon = (name) => MK.icon(name);

  let root = null;
  let st = null;            // vault.state
  let accounts = [];
  let codes = {};           // id -> { code, next, validFrom, period }
  let clockOffset = 0;      // host clock - page clock (ms)
  let files = [];
  let progress = {};        // name -> { pct, done, error, export }
  let tab = 'codes';
  let addMode = null;       // null | 'link' | 'secret'
  let authError = '';
  let showErase = false;
  let ringTimer = 0;
  let lockoutTimer = 0;
  let codesRequestedFor = 0;
  const hotp = {};          // id -> last generated HOTP code
  const $ = (sel) => (root ? root.querySelector(sel) : null);
  const visible = () => MK.currentView === 'vault' && !document.hidden;

  /* ---------- helpers ---------- */
  function groupCode(code) {
    if (!code) return '------';
    const s = String(code);
    if (s.length === 6) return s.slice(0, 3) + ' ' + s.slice(3);
    if (s.length === 8) return s.slice(0, 4) + ' ' + s.slice(4);
    return s;
  }

  function dateText(iso) {
    const d = new Date(iso);
    return d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' });
  }

  function minutesText(s) {
    if (s < 60) return `${s} s`;
    return `${Math.ceil(s / 60)} min`;
  }

  function pinStrength(pin) {
    if (!pin) return { pct: 0, label: '', cls: '' };
    const classes = [/[a-z]/, /[A-Z]/, /[0-9]/, /[^A-Za-z0-9]/].filter((r) => r.test(pin)).length;
    const digitsOnly = /^[0-9]+$/.test(pin);
    let score = pin.length * (digitsOnly ? 3.3 : 4 + classes);
    if (pin.length < 6) return { pct: 12, label: 'Too short', cls: 'bad' };
    if (digitsOnly && pin.length < 10) return { pct: 30, label: 'Weak: a short number can be guessed if someone copies your vault files. A passphrase is much safer.', cls: 'bad' };
    if (score < 60) return { pct: 50, label: 'Fair', cls: 'warn' };
    if (score < 90) return { pct: 75, label: 'Good', cls: '' };
    return { pct: 100, label: 'Strong', cls: '' };
  }

  const avatar = (name) => esc((String(name || '?').trim()[0] || '?').toUpperCase());

  /* ---------- top level ---------- */
  function render() {
    if (!root) return;
    if (!st) { root.innerHTML = '<div class="vault-loading"><span class="spinner"></span>Loading vault...</div>'; return; }
    if (!st.exists) renderSetup();
    else if (!st.unlocked) renderLocked();
    else renderUnlocked();
    MK.hydrate(root);
  }

  /* ---------- setup / locked ---------- */
  function authShell(inner) {
    return `<div class="vault-auth"><section class="card vault-auth-card">${inner}</section>${selfTestLine()}</div>`;
  }

  function selfTestLine() {
    if (!st || !st.selfTest || !st.selfTest.total) return '';
    const t = st.selfTest;
    return t.passed === t.total
      ? `<p class="vault-foot-note">${icon('shield-check')}2FA engine checked against the RFC 6238 and RFC 4226 test vectors (${t.passed}/${t.total}).</p>`
      : `<p class="vault-foot-note bad">${icon('warning')}2FA self-test failed: ${esc(t.failure || '')}</p>`;
  }

  function renderSetup() {
    root.innerHTML = authShell(`
      <div class="vault-auth-icon">${icon('lock-key')}</div>
      <h3>Create your vault</h3>
      <p class="vault-auth-sub">One PIN or passphrase protects your 2FA codes, private files and locked apps.</p>
      <label class="field"><span>PIN or passphrase</span><input class="input" type="password" id="vaultPin" autocomplete="new-password" placeholder="At least 6 characters" /></label>
      <div class="vault-strength"><div class="meter" id="vaultMeter"><span style="width:0"></span></div><span id="vaultStrength" class="hint"></span></div>
      <label class="field"><span>Repeat it</span><input class="input" type="password" id="vaultPin2" autocomplete="new-password" /></label>
      <div class="vault-auth-error" id="vaultAuthError">${esc(authError)}</div>
      <button class="btn btn-primary btn-lg btn-block" type="button" id="vaultCreate" ${st.busy ? 'disabled' : ''}>${st.busy ? '<span class="spinner"></span>Creating...' : `${icon('lock-key')}Create vault`}</button>
      <div class="notice warn vault-auth-notice">${icon('warning')}<span><b>There is no recovery.</b> If you forget it, nothing in the vault can be decrypted, not even by us.</span></div>`);
    const pin = $('#vaultPin');
    pin.addEventListener('input', () => {
      const s = pinStrength(pin.value);
      const m = $('#vaultMeter');
      m.className = 'meter ' + s.cls;
      m.firstElementChild.style.width = s.pct + '%';
      $('#vaultStrength').textContent = s.label;
    });
    const create = () => MK.send('vault.setup', { pin: $('#vaultPin').value, confirm: $('#vaultPin2').value });
    $('#vaultCreate').addEventListener('click', create);
    $('#vaultPin2').addEventListener('keydown', (e) => { if (e.key === 'Enter') create(); });
    setTimeout(() => pin.focus(), 30);
  }

  function renderLocked() {
    const wait = st.lockoutSeconds || 0;
    root.innerHTML = authShell(`
      <div class="vault-auth-icon">${icon('lock')}</div>
      <h3>Vault locked</h3>
      <p class="vault-auth-sub">Enter your PIN to see your 2FA codes and private files.</p>
      <label class="field"><span>PIN</span><input class="input" type="password" id="vaultPin" autocomplete="current-password" ${wait ? 'disabled' : ''} /></label>
      <div class="vault-auth-error" id="vaultAuthError">${esc(wait ? `Too many wrong attempts. Try again in ${minutesText(wait)}.` : authError)}</div>
      <button class="btn btn-primary btn-lg btn-block" type="button" id="vaultUnlock" ${wait || st.busy ? 'disabled' : ''}>${st.busy ? '<span class="spinner"></span>Checking...' : `${icon('lock-open')}Unlock`}</button>
      ${st.windowsUnlock ? `<button class="btn btn-lg btn-block vault-win" type="button" id="vaultUnlockWin">${icon('user-circle')}Unlock with Windows account</button>` : ''}
      <button class="vault-link" type="button" id="vaultForgot">Forgot your PIN?</button>
      ${showErase ? `
        <div class="vault-erase">
          <p>Without the PIN the vault can't be opened. You can start over: the encrypted data is moved aside (not deleted) and a new, empty vault is created. Type <b>ERASE</b> to confirm.</p>
          <div class="row"><input class="input" id="vaultEraseText" placeholder="ERASE" /><button class="btn btn-danger-solid" type="button" id="vaultErase">Reset vault</button></div>
        </div>` : ''}`);
    const unlock = () => { const v = $('#vaultPin').value; if (v) { authError = ''; MK.send('vault.unlock', { pin: v }); } };
    $('#vaultUnlock').addEventListener('click', unlock);
    $('#vaultPin').addEventListener('keydown', (e) => { if (e.key === 'Enter') unlock(); });
    const win = $('#vaultUnlockWin');
    if (win) win.addEventListener('click', () => MK.send('vault.unlockWindows', {}));
    $('#vaultForgot').addEventListener('click', () => { showErase = !showErase; render(); });
    const erase = $('#vaultErase');
    if (erase) erase.addEventListener('click', () => MK.send('vault.erase', { confirm: $('#vaultEraseText').value.trim() }));
    if (!wait) setTimeout(() => { const p = $('#vaultPin'); if (p) p.focus(); }, 30);
    clearInterval(lockoutTimer);
    if (wait) lockoutTimer = setInterval(() => {
      st.lockoutSeconds = Math.max(0, (st.lockoutSeconds || 0) - 1);
      if (!st.lockoutSeconds) { clearInterval(lockoutTimer); render(); return; }
      const e = $('#vaultAuthError');
      if (e) e.textContent = `Too many wrong attempts. Try again in ${minutesText(st.lockoutSeconds)}.`;
    }, 1000);
  }

  /* ---------- unlocked ---------- */
  function renderUnlocked() {
    const tabs = [['codes', 'Authenticator', 'key'], ['files', 'Private files', 'folder'], ['apps', 'App lock', 'app-window'], ['settings', 'Settings', 'gear']];
    root.innerHTML = `
      <div class="vault-bar">
        <span class="badge ok"><span class="dot"></span>Unlocked</span>
        <span class="vault-bar-text" id="vaultIdle">${idleText()}</span>
        <button class="btn btn-primary" type="button" id="vaultLock">${icon('lock')}Lock now</button>
      </div>
      <div class="tab-bar" role="tablist">
        ${tabs.map(([id, label, ic]) => `<button type="button" data-tab="${id}" class="${tab === id ? 'active' : ''}">${icon(ic)}${label}</button>`).join('')}
      </div>
      <div id="vaultTab"></div>`;
    $('#vaultLock').addEventListener('click', () => MK.send('vault.lock', {}));
    root.querySelector('.tab-bar').addEventListener('click', (e) => {
      const b = e.target.closest('[data-tab]');
      if (!b || b.dataset.tab === tab) return;
      tab = b.dataset.tab;
      MK.send('vault.touch', {});
      render();
    });
    renderTab();
  }

  function idleText() {
    if (!st || !st.unlocked) return '';
    return `Locks automatically after ${st.settings.autoLockMinutes} min without use${st.idleLeft != null ? ` (in ${minutesText(st.idleLeft)})` : ''}, and when Windows locks or sleeps.`;
  }

  function renderTab() {
    const host = $('#vaultTab');
    if (!host) return;
    if (tab === 'codes') renderCodes(host);
    else if (tab === 'files') renderFiles(host);
    else if (tab === 'apps') renderApps(host);
    else renderSettings(host);
    MK.hydrate(host);
  }

  /* ---------- authenticator ---------- */
  function renderCodes(host) {
    host.innerHTML = `
      <div class="vault-toolbar">
        <div>
          <h3 class="vault-h">2FA codes</h3>
          <p class="vault-sub">Click a code to copy it. The clipboard is cleared after 30 seconds and the code is hidden from clipboard history.</p>
        </div>
        <div class="row">
          <button class="btn" type="button" id="vaultQr" ${st.qrAvailable ? '' : 'title="QR import needs the ZXing.Net library in this build"'}>${icon('qr-code')}Import QR image</button>
          <button class="btn btn-primary" type="button" id="vaultAdd">${icon('plus')}Add account</button>
        </div>
      </div>
      <div id="vaultAddForm"></div>
      <div class="vault-codes" id="vaultCodes"></div>`;
    $('#vaultAdd').addEventListener('click', () => { addMode = addMode ? null : 'link'; renderAddForm(); });
    $('#vaultQr').addEventListener('click', () => MK.send('vault.totpImportQr', {}));
    renderAddForm();
    renderCodeCards();
  }

  function renderAddForm() {
    const host = $('#vaultAddForm');
    if (!host) return;
    if (!addMode) { host.innerHTML = ''; return; }
    host.innerHTML = `
      <section class="card vault-add">
        <div class="card-head">
          <div class="card-title"><span class="card-icon">${icon('plus')}</span><div><h3>Add a 2FA account</h3><p>Paste the setup link from the site, or type the secret key it shows.</p></div></div>
          <div class="segmented" id="vaultAddMode">
            <button type="button" data-mode="link" class="${addMode === 'link' ? 'active' : ''}">otpauth link</button>
            <button type="button" data-mode="secret" class="${addMode === 'secret' ? 'active' : ''}">Secret key</button>
          </div>
        </div>
        <div class="card-body">
          ${addMode === 'link' ? `
            <label class="field"><span>Setup link</span><input class="input mono" id="vaultUri" placeholder="otpauth://totp/Service:you@example.com?secret=...&issuer=Service" spellcheck="false" autocomplete="off" /></label>
          ` : `
            <div class="grid-2">
              <label class="field"><span>Service</span><input class="input" id="vaultIssuer" placeholder="e.g. GitHub" /></label>
              <label class="field"><span>Account</span><input class="input" id="vaultAccount" placeholder="e.g. you@example.com" /></label>
            </div>
            <label class="field vault-gap"><span>Secret key (Base32)</span><input class="input mono" id="vaultSecret" placeholder="JBSW Y3DP EHPK 3PXP" spellcheck="false" autocomplete="off" /></label>
            <div class="grid-4 vault-gap">
              <label class="field"><span>Type</span><select class="select" id="vaultType"><option value="totp">Time based</option><option value="hotp">Counter based</option></select></label>
              <label class="field"><span>Digits</span><select class="select" id="vaultDigits"><option>6</option><option>8</option><option>7</option></select></label>
              <label class="field"><span>Period (s)</span><input class="input" id="vaultPeriod" type="number" min="10" max="300" value="30" /></label>
              <label class="field"><span>Algorithm</span><select class="select" id="vaultAlg"><option>SHA1</option><option>SHA256</option><option>SHA512</option></select></label>
            </div>`}
          <div class="vault-auth-error" id="vaultAddError"></div>
        </div>
        <div class="card-foot vault-add-foot">
          <button class="btn" type="button" id="vaultAddCancel">Cancel</button>
          <button class="btn btn-primary" type="button" id="vaultAddSave">${icon('check')}Add account</button>
        </div>
      </section>`;
    MK.hydrate(host);
    host.querySelector('#vaultAddMode').addEventListener('click', (e) => {
      const b = e.target.closest('[data-mode]');
      if (b) { addMode = b.dataset.mode; renderAddForm(); }
    });
    $('#vaultAddCancel').addEventListener('click', () => { addMode = null; renderAddForm(); });
    $('#vaultAddSave').addEventListener('click', () => {
      if (addMode === 'link') MK.send('vault.totpAdd', { uri: $('#vaultUri').value.trim() });
      else MK.send('vault.totpAdd', {
        secret: $('#vaultSecret').value, issuer: $('#vaultIssuer').value, account: $('#vaultAccount').value,
        type: $('#vaultType').value, digits: parseInt($('#vaultDigits').value, 10), period: parseInt($('#vaultPeriod').value, 10) || 30,
        algorithm: $('#vaultAlg').value
      });
    });
    setTimeout(() => { const f = $('#vaultUri') || $('#vaultIssuer'); if (f) f.focus(); }, 20);
  }

  function renderCodeCards() {
    const host = $('#vaultCodes');
    if (!host) return;
    if (!accounts.length) {
      host.innerHTML = `<div class="empty-state vault-empty"><div class="empty-art">${icon('key')}</div><h4>No 2FA accounts yet</h4><p>When a site shows a QR code for two-factor sign-in, copy its setup link or secret key and add it here. Codes are generated on this PC; secrets stay encrypted.</p></div>`;
      return;
    }
    host.innerHTML = accounts.map((a) => {
      const binds = MK.bindingsFor ? MK.bindingsFor('vault.copycode', a.id) : [];
      const isHotp = a.type === 'hotp';
      return `
        <article class="vault-code" data-id="${esc(a.id)}">
          <div class="vault-code-head">
            <span class="vault-avatar">${avatar(a.issuer || a.account)}</span>
            <div class="vault-code-name"><strong>${esc(a.issuer || a.account || 'Account')}</strong><span>${esc(a.issuer ? a.account : '')}</span></div>
            <div class="vault-code-actions">
              <button class="icon-btn ghost" type="button" data-cact="bind" title="Bind to key">${icon('keyboard')}</button>
              <button class="icon-btn ghost danger" type="button" data-cact="delete" title="Remove">${icon('trash')}</button>
            </div>
          </div>
          <button class="vault-code-main" type="button" data-cact="copy" title="Copy code">
            <span class="vault-digits mono" data-code="${esc(a.id)}">${isHotp ? esc(groupCode(hotp[a.id] || '')) : '--- ---'}</span>
            ${isHotp ? `<span class="vault-hotp">${icon('arrows-clockwise')}<small>#${a.counter}</small></span>` : `
            <span class="vault-ring" data-ring="${esc(a.id)}">
              <svg viewBox="0 0 36 36" aria-hidden="true"><circle class="vault-ring-track" cx="18" cy="18" r="15"/><circle class="vault-ring-bar" cx="18" cy="18" r="15" pathLength="100" stroke-dasharray="100 100"/></svg>
              <small></small>
            </span>`}
          </button>
          <div class="vault-code-foot">
            <span>${isHotp ? 'Counter based: each copy makes a new code' : `Next <b class="mono" data-next="${esc(a.id)}"></b>`}</span>
            ${binds.length ? `<span class="chip accent">${icon('keyboard')}${esc(MK.describeBinding(binds[0]))}</span>` : `<span>${a.digits} digits${a.algorithm !== 'SHA1' ? ' · ' + a.algorithm : ''}</span>`}
          </div>
        </article>`;
    }).join('');
    MK.hydrate(host);
    host.onclick = (e) => {
      const card = e.target.closest('.vault-code');
      const act = e.target.closest('[data-cact]');
      if (!card || !act) return;
      const a = accounts.find((x) => x.id === card.dataset.id);
      if (!a) return;
      const name = a.issuer || a.account || 'Account';
      if (act.dataset.cact === 'copy') {
        MK.send('vault.copyCode', { id: a.id });
        card.classList.add('copied');
        setTimeout(() => card.classList.remove('copied'), 700);
      } else if (act.dataset.cact === 'bind') {
        MK.bindKey({ type: 'vault.copycode', target: a.id, label: 'Copy 2FA code: ' + name, name: name + ' code' });
      } else if (act.dataset.cact === 'delete') {
        if (confirm(`Remove ${name}? Make sure you can still sign in to it another way (another authenticator or backup codes).`)) MK.send('vault.totpDelete', { id: a.id });
      }
    };
    updateCodes();
  }

  function updateCodes() {
    if (!root || tab !== 'codes') return;
    const now = Date.now() + clockOffset;
    let needRefresh = false;
    accounts.forEach((a) => {
      if (a.type === 'hotp') return;
      const c = codes[a.id];
      const digits = root.querySelector(`[data-code="${a.id}"]`);
      const ring = root.querySelector(`[data-ring="${a.id}"]`);
      const next = root.querySelector(`[data-next="${a.id}"]`);
      if (!c || !digits) return;
      const periodMs = (c.period || 30) * 1000;
      const elapsed = now - c.validFrom;
      let code = c.code;
      let nextCode = c.next;
      if (elapsed >= periodMs) {
        // The host's "next" code is valid now; ask for fresh codes.
        code = elapsed < 2 * periodMs ? c.next : null;
        nextCode = null;
        needRefresh = true;
      }
      const left = Math.max(0, periodMs - (elapsed % periodMs));
      const secs = Math.ceil(left / 1000);
      digits.textContent = groupCode(code);
      if (next) next.textContent = nextCode ? groupCode(nextCode) : '';
      if (ring) {
        ring.querySelector('.vault-ring-bar').setAttribute('stroke-dasharray', `${(left / periodMs) * 100} 100`);
        ring.querySelector('small').textContent = String(secs);
        ring.classList.toggle('ending', secs <= 5);
      }
    });
    if (needRefresh && Date.now() - codesRequestedFor > 1500) {
      codesRequestedFor = Date.now();
      MK.send('vault.codes', {});
    }
  }

  /* ---------- files ---------- */
  function renderFiles(host) {
    const busy = Object.entries(progress);
    host.innerHTML = `
      <div class="vault-toolbar">
        <div>
          <h3 class="vault-h">Private files</h3>
          <p class="vault-sub">Each file is encrypted with its own key (AES-256-GCM), names included, and checked by decrypting it again before it is saved.</p>
        </div>
        <button class="btn btn-primary" type="button" id="vaultAddFiles">${icon('plus')}Add files</button>
      </div>
      <div class="vault-drop" id="vaultDrop">
        <span class="vault-drop-icon">${icon('upload-simple')}</span>
        <div><strong>Drop files here to encrypt them</strong><span>${st.settings.recycleOriginals ? 'Originals go to the Recycle Bin after they are verified.' : 'Originals are left where they are.'} Change this in Settings.</span></div>
      </div>
      ${busy.length ? `<div class="vault-progress-list">${busy.map(([name, p]) => `
        <div class="vault-progress ${p.error ? 'bad' : p.done ? 'ok' : ''}">
          ${icon(p.error ? 'warning-circle' : p.done ? 'check-circle' : p.export ? 'download-simple' : 'lock-key')}
          <div class="vault-progress-main"><strong>${esc(name)}</strong><span>${p.error ? esc(p.error) : p.done ? (p.export ? 'Exported' : 'Encrypted and verified') : `${p.export ? 'Decrypting' : 'Encrypting'}... ${p.pct}%`}</span>
          ${!p.done ? `<div class="meter"><span style="width:${p.pct}%"></span></div>` : ''}</div>
        </div>`).join('')}</div>` : ''}
      <div id="vaultFileList"></div>`;
    $('#vaultAddFiles').addEventListener('click', () => MK.send('vault.filesAdd', {}));
    wireDrop($('#vaultDrop'));
    renderFileList();
  }

  function renderFileList() {
    const host = $('#vaultFileList');
    if (!host) return;
    if (!files.length) {
      host.innerHTML = `<div class="empty-state small vault-empty"><div class="empty-art">${icon('folder')}</div><h4>The private folder is empty</h4><p>Add documents, photos or anything else you want kept encrypted.</p></div>`;
      return;
    }
    const total = files.reduce((n, f) => n + (f.size || 0), 0);
    host.innerHTML = `
      <div class="table-wrap vault-table">
        <table class="table">
          <thead><tr><th>Name</th><th class="num">Size</th><th>Added</th><th></th></tr></thead>
          <tbody>${files.map((f) => `
            <tr data-fid="${esc(f.id)}" class="${f.readable ? '' : 'vault-unreadable'}">
              <td><span class="vault-file-name">${icon(f.readable ? 'file' : 'warning')}${esc(f.name)}</span></td>
              <td class="num muted">${MK.formatBytes(f.size)}</td>
              <td class="muted">${dateText(f.added)}</td>
              <td class="vault-file-actions">
                ${f.readable ? `<button class="btn btn-sm" type="button" data-fact="open">${icon('arrow-square-out')}Open</button>
                <button class="btn btn-sm" type="button" data-fact="export">${icon('download-simple')}Export</button>` : ''}
                <button class="icon-btn ghost danger" type="button" data-fact="delete" title="Delete">${icon('trash')}</button>
              </td>
            </tr>`).join('')}</tbody>
        </table>
      </div>
      <p class="vault-foot-note">${files.length} file${files.length === 1 ? '' : 's'} · ${MK.formatBytes(total)}. Opened files are decrypted to a private temporary folder and wiped when the vault locks; edits to them are not saved back.</p>`;
    MK.hydrate(host);
    host.onclick = (e) => {
      const act = e.target.closest('[data-fact]');
      const rowEl = e.target.closest('[data-fid]');
      if (!act || !rowEl) return;
      const f = files.find((x) => x.id === rowEl.dataset.fid);
      if (!f) return;
      if (act.dataset.fact === 'open') MK.send('vault.fileOpen', { id: f.id });
      else if (act.dataset.fact === 'export') MK.send('vault.fileExport', { id: f.id });
      else if (act.dataset.fact === 'delete' && confirm(`Delete ${f.name} from the vault? This can't be undone.`)) MK.send('vault.fileDelete', { id: f.id });
    };
  }

  function wireDrop(zone) {
    const stop = (e) => { e.preventDefault(); e.stopPropagation(); };
    ['dragenter', 'dragover'].forEach((t) => zone.addEventListener(t, (e) => { stop(e); zone.classList.add('over'); }));
    ['dragleave', 'drop'].forEach((t) => zone.addEventListener(t, (e) => { stop(e); zone.classList.remove('over'); }));
    zone.addEventListener('drop', (e) => {
      const list = Array.from((e.dataTransfer && e.dataTransfer.files) || []);
      if (!list.length) return;
      const bridge = window.chrome && window.chrome.webview;
      if (bridge && typeof bridge.postMessageWithAdditionalObjects === 'function') {
        bridge.postMessageWithAdditionalObjects({ type: 'vault.dropFiles', payload: {} }, list);
      } else {
        MK.toast('Drag and drop needs a newer WebView2 runtime. Use Add files.', 'error');
      }
    });
  }

  /* ---------- app lock ---------- */
  function renderApps(host) {
    const apps = st.settings.lockedApps || [];
    const mode = st.appLock || {};
    const modeText = mode.mode === 'wmi' ? 'Watching app starts instantly (administrator).'
      : mode.mode === 'poll' ? 'Checking for new apps every second. Run the app as administrator for instant detection and to pause apps that run as administrator.'
      : 'Add an app to start watching.';
    host.innerHTML = `
      <div class="vault-toolbar">
        <div>
          <h3 class="vault-h">App lock</h3>
          <p class="vault-sub">While the vault is locked, these apps ask for your PIN when they start. A correct PIN lets the app run until the vault locks again; Cancel closes it.</p>
        </div>
      </div>
      <div class="notice warn vault-gap-b">${icon('shield-warning')}<span><b>A deterrent, not real security.</b> It stops casual use, but someone with access to your account can get around it (for example by renaming the app or closing MultiKey Dashboard). Windows components and this app can't be locked.</span></div>
      <section class="card">
        <div class="card-body">
          <div class="vault-app-add">
            <input class="input" id="vaultAppName" placeholder="App name, e.g. notepad.exe" spellcheck="false" />
            <button class="btn" type="button" id="vaultAppPick">${icon('folder-open')}Browse</button>
            <button class="btn btn-primary" type="button" id="vaultAppAdd">${icon('plus')}Add</button>
          </div>
          <div class="status-line ${mode.error ? 'warn' : apps.length ? 'ok' : ''}">${esc(mode.error || modeText)}</div>
          ${apps.length ? `<div class="vault-apps">${apps.map((a) => `
            <div class="vault-app" data-app="${esc(a)}">
              <span class="list-icon">${icon('app-window')}</span>
              <div class="list-main"><strong>${esc(a)}.exe</strong><span>${(mode.allowed || []).some((x) => x.toLowerCase() === a.toLowerCase()) ? 'Allowed until the vault locks' : 'Needs the PIN to start'}</span></div>
              <button class="icon-btn ghost danger" type="button" data-remove="${esc(a)}" title="Remove">${icon('x')}</button>
            </div>`).join('')}</div>` : `<div class="empty-state small vault-empty-inline"><div class="empty-art">${icon('app-window')}</div><h4>No locked apps</h4><p>Add an app by its program name or browse to its .exe.</p></div>`}
        </div>
      </section>`;
    const add = () => { const v = $('#vaultAppName').value.trim(); if (v) MK.send('vault.appAdd', { name: v }); };
    $('#vaultAppAdd').addEventListener('click', add);
    $('#vaultAppName').addEventListener('keydown', (e) => { if (e.key === 'Enter') add(); });
    $('#vaultAppPick').addEventListener('click', () => MK.send('vault.appPick', {}));
    host.querySelectorAll('[data-remove]').forEach((b) => b.addEventListener('click', () => MK.send('vault.appRemove', { name: b.dataset.remove })));
  }

  /* ---------- settings ---------- */
  function renderSettings(host) {
    const s = st.settings;
    const mins = [1, 2, 5, 10, 15, 30, 60, 120, 240];
    if (!mins.includes(s.autoLockMinutes)) mins.push(s.autoLockMinutes);
    host.innerHTML = `
      <div class="grid-2 vault-settings">
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon">${icon('lock')}</span><div><h3>Locking</h3><p>When the vault closes by itself.</p></div></div></div>
          <div class="card-body">
            <div class="setting-row">
              <div><strong>Auto-lock</strong><span>After this long without using the vault. It also locks when Windows locks or sleeps.</span></div>
              <select class="select vault-select" id="vaultAutoLock">${mins.sort((a, b) => a - b).map((m) => `<option value="${m}" ${m === s.autoLockMinutes ? 'selected' : ''}>${m < 60 ? m + ' min' : m / 60 + ' h'}</option>`).join('')}</select>
            </div>
            <div class="setting-row">
              <div><strong>Unlock with Windows account</strong><span>Adds a button that unlocks without the PIN while you are signed in to Windows. Convenient, but anyone using your unlocked PC can then open the vault.</span></div>
              <label class="switch"><input type="checkbox" id="vaultWin" ${st.windowsUnlock ? 'checked' : ''} /><span class="slider"></span></label>
            </div>
            <div class="setting-row">
              <div><strong>Move originals to the Recycle Bin</strong><span>After a file is encrypted and verified. Empty the bin yourself to really remove them.</span></div>
              <label class="switch"><input type="checkbox" id="vaultRecycle" ${s.recycleOriginals ? 'checked' : ''} /><span class="slider"></span></label>
            </div>
          </div>
        </section>
        <section class="card">
          <div class="card-head"><div class="card-title"><span class="card-icon">${icon('key')}</span><div><h3>Change PIN</h3><p>Your data is re-wrapped with the new PIN; files are not re-encrypted.</p></div></div></div>
          <div class="card-body vault-change">
            <label class="field"><span>Current PIN</span><input class="input" type="password" id="vaultOld" autocomplete="current-password" /></label>
            <label class="field"><span>New PIN or passphrase</span><input class="input" type="password" id="vaultNew" autocomplete="new-password" placeholder="At least 6 characters" /></label>
            <label class="field"><span>Repeat new PIN</span><input class="input" type="password" id="vaultNew2" autocomplete="new-password" /></label>
            <div class="row vault-change-foot"><span class="hint" id="vaultNewHint"></span><button class="btn btn-primary" type="button" id="vaultChange" ${st.busy ? 'disabled' : ''}>${icon('check')}Change PIN</button></div>
          </div>
        </section>
      </div>
      <section class="card vault-about">
        <div class="card-head"><div class="card-title"><span class="card-icon">${icon('shield-check')}</span><div><h3>How your vault is protected</h3><p>Everything stays on this PC.</p></div></div></div>
        <div class="card-body">
          <ul class="vault-facts">
            <li>A random 256-bit key encrypts everything with AES-256-GCM. Your PIN unlocks that key through PBKDF2-SHA256 with 600,000 iterations.</li>
            <li>Wrong PINs: 5 tries, then waits that double from 30 seconds up to an hour.</li>
            <li>2FA secrets never leave the app process; the page only sees the codes.</li>
            <li>Short number PINs are easy to brute-force if someone copies the vault files. Use a passphrase for real protection.</li>
          </ul>
          ${selfTestLine()}
        </div>
      </section>`;
    $('#vaultAutoLock').addEventListener('change', saveSettings);
    $('#vaultRecycle').addEventListener('change', saveSettings);
    $('#vaultWin').addEventListener('change', (e) => MK.send('vault.setWindowsUnlock', { on: e.target.checked }));
    $('#vaultNew').addEventListener('input', (e) => { $('#vaultNewHint').textContent = pinStrength(e.target.value).label; });
    $('#vaultChange').addEventListener('click', () => {
      const oldPin = $('#vaultOld').value; const n1 = $('#vaultNew').value; const n2 = $('#vaultNew2').value;
      if (!oldPin || !n1) { MK.toast('Fill in the current and the new PIN.', 'error'); return; }
      if (n1 !== n2) { MK.toast("The new PINs don't match.", 'error'); return; }
      if (n1.length < 6) { MK.toast('Use at least 6 characters.', 'error'); return; }
      MK.send('vault.changePin', { old: oldPin, new: n1 });
    });
  }

  function saveSettings() {
    MK.send('vault.saveSettings', { autoLockMinutes: parseInt($('#vaultAutoLock').value, 10), recycleOriginals: $('#vaultRecycle').checked });
  }

  /* ---------- actions + search ---------- */
  let registeredAccounts = [];
  function registerAccountActions() {
    const ids = accounts.map((a) => a.id);
    const gone = registeredAccounts.filter((id) => !ids.includes(id));
    if (gone.length) MK.unregisterActions('vault.copycode', gone);
    MK.registerActions(accounts.map((a) => ({ type: 'vault.copycode', target: a.id, label: 'Copy code: ' + (a.issuer || a.account), icon: 'key', group: 'Vault' })));
    registeredAccounts = ids;
  }

  function registerSearch() {
    if (typeof MK.registerSearch !== 'function') return;
    try {
      if (typeof MK.unregisterSearch === 'function') MK.unregisterSearch('vault.*');
      const unlocked = !!(st && st.unlocked);
      MK.registerSearch([
        { id: 'vault.open', title: 'Vault', subtitle: '2FA codes, private files and app lock', keywords: '2fa totp authenticator otp private files app lock pin', icon: 'lock-key', view: 'vault', section: 'Vault' },
        { id: 'vault.lock', title: 'Lock the vault', subtitle: 'Wipe keys and opened files now', keywords: 'lock', icon: 'lock', section: 'Vault', run: () => MK.send('vault.lock', {}) },
        ...(unlocked ? accounts.map((a) => ({ id: 'vault.code.' + a.id, title: 'Copy 2FA code: ' + (a.issuer || a.account), subtitle: a.account || '', keywords: '2fa totp code otp', icon: 'key', section: 'Vault', run: () => MK.send('vault.copyCode', { id: a.id }) })) : [])
      ]);
    } catch (err) { /* The palette is optional; the view still works. */ }
  }

  /* ---------- host messages ---------- */
  MK.on('vault.state', (p) => {
    const prev = st;
    st = p;
    if (!p.unlocked) { accounts = []; codes = {}; files = []; }
    registerSearch();
    if (!root) return;
    // Only re-render the whole view when the screen changes; otherwise patch small bits to keep inputs intact.
    const screenChanged = !prev || prev.exists !== p.exists || prev.unlocked !== p.unlocked || (prev.busy !== p.busy && !p.unlocked)
      || prev.lockoutSeconds !== p.lockoutSeconds || prev.windowsUnlock !== p.windowsUnlock;
    if (screenChanged) { render(); return; }
    const idle = $('#vaultIdle');
    if (idle) idle.textContent = idleText();
    if (p.unlocked && (tab === 'apps' || (tab === 'files' && prev.settings.recycleOriginals !== p.settings.recycleOriginals))) renderTab();
  });
  MK.on('vault.authError', (p) => {
    authError = p.error || '';
    const el = $('#vaultAuthError');
    if (el) el.textContent = authError;
    const pin = $('#vaultPin');
    if (pin && !pin.disabled) { pin.value = ''; pin.focus(); pin.classList.add('invalid'); }
  });
  MK.on('vault.locked', () => {
    authError = '';
    progress = {};
    showErase = false;
    addMode = null;
    unregisterAccounts();
  });
  MK.on('vault.accounts', (list) => {
    accounts = list || [];
    registerAccountActions();
    registerSearch();
    if (root && tab === 'codes') renderCodeCards();
  });
  MK.on('vault.codes', (p) => {
    clockOffset = (p.now || Date.now()) - Date.now();
    codes = {};
    (p.items || []).forEach((c) => { codes[c.id] = c; });
    updateCodes();
  });
  MK.on('vault.hotpCode', (p) => { hotp[p.id] = p.code; const el = root && root.querySelector(`[data-code="${p.id}"]`); if (el) el.textContent = groupCode(p.code); });
  MK.on('vault.addResult', (p) => {
    if (p.ok) { addMode = null; renderAddForm(); return; }
    const el = $('#vaultAddError');
    if (el) el.textContent = p.error || 'Could not add the account.';
    else MK.toast(p.error || 'Could not add the account.', 'error');
  });
  MK.on('vault.files', (list) => { files = list || []; if (root && tab === 'files') renderFileList(); });
  MK.on('vault.progress', (p) => {
    progress[p.name] = p;
    if (p.done && !p.error) setTimeout(() => { if (progress[p.name] === p) { delete progress[p.name]; if (tab === 'files') renderTab(); } }, 4000);
    if (root && tab === 'files' && st && st.unlocked) renderTab();
  });
  MK.on('vault.pinChanged', (p) => { if (p.ok && tab === 'settings') renderTab(); });

  function unregisterAccounts() {
    if (registeredAccounts.length) MK.unregisterActions('vault.copycode', registeredAccounts);
    registeredAccounts = [];
  }

  MK.registerActions([
    { type: 'vault.lock', target: 'lock', label: 'Lock vault', icon: 'lock', group: 'Vault', description: 'Lock the vault and wipe opened files' },
    { type: 'vault.copycode', target: '', label: 'Copy 2FA code', icon: 'key', group: 'Vault', matchAnyTarget: true, hidden: true }
  ]);

  MK.registerView({
    id: 'vault',
    title: 'Vault',
    subtitle: '2FA codes, encrypted private files and app lock behind one PIN',
    icon: 'lock-key',
    order: 68,
    mount(el) {
      root = el;
      render();
      MK.send('vault.get', {});
    },
    onShow() {
      MK.send('vault.get', {});
      clearInterval(ringTimer);
      ringTimer = setInterval(() => { if (visible()) updateCodes(); }, 250);
    },
    onHide() {
      clearInterval(ringTimer);
    }
  });

  if (typeof MK.onTheme === 'function') MK.onTheme(({ theme }) => MK.send('vault.theme', { theme }));
})();
