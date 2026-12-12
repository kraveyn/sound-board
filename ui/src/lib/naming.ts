// Turns raw sources (an exe, a site with tabs) into the short labels the rack shows:
// a name ("Instagram"), what it is playing ("Reel") and a detail line (the clean tab or song title).
import type { Source, Tab } from "./types";

export type Kind = "Reel" | "Short" | "Video" | "Story" | "Live" | "Call" | "Music" | "Show" | "Podcast" | "Voice";
export type Family = "music" | "video" | "social" | "call" | "chat" | "game" | "web" | "app";

interface SiteInfo {
  name: string;
  family: Family;
  kind?: Kind;
}

const SITES: Record<string, SiteInfo> = {
  "instagram.com": { name: "Instagram", family: "social" },
  "youtube.com": { name: "YouTube", family: "video" },
  "music.youtube.com": { name: "YouTube Music", family: "music", kind: "Music" },
  "open.spotify.com": { name: "Spotify", family: "music", kind: "Music" },
  "spotify.com": { name: "Spotify", family: "music", kind: "Music" },
  "soundcloud.com": { name: "SoundCloud", family: "music", kind: "Music" },
  "music.apple.com": { name: "Apple Music", family: "music", kind: "Music" },
  "music.amazon.in": { name: "Amazon Music", family: "music", kind: "Music" },
  "music.amazon.com": { name: "Amazon Music", family: "music", kind: "Music" },
  "jiosaavn.com": { name: "JioSaavn", family: "music", kind: "Music" },
  "gaana.com": { name: "Gaana", family: "music", kind: "Music" },
  "wynk.in": { name: "Wynk", family: "music", kind: "Music" },
  "deezer.com": { name: "Deezer", family: "music", kind: "Music" },
  "tidal.com": { name: "Tidal", family: "music", kind: "Music" },
  "bandcamp.com": { name: "Bandcamp", family: "music", kind: "Music" },
  "netflix.com": { name: "Netflix", family: "video", kind: "Show" },
  "primevideo.com": { name: "Prime Video", family: "video", kind: "Show" },
  "hotstar.com": { name: "JioHotstar", family: "video", kind: "Show" },
  "jiohotstar.com": { name: "JioHotstar", family: "video", kind: "Show" },
  "jiocinema.com": { name: "JioCinema", family: "video", kind: "Show" },
  "sonyliv.com": { name: "SonyLIV", family: "video", kind: "Show" },
  "zee5.com": { name: "ZEE5", family: "video", kind: "Show" },
  "disneyplus.com": { name: "Disney+", family: "video", kind: "Show" },
  "crunchyroll.com": { name: "Crunchyroll", family: "video", kind: "Show" },
  "twitch.tv": { name: "Twitch", family: "video", kind: "Live" },
  "kick.com": { name: "Kick", family: "video", kind: "Live" },
  "vimeo.com": { name: "Vimeo", family: "video", kind: "Video" },
  "dailymotion.com": { name: "Dailymotion", family: "video", kind: "Video" },
  "tiktok.com": { name: "TikTok", family: "social", kind: "Video" },
  "facebook.com": { name: "Facebook", family: "social" },
  "x.com": { name: "X", family: "social" },
  "twitter.com": { name: "X", family: "social" },
  "reddit.com": { name: "Reddit", family: "social" },
  "linkedin.com": { name: "LinkedIn", family: "social" },
  "snapchat.com": { name: "Snapchat", family: "social" },
  "threads.net": { name: "Threads", family: "social" },
  "threads.com": { name: "Threads", family: "social" },
  "pinterest.com": { name: "Pinterest", family: "social" },
  "meet.google.com": { name: "Google Meet", family: "call", kind: "Call" },
  "teams.microsoft.com": { name: "Teams", family: "call", kind: "Call" },
  "teams.live.com": { name: "Teams", family: "call", kind: "Call" },
  "zoom.us": { name: "Zoom", family: "call", kind: "Call" },
  "app.zoom.us": { name: "Zoom", family: "call", kind: "Call" },
  "web.whatsapp.com": { name: "WhatsApp", family: "chat" },
  "web.telegram.org": { name: "Telegram", family: "chat" },
  "discord.com": { name: "Discord", family: "chat" },
  "messenger.com": { name: "Messenger", family: "chat" },
  "chatgpt.com": { name: "ChatGPT", family: "web" },
  "claude.ai": { name: "Claude", family: "web" },
  "gemini.google.com": { name: "Gemini", family: "web" },
  "duolingo.com": { name: "Duolingo", family: "web" },
  "coursera.org": { name: "Coursera", family: "video" },
  "udemy.com": { name: "Udemy", family: "video" },
  "local-file": { name: "Local file", family: "web" },
};

