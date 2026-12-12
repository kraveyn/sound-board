import { Power } from "lucide-react";
import { shortLabel, type Display } from "@/lib/naming";
import type { EngineState, Source } from "@/lib/types";
import { listNames } from "@/lib/utils";

type Tone = "live" | "hold" | "idle" | "off" | "listen";

interface Status {
  tone: Tone;
  title: string;
  detail: string;
}

/** What Sound Board is doing to a source right now, as far as the rack is concerned. */
export function holdOf(s: Source): "paused" | "muted" | "fading" | null {
  if (s.hold) return s.hold;
  // asked to stop, and not there yet
  if (s.ducked && (s.active ?? true)) return "fading";
  return null;
}

export function statusOf(state: EngineState, displays: Map<string, Display>): Status {
  const name = (key: string) => displays.get(key)?.name ?? key;
  const label = (key: string) => {
    const d = displays.get(key);
    return d ? shortLabel(d) : key;
  };
  const { sources } = state;

  if (!state.enabled) return { tone: "off", title: "Sound Board is off", detail: "Nothing gets paused. Everything plays as it likes." };
  if (sources.length === 0) return { tone: "listen", title: "Listening for sound", detail: "Anything that plays shows up below." };

  if (state.leader) {
    const paused = sources.filter((s) => s.ducked && holdOf(s) !== "muted" && holdOf(s) !== null).map((s) => name(s.key));
    const muted = sources.filter((s) => s.ducked && holdOf(s) === "muted").map((s) => name(s.key));
    if (paused.length === 0 && muted.length === 0) {
      return { tone: "live", title: `${label(state.leader)} playing`, detail: "Anything below it waits its turn." };
    }
    const parts: string[] = [];
    if (paused.length) parts.push(`${listNames(paused)} paused`);
    if (muted.length) parts.push(`${listNames(muted)} muted`);
    return { tone: "hold", title: `${label(state.leader)} playing`, detail: `${parts.join(", ")} until it stops` };
  }

  const returning = sources.filter((s) => !s.ducked && s.gain < 0.98);
  if (returning.length > 0) {
    return { tone: "live", title: `${listNames(returning.map((s) => name(s.key)))} back on`, detail: "Fading back in where it left off." };
  }

  const playing = sources.filter((s) => s.playing && !s.ducked);
  if (playing.length === 1) return { tone: "live", title: `${label(playing[0].key)} playing`, detail: "Nothing below it to pause." };
  if (playing.length > 1) {
    return { tone: "live", title: `${listNames(playing.map((s) => name(s.key)))} playing`, detail: "Bypassed sources play alongside." };
  }

  const n = sources.length;
  return { tone: "idle", title: "All quiet", detail: `${n} ${n === 1 ? "source" : "sources"} in the rack, waiting.` };
}

interface Props {
  state: EngineState;
  displays: Map<string, Display>;
  onPower: (on: boolean) => void;
}

export function StatusStrip({ state, displays, onPower }: Props) {
  const st = statusOf(state, displays);
  const on = state.enabled;
  return (
    <section className="flex flex-none items-center gap-3 px-4 pb-3 pt-0.5">
      <div className="dim-off flex min-w-0 flex-1 items-center gap-3" aria-live="polite">
        <span className="beacon" data-tone={st.tone} />
        <div className="min-w-0 flex-1">
          <div key={st.title} className="truncate font-display text-[13.5px] font-semibold tracking-[-0.01em] text-ink/95 animate-in fade-in slide-in-from-bottom-0.5 duration-300">
            {st.title}
          </div>
          <div className="truncate text-[11.5px] text-ink/50">{st.detail}</div>
        </div>
      </div>
      <button
        className="power"
        data-on={on}
        role="switch"
        aria-checked={on}
        aria-label="Sound Board power"
        title={on ? "On: pauses what's underneath. Click to turn off." : "Off. Click to turn on."}
        onClick={() => onPower(!on)}
      >
        <Power className="size-[15px]" strokeWidth={2.4} />
      </button>
    </section>
  );
}
