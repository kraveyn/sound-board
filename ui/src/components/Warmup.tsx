import { useEffect, useMemo, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { FADE_DEFAULTS } from "@/lib/fades";
import { describe, type Display } from "@/lib/naming";
import type { BrowserLink, EngineState, HostEnv, PairedBrowser, PairingState, Source, UpdateState } from "@/lib/types";
import { ConnectSheet } from "./ConnectSheet";
import { DeckMenuPanel } from "./DeckMenu";
import { FadeSheet } from "./FadeSheet";
import { BrowsersSheet } from "./PairSheet";
import { RackSheet, TemplateButton } from "./RackSheet";
import { UpdateSheet } from "./UpdateSheet";
import { Footer } from "./Footer";
import { Guide, NewNote } from "./Guide";
import { MasterBar } from "./MasterBar";
import { SpotLogos } from "./SpotLogos";
import { useSpotlight } from "@/lib/spotlight";
import { Rack } from "./Rack";
import { StatusStrip } from "./StatusStrip";
import { MenuPanel, type MenuItem } from "./TitleBar";

/*
 * The first time a sheet or the menu opens, the graphics card has to prepare the effects it uses: the blur over
 * the rack, the frosted glass, the shadows. On this laptop that took up to 180 ms, so the first opening stuttered
 * at well under 24 frames a second. Here, as the widget starts, all of it is drawn once at 1% opacity, over a
 * stand-in rack that plays like the real one, while the widget itself is still nearly invisible. Then the widget
 * fades in, and every first opening is smooth. (Not 0%: what isn't drawn isn't prepared.) Each piece is faint on
 * its own rather than inside one faint group: a group is drawn as a separate picture first, and the card prepares
 * different programs for that than for drawing straight onto the widget, clipped by its corners, as the real ones are.
 */

type Phase = "open" | "ramp" | "unspot" | "spot" | "settle";

const noop = () => {};
const BROWSERS: BrowserLink[] = [{ id: 0, name: "Browser", tabs: 1, status: "access" }];

// a stand-in rack: one playing in the spotlight, one paused under it, one bypassed and held too; their meters move like
// real ones, and the player buttons show, as they do on a hovered deck
const base = { level: 0.5, duckedBy: null, gain: 1, exempt: false, isNew: false, music: false, volume: 0.8 } as const;
const CONTROLS = { play: true, next: true, prev: false };
const SOURCES: Source[] = [
  { ...base, key: "warm:a", type: "app", name: "Player", exe: "player.exe", playing: true, ducked: false, isNew: true, controls: CONTROLS },
  { ...base, key: "warm:b", type: "app", name: "Music", exe: "music.exe", playing: false, ducked: true, duckedBy: "warm:a", gain: 0.3, hold: "paused", music: true, controls: CONTROLS },
  { ...base, key: "warm:c", type: "app", name: "Chat", exe: "chat.exe", playing: true, ducked: false, exempt: true },
];
// the paired browsers and a code showing, for the Pair browser sheet
const PAIRED: PairedBrowser[] = [
  { id: "0".repeat(32), name: "Browser", connected: true, pairedAt: 0, lastSeen: 0 },
  { id: "1".repeat(32), name: "Another", connected: false, pairedAt: 0, lastSeen: 0 },
];
// a download under way, for the Updates sheet: its bar is the one piece that moves
const UPDATE: UpdateState = { status: "downloading", current: "0.0.0", latest: "0.0.1", progress: 0.4, error: null, installed: true, fromDownload: false };
const SPOTLIGHT = new Set(["warm:a"]);
const NO_SPOTLIGHT = new Set<string>();
const ACCENT = "oklch(0.64 0.19 25)";
const STATE: EngineState = {
  type: "state",
  enabled: true,
  onboarded: true,
  leader: "warm:a",
  spotlight: ["warm:a"],
  sources: SOURCES,
  browsers: BROWSERS,
  port: 0,
  fadeOutMs: FADE_DEFAULTS.fadeOutMs,
  fadeInMs: FADE_DEFAULTS.fadeInMs,
  master: { volume: 0.7, muted: false },
};

// A frame that comes within this counts as keeping up: one refresh of the screen and a half (10 ms at 144 Hz). Until the
// screen's own rate is known, 60 Hz is assumed. Every animation must run at the screen's rate. Two frames can come
// almost together (the first ones, or one that was late): no screen refreshes faster than every 2.5 ms (400 Hz), so
// a gap under that says nothing about the screen. Taken as the refresh, one such gap made every frame look late, and
// the warm-up ran out its time and stopped half done.
let KEEPING_UP = 25;
const frames: number[] = [];
function learnRefresh(dt: number) {
  if (dt < 2.5 || dt > 50 || frames.length >= 24) return;
  frames.push(dt);
  if (frames.length >= 6) KEEPING_UP = Math.min(25, 1.5 * Math.min(...frames));
}
// for the tests: each phase and when it began, and the threshold
const trace: { phases: [string, number][]; keepingUp: () => number } = { phases: [], keepingUp: () => KEEPING_UP };
(window as unknown as { __warmup: typeof trace }).__warmup = trace;

/** Calls `then` once at least `minMs` have passed and the last three frames each kept up. */
function whenQuiet(minMs: number, then: () => void): () => void {
  let raf = 0;
  const start = performance.now();
  let last = start;
  let quick = 0;
  const tick = (t: number) => {
    learnRefresh(t - last);
    quick = t - last < KEEPING_UP ? quick + 1 : 0;
    last = t;
    if (t - start >= minMs && quick >= 3) {
      then();
      return;
    }
    raf = requestAnimationFrame(tick);
  };
  raf = requestAnimationFrame(tick);
  return () => cancelAnimationFrame(raf);
}

// An open sheet blurs the rack behind it by 6px, growing to that over a fifth of a second, and the graphics card
// prepares a separate program for each band of blur sizes on the way, the smallest included. An animation would
// skip bands while the first frames are slow, so the warm-up steps through the sizes itself, and holds each one
// until two frames in a row have kept up: by then it was drawn. (All sizes at once, on layers of their own, left
// the first opening slower than before: one layer at a time, as the real rack does it.) Then the rack greys out
// once, as it does when Sound Board is turned off. The stand-in stays at 1% throughout (see .warmup). The real
// rack is drawn faint at times and whole at others (as a sheet opens, it starts whole), and each is its own
// program; so the last steps draw the stand-in whole, with only what's inside it faint.
type Step = { filter: string; whole?: boolean };
const STEPS: Step[] = [
  ...[0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.8, 1, 1.25, 1.5, 1.75, 2, 2.25, 2.5, 2.75, 3, 3.25, 3.5, 3.75, 4, 4.25, 4.5, 4.75, 5, 5.25, 5.5, 5.75, 6].map(
    (px) => ({ filter: `blur(${px}px) saturate(${1 - (0.15 * px) / 6})` }),
  ),
  { filter: "saturate(0.2)" },
  { filter: "blur(0.1px) saturate(0.998)", whole: true },
  { filter: "blur(6px) saturate(0.85)", whole: true },
  { filter: "saturate(0.2)", whole: true },
];

function ramp(then: () => void): () => void {
  const stages = [...document.querySelectorAll<HTMLElement>(".warmup .stage")];
  const set = ({ filter = "", whole = false }: Partial<Step> = {}) => {
    for (const el of stages) {
      el.style.transition = filter ? "none" : "";
      el.style.filter = filter;
      el.toggleAttribute("data-whole", whole);
    }
  };
  let raf = 0;
  let step = -1;
  let last = 0;
  let quick = 2;
  const tick = (t: number) => {
    quick = last && t - last >= KEEPING_UP ? 0 : quick + 1;
    last = t;
    if (quick >= 2) {
      quick = 0;
      step++;
      const s = STEPS[step];
      if (!s) {
        set();
        then();
        return;
      }
      set(s);
    }
    raf = requestAnimationFrame(tick);
  };
  raf = requestAnimationFrame(tick);
  return () => {
    cancelAnimationFrame(raf);
    set();
  };
}

interface Props {
  env: HostEnv | null;
  menu: MenuItem[];
  onDone: () => void;
}

export function Warmup({ env, menu, onDone }: Props) {
  const [phase, setPhase] = useState<Phase>("open");
  const [tick, setTick] = useState(0);
  const done = useRef(onDone);
  done.current = onDone;

  // draw the sheets and the menus; then blur what's behind them the way an open sheet does, size by size, and back;
  // then end the spotlight and start it again. A deck that steps back or into the light is drawn on a layer of its own
  // while it moves, which the card prepares separately: without this, the first spotlight dropped two frames.
  const [spot, setSpot] = useState(SPOTLIGHT);
  useEffect(() => {
    trace.phases.push([phase, Math.round(performance.now())]);
    if (phase === "open") return whenQuiet(60, () => setPhase("ramp"));
    if (phase === "ramp") return ramp(() => setPhase("unspot"));
    if (phase === "unspot") {
      setSpot(NO_SPOTLIGHT);
      return whenQuiet(380, () => setPhase("spot"));
    }
    if (phase === "spot") {
      setSpot(SPOTLIGHT);
      return whenQuiet(380, () => setPhase("settle"));
    }
    return whenQuiet(120, () => {
      trace.phases.push(["done", Math.round(performance.now())]);
      done.current();
    });
  }, [phase]);

  // Each step waits until the frames come quickly again, so nothing is cut short; the very first start on a PC can
  // take a couple of seconds. Never hold the widget back for longer than this, even where no frames come at all
  // (a window that isn't on screen).
  useEffect(() => {
    const t = window.setTimeout(() => {
      trace.phases.push(["timed out", Math.round(performance.now())]);
      done.current();
    }, 6000);
    return () => window.clearTimeout(t);
  }, []);

  // the stand-in meters move, as real ones do
  useEffect(() => {
    const t = window.setInterval(() => setTick((n) => n + 1), 90);
    return () => window.clearInterval(t);
  }, []);

  const displays = useMemo(() => new Map<string, Display>(SOURCES.map((s) => [s.key, describe(s)] as const)), []);
  const state = useMemo(() => ({ ...STATE, spotlight: [...spot] }), [spot]);
  const lit = useSpotlight(state.spotlight, displays);
  const pairing = useMemo<PairingState>(
    () => ({ status: "waiting", code: "A1B2C-D3E4F-G5H6J-K7M8N-P9Q0RS", expiresAt: Date.now() + 60000, triesLeft: 2, browser: null, lifetimeMs: 60000 }),
    [],
  );
  const history = new Map(SOURCES.map((s, i) => [s.key, [0, 1, 2, 3, 4].map((k) => 0.2 + 0.7 * Math.abs(Math.sin((tick + k) * 0.9 + i)))] as const));

  return (
    <div className="warmup" aria-hidden="true" ref={(el) => el?.setAttribute("inert", "")}>
      <div className="shell">
        {/* laid out as the app lays out the real one: the title bar's height, with the spotlight's logos after the
            title as they come in, then the stage */}
        <div className="flex h-10 flex-none items-center pl-[104px]">
          <SpotLogos spot={lit} displays={displays} />
        </div>
        <div className="stage">
          <StatusStrip state={state} displays={displays} accent={spot.size ? ACCENT : undefined} onPower={noop} />
          <div className="dim-off flex min-h-0 flex-1 flex-col">
            <Guide step="listen" count={1} connected={false} onNext={noop} onBack={noop} onConnect={noop} onDone={noop} />
            <NewNote sources={SOURCES} displays={displays} onAck={noop} />
            <Rack
              sources={SOURCES}
              displays={displays}
              history={history}
              empty={null}
              top={
                <>
                  <MasterBar master={STATE.master} onVolume={noop} onMute={noop} />
                  <TemplateButton rack="reels" onOpen={noop} />
                </>
              }
              spotlight={spot}
              accent={ACCENT}
              onReorder={noop}
              onSpotlight={noop}
              onBypass={noop}
              onShortSounds={noop}
              onTransport={noop}
              onFocus={noop}
              onVolume={noop}
            />
            <Footer browsers={BROWSERS} fadeOutMs={STATE.fadeOutMs} fadeInMs={STATE.fadeInMs} paired={2} knocking onConnect={noop} onFades={noop} onPaired={noop} />
          </div>
        </div>
        <ConnectSheet open env={env} browsers={BROWSERS} paired={2} onPair={noop} onPaired={noop} onClose={noop} />
        <FadeSheet
          open
          fadeOutMs={FADE_DEFAULTS.fadeOutMs}
          fadeInMs={FADE_DEFAULTS.fadeInMs}
          browsers={[]}
          onChange={noop}
          onClose={noop}
        />
        <RackSheet open rack="reels" order={[]} onChange={noop} onClose={noop} />
        <BrowsersSheet open paired={PAIRED} pairing={pairing} browsers={BROWSERS} onClose={noop} />
        <UpdateSheet open update={UPDATE} onClose={noop} />
        <div className="absolute right-2.5 top-1.5">
          <MenuPanel menu={menu} onPick={noop} note="Sound Board" />
        </div>
      </div>
      {/* the deck's menu opens over the whole page, not inside the widget's corners: drawn and opened the same way */}
      {createPortal(
        <div className="warmup" aria-hidden="true" ref={(el) => el?.setAttribute("inert", "")}>
          <div className="fixed left-12 top-40">
            <DeckMenuPanel
              name="Player"
              spotlit
              others={0}
              bypass
              shortSounds
              onSpotlight={noop}
              onBypass={noop}
              onShortSounds={noop}
              onJump={noop}
              className="animate-in fade-in zoom-in-95 duration-150"
              style={{ transformOrigin: "left top" }}
            />
          </div>
        </div>,
        document.body,
      )}
    </div>
  );
}
