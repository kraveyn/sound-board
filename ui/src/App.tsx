import { Power, Puzzle, RotateCcw, SlidersHorizontal } from "lucide-react";
import { useCallback, useEffect, useMemo, useState } from "react";
import { createPortal } from "react-dom";
import { Chip } from "@/components/Chip";
import { ConnectSheet } from "@/components/ConnectSheet";
import { FadeSheet } from "@/components/FadeSheet";
import { Footer } from "@/components/Footer";
import { Guide, NewNote } from "@/components/Guide";
import { MasterBar } from "@/components/MasterBar";
import { Rack } from "@/components/Rack";
import { ResizeEdges } from "@/components/ResizeEdges";
import { SpotLogos } from "@/components/SpotLogos";
import { StatusStrip, statusOf } from "@/components/StatusStrip";
import { TitleBar, type MenuItem } from "@/components/TitleBar";
import { Warmup } from "@/components/Warmup";
import { Welcome } from "@/components/Welcome";
import { bridge, isHost } from "@/lib/bridge";
import { FADE_DEFAULTS } from "@/lib/fades";
import { describe, type Display } from "@/lib/naming";
import { useSpotlight } from "@/lib/spotlight";
import type { Source, TransportAction, UiMessage } from "@/lib/types";
import { useEngine } from "@/lib/useEngine";

const send = (msg: UiMessage) => bridge.send(msg);

function EmptyRack({ guiding }: { guiding: boolean }) {
  return (
    <div className="flex h-full min-h-[150px] flex-col items-start justify-center gap-4 px-2 py-6 animate-in fade-in duration-500">
      <span className="empty-ring" aria-hidden="true" />
      <div>
        <div className="font-display text-lg font-semibold text-ink/85">{guiding ? "Waiting for the first sound" : "Nothing is playing"}</div>
        <p className="mt-1 max-w-[240px] text-sm leading-[1.45] text-ink/55">
          Start a song, a video or a call. It gets a deck here the moment it makes a sound.
        </p>
      </div>
    </div>
  );
}

