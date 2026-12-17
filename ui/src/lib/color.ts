// The spotlight's colour: a deck takes the hue of its own logo (YouTube's red, Spotify's green), toned for the dark
// glass so every brand sits at about the same brightness, and two decks in the spotlight share one colour mixed from
// both, the way two lights mix. Everything is worked out in OKLCH, so a hue keeps its look at any brightness.
import { useEffect, useState } from "react";

export interface Oklch {
  l: number; // 0..1
  c: number; // chroma, 0..~0.37
  h: number; // degrees
}

const toLinear = (v: number) => (v <= 0.04045 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4);

/** sRGB 0..255 to OKLCH (Björn Ottosson's OKLab). */
export function rgbToOklch(r: number, g: number, b: number): Oklch {
  const R = toLinear(r / 255);
  const G = toLinear(g / 255);
  const B = toLinear(b / 255);
  const l = Math.cbrt(0.4122214708 * R + 0.5363325363 * G + 0.0514459929 * B);
  const m = Math.cbrt(0.2119034982 * R + 0.6806995451 * G + 0.1073969566 * B);
  const s = Math.cbrt(0.0883024619 * R + 0.2817188376 * G + 0.6299787005 * B);
  const L = 0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s;
  const a = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s;
  const bb = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
  const h = (Math.atan2(bb, a) * 180) / Math.PI;
  return { l: L, c: Math.hypot(a, bb), h: h < 0 ? h + 360 : h };
}

export function hexToOklch(hex: string): Oklch | null {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex.trim());
  if (!m) return null;
  const n = parseInt(m[1], 16);
  return rgbToOklch((n >> 16) & 255, (n >> 8) & 255, n & 255);
}

/** A brand colour toned for the glass: as bright as the others, never washed out, never neon. Null: no hue to speak
 *  of (a black or white logo). */
export function tone(c: Oklch | null): Oklch | null {
  if (!c || c.c < 0.045) return null;
  return { l: Math.min(0.8, Math.max(0.62, c.l)), c: Math.min(0.19, Math.max(0.1, c.c)), h: c.h };
}

/** The colour two or more lights make together: the mean of their hues, weighted by how colourful each is. Lights of
 *  opposite hues make a soft white. */
export function blend(list: Oklch[]): Oklch | null {
  if (list.length === 0) return null;
  if (list.length === 1) return list[0];
  let a = 0;
  let b = 0;
  let l = 0;
  let c = 0;
  for (const x of list) {
    const r = (x.h * Math.PI) / 180;
    a += x.c * Math.cos(r);
    b += x.c * Math.sin(r);
    l += x.l;
    c += x.c;
  }
  a /= list.length;
  b /= list.length;
  l /= list.length;
  c /= list.length;
  const h = (Math.atan2(b, a) * 180) / Math.PI;
  const kept = Math.hypot(a, b) / c; // 1: same hue; 0: opposite hues cancel out
  return { l: Math.max(l, 0.68 + 0.14 * (1 - kept)), c: kept < 0.3 ? 0.03 : c, h: h < 0 ? h + 360 : h };
}

export function css(c: Oklch) {
  return `oklch(${c.l.toFixed(3)} ${c.c.toFixed(3)} ${c.h.toFixed(1)})`;
}

// ---- the colour of a logo we have no brand colour for -------------------------------------------------------------
// App icons and tab icons come from the host as data: addresses, so their pixels can be read. The page's security
// policy lets images load only from data: and the app's icon folder, so nothing is ever fetched from a site.

const read = new Map<string, Oklch | null | "pending">();
const waiting = new Set<() => void>();

function dominant(img: HTMLImageElement): Oklch | null {
  const size = 24;
  const canvas = document.createElement("canvas");
  canvas.width = size;
  canvas.height = size;
  const ctx = canvas.getContext("2d", { willReadFrequently: true });
  if (!ctx) return null;
  ctx.drawImage(img, 0, 0, size, size);
  const px = ctx.getImageData(0, 0, size, size).data; // throws on an image from a server that doesn't allow it
  // hue buckets of 20 degrees, each weighted by how colourful its pixels are; the strongest bucket wins
  const bins = Array.from({ length: 18 }, () => ({ w: 0, a: 0, b: 0, l: 0, c: 0 }));
  for (let i = 0; i < px.length; i += 4) {
    if (px[i + 3] < 160) continue;
    const k = rgbToOklch(px[i], px[i + 1], px[i + 2]);
    if (k.c < 0.06 || k.l < 0.25) continue;
    const bin = bins[Math.floor(k.h / 20) % 18];
    const w = k.c * (px[i + 3] / 255);
    bin.w += w;
    bin.l += k.l * w;
    bin.c += k.c * w;
    const r = (k.h * Math.PI) / 180;
    bin.a += Math.cos(r) * w;
    bin.b += Math.sin(r) * w;
  }
  const best = bins.reduce((x, y) => (y.w > x.w ? y : x));
  if (best.w < 1.2) return null; // hardly any colour in it
  const h = (Math.atan2(best.b, best.a) * 180) / Math.PI;
  return { l: best.l / best.w, c: best.c / best.w, h: h < 0 ? h + 360 : h };
}

function startReading(src: string) {
  read.set(src, "pending");
  const img = new Image();
  if (!src.startsWith("data:")) img.crossOrigin = "anonymous";
  img.referrerPolicy = "no-referrer";
  const finish = (v: Oklch | null) => {
    read.set(src, v);
    for (const fn of [...waiting]) fn();
  };
  img.onload = () => {
    try {
      finish(dominant(img));
    } catch {
      finish(null);
    }
  };
  img.onerror = () => finish(null);
  img.src = src;
}

/** The colour of each of these logos, read once each; the component draws again as each one is read. */
export function useLogoColours(srcs: (string | undefined)[]): Map<string, Oklch | null> {
  const [, redraw] = useState(0);
  const key = srcs.filter(Boolean).join("\n");
  useEffect(() => {
    let live = true;
    const fn = () => live && redraw((n) => n + 1);
    waiting.add(fn);
    for (const s of srcs) if (s && !read.has(s)) startReading(s);
    return () => {
      live = false;
      waiting.delete(fn);
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key]);
  const out = new Map<string, Oklch | null>();
  for (const s of srcs) {
    if (!s) continue;
    const v = read.get(s);
    if (v && v !== "pending") out.set(s, v);
  }
  return out;
}
