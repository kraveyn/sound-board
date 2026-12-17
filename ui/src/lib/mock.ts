// A stand-in for the Windows host, used when the UI runs in an ordinary browser (the preview).
// It simulates a few sources and runs the same rules as host/src/Planner.cs: the ones below something playing fade out and pause.
import { FADE_DEFAULTS, FADE_IN_MAX, FADE_OUT_MAX, fadeStep } from "./fades";
import { PREVIEW_HEIGHT, PREVIEW_WIDTH } from "./previewSize";
import { describe as describeDeck } from "./naming";
import { complete, kindOfDeck, orderOf } from "./racks";
import { MAX_PAIRED } from "./pairing";
import type { BrowserStatus, Controls, EngineState, Hold, HostEnv, HostMessage, MasterVolume, Output, PairedBrowser, PairingState, PairStatus, RackKind, RackName, Source, Tab, UiMessage, UpdateState } from "./types";
import { clamp } from "./utils";

type Listener = (msg: HostMessage) => void;
type NoticeListener = (text: string) => void;
type Voice = "music" | "speech" | "video" | "ping";

interface Sim {
  key: string;
  type: "app" | "site";
  name: string;
  music: boolean;
  voice: Voice;
  exe?: string;
  subtitle?: string;
  host?: string;
  tab?: { id: string; title: string; url: string };
  appearAt: number; // ms after the intro starts: sources show up one by one
  wants: boolean; // the simulated program is producing sound
  present: boolean;
  everHeard: boolean;
  lastHeard: number;
  playing: boolean;
  gain: number;
  ducked: boolean;
  duckedBy: string | null;
  dipped: boolean; // turned down part of the way for a short sound above it (or on its way back up)
  level: number;
  seed: number;
}

const TICK = 50;
const DIP_GAIN = 0.55; // as the app's Dip.Gain

const SONGS = ["Velvet Static - Slow Hours", "Paper Lanterns - Slow Hours", "Low Tide Radio - Slow Hours"];

// which of each preview deck's player buttons work, as the connector and Windows report them
const CONTROLS: Record<string, Controls> = {
  "app:spotify.exe": { play: true, next: true, prev: true },
  "tab:Opera GX#204": { play: true, next: false, prev: true },
  "tab:Opera GX#311": { play: true, next: true, prev: true },
  "tab:Opera GX#318": { play: true, next: true, prev: true },
};
// ---- a music app that uses the speakers its own way (FL Studio on ASIO4ALL), as host/src/AudioEngine.cs reports it ----
// The preview's FL Studio: the panel's buttons start it and put its window in front or behind. ?studio=<case> starts the
// preview in one of the cases below (it passes the welcome screen and sets what else plays), for looking at each.
const STUDIO_KEY = "app:fl64.exe";
const STUDIO_FRONT = "studio:front"; // the panel's switch for "its window is the one in use"
const SPOTIFY = "app:spotify.exe";
const YOUTUBE = "tab:Opera GX#311";

interface StudioCase {
  driver: string | null;
  mode: Output["mode"];
  letsGo: boolean | null;
  canPause: boolean;
  metered: boolean;
  tip: Output["tip"];
  /** its window is the one in use */
  front: boolean;
  /** the program makes sound */
  wants: boolean;
  /** which of the other decks play meanwhile */
  others: string[];
}

const ASIO4ALL: StudioCase = { driver: "ASIO4ALL v2", mode: "exclusive", letsGo: true, canPause: true, metered: false, tip: null, front: true, wants: true, others: [SPOTIFY, YOUTUBE] };
const BEHIND: StudioCase = { ...ASIO4ALL, front: false, letsGo: false, others: [] };
const STUDIO_CASES: Record<string, StudioCase> = {
  /** in front on ASIO4ALL: every other deck waits for it (the default) */
  front: ASIO4ALL,
  /** still holding the speakers in another window, Sound Board allowed to pause it */
  background: BEHIND,
  /** the same, and a video plays: FL Studio is paused for it */
  paused: { ...BEHIND, others: [YOUTUBE] },
  /** the person turned "Let Sound Board pause it" off (see studioPauseAllowed) */
  off: { ...BEHIND, others: [YOUTUBE] },
  /** FL's own exclusive mode: nothing can pause it, so the tip says to turn on Auto close */
  autoclose: { ...BEHIND, driver: "Exclusive mode", canPause: false, tip: "autoClose", others: [SPOTIFY] },
  /** ASIO4ALL older than 2.20 can't be paused */
  update: { ...BEHIND, canPause: false, tip: "updateAsio4all", others: [SPOTIFY] },
  /** the sound card's own driver (Focusrite, Steinberg, RME): spotted, but it doesn't block anything and can't be controlled */
  interface: { ...BEHIND, driver: "Focusrite USB ASIO", mode: "interface", letsGo: null, canPause: false, others: [SPOTIFY] },
  /** FL Studio ASIO shares Windows' mixer: an ordinary deck, with its meter and volume bar */
  shared: { ...BEHIND, driver: "FL Studio ASIO", mode: "shared", letsGo: null, canPause: false, metered: true, others: [] },
  /** open, but making no sound */
  idle: { ...ASIO4ALL, wants: false, others: [SPOTIFY] },
};

const APP_HOLD = 1500;
const SITE_HOLD = 500;

const THRESHOLD = 0.0015;
const CYCLE = 22000;

