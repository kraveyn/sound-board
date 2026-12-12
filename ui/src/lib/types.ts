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
  browser: string;
}

export interface Source {
  key: string; // "app:spotify.exe" or "site:instagram.com"
  type: SourceType;
  name: string;
  level: number; // 0..1 linear peak, smoothed
  playing: boolean;
  ducked: boolean;
  duckedBy: string | null;
  gain: number; // 0..1, how far the fade has gone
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
  pinned: boolean;
  host: "webview2" | "preview";
  backdrop: string; // acrylic | mica | blur | none
}

export type HostMessage = EngineState | HostEnv;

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
  | { type: "setFades"; fadeOutMs: number; fadeInMs: number };
