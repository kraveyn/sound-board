// Sound Board Connector
// Tells the Sound Board widget (running on this PC) which tabs are making sound, with their titles, and
// pauses single tabs (fading them out first) and plays them again when the widget asks. It only ever
// talks to 127.0.0.1.

const PORTS = [47731, 47732, 47733, 47734];
const LINGER_MS = 30 * 60 * 1000;      // a tab that played recently stays listed (as idle) this long
const ALARM = 'soundboard-reconnect';

let ws = null;
let open = false;
let connecting = false;
let portIndex = 0;
let sendTimer = null;
let refreshTimer = null;
let lastAudible = {};                   // tabId -> last time it was heard
let loaded = false;

// ---------------------------------------------------------------------------------------------
// Which browser are we in? (the widget uses this to stop listing the whole browser as one source)
// ---------------------------------------------------------------------------------------------
function browserName() {
  const brands = ((navigator.userAgentData && navigator.userAgentData.brands) || []).map((b) => b.brand);
  const ua = navigator.userAgent || '';
  const has = (re) => brands.some((b) => re.test(b));
  if (has(/Opera GX/i)) return 'Opera GX';
  if (has(/Opera/i) || / OPR\//.test(ua)) return 'Opera';
  if (has(/Brave/i) || navigator.brave) return 'Brave';
  if (has(/Edge/i) || / Edg\//.test(ua)) return 'Microsoft Edge';
  if (has(/Vivaldi/i) || /Vivaldi/.test(ua)) return 'Vivaldi';
  if (has(/Google Chrome/i)) return 'Google Chrome';
  return 'Chromium';
}

// ---------------------------------------------------------------------------------------------
// Connection to the widget
// ---------------------------------------------------------------------------------------------
function connect() {
  if (open || connecting) return;
  connecting = true;
  const port = PORTS[portIndex % PORTS.length];
  let sock;
  try {
    sock = new WebSocket(`ws://127.0.0.1:${port}/soundboard`);
  } catch (e) {
    connecting = false;
    portIndex++;
    return;
  }
  const giveUp = setTimeout(() => { try { sock.close(); } catch (e) {} }, 2500);

  sock.onopen = () => {
    clearTimeout(giveUp);
    ws = sock;
    open = true;
    connecting = false;
    send({ type: 'hello', browser: browserName(), version: chrome.runtime.getManifest().version });
    scheduleSnapshot(0);
    clearInterval(refreshTimer);
    refreshTimer = setInterval(() => scheduleSnapshot(0), 5000);
  };

  sock.onmessage = (ev) => {
    let msg;
    try { msg = JSON.parse(ev.data); } catch (e) { return; }
    handle(msg);
  };

  sock.onclose = () => {
    clearTimeout(giveUp);
    const wasOpen = ws === sock && open;
    if (ws === sock) { ws = null; open = false; }
    connecting = false;
    clearInterval(refreshTimer);
    if (wasOpen) {
      releaseAll();                     // the widget went away: never leave a tab muted
      setTimeout(connect, 1000);
    } else {
      portIndex++;
      // try the other ports quickly, then back off
      setTimeout(connect, portIndex % PORTS.length === 0 ? 4000 : 150);
    }
  };

  sock.onerror = () => {};              // onclose follows
}

function send(msg) {
  if (!open || !ws) return;
  try { ws.send(JSON.stringify(msg)); } catch (e) {}
}

function ensureConnected() {
  if (!open && !connecting) connect();
}

async function handle(msg) {
  await loadState();
  switch (msg.type) {
    case 'ping':
      send({ type: 'pong' });
      break;
    case 'hold':
      if (msg.hold) await holdTab(msg.tabId, msg.fadeMs);
      else await releaseTab(msg.tabId, msg.fadeMs);
      break;
    case 'levels':
      await setLevels(msg.levels, true);
      break;
    case 'mute':                        // from an older widget (0.2), which can only fade and mute
      await setMuted(msg.tabId, !!msg.muted, msg.fadeMs);
      break;
    case 'focus':
      try {
        const tab = await chrome.tabs.update(msg.tabId, { active: true });
        if (tab) await chrome.windows.update(tab.windowId, { focused: true });
      } catch (e) {}
      break;
  }
}

function mutedByUs(tab) {
  const mi = tab.mutedInfo || {};
  return !!(mi.muted && mi.reason === 'extension' && mi.extensionId === chrome.runtime.id);
}

// The same grouping the widget uses: lower-case host without www./m./mobile., so www.youtube.com and m.youtube.com are one site.
function hostKey(url) {
  if (!url) return null;
  try {
    const u = new URL(url);
    if (u.protocol === 'file:') return 'local-file';
    if (u.protocol !== 'http:' && u.protocol !== 'https:') return null;
    let h = u.hostname.toLowerCase();
    for (const p of ['www.', 'm.', 'mobile.']) {
      if (h.startsWith(p) && h.length > p.length + 3) { h = h.slice(p.length); break; }
    }
    return h;
  } catch (e) {
    return null;
  }
}

const clampMs = (ms) => Math.max(0, Math.min(10000, Number(ms) || 0));

// ---------------------------------------------------------------------------------------------
// The page side (page.js, in each page's own world). It turns the page's <video> and <audio> up and
// down, pauses them and plays them again, while the page keeps seeing its own volume.
// ---------------------------------------------------------------------------------------------
function pageCall(op, args) {           // runs inside the page
  const api = window.__soundBoardPage;
  if (!api) return { missing: true };
  try { return api.call(op, args) || null; } catch (e) { return null; }
}

// Calls op in every frame of the tab and adds up the answers. Null when the tab can't be reached
// (the browser's own pages, the web store).
async function page(tabId, op, args = []) {
  const target = { tabId, allFrames: true };
  const run = () => chrome.scripting.executeScript({ target, world: 'MAIN', func: pageCall, args: [op, args] });
  let results;
  try {
    results = await run();
    if ((results || []).some((r) => r && r.result && r.result.missing)) {
      // a tab that was open before the connector was installed or updated: add the page side now
      await chrome.scripting.executeScript({ target, world: 'MAIN', files: ['page.js'], injectImmediately: true });
      results = await run();
    }
  } catch (e) {
    return null;
  }
  const sum = { playing: 0, paused: 0, played: 0, wait: 0, modes: [] };
  for (const r of results || []) {
    const v = r && r.result;
    if (!v || typeof v !== 'object' || v.missing) continue;
    for (const k of ['playing', 'paused', 'played']) if (Number.isFinite(v[k])) sum[k] += v[k];
    if (Number.isFinite(v.wait)) sum.wait = Math.max(sum.wait, Math.min(10000, v.wait));
    if (typeof v.mode === 'string') sum.modes.push(v.mode);
  }
  return sum;
}

// ---------------------------------------------------------------------------------------------
// Pausing one tab
// When something higher plays, the widget asks to hold a tab: what is playing in it fades out and is
// paused. When that stops, it is played again and fades back in. Only what was playing gets paused, and
// only what we paused gets played again; anyone pressing play in the meantime wins. Sound the page
// can't pause (some games and players) gets the tab muted instead.
// ---------------------------------------------------------------------------------------------
const held = new Map();                 // tabId -> 'fading' | 'paused' | 'muted' | 'left'
const holdGen = new Map();              // tabId -> number of the newest hold or release request
let holdSeq = 0;
const SETTLE_MS = 2600;                 // the browser's "makes sound" flag trails the sound itself by about this much

function setHeld(tabId, state) {
  if (state) held.set(tabId, state);
  else held.delete(tabId);
  chrome.storage.session.set({ held: Object.fromEntries(held) }).catch(() => {});
  scheduleSnapshot(30);
}

const isUserMuted = (tab) => !!(tab.mutedInfo && tab.mutedInfo.muted) && !mutedByUs(tab);

async function holdTab(tabId, fadeMs) {
  const ms = clampMs(fadeMs);
  const gen = ++holdSeq;
  holdGen.set(tabId, gen);
  const current = () => holdGen.get(tabId) === gen;
  try {
    const was = held.get(tabId);
    if (was === 'paused' || was === 'muted') return;          // held already
    let tab = await chrome.tabs.get(tabId);
    if (isUserMuted(tab)) { setHeld(tabId, 'left'); return; }  // muted by the user: quiet, and theirs
    if (mutedByUs(tab)) { setHeld(tabId, 'muted'); return; }   // still muted from an earlier run

    const r = await page(tabId, 'hold', [ms]);
    if (!current()) return;
    if (r && r.modes.includes('paused')) { setHeld(tabId, 'paused'); return; }   // the page still holds it from before
    if (!r || r.playing === 0) {
      // nothing in the page to pause: if it still makes sound (a game, a web player), mute it; if not, leave it be
      if (tab.audible) { await chrome.tabs.update(tabId, { muted: true }); setHeld(tabId, 'muted'); }
      else setHeld(tabId, 'left');
      return;
    }
    setHeld(tabId, 'fading');
    if (r.wait > 0) await sleep(r.wait + 30);
    if (!current()) return;

    const p = await page(tabId, 'pause');
    if (!current()) return;
    if (!p || p.paused === 0) {
      // it stopped by itself on the way down
      await page(tabId, 'reset');
      tab = await chrome.tabs.get(tabId);
      if (tab.audible) { await chrome.tabs.update(tabId, { muted: true }); setHeld(tabId, 'muted'); }
      else setHeld(tabId, 'left');
      return;
    }
    setHeld(tabId, 'paused');

    // Did it really go quiet? Sound the page can't pause keeps the tab "audible": mute that.
    await sleep(SETTLE_MS);
    if (!current() || held.get(tabId) !== 'paused') return;
    tab = await chrome.tabs.get(tabId);
    if (!tab.audible || tab.mutedInfo.muted) return;
    const s = await page(tabId, 'state');
    if (!current()) return;
    if (s && s.playing > 0 && s.modes.includes('free')) setHeld(tabId, 'left');   // someone pressed play again
    else await chrome.tabs.update(tabId, { muted: true });                          // still 'paused', and muted too
  } catch (e) {
  } finally {
    scheduleSnapshot(30);
  }
}

async function releaseTab(tabId, fadeMs) {
  const ms = clampMs(fadeMs);
  const gen = ++holdSeq;
  holdGen.set(tabId, gen);
  const was = held.get(tabId);
  setHeld(tabId, null);                 // let go from here on, so a new hold that arrives meanwhile starts afresh
  try {
    const tab = await chrome.tabs.get(tabId);
    const ourMute = mutedByUs(tab);
    if (ourMute && was !== 'paused') {
      await page(tabId, 'rise', [ms]);                       // silences the page and starts turning it up...
      if (holdGen.get(tabId) === gen) await chrome.tabs.update(tabId, { muted: false });   // ...as the tab is heard again
    } else {
      await page(tabId, 'release', [ms]);                    // plays what the page paused (if anything) and fades it up
      if (ourMute && holdGen.get(tabId) === gen) await chrome.tabs.update(tabId, { muted: false });
    }
  } catch (e) {
  } finally {
    scheduleSnapshot(30);
  }
}

// Someone pressed play in a tab we paused: it plays now, and we won't touch it until it is let go.
async function checkResumed(tabId) {
  if (held.get(tabId) !== 'paused') return;
  const s = await page(tabId, 'state');
  if (s && s.playing > 0 && s.modes.includes('free') && held.get(tabId) === 'paused') setHeld(tabId, 'left');
}

// ---------------------------------------------------------------------------------------------
// Levels for sites, set with each source's own volume bar in the widget
// ---------------------------------------------------------------------------------------------
let levels = {};                        // host -> 0..1 (missing = full)

async function setLevels(next, all) {
  const clean = {};
  for (const [h, v] of Object.entries(next || {})) {
    const n = Number(v);
    if (Number.isFinite(n) && n >= 0 && n < 1) clean[h] = Math.round(n * 100) / 100;
  }
  await loadState();
  const prev = levels;
  levels = clean;
  await chrome.storage.local.set({ levels: clean }).catch(() => {});   // pages read it as they load (content.js)
  const hosts = new Set([...Object.keys(prev), ...Object.keys(clean)].filter((h) => all ? h in clean || prev[h] !== clean[h] : prev[h] !== clean[h]));
  if (hosts.size === 0) return;
  const tabs = await chrome.tabs.query({});
  await Promise.all(
    tabs
      .filter((t) => hosts.has(hostKey(t.url || t.pendingUrl)))
      .map((t) => page(t.id, 'level', [clean[hostKey(t.url || t.pendingUrl)] ?? 1])),
  );
}

// ---------------------------------------------------------------------------------------------
// Fading one tab
// The browser can only mute a whole tab, so the fade itself happens inside the page: the page's own
// <video> and <audio> elements are turned down (or up) step by step, and the tab is muted once it is
// silent. While a tab stays faded it is simply muted, with the page's own volume put back as it was,
// so the site never sees a changed setting. Sound a page makes some other way (some games) can't be
// turned down from outside, so that is muted when the fade would end.
// ---------------------------------------------------------------------------------------------
const fading = new Map();               // tabId -> { dir: 'out' | 'in', gen }
let fadeGen = 0;

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// Runs inside the page, in every frame, in the connector's own isolated world (so the page's scripts
// can't see it). It keeps its state on that world's window between calls. Returns how many media
// elements are playing out loud, and how long the fade it started will take.
function pageFade(op, ms) {
  const S = globalThis.__soundBoardFade || (globalThis.__soundBoardFade = { gain: 1, timer: 0, base: new WeakMap(), last: new WeakMap() });
  const media = () => document.querySelectorAll('video, audio');
  const apply = () => {
    const f = S.gain * S.gain;                     // sounds even, like the widget's own fades
    for (const el of media()) {
      const last = S.last.get(el);
      // the first time we see it, or the page changed the volume itself since: that is the page's own level
      if (!S.base.has(el) || (last !== undefined && Math.abs(el.volume - last) > 0.002)) S.base.set(el, el.volume);
      const want = Math.min(1, Math.max(0, S.base.get(el) * f));
      if (Math.abs(el.volume - want) > 0.0005) {
        try { el.volume = want; } catch (e) {}
      }
      S.last.set(el, el.volume);
    }
  };
  const sounding = () => {
    let n = 0;
    for (const el of media()) {
      const level = S.base.has(el) ? S.base.get(el) : el.volume;
      if (!el.paused && !el.ended && !el.muted && level > 0) n++;
    }
    return n;
  };

  clearInterval(S.timer);
  S.timer = 0;
  if (op === 'reset') {
    S.gain = 1;
    apply();
    return { count: sounding(), wait: 0 };
  }
  if (op === 'in') S.gain = 0;                     // the tab is about to be unmuted: start from silence
  const from = S.gain;
  const to = op === 'out' ? 0 : 1;                 // 'out' goes down; 'in' and 'up' (from where it is) go up
  const span = Math.max(0, ms) * Math.abs(to - from);
  const t0 = performance.now();
  const tick = () => {
    const k = span > 0 ? Math.min(1, (performance.now() - t0) / span) : 1;
    S.gain = from + (to - from) * k;
    apply();
    if (k >= 1) {
      clearInterval(S.timer);
      S.timer = 0;
    }
  };
  tick();
  if (S.gain !== to) S.timer = setInterval(tick, 20);
  return { count: sounding(), wait: span };
}

async function rampTab(tabId, op, ms) {
  try {
    const results = await chrome.scripting.executeScript({ target: { tabId, allFrames: true }, func: pageFade, args: [op, ms] });
    let count = 0;
    let wait = 0;
    for (const r of results || []) {
      if (!r || !r.result) continue;
      count += r.result.count || 0;
      wait = Math.max(wait, r.result.wait || 0);
    }
    return { count, wait };
  } catch (e) {
    return { count: 0, wait: 0 };       // a page we can't reach (the browser's own pages, the web store)
  }
}

async function setMuted(tabId, muted, fadeMs) {
  const ms = Math.max(0, Math.min(10000, Number(fadeMs) || 0));
  const dir = muted ? 'out' : 'in';
  const prev = fading.get(tabId);
  if (prev && prev.dir === dir) return;  // already on its way there
  const gen = ++fadeGen;
  fading.set(tabId, { dir, gen });
  const current = () => { const f = fading.get(tabId); return !!f && f.gen === gen; };
  try {
    const tab = await chrome.tabs.get(tabId);
    const isMuted = !!(tab.mutedInfo && tab.mutedInfo.muted);
    if (muted) {
      if (isMuted) return;               // already quiet, whether we or the user muted it
      const ramp = ms > 0 ? await rampTab(tabId, 'out', ms) : { count: 0, wait: 0 };
      if (ramp.count > 0 && ramp.wait > 0) await sleep(ramp.wait);
      if (!current()) return;            // asked to come back on the way down: that request takes over
      await chrome.tabs.update(tabId, { muted: true });
      if (ramp.count > 0 && current()) await rampTab(tabId, 'reset', 0);   // muted now, so give the page its own volume back
    } else if (mutedByUs(tab)) {
      // only undo our own mutes; a tab the user muted stays muted
      if (ms > 0) await rampTab(tabId, 'in', ms);              // silences the page and starts turning it up...
      if (!current()) return;
      await chrome.tabs.update(tabId, { muted: false });       // ...the moment the tab can be heard again
    } else if (prev && prev.dir === 'out') {
      await rampTab(tabId, 'up', ms);    // caught on the way down, before the mute: turn it back up from there
    }
  } catch (e) {
  } finally {
    if (current()) fading.delete(tabId);
    scheduleSnapshot(30);
  }
}

async function releaseAll() {
  // The widget went away: play again everything we paused, and never leave a tab muted or turned down.
  await loadState();
  const ours = [...held.entries()].filter(([, h]) => h !== 'left').map(([id]) => id);
  await Promise.all(ours.map((id) => releaseTab(id, 300)));
  held.clear();
  chrome.storage.session.set({ held: {} }).catch(() => {});
  // from an older widget: stop every fade still on its way down and give those pages their volume back
  const halfway = [...fading.entries()].filter(([, f]) => f.dir === 'out').map(([id]) => id);
  fading.clear();
  await Promise.all(halfway.map((id) => rampTab(id, 'reset', 0)));
  try {
    const tabs = await chrome.tabs.query({ muted: true });
    await Promise.all(tabs.filter(mutedByUs).map((t) => chrome.tabs.update(t.id, { muted: false }).catch(() => {})));
  } catch (e) {}
}

// ---------------------------------------------------------------------------------------------
// Tab snapshots
// ---------------------------------------------------------------------------------------------
let loading = null;
function loadState() {
  if (loaded) return Promise.resolve();
  if (!loading) {
    loading = (async () => {
      try {
        const s = await chrome.storage.session.get(['lastAudible', 'held']);
        lastAudible = Object.assign({}, s.lastAudible || {}, lastAudible);
        for (const [id, h] of Object.entries(s.held || {})) if (!held.has(Number(id))) held.set(Number(id), h);
      } catch (e) {}
      try {
        const l = await chrome.storage.local.get('levels');
        if (l && l.levels && typeof l.levels === 'object') levels = l.levels;
      } catch (e) {}
      loaded = true;
    })();
  }
  return loading;
}

function favicon(url) {
  if (!url) return '';
  if (url.startsWith('data:') && url.length > 60000) return '';
  return url;
}

async function snapshot() {
  await loadState();
  const now = Date.now();
  const tabs = await chrome.tabs.query({});
  const out = [];
  const openIds = new Set();
  for (const t of tabs) {
    openIds.add(String(t.id));
    const byUs = mutedByUs(t);
    const hold = held.get(t.id) || null;
    if (t.audible) lastAudible[t.id] = now;
    const heard = lastAudible[t.id];
    if (!t.audible && !byUs && !hold && !(heard && now - heard < LINGER_MS)) continue;
    out.push({
      id: t.id,
      windowId: t.windowId,
      title: t.title || '',
      url: t.url || t.pendingUrl || '',
      favIconUrl: favicon(t.favIconUrl),
      audible: !!t.audible,
      muted: !!(t.mutedInfo && t.mutedInfo.muted),
      mutedByUs: byUs,
      hold,
      active: !!t.active,
      lastAudible: heard || 0,
    });
  }
  for (const id of Object.keys(lastAudible)) if (!openIds.has(id)) delete lastAudible[id];
  for (const id of [...held.keys()]) if (!openIds.has(String(id))) held.delete(id);
  chrome.storage.session.set({ lastAudible, held: Object.fromEntries(held) }).catch(() => {});
  return out;
}

// Sends at most one snapshot per wait: a page that keeps changing its title can't hold them off forever.
let sendAt = 0;
function scheduleSnapshot(delay) {
  if (!open) return;
  const at = Date.now() + delay;
  if (sendTimer && at >= sendAt) return;   // one is already on its way, and sooner
  clearTimeout(sendTimer);
  sendAt = at;
  sendTimer = setTimeout(async () => {
    sendTimer = null;
    try { send({ type: 'tabs', tabs: await snapshot() }); } catch (e) {}
  }, delay);
}

// ---------------------------------------------------------------------------------------------
// Events (registered at the top level so they wake the service worker)
// ---------------------------------------------------------------------------------------------
chrome.tabs.onUpdated.addListener((tabId, info) => {
  if ('audible' in info) {
    if (info.audible) {
      lastAudible[tabId] = Date.now();
      loadState().then(() => checkResumed(tabId)).catch(() => {});
    }
    ensureConnected();
    scheduleSnapshot(0);
  } else if ('mutedInfo' in info || 'title' in info || 'url' in info || 'favIconUrl' in info) {
    scheduleSnapshot(200);
  }
});
chrome.tabs.onRemoved.addListener((tabId) => {
  delete lastAudible[tabId];
  if (held.delete(tabId)) chrome.storage.session.set({ held: Object.fromEntries(held) }).catch(() => {});
  holdGen.delete(tabId);
  scheduleSnapshot(0);
});
chrome.tabs.onReplaced.addListener(() => scheduleSnapshot(0));

chrome.alarms.onAlarm.addListener((a) => { if (a.name === ALARM) ensureConnected(); });
chrome.runtime.onStartup.addListener(ensureConnected);
chrome.runtime.onInstalled.addListener(ensureConnected);

chrome.alarms.get(ALARM).then((a) => {
  if (!a) chrome.alarms.create(ALARM, { periodInMinutes: 0.5 });
});

chrome.action.onClicked.addListener(() => { ensureConnected(); scheduleSnapshot(0); });

ensureConnected();