// ---- pairing, as host/src/Pairing.cs does it: a one-time code that lasts a minute and takes three tries ----
const CODE_LIFETIME = 60000;
const MAX_TRIES = 3;
const RESULT_SHOWN = 60000; // a finished result clears itself after this long
const KNOCK_SHOWN = 60000; // an unpaired connector's knock shows this long
const CROCKFORD = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
const PAIR_NAMES = ["Opera GX", "Firefox", "Brave", "Microsoft Edge", "Google Chrome", "Vivaldi", "Opera", null];

// ---- updating, as host/src/Updater.cs does it: a check, then (if asked) a download, an install and a restart ----
const NEXT_VERSION = "0.9.0";
const CHECK_TIME = 1400;
const DOWNLOAD_STEP = 100; // ms between reports; the host reports every couple of percent
const INSTALL_TIME = 1500;

function randomCode() {
  const bytes = new Uint8Array(26);
  crypto.getRandomValues(bytes);
  const s = Array.from(bytes, (b) => CROCKFORD[b & 31]).join("");
  return `${s.slice(0, 5)}-${s.slice(5, 10)}-${s.slice(10, 15)}-${s.slice(15, 20)}-${s.slice(20)}`;
}
function randomId() {
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, "0")).join("");
}

/** A paired browser made up for the preview. */
function pairedFor(i: number, now: number): PairedBrowser {
  const name = PAIR_NAMES[i % PAIR_NAMES.length];
  const day = 86400000;
  return {
    id: randomId(),
    name,
    connected: i === 0,
    pairedAt: now - (6 + i * 4) * day,
    lastSeen: i === 0 ? now : now - (i * 17 + 3) * 3600000,
  };
}

function hash(n: number) {
  const x = Math.sin(n * 127.1 + 311.7) * 43758.5453;
  return x - Math.floor(x);
}
function noise(x: number) {
  const i = Math.floor(x);
  const f = x - i;
  const u = f * f * (3 - 2 * f);
  return hash(i) * (1 - u) + hash(i + 1) * u;
}

function envelope(voice: Voice, t: number, seed: number) {
  const s = t / 1000;
  switch (voice) {
    case "music": {
      const beat = Math.pow(Math.max(0, Math.sin(2 * Math.PI * 2.05 * s + seed)), 6);
      return 0.1 + 0.4 * beat + 0.12 * noise(s * 9 + seed);
    }
    case "speech": {
      const syllable = Math.abs(Math.sin(2 * Math.PI * 3.4 * s + seed + Math.sin(s * 1.7) * 2));
      const gate = noise(s * 1.6 + seed) > 0.28 ? 1 : 0.12;
      return (0.03 + 0.5 * syllable) * gate;
    }
    case "video":
      return 0.05 + 0.32 * Math.abs(Math.sin(2 * Math.PI * 1.3 * s + seed)) + 0.14 * noise(s * 7 + seed);
    case "ping":
      return 0.5;
  }
}

function inWindow(t: number, from: number, to: number) {
  const c = ((t % CYCLE) + CYCLE) % CYCLE;
  return c >= from && c < to;
}

function mergeOrder(full: string[], visible: string[]) {
  const vis = new Set(visible);
  const out: string[] = [];
  let i = 0;
  for (const k of full) out.push(vis.has(k) ? visible[i++] : k);
  for (; i < visible.length; i++) if (!out.includes(visible[i])) out.push(visible[i]);
  return out;
}