const APPS: Record<string, { family: Family; kind?: Kind }> = {
  "spotify.exe": { family: "music", kind: "Music" },
  "applemusic.exe": { family: "music", kind: "Music" },
  "itunes.exe": { family: "music", kind: "Music" },
  "tidal.exe": { family: "music", kind: "Music" },
  "deezer.exe": { family: "music", kind: "Music" },
  "amazon music.exe": { family: "music", kind: "Music" },
  "vlc.exe": { family: "video" },
  "mpc-hc64.exe": { family: "video" },
  "potplayermini64.exe": { family: "video" },
  "discord.exe": { family: "call" },
  "ms-teams.exe": { family: "call" },
  "teams.exe": { family: "call" },
  "zoom.exe": { family: "call" },
  "skype.exe": { family: "call" },
  "whatsapp.exe": { family: "chat" },
  "whatsapp.root.exe": { family: "chat" },
  "telegram.exe": { family: "chat" },
  "steam.exe": { family: "game" },
  "steamwebhelper.exe": { family: "game" },
};

/** The most specific SITES entry for a host: "in.linkedin.com" -> "linkedin.com". */
function lookupSite(host?: string | null): SiteInfo | undefined {
  if (!host) return undefined;
  let h = host.toLowerCase();
  for (;;) {
    const hit = SITES[h];
    if (hit) return hit;
    const dot = h.indexOf(".");
    if (dot < 0 || h.indexOf(".", dot + 1) < 0) return undefined;
    h = h.slice(dot + 1);
  }
}

export function siteName(host?: string | null) {
  const info = lookupSite(host);
  if (info) return info.name;
  return host || "Web page";
}

function pathOf(url?: string) {
  if (!url) return "";
  try {
    return new URL(url).pathname.toLowerCase();
  } catch {
    return "";
  }
}

