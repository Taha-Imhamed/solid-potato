/* Studio view: teleprompter (scripts + a scrolling window hidden from screen capture) and a camera with
   background blur / removal that other apps use through OBS's virtual camera.
   Host module: Modules/Studio/StudioModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  const EFFECTS = [
    { id: 'blur', label: 'Blur', icon: 'droplet' },
    { id: 'image', label: 'Picture', icon: 'image' },
    { id: 'color', label: 'Colour', icon: 'palette' },
    { id: 'remove', label: 'Remove', icon: 'user' },
    { id: 'none', label: 'None', icon: 'ban' }
  ];

  const ui = {
    tab: 'prompter',
    visible: false,
    scripts: [],
    prompter: null,
    camera: null,
    editId: '',
    dirty: false,
    saving: false,
    wantNew: false,
    guideOpen: false,
    setup: null,
    previewUrl: ''
  };
  let root = null;
  let saveTimer = 0;
  const sendTimers = {};

  const $ = (sel) => root && root.querySelector(sel);
  const $$ = (sel) => (root ? Array.from(root.querySelectorAll(sel)) : []);
  const G = (id) => document.getElementById(id);

  function later(key, fn, ms = 140) {
    clearTimeout(sendTimers[key]);
    sendTimers[key] = setTimeout(fn, ms);
  }

  function fmtTime(sec) {
    const s = Math.max(0, Math.round(Number(sec) || 0));
    const m = Math.floor(s / 60);
    return m + ':' + String(s % 60).padStart(2, '0');
  }

  function countWords(text) {
    const m = String(text || '').match(/\S+/g);
    return m ? m.length : 0;
  }

  function setRange(input, value) {
    if (!input || document.activeElement === input) return;
    input.value = value;
    MK.setRangeFill(input);
  }

  function setChecked(sel, on) {
    const el = $(sel);
    if (el && document.activeElement !== el) el.checked = !!on;
  }

  /* ============================================================
     Markup
     ============================================================ */

  function range(id, label, min, max, step, unit) {
    return `<label class="field"><span>${label}</span>
      <div class="range-row"><input class="range" id="${id}" type="range" min="${min}" max="${max}" step="${step}">
      <span class="range-value studio-value" data-for="${id}" data-unit="${unit || ''}"></span></div></label>`;
  }

  function toggle(id, title, sub, search) {
    return `<div class="setting-row"${search ? ` data-search="${search}"` : ''}><div><strong>${title}</strong><span>${sub}</span></div>
      <label class="switch"><input type="checkbox" id="${id}"><span class="slider"></span></label></div>`;
  }

  function mount(el) {
    root = el;
    el.innerHTML = `
      <div class="studio-top">
        <div class="tabs-inline" role="tablist">
          <button type="button" data-tab="prompter" class="active"><i data-icon="scroll"></i>Teleprompter</button>
          <button type="button" data-tab="camera"><i data-icon="webcam"></i>Camera background</button>
        </div>
      </div>

      <div class="studio-tab" data-pane="prompter">
        <div class="studio-prompter-grid">
          <div class="card">
            <div class="card-head">
              <div class="card-title"><span class="card-icon"><i data-icon="file-text"></i></span><div><h3>Scripts</h3></div></div>
              <div class="card-actions">
                <button class="btn btn-sm" id="studioImport" type="button" title="Import .txt, .md or .docx"><i data-icon="upload"></i>Import</button>
                <button class="btn btn-primary btn-sm" id="studioNew" type="button"><i data-icon="plus"></i>New</button>
              </div>
            </div>
            <div class="card-body"><div class="list studio-scripts" id="studioScripts"></div></div>
          </div>

          <div class="card">
            <div class="card-head">
              <div class="card-title"><span class="card-icon"><i data-icon="scroll"></i></span><div><h3>Script</h3><p id="studioEditMeta">Nothing selected</p></div></div>
              <div class="card-actions">
                <span class="hint" id="studioSaved"></span>
                <button class="icon-btn danger" id="studioDelete" type="button" title="Delete this script"><i data-icon="trash"></i></button>
              </div>
            </div>
            <div class="card-body stack studio-editor">
              <input class="text-input" id="studioTitle" type="text" maxlength="120" placeholder="Title" aria-label="Script title">
              <textarea class="input studio-text" id="studioText" placeholder="Write or paste your script here. Blank lines make pauses." aria-label="Script text" spellcheck="true"></textarea>
              <div class="row-between studio-editor-foot">
                <span class="hint" id="studioCount"></span>
                <div class="row">
                  <button class="btn" id="studioOpen" type="button"><i data-icon="external-link"></i>Show in prompter</button>
                  <button class="btn btn-primary" id="studioStart" type="button"><i data-icon="play"></i>Start</button>
                </div>
              </div>
            </div>
          </div>
        </div>

        <div class="card section">
          <div class="card-head">
            <div class="card-title"><span class="card-icon"><i data-icon="play"></i></span><div><h3>Prompter window</h3><p id="studioPrompterSub">Closed</p></div></div>
            <div class="card-actions"><span class="badge" id="studioCaptureBadge"></span></div>
          </div>
          <div class="card-body stack">
            <div class="studio-transport">
              <button class="btn" data-cmd="show" type="button" id="studioShow"><i data-icon="external-link"></i><span>Open window</span></button>
              <button class="btn btn-primary" data-cmd="toggle" type="button" id="studioToggle"><i data-icon="play"></i><span>Start</span></button>
              <button class="btn" data-cmd="restart" type="button" title="Back to the top"><i data-icon="rotate-ccw"></i>Restart</button>
              <button class="btn" data-cmd="back" type="button" title="Back one line"><i data-icon="chevron-up"></i>Line back</button>
              <button class="btn" data-cmd="forward" type="button" title="Forward one line"><i data-icon="chevron-down"></i>Line forward</button>
              <button class="btn btn-quiet" id="studioBind" type="button"><i data-icon="keyboard"></i>Bind to key</button>
            </div>
            <div class="studio-progress">
              <div class="meter"><span id="studioProgress" style="width:0%"></span></div>
              <span class="hint" id="studioRemaining"></span>
            </div>

            <div class="studio-controls">
              ${range('studioWpm', 'Speed', 40, 400, 5, ' wpm')}
              ${range('studioFont', 'Font size', 16, 160, 1, ' px')}
              ${range('studioSpacing', 'Line spacing', 1, 3, 0.05, '×')}
              ${range('studioMargin', 'Side margins', 0, 400, 4, ' px')}
              ${range('studioOpacity', 'Background opacity', 0, 100, 1, '%')}
              <label class="field"><span>Text colour</span>
                <div class="row"><input class="studio-color" id="studioColor" type="color" aria-label="Text colour">
                <div class="studio-swatches" id="studioSwatches"></div></div></label>
              <label class="field"><span>Countdown before start</span>
                <select class="select" id="studioCountdown">
                  <option value="0">None</option><option value="3">3 seconds</option><option value="5">5 seconds</option><option value="10">10 seconds</option>
                </select></label>
            </div>

            <div class="studio-toggles">
              ${toggle('studioHide', 'Hide from recordings and screen shares', 'Screen capture does not see the prompter. You still do.', 'capture exclude screen share recording')}
              ${toggle('studioThrough', 'Click-through', 'Clicks go to the app underneath. The small control strip stays clickable.', 'click through transparent')}
              ${toggle('studioMirror', 'Mirror', 'Flip the text for a prompter glass in front of the lens.', 'mirror flip glass')}
              ${toggle('studioReadLine', 'Reading line', 'Markers that show where to read.', 'guide marker')}
              ${toggle('studioHighlight', 'Follow highlight', 'Dim everything except the line being read.', 'highlight current line')}
              ${toggle('studioWheel', 'Scroll with the mouse wheel', 'Wheel over the prompter moves the text. Not while click-through is on.', 'mouse wheel scroll')}
            </div>

            <div class="notice" id="studioCaptureNote"><i data-icon="eye-off"></i><div>
              <b>What "hidden" covers.</b> Windows leaves the prompter out of screen capture: OBS, Teams, Zoom, Discord, Snipping Tool and this app's recorder
              (Windows 10 version 2004 or newer). A phone or camera pointed at the monitor still sees it, and so does remote-desktop software that reads the screen another way.
            </div></div>
          </div>
        </div>
      </div>

      <div class="studio-tab hidden" data-pane="camera">
        <div class="studio-camera-grid">
          <div class="stack">
            <div class="card">
              <div class="card-head">
                <div class="card-title"><span class="card-icon"><i data-icon="webcam"></i></span><div><h3>Preview</h3><p id="studioCamSub">Off</p></div></div>
                <div class="card-actions">
                  <span class="badge" id="studioRouteBadge"></span>
                  <button class="btn btn-sm" id="studioPreviewBtn" type="button"><i data-icon="play"></i><span>Preview</span></button>
                </div>
              </div>
              <div class="card-body stack">
                <div class="studio-preview" id="studioPreview"></div>
                <div class="studio-perf">
                  <div class="stat-tile"><div class="stat-label"><i data-icon="gauge"></i>Frames</div><div class="stat-value" id="studioFps">–</div><div class="stat-sub">per second, target 30</div></div>
                  <div class="stat-tile"><div class="stat-label"><i data-icon="timer"></i>Per frame</div><div class="stat-value" id="studioMs">–</div><div class="stat-sub" id="studioMsSub">milliseconds</div></div>
                  <div class="stat-tile"><div class="stat-label"><i data-icon="cpu"></i>CPU</div><div class="stat-value" id="studioCpu">–</div><div class="stat-sub">whole app, all cores</div></div>
                </div>
                <div class="row-between studio-vcam">
                  <div class="status-line" id="studioVcamStatus"></div>
                  <div class="row">
                    <button class="btn btn-quiet btn-sm" id="studioBindCam" type="button"><i data-icon="keyboard"></i>Bind to key</button>
                    <button class="btn btn-primary" id="studioVcamBtn" type="button"><i data-icon="video"></i><span>Start virtual camera</span></button>
                  </div>
                </div>
              </div>
            </div>

            <div class="card">
              <div class="card-head">
                <div class="card-title"><span class="card-icon"><i data-icon="link"></i></span><div><h3>Output to other apps</h3><p id="studioRouteSub"></p></div></div>
                <div class="card-actions"><button class="btn btn-sm" id="studioGuideBtn" type="button"><i data-icon="circle-help"></i>How do I set this up?</button></div>
              </div>
              <div class="card-body stack">
                <div class="notice" id="studioRouteNote"></div>
                <div class="studio-obs">
                  <label class="field"><span>OBS address</span><input class="text-input" id="studioObsHost" type="text" maxlength="253" spellcheck="false"></label>
                  <label class="field"><span>Port</span><input class="text-input" id="studioObsPort" type="number" min="1" max="65535"></label>
                  <label class="field"><span>WebSocket password</span><input class="text-input" id="studioObsPass" type="password" autocomplete="off" placeholder="Leave empty to keep"></label>
                </div>
                <div class="row-between">
                  <div class="status-line" id="studioObsStatus"></div>
                  <div class="row">
                    <button class="btn btn-sm" id="studioObsFill" type="button" title="Read the port and password from OBS's own settings on this PC"><i data-icon="download"></i>Fill from OBS</button>
                    <button class="btn btn-sm" id="studioObsSave" type="button"><i data-icon="link"></i>Connect</button>
                  </div>
                </div>
                ${toggle('studioRestore', 'Go back to my scene when stopping', 'OBS returns to the scene that was live before.', 'obs scene restore')}
              </div>
            </div>
          </div>

          <div class="stack">
            <div class="card">
              <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="video"></i></span><div><h3>Source</h3><p>Where the picture comes from</p></div></div></div>
              <div class="card-body stack">
                <div class="tabs-inline studio-wide" id="studioSource">
                  <button type="button" data-source="camera"><i data-icon="webcam"></i>Camera</button>
                  <button type="button" data-source="file"><i data-icon="film-slate"></i>Test with a video file / image</button>
                </div>
                <div id="studioSourceCamera" class="stack">
                  <div class="row"><select class="select studio-grow" id="studioCameraSelect" aria-label="Camera"></select>
                    <button class="icon-btn" id="studioCamRefresh" type="button" title="Look for cameras again"><i data-icon="refresh-cw"></i></button></div>
                  <p class="hint" id="studioCameraHint"></p>
                </div>
                <div id="studioSourceFile" class="stack hidden">
                  <div class="row"><button class="btn" id="studioPickFile" type="button"><i data-icon="folder-open"></i>Choose file</button><span class="hint studio-ellipsis" id="studioFileName"></span></div>
                  <p class="hint">A video (MP4 works best) plays in a loop without sound; a picture is a still frame. Nothing is uploaded.</p>
                </div>
              </div>
            </div>

            <div class="card">
              <div class="card-head"><div class="card-title"><span class="card-icon"><i data-icon="sparkles"></i></span><div><h3>Background</h3><p id="studioModelSub"></p></div></div></div>
              <div class="card-body stack">
                <div class="tabs-inline studio-wide" id="studioEffect">
                  ${EFFECTS.map((e) => `<button type="button" data-effect="${e.id}"><i data-icon="${e.icon}"></i>${e.label}</button>`).join('')}
                </div>
                <div id="studioEffectBlur">${range('studioBlur', 'Blur strength', 0, 100, 1, '%')}</div>
                <div id="studioEffectImage" class="row hidden"><button class="btn" id="studioPickImage" type="button"><i data-icon="image"></i>Choose picture</button><span class="hint studio-ellipsis" id="studioImageName"></span></div>
                <div id="studioEffectColor" class="hidden"><label class="field"><span>Background colour</span>
                  <div class="row"><input class="studio-color" id="studioBgColor" type="color" aria-label="Background colour">
                  <button class="btn btn-sm" id="studioGreen" type="button">Green screen</button><button class="btn btn-sm" id="studioBlue" type="button">Blue screen</button></div></label></div>
                <p class="hint hidden" id="studioEffectRemove">The background becomes transparent in OBS (shown here as a checkerboard), so you can put yourself over a game or slides.</p>
                ${range('studioEdge', 'Edge smoothing', 0, 100, 1, '%')}
                ${range('studioTemporal', 'Flicker smoothing', 0, 100, 1, '%')}
                ${toggle('studioCamMirror', 'Mirror', 'Flip the picture left to right.', 'mirror flip camera')}
                ${toggle('studioAutoFrame', 'Auto-framing', 'Slowly crops in to keep you in the middle.', 'auto frame crop center stage')}
                <div class="notice hidden" id="studioModelNote"></div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="studio-guide-backdrop hidden" id="studioGuide">
        <div class="studio-guide" role="dialog" aria-modal="true" aria-labelledby="studioGuideTitle">
          <div class="studio-guide-head">
            <span class="card-icon"><i data-icon="circle-help"></i></span>
            <div><h3 id="studioGuideTitle">How do I set up the virtual camera?</h3><p>OBS turns the picture into a webcam other apps can pick. Do these once.</p></div>
            <button class="icon-btn" id="studioGuideClose" type="button" title="Close"><i data-icon="x"></i></button>
          </div>
          <div class="studio-guide-progress"><span id="studioGuideProgress"></span></div>
          <ol id="studioGuideSteps" class="studio-steps"></ol>
          <div class="studio-guide-foot">
            <span id="studioGuideCount" class="hint"></span>
            <button class="btn btn-sm" id="studioGuideRecheck" type="button"><i data-icon="refresh-cw"></i>Check again</button>
            <button class="btn btn-primary btn-sm" id="studioGuideDone" type="button">Done</button>
          </div>
        </div>
      </div>`;
    MK.hydrate(el);
    // The guide is a modal: it lives on <body> so that no scrolling ancestor clips it.
    document.querySelectorAll('body > #studioGuide').forEach((old) => old.remove());
    document.body.appendChild(el.querySelector('#studioGuide'));
    wire();
    renderAll();
    MK.send('studio.get', {});
  }

  /* ============================================================
     Events
     ============================================================ */

  function wire() {
    $$('[data-tab]').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));

    // Scripts
    $('#studioNew').addEventListener('click', () => newScript());
    $('#studioImport').addEventListener('click', () => { flushSave(); MK.send('studio.script.import', {}); });
    $('#studioScripts').addEventListener('click', (e) => {
      const row = e.target.closest('[data-script]');
      if (row) selectScript(row.dataset.script);
    });
    $('#studioTitle').addEventListener('input', markDirty);
    $('#studioText').addEventListener('input', () => { markDirty(); renderCount(); });
    $('#studioDelete').addEventListener('click', () => {
      if (!ui.editId) { clearEditor(); return; }
      const s = ui.scripts.find((x) => x.id === ui.editId);
      if (!window.confirm(`Delete the script "${s ? s.title : ''}"?`)) return;
      clearTimeout(saveTimer);
      ui.dirty = false;
      MK.send('studio.script.delete', { id: ui.editId });
      clearEditor();
    });
    $('#studioOpen').addEventListener('click', () => withSaved((id) => MK.send('studio.prompter.cmd', { cmd: 'open', id })));
    $('#studioStart').addEventListener('click', () => withSaved((id) => { MK.send('studio.prompter.cmd', { cmd: 'open', id }); MK.send('studio.prompter.cmd', { cmd: 'start', id }); }));

    // Prompter
    $$('[data-cmd]').forEach((b) => b.addEventListener('click', () => withSaved((id) => MK.send('studio.prompter.cmd', { cmd: b.dataset.cmd, id: b.dataset.cmd === 'show' ? id : '' }), true)));
    $('#studioBind').addEventListener('click', () => MK.bindKey({ type: 'studio.prompter', target: 'toggle', label: 'Teleprompter: start / pause', name: 'Teleprompter' }));
    const pset = (patch, key) => later('p' + key, () => MK.send('studio.prompter.set', patch));
    const bindRange = (id, name, map) => {
      const input = $('#' + id);
      input.addEventListener('input', () => {
        MK.setRangeFill(input);
        showValue(input);
        pset({ [name]: map ? map(Number(input.value)) : Number(input.value) }, name);
      });
    };
    bindRange('studioWpm', 'wpm');
    bindRange('studioFont', 'fontSize');
    bindRange('studioSpacing', 'lineSpacing');
    bindRange('studioMargin', 'margin');
    bindRange('studioOpacity', 'backOpacity', (v) => v / 100);
    $('#studioColor').addEventListener('input', (e) => pset({ textColor: e.target.value }, 'color'));
    $('#studioSwatches').addEventListener('click', (e) => {
      const b = e.target.closest('[data-color]');
      if (b) MK.send('studio.prompter.set', { textColor: b.dataset.color });
    });
    $('#studioCountdown').addEventListener('change', (e) => MK.send('studio.prompter.set', { countdown: Number(e.target.value) }));
    const bindSwitch = (id, name) => $('#' + id).addEventListener('change', (e) => MK.send('studio.prompter.set', { [name]: e.target.checked }));
    bindSwitch('studioHide', 'hideFromCapture');
    bindSwitch('studioThrough', 'clickThrough');
    bindSwitch('studioMirror', 'mirror');
    bindSwitch('studioReadLine', 'guide');
    bindSwitch('studioHighlight', 'highlight');
    bindSwitch('studioWheel', 'wheel');

    // Camera
    const cset = (patch, key) => later('c' + key, () => MK.send('studio.camera.set', patch), 90);
    $('#studioPreviewBtn').addEventListener('click', () => MK.send('studio.camera.preview', { on: !(ui.camera && ui.camera.preview) }));
    $('#studioVcamBtn').addEventListener('click', () => MK.send(ui.camera && ui.camera.vcam ? 'studio.camera.stop' : 'studio.camera.start', {}));
    $('#studioBindCam').addEventListener('click', () => MK.bindKey({ type: 'studio.camera', target: 'toggle', label: 'Virtual camera: on / off', name: 'Virtual camera' }));
    $('#studioSource').addEventListener('click', (e) => {
      const b = e.target.closest('[data-source]');
      if (b) MK.send('studio.camera.set', { source: b.dataset.source });
    });
    $('#studioCameraSelect').addEventListener('change', (e) => MK.send('studio.camera.set', { cameraId: e.target.value }));
    $('#studioCamRefresh').addEventListener('click', () => MK.send('studio.camera.refresh', {}));
    $('#studioPickFile').addEventListener('click', () => MK.send('studio.camera.pickFile', {}));
    $('#studioPickImage').addEventListener('click', () => MK.send('studio.camera.pickImage', {}));
    $('#studioEffect').addEventListener('click', (e) => {
      const b = e.target.closest('[data-effect]');
      if (b) MK.send('studio.camera.set', { effect: b.dataset.effect });
    });
    const camRange = (id, name) => {
      const input = $('#' + id);
      input.addEventListener('input', () => { MK.setRangeFill(input); showValue(input); cset({ [name]: Number(input.value) }, name); });
    };
    camRange('studioBlur', 'blurStrength');
    camRange('studioEdge', 'edgeSmooth');
    camRange('studioTemporal', 'temporal');
    $('#studioBgColor').addEventListener('input', (e) => cset({ color: e.target.value }, 'color'));
    $('#studioGreen').addEventListener('click', () => MK.send('studio.camera.set', { color: '#00B140' }));
    $('#studioBlue').addEventListener('click', () => MK.send('studio.camera.set', { color: '#0047BB' }));
    const camSwitch = (id, name) => $('#' + id).addEventListener('change', (e) => MK.send('studio.camera.set', { [name]: e.target.checked }));
    camSwitch('studioCamMirror', 'mirror');
    camSwitch('studioAutoFrame', 'autoFrame');
    camSwitch('studioRestore', 'restoreScene');
    $('#studioObsSave').addEventListener('click', () => {
      const payload = { host: $('#studioObsHost').value.trim(), port: Number($('#studioObsPort').value) || 4455 };
      const pass = $('#studioObsPass').value;
      if (pass.length) payload.password = pass;
      MK.send('studio.camera.obs', payload);
      $('#studioObsPass').value = '';
    });
    $('#studioObsFill').addEventListener('click', () => MK.send('studio.camera.obsFill', {}));
    $('#studioModelNote').addEventListener('click', (e) => { if (e.target.closest('[data-model]')) MK.send('studio.camera.model', {}); });

    // Guide
    G('studioGuideBtn').addEventListener('click', openGuide);
    G('studioGuideClose').addEventListener('click', closeGuide);
    G('studioGuideDone').addEventListener('click', closeGuide);
    G('studioGuideRecheck').addEventListener('click', () => { ui.setup = null; renderGuide(); MK.send('studio.camera.setup', {}); });
    G('studioGuide').addEventListener('mousedown', (e) => { if (e.target.id === 'studioGuide') closeGuide(); });
    G('studioGuideSteps').addEventListener('click', (e) => {
      const b = e.target.closest('[data-do]');
      if (!b) return;
      if (b.dataset.do === 'obs') MK.send('studio.camera.open', { target: 'obs' });
      else if (b.dataset.do === 'fill') MK.send('studio.camera.obsFill', {});
      else if (b.dataset.do === 'model') MK.send('studio.camera.model', {});
      setTimeout(() => MK.send('studio.camera.setup', {}), 1500);
    });
    document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && ui.guideOpen) closeGuide(); });
  }

  function setTab(tab) {
    ui.tab = tab === 'camera' ? 'camera' : 'prompter';
    $$('[data-tab]').forEach((b) => b.classList.toggle('active', b.dataset.tab === ui.tab));
    $$('[data-pane]').forEach((p) => p.classList.toggle('hidden', p.dataset.pane !== ui.tab));
    if (ui.visible) MK.send('studio.watch', { on: true, tab: ui.tab });
  }

  /* ============================================================
     Scripts and the editor
     ============================================================ */

  function markDirty() {
    ui.dirty = true;
    $('#studioSaved').textContent = '';
    clearTimeout(saveTimer);
    saveTimer = setTimeout(flushSave, 900);
  }

  function flushSave() {
    clearTimeout(saveTimer);
    if (!ui.dirty || !root) return;
    const title = $('#studioTitle').value.trim();
    const text = $('#studioText').value;
    if (!ui.editId && !title && !text.trim()) { ui.dirty = false; return; }
    ui.dirty = false;
    ui.saving = true;
    ui.wantNew = !ui.editId;
    MK.send('studio.script.save', { id: ui.editId, title: title || firstLine(text), text });
  }

  function firstLine(text) {
    const line = String(text || '').split('\n').map((s) => s.trim()).find((s) => s.length) || '';
    return line.slice(0, 60);
  }

  /** Runs fn(scriptId) once the editor's script is saved. `loose` also runs without a script. */
  function withSaved(fn, loose) {
    if (ui.dirty || (!ui.editId && $('#studioText').value.trim())) {
      ui.dirty = true;
      ui.afterSave = fn;
      flushSave();
      return;
    }
    if (!ui.editId && !loose) { MK.toast('Write a script first.', 'info'); return; }
    fn(ui.editId);
  }

  function newScript() {
    flushSave();
    clearEditor();
    $('#studioTitle').focus();
  }

  function clearEditor() {
    ui.editId = '';
    ui.dirty = false;
    $('#studioTitle').value = '';
    $('#studioText').value = '';
    $('#studioSaved').textContent = '';
    renderScripts();
    renderCount();
  }

  function selectScript(id) {
    if (id === ui.editId) return;
    flushSave();
    ui.editId = id;
    renderScripts();
    MK.send('studio.script.get', { id });
  }

  function renderScripts() {
    const box = $('#studioScripts');
    if (!box) return;
    const wpm = (ui.prompter && ui.prompter.settings && ui.prompter.settings.wpm) || 140;
    if (!ui.scripts.length) {
      box.innerHTML = `<div class="empty-state small"><div class="empty-art">${MK.icon('scroll')}</div><h4>No scripts yet</h4>
        <p>Write one on the right, or import a <b>.txt</b>, <b>.md</b> or <b>.docx</b> file.</p></div>`;
      return;
    }
    box.innerHTML = ui.scripts.map((s) => `
      <button type="button" class="list-row studio-script${s.id === ui.editId ? ' active' : ''}" data-script="${esc(s.id)}">
        <span class="list-icon">${MK.icon('file-text')}</span>
        <span class="list-main"><strong>${esc(s.title)}</strong><span>${s.words} words · about ${fmtTime(s.words * 60 / wpm)} to read</span></span>
      </button>`).join('');
  }

  function renderCount() {
    if (!root) return;
    const words = countWords($('#studioText').value);
    const wpm = (ui.prompter && ui.prompter.settings && ui.prompter.settings.wpm) || 140;
    $('#studioCount').textContent = words ? `${words} words · about ${fmtTime(words * 60 / wpm)} at ${wpm} wpm` : 'No words yet';
    const s = ui.scripts.find((x) => x.id === ui.editId);
    $('#studioEditMeta').textContent = s ? 'Changes save by themselves' : 'New script';
  }

  /* ============================================================
     Prompter
     ============================================================ */

  function showValue(input) {
    const out = root.querySelector(`.studio-value[data-for="${input.id}"]`);
    if (!out) return;
    const v = Number(input.value);
    out.textContent = (input.step && Number(input.step) < 1 ? v.toFixed(2) : String(v)) + (out.dataset.unit || '');
  }

  const SWATCHES = ['#FFFFFF', '#FFE066', '#7CFFB2', '#8AD4FF', '#FF9E9E'];

  function renderPrompter() {
    const p = ui.prompter;
    if (!root || !p) return;
    const s = p.settings || {};
    const set = (id, v) => { const el = $('#' + id); setRange(el, v); showValue(el); };
    set('studioWpm', s.wpm);
    set('studioFont', Math.round(s.fontSize));
    set('studioSpacing', s.lineSpacing);
    set('studioMargin', Math.round(s.margin));
    set('studioOpacity', Math.round((s.backOpacity || 0) * 100));
    const color = $('#studioColor');
    if (document.activeElement !== color) color.value = (s.textColor || '#FFFFFF').toLowerCase();
    $('#studioSwatches').innerHTML = SWATCHES.map((c) => `<button type="button" class="studio-swatch${c === s.textColor ? ' active' : ''}" data-color="${c}" style="background:${c}" title="${c}" aria-label="Text colour ${c}"></button>`).join('');
    const cd = $('#studioCountdown');
    if (document.activeElement !== cd) cd.value = String([0, 3, 5, 10].includes(s.countdown) ? s.countdown : 3);
    setChecked('#studioHide', s.hideFromCapture);
    setChecked('#studioThrough', s.clickThrough);
    setChecked('#studioMirror', s.mirror);
    setChecked('#studioReadLine', s.guide);
    setChecked('#studioHighlight', s.highlight);
    setChecked('#studioWheel', s.wheel);

    const running = p.state === 'playing' || p.state === 'countdown';
    const labels = { closed: 'Closed', idle: 'Ready', countdown: `Starting in ${p.countdown}…`, playing: 'Scrolling', paused: 'Paused', finished: 'Finished' };
    $('#studioPrompterSub').textContent = labels[p.state] || '';
    $('#studioShow').querySelector('span').textContent = p.open ? 'Close window' : 'Open window';
    const tg = $('#studioToggle');
    tg.querySelector('span').textContent = running ? 'Pause' : 'Start';
    tg.querySelector('.ic').outerHTML = MK.icon(running ? 'pause' : 'play');
    $('#studioProgress').style.width = Math.round((p.progress || 0) * 100) + '%';
    $('#studioRemaining').textContent = p.open
      ? `${fmtTime(p.remainingSeconds)} left of ${fmtTime(p.totalSeconds)}`
      : `About ${fmtTime(p.totalSeconds)} to read at ${s.wpm} wpm`;
    const badge = $('#studioCaptureBadge');
    if (!p.open) { badge.className = 'badge'; badge.textContent = s.hideFromCapture ? 'Will be hidden from capture' : 'Visible in captures'; }
    else if (p.excluded) { badge.className = 'badge ok'; badge.innerHTML = '<span class="dot"></span>Hidden from capture'; }
    else { badge.className = 'badge warn'; badge.innerHTML = '<span class="dot"></span>Visible in captures'; }
    renderCount();
  }

  /* ============================================================
     Camera
     ============================================================ */

  function renderCamera() {
    const c = ui.camera;
    if (!root || !c) return;
    const s = c.settings || {};
    const m = c.model || {};
    const o = c.obs || {};

    // Preview
    const box = $('#studioPreview');
    const wantUrl = c.running && c.hasFrames && ui.visible && ui.tab === 'camera' ? c.previewUrl : '';
    if (wantUrl) {
      if (ui.previewUrl !== wantUrl) {
        ui.previewUrl = wantUrl;
        box.innerHTML = `<img class="studio-preview-img${s.effect === 'remove' ? ' alpha' : ''}" alt="Camera preview" src="${esc(wantUrl)}">`;
      }
    } else {
      ui.previewUrl = '';
      let icon = 'webcam', title = 'The camera is off', body = 'Press <b>Preview</b> to see the picture with the background effect. The camera only runs while you preview or the virtual camera is on.';
      if (c.running && c.error) { icon = s.source === 'file' ? 'film-slate' : 'video-off'; title = s.source === 'file' ? 'No test file' : 'No picture'; body = esc(c.error); }
      else if (c.running) { icon = 'webcam'; title = 'Starting…'; body = 'Waiting for the first frame.'; }
      else if (s.source === 'camera' && c.camerasKnown && !c.cameras.length) {
        icon = 'video-off'; title = 'No camera is connected';
        body = 'Plug in a webcam, or try the feature now with <b>Test with a video file / image</b> on the right.';
      }
      box.innerHTML = `<div class="empty-state studio-preview-empty"><div class="empty-art">${MK.icon(icon)}</div><h4>${title}</h4><p>${body}</p>${c.running && !c.error ? '<span class="spinner"></span>' : ''}</div>`;
    }
    const pb = $('#studioPreviewBtn');
    pb.querySelector('span').textContent = c.preview ? 'Stop preview' : 'Preview';
    pb.querySelector('.ic').outerHTML = MK.icon(c.preview ? 'pause' : 'play');
    $('#studioCamSub').textContent = !c.running ? 'Off' : !c.hasFrames ? 'Starting…' : `${c.sourceSize} in, 1280 x 720 out` + (s.effect !== 'none' && m.state === 'ready' ? (c.person ? ' · person found' : ' · no person found') : '');

    // Performance
    $('#studioFps').textContent = c.running && c.hasFrames ? c.fps.toFixed(1) : '–';
    $('#studioMs').textContent = c.running && c.hasFrames ? c.frameMs.toFixed(1) : '–';
    $('#studioMsSub').textContent = c.running && c.hasFrames ? `ms · model ${c.inferMs.toFixed(1)} · JPEG ${c.encodeMs.toFixed(1)}` : 'milliseconds';
    $('#studioCpu').textContent = c.running ? c.cpu.toFixed(0) + '%' : '–';

    // Virtual camera
    const vb = $('#studioVcamBtn');
    vb.disabled = !!c.busy;
    vb.classList.toggle('btn-primary', !c.vcam);
    vb.classList.toggle('btn-danger-solid', !!c.vcam);
    vb.querySelector('span').textContent = c.busy ? 'Starting…' : c.vcam ? 'Stop virtual camera' : 'Start virtual camera';
    const vs = $('#studioVcamStatus');
    const badge = $('#studioRouteBadge');
    if (c.vcam && c.route === 'obs') {
      vs.className = 'status-line ok';
      vs.textContent = c.feedClients ? 'On through OBS. Pick "OBS Virtual Camera" in your app.' : 'On. Waiting for OBS to load the feed…';
      badge.className = 'badge ok'; badge.innerHTML = '<span class="dot"></span>OBS Virtual Camera';
    } else if (c.vcam && c.route === 'window') {
      vs.className = 'status-line warn';
      vs.textContent = 'On in the "MultiKey Camera" window. Share or capture that window.';
      badge.className = 'badge warn'; badge.innerHTML = '<span class="dot"></span>Window only';
    } else {
      vs.className = 'status-line';
      vs.textContent = c.busy ? 'Starting…' : 'Virtual camera off';
      badge.className = 'badge'; badge.textContent = c.nextRoute === 'obs' ? 'Ready: OBS route' : 'Ready: window route';
    }

    // Route explanation
    const note = $('#studioRouteNote');
    const connected = o.state === 'connected';
    $('#studioRouteSub').textContent = connected ? 'Through OBS Virtual Camera' : 'Through the MultiKey Camera window';
    if (connected) {
      note.className = 'notice';
      note.innerHTML = `${MK.icon('circle-check')}<div><b>OBS route active.</b> Start makes a scene "MultiKey Camera" in OBS with this picture and turns on the OBS Virtual Camera. In Discord, Zoom, Teams or OmeTV choose the camera <b>OBS Virtual Camera</b>.</div>`;
    } else if (!o.installed) {
      note.className = 'notice warn';
      note.innerHTML = `${MK.icon('triangle-alert')}<div><b>Window route active: OBS Studio is not installed.</b> Windows only lets a signed driver or an administrator-registered component be a real webcam, so this app uses the free OBS Virtual Camera for that. Without OBS, Start opens a <b>MultiKey Camera</b> window that you can share or capture.</div>`;
    } else {
      note.className = 'notice warn';
      note.innerHTML = `${MK.icon('triangle-alert')}<div><b>Window route active: OBS is ${o.running ? 'not connected' : 'not running'}.</b> ${o.running ? esc(o.error || 'Turn on its WebSocket server and enter the password below.') : 'Open OBS Studio to use the OBS Virtual Camera.'} Until then, Start opens a <b>MultiKey Camera</b> window to share or capture.</div>`;
    }
    const host = $('#studioObsHost'), port = $('#studioObsPort'), pass = $('#studioObsPass');
    if (document.activeElement !== host) host.value = o.host || '127.0.0.1';
    if (document.activeElement !== port) port.value = o.port || 4455;
    pass.placeholder = o.hasPassword ? 'Saved. Type to change' : 'Empty if OBS asks for none';
    const os = $('#studioObsStatus');
    os.className = 'status-line' + (connected ? ' ok' : o.state === 'error' ? ' err' : '');
    os.textContent = connected ? `Connected to OBS ${o.version || ''}`.trim()
      : o.state === 'connecting' ? 'Connecting to OBS…'
      : o.state === 'error' ? (o.error || 'Can\'t reach OBS')
      : !o.installed ? 'OBS Studio is not installed' : !o.running ? 'OBS is not running' : 'Not connected';
    setChecked('#studioRestore', s.restoreScene);

    // Source
    $$('#studioSource [data-source]').forEach((b) => b.classList.toggle('active', b.dataset.source === s.source));
    $('#studioSourceCamera').classList.toggle('hidden', s.source !== 'camera');
    $('#studioSourceFile').classList.toggle('hidden', s.source !== 'file');
    const sel = $('#studioCameraSelect');
    if (document.activeElement !== sel) {
      sel.innerHTML = c.cameras.length
        ? c.cameras.map((cam) => `<option value="${esc(cam.id)}"${cam.id === s.cameraId ? ' selected' : ''}>${esc(cam.name)}</option>`).join('')
        : `<option value="">${c.camerasKnown ? 'No camera found' : 'Looking for cameras…'}</option>`;
      sel.disabled = !c.cameras.length;
    }
    $('#studioCameraHint').textContent = c.cameras.length ? 'The camera light is on only while Preview or the virtual camera runs.'
      : c.camerasKnown ? 'No webcam is connected to this PC. You can still try everything with a test file.' : '';
    $('#studioFileName').textContent = c.fileName || 'No file chosen';

    // Effect
    $$('#studioEffect [data-effect]').forEach((b) => b.classList.toggle('active', b.dataset.effect === s.effect));
    $('#studioEffectBlur').classList.toggle('hidden', s.effect !== 'blur');
    $('#studioEffectImage').classList.toggle('hidden', s.effect !== 'image');
    $('#studioEffectColor').classList.toggle('hidden', s.effect !== 'color');
    $('#studioEffectRemove').classList.toggle('hidden', s.effect !== 'remove');
    $('#studioImageName').textContent = c.imageName || 'No picture chosen';
    const setR = (id, v) => { const el = $('#' + id); setRange(el, v); showValue(el); };
    setR('studioBlur', s.blurStrength);
    setR('studioEdge', s.edgeSmooth);
    setR('studioTemporal', s.temporal);
    const bg = $('#studioBgColor');
    if (document.activeElement !== bg) bg.value = (s.color || '#00B140').toLowerCase();
    setChecked('#studioCamMirror', s.mirror);
    setChecked('#studioAutoFrame', s.autoFrame);

    // Model
    const mn = $('#studioModelNote');
    const states = { ready: 'Runs on this PC, nothing is uploaded', missing: 'The model downloads on first use (0.5 MB)', downloading: 'Downloading the model…', loading: 'Loading the model…', error: 'The model is not available' };
    $('#studioModelSub').textContent = states[m.state] || '';
    if (m.state === 'error') {
      mn.className = 'notice bad';
      mn.innerHTML = `${MK.icon('triangle-alert')}<div><b>The person-detection model is not available.</b> ${esc(m.error || '')}<div class="studio-note-actions"><button class="btn btn-sm" type="button" data-model="1">${MK.icon('download')}Try again</button></div></div>`;
    } else if (m.state === 'downloading') {
      mn.className = 'notice';
      mn.innerHTML = `<span class="spinner"></span><div>Downloading ${esc(m.name)} (${esc(m.license)}), ${Math.round((m.progress || 0) * 100)}%. It is checked against a pinned SHA-256 before use.</div>`;
    } else if (m.state === 'missing') {
      mn.className = 'notice';
      mn.innerHTML = `${MK.icon('info')}<div>Background effects use <b>${esc(m.name)}</b> (${esc(m.license)}, 0.5 MB). It is downloaded once from huggingface.co when you first start the camera, and checked against a pinned SHA-256.<div class="studio-note-actions"><button class="btn btn-sm" type="button" data-model="1" ${c.running ? '' : 'disabled title="Starts with the first preview"'}>${MK.icon('download')}Download now</button></div></div>`;
    } else {
      mn.className = 'notice hidden';
      mn.innerHTML = '';
    }
    if (ui.guideOpen) renderGuide();
  }

  /* ============================================================
     Guide
     ============================================================ */

  function guideSteps(s) {
    const c = ui.camera || {};
    const o = c.obs || {};
    const connected = o.state === 'connected';
    return [
      { ok: s.obsInstalled, title: 'Install OBS Studio (free)',
        body: s.obsInstalled ? 'OBS Studio is installed.' : 'OBS provides the <b>OBS Virtual Camera</b>, the webcam other apps will see. Windows does not let an app add a webcam by itself without a driver or administrator-registered component.',
        actions: s.obsInstalled ? '' : `<button class="btn btn-sm" data-do="obs" type="button">${MK.icon('download')}Download OBS</button>` },
      { ok: s.obsRunning, title: 'Open OBS', body: s.obsRunning ? 'OBS is running.' : 'Start OBS Studio and leave it open (it can be minimised).' },
      { ok: connected, title: 'Turn on the OBS WebSocket server',
        body: connected ? `Connected to OBS on port ${esc(String(o.port || 4455))}.`
          : 'In OBS open <b>Tools &gt; WebSocket Server Settings</b>, tick <b>Enable WebSocket server</b> and press <b>Apply</b>. Then press <b>Fill from OBS</b> here, or copy the password from <b>Show Connect Info</b> into the Output card.'
            + (s.wsFound && !s.wsEnabled ? '<br><span class="studio-warn-text">OBS has the server switched off right now.</span>' : '')
            + (o.state === 'error' && o.error ? `<br><span class="studio-warn-text">${esc(o.error)}</span>` : ''),
        actions: connected ? '' : `<button class="btn btn-sm" data-do="fill" type="button">${MK.icon('download')}Fill from OBS</button>` },
      { ok: s.modelReady, title: 'Person-detection model',
        body: s.modelReady ? 'The model is on this PC and passed its integrity check.' : 'A 0.5 MB model (MediaPipe Selfie Segmentation, Apache-2.0) is downloaded once and checked against a pinned SHA-256.',
        actions: s.modelReady || !c.running ? '' : `<button class="btn btn-sm" data-do="model" type="button">${MK.icon('download')}Download now</button>` },
      { ok: s.sourceOk, title: s.source === 'file' ? 'Choose a test file' : 'Connect a camera',
        body: s.sourceOk ? (s.source === 'file' ? 'A test file is chosen.' : `${s.cameras} camera${s.cameras === 1 ? '' : 's'} found.`)
          : s.source === 'file' ? 'Pick a video or picture in the Source card.' : 'No webcam is connected. Plug one in, or switch the Source card to <b>Test with a video file / image</b>.' },
      { ok: s.vcam && s.route === 'obs', title: 'Press Start virtual camera',
        body: s.vcam && s.route === 'obs' ? 'The OBS Virtual Camera is showing your picture.' : 'This app creates the scene <b>MultiKey Camera</b> in OBS and starts the OBS Virtual Camera for you.' },
      { ok: null, title: 'Pick the camera in your app', body: 'In Discord, Zoom, Teams, Meet or OmeTV choose the camera <b>OBS Virtual Camera</b>. If it is not listed, restart that app once.' }
    ];
  }

  function renderGuide() {
    const box = G('studioGuideSteps');
    if (!box) return;
    if (!ui.setup) {
      box.innerHTML = '<li class="studio-step-loading"><span class="spinner"></span>Checking this PC…</li>';
      G('studioGuideCount').textContent = '';
      G('studioGuideProgress').style.width = '0%';
      return;
    }
    const list = guideSteps(ui.setup);
    const checkable = list.filter((st) => st.ok !== null);
    const done = checkable.filter((st) => st.ok).length;
    box.innerHTML = list.map((st, i) => {
      const state = st.ok === null ? 'info' : st.ok ? 'ok' : 'todo';
      const icon = state === 'ok' ? 'circle-check' : state === 'info' ? 'info' : 'circle-dashed';
      return `<li class="studio-step ${state}">
        <span class="studio-step-mark">${MK.icon(icon)}</span>
        <div class="studio-step-main"><strong><em>${i + 1}</em>${esc(st.title)}</strong><p>${st.body}</p>
        ${st.actions ? `<div class="studio-step-actions">${st.actions}</div>` : ''}</div></li>`;
    }).join('');
    G('studioGuideCount').textContent = `${done} of ${checkable.length} ready`;
    G('studioGuideProgress').style.width = (checkable.length ? (done / checkable.length) * 100 : 0) + '%';
  }

  function openGuide() {
    ui.guideOpen = true;
    ui.setup = null;
    G('studioGuide').classList.remove('hidden');
    renderGuide();
    MK.send('studio.camera.setup', {});
  }

  function closeGuide() {
    ui.guideOpen = false;
    G('studioGuide').classList.add('hidden');
  }

  function renderAll() {
    renderScripts();
    renderPrompter();
    renderCamera();
    renderCount();
  }

  /* ============================================================
     Host messages
     ============================================================ */

  MK.on('studio.state', (p) => {
    ui.scripts = p.scripts || [];
    ui.prompter = p.prompter;
    ui.camera = p.camera;
    if (root && !ui.editId && !ui.dirty && !$('#studioText').value) {
      const id = (p.prompter && p.prompter.scriptId) || (ui.scripts[0] && ui.scripts[0].id) || '';
      if (id && ui.scripts.some((s) => s.id === id)) { ui.editId = id; MK.send('studio.script.get', { id }); }
    }
    renderAll();
  });
  MK.on('studio.scripts', (p) => { ui.scripts = p.scripts || []; renderScripts(); renderCount(); });
  MK.on('studio.script', (p) => {
    if (!root || p.id !== ui.editId || ui.dirty) return;
    $('#studioTitle').value = p.title || '';
    $('#studioText').value = p.text || '';
    $('#studioSaved').textContent = '';
    renderCount();
  });
  MK.on('studio.scriptSaved', (p) => {
    if (p.imported) {
      ui.editId = p.id;
      ui.dirty = false;
      MK.send('studio.script.get', { id: p.id });
    } else if (ui.saving) {
      ui.saving = false;
      if (ui.wantNew) ui.editId = p.id;
      ui.wantNew = false;
      if (root && !ui.dirty) $('#studioSaved').textContent = 'Saved';
    }
    renderScripts();
    renderCount();
    const fn = ui.afterSave;
    ui.afterSave = null;
    if (fn && ui.editId) fn(ui.editId);
  });
  MK.on('studio.prompter', (p) => { ui.prompter = p; renderPrompter(); renderScripts(); });
  MK.on('studio.camera', (p) => { ui.camera = p; renderCamera(); });
  MK.on('studio.setup', (p) => { ui.setup = p; if (ui.guideOpen) renderGuide(); });

  /* ============================================================
     Registration
     ============================================================ */

  MK.registerView({
    id: 'studio', title: 'Studio', subtitle: 'Teleprompter and a camera with background blur for calls and videos', icon: 'film-slate', order: 39,
    mount,
    onShow() {
      ui.visible = true;
      MK.send('studio.watch', { on: true, tab: ui.tab });
      MK.send('studio.get', {});
    },
    onHide() {
      ui.visible = false;
      flushSave();
      ui.previewUrl = '';
      const box = $('#studioPreview');
      if (box) box.innerHTML = '';
      MK.send('studio.watch', { on: false, tab: ui.tab });
    }
  });

  const P = (target, label, icon) => ({ type: 'studio.prompter', target, label, icon, group: 'Studio' });
  MK.registerActions([
    P('toggle', 'Teleprompter: start / pause', 'play'),
    P('start', 'Teleprompter: start', 'play'),
    P('pause', 'Teleprompter: pause', 'pause'),
    P('faster', 'Teleprompter: faster', 'chevron-up'),
    P('slower', 'Teleprompter: slower', 'chevron-down'),
    P('back', 'Teleprompter: back one line', 'skip-back'),
    P('forward', 'Teleprompter: forward one line', 'skip-forward'),
    P('restart', 'Teleprompter: restart from the top', 'rotate-ccw'),
    P('show', 'Teleprompter: open / close the window', 'scroll'),
    { type: 'studio.camera', target: 'toggle', label: 'Virtual camera: on / off', icon: 'webcam', group: 'Studio' },
    { type: 'studio.background', target: 'cycle', label: 'Camera background: next (blur, picture, none)', icon: 'sparkles', group: 'Studio' },
    { type: 'studio.background', target: 'blur', label: 'Camera background: blur', icon: 'droplet', group: 'Studio' },
    { type: 'studio.background', target: 'image', label: 'Camera background: picture', icon: 'image', group: 'Studio' },
    { type: 'studio.background', target: 'none', label: 'Camera background: none', icon: 'ban', group: 'Studio' }
  ]);

  const openTab = (tab) => MK.openView('studio').then(() => setTab(tab));
  if (MK.registerSearch) {
    MK.registerSearch([
      { id: 'studio.teleprompter', title: 'Teleprompter', subtitle: 'Studio', keywords: 'prompter script autocue read scroll speech', icon: 'scroll', section: 'Studio', run: () => openTab('prompter') },
      { id: 'studio.newScript', title: 'New teleprompter script', subtitle: 'Studio', keywords: 'write script prompter', icon: 'plus', section: 'Studio', command: true, run: () => openTab('prompter').then(newScript) },
      { id: 'studio.importScript', title: 'Import a script (.txt, .md, .docx)', subtitle: 'Studio', keywords: 'word document text prompter', icon: 'upload', section: 'Studio', command: true, run: () => openTab('prompter').then(() => MK.send('studio.script.import', {})) },
      { id: 'studio.prompterWindow', title: 'Open or close the teleprompter window', subtitle: 'Studio', keywords: 'prompter show hide', icon: 'external-link', section: 'Studio', command: true, run: () => MK.send('studio.prompter.cmd', { cmd: 'show' }) },
      { id: 'studio.cameraBackground', title: 'Camera background blur / removal', subtitle: 'Studio', keywords: 'webcam blur background remove green screen virtual camera segmentation', icon: 'webcam', section: 'Studio', run: () => openTab('camera') },
      { id: 'studio.virtualCamera', title: 'Start or stop the virtual camera', subtitle: 'Studio', keywords: 'obs virtual camera webcam zoom discord teams ometv', icon: 'video', section: 'Studio', command: true, run: () => MK.runAction({ type: 'studio.camera', target: 'toggle', label: 'Virtual camera' }) },
      { id: 'studio.cameraGuide', title: 'How do I set up the virtual camera?', subtitle: 'Studio', keywords: 'obs setup guide help', icon: 'circle-help', section: 'Studio', run: () => openTab('camera').then(openGuide) }
    ]);
  }
})();