export class MockHost {
  private listeners = new Set<Listener>();
  private notices = new Set<NoticeListener>();
  private sims: Sim[] = [];
  private order: string[] = [];
  private exempt = new Set<string>();
  private spotlight = new Set<string>(); // decks tapped into the spotlight: only these are heard
  private unacked = new Set<string>();
  private track = 0; // which song the preview's Spotify is on
  private enabled = true;
  private fadeOut = FADE_DEFAULTS.fadeOutMs;
  private fadeIn = FADE_DEFAULTS.fadeInMs;
  private onboarded = false;
  private leader: string | null = null;
  private t = 0; // simulation clock
  private introAt = Number.POSITIVE_INFINITY; // set when the welcome screen is passed
  private onboardedAt = Number.POSITIVE_INFINITY;
  private auto = true;
  private manual = new Map<string, boolean>();
  private pingUntil = 0;
  private pings = 0; // Discord's pings: after the second, it is marked as making short sounds (as the app does)
  private short = new Map<string, "auto" | "yes" | "no">();
  private rack: RackName = "newest";
  private rackOrder: RackKind[] = complete(null);
  private lastPush = 0;
  private timer: number | undefined;
  /** the preview's FL Studio: how it uses the speakers (?studio=<case>, see STUDIO_CASES) and whether its window is in use */
  private studio: StudioCase = STUDIO_CASES[new URLSearchParams(window.location.search).get("studio") ?? ""] ?? ASIO4ALL;
  private studioFront = this.studio.front;
  /** "Let Sound Board pause it" in its menu */
  private studioPauseAllowed = new URLSearchParams(window.location.search).get("studio") !== "off";
  private studioCase = new URLSearchParams(window.location.search).get("studio") !== null;
  private volumes = new Map<string, number>(); // each source's own level
  private master: MasterVolume = { volume: 0.72, muted: false };
  private holdOpen = false;
  /** How the preview's browser connector is doing (?connector=access|reload|updating|moved|none to show the others). */
  private connector: BrowserStatus | "none" = (() => {
    const v = new URLSearchParams(window.location.search).get("connector");
    return v === "access" || v === "reload" || v === "updating" || v === "moved" || v === "none" ? v : "ok";
  })();
  /**
   * Pairing in the preview. ?paired=0|1|2|8 sets how many browsers are paired (2 unless said), ?pairing=waiting|paired|expired|used|full
   * starts with a code showing or a result, ?unpaired=1 (Opera GX) or ?unpaired=any shows the "needs pairing" notice.
   */
  private paired: PairedBrowser[] = (() => {
    const q = new URLSearchParams(window.location.search).get("paired");
    const n = q === null ? 2 : clamp(Math.round(Number(q)) || 0, 0, MAX_PAIRED);
    return Array.from({ length: n }, (_, i) => pairedFor(i, Date.now()));
  })();
  private pairing: { status: PairStatus; code: string | null; expiresAt: number; triesLeft: number; browser: string | null; at: number } | null = null;
  private knock: { browser: string | null; at: number } | null = (() => {
    const q = new URLSearchParams(window.location.search).get("unpaired");
    return q === null || q === "0" ? null : { browser: q === "any" ? null : q === "1" ? "Opera GX" : q, at: Date.now() };
  })();
  private knockDismissed = false;
  /**
   * Updating in the preview. ?update=none (an app without updating) | idle | checking | latest | available | downloading |
   * installing | failed | folder (not the installed copy) | download (opened from a downloaded exe). ?updateError=<reason> picks
   * why a "failed" one failed, ?progress=0.42 the download's place. What the next check finds: ?updateCheck=available (the
   * default) | latest | missing | network | signature. How an install ends: ?updateInstall=ok (the default) | hash | size |
   * network | swap | restart.
   */
  private update: UpdateState | null = (() => {
    const q = new URLSearchParams(window.location.search);
    const v = q.get("update");
    if (v === "none") return null;
    const base: UpdateState = { status: "idle", current: "0.8.0", latest: null, progress: 0, error: null, installed: v !== "folder", fromDownload: v === "download" };
    switch (v) {
      case "checking":
      case "latest":
        return { ...base, status: v, latest: v === "latest" ? base.current : null };
      case "available":
      case "installing":
        return { ...base, status: v, latest: NEXT_VERSION, progress: v === "installing" ? 1 : 0 };
      case "downloading":
        return { ...base, status: v, latest: NEXT_VERSION, progress: clamp(Number(q.get("progress") ?? 0.42) || 0, 0, 1) };
      case "failed":
        return { ...base, status: v, error: q.get("updateError") ?? "network" };
      default:
        return base;
    }
  })();
  private updateTimer: number | undefined;
  private viewTimer: number | undefined;
  /** The preview window is folded up into its bar. */
  collapsed = false;
  /** The bar's size as the page measured it (CSS pixels), for PreviewStage. */
  barSize: { width: number; height: number } | null = null;
  private env: HostEnv = {
    type: "env",
    version: "0.8.0",
    extensionPath: "C:\\Sound Board\\browser-extension",
    firefoxExtensionPath: "C:\\Sound Board\\browser-extension-firefox",
    defaultBrowser: "Opera GX",
    installedBrowsers: [
      { name: "Opera GX", exe: "opera.exe", extensionsUrl: "opera://extensions" },
      { name: "Brave", exe: "brave.exe", extensionsUrl: "brave://extensions" },
      { name: "Microsoft Edge", exe: "msedge.exe", extensionsUrl: "edge://extensions" },
      { name: "Firefox", exe: "firefox.exe", extensionsUrl: "about:debugging#/runtime/this-firefox", kind: "firefox" },
    ],
    pinned: false,
    collapsed: false,
    host: "preview",
    backdrop: "acrylic",
  };

  constructor() {
    this.reset(false);
    if (this.studioCase) {
      // past the welcome screen, with the case's decks playing and nothing else
      this.reset(true);
      this.auto = false;
      for (const s of this.sims) this.manual.set(s.key, s.key === STUDIO_KEY ? this.studio.wants : this.studio.others.includes(s.key));
    }
    const start = new URLSearchParams(window.location.search).get("pairing");
    if (start === "waiting") this.startPairing();
    else if (start === "paired" || start === "expired" || start === "used" || start === "full") this.finishPairing(start, start === "paired" ? "Brave" : null);
    this.timer = window.setInterval(() => this.tick(), TICK);
  }

  dispose() {
    window.clearInterval(this.timer);
    window.clearTimeout(this.updateTimer);
  }

  subscribe(fn: Listener) {
    this.listeners.add(fn);
    return () => {
      this.listeners.delete(fn);
    };
  }

  onNotice(fn: NoticeListener) {
    this.notices.add(fn);
    return () => {
      this.notices.delete(fn);
    };
  }

