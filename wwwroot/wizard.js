/* ============================================================
   First-run setup wizard: theme, keyboards, audio, tabs, start with Windows.
   Shows on first start (wizardDone is false and no keyboards are set up); can be run again
   from Settings or the command palette. A failing step never blocks the app: it says so
   and can be skipped.
   ============================================================ */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  const STEPS = [
    { id: 'welcome', title: 'Welcome' },
    { id: 'theme', title: 'Theme' },
    { id: 'keyboards', title: 'Keyboards' },
    { id: 'audio', title: 'Audio' },
    { id: 'tabs', title: 'Tabs' },
    { id: 'startup', title: 'Startup' },
    { id: 'done', title: 'Done' }
  ];

  /** Tab presets (view ids). Ids that don't exist in this build are ignored. */
  const PRESETS = {
    gamer: { label: 'Gamer', icon: 'gamepad-2', views: ['launcher', 'audio', 'media', 'games', 'discord', 'system', 'rgb', 'devices', 'network', 'streaming'] },
    creator: { label: 'Creator', icon: 'video', views: ['launcher', 'audio', 'media', 'streaming', 'discord', 'remote', 'files', 'system', 'devices'] },
    minimal: { label: 'Minimal', icon: 'minus', views: ['launcher', 'audio'] },
    everything: { label: 'Everything', icon: 'layout-grid', views: null }
  };
  const ALWAYS = ['dashboard', 'settings'];

  let root = null;
  let step = 0;
  let lastFocus = null;
  let autoShown = false;
  const kb = { listening: false, detected: null, role: 'macro' };
  const tabs = { selected: null, preset: null, turnOff: false };

  /* ---------- shell ---------- */

  function build() {
    root = document.createElement('div');
    root.className = 'wz-overlay hidden';
    root.innerHTML = `
      <div class="wz" role="dialog" aria-modal="true" aria-labelledby="wzTitle">
        <header class="wz-head">
          <div class="wz-brand"><span class="brand-mark"><i data-icon="keyboard"></i></span><span>MultiKey Dashboard setup</span></div>
          <ol class="wz-dots" aria-label="Setup progress"></ol>
          <button class="btn btn-quiet btn-sm wz-skip" type="button" data-wz="skip">Skip setup</button>
        </header>
        <div class="wz-body" aria-live="polite"></div>
        <footer class="wz-foot">
          <button class="btn" type="button" data-wz="back"><i data-icon="arrow-left"></i>Back</button>
          <span class="wz-step-label"></span>
          <button class="btn btn-primary" type="button" data-wz="next">Next<i data-icon="arrow-right"></i></button>
        </footer>
      </div>`;
    document.body.appendChild(root);
    MK.hydrate(root);
    root.querySelector('[data-wz="back"]').addEventListener('click', () => go(step - 1));
    root.querySelector('[data-wz="next"]').addEventListener('click', next);
    root.querySelector('[data-wz="skip"]').addEventListener('click', finish);
    root.addEventListener('keydown', onKey);
  }

  function isOpen() { return Boolean(root && !root.classList.contains('hidden')); }

  function open(startAt) {
    try {
      if (!root) build();
      if (MK.closePalette) MK.closePalette();
      if (!isOpen()) lastFocus = document.activeElement;
      tabs.selected = null;
      tabs.preset = null;
      root.classList.remove('hidden');
      document.documentElement.classList.add('wz-open');
      go(typeof startAt === 'number' ? startAt : 0);
    } catch (err) {
      console.error(err);
      close();
    }
  }

  function close() {
    if (!root) return;
    if (kb.listening) cancelDetect();
    root.classList.add('hidden');
    document.documentElement.classList.remove('wz-open');
    if (lastFocus && document.contains(lastFocus) && lastFocus.focus) lastFocus.focus({ preventScroll: true });
  }

  function finish() {
    try { leaveStep(); } catch (err) { console.error(err); }
    MK.send('app.setWizardDone', { done: true });
    close();
  }

  function next() {
    try { leaveStep(); } catch (err) { console.error(err); }
    if (step >= STEPS.length - 1) finish(); else go(step + 1);
  }

  function go(index) {
    if (index < 0 || index >= STEPS.length) return;
    if (kb.listening && STEPS[index].id !== 'keyboards') cancelDetect();
    step = index;
    renderDots();
    const back = root.querySelector('[data-wz="back"]');
    const nextBtn = root.querySelector('[data-wz="next"]');
    back.style.visibility = step === 0 || step === STEPS.length - 1 ? 'hidden' : 'visible';
    root.querySelector('[data-wz="skip"]').style.visibility = step === STEPS.length - 1 ? 'hidden' : 'visible';
    nextBtn.innerHTML = step === 0 ? 'Get started' + MK.icon('arrow-right')
      : step === STEPS.length - 1 ? MK.icon('check') + 'Open the dashboard'
        : 'Next' + MK.icon('arrow-right');
    root.querySelector('.wz-step-label').textContent = step > 0 && step < STEPS.length - 1 ? `Step ${step} of ${STEPS.length - 2}` : '';
    renderStep(true);
  }

  function renderDots() {
    root.querySelector('.wz-dots').innerHTML = STEPS.map((s, i) =>
      `<li class="wz-dot${i === step ? ' current' : ''}${i < step ? ' done' : ''}"${i === step ? ' aria-current="step"' : ''}><span class="sr-only">${esc(s.title)}${i < step ? ' (done)' : ''}</span></li>`).join('');
  }

  /** Renders the current step. A step that throws shows a notice instead and can be skipped. */
  function renderStep(focusHeading) {
    const body = root.querySelector('.wz-body');
    const id = STEPS[step].id;
    try {
      body.innerHTML = RENDER[id]();
      MK.hydrate(body);
      (WIRE[id] || (() => {}))(body);
    } catch (err) {
      console.error(err);
      body.innerHTML = `<h2 id="wzTitle" class="wz-title" tabindex="-1">${esc(STEPS[step].title)}</h2>
        <div class="notice warn">${MK.icon('triangle-alert')}<div>This step could not load (${esc(String(err && err.message || err))}). Press <b>Next</b> to skip it; you can set this up later in Settings.</div></div>`;
    }
    if (focusHeading) {
      const heading = body.querySelector('#wzTitle');
      if (heading) heading.focus({ preventScroll: true });
    }
  }

  function onKey(e) {
    if (e.key === 'Escape') {
      e.preventDefault();
      e.stopPropagation();
      if (kb.listening) { cancelDetect(); renderStep(false); return; }
      finish();
      return;
    }
    if (e.key === 'Enter' && !e.defaultPrevented) {
      const t = e.target;
      const typing = t && (t.tagName === 'INPUT' && t.type === 'text') || (t && t.tagName === 'TEXTAREA');
      const onControl = t && t.closest && t.closest('button, a, [role="radio"], label, input, select');
      if (!typing && !onControl) { e.preventDefault(); next(); }
      return;
    }
    if (e.key === 'Tab') {
      // Keep focus inside the wizard.
      const focusable = Array.from(root.querySelectorAll('button, [href], input, select, textarea, [tabindex]:not([tabindex="-1"])'))
        .filter((el) => !el.disabled && el.offsetParent !== null && getComputedStyle(el).visibility !== 'hidden');
      if (!focusable.length) return;
      const first = focusable[0];
      const last = focusable[focusable.length - 1];
      if (e.shiftKey && (document.activeElement === first || !root.contains(document.activeElement))) { e.preventDefault(); last.focus(); }
      else if (!e.shiftKey && document.activeElement === last) { e.preventDefault(); first.focus(); }
    }
  }

  /* ---------- steps ---------- */

  const heading = (title, sub) => `<h2 id="wzTitle" class="wz-title" tabindex="-1">${esc(title)}</h2>${sub ? `<p class="wz-sub">${sub}</p>` : ''}`;

  function radioKeys(group) {
    // Arrow keys move between options in a radio group (WAI-ARIA pattern).
    group.addEventListener('keydown', (e) => {
      const keys = ['ArrowRight', 'ArrowDown', 'ArrowLeft', 'ArrowUp'];
      if (!keys.includes(e.key)) return;
      const items = Array.from(group.querySelectorAll('[role="radio"]:not([disabled])'));
      const i = items.indexOf(document.activeElement);
      if (i < 0) return;
      e.preventDefault();
      const nextItem = items[(i + (e.key === 'ArrowRight' || e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length];
      nextItem.focus();
      nextItem.click();
    });
  }

  function setRovingTabIndex(group) {
    const items = Array.from(group.querySelectorAll('[role="radio"]'));
    const checked = items.find((b) => b.getAttribute('aria-checked') === 'true') || items[0];
    items.forEach((b) => b.setAttribute('tabindex', b === checked ? '0' : '-1'));
  }

  const RENDER = {
    welcome() {
      return `<div class="wz-hero">
          <div class="wz-hero-art">${MK.icon('keyboard')}</div>
          ${heading('Welcome to MultiKey Dashboard', 'Turn a second keyboard into a macro pad, and control audio, media, games and your PC from one place.')}
          <ul class="wz-points">
            <li>${MK.icon('palette')}<span><b>Pick a look</b> light, dark or the Windows theme</span></li>
            <li>${MK.icon('keyboard')}<span><b>Add your keyboards</b> and choose which one runs macros</span></li>
            <li>${MK.icon('headphones')}<span><b>Choose your headset</b> for sound and the microphone</span></li>
            <li>${MK.icon('layout-grid')}<span><b>Keep only the tabs you use</b> so the app stays light</span></li>
          </ul>
          <p class="wz-note">Takes about a minute. Every step can be skipped and changed later in Settings.</p>
        </div>`;
    },

    theme() {
      const mode = MK.theme.mode;
      const option = (id, label, iconName, preview) => `<button class="theme-option${mode === id ? ' active' : ''}" type="button" role="radio" aria-checked="${mode === id}" data-pick="${id}">
          ${preview}<span class="theme-option-label">${MK.icon(iconName)}${label}</span></button>`;
      const pv = (cls) => `<span class="theme-preview ${cls}"><i class="tp-side"></i><i class="tp-main"><i class="tp-line" style="width:70%"></i><i class="tp-line" style="width:45%"></i><i class="tp-btn"></i></i></span>`;
      return heading('Choose a theme', 'Light is white with blue buttons. Dark is black with green. The app changes as you pick.')
        + `<div class="theme-picker wz-theme-picker" role="radiogroup" aria-label="Theme">
          ${option('light', 'Light', 'sun', pv('light'))}
          ${option('dark', 'Dark', 'moon', pv('dark'))}
          ${option('system', 'System', 'monitor', '<span class="theme-preview system"><i class="tp-btn l"></i><i class="tp-btn d"></i></span>')}
        </div>
        <p class="wz-note">${MK.icon('info')}<span>You can also switch at the bottom of the sidebar.</span></p>`;
    },

    keyboards() {
      const st = MK.state;
      const devices = st.devices || [];
      const list = devices.length
        ? `<div class="list wz-device-list">${devices.map((d) => `<div class="list-row">
              <span class="list-icon">${MK.icon(d.role === 'main' ? 'keyboard' : 'zap')}</span>
              <span class="list-main"><strong>${esc(d.name)}</strong><span>${d.connected ? 'Connected' : 'Not seen yet'}</span></span>
              <span class="badge ${d.role === 'main' ? '' : 'accent'}">${d.role === 'main' ? 'Main' : 'Macro'}</span>
            </div>`).join('')}</div>`
        : '';
      if (!st.driverReady) {
        return heading('Add your keyboards', 'MultiKey tells your keyboards apart, so a second keyboard or numpad can run shortcuts while your main one types normally.')
          + `<div class="notice warn">${MK.icon('triangle-alert')}<div><b>The keyboard driver isn't installed.</b> MultiKey uses the free Interception driver to tell keyboards apart.
              Without it, macro keyboards don't work, but every other feature does. Install it later: the Dashboard shows the three steps.
              ${MK.appSettings && MK.appSettings.testInstance ? '<br><span class="wz-muted">This is a test copy, which never captures keyboards.</span>' : ''}</div></div>
            ${list}
            <p class="wz-note">${MK.icon('info')}<span>Press <b>Next</b> to skip this step.</span></p>`;
      }
      if (kb.detected) {
        const d = kb.detected;
        return heading('Name this keyboard', 'Choose what it does. You can change this any time on the Dashboard.')
          + `<div class="wz-detected">
              <div class="wz-detected-id">${MK.icon('keyboard')}<span class="mono">${esc(d.displayId || d.hardwareId)}</span></div>
              <label class="field"><span>Name</span><input id="wzKbName" class="input" type="text" maxlength="40" value="${esc(d.suggestedName || 'Keyboard')}" /></label>
              <div class="wz-role" role="radiogroup" aria-label="Role">
                <button type="button" role="radio" class="wz-role-option${kb.role === 'main' ? ' active' : ''}" aria-checked="${kb.role === 'main'}" data-role="main">
                  ${MK.icon('keyboard')}<strong>Main</strong><span>Types normally on every key.</span></button>
                <button type="button" role="radio" class="wz-role-option${kb.role === 'macro' ? ' active' : ''}" aria-checked="${kb.role === 'macro'}" data-role="macro">
                  ${MK.icon('zap')}<strong>Macro</strong><span>Every key can run a shortcut: apps, sounds, media.</span></button>
              </div>
              <div class="wz-row-end">
                <button class="btn" type="button" data-kb="again">${MK.icon('refresh-cw')}Detect again</button>
                <button class="btn btn-primary" type="button" data-kb="save">${MK.icon('check')}Save keyboard</button>
              </div>
            </div>`;
      }
      if (kb.listening) {
        return heading('Press a key on the keyboard to add', 'Use the keyboard you want to set up, for example your second keyboard or numpad.')
          + `<div class="wz-listen" role="status">
              <div class="wz-pulse">${MK.icon('keyboard')}</div>
              <strong>Waiting for a key press...</strong>
              <span>Any key works. It won't be typed.</span>
              <button class="btn" type="button" data-kb="cancel">Cancel</button>
            </div>`;
      }
      return heading('Add your keyboards', 'Detect each keyboard, then set your everyday one to <b>Main</b> and your second keyboard or numpad to <b>Macro</b>.')
        + list
        + `<div class="wz-row-start"><button class="btn btn-primary" type="button" data-kb="detect">${MK.icon('crosshair')}${devices.length ? 'Detect another keyboard' : 'Detect a keyboard'}</button></div>
          <p class="wz-note">${MK.icon('info')}<span>No second keyboard? Press <b>Next</b>; the rest of the app works without one.</span></p>`;
    },

    audio() {
      const a = MK.state.audio || {};
      if (a.available === false) {
        return heading('Headset and microphone')
          + `<div class="notice warn">${MK.icon('triangle-alert')}<div>Windows audio isn't available right now. Press <b>Next</b> to skip; the Audio tab explains what to do.</div></div>`;
      }
      if (a.available == null) {
        return heading('Headset and microphone') + '<div class="wz-loading"><span class="spinner"></span>Looking for your audio devices...</div>';
      }
      const deviceIcon = (name, kind) => /head(phone|set)|earbud|airpods|buds/i.test(name) ? 'headphones' : kind === 'input' ? 'mic' : /monitor|display|hdmi|tv/i.test(name) ? 'monitor' : 'speaker';
      const options = (devices, kind) => devices.length
        ? devices.map((d) => `<button type="button" role="radio" class="wz-audio-option${d.isDefault ? ' active' : ''}" aria-checked="${Boolean(d.isDefault)}" data-kind="${kind}" data-id="${esc(d.id)}">
            <span class="wz-audio-icon">${MK.icon(deviceIcon(d.name, kind))}</span><span class="wz-audio-name">${esc(d.name)}</span>${d.isDefault ? `<span class="wz-check">${MK.icon('check')}</span>` : ''}</button>`).join('')
        : `<div class="list-empty">${kind === 'input' ? 'No microphone found.' : 'No speakers or headphones found.'}</div>`;
      return heading('Headset and microphone', 'Pick where Windows plays sound and which microphone apps use. This sets the Windows defaults.')
        + `<div class="wz-audio-grid">
            <section><h3 class="wz-h3" id="wzOutLabel">${MK.icon('speaker')}Sound output</h3><div class="wz-audio-list" role="radiogroup" aria-labelledby="wzOutLabel">${options(a.outputs || [], 'output')}</div></section>
            <section><h3 class="wz-h3" id="wzInLabel">${MK.icon('mic')}Microphone</h3><div class="wz-audio-list" role="radiogroup" aria-labelledby="wzInLabel">${options(a.inputs || [], 'input')}</div></section>
          </div>`;
    },

    tabs() {
      const views = MK.listViews().filter((v) => !ALWAYS.includes(v.id));
      if (!tabs.selected) tabs.selected = new Set(views.filter((v) => !v.hidden).map((v) => v.id));
      const groups = [['main', 'Main tabs'], ['apps', 'Apps']];
      views.forEach((v) => { if (!groups.some(([g]) => g === v.group) && v.group !== 'bottom') groups.push([v.group, v.group.charAt(0).toUpperCase() + v.group.slice(1)]); });
      const presetButtons = Object.entries(PRESETS).map(([id, p]) =>
        `<button type="button" role="radio" class="wz-preset${tabs.preset === id ? ' active' : ''}" aria-checked="${tabs.preset === id}" data-preset="${id}">${MK.icon(p.icon)}${esc(p.label)}</button>`).join('');
      const groupHtml = groups.map(([g, label]) => {
        const items = views.filter((v) => v.group === g).sort((a, b) => a.order - b.order);
        if (!items.length) return '';
        return `<fieldset class="wz-tab-group"><legend>${esc(label)}</legend><div class="wz-tab-grid">${items.map((v) => `
            <label class="wz-tab${tabs.selected.has(v.id) ? ' on' : ''}">
              <input type="checkbox" data-view="${esc(v.id)}" ${tabs.selected.has(v.id) ? 'checked' : ''} />
              <span class="wz-tab-icon">${MK.icon(v.icon || 'box')}</span>
              <span class="wz-tab-text"><strong>${esc(v.title)}</strong><span>${esc(v.subtitle || '')}</span></span>
            </label>`).join('')}</div></fieldset>`;
      }).join('');
      return heading('Choose your tabs', 'Start from a preset, then fine-tune. Dashboard and Settings always stay.')
        + `<div class="wz-presets" role="radiogroup" aria-label="Presets">${presetButtons}</div>
          <div class="wz-tab-groups">${groupHtml}</div>
          <label class="wz-turnoff">
            <span class="switch"><input id="wzTurnOff" type="checkbox" ${tabs.turnOff ? 'checked' : ''} /><span class="slider"></span></span>
            <span><strong>Also turn off what I hide</strong><span>Hidden tabs normally keep working in the background (macro keys, alerts). Turned off, they don't run at all and use no memory. Change it any time in Settings &gt; Performance.</span></span>
          </label>`;
    },

    startup() {
      const s = MK.appSettings || {};
      const note = !s.elevated
        ? `<div class="notice warn">${MK.icon('circle-alert')}<div>Run the app as administrator to change this. The installed app does this for you.</div></div>`
        : !s.installed
          ? `<div class="notice">${MK.icon('info')}<div>This is a development build. Start with Windows is managed by the installed copy.</div></div>`
          : '';
      return heading('Start with Windows', 'Open MultiKey Dashboard in the tray when you sign in, so your macro keys work right away.')
        + `<label class="wz-switch-card">
            <span class="wz-switch-icon">${MK.icon('rocket')}</span>
            <span class="wz-switch-text"><strong>Start with Windows</strong><span>Starts hidden in the tray, with admin rights and no prompt.</span></span>
            <span class="switch"><input id="wzStartup" type="checkbox" ${s.startWithWindows ? 'checked' : ''} ${s.elevated ? '' : 'disabled'} /><span class="slider"></span></span>
          </label>${note}`;
    },

    done() {
      const tip = (keys, title, text) => `<div class="wz-tip"><div class="wz-tip-keys">${keys}</div><div><strong>${title}</strong><span>${text}</span></div></div>`;
      const k = (x) => `<span class="kbd">${x}</span>`;
      return `<div class="wz-hero">
          <div class="wz-hero-art ok">${MK.icon('circle-check')}</div>
          ${heading('You are all set', 'Here are a few things worth knowing.')}
        </div>
        <div class="wz-tips">
          ${tip(k('Ctrl') + k('K'), 'Search anything', 'Tabs, settings, actions and apps, from one box.')}
          ${tip(k('Ctrl') + k('Alt') + k('Esc'), 'Pause macro keys', 'Your keyboards type normally until you press it again.')}
          ${tip(MK.icon('gauge'), 'Keep it light', 'Settings &gt; Performance turns off features you never use.')}
          ${tip(MK.icon('wand'), 'Run setup again', 'From Settings, or search "setup" with Ctrl+K.')}
        </div>`;
    }
  };

  const WIRE = {
    theme(body) {
      const group = body.querySelector('.wz-theme-picker');
      group.querySelectorAll('[data-pick]').forEach((b) => b.addEventListener('click', () => {
        MK.setTheme(b.dataset.pick);
        group.querySelectorAll('[data-pick]').forEach((x) => {
          const on = x === b;
          x.classList.toggle('active', on);
          x.setAttribute('aria-checked', String(on));
        });
        setRovingTabIndex(group);
      }));
      setRovingTabIndex(group);
      radioKeys(group);
    },

    keyboards(body) {
      const on = (sel, fn) => { const el = body.querySelector(sel); if (el) el.addEventListener('click', fn); };
      on('[data-kb="detect"]', () => { kb.listening = true; kb.detected = null; MK.send('detect'); renderStep(false); focusFirst('[data-kb="cancel"]'); });
      on('[data-kb="cancel"]', () => { cancelDetect(); renderStep(false); focusFirst('[data-kb="detect"]'); });
      on('[data-kb="again"]', () => { kb.detected = null; kb.listening = true; MK.send('detect'); renderStep(false); });
      on('[data-kb="save"]', () => {
        const d = kb.detected;
        if (!d) return;
        const name = (body.querySelector('#wzKbName').value || '').trim() || 'Keyboard';
        MK.send('saveDevice', { hardwareId: d.hardwareId, name, role: kb.role });
        MK.toast(`${name} saved as a ${kb.role === 'main' ? 'main' : 'macro'} keyboard.`, 'success');
        kb.detected = null;
        renderStep(false);
        focusFirst('[data-kb="detect"]');
      });
      const roles = body.querySelector('.wz-role');
      if (roles) {
        roles.querySelectorAll('[data-role]').forEach((b) => b.addEventListener('click', () => {
          kb.role = b.dataset.role;
          roles.querySelectorAll('[data-role]').forEach((x) => {
            x.classList.toggle('active', x === b);
            x.setAttribute('aria-checked', String(x === b));
          });
          setRovingTabIndex(roles);
        }));
        setRovingTabIndex(roles);
        radioKeys(roles);
        const input = body.querySelector('#wzKbName');
        if (input) { input.focus(); input.select(); }
      }
    },

    audio(body) {
      if (MK.state.audio.available == null || !body.querySelector('.wz-audio-list')) MK.send('getAudio', {});
      body.querySelectorAll('.wz-audio-list').forEach((group) => {
        setRovingTabIndex(group);
        radioKeys(group);
        group.querySelectorAll('[data-id]').forEach((b) => b.addEventListener('click', () => {
          if (b.classList.contains('active')) return;
          MK.send(b.dataset.kind === 'input' ? 'setDefaultInput' : 'setDefaultOutput', { id: b.dataset.id });
          group.querySelectorAll('[data-id]').forEach((x) => {
            x.classList.toggle('active', x === b);
            x.setAttribute('aria-checked', String(x === b));
            const check = x.querySelector('.wz-check');
            if (x === b && !check) x.insertAdjacentHTML('beforeend', `<span class="wz-check">${MK.icon('check')}</span>`);
            if (x !== b && check) check.remove();
          });
          setRovingTabIndex(group);
        }));
      });
    },

    tabs(body) {
      const presets = body.querySelector('.wz-presets');
      presets.querySelectorAll('[data-preset]').forEach((b) => b.addEventListener('click', () => {
        const preset = PRESETS[b.dataset.preset];
        const all = MK.listViews().filter((v) => !ALWAYS.includes(v.id)).map((v) => v.id);
        tabs.selected = new Set(preset.views ? all.filter((id) => preset.views.includes(id)) : all);
        tabs.preset = b.dataset.preset;
        renderStep(false);
        const again = root.querySelector(`[data-preset="${tabs.preset}"]`);
        if (again) again.focus();
      }));
      setRovingTabIndex(presets);
      radioKeys(presets);
      body.querySelectorAll('input[data-view]').forEach((input) => input.addEventListener('change', () => {
        if (input.checked) tabs.selected.add(input.dataset.view); else tabs.selected.delete(input.dataset.view);
        input.closest('.wz-tab').classList.toggle('on', input.checked);
        tabs.preset = null;
        presets.querySelectorAll('[data-preset]').forEach((x) => { x.classList.remove('active'); x.setAttribute('aria-checked', 'false'); });
        setRovingTabIndex(presets);
      }));
      body.querySelector('#wzTurnOff').addEventListener('change', (e) => { tabs.turnOff = e.target.checked; });
    },

    startup(body) {
      const input = body.querySelector('#wzStartup');
      if (input) input.addEventListener('change', () => MK.send('app.setStartWithWindows', { enabled: input.checked }));
    }
  };

  function focusFirst(selector) {
    const el = root.querySelector(selector);
    if (el) el.focus();
  }

  /** Saves what a step chose when the user moves on. */
  function leaveStep() {
    const id = STEPS[step].id;
    if (id === 'keyboards' && kb.listening) cancelDetect();
    if (id === 'tabs' && tabs.selected) {
      const views = MK.listViews().filter((v) => !ALWAYS.includes(v.id));
      const hidden = views.filter((v) => !tabs.selected.has(v.id)).map((v) => v.id);
      MK.send('app.setHiddenViews', { views: hidden });
      if (tabs.turnOff) {
        // Modules behind the hidden tabs (a module that adds to several tabs stays on if any is kept).
        const modules = {};
        const extra = {};
        MK.listModules().forEach((m) => (m.manifest.views || []).forEach((v) => { (extra[v] = extra[v] || []).push(m.id); }));
        views.forEach((v) => {
          const ids = [];
          if (v.module && v.module !== 'app') ids.push(v.module);
          (extra[v.id] || []).forEach((m) => ids.push(m));
          ids.forEach((m) => { modules[m] = Boolean(modules[m]) || tabs.selected.has(v.id); });
        });
        MK.send('app.setModulesEnabled', { modules });
      }
    }
  }

  function cancelDetect() {
    kb.listening = false;
    MK.send('cancelDetect');
  }

  /* ---------- host messages ---------- */

  MK.on('deviceDetected', (p) => {
    if (!isOpen() || STEPS[step].id !== 'keyboards' || !kb.listening) return;
    kb.listening = false;
    kb.detected = p;
    kb.role = p.existingRole === 'main' ? 'main' : 'macro';
    renderStep(false);
  });
  MK.on('state', () => {
    if (isOpen() && STEPS[step].id === 'keyboards' && !kb.listening && !kb.detected) renderStep(false);
    maybeAutoOpen();
  });
  MK.on('audio', () => {
    if (!isOpen() || STEPS[step].id !== 'audio') return;
    // Don't re-render under the user's keyboard focus unless the device list was still loading.
    if (!root.querySelector('.wz-audio-list') || !root.contains(document.activeElement) || document.activeElement.id === 'wzTitle') renderStep(false);
  });
  MK.on('app.settings', () => {
    if (isOpen() && STEPS[step].id === 'startup') renderStep(false);
    maybeAutoOpen();
  });

  /** First start: no keyboards set up and the wizard was never finished. */
  function maybeAutoOpen() {
    if (autoShown) return;
    const s = MK.appSettings;
    const st = MK.state;
    if (!s || !st.stateLoaded) return;
    autoShown = true;
    if (!s.wizardDone && (st.devices || []).length === 0) setTimeout(() => open(0), 150);
  }

  MK.openWizard = () => open(0);
  MK.wizardOpen = isOpen;
})();
