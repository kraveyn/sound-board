// Eased gradients: a fade from one colour to clear follows a smooth S curve instead of a straight line,
// so neither end of it shows a hard edge.

const smooth = (t: number) => t * t * (3 - 2 * t);

/**
 * The colour stops of a fade from `rgb` at `alpha` (at `from`%) to clear (at `to`%), in nine steps.
 * `rgb` is "r g b", so it can go straight into rgb(... / a).
 */
export function fadeStops(rgb: string, alpha: number, to: number, from = 0): string {
  const stops: string[] = [];
  for (let i = 0; i <= 8; i++) {
    const t = i / 8;
    const a = alpha * (1 - smooth(t));
    stops.push(`rgb(${rgb} / ${a.toFixed(4)}) ${(from + (to - from) * t).toFixed(2)}%`);
  }
  return stops.join(", ");
}

/** The colour stops between two opaque colours, eased the same way. Colours are "r g b". */
export function blendStops(a: string, b: string, from = 0, to = 100): string {
  const pa = a.split(" ").map(Number);
  const pb = b.split(" ").map(Number);
  const stops: string[] = [];
  for (let i = 0; i <= 8; i++) {
    const t = i / 8;
    const k = smooth(t);
    const c = pa.map((v, j) => Math.round(v + (pb[j] - v) * k)).join(" ");
    stops.push(`rgb(${c}) ${(from + (to - from) * t).toFixed(2)}%`);
  }
  return stops.join(", ");
}
