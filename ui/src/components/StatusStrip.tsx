import { Switch } from "@/components/ui/switch";
import { shortLabel, type Display } from "@/lib/naming";
import type { EngineState } from "@/lib/types";
import { listNames } from "@/lib/utils";

type Tone = "lead" | "live" | "idle" | "off" | "listen";

interface Status {
  tone: Tone;
  title: string;
  detail: string;
}

export function statusOf(state: EngineState, displays: Map<string, Display>): Status {
  const name = (key: string) => displays.get(key)?.name ?? key;
  const label = (key: string) => {
    const d = displays.get(key);
    return d ? shortLabel(d) : key;
  };
  const { sources } = state;

  if (!state.enabled) return { tone: "off", title: "Auto-fade is off", detail: "Everything plays at its own volume." };
  if (sources.length === 0) return { tone: "listen", title: "Listening for sound", detail: "Anything that plays shows up below." };

  if (state.leader) {
    // only the ones that were actually making sound; quiet ones below are simply held down
    const faded = sources.filter((s) => s.ducked && (s.active ?? true)).map((s) => name(s.key));
    if (faded.length === 0) {
      return { tone: "lead", title: `${label(state.leader)} playing`, detail: "Everything below it stays quiet for now." };
    }
    return {
      tone: "lead",
      title: `${label(state.leader)} took over`,
      detail: `${listNames(faded)} faded out, back when it stops`,
    };
  }

  const returning = sources.filter((s) => s.type === "app" && !s.ducked && s.gain < 0.98);
  if (returning.length > 0) {
    return { tone: "live", title: `${listNames(returning.map((s) => name(s.key)))} coming back`, detail: "Fading back to where it was." };
  }

  const playing = sources.filter((s) => s.playing && !s.ducked);
  if (playing.length === 1) return { tone: "live", title: `${label(playing[0].key)} playing`, detail: "Nothing below it to fade." };
  if (playing.length > 1) {
    return { tone: "live", title: `${listNames(playing.map((s) => name(s.key)))} playing`, detail: "Bypassed sources play alongside." };
  }

  const n = sources.length;
  return { tone: "idle", title: "All quiet", detail: `${n} ${n === 1 ? "source" : "sources"} in the rack, waiting.` };
}

interface Props {
  state: EngineState;
  displays: Map<string, Display>;
  onToggle: (value: boolean) => void;
}

export function StatusStrip({ state, displays, onToggle }: Props) {
  const st = statusOf(state, displays);
  return (
    <section className="flex flex-none items-center gap-3 px-4 pb-3 pt-0.5" aria-live="polite">
      <span className="beacon" data-tone={st.tone} />
      <div className="min-w-0 flex-1">
        <div key={st.title} className="truncate font-display text-[13.5px] font-semibold tracking-[-0.01em] text-ink/95 animate-in fade-in slide-in-from-bottom-0.5 duration-300">
          {st.title}
        </div>
        <div className="truncate text-[11.5px] text-ink/50">{st.detail}</div>
      </div>
      <label className="flex flex-none items-center gap-2" title={state.enabled ? "Auto-fade is on" : "Auto-fade is off"}>
        <span className="eyebrow">Auto</span>
        <Switch checked={state.enabled} onCheckedChange={onToggle} aria-label="Auto-fade" />
      </label>
    </section>
  );
}
