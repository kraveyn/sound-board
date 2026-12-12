// Sound Board Connector
// Tells the Sound Board widget (running on this PC) which tabs are making sound, with their titles,
// and fades single tabs out and back in when the widget asks. It only ever talks to 127.0.0.1.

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
  switch (msg.type) {
    case 'ping':
      send({ type: 'pong' });
      break;
    case 'mute':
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
  // stop every fade still on its way down (nothing gets muted after this) and give those pages their volume back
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
async function loadState() {
  if (loaded) return;
  loaded = true;
  try {
    const s = await chrome.storage.session.get('lastAudible');
    lastAudible = Object.assign({}, s.lastAudible || {}, lastAudible);
  } catch (e) {}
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
    if (t.audible) lastAudible[t.id] = now;
    const heard = lastAudible[t.id];
    if (!t.audible && !byUs && !(heard && now - heard < LINGER_MS)) continue;
    out.push({
      id: t.id,
      windowId: t.windowId,
      title: t.title || '',
      url: t.url || t.pendingUrl || '',
      favIconUrl: favicon(t.favIconUrl),
      audible: !!t.audible,
      muted: !!(t.mutedInfo && t.mutedInfo.muted),
      mutedByUs: byUs,
      active: !!t.active,
      lastAudible: heard || 0,
    });
  }
  for (const id of Object.keys(lastAudible)) if (!openIds.has(id)) delete lastAudible[id];
  chrome.storage.session.set({ lastAudible }).catch(() => {});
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
    if (info.audible) lastAudible[tabId] = Date.now();
    ensureConnected();
    scheduleSnapshot(0);
  } else if ('mutedInfo' in info || 'title' in info || 'url' in info || 'favIconUrl' in info) {
    scheduleSnapshot(200);
  }
});
chrome.tabs.onRemoved.addListener((tabId) => { delete lastAudible[tabId]; scheduleSnapshot(0); });
chrome.tabs.onReplaced.addListener(() => scheduleSnapshot(0));

chrome.alarms.onAlarm.addListener((a) => { if (a.name === ALARM) ensureConnected(); });
chrome.runtime.onStartup.addListener(ensureConnected);
chrome.runtime.onInstalled.addListener(ensureConnected);

chrome.alarms.get(ALARM).then((a) => {
  if (!a) chrome.alarms.create(ALARM, { periodInMinutes: 0.5 });
});

chrome.action.onClicked.addListener(() => { ensureConnected(); scheduleSnapshot(0); });

ensureConnected();
