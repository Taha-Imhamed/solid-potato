/* Audio extras: per-app mixer + routing, app recorder, push-to-talk, mic noise suppression and voice
   effects, mic test, and soundboard ducking (shown inside the Soundboard card).
   Sections are added to the existing Audio view. Host module: Modules/AudioPlus/AudioPlusModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  const esc = MK.escapeHtml;

  MK.addIcons({
    'sliders-horizontal': '<line x1="21" x2="14" y1="4" y2="4"/><line x1="10" x2="3" y1="4" y2="4"/><line x1="21" x2="12" y1="12" y2="12"/><line x1="8" x2="3" y1="12" y2="12"/><line x1="21" x2="16" y1="20" y2="20"/><line x1="12" x2="3" y1="20" y2="20"/><line x1="14" x2="14" y1="2" y2="6"/><line x1="8" x2="8" y1="10" y2="14"/><line x1="16" x2="16" y1="18" y2="22"/>',
    'radio': '<path d="M4.9 19.1C1 15.2 1 8.8 4.9 4.9"/><path d="M7.8 16.2c-2.3-2.3-2.3-6.1 0-8.5"/><circle cx="12" cy="12" r="2"/><path d="M16.2 7.8c2.3 2.3 2.3 6.1 0 8.5"/><path d="M19.1 4.9C23 8.8 23 15.1 19.1 19"/>',
    'waves': '<path d="M2 6c.6.5 1.2 1 2.5 1C7 7 7 5 9.5 5c2.6 0 2.4 2 5 2 2.5 0 2.5-2 5-2 1.3 0 1.9.5 2.5 1"/><path d="M2 12c.6.5 1.2 1 2.5 1 2.5 0 2.5-2 5-2 2.6 0 2.4 2 5 2 2.5 0 2.5-2 5-2 1.3 0 1.9.5 2.5 1"/><path d="M2 18c.6.5 1.2 1 2.5 1 2.5 0 2.5-2 5-2 2.6 0 2.4 2 5 2 2.5 0 2.5-2 5-2 1.3 0 1.9.5 2.5 1"/>',
    'wand-sparkles': '<path d="m21.64 3.64-1.28-1.28a1.21 1.21 0 0 0-1.72 0L2.36 18.64a1.21 1.21 0 0 0 0 1.72l1.28 1.28a1.2 1.2 0 0 0 1.72 0L21.64 5.36a1.2 1.2 0 0 0 0-1.72"/><path d="m14 7 3 3"/><path d="M5 6v4"/><path d="M19 14v4"/><path d="M10 2v2"/><path d="M7 8H3"/><path d="M21 16h-4"/><path d="M11 3H9"/>',
    'bot': '<path d="M12 8V4H8"/><rect width="16" height="12" x="4" y="8" rx="2"/><path d="M2 14h2"/><path d="M20 14h2"/><path d="M15 13v2"/><path d="M9 13v2"/>',
    'megaphone': '<path d="m3 11 18-5v12L3 14v-3z"/><path d="M11.6 16.8a3 3 0 1 1-5.8-1.6"/>',
    'phone': '<path d="M22 16.92v3a2 2 0 0 1-2.18 2 19.79 19.79 0 0 1-8.63-3.07 19.5 19.5 0 0 1-6-6 19.79 19.79 0 0 1-3.07-8.67A2 2 0 0 1 4.11 2h3a2 2 0 0 1 2 1.72 12.84 12.84 0 0 0 .7 2.81 2 2 0 0 1-.45 2.11L8.09 9.91a16 16 0 0 0 6 6l1.27-1.27a2 2 0 0 1 2.11-.45 12.84 12.84 0 0 0 2.81.7A2 2 0 0 1 22 16.92z"/>',
    'repeat': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
    'chevrons-up': '<path d="m17 11-5-5-5 5"/><path d="m17 18-5-5-5 5"/>',
    'chevrons-down': '<path d="m7 6 5 5 5-5"/><path d="m7 13 5 5 5-5"/>',
    'audio-waveform': '<path d="M2 13a2 2 0 0 0 2-2V7a2 2 0 0 1 4 0v13a2 2 0 0 0 4 0V4a2 2 0 0 1 4 0v13a2 2 0 0 0 4 0v-4a2 2 0 0 1 2-2"/>',
    'funnel': '<path d="M10 20a1 1 0 0 0 .553.895l2 1A1 1 0 0 0 14 21v-7a2 2 0 0 1 .517-1.341L21.74 4.67A1 1 0 0 0 21 3H3a1 1 0 0 0-.742 1.67l7.225 7.989A2 2 0 0 1 10 14z"/>',
    'shield': '<path d="M20 13c0 5-3.5 7.5-7.66 8.95a1 1 0 0 1-.67-.01C7.5 20.5 4 18 4 13V6a1 1 0 0 1 1-1c2 0 4.5-1.2 6.24-2.72a1.17 1.17 0 0 1 1.52 0C14.51 3.81 17 5 19 5a1 1 0 0 1 1 1z"/>',
    'route': '<circle cx="6" cy="19" r="3"/><path d="M9 19h8.5a3.5 3.5 0 0 0 0-7h-11a3.5 3.5 0 0 1 0-7H15"/><circle cx="18" cy="5" r="3"/>',
    'rotate-ccw': '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/>'
  });

  const PRESET_ICONS = {
    off: 'ban', pitchup: 'chevrons-up', pitchdown: 'chevrons-down', deep: 'megaphone', robot: 'bot',
    echo: 'repeat', reverb: 'waves', radio: 'radio', telephone: 'phone'
  };
  const PRESET_HINTS = {
    off: 'Your normal voice', pitchup: 'Higher, lighter voice', pitchdown: 'A bit lower', deep: 'Big, low voice',
    robot: 'Metallic ring modulation', echo: 'Repeating echo', reverb: 'Large room', radio: 'Crunchy walkie-talkie',
    telephone: 'Thin phone line'
  };
  const DEFAULT_PRESETS = [
    { id: 'pitchup', name: 'Pitch up' }, { id: 'pitchdown', name: 'Pitch down' }, { id: 'deep', name: 'Deep voice' },
    { id: 'robot', name: 'Robot' }, { id: 'echo', name: 'Echo' }, { id: 'reverb', name: 'Reverb' },
    { id: 'radio', name: 'Radio' }, { id: 'telephone', name: 'Telephone' }
  ];

  /* ---------- state ---------- */

  let host = null;     // audioplus.state
  let mixer = null;    // audioplus.mixer
  let ptt = null;      // audioplus.ptt
  let meter = null;    // audioplus.meter
  let fx = null;       // local copy of fx settings (sent whole on change)
  let visible = false;
  let demoMode = false; // demo data shown: ignore host updates
  let mixerSig = '';
  const peakEls = new Map();
  const throttles = {};

  function throttle(key, fn, wait = 120) {
    if (throttles[key]) { throttles[key].pending = fn; return; }
    fn();
    throttles[key] = { pending: null };
    setTimeout(() => {
      const pending = throttles[key].pending;
      delete throttles[key];
      if (pending) pending();
    }, wait);
  }

  function deviceGlyph(name) {
    if (/cable|vb-audio|voicemeeter|virtual/i.test(name)) return 'plug';
    if (/head(phone|set)|earbud|airpods|buds|earphone/i.test(name)) return 'headphones';
    if (/monitor|display|hdmi|displayport|tv/i.test(name)) return 'monitor';
    return 'speaker';
  }

  function presets() { return (host && host.presets) || DEFAULT_PRESETS; }
  function presetName(id) {
    if (id === 'off') return 'Off';
    const p = presets().find((x) => x.id === id);
    return p ? p.name : id;
  }

  function keysFor(type, target) {
    return MK.bindingsFor(type, target).map((b) => MK.describeBinding(b));
  }

  function keyChips(keys, empty) {
    if (!keys.length) return empty ? `<span class="ap-nokey">${esc(empty)}</span>` : '';
    return keys.map((k) => `<span class="keycap ap-keycap">${esc(k)}</span>`).join('');
  }

  /* ---------- sections ---------- */

  const mixerSection = document.createElement('section');
  mixerSection.className = 'section card ap-section';
  mixerSection.id = 'apMixerSection';
  mixerSection.innerHTML = `
    <div class="card-head">
      <div class="card-title">
        <span class="card-icon"><i data-icon="sliders-horizontal"></i></span>
        <div>
          <h3>App volume &amp; output</h3>
          <p>Set each app's volume, or send it somewhere else: Discord to your headset, the game to your speakers.</p>
        </div>
      </div>
      <button id="apMixerRefresh" class="btn btn-ghost small" type="button"><i data-icon="refresh-cw"></i>Refresh</button>
    </div>
    <div class="card-body">
      <div id="apRoutingNotice" class="notice warn hidden"><i data-icon="info"></i><span></span></div>
      <div id="apMixer" class="ap-mixer"><div class="ap-loading"><span class="spinner"></span>Looking for apps playing sound…</div></div>
      <div class="ap-rules">
        <div class="ap-rules-head">
          <div>
            <h4>Output rules</h4>
            <p class="hint">Saved per app. They come back automatically every time the app starts playing sound.</p>
          </div>
          <button id="apResetRoutes" class="btn btn-ghost small btn-danger" type="button"><i data-icon="rotate-ccw"></i>Reset all</button>
        </div>
        <div id="apRules" class="list ap-rule-list"></div>
      </div>
    </div>`;

  const pttSection = document.createElement('section');
  pttSection.className = 'section card ap-section';
  pttSection.id = 'apPttSection';
  pttSection.innerHTML = `
    <div class="card-head">
      <div class="card-title">
        <span class="card-icon"><i data-icon="radio"></i></span>
        <div>
          <h3>Push-to-talk</h3>
          <p>Hold a key on your macro keyboard to talk. Your mic stays muted the rest of the time.</p>
        </div>
      </div>
      <label class="switch" title="Push-to-talk mode: keep the mic muted unless a push-to-talk key is held"><input id="apPttMode" type="checkbox" /><span class="slider"></span></label>
    </div>
    <div class="card-body">
      <div class="ap-ptt-grid">
        <div id="apPttStatus" class="ap-ptt-status">
          <span class="ap-ptt-orb"><i data-icon="mic-off"></i></span>
          <div class="ap-ptt-text"><strong>Off</strong><span></span></div>
        </div>
        <div class="ap-ptt-settings">
          <label class="field">
            <span>Microphone</span>
            <select id="apPttTarget" class="select"></select>
          </label>
          <div class="field">
            <span>Release delay</span>
            <div class="range-row">
              <input id="apPttDelay" class="range" type="range" min="0" max="500" step="10" />
              <span id="apPttDelayLabel" class="range-value ap-range-wide">150 ms</span>
            </div>
          </div>
          <div class="ap-switch-row">
            <div><strong>Click sound</strong><span>A soft blip in your headphones when the mic opens and closes.</span></div>
            <label class="switch"><input id="apPttClick" type="checkbox" /><span class="slider"></span></label>
          </div>
        </div>
      </div>
      <div class="ap-keys">
        <div class="ap-key-group">
          <span class="ap-key-label">Push-to-talk keys</span>
          <div id="apPttKeys" class="ap-key-list"></div>
          <button id="apBindPtt" class="btn btn-ghost small" type="button"><i data-icon="keyboard"></i>Bind key</button>
        </div>
        <div class="ap-key-group">
          <span class="ap-key-label">Mute toggle keys</span>
          <div id="apToggleKeys" class="ap-key-list"></div>
          <button id="apBindToggle" class="btn btn-ghost small" type="button"><i data-icon="keyboard"></i>Bind key</button>
        </div>
        <button id="apToggleNow" class="btn btn-ghost small ap-toggle-now" type="button"><i data-icon="mic"></i>Mute / unmute now</button>
      </div>
      <div id="apPttNote" class="status-line ap-note"></div>
    </div>`;

  const fxSection = document.createElement('section');
  fxSection.className = 'section card ap-section';
  fxSection.id = 'apFxSection';
  fxSection.innerHTML = `
    <div class="card-head">
      <div class="card-title">
        <span class="card-icon"><i data-icon="wand-sparkles"></i></span>
        <div>
          <h3>Mic effects</h3>
          <p>Clean up your mic and change your voice. This is what people hear through the soundboard's virtual cable.</p>
        </div>
      </div>
      <button id="apHear" class="btn btn-ghost small ap-hear" type="button" title="Play your processed mic in your headphones"><i data-icon="ear"></i>Hear myself</button>
    </div>
    <div class="card-body">
      <div id="apFxNotice" class="notice hidden"><i data-icon="info"></i><span></span></div>

      <div class="ap-level">
        <span class="ap-level-label"><i data-icon="mic"></i>Mic level</span>
        <div class="ap-level-bar"><span id="apLevelFill"></span><i id="apLevelThreshold" title="Gate threshold"></i></div>
        <span id="apLevelValue" class="ap-level-value">–</span>
        <span id="apGateLed" class="badge ap-gate">Idle</span>
      </div>

      <h4 class="ap-sub">Noise suppression</h4>
      <div class="ap-ns-grid">
        <div class="ap-tile" data-stage="highPass">
          <div class="ap-tile-head">
            <span class="ap-tile-icon"><i data-icon="funnel"></i></span>
            <div class="ap-tile-text"><strong>Rumble filter</strong><span>Cuts hum, desk bumps and breath pops below the cutoff.</span></div>
            <label class="switch"><input data-fx="highPass" type="checkbox" /><span class="slider"></span></label>
          </div>
          <div class="field">
            <span>Cutoff</span>
            <div class="range-row"><input data-fx="highPassHz" class="range" type="range" min="40" max="250" step="5" /><span class="range-value ap-range-wide" data-label="highPassHz"></span></div>
          </div>
        </div>
        <div class="ap-tile" data-stage="denoise">
          <div class="ap-tile-head">
            <span class="ap-tile-icon"><i data-icon="audio-waveform"></i></span>
            <div class="ap-tile-text"><strong>Noise reduction</strong><span>Learns steady background noise (fans, hiss, hum) and removes it.</span></div>
            <label class="switch"><input data-fx="denoise" type="checkbox" /><span class="slider"></span></label>
          </div>
          <div class="field">
            <span>Strength</span>
            <div class="range-row"><input data-fx="denoiseStrength" class="range" type="range" min="0" max="100" step="1" /><span class="range-value ap-range-wide" data-label="denoiseStrength"></span></div>
          </div>
        </div>
        <div class="ap-tile" data-stage="gate">
          <div class="ap-tile-head">
            <span class="ap-tile-icon"><i data-icon="shield"></i></span>
            <div class="ap-tile-text"><strong>Noise gate</strong><span>Silences the mic between words, below the threshold.</span></div>
            <label class="switch"><input data-fx="gate" type="checkbox" /><span class="slider"></span></label>
          </div>
          <div class="field">
            <span>Threshold</span>
            <div class="range-row"><input data-fx="gateThresholdDb" class="range" type="range" min="-80" max="-10" step="1" /><span class="range-value ap-range-wide" data-label="gateThresholdDb"></span></div>
          </div>
          <div class="ap-switch-row compact">
            <div><strong>Adaptive</strong><span>Keeps the threshold above your room's noise.</span></div>
            <label class="switch"><input data-fx="gateAdaptive" type="checkbox" /><span class="slider"></span></label>
          </div>
          <details class="ap-details">
            <summary>Fine-tune</summary>
            <div class="ap-fine">
              <div class="field"><span>Attack</span><div class="range-row"><input data-fx="gateAttackMs" class="range" type="range" min="1" max="50" step="1" /><span class="range-value ap-range-wide" data-label="gateAttackMs"></span></div></div>
              <div class="field"><span>Hold</span><div class="range-row"><input data-fx="gateHoldMs" class="range" type="range" min="0" max="600" step="10" /><span class="range-value ap-range-wide" data-label="gateHoldMs"></span></div></div>
              <div class="field"><span>Release</span><div class="range-row"><input data-fx="gateReleaseMs" class="range" type="range" min="10" max="600" step="10" /><span class="range-value ap-range-wide" data-label="gateReleaseMs"></span></div></div>
              <div class="field"><span>Range</span><div class="range-row"><input data-fx="gateRangeDb" class="range" type="range" min="-80" max="-6" step="1" /><span class="range-value ap-range-wide" data-label="gateRangeDb"></span></div></div>
            </div>
          </details>
        </div>
      </div>

      <div class="ap-sub-row">
        <h4 class="ap-sub">Voice effects</h4>
        <span class="hint">One at a time. Bind a key to switch voices from your macro keyboard; press it again to go back to normal.</span>
      </div>
      <div id="apPresets" class="ap-presets"></div>
      <div class="ap-fx-foot">
        <div class="field ap-mix">
          <span>Effect mix</span>
          <div class="range-row"><input data-fx="mix" class="range" type="range" min="0" max="100" step="1" /><span class="range-value ap-range-wide" data-label="mix"></span></div>
        </div>
        <button id="apBindPreset" class="btn btn-ghost small" type="button"><i data-icon="keyboard"></i><span>Bind key to this voice</span></button>
      </div>
    </div>`;

  MK.addIcons({
    'circle-dot': '<circle cx="12" cy="12" r="10"/><circle cx="12" cy="12" r="1"/>',
    'folder-open': '<path d="m6 14 1.5-2.9A2 2 0 0 1 9.24 10H20a2 2 0 0 1 1.94 2.5l-1.54 6a2 2 0 0 1-1.95 1.5H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H18a2 2 0 0 1 2 2v2"/>',
    'arrow-down-wide-narrow': '<path d="m3 16 4 4 4-4"/><path d="M7 20V4"/><path d="M11 4h10"/><path d="M11 8h7"/><path d="M11 12h4"/>',
    'mic-vocal': '<path d="m11 7.601-5.994 8.19a1 1 0 0 0 .1 1.298l.817.818a1 1 0 0 0 1.314.087L15.09 12"/><path d="M16.5 21.174C15.5 20.5 14.372 20 13 20c-2.058 0-3.928 2.356-6 2-2.072-.356-2.775-3.369-1.5-4.5"/><circle cx="16" cy="7" r="5"/>',
    'file-audio': '<path d="M17.5 22h.5a2 2 0 0 0 2-2V7l-5-5H6a2 2 0 0 0-2 2v3"/><path d="M14 2v4a2 2 0 0 0 2 2h4"/><path d="M2 19a2 2 0 1 1 4 0v1a2 2 0 1 1-4 0v-4a6 6 0 0 1 12 0v4a2 2 0 1 1-4 0v-1a2 2 0 1 1 4 0"/>',
    'monitor-speaker': '<path d="M5.5 20H8"/><path d="M17 9h.01"/><rect width="10" height="16" x="12" y="4" rx="2"/><path d="M8 6H4a2 2 0 0 0-2 2v6a2 2 0 0 0 2 2h4"/><circle cx="17" cy="15" r="1"/>'
  });

  const recSection = document.createElement('section');
  recSection.className = 'section card ap-section';
  recSection.id = 'apRecSection';
  recSection.innerHTML = `
    <div class="card-head">
      <div class="card-title">
        <span class="card-icon ap-rec-icon"><i data-icon="circle-dot"></i></span>
        <div>
          <h3>App recorder</h3>
          <p>Record just one app, like Discord or a game, or everything you hear. Your mic can be mixed in or saved as its own track.</p>
        </div>
      </div>
      <button id="apRecBind" class="btn btn-ghost small" type="button" title="Start and stop recording from your macro keyboard"><i data-icon="keyboard"></i>Bind key</button>
    </div>
    <div class="card-body">
      <div id="apRecNotice" class="notice warn hidden"><i data-icon="info"></i><span></span></div>
      <div class="ap-rec-grid">
        <div class="ap-rec-setup">
          <div class="ap-rec-source segmented" id="apRecSource" role="radiogroup" aria-label="What to record">
            <button class="layout-btn" data-source="app" type="button">${MK.icon('app-window')}One app</button>
            <button class="layout-btn" data-source="system" type="button">${MK.icon('monitor-speaker')}Whole PC sound</button>
          </div>
          <div id="apRecApps" class="ap-rec-apps"></div>
          <div class="ap-rec-options">
            <div class="ap-switch-row">
              <div><strong>Also record my mic</strong><span>Mixed into the recording, or as a separate file.</span></div>
              <label class="switch"><input id="apRecMic" type="checkbox" /><span class="slider"></span></label>
            </div>
            <div id="apRecMicOpts" class="ap-rec-micopts">
              <select id="apRecMicId" class="select" aria-label="Microphone"></select>
              <div class="segmented" id="apRecMicMode">
                <button class="layout-btn" data-mode="mix" type="button">Mixed</button>
                <button class="layout-btn" data-mode="separate" type="button">Separate track</button>
              </div>
            </div>
            <div class="ap-switch-row">
              <div><strong>Save an MP3 copy</strong><span id="apRecMp3Hint">Next to the WAV, smaller and easy to share.</span></div>
              <label class="switch"><input id="apRecMp3" type="checkbox" /><span class="slider"></span></label>
            </div>
          </div>
        </div>
        <div id="apRecPanel" class="ap-rec-panel" data-state="idle">
          <button id="apRecBtn" class="ap-rec-btn" type="button" title="Start recording"><span class="ap-rec-dot"></span></button>
          <div class="ap-rec-time" id="apRecTime">0:00</div>
          <div class="ap-rec-what" id="apRecWhat">Choose an app</div>
          <div class="ap-rec-meters">
            <div class="ap-rec-meter"><span id="apRecAppLabel">App</span><div class="ap-meter"><span id="apRecAppLvl"></span></div></div>
            <div class="ap-rec-meter" id="apRecMicRow"><span>Mic</span><div class="ap-meter"><span id="apRecMicLvl"></span></div></div>
          </div>
        </div>
      </div>
      <div class="ap-rec-folder">
        <span class="ap-rec-folder-icon">${MK.icon('folder')}</span>
        <div class="ap-rec-folder-main"><strong>Save to</strong><span id="apRecFolder" class="mono"></span></div>
        <button id="apRecFolderPick" class="btn btn-ghost small" type="button">Change</button>
        <button id="apRecFolderReset" class="btn btn-ghost small hidden" type="button" title="Back to Music\\MultiKey Recordings">Default</button>
        <button id="apRecFolderOpen" class="btn btn-ghost small" type="button"><i data-icon="folder-open"></i>Open</button>
      </div>
      <div class="ap-rec-list-head">
        <h4>Recordings</h4>
        <span id="apRecCount" class="hint"></span>
      </div>
      <div id="apRecList" class="list ap-rec-list"></div>
    </div>`;

  const micTestSection = document.createElement('section');
  micTestSection.className = 'section card ap-section';
  micTestSection.id = 'apMicTestSection';
  micTestSection.innerHTML = `
    <div class="card-head">
      <div class="card-title">
        <span class="card-icon"><i data-icon="mic-vocal"></i></span>
        <div>
          <h3>Mic test</h3>
          <p>Record up to 10 seconds, hear how you sound to others and check your level. Nothing is saved.</p>
        </div>
      </div>
    </div>
    <div class="card-body">
      <div class="ap-mt-grid">
        <div class="ap-mt-setup">
          <label class="field"><span>Microphone</span><select id="apMtMic" class="select"></select></label>
          <label class="field"><span>Play back on</span><select id="apMtOut" class="select"></select></label>
          <div class="field">
            <span>Playback volume</span>
            <div class="range-row"><input id="apMtVol" class="range" type="range" min="0" max="150" step="1" value="100" /><span id="apMtVolLabel" class="range-value">100%</span></div>
          </div>
          <div class="ap-switch-row">
            <div><strong>With my mic effects</strong><span>Hear the noise suppression and voice effect set in Mic effects.</span></div>
            <label class="switch"><input id="apMtFx" type="checkbox" /><span class="slider"></span></label>
          </div>
        </div>
        <div id="apMtStage" class="ap-mt-stage" data-state="idle">
          <div class="ap-mt-top">
            <button id="apMtRec" class="ap-mt-btn" type="button"><span class="ap-rec-dot"></span><span class="ap-mt-btn-label">Start test</span></button>
            <div class="ap-mt-clock"><strong id="apMtTime">0.0 s</strong><span>of 10 s</span></div>
            <div class="ap-mt-actions">
              <button id="apMtPlay" class="btn btn-primary small" type="button" disabled>${MK.icon('play')}Play back</button>
              <button id="apMtClear" class="icon-btn" type="button" title="Discard this test" disabled>${MK.icon('trash')}</button>
            </div>
          </div>
          <div class="ap-mt-progress"><span id="apMtProgress"></span></div>
          <div class="ap-mt-level">
            <div class="ap-mt-scale"><span>-60</span><span>-40</span><span>-20</span><span>-6</span><span>0 dB</span></div>
            <div class="ap-mt-bar"><span id="apMtLevel"></span><i id="apMtPeak"></i><b class="ap-mt-zone good"></b><b class="ap-mt-zone hot"></b></div>
          </div>
          <p id="apMtIdle" class="ap-mt-idle">${MK.icon('info')}<span>Press Start test and talk like you would in a call. Stop when you are done, then play it back.</span></p>
          <div id="apMtResult" class="ap-mt-result hidden">
            <div class="ap-mt-stats">
              <div class="ap-mt-stat"><span>Peak</span><strong id="apMtPeakVal">-</strong></div>
              <div class="ap-mt-stat"><span>Average</span><strong id="apMtAvgVal">-</strong></div>
              <span id="apMtVerdict" class="badge">-</span>
            </div>
            <p id="apMtHint" class="ap-mt-hint"></p>
          </div>
          <div id="apMtError" class="status-line err"></div>
        </div>
      </div>
    </div>`;

  const duckPanel = document.createElement('div');
  duckPanel.className = 'ap-duck';
  duckPanel.id = 'apDuck';
  duckPanel.innerHTML = `
    <div class="ap-duck-head">
      <span class="ap-duck-icon">${MK.icon('arrow-down-wide-narrow')}</span>
      <div class="ap-duck-text">
        <strong>Duck other apps while a sound plays</strong>
        <span id="apDuckSummary">Music and games get quieter, then fade back.</span>
      </div>
      <button id="apDuckBind" class="btn btn-ghost small" type="button" title="Turn ducking on or off from your macro keyboard">${MK.icon('keyboard')}Key</button>
      <button id="apDuckPreview" class="btn btn-ghost small" type="button" title="Lower the apps once so you can hear the settings">${MK.icon('play')}Try it</button>
      <label class="switch" title="Ducking on or off"><input id="apDuckOn" type="checkbox" /><span class="slider"></span></label>
    </div>
    <div id="apDuckBody" class="ap-duck-body">
      <div class="ap-duck-grid">
        <div class="field"><span>Lower other apps to</span><div class="range-row"><input id="apDuckAmount" class="range" type="range" min="0" max="90" step="5" /><span id="apDuckAmountLabel" class="range-value ap-range-wide"></span></div></div>
        <div class="field"><span>Fade</span><div class="range-row"><input id="apDuckFade" class="range" type="range" min="50" max="1500" step="50" /><span id="apDuckFadeLabel" class="range-value ap-range-wide"></span></div></div>
        <div class="field"><span>Come back after</span><div class="range-row"><input id="apDuckHold" class="range" type="range" min="0" max="2000" step="100" /><span id="apDuckHoldLabel" class="range-value ap-range-wide"></span></div></div>
      </div>
      <div class="ap-duck-apps">
        <div class="segmented" id="apDuckMode">
          <button class="layout-btn" data-mode="all" type="button">All apps</button>
          <button class="layout-btn" data-mode="selected" type="button">Only these</button>
        </div>
        <div id="apDuckChips" class="ap-duck-chips"></div>
      </div>
      <div class="ap-duck-mic">
        <div class="ap-switch-row">
          <div><strong>Also lower my mic in the cable mix</strong><span>So the sound is heard clearly over your voice. Sounds are not affected.</span></div>
          <label class="switch"><input id="apDuckMic" type="checkbox" /><span class="slider"></span></label>
        </div>
        <div class="range-row ap-duck-micvol"><input id="apDuckMicAmount" class="range" type="range" min="0" max="90" step="5" /><span id="apDuckMicLabel" class="range-value ap-range-wide"></span></div>
      </div>
    </div>`;

  MK.addSection('audio', mixerSection);
  MK.addSection('audio', recSection);
  MK.addSection('audio', pttSection);
  MK.addSection('audio', fxSection);
  MK.addSection('audio', micTestSection);
  // Ducking belongs to the soundboard: shown inside its card when the page has the slot.
  const duckSlot = document.getElementById('boardDuckSlot');
  if (duckSlot) {
    duckSlot.appendChild(duckPanel);
    MK.hydrate(duckPanel);
  } else {
    const wrap = document.createElement('section');
    wrap.className = 'section card ap-section';
    wrap.appendChild(duckPanel);
    MK.addSection('audio', wrap);
  }

  const $ = (sel) => document.querySelector(sel);

  /* ============================================================
     Mixer
     ============================================================ */

  function outputs() { return (mixer && mixer.devices) || []; }

  function signature(m) {
    return JSON.stringify([
      m.available, m.error, m.routing && m.routing.supported,
      (m.devices || []).map((d) => [d.id, d.name, d.isDefault,
        d.apps.map((a) => [a.key, a.name, a.icon, a.exe, a.route, a.ruled, a.canRoute, a.streams > 1, a.system])])
    ]);
  }

  function routeOptions(app) {
    const devs = outputs();
    const opts = [`<option value="">Default output</option>`];
    devs.forEach((d) => opts.push(`<option value="${esc(d.id)}">${esc(d.name)}</option>`));
    if (app.route && !devs.some((d) => d.id === app.route)) opts.push(`<option value="${esc(app.route)}">Disconnected device</option>`);
    return opts.join('');
  }

  function appIcon(app) {
    if (app.icon) return MK.img(app.icon, app.system ? 'bell' : 'app-window');
    return MK.icon(app.system ? 'bell' : app.self ? 'audio-lines' : 'app-window');
  }

  function renderMixer() {
    const box = $('#apMixer');
    if (!mixer) return;

    const notice = $('#apRoutingNotice');
    const routingOk = mixer.routing && mixer.routing.supported;
    notice.classList.toggle('hidden', routingOk || !mixer.available);
    notice.querySelector('span').textContent = (mixer.routing && mixer.routing.error) || 'Per-app output routing is not available on this version of Windows. Volume and mute still work.';

    const sig = signature(mixer);
    if (sig === mixerSig) { updateMixerValues(); return; }
    mixerSig = sig;
    peakEls.clear();

    if (!mixer.available) {
      box.innerHTML = `<div class="empty-state small"><div class="empty-art"><i data-icon="volume-x"></i></div><p>${esc(mixer.error || 'Windows audio could not be opened.')}</p></div>`;
      MK.hydrate(box);
      return;
    }
    const devices = mixer.devices || [];
    if (devices.length === 0) {
      box.innerHTML = `<div class="empty-state small"><div class="empty-art"><i data-icon="speaker"></i></div>
        <p>No output devices are connected. Plug in headphones or speakers and the apps playing on them show up here.</p></div>`;
      MK.hydrate(box);
      return;
    }
    const playing = devices.some((d) => d.apps.length > 0);
    box.innerHTML = devices.map((d) => `
      <div class="ap-device ${d.isDefault ? 'is-default' : ''}">
        <div class="ap-device-head">
          <span class="ap-device-icon">${MK.icon(deviceGlyph(d.name))}</span>
          <strong title="${esc(d.name)}">${esc(d.name)}</strong>
          ${d.isDefault ? `<span class="badge accent">${MK.icon('check')}Default</span>` : ''}
          <span class="ap-count">${d.apps.length === 0 ? 'Nothing playing' : d.apps.length === 1 ? '1 app' : d.apps.length + ' apps'}</span>
        </div>
        ${d.apps.length ? `<div class="ap-apps">${d.apps.map((a) => appRow(a)).join('')}</div>` : ''}
      </div>`).join('') + (playing ? '' : `<p class="hint ap-idle">Apps show up under their device as soon as they make a sound.</p>`);

    box.querySelectorAll('.ap-app').forEach((row) => wireApp(row));
    updateMixerValues();
  }

  function appRow(a) {
    const sub = [a.exe || (a.system ? 'Windows' : ''), a.streams > 1 ? a.streams + ' streams' : ''].filter(Boolean).join(' · ');
    const routing = mixer.routing && mixer.routing.supported;
    return `
      <div class="ap-app" data-key="${esc(a.key)}">
        <span class="ap-app-icon">${appIcon(a)}</span>
        <div class="ap-app-main">
          <div class="ap-app-name"><strong title="${esc(a.path || a.name)}">${esc(a.name)}</strong>${a.ruled ? `<span class="badge accent ap-rule-badge" title="Saved output rule">${MK.icon('route')}Rule</span>` : ''}</div>
          <span class="ap-app-sub">${esc(sub)}</span>
          <div class="ap-peak"><span></span></div>
        </div>
        <div class="range-row ap-vol"><input class="range" type="range" min="0" max="100" step="1" /><span class="range-value"></span></div>
        <button class="icon-btn ap-mute" type="button"></button>
        ${a.canRoute && routing
          ? `<label class="ap-route" title="Where ${esc(a.name)} plays"><span class="ap-route-icon">${MK.icon('route')}</span><select class="select ap-route-select">${routeOptions(a)}</select></label>`
          : `<span class="ap-route ap-route-none">${a.system ? 'Follows Windows' : a.self ? 'This app' : ''}</span>`}
      </div>`;
  }

  function findApp(key) {
    for (const d of outputs()) {
      const a = d.apps.find((x) => x.key === key);
      if (a) return a;
    }
    return null;
  }

  function wireApp(row) {
    const key = row.dataset.key;
    peakEls.set(key, row.querySelector('.ap-peak > span'));
    const range = row.querySelector('.ap-vol input');
    range.addEventListener('input', () => {
      row.querySelector('.ap-vol .range-value').textContent = range.value + '%';
      MK.setRangeFill(range);
      const app = findApp(key);
      if (app) app.volume = Number(range.value);
      throttle('vol:' + key, () => MK.send('audioplus.setVolume', { key, volume: Number(range.value) }));
    });
    range.addEventListener('change', () => range.blur());
    row.querySelector('.ap-mute').addEventListener('click', () => {
      const app = findApp(key);
      if (!app) return;
      app.muted = !app.muted;
      updateMixerValues();
      MK.send('audioplus.setMute', { key, mute: app.muted });
    });
    const select = row.querySelector('.ap-route-select');
    if (select) {
      select.addEventListener('change', () => {
        const app = findApp(key);
        if (!app) return;
        const dev = outputs().find((d) => d.id === select.value);
        app.route = select.value;
        MK.send('audioplus.setRoute', { exe: app.exe, deviceId: select.value, deviceName: dev ? dev.name : '', appName: app.name });
        MK.toast(select.value ? `${app.name} now plays on ${dev ? dev.name : 'that device'}.` : `${app.name} follows the Windows default output again.`, 'success');
        select.blur();
      });
    }
  }

  function updateMixerValues() {
    document.querySelectorAll('#apMixer .ap-app').forEach((row) => {
      const app = findApp(row.dataset.key);
      if (!app) return;
      row.classList.toggle('is-idle', !app.active);
      row.classList.toggle('is-muted', app.muted);
      const range = row.querySelector('.ap-vol input');
      if (document.activeElement !== range) range.value = app.volume;
      row.querySelector('.ap-vol .range-value').textContent = Math.round(Number(range.value)) + '%';
      MK.setRangeFill(range);
      const mute = row.querySelector('.ap-mute');
      mute.classList.toggle('is-muted', app.muted);
      mute.title = app.muted ? 'Unmute ' + app.name : 'Mute ' + app.name;
      mute.innerHTML = MK.icon(app.muted ? 'volume-x' : 'volume-2');
      const select = row.querySelector('.ap-route-select');
      if (select && document.activeElement !== select) select.value = app.route || '';
    });
  }

  function onPeaks(p) {
    if (!p || !p.k) return;
    for (let i = 0; i < p.k.length; i++) {
      const el = peakEls.get(p.k[i]);
      if (!el) continue;
      const v = p.v[i] || 0;
      const db = v > 0 ? 20 * Math.log10(v) : -90;
      const pct = Math.max(0, Math.min(100, (db + 60) / 60 * 100));
      el.style.width = pct.toFixed(1) + '%';
      el.classList.toggle('hot', db > -3);
    }
  }

  function renderRules() {
    const list = $('#apRules');
    const rules = (host && host.routes) || [];
    $('#apResetRoutes').disabled = !(mixer && mixer.routing && mixer.routing.supported) && rules.length === 0;
    if (!rules.length) {
      list.innerHTML = '<div class="list-empty">No rules yet. Pick an output next to an app above and it is remembered here.</div>';
      return;
    }
    const devs = outputs();
    list.innerHTML = rules.map((r) => {
      const dev = devs.find((d) => d.id === r.deviceId);
      const name = dev ? dev.name : (r.deviceName || 'Disconnected device');
      return `
        <div class="list-row" data-exe="${esc(r.exe)}">
          <span class="list-icon">${MK.icon('route')}</span>
          <div class="list-main"><strong>${esc(r.appName || r.exe)}</strong><span>${esc(r.exe)} → ${esc(name)}</span></div>
          ${dev ? '' : '<span class="badge warn">Not connected</span>'}
          <button class="icon-btn danger ap-rule-remove" type="button" title="Remove this rule">${MK.icon('x')}</button>
        </div>`;
    }).join('');
    list.querySelectorAll('.ap-rule-remove').forEach((button) => button.addEventListener('click', () => {
      const exe = button.closest('.list-row').dataset.exe;
      MK.send('audioplus.setRoute', { exe, deviceId: '' });
    }));
  }

  $('#apMixerRefresh').addEventListener('click', () => {
    mixerSig = '';
    MK.send('audioplus.refresh');
  });
  $('#apResetRoutes').addEventListener('click', () => {
    if (confirm('Send every app back to the Windows default output?\n\nThis removes all output rules here and the per-app choices in Windows Settings (App volume and device preferences).')) {
      MK.send('audioplus.resetRoutes');
    }
  });

  /* ============================================================
     Push-to-talk
     ============================================================ */

  function pttSettings() {
    return (host && host.ptt) || { pttMode: false, target: 'default', releaseDelayMs: 150, clickSound: false };
  }

  function renderPtt() {
    const s = pttSettings();
    const inputs = (host && host.inputs) || [];
    $('#apPttMode').checked = Boolean(s.pttMode);

    const select = $('#apPttTarget');
    if (document.activeElement !== select) {
      const opts = ['<option value="default">Default communications mic</option>']
        .concat(inputs.map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`));
      if (s.target !== 'default' && !inputs.some((d) => d.id === s.target)) opts.push(`<option value="${esc(s.target)}">Disconnected mic</option>`);
      select.innerHTML = opts.join('');
      select.value = s.target || 'default';
    }

    const delay = $('#apPttDelay');
    if (document.activeElement !== delay) delay.value = s.releaseDelayMs;
    $('#apPttDelayLabel').textContent = delay.value + ' ms';
    MK.setRangeFill(delay);
    $('#apPttClick').checked = Boolean(s.clickSound);

    renderPttKeys();
    renderPttStatus();
  }

  function renderPttKeys() {
    const pttKeys = MK.bindingsFor('audioplus.ptt').map((b) => MK.describeBinding(b));
    const toggleKeys = MK.bindingsFor('audioplus.mictoggle').map((b) => MK.describeBinding(b));
    $('#apPttKeys').innerHTML = keyChips(pttKeys, 'None yet');
    $('#apToggleKeys').innerHTML = keyChips(toggleKeys, 'None yet');
  }

  function renderPttStatus() {
    const s = pttSettings();
    const box = $('#apPttStatus');
    const state = ptt || { live: true, known: false, held: false };
    const inputs = (host && host.inputs) || [];
    const keys = MK.bindingsFor('audioplus.ptt').map((b) => MK.describeBinding(b));
    const holdText = keys.length ? `Hold ${keys[0].split(' · ')[0]} to talk` : 'Bind a key below to talk';

    let mode;
    let title;
    let sub;
    if (inputs.length === 0 && host) {
      mode = 'none'; title = 'No microphone'; sub = 'Connect a mic to use push-to-talk.';
    } else if (state.live && (state.held || s.pttMode)) {
      mode = 'live'; title = 'Talking'; sub = state.held ? 'Mic is live while the key is held' : 'Mic is live';
    } else if (!state.live) {
      mode = 'muted'; title = 'Muted'; sub = s.pttMode ? holdText : 'Mic is muted';
    } else if (state.known) {
      mode = 'open'; title = 'Mic on'; sub = s.pttMode ? holdText : 'Push-to-talk mode is off';
    } else {
      mode = 'off'; title = 'Push-to-talk off'; sub = 'Turn it on to keep the mic muted until you hold the key.';
    }
    box.dataset.mode = mode;
    box.querySelector('.ap-ptt-orb').innerHTML = MK.icon(mode === 'live' || mode === 'open' ? 'mic' : 'mic-off');
    box.querySelector('strong').textContent = title;
    box.querySelector('.ap-ptt-text span').textContent = sub;

    const note = $('#apPttNote');
    const err = ptt && ptt.error;
    const running = host && host.soundboard && host.soundboard.running;
    note.className = 'status-line ap-note' + (err ? ' err' : '');
    if (err) note.innerHTML = MK.icon('circle-alert') + `<span>${esc(err)}</span>`;
    else if (running) note.innerHTML = MK.icon('info') + '<span>The soundboard is on: push-to-talk also silences your mic in the cable mix (sounds keep playing).</span>';
    else if (ptt && ptt.deviceName) note.innerHTML = MK.icon('mic') + `<span>Controls ${esc(ptt.deviceName)}.</span>`;
    else note.innerHTML = '';
  }

  function sendPtt(patch) {
    const next = Object.assign({}, pttSettings(), patch);
    if (host) host.ptt = next;
    MK.send('audioplus.setPtt', next);
    renderPttStatus();
  }

  $('#apPttMode').addEventListener('change', (e) => sendPtt({ pttMode: e.target.checked }));
  $('#apPttTarget').addEventListener('change', (e) => { sendPtt({ target: e.target.value }); e.target.blur(); });
  $('#apPttClick').addEventListener('change', (e) => sendPtt({ clickSound: e.target.checked }));
  $('#apPttDelay').addEventListener('input', (e) => {
    $('#apPttDelayLabel').textContent = e.target.value + ' ms';
    MK.setRangeFill(e.target);
  });
  $('#apPttDelay').addEventListener('change', (e) => { sendPtt({ releaseDelayMs: Number(e.target.value) }); e.target.blur(); });
  $('#apToggleNow').addEventListener('click', () => MK.send('audioplus.micToggle'));

  function targetLabel(target) {
    if (target === 'default') return '';
    const d = ((host && host.inputs) || []).find((x) => x.id === target);
    return d ? ` (${d.name})` : '';
  }
  $('#apBindPtt').addEventListener('click', () => {
    const t = pttSettings().target || 'default';
    MK.bindKey({ type: 'audioplus.ptt', target: t, label: 'Push-to-talk' + targetLabel(t), name: 'Push-to-talk' });
  });
  $('#apBindToggle').addEventListener('click', () => {
    const t = pttSettings().target || 'default';
    MK.bindKey({ type: 'audioplus.mictoggle', target: t, label: 'Mute / unmute mic' + targetLabel(t), name: 'Mic toggle' });
  });

  /* ============================================================
     Mic effects
     ============================================================ */

  const FX_FORMAT = {
    highPassHz: (v) => v + ' Hz', denoiseStrength: (v) => v + '%', gateThresholdDb: (v) => v + ' dB',
    gateAttackMs: (v) => v + ' ms', gateHoldMs: (v) => v + ' ms', gateReleaseMs: (v) => v + ' ms',
    gateRangeDb: (v) => v + ' dB', mix: (v) => v + '%'
  };

  function renderFx() {
    if (!fx) return;
    fxSection.querySelectorAll('[data-fx]').forEach((input) => {
      const name = input.dataset.fx;
      if (input.type === 'checkbox') input.checked = Boolean(fx[name]);
      else if (document.activeElement !== input) input.value = fx[name];
      if (input.type === 'range') {
        MK.setRangeFill(input);
        const label = fxSection.querySelector(`[data-label="${name}"]`);
        if (label) label.textContent = FX_FORMAT[name] ? FX_FORMAT[name](input.value) : input.value;
      }
    });
    fxSection.querySelectorAll('.ap-tile').forEach((tile) => tile.classList.toggle('on', Boolean(fx[tile.dataset.stage])));
    renderPresets();
    renderFxStatus();
  }

  function renderPresets() {
    const box = $('#apPresets');
    const all = [{ id: 'off', name: 'Off' }].concat(presets());
    box.innerHTML = all.map((p) => {
      const keys = keysFor('audioplus.voicefx', p.id);
      const active = fx && fx.preset === p.id;
      return `
        <button class="ap-preset ${active ? 'on' : ''}" data-preset="${esc(p.id)}" type="button" title="${esc((PRESET_HINTS[p.id] || p.name) + (keys.length ? ' · Key: ' + keys.join(', ') : ''))}">
          <span class="ap-preset-icon">${MK.icon(PRESET_ICONS[p.id] || 'sparkles')}</span>
          <span class="ap-preset-name">${esc(p.name)}</span>
          <span class="ap-preset-key">${keys.length ? `<span class="keycap ap-keycap">${esc(keys[0].split(' · ')[0])}</span>` : ''}</span>
        </button>`;
    }).join('');
    box.querySelectorAll('.ap-preset').forEach((button) => button.addEventListener('click', () => {
      fx.preset = button.dataset.preset;
      MK.send('audioplus.setPreset', { preset: fx.preset });
      renderPresets();
      renderFxStatus();
    }));
    const bind = $('#apBindPreset');
    const current = fx ? fx.preset : 'off';
    bind.querySelector('span').textContent = current === 'off' ? 'Bind key: voice off' : `Bind key to ${presetName(current)}`;
  }

  function renderFxStatus() {
    const notice = $('#apFxNotice');
    const sb = (host && host.soundboard) || {};
    const hear = (host && host.hearMyself) || {};
    let text = '';
    let warn = false;
    if (host && !host.audioAvailable) { text = 'Windows audio is not available.'; warn = true; }
    else if (!sb.running) {
      text = 'Effects are applied to the soundboard mic. Turn on the <b>Soundboard</b> above and choose your microphone, then pick <b>CABLE Output</b> as your mic in Discord or your game. You can still try effects now with <b>Hear myself</b>.';
    } else if (!sb.hasMic) {
      text = 'The soundboard has no microphone selected, so there is nothing to process. Choose <b>Your microphone</b> in the Soundboard card.'; warn = true;
    }
    if (hear.error) { text = esc(hear.error); warn = true; }
    notice.classList.toggle('hidden', !text);
    notice.classList.toggle('warn', warn);
    notice.querySelector('span').innerHTML = text;

    const hearBtn = $('#apHear');
    hearBtn.classList.toggle('on', Boolean(hear.on));
    hearBtn.title = hear.on
      ? (hear.running ? `Listening to ${hear.source === 'soundboard' ? 'the soundboard mic' : 'your mic'} in your headphones. Click to stop.` : 'Hear myself is on but could not start.')
      : 'Play your processed mic in your headphones (watch out for feedback with speakers)';
  }

  function onMeter(m) {
    meter = m;
    const fill = $('#apLevelFill');
    const value = $('#apLevelValue');
    const led = $('#apGateLed');
    const threshold = $('#apLevelThreshold');
    const scale = (db) => Math.max(0, Math.min(100, (db + 80) / 80 * 100));
    const gateOn = fx && fx.gate;
    threshold.style.left = scale(m && gateOn ? m.threshold : (fx ? fx.gateThresholdDb : -45)) + '%';
    threshold.classList.toggle('hidden', !gateOn);
    if (!m || !m.active) {
      fill.style.width = '0%';
      value.textContent = '–';
      led.className = 'badge ap-gate';
      led.textContent = 'Idle';
      led.title = 'No mic is being processed right now (soundboard or Hear myself off).';
      return;
    }
    fill.style.width = scale(m.level) + '%';
    value.textContent = (m.level <= -119 ? '-∞' : Math.round(m.level)) + ' dB';
    if (gateOn) {
      const open = m.gate > 0.5;
      led.className = 'badge ap-gate ' + (open ? 'ok' : 'bad');
      led.textContent = open ? 'Gate open' : 'Gate closed';
    } else {
      led.className = 'badge ap-gate ok';
      led.textContent = 'Live';
    }
    led.title = '';
  }

  /** preview: the change is heard at once but only saved when the slider is released. */
  function sendFx(preview) {
    throttle('fx', () => MK.send('audioplus.setFx', Object.assign({}, fx, { preview: Boolean(preview) })), 100);
  }

  fxSection.querySelectorAll('[data-fx]').forEach((input) => {
    const name = input.dataset.fx;
    if (input.type === 'checkbox') {
      input.addEventListener('change', () => {
        fx[name] = input.checked;
        renderFx();
        sendFx();
      });
    } else {
      input.addEventListener('input', () => {
        fx[name] = Number(input.value);
        const label = fxSection.querySelector(`[data-label="${name}"]`);
        if (label) label.textContent = FX_FORMAT[name] ? FX_FORMAT[name](input.value) : input.value;
        MK.setRangeFill(input);
        if (name === 'gateThresholdDb') onMeter(meter);
        sendFx(true);
      });
      input.addEventListener('change', () => {
        fx[name] = Number(input.value);
        setTimeout(() => sendFx(false), 110); // after any pending preview
        input.blur();
      });
    }
  });

  $('#apHear').addEventListener('click', () => {
    const on = !(host && host.hearMyself && host.hearMyself.on);
    if (host) host.hearMyself = Object.assign({}, host.hearMyself, { on });
    renderFxStatus();
    MK.send('audioplus.hearMyself', { on });
  });

  $('#apBindPreset').addEventListener('click', () => {
    const id = fx ? fx.preset : 'off';
    MK.bindKey({ type: 'audioplus.voicefx', target: id, label: id === 'off' ? 'Voice effect off' : 'Voice: ' + presetName(id), name: id === 'off' ? 'Normal voice' : presetName(id) });
  });

  /* ============================================================
     App recorder
     ============================================================ */

  let rec = null;          // audioplus.recorder (latest full state)
  let recSettings = null;  // local copy of the recorder settings

  function dbToPct(db, floor = -60) {
    if (db === null || db === undefined) return 0;
    return Math.max(0, Math.min(100, ((db - floor) / -floor) * 100));
  }

  function fmtClock(seconds) {
    const s = Math.max(0, Math.floor(Number(seconds) || 0));
    const h = Math.floor(s / 3600);
    const m = Math.floor((s % 3600) / 60);
    const sec = s % 60;
    return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${String(sec).padStart(2, '0')}` : `${m}:${String(sec).padStart(2, '0')}`;
  }

  /** Apps currently playing sound (from the mixer), one per exe; the saved app is kept even when it is quiet. */
  function recordableApps() {
    const map = new Map();
    outputs().forEach((d) => d.apps.forEach((a) => {
      if (a.system || a.self || !a.exe) return;
      const prev = map.get(a.exe);
      if (!prev) map.set(a.exe, { exe: a.exe, name: a.name, icon: a.icon, active: a.active, running: true });
      else prev.active = prev.active || a.active;
    }));
    const s = recSettings;
    if (s && s.appExe && !map.has(s.appExe)) map.set(s.appExe, { exe: s.appExe, name: s.appName || s.appExe, icon: null, active: false, running: false });
    return Array.from(map.values()).sort((a, b) => (b.active - a.active) || a.name.localeCompare(b.name));
  }

  function renderRecApps() {
    const box = $('#apRecApps');
    if (!recSettings) return;
    const apps = recordableApps();
    box.classList.toggle('hidden', recSettings.source !== 'app');
    if (!apps.length) {
      box.innerHTML = `<div class="ap-rec-noapps">${MK.icon('volume-x')}<span>No apps are playing sound right now. Start Discord, a game or music and it appears here.</span></div>`;
      return;
    }
    box.innerHTML = apps.map((a) => `
      <button class="ap-rec-app ${recSettings.appExe === a.exe ? 'selected' : ''}" data-exe="${esc(a.exe)}" data-name="${esc(a.name)}" type="button" title="${esc(a.exe)}">
        <span class="ap-rec-app-icon">${a.icon ? MK.img(a.icon, 'app-window') : MK.icon('app-window')}</span>
        <span class="ap-rec-app-name">${esc(a.name)}</span>
        <span class="ap-rec-app-state ${a.active ? 'on' : ''}">${a.active ? 'Playing' : a.running ? 'Quiet' : 'Not running'}</span>
      </button>`).join('');
    box.querySelectorAll('.ap-rec-app').forEach((button) => button.addEventListener('click', () => {
      if (rec && rec.recording) return;
      sendRec({ appExe: button.dataset.exe, appName: button.dataset.name });
    }));
  }

  function renderRecorder() {
    if (!rec || !recSettings) return;
    const s = recSettings;
    const recording = rec.recording;
    const busy = Boolean(recording) || rec.starting;

    const notice = $('#apRecNotice');
    const notes = [];
    if (!rec.supported) notes.push('Recording a single app needs Windows 10 version 2004 or newer. Whole PC sound still works.');
    notice.classList.toggle('hidden', notes.length === 0);
    notice.querySelector('span').textContent = notes.join(' ');

    recSection.querySelectorAll('#apRecSource .layout-btn').forEach((b) => {
      b.classList.toggle('active', b.dataset.source === s.source);
      b.disabled = busy;
    });
    renderRecApps();
    recSection.querySelectorAll('#apRecApps .ap-rec-app').forEach((b) => { b.disabled = busy; });

    $('#apRecMic').checked = Boolean(s.includeMic);
    $('#apRecMic').disabled = busy;
    $('#apRecMicOpts').classList.toggle('hidden', !s.includeMic);
    const micSel = $('#apRecMicId');
    if (document.activeElement !== micSel) {
      const inputs = (host && host.inputs) || [];
      const opts = ['<option value="">Default microphone</option>'].concat(inputs.map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`));
      if (s.micId && !inputs.some((d) => d.id === s.micId)) opts.push(`<option value="${esc(s.micId)}">Disconnected mic</option>`);
      micSel.innerHTML = opts.join('');
      micSel.value = s.micId || '';
    }
    micSel.disabled = busy;
    recSection.querySelectorAll('#apRecMicMode .layout-btn').forEach((b) => {
      b.classList.toggle('active', (b.dataset.mode === 'separate') === Boolean(s.micSeparate));
      b.disabled = busy;
    });
    $('#apRecMp3').checked = Boolean(s.mp3) && rec.mp3Available;
    $('#apRecMp3').disabled = !rec.mp3Available;
    $('#apRecMp3Hint').textContent = rec.mp3Available ? 'Next to the WAV, smaller and easy to share.' : 'Windows has no MP3 encoder on this PC (N edition?). WAV only.';

    // Panel
    const panel = $('#apRecPanel');
    const state = recording ? 'recording' : rec.starting ? 'starting' : 'idle';
    panel.dataset.state = state;
    const btn = $('#apRecBtn');
    const label = s.source === 'system' ? 'Whole PC sound' : (s.appName || '');
    const canStart = s.source === 'system' || Boolean(s.appExe);
    btn.disabled = rec.starting || (!recording && !canStart);
    btn.title = recording ? 'Stop recording' : 'Start recording';
    $('#apRecWhat').textContent = recording ? 'Recording ' + recording.label
      : rec.starting ? 'Starting…'
        : canStart ? (s.source === 'system' ? 'Ready: everything you hear' : `Ready: ${label}`) : 'Choose an app to record';
    if (!recording) $('#apRecTime').textContent = '0:00';
    $('#apRecAppLabel').textContent = s.source === 'system' ? 'PC' : 'App';
    $('#apRecMicRow').classList.toggle('hidden', !(recording ? recording.mic : s.includeMic));
    if (!recording) { $('#apRecAppLvl').style.width = '0%'; $('#apRecMicLvl').style.width = '0%'; }

    // Folder
    $('#apRecFolder').textContent = rec.folder || '';
    $('#apRecFolder').title = rec.folder || '';
    $('#apRecFolderReset').classList.toggle('hidden', !s.folder);
    renderRecBindLabel();
  }

  function renderRecBindLabel() {
    const keys = MK.bindingsFor('audioplus.record').map((b) => MK.describeBinding(b));
    const bind = $('#apRecBind');
    bind.innerHTML = MK.icon('keyboard') + (keys.length ? `<span class="keycap ap-keycap">${esc(keys[0].split(' · ')[0])}</span>` : 'Bind key');
    bind.title = keys.length ? `Start/stop recording: ${keys.join(', ')}. Click to add another key.` : 'Start and stop recording from your macro keyboard';
  }

  function renderRecList(list) {
    const box = $('#apRecList');
    $('#apRecCount').textContent = list.length ? `${list.length} ${list.length === 1 ? 'recording' : 'recordings'}${list.length >= 50 ? ' (newest 50)' : ''}` : '';
    if (!list.length) {
      box.innerHTML = '<div class="list-empty">No recordings yet. They show up here when you stop recording.</div>';
      return;
    }
    box.innerHTML = list.map((r) => {
      const when = new Date(r.created);
      const date = isNaN(when) ? '' : when.toLocaleString(undefined, { day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
      const kinds = r.files.map((f) => `<span class="ap-rec-kind">${esc(f.kind)}</span>`).join('');
      return `
        <div class="list-row ap-rec-row ${r.recording ? 'is-live' : ''}" data-id="${esc(r.id)}">
          <span class="list-icon">${MK.icon(r.recording ? 'circle-dot' : 'file-audio')}</span>
          <div class="list-main"><strong title="${esc(r.name)}">${esc(r.name)}</strong><span>${esc([date, r.recording ? 'Recording now' : fmtClock(r.seconds), MK.formatBytes(r.bytes)].filter(Boolean).join(' · '))}</span></div>
          <div class="ap-rec-kinds">${kinds}</div>
          <button class="icon-btn ap-rec-play" type="button" title="Play in your music player" ${r.recording ? 'disabled' : ''}>${MK.icon('play')}</button>
          <button class="icon-btn ap-rec-open" type="button" title="Open the recordings folder">${MK.icon('folder-open')}</button>
          <button class="icon-btn danger ap-rec-del" type="button" title="Move to the Recycle Bin" ${r.recording ? 'disabled' : ''}>${MK.icon('trash')}</button>
        </div>`;
    }).join('');
    box.querySelectorAll('.ap-rec-row').forEach((row) => {
      const id = row.dataset.id;
      row.querySelector('.ap-rec-play').addEventListener('click', () => MK.send('audioplus.recPlay', { id }));
      row.querySelector('.ap-rec-open').addEventListener('click', () => MK.send('audioplus.recOpenFolder'));
      row.querySelector('.ap-rec-del').addEventListener('click', () => {
        if (confirm(`Move "${id}" to the Recycle Bin?`)) MK.send('audioplus.recDelete', { id });
      });
    });
  }

  function onRecorder(p) {
    if (p.starting && !p.settings) {
      if (rec) { rec.starting = true; renderRecorder(); }
      return;
    }
    rec = Object.assign({}, rec || {}, p);
    recSettings = Object.assign({}, p.settings);
    renderRecorder();
    if (Array.isArray(p.list)) renderRecList(p.list);
    if (p.recording) $('#apRecTime').textContent = fmtClock(p.recording.seconds);
  }

  function onRecLevel(p) {
    if (!rec || !rec.recording) return;
    $('#apRecTime').textContent = fmtClock(p.seconds);
    const app = $('#apRecAppLvl');
    app.style.width = dbToPct(p.app) + '%';
    app.classList.toggle('hot', p.app > -3);
    const mic = $('#apRecMicLvl');
    mic.style.width = (p.mic === null || p.mic === undefined ? 0 : dbToPct(p.mic)) + '%';
    mic.classList.toggle('hot', p.mic > -3);
  }

  function sendRec(patch) {
    recSettings = Object.assign({}, recSettings, patch);
    if (rec) rec.settings = recSettings;
    MK.send('audioplus.recSettings', patch);
    renderRecorder();
  }

  recSection.querySelectorAll('#apRecSource .layout-btn').forEach((b) => b.addEventListener('click', () => sendRec({ source: b.dataset.source })));
  recSection.querySelectorAll('#apRecMicMode .layout-btn').forEach((b) => b.addEventListener('click', () => sendRec({ micSeparate: b.dataset.mode === 'separate' })));
  $('#apRecMic').addEventListener('change', (e) => sendRec({ includeMic: e.target.checked }));
  $('#apRecMicId').addEventListener('change', (e) => { sendRec({ micId: e.target.value }); e.target.blur(); });
  $('#apRecMp3').addEventListener('change', (e) => sendRec({ mp3: e.target.checked }));
  $('#apRecBtn').addEventListener('click', () => {
    if (!rec) return;
    if (rec.recording) MK.send('audioplus.recStop');
    else {
      rec.starting = true;
      renderRecorder();
      MK.send('audioplus.recStart', {});
    }
  });
  $('#apRecFolderPick').addEventListener('click', () => MK.send('audioplus.recPickFolder'));
  $('#apRecFolderReset').addEventListener('click', () => MK.send('audioplus.recResetFolder'));
  $('#apRecFolderOpen').addEventListener('click', () => MK.send('audioplus.recOpenFolder'));
  $('#apRecBind').addEventListener('click', () => MK.bindKey({ type: 'audioplus.record', target: 'toggle', label: 'Start / stop recording', name: 'Record' }));

  /* ============================================================
     Mic test
     ============================================================ */

  let mt = { state: 'idle', seconds: 0, maxSeconds: 10, stats: null, error: null };
  let mtPeakHold = -120;

  function renderMicTestDevices() {
    const inputs = (host && host.inputs) || [];
    const outs = (host && host.outputs) || [];
    const mic = $('#apMtMic');
    if (document.activeElement !== mic) {
      const keep = mic.value;
      mic.innerHTML = ['<option value="">Default microphone</option>'].concat(inputs.map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`)).join('');
      mic.value = inputs.some((d) => d.id === keep) ? keep : '';
    }
    const out = $('#apMtOut');
    if (document.activeElement !== out) {
      const keep = out.value;
      out.innerHTML = ['<option value="">Default output</option>'].concat(outs.map((d) => `<option value="${esc(d.id)}">${esc(d.name)}</option>`)).join('');
      out.value = outs.some((d) => d.id === keep) ? keep : '';
    }
  }

  function renderMicTest() {
    const stage = $('#apMtStage');
    stage.dataset.state = mt.state;
    const recording = mt.state === 'recording';
    const playing = mt.state === 'playing';
    const hasTake = mt.state === 'ready' || playing;
    $('#apMtRec').querySelector('.ap-mt-btn-label').textContent = recording ? 'Stop' : hasTake ? 'Record again' : 'Start test';
    $('#apMtRec').classList.toggle('on', recording);
    const play = $('#apMtPlay');
    play.disabled = !hasTake;
    play.innerHTML = MK.icon(playing ? 'square' : 'play') + (playing ? 'Stop' : 'Play back');
    $('#apMtClear').disabled = !hasTake;
    $('#apMtMic').disabled = recording;
    if (!recording && !playing) {
      $('#apMtTime').textContent = (mt.seconds || 0).toFixed(1) + ' s';
      $('#apMtProgress').style.width = Math.min(100, ((mt.seconds || 0) / (mt.maxSeconds || 10)) * 100) + '%';
      if (!hasTake) { $('#apMtLevel').style.width = '0%'; $('#apMtPeak').style.left = '0%'; mtPeakHold = -120; }
    }

    const result = $('#apMtResult');
    const st = mt.stats;
    result.classList.toggle('hidden', !st || recording || st.verdict === 'none');
    const idle = $('#apMtIdle');
    idle.classList.toggle('hidden', !result.classList.contains('hidden'));
    idle.querySelector('span').textContent = recording ? 'Talking now? Watch the bar: most of your voice should land in the green zone.'
      : hasTake ? 'Too short or silent to rate. Try again and speak for a few seconds.'
        : 'Press Start test and talk like you would in a call. Stop when you are done, then play it back.';
    if (st && st.verdict !== 'none') {
      $('#apMtPeakVal').textContent = (st.peakDb <= -119 ? '-∞' : st.peakDb.toFixed(1)) + ' dB';
      $('#apMtAvgVal').textContent = (st.averageDb <= -119 ? '-∞' : st.averageDb.toFixed(1)) + ' dB';
      const verdict = $('#apMtVerdict');
      const map = { good: ['ok', 'Good level'], quiet: ['warn', 'Too quiet'], loud: ['warn', 'A bit loud'], clipping: ['bad', 'Clipping'] };
      const [cls, text] = map[st.verdict] || ['', st.verdict];
      verdict.className = 'badge ' + cls;
      verdict.textContent = text;
      $('#apMtHint').textContent = st.hint;
      result.dataset.verdict = st.verdict;
    }
    const err = $('#apMtError');
    err.innerHTML = mt.error ? MK.icon('circle-alert') + `<span>${esc(mt.error)}</span>` : '';
  }

  function onMicTest(p) {
    if (p.kind === 'level') {
      const seconds = p.seconds || 0;
      $('#apMtTime').textContent = seconds.toFixed(1) + ' s';
      if (p.state === 'recording') $('#apMtProgress').style.width = Math.min(100, (seconds / (mt.maxSeconds || 10)) * 100) + '%';
      else if (p.state === 'playing' && mt.seconds > 0) $('#apMtProgress').style.width = Math.min(100, (seconds / mt.seconds) * 100) + '%';
      const level = p.state === 'recording' ? Math.max(p.rms + 3, -120) : p.peak;
      $('#apMtLevel').style.width = dbToPct(level) + '%';
      $('#apMtLevel').classList.toggle('hot', p.peak > -1);
      mtPeakHold = Math.max(mtPeakHold - 1.5, p.peak);
      $('#apMtPeak').style.left = dbToPct(mtPeakHold) + '%';
      $('#apMtPeak').classList.toggle('hot', mtPeakHold > -1);
      return;
    }
    mt = Object.assign({}, mt, p);
    if (p.state === 'recording') mtPeakHold = -120;
    renderMicTest();
  }

  $('#apMtRec').addEventListener('click', () => {
    if (mt.state === 'recording') MK.send('audioplus.micTestStop');
    else {
      mt.stats = null;
      mt.error = null;
      MK.send('audioplus.micTestStart', { micId: $('#apMtMic').value });
    }
  });
  $('#apMtPlay').addEventListener('click', () => {
    if (mt.state === 'playing') MK.send('audioplus.micTestStopPlay');
    else MK.send('audioplus.micTestPlay', { outputId: $('#apMtOut').value, effects: $('#apMtFx').checked, volume: Number($('#apMtVol').value) });
  });
  $('#apMtClear').addEventListener('click', () => MK.send('audioplus.micTestClear'));
  $('#apMtVol').addEventListener('input', (e) => {
    $('#apMtVolLabel').textContent = e.target.value + '%';
    MK.setRangeFill(e.target);
  });
  $('#apMtVol').addEventListener('change', (e) => e.target.blur());
  MK.setRangeFill($('#apMtVol'));

  /* ============================================================
     Soundboard ducking
     ============================================================ */

  let duck = null;

  function duckDefaults() {
    return { enabled: false, amount: 30, fadeMs: 300, holdMs: 400, mode: 'all', apps: [], duckMic: false, micAmount: 40 };
  }

  function renderDuck() {
    const d = duck || duckDefaults();
    $('#apDuckOn').checked = Boolean(d.enabled);
    duckPanel.classList.toggle('on', Boolean(d.enabled));
    duckPanel.classList.toggle('active', Boolean(host && host.ducking));
    $('#apDuckSummary').textContent = d.enabled
      ? `${d.mode === 'selected' ? (d.apps.length ? d.apps.length + (d.apps.length === 1 ? ' app drops' : ' apps drop') : 'No apps chosen yet: nothing drops') : 'Other apps drop'} to ${d.amount}% while a sound plays, then fade back.${d.duckMic ? ' Your mic too.' : ''}`
      : 'Music and games get quieter while a sound plays, then fade back.';
    const set = (id, value, text) => {
      const input = $('#' + id);
      if (document.activeElement !== input) input.value = value;
      $('#' + id + 'Label').textContent = text(Number(input.value));
      MK.setRangeFill(input);
    };
    set('apDuckAmount', d.amount, (v) => v + '%');
    set('apDuckFade', d.fadeMs, (v) => v + ' ms');
    set('apDuckHold', d.holdMs, (v) => (v / 1000).toFixed(1) + ' s');
    const mic = $('#apDuckMicAmount');
    if (document.activeElement !== mic) mic.value = d.micAmount;
    $('#apDuckMicLabel').textContent = mic.value + '%';
    MK.setRangeFill(mic);
    $('#apDuckMic').checked = Boolean(d.duckMic);
    duckPanel.querySelector('.ap-duck-micvol').classList.toggle('hidden', !d.duckMic);
    duckPanel.querySelectorAll('#apDuckMode .layout-btn').forEach((b) => b.classList.toggle('active', b.dataset.mode === d.mode));
    renderDuckChips();
    const keys = MK.bindingsFor('audioplus.duck').map((b) => MK.describeBinding(b));
    $('#apDuckBind').innerHTML = MK.icon('keyboard') + (keys.length ? `<span class="keycap ap-keycap">${esc(keys[0].split(' · ')[0])}</span>` : 'Key');
  }

  function renderDuckChips() {
    const d = duck || duckDefaults();
    const box = $('#apDuckChips');
    box.classList.toggle('hidden', d.mode !== 'selected');
    if (d.mode !== 'selected') return;
    const map = new Map();
    recordableApps().forEach((a) => { if (a.running) map.set(a.exe, a); });
    d.apps.forEach((exe) => { if (!map.has(exe)) map.set(exe, { exe, name: exe.replace(/\.exe$/i, ''), icon: null }); });
    const apps = Array.from(map.values());
    if (!apps.length) {
      box.innerHTML = '<span class="hint">Apps that are playing sound show up here to pick from.</span>';
      return;
    }
    box.innerHTML = apps.map((a) => `
      <button class="ap-chip ${d.apps.includes(a.exe) ? 'on' : ''}" data-exe="${esc(a.exe)}" type="button" title="${esc(a.exe)}">
        <span class="ap-chip-icon">${a.icon ? MK.img(a.icon, 'app-window') : MK.icon('app-window')}</span>${esc(a.name)}${d.apps.includes(a.exe) ? MK.icon('check') : ''}
      </button>`).join('');
    box.querySelectorAll('.ap-chip').forEach((chip) => chip.addEventListener('click', () => {
      const exe = chip.dataset.exe;
      const apps2 = d.apps.includes(exe) ? d.apps.filter((x) => x !== exe) : d.apps.concat([exe]);
      sendDuck({ apps: apps2 });
    }));
  }

  function sendDuck(patch) {
    duck = Object.assign({}, duck || duckDefaults(), patch);
    if (host) host.duck = duck;
    MK.send('audioplus.duckSet', duck);
    renderDuck();
  }

  $('#apDuckOn').addEventListener('change', (e) => sendDuck({ enabled: e.target.checked }));
  $('#apDuckMic').addEventListener('change', (e) => sendDuck({ duckMic: e.target.checked }));
  duckPanel.querySelectorAll('#apDuckMode .layout-btn').forEach((b) => b.addEventListener('click', () => sendDuck({ mode: b.dataset.mode })));
  [['apDuckAmount', 'amount', (v) => v + '%'], ['apDuckFade', 'fadeMs', (v) => v + ' ms'], ['apDuckHold', 'holdMs', (v) => (v / 1000).toFixed(1) + ' s'], ['apDuckMicAmount', 'micAmount', (v) => v + '%']]
    .forEach(([id, key, fmt]) => {
      const input = $('#' + id);
      const label = id === 'apDuckMicAmount' ? $('#apDuckMicLabel') : $('#' + id + 'Label');
      input.addEventListener('input', () => { label.textContent = fmt(Number(input.value)); MK.setRangeFill(input); });
      input.addEventListener('change', () => { sendDuck({ [key]: Number(input.value) }); input.blur(); });
    });
  $('#apDuckPreview').addEventListener('click', () => {
    MK.send('audioplus.duckPreview');
    MK.toast('Lowering the other apps for a moment.', 'info');
  });
  $('#apDuckBind').addEventListener('click', () => MK.bindKey({ type: 'audioplus.duck', target: 'toggle', label: 'Ducking on / off', name: 'Ducking' }));

  /* ============================================================
     Actions for the shortcut editor
     ============================================================ */

  function registerActions() {
    const list = [
      { type: 'audioplus.ptt', target: 'default', label: 'Push-to-talk', icon: 'radio', group: 'Audio', description: 'Mic is live only while the key is held' },
      { type: 'audioplus.mictoggle', target: 'default', label: 'Mute / unmute mic', icon: 'mic-off', group: 'Audio', description: 'Toggle the microphone mute' },
      // Same actions bound to a specific mic (target = device id): shown with their saved label.
      { type: 'audioplus.ptt', target: '*', matchAnyTarget: true, hidden: true, label: 'Push-to-talk', icon: 'radio', group: 'Audio' },
      { type: 'audioplus.mictoggle', target: '*', matchAnyTarget: true, hidden: true, label: 'Mute / unmute mic', icon: 'mic-off', group: 'Audio' },
      { type: 'audioplus.voicefx', target: 'off', label: 'Voice effect off', icon: 'ban', group: 'Audio', description: 'Back to your normal voice' },
      { type: 'audioplus.record', target: 'toggle', label: 'Start / stop recording', icon: 'circle-dot', group: 'Audio', description: 'Records the app chosen in App recorder (or the whole PC)' },
      { type: 'audioplus.record', target: 'start', label: 'Start recording', icon: 'circle-dot', group: 'Audio', hidden: true },
      { type: 'audioplus.record', target: 'stop', label: 'Stop recording', icon: 'square', group: 'Audio', hidden: true },
      { type: 'audioplus.duck', target: 'toggle', label: 'Ducking on / off', icon: 'arrow-down-wide-narrow', group: 'Audio', description: 'Other apps get quieter while soundboard sounds play' },
      { type: 'audioplus.duck', target: 'on', label: 'Ducking on', icon: 'arrow-down-wide-narrow', group: 'Audio', hidden: true },
      { type: 'audioplus.duck', target: 'off', label: 'Ducking off', icon: 'arrow-down-wide-narrow', group: 'Audio', hidden: true }
    ];
    presets().forEach((p) => list.push({
      type: 'audioplus.voicefx', target: p.id, label: 'Voice: ' + p.name, icon: PRESET_ICONS[p.id] || 'wand-sparkles',
      group: 'Audio', description: (PRESET_HINTS[p.id] || p.name) + ' (press again for your normal voice)'
    }));
    MK.registerActions(list);
  }
  registerActions();

  /* ============================================================
     Host messages + visibility
     ============================================================ */

  function onState(s) {
    const firstPresets = !host || !host.presets;
    host = s;
    fx = Object.assign({}, s.fx);
    duck = Object.assign(duckDefaults(), s.duck || {});
    if (firstPresets && s.presets) registerActions();
    renderPtt();
    renderFx();
    renderRules();
    renderDuck();
    renderMicTestDevices();
    renderRecorder();
  }

  const live = (fn) => (payload) => { if (!demoMode) fn(payload); };
  MK.on('audioplus.state', live(onState));
  MK.on('audioplus.mixer', live((m) => { mixer = m; renderMixer(); renderRules(); renderRecApps(); renderDuckChips(); }));
  MK.on('audioplus.recorder', live(onRecorder));
  MK.on('audioplus.recLevel', live(onRecLevel));
  MK.on('audioplus.mictest', live(onMicTest));
  MK.on('audioplus.peaks', live(onPeaks));
  MK.on('audioplus.meter', live(onMeter));
  MK.on('audioplus.ptt', live((p) => { ptt = p; renderPttStatus(); }));
  // Shortcuts changed: refresh the key chips.
  MK.on('state', () => { renderPttKeys(); renderPttStatus(); if (fx) renderPresets(); renderRecBindLabel(); renderDuck(); });
  // The main Audio state changed (soundboard on/off, devices): refresh our status.
  MK.on('audio', () => { if (visible) throttle('audio-refresh', () => MK.send('audioplus.get'), 400); });

  const audioView = document.getElementById('audioView');
  function checkVisible() {
    const now = Boolean(audioView) && !audioView.classList.contains('hidden');
    if (now === visible) return;
    visible = now;
    MK.send('audioplus.watch', { on: visible });
    if (visible && !demoMode) MK.send('audioplus.recGet');
    if (!visible) peakEls.forEach((el) => { el.style.width = '0%'; });
  }
  if (audioView) new MutationObserver(checkVisible).observe(audioView, { attributes: true, attributeFilter: ['class'] });
  checkVisible();
  MK.send('audioplus.get');
  MK.send('audioplus.recGet');
  MK.send('audioplus.micTestGet');

  /* ============================================================
     Demo data (standalone preview, or window.MKAudioPlus.demo() from DevTools)
     ============================================================ */

  function demo(empty) {
    demoMode = true;
    const outs = empty ? [] : [
      { id: 'o1', name: 'Headphones (HyperX Cloud II)', isDefault: true },
      { id: 'o2', name: 'Headphones (Logitech G435)', isDefault: false },
      { id: 'o3', name: 'Speakers (Realtek Audio)', isDefault: false }
    ];
    const app = (dev, exe, name, extra) => Object.assign({
      key: dev + '|' + exe, name, exe, path: 'C:\\Apps\\' + exe, icon: null, system: false, self: false,
      volume: 100, muted: false, active: true, streams: 1, route: '', ruled: false, canRoute: true
    }, extra);
    onState({
      audioAvailable: true, elevated: true,
      inputs: empty ? [] : [{ id: 'i1', name: 'Microphone (HyperX Cloud II)', isDefault: true }, { id: 'i2', name: 'Microphone (Logitech G435)', isDefault: false }],
      ptt: { pttMode: !empty, target: 'default', releaseDelayMs: 150, clickSound: false },
      fx: { highPass: true, highPassHz: 90, denoise: true, denoiseStrength: 55, gate: true, gateThresholdDb: -42, gateAttackMs: 5, gateHoldMs: 150, gateReleaseMs: 150, gateRangeDb: -40, gateAdaptive: false, preset: empty ? 'off' : 'robot', mix: 85 },
      presets: DEFAULT_PRESETS,
      routes: empty ? [] : [
        { exe: 'discord.exe', deviceId: 'o1', deviceName: 'Headphones (HyperX Cloud II)', appName: 'Discord' },
        { exe: 'spotify.exe', deviceId: 'o2', deviceName: 'Headphones (Logitech G435)', appName: 'Spotify' },
        { exe: 'cs2.exe', deviceId: 'o9', deviceName: 'Speakers (USB DAC)', appName: 'Counter-Strike 2' }
      ],
      soundboard: { enabled: !empty, running: !empty, hasMic: true },
      hearMyself: { on: false, running: false, source: '', error: null },
      outputs: outs,
      duck: { enabled: !empty, amount: 30, fadeMs: 300, holdMs: 400, mode: empty ? 'all' : 'selected', apps: empty ? [] : ['spotify.exe', 'chrome.exe'], duckMic: !empty, micAmount: 40 },
      ducking: false
    });
    mixerSig = '';
    onMixerDemo({
      available: true, error: null, routing: { supported: true, error: null },
      devices: outs.map((d) => Object.assign({}, d, {
        apps: empty ? [] : d.id === 'o1'
          ? [app('o1', 'discord.exe', 'Discord', { route: 'o1', ruled: true, streams: 2, volume: 85 }),
            app('o1', 'chrome.exe', 'Google Chrome', { volume: 60, active: false, streams: 3 }),
            app('o1', 'system', 'System sounds', { system: true, exe: '', canRoute: false, volume: 40 })]
          : d.id === 'o2'
            ? [app('o2', 'spotify.exe', 'Spotify', { route: 'o2', ruled: true, volume: 72 })]
            : [app('o3', 'cs2.exe', 'Counter-Strike 2', { route: 'o3', muted: true, volume: 100 })]
      }))
    });
    ptt = empty ? null : { live: false, held: false, known: true, pttMode: true, target: 'default', deviceName: 'Microphone (HyperX Cloud II)', error: null };
    renderPttStatus();
    if (!empty) {
      onPeaks({ k: ['o1|discord.exe', 'o1|chrome.exe', 'o1|system', 'o2|spotify.exe', 'o3|cs2.exe'], v: [0.42, 0, 0.05, 0.71, 0.9] });
      onMeter({ active: true, level: -28, gate: 1, threshold: -42 });
    } else {
      onMeter({ active: false });
    }
    const now = Date.now();
    const settings = { folder: '', source: 'app', appExe: empty ? '' : 'discord.exe', appName: empty ? '' : 'Discord', includeMic: !empty, micId: '', micSeparate: true, mp3: true };
    onRecorder({
      settings, folder: 'C:\\Users\\you\\Music\\MultiKey Recordings', defaultFolder: 'C:\\Users\\you\\Music\\MultiKey Recordings',
      supported: true, mp3Available: true, starting: false,
      recording: empty ? null : { label: 'Discord', seconds: 83, file: 'Discord 2026-12-09 20-14-02.wav', mic: true, micSeparate: true, source: 'app' },
      list: empty ? [] : [
        { id: 'Discord 2026-12-09 20-14-02', name: 'Discord 2026-12-09 20-14-02', created: new Date(now - 83000).toISOString(), seconds: 83, bytes: 15900000, recording: true, files: [{ kind: 'WAV' }, { kind: 'Mic WAV' }] },
        { id: 'Counter-Strike 2 2026-12-08 22-41-10', name: 'Counter-Strike 2 2026-12-08 22-41-10', created: new Date(now - 86400000).toISOString(), seconds: 754, bytes: 162000000, files: [{ kind: 'WAV' }, { kind: 'MP3' }] },
        { id: 'Whole PC 2026-12-07 18-03-55', name: 'Whole PC 2026-12-07 18-03-55', created: new Date(now - 2 * 86400000).toISOString(), seconds: 41, bytes: 8800000, files: [{ kind: 'WAV' }, { kind: 'MP3' }, { kind: 'Mic WAV' }] }
      ]
    });
    if (!empty) onRecLevel({ seconds: 83, app: -14, mic: -22 });
    onMicTest({ kind: 'state', state: empty ? 'idle' : 'ready', seconds: empty ? 0 : 6.4, maxSeconds: 10, error: null,
      stats: empty ? null : { seconds: 6.4, peakDb: -4.2, averageDb: -21.5, verdict: 'good', hint: 'Your voice is at a healthy level. Friends will hear you clearly.' } });
    if (!empty) onMicTest({ kind: 'level', state: 'ready', seconds: 6.4, peak: -9, rms: -24 });
  }
  function onMixerDemo(m) { mixer = m; renderMixer(); renderRules(); renderRecApps(); renderDuckChips(); }

  /** Back to live host data after demo(). */
  function live2() {
    demoMode = false;
    mixerSig = '';
    MK.send('audioplus.get');
  }

  window.MKAudioPlus = { demo, live: live2 };
  if (!(window.chrome && window.chrome.webview)) demo(false);
})();
