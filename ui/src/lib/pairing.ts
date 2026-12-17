// Small helpers for the pairing screens: the code in groups, the countdown, and "last seen" in words.
import { useEffect, useState } from "react";

/** At most this many browsers can be paired, and a code takes this many tries (host/src/Pairing.cs). */
export const MAX_PAIRED = 8;
export const MAX_TRIES = 3;

/** "ABCDE-FGHJK-MNPQR-STVWX-YZ0123" -> its groups ("ABCDE", ...). Dashes, spaces and case don't matter to the host. */
export function codeGroups(code: string): string[] {
  return code
    .split(/[\s-]+/)
    .map((g) => g.toUpperCase())
    .filter(Boolean);
}

/** The code as a screen reader should say it: letters and digits one at a time, groups apart. */
export function spoken(code: string) {
  return codeGroups(code)
    .map((g) => g.split("").join(" "))
    .join(", ");
}

/** The seconds still left of a code, rounded up so it reads 0:01 until it really ends. */
export function secondsLeft(expiresAt: number, now: number) {
  return Math.max(0, Math.ceil((expiresAt - now) / 1000));
}

/** 42 -> "0:42" */
export function clock(seconds: number) {
  const m = Math.floor(seconds / 60);
  const s = seconds % 60;
  return `${m}:${String(s).padStart(2, "0")}`;
}

/** The time now, refreshed every `every` ms while `on`. Wall-clock time, as the host's own times are. */
export function useNow(on: boolean, every = 250) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!on) return;
    setNow(Date.now());
    const t = window.setInterval(() => setNow(Date.now()), every);
    return () => window.clearInterval(t);
  }, [on, every]);
  return now;
}

const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const DAY = 24 * HOUR;

/** "just now", "5 minutes ago", "3 hours ago", "yesterday", "4 days ago", then the date ("on 12 Nov"). */
export function ago(then: number, now: number) {
  if (!(then > 0)) return "a while ago";
  const d = Math.max(0, now - then);
  if (d < MINUTE) return "just now";
  if (d < HOUR) {
    const n = Math.floor(d / MINUTE);
    return `${n} ${n === 1 ? "minute" : "minutes"} ago`;
  }
  if (d < DAY) {
    const n = Math.floor(d / HOUR);
    return `${n} ${n === 1 ? "hour" : "hours"} ago`;
  }
  const days = Math.floor(d / DAY);
  if (days === 1) return "yesterday";
  if (days < 30) return `${days} days ago`;
  return `on ${shortDate(then, now)}`;
}

/** "12 Nov", with the year when it isn't this one. */
export function shortDate(ms: number, now: number) {
  const date = new Date(ms);
  const sameYear = date.getFullYear() === new Date(now).getFullYear();
  return date.toLocaleDateString(undefined, sameYear ? { day: "numeric", month: "short" } : { day: "numeric", month: "short", year: "numeric" });
}

/** A paired browser's name, or a plain word when the connector never said which one it is. */
export function browserName(name: string | null | undefined) {
  return name || "A browser";
}
