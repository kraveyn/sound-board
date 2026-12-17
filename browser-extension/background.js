// Sound Board Connector
// A small remote control for the Sound Board app on this PC. It tells the app which tabs make sound, with their
// titles, and carries out the app's requests on single tabs: fade the page's own players, pause them, play them
// again, mute the tab. The app decides what to do and when; this only does it, so a new Sound Board rarely needs
// a new connector. It only ever talks to 127.0.0.1, and only once it is paired with the app (pairing.js): each
// connection starts with both sides proving they hold the key from pairing, the app first. Until the app has proved
// itself, the connector sends nothing about tabs and obeys nothing.
//
// Messages (JSON over a WebSocket on 127.0.0.1)
//   proving it:   from the app auth {nonce}; to it auth {clientId, nonce, mac}; from it auth_ok {mac}
//   pairing:      to the app pair_init, pair_confirm; from it pair_challenge, pair_ok
//   to the app:   hello, tabs, result, access, updating, updateFailed, pong
//   from the app: welcome, ping, tab, levels, focus, update, askAccess
//   from its own pages: tabLevel (content.js), which asks for the volume this tab was given on its row;
//   pair and status (pair.html)

if (typeof importScripts === 'function' && !globalThis.SoundBoardPairing) importScripts('pairing.js');   // Firefox lists it in its manifest
const SBP = globalThis.SoundBoardPairing;
const B = globalThis.browser || globalThis.chrome;
const PROTOCOL = 2;
const FEATURES = ['tabs', 'focus', 'mute', 'page', 'levels', 'update', 'access', 'tabLevels', 'transport', 'dip'];
const PORTS = [47731, 47732, 47733, 47734];
const UNPAIRED = 4001;                  // the app's close code for a connector it doesn't know (host/src/ExtensionServer.cs)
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
let me;                                 // this connector's pairing { clientId, key, pairedAt }; null = not paired, undefined = not read yet
let rejected = false;                   // the app closed us as unknown (forgotten in the widget, or paired with another app)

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
// Pairing (once per browser) and the connection to the app
// ---------------------------------------------------------------------------------------------
async function myPairing() {
  if (me === undefined) {
    try { me = await SBP.load(); } catch (e) { me = null; }
  }
  return me;
}

// The toolbar button's badge: nothing when all is well, ! when the connector needs pairing.
function showBadge(state) {
  const title = state === 'pair' ? 'Sound Board Connector: not paired yet. Click to pair it with Sound Board.'
    : state === 'rejected' ? "Sound Board Connector: Sound Board doesn't know this browser. Click to pair it again."
    : 'Sound Board Connector';
  const quiet = (p) => { try { Promise.resolve(p).catch(() => {}); } catch (e) {} };
  try {
    quiet(B.action.setBadgeText({ text: state ? '!' : '' }));
    if (state) quiet(B.action.setBadgeBackgroundColor({ color: '#ffb547' }));
    quiet(B.action.setTitle({ title }));
  } catch (e) {}
}