  // ---- controls for the preview panel -----------------------------------------------------
  /** Stands in for clicking another app: the widget folds up into its bar, unless it is kept open. */
  get canCollapse() {
    return !this.collapsed && !this.env.pinned && !this.holdOpen;
  }
  collapse() {
    if (!this.canCollapse) return false;
    this.setView(true);
    return true;
  }
  private setView(collapsed: boolean) {
    this.collapsed = collapsed;
    window.clearTimeout(this.viewTimer);
    const dpr = window.devicePixelRatio || 1;
    const full = { fullWidth: Math.round(PREVIEW_WIDTH * dpr), fullHeight: Math.round(PREVIEW_HEIGHT * dpr) };
    this.emit({ type: "view", collapsed, settled: false, ...full });
    // the window animates to its new size meanwhile (PreviewStage)
    this.viewTimer = window.setTimeout(() => this.emit({ type: "view", collapsed, settled: true, ...full }), collapsed ? 340 : 220);
  }
  /** Called when the welcome screen is passed, so the preview's sources show up one by one. */
  startIntro() {
    if (this.introAt === Number.POSITIVE_INFINITY) this.introAt = this.t;
  }
  get autoDemo() {
    return this.auto;
  }
  setAutoDemo(on: boolean) {
    this.auto = on;
    if (on) this.manual.clear();
  }
  isOn(key: string) {
    if (key === STUDIO_FRONT) return this.studioFront;
    return this.sims.find((s) => s.key === key)?.wants ?? false;
  }
  toggle(key: string) {
    if (key === STUDIO_FRONT) {
      this.studioFront = !this.studioFront;
      return;
    }
    if (key === "app:discord.exe") {
      this.pingUntil = this.t + 700;
      if (++this.pings >= 2 && !this.short.has(key)) this.short.set(key, "auto");
      return;
    }
    this.setPlaying(key, !this.isOn(key));
  }
  private setPlaying(key: string, on: boolean) {
    if (this.auto) {
      // freeze the current picture, then change the one that was pressed
      this.auto = false;
      for (const s of this.sims) this.manual.set(s.key, s.wants);
    }
    this.manual.set(key, on);
  }

  // ---- pairing ---------------------------------------------------------------------------------
  /** A new code (the one before stops working), or "full" when 8 browsers are paired already. */
  private startPairing() {
    const now = Date.now();
    if (this.paired.length >= MAX_PAIRED) {
      this.finishPairing("full", null);
      return;
    }
    this.pairing = { status: "waiting", code: randomCode(), expiresAt: now + CODE_LIFETIME, triesLeft: MAX_TRIES, browser: null, at: now };
  }
  private finishPairing(status: Exclude<PairStatus, "waiting">, browser: string | null) {
    this.pairing = { status, code: null, expiresAt: 0, triesLeft: 0, browser, at: Date.now() };
  }
  private tickPairing() {
    const p = this.pairing;
    if (!p) return;
    const now = Date.now();
    if (p.status === "waiting") {
      if (now >= p.expiresAt) this.finishPairing("expired", null);
    } else if (now - p.at > RESULT_SHOWN) this.pairing = null;
  }
  private describePairing(): PairingState | null {
    const p = this.pairing;
    if (!p) return null;
    return { status: p.status, code: p.code, expiresAt: p.expiresAt, triesLeft: p.triesLeft, browser: p.browser, lifetimeMs: CODE_LIFETIME };
  }
  private describePaired(): PairedBrowser[] {
    // the preview's one connected browser is Opera GX (see push)
    return this.paired.map((b) => (b.name === "Opera GX" ? { ...b, connected: this.connector !== "none", lastSeen: this.connector !== "none" ? Date.now() : b.lastSeen } : b));
  }
  /** Preview panel: the person pastes the right code into a browser's connector. */
  pasteCode(browser = "Brave") {
    if (this.pairing?.status !== "waiting") return false;
    this.paired = [...this.paired, { id: randomId(), name: browser, connected: true, pairedAt: Date.now(), lastSeen: Date.now() }];
    this.knock = null;
    this.finishPairing("paired", browser);
    this.push();
    return true;
  }
  /** Preview panel: a wrong code is tried; the third one uses the code up. */
  wrongCode() {
    const p = this.pairing;
    if (!p || p.status !== "waiting") return false;
    p.triesLeft -= 1;
    if (p.triesLeft <= 0) this.finishPairing("used", null);
    this.push();
    return true;
  }
  /** Preview panel: a connector that isn't paired knocks. */
  knockUnpaired(browser: string | null = "Brave") {
    this.knockDismissed = false;
    this.knock = { browser, at: Date.now() };
    this.push();
  }
  get pairingStatus(): PairStatus | null {
    return this.pairing?.status ?? null;
  }

  // ---- updating ---------------------------------------------------------------------------------
  private setUpdate(patch: Partial<UpdateState>) {
    if (!this.update) return;
    this.update = { ...this.update, ...patch };
    this.push();
  }
  private param(name: string, fallback: string) {
    return new URLSearchParams(window.location.search).get(name) ?? fallback;
  }
  /** Check for updates: the only time the real app goes online. */
  private checkUpdate() {
    const u = this.update;
    if (!u || u.status === "checking" || u.status === "downloading" || u.status === "installing") return;
    window.clearTimeout(this.updateTimer);
    this.update = { ...u, status: "checking", error: null, progress: 0 };
    this.updateTimer = window.setTimeout(() => {
      const found = u.installed ? this.param("updateCheck", "available") : "notInstalled";
      if (found === "available") this.setUpdate({ status: "available", latest: NEXT_VERSION, error: null });
      else if (found === "latest") this.setUpdate({ status: "latest", latest: u.current, error: null });
      else this.setUpdate({ status: "failed", error: found });
    }, CHECK_TIME);
  }
  /** Install: download, check, put in place, and restart (the window closes and comes back). */
  private installUpdate() {
    const u = this.update;
    if (!u || u.status !== "available" || !u.installed) return;
    window.clearTimeout(this.updateTimer);
    const ending = this.param("updateInstall", "ok");
    this.update = { ...u, status: "downloading", progress: 0, error: null };
    const step = () => {
      const now = this.update;
      if (!now || now.status !== "downloading") return;
      const progress = Math.min(1, now.progress + 0.03);
      if (ending === "network" && progress >= 0.6) return this.setUpdate({ status: "failed", error: "network", progress: 0 });
      if (progress >= 1) {
        if (ending === "hash" || ending === "size") return this.setUpdate({ status: "failed", error: ending, progress: 0 });
        this.setUpdate({ status: "installing", progress: 1 });
        this.updateTimer = window.setTimeout(() => {
          if (ending === "ok") {
            this.notice("On Windows Sound Board closes here and opens again as the new version");
            this.setUpdate({ status: "idle", current: u.latest ?? u.current, latest: null, progress: 0, error: null });
          } else this.setUpdate({ status: "failed", error: ending, progress: 0 });
        }, INSTALL_TIME);
        return;
      }
      this.setUpdate({ progress });
      this.updateTimer = window.setTimeout(step, DOWNLOAD_STEP);
    };
    this.updateTimer = window.setTimeout(step, DOWNLOAD_STEP);
  }

