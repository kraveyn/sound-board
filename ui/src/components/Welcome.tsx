import { ArrowRight, Clapperboard, Music2, Pause, Play } from "lucide-react";
import { Button } from "@/components/ui/button";

function Bars() {
  return (
    <span className="demo-bars" aria-hidden="true">
      <i />
      <i />
      <i />
      <i />
    </span>
  );
}

/** Step 1: what this does, shown as a tiny rack acting it out. Its rows hang out like the real rack's. */
export function Welcome({ onStart }: { onStart: () => void }) {
  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-y-auto overflow-x-hidden px-4 pb-4 pt-1">
      <div className="animate-in fade-in slide-in-from-bottom-2 duration-500" aria-hidden="true">
        <div className="eyebrow mb-2">Your rack</div>
        <div className="-mx-2 flex flex-col gap-1.5">
          <div className="demo-row demo-top">
            <span className="demo-num">01</span>
            <span className="demo-tile">
              <Clapperboard className="size-3.5" />
            </span>
            <span className="text-md font-semibold">Instagram</span>
            <span className="kind">Reel</span>
            <Bars />
          </div>
          <div className="demo-row">
            <span className="demo-num">02</span>
            <span className="demo-tile">
              <Play className="size-3.5" />
            </span>
            <span className="text-md font-semibold text-ink/80">YouTube</span>
            <span className="ml-auto text-xs font-medium text-ink/40">quiet</span>
          </div>
          <div className="demo-row demo-music">
            <span className="demo-num">03</span>
            <span className="demo-tile text-live">
              <Music2 className="size-3.5" />
            </span>
            <span className="text-md font-semibold">Spotify</span>
            <span className="ml-auto grid justify-items-end">
              <span className="[grid-area:1/1]">
                <Bars />
              </span>
              <span className="demo-faded flex items-center gap-1 self-center text-xs font-medium text-duck [grid-area:1/1]">
                <Pause className="size-3 fill-current" />
                paused
              </span>
            </span>
          </div>
        </div>
      </div>

      <h1 className="mt-6 font-display text-2xl font-semibold leading-[1.06] tracking-[-0.025em] text-ink animate-in fade-in slide-in-from-bottom-2 duration-500">
        One sound
        <br />
        at a time.
      </h1>
      <p className="mt-3 text-base leading-[1.5] text-ink/65 animate-in fade-in duration-700">
        Everything that makes sound gets a deck in your rack. When something starts playing, the decks below it pause, then
        pick up where they left off once it stops.
      </p>

      <div className="mt-auto flex items-center gap-3 pt-6">
        <Button size="lg" onClick={onStart} autoFocus>
          Start listening
          <ArrowRight />
        </Button>
        <span className="text-sm leading-[1.35] text-ink/50">
          Always on screen,
          <br />
          runs on this PC.
        </span>
      </div>
    </div>
  );
}
