/* Media view + sidebar widget: now playing (Spotify, browsers, players), lyrics, recently played and
   Spotify (playlists, search, queue, devices). Host module: Modules/Media/MediaModule.cs */
(() => {
  'use strict';
  const MK = window.MK;

  MK.addIcons({
    'disc': '<circle cx="12" cy="12" r="10"/><circle cx="12" cy="12" r="2"/>',
    'disc-3': '<circle cx="12" cy="12" r="10"/><path d="M6 12c0-1.7.7-3.2 1.8-4.2"/><circle cx="12" cy="12" r="2"/><path d="M18 12c0 1.7-.7 3.2-1.8 4.2"/>',
    'shuffle': '<path d="m18 14 4 4-4 4"/><path d="m18 2 4 4-4 4"/><path d="M2 18h1.973a4 4 0 0 0 3.3-1.7l5.454-8.6a4 4 0 0 1 3.3-1.7H22"/><path d="M2 6h1.972a4 4 0 0 1 3.6 2.2"/><path d="M22 18h-6.041a4 4 0 0 1-3.3-1.8l-.359-.45"/>',
    'repeat': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/>',
    'repeat-1': '<path d="m17 2 4 4-4 4"/><path d="M3 11v-1a4 4 0 0 1 4-4h14"/><path d="m7 22-4-4 4-4"/><path d="M21 13v1a4 4 0 0 1-4 4H3"/><path d="M11 10h1v4"/>',
    'pin': '<path d="M12 17v5"/><path d="M9 10.76a2 2 0 0 1-1.11 1.79l-1.78.9A2 2 0 0 0 5 15.24V16a1 1 0 0 0 1 1h12a1 1 0 0 0 1-1v-.76a2 2 0 0 0-1.11-1.79l-1.78-.9A2 2 0 0 1 15 10.76V7a1 1 0 0 1 1-1 2 2 0 0 0 0-4H8a2 2 0 0 0 0 4 1 1 0 0 1 1 1z"/>',
    'list-music': '<path d="M21 15V6"/><path d="M18.5 18a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5Z"/><path d="M12 12H3"/><path d="M16 6H3"/><path d="M12 18H3"/>',
    'mic-vocal': '<path d="m11 7.601-5.994 8.19a1 1 0 0 0 .1 1.298l.817.818a1 1 0 0 0 1.314.087L15.09 12"/><path d="M16.5 21.174C15.5 20.5 14.372 20 13 20c-2.058 0-3.928 2.356-6 2-2.072-.356-2.775-3.369-1.5-4.5"/><circle cx="16" cy="7" r="5"/>',
    'history': '<path d="M3 12a9 9 0 1 0 9-9 9.75 9.75 0 0 0-6.74 2.74L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l4 2"/>',
    'search': '<circle cx="11" cy="11" r="8"/><path d="m21 21-4.3-4.3"/>',
    'list-plus': '<path d="M11 12H3"/><path d="M16 6H3"/><path d="M16 18H3"/><path d="M18 9v6"/><path d="M21 12h-6"/>',
    'list-ordered': '<path d="M10 12h11"/><path d="M10 18h11"/><path d="M10 6h11"/><path d="M4 10h2"/><path d="M4 6h1v4"/><path d="M6 18H4c0-1 2-2 2-3s-1-1.5-2-1"/>',
    'smartphone': '<rect width="14" height="20" x="5" y="2" rx="2" ry="2"/><path d="M12 18h.01"/>',
    'laptop': '<path d="M20 16V7a2 2 0 0 0-2-2H6a2 2 0 0 0-2 2v9m16 0H4m16 0 1.28 2.55a1 1 0 0 1-.9 1.45H3.62a1 1 0 0 1-.9-1.45L4 16"/>',
    'tv': '<rect width="20" height="15" x="2" y="7" rx="2" ry="2"/><polyline points="17 2 12 7 7 2"/>',
    'cast': '<path d="M2 8V6a2 2 0 0 1 2-2h16a2 2 0 0 1 2 2v12a2 2 0 0 1-2 2h-6"/><path d="M2 12a9 9 0 0 1 8 8"/><path d="M2 16a5 5 0 0 1 4 4"/><line x1="2" x2="2.01" y1="20" y2="20"/>',
    'log-out': '<path d="M9 21H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h4"/><polyline points="16 17 21 12 16 7"/><line x1="21" x2="9" y1="12" y2="12"/>',
    'copy': '<rect width="14" height="14" x="8" y="8" rx="2" ry="2"/><path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2"/>',
    'arrow-left': '<path d="m12 19-7-7 7-7"/><path d="M19 12H5"/>',
    'user': '<path d="M19 21v-2a4 4 0 0 0-4-4H9a4 4 0 0 0-4 4v2"/><circle cx="12" cy="7" r="4"/>',
    'key-round': '<path d="M2.586 17.414A2 2 0 0 0 2 18.828V21a1 1 0 0 0 1 1h3a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h1a1 1 0 0 0 1-1v-1a1 1 0 0 1 1-1h.172a2 2 0 0 0 1.414-.586l.814-.814a6.5 6.5 0 1 0-4-4z"/><circle cx="16.5" cy="7.5" r=".5" fill="currentColor"/>',
    'library': '<path d="m16 6 4 14"/><path d="M12 6v14"/><path d="M8 8v12"/><path d="M4 4v16"/>',
    'align-left': '<path d="M15 12H3"/><path d="M17 18H3"/><path d="M21 6H3"/>',
    'music-2': '<circle cx="8" cy="18" r="4"/><path d="M12 18V2l7 4"/>',
    'locate-fixed': '<line x1="2" x2="5" y1="12" y2="12"/><line x1="19" x2="22" y1="12" y2="12"/><line x1="12" x2="12" y1="2" y2="5"/><line x1="12" x2="12" y1="19" y2="22"/><circle cx="12" cy="12" r="7"/><circle cx="12" cy="12" r="3"/>',
    'layout-grid': '<rect width="7" height="7" x="3" y="3" rx="1"/><rect width="7" height="7" x="14" y="3" rx="1"/><rect width="7" height="7" x="14" y="14" rx="1"/><rect width="7" height="7" x="3" y="14" rx="1"/>',
    'chevron-right': '<path d="m9 18 6-6-6-6"/>',
    'circle-help': '<circle cx="12" cy="12" r="10"/><path d="M9.09 9a3 3 0 0 1 5.83 1c0 2-3 3-3 3"/><path d="M12 17h.01"/>'
  });

  const esc = MK.escapeHtml;
  const icon = MK.icon;
  const store = {
    get(key, fallback) { try { const v = localStorage.getItem('mk.media.' + key); return v === null ? fallback : v; } catch { return fallback; } },
    set(key, value) { try { localStorage.setItem('mk.media.' + key, value); } catch { /* ignore */ } }
  };

  let state = { available: false, ready: false, sessions: [], current: null, preferred: '' };
  let volume = { available: false, volume: 0, muted: false, device: '' };
  let settings = { lyricsInSidebar: true, spotifyDeviceId: '', spotifyClientId: '', testInstance: false };
  let root = null;
  let widget = null;
  let receivedAt = performance.now();
  let tick = null;
  let seeking = false;
  let volumeDragging = false;
  let lastVolumeSend = 0;
  let viewVisible = false;
  let tab = store.get('tab', 'lyrics');

  // Lyrics
  let lyrics = { key: '', status: 'idle', lines: [], plain: '' };
  let lyricsRequestedKey = '';
  let lyricsTimer = null;
  let lyricIndex = -2;
  let lyricsUserScrollUntil = 0;
  let lyricsTicker = null;
  let fake = null; // test hook: a pretend "now playing" session

  // History
  let history = { items: [], max: 200 };
  let historyLoaded = false;
  let clearArmed = 0;

  // Spotify
  let spotify = { status: 'disconnected', clientId: '', redirectUri: 'http://127.0.0.1:8899/callback', user: null, error: null, premiumRequired: false };
  let spTab = store.get('spTab', 'playlists');
  const sp = {
    playlists: null, playlist: null, openPlaylist: null, search: null, searchQ: '', searching: false,
    queue: null, devices: null, recent: null, now: null, nowKey: '', loading: {}
  };

  /* ---------- helpers ---------- */

  function fmt(ms) {
    if (!isFinite(ms) || ms <= 0) return '0:00';
    const total = Math.floor(ms / 1000);
    const h = Math.floor(total / 3600);
    const m = Math.floor((total % 3600) / 60);
    const s = String(total % 60).padStart(2, '0');
    return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${s}` : `${m}:${s}`;
  }

  function position(session) {
    if (!session) return 0;
    let pos = session.positionMs || 0;
    if (session.playing) pos += (performance.now() - (session.fake ? session.receivedAt : receivedAt)) * (session.rate || 1);
    return session.durationMs > 0 ? Math.min(pos, session.durationMs) : pos;
  }

  function visible(session) {
    return Boolean(session && (session.status === 'playing' || session.status === 'paused') && (session.title || session.artist));
  }

  function coverHtml(session, cls) {
    if (session && session.cover) return `<img class="${cls}" src="${esc(session.cover)}" alt="" draggable="false" />`;
    return `<span class="${cls} media-cover-empty">${icon('music')}</span>`;
  }

  function imgOr(url, iconName, cls) {
    return url ? `<img class="${cls || ''}" src="${esc(url)}" alt="" draggable="false" loading="lazy" />` : `<span class="media-img-empty ${cls || ''}">${icon(iconName || 'music')}</span>`;
  }

  function send(cmd, id) { MK.send('media.control', id ? { cmd, id } : { cmd }); }

  function current() { return fake || state.current; }

  function trackKey(s) {
    return s && s.title ? (s.title + '|' + (s.artist || '')).toLowerCase() : '';
  }

  function timeAgo(iso) {
    const t = Date.parse(iso);
    if (!isFinite(t)) return '';
    const sec = Math.max(0, (Date.now() - t) / 1000);
    if (sec < 60) return 'just now';
    const min = Math.floor(sec / 60);
    if (min < 60) return `${min} min ago`;
    const h = Math.floor(min / 60);
    if (h < 24) return `${h} h ago`;
    const d = Math.floor(h / 24);
    if (d === 1) return 'yesterday';
    if (d < 7) return `${d} days ago`;
    return new Date(t).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: d > 300 ? 'numeric' : undefined });
  }

  function dayLabel(iso) {
    const d = new Date(Date.parse(iso));
    const today = new Date();
    const start = (x) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
    const diff = Math.round((start(today) - start(d)) / 86400000);
    if (diff <= 0) return 'Today';
    if (diff === 1) return 'Yesterday';
    if (diff < 7) return d.toLocaleDateString(undefined, { weekday: 'long' });
    return d.toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: diff > 300 ? 'numeric' : undefined });
  }

  /* ---------- sidebar widget ---------- */

  function buildWidget() {
    widget = document.createElement('div');
    widget.className = 'media-widget hidden';
    widget.innerHTML = `
      <div class="media-widget-row">
        <button class="media-widget-main" type="button" title="Open Media">
          <span class="media-widget-art"></span>
          <span class="media-widget-text"><strong></strong><span></span></span>
        </button>
        <div class="media-widget-buttons">
          <button class="media-widget-btn" data-cmd="playpause" type="button" title="Play / Pause"></button>
          <button class="media-widget-btn" data-cmd="next" type="button" title="Next track">${icon('skip-forward')}</button>
        </div>
      </div>
      <button class="media-widget-lyric hidden" type="button" title="Show lyrics"><span></span></button>
      <div class="media-widget-progress"><span></span></div>`;
    widget.querySelector('.media-widget-main').addEventListener('click', () => MK.showView('media'));
    widget.querySelector('.media-widget-lyric').addEventListener('click', () => { setTab('lyrics'); MK.showView('media'); });
    widget.querySelectorAll('.media-widget-btn').forEach((b) => b.addEventListener('click', () => send(b.dataset.cmd)));
    MK.addSidebarWidget(widget);
  }

  let widgetKey = '';
  function renderWidget() {
    if (!widget) return;
    const s = current();
    const show = visible(s);
    widget.classList.toggle('hidden', !show);
    if (!show) return;
    const key = [s.id, s.cover, s.title, s.artist].join('|');
    if (key !== widgetKey) {
      widgetKey = key;
      widget.querySelector('.media-widget-art').innerHTML = coverHtml(s, 'media-widget-img');
      widget.querySelector('.media-widget-text strong').textContent = s.title || 'Unknown title';
      widget.querySelector('.media-widget-text span').textContent = s.artist || s.appName;
      widget.querySelector('.media-widget-main').title = `${s.title}${s.artist ? ' · ' + s.artist : ''} (${s.appName})`;
    }
    const pp = widget.querySelector('[data-cmd="playpause"]');
    pp.innerHTML = icon(s.playing ? 'pause' : 'play');
    pp.title = s.playing ? 'Pause' : 'Play';
    widget.querySelector('[data-cmd="next"]').disabled = !s.canNext;
    widget.classList.toggle('playing', s.playing);
    updateProgress();
  }

  /* ---------- view ---------- */

  const TABS = [
    ['lyrics', 'Lyrics', 'mic-vocal'],
    ['history', 'Recently played', 'history'],
    ['spotify', 'Spotify', 'library'],
    ['sessions', 'Sessions & keys', 'sliders']
  ];

  function mount(el) {
    root = el;
    el.innerHTML = `
      <section class="section media-hero card" id="mediaHero">
        <div class="media-hero-bg"></div>
        <div class="media-hero-inner"></div>
      </section>

      <div class="media-tabs" role="tablist">
        ${TABS.map(([id, label, ic]) => `<button class="media-tab" type="button" role="tab" data-tab="${id}">${icon(ic)}<span>${label}</span></button>`).join('')}
      </div>

      <div class="media-panel" data-panel="lyrics">
        <div class="card media-lyrics-card">
          <div class="media-lyrics-head">
            <div class="media-lyrics-title">
              <span class="card-icon">${icon('mic-vocal')}</span>
              <div><h3>Lyrics</h3><p class="media-lyrics-sub">For the song that is playing now</p></div>
            </div>
            <div class="media-lyrics-actions">
              <span class="media-lyrics-badge"></span>
              <label class="media-inline-toggle" title="Show the current line under the player in the sidebar">
                <span>Line in sidebar</span>
                <span class="switch"><input type="checkbox" id="mediaLyricsSidebar" /><span class="slider"></span></span>
              </label>
              <button class="btn btn-ghost small" id="mediaLyricsRetry" type="button" title="Look the lyrics up again">${icon('refresh-cw')}Search again</button>
            </div>
          </div>
          <div class="media-lyrics-body">
            <div class="media-lyrics-scroll" id="mediaLyricsScroll"></div>
            <button class="media-lyrics-follow hidden" id="mediaLyricsFollow" type="button">${icon('locate-fixed')}Back to the current line</button>
          </div>
          <div class="media-lyrics-foot"><span id="mediaLyricsSource"></span><span>Lyrics from <b>LRCLIB</b></span></div>
        </div>
      </div>

      <div class="media-panel" data-panel="history">
        <div class="card">
          <div class="card-head">
            <div class="card-title">
              <span class="card-icon">${icon('history')}</span>
              <div><h3>Recently played</h3><p id="mediaHistorySub">Every track that plays for more than 30 seconds, from any app.</p></div>
            </div>
            <button class="btn btn-ghost small btn-danger" id="mediaHistoryClear" type="button">${icon('trash')}Clear history</button>
          </div>
          <div class="media-history" id="mediaHistory"></div>
        </div>
      </div>

      <div class="media-panel" data-panel="spotify"><div id="mediaSpotify"></div></div>

      <div class="media-panel" data-panel="sessions">
        <section class="section">
          <div class="section-head">
            <div><h3>Media sessions</h3><p class="section-sub">Apps that are showing Windows media controls. Pin one to always control it.</p></div>
          </div>
          <div class="list" id="mediaSessions"></div>
        </section>

        <section class="section">
          <div class="section-head">
            <div><h3>Media keys</h3><p class="section-sub">Put playback on a key of your macro keyboard.</p></div>
          </div>
          <div class="media-bind-grid">
            ${[
              ['media', 'playpause', 'Play / Pause', 'play-pause'],
              ['media', 'next', 'Next track', 'skip-forward'],
              ['media', 'prev', 'Previous track', 'skip-back'],
              ['media.session', 'shuffle', 'Toggle shuffle', 'shuffle'],
              ['media.session', 'repeat', 'Cycle repeat', 'repeat'],
              ['media.spotify', 'open', 'Open Spotify', 'music'],
              ['media.spotify', 'like', 'Like / unlike song', 'heart']
            ].map(([type, target, label, ic]) => bindButton(type, target, label, ic)).join('')}
          </div>
          <p class="hint media-bind-hint">"Like / unlike song" and playlist keys need Spotify to be connected (Spotify tab). Playlists have their own "Bind to key" button.</p>
        </section>
      </div>`;

    el.querySelectorAll('.media-tab').forEach((b) => b.addEventListener('click', () => setTab(b.dataset.tab)));
    wireBindButtons(el);

    const scroll = el.querySelector('#mediaLyricsScroll');
    const markUserScroll = () => { lyricsUserScrollUntil = performance.now() + 5000; el.querySelector('#mediaLyricsFollow').classList.toggle('hidden', lyrics.status !== 'synced'); };
    scroll.addEventListener('wheel', markUserScroll, { passive: true });
    scroll.addEventListener('pointerdown', (e) => { if (e.target === scroll) markUserScroll(); });
    scroll.addEventListener('click', (e) => {
      const line = e.target.closest('.media-lyric[data-t]');
      const s = current();
      if (!line || !s || !s.canSeek || s.fake) return;
      const ms = Number(line.dataset.t);
      s.positionMs = ms;
      receivedAt = performance.now();
      MK.send('media.seek', { id: s.id, ms });
      lyricsUserScrollUntil = 0;
      updateLyricsPosition(true);
    });
    el.querySelector('#mediaLyricsFollow').addEventListener('click', () => {
      lyricsUserScrollUntil = 0;
      el.querySelector('#mediaLyricsFollow').classList.add('hidden');
      updateLyricsPosition(true);
    });
    el.querySelector('#mediaLyricsRetry').addEventListener('click', () => requestLyrics(true));
    el.querySelector('#mediaLyricsSidebar').addEventListener('change', (e) => {
      settings.lyricsInSidebar = e.target.checked;
      MK.send('media.settings', { lyricsInSidebar: e.target.checked });
      syncLyrics();
    });

    el.querySelector('#mediaHistoryClear').addEventListener('click', (e) => {
      const btn = e.currentTarget;
      if (Date.now() - clearArmed < 4000) {
        clearArmed = 0;
        btn.innerHTML = `${icon('trash')}Clear history`;
        btn.classList.remove('armed');
        MK.send('media.historyClear');
        return;
      }
      clearArmed = Date.now();
      btn.innerHTML = `${icon('trash')}Click again to clear`;
      btn.classList.add('armed');
      setTimeout(() => {
        if (clearArmed && Date.now() - clearArmed >= 3900) {
          clearArmed = 0;
          btn.innerHTML = `${icon('trash')}Clear history`;
          btn.classList.remove('armed');
        }
      }, 4000);
    });

    setTab(TABS.some((t) => t[0] === tab) ? tab : 'lyrics', true);
    render();
  }

  function bindButton(type, target, label, ic) {
    return `
      <button class="media-bind" type="button" data-type="${esc(type)}" data-target="${esc(target)}" data-label="${esc(label)}">
        <span class="media-bind-icon">${icon(ic)}</span>
        <span class="media-bind-text"><strong>${esc(label)}</strong><span class="media-bind-count"></span></span>
        <span class="media-bind-plus">${icon('plus')}</span>
      </button>`;
  }

  function wireBindButtons(el) {
    el.querySelectorAll('.media-bind').forEach((b) => b.addEventListener('click', () => {
      MK.bindKey({ type: b.dataset.type, target: b.dataset.target, label: b.dataset.label, name: b.dataset.label });
    }));
  }

  function setTab(id, initial) {
    tab = id;
    store.set('tab', id);
    if (!root) return;
    root.querySelectorAll('.media-tab').forEach((b) => b.classList.toggle('active', b.dataset.tab === id));
    root.querySelectorAll('.media-panel').forEach((p) => p.classList.toggle('hidden', p.dataset.panel !== id));
    if (id === 'history' && !historyLoaded) MK.send('media.history');
    if (id === 'spotify') { MK.send('media.spotifyGet'); spotifyEnterTab(); }
    if (id === 'lyrics') { lyricIndex = -2; lyricsUserScrollUntil = 0; }
    if (!initial) { syncLyrics(); renderPanels(); }
  }

  /* ---------- hero ---------- */

  let heroKey = '';
  function renderHero() {
    const hero = root.querySelector('#mediaHero');
    const inner = hero.querySelector('.media-hero-inner');
    const bg = hero.querySelector('.media-hero-bg');
    const s = current();

    if (!s || !(s.title || s.artist)) {
      const key = 'empty:' + state.ready + ':' + state.available;
      hero.classList.add('empty');
      bg.style.backgroundImage = '';
      if (heroKey === key) return;
      heroKey = key;
      inner.innerHTML = `
        <div class="media-empty">
          <div class="media-empty-disc">${icon('disc-3')}</div>
          <h3>${!state.ready ? 'Looking for media…' : state.available ? 'Nothing playing' : 'Media controls unavailable'}</h3>
          <p>${state.available || !state.ready
            ? 'Start music in Spotify, a browser tab or any app that shows Windows media controls. It appears here right away.'
            : esc(state.error || 'Windows did not give access to media sessions.')}</p>
        </div>`;
      return;
    }

    hero.classList.remove('empty');
    bg.style.backgroundImage = s.cover ? `url("${s.cover}")` : '';
    const key = [s.id, s.cover, s.title, s.artist, s.album, s.appName, s.canShuffle, s.canRepeat, s.canSeek].join('|');
    if (heroKey !== key) {
      heroKey = key;
      inner.innerHTML = `
        <div class="media-art">${coverHtml(s, 'media-art-img')}</div>
        <div class="media-info">
          <div class="media-info-top">
            <span class="badge accent media-app">${icon(s.isSpotify ? 'music' : 'audio-lines')}${esc(s.appName)}</span>
            <button class="media-like hidden" type="button" title="Save to Liked Songs">${icon('heart')}</button>
          </div>
          <h2 class="media-title" title="${esc(s.title)}">${esc(s.title || 'Unknown title')}</h2>
          <p class="media-artist" title="${esc(s.artist)}">${esc(s.artist || '')}</p>
          <p class="media-album" title="${esc(s.album)}">${esc(s.album || '')}</p>
          <div class="media-timeline">
            <input class="media-seek ${s.canSeek ? '' : 'readonly'}" type="range" min="0" max="1000" step="1" value="0" ${s.canSeek ? '' : 'tabindex="-1"'} aria-label="Position" />
            <div class="media-times"><span class="media-pos">0:00</span><span class="media-dur">0:00</span></div>
          </div>
          <div class="media-controls">
            <button class="media-ctl small ${s.canShuffle ? '' : 'invisible'}" data-cmd="shuffle" type="button" title="Shuffle">${icon('shuffle')}</button>
            <button class="media-ctl" data-cmd="prev" type="button" title="Previous">${icon('skip-back')}</button>
            <button class="media-ctl media-ctl-main" data-cmd="playpause" type="button" title="Play / Pause"></button>
            <button class="media-ctl" data-cmd="next" type="button" title="Next">${icon('skip-forward')}</button>
            <button class="media-ctl small ${s.canRepeat ? '' : 'invisible'}" data-cmd="repeat" type="button" title="Repeat"></button>
          </div>
          <div class="media-volume">
            <button class="media-vol-btn" type="button" title="Mute"></button>
            <input class="range media-vol" type="range" min="0" max="100" step="1" aria-label="Volume" />
            <span class="range-value media-vol-value"></span>
          </div>
          <p class="hint media-vol-device"></p>
        </div>`;

      inner.querySelectorAll('.media-ctl').forEach((b) => b.addEventListener('click', () => {
        const cur = current();
        if (cur && cur.fake) return;
        send(b.dataset.cmd, cur && cur.id);
      }));
      inner.querySelector('.media-like').addEventListener('click', toggleLikeCurrent);
      const seek = inner.querySelector('.media-seek');
      seek.addEventListener('input', () => {
        const cur = current();
        if (!cur || !cur.canSeek) return;
        seeking = true;
        inner.querySelector('.media-pos').textContent = fmt(seek.value / 1000 * cur.durationMs);
        MK.setRangeFill(seek);
      });
      seek.addEventListener('change', () => {
        const cur = current();
        seeking = false;
        if (!cur || !cur.canSeek || cur.fake) return;
        const ms = seek.value / 1000 * cur.durationMs;
        cur.positionMs = ms;
        receivedAt = performance.now();
        MK.send('media.seek', { id: cur.id, ms });
        seek.blur();
        lyricsUserScrollUntil = 0;
      });
      const vol = inner.querySelector('.media-vol');
      vol.addEventListener('input', () => {
        volumeDragging = true;
        inner.querySelector('.media-vol-value').textContent = vol.value + '%';
        MK.setRangeFill(vol);
        const now = performance.now();
        if (now - lastVolumeSend > 60) {
          lastVolumeSend = now;
          MK.send('media.volume', { volume: Number(vol.value) });
        }
      });
      vol.addEventListener('change', () => {
        volumeDragging = false;
        MK.send('media.volume', { volume: Number(vol.value) });
        vol.blur();
      });
      inner.querySelector('.media-vol-btn').addEventListener('click', () => MK.send('media.mute', { mute: !volume.muted }));
      renderVolume();
    }

    const pp = inner.querySelector('[data-cmd="playpause"]');
    pp.innerHTML = icon(s.playing ? 'pause' : 'play');
    pp.title = s.playing ? 'Pause' : 'Play';
    pp.disabled = !s.canPlayPause;
    inner.querySelector('[data-cmd="prev"]').disabled = !s.canPrev;
    inner.querySelector('[data-cmd="next"]').disabled = !s.canNext;
    const shuffle = inner.querySelector('[data-cmd="shuffle"]');
    shuffle.classList.toggle('on', Boolean(s.shuffle));
    shuffle.title = s.shuffle ? 'Shuffle on' : 'Shuffle off';
    const repeat = inner.querySelector('[data-cmd="repeat"]');
    repeat.innerHTML = icon(s.repeat === 'track' ? 'repeat-1' : 'repeat');
    repeat.classList.toggle('on', s.repeat !== 'none');
    repeat.title = s.repeat === 'track' ? 'Repeat track' : s.repeat === 'list' ? 'Repeat all' : 'Repeat off';
    hero.classList.toggle('playing', s.playing);
    renderLike();
    updateProgress();
  }

  function renderVolume() {
    if (!root) return;
    const inner = root.querySelector('.media-hero-inner');
    const vol = inner && inner.querySelector('.media-vol');
    if (!vol) return;
    const wrap = inner.querySelector('.media-volume');
    wrap.classList.toggle('hidden', !volume.available);
    if (!volumeDragging) {
      vol.value = volume.volume;
      MK.setRangeFill(vol);
      inner.querySelector('.media-vol-value').textContent = volume.volume + '%';
    }
    const btn = inner.querySelector('.media-vol-btn');
    btn.innerHTML = icon(volume.muted || volume.volume === 0 ? 'volume-x' : volume.volume < 50 ? 'volume-1' : 'volume-2');
    btn.classList.toggle('muted', volume.muted);
    btn.title = volume.muted ? 'Unmute' : 'Mute';
    inner.querySelector('.media-vol-device').textContent = volume.available ? 'Output: ' + volume.device : '';
  }

  /* ---------- like (Spotify) ---------- */

  function nowMatches() {
    const s = current();
    const t = sp.now && sp.now.track;
    if (!s || !t || !s.isSpotify) return false;
    const norm = (x) => String(x || '').toLowerCase().replace(/[^\p{L}\p{N}]+/gu, '');
    return norm(t.name) === norm(s.title) || norm(t.name).startsWith(norm(s.title)) || norm(s.title).startsWith(norm(t.name));
  }

  function renderLike() {
    if (!root) return;
    const btn = root.querySelector('.media-like');
    if (!btn) return;
    const s = current();
    const show = spotify.status === 'connected' && s && s.isSpotify && !s.fake;
    btn.classList.toggle('hidden', !show);
    if (!show) return;
    const known = nowMatches();
    const liked = known && sp.now.liked;
    btn.classList.toggle('on', Boolean(liked));
    btn.classList.toggle('unknown', !known);
    btn.title = !known ? 'Like this song (checking Spotify…)' : liked ? 'Remove from Liked Songs' : 'Save to Liked Songs';
  }

  function toggleLikeCurrent() {
    if (nowMatches() && sp.now.track.uri) {
      const like = !sp.now.liked;
      sp.now.liked = like;
      renderLike();
      MK.send('media.spotifyLike', { uri: sp.now.track.uri, like });
    } else {
      MK.send('media.spotifyLike', { uri: '', like: true });
    }
  }

  let nowTimer = null;
  function syncSpotifyNow() {
    const s = current();
    if (spotify.status !== 'connected' || !s || !s.isSpotify || s.fake) return;
    const key = trackKey(s);
    if (key === sp.nowKey) return;
    sp.nowKey = key;
    clearTimeout(nowTimer);
    nowTimer = setTimeout(() => MK.send('media.spotifyNow'), 900);
  }

  /* ---------- sessions + keys ---------- */

  function renderSessions() {
    const list = root.querySelector('#mediaSessions');
    const sessions = state.sessions.filter((s) => s.title || s.artist || s.status === 'playing' || s.status === 'paused');
    if (sessions.length === 0) {
      list.innerHTML = `<div class="list-empty">No apps are playing media right now.</div>`;
      return;
    }
    const pinned = state.preferred;
    const rows = sessions.map((s) => {
      const isCurrent = state.currentId === s.id;
      const isPinned = pinned && pinned === s.id;
      const status = s.status === 'playing'
        ? '<span class="badge ok">Playing</span>'
        : s.status === 'paused' ? '<span class="badge">Paused</span>' : `<span class="badge">${esc(s.status)}</span>`;
      return `
        <div class="list-row media-session ${isCurrent ? 'current' : ''}" data-id="${esc(s.id)}">
          <span class="list-icon media-session-art">${s.cover ? `<img src="${esc(s.cover)}" alt="" draggable="false" />` : icon('music')}</span>
          <div class="list-main"><strong>${esc(s.title || s.appName)}</strong><span>${esc(s.title ? [s.artist, s.appName].filter(Boolean).join(' · ') : 'No track details')}</span></div>
          ${status}
          ${isCurrent ? '<span class="badge accent">Shown</span>' : ''}
          <button class="btn btn-ghost small media-session-pp" type="button" title="${s.playing ? 'Pause' : 'Play'}" ${s.canPlayPause ? '' : 'disabled'}>${icon(s.playing ? 'pause' : 'play')}</button>
          <button class="btn ${isPinned ? 'btn-primary' : 'btn-ghost'} small media-session-pin" type="button" title="${isPinned ? 'Unpin: choose automatically' : 'Always show and control this app'}">${icon('pin')}${isPinned ? 'Pinned' : 'Pin'}</button>
        </div>`;
    });
    list.innerHTML = rows.join('') + `
      <div class="list-row media-auto-row">
        <span class="list-icon">${icon('sparkles')}</span>
        <div class="list-main"><strong>Automatic</strong><span>Prefers Spotify, then whatever is playing.</span></div>
        ${pinned ? '<button class="btn btn-ghost small" id="mediaUnpin" type="button">Use automatic</button>' : '<span class="badge ok">On</span>'}
      </div>`;
    list.querySelectorAll('.media-session').forEach((row) => {
      const id = row.dataset.id;
      row.querySelector('.media-session-pp').addEventListener('click', () => send('playpause', id));
      row.querySelector('.media-session-pin').addEventListener('click', () => MK.send('media.select', { id: state.preferred === id ? '' : id }));
    });
    const unpin = list.querySelector('#mediaUnpin');
    if (unpin) unpin.addEventListener('click', () => MK.send('media.select', { id: '' }));
  }

  function renderBindCounts() {
    if (!root) return;
    root.querySelectorAll('.media-bind').forEach((b) => {
      const n = MK.bindingsFor(b.dataset.type, b.dataset.target).length;
      const count = b.querySelector('.media-bind-count');
      if (count) count.textContent = n === 0 ? 'Not on a key yet' : n === 1 ? 'On 1 key' : `On ${n} keys`;
    });
  }

  /* ---------- progress ---------- */

  function updateProgress() {
    const s = current();
    if (!s) return;
    const pos = position(s);
    const pct = s.durationMs > 0 ? Math.min(100, (pos / s.durationMs) * 100) : 0;
    if (widget && !widget.classList.contains('hidden')) {
      widget.querySelector('.media-widget-progress span').style.width = pct + '%';
    }
    if (root && !seeking) {
      const seek = root.querySelector('.media-seek');
      if (seek) {
        seek.value = Math.round(pct * 10);
        MK.setRangeFill(seek);
        root.querySelector('.media-pos').textContent = fmt(pos);
        root.querySelector('.media-dur').textContent = s.durationMs > 0 ? fmt(s.durationMs) : '--:--';
        root.querySelector('.media-timeline').classList.toggle('hidden', !(s.durationMs > 0));
      }
    }
  }

  /* ---------- lyrics ---------- */

  function lyricsWanted() {
    const s = current();
    if (!visible(s)) return false;
    const inView = viewVisible && tab === 'lyrics' && MK.currentView === 'media';
    return inView || Boolean(settings.lyricsInSidebar);
  }

  /** Called whenever the track, the tab or the settings change: request lyrics when needed. */
  function syncLyrics() {
    const s = current();
    const key = trackKey(s);
    if (key !== lyrics.key) {
      lyrics = { key, status: key ? 'loading' : 'idle', lines: [], plain: '' };
      lyricIndex = -2;
      lyricsUserScrollUntil = 0;
      lyricsRequestedKey = '';
      renderLyrics();
    }
    if (key && lyricsWanted() && lyricsRequestedKey !== key) {
      clearTimeout(lyricsTimer);
      // Apps report the title a moment before the duration: wait a little so the exact match can use it.
      lyricsTimer = setTimeout(() => requestLyrics(false), s.durationMs > 0 ? 250 : 1200);
    }
    syncLyricsTicker();
  }

  function requestLyrics(refresh) {
    const s = current();
    const key = trackKey(s);
    if (!key) return;
    lyricsRequestedKey = key;
    if (refresh || lyrics.status !== 'loading') {
      lyrics = { key, status: 'loading', lines: [], plain: '' };
      renderLyrics();
    }
    MK.send('media.lyrics', { key, title: s.title, artist: s.artist || '', album: s.album || '', durationMs: s.durationMs || 0, refresh: Boolean(refresh) });
  }

  function renderLyrics() {
    renderWidgetLyric(true);
    if (!root) return;
    const scroll = root.querySelector('#mediaLyricsScroll');
    const badge = root.querySelector('.media-lyrics-badge');
    const sub = root.querySelector('.media-lyrics-sub');
    const source = root.querySelector('#mediaLyricsSource');
    const retry = root.querySelector('#mediaLyricsRetry');
    const follow = root.querySelector('#mediaLyricsFollow');
    const toggle = root.querySelector('#mediaLyricsSidebar');
    toggle.checked = Boolean(settings.lyricsInSidebar);
    follow.classList.add('hidden');
    const s = current();
    sub.textContent = s && s.title ? `${s.title}${s.artist ? ' · ' + s.artist : ''}` : 'For the song that is playing now';
    retry.classList.toggle('hidden', !(s && s.title) || lyrics.status === 'loading');
    source.textContent = lyrics.trackName && (lyrics.status === 'synced' || lyrics.status === 'plain')
      ? `Matched: ${lyrics.trackName}${lyrics.artistName ? ' · ' + lyrics.artistName : ''}` : '';
    scroll.classList.toggle('synced', lyrics.status === 'synced');
    scroll.classList.toggle('plain', lyrics.status === 'plain');

    const badges = {
      synced: `<span class="badge ok">${icon('clock')}Synced</span>`,
      plain: `<span class="badge">${icon('align-left')}Plain text</span>`,
      instrumental: `<span class="badge accent">${icon('music-2')}Instrumental</span>`
    };
    badge.innerHTML = badges[lyrics.status] || '';

    const empty = (ic, title, text, extra) => `
      <div class="media-lyrics-empty">
        <div class="media-lyrics-empty-icon">${ic}</div>
        <h4>${title}</h4>
        <p>${text}</p>${extra || ''}
      </div>`;

    if (!visible(s)) {
      scroll.innerHTML = empty(icon('mic-vocal'), 'Nothing playing', 'Play a song in Spotify, a browser or any media app and its lyrics appear here.');
      return;
    }
    switch (lyrics.status) {
      case 'loading':
      case 'idle':
        scroll.innerHTML = empty('<span class="spinner media-lyrics-spinner"></span>', 'Looking up lyrics…', esc(`${s.title}${s.artist ? ' by ' + s.artist : ''}`));
        return;
      case 'none':
        scroll.innerHTML = empty(icon('mic-off'), 'No lyrics found', `LRCLIB has no lyrics for <b>${esc(s.title)}</b>${s.artist ? ' by <b>' + esc(s.artist) + '</b>' : ''}.`);
        return;
      case 'instrumental':
        scroll.innerHTML = empty(icon('music-2'), 'Instrumental', 'This track has no vocals.');
        return;
      case 'error':
        scroll.innerHTML = empty(icon('circle-alert'), 'Could not load lyrics', esc(lyrics.error || 'Something went wrong.'),
          `<button class="btn btn-ghost small media-lyrics-retry2" type="button">${icon('refresh-cw')}Try again</button>`);
        scroll.querySelector('.media-lyrics-retry2').addEventListener('click', () => requestLyrics(true));
        return;
      case 'plain':
        scroll.innerHTML = `<div class="media-lyrics-plain-note">${icon('info')}These lyrics are not time-synced.</div>` +
          lyrics.plain.split('\n').map((l) => l.trim() ? `<p class="media-lyric plain-line">${esc(l)}</p>` : '<div class="media-lyric-gap"></div>').join('');
        scroll.scrollTop = 0;
        return;
      case 'synced':
        scroll.innerHTML = '<div class="media-lyrics-pad"></div>' + lyrics.lines.map((l, i) => l.text
          ? `<p class="media-lyric" data-i="${i}" data-t="${l.t}">${esc(l.text)}</p>`
          : `<p class="media-lyric media-lyric-break" data-i="${i}" data-t="${l.t}"><span></span><span></span><span></span></p>`).join('') + '<div class="media-lyrics-pad"></div>';
        scroll.classList.toggle('seekable', Boolean(s.canSeek && !s.fake));
        lyricIndex = -2;
        updateLyricsPosition(true);
        return;
      default:
        scroll.innerHTML = '';
    }
  }

  function activeLyricIndex(posMs) {
    const lines = lyrics.lines;
    // Show a line a touch early so it lights up as it is sung.
    const t = posMs + 250;
    let lo = 0, hi = lines.length - 1, ans = -1;
    while (lo <= hi) {
      const mid = (lo + hi) >> 1;
      if (lines[mid].t <= t) { ans = mid; lo = mid + 1; } else hi = mid - 1;
    }
    return ans;
  }

  function updateLyricsPosition(force) {
    if (lyrics.status !== 'synced') { renderWidgetLyric(false); return; }
    const s = current();
    if (!s) return;
    const idx = activeLyricIndex(position(s));
    if (idx === lyricIndex && !force) return;
    lyricIndex = idx;
    renderWidgetLyric(false);
    if (!root || tab !== 'lyrics') return;
    const scroll = root.querySelector('#mediaLyricsScroll');
    scroll.querySelectorAll('.media-lyric.active, .media-lyric.past').forEach((el) => el.classList.remove('active', 'past'));
    let activeEl = null;
    scroll.querySelectorAll('.media-lyric[data-i]').forEach((el) => {
      const i = Number(el.dataset.i);
      if (i < idx) el.classList.add('past');
      else if (i === idx) { el.classList.add('active'); activeEl = el; }
    });
    const userScrolling = performance.now() < lyricsUserScrollUntil;
    root.querySelector('#mediaLyricsFollow').classList.toggle('hidden', !userScrolling);
    if (!userScrolling && viewVisible) {
      const target = activeEl || scroll.querySelector('.media-lyric[data-i]');
      if (target) {
        const top = target.offsetTop - scroll.clientHeight / 2 + target.offsetHeight / 2;
        scroll.scrollTo({ top: Math.max(0, top), behavior: force ? 'auto' : 'smooth' });
      }
    }
  }

  let widgetLyricText = null;
  function renderWidgetLyric(reset) {
    if (!widget) return;
    const el = widget.querySelector('.media-widget-lyric');
    const s = current();
    const show = Boolean(settings.lyricsInSidebar && visible(s) && lyrics.status === 'synced' && lyrics.key === trackKey(s) && lyricIndex >= 0);
    el.classList.toggle('hidden', !show);
    widget.classList.toggle('with-lyric', show);
    if (!show) { widgetLyricText = null; return; }
    const line = lyricIndex >= 0 ? lyrics.lines[lyricIndex] : null;
    const text = line && line.text ? line.text : '…';
    if (text === widgetLyricText && !reset) return;
    widgetLyricText = text;
    const span = el.querySelector('span');
    span.textContent = text;
    span.classList.remove('media-lyric-in');
    void span.offsetWidth;
    span.classList.add('media-lyric-in');
    el.title = text;
  }

  function syncLyricsTicker() {
    const s = current();
    const need = lyrics.status === 'synced' && s && s.playing && (settings.lyricsInSidebar || (viewVisible && tab === 'lyrics'));
    if (need && !lyricsTicker) lyricsTicker = setInterval(() => updateLyricsPosition(false), 200);
    if (!need && lyricsTicker) { clearInterval(lyricsTicker); lyricsTicker = null; }
  }

  /* ---------- history ---------- */

  function renderHistory() {
    if (!root) return;
    const list = root.querySelector('#mediaHistory');
    const sub = root.querySelector('#mediaHistorySub');
    const clear = root.querySelector('#mediaHistoryClear');
    const items = history.items || [];
    clear.disabled = items.length === 0;
    sub.textContent = items.length
      ? `${items.length} of the last ${history.max} tracks played for more than 30 seconds. Click one to find it on Spotify.`
      : 'Every track that plays for more than 30 seconds, from any app.';
    if (!historyLoaded) {
      list.innerHTML = '<div class="list-empty"><span class="spinner"></span></div>';
      return;
    }
    if (items.length === 0) {
      list.innerHTML = `
        <div class="media-history-empty">
          <div class="media-lyrics-empty-icon">${icon('history')}</div>
          <h4>No history yet</h4>
          <p>Tracks you listen to for more than 30 seconds show up here, with the app they played in.</p>
        </div>`;
      return;
    }
    const connected = spotify.status === 'connected';
    let lastDay = '';
    const parts = [];
    items.forEach((h) => {
      const day = dayLabel(h.playedAt);
      if (day !== lastDay) {
        lastDay = day;
        parts.push(`<div class="media-history-day">${esc(day)}</div>`);
      }
      parts.push(`
        <div class="media-history-row" data-id="${esc(h.id)}" title="Search &quot;${esc(h.title)}&quot; on Spotify">
          <span class="media-history-art">${imgOr(h.cover, 'music')}</span>
          <div class="media-history-main">
            <strong>${esc(h.title)}</strong>
            <span>${esc([h.artist, h.album].filter(Boolean).join(' · ') || 'Unknown artist')}</span>
          </div>
          <span class="media-history-app ${h.isSpotify ? 'spotify' : ''}">${esc(h.app || 'Media')}</span>
          <span class="media-history-time" data-at="${esc(h.playedAt)}" title="${esc(new Date(h.playedAt).toLocaleString())}">${esc(timeAgo(h.playedAt))}</span>
          <div class="media-history-actions">
            ${connected ? `<button class="media-icon-btn" data-act="play" type="button" title="Play on Spotify">${icon('play')}</button>` : ''}
            <button class="media-icon-btn" data-act="search" type="button" title="Search on Spotify">${icon('search')}</button>
            <button class="media-icon-btn" data-act="remove" type="button" title="Remove from history">${icon('x')}</button>
          </div>
        </div>`);
    });
    list.innerHTML = parts.join('');
    list.querySelectorAll('.media-history-row').forEach((row) => {
      const h = items.find((x) => x.id === row.dataset.id);
      row.addEventListener('click', (e) => {
        const act = e.target.closest('[data-act]');
        const action = act ? act.dataset.act : 'search';
        if (action === 'remove') MK.send('media.historyRemove', { id: h.id });
        else if (action === 'play') MK.send('media.historyPlay', { title: h.title, artist: h.artist });
        else MK.send('media.historyOpen', { title: h.title, artist: h.artist });
      });
    });
  }

  function refreshTimes() {
    if (!root || !viewVisible) return;
    root.querySelectorAll('[data-at]').forEach((el) => { el.textContent = timeAgo(el.dataset.at); });
  }
  setInterval(refreshTimes, 30000);

  /* ---------- Spotify ---------- */

  function spotifyEnterTab() {
    if (spotify.status !== 'connected') return;
    loadSpTab(spTab, false);
  }

  function loadSpTab(id, force) {
    const map = { playlists: 'spotifyPlaylists', search: null, queue: 'spotifyQueue', recent: 'spotifyRecent', devices: 'spotifyDevices' };
    if (id === 'playlists' && sp.openPlaylist && (force || !sp.playlist)) {
      MK.send('media.spotifyPlaylist', { id: sp.openPlaylist.id, offset: 0 });
      sp.loading.playlist = true;
    }
    const msg = map[id];
    if (!msg) return;
    if (force || !sp[id] || id === 'queue' || id === 'devices') {
      sp.loading[id] = true;
      MK.send('media.' + msg);
    }
  }

  function renderSpotify() {
    if (!root) return;
    const host = root.querySelector('#mediaSpotify');
    if (spotify.status === 'connected') renderSpotifyConnected(host);
    else renderSpotifySetup(host);
  }

  function renderSpotifySetup(host) {
    const connecting = spotify.status === 'connecting';
    const clientId = settings.spotifyClientId || spotify.clientId || '';
    const redirect = spotify.redirectUri || 'http://127.0.0.1:8899/callback';
    if (host.dataset.mode === 'setup' && !connecting && host.querySelector('#mediaSpClientId')) {
      // Keep what the user is typing; only refresh the status line.
      renderSetupStatus(host);
      return;
    }
    host.dataset.mode = connecting ? 'connecting' : 'setup';

    if (connecting) {
      host.innerHTML = `
        <div class="card media-sp-connecting">
          <div class="media-sp-wait">
            <span class="spinner media-sp-spinner"></span>
            <div>
              <h3>Finish signing in to Spotify in your browser</h3>
              <p>A Spotify page opened in your browser. Log in and press <b>Agree</b>. This page updates by itself when you are done.</p>
              <p class="hint">Waiting for Spotify to return to <span class="mono">${esc(redirect)}</span> (up to 5 minutes).</p>
              ${spotify.error ? `<div class="notice warn">${icon('triangle-alert')}<div>${esc(spotify.error)}</div></div>` : ''}
              <div class="row media-sp-wait-actions">
                <button class="btn btn-ghost small" id="mediaSpReopen" type="button">${icon('external-link')}Open the sign-in page again</button>
                <button class="btn btn-ghost small" id="mediaSpCancel" type="button">${icon('x')}Cancel</button>
              </div>
            </div>
          </div>
        </div>`;
      host.querySelector('#mediaSpReopen').addEventListener('click', () => MK.send('media.spotifyOpenAuth'));
      host.querySelector('#mediaSpCancel').addEventListener('click', () => MK.send('media.spotifyCancel'));
      return;
    }

    host.innerHTML = `
      <div class="media-sp-setup">
        <div class="card media-sp-connect">
          <div class="media-sp-connect-head">
            <span class="media-sp-logo">${icon('library')}</span>
            <div>
              <h3>Connect Spotify</h3>
              <p>See your playlists, search, view the queue, like songs and choose the device to play on.</p>
            </div>
          </div>
          <div class="media-sp-status"></div>
          <label class="field">
            <span>Client ID of your Spotify app</span>
            <input class="text-input mono" id="mediaSpClientId" type="text" spellcheck="false" autocomplete="off" maxlength="64" placeholder="32 letters and digits, e.g. 1a2b3c…" value="${esc(clientId)}" />
          </label>
          <div class="row media-sp-connect-actions">
            <button class="btn btn-primary" id="mediaSpConnect" type="button">${icon('link')}Connect Spotify</button>
            <span class="hint">Your browser opens to log in. No password is stored here.</span>
          </div>
          <ul class="media-sp-facts">
            <li>${icon('key-round')}<span>Uses Spotify's secure sign-in (Authorization Code with PKCE). No client secret is needed.</span></li>
            <li>${icon('circle-check')}<span>The sign-in is stored encrypted for your Windows account only. <b>Disconnect</b> deletes it.</span></li>
            <li>${icon('info')}<span>Spotify only allows developer apps for <b>Premium</b> accounts, and playing, queueing and switching devices need Premium.</span></li>
          </ul>
        </div>

        <div class="card media-sp-steps">
          <h3>${icon('circle-help')}Get a Client ID (once, about 2 minutes)</h3>
          <ol>
            <li>
              <b>Open the Spotify developer dashboard</b> and log in with your Spotify account.
              <button class="btn btn-ghost small" id="mediaSpDashboard" type="button">${icon('external-link')}developer.spotify.com/dashboard</button>
            </li>
            <li><b>Create app.</b> Any name and description work, for example "MultiKey Dashboard".</li>
            <li>
              Under <b>Redirect URIs</b> add exactly this address and press <b>Add</b>:
              <div class="media-sp-copy">
                <span class="mono">${esc(redirect)}</span>
                <button class="btn btn-ghost small" id="mediaSpCopy" type="button">${icon('copy')}Copy</button>
              </div>
              <span class="hint">Use <b>127.0.0.1</b>, not "localhost": Spotify does not accept localhost.</span>
            </li>
            <li>Under <b>Which API/SDKs are you planning to use?</b> tick <b>Web API</b>, accept the terms and <b>Save</b>.</li>
            <li>Open the app's <b>Settings</b>, copy the <b>Client ID</b> and paste it on the left. Then press <b>Connect Spotify</b>.</li>
          </ol>
          <p class="hint">If you sign in with a different Spotify account than the one that owns the app, add it under <b>User Management</b> in the app first.</p>
        </div>
      </div>`;

    const input = host.querySelector('#mediaSpClientId');
    const connect = host.querySelector('#mediaSpConnect');
    const validate = () => {
      const v = input.value.trim();
      const ok = /^[0-9a-f]{32}$/i.test(v);
      connect.disabled = !ok;
      input.classList.toggle('invalid', v.length > 0 && !ok);
    };
    input.addEventListener('input', validate);
    input.addEventListener('keydown', (e) => { if (e.key === 'Enter' && !connect.disabled) connect.click(); });
    validate();
    connect.addEventListener('click', () => MK.send('media.spotifyConnect', { clientId: input.value.trim() }));
    host.querySelector('#mediaSpDashboard').addEventListener('click', () => MK.send('media.spotifyOpenDashboard'));
    host.querySelector('#mediaSpCopy').addEventListener('click', () => MK.send('media.spotifyCopy', { text: redirect }));
    renderSetupStatus(host);
  }

  function renderSetupStatus(host) {
    const box = host.querySelector('.media-sp-status');
    if (!box) return;
    box.innerHTML = spotify.error ? `<div class="notice warn">${icon('triangle-alert')}<div>${esc(spotify.error)}</div></div>` : '';
  }

  const SP_TABS = [
    ['playlists', 'Playlists', 'layout-grid'],
    ['search', 'Search', 'search'],
    ['queue', 'Queue', 'list-ordered'],
    ['recent', 'Recently played', 'history'],
    ['devices', 'Devices', 'cast']
  ];

  function renderSpotifyConnected(host) {
    if (host.dataset.mode !== 'connected') {
      host.dataset.mode = 'connected';
      host.innerHTML = `
        <div class="card media-sp-bar">
          <span class="media-sp-avatar"></span>
          <div class="media-sp-who"><strong></strong><span>Spotify connected</span></div>
          <div class="media-sp-device"></div>
          <button class="btn btn-ghost small btn-danger" id="mediaSpDisconnect" type="button" title="Sign out and delete the saved sign-in">${icon('log-out')}Disconnect</button>
        </div>
        <div class="media-sp-premium hidden"></div>
        <div class="media-sp-tabs">
          ${SP_TABS.map(([id, label, ic]) => `<button class="media-sp-tab" type="button" data-sp="${id}">${icon(ic)}<span>${label}</span></button>`).join('')}
          <button class="media-icon-btn media-sp-refresh" type="button" title="Refresh">${icon('refresh-cw')}</button>
        </div>
        <div class="media-sp-body"></div>`;
      host.querySelector('#mediaSpDisconnect').addEventListener('click', () => {
        sp.playlists = sp.playlist = sp.openPlaylist = sp.search = sp.queue = sp.devices = sp.recent = sp.now = null;
        MK.send('media.spotifyDisconnect');
      });
      host.querySelectorAll('.media-sp-tab').forEach((b) => b.addEventListener('click', () => {
        spTab = b.dataset.sp;
        store.set('spTab', spTab);
        loadSpTab(spTab, false);
        renderSpotifyConnected(host);
      }));
      host.querySelector('.media-sp-refresh').addEventListener('click', () => loadSpTab(spTab, true));
      host.querySelector('.media-sp-device').addEventListener('click', () => {
        spTab = 'devices';
        store.set('spTab', spTab);
        loadSpTab(spTab, true);
        renderSpotifyConnected(host);
      });
      spotifyEnterTab();
    }
    const user = spotify.user || {};
    host.querySelector('.media-sp-avatar').innerHTML = user.image ? `<img src="${esc(user.image)}" alt="" />` : icon('user');
    host.querySelector('.media-sp-who strong').textContent = user.name || 'Spotify';
    const devs = (sp.devices && sp.devices.items) || [];
    const active = devs.find((d) => d.active);
    const chosen = devs.find((d) => d.id && d.id === settings.spotifyDeviceId);
    const dev = active || chosen;
    host.querySelector('.media-sp-device').innerHTML = `${icon(deviceIcon(dev && dev.type))}<span>${dev ? esc(dev.name) : 'Choose a device'}</span>${icon('chevron-right')}`;
    host.querySelector('.media-sp-device').title = 'Devices: choose where Spotify plays';

    const premium = host.querySelector('.media-sp-premium');
    premium.classList.toggle('hidden', !spotify.premiumRequired);
    premium.innerHTML = spotify.premiumRequired
      ? `<div class="notice warn">${icon('triangle-alert')}<div><b>Spotify Premium is needed to control playback.</b> Playing, queueing and switching devices were refused by Spotify. Browsing playlists, search, the queue and likes still work.</div></div>` : '';

    host.querySelectorAll('.media-sp-tab').forEach((b) => b.classList.toggle('active', b.dataset.sp === spTab));
    host.querySelector('.media-sp-refresh').classList.toggle('hidden', spTab === 'search');
    const body = host.querySelector('.media-sp-body');
    if (body.dataset.tab !== spTab) {
      body.dataset.tab = spTab;
      body.innerHTML = '';
    }
    ({ playlists: renderSpPlaylists, search: renderSpSearch, queue: renderSpQueue, recent: renderSpRecent, devices: renderSpDevices })[spTab](body);
  }

  function deviceIcon(type) {
    return { computer: 'laptop', smartphone: 'smartphone', tablet: 'smartphone', speaker: 'speaker', tv: 'tv', castvideo: 'cast', castaudio: 'cast', avr: 'speaker', stb: 'tv', automobile: 'speaker' }[type] || 'speaker';
  }

  function spLoading(text) {
    return `<div class="media-sp-loading"><span class="spinner"></span>${esc(text || 'Loading…')}</div>`;
  }

  function spError(text) {
    return `<div class="notice warn media-sp-error">${icon('triangle-alert')}<div>${esc(text)}</div></div>`;
  }

  function spEmpty(ic, title, text) {
    return `<div class="media-history-empty"><div class="media-lyrics-empty-icon">${icon(ic)}</div><h4>${esc(title)}</h4><p>${esc(text)}</p></div>`;
  }

  /** One track row: [art] title/artists, album, duration, play + queue buttons. */
  function trackRow(t, i, opts) {
    const o = opts || {};
    return `
      <div class="media-track ${t.isLocal ? 'local' : ''}" data-uri="${esc(t.uri || '')}" data-name="${esc(t.name)}" ${o.offset ? `data-context="${esc(o.context)}"` : ''}>
        ${o.number ? `<span class="media-track-num">${i + 1}</span>` : ''}
        <span class="media-track-art">${imgOr(t.image, t.type === 'episode' ? 'mic' : 'music')}</span>
        <div class="media-track-main"><strong>${esc(t.name)}${t.explicit ? '<span class="media-explicit" title="Explicit">E</span>' : ''}</strong><span>${esc(t.artists || '')}</span></div>
        ${o.noAlbum ? '' : `<span class="media-track-album">${esc(t.album || '')}</span>`}
        ${o.time ? `<span class="media-track-when" data-at="${esc(o.time)}">${esc(timeAgo(o.time))}</span>` : ''}
        <span class="media-track-dur">${t.durationMs ? fmt(t.durationMs) : ''}</span>
        <div class="media-track-actions">
          ${t.uri && !t.isLocal ? `<button class="media-icon-btn" data-act="play" type="button" title="Play">${icon('play')}</button>
          <button class="media-icon-btn" data-act="queue" type="button" title="Add to queue">${icon('list-plus')}</button>` : ''}
        </div>
      </div>`;
  }

  function wireTracks(el) {
    el.querySelectorAll('.media-track').forEach((row) => {
      row.querySelectorAll('[data-act]').forEach((b) => b.addEventListener('click', (e) => {
        e.stopPropagation();
        const uri = row.dataset.uri;
        if (!uri) return;
        if (b.dataset.act === 'queue') MK.send('media.spotifyEnqueue', { uri, label: row.dataset.name });
        else if (row.dataset.context) MK.send('media.spotifyPlay', { contextUri: row.dataset.context, offsetUri: uri, label: row.dataset.name });
        else MK.send('media.spotifyPlay', { uri, label: row.dataset.name });
      }));
      row.addEventListener('dblclick', () => {
        const btn = row.querySelector('[data-act="play"]');
        if (btn) btn.click();
      });
    });
  }

  function renderSpPlaylists(body) {
    if (sp.openPlaylist) { renderSpPlaylistDetail(body); return; }
    const data = sp.playlists;
    if (!data) { body.innerHTML = spLoading('Loading your playlists…'); return; }
    if (data.error && !(data.items || []).length) { body.innerHTML = spError(data.error); return; }
    const items = data.items || [];
    if (items.length === 0) { body.innerHTML = spEmpty('layout-grid', 'No playlists', 'Playlists you create or follow in Spotify show up here.'); return; }
    body.innerHTML = `<div class="media-sp-grid">${items.map((p) => `
      <div class="media-sp-tile" data-id="${esc(p.id)}" tabindex="0">
        <div class="media-sp-cover">${imgOr(p.image, 'list-music')}
          <button class="media-sp-play" type="button" title="Play ${esc(p.name)}">${icon('play')}</button>
        </div>
        <strong title="${esc(p.name)}">${esc(p.name)}</strong>
        <span>${p.total ? `${p.total} ${p.total === 1 ? 'track' : 'tracks'}` : 'Playlist'}${p.owner ? ' · ' + esc(p.owner) : ''}</span>
      </div>`).join('')}</div>`;
    body.querySelectorAll('.media-sp-tile').forEach((tile) => {
      const p = items.find((x) => x.id === tile.dataset.id);
      tile.querySelector('.media-sp-play').addEventListener('click', (e) => {
        e.stopPropagation();
        MK.send('media.spotifyPlay', { contextUri: p.uri, label: p.name });
      });
      const open = () => {
        sp.openPlaylist = p;
        sp.playlist = null;
        MK.send('media.spotifyPlaylist', { id: p.id, offset: 0 });
        renderSpotify();
        const scroller = root.querySelector('.media-panel[data-panel="spotify"]');
        if (scroller) scroller.scrollIntoView({ block: 'start', behavior: 'smooth' });
      };
      tile.addEventListener('click', open);
      tile.addEventListener('keydown', (e) => { if (e.key === 'Enter') open(); });
    });
  }

  function renderSpPlaylistDetail(body) {
    const p = sp.openPlaylist;
    const data = sp.playlist && sp.playlist.id === p.id ? sp.playlist : null;
    const bound = MK.bindingsFor('media.spotify', 'playlist:' + p.id).length;
    body.innerHTML = `
      <div class="media-sp-detail">
        <button class="btn btn-ghost small media-sp-back" type="button">${icon('arrow-left')}All playlists</button>
        <div class="media-sp-detail-head">
          <div class="media-sp-detail-cover">${imgOr(p.image, 'list-music')}</div>
          <div class="media-sp-detail-info">
            <span class="badge accent">${icon('list-music')}Playlist</span>
            <h2>${esc(p.name)}</h2>
            ${p.description ? `<p class="media-sp-desc">${esc(p.description)}</p>` : ''}
            <p class="media-sp-meta">${esc(p.owner || '')}${p.total ? ` · ${p.total} ${p.total === 1 ? 'track' : 'tracks'}` : ''}</p>
            <div class="row media-sp-detail-actions">
              <button class="btn btn-primary" data-act="play" type="button">${icon('play')}Play</button>
              <button class="btn btn-ghost" data-act="bind" type="button" title="Play this playlist from a macro key">${icon('keyboard')}${bound ? `On ${bound} key${bound > 1 ? 's' : ''}` : 'Bind to key'}</button>
            </div>
          </div>
        </div>
        <div class="media-sp-tracks"></div>
      </div>`;
    body.querySelector('.media-sp-back').addEventListener('click', () => { sp.openPlaylist = null; sp.playlist = null; renderSpotify(); });
    body.querySelector('[data-act="play"]').addEventListener('click', () => MK.send('media.spotifyPlay', { contextUri: p.uri, label: p.name }));
    body.querySelector('[data-act="bind"]').addEventListener('click', () => MK.bindKey({ type: 'media.spotify', target: 'playlist:' + p.id, label: p.name, name: p.name }));
    const tracks = body.querySelector('.media-sp-tracks');
    if (!data) { tracks.innerHTML = spLoading('Loading tracks…'); return; }
    if (data.error) { tracks.innerHTML = spError(data.error); return; }
    if (!data.items.length) { tracks.innerHTML = spEmpty('list-music', 'This playlist is empty', 'Add songs to it in Spotify.'); return; }
    tracks.innerHTML = `<div class="media-track-list">${data.items.map((t, i) => trackRow(t, i, { number: true, offset: true, context: p.uri })).join('')}</div>` +
      (data.next ? `<div class="media-sp-more"><button class="btn btn-ghost small" type="button">Load more</button></div>` : '');
    wireTracks(tracks);
    const more = tracks.querySelector('.media-sp-more button');
    if (more) more.addEventListener('click', () => {
      more.disabled = true;
      more.innerHTML = '<span class="spinner"></span>';
      MK.send('media.spotifyPlaylist', { id: p.id, offset: data.items.length });
    });
  }

  let searchTimer = null;
  function renderSpSearch(body) {
    if (!body.querySelector('#mediaSpSearch')) {
      body.innerHTML = `
        <div class="media-sp-searchbar">
          ${icon('search')}
          <input class="text-input" id="mediaSpSearch" type="search" placeholder="Songs, albums, artists or playlists" autocomplete="off" spellcheck="false" />
        </div>
        <div class="media-sp-results"></div>`;
      const input = body.querySelector('#mediaSpSearch');
      input.value = sp.searchQ;
      input.addEventListener('input', () => {
        sp.searchQ = input.value;
        clearTimeout(searchTimer);
        const q = input.value.trim();
        if (!q) { sp.search = null; renderSpResults(body); return; }
        searchTimer = setTimeout(() => { sp.searching = true; renderSpResults(body); MK.send('media.spotifySearch', { q }); }, 350);
      });
      setTimeout(() => input.focus(), 30);
    }
    renderSpResults(body);
  }

  function renderSpResults(body) {
    const box = body.querySelector('.media-sp-results');
    if (!box) return;
    const r = sp.search;
    if (!sp.searchQ.trim()) { box.innerHTML = spEmpty('search', 'Search Spotify', 'Find songs, albums, artists and playlists, then play them or add them to the queue.'); return; }
    if (!r || r.q !== sp.searchQ.trim()) { box.innerHTML = spLoading('Searching…'); return; }
    if (r.error) { box.innerHTML = spError(r.error); return; }
    const total = r.tracks.length + r.albums.length + r.artists.length + r.playlists.length;
    if (total === 0) { box.innerHTML = spEmpty('search', 'Nothing found', `No results for "${r.q}".`); return; }
    const card = (x, sub, round) => `
      <div class="media-sp-tile ${round ? 'round' : ''}" data-uri="${esc(x.uri)}" data-name="${esc(x.name)}" data-type="${x.type}" data-id="${esc(x.id)}">
        <div class="media-sp-cover">${imgOr(x.image, x.type === 'artist' ? 'user' : x.type === 'album' ? 'disc' : 'list-music')}
          <button class="media-sp-play" type="button" title="Play ${esc(x.name)}">${icon('play')}</button>
        </div>
        <strong title="${esc(x.name)}">${esc(x.name)}</strong>
        <span>${esc(sub)}</span>
      </div>`;
    box.innerHTML = `
      ${r.tracks.length ? `<h4 class="media-sp-h">Songs</h4><div class="media-track-list">${r.tracks.map((t, i) => trackRow(t, i)).join('')}</div>` : ''}
      ${r.artists.length ? `<h4 class="media-sp-h">Artists</h4><div class="media-sp-grid small">${r.artists.map((a) => card(a, a.genres || 'Artist', true)).join('')}</div>` : ''}
      ${r.albums.length ? `<h4 class="media-sp-h">Albums</h4><div class="media-sp-grid small">${r.albums.map((a) => card(a, [a.year, a.artists].filter(Boolean).join(' · '))).join('')}</div>` : ''}
      ${r.playlists.length ? `<h4 class="media-sp-h">Playlists</h4><div class="media-sp-grid small">${r.playlists.map((p) => card(p, p.owner ? 'By ' + p.owner : 'Playlist')).join('')}</div>` : ''}`;
    wireTracks(box);
    box.querySelectorAll('.media-sp-tile').forEach((tile) => {
      const play = () => MK.send('media.spotifyPlay', { contextUri: tile.dataset.uri, label: tile.dataset.name });
      tile.querySelector('.media-sp-play').addEventListener('click', (e) => { e.stopPropagation(); play(); });
      tile.addEventListener('click', () => {
        if (tile.dataset.type === 'playlist') {
          const p = r.playlists.find((x) => x.id === tile.dataset.id);
          sp.openPlaylist = p;
          sp.playlist = null;
          spTab = 'playlists';
          store.set('spTab', spTab);
          MK.send('media.spotifyPlaylist', { id: p.id, offset: 0 });
          renderSpotify();
        } else {
          play();
        }
      });
    });
  }

  function renderSpQueue(body) {
    const q = sp.queue;
    if (!q) { body.innerHTML = spLoading('Loading the queue…'); return; }
    if (q.error) { body.innerHTML = spError(q.error); return; }
    if (!q.current && !q.items.length) { body.innerHTML = spEmpty('list-ordered', 'The queue is empty', 'Start something in Spotify, or add songs from search.'); return; }
    body.innerHTML = `
      ${q.current ? `<h4 class="media-sp-h">Now playing</h4><div class="media-track-list now">${trackRow(q.current, 0)}</div>` : ''}
      <h4 class="media-sp-h">Next up</h4>
      ${q.items.length ? `<div class="media-track-list">${q.items.map((t, i) => trackRow(t, i, { number: true })).join('')}</div>` : '<div class="list-empty">Nothing queued.</div>'}`;
    wireTracks(body);
  }

  function renderSpRecent(body) {
    const r = sp.recent;
    if (!r) { body.innerHTML = spLoading('Loading recently played…'); return; }
    if (r.error) { body.innerHTML = spError(r.error); return; }
    if (!r.items.length) { body.innerHTML = spEmpty('history', 'Nothing yet', 'Songs you play on Spotify appear here.'); return; }
    body.innerHTML = `<div class="media-track-list">${r.items.map((x, i) => trackRow(x.track, i, { time: x.playedAt })).join('')}</div>`;
    wireTracks(body);
  }

  function renderSpDevices(body) {
    const d = sp.devices;
    if (!d) { body.innerHTML = spLoading('Looking for devices…'); return; }
    if (d.error) { body.innerHTML = spError(d.error); return; }
    if (!d.items.length) {
      body.innerHTML = spEmpty('cast', 'No devices online', 'Open Spotify on this PC, your phone or a speaker, then press refresh.') +
        `<div class="media-sp-more"><button class="btn btn-ghost small" id="mediaSpOpenApp" type="button">${icon('external-link')}Open Spotify on this PC</button></div>`;
      body.querySelector('#mediaSpOpenApp').addEventListener('click', () => MK.send('media.spotifyOpenApp'));
      return;
    }
    body.innerHTML = `
      <p class="hint media-sp-devhint">Play commands from this page and your macro keys go to the device marked <b>Plays here</b>. Choosing a device also moves the current playback to it.</p>
      <div class="media-sp-devices">${d.items.map((x) => {
        const chosen = x.active || (!d.items.some((y) => y.active) && x.id === settings.spotifyDeviceId);
        return `
        <div class="media-sp-dev ${chosen ? 'active' : ''} ${x.restricted ? 'restricted' : ''}" data-id="${esc(x.id || '')}" data-name="${esc(x.name)}">
          <span class="media-sp-dev-icon">${icon(deviceIcon(x.type))}</span>
          <div class="media-sp-dev-main"><strong>${esc(x.name)}</strong><span>${esc(x.type ? x.type[0].toUpperCase() + x.type.slice(1) : 'Device')}${x.volume != null ? ` · Volume ${x.volume}%` : ''}${x.restricted ? ' · Cannot be controlled' : ''}</span></div>
          ${chosen ? `<span class="badge ok">${icon('check')}Plays here</span>` : (x.restricted || !x.id ? '' : `<button class="btn btn-ghost small" type="button">${icon('cast')}Play here</button>`)}
        </div>`;
      }).join('')}</div>`;
    body.querySelectorAll('.media-sp-dev button').forEach((b) => b.addEventListener('click', () => {
      const row = b.closest('.media-sp-dev');
      MK.send('media.spotifyTransfer', { deviceId: row.dataset.id, name: row.dataset.name });
      b.disabled = true;
      b.innerHTML = '<span class="spinner"></span>';
    }));
  }

  /* ---------- render ---------- */

  function renderPanels() {
    if (!root) return;
    if (tab === 'lyrics') renderLyrics();
    if (tab === 'history') renderHistory();
    if (tab === 'spotify') renderSpotify();
    if (tab === 'sessions') { renderSessions(); renderBindCounts(); }
  }

  function render() {
    renderWidget();
    if (!root) return;
    renderHero();
    if (tab === 'sessions') renderSessions();
    renderBindCounts();
  }

  function syncTicker() {
    const s = current();
    const playing = Boolean(s && s.playing && s.durationMs > 0);
    if (playing && !tick) tick = setInterval(updateProgress, 500);
    if (!playing && tick) { clearInterval(tick); tick = null; }
  }

  function onTrackMaybeChanged() {
    const s = current();
    const key = trackKey(s);
    const changed = key !== lyrics.key;
    syncLyrics();
    if (changed && root && tab === 'lyrics') renderLyrics();
    else if (!changed) syncLyricsTicker();
    syncSpotifyNow();
  }

  /* ---------- wiring ---------- */

  MK.registerView({
    id: 'media',
    title: 'Media',
    subtitle: 'Now playing, lyrics, history and Spotify',
    icon: 'disc',
    order: 35,
    mount,
    onShow() {
      viewVisible = true;
      MK.send('media.get');
      lyricIndex = -2;
      syncLyrics();
      renderPanels();
      if (tab === 'spotify') spotifyEnterTab();
    },
    onHide() {
      viewVisible = false;
      syncLyricsTicker();
    }
  });
  buildWidget();

  // Extra macro-key actions (play/pause, next and previous are the built-in "media" actions).
  MK.registerActions([
    { type: 'media.session', target: 'shuffle', label: 'Toggle shuffle', icon: 'shuffle', group: 'Media', description: 'Turn shuffle on or off in the current player' },
    { type: 'media.session', target: 'repeat', label: 'Cycle repeat', icon: 'repeat', group: 'Media', description: 'Repeat off, all, one track' },
    { type: 'media.spotify', target: 'open', label: 'Open Spotify', icon: 'music', group: 'Media', description: 'Open the Spotify app' },
    { type: 'media.spotify', target: 'like', label: 'Like / unlike song', icon: 'heart', group: 'Media', description: 'Add the Spotify song playing now to Liked Songs, or remove it (Spotify must be connected)' },
    { type: 'media.spotify', target: 'playlist:', label: 'Play Spotify playlist', icon: 'list-music', group: 'Media', hidden: true, matchAnyTarget: true, description: 'Play a playlist (choose one in Media > Spotify)' }
  ]);

  // Host messages; kept in a table so the test hook can replay sample payloads through the same code.
  const handlers = {};
  function on(type, fn) { handlers[type] = fn; MK.on(type, fn); }

  on('media.state', (payload) => {
    state = Object.assign({ sessions: [] }, payload);
    receivedAt = performance.now();
    render();
    syncTicker();
    onTrackMaybeChanged();
  });
  on('media.volume', (payload) => {
    volume = payload;
    renderVolume();
  });
  on('media.settings', (payload) => {
    settings = Object.assign(settings, payload);
    if (root) root.querySelector('#mediaLyricsSidebar').checked = Boolean(settings.lyricsInSidebar);
    syncLyrics();
    renderWidgetLyric(true);
  });
  on('media.lyrics', (payload) => {
    if (payload.key !== trackKey(current())) return;
    lyrics = Object.assign({ lines: [], plain: '' }, payload);
    lyricIndex = -2;
    renderLyrics();
    syncLyricsTicker();
  });
  on('media.history', (payload) => {
    history = payload;
    historyLoaded = true;
    if (root && tab === 'history') renderHistory();
  });
  on('media.spotify', (payload) => {
    const was = spotify.status;
    spotify = payload;
    if (spotify.status !== 'connected') {
      sp.playlists = sp.playlist = sp.openPlaylist = sp.search = sp.queue = sp.devices = sp.recent = sp.now = null;
      sp.nowKey = '';
    }
    if (root && tab === 'spotify') renderSpotify();
    if (was !== 'connected' && spotify.status === 'connected') {
      sp.nowKey = '';
      syncSpotifyNow();
      if (root && tab === 'spotify') spotifyEnterTab();
      if (historyLoaded && root && tab === 'history') renderHistory();
    }
    renderLike();
  });
  on('media.spotifyData', (payload) => {
    switch (payload.kind) {
      case 'playlists': sp.playlists = payload; break;
      case 'playlist':
        if (!sp.openPlaylist || sp.openPlaylist.id !== payload.id) return;
        if (payload.offset > 0 && sp.playlist && sp.playlist.id === payload.id && !payload.error) {
          payload.items = sp.playlist.items.concat(payload.items);
        }
        sp.playlist = payload;
        break;
      case 'search':
        if (payload.q !== sp.searchQ.trim()) return;
        sp.search = payload;
        sp.searching = false;
        break;
      case 'queue': sp.queue = payload; break;
      case 'devices': sp.devices = payload; break;
      case 'recent': sp.recent = payload; break;
      case 'now': sp.now = payload; renderLike(); return;
      default: return;
    }
    sp.loading[payload.kind] = false;
    if (root && tab === 'spotify' && spotify.status === 'connected') renderSpotify();
  });
  on('media.spotifyLiked', (payload) => {
    if (sp.now && sp.now.track && (payload.uri === sp.now.track.uri || !payload.uri)) sp.now.liked = payload.liked;
    renderLike();
  });
  MK.on('state', () => renderBindCounts());

  /* ---------- test hook (used by the isolated test build) ---------- */

  window.mkMediaTest = {
    /** Pretend a song is playing (no real player is touched): { title, artist, album, durationMs, positionMs, cover }. */
    fakeTrack(t) {
      fake = Object.assign({
        id: 'test', app: 'test', appName: 'Test player', isSpotify: false, status: 'playing', playing: true, rate: 1,
        canPlayPause: false, canNext: false, canPrev: false, canSeek: false, canShuffle: false, canRepeat: false, shuffle: false, repeat: 'none'
      }, t, { fake: true, receivedAt: performance.now() });
      heroKey = '';
      widgetKey = '';
      render();
      syncTicker();
      onTrackMaybeChanged();
      return trackKey(fake);
    },
    clear() { fake = null; heroKey = ''; widgetKey = ''; render(); syncTicker(); onTrackMaybeChanged(); },
    get lyrics() { return { status: lyrics.status, lines: lyrics.lines.length, index: lyricIndex, key: lyrics.key }; },
    setTab(id) { setTab(id); },
    setSpotifyTab(id) { spTab = id; store.set('spTab', id); renderSpotify(); },
    /** Feed a host message through the normal handler, e.g. emit('media.spotifyData', {...}). */
    emit(type, payload) { if (handlers[type]) handlers[type](payload); }
  };

  MK.send('media.get');
})();