  /** A deck's own play, pause, next and previous, as the host does them (AudioEngine.Transport). */
  private transport(key: string, action: "play" | "pause" | "next" | "prev") {
    const s = this.sims.find((x) => x.key === key);
    if (!s || !s.present) return;
    if (action === "play") {
      if (this.spotlight.size > 0) this.spotlight.add(key); // a spotlight is on: it joins it
      else if (this.enabled && this.shouldPromote(key)) {
        this.order = [key, ...this.order.filter((k) => k !== key)];
        this.unacked.delete(key);
      }
      if (!(s.ducked && s.wants)) this.setPlaying(key, true); // one held by us plays again by itself
      return;
    }
    if (action === "pause") {
      this.setPlaying(key, false);
      return;
    }
    if (key === "app:spotify.exe") {
      this.track = (this.track + (action === "next" ? 1 : SONGS.length - 1)) % SONGS.length;
      s.subtitle = SONGS[this.track];
      return;
    }
    this.notice(action === "next" ? "On Windows this skips to the next one" : "On Windows this goes back to the last one");
  }

  /** Keys.ShouldPromote: a deck played from the widget goes to the top when one above it plays, or it is held. */
  private shouldPromote(key: string) {
    for (const k of this.order) {
      const s = this.sims.find((x) => x.key === k);
      if (!s || !s.present) continue;
      if (k === key) return s.ducked;
      if (s.playing && !this.exempt.has(k)) return true;
    }
    return false;
  }

  // ---- messages from the UI ------------------------------------------------------------------
  receive(msg: UiMessage) {
    switch (msg.type) {
      case "ready":
        this.emit(this.env);
        this.push();
        break;
      case "reorder":
        this.order = mergeOrder(this.order, msg.keys.filter((k) => this.order.includes(k)));
        msg.keys.forEach((k) => this.unacked.delete(k));
        break;
      case "setEnabled":
        this.enabled = msg.value;
        if (!msg.value) this.spotlight.clear();
        break;
      case "spotlight":
        if (msg.value) {
          if (this.sims.some((s) => s.key === msg.key && s.present)) this.spotlight.add(msg.key);
        } else this.spotlight.delete(msg.key);
        break;
      case "transport":
        this.transport(msg.key, msg.action);
        break;
      case "setFades":
        this.fadeOut = clamp(Math.round(msg.fadeOutMs), 0, FADE_OUT_MAX);
        this.fadeIn = clamp(Math.round(msg.fadeInMs), 0, FADE_IN_MAX);
        break;
      case "setExempt":
        if (msg.value) this.exempt.add(msg.key);
        else this.exempt.delete(msg.key);
        break;
      case "setShortSounds":
        this.short.set(msg.key, msg.value ? "yes" : "no");
        break;
      case "setStudioPause":
        if (msg.key === STUDIO_KEY && this.studio.canPause) this.studioPauseAllowed = msg.value;
        break;
      case "setRack": {
        this.rack = msg.rack;
        if (msg.order) this.rackOrder = complete(msg.order);
        const kinds = orderOf(this.rack, this.rackOrder);
        if (kinds) {
          const here = this.order.filter((k) => this.sims.some((s) => s.key === k && s.present));
          const rank = (k: string) => kinds.indexOf(this.kindOf(k));
          this.order = mergeOrder(this.order, [...here].sort((a, b) => rank(a) - rank(b)));
        }
        break;
      }
      case "ack":
        this.unacked.delete(msg.key);
        break;
      case "ackAll":
        this.unacked.clear();
        break;
      case "onboarded":
        if (msg.value && !this.onboarded) this.onboardedAt = this.t;
        this.onboarded = msg.value;
        if (!msg.value) this.reset(false);
        break;
      case "pin":
        this.env = { ...this.env, pinned: msg.value };
        this.emit(this.env);
        this.notice(msg.value ? "Kept open: it won't fold into its bar when you click another app" : "It folds into its bar when you click another app");
        break;
      case "minimize":
        if (!this.collapsed) this.setView(true);
        break;
      case "chipSize": {
        const dpr = window.devicePixelRatio || 1;
        this.barSize = { width: msg.width / dpr, height: msg.height / dpr };
        break;
      }
      case "expand":
        if (this.collapsed) this.setView(false);
        break;
      case "holdOpen":
        this.holdOpen = msg.value;
        break;
      case "touch":
        break;
      case "setVolume":
        if (msg.value >= 0.995) this.volumes.delete(msg.key);
        else this.volumes.set(msg.key, clamp(msg.value, 0, 1));
        break;
      case "setMaster":
        if (typeof msg.value === "number") this.master = { volume: clamp(msg.value, 0, 1), muted: msg.value > 0 ? false : this.master.muted };
        if (typeof msg.muted === "boolean") this.master = { ...this.master, muted: msg.muted };
        break;
      case "quit":
        this.notice("On Windows this quits Sound Board and puts every volume back");
        break;
      case "nudgePointer":
        // a page can't move the pointer: keep count of how far the app would have moved it, for the checks
        (window as unknown as { __nudged: number }).__nudged = ((window as unknown as { __nudged?: number }).__nudged ?? 0) + msg.dy;
        break;
      case "focus":
        this.notice("On Windows this jumps to that app or tab");
        break;
      case "openExtensions":
        this.notice(`On Windows this opens ${msg.browser}'s extensions page`);
        break;
      case "showExtensionFolder":
        this.notice("On Windows this opens the connector folder");
        break;
      case "askAccess":
        this.notice("On Windows the connector opens a small window that asks once");
        this.connector = "ok";
        break;
      case "copy":
        this.notice("Copied");
        break;
      case "pairStart":
        this.startPairing();
        break;
      case "pairCancel":
        this.pairing = null;
        break;
      case "forgetBrowser":
        this.paired = this.paired.filter((b) => b.id !== msg.id);
        break;
      case "dismissUnpaired":
        this.knockDismissed = true;
        this.knock = null;
        break;
      case "checkUpdate":
        this.checkUpdate();
        break;
      case "installUpdate":
        this.installUpdate();
        break;
      default:
        break;
    }
    this.push();
  }