async function connect() {
  if (open || connecting) return;
  connecting = true;
  const pairing = await myPairing();
  if (!pairing) {                       // not paired: nothing to say to anyone
    connecting = false;
    showBadge('pair');
    return;
  }
  const port = PORTS[portIndex % PORTS.length];
  let sock;
  try {
    sock = new WebSocket(`ws://127.0.0.1:${port}/soundboard`);
  } catch (e) {
    connecting = false;
    portIndex++;
    return;
  }
  let stage = 'challenge';              // challenge -> proof -> open
  let nonceS = '', nonceC = '';
  let chain = Promise.resolve();
  let ended = false;
  // Ends this connection and moves on at once, without waiting for the other side to finish closing: a server that
  // never answers a close can't hold the connector up.
  const end = (code) => {
    if (ended) return;
    ended = true;
    clearTimeout(giveUp);
    sock.onmessage = null;
    sock.onclose = null;
    sock.onerror = null;
    try { sock.close(); } catch (e) {}
    const wasOpen = ws === sock && open;
    if (ws === sock) { ws = null; open = false; }
    connecting = false;
    clearInterval(refreshTimer);
    clearInterval(keepAlive);
    if (wasOpen) releaseAll();          // the app went away: never leave a tab paused or muted
    if (code === UNPAIRED && pairing === me) {
      rejected = true;                  // the key stays: a fake server can send this too
      showBadge('rejected');
    }
    if (wasOpen && !rejected) { setTimeout(connect, 1000); return; }
    portIndex++;
    // try the other ports quickly, then back off (slower while the app says it doesn't know us)
    setTimeout(connect, portIndex % PORTS.length !== 0 ? 150 : rejected ? 15000 : 4000);
  };
  const giveUp = setTimeout(() => end(null), 2500);

  sock.onmessage = (ev) => {
    chain = chain.then(async () => {
      let msg = null;
      try { msg = JSON.parse(ev.data); } catch (e) {}
      if (stage === 'open') {
        if (msg && ws === sock) handle(msg).catch(() => {});
        return;
      }
      // Until the app has proved it holds our key, the connector sends nothing but its own proof and obeys nothing.
      if (stage === 'challenge' && msg && msg.type === 'auth' && SBP.isHex(msg.nonce, 32)) {
        stage = 'proof';
        nonceS = msg.nonce;
        nonceC = SBP.randomHex(32);
        const mac = await SBP.mac(pairing.key, SBP.LABELS.AUTH_C2S, port, pairing.clientId, nonceS, nonceC);
        sock.send(JSON.stringify({ type: 'auth', clientId: pairing.clientId, nonce: nonceC, mac, browser: browserName() }));
        return;
      }
      if (stage === 'proof' && msg && msg.type === 'auth_ok'
          && await SBP.verify(pairing.key, msg.mac, SBP.LABELS.AUTH_S2C, port, pairing.clientId, nonceS, nonceC)) {
        stage = 'open';
        clearTimeout(giveUp);
        ws = sock;
        open = true;
        connecting = false;
        rejected = false;
        showBadge(null);
        hello().then(() => scheduleSnapshot(0));
        clearInterval(refreshTimer);
        refreshTimer = setInterval(() => scheduleSnapshot(0), 5000);
        // Firefox puts an idle background page to sleep, which would drop the connection; a small call now and then
        // keeps it awake while the app is there (Chrome keeps it awake for the connection itself)
        clearInterval(keepAlive);
        if (FIREFOX) keepAlive = setInterval(() => { B.runtime.getPlatformInfo().catch(() => {}); }, 20000);
        return;
      }
      stage = 'refused';                // not the app, or not ours
      end(null);
    }).catch(() => end(null));
  };

  sock.onclose = (ev) => end(ev && ev.code);
  sock.onerror = () => {};              // onclose follows
}

// Pairs on one port with the code P: the app has to prove it knows P before anything that depends on P is sent.
function pairOnPort(port, code, clientId, replaces) {
  return new Promise((resolve) => {
    let sock = null, done = false, answered = false, stage = 'challenge', nonceS = '', nonceC = '', codeKey = null;
    let chain = Promise.resolve();
    const finish = (r) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      try { if (sock) sock.close(); } catch (e) {}
      resolve(Object.assign({ answered }, r));
    };
    const timer = setTimeout(() => finish({ ok: false }), 4000);
    try {
      sock = new WebSocket(`ws://127.0.0.1:${port}/soundboard`);
    } catch (e) {
      finish({ ok: false });
      return;
    }
    sock.onmessage = (ev) => {
      chain = chain.then(async () => {
        if (done) return;
        let msg = null;
        try { msg = JSON.parse(ev.data); } catch (e) {}
        if (stage === 'challenge' && msg && msg.type === 'auth' && SBP.isHex(msg.nonce, 32)) {
          answered = true;
          stage = 'check';
          nonceS = msg.nonce;
          nonceC = SBP.randomHex(32);
          sock.send(JSON.stringify({ type: 'pair_init', clientId, nonce: nonceC, browser: browserName() }));
          return;
        }
        if (stage === 'check' && msg && msg.type === 'pair_challenge') {
          codeKey = await SBP.hmacKey(code);
          if (!(await SBP.verify(codeKey, msg.mac, SBP.LABELS.PAIR_S2C, port, clientId, nonceS, nonceC))) {
            finish({ ok: false });      // not Sound Board, or not this code: nothing more is sent
            return;
          }
          stage = 'confirm';
          const mac = await SBP.mac(codeKey, SBP.LABELS.PAIR_C2S, port, clientId, nonceS, nonceC);
          sock.send(JSON.stringify(Object.assign({ type: 'pair_confirm', mac }, replaces ? { replaces } : {})));
          return;
        }
        if (stage === 'confirm' && msg && msg.type === 'pair_ok') {
          finish({ ok: true, key: await SBP.deriveKey(code, nonceS, nonceC, clientId) });
          return;
        }
        finish({ ok: false });
      }).catch(() => finish({ ok: false }));
    };
    sock.onclose = () => { chain.then(() => finish({ ok: false })); };
    sock.onerror = () => {};
  });
}

