/* Clipboard view: searchable history (text, links, images, files), pinned entries, snippets bindable to keys,
   quick-popup hotkey and privacy settings. Host module: Modules/Clipboard/ClipboardModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  if (!MK) return;
  const esc = MK.escapeHtml;
  const icon = (name) => MK.icon(name);

  const KIND = {
    text: { label: 'Text', icon: 'text-align-left' },
    link: { label: 'Link', icon: 'link' },
    image: { label: 'Image', icon: 'image' },
    files: { label: 'Files', icon: 'folder' }
  };
  const FILTERS = [['all', 'All'], ['text', 'Text'], ['link', 'Links'], ['image', 'Images'], ['files', 'Files'], ['pinned', 'Pinned']];

  let root = null;
  let items = [];
  let snippets = [];
  let state = { settings: null, hotkey: {}, loaded: false };
  let filter = 'all';
  let query = '';
  let editing = null; // snippet being edited: { id, name, text } or null
  let tick = 0;
  const $ = (sel) => (root ? root.querySelector(sel) : null);

  /* ---------- helpers ---------- */
  function ago(iso) {
    const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
    if (s < 45) return 'just now';
    if (s < 3600) return `${Math.max(1, Math.floor(s / 60))} min ago`;
    if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
    const d = Math.floor(s / 86400);
    return d === 1 ? 'yesterday' : `${d} days ago`;
  }

  function preview(item) {
    if (item.kind === 'image') return `Image ${item.width} x ${item.height}`;
    if (item.kind === 'files') {
      const f = item.files || [];
      const base = (p) => String(p).replace(/[\\/]+$/, '').split(/[\\/]/).pop();
      if (!f.length) return 'Files';
      return f.length === 1 && item.fileCount === 1 ? base(f[0]) : `${base(f[0])} and ${item.fileCount - 1} more`;
    }
    return String(item.text || '').trim();
  }

  function matches(item) {
    if (filter === 'pinned' && !item.pinned) return false;
    if (filter !== 'all' && filter !== 'pinned' && item.kind !== filter) return false;
    if (!query) return true;
    const q = query.toLowerCase();
    return (item.text || '').toLowerCase().includes(q)
      || (item.files || []).some((f) => String(f).toLowerCase().includes(q))
      || (item.sourceApp || '').toLowerCase().includes(q);
  }

  /* ---------- markup ---------- */
  function markup() {
    return `
      <div id="clipNotices"></div>
      <div class="clip-toolbar">
        <label class="clip-search">
          ${icon('magnifying-glass')}
          <input class="input" id="clipSearch" type="search" placeholder="Search history" autocomplete="off" spellcheck="false" />
        </label>
        <div class="segmented" id="clipFilters" role="tablist">
          ${FILTERS.map(([id, label]) => `<button type="button" data-filter="${id}" class="${id === filter ? 'active' : ''}">${label}</button>`).join('')}
        </div>
        <div class="clip-toolbar-right">
          <label class="clip-pause" title="Stop recording new copies">
            <span>Pause history</span>
            <label class="switch"><input type="checkbox" id="clipPause" /><span class="slider"></span></label>
          </label>
          <button class="btn" type="button" id="clipPopupBtn"><i data-icon="app-window"></i>Quick popup</button>
          <button class="btn btn-danger" type="button" id="clipClearBtn"><i data-icon="trash"></i>Clear</button>
        </div>
      </div>

      <div class="clip-grid">
        <section class="card clip-history">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon"><i data-icon="clipboard"></i></span>
              <div><h3>History</h3><p id="clipCount">Loading...</p></div>
            </div>
          </div>
          <div class="clip-list" id="clipList"></div>
        </section>

        <div class="clip-side">
          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="push-pin"></i></span>
                <div><h3>Snippets</h3><p>Reusable text you can paste with a macro key.</p></div>
              </div>
              <div class="card-actions"><button class="btn btn-sm" type="button" id="clipNewSnippet"><i data-icon="plus"></i>New</button></div>
            </div>
            <div class="card-body clip-snippets" id="clipSnippets"></div>
          </section>

          <section class="card">
            <div class="card-head">
              <div class="card-title">
                <span class="card-icon"><i data-icon="gear"></i></span>
                <div><h3>Settings</h3><p>Popup shortcut, what is recorded and what is skipped.</p></div>
              </div>
            </div>
            <div class="card-body clip-settings" id="clipSettings"></div>
          </section>
        </div>
      </div>`;
  }

  /* ---------- render: history ---------- */
  function renderList() {
    const list = $('#clipList');
    if (!list) return;
    const shown = items.filter(matches);
    const pinned = items.filter((i) => i.pinned).length;
    $('#clipCount').textContent = state.loaded || items.length
      ? `${items.length} entr${items.length === 1 ? 'y' : 'ies'}${pinned ? ` · ${pinned} pinned` : ''} · keeps the last ${state.settings ? state.settings.maxEntries : 200}`
      : 'Loading...';
    if (!shown.length) {
      list.innerHTML = items.length
        ? `<div class="empty-state small clip-empty"><div class="empty-art">${icon('magnifying-glass')}</div><h4>Nothing matches</h4><p>Try another search or filter.</p></div>`
        : `<div class="empty-state small clip-empty"><div class="empty-art">${icon('clipboard')}</div><h4>Nothing copied yet</h4><p>Copy text, a link, an image or files and it shows up here. Passwords from password managers are never recorded.</p></div>`;
      return;
    }
    list.innerHTML = shown.map(row).join('');
  }

  function row(item) {
    const kind = KIND[item.kind] || KIND.text;
    const lead = item.kind === 'image' && item.thumb
      ? `<span class="clip-thumb"><img src="${esc(item.thumb)}" alt="" /></span>`
      : `<span class="list-icon clip-kind">${icon(kind.icon)}</span>`;
    const source = item.sourceApp
      ? `<span class="clip-source">${item.icon ? `<img src="${esc(item.icon)}" alt="" />` : ''}${esc(item.sourceApp)}</span>`
      : '';
    const textual = item.kind === 'text' || item.kind === 'link' || item.kind === 'files';
    const extra = item.kind === 'text' && item.length > 80 ? `<span>${item.length.toLocaleString()} chars</span>` : '';
    return `
      <div class="clip-row${item.pinned ? ' pinned' : ''}" data-id="${esc(item.id)}" tabindex="0" title="Click to copy">
        ${lead}
        <div class="clip-main">
          <div class="clip-text ${item.kind === 'link' ? 'is-link' : ''}">${esc(preview(item).slice(0, 600))}</div>
          <div class="clip-meta">
            <span class="badge outline">${kind.label}</span>
            ${source}
            <span data-time="${esc(item.time)}">${ago(item.time)}</span>
            ${extra}
          </div>
        </div>
        <div class="clip-actions">
          <button class="icon-btn ghost" type="button" data-act="copy" title="Copy">${icon('copy')}</button>
          ${textual ? `<button class="icon-btn ghost" type="button" data-act="plain" title="Copy as plain text">${icon('text-align-left')}</button>` : ''}
          ${item.kind === 'text' || item.kind === 'link' ? `<button class="icon-btn ghost" type="button" data-act="snippet" title="Save as snippet">${icon('floppy-disk')}</button>` : ''}
          <button class="icon-btn ghost ${item.pinned ? 'clip-on' : ''}" type="button" data-act="pin" title="${item.pinned ? 'Unpin' : 'Pin (kept when clearing)'}">${icon('push-pin')}</button>
          <button class="icon-btn ghost danger" type="button" data-act="delete" title="Delete">${icon('trash')}</button>
        </div>
      </div>`;
  }

  function refreshTimes() {
    if (!root) return;
    root.querySelectorAll('[data-time]').forEach((el) => { el.textContent = ago(el.dataset.time); });
  }

  /* ---------- render: snippets ---------- */
  function renderSnippets() {
    const host = $('#clipSnippets');
    if (!host) return;
    const form = editing ? `
      <div class="clip-snippet-form">
        <label class="field"><span>Name</span><input class="input" id="clipSnipName" maxlength="80" placeholder="e.g. Home address" value="${esc(editing.name || '')}" /></label>
        <label class="field"><span>Text</span><textarea class="input" id="clipSnipText" rows="4" placeholder="The text to paste">${esc(editing.text || '')}</textarea></label>
        <div class="row clip-form-buttons">
          <button class="btn btn-sm" type="button" id="clipSnipCancel">Cancel</button>
          <button class="btn btn-primary btn-sm" type="button" id="clipSnipSave"><i data-icon="check"></i>Save snippet</button>
        </div>
      </div>` : '';
    const list = snippets.length ? `<div class="clip-snippet-list">${snippets.map(snippetRow).join('')}</div>`
      : (editing ? '' : `<div class="clip-hint">No snippets yet. Create one, or save any text entry with ${icon('floppy-disk')}.</div>`);
    host.innerHTML = form + list;
    MK.hydrate(host);
    if (editing) setTimeout(() => { const n = $('#clipSnipName'); if (n && !n.value) n.focus(); }, 0);
  }

  function snippetRow(s) {
    const binds = MK.bindingsFor ? MK.bindingsFor('clipboard.paste', s.id) : [];
    const bound = binds.length ? `<span class="chip accent">${icon('keyboard')}${esc(MK.describeBinding(binds[0]))}</span>` : '';
    return `
      <div class="clip-snippet" data-sid="${esc(s.id)}">
        <div class="clip-snippet-main">
          <strong>${esc(s.name)}</strong>
          <span>${esc(String(s.text).replace(/\s+/g, ' ').slice(0, 120))}</span>
          ${bound}
        </div>
        <div class="clip-actions">
          <button class="icon-btn ghost" type="button" data-sact="copy" title="Copy">${icon('copy')}</button>
          <button class="icon-btn ghost" type="button" data-sact="bind" title="Bind to key">${icon('keyboard')}</button>
          <button class="icon-btn ghost" type="button" data-sact="edit" title="Edit">${icon('pencil-simple')}</button>
          <button class="icon-btn ghost danger" type="button" data-sact="delete" title="Delete">${icon('trash')}</button>
        </div>
      </div>`;
  }

  /* ---------- render: settings + notices ---------- */
  function renderSettings() {
    const host = $('#clipSettings');
    const s = state.settings;
    if (!host || !s) return;
    if (host.contains(document.activeElement) && host.dataset.ready) { renderHotkeyStatus(); return; }
    host.dataset.ready = '1';
    host.innerHTML = `
      <div class="setting-row">
        <div><strong>Quick popup shortcut</strong><span>Opens a small list near the pointer. Enter pastes into the app you were in.</span></div>
        <label class="switch"><input type="checkbox" data-set="hotkeyEnabled" ${s.hotkeyEnabled ? 'checked' : ''} /><span class="slider"></span></label>
      </div>
      <div class="clip-hotkey-row">
        <input class="input mono" id="clipHotkey" value="${esc(s.hotkey)}" placeholder="Ctrl+Shift+V" spellcheck="false" />
        <button class="btn btn-sm" type="button" id="clipRecordKey"><i data-icon="keyboard"></i>Record</button>
      </div>
      <div id="clipHotkeyStatus"></div>
      <div class="setting-row">
        <div><strong>Restore clipboard after pasting</strong><span>Snippets and the popup put back what you had copied about half a second later.</span></div>
        <label class="switch"><input type="checkbox" data-set="restoreAfterPaste" ${s.restoreAfterPaste ? 'checked' : ''} /><span class="slider"></span></label>
      </div>
      <div class="setting-row">
        <div><strong>Record images</strong><span>Stored as PNG, scaled down to at most <input class="input clip-num" type="number" min="1" max="64" data-num="maxImageMB" value="${s.maxImageMB}" /> MB.</span></div>
        <label class="switch"><input type="checkbox" data-set="captureImages" ${s.captureImages ? 'checked' : ''} /><span class="slider"></span></label>
      </div>
      <div class="setting-row">
        <div><strong>Record copied files</strong><span>Keeps the list of paths, not the files.</span></div>
        <label class="switch"><input type="checkbox" data-set="captureFiles" ${s.captureFiles ? 'checked' : ''} /><span class="slider"></span></label>
      </div>
      <div class="setting-row">
        <div><strong>History size</strong><span>Older entries are dropped. Pinned ones are always kept.</span></div>
        <input class="input clip-num" type="number" min="10" max="5000" step="10" data-num="maxEntries" value="${s.maxEntries}" />
      </div>
      <label class="field clip-ignore">
        <span>Never record copies from these apps</span>
        <textarea class="input" id="clipIgnore" rows="3" spellcheck="false" placeholder="KeePass, 1Password">${esc((s.ignoreApps || []).join(', '))}</textarea>
        <span class="hint">Process names, separated by commas. Content that password managers mark as private is skipped anyway.</span>
      </label>
      <p class="clip-hint">History is encrypted with your Windows account (DPAPI) and never leaves this PC.</p>`;
    MK.hydrate(host);
    renderHotkeyStatus();
  }

  function renderHotkeyStatus() {
    const el = $('#clipHotkeyStatus');
    if (!el || !state.settings) return;
    const hk = state.hotkey || {};
    if (!state.settings.hotkeyEnabled) el.innerHTML = '<div class="status-line">Shortcut off. The popup is still available as a macro-key action.</div>';
    else if (hk.error) el.innerHTML = `<div class="status-line err">${esc(hk.error)}</div>`;
    else if (hk.current) el.innerHTML = `<div class="status-line ok">Active: ${esc(hk.current)}. Note: apps that use the same keys (for example paste as plain text in browsers) won't receive them while it is set.</div>`;
    else el.innerHTML = '';
  }

  function renderNotices() {
    const host = $('#clipNotices');
    if (!host || !state.settings) return;
    $('#clipPause').checked = !!state.settings.paused;
    host.innerHTML = state.settings.paused
      ? `<div class="notice warn clip-notice">${icon('pause')}<span><b>History is paused.</b> New copies are not recorded until you turn it back on.</span></div>`
      : '';
  }

  function render() {
    renderNotices();
    renderList();
    renderSnippets();
    renderSettings();
  }

  /* ---------- settings save ---------- */
  function collectSettings() {
    const s = Object.assign({}, state.settings);
    root.querySelectorAll('#clipSettings [data-set]').forEach((el) => { s[el.dataset.set] = el.checked; });
    root.querySelectorAll('#clipSettings [data-num]').forEach((el) => { const v = parseInt(el.value, 10); if (!Number.isNaN(v)) s[el.dataset.num] = v; });
    s.hotkey = $('#clipHotkey').value.trim();
    s.ignoreApps = $('#clipIgnore').value.split(/[,\n]/).map((x) => x.trim()).filter(Boolean);
    return s;
  }

  function saveSettings() {
    if (!state.settings) return;
    MK.send('clipboard.saveSettings', collectSettings());
  }

  let recording = false;
  function recordKey(event) {
    if (!recording) return;
    event.preventDefault();
    event.stopPropagation();
    if (event.key === 'Escape') { stopRecording(); return; }
    if (['Control', 'Shift', 'Alt', 'Meta'].includes(event.key)) return;
    const parts = [];
    if (event.ctrlKey) parts.push('Ctrl');
    if (event.altKey) parts.push('Alt');
    if (event.shiftKey) parts.push('Shift');
    if (event.metaKey) parts.push('Win');
    let key = event.code.startsWith('Key') ? event.code.slice(3) : event.code.startsWith('Digit') ? event.code.slice(5) : event.key.length === 1 ? event.key.toUpperCase() : event.key;
    if (key === ' ') key = 'Space';
    parts.push(key);
    $('#clipHotkey').value = parts.join('+');
    stopRecording();
    saveSettings();
  }

  function stopRecording() {
    recording = false;
    document.removeEventListener('keydown', recordKey, true);
    const b = $('#clipRecordKey');
    if (b) b.innerHTML = `${icon('keyboard')}Record`;
  }

  /* ---------- events ---------- */
  function wire() {
    $('#clipSearch').addEventListener('input', (e) => { query = e.target.value.trim(); renderList(); });
    $('#clipFilters').addEventListener('click', (e) => {
      const b = e.target.closest('button[data-filter]');
      if (!b) return;
      filter = b.dataset.filter;
      root.querySelectorAll('#clipFilters button').forEach((x) => x.classList.toggle('active', x === b));
      renderList();
    });
    $('#clipPause').addEventListener('change', (e) => MK.send('clipboard.pause', { on: e.target.checked }));
    $('#clipPopupBtn').addEventListener('click', () => MK.send('clipboard.openPopup', {}));
    $('#clipClearBtn').addEventListener('click', () => {
      const n = items.filter((i) => !i.pinned).length;
      if (!n) { MK.toast('Nothing to clear.', 'info'); return; }
      if (confirm(`Clear ${n} entr${n === 1 ? 'y' : 'ies'}? Pinned entries are kept.`)) MK.send('clipboard.clear', {});
    });

    const list = $('#clipList');
    list.addEventListener('click', (e) => {
      const rowEl = e.target.closest('.clip-row');
      if (!rowEl) return;
      const id = rowEl.dataset.id;
      const act = e.target.closest('[data-act]');
      const item = items.find((i) => i.id === id);
      if (!act) { MK.send('clipboard.copy', { id }); return; }
      switch (act.dataset.act) {
        case 'copy': MK.send('clipboard.copy', { id }); break;
        case 'plain': MK.send('clipboard.copy', { id, plain: true }); break;
        case 'pin': MK.send('clipboard.pin', { id, on: !(item && item.pinned) }); break;
        case 'snippet': MK.send('clipboard.snippetFromEntry', { id }); break;
        case 'delete': MK.send('clipboard.delete', { id }); break;
      }
    });
    list.addEventListener('keydown', (e) => {
      if (e.key === 'Enter' && e.target.classList.contains('clip-row')) MK.send('clipboard.copy', { id: e.target.dataset.id });
    });

    $('#clipNewSnippet').addEventListener('click', () => { editing = { id: '', name: '', text: '' }; renderSnippets(); });
    $('#clipSnippets').addEventListener('click', (e) => {
      if (e.target.closest('#clipSnipCancel')) { editing = null; renderSnippets(); return; }
      if (e.target.closest('#clipSnipSave')) {
        const name = $('#clipSnipName').value.trim();
        const text = $('#clipSnipText').value;
        if (!name || !text) { MK.toast('Give the snippet a name and some text.', 'error'); return; }
        MK.send('clipboard.snippetSave', { id: editing.id || '', name, text });
        editing = null;
        return;
      }
      const act = e.target.closest('[data-sact]');
      const sEl = e.target.closest('[data-sid]');
      if (!act || !sEl) return;
      const s = snippets.find((x) => x.id === sEl.dataset.sid);
      if (!s) return;
      switch (act.dataset.sact) {
        case 'copy': MK.send('clipboard.snippetCopy', { id: s.id }); break;
        case 'bind': MK.bindKey({ type: 'clipboard.paste', target: s.id, label: 'Paste: ' + s.name, name: s.name }); break;
        case 'edit': editing = { id: s.id, name: s.name, text: s.text }; renderSnippets(); break;
        case 'delete': if (confirm(`Delete the snippet "${s.name}"?`)) MK.send('clipboard.snippetDelete', { id: s.id }); break;
      }
    });

    const settings = $('#clipSettings');
    settings.addEventListener('change', (e) => {
      if (e.target.matches('[data-set], [data-num], #clipHotkey, #clipIgnore')) saveSettings();
    });
    settings.addEventListener('click', (e) => {
      if (!e.target.closest('#clipRecordKey')) return;
      if (recording) { stopRecording(); return; }
      recording = true;
      e.target.closest('#clipRecordKey').textContent = 'Press keys...';
      document.addEventListener('keydown', recordKey, true);
    });
  }

  /* ---------- macro actions + search ---------- */
  function registerActions() {
    MK.registerActions([
      { type: 'clipboard.popup', target: 'popup', label: 'Clipboard popup', icon: 'clipboard', group: 'Clipboard', description: 'Open the quick clipboard list near the pointer' },
      { type: 'clipboard.plain', target: 'plain', label: 'Paste as plain text', icon: 'text-align-left', group: 'Clipboard', description: 'Paste the clipboard without formatting' },
      { type: 'clipboard.pause', target: 'toggle', label: 'Pause or resume history', icon: 'pause', group: 'Clipboard' },
      { type: 'clipboard.paste', target: '', label: 'Paste snippet', icon: 'push-pin', group: 'Clipboard', matchAnyTarget: true, hidden: true }
    ]);
  }

  let registeredSnippets = [];
  function registerSnippetActions() {
    const ids = snippets.map((s) => s.id);
    const gone = registeredSnippets.filter((id) => !ids.includes(id));
    if (gone.length) MK.unregisterActions('clipboard.paste', gone);
    MK.registerActions(snippets.map((s) => ({ type: 'clipboard.paste', target: s.id, label: 'Paste: ' + s.name, icon: 'push-pin', group: 'Clipboard snippets' })));
    registeredSnippets = ids;
    registerSearch();
  }

  function registerSearch() {
    if (typeof MK.registerSearch !== 'function') return;
    try {
      if (typeof MK.unregisterSearch === 'function') MK.unregisterSearch('clipboard.*');
      MK.registerSearch([
        { id: 'clipboard.open', title: 'Clipboard history', subtitle: 'Search what you copied', keywords: 'copy paste history', icon: 'clipboard', view: 'clipboard', section: 'Clipboard' },
        { id: 'clipboard.popup', title: 'Clipboard quick popup', subtitle: 'Paste something from your history', keywords: 'paste', icon: 'app-window', section: 'Clipboard', run: () => MK.send('clipboard.openPopup', {}) },
        ...snippets.map((sn) => ({ id: 'clipboard.snippet.' + sn.id, title: 'Copy snippet: ' + sn.name, subtitle: String(sn.text).replace(/\s+/g, ' ').slice(0, 60), keywords: 'snippet text', icon: 'push-pin', section: 'Clipboard', run: () => MK.send('clipboard.snippetCopy', { id: sn.id }) }))
      ]);
    } catch (err) { /* The palette is optional; the view still works. */ }
  }

  /* ---------- host messages ---------- */
  MK.on('clipboard.state', (p) => {
    state = Object.assign(state, p);
    if (!root) return;
    renderNotices();
    renderSettings();
    renderList();
  });
  MK.on('clipboard.items', (p) => {
    items = p.items || [];
    snippets = p.snippets || [];
    if (state.settings && p.max) state.settings.maxEntries = p.max;
    registerSnippetActions();
    if (!root) return;
    renderList();
    renderSnippets();
  });

  MK.registerView({
    id: 'clipboard',
    title: 'Clipboard',
    subtitle: 'History, pinned snippets and a quick paste popup',
    icon: 'clipboard',
    order: 12,
    mount(el) {
      root = el;
      el.innerHTML = markup();
      wire();
      render();
      MK.send('clipboard.get', {});
    },
    onShow() {
      MK.send('clipboard.watch', { on: true });
      clearInterval(tick);
      tick = setInterval(refreshTimes, 30000);
    },
    onHide() {
      MK.send('clipboard.watch', { on: false });
      clearInterval(tick);
      stopRecording();
    }
  });

  registerActions();
  registerSearch();
  if (typeof MK.onTheme === 'function') MK.onTheme(({ theme }) => MK.send('clipboard.theme', { theme }));
})();