  // ---- simulation --------------------------------------------------------------------------
  private reset(onboarded: boolean) {
    this.onboarded = onboarded;
    this.order = [];
    this.unacked.clear();
    this.introAt = onboarded ? this.t - 60000 : Number.POSITIVE_INFINITY;
    this.onboardedAt = Number.POSITIVE_INFINITY;
    this.sims = [
      this.make({ key: "app:spotify.exe", type: "app", name: "Spotify", exe: "spotify.exe", music: true, voice: "music", subtitle: "Velvet Static - Slow Hours", appearAt: 1200, seed: 0.3 }),
      this.make({ key: "tab:Opera GX#204", type: "site", name: "instagram.com", host: "instagram.com", music: false, voice: "speech", tab: { id: "1:204", title: "Instagram", url: "https://www.instagram.com/reels/C9xQ2/" }, appearAt: 3000, seed: 1.7 }),
      this.make({ key: "tab:Opera GX#311", type: "site", name: "youtube.com", host: "youtube.com", music: false, voice: "video", tab: { id: "1:311", title: "\u201CTiny desk\u201D studio build, part 2 - YouTube", url: "https://www.youtube.com/watch?v=q8Wn" }, appearAt: 6000, seed: 2.9 }),
      this.make({ key: "tab:Opera GX#318", type: "site", name: "youtube.com", host: "youtube.com", music: false, voice: "video", tab: { id: "1:318", title: "Fixing a 1970s tape deck - YouTube", url: "https://www.youtube.com/watch?v=Lk2r" }, appearAt: 15000, seed: 3.6 }),
      this.make({ key: "app:discord.exe", type: "app", name: "Discord", exe: "discord.exe", music: false, voice: "ping", subtitle: "#general", appearAt: 0, seed: 4.1 }),
      // last, so it lands on top of the rack when it appears (a studio goes first)
      this.make({ key: STUDIO_KEY, type: "app", name: "FL Studio", exe: "fl64.exe", music: false, voice: "music", appearAt: 0, seed: 5.2 }),
    ];
  }

  private make(p: Partial<Sim> & Pick<Sim, "key" | "type" | "name" | "music" | "voice" | "appearAt" | "seed">): Sim {
    return { wants: false, present: false, everHeard: false, lastHeard: -1e9, playing: false, gain: 1, ducked: false, duckedBy: null, dipped: false, level: 0, ...p };
  }

  private wantsSound(s: Sim, t: number) {
    const since = t - this.introAt;
    if (!this.auto && this.manual.has(s.key)) return this.manual.get(s.key) ?? false;   // pressed by hand: at once
    if (since < s.appearAt) return false;
    if (s.key === "app:discord.exe") {
      if (t < this.pingUntil) return true;
      // in the automatic demo Discord pings once, a while after setup, to show a new source arriving
      const after = t - this.onboardedAt;
      return this.auto && this.onboarded && after > 9000 && after < 9600;
    }
    if (!this.auto) return this.manual.get(s.key) ?? false;
    switch (s.key) {
      case "app:spotify.exe":
        return true;
      case "tab:Opera GX#204":
        return inWindow(since, 3000, 10500);
      case "tab:Opera GX#311":
        return inWindow(since, 6000, 8200) || inWindow(since, 13500, 19000);
      case "tab:Opera GX#318": // a second YouTube tab: it goes above the first, which pauses while it plays
        return inWindow(since, 15000, 17600);
      default:
        return false;
    }
  }

