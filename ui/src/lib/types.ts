// Messages exchanged with the Windows host (host/src/MainForm.cs and host/src/AudioEngine.cs).

export type SourceType = "app" | "site";

export interface Tab {
  id: string; // "<connection>:<tabId>"
  title: string;
  url: string;
  favicon: string;
  audible: boolean;
  muted: boolean;
  mutedByUs: boolean;
  hold?: TabHold | null; // what the connector is doing to it (0.3 connectors)
  browser: string;
}

/** What Sound Board is doing to a source: fading it out, holding it paused, or (when it can't be paused) holding it muted. */
export type Hold = "fading" | "paused" | "muted";
export type TabHold = Hold | "left";

export interface Source {
  key: string; // "app:spotify.exe" or "site:instagram.com"
  type: SourceType;
  name: string;
  level: number; // 0..1 linear peak, smoothed
  playing: boolean;
  ducked: boolean;
  duckedBy: string | null;
  /** turned down part of the way for a moment (a short sound above it), not paused */
  dipped?: boolean;
  gain: number; // 0..1, how far the fade has gone
  hold?: Hold | null;
  volume?: number; // 0..1, its own level: the app's volume in Windows, or the site's level in the browser
  levelSupported?: boolean; // sites: false while only an older connector plays it (it can't set levels)
  exempt: boolean;
  /** only short sounds (chess moves, pings), found by itself or set from its menu: what is below dips while one sounds, never paused */
  shortSounds?: boolean;
  isNew: boolean;
  music: boolean;
  active?: boolean; // producing sound underneath, even while faded out
  controls?: Controls; // which of the deck's play, next and previous buttons work
  /** a music app that uses the speakers its own way (see Output); absent for a normal app or tab */
  output?: Output | null;
  // apps
  exe?: string;
  subtitle?: string | null;
  icon?: string | null;
  browser?: boolean;
  // sites (one per site, grouping its tabs)
  host?: string;
  tabs?: Tab[];
}

/**
 * How a music app (FL Studio on ASIO4ALL, a player in WASAPI exclusive mode, a studio on an interface's own driver) uses
 * the speakers. Only on those decks: a normal app has none. See lib/output.ts for the words it gets.
 */
export interface Output {
  /** "ASIO4ALL v2", "FL Studio ASIO", "Focusrite USB ASIO", "Exclusive mode"; null: not known */
  driver: string | null;
  /** exclusive: it takes the speakers from everything else. interface: the sound card's own driver, which lets others be. shared: Windows' mixer, an ordinary deck. */
  mode: "exclusive" | "interface" | "shared";
  /** it has the speakers to itself now */
  holding: boolean;
  /** its window is the one in use (clicking the widget doesn't count as leaving it) */
  front: boolean;
  /** it lets go by itself when you leave its window (FL Studio's Auto close); null: not seen yet */
  letsGo: boolean | null;
  /** Sound Board can pause it */
  canPause: boolean;
  /** the person lets Sound Board pause it (per deck, on unless turned off) */
  pauseAllowed: boolean;
  /** false: no meter and no volume bar; Windows can't see what it plays */
  metered: boolean;
  /** the one thing the person could still do: turn on Auto close once, or update ASIO4ALL to 2.20 or newer */
  tip: "autoClose" | "updateAsio4all" | null;
}

/** The deck's own player buttons: play and pause (one button), next, previous. Shown only where they work. */
export interface Controls {
  play: boolean;
  next: boolean;
  prev: boolean;
}

export type TransportAction = "play" | "pause" | "next" | "prev";

/** What a browser's connector needs, if anything. */
export type BrowserStatus =
  | "ok"
  | "access" // installed, but not allowed into pages yet: its tabs are muted instead of paused
  | "updating" // reloading itself into the newer connector that came with this Sound Board
  | "moved" // asked to update and came back the same: it was loaded from some other folder
  | "reload"; // from Sound Board 0.3 or older: reload it by hand one last time, then it updates itself

export interface BrowserLink {
  id: number; // -1 while it is reloading itself
  name: string;
  tabs: number;
  status: BrowserStatus;
}

/** A browser whose connector has been paired with a code: only paired connectors reach Sound Board. */
export interface PairedBrowser {
  id: string; // 32 hex characters
  name: string | null; // Firefox, Opera GX, Opera, Brave, Microsoft Edge, Vivaldi, Google Chrome, Chromium, or unknown
  connected: boolean;
  pairedAt: number; // Unix ms
  lastSeen: number; // Unix ms
}

/** waiting: a code is showing. paired: it worked. expired: the minute ran out. used: three wrong tries ended it. full: 8 are paired already. */
export type PairStatus = "waiting" | "paired" | "expired" | "used" | "full";

/** The code being shown, or how pairing went (the host clears a finished one after a minute). */
export interface PairingState {
  status: PairStatus;
  code: string | null; // 26 characters in groups of 5-5-5-5-6 with dashes; only while waiting
  expiresAt: number; // Unix ms; 0 when not waiting
  triesLeft: number;
  browser: string | null; // the browser that just paired
  lifetimeMs: number; // 60000
}

/** An unpaired connector knocked in the last minute. */
export interface UnpairedKnock {
  browser: string | null;
}

/** Windows' own output volume (the default speakers or headphones). */
export interface MasterVolume {
  volume: number; // 0..1
  muted: boolean;
}

/** Sound Board's own updating (host/src/Updater.cs). Nothing runs by itself: "checking" starts from the person's click. */
export type UpdateStatus = "idle" | "checking" | "latest" | "available" | "downloading" | "installing" | "failed";