// From the pairing page: pairs with the code the widget shows. The new key replaces any older one.
let pairingNow = null;
function pairWith(text) {
  if (!pairingNow) pairingNow = pairWithNow(text).finally(() => { pairingNow = null; });
  return pairingNow;
}

async function pairWithNow(text) {
  const code = SBP.parseCode(text);
  if (!code) return { ok: false, error: 'format' };
  const old = await myPairing();
  const clientId = SBP.randomHex(16);
  let answered = false;
  for (const port of PORTS) {
    const r = await pairOnPort(port, code, clientId, old ? old.clientId : null);
    if (r.answered) answered = true;
    if (!r.ok) continue;
    const rec = { clientId, key: r.key, pairedAt: Date.now() };
    try { await SBP.save(rec); } catch (e) { return { ok: false, error: 'storage' }; }
    me = rec;
    rejected = false;
    showBadge(null);
    portIndex = PORTS.indexOf(port);
    if (ws) { try { ws.close(); } catch (e) {} }   // the connection made with the old key ends; the new key connects
    else setTimeout(ensureConnected, 50);
    return { ok: true };
  }
  return { ok: false, error: answered ? 'code' : 'noapp' };
}

async function pairingStatus() {
  const pairing = await myPairing();
  return { paired: !!pairing, connected: open, rejected, access: await hasAccess(), browser: browserName() };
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
// it keeps through reloads while it stays on the same site), mute, unmute, dip [gain, ms] (part of the way down for a
// short sound above it, never paused; release brings it back up) (connector 0.7).
// ---------------------------------------------------------------------------------------------
const PAGE_STEPS = new Set(['hold', 'pause', 'release', 'rise', 'reset', 'state', 'level', 'dip']);
const BUTTON_STEPS = new Set(['play', 'stop', 'next', 'prev']);   // the widget's own buttons (connector 0.6)
const touched = new Set();              // tabs whose page we turned down or paused: let go of them if the app goes away

function saveTouched() {
  B.storage.session.set({ touched: [...touched] }).catch(() => {});
}

async function runStep(tabId, op, arg, arg2) {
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
  const r = await page(tabId, op, op === 'level' ? [Number(arg)] : op === 'dip' ? [Number(arg), clampMs(arg2)] : op === 'hold' || op === 'release' || op === 'rise' ? [clampMs(arg)] : []);
  if (op === 'hold' || op === 'pause' || op === 'dip') touched.add(tabId);
  else if (op === 'release' || op === 'reset' || op === 'rise') touched.delete(tabId);
  return r;
}

async function runTab(msg) {
  const tabId = Number(msg.tabId);
  const results = [];
  for (const step of Array.isArray(msg.steps) ? msg.steps : []) {
    if (!Array.isArray(step) || typeof step[0] !== 'string') { results.push(null); continue; }
    results.push(await runStep(tabId, step[0], step[1], step[2]));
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
  await openPage('access.html');
}

async function openPage(file) {
  const url = B.runtime.getURL(file);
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

// A tab's icon goes to the app only as a data: image made here in the browser, never as a site's address: the widget
// never fetches anything from a site. Chromium-based browsers draw it from their own icon cache (the "favicon"
// permission, chrome-extension://<id>/_favicon/); Firefox's icon is sent only when it already is a data: image.
const ICON_MAX = 60000;
const ICON_TYPES = /^image\/(png|x-icon|vnd\.microsoft\.icon|gif|jpeg|webp|bmp|svg\+xml)$/;
const FAVICON_CACHE = (B.runtime.getManifest().permissions || []).includes('favicon');
const icons = new Map();               // page address -> data: image, '' while it is being made or when there is none
function favicon(t) {
  const own = t.favIconUrl || '';
  if (own.startsWith('data:image/')) return own.length <= ICON_MAX ? own : '';
  const page = t.url || '';
  // only a tab that shows an icon of its own: the cache gives every other page the browser's plain globe
  if (!own || !FAVICON_CACHE || !/^https?:/.test(page)) return '';
  if (icons.has(page)) return icons.get(page);
  icons.set(page, '');
  if (icons.size > 400) icons.delete(icons.keys().next().value);
  iconFromCache(page).then((data) => {
    if (data && icons.has(page)) { icons.set(page, data); scheduleSnapshot(200); }
  }, () => {});
  return '';
}
async function iconFromCache(page) {
  const u = new URL(B.runtime.getURL('/_favicon/'));
  u.searchParams.set('pageUrl', page);
  u.searchParams.set('size', '32');
  const r = await fetch(u.toString());
  if (!r.ok) return '';
  const type = (r.headers.get('content-type') || 'image/png').split(';')[0].trim().toLowerCase();
  if (!ICON_TYPES.test(type)) return '';
  const bytes = new Uint8Array(await r.arrayBuffer());
  if (!bytes.length || bytes.length > 40000) return '';
  let bin = '';
  for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  const data = 'data:' + type + ';base64,' + btoa(bin);
  return data.length <= ICON_MAX ? data : '';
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
      url: SBP.trimUrl(t.url || t.pendingUrl || ''),   // scheme://host/, plus a word for a few sites (pairing.js)
      favIconUrl: favicon(t),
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
// The pairing page (pair.html, the connector's own page) pairs and asks how things stand.
B.runtime.onMessage.addListener((msg, sender, reply) => {
  if (!msg || !sender || sender.id !== B.runtime.id) return false;
  if (msg.type === 'tabLevel' && sender.tab) {
    loadState().then(() => reply({ level: ownLevel(sender.tab) }), () => reply({ level: null }));
    return true;                        // answers once the state is loaded
  }
  const fromPairPage = typeof sender.url === 'string' && sender.url.startsWith(B.runtime.getURL('pair.html'));
  if (fromPairPage && msg.type === 'pair' && typeof msg.code === 'string') {
    pairWith(msg.code).then(reply, () => reply({ ok: false, error: 'failed' }));
    return true;
  }
  if (fromPairPage && msg.type === 'status') {
    pairingStatus().then(reply, () => reply(null));
    return true;
  }
  return false;
});
B.tabs.onReplaced.addListener(() => scheduleSnapshot(0));

B.permissions.onAdded.addListener(() => { onAccessChanged().catch(() => {}); });
B.permissions.onRemoved.addListener(() => { onAccessChanged().catch(() => {}); });

B.alarms.onAlarm.addListener((a) => { if (a.name === ALARM) ensureConnected(); });
B.runtime.onStartup.addListener(ensureConnected);
B.runtime.onInstalled.addListener(async (details) => {
  ensureConnected();
  const ok = await ensureScripts();
  const reason = details && details.reason;
  // installed, or reloaded from its folder, and not paired yet: the pairing page opens (it asks for site access after)
  if ((reason === 'install' || reason === 'update') && !(await myPairing())) await openPage('pair.html');
  else if (!ok && reason === 'install') await openAccessPage();   // first install: ask for site access right away
});

B.alarms.get(ALARM).then((a) => {
  if (!a) B.alarms.create(ALARM, { periodInMinutes: 0.5 });
});

B.action.onClicked.addListener(async () => {
  ensureConnected();
  scheduleSnapshot(0);
  // not paired, or the app doesn't know it: pair; paired without site access: allow it; otherwise how things stand
  if ((await myPairing()) && !rejected && !(await hasAccess())) await openAccessPage();
  else await openPage('pair.html');
});

loadState();
ensureScripts();
ensureConnected();
