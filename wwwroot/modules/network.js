/* Network view: overview, speed test, ping monitor, LAN devices, saved Wi-Fi passwords and a
   "join this Wi-Fi" QR code for the connected network or any saved profile.
   Host module: Modules/Network/NetworkModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    'wifi': '<path d="M12 20h.01"/><path d="M2 8.82a15 15 0 0 1 20 0"/><path d="M5 12.859a10 10 0 0 1 14 0"/><path d="M8.5 16.429a5 5 0 0 1 7 0"/>',
    'wifi-off': '<path d="M12 20h.01"/><path d="M8.5 16.429a5 5 0 0 1 7 0"/><path d="M5 12.859a10 10 0 0 1 5.17-2.69"/><path d="M19 12.859a10 10 0 0 0-2.007-1.523"/><path d="M2 8.82a15 15 0 0 1 4.177-2.643"/><path d="M22 8.82a15 15 0 0 0-11.288-3.764"/><path d="m2 2 20 20"/>',
    'router': '<rect width="20" height="8" x="2" y="14" rx="2"/><path d="M6.01 18H6"/><path d="M10.01 18H10"/><path d="M15 10v4"/><path d="M17.84 7.17a4 4 0 0 0-5.66 0"/><path d="M20.66 4.34a8 8 0 0 0-11.31 0"/>',
    'network': '<rect x="16" y="16" width="6" height="6" rx="1"/><rect x="2" y="16" width="6" height="6" rx="1"/><rect x="9" y="2" width="6" height="6" rx="1"/><path d="M5 16v-3a1 1 0 0 1 1-1h12a1 1 0 0 1 1 1v3"/><path d="M12 12V8"/>',
    'ethernet-port': '<path d="m15 20 3-3h2a2 2 0 0 0 2-2V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h2l3 3z"/><path d="M6 8v1"/><path d="M10 8v1"/><path d="M14 8v1"/><path d="M18 8v1"/>',
    'gauge': '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
    'radar': '<path d="M19.07 4.93A10 10 0 0 0 6.99 3.34"/><path d="M4 6h.01"/><path d="M2.29 9.62A10 10 0 1 0 21.31 8.35"/><path d="M16.24 7.76A6 6 0 1 0 8.23 16.67"/><path d="M12 18h.01"/><path d="M17.99 11.66A6 6 0 0 1 15.77 16.67"/><circle cx="12" cy="12" r="2"/><path d="m13.41 10.59 5.66-5.66"/>',
    'key': '<path d="m15.5 7.5 2.3 2.3a1 1 0 0 0 1.4 0l2.1-2.1a1 1 0 0 0 0-1.4L19 4"/><path d="m21 2-9.6 9.6"/><circle cx="7.5" cy="15.5" r="5.5"/>',
    'eye': '<path d="M2.062 12.348a1 1 0 0 1 0-.696 10.75 10.75 0 0 1 19.876 0 1 1 0 0 1 0 .696 10.75 10.75 0 0 1-19.876 0"/><circle cx="12" cy="12" r="3"/>',
    'eye-off': '<path d="M10.733 5.076a10.744 10.744 0 0 1 11.205 6.575 1 1 0 0 1 0 .696 10.747 10.747 0 0 1-1.444 2.49"/><path d="M14.084 14.158a3 3 0 0 1-4.242-4.242"/><path d="M17.479 17.499a10.75 10.75 0 0 1-15.417-5.151 1 1 0 0 1 0-.696 10.75 10.75 0 0 1 4.446-5.143"/><path d="m2 2 20 20"/>',
    'copy': '<rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>',
    'activity': '<path d="M22 12h-2.48a2 2 0 0 0-1.93 1.46l-2.35 8.36a.25.25 0 0 1-.48 0L9.24 2.18a.25.25 0 0 0-.48 0l-2.35 8.36A2 2 0 0 1 4.49 12H2"/>',
    'arrow-down': '<path d="M12 5v14"/><path d="m19 12-7 7-7-7"/>',
    'arrow-up': '<path d="m5 12 7-7 7 7"/><path d="M12 19V5"/>',
    'smartphone': '<rect width="14" height="20" x="5" y="2" rx="2" ry="2"/><path d="M12 18h.01"/>',
    'tv': '<rect width="20" height="15" x="2" y="7" rx="2" ry="2"/><polyline points="17 2 12 7 7 2"/>',
    'printer': '<path d="M6 18H4a2 2 0 0 1-2-2v-5a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v5a2 2 0 0 1-2 2h-2"/><path d="M6 9V3a1 1 0 0 1 1-1h10a1 1 0 0 1 1 1v6"/><rect x="6" y="14" width="12" height="8" rx="1"/>',
    'server': '<rect width="20" height="8" x="2" y="2" rx="2" ry="2"/><rect width="20" height="8" x="2" y="14" rx="2" ry="2"/><line x1="6" x2="6.01" y1="6" y2="6"/><line x1="6" x2="6.01" y1="18" y2="18"/>',
    'cpu': '<rect width="16" height="16" x="4" y="4" rx="2"/><rect width="6" height="6" x="9" y="9" rx="1"/><path d="M15 2v2"/><path d="M15 20v2"/><path d="M2 15h2"/><path d="M2 9h2"/><path d="M20 15h2"/><path d="M20 9h2"/><path d="M9 2v2"/><path d="M9 20v2"/>',
    'qr-code': '<rect width="5" height="5" x="3" y="3" rx="1"/><rect width="5" height="5" x="16" y="3" rx="1"/><rect width="5" height="5" x="3" y="16" rx="1"/><path d="M21 16h-3a2 2 0 0 0-2 2v3"/><path d="M21 21v.01"/><path d="M12 7v3a2 2 0 0 1-2 2H7"/><path d="M3 12h.01"/><path d="M12 3h.01"/><path d="M12 16v.01"/><path d="M16 12h1"/><path d="M21 12v.01"/><path d="M12 21v-1"/>',
    'scan-line': '<path d="M3 7V5a2 2 0 0 1 2-2h2"/><path d="M17 3h2a2 2 0 0 1 2 2v2"/><path d="M21 17v2a2 2 0 0 1-2 2h-2"/><path d="M7 21H5a2 2 0 0 1-2-2v-2"/><path d="M7 12h10"/>',
    'lock': '<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 10 0v4"/>',
    'lock-open': '<rect width="18" height="11" x="3" y="11" rx="2" ry="2"/><path d="M7 11V7a5 5 0 0 1 9.9-1"/>',
    'shield-check': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="m9 12 2 2 4-4"/>'
  });

  const TABS = [
    { id: 'overview', label: 'Overview', icon: 'globe' },
    { id: 'speed', label: 'Speed test', icon: 'gauge' },
    { id: 'ping', label: 'Ping monitor', icon: 'activity' },
    { id: 'lan', label: 'Devices', icon: 'radar' },
    { id: 'wifi', label: 'Wi-Fi', icon: 'key' }
  ];

  const state = {
    tab: 'overview',
    info: null,
    publicIp: null,
    publicIpBusy: false,
    live: [],          // [{down, up}] bits/s, last 60 s
    settings: null,
    speed: { running: false, phase: '', mbps: 0, progress: 0, ping: null, jitter: null, down: null, up: null, server: '', error: '' },
    pings: { active: false, hosts: [] },
    scan: { running: false, phase: '', done: 0, total: 0, hosts: null, subnet: '', time: null, error: '' },
    wifi: { loaded: false, profiles: [], error: null, elevated: false },
    keys: {},          // profile name -> { key, open, error, busy } while the tab is visible
    qr: null           // { busy, requested, name, ssid, qr, type, hidden, security, error, needsAdmin } while shown
  };
  let root = null;
  let visible = false;

  /* ---------- formatting ---------- */

  function formatBits(bits) {
    const n = Number(bits) || 0;
    if (n >= 1e9) return (n / 1e9).toFixed(2) + ' Gbps';
    if (n >= 1e6) return (n / 1e6).toFixed(n >= 1e8 ? 0 : 1) + ' Mbps';
    if (n >= 1e3) return (n / 1e3).toFixed(0) + ' kbps';
    return n.toFixed(0) + ' bps';
  }

  function formatMbps(v) {
    if (v == null) return '–';
    return v >= 100 ? v.toFixed(0) : v.toFixed(1);
  }

  function timeAgo(iso) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    return d.toLocaleDateString(undefined, { day: 'numeric', month: 'short' }) + ', ' + d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  }

  /* ---------- tabs ---------- */

  function setTab(id) {
    if (state.tab === 'wifi' && id !== 'wifi') hideKeys();
    state.tab = id;
    root.querySelectorAll('.net-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === id));
    root.querySelectorAll('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== id));
    if (id === 'wifi' && !state.wifi.loaded) MK.send('network.wifiList');
    renderPane(id);
  }

  function renderPane(id) {
    if (id === 'overview') { renderOverview(); renderLive(); }
    if (id === 'speed') renderSpeed();
    if (id === 'ping') { renderPingSettings(); renderPings(); }
    if (id === 'lan') renderScan();
    if (id === 'wifi') renderWifi();
  }

  /* ---------- overview ---------- */

  function signalBars(bars) {
    const n = Math.max(0, Math.min(5, Number(bars) || 0));
    return `<span class="net-bars" title="Signal ${n} of 5">${[1, 2, 3, 4, 5].map((i) => `<i class="${i <= n ? 'on' : ''}" style="height:${4 + i * 3}px"></i>`).join('')}</span>`;
  }

  function renderOverview() {
    if (!root) return;
    const el = root.querySelector('#netOverview');
    const i = state.info;
    if (!i) {
      el.innerHTML = '<div class="list-empty net-loading"><span class="spinner"></span>Reading network information…</div>';
      return;
    }
    if (!i.connected) {
      el.innerHTML = `<div class="list-empty">${MK.icon('wifi-off')} Not connected to a network.</div>`;
      return;
    }
    const kindIcon = i.kind === 'wifi' ? 'wifi' : i.kind === 'ethernet' ? 'ethernet-port' : 'network';
    const kindLabel = i.kind === 'wifi' ? 'Wi-Fi' : i.kind === 'ethernet' ? 'Ethernet' : 'Network';
    const connValue = i.kind === 'wifi' ? (i.ssid || 'Wi-Fi') : kindLabel;
    const speed = i.linkSpeedMbps ? (i.linkSpeedMbps >= 1000 ? (i.linkSpeedMbps / 1000) + ' Gbps link' : i.linkSpeedMbps + ' Mbps link') : '';
    const pub = state.publicIp;
    el.innerHTML = `
      <div class="stat-tile">
        <div class="stat-label">${MK.icon(kindIcon)}<span>Connection</span>${i.kind === 'wifi' && i.signalBars != null ? signalBars(i.signalBars) : ''}</div>
        <div class="stat-value net-val" title="${esc(connValue)}">${esc(connValue)}</div>
        <div class="stat-sub" title="${esc(i.description)}">${esc([i.kind === 'wifi' ? 'Wi-Fi' : '', speed, i.description].filter(Boolean).join(' · '))}</div>
      </div>
      <div class="stat-tile">
        <div class="stat-label">${MK.icon('monitor')}<span>This PC</span></div>
        <div class="stat-value net-val mono-num">${esc(i.ip || '–')}</div>
        <div class="stat-sub">${esc(['/' + i.prefixLength, i.mac ? 'MAC ' + i.mac : ''].filter(Boolean).join(' · '))}</div>
      </div>
      <div class="stat-tile">
        <div class="stat-label">${MK.icon('router')}<span>Router</span></div>
        <div class="stat-value net-val mono-num">${esc(i.gateway || '–')}</div>
        <div class="stat-sub" title="${esc((i.dns || []).join(', '))}">DNS ${esc((i.dns || []).join(', ') || '–')}</div>
      </div>
      <div class="stat-tile net-public">
        <div class="stat-label">${MK.icon('globe')}<span>Public IP</span></div>
        ${pub && pub.ip
          ? `<div class="stat-value net-val mono-num">${esc(pub.ip)}</div><div class="stat-sub">From api.ipify.org</div>`
          : `<div class="net-public-btn"><button class="btn btn-ghost small" id="netPublicBtn" type="button" ${state.publicIpBusy ? 'disabled' : ''}>
               ${state.publicIpBusy ? '<span class="spinner"></span>' : MK.icon('eye')}Show public IP</button></div>
             <div class="stat-sub">${pub && pub.error ? esc(pub.error) : 'Only looked up when you ask'}</div>`}
      </div>`;
    const btn = el.querySelector('#netPublicBtn');
    if (btn) btn.addEventListener('click', () => {
      state.publicIpBusy = true;
      renderOverview();
      MK.send('network.publicIp');
    });
  }

  function renderLive() {
    if (!root) return;
    const last = state.live[state.live.length - 1] || { down: 0, up: 0 };
    root.querySelector('#netLiveDown').textContent = formatBits(last.down);
    root.querySelector('#netLiveUp').textContent = formatBits(last.up);
    const svg = root.querySelector('#netLiveChart');
    const w = 600, h = 120, n = 60;
    const data = state.live.slice(-n);
    const max = Math.max(1e5, ...data.map((d) => Math.max(d.down, d.up))) * 1.15;
    const path = (key) => {
      if (data.length < 2) return '';
      const step = w / (n - 1);
      const offset = (n - data.length) * step;
      const pts = data.map((d, i) => [offset + i * step, h - (d[key] / max) * (h - 6) - 1]);
      return pts.map((p, i) => (i ? 'L' : 'M') + p[0].toFixed(1) + ' ' + p[1].toFixed(1)).join(' ');
    };
    const down = path('down');
    const up = path('up');
    const area = (d) => (d ? `${d} L ${w} ${h} L ${(w - (data.length - 1) * (w / (n - 1))).toFixed(1)} ${h} Z` : '');
    svg.innerHTML = `
      <defs>
        <linearGradient id="netGradDown" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--chart-1)" stop-opacity="0.3"/><stop offset="1" stop-color="var(--chart-1)" stop-opacity="0"/></linearGradient>
        <linearGradient id="netGradUp" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="var(--chart-2)" stop-opacity="0.22"/><stop offset="1" stop-color="var(--chart-2)" stop-opacity="0"/></linearGradient>
      </defs>
      ${[0.25, 0.5, 0.75].map((f) => `<line x1="0" x2="${w}" y1="${h * f}" y2="${h * f}" class="net-grid"/>`).join('')}
      <path d="${area(down)}" fill="url(#netGradDown)"/>
      <path d="${area(up)}" fill="url(#netGradUp)"/>
      <path d="${down}" class="net-line-down"/>
      <path d="${up}" class="net-line-up"/>`;
    root.querySelector('#netLiveScale').textContent = 'Scale ' + formatBits(max);
  }

  /* ---------- speed test ---------- */

  const GAUGE_MAX = 1000;
  function gaugeFraction(mbps) {
    const v = Math.max(0, Number(mbps) || 0);
    return Math.min(1, Math.log10(1 + v) / Math.log10(1 + GAUGE_MAX));
  }

  function gaugeSvg() {
    // 240° arc, radius 90, centre (110,110).
    const r = 90, cx = 110, cy = 110, start = 150, sweep = 240;
    const pt = (deg) => [cx + r * Math.cos(deg * Math.PI / 180), cy + r * Math.sin(deg * Math.PI / 180)];
    const [sx, sy] = pt(start);
    const [ex, ey] = pt(start + sweep);
    const arc = `M ${sx.toFixed(2)} ${sy.toFixed(2)} A ${r} ${r} 0 1 1 ${ex.toFixed(2)} ${ey.toFixed(2)}`;
    const ticks = [0, 1, 5, 10, 50, 100, 500, 1000].map((v) => {
      const deg = start + sweep * gaugeFraction(v);
      const [x1, y1] = [cx + (r - 16) * Math.cos(deg * Math.PI / 180), cy + (r - 16) * Math.sin(deg * Math.PI / 180)];
      const [lx, ly] = [cx + (r - 30) * Math.cos(deg * Math.PI / 180), cy + (r - 30) * Math.sin(deg * Math.PI / 180)];
      return `<circle cx="${x1.toFixed(1)}" cy="${y1.toFixed(1)}" r="1.6" class="net-tick"/><text x="${lx.toFixed(1)}" y="${(ly + 3).toFixed(1)}" class="net-tick-label">${v}</text>`;
    }).join('');
    return `<svg viewBox="0 0 220 200" class="net-gauge-svg">
      <defs><linearGradient id="netGaugeGrad" x1="0" y1="0" x2="1" y2="0"><stop offset="0" stop-color="var(--primary)"/><stop offset="1" stop-color="var(--primary-hover)"/></linearGradient></defs>
      <path d="${arc}" class="net-gauge-track" pathLength="100"/>
      <path d="${arc}" class="net-gauge-arc" id="netGaugeArc" pathLength="100" stroke-dasharray="0 1000" style="opacity:0"/>
      ${ticks}
    </svg>`;
  }

  function renderSpeed() {
    if (!root) return;
    const s = state.speed;
    const running = s.running;
    const live = s.phase === 'download' || s.phase === 'upload';
    const value = live ? s.mbps : (s.phase === 'done' ? s.down : null);
    const arc = root.querySelector('#netGaugeArc');
    if (arc) {
      const f = gaugeFraction(value) * 100;
      arc.setAttribute('stroke-dasharray', `${f.toFixed(2)} 1000`);
      arc.style.opacity = f > 0.2 ? '1' : '0';
      arc.classList.toggle('up', s.phase === 'upload');
    }
    root.querySelector('#netGaugeValue').textContent = value == null ? (s.phase === 'ping' && s.ping != null ? s.ping.toFixed(0) : '–') : formatMbps(value);
    root.querySelector('#netGaugeUnit').textContent = s.phase === 'ping' ? 'ms' : 'Mbps';
    const phaseLabel = {
      start: 'Connecting…', ping: 'Measuring latency', download: 'Download', upload: 'Upload',
      done: 'Download', cancelled: 'Cancelled', error: 'Failed', '': 'Ready'
    }[s.phase] || '';
    root.querySelector('#netGaugePhase').innerHTML = `${s.phase === 'download' || s.phase === 'done' ? MK.icon('arrow-down') : s.phase === 'upload' ? MK.icon('arrow-up') : ''}${esc(phaseLabel)}`;

    const stat = (id, v, unit) => {
      root.querySelector(id).innerHTML = v == null ? '<span class="dim">–</span>' : `${esc(v)}<small>${unit}</small>`;
    };
    stat('#netResDown', s.down != null ? formatMbps(s.down) : (s.phase === 'download' ? formatMbps(s.mbps) : null), 'Mbps');
    stat('#netResUp', s.up != null ? formatMbps(s.up) : (s.phase === 'upload' ? formatMbps(s.mbps) : null), 'Mbps');
    stat('#netResPing', s.ping != null ? s.ping.toFixed(0) : null, 'ms');
    stat('#netResJitter', s.jitter != null ? s.jitter.toFixed(1) : null, 'ms');

    const overall = { start: 0, ping: 0.1 * s.progress, download: 0.1 + 0.5 * s.progress, upload: 0.6 + 0.4 * s.progress }[s.phase];
    root.querySelector('#netSpeedMeter').style.width = running ? ((overall || 0) * 100).toFixed(1) + '%' : (s.phase === 'done' ? '100%' : '0%');
    root.querySelector('#netSpeedMeterWrap').classList.toggle('hidden', !running && s.phase !== 'done');
    root.querySelector('#netSpeedStart').classList.toggle('hidden', running);
    root.querySelector('#netSpeedCancel').classList.toggle('hidden', !running);
    const status = root.querySelector('#netSpeedStatus');
    status.className = 'status-line ' + (s.phase === 'error' ? 'err' : s.phase === 'done' ? 'ok' : '');
    status.innerHTML = s.phase === 'error' ? MK.icon('circle-alert') + `<span>${esc(s.error)}</span>`
      : s.phase === 'done' ? MK.icon('circle-check') + `<span>Finished${s.server ? ' · Cloudflare ' + esc(s.server) : ''}</span>`
        : running && s.server ? MK.icon('server') + `<span>Cloudflare ${esc(s.server)}</span>` : '';
    renderHistory();
  }

  function renderHistory() {
    if (!root) return;
    const list = root.querySelector('#netHistory');
    const history = (state.settings && state.settings.speedHistory) || [];
    root.querySelector('#netHistoryClear').classList.toggle('hidden', history.length === 0);
    if (history.length === 0) {
      list.innerHTML = '<div class="list-empty">No results yet. Run a speed test to start the history.</div>';
      return;
    }
    const best = Math.max(...history.map((h) => h.down));
    list.innerHTML = history.map((h) => `
      <div class="list-row net-hist-row">
        <div class="list-icon">${MK.icon('gauge')}</div>
        <div class="list-main"><strong>${esc(timeAgo(h.time))}</strong><span>${h.server ? 'Cloudflare ' + esc(h.server) : 'Cloudflare'}</span></div>
        <div class="net-hist-bar" title="Download relative to your best result"><span style="width:${best > 0 ? (h.down / best) * 100 : 0}%"></span></div>
        <div class="net-hist-val">${MK.icon('arrow-down')}<b>${formatMbps(h.down)}</b><small>Mbps</small></div>
        <div class="net-hist-val">${MK.icon('arrow-up')}<b>${formatMbps(h.up)}</b><small>Mbps</small></div>
        <div class="net-hist-val ping"><b>${Number(h.ping).toFixed(0)}</b><small>ms</small></div>
      </div>`).join('');
  }

  /* ---------- ping monitor ---------- */

  function renderPingSettings() {
    if (!root || !state.settings) return;
    const s = state.settings;
    root.querySelector('#netPingToggle').checked = s.pingEnabled;
    root.querySelector('#netPingHidden').checked = s.pingWhenHidden;
    root.querySelector('#netPingAlerts').checked = s.pingAlerts;
    const set = (sel, v) => { const input = root.querySelector(sel); if (document.activeElement !== input) input.value = v; };
    set('#netPingThreshold', s.pingThresholdMs);
    set('#netPingLoss', s.pingLossCount);
    set('#netPingCooldown', s.alertCooldownMinutes);
  }

  function sparkline(samples, threshold) {
    const w = 240, h = 40, n = 60;
    const ok = samples.filter((v) => v != null);
    // Scale to the data so small changes stay visible; the threshold line shows only when in range.
    const max = Math.max(20, ...ok) * 1.35;
    const step = w / (n - 1);
    const offset = (n - samples.length) * step;
    let d = '';
    let pen = false;
    const lost = [];
    samples.forEach((v, i) => {
      const x = offset + i * step;
      if (v == null) { pen = false; lost.push(x); return; }
      const y = h - 2 - (Math.min(v, max) / max) * (h - 6);
      d += (pen ? 'L' : 'M') + x.toFixed(1) + ' ' + y.toFixed(1) + ' ';
      pen = true;
    });
    const ty = h - 2 - (threshold / max) * (h - 6);
    return `<svg viewBox="0 0 ${w} ${h}" preserveAspectRatio="none" class="net-spark">
      <line x1="0" x2="${w}" y1="${h - 1}" y2="${h - 1}" class="net-spark-base"/>
      ${threshold <= max ? `<line x1="0" x2="${w}" y1="${ty.toFixed(1)}" y2="${ty.toFixed(1)}" class="net-spark-th"/>` : ''}
      <path d="${d}" class="net-spark-line"/>
      ${lost.map((x) => `<rect x="${(x - 1.5).toFixed(1)}" y="${h - 9}" width="3" height="9" rx="1" class="net-spark-lost"/>`).join('')}
    </svg>`;
  }

  function renderPings() {
    if (!root) return;
    const list = root.querySelector('#netPingList');
    const s = state.settings;
    if (!s) return;
    const threshold = s.pingThresholdMs;
    const live = {};
    (state.pings.hosts || []).forEach((h) => { live[h.host.toLowerCase()] = h; });
    const status = root.querySelector('#netPingStatus');
    status.className = 'status-line ' + (state.pings.active ? 'ok' : '');
    status.innerHTML = s.pingEnabled
      ? (state.pings.active ? MK.icon('activity') + '<span>Pinging every second' + (s.pingWhenHidden ? ', also while the dashboard is hidden' : ' while this view is open') + '.</span>' : '')
      : MK.icon('info') + '<span>Turn the monitor on to ping these hosts every second.</span>';

    if (s.pingHosts.length === 0) {
      list.innerHTML = '<div class="list-empty">No hosts. Add one below.</div>';
      return;
    }
    list.innerHTML = s.pingHosts.map((cfg) => {
      const h = live[cfg.host.toLowerCase()] || { samples: [], loss: 0 };
      const last = h.last;
      const cls = last == null ? (h.samples.length ? 'bad' : '') : last > threshold ? 'warn' : 'ok';
      const title = cfg.label || cfg.host;
      const sub = cfg.host === 'gateway' ? (h.resolved ? 'Router · ' + h.resolved : 'Your router') : (cfg.label ? cfg.host : '');
      return `
        <div class="list-row net-ping-row" data-host="${esc(cfg.host)}">
          <div class="list-icon net-ping-icon ${cls}">${MK.icon(cfg.host === 'gateway' ? 'router' : 'server')}</div>
          <div class="list-main net-ping-main"><strong>${esc(title)}</strong><span>${esc(sub)}</span></div>
          <div class="net-ping-chart">${sparkline(h.samples || [], threshold)}</div>
          <div class="net-ping-stats">
            <div class="net-ping-last ${cls}">${last == null ? (h.samples.length ? 'lost' : '–') : last + '<small>ms</small>'}</div>
            <div class="net-ping-meta">avg ${h.avg != null ? Math.round(h.avg) : '–'} · max ${h.max != null ? h.max : '–'} · loss ${h.loss != null ? h.loss : 0}%</div>
          </div>
          <button class="icon-btn danger" data-remove type="button" title="Stop monitoring ${esc(title)}">${MK.icon('trash')}</button>
        </div>`;
    }).join('');
    list.querySelectorAll('[data-remove]').forEach((b) => b.addEventListener('click', () => {
      MK.send('network.removeHost', { host: b.closest('.net-ping-row').dataset.host });
    }));
  }

  function savePingSettings() {
    MK.send('network.setPing', {
      pingEnabled: root.querySelector('#netPingToggle').checked,
      pingWhenHidden: root.querySelector('#netPingHidden').checked,
      pingAlerts: root.querySelector('#netPingAlerts').checked,
      pingThresholdMs: Number(root.querySelector('#netPingThreshold').value) || 150,
      pingLossCount: Number(root.querySelector('#netPingLoss').value) || 3,
      alertCooldownMinutes: Number(root.querySelector('#netPingCooldown').value) || 5
    });
  }

  /* ---------- LAN scan ---------- */

  function hostIcon(h) {
    if (h.isRouter) return 'router';
    if (h.isSelf) return 'monitor';
    const v = (h.vendor || '').toLowerCase();
    if (/apple|samsung|xiaomi|huawei|google/.test(v)) return 'smartphone';
    if (/roku|sonos|sony|nvidia/.test(v)) return 'tv';
    if (/brother|canon|epson/.test(v)) return 'printer';
    if (/espressif|raspberry|philips|wyze|hikvision/.test(v)) return 'cpu';
    if (/synology/.test(v)) return 'server';
    if (/tp-link|netgear|ubiquiti|mikrotik|avm|asus|cisco/.test(v)) return 'router';
    return 'network';
  }

  function renderScan() {
    if (!root) return;
    const s = state.scan;
    const btn = root.querySelector('#netScanBtn');
    btn.disabled = s.running;
    btn.innerHTML = s.running ? '<span class="spinner"></span>Scanning…' : `${MK.icon('radar')}${s.hosts ? 'Scan again' : 'Scan network'}`;
    root.querySelector('#netScanCancel').classList.toggle('hidden', !s.running);
    const progress = root.querySelector('#netScanProgress');
    progress.classList.toggle('hidden', !s.running);
    if (s.running) {
      const fraction = s.total ? s.done / s.total : 0;
      const overall = s.phase === 'names' ? 0.8 + 0.2 * fraction : 0.8 * fraction;
      progress.querySelector('span').style.width = (overall * 100).toFixed(1) + '%';
      root.querySelector('#netScanText').textContent = s.phase === 'names'
        ? `Looking up names ${s.done}/${s.total}`
        : s.total ? `Pinging ${s.done}/${s.total} addresses` : 'Starting…';
    }
    const sub = root.querySelector('#netScanSub');
    sub.textContent = s.running ? root.querySelector('#netScanText').textContent
      : s.error ? s.error
        : s.hosts ? `${s.hosts.length} devices on ${s.subnet} · scanned ${timeAgo(s.time)}`
          : 'Finds devices on your local network with ping and the ARP table.';

    const list = root.querySelector('#netLanList');
    if (!s.hosts) {
      list.innerHTML = s.running
        ? '<div class="list-empty net-lan-empty"><span class="spinner"></span><span>Scanning your network…</span></div>'
        : `<div class="list-empty net-lan-empty">${MK.icon('radar')}<span>Scan to list phones, PCs, TVs and smart-home devices on your network.</span></div>`;
      return;
    }
    list.innerHTML = s.hosts.map((h) => {
      const title = h.name || h.ip;
      const parts = [];
      if (h.name) parts.push(h.ip);
      if (h.mac) parts.push(h.mac);
      if (h.vendor) parts.push(h.vendor);
      return `
        <div class="list-row net-lan-row ${h.isSelf ? 'self' : ''} ${h.isRouter ? 'router' : ''}">
          <div class="list-icon">${MK.icon(hostIcon(h))}</div>
          <div class="list-main"><strong title="${esc(title)}">${esc(title)}</strong><span class="mono-num">${esc(parts.join(' · '))}</span></div>
          ${h.isSelf ? '<span class="badge accent">This PC</span>' : ''}
          ${h.isRouter ? '<span class="badge ok">Router</span>' : ''}
          <span class="net-lan-ping">${h.pingMs != null ? (h.isSelf ? '' : h.pingMs + ' ms') : '<span class="dim" title="Did not answer ping; found in the ARP table">no ping</span>'}</span>
        </div>`;
    }).join('');
  }

  /* ---------- Wi-Fi passwords ---------- */

  function hideKeys() {
    state.keys = {};
    state.qr = null;
    if (root) { renderWifi(); renderQr(); }
  }

  /* ---------- Wi-Fi QR code ---------- */

  function requestQr(name) {
    state.qr = { busy: true, requested: name || 'current', name: name === 'current' ? '' : name };
    renderQr();
    renderWifi();
    MK.send('network.wifiQr', { name: name || 'current' });
  }

  function hideQr() {
    state.qr = null;
    renderQr();
    renderWifi();
  }

  function securityLabel(q) {
    if (q.type === 'nopass') return 'Open network';
    if (q.type === 'WEP') return 'WEP';
    return q.security || 'WPA';
  }

  function renderShare() {
    if (!root) return;
    const el = root.querySelector('#netShareCurrent');
    const w = state.wifi;
    const current = w.current;
    const profile = current && w.profiles.find((p) => p.name === current);
    const busy = state.qr && state.qr.busy;
    el.innerHTML = !w.loaded
      ? '<div class="net-share-text"><strong>Share your Wi-Fi</strong><span>Reading Wi-Fi networks…</span></div>'
      : current
        ? `<div class="net-share-text"><strong>${esc(current)}</strong><span>${esc(['Connected now', profile && profile.security].filter(Boolean).join(' · '))}</span></div>
           <button class="btn btn-primary" id="netShareBtn" type="button" ${busy ? 'disabled' : ''}>${MK.icon('qr-code')}Show QR code</button>`
        : `<div class="net-share-text"><strong>Not connected to Wi-Fi</strong><span>Pick a saved network below to share it as a QR code.</span></div>`;
    const btn = el.querySelector('#netShareBtn');
    if (btn) btn.addEventListener('click', () => requestQr(current));
  }

  function renderQr() {
    if (!root) return;
    const panel = root.querySelector('#netQrPanel');
    const q = state.qr;
    panel.classList.toggle('hidden', !q);
    if (!q) { panel.innerHTML = ''; return; }
    if (q.busy) {
      panel.innerHTML = `<div class="net-qr-wait"><span class="spinner"></span>Making the QR code${q.name ? ' for ' + esc(q.name) : ''}…</div>`;
      return;
    }
    if (q.error) {
      const admin = q.needsAdmin;
      panel.innerHTML = `
        <div class="net-qr-error ${admin ? 'warn' : ''}">
          ${MK.icon(admin ? 'shield-check' : 'circle-alert')}
          <div><b>${admin ? 'Needs administrator.' : 'Could not share ' + esc(q.ssid || q.name || 'this network') + '.'}</b>
          ${admin ? 'The QR code contains the Wi-Fi password, and Windows only reveals saved passwords to apps running as administrator. The installed MultiKey Dashboard runs that way; this copy does not.' : esc(q.error)}</div>
          <button class="btn btn-ghost small" data-qr-hide type="button">${MK.icon('x')}Close</button>
        </div>`;
      panel.querySelector('[data-qr-hide]').addEventListener('click', hideQr);
      return;
    }
    const open = q.type === 'nopass';
    panel.innerHTML = `
      <div class="net-qr">
        <div class="net-qr-code"><img src="${q.qr}" alt="QR code to join ${esc(q.ssid)}" draggable="false" /></div>
        <div class="net-qr-side">
          <div class="net-qr-title">${MK.icon('wifi')}<div><span>Scan to join</span><strong title="${esc(q.ssid)}">${esc(q.ssid)}</strong></div></div>
          <div class="net-qr-badges">
            <span class="badge ${open ? 'warn' : 'ok'}">${MK.icon(open ? 'lock-open' : 'lock')}${esc(securityLabel(q))}</span>
            ${q.hidden ? `<span class="badge">${MK.icon('eye-off')}Hidden network</span>` : ''}
            ${q.name && q.name !== q.ssid ? `<span class="badge">Profile: ${esc(q.name)}</span>` : ''}
          </div>
          <ol class="net-qr-steps">
            <li>Open the camera app on the phone.</li>
            <li>Point it at the code and tap the Wi-Fi prompt.</li>
          </ol>
          <p class="hint">${open ? 'This network has no password.' : 'The code contains the password: anyone who can see it can join this network.'} It is hidden again when you leave this tab.</p>
          <div class="row">
            <button class="btn btn-ghost" data-qr-hide type="button">${MK.icon('eye-off')}Hide</button>
          </div>
        </div>
      </div>`;
    panel.querySelector('[data-qr-hide]').addEventListener('click', hideQr);
  }

  function renderWifi() {
    if (!root) return;
    const w = state.wifi;
    const elevated = w.elevated || (state.settings && state.settings.elevated);
    root.querySelector('#netWifiAdmin').classList.toggle('hidden', elevated || !w.loaded);
    renderShare();
    const list = root.querySelector('#netWifiList');
    if (!w.loaded) {
      list.innerHTML = '<div class="list-empty net-loading"><span class="spinner"></span>Reading saved Wi-Fi networks…</div>';
      return;
    }
    if (w.error && w.profiles.length === 0) {
      list.innerHTML = `<div class="list-empty">${MK.icon('wifi-off')} ${esc(w.error)}</div>`;
      return;
    }
    if (w.profiles.length === 0) {
      list.innerHTML = '<div class="list-empty">No saved Wi-Fi networks.</div>';
      return;
    }
    list.innerHTML = w.profiles.map((p, index) => {
      const k = state.keys[p.name];
      let field;
      if (k && k.busy) field = '<span class="net-key dim"><span class="spinner"></span></span>';
      else if (k && k.error) field = `<span class="net-key err">${MK.icon('shield-check')}${k.error === 'needs administrator' ? 'Needs administrator' : esc(k.error)}</span>`;
      else if (k && k.open) field = '<span class="net-key dim">Open network, no password</span>';
      else if (k && k.key != null) field = `<span class="net-key shown mono">${esc(k.key)}</span>`;
      else field = '<span class="net-key masked">••••••••••••</span>';
      const shown = k && k.key != null && !k.open;
      const qrOn = state.qr && !state.qr.busy && !state.qr.error && state.qr.name === p.name;
      const isCurrent = w.current === p.name;
      return `
        <div class="list-row net-wifi-row ${isCurrent ? 'current' : ''}" data-index="${index}">
          <div class="list-icon">${MK.icon('wifi')}</div>
          <div class="list-main"><strong>${esc(p.name)}</strong><span>${esc([isCurrent ? 'Connected' : '', p.security, p.interface].filter(Boolean).join(' · ') || 'Saved network')}</span></div>
          ${field}
          <button class="icon-btn ${qrOn ? 'is-on' : ''}" data-act="qr" type="button" title="${qrOn ? 'Hide the QR code' : 'Share as a QR code'}" ${state.qr && state.qr.busy ? 'disabled' : ''}>${MK.icon('qr-code')}</button>
          <button class="icon-btn" data-act="eye" type="button" title="${shown ? 'Hide password' : 'Show password'}">${MK.icon(shown ? 'eye-off' : 'eye')}</button>
          <button class="icon-btn" data-act="copy" type="button" title="Copy password" ${shown ? '' : 'disabled'}>${MK.icon('copy')}</button>
        </div>`;
    }).join('');
    list.querySelectorAll('.net-wifi-row').forEach((row) => {
      const p = w.profiles[Number(row.dataset.index)];
      row.querySelector('[data-act="eye"]').addEventListener('click', () => {
        const k = state.keys[p.name];
        if (k && (k.key != null || k.error)) { delete state.keys[p.name]; renderWifi(); return; }
        state.keys[p.name] = { busy: true };
        renderWifi();
        MK.send('network.wifiKey', { name: p.name });
      });
      row.querySelector('[data-act="qr"]').addEventListener('click', () => {
        if (state.qr && state.qr.name === p.name && !state.qr.busy) { hideQr(); return; }
        requestQr(p.name);
        root.querySelector('#netQrPanel').scrollIntoView({ behavior: 'smooth', block: 'nearest' });
      });
      row.querySelector('[data-act="copy"]').addEventListener('click', () => {
        const k = state.keys[p.name];
        if (k && k.key) copyText(k.key);
      });
    });
  }

  function copyText(text) {
    const done = () => MK.toast('Password copied to the clipboard.', 'success');
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(done, () => fallbackCopy(text, done));
    } else {
      fallbackCopy(text, done);
    }
  }

  function fallbackCopy(text, done) {
    const area = document.createElement('textarea');
    area.value = text;
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.appendChild(area);
    area.select();
    try { document.execCommand('copy'); done(); } catch { MK.toast('Could not copy.', 'error'); }
    area.remove();
  }

  /* ---------- view ---------- */

  MK.registerView({
    id: 'network',
    title: 'Network',
    subtitle: 'Connection, speed test, ping monitor, devices on your network and Wi-Fi sharing',
    icon: 'wifi',
    order: 70,
    mount(el) {
      root = el;
      el.innerHTML = `
        <div class="net-tabbar">
          <div class="tabs-inline net-tabs">${TABS.map((t) => `<button type="button" data-tab="${t.id}" class="${t.id === state.tab ? 'active' : ''}">${MK.icon(t.icon)}${t.label}</button>`).join('')}</div>
        </div>

        <div data-pane="overview">
          <section class="section"><div id="netOverview" class="grid-4 net-overview"></div></section>
          <section class="section card">
            <div class="card-head">
              <div class="card-title"><span class="card-icon"><i data-icon="activity"></i></span>
                <div><h3>Live throughput</h3><p>Traffic on the active connection, last 60 seconds.</p></div></div>
              <div class="net-live-vals">
                <div class="net-live-val down">${MK.icon('arrow-down')}<div><span>Download</span><b id="netLiveDown">–</b></div></div>
                <div class="net-live-val up">${MK.icon('arrow-up')}<div><span>Upload</span><b id="netLiveUp">–</b></div></div>
              </div>
            </div>
            <div class="card-body net-live-body">
              <svg id="netLiveChart" class="net-live-chart" viewBox="0 0 600 120" preserveAspectRatio="none"></svg>
              <div class="net-live-scale dim" id="netLiveScale"></div>
            </div>
          </section>
        </div>

        <div data-pane="speed" class="hidden">
          <section class="section card">
            <div class="card-body net-speed">
              <div class="net-gauge">
                ${gaugeSvg()}
                <div class="net-gauge-center">
                  <div class="net-gauge-phase" id="netGaugePhase">Ready</div>
                  <div class="net-gauge-value" id="netGaugeValue">–</div>
                  <div class="net-gauge-unit" id="netGaugeUnit">Mbps</div>
                </div>
              </div>
              <div class="net-speed-side">
                <div class="net-speed-stats">
                  <div class="net-speed-stat"><span>${MK.icon('arrow-down')}Download</span><b id="netResDown"></b></div>
                  <div class="net-speed-stat"><span>${MK.icon('arrow-up')}Upload</span><b id="netResUp"></b></div>
                  <div class="net-speed-stat"><span>${MK.icon('activity')}Ping</span><b id="netResPing"></b></div>
                  <div class="net-speed-stat"><span>${MK.icon('arrow-left-right')}Jitter</span><b id="netResJitter"></b></div>
                </div>
                <div class="meter net-speed-meter hidden" id="netSpeedMeterWrap"><span id="netSpeedMeter"></span></div>
                <div class="row net-speed-actions">
                  <button class="btn btn-primary" id="netSpeedStart" type="button">${MK.icon('gauge')}Start speed test</button>
                  <button class="btn btn-ghost hidden" id="netSpeedCancel" type="button">${MK.icon('x')}Cancel</button>
                  <div id="netSpeedStatus" class="status-line"></div>
                </div>
                <p class="hint">Uses Cloudflare's speed test servers for about 25 seconds: latency, then download and upload with parallel connections.</p>
              </div>
            </div>
          </section>
          <section class="section">
            <div class="section-head">
              <div><h3>History</h3><p class="section-sub">Your last 10 results</p></div>
              <button class="btn btn-ghost small hidden" id="netHistoryClear" type="button">${MK.icon('trash')}Clear</button>
            </div>
            <div id="netHistory" class="list"></div>
          </section>
        </div>

        <div data-pane="ping" class="hidden">
          <section class="section card">
            <div class="card-head">
              <div class="card-title"><span class="card-icon"><i data-icon="activity"></i></span>
                <div><h3>Ping monitor</h3><p>Watch latency and packet loss to your router, DNS or game servers.</p></div></div>
              <label class="switch" title="Ping monitor on/off"><input id="netPingToggle" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="card-body stack">
              <div id="netPingStatus" class="status-line"></div>
              <div id="netPingList" class="list"></div>
              <form class="net-add-host" id="netAddHost">
                <input class="text-input" id="netHostInput" placeholder="Host or IP, e.g. 1.0.0.1 or a game server" maxlength="253" spellcheck="false" />
                <input class="text-input" id="netHostLabel" placeholder="Label (optional)" maxlength="40" spellcheck="false" />
                <button class="btn btn-ghost" type="submit">${MK.icon('plus')}Add host</button>
              </form>
            </div>
          </section>
          <section class="section card">
            <div class="card-head">
              <div class="card-title"><span class="card-icon"><i data-icon="bell"></i></span>
                <div><h3>Alerts</h3><p>Tray notification on high ping or lost packets, at most once per cooldown.</p></div></div>
              <label class="switch"><input id="netPingAlerts" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div class="card-body net-ping-settings">
              <label class="field"><span>High ping above (ms)</span><input class="text-input" id="netPingThreshold" type="number" min="10" max="5000" step="10" /></label>
              <label class="field"><span>Alert after this many in a row</span><input class="text-input" id="netPingLoss" type="number" min="1" max="60" /></label>
              <label class="field"><span>Cooldown (minutes)</span><input class="text-input" id="netPingCooldown" type="number" min="1" max="240" /></label>
              <label class="net-check"><label class="switch"><input id="netPingHidden" type="checkbox" /><span class="slider"></span></label>
                <span><b>Keep pinging while hidden</b><small>Runs in the tray so alerts still work.</small></span></label>
            </div>
          </section>
        </div>

        <div data-pane="lan" class="hidden">
          <section class="section">
            <div class="section-head">
              <div><h3>Devices on my network</h3><p class="section-sub" id="netScanSub"></p></div>
              <div class="row">
                <button class="btn btn-ghost small hidden" id="netScanCancel" type="button">${MK.icon('x')}Stop</button>
                <button class="btn btn-primary small" id="netScanBtn" type="button"></button>
              </div>
            </div>
            <div class="meter net-scan-meter hidden" id="netScanProgress"><span></span></div>
            <span id="netScanText" class="hidden"></span>
            <div id="netLanList" class="list"></div>
          </section>
        </div>

        <div data-pane="wifi" class="hidden">
          <section class="section">
            <div class="notice warn hidden" id="netWifiAdmin">${MK.icon('shield-check')}<div><b>Needs administrator.</b> Windows only reveals saved Wi-Fi passwords to apps running as administrator. The installed MultiKey Dashboard runs that way; this copy does not.</div></div>
            <div class="card net-share-card">
              <div class="card-head">
                <div class="card-title"><span class="card-icon"><i data-icon="qr-code"></i></span>
                  <div><h3>Share Wi-Fi with a QR code</h3><p>Phones join by scanning it with the camera, no typing needed.</p></div></div>
                <div class="net-share-current" id="netShareCurrent"></div>
              </div>
              <div class="card-body hidden" id="netQrPanel"></div>
            </div>
          </section>
          <section class="section">
            <div class="section-head">
              <div><h3>Saved Wi-Fi networks</h3><p class="section-sub">Passwords and QR codes are shown only when you ask, and hidden again when you leave this tab.</p></div>
              <button class="btn btn-ghost small" id="netWifiRefresh" type="button">${MK.icon('refresh-cw')}Refresh</button>
            </div>
            <div id="netWifiList" class="list"></div>
          </section>
        </div>`;

      el.querySelectorAll('.net-tabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
      el.querySelector('#netSpeedStart').addEventListener('click', () => {
        state.speed = { running: true, phase: 'start', mbps: 0, progress: 0, ping: null, jitter: null, down: null, up: null, server: '', error: '' };
        renderSpeed();
        MK.send('network.speedtest');
      });
      el.querySelector('#netSpeedCancel').addEventListener('click', () => MK.send('network.speedtestCancel'));
      el.querySelector('#netHistoryClear').addEventListener('click', () => {
        if (confirm('Clear the speed test history?')) MK.send('network.clearHistory');
      });
      ['#netPingToggle', '#netPingHidden', '#netPingAlerts', '#netPingThreshold', '#netPingLoss', '#netPingCooldown']
        .forEach((sel) => el.querySelector(sel).addEventListener('change', savePingSettings));
      el.querySelector('#netAddHost').addEventListener('submit', (e) => {
        e.preventDefault();
        const host = el.querySelector('#netHostInput').value.trim();
        if (!host) return;
        MK.send('network.addHost', { host, label: el.querySelector('#netHostLabel').value.trim() });
        el.querySelector('#netHostInput').value = '';
        el.querySelector('#netHostLabel').value = '';
      });
      el.querySelector('#netScanBtn').addEventListener('click', () => {
        state.scan = Object.assign(state.scan, { running: true, phase: 'ping', done: 0, total: 0, error: '' });
        renderScan();
        MK.send('network.scan');
      });
      el.querySelector('#netScanCancel').addEventListener('click', () => MK.send('network.scanCancel'));
      el.querySelector('#netWifiRefresh').addEventListener('click', () => { hideKeys(); state.wifi.loaded = false; renderWifi(); MK.send('network.wifiList'); });

      renderOverview();
      renderLive();
      renderSpeed();
      renderScan();
    },
    onShow() {
      visible = true;
      MK.send('network.watch', { on: true });
      renderPane(state.tab);
    },
    onHide() {
      visible = false;
      hideKeys();
      MK.send('network.watch', { on: false });
    }
  });

  /* ---------- host messages ---------- */

  MK.on('network.info', (p) => { state.info = p; if (state.tab === 'overview') renderOverview(); });
  MK.on('network.publicIp', (p) => { state.publicIp = p; state.publicIpBusy = false; renderOverview(); });
  MK.on('network.live', (p) => {
    state.live.push(p);
    if (state.live.length > 60) state.live.shift();
    if (visible && state.tab === 'overview') renderLive();
  });
  MK.on('network.settings', (p) => {
    state.settings = p;
    if (!p.speedRunning && state.speed.running && state.speed.phase !== 'done') state.speed.running = false;
    renderPingSettings();
    renderPings();
    renderHistory();
  });
  MK.on('network.speed', (p) => {
    const s = state.speed;
    if (p.phase === 'start') Object.assign(s, { running: true, phase: 'start', mbps: 0, progress: 0, ping: null, jitter: null, down: null, up: null, server: '', error: '' });
    else if (p.phase === 'ping') Object.assign(s, { running: true, phase: 'ping', progress: p.progress || 0 }, p.ping != null ? { ping: p.ping, jitter: p.jitter, server: p.server || s.server } : {});
    else if (p.phase === 'download' || p.phase === 'upload') {
      Object.assign(s, { running: true, phase: p.phase, mbps: p.mbps, progress: p.progress });
      if (p.final != null) s[p.phase === 'download' ? 'down' : 'up'] = p.final;
    } else if (p.phase === 'done') {
      const r = p.result;
      Object.assign(s, { running: false, phase: 'done', down: r.down, up: r.up, ping: r.ping, jitter: r.jitter, server: r.server, progress: 1 });
    } else if (p.phase === 'cancelled') Object.assign(s, { running: false, phase: 'cancelled' });
    else if (p.phase === 'error') Object.assign(s, { running: false, phase: 'error', error: p.message });
    if (root) renderSpeed();
  });
  MK.on('network.pings', (p) => { state.pings = p; if (visible && state.tab === 'ping') renderPings(); });
  MK.on('network.scan', (p) => {
    const s = state.scan;
    if (p.phase === 'done') Object.assign(s, { running: false, hosts: p.hosts, subnet: p.subnet, time: p.time, error: '' });
    else if (p.phase === 'cancelled') Object.assign(s, { running: false, error: s.hosts ? '' : 'Scan stopped.' });
    else if (p.phase === 'error') Object.assign(s, { running: false, error: p.message });
    else Object.assign(s, { running: true, phase: p.phase, done: p.done, total: p.total });
    if (root) renderScan();
  });
  MK.on('network.wifi', (p) => {
    state.wifi = { loaded: true, profiles: p.profiles || [], error: p.error, elevated: p.elevated, current: p.current || null };
    renderWifi();
  });
  MK.on('network.wifiQr', (p) => {
    // Ignore answers that arrive after the user hid the code or left the tab.
    if (!visible || state.tab !== 'wifi' || !state.qr || !state.qr.busy || state.qr.requested !== (p.requested || 'current')) return;
    state.qr = p.error
      ? { error: p.error, needsAdmin: Boolean(p.needsAdmin), name: p.name || '', ssid: p.ssid || '' }
      : { name: p.name, ssid: p.ssid, qr: p.qr, type: p.type, hidden: Boolean(p.hidden), security: p.security };
    renderQr();
    renderWifi();
  });
  // Macro key "network.wifiqr": the host opened the dashboard on this view.
  MK.on('network.showWifiQr', (p) => {
    const go = () => {
      if (!root) return;
      setTab('wifi');
      if (!visible) return;
      requestQr(p.name || 'current');
    };
    // The navigate message may arrive just after this one.
    setTimeout(go, 150);
  });
  MK.on('network.wifiKey', (p) => {
    // Ignore answers that arrive after the user left the tab (keys were cleared).
    if (!visible || state.tab !== 'wifi' || !state.keys[p.name]) return;
    state.keys[p.name] = p.error ? { error: p.error } : { key: p.key || '', open: Boolean(p.open) };
    renderWifi();
  });

  MK.registerActions([
    { type: 'network.speedtest', target: 'run', label: 'Run speed test', icon: 'gauge', group: 'Network', description: 'Runs a speed test and shows the result as a notification' },
    { type: 'network.ping', target: 'toggle', label: 'Ping monitor on/off', icon: 'activity', group: 'Network' },
    { type: 'network.ping', target: 'on', label: 'Ping monitor on', icon: 'activity', group: 'Network' },
    { type: 'network.ping', target: 'off', label: 'Ping monitor off', icon: 'activity', group: 'Network' },
    { type: 'network.wifiqr', target: 'current', label: 'Show Wi-Fi QR code', icon: 'qr-code', group: 'Network', description: 'Opens the dashboard with a QR code that joins phones to the connected Wi-Fi' },
    { type: 'network.wifiqr', target: '*', label: 'Wi-Fi QR code', icon: 'qr-code', group: 'Network', matchAnyTarget: true, hidden: true }
  ]);
})();