export interface UpdateState {
  status: UpdateStatus;
  current: string; // the version running now
  latest: string | null; // the newest signed release found (set once a check has found one)
  progress: number; // 0..1 while downloading
  /** why it failed (see lib/update.ts for the words): notInstalled, missing, network, signature, manifest, key, address, size, hash, staging, swap, restart */
  error: string | null;
  /** this copy is the installed one: only that one updates itself, a copy run from a build folder says so instead */
  installed: boolean;
  /** a downloaded exe was opened and the installed copy opened instead */
  fromDownload: boolean;
}

export interface EngineState {
  type: "state";
  enabled: boolean;
  onboarded: boolean;
  leader: string | null;
  /** The decks tapped into the spotlight, in rack order: only these are heard. Empty: none. */
  spotlight?: string[];
  sources: Source[]; // in rack order, top first
  browsers: BrowserLink[];
  /** the paired browsers, at most 8 */
  paired?: PairedBrowser[];
  /** a code showing in the Pair browser sheet, or how it went; null when nothing is going on */
  pairing?: PairingState | null;
  /** a connector that isn't paired knocked in the last minute (and the person hasn't said "Not now") */
  unpaired?: UnpairedKnock | null;
  port: number;
  fadeOutMs: number; // how long the sources below take to go quiet
  fadeInMs: number; // and to come back
  /** the rack template: which kinds of deck go above which (see lib/racks.ts) */
  rack?: RackName;
  rackOrder?: RackKind[]; // the person's own order of kinds, for "own"
  master?: MasterVolume | null;
  /** Check for updates; missing or null (an older app): nothing about updating is shown */
  update?: UpdateState | null;
}

/** Rack templates: newest (none: new decks on top, music at the bottom), two ready orders, and the person's own. */
export type RackName = "newest" | "reels" | "videos" | "own";
export type RackKind = "call" | "reel" | "video" | "show" | "other" | "music" | "short";

export interface InstalledBrowser {
  name: string;
  exe: string;
  extensionsUrl: string;
  kind?: "chromium" | "firefox";
}

export interface HostEnv {
  type: "env";
  version: string;
  extensionPath: string;
  firefoxExtensionPath?: string; // the same connector, built for Firefox
  defaultBrowser: string | null;
  installedBrowsers: InstalledBrowser[];
  pinned: boolean; // kept open: it doesn't shrink to its chip when another app is clicked
  collapsed?: boolean;
  sandbox?: boolean;
  host: "webview2" | "preview";
  backdrop: string; // acrylic | mica | blur | none
}

/** The window is shrinking to its chip or opening again. settled: it has its final size. */
export interface ViewChange {
  type: "view";
  collapsed: boolean;
  settled: boolean;
  /** The open widget's size in the screen's own pixels. */
  fullWidth?: number;
  fullHeight?: number;
}

export type HostMessage = EngineState | HostEnv | ViewChange;

export type UiMessage =
  | { type: "ready" }
  | { type: "drag" }
  | { type: "resize"; edge: string }
  /** The title's minimize button: fold up into the bar now, even when kept open. */
  | { type: "minimize" }
  /** The bar's size in the screen's own pixels: the title, measured as the page draws it (see useBarSize). */
  | { type: "chipSize"; width: number; height: number }
  | { type: "quit" }
  | { type: "pin"; value: boolean }
  | { type: "openExtensions"; browser: string }
  | { type: "showExtensionFolder"; firefox?: boolean }
  /** The connector in that browser opens its small window that asks, once, to be let into pages. */
  | { type: "askAccess"; browser: number }
  | { type: "copy"; text: string }
  /** A new one-time code (the one before stops working). */
  | { type: "pairStart" }
  /** Ends the code, or clears how it went. */
  | { type: "pairCancel" }
  | { type: "forgetBrowser"; id: string }
  /** The notice's "Not now": quiet until Sound Board starts again. */
  | { type: "dismissUnpaired" }
  /** Check for updates: the only time Sound Board goes online. */
  | { type: "checkUpdate" }
  /** Only while an update is available: downloads it, checks its signature, puts it in place and restarts by itself. */
  | { type: "installUpdate" }
  | { type: "openUrl"; url: string }
  | { type: "reorder"; keys: string[] }
  | { type: "setEnabled"; value: boolean }
  | { type: "setExempt"; key: string; value: boolean }
  /** Short sounds (they dip what is below) for the deck's site or app: true or false, as the person says. */
  | { type: "setShortSounds"; key: string; value: boolean }
  /** A music app's deck (only where output.canPause): whether Sound Board may pause it for what is on screen. */
  | { type: "setStudioPause"; key: string; value: boolean }
  /** A rack template: sorts the rack by it now, and places new decks by it. */
  | { type: "setRack"; rack: RackName; order?: RackKind[] }
  /** Tapped a deck: into the spotlight (only the spotlit decks are heard), or out of it again. */
  | { type: "spotlight"; key: string; value: boolean }
  /** One of a deck's player buttons. */
  | { type: "transport"; key: string; action: TransportAction }
  | { type: "ack"; key: string }
  | { type: "ackAll" }
  | { type: "onboarded"; value: boolean }
  | { type: "focus"; key: string; tab?: string }
  | { type: "setFades"; fadeOutMs: number; fadeInMs: number }
  | { type: "setVolume"; key: string; value: number }
  | { type: "setMaster"; value?: number; muted?: boolean }
  | { type: "expand"; hover: boolean }
  | { type: "holdOpen"; value: boolean }
  /** A click inside the widget: if it opened on hover, it now stays open until you click elsewhere. */
  | { type: "touch" }
  | { type: "warmed" }
  | { type: "hide" }
  /** Moves the pointer down (up, if negative) this many screen pixels: it rides along with a deck the wheel moved. */
  | { type: "nudgePointer"; dy: number };
