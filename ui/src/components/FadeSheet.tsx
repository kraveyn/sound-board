import { X } from "lucide-react";
import { useCallback, useEffect, useId, useRef, useState } from "react";
import { FADE_IN_MAX, FADE_OUT_MAX, FADE_STEP, PRESETS, seconds } from "@/lib/fades";
import { listNames, pillClass } from "@/lib/utils";

// the fill under the line fades out along an S curve, not a straight line
const FILL_STOPS = Array.from({ length: 9 }, (_, i) => {
  const t = i / 8;
  return { offset: t, opacity: 0.24 * (1 - t * t * (3 - 2 * t)) };
});

// The little picture: the sound below (green) while something above it (amber) starts and stops.
const W = 300;
const H = 62;
const TOP = 13;
const BOTTOM = 54;
const LEAD = 500; // ms shown before the higher source starts
const HOLD = 1600; // ms the one above plays, while this one is paused
const TAIL = 500; // ms shown after the fade in

function Envelope({ out, back, fillId }: { out: number; back: number; fillId: string }) {
  const total = LEAD + out + HOLD + back + TAIL;
  const x = (ms: number) => (ms / total) * W;
  const y = (v: number) => BOTTOM - (BOTTOM - TOP) * v;
  const x0 = x(LEAD);
  const x1 = x(LEAD + out);
  const x2 = x(LEAD + out + HOLD);
  const x3 = x(LEAD + out + HOLD + back);
  // the same curve the widget uses: volume = gain², so the fade sounds even
  const pts = [`M0 ${y(1)}`, `L${x0.toFixed(2)} ${y(1)}`];
  const n = 20;
  for (let i = 1; i <= n; i++) {
    const k = i / n;
    pts.push(`L${(x0 + (x1 - x0) * k).toFixed(2)} ${y((1 - k) * (1 - k)).toFixed(2)}`);
  }
  pts.push(`L${x2.toFixed(2)} ${y(0)}`);
  for (let i = 1; i <= n; i++) {
    const k = i / n;
    pts.push(`L${(x2 + (x3 - x2) * k).toFixed(2)} ${y(k * k).toFixed(2)}`);
  }
  pts.push(`L${W} ${y(1)}`);
  const line = pts.join(" ");
  const at = (v: number) => `${(v / W) * 100}%`;

  return (
    <div>
      <div className="flex items-center justify-between gap-2 text-xs font-medium text-ink/55">
        <span className="flex items-center gap-1.5">
          <i className="env-key-line" />
          What's below
        </span>
        <span className="flex items-center gap-1.5">
          <i className="env-key-band" />
          Paused while something above plays
        </span>
      </div>
      <svg viewBox={`0 0 ${W} ${H}`} className="mt-2 block h-auto w-full overflow-visible" aria-hidden="true">
        <defs>
          <linearGradient id={fillId} x1="0" x2="0" y1="0" y2="1">
            {FILL_STOPS.map((s) => (
              <stop key={s.offset} offset={s.offset} style={{ stopColor: "hsl(var(--live))", stopOpacity: s.opacity }} />
            ))}
          </linearGradient>
        </defs>
        <rect x={x0} y={3} width={Math.max(0, x2 - x0)} height={BOTTOM - 3} rx={4} className="env-band" />
        <line x1={x0 + 2} x2={x2 - 2} y1={3.75} y2={3.75} className="env-band-top" />
        <line x1={0} x2={W} y1={BOTTOM + 0.5} y2={BOTTOM + 0.5} className="env-floor" />
        <path d={`${line} L${W} ${BOTTOM} L0 ${BOTTOM} Z`} fill={`url(#${fillId})`} />
        <path d={line} className="env-line" />
      </svg>
      <div className="relative mt-1 h-4 text-xs font-semibold tabular-nums text-ink/75">
        <span className="absolute -translate-x-1/2 whitespace-nowrap" style={{ left: at((x0 + x1) / 2) }}>
          ↘ {seconds(out)}
        </span>
        <span className="absolute -translate-x-1/2 whitespace-nowrap" style={{ left: at((x2 + x3) / 2) }}>
          ↗ {seconds(back)}
        </span>
      </div>
    </div>
  );
}

interface SliderProps {
  id: string;
  label: string;
  hint: string;
  value: number;
  max: number;
  onChange: (ms: number) => void;
}

function TimeSlider({ id, label, hint, value, max, onChange }: SliderProps) {
  return (
    <div>
      <div className="flex items-baseline gap-2">
        <label htmlFor={id} className="flex-none text-md font-semibold text-ink/90">
          {label}
        </label>
        <span className="min-w-0 flex-1 truncate text-sm text-ink/50">{hint}</span>
        <output htmlFor={id} className="flex-none text-md font-semibold tabular-nums text-ink">
          {seconds(value)}
        </output>
      </div>
      <input
        id={id}
        type="range"
        min={0}
        max={max}
        step={FADE_STEP}
        value={value}
        aria-valuetext={seconds(value)}
        onChange={(e) => onChange(Number(e.currentTarget.value))}
        className="fade-range mt-1"
        style={{ "--k": value / max } as React.CSSProperties}
      />
      <div className="-mt-0.5 flex justify-between text-2xs font-medium tabular-nums text-ink/40">
        <span>Instant</span>
        <span>{seconds(max)}</span>
      </div>
    </div>
  );
}

