/* Screen time view: app and website usage, hourly timeline, unlocks, daily limits and the
   "Usage & power" electricity estimate. Tracking runs in the host (Modules/ScreenTime); this page only shows it. */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  const st = {
    visible: false,
    range: 'day',
    date: todayKey(),
    data: null,
    settings: null,
    power: null,
    showPowerSettings: false
  };
  let root = null;

  /* ---------- helpers ---------- */

  function todayKey() {
    const d = new Date();
    return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
  }

  function parseKey(k) { const [y, m, d] = k.split('-').map(Number); return new Date(y, m - 1, d); }
  function keyOf(d) { return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; }

  function dur(sec, short = false) {
    sec = Math.max(0, Math.round(sec || 0));
    if (sec < 60) return sec === 0 ? '0 min' : '<1 min';
    const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60);
    if (!h) return `${m} min`;
    return short || !m ? `${h} h${m && short ? ' ' + m + 'm' : ''}` : `${h} h ${m} min`;
  }

  function delta(cur, prev, unit = 'time') {
    if (!prev && !cur) return '<span class="stat-delta">same</span>';
    if (!prev) return '<span class="stat-delta">new</span>';
    const diff = cur - prev;
    const pct = Math.round((diff / prev) * 100);
    if (Math.abs(pct) < 1) return '<span class="stat-delta">same</span>';
    const text = unit === 'time' ? dur(Math.abs(diff)) : Math.abs(diff);
    // Less screen time reads as good news: "down" styling for an increase.
    return `<span class="stat-delta ${diff > 0 ? 'down' : ''}">${diff > 0 ? '+' : '−'}${text} (${diff > 0 ? '+' : ''}${pct}%)</span>`;
  }

  function money(v, cur) {
    const n = Number(v) || 0;
    return `${esc(cur || '')}${n.toFixed(n < 10 ? 2 : 1)}`;
  }

  function rangeLabel(d) {
    if (!d) return '';
    if (d.range === 'week') {
      const f = parseKey(d.from), t = parseKey(d.to);
      return `${f.toLocaleDateString(undefined, { day: 'numeric', month: 'short' })} – ${t.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' })}`;
    }
    if (d.date === todayKey()) return 'Today';
    const y = new Date(); y.setDate(y.getDate() - 1);
    if (d.date === keyOf(y)) return 'Yesterday';
    return parseKey(d.date).toLocaleDateString(undefined, { weekday: 'long', day: 'numeric', month: 'long' });
  }

  function modal({ title, body, ok = 'Save', danger = false, icon = 'info' }) {
    return new Promise((resolve) => {
      const overlay = document.createElement('div');
      overlay.className = 'overlay';
      overlay.innerHTML = `<div class="modal-card st-modal" role="dialog" aria-modal="true">
        <div class="modal-head"><div class="row"><span class="st-modal-icon ${danger ? 'danger' : ''}">${MK.icon(icon)}</span><h3>${esc(title)}</h3></div></div>
        <div class="modal-body">${body}</div>
        <div class="modal-foot"><span></span><div class="modal-foot-right">
          <button class="btn" data-act="cancel" type="button">Cancel</button>
          <button class="btn ${danger ? 'btn-danger-solid' : 'btn-primary'}" data-act="ok" type="button">${esc(ok)}</button></div></div></div>`;
      const done = (v) => { overlay.remove(); document.removeEventListener('keydown', onKey, true); resolve(v); };
      const onKey = (e) => { if (e.key === 'Escape') { e.stopPropagation(); done(null); } };
      overlay.addEventListener('mousedown', (e) => { if (e.target === overlay) done(null); });
      overlay.querySelector('[data-act="cancel"]').addEventListener('click', () => done(null));
      overlay.querySelector('[data-act="ok"]').addEventListener('click', () => done(overlay));
      document.addEventListener('keydown', onKey, true);
      document.body.appendChild(overlay);
      MK.hydrate(overlay);
    });
  }

  /* ---------- view ---------- */

  MK.registerView({
    id: 'screentime',
    title: 'Screen time',
    subtitle: 'How long you use each app and website, kept only on this PC',
    icon: 'timer',
    order: 57,
    mount(el) {
      root = el;
      el.innerHTML = `
        <div class="st-toolbar">
          <div class="tabs-inline st-range">
            <button type="button" data-range="day" class="active">Day</button>
            <button type="button" data-range="week">Week</button>
          </div>
          <div class="st-datenav">
            <button class="icon-btn" type="button" data-nav="-1" title="Previous">${MK.icon('chevron-left')}</button>
            <div class="st-date-label" id="stLabel"></div>
            <button class="icon-btn" type="button" data-nav="1" title="Next" id="stNext">${MK.icon('chevron-right')}</button>
            <input type="date" class="text-input st-date" id="stDate" title="Pick a date">
            <button class="btn btn-sm" type="button" id="stToday">Today</button>
          </div>
          <span class="st-grow"></span>
          <span id="stState"></span>
        </div>

        <div class="grid-4 st-tiles" id="stTiles"></div>

        <div class="card st-gap">
          <div class="card-head">
            <div class="card-title"><div class="card-icon">${MK.icon('clock')}</div><div><h3 id="stChartTitle">Timeline</h3><p id="stChartSub"></p></div></div>
            <div class="st-legend"><span><i class="st-sw cur"></i><span id="stLegCur">This day</span></span><span><i class="st-sw prev"></i><span id="stLegPrev">Day before</span></span></div>
          </div>
          <div class="card-body"><div class="st-chart" id="stChart"></div></div>
        </div>

        <div class="grid-2 st-gap st-lists">
          <div class="card">
            <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('app-window')}</div><div><h3>Top apps</h3><p>Set a daily limit to get a reminder</p></div></div></div>
            <div class="st-list" id="stApps"></div>
          </div>
          <div class="card">
            <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('globe')}</div><div><h3>Top websites</h3><p>Chrome, Edge, Brave and Firefox, by domain only</p></div></div></div>
            <div class="st-list" id="stSites"></div>
          </div>
        </div>

        <div class="card st-gap" id="stPowerCard" data-search="electricity energy cost kwh watts power usage">
          <div class="card-head">
            <div class="card-title"><div class="card-icon">${MK.icon('plug-zap')}</div><div><h3>Usage &amp; power</h3><p>Estimated electricity use and cost of this PC</p></div></div>
            <div class="card-actions" id="stPowerActions"></div>
          </div>
          <div class="card-body" id="stPower"></div>
        </div>

        <div class="card st-gap">
          <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('settings')}</div><div><h3>Screen time settings</h3><p>Data stays in the app's folder on this PC and is kept for 90 days</p></div></div></div>
          <div class="card-body stack" id="stSettings"></div>
        </div>`;
      wire();
      render();
    },
    onShow() {
      st.visible = true;
      MK.send('screentime.watch', { on: true });
      requestView();
    },
    onHide() {
      st.visible = false;
      MK.send('screentime.watch', { on: false });
    }
  });

  MK.registerSearch?.([
    { id: 'screentime.today', title: 'Screen time today', subtitle: 'Screen time', keywords: 'usage apps websites hours', icon: 'timer', view: 'screentime' },
    { id: 'screentime.power', title: 'Electricity cost', subtitle: 'Screen time · Usage & power', keywords: 'power watts kwh energy bill cost', icon: 'plug-zap', section: 'Screen time',
      run: () => (MK.openView ? MK.openView('screentime') : Promise.resolve(MK.showView('screentime'))).then(() => root && root.querySelector('#stPowerCard').scrollIntoView({ behavior: 'smooth' })) }
  ]);

  if (MK.onTheme) MK.onTheme(() => { if (root && st.visible) renderChart(); });

  function $(s) { return root.querySelector(s); }

  function requestView() { MK.send('screentime.view', { range: st.range, date: st.date }); }

  function wire() {
    root.querySelectorAll('.st-range button').forEach((b) => b.addEventListener('click', () => {
      st.range = b.dataset.range;
      root.querySelectorAll('.st-range button').forEach((x) => x.classList.toggle('active', x === b));
      requestView();
    }));
    root.querySelectorAll('[data-nav]').forEach((b) => b.addEventListener('click', () => {
      const d = parseKey(st.date);
      d.setDate(d.getDate() + Number(b.dataset.nav) * (st.range === 'week' ? 7 : 1));
      if (keyOf(d) > todayKey()) return;
      st.date = keyOf(d);
      requestView();
    }));
    $('#stDate').max = todayKey();
    $('#stDate').addEventListener('change', (e) => { if (e.target.value) { st.date = e.target.value; requestView(); } });
    $('#stToday').addEventListener('click', () => { st.date = todayKey(); requestView(); });
    $('#stApps').addEventListener('click', (e) => {
      const b = e.target.closest('[data-limit]');
      if (b) editLimit(b.dataset.limit, b.dataset.name, Number(b.dataset.current) || 0);
    });
    $('#stPower').addEventListener('click', onPowerClick);
    $('#stPowerActions').addEventListener('click', onPowerClick);
    $('#stPower').addEventListener('change', onPowerChange);
    $('#stSettings').addEventListener('change', onSettingsChange);
    $('#stSettings').addEventListener('click', onSettingsClick);
  }

  /* ---------- rendering ---------- */

  function render() {
    if (!root) return;
    renderHeader();
    renderTiles();
    renderChart();
    renderLists();
    renderPower();
    renderSettings();
  }

  function renderHeader() {
    const d = st.data;
    $('#stLabel').textContent = d ? rangeLabel(d) : '';
    $('#stDate').value = st.date;
    const next = parseKey(st.date); next.setDate(next.getDate() + (st.range === 'week' ? 7 : 1));
    $('#stNext').disabled = st.range === 'week' ? keyOf(next) > todayKey() && d && d.isCurrent : st.date >= todayKey();
    const s = st.settings;
    const state = d && d.state;
    const badge = !s ? '' : !s.tracking ? '<span class="badge warn"><span class="dot"></span>Tracking paused</span>'
      : state === 'idle' ? '<span class="badge"><span class="dot"></span>Idle, not counting</span>'
        : state === 'locked' ? '<span class="badge"><span class="dot"></span>Locked</span>'
          : '<span class="badge ok"><span class="dot"></span>Tracking</span>';
    $('#stState').innerHTML = badge;
  }

  function renderTiles() {
    const d = st.data;
    const el = $('#stTiles');
    if (!d) { el.innerHTML = [1, 2, 3, 4].map(() => '<div class="stat-tile"><div class="skeleton line" style="width:50%"></div><div class="skeleton line" style="width:70%;height:24px;margin-top:10px"></div></div>').join(''); return; }
    const week = d.range === 'week';
    const prevName = week ? 'last week' : (d.date === todayKey() ? 'yesterday' : 'the day before');
    const top = d.apps[0];
    const usedDays = week ? d.days.filter((x) => x.seconds > 0).length : 1;
    const peak = d.hours.reduce((best, v, h) => (v > d.hours[best] ? h : best), 0);
    el.innerHTML = `
      <div class="stat-tile"><div class="stat-label">${MK.icon('timer')}Screen time</div><div class="stat-value">${dur(d.total)}</div><div class="stat-sub">${delta(d.total, d.prevTotal)} vs ${prevName}</div></div>
      <div class="stat-tile"><div class="stat-label">${MK.icon('lock-open')}Unlocks</div><div class="stat-value">${d.pickups}</div><div class="stat-sub">${delta(d.pickups, d.prevPickups, 'count')} vs ${prevName}</div></div>
      <div class="stat-tile"><div class="stat-label">${MK.icon('trophy')}Most used</div><div class="stat-value st-ellipsis" title="${esc(top ? top.name : '')}">${top ? esc(top.name) : '–'}</div><div class="stat-sub">${top ? dur(top.seconds) + (d.total ? ` · ${Math.round((top.seconds / d.total) * 100)}% of the time` : '') : 'Nothing recorded yet'}</div></div>
      ${week
        ? `<div class="stat-tile"><div class="stat-label">${MK.icon('activity')}Daily average</div><div class="stat-value">${dur(usedDays ? d.total / usedDays : 0)}</div><div class="stat-sub">over ${usedDays} day${usedDays === 1 ? '' : 's'} with use</div></div>`
        : `<div class="stat-tile"><div class="stat-label">${MK.icon('activity')}Busiest hour</div><div class="stat-value">${d.total ? `${String(peak).padStart(2, '0')}:00` : '–'}</div><div class="stat-sub">${d.total ? dur(d.hours[peak]) + ' in that hour' : 'Nothing recorded yet'}</div></div>`}`;
  }

  function renderChart() {
    const d = st.data;
    const el = $('#stChart');
    if (!d) { el.innerHTML = '<div class="skeleton line" style="height:180px"></div>'; return; }
    const week = d.range === 'week';
    $('#stChartTitle').textContent = week ? 'Daily screen time' : 'Hourly timeline';
    $('#stChartSub').textContent = week ? 'Each day of the week' : 'Minutes of use in each hour';
    $('#stLegCur').textContent = week ? 'This week' : 'This day';
    $('#stLegPrev').textContent = week ? 'Hourly pattern' : (d.date === todayKey() ? 'Yesterday' : 'Day before');
    root.querySelector('.st-legend').classList.toggle('hidden', week);

    const W = Math.max(320, el.clientWidth || 800), H = 190, padL = 38, padB = 24, padT = 8;
    const iw = W - padL - 6, ih = H - padB - padT;
    let bars = '', grid = '', labels = '';
    if (!week) {
      const max = 60 * 60;
      [0, 15, 30, 45, 60].forEach((m) => {
        const y = padT + ih - (m * 60 / max) * ih;
        grid += `<line x1="${padL}" x2="${W - 6}" y1="${y}" y2="${y}" class="st-grid"/><text x="${padL - 6}" y="${y + 3}" class="st-axis" text-anchor="end">${m}m</text>`;
      });
      const slot = iw / 24;
      const bw = Math.max(4, slot * 0.36);
      const now = new Date();
      for (let h = 0; h < 24; h++) {
        const x = padL + h * slot + slot / 2;
        const pv = Math.min(max, d.prevHours[h]), cv = Math.min(max, d.hours[h]);
        const ph = (pv / max) * ih, ch = (cv / max) * ih;
        if (pv) bars += `<rect x="${x - bw - 1}" y="${padT + ih - ph}" width="${bw}" height="${ph}" rx="2" class="st-bar-prev"><title>${String(h).padStart(2, '0')}:00 · ${dur(d.prevHours[h])} (${esc($('#stLegPrev').textContent.toLowerCase())})</title></rect>`;
        bars += `<rect x="${x + 1}" y="${padT + ih - Math.max(ch, cv ? 2 : 0)}" width="${bw}" height="${Math.max(ch, cv ? 2 : 0)}" rx="2" class="st-bar ${d.isCurrent && h === now.getHours() ? 'now' : ''}"><title>${String(h).padStart(2, '0')}:00 · ${dur(d.hours[h])}</title></rect>`;
        if (h % 3 === 0) labels += `<text x="${x}" y="${H - 6}" class="st-axis" text-anchor="middle">${String(h).padStart(2, '0')}</text>`;
      }
    } else {
      const maxSec = Math.max(3600, ...d.days.map((x) => x.seconds));
      const maxH = Math.ceil(maxSec / 3600);
      const step = maxH > 8 ? 4 : maxH > 4 ? 2 : 1;
      for (let hh = 0; hh <= maxH; hh += step) {
        const y = padT + ih - (hh / maxH) * ih;
        grid += `<line x1="${padL}" x2="${W - 6}" y1="${y}" y2="${y}" class="st-grid"/><text x="${padL - 6}" y="${y + 3}" class="st-axis" text-anchor="end">${hh}h</text>`;
      }
      const slot = iw / 7, bw = Math.min(56, slot * 0.5);
      d.days.forEach((day, i) => {
        const x = padL + i * slot + slot / 2;
        const h = (day.seconds / (maxH * 3600)) * ih;
        const isToday = day.date === todayKey();
        bars += `<rect x="${x - bw / 2}" y="${padT + ih - Math.max(h, day.seconds ? 2 : 0)}" width="${bw}" height="${Math.max(h, day.seconds ? 2 : 0)}" rx="4" class="st-bar ${isToday ? 'now' : ''}" data-day="${day.date}"><title>${esc(parseKey(day.date).toLocaleDateString(undefined, { weekday: 'long' }))} · ${dur(day.seconds)}</title></rect>`;
        if (day.seconds) bars += `<text x="${x}" y="${padT + ih - h - 5}" class="st-axis st-val" text-anchor="middle">${dur(day.seconds, true)}</text>`;
        labels += `<text x="${x}" y="${H - 6}" class="st-axis ${isToday ? 'st-axis-strong' : ''}" text-anchor="middle">${esc(parseKey(day.date).toLocaleDateString(undefined, { weekday: 'short' }))}</text>`;
      });
    }
    el.innerHTML = `<svg viewBox="0 0 ${W} ${H}" width="100%" height="${H}" class="st-svg">${grid}${bars}${labels}</svg>`;
    el.querySelectorAll('[data-day]').forEach((r) => r.addEventListener('click', () => {
      st.range = 'day'; st.date = r.dataset.day;
      root.querySelectorAll('.st-range button').forEach((x) => x.classList.toggle('active', x.dataset.range === 'day'));
      requestView();
    }));
  }

  function renderLists() {
    const d = st.data;
    const apps = $('#stApps'), sites = $('#stSites');
    if (!d) { apps.innerHTML = sites.innerHTML = '<div class="list-empty"><span class="spinner"></span></div>'; return; }
    const maxA = Math.max(1, ...d.apps.map((a) => a.seconds));
    apps.innerHTML = d.apps.length ? d.apps.slice(0, 12).map((a) => {
      const over = a.limit && d.range === 'day' && a.seconds >= a.limit * 60;
      return `<div class="st-row">
        <span class="st-icon">${a.icon ? MK.img(a.icon, 'app-window') : MK.icon('app-window')}</span>
        <div class="st-main">
          <div class="row-between"><strong title="${esc(a.exe)}.exe">${esc(a.name)}</strong><span class="st-time">${dur(a.seconds)}</span></div>
          <div class="st-bar-track"><span style="width:${(a.seconds / maxA) * 100}%"></span>${a.limit && d.range === 'day' ? `<i class="st-limit-mark" style="left:${Math.min(100, (a.limit * 60 / maxA) * 100)}%" title="Limit ${a.limit} min"></i>` : ''}</div>
          <div class="st-sub">${a.prev ? `${a.seconds >= a.prev ? '+' : '−'}${dur(Math.abs(a.seconds - a.prev))} vs before` : 'not used before'}${a.limit ? ` · <span class="${over ? 'st-over' : ''}">limit ${dur(a.limit * 60)}${over ? ' reached' : ''}</span>` : ''}</div>
        </div>
        <button class="icon-btn ghost st-limit-btn" type="button" title="Daily limit" data-limit="${esc(a.exe)}" data-name="${esc(a.name)}" data-current="${a.limit || 0}">${MK.icon('bell')}</button>
      </div>`;
    }).join('') : `<div class="empty-state small st-empty"><div class="empty-art">${MK.icon('app-window')}</div><h4>No app use recorded</h4><p>${d.tracking ? 'Use your PC for a while; apps are counted every second you are active.' : 'Tracking is paused in the settings below.'}</p></div>`;

    if (!d.websites) {
      sites.innerHTML = `<div class="empty-state small st-empty"><div class="empty-art">${MK.icon('eye-off')}</div><h4>Website tracking is off</h4><p>Turn it on in the settings below to see time per site.</p></div>`;
      return;
    }
    const maxS = Math.max(1, ...d.sites.map((s) => s.seconds));
    sites.innerHTML = d.sites.length ? d.sites.slice(0, 12).map((s) => `
      <div class="st-row">
        <span class="st-icon">${s.icon ? MK.img(s.icon, 'globe') : MK.icon('globe')}</span>
        <div class="st-main">
          <div class="row-between"><strong>${esc(s.site)}</strong><span class="st-time">${dur(s.seconds)}</span></div>
          <div class="st-bar-track"><span style="width:${(s.seconds / maxS) * 100}%"></span></div>
          <div class="st-sub">${s.fromTitle ? 'from the window title · ' : ''}${s.prev ? `${s.seconds >= s.prev ? '+' : '−'}${dur(Math.abs(s.seconds - s.prev))} vs before` : 'not visited before'}</div>
        </div>
      </div>`).join('') : `<div class="empty-state small st-empty"><div class="empty-art">${MK.icon('globe')}</div><h4>No websites yet</h4><p>Time in Chrome, Edge, Brave or Firefox is split by site here.</p></div>`;
  }

  /* ---------- usage & power ---------- */

  function renderPower() {
    const el = $('#stPower');
    const actions = $('#stPowerActions');
    const p = st.power;
    const s = st.settings && st.settings.power;
    if (!p || !s) { el.innerHTML = '<div class="skeleton line" style="height:80px"></div>'; actions.innerHTML = ''; return; }
    actions.innerHTML = `<label class="switch" title="Estimate power use in the background (every 5 s)"><input type="checkbox" data-power="enabled" ${p.enabled ? 'checked' : ''}><span class="slider"></span></label>`;
    if (!p.enabled) {
      el.innerHTML = `<div class="st-power-off">
        <p>Estimate how much electricity this PC uses and what it costs. When it is on, the app samples CPU and graphics load every 5 seconds in the background. It reads the CPU package and GPU power sensors when available, otherwise it uses a model of your hardware.</p>
        <button class="btn btn-primary" type="button" data-act="enable">${MK.icon('plug-zap')}Turn on estimate</button></div>`;
      return;
    }
    const n = p.now;
    const src = (x) => (x === 'sensor' ? '<span class="badge ok">sensor</span>' : x === 'model' ? '<span class="badge outline">model</span>' : '');
    const sensorNote = n && n.cpuSource === 'sensor' ? 'CPU power is read from its sensor.'
      : p.elevated ? 'CPU sensor not available (the PawnIO driver may be missing), so CPU power is modelled from load.'
        : 'CPU power is modelled from load. Running the app as administrator with PawnIO lets it read the real CPU sensor.';
    const maxDay = Math.max(0.001, ...p.days.map((x) => x.kwh));
    el.innerHTML = `
      <div class="st-power-grid">
        <div class="st-now">
          <div class="stat-label">${MK.icon('zap')}Now <span class="badge warn" title="An estimate, not a measurement">estimate</span></div>
          <div class="st-now-value">${n ? `~${n.watts}<small> W</small>` : '<span class="spinner"></span>'}</div>
          ${n ? `<div class="st-parts">
            <span class="chip">CPU ${n.cpu} W ${src(n.cpuSource)}</span>
            ${n.gpuSource !== 'none' ? `<span class="chip">GPU ${n.gpu} W ${src(n.gpuSource)}</span>` : ''}
            <span class="chip">Base ${n.baseW} W</span>
            <span class="chip">Monitor ${n.monitor} W</span>
          </div><div class="st-sub">CPU load ${n.cpuLoad}%${n.gpuLoad != null ? ` · GPU load ${n.gpuLoad}%` : ''}</div>` : '<div class="st-sub">First reading in a few seconds…</div>'}
        </div>
        ${[['Today', p.today], ['This week', p.week], ['This month', p.month]].map(([label, v]) => `
          <div class="stat-tile st-energy"><div class="stat-label">${MK.icon('plug')}${label}</div>
            <div class="stat-value">${money(v.cost, p.currency)}</div>
            <div class="stat-sub">${v.kwh.toFixed(v.kwh < 1 ? 3 : 2)} kWh at ${money(p.price, p.currency)}/kWh</div></div>`).join('')}
      </div>
      <div class="st-kwh">
        <div class="field-label">Last 14 days (kWh)</div>
        <div class="st-kwh-bars">${p.days.map((x) => `<div class="st-kwh-col" title="${esc(parseKey(x.date).toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short' }))}: ${x.kwh.toFixed(3)} kWh · ${money(x.kwh * p.price, p.currency)}"><span style="height:${(x.kwh / maxDay) * 100}%" class="${x.date === todayKey() ? 'now' : ''}"></span><small>${parseKey(x.date).getDate()}</small></div>`).join('')}</div>
      </div>
      <p class="hint st-note">${MK.icon('info')} Estimate only: ${esc(sensorNote)} Base and monitor watts are typical values you can change. Only time the app is running is counted; a plug-in power meter gives exact numbers.</p>
      <div class="st-power-form">
        <label class="field"><span>Price per kWh</span><input class="text-input" type="number" min="0" step="0.01" data-power="pricePerKwh" value="${s.pricePerKwh}"></label>
        <label class="field"><span>Currency</span><input class="text-input" maxlength="4" data-power="currency" value="${esc(s.currency)}"></label>
        <button class="btn btn-quiet btn-sm st-more" type="button" data-act="more">${MK.icon(st.showPowerSettings ? 'chevron-up' : 'chevron-down')}Hardware values</button>
      </div>
      <div class="st-power-form ${st.showPowerSettings ? '' : 'hidden'}">
        <label class="field"><span>Base watts</span><input class="text-input" type="number" min="0" step="1" data-power="baseWatts" value="${s.baseWatts >= 0 ? s.baseWatts : ''}" placeholder="${s.autoBase} (auto)"></label>
        <label class="field"><span>Monitor watts</span><input class="text-input" type="number" min="0" step="1" data-power="monitorWatts" value="${s.monitorWatts >= 0 ? s.monitorWatts : ''}" placeholder="${s.autoMonitor} (auto)"></label>
        <label class="field"><span>CPU power at full load</span><input class="text-input" type="number" min="0" step="1" data-power="cpuTdpWatts" value="${s.cpuTdpWatts || ''}" placeholder="${s.autoTdp} W (from ${esc(s.cpuName)})"></label>
        <label class="field"><span>Graphics card at full load</span><input class="text-input" type="number" min="0" step="1" data-power="gpuWatts" value="${s.gpuWatts || ''}" placeholder="0 = sensor only"></label>
      </div>`;
  }

  function onPowerClick(e) {
    const b = e.target.closest('[data-act]');
    if (!b) return;
    if (b.dataset.act === 'enable') MK.send('screentime.power', { enabled: true });
    if (b.dataset.act === 'more') { st.showPowerSettings = !st.showPowerSettings; renderPower(); }
  }

  function onPowerChange(e) {
    const input = e.target.closest('[data-power]');
    if (!input) return;
    const key = input.dataset.power;
    if (key === 'enabled') { MK.send('screentime.power', { enabled: input.checked }); return; }
    if (key === 'currency') { MK.send('screentime.power', { currency: input.value }); return; }
    const v = input.value.trim() === '' ? (['baseWatts', 'monitorWatts'].includes(key) ? -1 : 0) : Number(input.value);
    if (!isFinite(v)) return;
    MK.send('screentime.power', { [key]: v });
  }

  /* ---------- settings and limits ---------- */

  function renderSettings() {
    const el = $('#stSettings');
    const s = st.settings;
    if (!s) return;
    el.innerHTML = `
      <div class="setting-row"><div><strong>Track screen time</strong><span>Counts the app in front every second while you are active. Idle time (2 minutes without input) and the lock screen are not counted; a playing fullscreen video is.</span></div>
        <label class="switch"><input type="checkbox" data-set="tracking" ${s.tracking ? 'checked' : ''}><span class="slider"></span></label></div>
      <div class="setting-row"><div><strong>Track websites</strong><span>Reads only the domain from the browser's address bar (never the full address), and only while the browser is in front.</span></div>
        <label class="switch"><input type="checkbox" data-set="websites" ${s.websites ? 'checked' : ''}><span class="slider"></span></label></div>
      <div class="setting-row"><div><strong>Daily limits</strong><span>${s.limits.length ? s.limits.map((l) => `${esc(l.name)}: ${dur(l.minutes * 60)}`).join(' · ') : 'None. Use the bell on an app above to add one. You get a notification at the limit; nothing is blocked.'}</span></div>
        ${s.limits.length ? '<button class="btn btn-sm" type="button" data-act="clearLimits">Remove all</button>' : ''}</div>
      <div class="setting-row"><div><strong>Clear history</strong><span>Deletes all recorded screen time, websites and energy estimates.</span></div>
        <button class="btn btn-sm btn-danger" type="button" data-act="clear">${MK.icon('trash')}Clear history</button></div>`;
  }

  async function onSettingsChange(e) {
    const input = e.target.closest('[data-set]');
    if (!input) return;
    if (input.dataset.set === 'websites' && !input.checked) {
      const res = await modal({
        title: 'Turn off website tracking?',
        body: '<p class="muted">New website time will not be recorded. App time is still counted.</p><label class="row st-check"><input type="checkbox" id="stClearSites"> Also delete the websites already recorded</label>',
        ok: 'Turn off', icon: 'eye-off'
      });
      if (!res) { input.checked = true; return; }
      MK.send('screentime.settings', { websites: false, clearSites: res.querySelector('#stClearSites').checked });
      return;
    }
    MK.send('screentime.settings', { [input.dataset.set]: input.checked });
  }

  async function onSettingsClick(e) {
    const b = e.target.closest('[data-act]');
    if (!b) return;
    if (b.dataset.act === 'clear') {
      const ok = await modal({ title: 'Clear all screen time history?', body: '<p class="muted">Every recorded day, website and energy estimate is deleted. This cannot be undone.</p>', ok: 'Clear history', danger: true, icon: 'trash' });
      if (ok) MK.send('screentime.clearHistory', {});
    }
    if (b.dataset.act === 'clearLimits') (st.settings.limits || []).forEach((l) => MK.send('screentime.setLimit', { exe: l.exe, minutes: 0 }));
  }

  async function editLimit(exe, name, current) {
    const opts = [0, 15, 30, 45, 60, 90, 120, 180, 240, 360];
    const res = await modal({
      title: `Daily limit for ${name}`,
      body: `<label class="field"><span>Notify me after</span><select class="select" id="stLimitSel">${opts.map((m) => `<option value="${m}" ${m === current ? 'selected' : ''}>${m ? dur(m * 60) + ' a day' : 'No limit'}</option>`).join('')}</select></label>
        <p class="hint">A notification appears when today's time reaches the limit. The app is not blocked.</p>`,
      ok: 'Save', icon: 'bell'
    });
    if (res) MK.send('screentime.setLimit', { exe, minutes: Number(res.querySelector('#stLimitSel').value) });
  }

  /* ---------- host messages ---------- */

  MK.on('screentime.data', (d) => {
    st.data = d;
    if (d.range === st.range) st.date = st.range === 'day' ? d.date : st.date;
    if (!root) return;
    renderHeader(); renderTiles(); renderChart(); renderLists();
  });
  MK.on('screentime.settings', (s) => { st.settings = s; if (root) { renderHeader(); renderSettings(); renderPower(); } });
  MK.on('screentime.power', (p) => {
    st.power = p;
    // Don't redraw under the user's cursor while they type a price or wattage.
    const focused = root && root.querySelector('#stPower').contains(document.activeElement) && document.activeElement.matches('input');
    if (root && !focused) renderPower();
  });

  MK.send('screentime.get', {});
})();
