import { ArrowRight, Clapperboard, Music2, Play, VolumeX } from "lucide-react";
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

/** Step 1: what this does, shown as a tiny rack acting it out. */
export function Welcome({ onStart }: { onStart: () => void }) {
  return (
    <div className="flex min-h-0 flex-1 flex-col overflow-y-auto px-5 pb-5 pt-1">
      <div className="card p-2.5 animate-in fade-in slide-in-from-bottom-2 duration-500" aria-hidden="true">
        <div className="mb-2 flex items-center justify-between px-1">
          <span className="eyebrow">Your rack</span>
          <span className="text-[10.5px] font-medium text-ink/40">higher wins</span>
        </div>
        <div className="flex flex-col gap-1.5">
          <div className="demo-row demo-top">
            <span className="w-4 text-center text-[10px] font-semibold tabular-nums text-signal/90">01</span>
            <span className="demo-tile">
              <Clapperboard className="size-3.5" />
            </span>
            <span className="text-[12.5px] font-semibold">Instagram</span>
            <span className="kind">Reel</span>
            <Bars />
          </div>
          <div className="demo-row">
            <span className="w-4 text-center text-[10px] font-semibold tabular-nums text-ink/35">02</span>
            <span className="demo-tile">
              <Play className="size-3.5" />
            </span>
            <span className="text-[12.5px] font-semibold text-ink/80">YouTube</span>
            <span className="ml-auto text-[11px] text-ink/35">quiet</span>
          </div>
          <div className="demo-row demo-music">
            <span className="w-4 text-center text-[10px] font-semibold tabular-nums text-ink/35">03</span>
            <span className="demo-tile text-live">
              <Music2 className="size-3.5" />
            </span>
            <span className="text-[12.5px] font-semibold">Spotify</span>
            <span className="ml-auto grid justify-items-end">
              <span className="[grid-area:1/1]">
                <Bars />
              </span>
              <span className="demo-faded flex items-center gap-1 self-center text-[11px] text-duck [grid-area:1/1]">
                <VolumeX className="size-3" />
                faded
              </span>
            </span>
          </div>
        </div>
      </div>

      <h1 className="mt-6 font-display text-[27px] font-semibold leading-[1.06] tracking-[-0.025em] text-ink animate-in fade-in slide-in-from-bottom-2 duration-500">
        Let the right
        <br />
        sound win.
      </h1>
      <p className="mt-3 text-[13px] leading-[1.5] text-ink/60 animate-in fade-in duration-700">
        Everything that makes sound lines up in a rack. When something higher up plays, everything below it fades out, then
        fades back in when it stops.
      </p>

      <div className="mt-auto flex items-center gap-3 pt-6">
        <Button size="lg" onClick={onStart} autoFocus>
          Start listening
          <ArrowRight />
        </Button>
        <span className="text-[11.5px] leading-[1.35] text-ink/45">
          Lives in your tray,
          <br />
          runs on this PC.
        </span>
      </div>
    </div>
  );
}
