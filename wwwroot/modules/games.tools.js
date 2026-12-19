/* Games extras: Crosshair overlay, FPS limit (RivaTuner Statistics Server) and Keyboard-to-controller (ViGEmBus).
   Tabs inside the Games view (games.js tab host).
   Host: Modules/Games/CrosshairOverlay.cs, RtssService.cs, ControllerService.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const G = window.MKGames;
  if (!G) return;
  const esc = (s) => MK.escapeHtml(String(s ?? ''));
  /** Theme sliders (.range) paint their filled part from --fill. */
  const fillRanges = (root) => root && MK.setRangeFill && root.querySelectorAll('input.range').forEach((r) => MK.setRangeFill(r));
  document.addEventListener('input', (e) => {
    if (e.target.matches?.('.gm-panel input.range')) MK.setRangeFill?.(e.target);
  }, true);

  /* ============ Crosshair ============ */

  let xh = null;
  let xhEl = null;
  let xhDraft = null;
  let xhZoom = 4;
  let stopTheme = null;

  /** Same rules as CrosshairGeometry.cs: whole pixels relative to the centre pixel. */
  function crosshairShapes(s) {
    const t = s.thickness, g = s.gap, len = s.size;
    const off = -Math.floor(t / 2);
    const list = [];
    if (s.style === 'dot') {
      const d = Math.max(2, t * 2);
      const o = -Math.floor(d / 2);
      list.push({ ring: false, round: true, x: o, y: o, w: d, h: d, stroke: 0 });
      return list;
    }
    if (s.style === 'circle') {
      list.push({ ring: true, round: true, x: -len, y: -len, w: len * 2 + 1, h: len * 2 + 1, stroke: t });
    } else {
      if (s.style !== 't') list.push({ x: off, y: off - g - len, w: t, h: len });
      list.push({ x: off, y: off + t + g, w: t, h: len });
      list.push({ x: off - g - len, y: off, w: len, h: t });
      list.push({ x: off + t + g, y: off, w: len, h: t });
    }
    if (s.centerDot) list.push({ x: off, y: off, w: t, h: t });
    return list;
  }

  const grow = (s, o) => Object.assign({}, s, { x: s.x - o, y: s.y - o, w: s.w + o * 2, h: s.h + o * 2, stroke: s.ring ? s.stroke + o * 2 : s.stroke });

  function drawPreview() {
    const canvas = xhEl && xhEl.querySelector('#gmxXhCanvas');
    if (!canvas || !xhDraft) return;
    const box = canvas.parentElement.getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    canvas.width = Math.round(box.width * dpr);
    canvas.height = Math.round(box.height * dpr);
    const ctx = canvas.getContext('2d');
    // Backdrop follows the theme; the crosshair colours are the user's.
    ctx.fillStyle = MK.cssVar('--surface-0');
    ctx.fillRect(0, 0, canvas.width, canvas.height);
    const z = Math.max(1, Math.round(xhZoom * dpr));
    ctx.strokeStyle = MK.cssVar('--chart-grid') || MK.cssVar('--border');
    ctx.lineWidth = 1;
    const cx = Math.floor(canvas.width / 2 / z) * z;
    const cy = Math.floor(canvas.height / 2 / z) * z;
    if (xhZoom >= 3) {
      ctx.globalAlpha = 0.5;
      for (let x = cx % z; x < canvas.width; x += z) { ctx.beginPath(); ctx.moveTo(x + 0.5, 0); ctx.lineTo(x + 0.5, canvas.height); ctx.stroke(); }
      for (let y = cy % z; y < canvas.height; y += z) { ctx.beginPath(); ctx.moveTo(0, y + 0.5); ctx.lineTo(canvas.width, y + 0.5); ctx.stroke(); }
      ctx.globalAlpha = 1;
    }
    const s = xhDraft;
    const shapes = crosshairShapes(s);
    ctx.globalAlpha = (s.opacity || 100) / 100;
    const paint = (sh, color) => {
      ctx.fillStyle = color;
      ctx.strokeStyle = color;
      if (sh.ring) {
        ctx.lineWidth = sh.stroke * z;
        ctx.beginPath();
        ctx.arc(cx + (sh.x + sh.w / 2) * z, cy + (sh.y + sh.h / 2) * z, Math.max(0, (sh.w / 2 - sh.stroke / 2) * z), 0, Math.PI * 2);
        ctx.stroke();
      } else if (sh.round) {
        ctx.beginPath();
        ctx.ellipse(cx + (sh.x + sh.w / 2) * z, cy + (sh.y + sh.h / 2) * z, sh.w / 2 * z, sh.h / 2 * z, 0, 0, Math.PI * 2);
        ctx.fill();
      } else {
        ctx.fillRect(cx + sh.x * z, cy + sh.y * z, sh.w * z, sh.h * z);
      }
    };
    if (s.outline > 0) shapes.forEach((sh) => paint(grow(sh, s.outline), s.outlineColor));
    shapes.forEach((sh) => paint(sh, s.color));
    ctx.globalAlpha = 1;
  }

  const SWATCHES = ['#3DDC97', '#00FF00', '#FFFF00', '#00FFFF', '#FF00FF', '#FF3B30', '#FFFFFF', '#FF9500'];

  function mountCrosshair(el) {
    xhEl = el;
    renderCrosshair();
  }

  function renderCrosshair() {
    if (!xhEl) return;
    if (!xh) { xhEl.innerHTML = '<div class="skeleton" style="height:320px"></div>'; return; }
    xhDraft = Object.assign({}, xh.style);
    const s = xhDraft;
    const range = (key, label, min, max, unit = 'px') => `
      <label class="gmx-range"><span>${label}</span>
        <input class="range" type="range" min="${min}" max="${max}" value="${s[key]}" data-xr="${key}" /><b data-xv="${key}">${s[key]}${unit}</b></label>`;
    const binding = MK.bindingsFor('games.crosshair', 'toggle')[0];

    xhEl.innerHTML = `
      <section class="section">
        <div class="section-head">
          <div><h3>Crosshair overlay</h3><p class="section-sub">A crosshair drawn on top of your game, centred on a monitor or on the game window.</p></div>
          <div class="row">
            ${binding ? `<span class="gm-keycap" title="${esc(MK.describeBinding(binding))}">${MK.icon('keyboard')}${esc(binding.keyName)}</span>` : ''}
            <button class="btn" type="button" id="gmxXhBind">${MK.icon('keyboard')}Bind to key</button>
            <button class="btn ${xh.visible ? '' : 'btn-primary'}" type="button" id="gmxXhToggle">${MK.icon(xh.visible ? 'eye-off' : 'crosshair')}${xh.visible ? 'Hide crosshair' : 'Show crosshair'}</button>
          </div>
        </div>
        <div class="notice gmx-notice">${MK.icon('info')}<div>It shows over borderless and windowed games, not over exclusive full screen. Some anti-cheat systems dislike overlays: use it at your own risk.</div></div>
        <div class="gmx-xh-layout">
          <div class="card gmx-xh-preview-card">
            <div class="card-head"><div class="card-title"><div><h3>Preview</h3><p>Actual pixels, magnified.</p></div></div>
              <div class="card-actions"><div class="tabs-inline" id="gmxZoom">${[1, 2, 4, 8].map((z) => `<button type="button" data-zoom="${z}" class="${xhZoom === z ? 'active' : ''}">${z}x</button>`).join('')}</div></div></div>
            <div class="gmx-xh-stage"><canvas id="gmxXhCanvas" aria-label="Crosshair preview"></canvas>
              <span class="badge ${xh.visible ? 'ok' : ''} gmx-xh-state"><span class="dot"></span>${xh.visible ? 'On screen' : 'Hidden'}</span></div>
          </div>
          <div class="card">
            <div class="card-body gmx-xh-controls">
              <div class="field"><span>Style</span>
                <div class="segmented" id="gmxXhStyle">${[['cross', 'Cross'], ['dot', 'Dot'], ['circle', 'Circle'], ['t', 'T']].map(([v, l]) => `<button type="button" data-style="${v}" class="${s.style === v ? 'active' : ''}">${l}</button>`).join('')}</div></div>
              ${range('size', s.style === 'circle' ? 'Radius' : 'Length', 1, 40)}
              ${range('gap', 'Gap', 0, 30)}
              ${range('thickness', 'Thickness', 1, 10)}
              ${range('outline', 'Outline', 0, 4)}
              ${range('opacity', 'Opacity', 10, 100, '%')}
              <div class="gmx-colors">
                <label class="field"><span>Colour</span><div class="gmx-color-row"><input type="color" id="gmxXhColor" value="${esc(s.color)}" />
                  <div class="gmx-swatches">${SWATCHES.map((c) => `<button type="button" class="gmx-swatch" style="background:${c}" data-swatch="${c}" title="${c}"></button>`).join('')}</div></div></label>
                <label class="field"><span>Outline colour</span><input type="color" id="gmxXhOutline" value="${esc(s.outlineColor)}" /></label>
              </div>
              <label class="setting-row"><div><strong>Centre dot</strong><span>Adds a dot to cross, circle and T.</span></div>
                <span class="switch"><input type="checkbox" id="gmxXhDot" ${s.centerDot ? 'checked' : ''} ${s.style === 'dot' ? 'disabled' : ''} /><span class="slider"></span></span></label>
              <div class="gmx-two">
                <label class="field"><span>Position</span><select class="select" id="gmxXhAnchor">
                  <option value="monitor" ${xh.anchor !== 'game' ? 'selected' : ''}>Centre of a monitor</option>
                  <option value="game" ${xh.anchor === 'game' ? 'selected' : ''}>Centre of the game window</option></select></label>
                <label class="field"><span>Monitor</span><select class="select" id="gmxXhMonitor" ${xh.anchor === 'game' ? 'disabled' : ''}>
                  ${(xh.monitors || []).map((m) => `<option value="${esc(m.primary ? '' : m.id)}" ${(xh.monitor || '') === (m.primary ? '' : m.id) ? 'selected' : ''}>${esc(m.name)} \u00B7 ${m.width}\u00D7${m.height}</option>`).join('')}</select></label>
              </div>
            </div>
          </div>
        </div>
        <div class="card gmx-card">
          <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('save')}</div><div><h3>Presets</h3><p>Save the current crosshair and switch between them.</p></div></div>
            <div class="card-actions"><input class="text-input gmx-preset-name" id="gmxPresetName" maxlength="40" placeholder="Preset name" />
              <button class="btn" type="button" id="gmxPresetSave">${MK.icon('save')}Save preset</button></div></div>
          <div class="card-body"><div class="gmx-presets">${(xh.presets || []).map(presetHtml).join('') || '<span class="dim">No presets yet.</span>'}</div></div>
        </div>
      </section>`;
    wireCrosshair();
    MK.hydrate(xhEl);
    fillRanges(xhEl);
    requestAnimationFrame(drawPreview);
  }

  function presetHtml(p) {
    const s = p.style;
    const shapes = crosshairShapes(s);
    const ext = 16;
    const svg = shapes.map((sh) => sh.ring
      ? `<circle cx="${sh.x + sh.w / 2}" cy="${sh.y + sh.h / 2}" r="${Math.max(0.5, sh.w / 2 - sh.stroke / 2)}" fill="none" stroke="${esc(s.color)}" stroke-width="${sh.stroke}"/>`
      : sh.round ? `<circle cx="${sh.x + sh.w / 2}" cy="${sh.y + sh.h / 2}" r="${sh.w / 2}" fill="${esc(s.color)}"/>`
        : `<rect x="${sh.x}" y="${sh.y}" width="${sh.w}" height="${sh.h}" fill="${esc(s.color)}"/>`).join('');
    return `<div class="gmx-preset">
      <button type="button" class="gmx-preset-main" data-apply="${esc(p.id)}" title="Use this preset">
        <svg viewBox="${-ext} ${-ext} ${ext * 2} ${ext * 2}" width="36" height="36" shape-rendering="crispEdges" aria-hidden="true">${svg}</svg><span>${esc(p.name)}</span></button>
      <button type="button" class="icon-btn ghost danger" data-del="${esc(p.id)}" title="Delete preset">${MK.icon('trash')}</button></div>`;
  }

  let xhSendTimer = 0;
  function pushStyle() {
    drawPreview();
    clearTimeout(xhSendTimer);
    xhSendTimer = setTimeout(() => MK.send('games.crosshair.update', { style: xhDraft }), 150);
  }

  function wireCrosshair() {
    const q = (sel) => xhEl.querySelector(sel);
    q('#gmxXhToggle').addEventListener('click', () => MK.send('games.crosshair.show', { on: !xh.visible }));
    q('#gmxXhBind').addEventListener('click', () => MK.bindKey({ type: 'games.crosshair', target: 'toggle', label: 'Toggle crosshair', name: 'Crosshair' }));
    xhEl.querySelectorAll('[data-zoom]').forEach((b) => b.addEventListener('click', () => {
      xhZoom = Number(b.dataset.zoom);
      xhEl.querySelectorAll('[data-zoom]').forEach((x) => x.classList.toggle('active', x === b));
      drawPreview();
    }));
    xhEl.querySelectorAll('[data-style]').forEach((b) => b.addEventListener('click', () => {
      xhDraft.style = b.dataset.style;
      xh.style = Object.assign({}, xhDraft);
      MK.send('games.crosshair.update', { style: xhDraft });
      renderCrosshair();
    }));
    xhEl.querySelectorAll('[data-xr]').forEach((r) => {
      MK.setRangeFill(r);
      r.addEventListener('input', () => {
        const key = r.dataset.xr;
        xhDraft[key] = Number(r.value);
        xhEl.querySelector(`[data-xv="${key}"]`).textContent = r.value + (key === 'opacity' ? '%' : 'px');
        MK.setRangeFill(r);
        pushStyle();
      });
    });
    q('#gmxXhColor').addEventListener('input', (e) => { xhDraft.color = e.target.value.toUpperCase(); pushStyle(); });
    q('#gmxXhOutline').addEventListener('input', (e) => { xhDraft.outlineColor = e.target.value.toUpperCase(); pushStyle(); });
    xhEl.querySelectorAll('[data-swatch]').forEach((b) => b.addEventListener('click', () => {
      xhDraft.color = b.dataset.swatch;
      q('#gmxXhColor').value = b.dataset.swatch.toLowerCase();
      pushStyle();
    }));
    q('#gmxXhDot').addEventListener('change', (e) => { xhDraft.centerDot = e.target.checked; pushStyle(); });
    q('#gmxXhAnchor').addEventListener('change', (e) => MK.send('games.crosshair.update', { anchor: e.target.value }));
    q('#gmxXhMonitor').addEventListener('change', (e) => MK.send('games.crosshair.update', { monitor: e.target.value }));
    q('#gmxPresetSave').addEventListener('click', () => MK.send('games.crosshair.savePreset', { name: q('#gmxPresetName').value.trim() }));
    xhEl.querySelectorAll('[data-apply]').forEach((b) => b.addEventListener('click', () => MK.send('games.crosshair.applyPreset', { id: b.dataset.apply })));
    xhEl.querySelectorAll('[data-del]').forEach((b) => b.addEventListener('click', () => MK.send('games.crosshair.deletePreset', { id: b.dataset.del })));
  }

  /* ============ FPS limit (RTSS) ============ */

  let fps = null;
  let fpsEl = null;
  const QUICK = [30, 60, 90, 120, 144, 165, 240];

  function mountFps(el) {
    fpsEl = el;
    renderFps();
  }

  function renderFps() {
    if (!fpsEl) return;
    if (!fps) { fpsEl.innerHTML = '<div class="skeleton" style="height:200px"></div>'; return; }
    if (!fps.installed) {
      fpsEl.innerHTML = `
        <section class="section">
          <div class="section-head"><div><h3>FPS limit</h3><p class="section-sub">Cap the frame rate of every game or one game, using RivaTuner Statistics Server.</p></div></div>
          <div class="card gmx-setup">
            <div class="gmx-setup-art">${MK.icon('gauge')}</div>
            <div class="gmx-setup-text">
              <h3>Install RivaTuner Statistics Server</h3>
              <p>RTSS is a free tool by Unwinder (the MSI Afterburner author) that does the frame limiting. This app only edits its profiles and never injects anything into games.</p>
              <ol class="gmx-steps"><li>Download RTSS from Guru3D and install it.</li><li>Start RTSS once (it sits in the tray).</li><li>Come back here and click Check again.</li></ol>
              ${fps.error ? `<div class="notice warn gmx-notice">${MK.icon('triangle-alert')}<div>${esc(fps.error)}</div></div>` : ''}
              <div class="row">
                <button class="btn btn-primary" type="button" data-f="download">${MK.icon('external-link')}Download from Guru3D</button>
                <button class="btn" type="button" data-f="refresh">${MK.icon('refresh-cw')}Check again</button>
              </div>
            </div>
          </div>
        </section>`;
      fpsEl.querySelector('[data-f="download"]').addEventListener('click', () => MK.send('games.fps.download'));
      fpsEl.querySelector('[data-f="refresh"]').addEventListener('click', () => MK.send('games.fps.get'));
      MK.hydrate(fpsEl);
      return;
    }
    const locked = !fps.elevated;
    const dis = locked ? 'disabled' : '';
    const g = fps.global || 0;
    const binding = MK.bindingsFor('games.fpslimit').length;
    fpsEl.innerHTML = `
      <section class="section">
        <div class="section-head">
          <div><h3>FPS limit</h3><p class="section-sub">RivaTuner Statistics Server ${esc(fps.version || '')} \u00B7 ${esc(fps.installDir || '')}</p></div>
          <div class="row">
            <span class="badge ${fps.running ? 'ok' : 'warn'}"><span class="dot"></span>${fps.running ? 'RTSS running' : 'RTSS not running'}</span>
            <button class="btn" type="button" data-f="restart" ${dis} title="Restart RTSS so it re-reads its profiles">${MK.icon('refresh-cw')}Restart RTSS</button>
          </div>
        </div>
        ${locked ? `<div class="notice warn gmx-notice">${MK.icon('shield')}<div><b>Needs administrator.</b> RTSS profiles live in Program Files. The installed app runs as administrator and can change them; this copy can only read them.</div></div>` : ''}
        ${fps.error ? `<div class="notice bad gmx-notice">${MK.icon('triangle-alert')}<div>${esc(fps.error)}</div></div>` : ''}
        ${!fps.running ? `<div class="notice gmx-notice">${MK.icon('info')}<div>Limits are saved now and apply when RTSS runs.</div></div>` : fps.reloadSupported ? '' : `<div class="notice gmx-notice">${MK.icon('info')}<div>RTSS is installed outside Program Files, so changes apply after you restart RTSS.</div></div>`}
        <div class="card gmx-card">
          <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('globe')}</div><div><h3>All games</h3><p>RTSS's global profile.</p></div></div>
            <div class="card-actions"><span class="gmx-fps-now">${g ? `${g} FPS` : 'No limit'}</span></div></div>
          <div class="card-body">
            <div class="gmx-quick">
              ${QUICK.map((v) => `<button type="button" class="gmx-chip-btn ${Math.round(g) === v ? 'active' : ''}" data-set="${v}" ${dis}>${v}</button>`).join('')}
              <button type="button" class="gmx-chip-btn ${g ? '' : 'active'}" data-set="0" ${dis}>Off</button>
              <span class="gmx-custom"><input class="text-input" type="number" min="10" max="1000" placeholder="Custom" id="gmxFpsCustom" ${dis} /><button class="btn" type="button" id="gmxFpsCustomSet" ${dis}>Set</button></span>
            </div>
          </div>
        </div>
        <div class="card gmx-card">
          <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('gamepad')}</div><div><h3>Per game</h3><p>A game's own profile wins over the global one.</p></div></div></div>
          <div class="card-body">
            <div class="gmx-profile-row">
              <label class="field gmx-grow"><span>Program</span><input class="text-input" id="gmxFpsExe" placeholder="game.exe" list="gmxFpsExes" spellcheck="false" ${dis} />
                <datalist id="gmxFpsExes">${(fps.games || []).map((p) => `<option value="${esc(p.exe)}">`).join('')}</datalist></label>
              <label class="field gmx-country"><span>FPS</span><input class="text-input" type="number" min="10" max="1000" id="gmxFpsGameVal" placeholder="60" ${dis} /></label>
              <button class="btn btn-primary" type="button" id="gmxFpsGameSet" ${dis}>${MK.icon('check')}Set limit</button>
            </div>
            <div class="list">${(fps.games || []).slice(0, 80).map((p) => `
              <div class="list-row">
                <span class="list-icon">${MK.icon('app-window')}</span>
                <div class="list-main"><strong>${esc(p.exe)}</strong><span>${p.fps ? `${p.fps} FPS` : 'No limit (uses its own profile)'}</span></div>
                <button class="btn btn-sm" type="button" data-bindexe="${esc(p.exe)}" data-fps="${p.fps || 60}">${MK.icon('keyboard')}Bind</button>
                ${p.fps ? `<button class="btn btn-sm" type="button" data-off="${esc(p.exe)}" ${dis}>Turn off</button>` : ''}
              </div>`).join('') || '<div class="list-empty">No per-game profiles in RTSS yet.</div>'}</div>
          </div>
        </div>
        <div class="card gmx-card">
          <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('keyboard')}</div><div><h3>Macro keys</h3><p>Action <span class="mono">games.fpslimit</span>: a number, <span class="mono">off</span>, or <span class="mono">141@game.exe</span> for one game.${binding ? ` ${binding} key${binding === 1 ? '' : 's'} bound.` : ''}</p></div></div>
            <div class="card-actions"><button class="btn" type="button" data-bind="60">Bind 60 FPS</button><button class="btn" type="button" data-bind="off">Bind limit off</button></div></div>
        </div>
      </section>`;
    wireFps();
    MK.hydrate(fpsEl);
  }

  function setFps(value, exe = '') {
    MK.send('games.fps.set', { fps: Number(value) || 0, exe });
  }

  function wireFps() {
    const q = (sel) => fpsEl.querySelector(sel);
    q('[data-f="restart"]').addEventListener('click', () => MK.send('games.fps.restart'));
    fpsEl.querySelectorAll('[data-set]').forEach((b) => b.addEventListener('click', () => setFps(b.dataset.set)));
    q('#gmxFpsCustomSet').addEventListener('click', () => setFps(q('#gmxFpsCustom').value));
    q('#gmxFpsGameSet').addEventListener('click', () => {
      const exe = q('#gmxFpsExe').value.trim();
      if (!exe) { MK.toast('Enter the game\u2019s program name, for example game.exe.', 'error'); return; }
      setFps(q('#gmxFpsGameVal').value || 0, exe);
    });
    fpsEl.querySelectorAll('[data-off]').forEach((b) => b.addEventListener('click', () => setFps(0, b.dataset.off)));
    fpsEl.querySelectorAll('[data-bind]').forEach((b) => b.addEventListener('click', () => {
      const t = b.dataset.bind;
      MK.bindKey({ type: 'games.fpslimit', target: t, label: t === 'off' ? 'FPS limit off' : `FPS limit ${t}`, name: t === 'off' ? 'FPS off' : `${t} FPS` });
    }));
    fpsEl.querySelectorAll('[data-bindexe]').forEach((b) => b.addEventListener('click', () => {
      const t = `${b.dataset.fps}@${b.dataset.bindexe}`;
      MK.bindKey({ type: 'games.fpslimit', target: t, label: `FPS limit ${t}`, name: `${b.dataset.fps} FPS` });
    }));
  }

  /* ============ Controller ============ */

  let pad = null;
  let padEl = null;
  let edit = null;
  let live = null;
  let selfTest = null;
  let recording = null;

  const OUTPUTS = [
    ['A', 'A button'], ['B', 'B button'], ['X', 'X button'], ['Y', 'Y button'],
    ['LB', 'Left bumper'], ['RB', 'Right bumper'], ['LT', 'Left trigger'], ['RT', 'Right trigger'],
    ['LS_UP', 'Left stick up'], ['LS_DOWN', 'Left stick down'], ['LS_LEFT', 'Left stick left'], ['LS_RIGHT', 'Left stick right'],
    ['RS_UP', 'Right stick up'], ['RS_DOWN', 'Right stick down'], ['RS_LEFT', 'Right stick left'], ['RS_RIGHT', 'Right stick right'],
    ['LS', 'Left stick click'], ['RS', 'Right stick click'],
    ['DUP', 'D-pad up'], ['DDOWN', 'D-pad down'], ['DLEFT', 'D-pad left'], ['DRIGHT', 'D-pad right'],
    ['START', 'Start'], ['BACK', 'Back'], ['GUIDE', 'Guide']
  ];
  const MOUSE = [['mouse:left', 'Left mouse button'], ['mouse:right', 'Right mouse button'], ['mouse:middle', 'Middle mouse button'], ['mouse:x1', 'Mouse back button'], ['mouse:x2', 'Mouse forward button']];
  const VK_NAMES = { 8: 'Backspace', 9: 'Tab', 13: 'Enter', 19: 'Pause', 20: 'Caps Lock', 27: 'Esc', 32: 'Space', 33: 'Page Up', 34: 'Page Down', 35: 'End', 36: 'Home', 37: 'Left', 38: 'Up', 39: 'Right', 40: 'Down', 45: 'Insert', 46: 'Delete',
    160: 'Left Shift', 161: 'Right Shift', 162: 'Left Ctrl', 163: 'Right Ctrl', 164: 'Left Alt', 165: 'Right Alt', 186: ';', 187: '=', 188: ',', 189: '-', 190: '.', 191: '/', 192: '`', 219: '[', 220: '\\', 221: ']', 222: "'" };

  function inputName(input) {
    const m = MOUSE.find((x) => x[0] === input);
    if (m) return m[1];
    const vk = Number(String(input).slice(4));
    if (VK_NAMES[vk]) return VK_NAMES[vk];
    if ((vk >= 48 && vk <= 57) || (vk >= 65 && vk <= 90)) return String.fromCharCode(vk);
    if (vk >= 96 && vk <= 105) return 'Num ' + (vk - 96);
    if (vk >= 112 && vk <= 135) return 'F' + (vk - 111);
    return 'Key ' + vk;
  }

  /** Browser key event to the virtual-key code a WH_KEYBOARD_LL hook reports (left/right modifiers kept apart). */
  function vkFromEvent(e) {
    const side = { ShiftLeft: 160, ShiftRight: 161, ControlLeft: 162, ControlRight: 163, AltLeft: 164, AltRight: 165 };
    return side[e.code] || e.keyCode;
  }

  function mountController(el) {
    padEl = el;
    renderController();
  }

  function activeProfile() {
    return pad && (pad.profiles || []).find((p) => p.id === pad.activeProfile);
  }

  function renderController() {
    if (!padEl) return;
    if (!pad) { padEl.innerHTML = '<div class="skeleton" style="height:240px"></div>'; return; }
    if (!edit || edit.id !== pad.activeProfile) edit = JSON.parse(JSON.stringify(activeProfile() || {}));
    const d = pad.driver || {};
    const ins = pad.install || {};
    const busy = ['downloading', 'verifying', 'installing'].includes(ins.state);
    const binding = MK.bindingsFor('games.controller', 'toggle')[0];

    padEl.innerHTML = `
      <section class="section">
        <div class="section-head">
          <div><h3>Keyboard to controller</h3><p class="section-sub">Play controller-only games with keyboard and mouse: a virtual Xbox 360 controller driven by your keys.</p></div>
          <div class="row">
            ${binding ? `<span class="gm-keycap" title="${esc(MK.describeBinding(binding))}">${MK.icon('keyboard')}${esc(binding.keyName)}</span>` : ''}
            <button class="btn" type="button" id="gmxPadBind">${MK.icon('keyboard')}Bind to key</button>
          </div>
        </div>
        <div class="notice warn gmx-notice">${MK.icon('warning')}<div>Online games with anti-cheat may flag virtual controllers or keyboard hooks. Use it at your own risk, mainly in single-player games.</div></div>

        ${d.installed ? '' : `
        <div class="card gmx-setup">
          <div class="gmx-setup-art">${MK.icon('game-controller')}</div>
          <div class="gmx-setup-text">
            <h3>Install the ViGEmBus driver</h3>
            <p>The virtual controller needs ViGEmBus by Nefarius. Be aware: <b>the project is archived and no longer developed</b>. Its last release (1.22) still works on Windows 10 and 11, but it will not get fixes.</p>
            <p class="hint">The installer is downloaded from the official GitHub release only when you click Install, and runs only if its digital signature is from Nefarius Software Solutions. Installing a driver needs administrator rights.</p>
            ${ins.message ? `<div class="notice ${ins.state === 'error' ? 'bad' : ''} gmx-notice">${MK.icon(ins.state === 'error' ? 'triangle-alert' : ins.state === 'verified' ? 'shield-check' : 'info')}<div>${esc(ins.message)}</div></div>` : ''}
            ${busy && ins.state === 'downloading' ? `<div class="meter gmx-meter"><span style="width:${Math.round((ins.progress || 0) * 100)}%"></span></div>` : ''}
            <div class="row">
              <button class="btn btn-primary" type="button" id="gmxPadInstall" ${busy ? 'disabled' : ''}>${busy ? '<span class="spinner"></span>' : MK.icon('download')}${pad.elevated ? 'Download and install' : 'Download and verify'}</button>
              <button class="btn" type="button" id="gmxPadProject">${MK.icon('external-link')}Project page</button>
              ${pad.elevated ? '' : `<span class="badge warn">${MK.icon('shield')}Install needs admin</span>`}
            </div>
          </div>
        </div>`}

        <div class="card gmx-pad-main ${pad.active ? 'on' : ''}">
          <div class="gmx-pad-head">
            <div class="gmx-setup-art small">${MK.icon('game-controller')}</div>
            <div class="gmx-grow">
              <div class="row"><h3>Controller mapping</h3><span class="badge ${pad.active ? 'ok' : ''}"><span class="dot"></span>${pad.active ? 'On' : 'Off'}</span>${d.installed ? `<span class="badge outline">ViGEmBus ${esc(d.version || '')}</span>` : ''}</div>
              <p class="hint">${pad.active ? `Using ${esc(pad.activeProfileName)}. ` : ''}Panic key <b>${esc(pad.panicName)}</b> always turns it off.</p>
            </div>
            <button class="btn ${pad.active ? '' : 'btn-primary'} btn-lg" type="button" id="gmxPadToggle" ${d.installed ? '' : 'disabled'}>${MK.icon('power')}${pad.active ? 'Turn off' : 'Turn on'}</button>
          </div>
          <div class="gmx-pad-opts">
            <label class="field"><span>Profile</span><select class="select" id="gmxPadProfile">${(pad.profiles || []).map((p) => `<option value="${esc(p.id)}" ${p.id === pad.activeProfile ? 'selected' : ''}>${esc(p.name)}${p.gameExe ? ` (${esc(p.gameExe)})` : ''}</option>`).join('')}</select></label>
            <label class="field"><span>Panic key</span><button class="btn" type="button" id="gmxPanic">${recording === 'panic' ? 'Press a key\u2026' : esc(pad.panicName)}</button></label>
            <label class="setting-row gmx-grow"><div><strong>Only while the profile's game is in front</strong><span>Keys pass through normally in other windows. Without a game set, keys are mapped everywhere and mouse buttons are not blocked.</span></div>
              <span class="switch"><input type="checkbox" id="gmxOnlyGame" ${pad.onlyInGame ? 'checked' : ''} /><span class="slider"></span></span></label>
          </div>
          ${pad.active ? `<div class="gmx-live" id="gmxLive">${liveHtml()}</div>` : ''}
          ${pad.error ? `<div class="notice bad gmx-notice">${MK.icon('triangle-alert')}<div>${esc(pad.error)}</div></div>` : ''}
        </div>

        ${editorHtml()}

        <div class="card gmx-card">
          <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('list-checks')}</div><div><h3>Self-test</h3><p>Hooks the keyboard for about a second, sends synthetic keys and checks the mapping, key blocking and the panic key. Works without the driver.</p></div></div>
            <div class="card-actions"><button class="btn" type="button" id="gmxSelfTest" ${pad.active ? 'disabled' : ''}>${MK.icon('play')}Run self-test</button></div></div>
          ${selfTest ? `<div class="card-body"><div class="status-line ${selfTest.ok ? 'ok' : 'err'}">${selfTest.ok ? 'All checks passed' : 'A check failed'}</div><ul class="gmx-steps mono">${(selfTest.steps || []).map((s) => `<li>${esc(s)}</li>`).join('')}</ul></div>` : ''}
        </div>
      </section>`;
    wireController();
    MK.hydrate(padEl);
    fillRanges(padEl);
  }

  function editorHtml() {
    const p = edit || {};
    const used = new Set();
    return `
      <div class="card gmx-card">
        <div class="card-head"><div class="card-title"><div class="card-icon">${MK.icon('sliders')}</div><div><h3>Mapping editor</h3><p>Keys and mouse buttons to controller buttons, triggers and stick directions.</p></div></div>
          <div class="card-actions">
            <button class="btn" type="button" id="gmxPadNew">${MK.icon('plus')}New profile</button>
            <button class="btn btn-danger" type="button" id="gmxPadDelete" ${(pad.profiles || []).length > 1 ? '' : 'disabled'}>${MK.icon('trash')}Delete</button>
          </div></div>
        <div class="card-body">
          <div class="gmx-two">
            <label class="field"><span>Profile name</span><input class="text-input" id="gmxPName" maxlength="40" value="${esc(p.name)}" /></label>
            <label class="field"><span>Game program (optional)</span><input class="text-input" id="gmxPExe" placeholder="For example eldenring" value="${esc(p.gameExe)}" spellcheck="false" /></label>
          </div>
          <div class="gmx-mouse">
            <label class="setting-row"><div><strong>Mouse moves the right stick</strong><span>Mouse speed becomes stick deflection.</span></div>
              <span class="switch"><input type="checkbox" id="gmxPMouse" ${p.mouseStick ? 'checked' : ''} /><span class="slider"></span></span></label>
            <label class="gmx-range"><span>Sensitivity</span><input class="range" type="range" min="10" max="500" value="${Math.round((p.sensitivity || 1) * 100)}" id="gmxPSens" /><b id="gmxPSensV">${(p.sensitivity || 1).toFixed(2)}x</b></label>
            <label class="gmx-range"><span>Curve</span><input class="range" type="range" min="30" max="300" value="${Math.round((p.curve || 1) * 100)}" id="gmxPCurve" /><b id="gmxPCurveV">${(p.curve || 1).toFixed(2)}</b></label>
            <label class="gmx-range"><span>Anti-dead-zone</span><input class="range" type="range" min="0" max="50" value="${Math.round((p.antiDeadzone || 0) * 100)}" id="gmxPAnti" /><b id="gmxPAntiV">${Math.round((p.antiDeadzone || 0) * 100)}%</b></label>
            <div class="gmx-chips">
              <label class="gmx-chip"><input type="checkbox" id="gmxPInvert" ${p.invertY ? 'checked' : ''} />Invert Y</label>
              <label class="gmx-chip" title="Keeps the cursor still while the game is in front"><input type="checkbox" id="gmxPLock" ${p.lockCursor ? 'checked' : ''} />Lock cursor in game</label>
            </div>
            <canvas id="gmxCurve" class="gmx-curve" width="160" height="90" aria-label="Response curve"></canvas>
          </div>
          <div class="table-wrap gmx-bind-table"><table class="table">
            <thead><tr><th>Key or button</th><th></th><th>Controller</th><th></th></tr></thead>
            <tbody>${(p.bindings || []).map((b, i) => {
              const dup = used.has(b.input); used.add(b.input);
              return `<tr>
                <td><button class="btn btn-sm gmx-keybtn ${recording === i ? 'recording' : ''}" type="button" data-rec="${i}">${recording === i ? 'Press a key\u2026' : esc(inputName(b.input))}</button>
                  <select class="select gmx-mouse-sel" data-mouse="${i}" title="Or pick a mouse button"><option value="">Mouse\u2026</option>${MOUSE.map(([v, l]) => `<option value="${v}">${esc(l)}</option>`).join('')}</select>
                  ${dup ? '<span class="badge outline" title="This input drives several outputs">Multi</span>' : ''}</td>
                <td class="muted">${MK.icon('arrow-right')}</td>
                <td><select class="select" data-out="${i}">${OUTPUTS.map(([v, l]) => `<option value="${v}" ${b.output === v ? 'selected' : ''}>${esc(l)}</option>`).join('')}</select></td>
                <td class="num"><button class="icon-btn ghost danger" type="button" data-rm="${i}" title="Remove">${MK.icon('x')}</button></td></tr>`;
            }).join('')}</tbody></table></div>
          <div class="row gmx-editor-foot">
            <button class="btn" type="button" id="gmxPAdd">${MK.icon('plus')}Add binding</button>
            <button class="btn btn-quiet" type="button" id="gmxPDefaults">${MK.icon('arrow-counter-clockwise')}Default layout</button>
            <span class="gmx-grow"></span>
            <button class="btn btn-primary" type="button" id="gmxPSave">${MK.icon('save')}Save profile</button>
          </div>
        </div>
      </div>`;
  }

  const DEFAULT_BINDINGS = [[87, 'LS_UP'], [65, 'LS_LEFT'], [83, 'LS_DOWN'], [68, 'LS_RIGHT'], [32, 'A'], [160, 'B'], [69, 'X'], [81, 'Y'], [82, 'RB'], [70, 'LB'], [162, 'LS'], [86, 'RS'], [9, 'BACK'], [13, 'START'],
    [38, 'DUP'], [40, 'DDOWN'], [37, 'DLEFT'], [39, 'DRIGHT']].map(([vk, o]) => ({ input: 'key:' + vk, output: o }))
    .concat([['mouse:left', 'RT'], ['mouse:right', 'LT'], ['mouse:middle', 'RS'], ['mouse:x1', 'LB'], ['mouse:x2', 'RB']].map(([i, o]) => ({ input: i, output: o })));

  function drawCurve() {
    const c = padEl && padEl.querySelector('#gmxCurve');
    if (!c || !edit) return;
    const ctx = c.getContext('2d');
    const w = c.width, h = c.height;
    ctx.clearRect(0, 0, w, h);
    ctx.fillStyle = MK.cssVar('--surface-0');
    ctx.fillRect(0, 0, w, h);
    ctx.strokeStyle = MK.cssVar('--chart-grid') || MK.cssVar('--border');
    ctx.strokeRect(0.5, 0.5, w - 1, h - 1);
    ctx.strokeStyle = MK.cssVar('--primary');
    ctx.lineWidth = 2;
    ctx.beginPath();
    const anti = edit.antiDeadzone || 0, curve = edit.curve || 1;
    for (let i = 0; i <= 50; i++) {
      const x = i / 50;
      const y = x <= 0.002 ? 0 : Math.min(1, anti + (1 - anti) * Math.pow(x, curve));
      const px = 4 + x * (w - 8), py = h - 4 - y * (h - 8);
      if (i === 0) ctx.moveTo(px, py); else ctx.lineTo(px, py);
    }
    ctx.stroke();
  }

  function liveHtml() {
    const s = live || { buttons: 0, lt: 0, rt: 0, lx: 0, ly: 0, rx: 0, ry: 0, gate: false };
    const on = (bit) => (s.buttons & bit ? 'on' : '');
    const stick = (x, y) => `<div class="gmx-stick"><span style="transform:translate(${(x / 32767 * 18).toFixed(1)}px, ${(-y / 32767 * 18).toFixed(1)}px)"></span></div>`;
    return `
      <div class="gmx-live-row">
        <span class="badge ${s.gate ? 'ok' : ''}">${s.gate ? 'Mapping keys' : 'Waiting for the game'}</span>
        <div class="gmx-live-group"><small>LT</small><div class="meter"><span style="width:${(s.lt / 2.55).toFixed(0)}%"></span></div></div>
        ${stick(s.lx, s.ly)}
        <div class="gmx-abxy"><i class="${on(0x8000)}">Y</i><i class="${on(0x4000)}">X</i><i class="${on(0x2000)}">B</i><i class="${on(0x1000)}">A</i></div>
        ${stick(s.rx, s.ry)}
        <div class="gmx-live-group"><small>RT</small><div class="meter"><span style="width:${(s.rt / 2.55).toFixed(0)}%"></span></div></div>
        <div class="gmx-abxy small"><i class="${on(0x0100)}">LB</i><i class="${on(0x0200)}">RB</i><i class="${on(0x0010)}">Start</i><i class="${on(0x0020)}">Back</i></div>
      </div>`;
  }

  function readEditor() {
    const q = (sel) => padEl.querySelector(sel);
    edit.name = q('#gmxPName').value.trim();
    edit.gameExe = q('#gmxPExe').value.trim();
    edit.mouseStick = q('#gmxPMouse').checked;
    edit.invertY = q('#gmxPInvert').checked;
    edit.lockCursor = q('#gmxPLock').checked;
  }

  function stopRecording() {
    recording = null;
    document.removeEventListener('keydown', onRecordKey, true);
  }

  function onRecordKey(e) {
    e.preventDefault();
    e.stopPropagation();
    if (e.key === 'Escape' && recording !== 'panic') { stopRecording(); renderController(); return; }
    const vk = vkFromEvent(e);
    if (recording === 'panic') {
      MK.send('games.controller.options', { panicKey: vk });
    } else if (typeof recording === 'number' && edit.bindings[recording]) {
      readEditor();
      edit.bindings[recording].input = 'key:' + vk;
    }
    stopRecording();
    renderController();
  }

  function startRecording(what) {
    stopRecording();
    recording = what;
    document.addEventListener('keydown', onRecordKey, true);
  }

  function wireController() {
    const q = (sel) => padEl.querySelector(sel);
    q('#gmxPadBind').addEventListener('click', () => MK.bindKey({ type: 'games.controller', target: 'toggle', label: 'Toggle keyboard-to-controller', name: 'Controller' }));
    q('#gmxPadInstall')?.addEventListener('click', () => MK.send('games.controller.install'));
    q('#gmxPadProject')?.addEventListener('click', () => MK.send('games.controller.project'));
    q('#gmxPadToggle').addEventListener('click', () => MK.send('games.controller.toggle', { on: !pad.active }));
    q('#gmxPadProfile').addEventListener('change', (e) => MK.send('games.controller.selectProfile', { id: e.target.value }));
    q('#gmxOnlyGame').addEventListener('change', (e) => MK.send('games.controller.options', { onlyInGame: e.target.checked }));
    q('#gmxPanic').addEventListener('click', () => { startRecording('panic'); renderController(); });
    q('#gmxSelfTest').addEventListener('click', () => { selfTest = { ok: false, steps: ['Running\u2026'] }; renderController(); MK.send('games.controller.selfTest'); });

    const slider = (id, key, scale, fmt) => {
      const r = q(id);
      MK.setRangeFill(r);
      r.addEventListener('input', () => {
        edit[key] = Number(r.value) / scale;
        q(id + 'V').textContent = fmt(edit[key]);
        MK.setRangeFill(r);
        drawCurve();
      });
    };
    slider('#gmxPSens', 'sensitivity', 100, (v) => v.toFixed(2) + 'x');
    slider('#gmxPCurve', 'curve', 100, (v) => v.toFixed(2));
    slider('#gmxPAnti', 'antiDeadzone', 100, (v) => Math.round(v * 100) + '%');
    padEl.querySelectorAll('[data-rec]').forEach((b) => b.addEventListener('click', () => { readEditor(); startRecording(Number(b.dataset.rec)); renderController(); }));
    padEl.querySelectorAll('[data-mouse]').forEach((s) => s.addEventListener('change', () => {
      if (!s.value) return;
      readEditor();
      edit.bindings[Number(s.dataset.mouse)].input = s.value;
      renderController();
    }));
    padEl.querySelectorAll('[data-out]').forEach((s) => s.addEventListener('change', () => { edit.bindings[Number(s.dataset.out)].output = s.value; }));
    padEl.querySelectorAll('[data-rm]').forEach((b) => b.addEventListener('click', () => { readEditor(); edit.bindings.splice(Number(b.dataset.rm), 1); renderController(); }));
    q('#gmxPAdd').addEventListener('click', () => {
      readEditor();
      edit.bindings.push({ input: 'key:71', output: 'A' });
      renderController();
      startRecording(edit.bindings.length - 1);
      renderController();
    });
    q('#gmxPDefaults').addEventListener('click', () => { readEditor(); edit.bindings = DEFAULT_BINDINGS.map((b) => Object.assign({}, b)); renderController(); });
    q('#gmxPSave').addEventListener('click', () => { readEditor(); MK.send('games.controller.saveProfile', edit); });
    q('#gmxPadNew').addEventListener('click', () => {
      const base = JSON.parse(JSON.stringify(edit));
      MK.send('games.controller.saveProfile', Object.assign(base, { id: '', name: (base.name || 'Profile') + ' copy' }));
    });
    q('#gmxPadDelete').addEventListener('click', () => MK.send('games.controller.deleteProfile', { id: pad.activeProfile }));
    drawCurve();
  }

  /* ---------- host messages ---------- */

  MK.on('games.crosshair', (p) => {
    xh = p;
    const active = document.activeElement;
    // Keep dragging smooth: our own echo doesn't rebuild the editor.
    if (xhEl && active && xhEl.contains(active) && active.matches('input')) {
      const badge = xhEl.querySelector('.gmx-xh-state');
      if (badge) badge.outerHTML = `<span class="badge ${xh.visible ? 'ok' : ''} gmx-xh-state"><span class="dot"></span>${xh.visible ? 'On screen' : 'Hidden'}</span>`;
      return;
    }
    renderCrosshair();
  });
  MK.on('games.fps', (p) => { fps = p; renderFps(); });
  MK.on('games.controller', (p) => {
    const switched = !pad || pad.activeProfile !== p.activeProfile;
    pad = p;
    if (switched) edit = null;
    const active = document.activeElement;
    if (padEl && active && padEl.contains(active) && active.matches('input[type="text"], input:not([type])') && !switched) return;
    renderController();
  });
  MK.on('games.padState', (p) => {
    live = p;
    const host = padEl && padEl.querySelector('#gmxLive');
    if (host) host.innerHTML = liveHtml();
  });
  MK.on('games.selfTest', (p) => { selfTest = p; renderController(); });
  MK.on('state', () => { renderCrosshair(); renderController(); renderFps(); });

  stopTheme = MK.onTheme?.(() => { drawPreview(); drawCurve(); });
  window.addEventListener('resize', () => { if (G.currentTab === 'crosshair') drawPreview(); });

  G.register({ id: 'crosshair', label: 'Crosshair', icon: 'crosshair', order: 30, mount: mountCrosshair,
    onShow: () => { MK.send('games.extrasGet'); requestAnimationFrame(drawPreview); } });
  G.register({ id: 'fps', label: 'FPS limit', icon: 'gauge', order: 40, mount: mountFps, onShow: () => MK.send('games.fps.get') });
  G.register({ id: 'controller', label: 'Controller', icon: 'game-controller', order: 50, mount: mountController,
    onShow: () => { MK.send('games.extrasGet'); MK.send('games.controller.watch', { on: true }); },
    onHide: () => { MK.send('games.controller.watch', { on: false }); stopRecording(); } });
  document.addEventListener('visibilitychange', () => {
    if (G.currentTab === 'controller' && G.visible !== undefined) MK.send('games.controller.watch', { on: !document.hidden && G.visible });
  });

  MK.registerActions([
    { type: 'games.crosshair', target: 'toggle', label: 'Toggle crosshair', icon: 'crosshair', group: 'Games', description: 'Show or hide the crosshair overlay' },
    { type: 'games.crosshair', target: 'on', label: 'Crosshair on', icon: 'crosshair', group: 'Games' },
    { type: 'games.crosshair', target: 'off', label: 'Crosshair off', icon: 'eye-off', group: 'Games' },
    { type: 'games.fpslimit', target: '60', label: 'FPS limit 60', icon: 'gauge', group: 'Games', description: 'RTSS global frame-rate limit' },
    { type: 'games.fpslimit', target: '144', label: 'FPS limit 144', icon: 'gauge', group: 'Games' },
    { type: 'games.fpslimit', target: 'off', label: 'FPS limit off', icon: 'gauge', group: 'Games' },
    { type: 'games.fpslimit', target: '', label: 'FPS limit', icon: 'gauge', group: 'Games', hidden: true, matchAnyTarget: true },
    { type: 'games.controller', target: 'toggle', label: 'Toggle keyboard-to-controller', icon: 'game-controller', group: 'Games', description: 'Virtual Xbox controller from keyboard and mouse' },
    { type: 'games.controller', target: 'on', label: 'Controller mapping on', icon: 'game-controller', group: 'Games' },
    { type: 'games.controller', target: 'off', label: 'Controller mapping off', icon: 'power', group: 'Games' }
  ]);

  const openTab = (id) => () => { MK.showView('games'); G.open(id); };
  MK.registerSearch?.([
    { id: 'games.tab.crosshair', title: 'Crosshair overlay', subtitle: 'Games', icon: 'crosshair', keywords: 'aim reticle overlay', section: 'Games', run: openTab('crosshair') },
    { id: 'games.crosshair.toggle', title: 'Toggle crosshair', subtitle: 'Games', icon: 'crosshair', section: 'Games', command: true, run: () => MK.runAction?.({ type: 'games.crosshair', target: 'toggle', label: 'Toggle crosshair' }) },
    { id: 'games.tab.fps', title: 'FPS limit (RivaTuner)', subtitle: 'Games', icon: 'gauge', keywords: 'framerate cap rtss limiter', section: 'Games', run: openTab('fps') },
    { id: 'games.tab.controller', title: 'Keyboard to controller', subtitle: 'Games', icon: 'game-controller', keywords: 'gamepad xbox vigem mapping joystick', section: 'Games', run: openTab('controller') },
    { id: 'games.controller.toggle', title: 'Toggle keyboard-to-controller', subtitle: 'Games', icon: 'game-controller', section: 'Games', command: true, run: () => MK.runAction?.({ type: 'games.controller', target: 'toggle', label: 'Toggle controller' }) }
  ]);
})();
