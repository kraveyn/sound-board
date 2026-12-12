import { Check, Puzzle } from "lucide-react";
import { Button } from "@/components/ui/button";
import type { Display } from "@/lib/naming";
import type { Source } from "@/lib/types";
import { cn } from "@/lib/utils";

function Step({ n, label, state }: { n: number; label: string; state: "todo" | "now" | "done" }) {
  return (
    <span className={cn("flex items-center gap-1.5 text-[11px] font-semibold", state === "now" ? "text-ink" : "text-ink/40")}>
      <span
        className={cn(
          "grid size-[17px] place-items-center rounded-full text-[10px] tabular-nums",
          state === "now" && "bg-signal text-primary-foreground",
          state === "done" && "bg-live/20 text-live",
          state === "todo" && "shadow-[inset_0_0_0_1px_rgb(var(--ink)/0.25)]",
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
    <div className="card mx-3 mb-3 flex-none p-3 animate-in fade-in slide-in-from-top-1 duration-300">
      <div className="flex items-center gap-2">
        <Step n={1} label="Listen" state={step === "listen" ? "now" : "done"} />
        <span className="h-px w-5 bg-ink/15" />
        <Step n={2} label="Arrange" state={step === "arrange" ? "now" : "todo"} />
        <span className="ml-auto text-[11px] tabular-nums text-ink/45">{count === 0 ? "nothing yet" : `${count} found`}</span>
      </div>

      {step === "listen" ? (
        <>
          <p className="mt-2.5 text-[12.5px] leading-[1.45] text-ink/75">
            Play the things you use together, like a song, a reel or a call. Each one drops into the rack by itself.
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
          <p className="mt-2.5 text-[12.5px] leading-[1.45] text-ink/75">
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
  );
}

/** After setup: a new source landed in the rack; say where, and let the user move it. */
export function NewNote({ sources, displays, onAck }: { sources: Source[]; displays: Map<string, Display>; onAck: () => void }) {
  const fresh = sources.filter((s) => s.isNew);
  if (fresh.length === 0) return null;
  const first = fresh[0];
  const name = displays.get(first.key)?.name ?? first.name;
  const text = fresh.length === 1 ? `${name} joined ${first.music ? "at the bottom" : "at the top"}.` : `${fresh.length} new sources joined.`;
  return (
    <div className="mx-3 mb-3 flex flex-none items-center gap-2.5 rounded-[10px] bg-signal/[0.09] py-2 pl-3 pr-2 shadow-[inset_0_0_0_1px_rgb(var(--signal)/0.22)] animate-in fade-in slide-in-from-top-1 duration-300">
      <span className="min-w-0 flex-1 text-[12px] leading-[1.35] text-ink/70">
        <span className="font-semibold text-ink">{text}</span> Drag {fresh.length === 1 ? "it" : "them"} where {fresh.length === 1 ? "it belongs" : "they belong"}.
      </span>
      <Button size="sm" variant="secondary" onClick={onAck}>
        OK
      </Button>
    </div>
  );
}
