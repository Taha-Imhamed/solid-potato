/* Automations view: "when X, do Y" rules. A rules list, a When / Only if / Do editor, templates, history,
   import and export. The rules themselves run in the host: Modules/Automations/AutomationsModule.cs */
(() => {
  'use strict';
  const MK = window.MK;
  if (!MK) return;
  const esc = MK.escapeHtml;
  const icon = (name, cls) => MK.icon(name, cls);

  /* ---------- vocabulary ---------- */

  const TRIGGER_GROUPS = [
    ['App', [['app.start', 'An app starts'], ['app.close', 'An app closes'], ['app.focus', 'An app comes to the front']]],
    ['Game mode', [['game.on', 'Game mode turns on'], ['game.off', 'Game mode turns off']]],
    ['Device', [['device.connect', 'A device connects'], ['device.disconnect', 'A device disconnects'], ['usb.plug', 'A USB device is plugged in'],
      ['usb.unplug', 'A USB device is unplugged'], ['audio.default', 'A headset becomes the sound output']]],
    ['Time', [['time.at', 'At a time'], ['time.every', 'Every N minutes'], ['time.sunrise', 'At sunrise'], ['time.sunset', 'At sunset']]],
    ['Power and session', [['power.unlock', 'The PC is unlocked'], ['power.lock', 'The PC is locked'], ['power.wake', 'The PC wakes from sleep'],
      ['power.battery', 'Running on battery'], ['power.plugged', 'Plugged in'], ['power.batterybelow', 'Battery below N%']]],
    ['Network', [['net.wifi.connect', 'Connects to a Wi-Fi network'], ['net.wifi.leave', 'Leaves a Wi-Fi network'], ['net.offline', 'Internet is lost'], ['net.online', 'Internet is back']]],
    ['Idle', [['idle.start', 'Idle for N minutes'], ['idle.end', 'Back from idle']]],
    ['Other', [['startup', 'MultiKey starts'], ['media.play', 'Media starts playing'], ['media.stop', 'Media stops'], ['manual', 'Only by hand (macro key or button)']]]
  ];
  const TRIGGER_ICON = {
    app: 'app-window', game: 'gamepad-2', device: 'bluetooth', usb: 'usb', audio: 'headphones', time: 'clock', power: 'power',
    net: 'wifi', idle: 'moon', startup: 'rocket', media: 'disc', manual: 'keyboard'
  };
  const CONDITIONS = [
    ['time.window', 'Time is between'], ['weekday', 'Day of the week is'], ['app.running', 'An app is running'], ['app.notrunning', 'An app is not running'],
    ['game.on', 'Game mode is on'], ['game.off', 'Game mode is off'], ['battery', 'On battery'], ['plugged', 'Plugged in'],
    ['device.connected', 'A device is connected'], ['net.wifi', 'On a Wi-Fi network'], ['media.playing', 'Media is playing']
  ];
  const BUILTINS = [
    { type: 'auto.notify', label: 'Show a notification', icon: 'bell', description: 'A Windows notification and a toast in the dashboard' },
    { type: 'auto.wait', label: 'Wait', icon: 'timer', description: 'Pause before the next action' },
    { type: 'auto.open', label: 'Open an app, file or link', icon: 'external-link', description: 'A program, a document, a folder or a web address' },
    { type: 'auto.runrule', label: 'Run another rule', icon: 'lightning', description: 'Runs that rule\'s actions if its conditions pass' },
    { type: 'auto.enable', label: 'Turn a rule on', icon: 'check-circle', description: '' },
    { type: 'auto.disable', label: 'Turn a rule off', icon: 'x-circle', description: '' },
    { type: 'auto.setoutput', label: 'Set the sound output', icon: 'speaker-high', description: 'Make a device the Windows default output' }
  ];
  const MEDIA = [['playpause', 'Play / Pause'], ['next', 'Next track'], ['prev', 'Previous track'], ['stop', 'Stop'],
    ['volup', 'Volume up'], ['voldown', 'Volume down'], ['mute', 'Mute speakers'], ['micmute', 'Mute microphone']];
  const DAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat'];
  const DAY_ORDER = [1, 2, 3, 4, 5, 6, 0];

  /* ---------- state ---------- */

  let root = null;
  let state = { rules: [], status: {}, settings: {}, templates: [], watchers: [], actionTypes: null, location: {}, limits: {}, loaded: false };
  let history = [];
  let tab = 'rules';
  let pickers = { apps: [], devices: [], wifi: '', loaded: false, parts: {} };
  let editor = null;      // { rule, isNew, el, error, template }
  let dialogs = [];       // open overlay elements, last on top
  let expanded = new Set(); // history rows that show their steps
  const $ = (sel, el) => (el || root).querySelector(sel);
  const $$ = (sel, el) => Array.from((el || root).querySelectorAll(sel));

  /* ---------- helpers ---------- */

  function ago(iso) {
    if (!iso) return '';
    const s = Math.max(0, (Date.now() - new Date(iso).getTime()) / 1000);
    if (s < 45) return 'just now';
    if (s < 3600) return `${Math.max(1, Math.floor(s / 60))} min ago`;
    if (s < 86400) return `${Math.floor(s / 3600)} h ago`;
    const d = Math.floor(s / 86400);
    return d === 1 ? 'yesterday' : `${d} days ago`;
  }
  function clock(iso, seconds) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    const p = (n) => String(n).padStart(2, '0');
    return `${p(d.getHours())}:${p(d.getMinutes())}${seconds ? ':' + p(d.getSeconds()) : ''}`;
  }
  function dateTime(iso) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    const today = new Date();
    const same = d.toDateString() === today.toDateString();
    return (same ? '' : d.toLocaleDateString(undefined, { day: 'numeric', month: 'short' }) + ' ') + clock(iso, true);
  }
  /** "23:00", "tomorrow 23:00" or "Mon 23:00". */
  function nextText(iso) {
    const d = new Date(iso);
    if (isNaN(d)) return '';
    const start = new Date(); start.setHours(0, 0, 0, 0);
    const days = Math.floor((d.getTime() - start.getTime()) / 86400000);
    return (days <= 0 ? '' : days === 1 ? 'tomorrow ' : days < 7 ? DAYS[d.getDay()] + ' ' : d.toLocaleDateString(undefined, { day: 'numeric', month: 'short' }) + ' ') + clock(iso);
  }
  function duration(ms) {
    if (ms < 1000) return `${Math.round(ms)} ms`;
    if (ms < 60000) return `${(ms / 1000).toFixed(1)} s`;
    return `${Math.floor(ms / 60000)} min ${Math.round((ms % 60000) / 1000)} s`;
  }
  const clone = (o) => JSON.parse(JSON.stringify(o));
  const triggerLabel = (type) => { for (const [, items] of TRIGGER_GROUPS) { const hit = items.find((i) => i[0] === type); if (hit) return hit[1]; } return type; };
  const triggerIcon = (type) => {
    const head = String(type || '').split('.')[0];
    if (type === 'audio.default') return TRIGGER_ICON.audio;
    return TRIGGER_ICON[head] || 'lightning';
  };
  const appName = (exe) => String(exe || '').replace(/\.exe$/i, '');
  const ruleName = (id) => { const r = state.rules.find((x) => x.id === id); return r ? r.name : '(deleted rule)'; };
  const dayList = (days) => (!days || !days.length || days.length === 7) ? '' : DAY_ORDER.filter((d) => days.includes(d)).map((d) => DAYS[d]).join(', ');

  /** Actions other modules registered, without this module's own rule actions. */
  function moduleActions() {
    return MK.listActions().filter((a) => a && a.type && (!a.type.startsWith('automations.') || a.type === 'automations.test'));
  }
  function findAction(step) {
    const all = MK.listActions();
    return all.find((a) => a.type === step.type && a.target === step.target) || all.find((a) => a.type === step.type && a.matchAnyTarget);
  }

  /* ---------- human-readable text ---------- */

  function triggerText(t) {
    const name = t.label || appName(t.target) || t.target;
    const days = dayList(t.days);
    const on = days ? ` on ${days}` : '';
    switch (t.type) {
      case 'app.start': return `${name || 'an app'} starts`;
      case 'app.close': return `${name || 'an app'} closes`;
      case 'app.focus': return `${name || 'an app'} comes to the front`;
      case 'game.on': return 'Game mode turns on';
      case 'game.off': return 'Game mode turns off';
      case 'device.connect': return `${name || 'a device'} connects`;
      case 'device.disconnect': return `${name || 'a device'} disconnects`;
      case 'usb.plug': return `${t.label || 'a USB device'} is plugged in`;
      case 'usb.unplug': return `${t.label || 'a USB device'} is unplugged`;
      case 'audio.default': return `${t.label || 'a headset'} becomes the sound output`;
      case 'time.at': return `it is ${t.time || '--:--'}${on}`;
      case 'time.every': return `every ${t.minutes || '?'} min${on}`;
      case 'time.sunrise':
      case 'time.sunset': {
        const what = t.type === 'time.sunrise' ? 'sunrise' : 'sunset';
        const off = Number(t.offset) || 0;
        return (off === 0 ? `the sun ${what === 'sunrise' ? 'rises' : 'sets'}` : `it is ${Math.abs(off)} min ${off < 0 ? 'before' : 'after'} ${what}`) + on;
      }
      case 'power.unlock': return 'the PC is unlocked';
      case 'power.lock': return 'the PC is locked';
      case 'power.wake': return 'the PC wakes from sleep';
      case 'power.battery': return 'the PC runs on battery';
      case 'power.plugged': return 'the PC is plugged in';
      case 'power.batterybelow': return `the battery is below ${t.percent || '?'}%`;
      case 'net.wifi.connect': return `Wi-Fi "${t.target || '?'}" connects`;
      case 'net.wifi.leave': return `Wi-Fi "${t.target || '?'}" is left`;
      case 'net.offline': return 'the internet is lost';
      case 'net.online': return 'the internet is back';
      case 'idle.start': return `the PC is idle for ${t.minutes || '?'} min`;
      case 'idle.end': return `I am back after ${Math.max(1, t.minutes || 1)} min or more away`;
      case 'startup': return 'MultiKey starts';
      case 'media.play': return 'media starts playing';
      case 'media.stop': return 'media stops';
      case 'manual': return 'I run it (macro key or button)';
      default: return t.type;
    }
  }

  function conditionText(c) {
    const name = c.label || appName(c.target) || c.target;
    switch (c.type) {
      case 'time.window': return `between ${c.from || '--:--'} and ${c.to || '--:--'}`;
      case 'weekday': return `on ${dayList(c.days) || (c.days && c.days.length === 7 ? 'any day' : '?')}`;
      case 'app.running': return `${name || 'an app'} is running`;
      case 'app.notrunning': return `${name || 'an app'} is not running`;
      case 'game.on': return 'Game mode is on';
      case 'game.off': return 'Game mode is off';
      case 'battery': return 'on battery';
      case 'plugged': return 'plugged in';
      case 'device.connected': return `${name || 'a device'} is connected`;
      case 'net.wifi': return `on Wi-Fi "${c.target || '?'}"`;
      case 'media.playing': return 'media is playing';
      default: return c.type;
    }
  }

  function stepText(s) {
    switch (s.type) {
      case 'auto.notify': return 'Show notification' + (s.target ? ` "${s.target.length > 40 ? s.target.slice(0, 40) + '\u2026' : s.target}"` : '');
      case 'auto.wait': return `Wait ${s.target || '?'} s`;
      case 'auto.open': return 'Open ' + (String(s.target || '').split(/[\\/]/).filter(Boolean).pop() || '\u2026');
      case 'auto.runrule': return `Run rule "${ruleName(s.target)}"`;
      case 'auto.enable': return `Turn on rule "${ruleName(s.target)}"`;
      case 'auto.disable': return `Turn off rule "${ruleName(s.target)}"`;
      case 'auto.setoutput': return s.target ? `Set sound output to ${deviceName(s.target) || 'a device'}` : 'Make it the sound output';
      case 'media': return (MEDIA.find((m) => m[0] === s.target) || [0, s.target || 'Media key'])[1];
      case 'shortcut': return `Press ${s.target || '\u2026'}`;
      default: {
        const a = findAction(s);
        if (a) return a.matchAnyTarget ? `${a.label}${s.target ? ': ' + s.target : ''}` : a.label;
        return s.label || (s.target ? `${s.type} (${s.target})` : s.type);
      }
    }
  }

  function summary(rule) {
    const when = 'When ' + triggerText(rule.trigger || {});
    const conds = (rule.conditions || []).map(conditionText);
    const only = conds.length ? ', only if ' + conds.join(rule.match === 'any' ? ' or ' : ' and ') : '';
    const steps = (rule.steps || []).map(stepText);
    const act = steps.length ? ', do: ' + steps.join(', then ') : ', do nothing yet';
    return when + only + act;
  }

  function deviceName(id) {
    const d = pickers.devices.find((x) => x.id === id);
    return d ? d.name : '';
  }

  /* ---------- view ---------- */

  function shell() {
    return `
      <div class="auto-root">
        <div class="auto-top">
          <div class="tab-bar auto-tabs" role="tablist">
            <button type="button" data-tab="rules">${icon('lightning')}Rules<span class="badge" data-count="rules"></span></button>
            <button type="button" data-tab="templates">${icon('sparkles')}Templates</button>
            <button type="button" data-tab="history">${icon('history')}History</button>
            <button type="button" data-tab="settings">${icon('settings')}Settings</button>
          </div>
          <div class="auto-top-actions">
            <button type="button" class="btn btn-quiet btn-sm" data-act="pause"></button>
            <button type="button" class="btn btn-sm" data-act="import">${icon('upload')}Import</button>
            <button type="button" class="btn btn-sm" data-act="export">${icon('download')}Export</button>
            <button type="button" class="btn btn-primary btn-sm" data-act="new">${icon('plus')}New rule</button>
          </div>
        </div>
        <div data-pane></div>
      </div>`;
  }

  function render() {
    if (!root) return;
    $$('.auto-tabs button').forEach((b) => b.classList.toggle('active', b.dataset.tab === tab));
    const count = $('[data-count="rules"]');
    count.textContent = state.rules.length ? String(state.rules.length) : '';
    count.classList.toggle('hidden', !state.rules.length);
    const pause = $('[data-act="pause"]');
    pause.innerHTML = state.settings.paused ? `${icon('play')}Resume all` : `${icon('pause')}Pause all`;
    pause.title = state.settings.paused ? 'Triggers are paused. Click to let rules run again.' : 'Stop every trigger for now. Run now still works.';
    $('[data-act="export"]').disabled = !state.rules.length;

    const pane = $('[data-pane]');
    if (!state.loaded) {
      pane.innerHTML = `<div class="list"><div class="list-row"><div class="skeleton line" style="width:60%"></div></div><div class="list-row"><div class="skeleton line" style="width:40%"></div></div></div>`;
      return;
    }
    if (tab === 'rules') pane.innerHTML = rulesPane();
    else if (tab === 'templates') pane.innerHTML = templatesPane();
    else if (tab === 'history') pane.innerHTML = historyPane();
    else pane.innerHTML = settingsPane();
    MK.hydrate(pane);
  }

  function statusLine(rule) {
    const st = state.status[rule.id] || {};
    const parts = [];
    if (st.running) parts.push(`<span class="badge accent"><span class="dot"></span>Running</span>`);
    if (st.lastRun) {
      const cls = st.lastStatus === 'ok' ? 'ok' : st.lastStatus === 'disabled' ? 'warn' : 'bad';
      const word = st.lastStatus === 'ok' ? 'Ran' : st.lastStatus === 'disabled' ? 'Turned off' : 'Failed';
      parts.push(`<span class="badge ${cls}" title="${esc(st.lastMessage || st.lastReason || '')}">${word} ${esc(ago(st.lastRun))}</span>`);
    } else if (st.lastMessage) {
      parts.push(`<span class="badge" title="The trigger happened, but the conditions said no.">${esc(st.lastMessage)}</span>`);
    } else {
      parts.push(`<span class="badge outline">Never ran</span>`);
    }
    if (rule.enabled && st.nextDue && !state.settings.paused) parts.push(`<span class="chip" title="${esc(new Date(st.nextDue).toLocaleString())}">${icon('clock')}Next ${esc(nextText(st.nextDue))}</span>`);
    if (rule.enabled && /^time\.sun/.test(rule.trigger.type) && !st.nextDue && !state.location.source) parts.push(`<span class="badge warn">Needs a location (Settings)</span>`);
    return parts.join('');
  }

  function rulesPane() {
    const paused = state.settings.paused
      ? `<div class="notice warn auto-gap">${icon('pause')}<div><b>Automations are paused.</b> No trigger runs a rule until you resume. "Run now" still works.</div></div>` : '';
    if (!state.rules.length) {
      return paused + `
        <div class="empty-state">
          <div class="empty-art">${icon('lightning')}</div>
          <h4>No rules yet</h4>
          <p>A rule waits for something to happen (an app starts, your headset connects, it is 23:00) and then runs actions for you.</p>
          <div class="auto-empty-actions">
            <button type="button" class="btn btn-primary" data-act="new">${icon('plus')}New rule</button>
            <button type="button" class="btn" data-act="templates">${icon('sparkles')}Start from a template</button>
          </div>
        </div>`;
    }
    return paused + `<div class="list auto-rules">${state.rules.map((r) => `
      <div class="list-row auto-rule ${r.enabled ? '' : 'is-off'}" data-id="${esc(r.id)}">
        <label class="switch" title="${r.enabled ? 'On' : 'Off'}"><input type="checkbox" data-act="toggle" ${r.enabled ? 'checked' : ''} aria-label="Turn ${esc(r.name)} on or off"><span class="slider"></span></label>
        <div class="list-icon">${icon(triggerIcon(r.trigger.type))}</div>
        <button type="button" class="list-main auto-rule-main" data-act="edit" title="${esc(summary(r))}">
          <strong>${esc(r.name)}</strong>
          <span>${esc(summary(r))}</span>
          <div class="auto-rule-status">${statusLine(r)}</div>
        </button>
        <div class="auto-rule-actions">
          <button type="button" class="icon-btn ghost" data-act="run" title="Run now (skips the conditions)" aria-label="Run now">${icon('play')}</button>
          <button type="button" class="icon-btn ghost" data-act="test" title="Test: show what would run, without running it" aria-label="Test">${icon('list-checks')}</button>
          <button type="button" class="icon-btn ghost" data-act="bind" title="Bind to a macro key" aria-label="Bind to a macro key">${icon('keyboard')}</button>
          <button type="button" class="icon-btn ghost" data-act="duplicate" title="Duplicate" aria-label="Duplicate">${icon('copy')}</button>
          <button type="button" class="icon-btn ghost danger" data-act="delete" title="Delete" aria-label="Delete">${icon('trash')}</button>
        </div>
      </div>`).join('')}</div>
      <p class="hint auto-foot">${state.watchers.length ? `Watching: ${esc(state.watchers.join(', '))}. ` : 'Nothing is being watched: no rule that is on needs it. '}Only what your rules need runs in the background.</p>`;
  }

  function templatesPane() {
    if (!state.templates.length) {
      return `<div class="empty-state"><div class="empty-art">${icon('sparkles')}</div><h4>No templates available</h4>
        <p>Templates use actions from other parts of the app. Turn those parts on in <b>Settings &gt; Performance</b> to see their templates.</p></div>`;
    }
    return `<div class="auto-templates">${state.templates.map((t) => `
      <div class="card auto-template">
        <div class="card-body">
          <div class="auto-template-head"><div class="list-icon">${icon(MK.hasIcon(t.icon) ? t.icon : 'lightning')}</div><strong>${esc(t.title)}</strong></div>
          <p class="hint">${esc(t.description)}</p>
          ${t.todo ? `<p class="hint auto-todo">${icon('info')}${esc(t.todo)}</p>` : ''}
          <button type="button" class="btn btn-sm" data-act="template" data-id="${esc(t.id)}">${icon('plus')}Use this</button>
        </div>
      </div>`).join('')}</div>`;
  }

  function historyPane() {
    if (!history.length) {
      return `<div class="empty-state"><div class="empty-art">${icon('history')}</div><h4>Nothing has run yet</h4>
        <p>Each time a rule runs you see it here: when, why, what each action did and how long it took. The last 200 runs are kept.</p></div>`;
    }
    const rows = history.slice().reverse().map((r) => {
      const cls = r.status === 'ok' ? 'ok' : r.status === 'disabled' ? 'warn' : 'bad';
      const word = r.status === 'ok' ? 'OK' : r.status === 'disabled' ? 'Turned off' : 'Failed';
      const open = expanded.has(r.seq);
      const steps = (r.steps || []).map((s, i) => `
        <li class="auto-step-${esc(s.status)}">${icon(s.status === 'ok' ? 'check-circle' : s.status === 'skipped' ? 'arrow-right' : 'x-circle')}
          <span>${i + 1}. ${esc(s.label)}</span>${s.message ? `<em>${esc(s.message)}</em>` : ''}<small>${s.status === 'skipped' ? 'skipped' : esc(duration(s.ms))}</small></li>`).join('');
      return `
        <tr class="auto-run" data-seq="${r.seq}">
          <td class="muted auto-nowrap">${esc(dateTime(r.time))}</td>
          <td><strong>${esc(r.ruleName)}</strong></td>
          <td class="muted">${esc(r.reason)}</td>
          <td><span class="badge ${cls}">${word}</span>${r.steps && r.steps.length ? `<button type="button" class="btn btn-quiet btn-sm" data-act="steps" aria-expanded="${open}">${r.steps.length} ${r.steps.length === 1 ? 'action' : 'actions'}${icon(open ? 'chevron-down' : 'chevron-right')}</button>` : ''}</td>
          <td class="num muted">${esc(duration(r.ms || 0))}</td>
        </tr>
        ${open || (r.message && !(r.steps || []).length) ? `<tr class="auto-run-detail"><td></td><td colspan="4">${r.message && !(r.steps || []).length ? `<div class="status-line ${cls === 'warn' ? 'warn' : 'err'}">${esc(r.message)}</div>` : ''}${open ? `<ul class="auto-step-list">${steps}</ul>` : ''}</td></tr>` : ''}`;
    }).join('');
    return `
      <div class="row-between auto-gap">
        <p class="hint">${history.length} of the last 200 runs, newest first.</p>
        <button type="button" class="btn btn-sm danger" data-act="clearHistory">${icon('trash')}Clear history</button>
      </div>
      <div class="table-wrap"><table class="table auto-history">
        <thead><tr><th>Time</th><th>Rule</th><th>Why</th><th>Result</th><th class="num">Took</th></tr></thead>
        <tbody>${rows}</tbody></table></div>`;
  }

  function settingsPane() {
    const s = state.settings;
    const loc = state.location || {};
    const sun = loc.sun ? `Next sunrise ${clock(loc.sun.sunrise)}, next sunset ${clock(loc.sun.sunset)}.` : '';
    const source = loc.source === 'own' ? 'Using the location below.' : loc.source === 'displays' ? 'Using the location from the Displays tab.' : 'No location yet: sunrise and sunset rules cannot run.';
    return `
      <div class="card"><div class="card-head"><div class="card-title"><div class="card-icon">${icon('sliders')}</div><div><h3>Safety limits</h3><p>Stop a rule that runs away, and an action that hangs.</p></div></div></div>
        <div class="card-body">
          <div class="setting-row"><div><strong>Turn a rule off when it runs too often</strong><span>More than this many runs in one minute turns the rule off and tells you.</span></div>
            <input class="text-input auto-num" type="number" min="2" max="120" data-set="maxRunsPerMinute" value="${Number(s.maxRunsPerMinute) || 12}" aria-label="Runs per minute"></div>
          <div class="setting-row"><div><strong>Give up on an action after (seconds)</strong><span>An action that takes longer counts as failed. The next action still runs.</span></div>
            <input class="text-input auto-num" type="number" min="2" max="600" data-set="stepTimeoutSeconds" value="${Number(s.stepTimeoutSeconds) || 30}" aria-label="Seconds"></div>
          <div class="setting-row"><div><strong>Rules that call each other</strong><span>A chain of rules stops after ${Number(state.limits.depth) || 5} levels, so rule A and rule B cannot run each other forever.</span></div><span class="badge">Always on</span></div>
        </div></div>
      <div class="card auto-gap-top"><div class="card-head"><div class="card-title"><div class="card-icon">${icon('sun')}</div><div><h3>Location for sunrise and sunset</h3><p>${esc(source)} ${esc(sun)}</p></div></div></div>
        <div class="card-body">
          <div class="auto-loc">
            <label class="field"><span>Latitude</span><input class="text-input" type="number" step="0.01" min="-90" max="90" data-loc="latitude" value="${s.latitude ?? ''}" placeholder="${loc.source === 'displays' ? loc.latitude : '52.37'}"></label>
            <label class="field"><span>Longitude</span><input class="text-input" type="number" step="0.01" min="-180" max="180" data-loc="longitude" value="${s.longitude ?? ''}" placeholder="${loc.source === 'displays' ? loc.longitude : '4.90'}"></label>
            <button type="button" class="btn" data-act="saveLocation">Save location</button>
            <button type="button" class="btn btn-quiet" data-act="clearLocation" ${s.latitude == null ? 'disabled' : ''}>Clear</button>
          </div>
          <p class="hint auto-gap-top">Positive latitude is north, positive longitude is east. Leave both empty to use the location from the Displays tab.</p>
        </div></div>`;
  }

  /* ---------- dialogs ---------- */

  function openDialog(html, cls) {
    const el = document.createElement('div');
    el.className = 'overlay auto-overlay';
    el.innerHTML = `<div class="modal-card ${cls || ''}" role="dialog" aria-modal="true">${html}</div>`;
    document.body.appendChild(el);
    MK.hydrate(el);
    el.addEventListener('mousedown', (e) => { if (e.target === el) el.dataset.down = '1'; else delete el.dataset.down; });
    el.addEventListener('mouseup', (e) => { if (e.target === el && el.dataset.down) closeDialog(el); });
    el.addEventListener('click', (e) => { if (e.target.closest('[data-close]')) closeDialog(el); });
    dialogs.push(el);
    const focus = el.querySelector('[autofocus]') || el.querySelector('input, button, select, textarea');
    if (focus) setTimeout(() => focus.focus(), 30);
    return el;
  }
  function closeDialog(el) {
    el = el || dialogs[dialogs.length - 1];
    if (!el) return;
    dialogs = dialogs.filter((d) => d !== el);
    if (editor && editor.el === el) editor = null;
    el.remove();
  }
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && dialogs.length) { e.stopPropagation(); closeDialog(); }
  }, true);

  function confirmDialog(title, text, okLabel, onOk) {
    const el = openDialog(`
      <div class="modal-head"><h3>${esc(title)}</h3></div>
      <div class="modal-body"><p class="auto-confirm-text">${esc(text)}</p></div>
      <div class="modal-foot"><span></span><div class="modal-foot-right"><button type="button" class="btn" data-close>Cancel</button><button type="button" class="btn btn-danger-solid" data-ok autofocus>${esc(okLabel)}</button></div></div>`, 'auto-small');
    el.querySelector('[data-ok]').addEventListener('click', () => { closeDialog(el); onOk(); });
  }

  /* ---------- editor ---------- */

  function blankRule() {
    return { id: '', name: '', enabled: true, trigger: { type: 'app.start', target: '', label: '', kind: '', time: '', days: [], minutes: 0, percent: 0, offset: 0 },
      match: 'all', conditions: [], steps: [], stepDelaySeconds: 0, cooldownSeconds: 0, stopOnError: false };
  }
  function fillRule(rule) {
    const r = Object.assign(blankRule(), clone(rule));
    r.trigger = Object.assign(blankRule().trigger, r.trigger || {});
    r.trigger.days = r.trigger.days || [];
    r.conditions = (r.conditions || []).map((c) => Object.assign({ type: '', target: '', label: '', from: '', to: '', days: [] }, c));
    r.steps = (r.steps || []).map((s) => Object.assign({ type: '', target: '', label: '' }, s));
    return r;
  }

  function openEditor(rule, opts) {
    opts = opts || {};
    const isNew = !rule || !rule.id;
    const r = fillRule(rule || blankRule());
    const el = openDialog(`
      <div class="modal-head">
        <div class="auto-ed-name">
          <input class="text-input" data-f="name" maxlength="80" placeholder="Name this rule, e.g. Evening gaming" aria-label="Rule name" autofocus>
          <label class="auto-ed-on"><span class="switch"><input type="checkbox" data-f="enabled"><span class="slider"></span></span><span data-on-text></span></label>
        </div>
        <button type="button" class="icon-btn ghost" data-close aria-label="Close">${icon('x')}</button>
      </div>
      <div class="modal-body auto-ed-body">
        ${opts.todo ? `<div class="notice">${icon('info')}<div><b>From a template.</b> ${esc(opts.todo)}</div></div>` : ''}
        <div class="auto-summary" data-summary aria-live="polite"></div>
        <div class="auto-cols">
          <section class="auto-col" data-col="when"><header><span class="auto-col-tag">When</span><p>What starts the rule</p></header><div data-when></div></section>
          <section class="auto-col" data-col="if"><header><span class="auto-col-tag">Only if</span><p>Optional checks</p></header><div data-if></div></section>
          <section class="auto-col" data-col="do"><header><span class="auto-col-tag">Do</span><p>Actions, in order</p></header><div data-do></div></section>
        </div>
        <div class="auto-options">
          <label class="field"><span>Do not run again for (seconds)</span><input class="text-input" type="number" min="0" max="86400" data-f="cooldownSeconds"></label>
          <label class="field"><span>Pause between actions (seconds)</span><input class="text-input" type="number" min="0" max="3600" step="0.5" data-f="stepDelaySeconds"></label>
          <label class="auto-check"><input type="checkbox" data-f="stopOnError"><span>Stop at the first action that fails</span></label>
        </div>
      </div>
      <div class="modal-foot">
        <div class="status-line err" data-error role="alert"></div>
        <div class="modal-foot-right"><button type="button" class="btn" data-close>Cancel</button><button type="button" class="btn btn-primary" data-save>${icon('check')}${isNew ? 'Create rule' : 'Save'}</button></div>
      </div>`, 'auto-editor');
    editor = { rule: r, isNew, el };
    el.querySelector('[data-f="name"]').value = r.name;
    el.querySelector('[data-f="enabled"]').checked = r.enabled;
    el.querySelector('[data-f="cooldownSeconds"]').value = r.cooldownSeconds || 0;
    el.querySelector('[data-f="stepDelaySeconds"]').value = r.stepDelaySeconds || 0;
    el.querySelector('[data-f="stopOnError"]').checked = Boolean(r.stopOnError);
    el.addEventListener('input', onEditorInput);
    el.addEventListener('change', onEditorInput);
    el.addEventListener('click', onEditorClick);
    el.querySelector('[data-save]').addEventListener('click', saveEditor);
    renderEditor();
    pickers.parts = {};
    pickers.loaded = false;
    MK.send('automations.pickers', {});
  }

  function renderEditor() {
    if (!editor) return;
    const el = editor.el;
    el.querySelector('[data-when]').innerHTML = whenHtml(editor.rule.trigger);
    el.querySelector('[data-if]').innerHTML = ifHtml(editor.rule);
    el.querySelector('[data-do]').innerHTML = doHtml(editor.rule);
    MK.hydrate(el);
    renderSummary();
  }
  function renderSummary() {
    if (!editor) return;
    const el = editor.el;
    el.querySelector('[data-summary]').textContent = summary(editor.rule) + '.';
    el.querySelector('[data-on-text]').textContent = editor.rule.enabled ? 'On' : 'Off';
    el.querySelector('[data-error]').textContent = editor.error || '';
  }

  const options = (list, value) => list.map(([v, l]) => `<option value="${esc(v)}" ${v === value ? 'selected' : ''}>${esc(l)}</option>`).join('');
  function daysHtml(days, path, all) {
    return `<div class="auto-days" role="group" aria-label="Days">${DAY_ORDER.map((d) =>
      `<button type="button" class="auto-day ${days.includes(d) ? 'on' : ''}" data-day="${d}" data-path="${path}" aria-pressed="${days.includes(d)}">${DAYS[d]}</button>`).join('')}</div>
      ${all ? `<p class="hint">${days.length ? '' : 'No day chosen: every day.'}</p>` : ''}`;
  }
  function appField(path, target) {
    return `<label class="field"><span>App (the .exe name)</span>
      <div class="path-row"><input class="text-input" list="autoApps" data-path="${path}.target" value="${esc(target)}" placeholder="discord.exe">
      <button type="button" class="btn" data-browse="${path}">${icon('folder-open')}Browse</button></div></label>
      <p class="hint">Pick a running app from the list, type its name, or browse to the program.</p>`;
  }
  function deviceField(path, item, kinds, any) {
    const list = pickers.devices.filter((d) => kinds.includes(d.kind));
    const known = !item.target || list.some((d) => d.id === item.target);
    const label = (d) => `${d.name}${d.kind === 'mic' ? ' (microphone)' : d.kind === 'bluetooth' ? ' (Bluetooth)' : d.kind === 'usb' ? ` (${d.id.replace('VID_', '').replace('&PID_', ':')})` : ''}${d.connected || d.kind === 'usb' ? '' : ' \u2013 not connected'}`;
    return `<label class="field"><span>Device</span><select class="select" data-device="${path}">
      <option value="">${any || 'Choose a device\u2026'}</option>
      ${known ? '' : `<option value="${esc(item.target)}" selected>${esc(item.label || item.target)} \u2013 not found now</option>`}
      ${list.map((d) => `<option value="${esc(d.id)}" ${d.id === item.target ? 'selected' : ''}>${esc(label(d))}</option>`).join('')}
      </select></label>${pickers.loaded ? '' : '<p class="hint">Looking for devices\u2026</p>'}`;
  }

  function whenHtml(t) {
    const groups = TRIGGER_GROUPS.map(([g, items]) => `<optgroup label="${esc(g)}">${options(items, t.type)}</optgroup>`).join('');
    let extra = '';
    switch (t.type) {
      case 'app.start': case 'app.close': case 'app.focus':
        extra = appField('trigger', t.target); break;
      case 'game.on': case 'game.off':
        extra = state.gameMode ? '<p class="hint">Game mode is on the Games tab.</p>' : `<div class="notice warn">${icon('warning')}<div>The Games part of the app is not available, so this trigger will not happen.</div></div>`; break;
      case 'device.connect': case 'device.disconnect':
        extra = deviceField('trigger', t, ['audio', 'mic', 'bluetooth']) + '<p class="hint">For a Bluetooth headset, its audio entry reacts when sound is ready; its Bluetooth entry reacts when the link is made.</p>'; break;
      case 'usb.plug': case 'usb.unplug':
        extra = deviceField('trigger', t, ['usb'], 'Any USB device') + '<p class="hint">Plug the device in first to see it in the list.</p>'; break;
      case 'audio.default':
        extra = deviceField('trigger', t, ['audio'], 'Any headphones or headset'); break;
      case 'time.at':
        extra = `<label class="field"><span>Time</span><input class="text-input" type="time" data-path="trigger.time" value="${esc(t.time)}"></label>${daysHtml(t.days, 'trigger', true)}`; break;
      case 'time.every':
        extra = `<label class="field"><span>Every (minutes)</span><input class="text-input" type="number" min="1" max="1440" data-path="trigger.minutes" data-num value="${t.minutes || ''}" placeholder="30"></label>${daysHtml(t.days, 'trigger', true)}
          <p class="hint">Counting starts when the rule is saved or MultiKey starts.</p>`; break;
      case 'time.sunrise': case 'time.sunset':
        extra = `<label class="field"><span>Minutes before (-) or after (+)</span><input class="text-input" type="number" min="-720" max="720" data-path="trigger.offset" data-num value="${t.offset || 0}"></label>${daysHtml(t.days, 'trigger', true)}
          ${state.location.source ? `<p class="hint">${state.location.sun ? `Next: ${esc(clock(t.type === 'time.sunrise' ? state.location.sun.sunrise : state.location.sun.sunset))} (before the offset).` : ''}</p>`
            : `<div class="notice warn">${icon('warning')}<div>Set a location in <b>Automations &gt; Settings</b> (or on the Displays tab) first.</div></div>`}`; break;
      case 'power.batterybelow':
        extra = `<label class="field"><span>Below (percent)</span><input class="text-input" type="number" min="1" max="99" data-path="trigger.percent" data-num value="${t.percent || ''}" placeholder="20"></label><p class="hint">Runs once when the level drops below this while unplugged.</p>`; break;
      case 'net.wifi.connect': case 'net.wifi.leave':
        extra = `<label class="field"><span>Wi-Fi network name</span><input class="text-input" list="autoWifi" data-path="trigger.target" value="${esc(t.target)}" placeholder="Home Wi-Fi"></label>`; break;
      case 'idle.start':
        extra = `<label class="field"><span>Idle for (minutes)</span><input class="text-input" type="number" min="1" max="1440" data-path="trigger.minutes" data-num value="${t.minutes || ''}" placeholder="10"></label><p class="hint">Idle means no keyboard or mouse input.</p>`; break;
      case 'idle.end':
        extra = `<label class="field"><span>After being away at least (minutes)</span><input class="text-input" type="number" min="1" max="1440" data-path="trigger.minutes" data-num value="${t.minutes || 1}"></label>`; break;
      case 'manual':
        extra = '<p class="hint">This rule never starts by itself. Bind it to a macro key from the rules list, run it from the command palette, or let another rule run it.</p>'; break;
      case 'startup':
        extra = '<p class="hint">Runs a few seconds after MultiKey Dashboard starts.</p>'; break;
    }
    return `<label class="field"><span>Trigger</span><select class="select" data-path="trigger.type">${groups}</select></label>${extra}
      <datalist id="autoApps">${pickers.apps.map((a) => `<option value="${esc(a)}">`).join('')}</datalist>
      <datalist id="autoWifi">${pickers.wifi ? `<option value="${esc(pickers.wifi)}">` : ''}</datalist>`;
  }

  function ifHtml(rule) {
    const rows = rule.conditions.map((c, i) => {
      const path = `conditions.${i}`;
      let extra = '';
      switch (c.type) {
        case 'time.window':
          extra = `<div class="auto-pair"><label class="field"><span>From</span><input class="text-input" type="time" data-path="${path}.from" value="${esc(c.from)}"></label>
            <label class="field"><span>To</span><input class="text-input" type="time" data-path="${path}.to" value="${esc(c.to)}"></label></div>`; break;
        case 'weekday': extra = daysHtml(c.days, path, false); break;
        case 'app.running': case 'app.notrunning': extra = appField(path, c.target); break;
        case 'device.connected': extra = deviceField(path, c, ['audio', 'mic', 'bluetooth']); break;
        case 'net.wifi': extra = `<label class="field"><span>Wi-Fi network name</span><input class="text-input" list="autoWifi" data-path="${path}.target" value="${esc(c.target)}"></label>`; break;
      }
      return `<div class="auto-item">
        <div class="auto-item-head"><select class="select" data-path="${path}.type" aria-label="Condition">${options(CONDITIONS, c.type)}</select>
          <button type="button" class="icon-btn ghost danger" data-remove-cond="${i}" title="Remove this condition" aria-label="Remove condition">${icon('x')}</button></div>
        ${extra}</div>`;
    }).join('');
    const match = rule.conditions.length > 1 ? `<div class="segmented auto-match" role="group" aria-label="How to combine">
      <button type="button" data-match="all" class="${rule.match !== 'any' ? 'active' : ''}">All must be true</button>
      <button type="button" data-match="any" class="${rule.match === 'any' ? 'active' : ''}">Any one is enough</button></div>` : '';
    return `${match}${rows || `<div class="auto-none">${icon('check-circle')}<span>No conditions: the rule runs every time the trigger happens.</span></div>`}
      <button type="button" class="btn btn-sm auto-add" data-add-cond>${icon('plus')}Add a condition</button>`;
  }

  function stepFields(s, i) {
    const path = `steps.${i}`;
    const others = state.rules.filter((r) => !editor || r.id !== editor.rule.id).map((r) => [r.id, r.name]);
    switch (s.type) {
      case 'auto.notify': return `<input class="text-input" data-path="${path}.target" value="${esc(s.target)}" placeholder="Text to show" aria-label="Notification text" maxlength="300">`;
      case 'auto.wait': return `<div class="auto-inline"><input class="text-input auto-num" type="number" min="0" max="3600" step="0.5" data-path="${path}.target" value="${esc(s.target)}" aria-label="Seconds"><span>seconds</span></div>`;
      case 'auto.open': return `<div class="path-row"><input class="text-input" data-path="${path}.target" value="${esc(s.target)}" placeholder="https://\u2026, a file or a program" aria-label="What to open">
        <button type="button" class="btn" data-browse="${path}">${icon('folder-open')}Browse</button></div>`;
      case 'auto.runrule': case 'auto.enable': case 'auto.disable':
        return others.length ? `<select class="select" data-path="${path}.target" aria-label="Rule"><option value="">Choose a rule\u2026</option>${options(others, s.target)}</select>`
          : '<p class="hint">There is no other rule yet.</p>';
      case 'auto.setoutput': {
        const outs = pickers.devices.filter((d) => d.kind === 'audio').map((d) => [d.id, d.name]);
        if (s.target && !outs.some((o) => o[0] === s.target)) outs.unshift([s.target, 'A device that is not here now']);
        return `<select class="select" data-path="${path}.target" aria-label="Output device"><option value="">The audio device that started the rule</option>${options(outs, s.target)}</select>`;
      }
      case 'media': return `<select class="select" data-path="${path}.target" aria-label="Media key">${options(MEDIA, s.target)}</select>`;
      case 'shortcut': return `<input class="text-input" data-path="${path}.target" value="${esc(s.target)}" placeholder="Ctrl+Shift+M" aria-label="Key combination"><p class="hint">Keys joined with +, like Ctrl+Alt+F9 or Win+D.</p>`;
      default: {
        const a = findAction(s);
        if (a && a.matchAnyTarget) {
          return `<input class="text-input" data-path="${path}.target" value="${esc(s.target)}" placeholder="${esc(a.description || 'Target')}" aria-label="Target">${a.description ? `<p class="hint">${esc(a.description)}</p>` : ''}`;
        }
        if (!a && state.actionTypes && !state.actionTypes.includes(s.type)) return `<div class="status-line warn">${icon('warning')}This action is not available now.</div>`;
        return a && a.description ? `<p class="hint">${esc(a.description)}</p>` : '';
      }
    }
  }
  function stepIcon(s) {
    const b = BUILTINS.find((x) => x.type === s.type);
    if (b) return b.icon;
    if (s.type === 'media') return 'play-pause';
    if (s.type === 'shortcut') return 'keyboard';
    const a = findAction(s);
    return a && a.icon && MK.hasIcon(a.icon) ? a.icon : 'lightning';
  }
  function doHtml(rule) {
    const n = rule.steps.length;
    const rows = rule.steps.map((s, i) => `
      <div class="auto-item auto-step">
        <div class="auto-item-head">
          <span class="auto-step-no">${i + 1}</span><span class="auto-step-ic">${icon(MK.hasIcon(stepIcon(s)) ? stepIcon(s) : 'lightning')}</span>
          <strong data-step-title="${i}">${esc(stepText(s))}</strong>
          <button type="button" class="icon-btn ghost" data-move="${i}" data-dir="-1" ${i === 0 ? 'disabled' : ''} title="Move up" aria-label="Move up">${icon('arrow-up')}</button>
          <button type="button" class="icon-btn ghost" data-move="${i}" data-dir="1" ${i === n - 1 ? 'disabled' : ''} title="Move down" aria-label="Move down">${icon('arrow-down')}</button>
          <button type="button" class="icon-btn ghost danger" data-remove-step="${i}" title="Remove this action" aria-label="Remove action">${icon('x')}</button>
        </div>
        ${stepFields(s, i)}
      </div>`).join(`<div class="auto-then">${icon('arrow-down')}then</div>`);
    return `${rows || `<div class="auto-none">${icon('lightning')}<span>No actions yet. Add what should happen.</span></div>`}
      <button type="button" class="btn btn-sm btn-primary auto-add" data-add-step>${icon('plus')}Add an action</button>`;
  }

  function setPath(obj, path, value) {
    const parts = path.split('.');
    let o = obj;
    for (let i = 0; i < parts.length - 1; i++) o = o[parts[i]];
    o[parts[parts.length - 1]] = value;
  }
  function getPath(obj, path) {
    return path.split('.').reduce((o, k) => (o == null ? o : o[k]), obj);
  }

  function onEditorInput(e) {
    if (!editor) return;
    const t = e.target;
    const r = editor.rule;
    editor.error = '';
    if (t.dataset.f) {
      const f = t.dataset.f;
      if (f === 'name') r.name = t.value;
      else if (f === 'enabled') r.enabled = t.checked;
      else if (f === 'stopOnError') r.stopOnError = t.checked;
      else r[f] = Math.max(0, Number(t.value) || 0);
      renderSummary();
      return;
    }
    if (t.dataset.device) {
      const item = getPath(r, t.dataset.device);
      const d = pickers.devices.find((x) => x.id === t.value);
      item.target = t.value;
      item.label = d ? d.name : '';
      if ('kind' in item) item.kind = d ? (d.kind === 'mic' ? 'audio' : d.kind) : item.kind;
      renderSummary();
      return;
    }
    if (!t.dataset.path) return;
    const path = t.dataset.path;
    const value = 'num' in t.dataset ? (Number(t.value) || 0) : t.value;
    setPath(r, path, value);
    if (/\.target$/.test(path)) {
      const item = getPath(r, path.replace(/\.target$/, ''));
      if (item && 'label' in item && !/^steps\./.test(path)) item.label = '';
    }
    if (path === 'trigger.type') {
      // A new kind of trigger: its old target means nothing.
      Object.assign(r.trigger, { target: '', label: '', kind: '', time: value === 'time.at' ? '09:00' : '', minutes: value === 'time.every' ? 30 : value === 'idle.start' ? 10 : value === 'idle.end' ? 1 : 0, percent: value === 'power.batterybelow' ? 20 : 0, offset: 0, days: [] });
      if (e.type === 'change') renderEditor();
      return;
    }
    if (/^conditions\.\d+\.type$/.test(path)) {
      const c = getPath(r, path.replace(/\.type$/, ''));
      Object.assign(c, { target: '', label: '', from: value === 'time.window' ? '18:00' : '', to: value === 'time.window' ? '23:00' : '', days: value === 'weekday' ? [1, 2, 3, 4, 5] : [] });
      if (e.type === 'change') renderEditor();
      return;
    }
    const step = path.match(/^steps\.(\d+)\.target$/);
    if (step) {
      const title = editor.el.querySelector(`[data-step-title="${step[1]}"]`);
      if (title) title.textContent = stepText(r.steps[Number(step[1])]);
    }
    renderSummary();
  }

  function onEditorClick(e) {
    if (!editor) return;
    const r = editor.rule;
    const b = e.target.closest('button');
    if (!b || !editor.el.contains(b)) return;
    if (b.dataset.day !== undefined) {
      const item = getPath(r, b.dataset.path);
      const d = Number(b.dataset.day);
      item.days = item.days.includes(d) ? item.days.filter((x) => x !== d) : item.days.concat(d).sort();
    } else if (b.dataset.match) {
      r.match = b.dataset.match;
    } else if ('addCond' in b.dataset) {
      if (r.conditions.length >= (state.limits.conditions || 20)) return;
      r.conditions.push({ type: 'time.window', target: '', label: '', from: '18:00', to: '23:00', days: [] });
    } else if (b.dataset.removeCond !== undefined) {
      r.conditions.splice(Number(b.dataset.removeCond), 1);
    } else if ('addStep' in b.dataset) {
      if (r.steps.length >= (state.limits.steps || 30)) { MK.toast(`A rule can have at most ${state.limits.steps || 30} actions.`, 'error'); return; }
      openPicker();
      return;
    } else if (b.dataset.removeStep !== undefined) {
      r.steps.splice(Number(b.dataset.removeStep), 1);
    } else if (b.dataset.move !== undefined) {
      const i = Number(b.dataset.move);
      const j = i + Number(b.dataset.dir);
      if (j < 0 || j >= r.steps.length) return;
      [r.steps[i], r.steps[j]] = [r.steps[j], r.steps[i]];
    } else if (b.dataset.browse) {
      editor.browse = b.dataset.browse;
      MK.send('automations.browse', { for: /^steps\./.test(b.dataset.browse) ? 'open' : 'app' });
      return;
    } else {
      return;
    }
    editor.error = '';
    renderEditor();
  }

  function saveEditor() {
    if (!editor) return;
    const r = clone(editor.rule);
    r.name = String(r.name || '').trim();
    // Labels for the history. Rule steps keep none: the host shows the rule's current name.
    r.steps.forEach((s) => { s.label = /^auto\.(runrule|enable|disable)$/.test(s.type) ? '' : stepText(s); });
    if (!r.name) { editor.error = 'Give the rule a name.'; renderSummary(); editor.el.querySelector('[data-f="name"]').focus(); return; }
    editor.saving = true;
    editor.el.querySelector('[data-save]').disabled = true;
    MK.send('automations.save', r);
  }

  /* ---------- action picker ---------- */

  function openPicker() {
    const groups = [];
    const builtins = BUILTINS.filter((b) => b.type !== 'auto.setoutput' || state.canSetOutput)
      .filter((b) => !/runrule|enable|disable/.test(b.type) || state.rules.some((r) => !editor || r.id !== editor.rule.id));
    groups.push(['Basics', builtins.map((b) => ({ type: b.type, target: '', label: b.label, icon: b.icon, description: b.description }))]);
    groups.push(['Keys', [
      { type: 'media', target: 'playpause', label: 'Media or volume key', icon: 'play-pause', description: 'Play / Pause, next, previous, volume, mute' },
      { type: 'shortcut', target: '', label: 'Press a key combination', icon: 'keyboard', description: 'Sends keys such as Ctrl+Shift+M' }
    ]]);
    const byGroup = {};
    moduleActions().forEach((a) => {
      // Actions that need a target typed in are offered too; the editor asks for it.
      if (a.hidden && !a.matchAnyTarget) return;
      (byGroup[a.group || 'Other'] = byGroup[a.group || 'Other'] || []).push(a);
    });
    Object.keys(byGroup).sort().forEach((g) => groups.push([g, byGroup[g]]));

    const el = openDialog(`
      <div class="modal-head"><div><h3>Add an action</h3><p class="section-sub">Every action a macro key can do, plus a few made for rules.</p></div>
        <button type="button" class="icon-btn ghost" data-close aria-label="Close">${icon('x')}</button></div>
      <div class="modal-body">
        <input class="text-input" type="search" placeholder="Search actions\u2026" data-q aria-label="Search actions" autofocus>
        <div data-list></div>
      </div>`, 'auto-picker');
    const list = el.querySelector('[data-list]');
    const flat = [];
    function draw(q) {
      flat.length = 0;
      q = q.trim().toLowerCase();
      const html = groups.map(([g, items]) => {
        const hits = items.filter((a) => !q || `${a.label} ${g} ${a.description || ''}`.toLowerCase().includes(q));
        if (!hits.length) return '';
        return `<div class="auto-pick-group"><h5>${esc(g)}</h5><div class="auto-pick-grid">${hits.map((a) => {
          flat.push(a);
          return `<button type="button" class="auto-pick" data-i="${flat.length - 1}" title="${esc(a.description || a.label)}">${icon(a.icon && MK.hasIcon(a.icon) ? a.icon : 'lightning')}<span>${esc(a.label)}</span></button>`;
        }).join('')}</div></div>`;
      }).join('');
      list.innerHTML = html || `<div class="empty-state small"><div class="empty-art">${icon('search')}</div><h4>No action matches</h4><p>Try another word.</p></div>`;
    }
    draw('');
    el.querySelector('[data-q]').addEventListener('input', (e) => draw(e.target.value));
    list.addEventListener('click', (e) => {
      const b = e.target.closest('.auto-pick');
      if (!b || !editor) return;
      const a = flat[Number(b.dataset.i)];
      const step = { type: a.type, target: a.matchAnyTarget ? '' : (a.target || ''), label: '' };
      if (a.type === 'auto.wait') step.target = '5';
      editor.rule.steps.push(step);
      closeDialog(el);
      editor.error = '';
      renderEditor();
      const fields = editor.el.querySelectorAll('.auto-step');
      const last = fields[fields.length - 1];
      const input = last && last.querySelector('input, select');
      if (input) input.focus();
      if (last) last.scrollIntoView({ block: 'nearest' });
    });
  }

  /* ---------- test, import, export ---------- */

  function showExplain(x) {
    if (!x) { MK.toast('This rule no longer exists.', 'error'); return; }
    const rule = state.rules.find((r) => r.id === x.ruleId);
    const would = x.conditionsPass && x.steps.every((s) => s.ok);
    const mark = (ok) => icon(ok ? 'check-circle' : 'x-circle');
    openDialog(`
      <div class="modal-head"><div><h3>Test: ${esc(x.ruleName)}</h3><p class="section-sub">Nothing was run. This is what would happen if the trigger fired now.</p></div>
        <button type="button" class="icon-btn ghost" data-close aria-label="Close">${icon('x')}</button></div>
      <div class="modal-body">
        <div class="notice ${x.conditionsPass ? '' : 'warn'}">${icon(x.conditionsPass ? 'check-circle' : 'warning')}<div><b>${x.conditionsPass ? (would ? 'The actions would run.' : 'The rule would run, but an action is not available.') : 'The actions would not run: the conditions are not met now.'}</b>
          ${x.enabled ? '' : ' The rule is turned off, so its trigger is ignored.'}${state.settings.paused ? ' Automations are paused.' : ''} ${esc(x.cooldown || '')}</div></div>
        <div><h5 class="auto-h5">When</h5><p class="auto-line">${icon(triggerIcon(rule ? rule.trigger.type : ''))}${esc(rule ? triggerText(rule.trigger) : '')}</p></div>
        <div><h5 class="auto-h5">Only if ${x.conditions.length > 1 ? `(${x.match === 'any' ? 'any one' : 'all'})` : ''}</h5>
          ${x.conditions.length ? `<ul class="auto-step-list">${x.conditions.map((c) => `<li class="auto-step-${c.ok ? 'ok' : 'error'}">${mark(c.ok)}<span>${esc(c.text)}</span><small>${c.ok ? 'true now' : 'false now'}</small></li>`).join('')}</ul>` : '<p class="hint">No conditions.</p>'}</div>
        <div><h5 class="auto-h5">Do</h5><ul class="auto-step-list">${x.steps.map((s, i) => `<li class="auto-step-${s.ok ? 'ok' : 'error'}">${mark(s.ok)}<span>${i + 1}. ${esc(s.text)}</span>${s.note ? `<em>${esc(s.note)}</em>` : ''}</li>`).join('')}</ul></div>
      </div>
      <div class="modal-foot"><span></span><div class="modal-foot-right"><button type="button" class="btn" data-close>Close</button>
        <button type="button" class="btn btn-primary" data-run>${icon('play')}Run now</button></div></div>`, 'auto-medium')
      .querySelector('[data-run]').addEventListener('click', (e) => { MK.send('automations.run', { id: x.ruleId }); closeDialog(e.target.closest('.overlay')); });
  }

  function showExport(json) {
    const el = openDialog(`
      <div class="modal-head"><div><h3>Export rules</h3><p class="section-sub">Save this as a file, or copy it. Imported rules always arrive turned off.</p></div>
        <button type="button" class="icon-btn ghost" data-close aria-label="Close">${icon('x')}</button></div>
      <div class="modal-body"><textarea class="input auto-json" readonly spellcheck="false" aria-label="Rules as JSON"></textarea></div>
      <div class="modal-foot"><span></span><div class="modal-foot-right"><button type="button" class="btn" data-copy>${icon('copy')}Copy</button>
        <button type="button" class="btn btn-primary" data-file>${icon('download')}Save to a file</button></div></div>`, 'auto-medium');
    el.querySelector('textarea').value = json;
    el.querySelector('[data-copy]').addEventListener('click', () => {
      navigator.clipboard.writeText(json).then(() => MK.toast('Copied.', 'success'), () => MK.toast('Could not copy. Select the text and press Ctrl+C.', 'error'));
    });
    el.querySelector('[data-file]').addEventListener('click', () => MK.send('automations.exportFile', {}));
  }

  let importDialog = null;
  function showImport() {
    const el = openDialog(`
      <div class="modal-head"><div><h3>Import rules</h3><p class="section-sub">Paste exported rules or choose a file. Every rule is checked, and arrives turned off.</p></div>
        <button type="button" class="icon-btn ghost" data-close aria-label="Close">${icon('x')}</button></div>
      <div class="modal-body">
        <textarea class="input auto-json" spellcheck="false" placeholder='{ "format": "multikey-automations", "rules": [ \u2026 ] }' aria-label="Rules as JSON" autofocus></textarea>
        <div data-result></div>
      </div>
      <div class="modal-foot"><div><input type="file" accept=".json,application/json" hidden data-file><button type="button" class="btn" data-choose>${icon('folder-open')}Choose a file</button></div>
        <div class="modal-foot-right"><button type="button" class="btn" data-close>Close</button><button type="button" class="btn btn-primary" data-go>${icon('upload')}Import</button></div></div>`, 'auto-medium');
    importDialog = el;
    const area = el.querySelector('textarea');
    const file = el.querySelector('[data-file]');
    el.querySelector('[data-choose]').addEventListener('click', () => file.click());
    file.addEventListener('change', () => {
      const f = file.files && file.files[0];
      if (!f) return;
      if (f.size > 1024 * 1024) { MK.toast('The file is too large (1 MB at most).', 'error'); return; }
      f.text().then((text) => { area.value = text; });
    });
    el.querySelector('[data-go]').addEventListener('click', () => {
      if (!area.value.trim()) { el.querySelector('[data-result]').innerHTML = `<div class="notice warn">${icon('warning')}<div>Paste the rules or choose a file first.</div></div>`; MK.hydrate(el); return; }
      MK.send('automations.import', { json: area.value });
    });
  }

  /* ---------- events from the page ---------- */

  function onClick(e) {
    const b = e.target.closest('[data-act], [data-tab]');
    if (!b || !root.contains(b)) return;
    if (b.dataset.tab) {
      tab = b.dataset.tab;
      if (tab === 'history') MK.send('automations.history', {});
      render();
      return;
    }
    const row = b.closest('[data-id]');
    const id = row ? row.dataset.id : null;
    const rule = id ? state.rules.find((r) => r.id === id) : null;
    switch (b.dataset.act) {
      case 'new': openEditor(null); break;
      case 'templates': tab = 'templates'; render(); break;
      case 'edit': if (rule) openEditor(rule); break;
      case 'run': if (rule) { MK.send('automations.run', { id }); MK.toast(`Running "${rule.name}"\u2026`, 'info'); } break;
      case 'test': if (rule) MK.send('automations.test', { id }); break;
      case 'bind': if (rule) MK.bindKey({ type: 'automations.run', target: id, label: 'Run: ' + rule.name, name: rule.name }); break;
      case 'duplicate': if (rule) { const copy = clone(rule); copy.id = ''; copy.name = (rule.name + ' (copy)').slice(0, 80); copy.enabled = false; openEditor(copy); } break;
      case 'delete': if (rule) confirmDialog('Delete this rule?', `"${rule.name}" will be removed. Its history stays.`, 'Delete', () => MK.send('automations.delete', { id })); break;
      case 'template': {
        const t = state.templates.find((x) => x.id === b.dataset.id);
        if (t) openEditor(Object.assign(clone(t.rule), { id: '', enabled: true }), { todo: t.todo || 'Check the rule, then create it.' });
        break;
      }
      case 'pause': MK.send('automations.pause', { paused: !state.settings.paused }); break;
      case 'export': MK.send('automations.export', {}); break;
      case 'import': showImport(); break;
      case 'clearHistory': confirmDialog('Clear the history?', 'The list of past runs will be emptied. Your rules stay.', 'Clear', () => MK.send('automations.clearHistory', {})); break;
      case 'steps': {
        const seq = Number(b.closest('[data-seq]').dataset.seq);
        if (expanded.has(seq)) expanded.delete(seq); else expanded.add(seq);
        render();
        break;
      }
      case 'saveLocation': {
        const lat = parseFloat($('[data-loc="latitude"]').value);
        const lon = parseFloat($('[data-loc="longitude"]').value);
        if (!(lat >= -90 && lat <= 90) || !(lon >= -180 && lon <= 180)) { MK.toast('Enter a latitude from -90 to 90 and a longitude from -180 to 180.', 'error'); return; }
        MK.send('automations.settings', { latitude: lat, longitude: lon });
        MK.toast('Location saved.', 'success');
        break;
      }
      case 'clearLocation': MK.send('automations.settings', { latitude: null, longitude: null }); break;
    }
  }

  function onChange(e) {
    const t = e.target;
    if (t.dataset.act === 'toggle') {
      const row = t.closest('[data-id]');
      if (row) MK.send('automations.enable', { id: row.dataset.id, enabled: t.checked });
    } else if (t.dataset.set) {
      const min = Number(t.min), max = Number(t.max);
      const v = Math.min(max, Math.max(min, Math.round(Number(t.value) || min)));
      t.value = v;
      MK.send('automations.settings', { [t.dataset.set]: v });
    }
  }

  /* ---------- palette and macro-key actions ---------- */

  let lastActionKey = '';
  function publish() {
    const key = JSON.stringify([state.rules.map((r) => [r.id, r.name, r.enabled]), state.test]);
    if (key === lastActionKey) return;
    lastActionKey = key;

    MK.unregisterActions('automations.run');
    const actions = state.rules.map((r) => ({ type: 'automations.run', target: r.id, label: 'Run: ' + r.name, icon: 'lightning', group: 'Automations', description: 'Run this rule (if its conditions pass)' }));
    actions.push({ type: 'automations.pause', target: 'toggle', label: 'Pause or resume automations', icon: 'pause', group: 'Automations' });
    actions.push({ type: 'automations.toggle', target: '*', label: 'Turn a rule on or off', icon: 'lightning', group: 'Automations', matchAnyTarget: true, hidden: true, description: 'Target: the rule\'s name' });
    if (state.test) actions.push({ type: 'automations.test', target: 'ping', label: 'Test action (records a call)', icon: 'list-checks', group: 'Automations', description: 'Only in test copies' });
    MK.registerActions(actions);

    if (MK.unregisterSearch) MK.unregisterSearch('automations.rule.*');
    if (MK.registerSearch) {
      MK.registerSearch([{ id: 'automations.new', title: 'New rule', subtitle: 'Automations', keywords: 'automation when do trigger schedule', icon: 'plus', section: 'Automations', command: true,
        run: () => MK.openView('automations').then(() => openEditor(null)) }].concat(state.rules.map((r) => ({
        id: 'automations.rule.' + r.id, title: r.name, subtitle: 'Automation \u00b7 ' + (r.enabled ? 'on' : 'off'), keywords: 'rule automation ' + summary(r), icon: triggerIcon(r.trigger.type), section: 'Automations',
        run: () => MK.openView('automations').then(() => { const live = state.rules.find((x) => x.id === r.id); if (live) openEditor(live); }),
        actions: [{ label: 'Run now', icon: 'play', run: () => MK.send('automations.run', { id: r.id }) },
          { label: r.enabled ? 'Turn off' : 'Turn on', icon: 'power', run: () => MK.send('automations.enable', { id: r.id, enabled: !r.enabled }) }]
      }))));
    }
  }

  /* ---------- host messages ---------- */

  MK.on('automations.state', (p) => {
    state = Object.assign({ loaded: true }, p, { loaded: true });
    state.rules = state.rules || [];
    state.status = state.status || {};
    state.settings = state.settings || {};
    state.templates = state.templates || [];
    state.watchers = state.watchers || [];
    state.location = state.location || {};
    state.limits = state.limits || {};
    publish();
    // Typing in Settings must not be interrupted by a status refresh.
    if (!(tab === 'settings' && root && root.contains(document.activeElement) && document.activeElement.tagName === 'INPUT')) render();
  });
  MK.on('automations.history', (p) => { history = (p && p.runs) || []; if (tab === 'history') render(); });
  MK.on('automations.ran', (r) => {
    if (!r) return;
    history.push(r);
    if (history.length > 200) history = history.slice(-200);
    if (tab === 'history') render();
  });
  MK.on('automations.saved', (p) => {
    if (!editor) return;
    editor.saving = false;
    const save = editor.el.querySelector('[data-save]');
    if (save) save.disabled = false;
    if (p && p.ok) {
      const wasNew = editor.isNew;
      closeDialog(editor.el);
      MK.toast(wasNew ? 'Rule created.' : 'Rule saved.', 'success');
      tab = 'rules';
      render();
    } else {
      editor.error = (p && p.error) || 'The rule could not be saved.';
      renderSummary();
    }
  });
  MK.on('automations.pickers', (p) => {
    // The lists arrive one by one: apps, audio, bluetooth, usb.
    if (!p || !p.part) return;
    const d = p.data || {};
    if (p.part === 'apps') { pickers.apps = d.apps || []; pickers.wifi = d.wifi || ''; }
    else {
      const kinds = p.part === 'audio' ? ['audio', 'mic'] : [p.part];
      pickers.devices = pickers.devices.filter((x) => !kinds.includes(x.kind)).concat(d.devices || []);
    }
    pickers.parts = Object.assign({}, pickers.parts, { [p.part]: p.ms || 0 });
    pickers.loaded = ['apps', 'audio', 'bluetooth', 'usb'].every((k) => k in pickers.parts);
    if (!editor) return;
    // Refresh the lists without losing what is being typed.
    const active = document.activeElement;
    const typing = active && editor.el.contains(active) && /^(INPUT|TEXTAREA)$/.test(active.tagName) && active.dataset.path;
    if (!typing) renderEditor();
  });
  MK.on('automations.browsed', (p) => {
    if (!editor || !editor.browse || !p) return;
    const item = getPath(editor.rule, editor.browse);
    if (item) {
      item.target = p.purpose === 'open' ? p.path : p.exe;
      if ('label' in item && p.purpose !== 'open') item.label = '';
    }
    editor.browse = null;
    renderEditor();
  });
  MK.on('automations.explain', showExplain);
  MK.on('automations.exported', (p) => showExport((p && p.json) || ''));
  MK.on('automations.imported', (p) => {
    const count = (p && p.count) || 0;
    const errors = (p && p.errors) || [];
    if (count) MK.toast(`${count} ${count === 1 ? 'rule' : 'rules'} imported, turned off. Check them, then turn them on.`, 'success');
    if (importDialog && dialogs.includes(importDialog)) {
      if (count && !errors.length) { closeDialog(importDialog); importDialog = null; }
      else {
        importDialog.querySelector('[data-result]').innerHTML = `<div class="notice ${count ? 'warn' : 'bad'}">${icon('warning')}<div><b>${count ? `${count} imported, ${errors.length} skipped.` : 'Nothing was imported.'}</b>
          <ul class="auto-errors">${errors.map((x) => `<li>${esc(x)}</li>`).join('')}</ul></div></div>`;
        MK.hydrate(importDialog);
      }
    } else if (errors.length) {
      MK.toast(errors[0], 'error');
    }
    if (count) { tab = 'rules'; render(); }
  });

  /* ---------- registration ---------- */

  let ticker = null;
  MK.registerView({
    id: 'automations',
    title: 'Automations',
    subtitle: 'When something happens, do something: apps, devices, time, power and network rules',
    icon: 'lightning',
    order: 14,
    mount(el) {
      root = el;
      el.innerHTML = shell();
      el.addEventListener('click', onClick);
      el.addEventListener('change', onChange);
      render();
    },
    onShow() {
      MK.send('automations.get', {});
      // "2 min ago" and "Next 23:00" go stale: refresh the rules list while it is on screen.
      clearInterval(ticker);
      ticker = setInterval(() => { if (!document.hidden && tab === 'rules' && !dialogs.length) render(); }, 30000);
    },
    onHide() { clearInterval(ticker); ticker = null; }
  });

  MK.send('automations.get', {});
})();
