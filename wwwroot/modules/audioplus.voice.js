/* Audio extras, part 2: "Boost quiet mic" and "Studio voice" (inside the Mic effects card), the
   "Duo cam (OmeTV)" card, and the "How do I set this up?" guides with live detection.
   Loads after audioplus.js (module scripts load in name order). Host: Modules/AudioPlus/AudioPlusModule.Voice.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    'circle-help': '<circle cx="12" cy="12" r="10"/><path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/><path d="M12 17h.01"/>',
    'users': '<path d="M16 21v-2a4 4 0 0 0-4-4H6a4 4 0 0 0-4 4v2"/><circle cx="9" cy="7" r="4"/><path d="M22 21v-2a4 4 0 0 0-3-3.87"/><path d="M16 3.13a4 4 0 0 1 0 7.75"/>',
    'download': '<path d="M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" x2="12" y1="15" y2="3"/>',
    'gauge': '<path d="m12 14 4-4"/><path d="M3.34 19a10 10 0 1 1 17.32 0"/>',
    'podcast': '<path d="M16.85 18.58a9 9 0 1 0-9.7 0"/><path d="M8 14a5 5 0 1 1 8 0"/><circle cx="12" cy="11" r="1"/><path d="M13 17a1 1 0 1 0-2 0l.5 4.5a.5.5 0 1 0 1 0Z"/>',
    'radio-tower': '<path d="M4.9 16.1C1 12.2 1 5.8 4.9 1.9"/><path d="M7.8 4.7a6.14 6.14 0 0 0-.8 7.5"/><circle cx="12" cy="9" r="2"/><path d="M16.2 4.8c2 2 2.26 5.11.8 7.47"/><path d="M19.1 1.9a9.96 9.96 0 0 1 0 14.1"/><path d="M9.5 18h5"/><path d="m8 22 4-11 4 11"/>',
    'shield-check': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/><path d="m9 12 2 2 4-4"/>',
    'columns-2': '<rect width="18" height="18" x="3" y="3" rx="2"/><path d="M12 3v18"/>',
    'picture-in-picture-2': '<path d="M21 9V6a2 2 0 0 0-2-2H4a2 2 0 0 0-2 2v10c0 1.1.9 2 2 2h4"/><rect width="10" height="7" x="12" y="13" rx="2"/>',
    'circle-dashed': '<path d="M10.1 2.182a10 10 0 0 1 3.8 0"/><path d="M13.9 21.818a10 10 0 0 1-3.8 0"/><path d="M17.609 3.721a10 10 0 0 1 2.69 2.7"/><path d="M2.182 13.9a10 10 0 0 1 0-3.8"/><path d="M20.279 17.609a10 10 0 0 1-2.7 2.69"/><path d="M21.818 10.1a10 10 0 0 1 0 3.8"/><path d="M3.721 6.391a10 10 0 0 1 2.7-2.69"/><path d="M6.391 20.279a10 10 0 0 1-2.69-2.7"/>',
    'webcam': '<circle cx="12" cy="10" r="8"/><circle cx="12" cy="10" r="3"/><path d="M7 22h10"/><path d="M12 22v-4"/>'
  });

  const STUDIO_ICONS = { off: 'ban', clear: 'sparkles', broadcast: 'radio-tower', podcast: 'podcast' };
  const DEFAULT_STUDIO = [
    { id: 'clear', name: 'Clear voice', hint: 'Cleaner and easier to understand: low cut, a lift around 4 kHz, light compression.', values: { lowCutHz: 100, warmthDb: 0, warmthHz: 200, presenceDb: 4, presenceHz: 4000, airDb: 2, deEss: 40, compThresholdDb: -22, compRatio: 2.5, makeupDb: 3 } },
    { id: 'broadcast', name: 'Broadcast', hint: 'Warm radio voice: fuller lows, firm compression, smooth highs.', values: { lowCutHz: 70, warmthDb: 4, warmthHz: 150, presenceDb: 3, presenceHz: 3500, airDb: 1.5, deEss: 55, compThresholdDb: -26, compRatio: 4, makeupDb: 6 } },
    { id: 'podcast', name: 'Podcast', hint: 'Close and natural: a little warmth, clear presence, open top end.', values: { lowCutHz: 85, warmthDb: 2, warmthHz: 180, presenceDb: 2.5, presenceHz: 4500, airDb: 3, deEss: 45, compThresholdDb: -24, compRatio: 3, makeupDb: 5 } }
  ];

  let voice = null;   // audioplus.voice
  let duo = null;     // audioplus.duo
  let boost = null;   // local copy of boost settings
  let studio = null;  // local copy of studio settings
  let setup = null;   // last audioplus.setup
  let guideCard = null;
  let demoMode = false;
  const timers = {};

  function later(key, fn, wait) {
    clearTimeout(timers[key]);
    timers[key] = setTimeout(fn, wait);
  }
  const signed = (v, digits = 1) => (v > 0 ? '+' : '') + Number(v).toFixed(digits).replace(/\.0$/, '');
  const pct = (db, floor = -60) => Math.max(0, Math.min(100, ((db - floor) / -floor) * 100));
  const fmtDb = (db) => (db === null || db === undefined || db <= -119 ? '–' : Math.round(db) + ' dB');

  /* ============================================================
     Mic effects card: Boost + Studio sub-cards
     ============================================================ */

  const fxSection = document.getElementById('apFxSection');
  const voiceRow = document.createElement('div');
  voiceRow.className = 'apv-row';
  voiceRow.innerHTML = `
    <div class="apv-card" id="apvBoost">
      <div class="apv-card-head">
        <span class="apv-card-icon"><i data-icon="gauge"></i></span>
        <div class="apv-card-title">
          <strong>Boost quiet mic</strong>
          <span>Louder voice without clipping. Reaches Discord, OmeTV and games through CABLE Output.</span>
        </div>
        <button class="icon-btn apv-help" data-guide="boost" type="button" title="How do I set this up?">${MK.icon('circle-help')}</button>
        <label class="switch" title="Boost on or off"><input id="apvBoostOn" type="checkbox" /><span class="slider"></span></label>
      </div>
      <div class="apv-card-body">
        <div class="segmented apv-seg" id="apvBoostMode">
          <button class="layout-btn" data-mode="manual" type="button">Manual</button>
          <button class="layout-btn" data-mode="auto" type="button">Auto level</button>
        </div>
        <div class="apv-boost-manual">
          <div class="field">
            <span>Boost</span>
            <div class="range-row"><input id="apvGain" class="range" type="range" min="0" max="24" step="0.5" /><span id="apvGainLabel" class="range-value apv-range">+6 dB</span></div>
          </div>
          <div class="apv-autoset">
            <button id="apvAutoSet" class="btn btn-ghost small" type="button" title="Talk normally for 5 seconds; the boost is picked for you. Uses your mic only while it listens.">${MK.icon('wand')}<span>Auto-set</span></button>
            <div class="apv-autoset-bar hidden"><span id="apvAutoSetFill"></span></div>
            <span id="apvAutoSetText" class="hint">Talk for 5 s and the boost is picked for you.</span>
          </div>
        </div>
        <div class="apv-boost-auto hidden">
          <div class="field">
            <span>Target level</span>
            <div class="range-row"><input id="apvTarget" class="range" type="range" min="-30" max="-10" step="1" /><span id="apvTargetLabel" class="range-value apv-range">-18 dBFS</span></div>
          </div>
          <div class="apv-autostate"><span id="apvAutoBadge" class="badge">Idle</span><span id="apvAutoGain" class="hint">Raises your voice to the target, and holds still while you're quiet so background noise isn't pumped up.</span></div>
        </div>
        <div class="apv-meters">
          <div class="apv-meter-row"><span>Before</span><div class="apv-meter"><span id="apvInFill"></span></div><b id="apvInVal">–</b></div>
          <div class="apv-meter-row"><span>After</span><div class="apv-meter out"><span id="apvOutFill"></span><i id="apvTargetMark" title="Target"></i></div><b id="apvOutVal">–</b></div>
        </div>
        <div class="apv-foot"><span id="apvLimBadge" class="badge">Limiter idle</span><span class="hint">Compressor + brickwall limiter at -1 dBFS.</span></div>
      </div>
    </div>

    <div class="apv-card" id="apvStudio">
      <div class="apv-card-head">
        <span class="apv-card-icon"><i data-icon="sparkles"></i></span>
        <div class="apv-card-title">
          <strong>Studio voice</strong>
          <span>Radio-style polish: EQ, de-esser, compressor and limiter in one click.</span>
        </div>
        <button class="icon-btn apv-help" data-guide="studio" type="button" title="How do I set this up?">${MK.icon('circle-help')}</button>
      </div>
      <div class="apv-card-body">
        <div id="apvStudioPresets" class="apv-presets"></div>
        <p id="apvStudioHint" class="apv-studio-hint"></p>
        <div id="apvStudioChips" class="apv-chips"></div>
        <details class="ap-details apv-adv" id="apvAdv">
          <summary>Advanced</summary>
          <div class="apv-adv-grid">
            ${[
              ['lowCutHz', 'Low cut', 0, 200, 5], ['warmthDb', 'Warmth', -6, 8, 0.5], ['warmthHz', 'Warmth at', 80, 300, 10],
              ['presenceDb', 'Presence', -4, 8, 0.5], ['presenceHz', 'Presence at', 2500, 6000, 100], ['airDb', 'Air (10 kHz)', -4, 8, 0.5],
              ['deEss', 'De-esser', 0, 100, 5], ['compThresholdDb', 'Comp threshold', -40, -6, 1], ['compRatio', 'Comp ratio', 1, 8, 0.5],
              ['makeupDb', 'Makeup gain', 0, 12, 0.5]
            ].map(([k, label, min, max, step]) => `
              <div class="field"><span>${label}</span><div class="range-row"><input data-studio="${k}" class="range" type="range" min="${min}" max="${max}" step="${step}" /><span class="range-value apv-range" data-studio-label="${k}"></span></div></div>`).join('')}
          </div>
          <div class="apv-adv-foot"><span id="apvModified" class="badge warn hidden">Tweaked</span><button id="apvStudioReset" class="btn btn-ghost small" type="button">${MK.icon('refresh-cw')}Reset to preset</button></div>
        </details>
        <div class="apv-ab">
          <button id="apvAb" class="btn btn-ghost small" type="button" title="Records 5 s from your mic, then plays it with Studio voice and without. Uses your mic only when you press it.">${MK.icon('arrow-left-right')}<span>A/B: record 5 s</span></button>
          <span id="apvAbText" class="hint">Hear the difference: studio first, then your raw mic.</span>
        </div>
      </div>
    </div>`;

  if (fxSection) {
    const body = fxSection.querySelector('.card-body');
    const anchor = body && body.querySelector('.ap-sub-row');
    const heading = document.createElement('h4');
    heading.className = 'ap-sub apv-sub';
    heading.textContent = 'Loudness & studio voice';
    if (anchor) { body.insertBefore(heading, anchor); body.insertBefore(voiceRow, anchor); }
    else if (body) { body.appendChild(heading); body.appendChild(voiceRow); }
    MK.hydrate(voiceRow);
  } else {
    const wrap = document.createElement('section');
    wrap.className = 'section card ap-section';
    wrap.innerHTML = '<div class="card-body"></div>';
    wrap.firstChild.appendChild(voiceRow);
    MK.addSection('audio', wrap);
  }

  /* ============================================================
     Duo cam card
     ============================================================ */

  const duoSection = document.createElement('section');
  duoSection.className = 'section card ap-section apv-duo';
  duoSection.id = 'apvDuoSection';
  duoSection.innerHTML = `
    <div class="card-head">
      <div class="card-title">
        <span class="card-icon"><i data-icon="users"></i></span>
        <div>
          <h3>Duo cam (OmeTV)</h3>
          <p>Strangers on OmeTV see you and your Discord friend side by side, and hear you both.</p>
        </div>
      </div>
      <div class="apv-head-actions">
        <button class="btn btn-ghost small apv-help-wide" data-guide="duo" type="button">${MK.icon('circle-help')}How do I set this up?</button>
        <button id="apvDuoBind" class="btn btn-ghost small" type="button" title="Start and stop Duo from your macro keyboard">${MK.icon('keyboard')}<span>Bind key</span></button>
      </div>
    </div>
    <div class="card-body">
      <div class="apv-lights" id="apvLights"></div>
      <div id="apvDuoNotices"></div>
      <div class="apv-duo-grid">
        <div class="apv-pane">
          <div class="apv-pane-head"><i data-icon="video"></i><strong>Video</strong><span>OBS builds the side-by-side picture and sends it to the OBS Virtual Camera.</span></div>
          <div class="apv-conn">
            <label class="field apv-host"><span>OBS host</span><input id="apvHost" class="text-input" type="text" spellcheck="false" autocomplete="off" /></label>
            <label class="field apv-port"><span>Port</span><input id="apvPort" class="text-input" type="number" min="1" max="65535" /></label>
            <label class="field apv-pass"><span>Password</span><input id="apvPass" class="text-input" type="password" autocomplete="new-password" spellcheck="false" /></label>
          </div>
          <div class="apv-conn-actions">
            <button id="apvConnect" class="btn btn-ghost small" type="button">${MK.icon('link')}Connect</button>
            <button id="apvFill" class="btn btn-ghost small" type="button" title="Read the port and password from OBS's own settings on this PC">${MK.icon('wand')}Fill from OBS</button>
            <span id="apvPassHint" class="hint">Stored encrypted for your Windows account.</span>
          </div>
          <label class="field"><span>Your webcam</span><select id="apvCamera" class="select"></select></label>
          <div class="apv-layout">
            <span class="field-label">Layout</span>
            <div class="apv-layout-opts" id="apvLayout">
              <button class="apv-layout-btn" data-layout="side" type="button"><span class="apv-lay-art side"><i>You</i><i>Friend</i></span><span>Side by side</span></button>
              <button class="apv-layout-btn" data-layout="pip" type="button"><span class="apv-lay-art pip"><i>Friend</i><i>You</i></span><span>Picture-in-picture</span></button>
            </div>
          </div>
          <div class="ap-switch-row" id="apvMeLeftRow"><div><strong>Me on the left</strong><span>Your friend on the right.</span></div><label class="switch"><input id="apvMeLeft" type="checkbox" /><span class="slider"></span></label></div>
          <div class="ap-switch-row"><div><strong>Back to my scene when stopping</strong><span>OBS returns to the scene that was live before.</span></div><label class="switch"><input id="apvRestore" type="checkbox" /><span class="slider"></span></label></div>
        </div>
        <div class="apv-pane">
          <div class="apv-pane-head"><i data-icon="audio-lines"></i><strong>Audio</strong><span>Your processed mic plus Discord, mixed into CABLE Input. Browser audio is never included.</span></div>
          <div class="apv-vol">
            <div class="apv-vol-top"><span class="apv-vol-name">${MK.icon('mic')}Me</span><span id="apvMeLabel" class="range-value">100%</span></div>
            <input id="apvMeVol" class="range" type="range" min="0" max="150" step="1" />
            <div class="apv-meter"><span id="apvMeLvl"></span></div>
          </div>
          <div class="apv-vol">
            <div class="apv-vol-top"><span class="apv-vol-name">${MK.icon('headphones')}Friend (Discord)</span><span id="apvFriendLabel" class="range-value">100%</span></div>
            <input id="apvFriendVol" class="range" type="range" min="0" max="150" step="1" />
            <div class="apv-meter"><span id="apvFriendLvl"></span></div>
          </div>
          <p id="apvMeMode" class="hint"></p>
          <div class="apv-ometv">
            <span class="apv-ometv-title">In OmeTV choose</span>
            <div class="apv-ometv-row"><span>${MK.icon('camera')}Camera</span><b>OBS Virtual Camera</b></div>
            <div class="apv-ometv-row"><span>${MK.icon('mic')}Microphone</span><b>CABLE Output</b></div>
          </div>
        </div>
      </div>
      <div class="apv-duo-foot">
        <div class="apv-consent">${MK.icon('shield-check')}<span>Ask your friend before sending their voice and video to strangers.</span></div>
        <span id="apvDuoStep" class="apv-duo-step"></span>
        <button id="apvDuoBtn" class="btn btn-primary apv-duo-btn" type="button">${MK.icon('play')}<span>Start Duo</span></button>
      </div>
    </div>`;
  MK.addSection('audio', duoSection);

  /* ============================================================
     Guide panel
     ============================================================ */

  const guide = document.createElement('div');
  guide.className = 'apv-guide-backdrop hidden';
  guide.id = 'apvGuide';
  guide.innerHTML = `
    <div class="apv-guide" role="dialog" aria-modal="true" aria-labelledby="apvGuideTitle">
      <div class="apv-guide-head">
        <span class="card-icon"><i data-icon="circle-help"></i></span>
        <div><h3 id="apvGuideTitle">How do I set this up?</h3><p id="apvGuideSub"></p></div>
        <button class="icon-btn" id="apvGuideClose" type="button" title="Close">${MK.icon('x')}</button>
      </div>
      <div class="apv-guide-progress"><span id="apvGuideProgress"></span></div>
      <ol id="apvGuideSteps" class="apv-steps"></ol>
      <div class="apv-guide-foot">
        <span id="apvGuideCount" class="hint"></span>
        <button class="btn btn-ghost small" id="apvGuideRecheck" type="button">${MK.icon('refresh-cw')}Check again</button>
        <button class="btn btn-primary small" id="apvGuideDone" type="button">Done</button>
      </div>
    </div>`;
  document.body.appendChild(guide);
  MK.hydrate(guide);

  const $ = (sel) => document.querySelector(sel);

  /* ============================================================
     Boost
     ============================================================ */

  function renderBoost() {
    if (!boost) return;
    const card = $('#apvBoost');
    card.classList.toggle('on', Boolean(boost.enabled));
    $('#apvBoostOn').checked = Boolean(boost.enabled);
    const auto = boost.mode === 'auto';
    card.querySelectorAll('#apvBoostMode .layout-btn').forEach((b) => b.classList.toggle('active', b.dataset.mode === boost.mode));
    card.querySelector('.apv-boost-manual').classList.toggle('hidden', auto);
    card.querySelector('.apv-boost-auto').classList.toggle('hidden', !auto);
    const gain = $('#apvGain');
    if (document.activeElement !== gain) gain.value = boost.gainDb;
    $('#apvGainLabel').textContent = signed(Number(gain.value)) + ' dB';
    MK.setRangeFill(gain);
    const target = $('#apvTarget');
    if (document.activeElement !== target) target.value = boost.targetDb;
    $('#apvTargetLabel').textContent = target.value + ' dBFS';
    MK.setRangeFill(target);
    $('#apvTargetMark').style.left = pct(Number(boost.targetDb)) + '%';
    $('#apvTargetMark').classList.toggle('hidden', !auto);
  }

  function sendBoost(preview) {
    MK.send('audioplus.setBoost', Object.assign({}, boost, { preview: Boolean(preview) }));
  }

  $('#apvBoostOn').addEventListener('change', (e) => { boost.enabled = e.target.checked; renderBoost(); sendBoost(); });
  $('#apvBoost').querySelectorAll('#apvBoostMode .layout-btn').forEach((b) => b.addEventListener('click', () => {
    boost.mode = b.dataset.mode;
    renderBoost();
    sendBoost();
  }));
  [['apvGain', 'gainDb'], ['apvTarget', 'targetDb']].forEach(([id, key]) => {
    const input = $('#' + id);
    input.addEventListener('input', () => {
      boost[key] = Number(input.value);
      renderBoost();
      later('boost', () => sendBoost(true), 80);
    });
    input.addEventListener('change', () => { boost[key] = Number(input.value); setTimeout(() => sendBoost(false), 100); input.blur(); });
  });

  let autoSetState = 'idle';
  $('#apvAutoSet').addEventListener('click', () => {
    if (autoSetState === 'listening') { MK.send('audioplus.boostAutoSetCancel'); return; }
    MK.send('audioplus.boostAutoSet');
  });
  function onAutoSet(p) {
    autoSetState = p.state;
    const bar = $('#apvBoost .apv-autoset-bar');
    const text = $('#apvAutoSetText');
    const btn = $('#apvAutoSet');
    bar.classList.toggle('hidden', p.state !== 'listening');
    btn.classList.toggle('on', p.state === 'listening');
    btn.querySelector('span').textContent = p.state === 'listening' ? 'Cancel' : 'Auto-set';
    if (p.state === 'listening') {
      $('#apvAutoSetFill').style.width = Math.round((p.progress || 0) * 100) + '%';
      text.textContent = 'Listening… talk like you would in a call.';
    } else if (p.state === 'done') {
      text.textContent = `Your voice was about ${Math.round(p.speechDb)} dBFS, so the boost is ${signed(p.gainDb)} dB.`;
    } else if (p.state === 'error') {
      text.textContent = p.error || 'Auto-set did not work.';
    } else {
      text.textContent = 'Talk for 5 s and the boost is picked for you.';
    }
    text.classList.toggle('apv-err', p.state === 'error');
  }

  function onMeter(m) {
    const active = m && m.active;
    $('#apvInFill').style.width = active ? pct(m.level) + '%' : '0%';
    $('#apvInVal').textContent = active ? fmtDb(m.level) : '–';
    const out = active && m.outLevel !== undefined ? m.outLevel : null;
    $('#apvOutFill').style.width = out !== null ? pct(out) + '%' : '0%';
    $('#apvOutVal').textContent = out !== null ? fmtDb(out) : '–';
    const lim = $('#apvLimBadge');
    const chainOn = (boost && boost.enabled) || (studio && studio.preset !== 'off');
    if (!active || !chainOn) { lim.className = 'badge'; lim.textContent = active ? 'Limiter off' : 'Limiter idle'; }
    else if (m.limiter < -0.5) { lim.className = 'badge warn'; lim.textContent = `Limiting ${m.limiter.toFixed(1)} dB`; }
    else { lim.className = 'badge ok'; lim.textContent = 'No clipping'; }
    const badge = $('#apvAutoBadge');
    if (boost && boost.enabled && boost.mode === 'auto' && active) {
      badge.className = 'badge ' + (m.learning ? 'accent' : '');
      badge.textContent = m.learning ? 'Adjusting' : 'Holding';
      $('#apvAutoGain').textContent = `Auto gain ${signed(m.boostGain || 0)} dB. ${m.learning ? 'Following your voice.' : 'Quiet now: gain held so noise is not pumped up.'}`;
    } else {
      badge.className = 'badge';
      badge.textContent = 'Idle';
    }
  }

  /* ============================================================
     Studio
     ============================================================ */

  function studioPresets() { return (voice && voice.studioPresets) || DEFAULT_STUDIO; }

  const STUDIO_FMT = {
    lowCutHz: (v) => (v <= 0 ? 'Off' : v + ' Hz'), warmthDb: (v) => signed(v) + ' dB', warmthHz: (v) => v + ' Hz',
    presenceDb: (v) => signed(v) + ' dB', presenceHz: (v) => (v / 1000).toFixed(1) + ' kHz', airDb: (v) => signed(v) + ' dB',
    deEss: (v) => (v <= 0 ? 'Off' : Math.round(v)), compThresholdDb: (v) => v + ' dB', compRatio: (v) => (v <= 1 ? 'Off' : v + ':1'),
    makeupDb: (v) => signed(v) + ' dB'
  };

  function renderStudio() {
    if (!studio) return;
    const box = $('#apvStudioPresets');
    const all = [{ id: 'off', name: 'Off', hint: 'Your mic as it is.' }].concat(studioPresets());
    box.innerHTML = all.map((p) => `
      <button class="apv-preset ${studio.preset === p.id ? 'on' : ''}" data-preset="${esc(p.id)}" type="button" title="${esc(p.hint || p.name)}">
        <span class="apv-preset-icon">${MK.icon(STUDIO_ICONS[p.id] || 'sparkles')}</span><span>${esc(p.name)}</span>
      </button>`).join('');
    box.querySelectorAll('.apv-preset').forEach((b) => b.addEventListener('click', () => {
      const id = b.dataset.preset;
      const preset = studioPresets().find((p) => p.id === id);
      studio = Object.assign({}, studio, preset ? preset.values : {}, { preset: id, modified: false });
      renderStudio();
      MK.send('audioplus.studioPreset', { preset: id });
    }));
    const on = studio.preset !== 'off';
    $('#apvStudio').classList.toggle('on', on);
    const current = studioPresets().find((p) => p.id === studio.preset);
    $('#apvStudioHint').textContent = current ? current.hint : 'Pick a preset to polish your voice. Works together with the boost and noise suppression.';
    $('#apvStudioChips').innerHTML = on ? [
      ['Low cut', STUDIO_FMT.lowCutHz(studio.lowCutHz)],
      ['Warmth', STUDIO_FMT.warmthDb(studio.warmthDb)],
      ['Presence', `${STUDIO_FMT.presenceDb(studio.presenceDb)} @ ${STUDIO_FMT.presenceHz(studio.presenceHz)}`],
      ['Air', STUDIO_FMT.airDb(studio.airDb)],
      ['De-esser', STUDIO_FMT.deEss(studio.deEss)],
      ['Compressor', studio.compRatio <= 1 ? 'Off' : `${studio.compRatio}:1 @ ${studio.compThresholdDb} dB`],
      ['Makeup', STUDIO_FMT.makeupDb(studio.makeupDb)],
      ['Limiter', '-1 dBFS']
    ].map(([k, v]) => `<span class="apv-chip"><em>${k}</em>${esc(String(v))}</span>`).join('') : '';
    $('#apvStudioChips').classList.toggle('hidden', !on);
    const adv = $('#apvAdv');
    adv.classList.toggle('hidden', !on);
    adv.querySelectorAll('[data-studio]').forEach((input) => {
      const k = input.dataset.studio;
      if (document.activeElement !== input) input.value = studio[k];
      MK.setRangeFill(input);
      adv.querySelector(`[data-studio-label="${k}"]`).textContent = STUDIO_FMT[k](Number(input.value));
    });
    $('#apvModified').classList.toggle('hidden', !studio.modified);
    $('#apvStudioReset').disabled = !studio.modified;
  }

  $('#apvAdv').querySelectorAll('[data-studio]').forEach((input) => {
    const k = input.dataset.studio;
    input.addEventListener('input', () => {
      studio[k] = Number(input.value);
      $('#apvAdv').querySelector(`[data-studio-label="${k}"]`).textContent = STUDIO_FMT[k](studio[k]);
      MK.setRangeFill(input);
      later('studio', () => MK.send('audioplus.setStudio', Object.assign({}, studio, { preview: true })), 80);
    });
    input.addEventListener('change', () => {
      studio[k] = Number(input.value);
      setTimeout(() => MK.send('audioplus.setStudio', Object.assign({}, studio, { preview: false })), 100);
      input.blur();
    });
  });
  $('#apvStudioReset').addEventListener('click', () => MK.send('audioplus.studioPreset', { preset: studio.preset }));

  $('#apvAb').addEventListener('click', () => {
    if (studio && studio.preset === 'off') { MK.toast('Pick a Studio voice preset first, then compare.', 'info'); return; }
    const mic = document.getElementById('apMtMic');
    const out = document.getElementById('apMtOut');
    MK.send('audioplus.studioAb', { micId: mic ? mic.value : '', outputId: out ? out.value : '', volume: 100 });
    $('#apvAbText').textContent = 'Starting…';
  });

  function onMicTest(p) {
    const text = $('#apvAbText');
    const btn = $('#apvAb');
    if (p.kind === 'state' && p.ab === 'recording' && p.state === 'recording') {
      btn.classList.add('on');
      text.textContent = 'Recording 5 s… talk normally.';
    } else if (p.kind === 'level' && p.ab) {
      btn.classList.add('on');
      text.innerHTML = p.ab === 'processed' ? `Playing <b>A: Studio voice</b>` : `Playing <b>B: your raw mic</b>`;
    } else if (p.kind === 'level' && p.state === 'recording' && btn.classList.contains('on')) {
      text.textContent = `Recording ${Math.min(5, p.seconds).toFixed(1)} s of 5… talk normally.`;
    } else if (p.kind === 'state' && p.state !== 'recording' && p.state !== 'playing') {
      if (btn.classList.contains('on')) text.textContent = p.error ? p.error : 'Done. Press again to compare once more.';
      btn.classList.remove('on');
    }
  }

  /* ============================================================
     Duo
     ============================================================ */

  function renderDuoSettings() {
    const d = voice && voice.duo;
    if (!d) return;
    const set = (id, v) => { const el = $('#' + id); if (document.activeElement !== el) el.value = v; };
    set('apvHost', d.obsHost);
    set('apvPort', d.obsPort);
    const pass = $('#apvPass');
    pass.placeholder = d.hasPassword ? 'Saved (type to change)' : 'From OBS > Tools > WebSocket Server Settings';
    const cams = (voice.cameras || []);
    const sel = $('#apvCamera');
    if (document.activeElement !== sel) {
      const opts = ['<option value="">No webcam (show only my friend)</option>'].concat(cams.map((c) => `<option value="${esc(c)}">${esc(c)}</option>`));
      if (d.camera && !cams.includes(d.camera)) opts.push(`<option value="${esc(d.camera)}">${esc(d.camera)} (not connected)</option>`);
      sel.innerHTML = opts.join('');
      sel.value = d.camera || '';
    }
    $('#apvLayout').querySelectorAll('.apv-layout-btn').forEach((b) => b.classList.toggle('on', b.dataset.layout === d.layout));
    $('#apvMeLeft').checked = Boolean(d.meLeft);
    $('#apvMeLeftRow').classList.toggle('hidden', d.layout !== 'side' || !d.camera);
    $('#apvRestore').checked = Boolean(d.restoreScene);
    [['apvMeVol', 'apvMeLabel', d.meVolume], ['apvFriendVol', 'apvFriendLabel', d.friendVolume]].forEach(([id, label, v]) => {
      const el = $('#' + id);
      if (document.activeElement !== el) el.value = v;
      $('#' + label).textContent = el.value + '%';
      MK.setRangeFill(el);
    });
    const art = $('#apvLayout .apv-lay-art.side');
    art.classList.toggle('swap', !d.meLeft);
    const keys = MK.bindingsFor('audioplus.duo').map((b) => MK.describeBinding(b));
    $('#apvDuoBind').innerHTML = MK.icon('keyboard') + (keys.length ? `<span class="keycap ap-keycap">${esc(keys[0].split(' · ')[0])}</span>` : '<span>Bind key</span>');
  }

  function light(ok, label, title, warn) {
    return `<div class="apv-light ${ok ? 'ok' : warn ? 'warn' : ''}" title="${esc(title || '')}"><i></i><span>${esc(label)}</span></div>`;
  }

  function renderDuo() {
    const s = duo || { obs: { state: 'disconnected' }, cable: {}, discord: {} };
    const obsOk = s.obs.state === 'connected';
    const obsTitle = obsOk ? `Connected to OBS ${s.obs.version || ''}` : s.obs.state === 'connecting' ? 'Connecting…' : (s.obs.error || 'Not connected');
    const discordAudio = s.discord.audio;
    $('#apvLights').innerHTML = [
      light(obsOk, obsOk ? 'OBS connected' : s.obs.state === 'connecting' ? 'OBS connecting…' : 'OBS not connected', obsTitle, s.obs.state === 'connecting'),
      light(s.virtualCam, s.virtualCam ? 'Virtual cam on' : 'Virtual cam off', 'OBS Virtual Camera'),
      light(s.cable.found, s.cable.found ? 'VB-Cable found' : 'VB-Cable missing', s.cable.name || 'Install VB-Cable'),
      light(discordAudio, discordAudio ? (s.discord.heard ? 'Discord audio live' : 'Discord audio found') : s.discord.running ? 'Discord: no audio yet' : 'Discord not running',
        s.discord.running ? 'Discord is playing sound on this PC' : 'Open Discord and join the call', s.discord.running && !discordAudio)
    ].join('');

    const notices = [];
    if (s.discord.loop) notices.push(['warn', 'Discord sends its sound to <b>CABLE Input</b>. That would loop your friend back into the call. In Discord, set <b>Output Device</b> to your headphones.']);
    if (s.discord.error) notices.push(['warn', esc(s.discord.error)]);
    if (s.error) notices.push(['warn', esc(s.error)]);
    if (s.warning) notices.push(['', esc(s.warning)]);
    if (!obsOk && s.obs.error && !s.error && s.obs.state === 'error') notices.push(['warn', esc(s.obs.error)]);
    $('#apvDuoNotices').innerHTML = notices.map(([cls, html]) => `<div class="notice ${cls}">${MK.icon(cls ? 'triangle-alert' : 'info')}<span>${html}</span></div>`).join('');

    const btn = $('#apvDuoBtn');
    btn.disabled = Boolean(s.busy);
    btn.classList.toggle('btn-danger-solid', Boolean(s.running));
    btn.innerHTML = s.busy ? '<span class="spinner"></span><span>' + (s.running ? 'Stopping…' : 'Starting…') + '</span>'
      : MK.icon(s.running ? 'square' : 'play') + `<span>${s.running ? 'Stop Duo' : 'Start Duo'}</span>`;
    $('#apvDuoStep').textContent = s.step || (s.running ? 'Live: OmeTV sees the Duo scene.' : '');
    duoSection.classList.toggle('live', Boolean(s.running));

    const mode = $('#apvMeMode');
    mode.textContent = s.meMode === 'soundboard'
      ? 'Your mic already reaches the cable through the Soundboard, so set its level there; only Discord is added here.'
      : s.running ? 'Your mic goes through Mic effects (boost, studio voice) before the cable.' : 'Uses the Soundboard microphone (or the Windows default) through your Mic effects.';
    if (!s.running) { $('#apvMeLvl').style.width = '0%'; $('#apvFriendLvl').style.width = '0%'; }
  }

  function onDuoLevel(p) {
    $('#apvMeLvl').style.width = pct(p.me) + '%';
    $('#apvFriendLvl').style.width = pct(p.friend) + '%';
    $('#apvMeLvl').classList.toggle('hot', p.me > -1);
    $('#apvFriendLvl').classList.toggle('hot', p.friend > -1);
  }

  function sendDuo(patch) {
    if (voice) voice.duo = Object.assign({}, voice.duo, patch);
    MK.send('audioplus.duoSettings', patch);
    renderDuoSettings();
  }

  $('#apvHost').addEventListener('change', (e) => sendDuo({ obsHost: e.target.value.trim() }));
  $('#apvPort').addEventListener('change', (e) => sendDuo({ obsPort: Number(e.target.value) || 4455 }));
  $('#apvPass').addEventListener('change', (e) => {
    const v = e.target.value;
    e.target.value = '';
    sendDuo(v ? { password: v } : { clearPassword: true });
    MK.toast(v ? 'Password saved (encrypted).' : 'Password cleared.', 'info');
  });
  $('#apvConnect').addEventListener('click', () => MK.send('audioplus.duoConnect'));
  $('#apvFill').addEventListener('click', () => MK.send('audioplus.duoFillPassword'));
  $('#apvCamera').addEventListener('change', (e) => { sendDuo({ camera: e.target.value }); e.target.blur(); });
  $('#apvLayout').querySelectorAll('.apv-layout-btn').forEach((b) => b.addEventListener('click', () => sendDuo({ layout: b.dataset.layout })));
  $('#apvMeLeft').addEventListener('change', (e) => sendDuo({ meLeft: e.target.checked }));
  $('#apvRestore').addEventListener('change', (e) => sendDuo({ restoreScene: e.target.checked }));
  [['apvMeVol', 'apvMeLabel', 'meVolume'], ['apvFriendVol', 'apvFriendLabel', 'friendVolume']].forEach(([id, label, key]) => {
    const el = $('#' + id);
    el.addEventListener('input', () => {
      $('#' + label).textContent = el.value + '%';
      MK.setRangeFill(el);
      later(key, () => MK.send('audioplus.duoSettings', { [key]: Number(el.value), preview: true }), 60);
    });
    el.addEventListener('change', () => { setTimeout(() => sendDuo({ [key]: Number(el.value) }), 80); el.blur(); });
  });
  $('#apvDuoBtn').addEventListener('click', () => {
    const running = duo && duo.running;
    if (duo) { duo.busy = true; renderDuo(); }
    MK.send(running ? 'audioplus.duoStop' : 'audioplus.duoStart');
  });
  $('#apvDuoBind').addEventListener('click', () => MK.bindKey({ type: 'audioplus.duo', target: 'toggle', label: 'Start / stop Duo cam', name: 'Duo cam' }));

  MK.registerActions([
    { type: 'audioplus.duo', target: 'toggle', label: 'Start / stop Duo cam', icon: 'users', group: 'Audio', description: 'OmeTV: you and your Discord friend side by side (OBS + VB-Cable)' },
    { type: 'audioplus.duo', target: 'start', label: 'Start Duo cam', icon: 'users', group: 'Audio', hidden: true },
    { type: 'audioplus.duo', target: 'stop', label: 'Stop Duo cam', icon: 'users', group: 'Audio', hidden: true }
  ]);

  /* ============================================================
     Guides
     ============================================================ */

  const GUIDES = {
    boost: { title: 'Boost quiet mic', sub: 'Your boosted voice reaches Discord, OmeTV and games through the virtual cable.' },
    studio: { title: 'Studio voice', sub: 'Studio voice runs in the same mic chain as the boost, through the virtual cable.' },
    duo: { title: 'Duo cam (OmeTV)', sub: 'OBS makes the picture, VB-Cable carries both voices. Do these once.' }
  };

  function downloadBtn(target, label) {
    return `<button class="btn btn-ghost small" data-download="${target}" type="button">${MK.icon('download')}${label}</button>`;
  }

  function steps(card, s) {
    const sb = s.soundboard || {};
    const cable = {
      id: 'vbcable', ok: s.vbCable, title: 'Install VB-Cable (free)',
      body: s.vbCable ? `Found <b>${esc(s.cableName || 'CABLE Input')}</b>.` : 'VB-Cable adds a virtual cable: whatever plays into <b>CABLE Input</b> comes out of <b>CABLE Output</b> as a microphone. Restart the PC after installing.',
      actions: s.vbCable ? '' : downloadBtn('vbcable', 'Download VB-Cable')
    };
    if (card === 'duo') {
      return [
        { id: 'obs', ok: s.obsInstalled, title: 'Install OBS Studio (free)', body: s.obsInstalled ? 'OBS Studio is installed.' + (s.obsRunning ? ' It is running.' : ' Open it before pressing Start Duo.') : 'OBS builds the side-by-side picture of you and your friend.', actions: s.obsInstalled ? '' : downloadBtn('obs', 'Download OBS') },
        { id: 'ws', ok: s.wsReachable, title: 'Turn on the OBS WebSocket server',
          body: s.wsReachable ? `OBS answers on port ${esc(String((s.ws && s.ws.port) || 4455))}.`
            : 'In OBS open <b>Tools &gt; WebSocket Server Settings</b>, tick <b>Enable WebSocket server</b> and press <b>Apply</b>. Then click <b>Show Connect Info</b>, copy the <b>Server Password</b> and paste it in the Duo card (or press <b>Fill from OBS</b>).' + (s.ws && s.ws.found && !s.ws.enabled ? '<br><span class="apv-warn-text">OBS has the server switched off right now.</span>' : '') },
        { id: 'vcam', ok: s.virtualCam, title: 'OBS Virtual Camera available', body: s.virtualCam ? 'The OBS Virtual Camera is registered with Windows.' : 'It comes with OBS. If OmeTV doesn\'t list it, open OBS and click <b>Start Virtual Camera</b> once.' },
        cable,
        { id: 'discord', ok: s.discordRunning && !s.discordOnCable, warn: s.discordOnCable, title: 'Open Discord and start the video call',
          body: (s.discordRunning ? 'Discord is running. ' : 'Start Discord and call your friend with video. ') + 'Keep Discord\'s <b>Output Device</b> on your <b>headphones</b> (User Settings &gt; Voice &amp; Video), never CABLE Input.' + (s.discordOnCable ? '<br><span class="apv-warn-text">Discord sends its sound to CABLE Input: that would loop.</span>' : '') + ' Keep your friend\'s video visible in the Discord window.' },
        { id: 'ometv', ok: null, title: 'In OmeTV pick the camera and mic', body: 'Allow camera and mic when the site asks, then choose camera <b>OBS Virtual Camera</b> and microphone <b>CABLE Output</b>. Press <b>Start Duo</b> here first.' },
        { id: 'consent', ok: null, title: 'Ask your friend first', body: 'Their face and voice go to strangers. Make sure they are happy with that.' }
      ];
    }
    const list = [
      cable,
      { id: 'soundboard', ok: sb.running && sb.hasMic && sb.onCable, title: 'Send your mic into the cable with the Soundboard',
        body: sb.running && sb.hasMic && sb.onCable ? 'The Soundboard is on, with your mic, into CABLE Input.' : 'In the <b>Soundboard</b> card above: switch it on, choose <b>your microphone</b>, and pick <b>CABLE Input</b> as the cable.' },
      { id: 'apps', ok: null, title: 'Pick CABLE Output as your mic in your apps', body: 'In Discord (Voice &amp; Video &gt; Input Device), in OmeTV, and in game voice chat, choose <b>CABLE Output</b>.' }
    ];
    if (card === 'boost') list.push({ id: 'autoset', ok: null, title: 'Let Auto-set pick the level', body: 'Press <b>Auto-set</b> and talk normally for 5 seconds. Or switch to <b>Auto level</b> to keep you at a steady loudness. Turn on the <b>Noise gate</b> too if your room is noisy.' });
    else list.push({ id: 'ab', ok: null, title: 'Compare with A/B', body: 'Pick a preset, press <b>A/B</b> and talk for 5 seconds: you hear the studio version, then your raw mic. Fine-tune under <b>Advanced</b>.' });
    return list;
  }

  function renderGuide() {
    if (!guideCard) return;
    const meta = GUIDES[guideCard];
    $('#apvGuideTitle').textContent = 'How do I set up ' + meta.title + '?';
    $('#apvGuideSub').textContent = meta.sub;
    const box = $('#apvGuideSteps');
    if (!setup || setup.card !== guideCard) {
      box.innerHTML = '<li class="apv-step-loading"><span class="spinner"></span>Checking this PC…</li>';
      $('#apvGuideCount').textContent = '';
      $('#apvGuideProgress').style.width = '0%';
      return;
    }
    const list = steps(guideCard, setup);
    const checkable = list.filter((st) => st.ok !== null);
    const done = checkable.filter((st) => st.ok).length;
    box.innerHTML = list.map((st, i) => {
      const state = st.ok === null ? 'info' : st.ok ? 'ok' : st.warn ? 'warn' : 'todo';
      const icon = state === 'ok' ? 'circle-check' : state === 'warn' ? 'triangle-alert' : state === 'info' ? 'info' : 'circle-dashed';
      return `<li class="apv-step ${state}">
        <span class="apv-step-mark">${MK.icon(icon)}</span>
        <div class="apv-step-main">
          <strong><em>${i + 1}</em>${esc(st.title)}</strong>
          <p>${st.body}</p>
          ${st.actions ? `<div class="apv-step-actions">${st.actions}</div>` : ''}
        </div>
      </li>`;
    }).join('');
    box.querySelectorAll('[data-download]').forEach((b) => b.addEventListener('click', () => MK.send('audioplus.openDownload', { target: b.dataset.download })));
    $('#apvGuideCount').textContent = `${done} of ${checkable.length} ready`;
    $('#apvGuideProgress').style.width = (checkable.length ? (done / checkable.length) * 100 : 0) + '%';
  }

  function openGuide(card) {
    guideCard = card;
    if (!setup || setup.card !== card) setup = null;
    guide.classList.remove('hidden');
    renderGuide();
    if (!demoMode) MK.send('audioplus.setupCheck', { card });
  }
  function closeGuide() { guide.classList.add('hidden'); guideCard = null; }

  document.querySelectorAll('[data-guide]').forEach((b) => b.addEventListener('click', () => openGuide(b.dataset.guide)));
  $('#apvGuideClose').addEventListener('click', closeGuide);
  $('#apvGuideDone').addEventListener('click', closeGuide);
  $('#apvGuideRecheck').addEventListener('click', () => { setup = null; renderGuide(); MK.send('audioplus.setupCheck', { card: guideCard }); });
  guide.addEventListener('mousedown', (e) => { if (e.target === guide) closeGuide(); });
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape' && guideCard) closeGuide(); });

  /* ============================================================
     Host messages
     ============================================================ */

  function onVoice(v) {
    voice = v;
    boost = Object.assign({}, v.boost);
    studio = Object.assign({}, v.studio);
    renderBoost();
    renderStudio();
    renderDuoSettings();
  }

  const live = (fn) => (p) => { if (!demoMode) fn(p); };
  MK.on('audioplus.voice', live(onVoice));
  MK.on('audioplus.duo', live((p) => { duo = p; renderDuo(); }));
  MK.on('audioplus.duoLevel', live(onDuoLevel));
  MK.on('audioplus.meter', live(onMeter));
  MK.on('audioplus.autoSet', live(onAutoSet));
  MK.on('audioplus.mictest', live(onMicTest));
  MK.on('audioplus.setup', live((p) => { setup = p; if (guideCard === p.card) renderGuide(); }));
  MK.on('state', () => renderDuoSettings());

  renderDuo();
  MK.send('audioplus.voiceGet');

  /* ============================================================
     Demo (standalone preview, or window.MKAudioVoice.demo() from DevTools)
     ============================================================ */

  function demo() {
    demoMode = true;
    onVoice({
      boost: { enabled: true, mode: 'auto', gainDb: 9, targetDb: -18 },
      studio: Object.assign({ preset: 'broadcast', modified: false }, DEFAULT_STUDIO[1].values),
      studioPresets: DEFAULT_STUDIO,
      duo: { obsHost: '127.0.0.1', obsPort: 4455, hasPassword: true, camera: 'Logitech C920', layout: 'side', meLeft: true, restoreScene: true, meVolume: 100, friendVolume: 85 },
      cameras: ['Logitech C920']
    });
    onMeter({ active: true, level: -41, outLevel: -18.4, boostGain: 21.5, limiter: -0.2, learning: true });
    duo = { running: true, busy: false, obs: { state: 'connected', version: '30.2.3' }, virtualCam: true, cable: { found: true, name: 'CABLE Input (VB-Audio Virtual Cable)' }, discord: { running: true, audio: true, heard: true, loop: false }, meMode: 'here' };
    renderDuo();
    onDuoLevel({ me: -16, friend: -21 });
  }
  function demoGuide(card, values) {
    demoMode = true;
    setup = Object.assign({ card }, values);
    openGuide(card);
  }
  window.MKAudioVoice = { demo, demoGuide, live() { demoMode = false; MK.send('audioplus.voiceGet'); } };
  if (!(window.chrome && window.chrome.webview)) demo();
})();