  private tick() {
    this.t += TICK;
    const t = this.t;

    for (const s of this.sims) {
      s.wants = this.wantsSound(s, t);
      const own = this.volumes.get(s.key) ?? 1;
      const src = s.wants ? envelope(s.voice, t, s.seed) * own * own : 0;
      let raw: number;
      let heard: boolean;
      if (this.unseen(s)) {
        // an exclusive driver, or the sound card's own: Windows can't see what it plays, so there is no level to read;
        // it counts as heard for as long as it plays
        raw = 0;
        heard = s.wants && !s.ducked;
      } else if (s.type === "app") {
        raw = src * s.gain * s.gain; // the meter reads after the session volume
        heard = raw > THRESHOLD;
      } else {
        heard = s.wants && !(s.ducked && s.gain <= 0.001); // paused: not audible any more
        raw = s.wants ? src * s.gain * s.gain : 0; // the connector turns the page down, then pauses it
      }
      if (heard) {
        s.lastHeard = t;
        s.everHeard = true;
      }
      // a studio "plays" while it has the speakers and its window is the one in use (as the host reports it)
      s.playing = this.unseen(s) ? this.studioHolding(s) && this.studioFront : s.everHeard && t - s.lastHeard < (s.type === "app" ? APP_HOLD : SITE_HOLD);
      s.level = raw >= s.level ? raw : s.level * 0.7 + raw * 0.3;

      const present = s.everHeard && (s.type === "site" || s.ducked || s.gain < 0.999 || t - s.lastHeard < 30 * 60 * 1000);
      if (present && !s.present && !this.order.includes(s.key)) {
        // like the host (Keys.PlaceTab): a tab goes right above its site's other tabs; a new source on top, music last
        const sibling = s.type === "site" ? this.order.findIndex((k) => this.sims.find((x) => x.key === k)?.host === s.host) : -1;
        const kinds = orderOf(this.rack, this.rackOrder);
        if (kinds) {
          // a rack template: on top of the first deck here of its kind or a lower one (Racks.InsertIndex)
          const rank = kinds.indexOf(this.kindOf(s.key, s));
          const at = this.order.findIndex((k) => this.sims.some((x) => x.key === k && x.present) && kinds.indexOf(this.kindOf(k)) >= rank);
          this.order.splice(at < 0 ? this.order.length : at, 0, s.key);
          if (sibling < 0) this.unacked.add(s.key);
        } else if (sibling >= 0) this.order.splice(sibling, 0, s.key);
        else {
          if (s.music) this.order.push(s.key);
          else this.order.unshift(s.key);
          this.unacked.add(s.key);
        }
      }
      s.present = present;
    }
    if (this.studioCase) this.unacked.clear(); // a case starts with its decks known: no "New" notes

    // DuckPlanner.Plan: walk the rack from the top; the first source playing wins and everything below fades.
    // A spotlight overrides that: only its decks are heard, every other one waits, Bypass or not.
    // So does a music app that has the speakers to itself while its window is the one in use (FL Studio on ASIO4ALL):
    // nothing else can be heard, so every other deck waits for it, spotlight or not.
    for (const k of [...this.spotlight]) if (!this.sims.some((s) => s.key === k && s.present)) this.spotlight.delete(k);
    const inFront = this.enabled && this.studioInFront();
    const lit = inFront ? STUDIO_KEY : this.enabled ? this.order.find((k) => this.spotlight.has(k)) ?? null : null;
    let winner: string | null = null;
    let dipper: string | null = null;
    const duck = new Map<string, string | null>();
    const dip = new Set<string>();
    if (lit) {
      winner = lit;
      for (const key of this.order) duck.set(key, key === lit || (!inFront && this.spotlight.has(key)) ? null : lit);
    }
    for (const key of lit ? [] : this.order) {
      const s = this.sims.find((x) => x.key === key);
      if (!s || !s.present) continue;
      if (!this.enabled || this.exempt.has(key)) {
        duck.set(key, null);
        continue;
      }
      // a studio on its sound card's own driver blocks nothing and can't be paused; one holding the speakers from
      // another window comes after what is on screen, whatever its place in the rack (settled below)
      if (key === STUDIO_KEY && this.studio.mode !== "shared") {
        duck.set(key, null);
        continue;
      }
      if (winner) {
        duck.set(key, winner);
        continue;
      }
      duck.set(key, null);
      if (this.shortMarked(key)) {
        // short sounds never pause anything: what plays below only dips while one sounds
        if (s.playing && !dipper) dipper = key;
        continue;
      }
      if (dipper) dip.add(key);
      let active = s.playing;
      const maybePlaying = s.type === "app" ? s.wants : s.ducked;
      if (!active && s.ducked && maybePlaying) {
        active = true;
        s.lastHeard = t;
        s.playing = true;
      }
      if (active) winner = key;
    }
    // the studio in another window, still holding the speakers: what plays on screen pauses it, if it may be paused
    const studio = this.sims.find((x) => x.key === STUDIO_KEY);
    if (!lit && this.enabled && studio?.present && this.studio.mode === "exclusive" && !this.exempt.has(STUDIO_KEY)) {
      const holdsBehind = studio.wants && this.studio.letsGo !== true;
      duck.set(STUDIO_KEY, holdsBehind && winner && this.studio.canPause && this.studioPauseAllowed ? winner : null);
    }
    let anyDucked = false;
    for (const s of this.sims) {
      const by = s.present ? duck.get(s.key) ?? null : null;
      s.ducked = by !== null;
      s.duckedBy = by;
      if (s.ducked) anyDucked = true;
      const dipNow = !s.ducked && dip.has(s.key);
      if (s.ducked) s.dipped = false;
      else if (dipNow) s.dipped = true;
      else if (s.gain >= 1) s.dipped = false;
      s.gain = this.unseen(s)
        ? s.ducked ? 0 : 1 // it has no volume to turn down: paused at once, and playing again at once
        : s.dipped
          ? fadeStep(s.gain, dipNow ? DIP_GAIN : 1, TICK, 150, 700)
          : fadeStep(s.gain, s.ducked ? 0 : 1, TICK, this.fadeOut, this.fadeIn);
    }
    this.leader = anyDucked || inFront ? winner : null;
    this.tickPairing();

    if (t - this.lastPush >= 100) this.push();
  }

