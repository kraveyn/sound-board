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
  // apps
  exe?: string;
  subtitle?: string | null;
  icon?: string | null;
  browser?: boolean;
  // sites (one per site, grouping its tabs)
  host?: string;
  tabs?: Tab[];
}

export interface BrowserLink {
  id: number;
  name: string;
  tabs: number;
  outdated?: boolean; // an older connector that can only mute, not pause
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
}

export interface HostEnv {
  type: "env";
  version: string;
  extensionPath: string;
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
}

export type HostMessage = EngineState | HostEnv | ViewChange;

export type UiMessage =
  | { type: "ready" }
  | { type: "drag" }
  | { type: "resize"; edge: string }
  | { type: "hide" }
  | { type: "quit" }
  | { type: "pin"; value: boolean }
  | { type: "openExtensions"; browser: string }
  | { type: "showExtensionFolder" }
  | { type: "copy"; text: string }
  | { type: "openUrl"; url: string }
  | { type: "reorder"; keys: string[] }
  | { type: "setEnabled"; value: boolean }
  | { type: "setExempt"; key: string; value: boolean }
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
  | { type: "touch" };
