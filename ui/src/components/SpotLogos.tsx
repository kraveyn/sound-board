import { useState } from "react";
import type { Display } from "@/lib/naming";
import type { Spot } from "@/lib/spotlight";
import { glyphFor } from "./SourceIcon";

/** Small logos of what is in the spotlight, after the title (in the bar too, in place of its light). */
export function SpotLogos({ spot, displays }: { spot: Spot; displays: Map<string, Display> }) {
  if (spot.list.length === 0) return null;
  const shown = spot.list.slice(0, 3);
  return (
    <span className="spot-logos dim-off" aria-hidden="true">
      {shown.map((k) => {
        const d = displays.get(k);
        return d ? <SpotLogo key={k} display={d} colour={spot.colours.get(k)} /> : null;
      })}
      {spot.list.length > shown.length && <span className="spot-more">+{spot.list.length - shown.length}</span>}
    </span>
  );
}

function SpotLogo({ display, colour }: { display: Display; colour?: string }) {
  const [failed, setFailed] = useState<string | null>(null);
  const Glyph = glyphFor(display);
  const src = display.icon && display.icon !== failed ? display.icon : null;
  return (
    <span className="spot-logo" style={colour ? ({ "--accent": colour } as React.CSSProperties) : undefined}>
      {src ? (
        <img src={src} alt="" draggable={false} referrerPolicy="no-referrer" onError={() => setFailed(src)} />
      ) : (
        <Glyph className="size-2.5" strokeWidth={2.4} />
      )}
    </span>
  );
}
