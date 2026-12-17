import { useEffect, type RefObject } from "react";
import { bridge } from "./bridge";

/** The bar is the widget's own title: its mark and name, this much room before them, as tall as the title bar; and
 * this much after them, where its ⊗ (hide to the tray) sits in the top-right corner (see .bar-close). */
export const BAR_PAD = 16;
export const BAR_END = 28;
export const BAR_HEIGHT = 40;

let sent = "";

/**
 * Measures the title (the mark and the name, as the page draws them) and tells the window how big its bar is, in
 * the screen's own pixels, so the window folds up exactly around the title and the title never moves. Measured
 * again when the font arrives or the screen's scale changes (another screen, or Windows' text size).
 */
export function useBarSize(title: RefObject<HTMLElement>) {
  useEffect(() => {
    const el = title.current;
    if (!el) return;
    let scale: MediaQueryList | null = null;
    const measure = () => {
      const dpr = window.devicePixelRatio || 1;
      const width = Math.ceil((el.getBoundingClientRect().width + BAR_PAD + BAR_END) * dpr);
      const height = Math.round(BAR_HEIGHT * dpr);
      const key = `${width}x${height}`;
      if (key !== sent && width > 0) {
        sent = key;
        bridge.send({ type: "chipSize", width, height });
      }
      scale?.removeEventListener("change", measure);
      scale = window.matchMedia(`(resolution: ${dpr}dppx)`);
      scale.addEventListener("change", measure);
    };
    const ro = new ResizeObserver(measure);
    ro.observe(el);
    void document.fonts?.ready.then(measure);
    return () => {
      ro.disconnect();
      scale?.removeEventListener("change", measure);
    };
  }, [title]);
}
