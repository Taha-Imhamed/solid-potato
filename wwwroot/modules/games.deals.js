/* Games extras: Free games (Epic + GamerPower) and Price watch (Steam wishlist + CheapShark).
   Tabs inside the Games view (games.js tab host). Host: Modules/Games/FreeGamesService.cs, PriceWatchService.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const G = window.MKGames;
  if (!G) return;
  const esc = (s) => MK.escapeHtml(String(s ?? ''));

  const STORES = [
    { id: 'steam', label: 'Steam' },
    { id: 'epic', label: 'Epic Games' },
    { id: 'gog', label: 'GOG' },
    { id: 'itch', label: 'itch.io' },
    { id: 'other', label: 'Other stores' }
  ];
  const storeLabel = (id) => (STORES.find((s) => s.id === id) || { label: 'Other' }).label;

  let deals = null;
  let prices = null;
  let search = { query: '', results: [], loading: false, error: '' };
  let dealsEl = null;
  let pricesEl = null;
  const ui = { dealsSettings: false, onSaleOnly: false, showAllWishlist: false };

  /* ---------- helpers ---------- */

  function when(unix, withTime = true) {
    if (!unix) return '';
    const d = new Date(unix * 1000);
    const opts = withTime ? { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' } : { month: 'short', day: 'numeric' };
    return d.toLocaleString(undefined, opts);
  }

  function relative(unix) {
    const s = unix - Date.now() / 1000;
    const abs = Math.abs(s);
    const v = abs < 3600 ? `${Math.max(1, Math.round(abs / 60))} min` : abs < 86400 * 2 ? `${Math.round(abs / 3600)} h` : `${Math.round(abs / 86400)} days`;
    return s >= 0 ? `in ${v}` : `${v} ago`;
  }

  function ago(unix) {
    return unix ? relative(unix) : 'never';
  }

  /** Sparkline of our own price samples ([unix, price] pairs). Colours come from tokens via classes. */
  function sparkline(history, w = 120, h = 32) {
    const pts = (history || []).filter((p) => Array.isArray(p) && p.length === 2);
    if (pts.length < 2) {
      return `<svg class="gmx-spark empty" viewBox="0 0 ${w} ${h}" width="${w}" height="${h}" aria-hidden="true"><line x1="2" x2="${w - 2}" y1="${h / 2}" y2="${h / 2}"/></svg>`;
    }
    const t0 = pts[0][0];
    const t1 = pts[pts.length - 1][0];
    const prices = pts.map((p) => p[1]);
    const lo = Math.min(...prices);
    const hi = Math.max(...prices);
    const x = (t) => 2 + (t1 === t0 ? 0 : (t - t0) / (t1 - t0)) * (w - 4);
    const y = (p) => (hi === lo ? h / 2 : 3 + (1 - (p - lo) / (hi - lo)) * (h - 6));
    // Step line: a price holds until the next sample.
    let d = `M${x(pts[0][0]).toFixed(1)},${y(pts[0][1]).toFixed(1)}`;
    for (let i = 1; i < pts.length; i++) d += ` H${x(pts[i][0]).toFixed(1)} V${y(pts[i][1]).toFixed(1)}`;
    const last = pts[pts.length - 1];
    const title = `${pts.length} samples since ${when(t0, false)}; low ${lo.toFixed(2)}, high ${hi.toFixed(2)}`;
    return `<svg class="gmx-spark" viewBox="0 0 ${w} ${h}" width="${w}" height="${h}" role="img" aria-label="${esc(title)}"><title>${esc(title)}</title>
      <path d="${d}"/><circle cx="${x(last[0]).toFixed(1)}" cy="${y(last[1]).toFixed(1)}" r="2.5"/></svg>`;
  }

  function art(url, remote, cls, icon) {
    const src = url || remote;
    return src
      ? `<img class="${cls}" src="${esc(src)}" alt="" loading="lazy" draggable="false" data-gmx-fallback="${esc(icon)}" />`
      : `<div class="${cls} gmx-art-ph">${MK.icon(icon)}</div>`;
  }

  // Broken images turn into an icon placeholder.
  document.addEventListener('error', (e) => {
    const img = e.target;
    if (!img || !img.dataset || !img.dataset.gmxFallback) return;
    const ph = document.createElement('div');
    ph.className = img.className + ' gmx-art-ph';
    ph.innerHTML = MK.icon(img.dataset.gmxFallback);
    img.replaceWith(ph);
  }, true);

  /* ============ Free games ============ */

  function mountDeals(el) {
    dealsEl = el;
    renderDeals();
  }

  function renderDeals() {
    if (!dealsEl) return;
    if (!deals) {
      dealsEl.innerHTML = `<div class="gmx-skel-grid">${Array.from({ length: 4 }, () => '<div class="gmx-skel"><div class="skeleton" style="aspect-ratio:16/9"></div><div class="skeleton line" style="width:70%"></div><div class="skeleton line" style="width:40%"></div></div>').join('')}</div>`;
      return;
    }
    const o = deals.options || {};
    const items = deals.items || [];
    const now = items.filter((g) => g.status === 'current');
    const soon = items.filter((g) => g.status === 'upcoming');
    const status = deals.checking ? 'Checking\u2026'
      : !deals.lastCheck ? (o.enabled ? 'The first check runs shortly after start.' : 'Background checks are off.')
        : `Last checked ${ago(deals.lastCheck)}${!o.enabled ? ' \u00B7 background checks off' : deals.nextCheck > Date.now() / 1000 ? ` \u00B7 next check ${relative(deals.nextCheck)}` : ''}`;

    dealsEl.innerHTML = `
      <section class="section">
        <div class="section-head">
          <div>
            <h3>Free games</h3>
            <p class="section-sub">Games that are free to keep on Epic, Steam, GOG and more. ${esc(status)}</p>
          </div>
          <div class="row">
            <button class="btn" type="button" data-d="settings">${MK.icon('sliders')}${ui.dealsSettings ? 'Hide settings' : 'Settings'}</button>
            <button class="btn btn-primary" type="button" data-d="check" ${deals.checking ? 'disabled' : ''}>${deals.checking ? '<span class="spinner"></span>' : MK.icon('refresh-cw')}Check now</button>
          </div>
        </div>
        ${ui.dealsSettings ? dealsSettingsHtml(o) : ''}
        ${(deals.errors || []).map((e) => `<div class="notice warn gmx-notice">${MK.icon('triangle-alert')}<div>${esc(e)}</div></div>`).join('')}
        ${items.length ? '' : `<div class="empty-state"><div class="empty-art">${MK.icon('gift')}</div><h4>${deals.lastCheck ? 'No free games right now' : 'Not checked yet'}</h4><p>${deals.lastCheck ? 'Nothing is free to keep in the stores you follow. You get a notification when that changes.' : 'Click Check now, or wait for the first background check.'}</p></div>`}
        ${now.length ? `<h4 class="gmx-subhead">${MK.icon('gift')}Free now <span class="badge ok">${now.length}</span></h4><div class="gmx-deal-grid">${now.map(dealCard).join('')}</div>` : ''}
        ${soon.length ? `<h4 class="gmx-subhead">${MK.icon('clock')}Coming soon <span class="badge">${soon.length}</span></h4><div class="gmx-deal-grid">${soon.map(dealCard).join('')}</div>` : ''}
        <p class="hint gmx-credit">Sources: Epic Games Store promotions and the GamerPower giveaways API. Always check the store page before you claim.</p>
      </section>`;

    dealsEl.querySelector('[data-d="check"]').addEventListener('click', () => MK.send('games.deals.check'));
    dealsEl.querySelector('[data-d="settings"]').addEventListener('click', () => { ui.dealsSettings = !ui.dealsSettings; renderDeals(); });
    dealsEl.querySelectorAll('[data-claim]').forEach((b) => b.addEventListener('click', () => MK.send('games.deals.claim', { id: b.dataset.claim })));
    if (ui.dealsSettings) wireDealsSettings(o);
    MK.hydrate(dealsEl);
  }

  function dealCard(g) {
    const upcoming = g.status === 'upcoming';
    const endsSoon = !upcoming && g.end && g.end - Date.now() / 1000 < 86400 * 2;
    const timing = upcoming
      ? `Free from ${esc(when(g.start))}`
      : g.end ? `Free until ${esc(when(g.end))} <span class="gmx-rel ${endsSoon ? 'soon' : ''}">(${esc(relative(g.end))})</span>` : 'No end date given';
    return `
      <article class="gmx-deal ${upcoming ? 'upcoming' : ''}">
        <div class="gmx-deal-art">
          ${art(g.image, g.remoteImage, 'gmx-deal-img', 'gift')}
          <span class="gmx-store"><span class="gmx-dot gmx-${esc(g.store)}"></span>${esc(storeLabel(g.store))}</span>
          ${g.kind === 'dlc' ? '<span class="gmx-kind">DLC</span>' : ''}
        </div>
        <div class="gmx-deal-body">
          <strong title="${esc(g.title)}">${esc(g.title)}</strong>
          <div class="gmx-price">${g.worth ? `<s>${esc(g.worth)}</s>` : ''}<span class="gmx-free">${upcoming ? 'Free soon' : 'Free'}</span></div>
          <div class="gmx-when">${MK.icon('clock')}<span>${timing}</span></div>
          ${g.description && g.description !== g.title ? `<p class="gmx-desc">${esc(g.description)}</p>` : ''}
        </div>
        <div class="gmx-deal-foot">
          <button class="btn ${upcoming ? '' : 'btn-primary'} btn-block" type="button" data-claim="${esc(g.id)}">${MK.icon(upcoming ? 'external-link' : 'gift')}${upcoming ? 'View in store' : 'Claim'}</button>
        </div>
      </article>`;
  }

  function dealsSettingsHtml(o) {
    const stores = o.stores || [];
    return `
      <div class="card gmx-settings">
        <div class="card-body gmx-settings-grid">
          <label class="setting-row"><div><strong>Check in the background</strong><span>Runs while the app is in the tray.</span></div>
            <span class="switch"><input type="checkbox" data-o="enabled" ${o.enabled ? 'checked' : ''} /><span class="slider"></span></span></label>
          <label class="setting-row"><div><strong>Notify me about new free games</strong><span>A Windows notification from the tray icon.</span></div>
            <span class="switch"><input type="checkbox" data-o="notify" ${o.notify ? 'checked' : ''} /><span class="slider"></span></span></label>
          <label class="field"><span>Check every</span>
            <select class="select" data-o="intervalHours">${[3, 6, 12, 24].map((h) => `<option value="${h}" ${o.intervalHours === h ? 'selected' : ''}>${h} hours</option>`).join('')}</select>
            <span class="hint">Also used for the price watch.</span></label>
          <div class="field"><span>Sources</span>
            <div class="gmx-chips">
              <label class="gmx-chip"><input type="checkbox" data-o="epic" ${o.epic ? 'checked' : ''} />Epic weekly free games</label>
              <label class="gmx-chip"><input type="checkbox" data-o="gamerPower" ${o.gamerPower ? 'checked' : ''} />GamerPower giveaways</label>
            </div></div>
          <div class="field gmx-span2"><span>GamerPower stores</span>
            <div class="gmx-chips">${STORES.map((s) => `<label class="gmx-chip"><input type="checkbox" data-store="${s.id}" ${stores.includes(s.id) ? 'checked' : ''} /><span class="gmx-dot gmx-${s.id}"></span>${esc(s.label)}</label>`).join('')}</div></div>
        </div>
      </div>`;
  }

  function wireDealsSettings() {
    const send = (patch) => MK.send('games.deals.options', patch);
    dealsEl.querySelectorAll('input[data-o]').forEach((i) => i.addEventListener('change', () => send({ [i.dataset.o]: i.checked })));
    dealsEl.querySelector('select[data-o="intervalHours"]').addEventListener('change', (e) => send({ intervalHours: Number(e.target.value) }));
    dealsEl.querySelectorAll('input[data-store]').forEach((i) => i.addEventListener('change', () => {
      send({ stores: Array.from(dealsEl.querySelectorAll('input[data-store]:checked')).map((x) => x.dataset.store) });
    }));
  }

  /* ============ Price watch ============ */

  function mountPrices(el) {
    pricesEl = el;
    renderPrices();
  }

  function money(row) {
    if (!row || row.noPrice) return '<span class="dim">No price</span>';
    const sale = row.discount > 0;
    return `<div class="gmx-money">${sale ? `<span class="badge ${row.alert ? 'ok' : 'primary'}">-${row.discount}%</span>` : ''}
      ${sale && row.regularFormatted ? `<s>${esc(row.regularFormatted)}</s>` : ''}<strong>${esc(row.formatted)}</strong></div>`;
  }

  function renderPrices() {
    if (!pricesEl) return;
    if (!prices) {
      pricesEl.innerHTML = '<div class="skeleton line" style="width:40%"></div><div class="skeleton" style="height:180px;margin-top:12px"></div>';
      return;
    }
    const o = prices.options || {};
    const wl = prices.wishlist || { items: [] };
    let rows = (wl.items || []).filter((r) => r.name);
    if (ui.onSaleOnly) rows = rows.filter((r) => r.discount > 0);
    rows.sort((a, b) => (b.alert - a.alert) || (b.discount - a.discount));
    const shown = ui.showAllWishlist ? rows : rows.slice(0, 40);
    const sale = (wl.items || []).filter((r) => r.discount > 0).length;

    pricesEl.innerHTML = `
      <section class="section">
        <div class="section-head">
          <div>
            <h3>Price watch</h3>
            <p class="section-sub">${prices.checking ? esc(prices.progress || 'Checking\u2026') : `Last checked ${esc(ago(prices.lastCheck))}. History comes from this app's own checks.`}</p>
          </div>
          <div class="row">
            <label class="gmx-inline">Alert at
              <select class="select" id="gmxMinDisc">${[25, 33, 50, 60, 75, 90].map((v) => `<option value="${v}" ${o.minDiscount === v ? 'selected' : ''}>${v}% off</option>`).join('')}<option value="0" ${o.minDiscount === 0 ? 'selected' : ''}>Target price only</option></select></label>
            <label class="gmx-inline" title="Windows notification for price alerts"><span class="switch"><input type="checkbox" id="gmxPriceNotify" ${o.notify ? 'checked' : ''} /><span class="slider"></span></span>Notify</label>
            <button class="btn btn-primary" type="button" id="gmxPriceCheck" ${prices.checking ? 'disabled' : ''}>${prices.checking ? '<span class="spinner"></span>' : MK.icon('refresh-cw')}Check now</button>
          </div>
        </div>

        <div class="card gmx-card">
          <div class="card-head">
            <div class="card-title"><div class="card-icon">${MK.icon('gamepad')}</div>
            <div><h3>Steam wishlist</h3><p>Your public wishlist, priced in your Steam store country.</p></div></div>
          </div>
          <div class="card-body">
            <div class="gmx-profile-row">
              <label class="field gmx-grow"><span>Steam profile</span>
                <input class="text-input" id="gmxProfile" placeholder="Profile link, custom URL name or SteamID64" value="${esc(o.steamProfile)}" spellcheck="false" autocomplete="off" /></label>
              <label class="field gmx-country"><span>Country</span>
                <input class="text-input" id="gmxCountry" maxlength="2" placeholder="${esc((o.country || 'us').toUpperCase())}" value="${esc((o.countrySetting || '').toUpperCase())}" spellcheck="false" /></label>
              <button class="btn" type="button" id="gmxProfileSave">${MK.icon('check')}${o.steamId ? 'Update' : 'Connect'}</button>
            </div>
            ${o.steamId ? `<p class="hint">SteamID64 ${esc(o.steamId)} \u00B7 ${wl.count || 0} games \u00B7 ${sale} on sale. The wishlist must be public (Steam: Privacy Settings > Game details: Public).</p>` : '<p class="hint">No API key needed: Steam serves public wishlists to anyone.</p>'}
            ${wl.error ? `<div class="notice warn gmx-notice">${MK.icon('triangle-alert')}<div>${esc(wl.error)}</div></div>` : ''}
            ${(wl.items || []).length ? `
              <div class="gmx-list-tools"><label class="gmx-inline"><span class="switch"><input type="checkbox" id="gmxSaleOnly" ${ui.onSaleOnly ? 'checked' : ''} /><span class="slider"></span></span>On sale only</label></div>
              <div class="list gmx-price-list">${shown.map((r) => priceRow(r, null)).join('') || '<div class="list-empty">Nothing on sale right now.</div>'}</div>
              ${rows.length > shown.length ? `<button class="btn btn-quiet btn-block" type="button" id="gmxMore">Show all ${rows.length}</button>` : ''}` : ''}
          </div>
        </div>

        <div class="card gmx-card">
          <div class="card-head">
            <div class="card-title"><div class="card-icon">${MK.icon('tag')}</div>
            <div><h3>Watch list</h3><p>Any game, priced across many stores by CheapShark (US dollars). Set a target price to be told when it drops to it.</p></div></div>
          </div>
          <div class="card-body">
            <div class="gm-search gmx-search">${MK.icon('search')}<input id="gmxSearch" type="text" placeholder="Search a game to watch" value="${esc(search.query)}" spellcheck="false" autocomplete="off" /></div>
            <div id="gmxResults">${resultsHtml()}</div>
            <div class="list gmx-price-list">${(prices.watch || []).map((w) => priceRow(w.row, w.item)).join('') || '<div class="list-empty">No games on your watch list yet.</div>'}</div>
          </div>
        </div>
        <p class="hint gmx-credit">Prices: Steam store and CheapShark. Store links go through CheapShark's redirect for deals.</p>
      </section>`;
    wirePrices();
    MK.hydrate(pricesEl);
  }

  function priceRow(r, item) {
    const key = item ? 'cs:' + item.id : r.key;
    const name = r.name || (item && item.title) || 'Loading\u2026';
    const extra = item
      ? `${r.store ? `Best at ${esc(r.store)}` : 'Not priced yet'}${r.cheapestEver ? ` \u00B7 lowest ever $${Number(r.cheapestEver).toFixed(2)}` : ''}`
      : (r.noPrice ? 'Free or not sold in your country' : r.updated ? `Updated ${esc(ago(r.updated))}` : '');
    return `
      <div class="list-row gmx-price-row ${r.alert ? 'alert' : ''}">
        ${art(r.image, r.remoteImage || (item && item.thumb), 'gmx-capsule', 'gamepad')}
        <div class="list-main"><strong title="${esc(name)}">${esc(name)}</strong><span>${extra}</span></div>
        ${sparkline(r.history)}
        ${item ? `<label class="gmx-target" title="Notify when the best price is at or below this">Target $<input class="text-input" type="number" min="0" step="0.5" value="${item.target ? Number(item.target).toFixed(2) : ''}" placeholder="none" data-target="${esc(item.id)}" /></label>` : ''}
        <div class="gmx-price-cell">${money(r)}</div>
        <button class="icon-btn ghost" type="button" title="Open in store" data-open="${esc(key)}">${MK.icon('external-link')}</button>
        ${item ? `<button class="icon-btn ghost danger" type="button" title="Stop watching" data-remove="${esc(item.id)}">${MK.icon('trash')}</button>` : ''}
      </div>`;
  }

  function resultsHtml() {
    if (search.loading) return '<div class="gmx-results"><div class="list-empty"><span class="spinner"></span></div></div>';
    if (search.error) return `<div class="notice warn gmx-notice">${MK.icon('triangle-alert')}<div>${esc(search.error)}</div></div>`;
    if (!search.query || search.query.length < 2) return '';
    if (!search.results.length) return '<div class="gmx-results"><div class="list-empty">No games found.</div></div>';
    const watched = new Set(((prices && prices.watch) || []).map((w) => w.item.id));
    return `<div class="gmx-results list">${search.results.slice(0, 12).map((g) => `
      <div class="list-row">
        ${art(g.thumb, '', 'gmx-capsule', 'gamepad')}
        <div class="list-main"><strong>${esc(g.title)}</strong><span>From $${Number(g.cheapest).toFixed(2)}${g.steamAppId ? ' \u00B7 on Steam' : ''}</span></div>
        ${watched.has(g.id) ? '<span class="badge ok">Watching</span>' : `<button class="btn btn-sm" type="button" data-add="${esc(g.id)}">${MK.icon('plus')}Watch</button>`}
      </div>`).join('')}</div>`;
  }

  let searchTimer = 0;
  function wirePrices() {
    const q = (sel) => pricesEl.querySelector(sel);
    q('#gmxPriceCheck').addEventListener('click', () => MK.send('games.prices.check'));
    q('#gmxMinDisc').addEventListener('change', (e) => MK.send('games.prices.options', { minDiscount: Number(e.target.value) }));
    q('#gmxPriceNotify').addEventListener('change', (e) => MK.send('games.prices.options', { notify: e.target.checked }));
    const saveProfile = () => MK.send('games.prices.profile', { input: q('#gmxProfile').value.trim(), country: q('#gmxCountry').value.trim() });
    q('#gmxProfileSave').addEventListener('click', saveProfile);
    q('#gmxProfile').addEventListener('keydown', (e) => { if (e.key === 'Enter') saveProfile(); });
    q('#gmxSaleOnly')?.addEventListener('change', (e) => { ui.onSaleOnly = e.target.checked; renderPrices(); });
    q('#gmxMore')?.addEventListener('click', () => { ui.showAllWishlist = true; renderPrices(); });
    const input = q('#gmxSearch');
    input.addEventListener('input', () => {
      search.query = input.value;
      clearTimeout(searchTimer);
      searchTimer = setTimeout(() => {
        search.loading = search.query.trim().length >= 2;
        search.error = '';
        renderResults();
        MK.send('games.prices.search', { query: search.query.trim() });
      }, 350);
    });
    wireResults();
    pricesEl.querySelectorAll('[data-open]').forEach((b) => b.addEventListener('click', () => MK.send('games.prices.open', { key: b.dataset.open })));
    pricesEl.querySelectorAll('[data-remove]').forEach((b) => b.addEventListener('click', () => MK.send('games.prices.remove', { id: b.dataset.remove })));
    pricesEl.querySelectorAll('[data-target]').forEach((i) => i.addEventListener('change', () => MK.send('games.prices.target', { id: i.dataset.target, target: Number(i.value) || 0 })));
  }

  function renderResults() {
    const host = pricesEl && pricesEl.querySelector('#gmxResults');
    if (!host) return;
    host.innerHTML = resultsHtml();
    MK.hydrate(host);
    wireResults();
  }

  function wireResults() {
    pricesEl.querySelectorAll('#gmxResults [data-add]').forEach((b) => b.addEventListener('click', () => {
      const g = search.results.find((x) => x.id === b.dataset.add);
      if (g) MK.send('games.prices.add', { id: g.id, title: g.title, thumb: g.thumb, steamAppId: g.steamAppId || '' });
      b.disabled = true;
    }));
  }

  /* ---------- host messages ---------- */

  MK.on('games.deals', (p) => { deals = p; renderDeals(); });
  MK.on('games.prices', (p) => {
    prices = p;
    // Don't rebuild while the user types in a field of this tab.
    const active = document.activeElement;
    if (pricesEl && active && pricesEl.contains(active) && active.matches('input[type="text"], input[type="number"], input:not([type])')) {
      renderResults();
      return;
    }
    renderPrices();
  });
  MK.on('games.priceSearch', (p) => {
    if ((p.query || '') !== search.query.trim()) return;
    search.results = p.results || [];
    search.error = p.error || '';
    search.loading = false;
    renderResults();
  });

  G.register({ id: 'deals', label: 'Free games', icon: 'gift', order: 10, mount: mountDeals, onShow: () => MK.send('games.extrasGet') });
  G.register({ id: 'prices', label: 'Price watch', icon: 'tag', order: 20, mount: mountPrices, onShow: () => MK.send('games.extrasGet') });

  const openTab = (id) => () => { MK.showView('games'); G.open(id); };
  MK.registerSearch?.([
    { id: 'games.tab.deals', title: 'Free games', subtitle: 'Games', icon: 'gift', keywords: 'epic steam gog giveaway claim free', section: 'Games', run: openTab('deals') },
    { id: 'games.deals.check', title: 'Check for free games now', subtitle: 'Games', icon: 'gift', section: 'Games', command: true, run: () => MK.send('games.deals.check') },
    { id: 'games.tab.prices', title: 'Price watch', subtitle: 'Games', icon: 'tag', keywords: 'wishlist sale discount steam cheapshark deals', section: 'Games', run: openTab('prices') },
    { id: 'games.prices.check', title: 'Check game prices now', subtitle: 'Games', icon: 'tag', section: 'Games', command: true, run: () => MK.send('games.prices.check') }
  ]);
})();
