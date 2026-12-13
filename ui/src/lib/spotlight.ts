// The spotlight as the widget draws it: which decks are in it, each one's own colour, and the colour they make together.
import { useMemo } from "react";
import { blend, css, hexToOklch, tone, useLogoColours, type Oklch } from "./color";
import type { Display } from "./naming";

/** Sound Board's own amber (--signal), for a deck whose logo has no colour to go by. */
const AMBER: Oklch = { l: 0.82, c: 0.15, h: 70 };

export interface Spot {
  keys: Set<string>; // empty: no spotlight
  list: string[]; // in rack order
  accent?: string; // the spotlight's colour: the decks' own, mixed
  colours: Map<string, string>; // each deck's own colour
}

export function useSpotlight(spotlight: string[] | undefined, displays: Map<string, Display>): Spot {
  const list = useMemo(() => (spotlight ?? []).filter((k) => displays.has(k)), [spotlight, displays]);
  // a logo with no brand colour on file is read for its colour (see color.ts)
  const read = useLogoColours(list.map((k) => (displays.get(k)?.brand ? undefined : displays.get(k)?.icon)));
  const toned = list.map((k) => {
    const d = displays.get(k);
    const raw = d?.brand ? hexToOklch(d.brand) : d?.icon ? read.get(d.icon) ?? null : null;
    return tone(raw) ?? AMBER;
  });
  const signature = toned.map(css).join("|");
  return useMemo(() => {
    const mixed = blend(toned);
    return {
      keys: new Set(list),
      list,
      accent: mixed ? css(mixed) : undefined,
      colours: new Map(list.map((k, i) => [k, css(toned[i])] as const)),
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [list, signature]);
}
