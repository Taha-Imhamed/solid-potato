/* Launcher view: favourites, groups, recently used and quick search. Host module: Modules/Launcher/LauncherModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = (s) => MK.escapeHtml(String(s ?? ''));

  MK.addIcons({
    'search': '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    'layout-grid': '<rect width="7" height="7" x="3" y="3" rx="1"/><rect width="7" height="7" x="14" y="3" rx="1"/><rect width="7" height="7" x="14" y="14" rx="1"/><rect width="7" height="7" x="3" y="14" rx="1"/>',
    'folder-open': '<path d="m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2"/>',
    'file': '<path d="M15 2H6a2 2 0 0 0-2 2v16a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V7Z"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/>',
    'briefcase': '<path d="M16 20V4a2 2 0 0 0-2-2h-4a2 2 0 0 0-2 2v16"/><rect width="20" height="14" x="2" y="6" rx="2"/>',
    'graduation-cap': '<path d="M21.42 10.922a1 1 0 0 0-.019-1.838L12.83 5.18a2 2 0 0 0-1.66 0L2.6 9.08a1 1 0 0 0 0 1.832l8.57 3.908a2 2 0 0 0 1.66 0z"/><path d="M22 10v6"/><path d="M6 12.5V16a6 3 0 0 0 12 0v-3.5"/>',
    'grip-vertical': '<circle cx="9" cy="12" r="1"/><circle cx="9" cy="5" r="1"/><circle cx="9" cy="19" r="1"/><circle cx="15" cy="12" r="1"/><circle cx="15" cy="5" r="1"/><circle cx="15" cy="19" r="1"/>',
    'history': '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l4 2"/>',
    'package': '<path d="M11 21.73a2 2 0 0 0 2 0l7-4A2 2 0 0 0 21 16V8a2 2 0 0 0-1-1.73l-7-4a2 2 0 0 0-2 0l-7 4A2 2 0 0 0 3 8v8a2 2 0 0 0 1 1.73z"/><path d="M12 22V12"/><path d="m3.3 7 7.703 4.734a2 2 0 0 0 1.994 0L20.7 7"/><path d="m7.5 4.27 9 5.15"/>',
    'gamepad': '<line x1="6" x2="10" y1="12" y2="12"/><line x1="8" x2="8" y1="10" y2="14"/><line x1="15" x2="15.01" y1="13" y2="13"/><line x1="18" x2="18.01" y1="11" y2="11"/><rect width="20" height="12" x="2" y="6" rx="2"/>',
    'trophy': '<path d="M6 9H4.5a2.5 2.5 0 0 1 0-5H6"/><path d="M18 9h1.5a2.5 2.5 0 0 0 0-5H18"/><path d="M4 22h16"/><path d="M10 14.66V17c0 .55-.47.98-.97 1.21C7.85 18.75 7 20.24 7 22"/><path d="M14 14.66V17c0 .55.47.98.97 1.21C16.15 18.75 17 20.24 17 22"/><path d="M18 2H6v7a6 6 0 0 0 12 0V2Z"/>',
    'ellipsis': '<circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/><circle cx="5" cy="12" r="1"/>'
  });

  const TYPES = [
    { id: 'app', label: 'App', icon: 'app-window', placeholder: 'C:\\Program Files\\App\\app.exe', hint: 'A program (.exe) or a Start Menu shortcut.' },
    { id: 'website', label: 'Website', icon: 'globe', placeholder: 'https://example.com', hint: 'Opens in your default browser.' },
    { id: 'folder', label: 'Folder', icon: 'folder', placeholder: 'C:\\Users\\you\\Documents', hint: 'Opens in File Explorer.' },
    { id: 'file', label: 'File', icon: 'file', placeholder: 'C:\\Users\\you\\Documents\\notes.docx', hint: 'Opens with its default app.' }
  ];
  const KIND_LABEL = { favourite: 'Favourite', app: 'App', store: 'Store app', game: 'Game', group: 'Group', url: 'Website', path: 'Path', web: 'Web search' };

  let root = null;
  let data = { items: [], groups: [], recent: [], hotkey: {}, catalog: {} };
  let filter = 'all';
  let search = { seq: 0, results: [], active: 0, q: '' };
  let picker = { apps: [], ready: false, q: '', groupId: '' };
  let recordingHotkey = false;
  let dragId = null;

  /* ---------- helpers ---------- */

  function iconHtml(url, glyph, cls = '') {
    // SVG favicons are often a single dark glyph: give them a light plate.
    const svg = url && /\.svg(\?|$)/i.test(url) ? ' ln-svg' : '';
    return url ? `<span class="ln-ic has-img${svg} ${cls}">${MK.img(url, glyph || 'app-window')}</span>`
      : `<span class="ln-ic ${cls}">${MK.icon(glyph || 'app-window')}</span>`;
  }

  function groupById(id) { return data.groups.find((g) => g.id === id); }

  function itemSub(item) {
    if (item.type === 'website') {
      try { return new URL(item.target).host.replace(/^www\./, ''); } catch { return item.target; }
    }
    if (item.target.toLowerCase().startsWith('shell:')) return 'Microsoft Store app';
    if (/\.lnk$/i.test(item.target)) return 'Start Menu shortcut';
    const parts = item.target.split(/[\\/]/).filter(Boolean);
    return parts[parts.length - 1] || item.target;
  }

  function timeAgo(ms) {
    const s = Math.max(0, (Date.now() - ms) / 1000);
    if (s < 60) return 'just now';
    if (s < 3600) return Math.floor(s / 60) + ' min ago';
    if (s < 86400) return Math.floor(s / 3600) + ' h ago';
    const d = Math.floor(s / 86400);
    return d === 1 ? 'yesterday' : d + ' days ago';
  }

  function bindingBadge(type, target) {
    const list = MK.bindingsFor(type, target);
    if (!list.length) return '';
    return `<span class="ln-key" title="${esc(MK.describeBinding(list[0]))}">${MK.icon('keyboard')}${esc(list[0].keyName)}</span>`;
  }

  /* ---------- mount ---------- */

  function mount(el) {
    root = el;
    el.innerHTML = `
      <section class="section ln-hero">
        <div class="ln-search" id="lnSearch">
          <span class="ln-search-ic">${MK.icon('search')}</span>
          <input id="lnQuery" type="text" spellcheck="false" autocomplete="off" placeholder="Search apps, games, favourites, or type a URL" />
          <span class="ln-search-keys" id="lnSearchKeys"></span>
          <div class="ln-results hidden" id="lnResults"></div>
        </div>
      </section>

      <section class="section">
        <div class="section-head">
          <div>
            <h3>Favourites</h3>
            <p class="section-sub">Click to open. Drag to reorder. Bind any tile to a macro key.</p>
          </div>
          <div class="row">
            <button class="btn btn-ghost" id="lnFromApps" type="button">${MK.icon('package')}Add from installed apps</button>
            <button class="btn btn-primary" id="lnAdd" type="button">${MK.icon('plus')}Add favourite</button>
          </div>
        </div>
        <div class="ln-filter" id="lnFilter"></div>
        <div id="lnGroupBar"></div>
        <div id="lnGrid"></div>
      </section>

      <section class="section">
        <div class="section-head">
          <div>
            <h3>Groups</h3>
            <p class="section-sub">Open a whole setup at once: everything in a group starts one after another.</p>
          </div>
          <button class="btn btn-ghost" id="lnNewGroup" type="button">${MK.icon('plus')}New group</button>
        </div>
        <div class="ln-groups" id="lnGroups"></div>
      </section>

      <div class="ln-bottom">
        <section class="section">
          <div class="section-head">
            <div><h3>Recently used</h3><p class="section-sub">Launched from the dashboard, quick search or groups.</p></div>
            <button class="btn btn-ghost small" id="lnClearRecent" type="button">${MK.icon('trash')}Clear</button>
          </div>
          <div class="list" id="lnRecent"></div>
        </section>
        <section class="section">
          <div class="section-head"><div><h3>Quick search</h3><p class="section-sub">A search box over any app, from anywhere.</p></div></div>
          <div class="card">
            <div class="card-body ln-hotkey" id="lnHotkey"></div>
          </div>
        </section>
      </div>

      <div class="overlay hidden" id="lnModal"></div>`;

    const q = el.querySelector('#lnQuery');
    q.addEventListener('input', () => runSearch(q.value));
    q.addEventListener('keydown', onSearchKey);
    q.addEventListener('focus', () => { if (q.value.trim()) showResults(true); });
    document.addEventListener('mousedown', (e) => {
      if (root && !root.querySelector('#lnSearch').contains(e.target)) showResults(false);
    });

    el.querySelector('#lnAdd').addEventListener('click', () => openEditor(null));
    el.querySelector('#lnFromApps').addEventListener('click', openPicker);
    el.querySelector('#lnNewGroup').addEventListener('click', async () => {
      const name = await askText('New group', 'Group name', '');
      if (name) MK.send('launcher.groupAdd', { name });
    });
    el.querySelector('#lnClearRecent').addEventListener('click', () => MK.send('launcher.clearRecent'));
    el.querySelector('#lnModal').addEventListener('mousedown', (e) => { if (e.target.id === 'lnModal') closeModal(); });

    document.addEventListener('keydown', onHotkeyRecord, true);
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Escape' && root && !root.querySelector('#lnModal').classList.contains('hidden') && !recordingHotkey) closeModal();
    });
    render();
  }

  /* ---------- render ---------- */

  function render() {
    if (!root) return;
    renderFilter();
    renderGrid();
    renderGroups();
    renderRecent();
    renderHotkey();
    registerActions();
  }

  function renderFilter() {
    const counts = {};
    data.items.forEach((i) => { counts[i.groupId || ''] = (counts[i.groupId || ''] || 0) + 1; });
    if (filter !== 'all' && !groupById(filter)) filter = 'all';
    const chips = [{ id: 'all', name: 'All', icon: 'layout-grid', count: data.items.length }]
      .concat(data.groups.map((g) => ({ id: g.id, name: g.name, icon: g.icon, count: counts[g.id] || 0 })));
    root.querySelector('#lnFilter').innerHTML = chips.map((c) => `
      <button type="button" class="ln-chip ${filter === c.id ? 'active' : ''}" data-filter="${esc(c.id)}">
        ${MK.icon(window.MK_ICONS[c.icon] ? c.icon : 'folder')}<span>${esc(c.name)}</span><b>${c.count}</b>
      </button>`).join('');
    root.querySelectorAll('[data-filter]').forEach((b) => b.addEventListener('click', () => { filter = b.dataset.filter; render(); }));

    const bar = root.querySelector('#lnGroupBar');
    const group = groupById(filter);
    if (!group) { bar.innerHTML = ''; return; }
    const n = counts[group.id] || 0;
    bar.innerHTML = `
      <div class="ln-groupbar">
        <span class="card-icon">${MK.icon(window.MK_ICONS[group.icon] ? group.icon : 'folder')}</span>
        <div class="ln-groupbar-text"><strong>${esc(group.name)}</strong><span>${n} item${n === 1 ? '' : 's'} ${bindingBadge('launcher.group', group.id)}</span></div>
        <button class="btn btn-primary small" type="button" data-launch="${esc(group.id)}" ${n ? '' : 'disabled'}>${MK.icon('rocket')}Launch all</button>
        <button class="btn btn-ghost small" type="button" data-gbind="${esc(group.id)}">${MK.icon('keyboard')}Bind to key</button>
        <button class="icon-btn" type="button" title="Rename" data-grename="${esc(group.id)}">${MK.icon('pencil')}</button>
        <button class="icon-btn danger" type="button" title="Delete group" data-gdelete="${esc(group.id)}">${MK.icon('trash')}</button>
      </div>`;
    wireGroupButtons(bar);
  }

  function renderGrid() {
    const grid = root.querySelector('#lnGrid');
    const items = data.items.filter((i) => filter === 'all' || i.groupId === filter);
    if (!items.length) {
      const g = groupById(filter);
      grid.innerHTML = `
        <div class="empty-state">
          <div class="empty-art">${MK.icon(g ? 'folder-open' : 'star')}</div>
          <h4>${g ? `Nothing in ${esc(g.name)} yet` : 'Your home screen is empty'}</h4>
          <p>Add the apps, websites, folders and files you use most. They get their real icons, open with one click and can be bound to a macro key.</p>
          <div class="row ln-empty-actions">
            <button class="btn btn-primary" type="button" data-empty="add">${MK.icon('plus')}Add favourite</button>
            <button class="btn btn-ghost" type="button" data-empty="apps">${MK.icon('package')}Add from installed apps</button>
          </div>
        </div>`;
      grid.querySelector('[data-empty="add"]').addEventListener('click', () => openEditor(null));
      grid.querySelector('[data-empty="apps"]').addEventListener('click', openPicker);
      return;
    }

    grid.innerHTML = `<div class="ln-grid">${items.map((item) => {
      const g = groupById(item.groupId);
      return `
        <div class="ln-tile" draggable="true" data-id="${esc(item.id)}" tabindex="0" title="${esc(item.name)}\n${esc(item.target)}">
          <div class="ln-tile-actions">
            <button type="button" class="ln-mini" data-act="bind" title="Bind to key">${MK.icon('keyboard')}</button>
            <button type="button" class="ln-mini" data-act="edit" title="Edit">${MK.icon('pencil')}</button>
            <button type="button" class="ln-mini danger" data-act="remove" title="Remove">${MK.icon('trash')}</button>
          </div>
          ${iconHtml(item.iconUrl, item.glyph, 'ln-tile-ic')}
          <strong>${esc(item.name)}</strong>
          <span class="ln-tile-sub">${esc(itemSub(item))}</span>
          <div class="ln-tile-foot">
            ${filter === 'all' && g ? `<span class="ln-tag">${esc(g.name)}</span>` : ''}
            ${bindingBadge(item.bind.type, item.bind.target)}
          </div>
        </div>`;
    }).join('')}</div>`;

    grid.querySelectorAll('.ln-tile').forEach((tile) => {
      const id = tile.dataset.id;
      tile.addEventListener('click', (e) => {
        const act = e.target.closest('[data-act]');
        if (act) {
          e.stopPropagation();
          tileAction(id, act.dataset.act);
          return;
        }
        MK.send('launcher.open', { id });
        tile.classList.add('ln-launching');
        setTimeout(() => tile.classList.remove('ln-launching'), 600);
      });
      tile.addEventListener('keydown', (e) => { if (e.key === 'Enter') MK.send('launcher.open', { id }); });
      tile.addEventListener('dragstart', (e) => {
        dragId = id;
        tile.classList.add('ln-dragging');
        e.dataTransfer.effectAllowed = 'move';
        e.dataTransfer.setData('text/plain', id);
      });
      tile.addEventListener('dragend', () => {
        dragId = null;
        tile.classList.remove('ln-dragging');
        grid.querySelectorAll('.ln-drop-before, .ln-drop-after').forEach((t) => t.classList.remove('ln-drop-before', 'ln-drop-after'));
      });
      tile.addEventListener('dragover', (e) => {
        if (!dragId || dragId === id) return;
        e.preventDefault();
        const r = tile.getBoundingClientRect();
        const after = e.clientX > r.left + r.width / 2;
        tile.classList.toggle('ln-drop-after', after);
        tile.classList.toggle('ln-drop-before', !after);
      });
      tile.addEventListener('dragleave', () => tile.classList.remove('ln-drop-before', 'ln-drop-after'));
      tile.addEventListener('drop', (e) => {
        e.preventDefault();
        const after = tile.classList.contains('ln-drop-after');
        tile.classList.remove('ln-drop-before', 'ln-drop-after');
        if (!dragId || dragId === id) return;
        const ids = data.items.map((i) => i.id).filter((x) => x !== dragId);
        let index = ids.indexOf(id);
        if (after) index++;
        ids.splice(index, 0, dragId);
        // Optimistic: reorder locally, the host confirms with a state message.
        data.items.sort((a, b) => ids.indexOf(a.id) - ids.indexOf(b.id));
        renderGrid();
        MK.send('launcher.reorder', { ids });
      });
    });
  }

  function tileAction(id, act) {
    const item = data.items.find((i) => i.id === id);
    if (!item) return;
    if (act === 'edit') openEditor(item);
    else if (act === 'remove') MK.send('launcher.remove', { id });
    else if (act === 'bind') MK.bindKey({ type: item.bind.type, target: item.bind.target, label: item.name, name: item.name });
  }

  function renderGroups() {
    const host = root.querySelector('#lnGroups');
    host.innerHTML = data.groups.map((g) => {
      const items = data.items.filter((i) => i.groupId === g.id);
      const stack = items.slice(0, 6).map((i) => iconHtml(i.iconUrl, i.glyph, 'ln-stack-ic')).join('');
      return `
        <div class="ln-group-card">
          <div class="ln-group-head">
            <span class="card-icon">${MK.icon(window.MK_ICONS[g.icon] ? g.icon : 'folder')}</span>
            <div class="ln-group-name"><strong>${esc(g.name)}</strong><span>${items.length} item${items.length === 1 ? '' : 's'}</span></div>
            <button class="icon-btn" type="button" title="Rename" data-grename="${esc(g.id)}">${MK.icon('pencil')}</button>
            <button class="icon-btn danger" type="button" title="Delete group" data-gdelete="${esc(g.id)}">${MK.icon('trash')}</button>
          </div>
          <div class="ln-stack" data-show="${esc(g.id)}" title="Show items">${stack || '<span class="ln-stack-empty">No items yet - add favourites to this group</span>'}${items.length > 6 ? `<span class="ln-stack-more">+${items.length - 6}</span>` : ''}</div>
          <div class="ln-group-foot">
            <button class="btn btn-primary small" type="button" data-launch="${esc(g.id)}" ${items.length ? '' : 'disabled'}>${MK.icon('rocket')}Launch all</button>
            <button class="btn btn-ghost small" type="button" data-gbind="${esc(g.id)}" title="Bind this group to a macro key">${MK.icon('keyboard')}Bind</button>
            ${bindingBadge('launcher.group', g.id)}
          </div>
        </div>`;
    }).join('') + `
      <button class="ln-group-card ln-group-new" type="button" id="lnNewGroupCard">
        <span class="empty-art">${MK.icon('plus')}</span><strong>New group</strong><span>e.g. Music production, Study, Morning</span>
      </button>`;
    wireGroupButtons(host);
    host.querySelector('#lnNewGroupCard').addEventListener('click', () => root.querySelector('#lnNewGroup').click());
    host.querySelectorAll('[data-show]').forEach((b) => b.addEventListener('click', () => {
      filter = b.dataset.show;
      render();
      root.querySelector('#lnFilter').scrollIntoView({ behavior: 'smooth', block: 'start' });
    }));
  }

  function wireGroupButtons(host) {
    host.querySelectorAll('[data-launch]').forEach((b) => b.addEventListener('click', () => MK.send('launcher.groupLaunch', { id: b.dataset.launch })));
    host.querySelectorAll('[data-gbind]').forEach((b) => b.addEventListener('click', () => {
      const g = groupById(b.dataset.gbind);
      if (g) MK.bindKey({ type: 'launcher.group', target: g.id, label: 'Launch ' + g.name, name: g.name });
    }));
    host.querySelectorAll('[data-grename]').forEach((b) => b.addEventListener('click', async () => {
      const g = groupById(b.dataset.grename);
      if (!g) return;
      const name = await askText('Rename group', 'Group name', g.name);
      if (name && name !== g.name) MK.send('launcher.groupRename', { id: g.id, name });
    }));
    host.querySelectorAll('[data-gdelete]').forEach((b) => b.addEventListener('click', async () => {
      const g = groupById(b.dataset.gdelete);
      if (!g) return;
      const ok = await confirmBox(`Delete ${g.name}?`, 'Its favourites stay; they just won\u2019t belong to a group any more.', 'Delete group');
      if (ok) MK.send('launcher.groupDelete', { id: g.id });
    }));
  }

  function renderRecent() {
    const host = root.querySelector('#lnRecent');
    root.querySelector('#lnClearRecent').disabled = !data.recent.length;
    if (!data.recent.length) {
      host.innerHTML = `<div class="list-empty">${MK.icon('history')}<div>Things you open appear here.</div></div>`;
      return;
    }
    host.innerHTML = data.recent.slice(0, 8).map((r) => `
      <div class="list-row ln-recent-row" data-key="${esc(r.key)}">
        ${iconHtml(r.iconUrl, r.glyph, 'ln-row-ic')}
        <div class="list-main"><strong>${esc(r.title)}</strong><span>${esc(KIND_LABEL[r.kind] || 'Opened')} \u00B7 ${esc(timeAgo(r.lastUsed))}${r.count > 1 ? ` \u00B7 ${r.count} times` : ''}</span></div>
        <button class="btn btn-ghost small" type="button">${MK.icon('arrow-right')}Open</button>
      </div>`).join('');
    host.querySelectorAll('.ln-recent-row').forEach((row) => row.addEventListener('click', () => MK.send('launcher.openRecent', { key: row.dataset.key })));
  }

  function keycaps(combo) {
    return String(combo || '').split('+').map((k) => `<span class="kbd">${esc(k)}</span>`).join('');
  }

  function renderHotkey() {
    const h = data.hotkey || {};
    const cat = data.catalog || {};
    root.querySelector('#lnSearchKeys').innerHTML = h.enabled && h.registered ? keycaps(h.combo) : '';
    const status = recordingHotkey
      ? `<div class="status-line">${MK.icon('keyboard')}<span>Press the new shortcut\u2026 (Esc cancels)</span></div>`
      : !h.enabled
        ? `<div class="status-line">${MK.icon('info')}<span>The global shortcut is off. Quick search still works from a macro key.</span></div>`
        : h.registered && h.error
          ? `<div class="status-line ln-warn">${MK.icon('triangle-alert')}<span>${esc(h.error)}</span></div>`
        : h.registered
          ? `<div class="status-line ok">${MK.icon('circle-check')}<span>Registered. Press it anywhere in Windows.</span></div>`
          : `<div class="status-line err">${MK.icon('circle-alert')}<span>${esc(h.error || 'Not registered.')}</span></div>`;
    root.querySelector('#lnHotkey').innerHTML = `
      <div class="row-between">
        <div class="ln-hotkey-keys ${recordingHotkey ? 'recording' : ''}">${recordingHotkey ? '<span class="kbd">\u2026</span>' : keycaps(h.combo)}</div>
        <label class="switch" title="Global shortcut on/off"><input type="checkbox" id="lnHotkeyOn" ${h.enabled ? 'checked' : ''} /><span class="slider"></span></label>
      </div>
      ${status}
      <div class="row ln-hotkey-actions">
        <button class="btn btn-ghost small" type="button" id="lnHotkeyChange">${MK.icon('pencil')}${recordingHotkey ? 'Cancel' : 'Change shortcut'}</button>
        <button class="btn btn-ghost small" type="button" id="lnPopupOpen">${MK.icon('search')}Open search popup</button>
        <button class="btn btn-ghost small" type="button" id="lnSearchBind">${MK.icon('keyboard')}Bind to key</button>
      </div>
      <p class="hint">Searches ${cat.ready ? `<b>${data.items.length}</b> favourites, <b>${cat.count}</b> installed apps and <b>${cat.games}</b> games` : 'your favourites and games (indexing installed apps\u2026)'}, or opens a typed URL.</p>`;
    root.querySelector('#lnHotkeyOn').addEventListener('change', (e) => MK.send('launcher.setHotkeyEnabled', { enabled: e.target.checked }));
    root.querySelector('#lnHotkeyChange').addEventListener('click', () => { recordingHotkey = !recordingHotkey; renderHotkey(); });
    root.querySelector('#lnPopupOpen').addEventListener('click', () => MK.send('launcher.openPopup', {}));
    root.querySelector('#lnSearchBind').addEventListener('click', () => MK.bindKey({ type: 'launcher.search', target: 'popup', label: 'Quick search', name: 'Quick search' }));
  }

  function onHotkeyRecord(e) {
    if (!recordingHotkey) return;
    e.preventDefault();
    e.stopPropagation();
    if (e.key === 'Escape') { recordingHotkey = false; renderHotkey(); return; }
    if (['Control', 'Alt', 'Shift', 'Meta', 'AltGraph'].includes(e.key)) return;
    let key = e.code;
    if (/^Key[A-Z]$/.test(key)) key = key.slice(3);
    else if (/^Digit\d$/.test(key)) key = key.slice(5);
    else if (/^F\d{1,2}$/.test(key)) { /* F1-F24 */ }
    else if (key === 'Space' || key === 'Enter' || key === 'Tab') { /* named */ }
    else if (key === 'Backquote') key = '`';
    else key = e.key.length === 1 ? e.key.toUpperCase() : e.key;
    const parts = [];
    if (e.ctrlKey) parts.push('Ctrl');
    if (e.altKey) parts.push('Alt');
    if (e.shiftKey) parts.push('Shift');
    if (e.metaKey) parts.push('Win');
    parts.push(key);
    recordingHotkey = false;
    MK.send('launcher.setHotkey', { combo: parts.join('+') });
    renderHotkey();
  }

  let actionsKey = null;
  function registerActions() {
    const key = JSON.stringify(data.groups.map((g) => [g.id, g.name]));
    if (key === actionsKey) return;
    actionsKey = key;
    MK.unregisterActions('launcher.group');
    MK.registerActions([
      { type: 'launcher.search', target: 'popup', label: 'Quick search', icon: 'search', group: 'Launcher', description: 'Open the quick search popup' },
      { type: 'launcher.open', target: '', label: 'Open', icon: 'external-link', group: 'Launcher', hidden: true, matchAnyTarget: true },
      ...data.groups.map((g) => ({ type: 'launcher.group', target: g.id, label: 'Launch ' + g.name, icon: 'rocket', group: 'Launcher', description: 'Open every item in the group' }))
    ]);
  }

  /* ---------- search box ---------- */

  let searchTimer = 0;
  function runSearch(value) {
    search.q = value;
    clearTimeout(searchTimer);
    if (!value.trim()) { search.results = []; showResults(false); return; }
    searchTimer = setTimeout(() => MK.send('launcher.query', { q: value, seq: ++search.seq }), 60);
  }

  function showResults(show) {
    const box = root && root.querySelector('#lnResults');
    if (box) box.classList.toggle('hidden', !show || !search.q.trim());
  }

  function renderResults() {
    const box = root.querySelector('#lnResults');
    if (!search.results.length) {
      box.innerHTML = '<div class="ln-res-empty">No matches</div>';
    } else {
      box.innerHTML = search.results.map((r, i) => `
        <div class="ln-res ${i === search.active ? 'active' : ''}" data-i="${i}">
          ${iconHtml(r.iconUrl, r.glyph, 'ln-row-ic')}
          <div class="list-main"><strong>${esc(r.title)}</strong><span>${esc(r.subtitle)}</span></div>
          <span class="badge">${esc(KIND_LABEL[r.kind] || r.kind)}</span>
        </div>`).join('');
      box.querySelectorAll('.ln-res').forEach((row) => {
        row.addEventListener('mousemove', () => { if (search.active !== +row.dataset.i) { search.active = +row.dataset.i; markActive(); } });
        row.addEventListener('click', () => openResult(+row.dataset.i));
      });
    }
    showResults(true);
  }

  function markActive() {
    root.querySelectorAll('.ln-res').forEach((row) => row.classList.toggle('active', +row.dataset.i === search.active));
    const el = root.querySelector('.ln-res.active');
    if (el) el.scrollIntoView({ block: 'nearest' });
  }

  function openResult(i) {
    const r = search.results[i];
    if (!r) return;
    MK.send('launcher.openResult', { key: r.key });
    const q = root.querySelector('#lnQuery');
    q.value = '';
    search.q = '';
    showResults(false);
    q.blur();
  }

  function onSearchKey(e) {
    if (e.key === 'ArrowDown') { e.preventDefault(); search.active = Math.min(search.results.length - 1, search.active + 1); markActive(); }
    else if (e.key === 'ArrowUp') { e.preventDefault(); search.active = Math.max(0, search.active - 1); markActive(); }
    else if (e.key === 'Enter') { e.preventDefault(); openResult(search.active); }
    else if (e.key === 'Escape') { e.target.value = ''; search.q = ''; showResults(false); }
  }

  /* ---------- modals ---------- */

  function openModal(html) {
    const m = root.querySelector('#lnModal');
    m.innerHTML = html;
    m.classList.remove('hidden');
    MK.hydrate(m);
    return m;
  }

  function closeModal() {
    const m = root.querySelector('#lnModal');
    m.classList.add('hidden');
    m.innerHTML = '';
  }

  function askText(title, label, value) {
    return new Promise((resolve) => {
      const m = openModal(`
        <div class="modal-card ln-small-modal">
          <div class="modal-head"><h3>${esc(title)}</h3><button class="icon-btn" type="button" data-x>${MK.icon('x')}</button></div>
          <div class="modal-body"><label class="field"><span>${esc(label)}</span><input class="text-input" id="lnAsk" value="${esc(value)}" maxlength="40" /></label></div>
          <div class="modal-foot"><span></span><div class="modal-foot-right">
            <button class="btn btn-ghost" type="button" data-x>Cancel</button><button class="btn btn-primary" type="button" id="lnAskOk">Save</button></div></div>
        </div>`);
      const input = m.querySelector('#lnAsk');
      const done = (v) => { closeModal(); resolve(v); };
      m.querySelectorAll('[data-x]').forEach((b) => b.addEventListener('click', () => done(null)));
      m.querySelector('#lnAskOk').addEventListener('click', () => done(input.value.trim()));
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter') done(input.value.trim()); });
      setTimeout(() => { input.focus(); input.select(); }, 30);
    });
  }

  function confirmBox(title, text, okLabel) {
    return new Promise((resolve) => {
      const m = openModal(`
        <div class="modal-card ln-small-modal">
          <div class="modal-head"><h3>${esc(title)}</h3></div>
          <div class="modal-body"><p class="muted ln-confirm-text">${esc(text)}</p></div>
          <div class="modal-foot"><span></span><div class="modal-foot-right">
            <button class="btn btn-ghost" type="button" data-x>Cancel</button><button class="btn btn-primary ln-danger-btn" type="button" id="lnOk">${esc(okLabel)}</button></div></div>
        </div>`);
      m.querySelector('[data-x]').addEventListener('click', () => { closeModal(); resolve(false); });
      m.querySelector('#lnOk').addEventListener('click', () => { closeModal(); resolve(true); });
    });
  }

  let editor = null;
  function openEditor(item) {
    editor = item ? { ...item } : { id: null, type: 'app', name: '', target: '', args: '', groupId: groupById(filter) ? filter : '' };
    const m = openModal(`
      <div class="modal-card">
        <div class="modal-head">
          <div><h3>${item ? 'Edit favourite' : 'Add favourite'}</h3><p class="section-sub">Apps, websites, folders and files get their real icons.</p></div>
          <button class="icon-btn" type="button" data-x>${MK.icon('x')}</button>
        </div>
        <div class="modal-body">
          <div class="ln-type-tabs" id="lnTypeTabs">${TYPES.map((t) => `<button type="button" data-type="${t.id}">${MK.icon(t.icon)}${t.label}</button>`).join('')}</div>
          <label class="field"><span id="lnTargetLabel">Path</span>
            <div class="path-row"><input class="text-input" id="lnTarget" spellcheck="false" /><button class="btn btn-ghost" type="button" id="lnBrowse">${MK.icon('folder-open')}Browse\u2026</button></div>
            <p class="hint" id="lnTargetHint"></p>
          </label>
          <div class="grid-2">
            <label class="field"><span>Name</span><input class="text-input" id="lnName" maxlength="60" placeholder="Shown on the tile" /></label>
            <label class="field"><span>Group (optional)</span><select class="select" id="lnGroup"><option value="">No group</option>${data.groups.map((g) => `<option value="${esc(g.id)}">${esc(g.name)}</option>`).join('')}</select></label>
          </div>
          <label class="field" id="lnArgsField"><span>Arguments (optional)</span><input class="text-input" id="lnArgs" spellcheck="false" placeholder="--profile work" /></label>
        </div>
        <div class="modal-foot"><span class="hint">Tip: drag tiles to reorder them.</span><div class="modal-foot-right">
          <button class="btn btn-ghost" type="button" data-x>Cancel</button>
          <button class="btn btn-primary" type="button" id="lnSave">${MK.icon('check')}${item ? 'Save' : 'Add'}</button></div></div>
      </div>`);

    const target = m.querySelector('#lnTarget');
    const name = m.querySelector('#lnName');
    target.value = editor.target;
    name.value = editor.name;
    m.querySelector('#lnArgs').value = editor.args || '';
    m.querySelector('#lnGroup').value = editor.groupId || '';
    const setType = (type) => {
      editor.type = type;
      const t = TYPES.find((x) => x.id === type);
      m.querySelectorAll('[data-type]').forEach((b) => b.classList.toggle('active', b.dataset.type === type));
      m.querySelector('#lnTargetLabel').textContent = type === 'website' ? 'URL' : 'Path';
      target.placeholder = t.placeholder;
      m.querySelector('#lnTargetHint').textContent = t.hint;
      m.querySelector('#lnBrowse').classList.toggle('hidden', type === 'website');
      m.querySelector('#lnArgsField').classList.toggle('hidden', type !== 'app');
    };
    setType(editor.type);
    m.querySelectorAll('[data-type]').forEach((b) => b.addEventListener('click', () => setType(b.dataset.type)));
    m.querySelector('#lnBrowse').addEventListener('click', () => MK.send('launcher.browse', { kind: editor.type }));
    m.querySelectorAll('[data-x]').forEach((b) => b.addEventListener('click', () => { editor = null; closeModal(); }));
    const save = () => {
      const payload = {
        id: editor.id, type: editor.type, target: target.value.trim(), name: name.value.trim(),
        args: m.querySelector('#lnArgs').value.trim(), groupId: m.querySelector('#lnGroup').value
      };
      if (!payload.target) { MK.toast(editor.type === 'website' ? 'Enter a URL.' : 'Enter a path or use Browse.', 'error'); target.focus(); return; }
      MK.send(editor.id ? 'launcher.update' : 'launcher.add', payload);
      editor = null;
      closeModal();
    };
    m.querySelector('#lnSave').addEventListener('click', save);
    [target, name].forEach((i) => i.addEventListener('keydown', (e) => { if (e.key === 'Enter') save(); }));
    setTimeout(() => target.focus(), 30);
  }

  function openPicker() {
    picker.q = '';
    picker.groupId = groupById(filter) ? filter : '';
    const m = openModal(`
      <div class="modal-card ln-picker">
        <div class="modal-head">
          <div><h3>Add from installed apps</h3><p class="section-sub">Start Menu programs and Microsoft Store apps on this PC.</p></div>
          <button class="icon-btn" type="button" data-x>${MK.icon('x')}</button>
        </div>
        <div class="ln-picker-bar">
          <div class="ln-picker-search">${MK.icon('search')}<input class="text-input" id="lnPickQ" placeholder="Search installed apps" spellcheck="false" /></div>
          <select class="select" id="lnPickGroup"><option value="">Add without group</option>${data.groups.map((g) => `<option value="${esc(g.id)}">Add to ${esc(g.name)}</option>`).join('')}</select>
        </div>
        <div class="modal-body ln-picker-body"><div class="ln-pick-grid" id="lnPickGrid"></div></div>
      </div>`);
    m.querySelector('#lnPickGroup').value = picker.groupId;
    m.querySelector('#lnPickGroup').addEventListener('change', (e) => { picker.groupId = e.target.value; });
    m.querySelector('#lnPickQ').addEventListener('input', (e) => { picker.q = e.target.value; renderPicker(); });
    m.querySelector('[data-x]').addEventListener('click', closeModal);
    setTimeout(() => m.querySelector('#lnPickQ').focus(), 30);
    renderPicker();
    MK.send('launcher.apps');
  }

  function renderPicker() {
    const grid = root.querySelector('#lnPickGrid');
    if (!grid) return;
    if (!picker.ready) {
      grid.innerHTML = '<div class="ln-pick-loading"><span class="spinner"></span>Finding installed apps\u2026</div>';
      return;
    }
    const q = picker.q.trim().toLowerCase();
    const apps = picker.apps.filter((a) => !q || a.name.toLowerCase().includes(q));
    const added = new Set(data.items.map((i) => i.name.toLowerCase()));
    grid.innerHTML = apps.length ? apps.slice(0, 300).map((a) => `
      <button type="button" class="ln-pick ${added.has(a.name.toLowerCase()) ? 'added' : ''}" data-key="${esc(a.key)}" title="${esc(a.detail)}">
        ${iconHtml(a.iconUrl, 'app-window', 'ln-row-ic')}
        <span class="list-main"><strong>${esc(a.name)}</strong><span>${a.kind === 'store' ? 'Store app' : esc(a.detail)}</span></span>
        <span class="ln-pick-add">${MK.icon(added.has(a.name.toLowerCase()) ? 'check' : 'plus')}</span>
      </button>`).join('') : '<div class="list-empty">No apps match.</div>';
    grid.querySelectorAll('.ln-pick').forEach((b) => b.addEventListener('click', () => {
      MK.send('launcher.addApp', { key: b.dataset.key, groupId: picker.groupId });
      b.classList.add('added');
      b.querySelector('.ln-pick-add').innerHTML = MK.icon('check');
    }));
  }

  /* ---------- host messages ---------- */

  MK.on('launcher.state', (p) => {
    data = Object.assign({ items: [], groups: [], recent: [], hotkey: {}, catalog: {} }, p);
    render();
    if (root && root.querySelector('#lnPickGrid')) renderPicker();
  });

  MK.on('launcher.results', (p) => {
    if (p.seq !== search.seq || !root) return;
    search.results = p.results || [];
    search.active = 0;
    renderResults();
  });

  MK.on('launcher.apps', (p) => {
    picker.ready = Boolean(p.ready);
    picker.apps = p.apps || [];
    renderPicker();
  });

  MK.on('launcher.appIcons', (map) => {
    picker.apps.forEach((a) => { if (map[a.key]) a.iconUrl = map[a.key]; });
    renderPicker();
  });

  MK.on('launcher.browsed', (p) => {
    const m = root && root.querySelector('#lnModal');
    if (!editor || !m) return;
    m.querySelector('#lnTarget').value = p.path;
    const name = m.querySelector('#lnName');
    if (!name.value.trim()) name.value = p.name || '';
  });

  // Bindings changed (shortcut editor saved): refresh the key badges.
  MK.on('state', () => { if (root) { renderGrid(); renderGroups(); renderFilter(); } });

  MK.registerView({
    id: 'launcher',
    title: 'Launcher',
    subtitle: 'Your home screen: favourites, groups and quick search',
    icon: 'rocket',
    order: 10,
    mount,
    onShow() { MK.send('launcher.get'); }
  });
  MK.send('launcher.get');
})();
