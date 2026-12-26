// Radio Station Console - phone / tablet remote.
// The player pushes its state live (/api/events); lists and actions go through /api/q/NAME.
// Ported from the BK Audio Player remote page (same protocol), reduced to what this app has.
(() => {
  'use strict';

  // the key from the link / QR code, remembered on this device: the page also opens without it next time
  const KEY_LS = 'rp-remote-key';
  const K = (() => {
    let k = new URLSearchParams(location.search).get('k') || '';
    try { if (k) localStorage.setItem(KEY_LS, k); else k = localStorage.getItem(KEY_LS) || ''; } catch (e) { /* private mode */ }
    return k;
  })();

  const $ = (s, r = document) => r.querySelector(s);
  const $$ = (s, r = document) => Array.from(r.querySelectorAll(s));
  const el = (tag, cls, text) => {
    const e = document.createElement(tag);
    if (cls) e.className = cls;
    if (text !== undefined && text !== null) e.textContent = text;
    return e;
  };
  const fmt = (s) => {
    if (!isFinite(s) || s < 0) s = 0;
    s = Math.floor(s);
    const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60), x = s % 60;
    return h ? `${h}:${String(m).padStart(2, '0')}:${String(x).padStart(2, '0')}` : `${m}:${String(x).padStart(2, '0')}`;
  };
  const debounce = (fn, ms) => { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; };
  const plural = (n, one, many) => `${n} ${n === 1 ? one : many}`;

  // ---------------- icons (static markup only; track names are never put into HTML) ----------------
  const ICON = {
    play: '<path d="M7 4.5v15l12-7.5z"/>',
    pause: '<path d="M7 4h3.5v16H7zM13.5 4H17v16h-3.5z"/>',
    prev: '<path d="M18 5v14L8 12z"/><path d="M6 5v14" stroke="currentColor" stroke-width="2.4"/>',
    next: '<path d="M6 5v14l10-7z"/><path d="M18 5v14" stroke="currentColor" stroke-width="2.4"/>',
    stop: '<rect x="6" y="6" width="12" height="12" rx="1.5" fill="currentColor" stroke="none"/>',
    fade: '<path d="M3 6h3l4 4 4 4h7"/><path d="M17 10l4 4-4 4"/>',
    shuffle: '<path d="M16 3h5v5"/><path d="M4 20 21 3"/><path d="M21 16v5h-5"/><path d="M15 15l6 6"/><path d="M4 4l5 5"/>',
    repeat: '<path d="M17 2l4 4-4 4"/><path d="M3 11V9a3 3 0 0 1 3-3h15"/><path d="M7 22l-4-4 4-4"/><path d="M21 13v2a3 3 0 0 1-3 3H3"/>',
    back10: '<path d="M4.5 12a7.5 7.5 0 1 0 2.2-5.3L4.5 9"/><path d="M4.5 4.5V9H9"/><text x="13" y="15.6" text-anchor="middle" font-size="7.5" font-weight="700" font-family="Arial, sans-serif" fill="currentColor" stroke="none">10</text>',
    fwd10: '<path d="M19.5 12a7.5 7.5 0 1 1-2.2-5.3L19.5 9"/><path d="M19.5 4.5V9H15"/><text x="11" y="15.6" text-anchor="middle" font-size="7.5" font-weight="700" font-family="Arial, sans-serif" fill="currentColor" stroke="none">10</text>',
    vol: '<path d="M4 9v6h4l5 4V5L8 9z"/><path d="M16.5 8.5a5 5 0 0 1 0 7M19 6a8.5 8.5 0 0 1 0 12" fill="none" stroke="currentColor" stroke-width="2"/>',
    mute: '<path d="M4 9v6h4l5 4V5L8 9z"/><path d="M17 9l5 6M22 9l-5 6" fill="none" stroke="currentColor" stroke-width="2"/>',
    lock: '<path d="M8 11V7a4 4 0 0 1 8 0v4" fill="none" stroke="currentColor" stroke-width="2"/><rect x="5" y="11" width="14" height="10" rx="2"/>',
    plus: '<path d="M12 5v14M5 12h14"/>',
    playNext: '<path d="M4 6h10M4 12h10M4 18h6"/><path d="M15 15l5 3-5 3z" fill="currentColor" stroke="none"/>',
    up: '<path d="M12 19V5M6 11l6-6 6 6"/>',
    down: '<path d="M12 5v14M6 13l6 6 6-6"/>',
    top: '<path d="M5 4h14M12 20V8M7 13l5-5 5 5"/>',
    bottom: '<path d="M5 20h14M12 4v12M7 11l5 5 5-5"/>',
    trash: '<path d="M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3"/>',
  };
  const ic = (n) => `<svg viewBox="0 0 24 24" aria-hidden="true">${ICON[n] || ''}</svg>`;

  // ---------------- toast ----------------
  let toastTimer, lastToast = '', lastToastAt = 0;
  function toast(msg, bad) {
    if (!msg) return;
    if (msg === lastToast && Date.now() - lastToastAt < 1500) return;   // an answer and the player's own message are shown once
    lastToast = msg; lastToastAt = Date.now();
    const t = $('#toast');
    t.textContent = msg;
    t.classList.toggle('bad', !!bad);
    t.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove('show'), 2800);
  }

  // ---------------- talking to the player ----------------
  function keyGone() {
    $('#gone').hidden = false;
    try { if (es) es.close(); } catch (e) { /* already closed */ }
  }
  async function api(path, opts = {}) {
    const headers = Object.assign({ 'X-Key': K }, opts.headers || {});
    const r = await fetch('/api/' + path, Object.assign({ cache: 'no-store' }, opts, { headers }));
    if (r.status === 401) { keyGone(); throw new Error('wrong key'); }
    let j = {};
    try { j = await r.json(); } catch (e) { /* no body */ }
    if (r.status === 429) j = { ok: false, error: 'Too many wrong keys - wait a minute' };
    return j;
  }
  // a simple command: /api/NAME?value=...
  async function cmd(name, value) {
    try {
      const j = await api(name + (value !== undefined ? '?value=' + encodeURIComponent(value) : ''));
      if (j.ok === false && j.error) toast(j.error, true);
      return j;
    } catch (e) {
      if (e.message !== 'wrong key') toast('Not connected to the player', true);
      return { ok: false };
    }
  }
  // a request answered by the player: /api/q/NAME
  async function q(name, params = {}, quiet = false) {
    try {
      const j = await api('q/' + name, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(params) });
      if (!quiet) {
        if (j.ok === false) toast(j.error || 'That did not work', true);
        else if (j.msg) toast(j.msg);
      }
      return j;
    } catch (e) {
      if (!quiet && e.message !== 'wrong key') toast('Not connected to the player', true);
      return { ok: false };
    }
  }

  // ---------------- live state ----------------
  let st = {}, stAt = 0, es = null, connected = false;
  let seenQv = -1, queueStale = true;

  function setConn(ok) {
    connected = ok;
    $('#conn').classList.toggle('off', !ok);
    $('#conn').title = ok ? 'Connected' : 'Not connected';
    $('#banner').hidden = ok;
  }
  function connect() {
    if (!window.EventSource) { poll(); setInterval(poll, 1000); return; }
    es = new EventSource('/api/events?k=' + encodeURIComponent(K));
    es.addEventListener('state', (e) => { try { onState(JSON.parse(e.data)); } catch (err) { /* bad frame */ } setConn(true); });
    es.addEventListener('toast', (e) => { try { toast(JSON.parse(e.data).msg); } catch (err) { /* bad frame */ } });
    es.onopen = () => setConn(true);
    es.onerror = () => {
      setConn(false);
      if (es.readyState === 2) {     // closed for good (the player restarted, or the key is wrong): check the key, try again
        fetch('/api/status', { headers: { 'X-Key': K }, cache: 'no-store' })
          .then((r) => { if (r.status === 401) keyGone(); else setTimeout(connect, 2000); }, () => setTimeout(connect, 3000));
      }
    };
  }
  async function poll() {            // browsers without live updates
    try { onState(await api('status')); setConn(true); } catch (e) { setConn(false); }
  }

  function onState(s) {
    st = s || {};
    stAt = performance.now();
    renderNow();
    if (st.qv !== seenQv) { queueStale = true; if (tab === 'queue') loadQueue(); }
  }
  const livePos = () => {
    const d = st.duration || 0;
    const p = (st.position || 0) + (st.playing ? (performance.now() - stAt) / 1000 : 0);
    return d ? Math.min(p, d) : p;
  };
  const setRange = (el, frac) => {
    frac = Math.max(0, Math.min(1, frac || 0));
    el.value = String(Math.round(frac * Number(el.max)));
    el.style.setProperty('--p', (frac * 100).toFixed(2) + '%');
  };

  // ---------------- now playing ----------------
  let dragSeek = false, dragVol = false, autoBusy = false;
  const BADGE = { playing: 'On air', paused: 'Paused', stopped: 'Stopped' };

  function renderNow() {
    const state = st.state || 'stopped';
    const b = $('#badge');
    b.className = 'badge ' + state;
    b.textContent = BADGE[state] || state;
    $('#npTitle').textContent = st.title || (connected || st.state ? 'Nothing on air' : 'Connecting...');
    $('#npArtist').textContent = st.artist || '';
    $('#bPlay').innerHTML = ic(st.playing ? 'pause' : 'play');
    $('#bLoop').classList.toggle('on', !!st.loop);
    $('#bLoop').setAttribute('aria-pressed', st.loop ? 'true' : 'false');
    if (!dragVol || st.volumeLocked) setVolume(st.volume === undefined ? 80 : st.volume);
    // locked on the player (the padlock beside its speaker): the slider stands still and a padlock takes the speaker's place
    $('#bMute').innerHTML = ic(st.volumeLocked ? 'lock' : st.muted ? 'mute' : 'vol');
    $('#bMute').setAttribute('aria-label', st.volumeLocked ? 'The volume is locked on the player' : 'Mute');
    $('#vol').disabled = !!st.volumeLocked;
    $('#seek').disabled = !st.duration;
    if (!autoBusy) $('#autoSw').checked = !!st.auto;
    $('#autoText').textContent = st.auto ? (st.autoStatus || 'Auto mode is on') : "Plays the day's schedule by itself";

    if (st.appName) {
      $('#appTitle').textContent = st.appName;
    }
    document.title = (st.title ? (st.playing ? '▶ ' : '❚❚ ') + st.title + ' - ' : '') + (st.appName || 'Radio Station Console');

    // up next
    const next = st.nextItems || [];
    $('#nextCard').hidden = !next.length;
    const nl = $('#nextList');
    nl.replaceChildren(...next.slice(0, 3).map((t) => {
      const r = el('div', 'row');
      const tt = el('div', 't');
      tt.append(el('div', 'name', t.title || '(untitled)'), el('div', 'sub', t.artist || ''));
      r.append(tt, el('span', 'dur', t.at ? t.at.slice(0, 5) : (t.dur ? fmt(t.dur) : '')));
      return r;
    }));
    $('#qCount').textContent = st.queue ? `(${st.queue})` : '';
    tick();
  }
  function setVolume(v) {
    $('#vol').value = String(v);
    $('#vol').style.setProperty('--p', v + '%');
    $('#volNum').textContent = String(v);
  }
  function tick() {
    const d = st.duration || 0, p = livePos();
    if (!dragSeek) { setRange($('#seek'), d ? p / d : 0); $('#cur').textContent = fmt(p); }
    $('#left').textContent = d ? '-' + fmt(d - p) : '';
  }
  setInterval(tick, 250);

  // icons on the static buttons
  $('#bPlay').innerHTML = ic('play');
  $('#bPrev').innerHTML = ic('prev');
  $('#bNext').innerHTML = ic('next');
  $('#bBack').innerHTML = ic('back10');
  $('#bFwd').innerHTML = ic('fwd10');
  $('#bMute').innerHTML = ic('vol');
  $('#bStop .ico').innerHTML = ic('stop');
  $('#bFade .ico').innerHTML = ic('fade');
  $('#bShuffle .ico').innerHTML = ic('shuffle');
  $('#bLoop .ico').innerHTML = ic('repeat');

  $$('[data-cmd]').forEach((b) => b.addEventListener('click', () => {
    const c = b.dataset.cmd, v = b.dataset.v;
    if (c === 'playpause' && (st.playing || st.state === 'paused' || st.queue)) {                                   // show the change at once, the player's state follows
      st.playing = !st.playing; st.state = st.playing ? 'playing' : 'paused';
      st.position = livePos(); stAt = performance.now(); renderNow();
    }
    cmd(c, v);
  }));

  // Stop / Fade end the broadcast: ask first so that a stray tap does not take the station off air
  function confirmEnd(title, label, name) {
    sheet(title, 'The track on air will stop' + (name === 'fade' ? ' after a fade-out.' : '.') + (st.auto ? ' Auto mode is switched off too.' : ''),
      [{ label, icon: name === 'fade' ? 'fade' : 'stop', danger: true, run: () => cmd(name) }]);
  }
  $('#bStop').addEventListener('click', () => confirmEnd('Stop playing?', 'Stop now', 'stop'));
  $('#bFade').addEventListener('click', () => confirmEnd('Fade out and stop?', 'Fade out and stop', 'fade'));
  $('#bShuffle').addEventListener('click', async () => { const j = await cmd('shuffle'); if (j.ok) toast('Shuffled the songs that have not played yet'); });
  $('#bLoop').addEventListener('click', () => cmd('loop'));
  $('#bMute').addEventListener('click', () => st.volumeLocked ? toast('The volume is locked on the player', true) : cmd('mute'));

  const seek = $('#seek');
  seek.addEventListener('input', () => {
    dragSeek = true;
    const f = seek.value / Number(seek.max);
    seek.style.setProperty('--p', (f * 100) + '%');
    $('#cur').textContent = fmt(f * (st.duration || 0));
  });
  seek.addEventListener('change', () => {
    const s = (seek.value / Number(seek.max)) * (st.duration || 0);
    dragSeek = false;
    if (st.duration) { cmd('seek', s.toFixed(1)); st.position = s; stAt = performance.now(); }
  });

  const vol = $('#vol');
  const sendVol = debounce((v) => { cmd('volume', v); setTimeout(() => { dragVol = false; }, 500); }, 120);
  vol.addEventListener('input', () => {
    dragVol = true;
    const v = Number(vol.value);
    vol.style.setProperty('--p', v + '%');
    $('#volNum').textContent = String(v);
    sendVol(v);
  });

  $('#autoSw').addEventListener('change', async (e) => {
    const on = e.target.checked;
    autoBusy = true;
    const j = await q('auto', { on });
    autoBusy = false;
    if (j.ok && j.auto !== undefined) { st.auto = j.auto; st.autoStatus = j.autoStatus; renderNow(); }
    else $('#autoSw').checked = !!st.auto;                      // did not work: show what the player really has
  });

  // ---------------- action sheet ----------------
  let sheetActions = [];
  function sheet(title, sub, actions) {
    $('#sheetTitle').textContent = title;
    $('#sheetSub').textContent = sub || '';
    sheetActions = actions.filter(Boolean);
    $('#sheetBody').replaceChildren(...sheetActions.map((a, i) => {
      const b = el('button', 'sheet-btn' + (a.primary ? ' primary' : '') + (a.danger ? ' danger' : ''));
      b.dataset.i = String(i);
      if (a.icon) b.insertAdjacentHTML('afterbegin', ic(a.icon));
      b.append(el('span', '', a.label));
      return b;
    }));
    $('#sheet').hidden = false;
  }
  const closeSheet = () => { $('#sheet').hidden = true; };
  document.addEventListener('keydown', (e) => { if (e.key === 'Escape') closeSheet(); });
  $('#sheet').addEventListener('click', (e) => {
    if (e.target === $('#sheet') || e.target.closest('#sheetCancel')) return closeSheet();
    const b = e.target.closest('[data-i]');
    if (!b) return;
    const a = sheetActions[Number(b.dataset.i)];
    closeSheet();
    if (a && a.run) a.run();
  });

  // ---------------- tabs ----------------
  let tab = 'queue';
  function showTab(name) {
    tab = name;
    $$('.tabs button').forEach((b) => { const on = b.dataset.tab === name; b.classList.toggle('on', on); b.setAttribute('aria-selected', on ? 'true' : 'false'); });
    $$('.view').forEach((v) => v.classList.toggle('on', v.dataset.view === name));
    if (name === 'queue' && queueStale) loadQueue();
    if (name === 'library') $('#libQ').focus({ preventScroll: true });
  }
  $$('.tabs button').forEach((b) => b.addEventListener('click', () => showTab(b.dataset.tab)));

  // ---------------- queue ----------------
  let queue = { items: [] }, qShow = 300;
  async function loadQueue() {
    const r = await q('queue', {}, true);
    if (!r.ok) return;
    queue = r; seenQv = r.version; queueStale = false;
    renderQueue();
  }
  function trackRow(t, i, extra) {
    const r = el('div', 'row' + (extra || ''));
    const num = el('span', 'num', t.current ? '▶' : String(i + 1));
    const tt = el('div', 't');
    tt.append(el('div', 'name', t.title || '(untitled)'), el('div', 'sub', [t.artist, t.album].filter(Boolean).join(' · ')));
    r.append(num, tt);
    return r;
  }
  function renderQueue() {
    const items = queue.items || [];
    const list = $('#qList');
    $('#qCount').textContent = items.length ? `(${items.length})` : '';
    if (!items.length) { list.replaceChildren(el('div', 'empty', 'The queue is empty. Add songs from the Library.')); $('#qMore').hidden = true; return; }
    const cur = items.findIndex((t) => t.current);
    const n = Math.min(items.length, Math.max(qShow, cur + 40));
    list.replaceChildren(...items.slice(0, n).map((t, i) => {
      const r = trackRow(t, i, ' tap' + (t.current ? ' cur' : '') + (t.played ? ' played' : '') + (t.missing ? ' missing' : ''));
      const d = el('span', 'dur', t.current ? '' : (t.at ? t.at.slice(0, 5) : (t.dur ? fmt(t.dur) : '')));
      r.append(d);
      r.dataset.i = String(i);
      return r;
    }));
    $('#qMore').hidden = n >= items.length;
    $('#qMore').textContent = `Show more (${items.length - n} left)`;
  }
  $('#qList').addEventListener('click', (e) => {
    const row = e.target.closest('.row');
    if (!row || row.dataset.i === undefined) return;
    const t = queue.items[Number(row.dataset.i)];
    if (t) queueSheet(t);
  });
  $('#qMore').addEventListener('click', () => { qShow += 300; renderQueue(); });
  $('#qFind').addEventListener('click', () => {
    const r = $('#qList .row.cur');
    if (r) r.scrollIntoView({ block: 'center', behavior: 'smooth' }); else toast('Nothing is on air');
  });
  $('#qClear').addEventListener('click', () => sheet('Clear the queue?', 'Everything except the track on air is removed.',
    [{ label: 'Clear the queue', icon: 'trash', danger: true, run: () => q('clearQueue') }]));

  function queueSheet(t) {
    const sub = [t.artist, t.album].filter(Boolean).join(' · ');
    if (t.current) {
      sheet(t.title, sub + (sub ? ' · ' : '') + 'on air now', [{ label: 'Restart this song', icon: 'play', primary: true, run: () => q('playAt', { id: t.id }) }]);
      return;
    }
    sheet(t.title, sub, [
      { label: 'Play now', icon: 'play', primary: true, run: () => q('playAt', { id: t.id }) },
      !t.played && { label: 'Play next', icon: 'playNext', run: () => q('nextAt', { id: t.id }) },
      !t.played && { label: 'Move up', icon: 'up', run: () => q('moveAt', { id: t.id, to: 'up' }, true) },
      !t.played && { label: 'Move down', icon: 'down', run: () => q('moveAt', { id: t.id, to: 'down' }, true) },
      !t.played && { label: 'Move to the top of the queue', icon: 'top', run: () => q('moveAt', { id: t.id, to: 'top' }, true) },
      !t.played && { label: 'Move to the bottom', icon: 'bottom', run: () => q('moveAt', { id: t.id, to: 'bottom' }, true) },
      { label: 'Remove from the queue', icon: 'trash', danger: true, run: () => q('removeAt', { id: t.id }) },
    ]);
  }

  // ---------------- library search ----------------
  let libToken = 0;
  async function libSearch() {
    const text = $('#libQ').value.trim();
    const list = $('#libList'), info = $('#libInfo');
    const my = ++libToken;
    if (!text) {
      info.textContent = '';
      list.replaceChildren(el('div', 'empty', 'Type a title, artist or album to search the music library.'));
      return;
    }
    const r = await q('search', { q: text, limit: 60 }, true);
    if (my !== libToken || !r.ok) return;
    const items = r.items || [];
    info.textContent = items.length ? (r.more ? `First ${items.length} songs - type more to narrow it down` : plural(items.length, 'song', 'songs')) : '';
    if (!items.length) { list.replaceChildren(el('div', 'empty', 'No songs found.')); return; }
    list.replaceChildren(...items.map((t) => {
      const r2 = el('div', 'row');
      const tt = el('div', 't');
      const sub = [t.artist, t.album].filter(Boolean).join(' · ');
      tt.append(el('div', 'name', t.title || '(untitled)'), el('div', 'sub', sub + (t.kind && t.kind !== 'song' ? (sub ? ' · ' : '') + t.kind : '')));
      const add = el('button', 'rbtn', 'Add');
      add.setAttribute('aria-label', 'Add ' + (t.title || 'song') + ' to the end of the queue');
      add.addEventListener('click', () => q('add', { id: t.id, how: 'add' }));
      const nx = el('button', 'rbtn go', 'Play next');
      nx.setAttribute('aria-label', 'Play ' + (t.title || 'song') + ' next');
      nx.addEventListener('click', () => q('add', { id: t.id, how: 'next' }));
      r2.append(tt, el('span', 'dur', t.dur ? fmt(t.dur) : ''), add, nx);
      return r2;
    }));
  }
  const libSearchSoon = debounce(libSearch, 300);
  $('#libQ').addEventListener('input', libSearchSoon);
  $('#libQ').addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); $('#libQ').blur(); libSearch(); } });
  libSearch();

  // ---------------- YouTube (BK Audio Player's phone YouTube pane) ----------------
  $('#ytAdd').addEventListener('click', async () => {
    const text = $('#ytText').value.trim();
    if (!text) { toast('Paste a YouTube link first', true); return; }
    const b = $('#ytAdd');
    b.disabled = true; b.textContent = 'Reading the links…';
    const j = await q('youtube', { text, mode: $('#ytMode').value, where: $('#ytWhere').value });
    b.disabled = false; b.textContent = 'Add to the queue';
    if (j.ok) $('#ytText').value = '';
  });

  // ---------------- start ----------------
  if (!K) keyGone();
  else connect();
})();
