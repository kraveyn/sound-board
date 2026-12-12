// Sound Board Connector
// Tells the Sound Board widget (running on this PC) which tabs are making sound, with their titles,
// and mutes / unmutes single tabs when the widget asks. It only ever talks to 127.0.0.1.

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
      await setMuted(msg.tabId, !!msg.muted);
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

async function setMuted(tabId, muted) {
  try {
    const tab = await chrome.tabs.get(tabId);
    if (muted) {
      if (!(tab.mutedInfo && tab.mutedInfo.muted)) await chrome.tabs.update(tabId, { muted: true });
    } else if (mutedByUs(tab)) {
      // only undo our own mutes; a tab the user muted stays muted
      await chrome.tabs.update(tabId, { muted: false });
    }
  } catch (e) {}
  scheduleSnapshot(30);
}

async function releaseAll() {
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

function scheduleSnapshot(delay) {
  if (!open) return;
  clearTimeout(sendTimer);
  sendTimer = setTimeout(async () => {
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
