// Sound Board Connector
// A small remote control for the Sound Board app on this PC. It tells the app which tabs make sound, with their
// titles, and carries out the app's requests on single tabs: fade the page's own players, pause them, play them
// again, mute the tab. The app decides what to do and when; this only does it, so a new Sound Board rarely needs
// a new connector. It only ever talks to 127.0.0.1.
//
// Messages (JSON over a WebSocket on 127.0.0.1)
//   to the app:   hello, tabs, result, access, updating, updateFailed, pong
//   from the app: welcome, ping, tab, levels, focus, update, askAccess
//   from its own pages (content.js): tabLevel, which asks for the volume this tab was given on its row

const B = globalThis.browser || globalThis.chrome;
const PROTOCOL = 2;
const FEATURES = ['tabs', 'focus', 'mute', 'page', 'levels', 'update', 'access', 'tabLevels', 'transport'];
const PORTS = [47731, 47732, 47733, 47734];
const LINGER_MS = 30 * 60 * 1000;      // a tab that played recently stays listed (as idle) this long
const ALARM = 'soundboard-reconnect';
const ALL_SITES = { origins: ['<all_urls>'] };
const VERSION = B.runtime.getManifest().version;
const FIREFOX = /\bFirefox\//.test(navigator.userAgent || '');

let ws = null;
let open = false;
let connecting = false;
let portIndex = 0;
let sendTimer = null;
let refreshTimer = null;
let keepAlive = null;
let lastAudible = {};                   // tabId -> last time it was heard
let loaded = false;