/** What a tab is playing, guessed from the site and the page address. */
export function kindFor(host: string | undefined, url: string | undefined): Kind | undefined {
  const info = lookupSite(host);
  const p = pathOf(url);
  const h = (host || "").toLowerCase();
  if (h.endsWith("instagram.com")) {
    if (/^\/reels?\//.test(p) || p === "/reels") return "Reel";
    if (p.startsWith("/stories/")) return "Story";
    if (p.includes("/live")) return "Live";
    if (p.startsWith("/direct/")) return "Voice";
    return undefined;
  }
  if (h === "youtube.com" || h.endsWith(".youtube.com")) {
    if (h.startsWith("music.")) return "Music";
    if (p.startsWith("/shorts/")) return "Short";
    if (p.startsWith("/live") || p.endsWith("/live")) return "Live";
    if (p.startsWith("/watch") || p.startsWith("/embed/")) return "Video";
    return undefined;
  }
  if (h.endsWith("facebook.com")) {
    if (p.startsWith("/reel")) return "Reel";
    if (p.startsWith("/stories/")) return "Story";
    if (p.startsWith("/watch") || p.includes("/videos/")) return "Video";
    return undefined;
  }
  if (h.endsWith("x.com") || h.endsWith("twitter.com")) {
    if (p.includes("/status/")) return "Video";
    return undefined;
  }
  if (h.endsWith("spotify.com") && p.startsWith("/episode/")) return "Podcast";
  return info?.kind;
}

const SITE_SUFFIX =
  /\s*[-–—|•·:/]\s*(YouTube( Music)?|Instagram( photos and videos)?|Facebook|TikTok|Twitch|Netflix|Spotify|Spotify - Web Player|Web Player|Reddit|LinkedIn|SoundCloud|X|Prime Video|JioHotstar|Hotstar|Google Meet|Microsoft Teams|Zoom|WhatsApp|Discord|Vimeo)\s*$/i;

const BORING = /^(instagram|youtube|youtube music|facebook|tiktok|reels?|home|feed|new tab|untitled|loading…?|spotify( premium| free)?|whatsapp|discord|x|watch|explore|for you)$/i;

function escapeRe(s: string) {
  return s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

/** Strips counters, site names and other noise from a page or window title. */
export function cleanTitle(raw: string | null | undefined, name: string): string | undefined {
  if (!raw) return undefined;
  let t = raw
    .replace(/^\(\d+\+?\)\s*/, "") // "(3) Inbox"
    .replace(/^[▶►⏵\u{1F534}\u{1F50A}\s]+/u, "") // ▶ ► ⏵ 🔴 🔊
    .trim();

  // "someone on Instagram: “caption”"
  const ig = /^(.*?) on Instagram:\s*["“](.+?)["”]?\s*$/s.exec(t);
  if (ig) t = ig[2];

  for (let i = 0; i < 2; i++) {
    t = t.replace(new RegExp(`\\s*[-–—|•·:/]\\s*${escapeRe(name)}\\s*$`, "i"), "");
    t = t.replace(SITE_SUFFIX, "");
  }
  t = t.replace(/\s+/g, " ").trim();
  if (!t || t.toLowerCase() === name.toLowerCase() || BORING.test(t)) return undefined;
  return t;
}

/** The tab that best represents a site: one making sound, else one we muted, else the first. */
export function pickTab(tabs?: Tab[]): Tab | undefined {
  if (!tabs || tabs.length === 0) return undefined;
  return tabs.find((t) => t.audible && !t.muted) ?? tabs.find((t) => t.mutedByUs) ?? tabs.find((t) => t.audible) ?? tabs[0];
}

export interface Display {
  name: string;
  kind?: Kind;
  detail?: string;
  family: Family;
  icon?: string;
  tab?: Tab;
  extraTabs: number;
  where?: string; // "in Opera GX"
}

export function describe(s: Source): Display {
  if (s.type === "site") {
    const info = lookupSite(s.host);
    const name = info?.name ?? s.host ?? s.name;
    const tab = pickTab(s.tabs);
    // other tabs of the same site that are making sound right now (or that we silenced)
    const busy = (s.tabs ?? []).filter((t) => t !== tab && (t.audible || t.mutedByUs)).length;
    return {
      name,
      kind: kindFor(s.host, tab?.url),
      detail: cleanTitle(tab?.title, name),
      family: info?.family ?? (s.music ? "music" : "web"),
      icon: tab?.favicon || undefined,
      tab,
      extraTabs: busy,
      where: tab?.browser ? `in ${tab.browser}` : undefined,
    };
  }
  const exe = (s.exe ?? "").toLowerCase();
  const app = APPS[exe];
  const family: Family = s.browser ? "web" : app?.family ?? (s.music ? "music" : "app");
  return {
    name: s.name,
    kind: app?.kind ?? (s.music ? "Music" : undefined),
    detail: cleanTitle(s.subtitle, s.name),
    family,
    icon: s.icon || undefined,
    extraTabs: 0,
  };
}

/** "Instagram Reel", "Spotify", "YouTube Short" */
export function shortLabel(d: Display) {
  return d.kind && d.kind !== "Music" && d.kind !== "Call" ? `${d.name} ${d.kind.toLowerCase()}` : d.name;
}
