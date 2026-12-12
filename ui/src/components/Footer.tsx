import { Puzzle } from "lucide-react";
import { bridge } from "@/lib/bridge";
import { seconds, shortSeconds } from "@/lib/fades";
import type { BrowserLink, BrowserStatus } from "@/lib/types";

/** ‾\_/‾ : full, fade out, quiet, fade back in */
function FadeGlyph() {
  return (
    <svg viewBox="0 0 20 12" className="h-3 w-5 flex-none" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M1 2.5h3.5l3 7h4l4.5-7H19" />
    </svg>
  );
}

const names = (list: BrowserLink[]) => list.map((b) => b.name).join(" and ");
const withStatus = (browsers: BrowserLink[], status: BrowserStatus) => browsers.filter((b) => b.status === status);

function Dot({ tone, pulse }: { tone: "signal" | "live" | "quiet"; pulse?: boolean }) {
  const color =
    tone === "signal"
      ? "bg-signal shadow-[0_0_8px_rgb(var(--signal)/0.7)]"
      : tone === "live"
        ? "bg-live shadow-[0_0_8px_rgb(var(--live)/0.7)]"
        : "bg-ink/40";
  return <span className={`size-1.5 flex-none rounded-full ${color} ${pulse ? "animate-pulse" : ""}`} />;
}

interface Props {
  browsers: BrowserLink[];
  fadeOutMs: number;
  fadeInMs: number;
  onConnect: () => void;
  onFades: () => void;
}

export function Footer({ browsers, fadeOutMs, fadeInMs, onConnect, onFades }: Props) {
  const moved = withStatus(browsers, "moved");
  const reload = withStatus(browsers, "reload");
  const access = withStatus(browsers, "access");
  const updating = withStatus(browsers, "updating");

  let left: React.ReactNode;
  if (moved.length > 0 || reload.length > 0) {
    const list = moved.length > 0 ? moved : reload;
    left = (
      <button
        onClick={onConnect}
        className="flex min-w-0 items-center gap-2 hover:text-ink/80"
        title={
          moved.length > 0
            ? "This connector was loaded from another folder, so it can't update itself."
            : "This connector is from an older Sound Board. Reload it once; from then on it updates itself."
        }
      >
        <Dot tone="signal" />
        <span className="truncate">
          <span className="font-semibold text-signal">{moved.length > 0 ? "Load the connector again" : "Reload the connector"}</span> in {names(list)}
        </span>
      </button>
    );
  } else if (access.length > 0) {
    left = (
      <button
        onClick={() => access.forEach((b) => bridge.send({ type: "askAccess", browser: b.id }))}
        className="flex min-w-0 items-center gap-2 hover:text-ink/80"
        title="The connector asks once to be let into pages, so it can pause tabs instead of muting them."
      >
        <Dot tone="signal" />
        <span className="truncate">
          <span className="font-semibold text-signal">Allow tabs</span> in {names(access)}
        </span>
      </button>
    );
  } else if (updating.length > 0) {
    left = (
      <button onClick={onConnect} className="flex min-w-0 items-center gap-2 hover:text-ink/75" title="The connector is reloading itself with the new version">
        <Dot tone="quiet" pulse />
        <span className="truncate">Updating the connector in {names(updating)}…</span>
      </button>
    );
  } else if (browsers.length > 0) {
    left = (
      <button onClick={onConnect} className="flex min-w-0 items-center gap-2 hover:text-ink/75" title="Browser connector">
        <Dot tone="live" />
        <span className="truncate">
          {browsers.length === 1 ? `Each ${browsers[0].name} tab gets its own slot` : `Tabs split in ${names(browsers)}`}
        </span>
      </button>
    );
  } else {
    left = (
      <button onClick={onConnect} className="flex min-w-0 items-center gap-1.5 hover:text-ink/80">
        <Puzzle className="size-3.5 flex-none" />
        <span className="truncate">
          Browser is one source. <span className="font-semibold text-signal">Split tabs</span>
        </span>
      </button>
    );
  }

  return (
    <footer className="flex h-9 flex-none items-center gap-2 border-t border-ink/[0.06] px-4 text-[11px] text-ink/45">
      {left}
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