interface Props {
  open: boolean;
  fadeOutMs: number;
  fadeInMs: number;
  browsers: string[]; // connected browsers, by name
  onChange: (fadeOutMs: number, fadeInMs: number) => void;
  onClose: () => void;
}

/** Lets people choose how quickly the sources below fade out before they pause, and how gently they come back. */
export function FadeSheet({ open, fadeOutMs, fadeInMs, browsers, onChange, onClose }: Props) {
  const uid = useId().replace(/:/g, ""); // unique, so a second copy (see Warmup) never clashes
  const [out, setOut] = useState(fadeOutMs);
  const [back, setBack] = useState(fadeInMs);
  const timer = useRef<number | undefined>(undefined);
  const latest = useRef({ out: fadeOutMs, back: fadeInMs, dirty: false });

  // start from the engine's values each time the sheet opens
  useEffect(() => {
    if (!open) return;
    setOut(fadeOutMs);
    setBack(fadeInMs);
    latest.current = { out: fadeOutMs, back: fadeInMs, dirty: false };
  }, [open]); // eslint-disable-line react-hooks/exhaustive-deps

  const flush = useCallback(() => {
    window.clearTimeout(timer.current);
    if (!latest.current.dirty) return;
    latest.current.dirty = false;
    onChange(latest.current.out, latest.current.back);
  }, [onChange]);

  // changes apply as you drag; the engine hears about them a moment after you stop
  const set = (o: number, b: number) => {
    setOut(o);
    setBack(b);
    latest.current = { out: o, back: b, dirty: true };
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(flush, 150);
  };

  const close = useCallback(() => {
    flush();
    onClose();
  }, [flush, onClose]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") close();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open, close]);

  useEffect(() => () => flush(), [flush]);

  if (!open) return null;

  return (
    <div className="absolute inset-0 z-40 flex flex-col justify-end" role="dialog" aria-modal="true" aria-label="Fade timing">
      <button className="scrim absolute inset-0 animate-in fade-in duration-200" aria-label="Close" onClick={close} />
      <div className="sheet relative max-h-[94%] overflow-y-auto overflow-x-hidden rounded-t-xl pb-4 pl-4 pr-2 pt-2.5 [scrollbar-gutter:stable] animate-in fade-in slide-in-from-bottom-8 duration-300">
        <div className="mx-auto mb-3 h-1 w-9 rounded-full bg-ink/20" />
        <div className="flex items-start gap-2">
          <div className="min-w-0 flex-1">
            <h2 className="font-display text-xl font-semibold leading-tight tracking-[-0.015em]">Fade timing</h2>
            <p className="mt-1.5 text-sm leading-[1.45] text-ink/65">
              How quickly what's below fades out before it pauses, and how gently it fades back in when it plays again.
            </p>
          </div>
          <button className="icon-btn -mr-1.5 -mt-1 flex-none" aria-label="Close" onClick={close}>
            <X className="size-4" />
          </button>
        </div>

        <div className="mt-3.5">
          <Envelope out={out} back={back} fillId={`${uid}-fill`} />
        </div>

        <div className="mt-4 space-y-3.5">
          <TimeSlider id={`${uid}-out`} label="Fade out" hint="before it pauses" value={out} max={FADE_OUT_MAX} onChange={(v) => set(v, back)} />
          <TimeSlider id={`${uid}-in`} label="Fade in" hint="as it plays again" value={back} max={FADE_IN_MAX} onChange={(v) => set(out, v)} />
        </div>

        <div className="mt-4 flex flex-wrap items-center gap-1.5" role="radiogroup" aria-label="Presets">
          {PRESETS.map((p) => {
            const on = p.fadeOutMs === out && p.fadeInMs === back;
            return (
              <button
                key={p.name}
                role="radio"
                aria-checked={on}
                title={`Out ${seconds(p.fadeOutMs)}, in ${seconds(p.fadeInMs)}`}
                onClick={() => set(p.fadeOutMs, p.fadeInMs)}
                className={pillClass(on)}
              >
                {p.name}
              </button>
            );
          })}
        </div>

        <p className="mt-3.5 text-sm leading-snug text-ink/50">
          {browsers.length > 0
            ? `Apps fade like this, and so do tabs in ${listNames(browsers)}.`
            : "Apps fade like this. Browser tabs do too, once tabs are split."}
        </p>
      </div>
    </div>
  );
}
