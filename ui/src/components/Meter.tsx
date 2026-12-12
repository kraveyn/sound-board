import type { Tone } from "./SourceIcon";

/** The last half second of level, oldest bar on the left. */
export function Meter({ values, tone }: { values: number[]; tone: Tone }) {
  return (
    <span className="meter" data-tone={tone} aria-hidden="true">
      {values.map((v, i) => (
        <i key={i} style={{ transform: `scaleY(${Math.max(0.12, v).toFixed(3)})` }} />
      ))}
    </span>
  );
}
