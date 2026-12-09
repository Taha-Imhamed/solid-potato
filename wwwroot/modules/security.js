/* Security view: Defender, firewall, camera/microphone use, failed sign-ins and Windows protection checks.
   Host module: Modules/Security/SecurityModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  /* ---------- Icons (Lucide, ISC licence) ---------- */
  const SHIELD = '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/>';
  MK.addIcons({
    'shield': SHIELD,
    'shield-check': SHIELD + '<path d="m9 12 2 2 4-4"/>',
    'shield-alert': SHIELD + '<path d="M12 8v4"/><path d="M12 16h.01"/>',
    'shield-x': SHIELD + '<path d="m14.5 9.5-5 5"/><path d="m9.5 9.5 5 5"/>',
    'brick-wall': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M12 9v6"/><path d="M16 15v6"/><path d="M16 3v6"/><path d="M3 15h18"/><path d="M3 9h18"/><path d="M8 15v6"/><path d="M8 3v6"/>',
    'webcam': '<circle cx="12" cy="10" r="8"/><circle cx="12" cy="10" r="3"/><path d="M7 22h10"/><path d="M12 22v-4"/>',
    'user-x': '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><line x1="17" x2="22" y1="8" y2="13"/><line x1="22" x2="17" y1="8" y2="13"/>',
    'user-check': '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><polyline points="16 11 18 13 22 9"/>',
    'scan-search': '<path d="M3 7V5a2 2 0 0 1 2-2h2"/><path d="M17 3h2a2 2 0 0 1 2 2v2"/><path d="M21 17v2a2 2 0 0 1-2 2h-2"/><path d="M7 21H5a2 2 0 0 1-2-2v-2"/><circle cx="12" cy="12" r="3"/><path d="m16 16-1.9-1.9"/>',
    'download': '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" x2="12" y1="15" y2="3"/>',
    'bug': '<path d="m8 2 1.88 1.88"/><path d="M14.12 3.88 16 2"/><path d="M9 7.13v-1a3.003 3.003 0 1 1 6 0v1"/><path d="M12 20c-3.3 0-6-2.7-6-6v-3a4 4 0 0 1 4-4h4a4 4 0 0 1 4 4v3c0 3.3-2.7 6-6 6"/><path d="M12 20v-9"/><path d="M6.53 9C4.6 8.8 3 7.1 3 5"/><path d="M6 13H2"/><path d="M3 21c0-2.1 1.7-3.9 3.8-4"/><path d="M20.97 5c0 2.1-1.6 3.8-3.5 4"/><path d="M22 13h-4"/><path d="M17.2 17c2.1.1 3.8 1.9 3.8 4"/>',
    'rotate-ccw': '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/>',
    'eye': '<path d="M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0"/><circle cx="12" cy="12" r="3"/>',
    'lock-keyhole': '<circle cx="12" cy="16" r="1"/><rect x="3" y="10" width="18" height="12" rx="2"/><path d="M7 10V7a5 5 0 0 1 10 0v3"/>',
    'network': '<rect x="16" y="16" width="6" height="6" rx="1"/><rect x="2" y="16" width="6" height="6" rx="1"/><rect x="9" y="2" width="6" height="6" rx="1"/><path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/><path d="M12 12V8"/>',
    'wifi': '<path d="M12 20h.01"/><path d="M2 8.82a15 15 0 0 1 20 0"/><path d="M5 12.859a10 10 0 0 1 14 0"/><path d="M8.5 16.429a5 5 0 0 1 7 0"/>',
    'house': '<path d="M15 21v-8a1 1 0 0 0-1-1h-4a1 1 0 0 0-1 1v8"/><path d="M3 10a2 2 0 0 1 .709-1.528l7-5.999a2 2 0 0 1 2.582 0l7 5.999A2 2 0 0 1 21 10v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>',
    'user-cog': '<circle cx="18" cy="15" r="3"/><circle cx="9" cy="7" r="4"/><path d="M10 15H6a4 4 0 0 0-4 4v2"/><path d="m21.7 16.4-.9-.3"/><path d="m15.2 13.9-.9-.3"/><path d="m16.6 18.7.3-.9"/><path d="m19.1 12.2.3-.9"/><path d="m19.6 18.7-.4-1"/><path d="m16.8 12.3-.4-1"/><path d="m14.3 16.6 1-.4"/><path d="m20.7 13.8 1-.4"/>'
  });

  /* ---------- State ---------- */
  let root = null;
  let settings = { camMicAlerts: false, signInAlerts: false };
  let elevated = false;
  let status = null;
  let privacy = null;
  let signIns = null;
  let job = null;
  let jobTimer = 0;
  let tickTimer = 0;
  const $ = (sel) => (root ? root.querySelector(sel) : null);
  const isVisible = () => MK.currentView === 'security' && !document.hidden;

  /* ---------- Formatting ---------- */
  function ago(iso) {
    if (!iso) return 'never';
    const t = new Date(iso).getTime();
    if (!t || t < 0 || new Date(iso).getFullYear() < 2000) return 'never';
    const s = Math.max(0, (Date.now() - t) / 1000);
    if (s < 60) return 'just now';
    if (s < 3600) return `${Math.floor(s / 60)} min ago`;
    if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
    const d = Math.floor(s / 86400);
    return d === 1 ? 'yesterday' : d < 60 ? `${d} days ago` : new Date(iso).toLocaleDateString();
  }

  function duration(seconds) {
    seconds = Math.max(0, Math.round(seconds));
    if (seconds < 60) return `${seconds} s`;
    if (seconds < 3600) return `${Math.floor(seconds / 60)} min ${seconds % 60 ? `${seconds % 60} s` : ''}`.trim();
    const m = Math.floor((seconds % 3600) / 60);
    return `${Math.floor(seconds / 3600)} h${m ? ` ${m} min` : ''}`;
  }

  function clock(iso) {
    const d = new Date(iso);
    const today = new Date();
    const sameDay = d.toDateString() === today.toDateString();
    return (sameDay ? '' : d.toLocaleDateString(undefined, { month: 'short', day: 'numeric' }) + ' ') +
      d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  }

  const pill = (cls, text, icon) => `<span class="badge ${cls}">${icon ? MK.icon(icon) : ''}${esc(text)}</span>`;

  /* ---------- Markup ---------- */
  function cardHead(icon, title, sub, right = '') {
    return `
      <div class="card-head sec-card-head">
        <div class="card-title">
          <span class="card-icon"><i data-icon="${icon}"></i></span>
          <div><h3>${title}</h3>${sub ? `<p>${sub}</p>` : ''}</div>
        </div>
        ${right}
      </div>`;
  }

  function markup() {
    return `
      <div id="secAdmin"></div>
      <section class="sec-hero" id="secHero">
        <div class="sec-hero-main">
          <span class="sec-hero-icon" id="secHeroIcon">${MK.icon('shield')}</span>
          <div class="sec-hero-text">
            <h3 id="secHeroTitle">Checking your PC…</h3>
            <p id="secHeroSub">Reading Defender, firewall and Windows settings.</p>
          </div>
          <div class="sec-hero-actions">
            <button class="btn btn-primary" type="button" id="secScanBtn"><i data-icon="scan-search"></i>Quick scan</button>
            <button class="btn btn-ghost" type="button" id="secUpdateBtn"><i data-icon="download"></i>Update definitions</button>
            <button class="icon-btn" type="button" id="secRefresh" title="Check again"><i data-icon="refresh-cw"></i></button>
          </div>
        </div>
        <div class="sec-job hidden" id="secJob"></div>
        <div class="sec-issues" id="secIssues"></div>
      </section>

      <div class="grid-2 sec-grid">
        <section class="card">
          ${cardHead('shield-check', 'Virus &amp; threat protection', '<span id="secAvSub">Microsoft Defender</span>',
            '<button class="btn btn-ghost small" type="button" data-open="virus"><i data-icon="external-link"></i>Open</button>')}
          <div class="card-body sec-body" id="secDefender"><div class="sec-loading"><span class="spinner"></span>Reading Defender…</div></div>
        </section>
        <div class="stack sec-col">
          <section class="card">
            ${cardHead('brick-wall', 'Firewall', 'Domain, private and public networks',
              '<button class="btn btn-ghost small" type="button" data-open="firewall"><i data-icon="external-link"></i>Open firewall settings</button>')}
            <div class="card-body sec-body" id="secFirewall"><div class="sec-loading"><span class="spinner"></span>Reading firewall…</div></div>
          </section>
          <section class="card">
            ${cardHead('lock-keyhole', 'Windows protection', 'Updates, app checks, account control and drive encryption')}
            <div class="card-body sec-body" id="secChecks"><div class="sec-loading"><span class="spinner"></span>Checking…</div></div>
          </section>
        </div>
      </div>

      <div class="grid-2 sec-grid">
        <section class="card">
          ${cardHead('webcam', 'Camera &amp; microphone', 'Apps using them now and recently', '<span class="badge" id="secLiveBadge"></span>')}
          <div class="card-body sec-body" id="secPrivacy"><div class="sec-loading"><span class="spinner"></span>Reading app access…</div></div>
          <div class="sec-opt">
            <div class="list-main"><strong>Alert me when an app starts using the camera or microphone</strong><span>A Windows notification from the tray, even while the dashboard is closed.</span></div>
            <label class="switch"><input type="checkbox" data-set="camMicAlerts" /><span class="slider"></span></label>
          </div>
        </section>
        <section class="card">
          ${cardHead('user-x', 'Failed sign-ins', 'Wrong passwords and blocked sign-ins', '<span class="badge" id="secSignBadge"></span>')}
          <div class="card-body sec-body" id="secSignIns"><div class="sec-loading"><span class="spinner"></span>Reading the Security log…</div></div>
          <div class="sec-opt">
            <div class="list-main"><strong>Alert me on failed sign-ins</strong><span id="secSignOptSub">A notification for each new failure (at most one a minute).</span></div>
            <label class="switch"><input type="checkbox" data-set="signInAlerts" /><span class="slider"></span></label>
          </div>
        </section>
      </div>`;
  }

  /* ---------- Render: hero ---------- */
  function renderAdmin() {
    const host = $('#secAdmin');
    host.innerHTML = elevated ? '' : `<div class="notice warn sec-notice">${MK.icon('shield-alert')}<span><b>Running as a standard user.</b> Scans, definition updates, BitLocker details and failed sign-ins need administrator. The installed app runs as administrator.</span></div>`;
  }

  function renderHero() {
    const hero = $('#secHero');
    const icon = $('#secHeroIcon');
    if (!status) return;
    if (status.error) {
      hero.className = 'sec-hero warn';
      icon.innerHTML = MK.icon('shield-alert');
      $('#secHeroTitle').textContent = 'Could not check your PC';
      $('#secHeroSub').textContent = status.error;
      return;
    }
    const level = status.level;
    hero.className = 'sec-hero ' + level;
    icon.innerHTML = MK.icon(level === 'ok' ? 'shield-check' : level === 'bad' ? 'shield-x' : 'shield-alert');
    $('#secHeroTitle').textContent = status.label;
    const need = status.issues.filter((i) => i.severity !== 'info').length;
    const notes = status.issues.length - need;
    const parts = [];
    if (need) parts.push(`${need} item${need === 1 ? '' : 's'} need${need === 1 ? 's' : ''} attention`);
    else parts.push('Antivirus, firewall and Windows protections are on');
    if (notes) parts.push(`${notes} note${notes === 1 ? '' : 's'}`);
    parts.push(`checked ${ago(status.checkedAt)}`);
    $('#secHeroSub').textContent = parts.join(' · ');

    const issues = $('#secIssues');
    issues.innerHTML = status.issues.map((i) => `
      <div class="sec-issue ${i.severity}">
        <span class="sec-dot"></span>
        <div class="list-main"><strong>${esc(i.title)}</strong><span>${esc(i.detail)}</span></div>
        ${i.fix ? `<button class="btn btn-ghost small" type="button" data-open="${esc(i.fix)}">${i.severity === 'info' ? 'Open' : 'Fix'}</button>` : ''}
      </div>`).join('');
    renderButtons();
  }

  function renderButtons() {
    const running = job && job.running;
    const scan = $('#secScanBtn');
    const update = $('#secUpdateBtn');
    const noTool = status && status.mpCmdRun === false;
    scan.disabled = !elevated || running || noTool;
    update.disabled = !elevated || running || noTool;
    const why = !elevated ? 'Needs administrator' : noTool ? 'MpCmdRun.exe was not found' : running ? 'A job is running' : '';
    scan.title = why || 'Scan the places malware usually hides (a few minutes)';
    update.title = why || 'Download the newest virus definitions';
    scan.innerHTML = running && job.kind === 'quick' ? '<span class="spinner sec-spin-light"></span>Scanning…' : `${MK.icon('scan-search')}Quick scan`;
    update.innerHTML = running && job.kind === 'update' ? '<span class="spinner"></span>Updating…' : `${MK.icon('download')}Update definitions`;
  }

  function renderJob() {
    const host = $('#secJob');
    clearInterval(jobTimer);
    if (!job) {
      host.classList.add('hidden');
      return;
    }
    host.classList.remove('hidden');
    const what = job.kind === 'quick' ? 'Quick scan' : 'Definition update';
    if (job.running) {
      const draw = () => {
        const secs = (Date.now() - new Date(job.startedAt).getTime()) / 1000;
        host.innerHTML = `
          <div class="sec-job-row">
            <span class="spinner"></span>
            <div class="list-main"><strong>${what} running</strong><span>${duration(secs)} · Microsoft Defender keeps working if you close the dashboard.</span></div>
            ${job.kind === 'quick' ? '<button class="btn btn-ghost small" type="button" id="secCancel"><i data-icon="x"></i>Cancel</button>' : ''}
          </div>
          <div class="sec-progress"><span></span></div>`;
        MK.hydrate(host);
      };
      draw();
      jobTimer = setInterval(() => { if (isVisible()) draw(); }, 1000);
    } else {
      const took = job.finishedAt ? duration((new Date(job.finishedAt) - new Date(job.startedAt)) / 1000) : '';
      host.innerHTML = `
        <div class="sec-job-row ${job.ok ? 'ok' : 'bad'}">
          ${MK.icon(job.ok ? 'circle-check' : 'circle-alert')}
          <div class="list-main"><strong>${esc(job.message)}</strong><span>${what} finished ${ago(job.finishedAt)}${took ? ` · took ${took}` : ''}</span></div>
          <button class="icon-btn" type="button" id="secJobClose" title="Dismiss">${MK.icon('x')}</button>
        </div>`;
    }
    renderButtons();
  }

  /* ---------- Render: Defender ---------- */
  function kv(label, value, cls = '') {
    return `<div class="sec-kv-row"><span>${label}</span><b class="${cls}">${value}</b></div>`;
  }

  function onOff(v, onText = 'On', offText = 'Off') {
    if (v == null) return pill('', 'Unknown');
    return v ? pill('ok', onText, 'circle-check') : pill('bad', offText, 'circle-alert');
  }

  function renderDefender() {
    const host = $('#secDefender');
    if (!status || status.error) return;
    const d = status.defender;
    const others = (status.avProducts || []).filter((p) => !p.isDefender);
    const activeOther = others.find((p) => p.enabled);
    $('#secAvSub').textContent = activeOther ? `${activeOther.name} is your active antivirus` : 'Microsoft Defender Antivirus';

    let html = '';
    if (others.length) {
      html += `<div class="sec-av-list">${others.map((p) => `
        <div class="sec-av">${MK.icon('shield')}<div class="list-main"><strong>${esc(p.name)}</strong><span>Registered with Windows Security</span></div>
          ${p.enabled ? pill('ok', 'Active') : pill('', 'Off')}${p.enabled && !p.upToDate ? pill('warn', 'Out of date') : ''}</div>`).join('')}</div>`;
    }
    if (!d.available) {
      html += `<div class="list-empty">${esc(d.error || 'Microsoft Defender is not available.')}</div>`;
    } else {
      const passive = (d.mode || '').toLowerCase().includes('passive');
      const defAge = d.signatureAgeDays;
      html += `<div class="sec-kv">
        ${kv('Real-time protection', passive ? pill('', 'Passive (another antivirus is active)') : onOff(d.realTime))}
        ${kv('Tamper protection', onOff(d.tamper))}
        ${kv('Virus definitions', `${esc(d.signatureVersion || '--')} <em class="${defAge >= 3 ? 'warn' : ''}">updated ${ago(d.signatureUpdated)}</em>`)}
        ${kv('Last quick scan', d.quickScanEnd ? `${ago(d.quickScanEnd)} <em>${clock(d.quickScanEnd)}</em>` : '<em>never</em>')}
        ${kv('Last full scan', d.fullScanEnd ? `${ago(d.fullScanEnd)} <em>${clock(d.fullScanEnd)}</em>` : '<em>never</em>')}
        ${kv('Engine', `<em>${esc(d.productVersion || '--')}${d.mode && d.mode !== 'Normal' ? ' · ' + esc(d.mode) : ''}</em>`)}
      </div>`;
    }

    const threats = status.threats || [];
    html += `<div class="sec-sub-head"><span>${MK.icon('bug')}Recent detections</span><em>last 30 days</em></div>`;
    html += threats.length
      ? threats.map((t) => `
        <div class="sec-threat ${t.resolved ? '' : 'active'}">
          <span class="sec-sev ${esc(t.severity)}">${esc(t.severity)}</span>
          <div class="list-main"><strong title="${esc(t.name)}">${esc(t.name)}</strong>
            <span title="${esc(t.resources.join('\n'))}">${esc(t.resources[0] || t.process || '')}</span></div>
          <div class="sec-threat-meta">${pill(t.resolved ? 'ok' : 'bad', t.status)}<em>${t.time ? ago(t.time) : ''}</em></div>
        </div>`).join('')
      : `<div class="sec-clean">${MK.icon('circle-check')}No threats found in the last 30 days.</div>`;
    host.innerHTML = html;
  }

  /* ---------- Render: firewall ---------- */
  function renderFirewall() {
    const host = $('#secFirewall');
    if (!status || status.error) return;
    const fw = status.firewall;
    const icons = { domain: 'network', private: 'house', public: 'wifi' };
    const tiles = fw.profiles.map((p) => `
      <div class="sec-fw ${p.enabled === false ? 'off' : p.enabled ? 'on' : ''}">
        <div class="sec-fw-top"><span class="sec-fw-icon">${MK.icon(icons[p.id] || 'shield')}</span>${p.active ? '<span class="badge accent">Your network</span>' : ''}</div>
        <strong>${esc(p.name)}</strong>
        <span>${p.enabled == null ? 'Unknown' : p.enabled ? (p.blockAllInbound ? 'On · blocking all incoming' : 'On') : 'Off'}</span>
      </div>`).join('');
    const others = fw.others && fw.others.length
      ? `<p class="hint" style="margin-top:12px">Also managed by: <b>${esc(fw.others.join(', '))}</b></p>` : '';
    const error = fw.error ? `<p class="hint" style="margin-top:12px">${esc(fw.error)}</p>` : '';
    host.innerHTML = `<div class="sec-fw-grid">${tiles}</div>${others}${error}`;
  }

  /* ---------- Render: checks ---------- */
  function renderChecks() {
    const host = $('#secChecks');
    if (!status || status.error) return;
    const c = status.checks;
    const tiles = [];

    tiles.push({
      icon: 'rotate-ccw', title: 'Windows Update', open: 'update',
      badge: c.rebootPending == null ? pill('', 'Unknown') : c.rebootPending ? pill('warn', 'Restart pending') : pill('ok', 'No restart needed'),
      sub: c.rebootPending ? 'Restart to finish: ' + c.rebootSources.join(', ') : 'No updates waiting for a restart'
    });

    const ss = { on: ['ok', 'On'], warn: ['ok', 'On · warns'], block: ['ok', 'On · blocks'], off: ['bad', 'Off'] }[c.smartScreen] || ['', 'Unknown'];
    const sac = { on: 'Smart App Control on', evaluation: 'Smart App Control evaluating', off: 'Smart App Control off' }[c.smartAppControl];
    tiles.push({
      icon: 'eye', title: 'SmartScreen', open: 'appbrowser', badge: pill(ss[0], ss[1]),
      sub: [c.smartScreenPolicy ? 'Set by policy' : 'Checks unknown apps and downloads', sac].filter(Boolean).join(' · ')
    });

    const uacText = { always: 'Always notify', default: 'Notify on app changes', nodim: 'Notify (no dimming)', never: 'Never notify' }[c.uacLevel] || '';
    tiles.push({
      icon: 'user-cog', title: 'User Account Control', open: 'uac',
      badge: c.uacEnabled == null ? pill('', 'Unknown') : c.uacEnabled && c.uacLevel !== 'never' ? pill('ok', 'On') : pill('bad', 'Off'),
      sub: uacText || 'Asks before apps change Windows'
    });

    const bl = {
      on: ['ok', 'On'], off: ['', 'Off'], encrypting: ['accent', 'Encrypting'], decrypting: ['warn', 'Decrypting'],
      suspended: ['warn', 'Suspended'], locked: ['ok', 'On · locked'], waiting: ['', 'Waiting for activation']
    }[c.bitLocker] || ['', c.bitLockerError ? 'Unavailable' : 'Unknown'];
    const blSub = c.bitLockerError ? c.bitLockerError
      : c.bitLockerSource === 'shell' ? 'Drive C: · details need administrator'
        : c.bitLockerPercent != null && c.bitLocker !== 'on' && c.bitLocker !== 'off' ? `Drive C: · ${c.bitLockerPercent}% encrypted` : 'Drive C:';
    tiles.push({ icon: 'lock-keyhole', title: 'BitLocker', open: 'bitlocker', badge: pill(bl[0], bl[1]), sub: blSub });

    host.innerHTML = `<div class="sec-checks">${tiles.map((t) => `
      <button type="button" class="sec-check" data-open="${t.open}" title="Open settings">
        <span class="sec-check-icon">${MK.icon(t.icon)}</span>
        <div class="list-main"><strong>${t.title}</strong><span>${esc(t.sub)}</span></div>
        ${t.badge}
      </button>`).join('')}</div>`;
  }

  /* ---------- Render: camera / microphone ---------- */
  function appIcon(a) {
    return a.iconUrl ? MK.img(a.iconUrl, 'app-window') : MK.icon('app-window');
  }

  function renderPrivacy() {
    const host = $('#secPrivacy');
    if (!privacy) return;
    if (privacy.error) {
      host.innerHTML = `<div class="list-empty">${esc(privacy.error)}</div>`;
      return;
    }
    const rows = [];
    (privacy.camera || []).forEach((a) => rows.push(Object.assign({ cap: 'camera' }, a)));
    (privacy.microphone || []).forEach((a) => rows.push(Object.assign({ cap: 'microphone' }, a)));
    const live = rows.filter((r) => r.inUse);
    const recent = rows.filter((r) => !r.inUse).sort((a, b) => new Date(b.lastStart) - new Date(a.lastStart)).slice(0, 8);

    const badge = $('#secLiveBadge');
    badge.className = 'badge ' + (live.length ? 'bad' : 'ok');
    badge.innerHTML = live.length ? `<span class="sec-live-dot"></span>${live.length} in use` : `${MK.icon('circle-check')}Not in use`;

    const capIcon = (cap) => (cap === 'camera' ? 'webcam' : 'mic');
    const liveHtml = live.length
      ? live.map((a) => `
        <div class="sec-app live">
          <span class="list-icon">${appIcon(a)}</span>
          <div class="list-main"><strong>${esc(a.name)}</strong><span>${a.packaged ? 'Store app' : esc(a.path || '')}</span></div>
          <span class="sec-cap live">${MK.icon(capIcon(a.cap))}<span class="sec-live-dot"></span><em data-since="${esc(a.lastStart)}">${duration((Date.now() - new Date(a.lastStart)) / 1000)}</em></span>
        </div>`).join('')
      : `<div class="sec-clean">${MK.icon('circle-check')}No app is using the camera or microphone right now.</div>`;

    const recentHtml = recent.length
      ? recent.map((a) => {
        const secs = a.lastStop ? (new Date(a.lastStop) - new Date(a.lastStart)) / 1000 : 0;
        const used = secs >= 1 ? duration(secs) : '';
        return `
        <div class="sec-app">
          <span class="list-icon">${appIcon(a)}</span>
          <div class="list-main"><strong>${esc(a.name)}</strong><span>${ago(a.lastStop || a.lastStart)}${used ? ` · for ${used}` : ''}</span></div>
          <span class="sec-cap">${MK.icon(capIcon(a.cap))}${a.cap === 'camera' ? 'Camera' : 'Mic'}</span>
        </div>`;
      }).join('')
      : '<div class="sec-none">No app has used them yet.</div>';

    host.innerHTML = `
      ${liveHtml}
      <div class="sec-sub-head"><span>${MK.icon('clock')}Recently used</span>
        <span class="sec-links"><button type="button" class="sec-link" data-open="camera">Camera settings</button><button type="button" class="sec-link" data-open="microphone">Microphone settings</button></span></div>
      ${recentHtml}`;
  }

  /* ---------- Render: sign-ins ---------- */
  function renderSignIns() {
    const host = $('#secSignIns');
    const badge = $('#secSignBadge');
    const toggle = root.querySelector('[data-set="signInAlerts"]');
    toggle.disabled = !elevated;
    $('#secSignOptSub').textContent = elevated
      ? 'A notification for each new failure (at most one a minute).'
      : 'Needs administrator: the Security log can only be read by administrators.';
    if (!signIns) return;
    if (signIns.needsAdmin) {
      badge.className = 'badge warn';
      badge.innerHTML = MK.icon('shield') + 'Needs administrator';
      host.innerHTML = `<div class="sec-empty">${MK.icon('lock-keyhole')}<div><strong>Needs administrator</strong>
        <p>Failed sign-ins are recorded in the Windows Security log (event 4625), which only administrators can read. The installed app runs as administrator and watches it live.</p></div></div>`;
      return;
    }
    if (signIns.error) {
      badge.className = 'badge warn';
      badge.textContent = 'Unavailable';
      host.innerHTML = `<div class="list-empty">${esc(signIns.error)}</div>`;
      return;
    }
    const events = signIns.events || [];
    badge.className = 'badge ' + (signIns.last24h ? 'bad' : 'ok');
    badge.innerHTML = signIns.last24h ? `${signIns.last24h} in 24 h` : `${MK.icon('circle-check')}None in 24 h`;
    host.innerHTML = events.length
      ? events.slice(0, 12).map((e) => `
        <div class="sec-fail">
          <span class="list-icon">${MK.icon('user-x')}</span>
          <div class="list-main"><strong>${esc(e.user)}${e.domain ? `<em> · ${esc(e.domain)}</em>` : ''}</strong>
            <span>${esc(e.reason)} · ${esc(e.logonType)}${e.ip ? ` · from ${esc(e.ip)}` : e.workstation ? ` · ${esc(e.workstation)}` : ''}${e.process ? ` · ${esc(e.process)}` : ''}</span></div>
          <em class="sec-time">${clock(e.time)}</em>
        </div>`).join('')
      : `<div class="sec-clean">${MK.icon('user-check')}No failed sign-ins in the last 7 days.</div>`;
  }

  function renderSettings() {
    if (!root) return;
    root.querySelectorAll('[data-set]').forEach((input) => { input.checked = Boolean(settings[input.dataset.set]); });
    renderAdmin();
    renderButtons();
  }

  function renderAll() {
    renderHero();
    renderDefender();
    renderFirewall();
    renderChecks();
  }

  /* ---------- Actions ---------- */
  function refresh() {
    const btn = $('#secRefresh');
    if (btn) btn.innerHTML = '<span class="spinner"></span>';
    MK.send('security.refresh');
  }

  function wire(el) {
    el.addEventListener('click', (e) => {
      const open = e.target.closest('[data-open]');
      if (open) {
        MK.send('security.open', { page: open.dataset.open });
        return;
      }
      if (e.target.closest('#secRefresh')) refresh();
      else if (e.target.closest('#secScanBtn')) MK.send('security.scan', { kind: 'quick' });
      else if (e.target.closest('#secUpdateBtn')) MK.send('security.scan', { kind: 'update' });
      else if (e.target.closest('#secCancel')) MK.send('security.cancelScan');
      else if (e.target.closest('#secJobClose')) { job = null; renderJob(); }
    });
    el.querySelectorAll('[data-set]').forEach((input) => input.addEventListener('change', () => {
      settings[input.dataset.set] = input.checked;
      MK.send('security.saveSettings', settings);
    }));
  }

  /* ---------- Host messages ---------- */
  MK.on('security.settings', (p) => {
    settings = p.settings || settings;
    elevated = Boolean(p.elevated);
    if (p.job) job = p.job;
    if (!root) return;
    renderSettings();
    renderJob();
    renderSignIns();
  });

  MK.on('security.status', (p) => {
    status = p;
    if (p.elevated != null) elevated = Boolean(p.elevated);
    if (p.job) job = p.job;
    if (!root) return;
    const btn = $('#secRefresh');
    if (btn) btn.innerHTML = MK.icon('refresh-cw');
    renderAdmin();
    renderAll();
    renderJob();
  });

  MK.on('security.privacy', (p) => {
    privacy = p;
    if (root) renderPrivacy();
  });

  MK.on('security.signIns', (p) => {
    signIns = p;
    if (root) renderSignIns();
  });

  MK.on('security.signInEvent', (e) => {
    if (!signIns || signIns.needsAdmin) return;
    signIns.events = [e].concat(signIns.events || []).slice(0, 50);
    signIns.last24h = (signIns.last24h || 0) + 1;
    if (root) renderSignIns();
  });

  MK.on('security.job', (j) => {
    job = j;
    if (root) renderJob();
  });

  MK.on('security.dryRun', (p) => {
    MK.toast(`Dry run (${p.kind}): ${p.plan || ''}${p.error ? ' · ' + p.error : ''}`, p.error ? 'error' : 'info');
  });

  /* ---------- View ---------- */
  MK.registerView({
    id: 'security',
    title: 'Security',
    subtitle: 'Antivirus, firewall, camera and microphone use, and sign-in protection',
    icon: 'shield',
    order: 65,
    mount(el) {
      root = el;
      el.innerHTML = markup();
      wire(el);
      renderSettings();
    },
    onShow() {
      MK.send('security.watch', { view: !document.hidden });
      // Status is cheap but not free (WMI): refresh when stale.
      if (!status || Date.now() - new Date(status.checkedAt || 0).getTime() > 60000) refresh();
      else { MK.send('security.privacy'); MK.send('security.signins'); }
      clearInterval(tickTimer);
      // Live "in use for" counters and "x min ago" texts.
      tickTimer = setInterval(() => {
        if (!isVisible() || !root) return;
        root.querySelectorAll('[data-since]').forEach((em) => { em.textContent = duration((Date.now() - new Date(em.dataset.since)) / 1000); });
      }, 1000);
    },
    onHide() {
      MK.send('security.watch', { view: false });
      clearInterval(tickTimer);
    }
  });

  document.addEventListener('visibilitychange', () => {
    if (MK.currentView === 'security') MK.send('security.watch', { view: !document.hidden });
  });

  /* ---------- Macro actions ---------- */
  MK.registerActions([
    { type: 'security.quickscan', target: 'quick', label: 'Defender quick scan', icon: 'scan-search', description: 'Run a Microsoft Defender quick scan (needs administrator)' },
    { type: 'security.updatedefs', target: 'update', label: 'Update virus definitions', icon: 'download', description: 'Download the newest Defender definitions (needs administrator)' },
    { type: 'security.open', target: 'security', label: 'Open Windows Security', icon: 'shield', description: 'Open the Windows Security app' },
    { type: 'security.open', target: 'firewall', label: 'Firewall settings', icon: 'brick-wall', description: 'Open Firewall & network protection' }
  ].map((a) => Object.assign({ group: 'Security' }, a)));

  MK.send('security.get');
})();
