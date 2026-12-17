import { Check, Puzzle } from "lucide-react";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { Button } from "@/components/ui/button";
import type { Display } from "@/lib/naming";
import type { Source } from "@/lib/types";
import { cn } from "@/lib/utils";
import { Hang } from "./Hang";

// The first step's number sits on the content edge, and its label on the text column (16 + 16 + 4 = 36).
function Step({ n, label, state }: { n: number; label: string; state: "todo" | "now" | "done" }) {
  return (
    <span className={cn("flex items-center gap-1 text-xs font-semibold", state === "now" ? "text-ink" : "text-ink/45")}>
      <span
        className={cn(
          "grid size-4 place-items-center rounded-full text-2xs tabular-nums",
          state === "now" && "bg-signal text-primary-foreground",
          state === "done" && "bg-live/20 text-live",
          state === "todo" && "shadow-[inset_0_0_0_1px_hsl(var(--ink)/0.25)]",
        )}
      >
        {state === "done" ? <Check className="size-2.5" strokeWidth={3} /> : n}
      </span>
      {label}
    </span>
  );
}

interface GuideProps {
  step: "listen" | "arrange";
  count: number;
  connected: boolean;
  onNext: () => void;
  onBack: () => void;
  onDone: () => void;
  onConnect: () => void;
}

/** Steps 2 to 4 of the first run: listen for sources, then arrange the rack. */
export function Guide({ step, count, connected, onNext, onBack, onDone, onConnect }: GuideProps) {
  return (
    <div className="card mx-2 mb-3 flex-none px-2 py-3 animate-in fade-in slide-in-from-top-1 duration-300">
      <div className="flex items-center gap-2">
        <Step n={1} label="Listen" state={step === "listen" ? "now" : "done"} />
        <span className="h-px w-5 bg-ink/15" />
        <Step n={2} label="Arrange" state={step === "arrange" ? "now" : "todo"} />
        <span className="ml-auto text-xs font-medium tabular-nums text-ink/50">{count === 0 ? "nothing yet" : `${count} found`}</span>
      </div>

      <div className="pl-5">
        {step === "listen" ? (
          <>
            <p className="mt-2.5 text-md leading-[1.45] text-ink/75">
              Play the things you use together, like a song, a reel or a call. Each one lands in the rack as a deck of its own.
            </p>
            <div className="mt-3 flex items-center gap-1.5">
              <Button size="sm" disabled={count === 0} onClick={onNext}>
                {count === 0 ? "Waiting for sound…" : "Next: arrange"}
              </Button>
              {!connected && (
                <Button size="sm" variant="ghost" onClick={onConnect}>
                  <Puzzle />
                  Split browser tabs
                </Button>
              )}
            </div>
          </>
        ) : (
          <>
            <p className="mt-2.5 text-md leading-[1.45] text-ink/75">
              Drag them into the order you like. When one plays, the ones below it pause until it stops. Music starts at the bottom.
            </p>
            <div className="mt-3 flex items-center gap-1.5">
              <Button size="sm" onClick={onDone}>
                <Check />
                Looks good
              </Button>
              <Button size="sm" variant="ghost" onClick={onBack}>
                Back
              </Button>
            </div>
          </>
        )}
      </div>
    </div>
  );
}

/** Grows open and folds shut (the rack below slides with it, instead of jumping), keeping its last words while it folds. */
export function Fold({ open, children }: { open: boolean; children: ReactNode }) {
  const [mounted, setMounted] = useState(open);
  const [grown, setGrown] = useState(false);
  const kept = useRef<ReactNode>(children);
  if (open) kept.current = children;
  useEffect(() => {
    if (open) {
      setMounted(true);
      let r = requestAnimationFrame(() => (r = requestAnimationFrame(() => setGrown(true))));
      return () => cancelAnimationFrame(r);
    }
    setGrown(false);
    const t = window.setTimeout(() => setMounted(false), 320);
    return () => window.clearTimeout(t);
  }, [open]);
  if (!mounted && !open) return null;
  return (
    // folding shut: out of reach of the keyboard and the pointer (React 18 has no inert prop yet, so it goes on as is)
    <div className="fold" data-open={open && grown} {...(open ? {} : { inert: "" })}>
      <div className="fold-inner">{open ? children : kept.current}</div>
    </div>
  );
}

/** After setup: a new deck landed in the rack; say where, and let the user move it. */
export function NewNote({ sources, displays, onAck }: { sources: Source[]; displays: Map<string, Display>; onAck: () => void }) {
  const fresh = sources.filter((s) => s.isNew);
  return <Fold open={fresh.length > 0}>{fresh.length > 0 && <NewNoteBody fresh={fresh} displays={displays} onAck={onAck} />}</Fold>;
}

function NewNoteBody({ fresh, displays, onAck }: { fresh: Source[]; displays: Map<string, Display>; onAck: () => void }) {
  const first = fresh[0];
  const name = displays.get(first.key)?.name ?? first.name;
  const where = first.music ? "at the bottom" : "at the top";
  return (
    <div className="px-4 pb-3">
      <div className="callout flex items-center gap-2.5" data-tone="signal">
        <span className="min-w-0 flex-1 text-sm leading-[1.35] text-ink/75">
          <span className="font-semibold text-ink">
            {fresh.length === 1 ? (
              <>
                <Hang text={name} /> joined {where}.
              </>
            ) : (
              `${fresh.length} new decks joined.`
            )}
          </span>{" "}
          Drag {fresh.length === 1 ? "it" : "them"} where {fresh.length === 1 ? "it belongs" : "they belong"}.
        </span>
        <Button size="sm" variant="secondary" onClick={onAck}>
          OK
        </Button>
      </div>
    </div>
  );
}
