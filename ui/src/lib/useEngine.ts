import { useEffect, useRef, useState } from "react";
import { bridge } from "./bridge";
import type { EngineState, HostEnv, ViewChange } from "./types";

/** full: the widget. leaving: fading out before the window shrinks. chip: the small chip. entering: the window is growing back. */
export type View = "full" | "leaving" | "chip" | "entering";

function viewOf(v: Pick<ViewChange, "collapsed" | "settled">): View {
  if (v.collapsed) return v.settled ? "chip" : "leaving";
  return v.settled ? "full" : "entering";
}

const HISTORY = 5;

/** Linear peak (0..1) to a 0..1 meter height on a decibel scale (-42 dB .. -2 dB). */
export function meterLevel(peak: number) {
  if (peak <= 0) return 0;
  const db = 20 * Math.log10(peak);
  const n = (db + 42) / 40;
  return n < 0 ? 0 : n > 1 ? 1 : n;
}

export function useEngine() {
  const [state, setState] = useState<EngineState | null>(null);
  const [env, setEnv] = useState<HostEnv | null>(null);
  const [view, setView] = useState<View>("full");
  // the last few meter readings for each source, oldest first
  const history = useRef(new Map<string, number[]>());

  useEffect(() => {
    const off = bridge.subscribe((msg) => {
      if (msg.type === "state") {
        const h = history.current;
        const seen = new Set<string>();
        for (const s of msg.sources) {
          seen.add(s.key);
          let arr = h.get(s.key);
          if (!arr) {
            arr = new Array<number>(HISTORY).fill(0);
            h.set(s.key, arr);
          }
          arr.push(meterLevel(s.level));
          arr.shift();
        }
        for (const k of Array.from(h.keys())) if (!seen.has(k)) h.delete(k);
        setState(msg);
      } else if (msg.type === "env") {
        setEnv(msg);
        if (msg.collapsed !== undefined) setView(viewOf({ collapsed: msg.collapsed, settled: true }));
      } else if (msg.type === "view") {
        setView(viewOf(msg));
      }
    });
    bridge.send({ type: "ready" });
    return off;
  }, []);

  return { state, env, view, history: history.current };
}
