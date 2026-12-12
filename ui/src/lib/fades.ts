// Fade timing, chosen by the user. Mirrors host/src/Planner.cs (class Fade).

export const FADE_OUT_MAX = 3000;
export const FADE_IN_MAX = 5000;
export const FADE_STEP = 100;
export const FADE_DEFAULTS = { fadeOutMs: 300, fadeInMs: 1000 };

export interface FadePreset {
  name: string;
  fadeOutMs: number;
  fadeInMs: number;
}

export const PRESETS: FadePreset[] = [
  { name: "Snappy", fadeOutMs: 100, fadeInMs: 400 },
  { name: "Smooth", fadeOutMs: 300, fadeInMs: 1000 },
  { name: "Gentle", fadeOutMs: 800, fadeInMs: 3000 },
];

/** 300 -> "0.3", 1000 -> "1", 2500 -> "2.5" */
function secs(ms: number) {
  return String(Math.round(ms / 100) / 10);
}

/** For labels: "Instant", "0.3 s", "1 s", "2.5 s". */
export function seconds(ms: number) {
  return ms <= 0 ? "Instant" : `${secs(ms)} s`;
}

/** For tight spots: "0s", "0.3s", "1s". */
export function shortSeconds(ms: number) {
  return `${secs(Math.max(0, ms))}s`;
}

/** One tick of a fade: gain moves toward target; a whole fade takes `ms` (0 = at once). */
export function fadeStep(gain: number, target: number, dtMs: number, outMs: number, inMs: number) {
  if (gain === target) return gain;
  const ms = gain > target ? outMs : inMs;
  if (ms <= 0) return target;
  const delta = dtMs / ms;
  if (Math.abs(target - gain) <= delta + 1e-9) return target;
  return gain > target ? gain - delta : gain + delta;
}
