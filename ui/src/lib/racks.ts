// Rack templates: ready orders of the kinds of deck, highest first. The app sorts by them and places new decks by
// them (host/src/Planner.cs, Racks); this is how the widget names and shows them.
import { Bell, Clapperboard, Globe, Music2, Phone, Play, Tv, type LucideIcon } from "lucide-react";
import type { Display } from "./naming";
import type { RackKind, RackName } from "./types";

export const KINDS: Record<RackKind, { label: string; hint: string; icon: LucideIcon }> = {
  call: { label: "Calls", hint: "Meet, Discord, Teams", icon: Phone },
  reel: { label: "Reels & Shorts", hint: "Instagram, Shorts, TikTok", icon: Clapperboard },
  video: { label: "Videos", hint: "YouTube, Twitch", icon: Play },
  show: { label: "Shows & podcasts", hint: "Netflix, Prime Video", icon: Tv },
  other: { label: "Everything else", hint: "Games, other sites and apps", icon: Globe },
  music: { label: "Music", hint: "Spotify, YouTube Music", icon: Music2 },
  short: { label: "Short sounds", hint: "Chess moves, pings", icon: Bell },
};

// short sounds just above music, so a chess move dips the music instead of waiting under it (as the app's Racks)
const REELS: RackKind[] = ["call", "reel", "video", "show", "other", "short", "music"];
const VIDEOS: RackKind[] = ["call", "video", "reel", "show", "other", "short", "music"];

export const RACKS: { id: RackName; name: string }[] = [
  { id: "newest", name: "Newest on top" },
  { id: "reels", name: "Reels first" },
  { id: "videos", name: "Videos first" },
  { id: "own", name: "Your own" },
];

/** Every kind once: the person's order, with any it lacks put back where "Reels first" has them (as the app does). */
export function complete(own?: readonly string[] | null): RackKind[] {
  const list: RackKind[] = [];
  for (const k of own ?? []) if ((REELS as string[]).includes(k) && !list.includes(k as RackKind)) list.push(k as RackKind);
  REELS.forEach((k, i) => {
    if (list.includes(k)) return;
    let at = 0;
    for (let j = i - 1; j >= 0; j--) {
      const p = list.indexOf(REELS[j]);
      if (p >= 0) {
        at = p + 1;
        break;
      }
    }
    list.splice(at, 0, k);
  });
  return list;
}

/** The kinds in a template's order; null for "newest", which sorts nothing. */
export function orderOf(rack: RackName, own?: readonly string[] | null): RackKind[] | null {
  if (rack === "reels") return REELS;
  if (rack === "videos") return VIDEOS;
  if (rack === "own") return complete(own);
  return null;
}

/** A deck's kind, as the app works it out (Racks.KindOf): for the preview, which has no app. */
export function kindOfDeck(d: Display, shortSounds: boolean): RackKind {
  if (shortSounds) return "short";
  if (d.kind === "Call" || d.kind === "Voice" || d.family === "call") return "call";
  if (d.kind === "Show" || d.kind === "Podcast") return "show";
  if (d.kind === "Music" || d.family === "music") return "music";
  if (d.kind === "Reel" || d.kind === "Short" || d.kind === "Story" || d.family === "social") return "reel";
  if (d.kind === "Video" || d.kind === "Live" || d.family === "video") return "video";
  return "other";
}
