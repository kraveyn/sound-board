import { useEffect, useRef, useState } from "react";
import { cn } from "@/lib/utils";

interface Props {
  value: number; // 0..1, as the host reports it
  onChange: (value: number) => void; // sent while dragging (throughout) and once more on release
  label: string;
  disabled?: boolean;
  title?: string;
  size?: "md" | "sm";
  readout?: boolean; // show the percentage after the bar
  className?: string;
}

const SEND_EVERY = 40; // ms between updates while dragging

/**
 * A horizontal volume bar. While it is being moved it shows the user's value, not the host's, and keeps
 * showing it for a moment after release so the bar doesn't jump back while the host catches up.
 */
export function VolumeSlider({ value, onChange, label, disabled, title, size = "md", readout, className }: Props) {
  const [local, setLocal] = useState<number | null>(null);
  const held = useRef(false);
  const lastSent = useRef(0);
  const pending = useRef<number | null>(null);
  const timer = useRef<number | undefined>(undefined);
  const release = useRef<number | undefined>(undefined);

  useEffect(
    () => () => {
      window.clearTimeout(timer.current);
      window.clearTimeout(release.current);
    },
    [],
  );

  // let go of the local value once the host agrees (or after a while)
  useEffect(() => {
    if (local === null || held.current) return;
    if (Math.abs(value - local) < 0.006) setLocal(null);
  }, [value, local]);

  const flush = () => {
    window.clearTimeout(timer.current);
    timer.current = undefined;
    if (pending.current === null) return;
    lastSent.current = performance.now();
    onChange(pending.current);
    pending.current = null;
  };

  const set = (v: number) => {
    setLocal(v);
    pending.current = v;
    const wait = SEND_EVERY - (performance.now() - lastSent.current);
    if (wait <= 0) flush();
    else if (timer.current === undefined) timer.current = window.setTimeout(flush, wait);
  };

  const done = () => {
    held.current = false;
    flush();
    window.clearTimeout(release.current);
    release.current = window.setTimeout(() => setLocal(null), 1200);
  };

  const shown = local ?? value;
  const pct = Math.round(shown * 100);
  return (
    <span className={cn("flex min-w-0 items-center gap-2", className)}>
    <input
      type="range"
      min={0}
      max={100}
      step={1}
      value={pct}
      disabled={disabled}
      aria-label={label}
      aria-valuetext={`${pct}%`}
      title={title ?? `${label}: ${pct}%`}
      className={cn("vol-range min-w-0 flex-1", size === "sm" && "vol-range-sm")}
      style={{ "--k": shown } as React.CSSProperties}
      onPointerDown={(e) => {
        e.stopPropagation(); // never picks the rack unit up
        held.current = true;
      }}
      onKeyDown={(e) => e.stopPropagation()}
      onPointerUp={done}
      onPointerCancel={done}
      onKeyUp={done}
      onBlur={() => {
        if (held.current) done();
      }}
      onChange={(e) => set(Number(e.currentTarget.value) / 100)}
    />
    {readout && (
      <span className={cn("vol-num flex-none text-right tabular-nums", size === "sm" ? "w-6" : "w-7")} aria-hidden="true">
        {disabled ? "–" : pct}
      </span>
    )}
    </span>
  );
}
