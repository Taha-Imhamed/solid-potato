/* Backup & updates: one-file backups (.mkbackup), checked restores, automatic backups to a folder and
   in-app updates. Host module: Modules/Backup/BackupModule.cs.
   This script loads at start (see backup.manifest.json) for the "Update available" badge and the palette's
   "Check for updates" command. The page itself is built the first time the tab is shown. */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  let root = null;
  let built = false;
  let state = null;
  let estimate = null;
  let inspected = null;      // last answer to "inspect"
  let restored = null;       // last answer to "restore"
  let created = null;        // last answer to "create"
  let restorePassword = '';
  let progress = { operation: '', percent: 0 };
  let widget = null;
  let estimateTimer = 0;

  const $ = (selector) => (root ? root.querySelector(selector) : null);

  function when(value) {
    if (!value) return 'never';
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return 'unknown';
    return date.toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
  }

  function plural(n, word) { return `${n} ${word}${n === 1 ? '' : 's'}`; }
  function secrets(n) { return n === 1 ? '1 saved password or key' : `${n} saved passwords or keys`; }

  /* ---------- Updates ---------- */

  function updateAvailable() {
    return Boolean(state && (state.update.status === 'available' || state.update.status === 'ready'
      || state.update.status === 'downloading' || state.update.status === 'installing'));
  }

  function renderBadge() {
    const on = updateAvailable() && state.update.latest;
    const nav = document.querySelector('.nav-item[data-view="backup"]');
    if (nav) {
      let badge = nav.querySelector('.nav-badge');
      if (on && !badge) {
        badge = document.createElement('span');
        badge.className = 'nav-badge';
        nav.appendChild(badge);
      }
      if (badge) {
        if (on) badge.textContent = 'Update';
        else badge.remove();
      }
    }
    if (!widget) {
      widget = document.createElement('button');
      widget.type = 'button';
      widget.className = 'backup-widget hidden';
      widget.addEventListener('click', () => MK.openView('backup'));
      MK.addSidebarWidget(widget);
    }
    widget.classList.toggle('hidden', !on);
    if (on) {
      widget.title = 'Open Backup & updates';
      widget.innerHTML = `${MK.icon('download')}<span><b>Update available</b><i>Version ${esc(state.update.latest)}</i></span>`;
    }
  }

  function renderUpdate() {
    const box = $('#backupUpdate');
    if (!box || !state) return;
    const u = state.update;
    const newer = updateAvailable();
    const badge = {
      idle: ['', 'Not checked yet'],
      checking: ['accent', 'Checking'],
      uptodate: ['ok', 'Up to date'],
      available: ['warn', 'Update available'],
      downloading: ['accent', 'Downloading'],
      ready: ['warn', 'Ready to install'],
      installing: ['accent', 'Installing'],
      error: ['bad', 'Problem']
    }[u.status] || ['', u.status];
    const working = u.status === 'checking' || u.status === 'downloading' || u.status === 'installing';

    let note = '';
    if (u.status === 'error') {
      note = `<div class="notice bad">${MK.icon('warning')}<div>${esc(u.error)}</div></div>`;
    } else if (u.status === 'downloading') {
      note = `<div class="backup-progress"><div class="meter"><span style="width:${Math.max(2, Math.round(u.progress))}%"></span></div><span>Downloading the setup from GitHub: ${Math.round(u.progress)}%</span></div>`;
    } else if (u.status === 'ready') {
      const signed = u.signature === 'valid'
        ? `It is signed by ${esc(u.signer || 'the publisher')}.`
        : 'It is not signed yet, so it was accepted on its checksum.';
      note = `<div class="notice">${MK.icon('shield-check')}<div><b>Version ${esc(u.latest)} is downloaded and checked.</b> Its SHA-256 matches the one published with the release. ${signed} Nothing is installed until you click Update now.</div></div>`;
    } else if (u.status === 'installing') {
      note = `<div class="notice">${MK.icon('info')}<div><b>The setup is running.</b> It backs up your settings, updates the app and opens it again. ${state.elevated ? '' : 'Windows asks for administrator permission first.'}</div></div>`;
    } else if (u.status === 'available') {
      note = `<div class="notice">${MK.icon('info')}<div><b>Version ${esc(u.latest)} is available.</b> Update now downloads the setup from GitHub, checks it against the published SHA-256 and runs it. Your settings are kept, and a backup of them is saved first.</div></div>`;
    }
    if (!state.installAllowed && newer) {
      note += `<div class="notice warn">${MK.icon('warning')}<div>This is a test copy. It checks for updates but never installs them.</div></div>`;
    }

    box.innerHTML = `
      <div class="backup-versions">
        <div class="stat-tile"><div class="stat-label">${MK.icon('package')}This version</div><div class="stat-value">${esc(state.version)}</div><div class="stat-sub">${state.elevated ? 'Running as administrator' : 'Running without administrator rights'}</div></div>
        <div class="stat-tile"><div class="stat-label">${MK.icon('cloud')}Newest release</div><div class="stat-value">${esc(u.latest || '—')}</div>
          <div class="stat-sub">Checked: ${esc(when(u.checkedUtc))}</div></div>
        <div class="backup-update-actions">
          <span class="badge ${badge[0]}">${working ? '<span class="spinner"></span>' : '<span class="dot"></span>'}${esc(badge[1])}</span>
          <div class="row">
            <button class="btn" type="button" id="backupCheck" ${working ? 'disabled' : ''}>${MK.icon('refresh-cw')}Check now</button>
            ${newer ? `<button class="btn btn-primary" type="button" id="backupInstall" ${working || !state.installAllowed ? 'disabled' : ''}>${MK.icon('download')}Update now</button>` : ''}
          </div>
          <button class="btn btn-quiet btn-sm" type="button" id="backupNotes">${MK.icon('external-link')}Release notes</button>
        </div>
      </div>
      ${note}`;
    $('#backupCheck').addEventListener('click', () => MK.send('backup.check', {}));
    $('#backupNotes').addEventListener('click', () => MK.send('backup.openNotes', { url: u.notes }));
    const install = $('#backupInstall');
    if (install) install.addEventListener('click', () => MK.send('backup.install', {}));

    $('#backupAutoCheck').checked = state.settings.autoCheck;
    root.querySelectorAll('#backupMode button').forEach((b) => b.classList.toggle('active', b.dataset.mode === state.settings.updateMode));
  }

  function renderTop() {
    const box = $('#backupTop');
    if (!box || !state) return;
    let html = '';
    if (state.whatsNew) {
      html += `
        <section class="section card backup-new">
          <div class="card-head">
            <div class="card-title"><span class="card-icon">${MK.icon('sparkles')}</span>
              <div><h3>What's new in ${esc(state.whatsNew.version)}</h3><p>MultiKey Dashboard was updated${state.whatsNew.from ? ' from ' + esc(state.whatsNew.from) : ''}. Your settings were kept.</p></div></div>
            <div class="card-actions">
              <button class="btn btn-primary" type="button" id="backupNewNotes">${MK.icon('external-link')}Read the release notes</button>
              <button class="btn" type="button" id="backupNewClose">Dismiss</button>
            </div>
          </div>
        </section>`;
    }
    if (state.sync) {
      html += `
        <div class="notice backup-sync-notice">${MK.icon('arrows-clockwise')}
          <div><b>Newer settings from another PC</b><br>${esc(state.sync.name)} was saved on ${esc(when(state.sync.createdUtc))}${state.sync.appVersion ? ' with version ' + esc(state.sync.appVersion) : ''}. Nothing was changed here: look at what it would change first.</div>
          <div class="row"><button class="btn btn-primary btn-sm" type="button" id="backupSyncReview">Review and restore</button>
          <button class="btn btn-sm" type="button" id="backupSyncDismiss">Not now</button></div>
        </div>`;
    }
    box.innerHTML = html;
    const notes = $('#backupNewNotes');
    if (notes) notes.addEventListener('click', () => MK.send('backup.openNotes', { url: state.whatsNew.notes }));
    const close = $('#backupNewClose');
    if (close) close.addEventListener('click', () => MK.send('backup.dismissWhatsNew', {}));
    const review = $('#backupSyncReview');
    if (review) review.addEventListener('click', () => inspect(state.sync.path, ''));
    const dismiss = $('#backupSyncDismiss');
    if (dismiss) dismiss.addEventListener('click', () => MK.send('backup.dismissSync', {}));
  }

  /* ---------- Back up ---------- */

  function requestEstimate() {
    clearTimeout(estimateTimer);
    estimateTimer = setTimeout(() => {
      if (!built) return;
      MK.send('backup.estimate', { vault: $('#backupVault').checked, clipboard: $('#backupClipboard').checked });
    }, 80);
  }

  function protectedList(notes) {
    return notes.slice(0, 8).map((n) => {
      const where = n.where && n.where.length && n.where[0] !== 'the whole file' ? ': ' + n.where.slice(0, 4).map(esc).join(', ') + (n.where.length > 4 ? ', ...' : '') : '';
      return `<li><span class="mono">${esc(n.file)}</span>${where}</li>`;
    }).join('') + (notes.length > 8 ? `<li>and ${notes.length - 8} more files</li>` : '');
  }

  function renderEstimate() {
    const box = $('#backupContents');
    if (!box) return;
    if (!estimate) {
      box.innerHTML = '<div class="skeleton line" style="width:60%"></div><div class="skeleton line" style="width:40%"></div>';
      return;
    }
    const e = estimate;
    const rows = e.categories.map((c) => `
      <div class="list-row"><div class="list-main"><strong>${esc(c.label)}</strong><span>${plural(c.files, 'file')}</span></div><span class="mono">${MK.formatBytes(c.bytes)}</span></div>`).join('');
    box.innerHTML = `
      <div class="backup-total"><strong>${MK.formatBytes(e.bytes)}</strong><span>in ${plural(e.files, 'file')}, before compression</span></div>
      <div class="list backup-list">${rows || '<div class="list-empty">There is nothing to back up yet.</div>'}</div>
      ${e.protectedValues > 0 ? `
        <div class="notice warn">${MK.icon('key')}<div><b>${secrets(e.protectedValues)} will need to be entered again on another PC.</b>
          Windows locks them to this PC and this account, so they restore here but cannot be read anywhere else.
          <ul class="backup-where">${protectedList(e.protectedNotes)}</ul></div></div>` : ''}
      <p class="hint">Never included: downloaded tools and apps, caches, logs, the automatic copies in the backups folder and browser data.</p>`;
    $('#backupVaultHint').textContent = e.vaultFiles > 0
      ? `${plural(e.vaultFiles, 'file')}, ${MK.formatBytes(e.vaultBytes)}. They stay encrypted with your PIN and open on any PC with that PIN.`
      : 'The vault is empty. Its files are encrypted with your PIN and open on any PC with that PIN.';
    $('#backupClipboardHint').textContent = (e.clipboardFiles > 0 ? `${plural(e.clipboardFiles, 'file')}, ${MK.formatBytes(e.clipboardBytes)}. ` : '')
      + 'Left out by default: Windows encrypts it for this PC and account only, so it cannot be opened on another PC.';
  }

  function renderCreated() {
    const box = $('#backupCreated');
    if (!box) return;
    if (state && state.busy === 'backup') {
      box.innerHTML = `<div class="backup-progress"><div class="meter"><span style="width:${Math.max(2, progress.percent)}%"></span></div><span>Writing and checking the backup: ${progress.percent}%</span></div>`;
      return;
    }
    if (!created) { box.innerHTML = ''; return; }
    box.innerHTML = created.ok
      ? `<div class="status-line ok">${MK.icon('check-circle')}<span>Saved and checked: <span class="mono">${esc(created.path)}</span> (${MK.formatBytes(created.size)}, ${plural(created.files, 'file')}${created.encrypted ? ', password-protected' : ''}).${created.skipped && created.skipped.length ? ' ' + plural(created.skipped.length, 'file') + ' in use could not be read and were left out.' : ''}</span></div>`
      : `<div class="notice bad">${MK.icon('warning')}<div>The backup failed: ${esc(created.error)}</div></div>`;
  }

  function createBackup() {
    const password = $('#backupPassword').value;
    const again = $('#backupPassword2').value;
    if (password !== again) {
      $('#backupPassword2').classList.add('invalid');
      MK.toast('The two passwords are not the same.', 'error');
      return;
    }
    $('#backupPassword2').classList.remove('invalid');
    if (password && password.length < 8) {
      MK.toast('Use a password of at least 8 characters.', 'error');
      return;
    }
    created = null;
    MK.send('backup.create', { vault: $('#backupVault').checked, clipboard: $('#backupClipboard').checked, password });
  }

  /* ---------- Restore ---------- */

  function inspect(path, password) {
    restored = null;
    restorePassword = password || '';
    MK.send('backup.inspect', { path, password: restorePassword });
    MK.openView('backup').then(() => { const card = $('#backupRestoreCard'); if (card) card.scrollIntoView({ block: 'start', behavior: 'smooth' }); });
  }

  function renderRestore() {
    const box = $('#backupRestore');
    if (!box) return;
    const busy = state ? state.busy : '';
    if (busy === 'inspect') {
      box.innerHTML = '<div class="status-line"><span class="spinner"></span><span>Checking the backup: its contents list, every checksum and every path...</span></div>';
      return;
    }
    if (busy === 'restore') {
      box.innerHTML = `<div class="backup-progress"><div class="meter"><span style="width:${Math.max(2, progress.percent)}%"></span></div><span>Restoring: ${progress.percent}%. Your current data is copied first.</span></div>`;
      return;
    }
    if (restored) {
      if (!restored.ok) {
        box.innerHTML = `<div class="notice bad">${MK.icon('warning')}<div><b>Nothing was restored.</b> ${esc(restored.error)}</div></div>
          <button class="btn" type="button" id="backupRestoreBack">Back</button>`;
        $('#backupRestoreBack').addEventListener('click', () => { restored = null; renderRestore(); });
        return;
      }
      const nothing = restored.written + restored.removed === 0;
      box.innerHTML = `
        <div class="empty-state small">
          <div class="empty-art">${MK.icon('check-circle')}</div>
          <h4>${nothing ? 'Everything already matches the backup' : 'Restored'}</h4>
          <p>${nothing ? 'No file had to be changed.' : `${plural(restored.written, 'file')} restored${restored.removed ? ', ' + plural(restored.removed, 'file') + ' removed' : ''}, ${restored.unchanged} already the same.`}
          ${restored.preBackupName ? `<br>Your data from before is in <b>${esc(restored.preBackupName)}</b>, listed below.` : ''}
          ${nothing ? '' : '<br><b>Restart MultiKey Dashboard</b> to use the restored settings.'}</p>
          ${nothing ? '' : `<button class="btn btn-primary" type="button" id="backupRestart">${MK.icon('refresh-cw')}Restart MultiKey</button>`}
          <button class="btn" type="button" id="backupRestoreDone">Done</button>
        </div>`;
      const restart = $('#backupRestart');
      if (restart) restart.addEventListener('click', () => { MK.toast('Restarting...', 'info'); setTimeout(() => MK.send('app.restart'), 200); });
      $('#backupRestoreDone').addEventListener('click', () => { restored = null; inspected = null; renderRestore(); });
      return;
    }
    if (!inspected) {
      box.innerHTML = `
        <div class="empty-state small">
          <div class="empty-art">${MK.icon('archive')}</div>
          <h4>Restore from a backup file</h4>
          <p>Pick a <b>.mkbackup</b> file. It is checked first, and you see what would change before anything does.</p>
          <button class="btn btn-primary" type="button" id="backupPick">${MK.icon('folder-open')}Choose a backup...</button>
        </div>`;
      $('#backupPick').addEventListener('click', () => { restored = null; restorePassword = ''; MK.send('backup.pick', {}); });
      return;
    }

    const i = inspected;
    if (!i.ok && i.needPassword) {
      box.innerHTML = `
        <div class="backup-file">${MK.icon('lock-key')}<div><strong>${esc(i.name)}</strong><span>Password-protected${i.created ? ' · saved ' + esc(when(i.created)) : ''}${i.appVersion ? ' · version ' + esc(i.appVersion) : ''}</span></div></div>
        ${i.code === 'wrong-password' ? `<div class="notice bad">${MK.icon('warning')}<div>${esc(i.error)}</div></div>` : ''}
        <label class="field"><span>Backup password</span><input class="text-input" type="password" id="backupRestorePassword" autocomplete="off"></label>
        <div class="row backup-actions">
          <button class="btn btn-primary" type="button" id="backupUnlock">${MK.icon('lock-key')}Open the backup</button>
          <button class="btn" type="button" id="backupCancel">Cancel</button>
        </div>`;
      const input = $('#backupRestorePassword');
      const go = () => { if (input.value) inspect(i.path, input.value); };
      $('#backupUnlock').addEventListener('click', go);
      input.addEventListener('keydown', (e) => { if (e.key === 'Enter') go(); });
      $('#backupCancel').addEventListener('click', () => { inspected = null; renderRestore(); });
      return;
    }
    if (!i.ok) {
      box.innerHTML = `
        <div class="backup-file">${MK.icon('archive')}<div><strong>${esc(i.name)}</strong><span>Refused</span></div></div>
        <div class="notice bad">${MK.icon('warning')}<div><b>This backup was refused.</b> ${esc(i.error)}</div></div>
        <button class="btn" type="button" id="backupCancel">Choose another file</button>`;
      $('#backupCancel').addEventListener('click', () => { inspected = null; renderRestore(); });
      return;
    }

    const cats = i.categories.map((c) => {
      const parts = [];
      if (c.change) parts.push(`${c.change} changed`);
      if (c.add) parts.push(`${c.add} added back`);
      if (c.remove) parts.push(`${c.remove} newer removed`);
      if (!parts.length) parts.push('already the same');
      const touched = c.change + c.add + c.remove > 0;
      return `
        <label class="list-row backup-cat">
          <input type="checkbox" data-cat="${esc(c.id)}" ${touched ? 'checked' : ''} ${touched ? '' : 'disabled'}>
          <div class="list-main"><strong>${esc(c.label)}</strong><span>${plural(c.files, 'file')}, ${MK.formatBytes(c.bytes)} · ${esc(parts.join(', '))}</span></div>
          <span class="badge ${touched ? 'warn' : 'ok'}">${touched ? 'Will change' : 'Same'}</span>
        </label>`;
    }).join('');
    const from = i.samePc === true ? 'this PC' : i.samePc === false ? 'another PC' : 'the setup program';
    const anyChange = i.categories.some((c) => c.change + c.add + c.remove > 0);
    box.innerHTML = `
      <div class="backup-file">${MK.icon(i.encrypted ? 'lock-key' : 'archive')}<div><strong>${esc(i.name)}</strong>
        <span>Saved ${esc(when(i.created))} on ${from}${i.appVersion ? ' · version ' + esc(i.appVersion) : ''} · ${MK.formatBytes(i.size)}${i.encrypted ? ' · password-protected' : ''}</span></div>
        <span class="badge ok"><span class="dot"></span>Checked</span></div>
      ${i.samePc === false && i.protectedValues > 0 ? `
        <div class="notice warn">${MK.icon('key')}<div><b>${secrets(i.protectedValues)} must be entered again after restoring.</b>
          They were locked to the other PC by Windows and cannot be read here.<ul class="backup-where">${protectedList(i.protectedNotes)}</ul></div></div>` : ''}
      ${i.legacy && i.ignored ? `<p class="hint">${plural(i.ignored, 'file')} in this older copy (downloaded tools, caches, logs) are not restored.</p>` : ''}
      <div class="list backup-list">${cats}</div>
      <p class="hint">Ticked parts are put back exactly as they were in the backup. Before anything changes, your current data is copied to the backups folder (before-restore), so you can go back.</p>
      <div class="row backup-actions">
        <button class="btn btn-primary" type="button" id="backupDoRestore" ${anyChange ? '' : 'disabled'}>${MK.icon('clock-counter-clockwise')}Restore the ticked parts</button>
        <button class="btn" type="button" id="backupCancel">Cancel</button>
      </div>`;
    $('#backupCancel').addEventListener('click', () => { inspected = null; renderRestore(); });
    $('#backupDoRestore').addEventListener('click', () => {
      const categories = Array.from(box.querySelectorAll('input[data-cat]:checked')).map((el) => el.dataset.cat);
      if (!categories.length) { MK.toast('Tick at least one part to restore.', 'info'); return; }
      confirmRestore(i, categories);
    });
  }

  function confirmRestore(i, categories) {
    const overlay = document.createElement('div');
    overlay.className = 'overlay';
    overlay.innerHTML = `
      <div class="modal-card backup-modal" role="dialog" aria-modal="true" aria-label="Restore backup">
        <div class="modal-head"><h3>Restore ${plural(categories.length, 'part')} from this backup?</h3></div>
        <div class="modal-body">
          <p>The ticked parts are replaced with the ones saved on ${esc(when(i.created))}. Your current data is copied to the backups folder first.</p>
          <p class="hint">MultiKey Dashboard needs a restart afterwards.</p>
        </div>
        <div class="modal-foot"><div class="modal-foot-right">
          <button class="btn" type="button" data-act="cancel">Cancel</button>
          <button class="btn btn-primary" type="button" data-act="ok">Restore</button>
        </div></div>
      </div>`;
    const close = () => overlay.remove();
    overlay.addEventListener('click', (e) => {
      const act = e.target.closest('[data-act]');
      if (e.target === overlay || (act && act.dataset.act === 'cancel')) close();
      else if (act && act.dataset.act === 'ok') {
        close();
        MK.send('backup.restore', { path: i.path, password: restorePassword, categories });
      }
    });
    overlay.addEventListener('keydown', (e) => { if (e.key === 'Escape') close(); });
    document.body.appendChild(overlay);
    overlay.querySelector('[data-act="ok"]').focus();
  }

  function renderCopies() {
    const box = $('#backupCopies');
    if (!box || !state) return;
    const names = { 'before-update': 'Before an update', 'before-restore': 'Before a restore', backup: 'Backup' };
    box.innerHTML = state.copies.length ? state.copies.map((c) => `
      <div class="list-row">
        <span class="list-icon">${MK.icon(c.kind === 'backup' ? 'archive' : 'clock-counter-clockwise')}</span>
        <div class="list-main"><strong>${esc(names[c.kind] || c.kind)} · ${esc(when(c.modifiedUtc))}</strong><span class="mono">${esc(c.name)} · ${MK.formatBytes(c.size)}</span></div>
        <button class="btn btn-sm" type="button" data-restore="${esc(c.path)}">${MK.icon('clock-counter-clockwise')}Restore</button>
        <button class="btn btn-sm btn-danger" type="button" data-delete="${esc(c.name)}">${MK.icon('trash-2')}Delete</button>
      </div>`).join('')
      : '<div class="list-empty">No automatic copies yet. One is made before every update and before every restore.</div>';
    box.querySelectorAll('[data-restore]').forEach((b) => b.addEventListener('click', () => { inspected = null; inspect(b.dataset.restore, ''); }));
    box.querySelectorAll('[data-delete]').forEach((b) => b.addEventListener('click', () => {
      if (b.dataset.armed) { MK.send('backup.deleteCopy', { name: b.dataset.delete }); return; }
      b.dataset.armed = '1';
      b.innerHTML = MK.icon('trash-2') + 'Delete for good?';
      setTimeout(() => { if (b.isConnected) { delete b.dataset.armed; b.innerHTML = MK.icon('trash-2') + 'Delete'; } }, 4000);
    }));
  }

  /* ---------- Automatic backups ---------- */

  function renderAuto() {
    if (!$('#backupAutoOn') || !state) return;
    const s = state.settings;
    $('#backupAutoOn').checked = s.autoBackup;
    $('#backupInterval').value = s.interval;
    if (document.activeElement !== $('#backupKeep')) $('#backupKeep').value = s.keep;
    $('#backupSyncOn').checked = s.sync;
    $('#backupAutoVault').checked = s.autoVault;
    $('#backupFolder').innerHTML = s.folder
      ? `<span class="mono">${esc(s.folder)}</span>${state.oneDrive.selected ? '<span class="badge accent">OneDrive</span>' : ''}`
      : '<span class="backup-muted">No folder chosen yet</span>';
    $('#backupOneDrive').disabled = !state.oneDrive.found;
    $('#backupOneDrive').title = state.oneDrive.found ? state.oneDrive.folder : 'OneDrive is not set up on this PC';
    $('#backupOpenFolder').disabled = !s.folder;
    $('#backupRunAuto').disabled = !s.folder || Boolean(state.busy);
    $('#backupAutoPasswordState').textContent = s.hasAutoPassword ? 'Password-protected' : 'No password';
    $('#backupAutoPasswordClear').classList.toggle('hidden', !s.hasAutoPassword);

    const a = state.auto;
    const line = $('#backupAutoStatus');
    if (a.error) {
      line.className = 'status-line err';
      line.innerHTML = `${MK.icon('warning')}<span>The last automatic backup failed: ${esc(a.error)}</span>`;
    } else if (!s.folder) {
      line.className = 'status-line';
      line.innerHTML = `${MK.icon('info')}<span>Choose a folder to turn on automatic backups or syncing.</span>`;
    } else if (s.autoBackup) {
      line.className = 'status-line ok';
      line.innerHTML = `${MK.icon('check-circle')}<span>Last automatic backup: ${esc(when(a.lastUtc))}. Next: ${a.lastUtc ? esc(when(a.nextUtc)) : 'within a few minutes'}.</span>`;
    } else {
      line.className = 'status-line';
      line.innerHTML = `${MK.icon('info')}<span>Automatic backups are off.${a.lastUtc ? ' Last one: ' + esc(when(a.lastUtc)) + '.' : ''}</span>`;
    }
  }

  function saveSettings(extra) { MK.send('backup.saveSettings', extra); }

  /* ---------- Page ---------- */

  function build() {
    if (built || !root) return;
    built = true;
    root.innerHTML = `
      <div id="backupTop"></div>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="download"></i></span>
            <div><h3 data-search="update new version release upgrade latest">Updates</h3><p>New versions come from the project's GitHub releases. Nothing is installed without your click.</p></div></div>
        </div>
        <div class="card-body">
          <div id="backupUpdate"></div>
          <div class="setting-row"><div><strong>Check for updates automatically</strong><span>One minute after the app starts, then once a day.</span></div>
            <label class="switch"><input type="checkbox" id="backupAutoCheck"><span class="slider"></span></label></div>
          <div class="setting-row"><div><strong>When an update is found</strong><span>Either way you are asked before anything is installed.</span></div>
            <div class="segmented" id="backupMode">
              <button type="button" data-mode="notify">Notify me only</button>
              <button type="button" data-mode="download">Download in the background</button>
            </div></div>
        </div>
      </section>

      <div class="backup-grid">
        <section class="section card">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="archive"></i></span>
              <div><h3 data-search="backup export save settings mkbackup">Back up to one file</h3><p>Settings, keys, icons, sounds and module data in a single .mkbackup file.</p></div></div>
          </div>
          <div class="card-body">
            <div id="backupContents"></div>
            <label class="backup-check"><input type="checkbox" id="backupVault"><div><strong>Include vault (encrypted)</strong><span id="backupVaultHint">The vault's files stay encrypted with your PIN.</span></div></label>
            <label class="backup-check"><input type="checkbox" id="backupClipboard"><div><strong>Include clipboard history and snippets</strong><span id="backupClipboardHint">Left out by default: Windows encrypts it for this PC and account only.</span></div></label>
            <div class="grid-2 backup-passwords">
              <label class="field"><span>Password (optional)</span><input class="text-input" type="password" id="backupPassword" autocomplete="new-password" placeholder="No password"></label>
              <label class="field"><span>Repeat the password</span><input class="text-input" type="password" id="backupPassword2" autocomplete="new-password"></label>
            </div>
            <p class="hint">With a password the whole file is encrypted (AES-256-GCM, key from PBKDF2-SHA256 with 600,000 rounds). It cannot be recovered if you forget it.</p>
            <div class="row backup-actions">
              <button class="btn btn-primary" type="button" id="backupCreate"><i data-icon="save"></i>Back up now</button>
              <button class="btn btn-quiet" type="button" id="backupBind"><i data-icon="key"></i>Bind to key</button>
            </div>
            <div id="backupCreated"></div>
          </div>
        </section>

        <section class="section card" id="backupRestoreCard">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="clock-counter-clockwise"></i></span>
              <div><h3 data-search="restore import recover settings">Restore</h3><p>Checked before use, previewed, and your current data is copied first.</p></div></div>
          </div>
          <div class="card-body"><div id="backupRestore"></div></div>
        </section>
      </div>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="cloud-arrow-up"></i></span>
            <div><h3 data-search="schedule automatic daily weekly onedrive cloud sync folder">Automatic backups and syncing</h3><p>Saved to a folder you choose. Pick one that OneDrive or another sync app keeps in step, and it reaches your other PCs. MultiKey Dashboard does not sign in to anything.</p></div></div>
        </div>
        <div class="card-body">
          <div class="setting-row"><div><strong>Backup folder</strong><span id="backupFolder"></span></div>
            <div class="row">
              <button class="btn" type="button" id="backupPickFolder"><i data-icon="folder-open"></i>Choose...</button>
              <button class="btn" type="button" id="backupOneDrive"><i data-icon="cloud"></i>Use my OneDrive folder</button>
              <button class="icon-btn" type="button" id="backupOpenFolder" title="Open the folder" aria-label="Open the folder"><i data-icon="external-link"></i></button>
            </div></div>
          <div class="setting-row"><div><strong>Back up automatically</strong><span>Runs in the background while the app is open.</span></div>
            <div class="row">
              <select class="select" id="backupInterval" aria-label="How often"><option value="daily">Every day</option><option value="weekly">Every week</option></select>
              <label class="switch"><input type="checkbox" id="backupAutoOn"><span class="slider"></span></label>
            </div></div>
          <div class="setting-row"><div><strong>Backups to keep</strong><span>Older automatic backups of this PC are deleted. Other PCs' files are never touched.</span></div>
            <input class="text-input backup-number" type="number" id="backupKeep" min="1" max="90" aria-label="Backups to keep"></div>
          <div class="setting-row"><div><strong>Sync settings between PCs</strong><span>Keeps this PC's newest backup in the folder and tells you when another PC saved a newer one. You review it first; nothing is ever restored by itself.</span></div>
            <label class="switch"><input type="checkbox" id="backupSyncOn"><span class="slider"></span></label></div>
          <div class="setting-row"><div><strong>Include the vault in automatic backups</strong><span>Its files stay encrypted with your PIN.</span></div>
            <label class="switch"><input type="checkbox" id="backupAutoVault"><span class="slider"></span></label></div>
          <div class="setting-row"><div><strong>Password for automatic backups</strong><span id="backupAutoPasswordState">No password</span></div>
            <div class="row">
              <input class="text-input backup-auto-password" type="password" id="backupAutoPassword" autocomplete="new-password" placeholder="New password" aria-label="Password for automatic backups">
              <button class="btn" type="button" id="backupAutoPasswordSet">Set</button>
              <button class="btn btn-danger hidden" type="button" id="backupAutoPasswordClear">Remove</button>
            </div></div>
          <div class="row-between backup-auto-foot">
            <div class="status-line" id="backupAutoStatus"></div>
            <button class="btn" type="button" id="backupRunAuto"><i data-icon="play"></i>Run now</button>
          </div>
        </div>
      </section>

      <section class="section card">
        <div class="card-head">
          <div class="card-title"><span class="card-icon"><i data-icon="shield-check"></i></span>
            <div><h3 data-search="before-update before-restore safety copies undo">Automatic copies</h3><p>Made before every update and every restore, in the backups folder of your data. The newest five of each are kept.</p></div></div>
          <div class="card-actions"><button class="btn btn-sm" type="button" id="backupOpenCopies"><i data-icon="folder-open"></i>Open folder</button></div>
        </div>
        <div class="list" id="backupCopies"></div>
      </section>`;
    MK.hydrate(root);

    $('#backupAutoCheck').addEventListener('change', (e) => saveSettings({ autoCheck: e.target.checked }));
    root.querySelectorAll('#backupMode button').forEach((b) => b.addEventListener('click', () => saveSettings({ updateMode: b.dataset.mode })));
    $('#backupVault').addEventListener('change', requestEstimate);
    $('#backupClipboard').addEventListener('change', requestEstimate);
    $('#backupCreate').addEventListener('click', createBackup);
    $('#backupBind').addEventListener('click', () => MK.bindKey({ type: 'backup.now', target: '', label: 'Back up settings now', name: 'Back up now' }));
    $('#backupPickFolder').addEventListener('click', () => MK.send('backup.pickFolder', {}));
    $('#backupOneDrive').addEventListener('click', () => MK.send('backup.useOneDrive', {}));
    $('#backupOpenFolder').addEventListener('click', () => MK.send('backup.openFolder', { which: 'auto' }));
    $('#backupOpenCopies').addEventListener('click', () => MK.send('backup.openFolder', { which: 'copies' }));
    $('#backupAutoOn').addEventListener('change', (e) => saveSettings({ autoBackup: e.target.checked }));
    $('#backupInterval').addEventListener('change', (e) => saveSettings({ interval: e.target.value }));
    $('#backupKeep').addEventListener('change', (e) => saveSettings({ keep: Math.min(90, Math.max(1, Number(e.target.value) || 7)) }));
    $('#backupSyncOn').addEventListener('change', (e) => saveSettings({ sync: e.target.checked }));
    $('#backupAutoVault').addEventListener('change', (e) => saveSettings({ autoVault: e.target.checked }));
    $('#backupRunAuto').addEventListener('click', () => MK.send('backup.runAuto', {}));
    $('#backupAutoPasswordSet').addEventListener('click', () => {
      const input = $('#backupAutoPassword');
      if (input.value.length < 8) { MK.toast('Use a password of at least 8 characters.', 'error'); return; }
      MK.send('backup.setAutoPassword', { password: input.value });
      input.value = '';
    });
    $('#backupAutoPasswordClear').addEventListener('click', () => MK.send('backup.setAutoPassword', { password: '' }));
    renderAll();
  }

  function renderAll() {
    renderBadge();
    if (!built || !state) return;
    renderTop();
    renderUpdate();
    renderEstimate();
    renderCreated();
    renderRestore();
    renderAuto();
    renderCopies();
    $('#backupCreate').disabled = Boolean(state.busy);
  }

  MK.registerView({
    id: 'backup',
    title: 'Backup & updates',
    subtitle: 'Back up and restore your settings, and keep the app up to date',
    icon: 'clock-counter-clockwise',
    order: 95,
    mount(el) { root = el; el.classList.add('backup-view'); },
    onShow() {
      build();
      MK.send('backup.get', {});
      requestEstimate();
    }
  });

  MK.on('backup.state', (p) => { state = p; renderAll(); });
  MK.on('backup.estimate', (p) => { estimate = p; renderEstimate(); });
  MK.on('backup.progress', (p) => { progress = p; renderCreated(); renderRestore(); });
  MK.on('backup.updateProgress', (p) => { if (state) { state.update.progress = p.percent; renderUpdate(); } });
  MK.on('backup.created', (p) => {
    created = p;
    renderCreated();
    if (p.ok && built) { $('#backupPassword').value = ''; $('#backupPassword2').value = ''; }
  });
  MK.on('backup.inspected', (p) => { inspected = p; restored = null; renderRestore(); });
  MK.on('backup.restored', (p) => {
    restored = p;
    renderRestore();
    if (p.ok) requestEstimate();
  });

  /* The palette's "Check for updates" command. */
  window.addEventListener('mk-check-updates', (event) => {
    if (event.detail) event.detail.handled = true;
    MK.send('backup.check', {});
    MK.openView('backup');
  });

  MK.registerActions([
    { type: 'backup.now', target: '', label: 'Back up settings now', icon: 'save', group: 'Backup & updates', description: 'Saves a backup to your backup folder without asking.' },
    { type: 'backup.checkupdates', target: '', label: 'Check for updates', icon: 'download', group: 'Backup & updates', description: 'Opens Backup & updates and looks for a new version.' }
  ]);

  if (MK.registerSearch) {
    MK.registerSearch([
      { id: 'backup.now', title: 'Back up now', subtitle: 'Backup & updates', keywords: 'backup export save settings mkbackup', icon: 'save', section: 'Backup & updates', command: true, run: () => { MK.send('backup.now', {}); MK.toast('Backing up...', 'info'); } },
      { id: 'backup.restore', title: 'Restore from a backup', subtitle: 'Backup & updates', keywords: 'restore import recover settings mkbackup', icon: 'clock-counter-clockwise', section: 'Backup & updates', command: true, run: () => MK.openView('backup').then(() => { restored = null; inspected = null; renderRestore(); MK.send('backup.pick', {}); }) },
      { id: 'backup.schedule', title: 'Automatic backups and OneDrive folder', subtitle: 'Backup & updates', keywords: 'schedule daily weekly onedrive cloud sync between pcs', icon: 'cloud-arrow-up', section: 'Backup & updates', view: 'backup' },
      { id: 'backup.update', title: 'Update MultiKey Dashboard', subtitle: 'Backup & updates', keywords: 'update new version release upgrade install latest', icon: 'download', section: 'Backup & updates', command: true, run: () => { MK.send('backup.check', {}); MK.openView('backup'); } },
      { id: 'backup.notes', title: "What's new (release notes)", subtitle: 'Backup & updates', keywords: 'changelog release notes version history', icon: 'sparkles', section: 'Backup & updates', run: () => MK.send('backup.openNotes', { url: state ? state.update.notes : '' }) }
    ]);
  }

  MK.send('backup.get', {});
})();
