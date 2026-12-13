// A stand-in for the Windows host, used when the UI runs in an ordinary browser (the preview).
// It simulates a few sources and runs the same rules as host/src/Planner.cs: the ones below something playing fade out and pause.
import { FADE_DEFAULTS, FADE_IN_MAX, FADE_OUT_MAX, fadeStep } from "./fades";
import { PREVIEW_HEIGHT, PREVIEW_WIDTH } from "./previewSize";
import type { BrowserStatus, Controls, EngineState, Hold, HostEnv, HostMessage, MasterVolume, Source, Tab, UiMessage } from "./types";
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
  level: number;
  seed: number;
}

const TICK = 50;

const SONGS = ["Velvet Static - Slow Hours", "Paper Lanterns - Slow Hours", "Low Tide Radio - Slow Hours"];

// which of each preview deck's player buttons work, as the connector and Windows report them
const CONTROLS: Record<string, Controls> = {
  "app:spotify.exe": { play: true, next: true, prev: true },
  "tab:Opera GX#204": { play: true, next: false, prev: true },
  "tab:Opera GX#311": { play: true, next: true, prev: true },
  "tab:Opera GX#318": { play: true, next: true, prev: true },
};
const APP_HOLD = 1500;
const SITE_HOLD = 500;

const THRESHOLD = 0.0015;
const CYCLE = 22000;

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
  private lastPush = 0;
  private timer: number | undefined;
  private volumes = new Map<string, number>(); // each source's own level
  private master: MasterVolume = { volume: 0.72, muted: false };
  private holdOpen = false;
  /** How the preview's browser connector is doing (?connector=access|reload|updating|moved|none to show the others). */
  private connector: BrowserStatus | "none" = (() => {
    const v = new URLSearchParams(window.location.search).get("connector");
    return v === "access" || v === "reload" || v === "updating" || v === "moved" || v === "none" ? v : "ok";
  })();
  private viewTimer: number | undefined;
  /** The preview window is folded up into its bar. */
  collapsed = false;
  /** The bar's size as the page measured it (CSS pixels), for PreviewStage. */
  barSize: { width: number; height: number } | null = null;
  private env: HostEnv = {
    type: "env",
    version: "0.6.0",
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
    this.timer = window.setInterval(() => this.tick(), TICK);
  }

  dispose() {
    window.clearInterval(this.timer);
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
    return this.sims.find((s) => s.key === key)?.wants ?? false;
  }
  toggle(key: string) {
    if (key === "app:discord.exe") {
      this.pingUntil = this.t + 700;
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
    ];
  }

  private make(p: Partial<Sim> & Pick<Sim, "key" | "type" | "name" | "music" | "voice" | "appearAt" | "seed">): Sim {
    return { wants: false, present: false, everHeard: false, lastHeard: -1e9, playing: false, gain: 1, ducked: false, duckedBy: null, level: 0, ...p };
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
      if (s.type === "app") {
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
      s.playing = s.everHeard && t - s.lastHeard < (s.type === "app" ? APP_HOLD : SITE_HOLD);
      s.level = raw >= s.level ? raw : s.level * 0.7 + raw * 0.3;

      const present = s.everHeard && (s.type === "site" || s.ducked || s.gain < 0.999 || t - s.lastHeard < 30 * 60 * 1000);
      if (present && !s.present && !this.order.includes(s.key)) {
        // like the host (Keys.PlaceTab): a tab goes right above its site's other tabs; a new source on top, music last
        const sibling = s.type === "site" ? this.order.findIndex((k) => this.sims.find((x) => x.key === k)?.host === s.host) : -1;
        if (sibling >= 0) this.order.splice(sibling, 0, s.key);
        else {
          if (s.music) this.order.push(s.key);
          else this.order.unshift(s.key);
          this.unacked.add(s.key);
        }
      }
      s.present = present;
    }

    // DuckPlanner.Plan: walk the rack from the top; the first source playing wins and everything below fades.
    // A spotlight overrides that: only its decks are heard, every other one waits, Bypass or not.
    for (const k of [...this.spotlight]) if (!this.sims.some((s) => s.key === k && s.present)) this.spotlight.delete(k);
    const lit = this.enabled ? this.order.find((k) => this.spotlight.has(k)) ?? null : null;
    let winner: string | null = null;
    const duck = new Map<string, string | null>();
    if (lit) {
      winner = lit;
      for (const key of this.order) duck.set(key, this.spotlight.has(key) ? null : lit);
    }
    for (const key of lit ? [] : this.order) {
      const s = this.sims.find((x) => x.key === key);
      if (!s || !s.present) continue;
      if (!this.enabled || this.exempt.has(key)) {
        duck.set(key, null);
        continue;
      }
      if (winner) {
        duck.set(key, winner);
        continue;
      }
      duck.set(key, null);
      let active = s.playing;
      const maybePlaying = s.type === "app" ? s.wants : s.ducked;
      if (!active && s.ducked && maybePlaying) {
        active = true;
        s.lastHeard = t;
        s.playing = true;
      }
      if (active) winner = key;
    }
    let anyDucked = false;
    for (const s of this.sims) {
      const by = s.present ? duck.get(s.key) ?? null : null;
      s.ducked = by !== null;
      s.duckedBy = by;
      if (s.ducked) anyDucked = true;
      s.gain = fadeStep(s.gain, s.ducked ? 0 : 1, TICK, this.fadeOut, this.fadeIn);
    }
    this.leader = anyDucked ? winner : null;

    if (t - this.lastPush >= 100) this.push();
  }

  /** Like the host: what's playing below fades out and is paused; Discord has no media controls, so it is muted. */
  private holdOf(s: Sim): Hold | null {
    if (!s.ducked || !s.wants) return null;
    if (s.gain > 0.001) return "fading";
    return s.key === "app:discord.exe" ? "muted" : "paused";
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
      gain: Math.round(s.gain * 1000) / 1000,
      hold: this.holdOf(s),
      volume: this.volumes.get(s.key) ?? 1,
      exempt: this.exempt.has(s.key),
      isNew: this.unacked.has(s.key),
      music: s.music,
      active: s.wants,
      controls: CONTROLS[s.key] ?? { play: false, next: false, prev: false },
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
      port: 47731,
      fadeOutMs: this.fadeOut,
      fadeInMs: this.fadeIn,
      master: this.master,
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
