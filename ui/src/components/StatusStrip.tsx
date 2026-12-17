import { Power } from "lucide-react";
import { shortLabel, type Display } from "@/lib/naming";
import { pausable } from "@/lib/output";
import type { EngineState, Source } from "@/lib/types";
import { cn, listNames } from "@/lib/utils";
import { Fit } from "./Fit";
import { Hang, opensWithQuote } from "./Hang";

type Tone = "live" | "hold" | "idle" | "off" | "listen" | "spot";

interface Status {
  tone: Tone;
  title: string;
  /** shorter titles, for when it doesn't fit */
  shorterTitle?: string[];
  /** the line under the title, then shorter ways to say it for when it doesn't fit */
  detail: string;
  shorter?: string[];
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

  if (!state.enabled) {
    return { tone: "off", title: "Sound Board is off", detail: "Nothing gets paused. Everything plays as it likes.", shorter: ["Nothing gets paused."] };
  }
  if (sources.length === 0) {
    return { tone: "listen", title: "Listening for sound", detail: "Anything that plays gets a deck below.", shorter: ["Sounds get a deck below."] };
  }

  // the decks tapped into the spotlight: only they are heard
  const lit = (state.spotlight ?? []).filter((k) => sources.some((s) => s.key === k));
  if (lit.length > 0) {
    // two tabs of one site are "2 YouTube tabs", not "YouTube and YouTube"
    const counts = new Map<string, number>();
    for (const k of lit) counts.set(name(k), (counts.get(name(k)) ?? 0) + 1);
    const names = [...counts].map(([n, k]) => (k > 1 ? `${k} ${n} tabs` : n));
    const one = lit.length === 1;
    return {
      tone: "spot",
      title: `Spotlight on ${listNames(names)}`,
      shorterTitle: names.length > 1 ? [`On ${listNames(names)}`, `Spotlight on ${lit.length} decks`] : undefined,
      detail: `Everything else waits. Tap ${one ? "it" : "them"} again to end.`,
      shorter: ["Everything else waits.", "The rest waits."],
    };
  }

  if (state.leader) {
    // other tabs of the site that plays are "the other YouTube tab", not "YouTube" again
    const leader = sources.find((s) => s.key === state.leader);
    const site = leader?.type === "site" ? name(leader.key) : null;
    const names = (list: Source[]) => {
      const same = list.filter((s) => s.type === "site" && name(s.key) === site).length;
      const out = same ? [same === 1 ? `the other ${site} tab` : `${same} other ${site} tabs`] : [];
      for (const s of list) if (!(s.type === "site" && name(s.key) === site)) out.push(name(s.key));
      return out;
    };
    const pausedSources = sources.filter((s) => s.ducked && holdOf(s) !== "muted" && holdOf(s) !== null);
    const mutedSources = sources.filter((s) => s.ducked && holdOf(s) === "muted");
    const paused = names(pausedSources);
    const muted = names(mutedSources);
    // a music app that has the speakers to itself (FL Studio on ASIO4ALL) is in use rather than playing, and it ends when you leave its window
    const holder = !!leader?.output?.holding;
    const verb = holder ? "has the speakers" : "playing";
    const until = holder ? "until you leave it" : "until it stops";
    if (paused.length === 0 && muted.length === 0) {
      return holder
        ? { tone: "live", title: `${label(state.leader)} ${verb}`, detail: "Everything else waits its turn.", shorter: ["Everything else waits."] }
        : { tone: "live", title: `${label(state.leader)} playing`, detail: "Anything below it waits its turn.", shorter: ["Below it waits its turn."] };
    }
    const parts: string[] = [];
    const counts: string[] = [];
    if (paused.length) { parts.push(`${listNames(paused)} paused`); counts.push(`${pausedSources.length} paused`); }
    if (muted.length) { parts.push(`${listNames(muted)} muted`); counts.push(`${mutedSources.length} muted`); }
    const joined = parts.join(", ");
    const named = joined.charAt(0).toUpperCase() + joined.slice(1);
    return {
      tone: "hold",
      title: `${label(state.leader)} ${verb}`,
      detail: `${named} ${until}`,
      shorter: pausedSources.length + mutedSources.length > 1 ? [named, `${counts.join(", ")} ${until}`, counts.join(", ")] : [named],
    };
  }

  // a music app keeps the speakers while you use other windows: nothing else is heard unless Sound Board can pause it
  const behind = sources.find((s) => s.output?.holding && !s.output.front && !s.hold);
  if (behind?.output) {
    const lets = pausable(behind.output);
    return {
      tone: "hold",
      title: `${label(behind.key)} has the speakers`,
      shorterTitle: [`${label(behind.key)} holds them`],
      detail: lets ? "In the background. A sound on screen pauses it." : "In the background, so nothing else can play.",
      shorter: lets ? ["A sound on screen pauses it.", "Pauses for what's on screen."] : ["Nothing else can play."],
    };
  }

  const returning = sources.filter((s) => !s.ducked && s.gain < 0.98);
  if (returning.length > 0) {
    return { tone: "live", title: `${listNames(returning.map((s) => name(s.key)))} back on`, detail: "Fading back in where it left off.", shorter: ["Fading back in."] };
  }

  const playing = sources.filter((s) => s.playing && !s.ducked);
  if (playing.length === 1) {
    return { tone: "live", title: `${label(playing[0].key)} playing`, detail: "Nothing below it to pause.", shorter: ["Nothing below it."] };
  }
  if (playing.length > 1) {
    return { tone: "live", title: `${listNames(playing.map((s) => name(s.key)))} playing`, detail: "Bypassed decks play alongside.", shorter: ["Bypassed, so they play along."] };
  }

  const n = sources.length;
  return { tone: "idle", title: "All quiet", detail: `${n} ${n === 1 ? "deck" : "decks"} in the rack, waiting.`, shorter: [`${n} in the rack, waiting.`] };
}

interface Props {
  state: EngineState;
  displays: Map<string, Display>;
  /** the spotlight's colour, while one is on */
  accent?: string;
  onPower: (on: boolean) => void;
}

export function StatusStrip({ state, displays, accent, onPower }: Props) {
  const st = statusOf(state, displays);
  const on = state.enabled;
  return (
    <section className="flex flex-none items-center gap-3 px-4 pb-3 pt-0.5">
      <div className="dim-off flex min-w-0 flex-1 items-center gap-3" aria-live="polite">
        <span className="beacon" data-tone={st.tone} style={st.tone === "spot" && accent ? ({ "--accent": accent } as React.CSSProperties) : undefined} />
        <div className="min-w-0 flex-1">
          <div
            key={st.title}
            className={cn(
              "truncate font-display text-lg font-semibold tracking-[-0.01em] text-ink/95 animate-in fade-in slide-in-from-bottom-0.5 duration-300",
              opensWithQuote(st.title) && "has-hang",
            )}
          >
            {st.shorterTitle ? <Fit options={[st.title, ...st.shorterTitle]} /> : <Hang text={st.title} />}
          </div>
          <Fit className="text-sm text-ink/55" options={[st.detail, ...(st.shorter ?? [])]} />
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
