/* Files & downloads view: disk space map (treemap), duplicate finder and download manager.
   Host module: Modules/Files/FilesModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;
  const fmt = (b) => MK.formatBytes(b);


  // File-type colours: the chart tokens plus neutral tints, so they follow the light and dark themes.
  const mix = (v, pct) => `color-mix(in srgb, var(${v}) ${pct}%, var(--surface-1))`;
  const CATS = [
    { name: 'Video', color: 'var(--chart-1)' },
    { name: 'Audio', color: mix('--chart-1', 62) },
    { name: 'Images', color: mix('--chart-1', 34) },
    { name: 'Documents', color: 'var(--chart-2)' },
    { name: 'Archives', color: mix('--chart-2', 55) },
    { name: 'Apps & system', color: 'var(--chart-3)' },
    { name: 'Code & data', color: mix('--chart-3', 50) },
    { name: 'Other', color: 'var(--surface-3)' }
  ];
  const catColor = (c) => (CATS[c] || CATS[7]).color;

  const st = {
    tab: 'map',
    visible: false,
    settings: {},
    drives: [],
    scanPath: '',
    progress: null,
    scan: null,
    node: null,
    selected: null,
    dup: { folders: [], running: false, progress: null, result: null, groups: [], selected: new Set(), shown: 60, keepFolder: '' },
    dl: { items: [], afterAll: 'none', folder: '' }
  };
  let root = null;
  let tiles = []; // Treemap hit-test list, last drawn first.
  const STATUS = {
    queued: ['Queued', ''], scheduled: ['Scheduled', 'accent'], downloading: ['Downloading', 'accent'], paused: ['Paused', 'warn'],
    verifying: ['Verifying', 'accent'], done: ['Done', 'ok'], error: ['Failed', 'bad']
  };

  /* ---------- helpers ---------- */

  function fmtDate(ms) {
    if (!ms) return '';
    const d = new Date(ms);
    return d.toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }) + ' ' + d.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });
  }

  function fmtDuration(sec) {
    if (sec == null || !isFinite(sec)) return '';
    sec = Math.max(0, Math.round(sec));
    if (sec < 60) return sec + ' s';
    if (sec < 3600) return Math.floor(sec / 60) + ' min ' + (sec % 60) + ' s';
    return Math.floor(sec / 3600) + ' h ' + Math.floor((sec % 3600) / 60) + ' min';
  }

  const baseName = (p) => String(p || '').replace(/[\\/]+$/, '').split(/[\\/]/).pop();
  const dirName = (p) => { const s = String(p || '').replace(/[\\/]+$/, ''); const i = s.lastIndexOf('\\'); return i > 0 ? s.slice(0, i) : s; };

  /** A small confirmation dialog. Resolves true when confirmed. */
  function confirmBox({ title, body, ok = 'Confirm', danger = false, icon = 'triangle-alert' }) {
    return new Promise((resolve) => {
      const overlay = document.createElement('div');
      overlay.className = 'overlay fl-confirm';
      overlay.innerHTML = `
        <div class="modal-card fl-confirm-card" role="dialog" aria-modal="true">
          <div class="fl-confirm-head">
            <div class="fl-confirm-icon ${danger ? 'danger' : ''}">${MK.icon(icon)}</div>
            <div><h3>${esc(title)}</h3></div>
          </div>
          <div class="fl-confirm-body">${body}</div>
          <div class="modal-foot"><span></span><div class="modal-foot-right">
            <button class="btn btn-ghost" data-act="cancel" type="button">Cancel</button>
            <button class="btn ${danger ? 'btn-danger-solid' : 'btn-primary'}" data-act="ok" type="button">${esc(ok)}</button>
          </div></div>
        </div>`;
      const done = (v) => { overlay.remove(); document.removeEventListener('keydown', onKey, true); resolve(v); };
      const onKey = (e) => { if (e.key === 'Escape') { e.stopPropagation(); done(false); } };
      overlay.addEventListener('mousedown', (e) => { if (e.target === overlay) done(false); });
      overlay.querySelector('[data-act="cancel"]').addEventListener('click', () => done(false));
      overlay.querySelector('[data-act="ok"]').addEventListener('click', () => done(true));
      document.addEventListener('keydown', onKey, true);
      document.body.appendChild(overlay);
      overlay.querySelector('[data-act="cancel"]').focus();
    });
  }

  /* ---------- view ---------- */

  MK.registerView({
    id: 'files',
    title: 'Files & downloads',
    subtitle: 'See what fills your drives, remove duplicate files and manage downloads',
    icon: 'hard-drive',
    order: 75,
    mount(el) {
      root = el;
      el.innerHTML = `
        <div class="fl-tabbar row-between">
          <div class="tabs-inline fl-tabs">
            <button type="button" data-tab="map" class="active">${MK.icon('layout-grid')}Space map</button>
            <button type="button" data-tab="dup">${MK.icon('copy')}Duplicates</button>
            <button type="button" data-tab="dl">${MK.icon('download')}Downloads<span class="fl-tab-count hidden" id="flDlCount"></span></button>
          </div>
        </div>

        <div data-pane="map">
          <div class="card fl-scan-card">
            <div class="card-body">
              <div class="fl-drives" id="flDrives"></div>
              <div class="fl-scan-row">
                <div class="fl-scan-target" id="flScanTarget"></div>
                <div class="row">
                  <button class="btn btn-ghost" id="flPickScan" type="button">${MK.icon('folder-open')}Choose folder</button>
                  <button class="btn btn-primary" id="flScanBtn" type="button">${MK.icon('scan-search')}Scan</button>
                </div>
              </div>
              <div class="fl-progress hidden" id="flScanProgress"></div>
              <div class="fl-scan-summary" id="flScanSummary"></div>
            </div>
          </div>

          <div class="card fl-map-card">
            <div class="card-head fl-map-head">
              <div class="fl-crumbs" id="flCrumbs"></div>
              <div class="fl-legend" id="flLegend"></div>
            </div>
            <div class="fl-map-wrap">
              <svg class="fl-map" id="flMap" xmlns="http://www.w3.org/2000/svg"></svg>
              <div class="fl-map-empty" id="flMapEmpty">
                <div class="empty-art">${MK.icon('layout-grid')}</div>
                <h4>No scan yet</h4>
                <p>Pick a drive or folder and press <b>Scan</b>. Scanning only reads folder listings; nothing is changed.</p>
              </div>
              <div class="fl-tip hidden" id="flTip"></div>
            </div>
            <div class="fl-selbar" id="flSelBar"></div>
          </div>

          <div class="fl-side grid-3">
            <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('folder')}</div><div><h3>Biggest folders</h3><p>Below the current folder</p></div></div></div><div class="fl-list" id="flBigFolders"></div></div>
            <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('file')}</div><div><h3>Biggest files</h3><p>Below the current folder</p></div></div></div><div class="fl-list" id="flBigFiles"></div></div>
            <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('layout-grid')}</div><div><h3>Size by type</h3><p id="flTypeSub">Current folder</p></div></div></div><div class="card-body fl-types" id="flTypes"></div></div>
          </div>
        </div>

        <div data-pane="dup" class="hidden">
          <div class="card">
            <div class="card-head">
              <div class="card-title"><div class="card-icon">${MK.icon('copy')}</div><div><h3>Find duplicate files</h3><p>Matches by size, then a quick hash of the first and last 64 KB, then a full SHA-256.</p></div></div>
            </div>
            <div class="card-body stack">
              <div class="field"><span>Folders to search</span>
                <div class="fl-folder-chips" id="flDupFolders"></div>
              </div>
              <div class="fl-dup-opts">
                <label class="field"><span>Minimum size</span>
                  <select class="select" id="flDupMin">
                    <option value="1">Any size</option><option value="102400">100 KB</option><option value="1048576">1 MB</option>
                    <option value="10485760">10 MB</option><option value="104857600">100 MB</option><option value="1073741824">1 GB</option>
                  </select></label>
                <label class="field"><span>File types</span>
                  <select class="select" id="flDupKind">
                    <option value="all">All files</option><option value="images">Images</option><option value="video">Video</option>
                    <option value="audio">Audio</option><option value="documents">Documents</option><option value="archives">Archives and disk images</option>
                  </select></label>
                <label class="field"><span>Only extensions (optional)</span><input class="text-input" id="flDupExt" placeholder="e.g. jpg, mp4, zip" spellcheck="false"></label>
                <label class="fl-check-field"><span class="switch"><input type="checkbox" id="flDupHidden"><span class="slider"></span></span><span>Include hidden and system files</span></label>
              </div>
              <div class="row-between">
                <div class="fl-progress-inline" id="flDupProgress"></div>
                <div class="row">
                  <button class="btn btn-ghost hidden" id="flDupCancel" type="button">${MK.icon('x')}Cancel</button>
                  <button class="btn btn-primary" id="flDupStart" type="button">${MK.icon('scan-search')}Find duplicates</button>
                </div>
              </div>
            </div>
          </div>
          <div id="flDupResults"></div>
        </div>

        <div data-pane="dl" class="hidden">
          <div class="fl-dl-top">
            <div class="card">
              <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('download')}</div><div><h3>Add downloads</h3><p>One link per line. Large files download in parallel segments when the server allows it.</p></div></div></div>
              <div class="card-body stack">
                <textarea class="text-input fl-urls" id="flDlUrls" rows="3" placeholder="https://example.com/file.zip" spellcheck="false"></textarea>
                <div class="fl-dl-opts">
                  <label class="field"><span>Save to</span>
                    <div class="path-row"><div class="text-input fl-path" id="flDlFolder"></div><button class="btn btn-ghost small" id="flDlPick" type="button">${MK.icon('folder-open')}Change</button></div></label>
                  <label class="field"><span>SHA-256 to verify (optional)</span><input class="text-input mono" id="flDlSha" placeholder="64 hex characters" spellcheck="false"></label>
                  <label class="field"><span>Start at (optional)</span>
                    <div class="path-row"><input class="text-input" type="datetime-local" id="flDlAt"><button class="btn btn-ghost small" id="flDlTonight" type="button">${MK.icon('moon')}Tonight</button></div></label>
                </div>
                <div class="row-between">
                  <p class="hint">Downloads are saved with the Mark of the Web, like a browser does.</p>
                  <button class="btn btn-primary" id="flDlAdd" type="button">${MK.icon('plus')}Add</button>
                </div>
              </div>
            </div>
            <div class="card">
              <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('sliders')}</div><div><h3>Options</h3><p>Apply to every download</p></div></div></div>
              <div class="card-body stack">
                <label class="field"><span>Connections per file</span>
                  <select class="select" id="flDlSeg">${[1, 2, 4, 6, 8, 12, 16].map((n) => `<option value="${n}">${n}</option>`).join('')}</select></label>
                <label class="field"><span>Speed limit</span>
                  <select class="select" id="flDlLimit">
                    <option value="0">Unlimited</option><option value="256">256 KB/s</option><option value="512">512 KB/s</option><option value="1024">1 MB/s</option>
                    <option value="2048">2 MB/s</option><option value="5120">5 MB/s</option><option value="10240">10 MB/s</option><option value="25600">25 MB/s</option>
                  </select></label>
                <label class="field"><span>When all downloads finish</span>
                  <select class="select" id="flDlAfter"><option value="none">Do nothing</option><option value="sleep">Sleep</option><option value="shutdown">Shut down</option></select></label>
                <p class="hint" id="flDlAfterHint">Runs once, with a 60 second warning, then resets to "Do nothing".</p>
              </div>
            </div>
          </div>
          <div class="section-head fl-dl-head">
            <div><h3>Queue</h3><p class="section-sub" id="flDlSummary"></p></div>
            <div class="row">
              <button class="btn btn-ghost small" id="flDlPauseAll" type="button">${MK.icon('pause')}Pause all</button>
              <button class="btn btn-ghost small" id="flDlResumeAll" type="button">${MK.icon('play')}Resume all</button>
              <button class="btn btn-ghost small" id="flDlClear" type="button">${MK.icon('check')}Clear finished</button>
              <button class="btn btn-ghost small" id="flDlBind" type="button">${MK.icon('keyboard')}Bind to key</button>
            </div>
          </div>
          <div class="list fl-dl-list" id="flDlList"></div>
        </div>`;
      wire();
      renderLegend();
      renderMap();
      renderDupFolders();
      renderDownloads();
    },
    onShow() {
      st.visible = true;
      MK.send('files.watch', { on: true });
      requestAnimationFrame(renderMap);
    },
    onHide() {
      st.visible = false;
      MK.send('files.watch', { on: false });
      hideTip();
    }
  });

  MK.registerActions([
    { type: 'files.downloads', target: 'pauseall', label: 'Pause all downloads', icon: 'pause', group: 'Files' },
    { type: 'files.downloads', target: 'resumeall', label: 'Resume all downloads', icon: 'play', group: 'Files' }
  ]);

  MK.registerSearch?.([
    { id: 'files.map', title: 'Disk space map', subtitle: 'Files & downloads', keywords: 'treemap storage drive usage big files folders', icon: 'layout-grid', section: 'Files',
      run: () => MK.openView ? MK.openView('files').then(() => setTab('map')) : MK.showView('files') },
    { id: 'files.dup', title: 'Find duplicate files', subtitle: 'Files & downloads', keywords: 'duplicates same identical hash free space', icon: 'copy', section: 'Files',
      run: () => MK.openView ? MK.openView('files').then(() => setTab('dup')) : MK.showView('files') },
    { id: 'files.dl', title: 'Download manager', subtitle: 'Files & downloads', keywords: 'download url link queue schedule', icon: 'download', section: 'Files',
      run: () => MK.openView ? MK.openView('files').then(() => setTab('dl')) : MK.showView('files') },
    { id: 'files.pauseall', title: 'Pause all downloads', subtitle: 'Files', icon: 'pause', section: 'Files', command: true, run: () => MK.send('files.dlPauseAll') },
    { id: 'files.resumeall', title: 'Resume all downloads', subtitle: 'Files', icon: 'play', section: 'Files', command: true, run: () => MK.send('files.dlResumeAll') }
  ]);
  if (MK.onTheme) MK.onTheme(() => { if (root && st.visible) renderMap(); });

  function $(sel) { return root.querySelector(sel); }

  function setTab(id) {
    st.tab = id;
    if (!root) return;
    root.querySelectorAll('.fl-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === id));
    root.querySelectorAll('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== id));
    if (id === 'map') requestAnimationFrame(renderMap);
  }

  function wire() {
    root.querySelectorAll('.fl-tabs button').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));

    // Map
    $('#flPickScan').addEventListener('click', () => MK.send('files.pickFolder', { purpose: 'scan' }));
    $('#flScanBtn').addEventListener('click', () => {
      if (st.progress && st.progress.running) { MK.send('files.cancelScan'); return; }
      if (!st.scanPath) { MK.toast('Pick a drive or folder first.', 'error'); return; }
      st.selected = null;
      MK.send('files.scan', { path: st.scanPath });
    });
    $('#flDrives').addEventListener('click', (e) => {
      const b = e.target.closest('[data-drive]');
      if (!b) return;
      st.scanPath = b.dataset.drive;
      renderDrives();
    });
    const map = $('#flMap');
    map.addEventListener('mousemove', onMapMove);
    map.addEventListener('mouseleave', hideTip);
    map.addEventListener('click', onMapClick);
    map.addEventListener('dblclick', (e) => {
      const t = tileAt(e);
      if (t && t.path && !t.isDir && !t.other) MK.send('files.open', { path: t.path });
    });
    $('#flCrumbs').addEventListener('click', (e) => {
      const b = e.target.closest('[data-path]');
      if (b) { st.selected = null; MK.send('files.node', { path: b.dataset.path }); }
    });
    $('#flSelBar').addEventListener('click', (e) => {
      const b = e.target.closest('[data-act]');
      if (!b || !st.selected) return;
      if (b.dataset.act === 'open') MK.send('files.open', { path: st.selected.path });
      if (b.dataset.act === 'zoom') MK.send('files.node', { path: st.selected.path });
      if (b.dataset.act === 'delete') askDelete([st.selected]);
      if (b.dataset.act === 'up' && st.node && !st.node.isRoot) MK.send('files.node', { path: dirName(st.node.path) });
    });
    [$('#flBigFolders'), $('#flBigFiles')].forEach((list) => list.addEventListener('click', (e) => {
      const b = e.target.closest('[data-act]');
      if (!b) return;
      const item = { path: b.dataset.path, name: baseName(b.dataset.path), size: Number(b.dataset.size), isDir: b.dataset.dir === '1' };
      if (b.dataset.act === 'open') MK.send('files.open', { path: item.path });
      if (b.dataset.act === 'zoom') MK.send('files.node', { path: item.path });
      if (b.dataset.act === 'delete') askDelete([item]);
    }));
    new ResizeObserver(() => { if (st.visible && st.tab === 'map') renderMap(); }).observe($('.fl-map-wrap'));

    // Duplicates
    $('#flDupFolders').addEventListener('click', (e) => {
      const rm = e.target.closest('[data-remove]');
      if (rm) { st.dup.folders.splice(Number(rm.dataset.remove), 1); renderDupFolders(); return; }
      if (e.target.closest('#flDupAdd')) MK.send('files.pickFolder', { purpose: 'dup' });
    });
    $('#flDupStart').addEventListener('click', startDup);
    $('#flDupCancel').addEventListener('click', () => MK.send('files.dupCancel'));
    $('#flDupResults').addEventListener('click', onDupClick);
    $('#flDupResults').addEventListener('change', onDupChange);

    // Downloads
    $('#flDlPick').addEventListener('click', () => MK.send('files.pickFolder', { purpose: 'download' }));
    $('#flDlTonight').addEventListener('click', () => {
      const d = new Date();
      d.setHours(d.getHours() >= 1 ? 24 + 1 : 1, 0, 0, 0);
      const pad = (n) => String(n).padStart(2, '0');
      $('#flDlAt').value = `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
    });
    $('#flDlAdd').addEventListener('click', () => {
      const urls = $('#flDlUrls').value.trim();
      if (!urls) { MK.toast('Paste one or more links first.', 'error'); return; }
      MK.send('files.dlAdd', { urls, sha256: $('#flDlSha').value.trim(), startAt: $('#flDlAt').value || '' });
      $('#flDlUrls').value = '';
      $('#flDlSha').value = '';
      $('#flDlAt').value = '';
    });
    ['#flDlSeg', '#flDlLimit'].forEach((s) => $(s).addEventListener('change', saveDlSettings));
    $('#flDlAfter').addEventListener('change', async () => {
      const v = $('#flDlAfter').value;
      if (v !== 'none') {
        const ok = await confirmBox({
          title: v === 'shutdown' ? 'Shut down when downloads finish?' : 'Sleep when downloads finish?',
          body: `<p>When every download in the queue has finished, Windows will ${v === 'shutdown' ? 'shut down' : 'go to sleep'} after a 60 second warning. Unsaved work in other apps may be lost.</p><p class="hint">This runs once and then resets to "Do nothing".</p>`,
          ok: v === 'shutdown' ? 'Shut down when done' : 'Sleep when done',
          icon: v === 'shutdown' ? 'power' : 'moon'
        });
        if (!ok) { $('#flDlAfter').value = st.dl.afterAll; return; }
      }
      saveDlSettings();
    });
    $('#flDlPauseAll').addEventListener('click', () => MK.send('files.dlPauseAll'));
    $('#flDlResumeAll').addEventListener('click', () => MK.send('files.dlResumeAll'));
    $('#flDlClear').addEventListener('click', () => MK.send('files.dlClear'));
    $('#flDlBind').addEventListener('click', () => MK.bindKey({ type: 'files.downloads', target: 'pauseall', label: 'Pause all downloads', name: 'Pause downloads' }));
    $('#flDlList').addEventListener('click', (e) => {
      const b = e.target.closest('[data-act]');
      if (!b) return;
      const id = b.dataset.id;
      const map = { pause: 'files.dlPause', resume: 'files.dlResume', open: 'files.dlOpen' };
      if (map[b.dataset.act]) MK.send(map[b.dataset.act], { id });
      if (b.dataset.act === 'remove') {
        const item = st.dl.items.find((i) => i.id === id);
        const finished = item && item.status === 'done';
        if (finished) { MK.send('files.dlRemove', { id }); return; }
        confirmBox({
          title: 'Remove this download?',
          body: `<p><b>${esc(item ? item.fileName : '')}</b> is not finished. Removing it deletes the partly downloaded data.</p>`,
          ok: 'Remove', danger: true, icon: 'trash'
        }).then((ok) => { if (ok) MK.send('files.dlRemove', { id }); });
      }
    });
  }

  function saveDlSettings() {
    MK.send('files.dlSettings', { segments: Number($('#flDlSeg').value), speedLimitKb: Number($('#flDlLimit').value), afterAll: $('#flDlAfter').value });
  }

  /* ================= Space map ================= */

  function renderDrives() {
    const el = $('#flDrives');
    el.innerHTML = st.drives.map((d) => {
      const used = d.total - d.free;
      const pct = d.total ? Math.round((used / d.total) * 100) : 0;
      const sel = st.scanPath && st.scanPath.toLowerCase() === d.path.toLowerCase();
      return `<button type="button" class="fl-drive ${sel ? 'selected' : ''}" data-drive="${esc(d.path)}">
        <span class="fl-drive-icon">${MK.icon('hard-drive')}</span>
        <span class="fl-drive-main"><b>${esc(d.label)} (${esc(d.name)})</b>
          <span class="meter ${pct > 90 ? 'bad' : pct > 80 ? 'warn' : ''}"><span style="width:${pct}%"></span></span>
          <small>${fmt(d.free)} free of ${fmt(d.total)}</small></span>
      </button>`;
    }).join('');
    const target = $('#flScanTarget');
    const isDrive = st.drives.some((d) => st.scanPath && d.path.toLowerCase() === st.scanPath.toLowerCase());
    target.innerHTML = st.scanPath
      ? `${MK.icon(isDrive ? 'hard-drive' : 'folder')}<span class="mono" title="${esc(st.scanPath)}">${esc(st.scanPath)}</span>`
      : '<span class="dim">No drive or folder selected</span>';
  }

  function renderProgress() {
    const p = st.progress;
    const el = $('#flScanProgress');
    const btn = $('#flScanBtn');
    const running = p && p.running;
    btn.innerHTML = running ? `${MK.icon('x')}Cancel` : `${MK.icon('scan-search')}Scan`;
    btn.classList.toggle('btn-primary', !running);
    btn.classList.toggle('btn-ghost', !!running);
    if (!running) { el.classList.add('hidden'); return; }
    el.classList.remove('hidden');
    const pct = p.expected > 0 ? Math.min(99, (p.bytes / p.expected) * 100) : null;
    el.innerHTML = `
      <div class="row-between fl-progress-top">
        <span class="row"><span class="spinner"></span><b>Scanning…</b><span class="muted">${p.files.toLocaleString()} files · ${p.dirs.toLocaleString()} folders · ${fmt(p.bytes)}${p.denied ? ` · ${p.denied.toLocaleString()} not readable` : ''}</span></span>
        <span class="muted">${pct != null ? Math.round(pct) + '%' : ''}</span>
      </div>
      <div class="meter fl-meter ${pct == null ? 'fl-indeterminate' : ''}"><span style="width:${pct != null ? pct : 35}%"></span></div>
      <div class="fl-current mono" title="${esc(p.current || '')}">${esc(p.current || '')}</div>`;
  }

  function renderSummary() {
    const s = st.scan;
    const el = $('#flScanSummary');
    if (!s) { el.innerHTML = ''; return; }
    const bits = [
      `<b>${fmt(s.size)}</b> in ${s.files.toLocaleString()} files and ${s.dirs.toLocaleString()} folders`,
      `scanned in ${s.seconds} s, ${fmtDate(s.finished)}`
    ];
    if (s.denied) bits.push(`<span title="Folders Windows did not let the app read${MK.state.elevated ? '' : '. Running as administrator can read more.'}">${s.denied.toLocaleString()} folders not readable</span>`);
    if (s.links) bits.push(`<span title="Junctions and symbolic links are not followed, so nothing is counted twice">${s.links.toLocaleString()} links skipped</span>`);
    if (s.cloudBytes) bits.push(`<span title="OneDrive or other cloud files that are not stored on this PC">${fmt(s.cloudBytes)} online-only not counted</span>`);
    el.innerHTML = `${MK.icon(s.cancelled ? 'triangle-alert' : 'circle-check')}<span>${s.cancelled ? 'Cancelled (partial result): ' : ''}${bits.join(' · ')}</span>`;
    el.classList.toggle('warn', !!s.cancelled);
  }

  function renderLegend() {
    $('#flLegend').innerHTML = CATS.map((c) => `<span class="fl-legend-item"><i style="background:${c.color}"></i>${esc(c.name)}</span>`).join('');
  }

  // ----- squarified treemap -----

  function worst(row, side) {
    let sum = 0, max = -Infinity, min = Infinity;
    for (const v of row) { sum += v; if (v > max) max = v; if (v < min) min = v; }
    const s2 = side * side, sum2 = sum * sum;
    return Math.max((s2 * max) / sum2, sum2 / (s2 * min));
  }

  /** Squarified layout (Bruls et al.). items: [{size}] sorted descending. Returns [{item, x, y, w, h}]. */
  function squarify(items, x, y, w, h) {
    const out = [];
    const list = items.filter((i) => i.size > 0);
    const total = list.reduce((a, i) => a + i.size, 0);
    if (!total || w <= 0 || h <= 0) return out;
    const scale = (w * h) / total;
    const vals = list.map((i) => i.size * scale);
    let rect = { x, y, w, h };
    let start = 0;
    let row = [];
    let i = 0;
    const flush = () => {
      const sum = row.reduce((a, v) => a + v, 0);
      if (rect.w >= rect.h) {
        const cw = sum / rect.h;
        let cy = rect.y;
        row.forEach((v, k) => { const ch = v / cw; out.push({ item: list[start + k], x: rect.x, y: cy, w: cw, h: ch }); cy += ch; });
        rect = { x: rect.x + cw, y: rect.y, w: rect.w - cw, h: rect.h };
      } else {
        const ch = sum / rect.w;
        let cx = rect.x;
        row.forEach((v, k) => { const cw = v / ch; out.push({ item: list[start + k], x: cx, y: rect.y, w: cw, h: ch }); cx += cw; });
        rect = { x: rect.x, y: rect.y + ch, w: rect.w, h: rect.h - ch };
      }
      start += row.length;
      row = [];
    };
    while (i < vals.length) {
      const side = Math.min(rect.w, rect.h);
      if (row.length === 0 || worst(row.concat(vals[i]), side) <= worst(row, side)) { row.push(vals[i]); i++; }
      else flush();
    }
    if (row.length) flush();
    return out;
  }


  /** A colour (token expression) at a given opacity. */
  function hexA(color, a) {
    return `color-mix(in srgb, ${color} ${Math.round(a * 100)}%, transparent)`;
  }

  function label(text, w, size = 11) {
    const max = Math.floor((w - 10) / (size * 0.56));
    if (max < 3) return '';
    return text.length > max ? text.slice(0, max - 1) + '…' : text;
  }

  function renderMap() {
    if (!root) return;
    const svg = $('#flMap');
    const wrap = $('.fl-map-wrap');
    const node = st.node;
    $('#flMapEmpty').classList.toggle('hidden', !!node);
    renderCrumbs();
    renderSelBar();
    if (!node) { svg.innerHTML = ''; tiles = []; return; }
    const W = Math.max(200, wrap.clientWidth);
    const H = Math.max(200, wrap.clientHeight);
    svg.setAttribute('viewBox', `0 0 ${W} ${H}`);
    svg.setAttribute('width', W);
    svg.setAttribute('height', H);

    const parts = [];
    tiles = [];
    const items = node.children.slice().sort((a, b) => b.size - a.size);
    const layout = squarify(items, 0, 0, W, H);
    const sel = st.selected && st.selected.path;

    layout.forEach((r) => {
      const it = r.item;
      const color = catColor(it.cat);
      const x = r.x + 1, y = r.y + 1, w = Math.max(0, r.w - 2), h = Math.max(0, r.h - 2);
      if (w < 1 || h < 1) return;
      const isSel = sel && it.path && sel.toLowerCase() === it.path.toLowerCase();
      if (it.isDir) {
        parts.push(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="4" style="fill:${hexA(color, 0.16)};stroke:${isSel ? 'var(--text)' : hexA(color, 0.6)};stroke-width:${isSel ? 2 : 1}px"/>`);
        const headH = h > 40 && w > 50 ? 18 : 0;
        if (headH) {
          const t = label(`${it.name}  ${fmt(it.size)}`, w);
          if (t) parts.push(`<text x="${x + 6}" y="${y + 13}" class="fl-t-dir">${esc(t)}</text>`);
        }
        if (it.kids && it.kids.length && w > 24 && h > 30) {
          const inner = squarify(it.kids.slice().sort((a, b) => b.size - a.size), x + 3, y + 3 + headH, w - 6, h - 6 - headH);
          inner.forEach((k) => {
            const kc = catColor(k.item.cat);
            const kx = k.x + 0.5, ky = k.y + 0.5, kw = Math.max(0, k.w - 1), kh = Math.max(0, k.h - 1);
            if (kw < 1 || kh < 1) return;
            const fill = k.item.other ? 'var(--surface-2)' : hexA(kc, k.item.isDir ? 0.5 : 0.85);
            parts.push(`<rect x="${kx}" y="${ky}" width="${kw}" height="${kh}" rx="2" style="fill:${fill}"/>`);
            if (kw > 56 && kh > 18 && !k.item.other) {
              const t = label(k.item.name, kw, 10.5);
              if (t) parts.push(`<text x="${kx + 5}" y="${ky + 13}" class="fl-t-kid">${esc(t)}</text>`);
            }
            tiles.push({ x: kx, y: ky, w: kw, h: kh, parent: it, kid: k.item });
          });
        }
        tiles.push({ x, y, w, h, item: it });
      } else {
        const fill = it.other ? 'url(#flHatch)' : hexA(color, 0.88);
        parts.push(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="4" style="fill:${fill};stroke:${isSel ? 'var(--text)' : 'none'};stroke-width:2px"/>`);
        if (w > 56 && h > 20) {
          const t = label(it.name, w);
          if (t) parts.push(`<text x="${x + 6}" y="${y + 15}" class="fl-t-file">${esc(t)}</text>`);
          if (h > 36) parts.push(`<text x="${x + 6}" y="${y + 30}" class="fl-t-size">${esc(fmt(it.size))}</text>`);
        }
        tiles.push({ x, y, w, h, item: it });
      }
    });
    svg.innerHTML = `<defs><pattern id="flHatch" width="6" height="6" patternUnits="userSpaceOnUse" patternTransform="rotate(45)"><rect width="6" height="6" style="fill:var(--surface-2)"/><line x1="0" y1="0" x2="0" y2="6" style="stroke:var(--border-strong);stroke-width:2px"/></pattern></defs>` + parts.join('');
    tiles.reverse(); // Kids (drawn after their folder) are hit first.
  }

  function tileAt(e) {
    const svg = $('#flMap');
    const box = svg.getBoundingClientRect();
    const x = e.clientX - box.left, y = e.clientY - box.top;
    const t = tiles.find((r) => x >= r.x && x <= r.x + r.w && y >= r.y && y <= r.y + r.h);
    if (!t) return null;
    if (t.kid) {
      const k = t.kid;
      return { name: k.other ? 'Other items' : k.name, size: k.size, isDir: k.isDir, other: k.other, cat: k.cat, path: k.other ? '' : t.parent.path + '\\' + k.name, parent: t.parent };
    }
    return t.item;
  }

  function onMapMove(e) {
    const t = tileAt(e);
    const tip = $('#flTip');
    if (!t) { hideTip(); return; }
    const where = t.parent ? `<span class="dim">in ${esc(t.parent.name)}</span>` : '';
    const kind = t.other ? 'Many small items' : t.isDir ? `Folder${t.files != null ? ' · ' + t.files.toLocaleString() + ' files' : ''}` : (CATS[t.cat] || CATS[7]).name;
    tip.innerHTML = `<b>${esc(t.name)}</b><span>${fmt(t.size)} · ${esc(kind)}</span>${where}`;
    tip.classList.remove('hidden');
    const wrap = $('.fl-map-wrap').getBoundingClientRect();
    let x = e.clientX - wrap.left + 14, y = e.clientY - wrap.top + 14;
    if (x + 260 > wrap.width) x = e.clientX - wrap.left - 260;
    if (y + 70 > wrap.height) y = e.clientY - wrap.top - 64;
    tip.style.transform = `translate(${Math.max(4, x)}px, ${Math.max(4, y)}px)`;
  }

  function hideTip() { const tip = root && $('#flTip'); if (tip) tip.classList.add('hidden'); }

  function onMapClick(e) {
    const t = tileAt(e);
    if (!t || t.other) return;
    if (t.parent && !t.isDir) { st.selected = { path: t.path, name: t.name, size: t.size, isDir: false }; renderMap(); return; }
    if (t.isDir) {
      // A click on a folder zooms in; selecting it is in the bar below.
      st.selected = null;
      MK.send('files.node', { path: t.path });
      return;
    }
    st.selected = { path: t.path, name: t.name, size: t.size, isDir: false, modified: t.modified };
    renderMap();
  }

  function renderCrumbs() {
    const el = $('#flCrumbs');
    const n = st.node;
    if (!n) { el.innerHTML = `<div class="card-title"><div class="card-icon">${MK.icon('layout-grid')}</div><div><h3>Space map</h3><p>Click a folder to zoom in</p></div></div>`; return; }
    el.innerHTML = n.crumbs.map((c, i) => {
      const last = i === n.crumbs.length - 1;
      return `${i ? MK.icon('chevron-right', 'ic fl-crumb-sep') : ''}<button type="button" class="fl-crumb ${last ? 'current' : ''}" data-path="${esc(c.path)}" title="${esc(c.path)}">${i === 0 ? MK.icon('hard-drive') : ''}<span>${esc(c.name)}</span></button>`;
    }).join('') + `<span class="fl-crumb-size">${fmt(n.size)}</span>`;
  }

  function renderSelBar() {
    const el = $('#flSelBar');
    const n = st.node;
    if (!n) { el.innerHTML = ''; el.classList.add('hidden'); return; }
    el.classList.remove('hidden');
    const s = st.selected;
    const target = s || { path: n.path, name: n.name, size: n.size, isDir: true };
    const canDelete = !(n.isRoot && !s);
    el.innerHTML = `
      <div class="fl-sel-info">
        <span class="fl-sel-icon">${MK.icon(target.isDir ? 'folder' : 'file')}</span>
        <div class="list-main"><strong title="${esc(target.path)}">${esc(target.name)}</strong><span>${fmt(target.size)}${s ? '' : ` · ${n.files.toLocaleString()} files · ${n.dirs.toLocaleString()} folders`}${target.modified ? ' · modified ' + fmtDate(target.modified) : ''}</span></div>
      </div>
      <div class="row">
        ${!n.isRoot && !s ? `<button class="btn btn-ghost small" data-act="up" type="button">${MK.icon('arrow-up-left')}Up</button>` : ''}
        <button class="btn btn-ghost small" data-act="open" type="button">${MK.icon('external-link')}Show in Explorer</button>
        ${canDelete ? `<button class="btn btn-sm btn-danger" data-act="delete" type="button">${MK.icon('trash')}Delete…</button>` : ''}
      </div>`;
    if (!s) el.querySelector('[data-act="delete"]') && (el.querySelector('[data-act="delete"]').dataset.folder = '1');
    // Deleting the current folder deletes what is selected: the folder itself.
    if (!s && canDelete) st.selected = null;
    el.querySelectorAll('[data-act="open"],[data-act="delete"]').forEach((b) => { b.dataset.path = target.path; });
    el.onclick = null;
    const del = el.querySelector('[data-act="delete"]');
    if (del && !s) del.addEventListener('click', (e) => { e.stopPropagation(); askDelete([target]); }, { once: true });
    const open = el.querySelector('[data-act="open"]');
    if (open && !s) open.addEventListener('click', (e) => { e.stopPropagation(); MK.send('files.open', { path: target.path }); }, { once: true });
  }

  /** The folder of an item, relative to the folder shown in the map. */
  function relDir(p) {
    const d = dirName(p);
    const base = st.node ? st.node.path.replace(/\\+$/, '') : '';
    if (base && d.toLowerCase() === base.toLowerCase()) return 'In this folder';
    if (base && d.toLowerCase().startsWith(base.toLowerCase() + '\\')) return d.slice(base.length + 1);
    return d;
  }

  function renderSide() {
    const n = st.node;
    const row = (it, isDir) => `
      <div class="list-row fl-row">
        <span class="fl-dot" style="background:${catColor(it.cat)}"></span>
        <div class="list-main"><strong title="${esc(it.path)}">${esc(it.name)}</strong><span title="${esc(it.path)}">${esc(relDir(it.path))}</span></div>
        <span class="fl-size">${fmt(it.size)}</span>
        <div class="fl-row-acts">
          ${isDir ? `<button class="icon-btn" title="Zoom in" data-act="zoom" data-path="${esc(it.path)}" data-size="${it.size}" data-dir="1">${MK.icon('scan-search')}</button>` : ''}
          <button class="icon-btn" title="Show in Explorer" data-act="open" data-path="${esc(it.path)}" data-size="${it.size}" data-dir="${isDir ? 1 : 0}">${MK.icon('external-link')}</button>
          <button class="icon-btn danger" title="Delete to Recycle Bin" data-act="delete" data-path="${esc(it.path)}" data-size="${it.size}" data-dir="${isDir ? 1 : 0}">${MK.icon('trash')}</button>
        </div>
      </div>`;
    $('#flBigFolders').innerHTML = n && n.biggestFolders.length ? n.biggestFolders.map((f) => row(f, true)).join('') : '<div class="list-empty">No sub-folders</div>';
    $('#flBigFiles').innerHTML = n && n.biggestFiles.length ? n.biggestFiles.map((f) => row(f, false)).join('') : '<div class="list-empty">No files</div>';

    const types = $('#flTypes');
    if (!n) { types.innerHTML = '<div class="list-empty">Scan a folder to see what takes the space.</div>'; return; }
    $('#flTypeSub').textContent = n.name;
    const cats = n.categories.filter((c) => c.size > 0).sort((a, b) => b.size - a.size);
    const max = Math.max(1, ...cats.map((c) => c.size));
    const exts = st.scan && st.node && st.node.isRoot ? st.scan.extensions : [];
    types.innerHTML = cats.map((c) => `
      <div class="fl-type">
        <div class="row-between"><span class="row fl-type-name"><i style="background:${catColor(c.cat)}"></i>${esc(c.name)}</span><span class="fl-size">${fmt(c.size)} <span class="dim">${n.size ? Math.round((c.size / n.size) * 100) : 0}%</span></span></div>
        <div class="fl-bar"><span style="width:${(c.size / max) * 100}%;background:${catColor(c.cat)}"></span></div>
      </div>`).join('') +
      (exts.length ? `<div class="fl-exts"><div class="field-label">Top extensions on this scan</div><div class="fl-ext-grid">${exts.map((x) => `<span class="fl-ext" title="${x.count.toLocaleString()} files"><i style="background:${catColor(x.cat)}"></i>.${esc(x.ext || '(none)')}<b>${fmt(x.size)}</b></span>`).join('')}</div></div>` : '');
  }

  async function askDelete(items) {
    if (!items.length) return;
    const total = items.reduce((a, i) => a + (i.size || 0), 0);
    const ok = await confirmBox({
      title: items.length === 1 ? `Delete ${items[0].isDir ? 'this folder' : 'this file'}?` : `Delete ${items.length} items?`,
      body: `<p>${items.length === 1 ? `<b class="fl-break">${esc(items[0].path)}</b>` : `${items.length} items`} will be moved to the <b>Recycle Bin</b>${total ? `, freeing about <b>${fmt(total)}</b>` : ''}.</p>
        ${items.some((i) => i.isDir) ? '<p class="hint">Everything inside the folder goes with it. You can restore it from the Recycle Bin.</p>' : '<p class="hint">You can restore it from the Recycle Bin.</p>'}`,
      ok: 'Move to Recycle Bin', danger: true, icon: 'trash'
    });
    if (ok) MK.send('files.delete', { paths: items.map((i) => i.path) });
  }

  /* ================= Duplicates ================= */

  function renderDupFolders() {
    const el = $('#flDupFolders');
    el.innerHTML = st.dup.folders.map((f, i) => `<span class="fl-chip" title="${esc(f)}">${MK.icon('folder')}<span>${esc(f)}</span><button type="button" data-remove="${i}" title="Remove">${MK.icon('x')}</button></span>`).join('') +
      `<button type="button" class="btn btn-ghost small" id="flDupAdd">${MK.icon('plus')}Add folder</button>`;
  }

  function startDup() {
    if (!st.dup.folders.length) { MK.toast('Add at least one folder to search.', 'error'); return; }
    st.dup.selected.clear();
    MK.send('files.dupScan', {
      folders: st.dup.folders,
      minSize: Number($('#flDupMin').value),
      kind: $('#flDupKind').value,
      extensions: $('#flDupExt').value,
      includeHidden: $('#flDupHidden').checked
    });
  }

  function renderDupProgress() {
    const p = st.dup.progress;
    const running = p && p.running;
    $('#flDupStart').disabled = !!running;
    $('#flDupCancel').classList.toggle('hidden', !running);
    const el = $('#flDupProgress');
    if (!running) { el.innerHTML = ''; return; }
    const stages = { listing: 'Listing files', partial: 'Comparing quick hashes', full: 'Verifying with SHA-256', done: 'Finishing' };
    const pct = p.stage !== 'listing' && p.hashTotal ? Math.round((p.hashed / p.hashTotal) * 100) : null;
    el.innerHTML = `<span class="spinner"></span><div class="fl-dup-prog"><b>${stages[p.stage] || p.stage}…</b>
      <span class="muted">${p.files.toLocaleString()} files${p.candidates ? ` · ${p.candidates.toLocaleString()} same-size candidates` : ''}${pct != null ? ` · ${p.hashed.toLocaleString()} / ${p.hashTotal.toLocaleString()}` : ''}</span>
      <div class="meter fl-meter ${pct == null ? 'fl-indeterminate' : ''}"><span style="width:${pct != null ? pct : 35}%"></span></div></div>`;
  }

  function groupFolders() {
    const counts = new Map();
    st.dup.groups.forEach((g) => g.files.forEach((f) => {
      const d = dirName(f.path);
      counts.set(d, (counts.get(d) || 0) + 1);
    }));
    return Array.from(counts.entries()).sort((a, b) => b[1] - a[1]).slice(0, 40).map(([d]) => d);
  }

  function selectionStats() {
    let count = 0, bytes = 0;
    st.dup.groups.forEach((g) => g.files.forEach((f) => { if (st.dup.selected.has(f.path)) { count++; if (!(f.links > 1)) bytes += g.size; } }));
    return { count, bytes };
  }

  function renderDupResults() {
    const el = $('#flDupResults');
    const r = st.dup.result;
    if (!r) { el.innerHTML = ''; return; }
    if (r.error && r.error !== 'cancelled') { el.innerHTML = `<div class="notice warn">${MK.icon('triangle-alert')}<span>${esc(r.error)}</span></div>`; return; }
    const groups = st.dup.groups;
    if (!groups.length) {
      el.innerHTML = `<div class="empty-state small fl-gap"><div class="empty-art">${MK.icon('circle-check')}</div><h4>${r.error === 'cancelled' ? 'Search cancelled' : 'No duplicates found'}</h4><p>${r.scanned ? `${r.scanned.toLocaleString()} files checked${r.seconds ? ` in ${r.seconds} s` : ''}.` : ''}</p></div>`;
      return;
    }
    const sel = selectionStats();
    const dupFiles = groups.reduce((a, g) => a + g.files.length - 1, 0);
    const folders = groupFolders();
    if (st.dup.keepFolder && !folders.includes(st.dup.keepFolder)) st.dup.keepFolder = '';
    el.innerHTML = `
      <div class="grid-4 fl-gap">
        <div class="stat-tile"><div class="stat-label">${MK.icon('copy')}Groups</div><div class="stat-value">${r.totalGroups.toLocaleString()}</div><div class="stat-sub">${r.scanned ? `${r.scanned.toLocaleString()} files checked in ${r.seconds} s` : 'after the last delete'}</div></div>
        <div class="stat-tile"><div class="stat-label">${MK.icon('file')}Extra copies</div><div class="stat-value">${dupFiles.toLocaleString()}</div><div class="stat-sub">Files beyond the first of each group</div></div>
        <div class="stat-tile"><div class="stat-label">${MK.icon('hard-drive')}Wasted space</div><div class="stat-value">${fmt(r.wasted)}</div><div class="stat-sub">Freed by keeping one copy each</div></div>
        <div class="stat-tile ${sel.count ? 'fl-tile-accent' : ''}"><div class="stat-label">${MK.icon('list-checks')}Selected</div><div class="stat-value">${fmt(sel.bytes)}</div><div class="stat-sub">${sel.count.toLocaleString()} file(s) to delete</div></div>
      </div>
      <div class="card fl-gap">
        <div class="card-body fl-dup-tools">
          <span class="field-label">Auto-select, keeping one copy:</span>
          <button class="btn btn-ghost small" data-auto="newest" type="button">${MK.icon('clock')}Keep newest</button>
          <button class="btn btn-ghost small" data-auto="oldest" type="button">${MK.icon('history')}Keep oldest</button>
          <span class="fl-keep-folder"><select class="select" id="flKeepFolder"><option value="">Keep the copy in folder…</option>${folders.map((f) => `<option value="${esc(f)}" ${f === st.dup.keepFolder ? 'selected' : ''}>${esc(f)}</option>`).join('')}</select></span>
          <button class="btn btn-ghost small" data-auto="clear" type="button">${MK.icon('x')}Clear</button>
          <span class="fl-grow"></span>
          <button class="btn btn-danger-solid" id="flDupDelete" type="button" ${sel.count ? '' : 'disabled'}>${MK.icon('trash')}Delete selected (${fmt(sel.bytes)})</button>
        </div>
      </div>
      <div class="stack fl-groups">
        ${groups.slice(0, st.dup.shown).map(renderGroup).join('')}
      </div>
      ${groups.length > st.dup.shown ? `<div class="fl-more"><button class="btn btn-ghost" data-more="1" type="button">Show more (${(groups.length - st.dup.shown).toLocaleString()} groups left)</button></div>` : ''}`;
  }

  function renderGroup(g) {
    const name = baseName(g.files[0].path);
    const newest = Math.max(...g.files.map((f) => f.modified || 0));
    return `<div class="card fl-group" data-group="${g.id}">
      <div class="fl-group-head">
        <span class="fl-dot" style="background:${catColor(catOf(name))}"></span>
        <strong title="${esc(name)}">${esc(name)}</strong>
        <span class="badge">${g.files.length} copies</span>
        <span class="muted">${fmt(g.size)} each</span>
        <span class="fl-grow"></span>
        <span class="badge warn" title="Space used by the extra copies">${fmt(g.wasted)} wasted</span>
      </div>
      ${g.files.map((f) => `
        <label class="fl-dup-row ${st.dup.selected.has(f.path) ? 'checked' : ''}">
          <input type="checkbox" data-path="${esc(f.path)}" data-group="${g.id}" ${st.dup.selected.has(f.path) ? 'checked' : ''}>
          <span class="fl-dup-path mono" title="${esc(f.path)}">${esc(f.path)}</span>
          ${f.modified === newest && g.files.length > 1 ? '<span class="badge accent">newest</span>' : ''}
          ${f.links > 1 ? `<span class="badge warn" title="This file has ${f.links} hard links. Deleting this path frees no space while another link exists.">hard link</span>` : ''}
          <span class="dim fl-dup-date">${fmtDate(f.modified)}</span>
          <button class="icon-btn" type="button" title="Show in Explorer" data-open="${esc(f.path)}">${MK.icon('external-link')}</button>
        </label>`).join('')}
    </div>`;
  }

  function catOf(name) {
    const ext = (name.split('.').pop() || '').toLowerCase();
    const map = { 0: 'mp4 mkv avi mov wmv webm m4v', 1: 'mp3 wav flac aac m4a ogg opus wma', 2: 'jpg jpeg png gif bmp webp heic tif tiff raw psd svg', 3: 'pdf doc docx xls xlsx ppt pptx txt md csv epub', 4: 'zip 7z rar tar gz iso img', 5: 'exe dll msi sys', 6: 'json xml js cs py log db' };
    for (const [k, v] of Object.entries(map)) if (v.split(' ').includes(ext)) return Number(k);
    return 7;
  }

  function autoSelect(mode) {
    const sel = st.dup.selected;
    sel.clear();
    if (mode === 'clear') { renderDupResults(); return; }
    let skipped = 0;
    st.dup.groups.forEach((g) => {
      let keep = [];
      if (mode === 'newest' || mode === 'oldest') {
        const sorted = g.files.slice().sort((a, b) => (a.modified - b.modified) || a.path.localeCompare(b.path));
        keep = [mode === 'newest' ? sorted[sorted.length - 1] : sorted[0]];
      } else if (mode === 'folder') {
        const folder = st.dup.keepFolder.toLowerCase();
        keep = g.files.filter((f) => dirName(f.path).toLowerCase() === folder);
        if (!keep.length) { skipped++; return; } // No copy in that folder: leave the group alone.
      }
      g.files.forEach((f) => { if (!keep.includes(f)) sel.add(f.path); });
      // Safety net: never all of a group.
      if (g.files.every((f) => sel.has(f.path))) sel.delete(g.files[0].path);
    });
    renderDupResults();
    if (skipped) MK.toast(`${skipped} group(s) have no copy in that folder and were left unselected.`, 'info');
  }

  function onDupClick(e) {
    const auto = e.target.closest('[data-auto]');
    if (auto) { autoSelect(auto.dataset.auto); return; }
    const open = e.target.closest('[data-open]');
    if (open) { e.preventDefault(); MK.send('files.open', { path: open.dataset.open }); return; }
    if (e.target.closest('[data-more]')) { st.dup.shown += 60; renderDupResults(); return; }
    if (e.target.closest('#flDupDelete')) confirmDupDelete();
  }

  function onDupChange(e) {
    if (e.target.id === 'flKeepFolder') {
      st.dup.keepFolder = e.target.value;
      if (st.dup.keepFolder) autoSelect('folder');
      return;
    }
    const box = e.target.closest('input[type="checkbox"][data-path]');
    if (!box) return;
    const g = st.dup.groups.find((x) => String(x.id) === box.dataset.group);
    if (box.checked) {
      st.dup.selected.add(box.dataset.path);
      if (g && g.files.every((f) => st.dup.selected.has(f.path))) {
        st.dup.selected.delete(box.dataset.path);
        box.checked = false;
        MK.toast('At least one copy of each file is always kept.', 'error');
      }
    } else {
      st.dup.selected.delete(box.dataset.path);
    }
    renderDupResults();
  }

  async function confirmDupDelete() {
    const sel = selectionStats();
    if (!sel.count) return;
    const paths = Array.from(st.dup.selected);
    const preview = paths.slice(0, 6).map((p) => `<li class="mono" title="${esc(p)}">${esc(p)}</li>`).join('') + (paths.length > 6 ? `<li class="dim">and ${paths.length - 6} more…</li>` : '');
    const ok = await confirmBox({
      title: `Delete ${sel.count} duplicate file${sel.count === 1 ? '' : 's'}?`,
      body: `<p>They will be moved to the <b>Recycle Bin</b>, freeing <b>${fmt(sel.bytes)}</b>. One copy of every file is kept.</p><ul class="fl-preview">${preview}</ul>`,
      ok: `Move ${sel.count} to Recycle Bin`, danger: true, icon: 'trash'
    });
    if (ok) MK.send('files.dupDelete', { paths });
  }

  /* ================= Downloads ================= */


  function renderDownloads() {
    if (!root) return;
    const d = st.dl;
    $('#flDlFolder').textContent = d.folder || st.settings.downloadFolder || '';
    $('#flDlFolder').title = d.folder || '';
    if (st.settings.segments) $('#flDlSeg').value = String(st.settings.segments);
    $('#flDlLimit').value = String(st.settings.speedLimitKb || 0);
    if (!$('#flDlLimit').value) $('#flDlLimit').value = '0';
    $('#flDlAfter').value = d.afterAll || 'none';
    $('#flDlAfterHint').classList.toggle('fl-armed', d.afterAll !== 'none');
    $('#flDlAfterHint').textContent = d.afterAll !== 'none'
      ? `Armed: the PC will ${d.afterAll === 'shutdown' ? 'shut down' : 'sleep'} 60 s after the last download finishes.`
      : 'Runs once, with a 60 second warning, then resets to "Do nothing".';

    const active = d.items.filter((i) => i.status === 'downloading');
    const count = $('#flDlCount');
    count.textContent = String(active.length);
    count.classList.toggle('hidden', !active.length);
    const speed = active.reduce((a, i) => a + (i.speed || 0), 0);
    $('#flDlSummary').textContent = d.items.length
      ? `${d.items.length} item(s)${active.length ? ` · ${active.length} downloading at ${fmt(speed)}/s` : ''}`
      : '';

    const list = $('#flDlList');
    if (!d.items.length) {
      list.innerHTML = `<div class="list-empty fl-dl-empty">${MK.icon('download')}<span>No downloads yet. Paste a link above.</span></div>`;
      return;
    }
    list.innerHTML = d.items.map((i) => {
      const [label, cls] = STATUS[i.status] || [i.status, ''];
      const pct = i.total > 0 ? Math.min(100, (i.done / i.total) * 100) : 0;
      const sizeText = i.total > 0 ? `${fmt(i.done)} of ${fmt(i.total)}` : fmt(i.done);
      const bits = [sizeText];
      if (i.status === 'downloading') {
        bits.push(`${fmt(i.speed || 0)}/s`);
        if (i.eta != null) bits.push(`${fmtDuration(i.eta)} left`);
        bits.push(`${i.connections || 0} connection${i.connections === 1 ? '' : 's'}`);
      }
      if (i.status === 'scheduled' && i.startAt) bits.push('starts ' + fmtDate(i.startAt));
      if (i.status === 'done' && i.finished) bits.push(fmtDate(i.finished));
      if (i.status !== 'done' && i.total > 0 && !i.ranges && i.segments) bits.push('no resume support');
      const hash = i.sha256 ? (i.hashOk === true ? `<span class="badge ok" title="SHA-256 matches">${MK.icon('shield-check')}Verified</span>` : i.hashOk === false ? `<span class="badge bad">${MK.icon('triangle-alert')}Hash mismatch</span>` : `<span class="badge" title="${esc(i.sha256)}">${MK.icon('hash')}SHA-256</span>`) : '';
      const segBar = i.segments > 1 && i.status !== 'done'
        ? `<div class="fl-segs">${i.segmentProgress.map((p) => `<span><i style="width:${p}%"></i></span>`).join('')}</div>`
        : `<div class="meter fl-dl-meter ${i.status === 'error' ? 'bad' : i.status === 'paused' ? 'warn' : ''}"><span style="width:${i.status === 'done' ? 100 : pct}%"></span></div>`;
      const canPause = ['downloading', 'queued'].includes(i.status);
      const canResume = ['paused', 'error', 'scheduled'].includes(i.status);
      return `<div class="list-row fl-dl-row" data-id="${esc(i.id)}">
        <span class="list-icon fl-dl-icon ${i.status}">${MK.icon(i.status === 'done' ? 'circle-check' : i.status === 'error' ? 'circle-alert' : i.status === 'scheduled' ? 'calendar-clock' : 'download')}</span>
        <div class="fl-dl-main">
          <div class="row fl-dl-title"><strong title="${esc(i.url)}">${esc(i.fileName || i.url)}</strong><span class="badge ${cls}">${label}</span>${hash}<span class="fl-grow"></span><span class="fl-pct">${i.total > 0 && !['done', 'error'].includes(i.status) ? Math.floor(pct) + '%' : ''}</span></div>
          ${segBar}
          <div class="fl-dl-sub">${esc(bits.join(' · '))}${i.error ? ` · <span class="fl-err">${esc(i.error)}</span>` : ''}</div>
        </div>
        <div class="fl-row-acts always">
          ${canPause ? `<button class="icon-btn" title="Pause" data-act="pause" data-id="${esc(i.id)}">${MK.icon('pause')}</button>` : ''}
          ${canResume ? `<button class="icon-btn" title="${i.status === 'scheduled' ? 'Start now' : 'Resume'}" data-act="resume" data-id="${esc(i.id)}">${MK.icon(i.status === 'error' ? 'rotate-ccw' : 'play')}</button>` : ''}
          <button class="icon-btn" title="Show in Explorer" data-act="open" data-id="${esc(i.id)}">${MK.icon('folder-open')}</button>
          <button class="icon-btn danger" title="Remove from list" data-act="remove" data-id="${esc(i.id)}">${MK.icon('x')}</button>
        </div>
      </div>`;
    }).join('');
  }

  /* ================= Host messages ================= */

  MK.on('files.settings', (s) => {
    st.settings = s || {};
    if (!st.scanPath && s.lastScanPath) st.scanPath = s.lastScanPath;
    if (!st.dup.folders.length && s.dupFolders) st.dup.folders = s.dupFolders.slice();
    if (!root) return;
    $('#flDupMin').value = String(s.dupMinSize || 1048576);
    if (!$('#flDupMin').value) $('#flDupMin').value = '1048576';
    $('#flDupKind').value = s.dupKind || 'all';
    $('#flDupExt').value = s.dupExtensions || '';
    $('#flDupHidden').checked = !!s.dupHidden;
    renderDupFolders();
    renderDrives();
    renderDownloads();
  });

  MK.on('files.drives', (p) => {
    st.drives = p.drives || [];
    if (!st.scanPath && st.drives.length) st.scanPath = st.drives[0].path;
    if (root) renderDrives();
  });

  MK.on('files.folderPicked', (p) => {
    if (p.purpose === 'scan') { st.scanPath = p.path; renderDrives(); }
    if (p.purpose === 'dup' && !st.dup.folders.some((f) => f.toLowerCase() === p.path.toLowerCase())) { st.dup.folders.push(p.path); renderDupFolders(); }
  });

  MK.on('files.scanProgress', (p) => { st.progress = p; if (root) renderProgress(); });
  MK.on('files.scanDone', (p) => { st.scan = p; if (root) renderSummary(); });
  MK.on('files.node', (p) => {
    st.node = p;
    if (st.selected && !p.children.some((c) => c.path && c.path.toLowerCase() === st.selected.path.toLowerCase())) {
      // Keep a file selection only if it is still visible (inside a nested folder tile it is).
      const inKids = p.children.some((c) => c.kids && st.selected.path.toLowerCase().startsWith((c.path + '\\').toLowerCase()));
      if (!inKids) st.selected = null;
    }
    if (!root) return;
    renderMap();
    renderSide();
  });
  MK.on('files.deleted', (p) => {
    if (p.source === 'map') {
      const gone = (p.paths || []).map((x) => x.toLowerCase());
      if (st.selected && gone.includes(st.selected.path.toLowerCase())) st.selected = null;
      if (st.node && gone.length) {
        // Stay on the folder shown, or go up if it was the one deleted.
        const cur = st.node.path.toLowerCase();
        const hit = gone.find((g) => cur === g || cur.startsWith(g + '\\'));
        MK.send('files.node', { path: hit ? dirName(hit) : st.node.path });
      }
    }
    if (p.source === 'dup') {
      (p.paths || []).forEach((x) => st.dup.selected.delete(x));
    }
  });

  MK.on('files.dupProgress', (p) => { st.dup.progress = p; if (root) renderDupProgress(); });
  MK.on('files.dupResult', (r) => {
    st.dup.result = r;
    st.dup.groups = r.groups || [];
    // Keep only selections that still exist.
    const all = new Set(st.dup.groups.flatMap((g) => g.files.map((f) => f.path)));
    Array.from(st.dup.selected).forEach((p) => { if (!all.has(p)) st.dup.selected.delete(p); });
    if (r.scanned) st.dup.shown = 60;
    if (root) renderDupResults();
  });

  MK.on('files.downloads', (p) => {
    st.dl.items = p.items || [];
    st.dl.afterAll = p.afterAll || 'none';
    st.dl.folder = p.folder || '';
    if (root) renderDownloads();
  });
})();