// ---------------------------------------------------------------------------------------------
// Which browser are we in? (the app uses this to stop listing the whole browser as one source)
// ---------------------------------------------------------------------------------------------
function browserName() {
  const brands = ((navigator.userAgentData && navigator.userAgentData.brands) || []).map((b) => b.brand);
  const ua = navigator.userAgent || '';
  const has = (re) => brands.some((b) => re.test(b));
  if (FIREFOX) return 'Firefox';
  if (has(/Opera GX/i)) return 'Opera GX';
  if (has(/Opera/i) || / OPR\//.test(ua)) return 'Opera';
  if (has(/Brave/i) || navigator.brave) return 'Brave';
  if (has(/Edge/i) || / Edg\//.test(ua)) return 'Microsoft Edge';
  if (has(/Vivaldi/i) || /Vivaldi/.test(ua)) return 'Vivaldi';
  if (has(/Google Chrome/i)) return 'Google Chrome';
  return 'Chromium';
}

// ---------------------------------------------------------------------------------------------
// Connection to the app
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
    hello().then(() => scheduleSnapshot(0));
    clearInterval(refreshTimer);
    refreshTimer = setInterval(() => scheduleSnapshot(0), 5000);
    // Firefox puts an idle background page to sleep, which would drop the connection; a small call now and then
    // keeps it awake while the app is there (Chrome keeps it awake for the connection itself)
    clearInterval(keepAlive);
    if (FIREFOX) keepAlive = setInterval(() => { B.runtime.getPlatformInfo().catch(() => {}); }, 20000);
  };

  sock.onmessage = (ev) => {
    let msg;
    try { msg = JSON.parse(ev.data); } catch (e) { return; }
    handle(msg).catch(() => {});
  };

  sock.onclose = () => {
    clearTimeout(giveUp);
    const wasOpen = ws === sock && open;
    if (ws === sock) { ws = null; open = false; }
    connecting = false;
    clearInterval(refreshTimer);
    clearInterval(keepAlive);
    if (wasOpen) {
      releaseAll();                     // the app went away: never leave a tab paused or muted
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

async function installType() {
  try { return (await B.management.getSelf()).installType || 'unknown'; } catch (e) { return 'unknown'; }
}

async function hello() {
  send({
    type: 'hello',
    browser: browserName(),
    version: VERSION,
    protocol: PROTOCOL,
    features: FEATURES,
    install: await installType(),        // development = loaded from a folder; normal = from a store
    access: { sites: await hasAccess() },
  });
}

async function handle(msg) {
  await loadState();
  switch (msg.type) {
    case 'ping':
      send({ type: 'pong' });
      break;
    case 'tab':
      await runTab(msg);
      break;
    case 'levels':
      await setLevels(msg.levels, !!msg.keep);
      break;
    case 'focus':
      try {
        const tab = await B.tabs.update(msg.tabId, { active: true });
        if (tab) await B.windows.update(tab.windowId, { focused: true });
      } catch (e) {}
      break;
    case 'update':
      await selfUpdate(String(msg.version || ''));
      break;
    case 'askAccess':
      await openAccessPage();
      break;
  }
}

function mutedByUs(tab) {
  const mi = tab.mutedInfo || {};
  return !!(mi.muted && mi.reason === 'extension' && mi.extensionId === B.runtime.id);
}

// The same grouping the app uses: lower-case host without www./m./mobile., so www.youtube.com and m.youtube.com are one site.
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

async function injectPage(target) {
  try {
    await B.scripting.executeScript({ target, world: 'MAIN', files: ['page.js'], injectImmediately: true });
  } catch (e) {
    await B.scripting.executeScript({ target, world: 'MAIN', files: ['page.js'] });   // a browser without injectImmediately
  }
}

// ---------------------------------------------------------------------------------------------
// The widget's buttons (controls.js, in each page's own world): play, pause, next, previous, and which of them work.
// ---------------------------------------------------------------------------------------------
function controlsCall(op) {             // runs inside the page
  const api = window.__soundBoardControls;
  if (!api) return { missing: true };
  try { return api.call(op, []) || null; } catch (e) { return null; }
}

async function controls(tabId, op) {
  const target = { tabId, allFrames: true };
  const run = () => B.scripting.executeScript({ target, world: 'MAIN', func: controlsCall, args: [op] });
  let results;
  try {
    results = await run();
    if ((results || []).some((r) => r && r.result && r.result.missing)) {
      // a page that was open before this connector: add its buttons now (the site's own next and previous show up
      // as its player sets them again, its on-page buttons straight away)
      try {
        await B.scripting.executeScript({ target, world: 'MAIN', files: ['controls.js'], injectImmediately: true });
      } catch (e) {
        await B.scripting.executeScript({ target, world: 'MAIN', files: ['controls.js'] });
      }
      results = await run();
    }
  } catch (e) {
    return null;
  }
  const sum = { frames: 0, done: 0, media: false, next: false, prev: false };
  for (const r of results || []) {
    const v = r && r.result;
    if (!v || typeof v !== 'object' || v.missing) continue;
    sum.frames++;
    if (Number.isFinite(v.done)) sum.done += v.done;
    for (const k of ['media', 'next', 'prev']) if (v[k]) sum[k] = true;
  }
  return sum;
}

// What the buttons can do in each tab that plays, asked again when its page changes or every few seconds
const caps = new Map();                 // tabId -> { url, at, media, next, prev }
const CAPS_FRESH_MS = 6000;

async function capsOf(t) {
  const url = t.url || t.pendingUrl || '';
  const known = caps.get(t.id);
  if (known && known.url === url && Date.now() - known.at < CAPS_FRESH_MS) return known;
  const r = await controls(t.id, 'caps');
  const fresh = { url, at: Date.now(), media: !!(r && r.media), next: !!(r && r.next), prev: !!(r && r.prev) };
  caps.set(t.id, fresh);
  return fresh;
}

// Calls op in every frame of the tab and adds up the answers. Null when the tab can't be reached (the browser's
// own pages, the web store, or no site access).
async function page(tabId, op, args = []) {
  const target = { tabId, allFrames: true };
  const run = () => B.scripting.executeScript({ target, world: 'MAIN', func: pageCall, args: [op, args] });
  let results;
  try {
    results = await run();
    if ((results || []).some((r) => r && r.result && r.result.missing)) {
      // a tab that was open before the connector got site access, or before it was installed or updated: add the page side now
      await injectPage(target);
      results = await run();
    }
  } catch (e) {
    return null;
  }
  const sum = { frames: 0, playing: 0, paused: 0, played: 0, wait: 0, modes: [] };
  for (const r of results || []) {
    const v = r && r.result;
    if (!v || typeof v !== 'object' || v.missing) continue;
    sum.frames++;
    for (const k of ['playing', 'paused', 'played']) if (Number.isFinite(v[k])) sum[k] += v[k];
    if (Number.isFinite(v.wait)) sum.wait = Math.max(sum.wait, Math.min(10000, v.wait));
    if (typeof v.mode === 'string') sum.modes.push(v.mode);
  }
  return sum;
}

// ---------------------------------------------------------------------------------------------
// Requests from the app for one tab: a list of steps, run in order, answered with each step's result and the
// tab's state afterwards. Steps: hold [ms] (fade out what plays), pause, release [ms] (play what we paused and
// fade it up), rise [ms] (from silence up), reset, state, level [0..1], tabLevel [0..1] (the tab's own volume, which
// it keeps through reloads while it stays on the same site), mute, unmute.
// ---------------------------------------------------------------------------------------------
const PAGE_STEPS = new Set(['hold', 'pause', 'release', 'rise', 'reset', 'state', 'level']);
const BUTTON_STEPS = new Set(['play', 'stop', 'next', 'prev']);   // the widget's own buttons (connector 0.6)
const touched = new Set();              // tabs whose page we turned down or paused: let go of them if the app goes away

function saveTouched() {
  B.storage.session.set({ touched: [...touched] }).catch(() => {});
}

async function runStep(tabId, op, arg) {
  if (op === 'tabLevel') {
    const n = Number(arg);
    if (!Number.isFinite(n)) return null;
    await loadState();                  // the other tabs' own volumes first, so saving keeps them
    let tab;
    try { tab = await B.tabs.get(tabId); } catch (e) { return null; }
    const host = hostKey(tab.url || tab.pendingUrl);
    if (!host) return null;
    const v = Math.round(Math.max(0, Math.min(1, n)) * 100) / 100;
    tabLevels[tabId] = { host, v };
    saveTabLevels();
    return page(tabId, 'level', [v]);
  }
  if (op === 'mute' || op === 'unmute') {
    try {
      const tab = await B.tabs.get(tabId);
      if (op === 'unmute' && !mutedByUs(tab)) return { ok: true };   // only ever undo our own mutes; one the user made stays
      if (op === 'mute' && tab.mutedInfo && tab.mutedInfo.muted) return { ok: true };
      await B.tabs.update(tabId, { muted: op === 'mute' });
      return { ok: true };
    } catch (e) {
      return null;
    }
  }
  if (BUTTON_STEPS.has(op)) {
    const r = await controls(tabId, op);
    caps.delete(tabId);                 // a new track may offer other buttons
    scheduleSnapshot(400);
    return r;
  }
  if (!PAGE_STEPS.has(op)) return null;
  const r = await page(tabId, op, op === 'level' ? [Number(arg)] : op === 'hold' || op === 'release' || op === 'rise' ? [clampMs(arg)] : []);
  if (op === 'hold' || op === 'pause') touched.add(tabId);
  else if (op === 'release' || op === 'reset' || op === 'rise') touched.delete(tabId);
  return r;
}

async function runTab(msg) {
  const tabId = Number(msg.tabId);
  const results = [];
  for (const step of Array.isArray(msg.steps) ? msg.steps : []) {
    if (!Array.isArray(step) || typeof step[0] !== 'string') { results.push(null); continue; }
    results.push(await runStep(tabId, step[0], step[1]));
  }
  saveTouched();
  let tab = null;
  try {
    const t = await B.tabs.get(tabId);
    tab = { audible: !!t.audible, muted: !!(t.mutedInfo && t.mutedInfo.muted), mutedByUs: mutedByUs(t) };
  } catch (e) {}
  send({ type: 'result', id: msg.id, tabId, steps: results, tab });
  scheduleSnapshot(30);
}

async function releaseAll() {
  // The app went away: play again everything we paused, and never leave a tab muted or turned down.
  await loadState();
  const ids = [...touched];
  touched.clear();
  saveTouched();
  await Promise.all(ids.map((id) => page(id, 'release', [300])));
  try {
    const tabs = await B.tabs.query({ muted: true });
    await Promise.all(tabs.filter(mutedByUs).map((t) => B.tabs.update(t.id, { muted: false }).catch(() => {})));
  } catch (e) {}
}

// ---------------------------------------------------------------------------------------------
// Volumes, set with each row's own volume bar in the app. A site has a level its new tabs and pages start at; a tab
// that was given a volume of its own keeps that one, through reloads, for as long as it stays on the same site.
// ---------------------------------------------------------------------------------------------
let levels = {};                        // host -> 0..1 (missing = full)
let tabLevels = {};                     // tabId -> { host, v }: a tab's own volume

function saveTabLevels() {
  B.storage.session.set({ tabLevels }).catch(() => {});
}

// The volume a tab was given on its own row, or null (then its site's level counts).
function ownLevel(tab) {
  const e = tab && tabLevels[tab.id];
  return e && e.host === hostKey(tab.url || tab.pendingUrl) ? e.v : null;
}

// keep: the site's level changed for its next tabs and pages, while the tabs open now keep the level they have (the app
// just gave one of them its own volume). Otherwise every open tab of a site takes the site's level, unless it has its own.
async function setLevels(next, keep) {
  const clean = {};
  for (const [h, v] of Object.entries(next || {})) {
    const n = Number(v);
    if (Number.isFinite(n) && n >= 0 && n < 1) clean[h] = Math.round(n * 100) / 100;
  }
  await loadState();
  const prev = levels;
  levels = clean;
  await B.storage.local.set({ levels: clean }).catch(() => {});   // pages read it as they load (content.js)
  const hosts = new Set([...Object.keys(prev), ...Object.keys(clean)].filter((h) => keep ? prev[h] !== clean[h] : h in clean || prev[h] !== clean[h]));
  if (hosts.size === 0) return;
  const tabs = await B.tabs.query({});
  const affected = tabs.filter((t) => hosts.has(hostKey(t.url || t.pendingUrl)) && ownLevel(t) === null);
  if (keep) {
    for (const t of affected) tabLevels[t.id] = { host: hostKey(t.url || t.pendingUrl), v: prev[hostKey(t.url || t.pendingUrl)] ?? 1 };
    if (affected.length) {
      saveTabLevels();
      scheduleSnapshot(0);
    }
    return;
  }
  if (!(await hasAccess())) return;
  await Promise.all(affected.map((t) => page(t.id, 'level', [clean[hostKey(t.url || t.pendingUrl)] ?? 1])));
}

// ---------------------------------------------------------------------------------------------
// Site access. The connector can list tabs and mute them on its own; to fade, pause and play inside a page it
// needs the person's OK for sites, asked for once with the browser's own question (access.html). Until then the
// app mutes tabs instead of pausing them.
// ---------------------------------------------------------------------------------------------
const SCRIPTS = [
  { id: 'sb-page', js: ['page.js'], world: 'MAIN' },
  { id: 'sb-controls', js: ['controls.js'], world: 'MAIN' },
  { id: 'sb-level', js: ['content.js'] },
];

async function hasAccess() {
  try { return await B.permissions.contains(ALL_SITES); } catch (e) { return false; }
}

// The page side goes into every page as it starts, once there is site access.
async function ensureScripts() {
  const ok = await hasAccess();
  let have = [];
  try { have = await B.scripting.getRegisteredContentScripts(); } catch (e) {}
  if (!ok) {
    if (have.length) await B.scripting.unregisterContentScripts({ ids: have.map((s) => s.id) }).catch(() => {});
    return false;
  }
  for (const s of SCRIPTS) {
    if (have.some((h) => h.id === s.id)) continue;
    const base = { ...s, matches: ['<all_urls>'], runAt: 'document_start', allFrames: true };
    try {
      await B.scripting.registerContentScripts([{ ...base, matchOriginAsFallback: true }]);   // also about:blank and srcdoc frames
    } catch (e) {
      try { await B.scripting.registerContentScripts([base]); } catch (e2) {}
    }
  }
  return true;
}

async function onAccessChanged() {
  const ok = await ensureScripts();
  send({ type: 'access', sites: ok });
  if (ok) {
    await setLevels(levels, false);
    // tabs that have a volume of their own get it in their pages too
    const tabs = await B.tabs.query({}).catch(() => []);
    await Promise.all(tabs.filter((t) => ownLevel(t) !== null).map((t) => page(t.id, 'level', [ownLevel(t)])));
  }
  scheduleSnapshot(0);
}

async function openAccessPage() {
  const url = B.runtime.getURL('access.html');
  try {
    const tabs = await B.tabs.query({});
    const there = tabs.find((t) => (t.url || '').startsWith(url));
    if (there) {
      await B.tabs.update(there.id, { active: true });
      await B.windows.update(there.windowId, { focused: true });
      return;
    }
  } catch (e) {}
  try {
    await B.windows.create({ url, type: 'popup', width: 480, height: 600, focused: true });
  } catch (e) {
    try { await B.tabs.create({ url }); } catch (e2) {}
  }
}

// ---------------------------------------------------------------------------------------------
// Updating itself. A connector loaded from the app's folder ("Load unpacked") reloads from that folder when the app
// says it holds a newer one, so updating Sound Board updates the connector too. One from a store updates through
// the store instead.
// ---------------------------------------------------------------------------------------------
async function selfUpdate(target) {
  if (!target || target === VERSION) return;
  if ((await installType()) !== 'development') {
    send({ type: 'updateFailed', version: VERSION, wanted: target, reason: 'store' });
    return;
  }
  let last = null;
  try { last = (await B.storage.local.get('update')).update; } catch (e) {}
  if (last && last.target === target && Date.now() - last.at < 10 * 60 * 1000) {
    // reloaded for this version a moment ago and came back as the same one: these files are not the app's
    send({ type: 'updateFailed', version: VERSION, wanted: target, reason: 'files' });
    return;
  }
  await B.storage.local.set({ update: { target, from: VERSION, at: Date.now() } }).catch(() => {});
  send({ type: 'updating', version: VERSION, wanted: target });
  await releaseAll();
  setTimeout(() => B.runtime.reload(), 150);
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
        const s = await B.storage.session.get(['lastAudible', 'touched', 'held', 'tabLevels']);
        lastAudible = Object.assign({}, s.lastAudible || {}, lastAudible);
        if (s.tabLevels && typeof s.tabLevels === 'object') tabLevels = Object.assign({}, s.tabLevels, tabLevels);
        for (const id of s.touched || []) touched.add(Number(id));
        for (const id of Object.keys(s.held || {})) touched.add(Number(id));   // left by connector 0.3
      } catch (e) {}
      try {
        const l = await B.storage.local.get(['levels', 'update']);
        if (l && l.levels && typeof l.levels === 'object') levels = l.levels;
        if (l && l.update && l.update.target === VERSION) await B.storage.local.remove('update');   // that update worked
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
  const tabs = await B.tabs.query({});
  const out = [];
  const openIds = new Set();
  for (const t of tabs) {
    openIds.add(String(t.id));
    const byUs = mutedByUs(t);
    if (t.audible) lastAudible[t.id] = now;
    const heard = lastAudible[t.id];
    if (!t.audible && !byUs && !touched.has(t.id) && !(heard && now - heard < LINGER_MS)) continue;
    const own = ownLevel(t);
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
      ...(own !== null ? { level: own } : {}),
    });
  }
  // which of the widget's buttons work in each, asked of all the tabs at once
  const asked = await Promise.all(out.map((o) => capsOf(tabs.find((t) => t.id === o.id))));
  out.forEach((o, i) => { o.controls = { media: asked[i].media, next: asked[i].next, prev: asked[i].prev }; });
  for (const id of Object.keys(lastAudible)) if (!openIds.has(id)) delete lastAudible[id];
  let dropped = false;
  for (const id of Object.keys(tabLevels)) if (!openIds.has(id)) { delete tabLevels[id]; dropped = true; }
  if (dropped) saveTabLevels();
  for (const id of [...touched]) if (!openIds.has(String(id))) touched.delete(id);
  B.storage.session.set({ lastAudible, touched: [...touched] }).catch(() => {});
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
// Events (registered at the top level so they wake the background)
// ---------------------------------------------------------------------------------------------
B.tabs.onUpdated.addListener((tabId, info) => {
  if ('audible' in info) {
    if (info.audible) lastAudible[tabId] = Date.now();
    ensureConnected();
    scheduleSnapshot(0);
  } else if ('mutedInfo' in info || 'title' in info || 'url' in info || 'favIconUrl' in info) {
    scheduleSnapshot(200);
  }
});
B.tabs.onRemoved.addListener((tabId) => {
  delete lastAudible[tabId];
  caps.delete(tabId);
  if (touched.delete(tabId)) saveTouched();
  if (tabLevels[tabId]) {
    delete tabLevels[tabId];
    saveTabLevels();
  }
  scheduleSnapshot(0);
});

// A page of a tab that has its own volume asks for it as it starts (content.js), so a reload doesn't lose it.
B.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg || msg.type !== 'tabLevel' || !sender || sender.id !== B.runtime.id || !sender.tab) return false;
  loadState().then(() => reply({ level: ownLevel(sender.tab) }), () => reply({ level: null }));
  return true;                          // answers once the state is loaded
});
B.tabs.onReplaced.addListener(() => scheduleSnapshot(0));

B.permissions.onAdded.addListener(() => { onAccessChanged().catch(() => {}); });
B.permissions.onRemoved.addListener(() => { onAccessChanged().catch(() => {}); });

B.alarms.onAlarm.addListener((a) => { if (a.name === ALARM) ensureConnected(); });
B.runtime.onStartup.addListener(ensureConnected);
B.runtime.onInstalled.addListener(async (details) => {
  ensureConnected();
  const ok = await ensureScripts();
  // first install: ask for site access right away, in its own small window
  if (!ok && details && details.reason === 'install') await openAccessPage();
});

B.alarms.get(ALARM).then((a) => {
  if (!a) B.alarms.create(ALARM, { periodInMinutes: 0.5 });
});

B.action.onClicked.addListener(async () => {
  ensureConnected();
  scheduleSnapshot(0);
  if (!(await hasAccess())) await openAccessPage();
});

loadState();
ensureScripts();
ensureConnected();
