import { Puzzle } from "lucide-react";
import type { BrowserLink } from "@/lib/types";

export function Footer({ browsers, version, onConnect }: { browsers: BrowserLink[]; version?: string; onConnect: () => void }) {
  const connected = browsers.length > 0;
  return (
    <footer className="flex h-9 flex-none items-center gap-2 border-t border-ink/[0.06] px-4 text-[11px] text-ink/45">
      {connected ? (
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
      {version && <span className="ml-auto flex-none tabular-nums text-ink/25">v{version}</span>}
    </footer>
  );
}
