import { useEffect, useRef, useState } from "react";
import { bridge } from "./bridge";
import type { EngineState, HostEnv } from "./types";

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
      }
    });
    bridge.send({ type: "ready" });
    return off;
  }, []);

  return { state, env, history: history.current };
}
