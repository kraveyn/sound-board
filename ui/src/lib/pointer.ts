import { bridge, isHost } from "./bridge";

let stopLast: (() => void) | null = null;

/**
 * Keeps the pointer on something while it slides to a new place (the scroll wheel moved it): each frame the pointer
 * moves as far as it did on screen, so the two move as one. fromTop is where it was on screen before it moved. The
 * app moves the real pointer; the preview can't, and only adds up how far it would have gone. Starting another stops
 * the one before. onMove hears how far the pointer really went (never, in the preview). It watches for at least
 * watchMs, then stops once the thing has been still for a few frames.
 */
export function carryPointer(find: () => HTMLElement | null, fromTop: number, onMove?: (cssDy: number) => void, watchMs = 150) {
  stopLast?.();
  let last = fromTop;
  let carry = 0; // what is left under a whole screen pixel, for the next frame
  let still = 0;
  let raf = 0;
  const t0 = performance.now();
  const frame = () => {
    const el = find();
    if (!el) {
      stopLast = null;
      return;
    }
    const top = el.getBoundingClientRect().top;
    const d = top - last;
    last = top;
    const dev = d * window.devicePixelRatio + carry;
    const whole = Math.round(dev);
    carry = dev - whole;
    if (whole !== 0) {
      bridge.send({ type: "nudgePointer", dy: whole });
      if (isHost) onMove?.(whole / window.devicePixelRatio);
    }
    still = Math.abs(d) < 0.01 ? still + 1 : 0;
    const age = performance.now() - t0;
    if (age < Math.max(1200, watchMs + 200) && !(still >= 4 && age > watchMs)) raf = requestAnimationFrame(frame);
    else stopLast = null;
  };
  raf = requestAnimationFrame(frame);
  stopLast = () => {
    cancelAnimationFrame(raf);
    stopLast = null;
  };
}