export default function App() {
  const { state, env, view, full, history } = useEngine();
  const [introDone, setIntroDone] = useState(false);
  const [step, setStep] = useState<"listen" | "arrange">("listen");
  const [sheetOpen, setSheetOpen] = useState(false);
  const [fadesOpen, setFadesOpen] = useState(false);
  const [warming, setWarming] = useState(true); // see Warmup
  const warmed = useCallback(() => {
    setWarming(false);
    send({ type: "warmed" });
  }, []);
  // right after a drag, show the new order until the engine reports it back
  const [local, setLocal] = useState<{ keys: string[]; at: number } | null>(null);

  const sources: Source[] = useMemo(() => {
    if (!state) return [];
    if (!local) return state.sources;
    const byKey = new Map(state.sources.map((s) => [s.key, s] as const));
    if (local.keys.length !== state.sources.length || local.keys.some((k) => !byKey.has(k))) return state.sources;
    return local.keys.map((k) => byKey.get(k) as Source);
  }, [state, local]);

  useEffect(() => {
    if (!local || !state) return;
    const same = state.sources.length === local.keys.length && state.sources.every((s, i) => s.key === local.keys[i]);
    if (same || Date.now() - local.at > 1500) setLocal(null);
  }, [state, local]);

  const displays = useMemo(() => new Map<string, Display>(sources.map((s) => [s.key, describe(s)] as const)), [sources]);
  const spot = useSpotlight(state?.enabled ? state.spotlight : undefined, displays);
  const logos = spot.list.length > 0 ? <SpotLogos spot={spot} displays={displays} /> : undefined;

  const onReorder = useCallback((keys: string[]) => {
    setLocal({ keys, at: Date.now() });
    send({ type: "reorder", keys });
  }, []);
  const onBypass = useCallback((key: string, value: boolean) => send({ type: "setExempt", key, value }), []);
  const onSpotlight = useCallback((key: string, value: boolean) => send({ type: "spotlight", key, value }), []);
  const onTransport = useCallback((key: string, action: TransportAction) => send({ type: "transport", key, action }), []);
  const onFocus = useCallback((key: string, tab?: string) => send({ type: "focus", key, tab }), []);
  const onVolume = useCallback((key: string, value: number) => send({ type: "setVolume", key, value }), []);
  const onMaster = useCallback((value: number) => send({ type: "setMaster", value }), []);
  const onMasterMute = useCallback((muted: boolean) => send({ type: "setMaster", muted }), []);
  const onPower = useCallback((value: boolean) => send({ type: "setEnabled", value }), []);
  const openSheet = useCallback(() => setSheetOpen(true), []);
  const closeSheet = useCallback(() => setSheetOpen(false), []);
  const openFades = useCallback(() => setFadesOpen(true), []);
  const closeFades = useCallback(() => setFadesOpen(false), []);
  const onFades = useCallback((fadeOutMs: number, fadeInMs: number) => send({ type: "setFades", fadeOutMs, fadeInMs }), []);

  const pinned = env?.pinned ?? false;
  const welcome = !!state && !state.onboarded && !introDone;
  const guiding = !!state && !state.onboarded && introDone;
  const connected = (state?.browsers.length ?? 0) > 0;
  const off = !!state && !state.enabled;

  // Setting up (the intro, adding the connector) often means clicking into a browser: stay open meanwhile.
  const holdOpen = !state || welcome || guiding || sheetOpen;
  useEffect(() => {
    send({ type: "holdOpen", value: holdOpen });
  }, [holdOpen]);

  const menu: MenuItem[] = [
    { label: "Fade timing…", icon: SlidersHorizontal, onSelect: openFades },
    { label: "Split browser tabs…", icon: Puzzle, onSelect: openSheet },
    {
      label: "Replay the intro",
      icon: RotateCcw,
      onSelect: () => {
        setIntroDone(false);
        setStep("listen");
        send({ type: "onboarded", value: false });
      },
    },
    { label: "Quit Sound Board", icon: Power, onSelect: () => send({ type: "quit" }), tone: "danger", divider: true },
  ];

  const backdrop = isHost ? env?.backdrop || "acrylic" : "preview";

  // the open widget's size, for the glass of the bar and of the window while it folds up or opens (see .shell-chip)
  const glass = full
    ? ({ "--full-w": `${full.width / window.devicePixelRatio}px`, "--full-h": `${full.height / window.devicePixelRatio}px` } as React.CSSProperties)
    : undefined;

  if (view === "chip") {
    const st = state ? statusOf(state, displays) : null;
    return (
      <div className="shell shell-chip" data-backdrop={backdrop} data-off={off || undefined} style={glass}>
        <Chip tone={st?.tone ?? "listen"} spot={logos} spotLabel={st?.tone === "spot" ? st.title : undefined} />
        {/* started as the bar (with Windows): the app holds the page at the widget's full size while this runs, and
            the warm-up is laid out at that size, not squeezed into the bar, so all of it is drawn and prepared */}
        {warming && createPortal(<Warmup env={env} menu={menu} onDone={warmed} />, document.body)}
      </div>
    );
  }

  return (
    <div
      className="shell"
      data-backdrop={backdrop}
      data-view={view}
      data-off={off || undefined}
      data-sheet={sheetOpen || fadesOpen ? "" : undefined}
      data-warming={warming || undefined}
      style={glass}
      onPointerDownCapture={() => send({ type: "touch" })}
    >
      {warming && <Warmup env={env} menu={menu} onDone={warmed} />}
      <div className="starting" aria-hidden={!warming}>
        <span className="beacon" /> Starting…
      </div>
      <div className="face">
      <TitleBar
        pinned={pinned}
        onPin={() => send({ type: "pin", value: !pinned })}
        onMinimize={() => send({ type: "minimize" })}
        menu={menu}
        note={env ? `Sound Board ${env.version}` : undefined}
        spot={logos}
      />

      {/* everything a sheet can cover: it blurs itself while one is open (see .stage) */}
      <div className="stage">
      {!state ? (
        <div className="flex flex-1 items-center gap-3 px-4 text-sm text-ink/45">
          <span className="beacon" data-tone="listen" /> Starting…
        </div>
      ) : welcome ? (
        <Welcome
          onStart={() => {
            setIntroDone(true);
            bridge.mock()?.startIntro();
          }}
        />
      ) : (
        <>
          <StatusStrip state={state} displays={displays} accent={spot.accent} onPower={onPower} />
          <div className="dim-off flex min-h-0 flex-1 flex-col">
            {guiding ? (
              <Guide
                step={step}
                count={sources.length}
                connected={connected}
                onNext={() => setStep("arrange")}
                onBack={() => setStep("listen")}
                onConnect={openSheet}
                onDone={() => {
                  send({ type: "ackAll" });
                  send({ type: "onboarded", value: true });
                  setStep("listen");
                }}
              />
            ) : (
              <NewNote sources={sources} displays={displays} onAck={() => send({ type: "ackAll" })} />
            )}
            <Rack
              sources={sources}
              displays={displays}
              history={history}
              empty={<EmptyRack guiding={guiding} />}
              top={<MasterBar master={state.master} onVolume={onMaster} onMute={onMasterMute} />}
              spotlight={spot.keys}
              accent={spot.accent}
              onReorder={onReorder}
              onSpotlight={onSpotlight}
              onBypass={onBypass}
              onTransport={onTransport}
              onFocus={onFocus}
              onVolume={onVolume}
            />
            <Footer
              browsers={state.browsers}
              fadeOutMs={state.fadeOutMs ?? FADE_DEFAULTS.fadeOutMs}
              fadeInMs={state.fadeInMs ?? FADE_DEFAULTS.fadeInMs}
              onConnect={openSheet}
              onFades={openFades}
            />
          </div>
        </>
      )}
      </div>

      <ConnectSheet open={sheetOpen} env={env} browsers={state?.browsers ?? []} onClose={closeSheet} />
      <FadeSheet
        open={fadesOpen}
        fadeOutMs={state?.fadeOutMs ?? FADE_DEFAULTS.fadeOutMs}
        fadeInMs={state?.fadeInMs ?? FADE_DEFAULTS.fadeInMs}
        browsers={(state?.browsers ?? []).map((b) => b.name)}
        onChange={onFades}
        onClose={closeFades}
      />
      <ResizeEdges />
      </div>
    </div>
  );
}