  /** The preview's FL Studio, on a driver Windows can't see into (not the shared one): no level, no volume to set. */
  private unseen(s: Sim) {
    return s.key === STUDIO_KEY && this.studio.mode !== "shared";
  }
  /** It makes sound, and has the speakers to itself: in front on an exclusive driver, or holding on while its window is behind (unless it lets go). */
  private studioHolding(s: Sim) {
    return this.studio.mode === "exclusive" && s.wants && !s.ducked && (this.studioFront || this.studio.letsGo !== true);
  }
  /** It has the speakers and its window is the one in use: every other deck waits for it. */
  private studioInFront() {
    const s = this.sims.find((x) => x.key === STUDIO_KEY);
    return !!s && s.present && this.studio.mode === "exclusive" && s.wants && this.studioFront;
  }
  /** What the host reports about how it uses the speakers (Output). */
  private studioOutput(s: Sim): Output {
    const c = this.studio;
    return {
      driver: c.driver,
      mode: c.mode,
      holding: this.studioHolding(s),
      front: this.studioFront,
      letsGo: c.letsGo,
      canPause: c.canPause,
      pauseAllowed: this.studioPauseAllowed,
      metered: c.metered,
      tip: c.tip,
    };
  }

  /** Like the host: what's playing below fades out and is paused; Discord has no media controls, so it is muted. */
  private holdOf(s: Sim): Hold | null {
    if (!s.ducked || !s.wants) return null;
    if (s.gain > 0.001) return "fading";
    return s.key === "app:discord.exe" ? "muted" : "paused";
  }

  private shortMarked(key: string) {
    const m = this.short.get(key);
    return m === "yes" || m === "auto";
  }

  private kindOf(key: string, sim?: Sim): RackKind {
    const s = sim ?? this.sims.find((x) => x.key === key);
    return s ? kindOfDeck(describeDeck(this.describe(s)), this.shortMarked(key)) : "other";
  }

  private describe(s: Sim): Source {
    const base: Source = {
      key: s.key,
      type: s.type,
      name: s.name,
      level: Math.round(s.level * 1000) / 1000,
      playing: s.playing,
      ducked: s.ducked,
      duckedBy: s.duckedBy,
      dipped: s.dipped && !s.ducked,
      gain: Math.round(s.gain * 1000) / 1000,
      hold: this.holdOf(s),
      volume: this.volumes.get(s.key) ?? 1,
      exempt: this.exempt.has(s.key),
      shortSounds: this.shortMarked(s.key),
      isNew: this.unacked.has(s.key),
      music: s.music,
      active: s.wants,
      controls: CONTROLS[s.key] ?? { play: false, next: false, prev: false },
      ...(s.key === STUDIO_KEY ? { output: this.studioOutput(s) } : {}),
    };
    if (s.type === "app") return { ...base, exe: s.exe, subtitle: s.playing || s.ducked ? s.subtitle : null, icon: null, browser: false };
    const tab: Tab = {
      id: s.tab!.id,
      title: s.tab!.title,
      url: s.tab!.url,
      favicon: "",
      audible: s.wants,
      muted: false,
      mutedByUs: false,
      hold: this.holdOf(s),
      browser: "Opera GX",
    };
    return { ...base, host: s.host, tabs: [tab], levelSupported: true };
  }

  private push() {
    this.lastPush = this.t;
    const sources = this.order
      .map((k) => this.sims.find((s) => s.key === k))
      .filter((s): s is Sim => !!s && s.present)
      .map((s) => this.describe(s));
    const tabs = sources.filter((s) => s.type === "site").length;
    const state: EngineState = {
      type: "state",
      enabled: this.enabled,
      onboarded: this.onboarded,
      leader: this.leader,
      spotlight: this.order.filter((k) => this.spotlight.has(k)),
      sources,
      browsers: this.connector === "none" ? [] : [{ id: 1, name: "Opera GX", tabs, status: this.connector }],
      paired: this.describePaired(),
      pairing: this.describePairing(),
      unpaired: this.knock && !this.knockDismissed && Date.now() - this.knock.at < KNOCK_SHOWN ? { browser: this.knock.browser } : null,
      port: 47731,
      fadeOutMs: this.fadeOut,
      fadeInMs: this.fadeIn,
      rack: this.rack,
      rackOrder: this.rackOrder,
      master: this.master,
      update: this.update,
    };
    this.emit(state);
  }

  private emit(msg: HostMessage) {
    this.listeners.forEach((fn) => fn(msg));
  }

  private notice(text: string) {
    this.notices.forEach((fn) => fn(text));
  }
}
