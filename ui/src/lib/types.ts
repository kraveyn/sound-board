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
  gain: number; // 0..1, how far the fade has gone
  hold?: Hold | null;
  volume?: number; // 0..1, its own level: the app's volume in Windows, or the site's level in the browser
  levelSupported?: boolean; // sites: false while only an older connector plays it (it can't set levels)
  exempt: boolean;
  isNew: boolean;
  music: boolean;
  active?: boolean; // producing sound underneath, even while faded out
  controls?: Controls; // which of the deck's play, next and previous buttons work
  // apps
  exe?: string;
  subtitle?: string | null;
  icon?: string | null;
  browser?: boolean;
  // sites (one per site, grouping its tabs)
  host?: string;
  tabs?: Tab[];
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

/** Windows' own output volume (the default speakers or headphones). */
export interface MasterVolume {
  volume: number; // 0..1
  muted: boolean;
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
  port: number;
  fadeOutMs: number; // how long the sources below take to go quiet
  fadeInMs: number; // and to come back
  master?: MasterVolume | null;
}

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
  | { type: "openUrl"; url: string }
  | { type: "reorder"; keys: string[] }
  | { type: "setEnabled"; value: boolean }
  | { type: "setExempt"; key: string; value: boolean }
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
  | { type: "warmed" };
