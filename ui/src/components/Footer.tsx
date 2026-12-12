import { Puzzle } from "lucide-react";
import { seconds, shortSeconds } from "@/lib/fades";
import type { BrowserLink } from "@/lib/types";

/** ‾\_/‾ : full, fade out, quiet, fade back in */
function FadeGlyph() {
  return (
    <svg viewBox="0 0 20 12" className="h-3 w-5 flex-none" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M1 2.5h3.5l3 7h4l4.5-7H19" />
    </svg>
  );
}

interface Props {
  browsers: BrowserLink[];
  fadeOutMs: number;
  fadeInMs: number;
  onConnect: () => void;
  onFades: () => void;
}

export function Footer({ browsers, fadeOutMs, fadeInMs, onConnect, onFades }: Props) {
  const connected = browsers.length > 0;
  const outdated = browsers.filter((b) => b.outdated);
  return (
    <footer className="flex h-9 flex-none items-center gap-2 border-t border-ink/[0.06] px-4 text-[11px] text-ink/45">
      {outdated.length > 0 ? (
        <button
          onClick={onConnect}
          className="flex min-w-0 items-center gap-2 hover:text-ink/80"
          title="This connector is from an older Sound Board: it can only mute tabs. Reload it to let it pause them."
        >
          <span className="size-1.5 flex-none rounded-full bg-signal shadow-[0_0_8px_rgb(var(--signal)/0.7)]" />
          <span className="truncate">
            <span className="font-semibold text-signal">Reload the connector</span> in {outdated.map((b) => b.name).join(" and ")}
          </span>
        </button>
      ) : connected ? (
        <button onClick={onConnect} className="flex min-w-0 items-center gap-2 hover:text-ink/75" title="Browser connector">
          <span className="size-1.5 flex-none rounded-full bg-live shadow-[0_0_8px_rgb(var(--live)/0.7)]" />
          <span className="truncate">
            {browsers.length === 1 ? `Each ${browsers[0].name} tab gets its own slot` : `Tabs split in ${browsers.map((b) => b.name).join(" and ")}`}
          </span>
        </button>
      ) : (
        <button onClick={onConnect} className="flex min-w-0 items-center gap-1.5 hover:text-ink/80">
          <Puzzle className="size-3.5 flex-none" />
          <span className="truncate">
            Browser is one source. <span className="font-semibold text-signal">Split tabs</span>
          </span>
        </button>
      )}
      <button
        onClick={onFades}
        className="-mr-1.5 ml-auto flex flex-none items-center gap-1.5 rounded-[6px] px-1.5 py-1 tabular-nums text-ink/50 transition-colors hover:bg-ink/[0.07] hover:text-ink/85"
        title={`Fade timing: out ${seconds(fadeOutMs)}, in ${seconds(fadeInMs)}`}
        aria-label={`Fade timing: out ${seconds(fadeOutMs)}, in ${seconds(fadeInMs)}`}
      >
        <FadeGlyph />
        {shortSeconds(fadeOutMs)} · {shortSeconds(fadeInMs)}
      </button>
    </footer>
  );
}
