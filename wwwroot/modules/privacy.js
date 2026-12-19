/* Ad block & Privacy view: Windows privacy switches with undo, filtering DNS (AdGuard DNS,
   Cloudflare for Families) and blocking apps from the internet. The DNS ad blocker itself is
   in the Pi-hole view. Host module: Modules/Privacy/PrivacyModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  const PH = window.MK_PHOSPHOR || {};
  if (PH.prohibit && !(window.mkHasIcon && window.mkHasIcon('shield-ban'))) MK.addIcons({ 'shield-ban': { regular: PH.prohibit[0], fill: PH.prohibit[1] } });

  let root = null;
  let switches = null;
  let adapters = null;
  let firewall = null;
  let running = null;
  let usage = null;
  let picked = null;
  let pihole = null;
  let preview = false;
  let appFilter = '';
  const $ = (s) => (root ? root.querySelector(s) : null);
  const forced = () => (switches && switches.dryRunForced) || (adapters && adapters.dryRunForced);
  const dry = () => preview || forced();
  const elevated = () => Boolean((switches && switches.elevated) || (adapters && adapters.elevated) || MK.state.elevated);
  const send = (type, p = {}) => MK.send('privacy.' + type, p);

  function cardHead(icon, title, sub, right = '') {
    return `<div class="card-head prv-card-head"><div class="card-title"><span class="card-icon"><i data-icon="${icon}"></i></span>
      <div><h3>${title}</h3>${sub ? `<p>${sub}</p>` : ''}</div></div>${right ? `<div class="card-actions">${right}</div>` : ''}</div>`;
  }

  function markup() {
    return `
      <div id="prvNotices"></div>
      <section class="prv-link" id="prvLink"></section>
      <div class="prv-toolbar">
        <label class="row prv-preview"><span class="switch"><input type="checkbox" id="prvPreview" /><span class="slider"></span></span>
          <span><b>Preview changes</b> <span class="dim">List what each button would change, without changing it</span></span></label>
      </div>
      <div id="prvPlan"></div>
      <section class="card">
        ${cardHead('lock', 'Windows privacy', 'Each switch shows the live setting. Turning one on saves the previous values, so Undo puts back exactly what was there.',
          `<button class="btn btn-primary" type="button" data-act="recommended">${MK.icon('sparkles')}Recommended</button>
           <button class="btn" type="button" data-act="undoAll" id="prvUndoAll">${MK.icon('rotate-ccw')}Undo all</button>`)}
        <div id="prvSwitches"><div class="prv-loading"><span class="spinner"></span>Reading settings…</div></div>
      </section>
      <div class="grid-2 prv-grid">
        <section class="card">
          ${cardHead('globe', 'Filtering DNS', 'One click, no local server: every app uses a DNS service that blocks bad domains.')}
          <div class="card-body" id="prvDns"><div class="prv-loading"><span class="spinner"></span>Reading adapters…</div></div>
        </section>
        <section class="card">
          ${cardHead('ban', 'Block an app from the internet', 'Adds an outbound Windows Firewall rule "MultiKey Block: name".',
            `<button class="btn" type="button" data-act="pick">${MK.icon('folder')}Choose program…</button>`)}
          <div class="card-body" id="prvFw"></div>
        </section>
      </div>
      <section class="card prv-usage">
        ${cardHead('chart-bar', 'Data use per app', 'From Windows\' network usage records for the current connection, last 30 days.',
          `<button class="btn" type="button" data-act="usage">${MK.icon('refresh-cw')}Show data use</button>`)}
        <div class="card-body" id="prvUsage"><p class="hint">Not loaded yet.</p></div>
      </section>`;
  }

  /* ---------- Render ---------- */
  function renderNotices() {
    const n = [];
    if (forced()) n.push(`<div class="notice">${MK.icon('info')}<span><b>Preview mode is forced for this test build.</b> Changes are only listed, never applied.</span></div>`);
    if (!elevated()) n.push(`<div class="notice warn">${MK.icon('shield-alert')}<span><b>Running as a standard user.</b> DNS, firewall and settings marked "Admin" need administrator. The installed app runs as administrator.</span></div>`);
    $('#prvNotices').innerHTML = n.join('');
    const p = $('#prvPreview');
    if (p) { p.checked = dry(); p.disabled = Boolean(forced()); }
  }

  function renderLink() {
    const e = pihole && pihole.engine;
    let text = 'Block ads and trackers for every app with the local DNS blocker.';
    let badge = '<span class="badge">Off</span>';
    if (pihole && pihole.mode === 'remote') { text = 'Showing your own Pi-hole.'; badge = '<span class="badge accent">Remote</span>'; }
    else if (e && e.running) { text = e.statusText || 'Blocking'; badge = e.blocking ? '<span class="badge ok"><span class="dot"></span>Blocking</span>' : '<span class="badge warn">Paused</span>'; }
    $('#prvLink').innerHTML = `
      <span class="prv-link-icon">${MK.icon('shield-ban')}</span>
      <div class="list-main"><strong>System-wide ad blocker ${badge}</strong><span>${esc(text)}</span></div>
      <button class="btn" type="button" data-act="openPihole">Open Pi-hole${MK.icon('arrow-right')}</button>`;
  }

  function restartLabel(r) {
    return r === 'signout' ? 'Sign out to apply' : r === 'restart' ? 'Restart to apply' : '';
  }

  function renderSwitches() {
    const host = $('#prvSwitches');
    if (!switches) return;
    if (switches.error) { host.innerHTML = `<div class="list-empty">${esc(switches.error)}</div>`; return; }
    $('#prvUndoAll').disabled = !switches.undoCount;
    host.innerHTML = switches.switches.map((s) => {
      const blocked = s.admin && !elevated() && !dry();
      const on = s.state === 'on';
      return `
        <div class="prv-switch ${on ? 'on' : ''}">
          <span class="prv-sw-icon">${MK.icon(s.icon)}</span>
          <div class="prv-sw-main">
            <div class="prv-sw-title"><strong>${esc(s.title)}</strong>
              ${s.admin ? `<span class="badge outline" title="Needs administrator">${MK.icon('lock')}Admin</span>` : ''}
              ${restartLabel(s.restart) ? `<span class="badge outline">${MK.icon('clock')}${restartLabel(s.restart)}</span>` : ''}
              ${s.recommended ? '<span class="badge accent">Recommended</span>' : ''}
            </div>
            <span class="prv-sw-desc">${esc(s.description)}</span>
            <span class="prv-sw-state">${s.state === 'partial' ? '<span class="badge warn">Partly on</span>' : on ? '<span class="badge ok">On</span>' : '<span class="badge">Off</span>'}${s.detail ? ` <span class="dim">${esc(s.detail)}</span>` : ''}</span>
          </div>
          ${s.canUndo ? `<button class="btn small btn-quiet" type="button" data-undo="${esc(s.id)}" title="Put back the values from before">${MK.icon('rotate-ccw')}Undo</button>` : ''}
          <label class="switch" title="${blocked ? 'Needs administrator' : ''}"><input type="checkbox" data-switch="${esc(s.id)}" ${on ? 'checked' : ''} ${blocked ? 'disabled' : ''} /><span class="slider"></span></label>
        </div>`;
    }).join('');
  }

  function renderDns() {
    const host = $('#prvDns');
    if (!adapters) return;
    if (adapters.error) { host.innerHTML = `<div class="list-empty">${esc(adapters.error)}</div>`; return; }
    const active = adapters.quickProvider;
    const proxy = adapters.mode === 'proxy';
    const tiles = adapters.providers.map((p) => `
      <div class="prv-provider ${active === p.id ? 'active' : ''}">
        <div class="prv-prov-top"><strong>${esc(p.name)}</strong>${active === p.id ? '<span class="badge ok">In use</span>' : ''}</div>
        <span class="prv-prov-detail">${esc(p.detail)}</span>
        <span class="mono prv-prov-ips">${esc(p.v4.join(' · '))}</span>
        <button class="btn ${active === p.id ? '' : 'btn-primary'} small" type="button" data-quick="${p.id}" ${active === p.id || proxy || (!elevated() && !dry()) ? 'disabled' : ''}>${dry() ? 'Preview' : active === p.id ? 'Active' : 'Use ' + esc(p.name)}</button>
      </div>`).join('');
    const rows = adapters.adapters.map((a) => `
      <tr>
        <td><strong class="prv-ad-name" title="${esc(a.description)}">${esc(a.name)}</strong><span class="dim prv-ad-type">${esc(a.type)}${a.switchable ? '' : ' · not changed'}</span></td>
        <td class="mono">${esc(a.dns4.join(', ') || '--')}<span class="prv-src">${a.source4}</span></td>
        <td class="mono prv-v6">${esc(a.dns6.join(', ') || '--')}</td>
        <td>${a.saved ? '<span class="badge accent" title="Original settings saved">Saved</span>' : ''}</td>
      </tr>`).join('');
    host.innerHTML = `
      ${proxy ? `<div class="notice">${MK.icon('info')}<span>The local Pi-hole engine is using DNS right now. Turn it off in the Pi-hole tab to use a filtering DNS instead.</span></div>` : ''}
      ${adapters.loopbackOrphan ? `<div class="notice warn">${MK.icon('triangle-alert')}<span><b>An adapter points DNS at this PC, but no DNS server is running.</b> Websites may not load.
        <button class="btn small" type="button" data-act="resetLoopback">Reset to automatic</button></span></div>` : ''}
      <div class="prv-providers">${tiles}</div>
      <div class="table-wrap prv-table-wrap">
        <table class="table prv-table"><thead><tr><th>Adapter</th><th>IPv4 DNS</th><th>IPv6 DNS</th><th></th></tr></thead>
          <tbody>${rows || '<tr><td colspan="4" class="prv-empty-cell">No connected adapters.</td></tr>'}</tbody></table>
      </div>
      <div class="row prv-row-gap">
        <button class="btn" type="button" data-act="restoreDns" ${adapters.savedCount && !proxy || dry() ? '' : 'disabled'}>${MK.icon('rotate-ccw')}Restore original DNS</button>
        <span class="hint">${adapters.savedCount ? `${adapters.savedCount} adapter${adapters.savedCount === 1 ? '' : 's'} with saved settings (${esc(modeLabel(adapters.mode))}).` : 'Nothing changed: your adapters use their own settings.'}</span>
      </div>`;
  }

  const modeLabel = (m) => m === 'proxy' ? 'Pi-hole on this PC' : m === 'pihole-remote' ? 'your Pi-hole' : adapters && adapters.quickName ? adapters.quickName : m;

  function renderFirewall() {
    const host = $('#prvFw');
    if (!firewall) { host.innerHTML = '<div class="prv-loading"><span class="spinner"></span>Reading firewall rules…</div>'; return; }
    const rules = firewall.rules || [];
    const canChange = elevated() || dry();
    const list = rules.length ? `<div class="prv-apps">${rules.map((r) => `
      <div class="prv-app">
        <span class="prv-app-icon">${r.icon ? MK.img(r.icon, 'app-window') : MK.icon('app-window')}</span>
        <div class="list-main"><strong>${esc(r.name)}</strong><span title="${esc(r.program)}">${esc(r.program || r.rule)}${r.exists ? '' : ' (missing)'}</span></div>
        ${r.enabled ? '<span class="badge bad">Blocked</span>' : '<span class="badge">Rule off</span>'}
        <button class="btn small" type="button" data-unblock="${esc(r.rule)}" data-program="${esc(r.program)}" ${canChange ? '' : 'disabled'}>Unblock</button>
      </div>`).join('')}</div>` : '<p class="hint">No apps are blocked.</p>';
    const pick = picked ? `
      <div class="prv-picked">
        <span class="prv-app-icon">${picked.icon ? MK.img(picked.icon, 'app-window') : MK.icon('app-window')}</span>
        <div class="list-main"><strong>${esc(picked.name)}</strong><span title="${esc(picked.path)}">${esc(picked.path)}</span></div>
        <button class="btn btn-danger small" type="button" data-block="${esc(picked.path)}" ${canChange ? '' : 'disabled'}>${MK.icon('ban')}${dry() ? 'Preview block' : 'Block'}</button>
        <button class="icon-btn ghost" type="button" data-act="unpick" title="Cancel">${MK.icon('x')}</button>
      </div>` : '';
    const q = appFilter.toLowerCase();
    const runList = running ? (running.apps || []).filter((a) => !q || a.name.toLowerCase().includes(q) || a.path.toLowerCase().includes(q)).slice(0, 60) : null;
    host.innerHTML = `
      ${firewall.error ? `<div class="status-line bad">${MK.icon('circle-alert')}${esc(firewall.error)}</div>` : ''}
      ${pick}
      <div class="prv-sub">Blocked apps</div>
      ${list}
      <div class="prv-sub row-between"><span>Running apps</span>
        ${running ? `<input class="input prv-filter" id="prvAppFilter" type="search" placeholder="Filter" value="${esc(appFilter)}" />` : `<button class="btn small" type="button" data-act="running">${MK.icon('refresh-cw')}Show running apps</button>`}</div>
      ${runList ? `<div class="prv-apps prv-running">${runList.map((a) => `
        <div class="prv-app">
          <span class="prv-app-icon">${a.icon ? MK.img(a.icon, 'app-window') : MK.icon('app-window')}</span>
          <div class="list-main"><strong>${esc(a.name)}</strong><span title="${esc(a.path)}">${esc(a.path)}</span></div>
          <button class="btn small btn-quiet" type="button" data-block="${esc(a.path)}" ${canChange ? '' : 'disabled'}>${MK.icon('ban')}Block</button>
        </div>`).join('') || '<p class="hint">No match.</p>'}</div>` : ''}`;
    MK.hydrate(host);
  }

  function renderUsage() {
    const host = $('#prvUsage');
    if (!usage) return;
    if (!usage.available) {
      host.innerHTML = `<p class="hint">Windows does not share per-app data use with desktop apps here (${esc(usage.error || 'not available')}). Open Settings > Network & internet > Data usage instead.</p>
        <button class="btn small" type="button" data-open="datausage">${MK.icon('external-link')}Open data usage settings</button>`;
      return;
    }
    const max = Math.max(1, ...usage.apps.map((a) => a.sent + a.received));
    host.innerHTML = usage.apps.length ? `<div class="prv-usage-list">${usage.apps.map((a) => `
      <div class="prv-usage-row"><span class="prv-usage-name" title="${esc(a.id)}">${esc(a.name)}</span>
        <span class="prv-usage-bar"><span style="width:${((a.sent + a.received) / max) * 100}%"></span></span>
        <span class="prv-usage-val">${MK.formatBytes(a.received)} down · ${MK.formatBytes(a.sent)} up</span></div>`).join('')}</div>
      <p class="hint">Network: ${esc(usage.network || '')}</p>` : '<p class="hint">No data use recorded for this connection.</p>';
  }

  function renderPlan(p) {
    const host = $('#prvPlan');
    if (!p) { host.innerHTML = ''; return; }
    host.innerHTML = `
      <section class="card prv-plan ${p.error ? 'bad' : ''}">
        <div class="prv-plan-head"><strong>${MK.icon(p.dryRun ? 'eye' : p.error ? 'circle-alert' : 'circle-check')}${p.dryRun ? 'Preview: ' : ''}${esc(p.action)}</strong>
          <span class="dim">${p.dryRun ? 'Nothing was changed. This is what would run:' : p.error ? 'Finished with an error' : 'Done'}</span>
          <button class="icon-btn ghost" type="button" data-act="closePlan" title="Dismiss">${MK.icon('x')}</button></div>
        ${p.steps && p.steps.length ? `<ol class="prv-plan-steps">${p.steps.map((s) => `<li class="mono">${esc(s)}</li>`).join('')}</ol>` : ''}
        ${p.error ? `<div class="status-line bad">${MK.icon('circle-alert')}${esc(p.error)}</div>` : ''}
      </section>`;
  }

  function renderAll() { renderNotices(); renderLink(); renderSwitches(); renderDns(); renderFirewall(); renderUsage(); }

  /* ---------- Events ---------- */
  function wire() {
    root.addEventListener('click', (ev) => {
      const t = ev.target.closest('button');
      if (!t) return;
      if (t.dataset.undo) { send('undo', { id: t.dataset.undo, dryRun: dry() }); return; }
      if (t.dataset.quick) { send('quickDns', { provider: t.dataset.quick, dryRun: dry() }); return; }
      if (t.dataset.block) { send('blockApp', { path: t.dataset.block, dryRun: dry() }); if (!dry()) picked = null; return; }
      if (t.dataset.unblock) { send('unblockApp', { rule: t.dataset.unblock, program: t.dataset.program, dryRun: dry() }); return; }
      if (t.dataset.open) { send('open', { page: t.dataset.open }); return; }
      switch (t.dataset.act) {
        case 'recommended': send('recommended', { dryRun: dry() }); break;
        case 'undoAll': send('undoAll', { dryRun: dry() }); break;
        case 'restoreDns': send('restoreDns', { dryRun: dry() }); break;
        case 'resetLoopback': send('resetLoopback', { dryRun: dry() }); break;
        case 'pick': send('pickExe'); break;
        case 'unpick': picked = null; renderFirewall(); break;
        case 'running': send('running'); break;
        case 'usage': $('#prvUsage').innerHTML = '<div class="prv-loading"><span class="spinner"></span>Reading…</div>'; send('usage'); break;
        case 'closePlan': renderPlan(null); break;
        case 'openPihole': MK.showView('pihole'); break;
      }
    });
    root.addEventListener('change', (ev) => {
      const t = ev.target;
      if (t.dataset.switch) {
        send('switch', { id: t.dataset.switch, on: t.checked, dryRun: dry() });
        if (dry()) t.checked = !t.checked;   // preview only: keep showing the real state
      } else if (t.id === 'prvPreview') {
        preview = t.checked;
        renderAll();
      }
    });
    root.addEventListener('input', (ev) => {
      if (ev.target.id !== 'prvAppFilter') return;
      appFilter = ev.target.value;
      const pos = ev.target.selectionStart;
      renderFirewall();
      const f = $('#prvAppFilter');
      if (f) { f.focus(); f.setSelectionRange(pos, pos); }
    });
  }

  /* ---------- Host messages ---------- */
  MK.on('privacy.switches', (p) => { switches = p; if (root) { renderNotices(); renderSwitches(); } });
  MK.on('privacy.adapters', (p) => { adapters = p; if (root) { renderNotices(); renderDns(); } });
  MK.on('privacy.firewall', (p) => { firewall = p; if (root) renderFirewall(); });
  MK.on('privacy.running', (p) => { running = p; if (p.error) MK.toast(p.error, 'error'); if (root) renderFirewall(); });
  MK.on('privacy.picked', (p) => { picked = p; if (root) renderFirewall(); });
  MK.on('privacy.usage', (p) => { usage = p; if (root) renderUsage(); });
  MK.on('privacy.plan', (p) => { if (root) renderPlan(p); });
  MK.on('pihole.state', (p) => { pihole = p; if (root) renderLink(); });

  MK.registerView({
    id: 'privacy',
    title: 'Ad block & Privacy',
    subtitle: 'Windows privacy settings, filtering DNS and blocking apps from the internet',
    icon: 'shield-ban',
    order: 66,
    mount(el) {
      root = el;
      el.innerHTML = markup();
      wire();
      renderAll();
    },
    onShow() { send('get'); MK.send('pihole.get', {}); }
  });
})();
