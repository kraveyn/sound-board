import { useSortable } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { ArrowUpRight, GripVertical, Shield, ShieldCheck, VolumeX } from "lucide-react";
import type { Display } from "@/lib/naming";
import type { Source } from "@/lib/types";
import { Meter } from "./Meter";
import { SourceIcon, type Tone } from "./SourceIcon";

interface Props {
  source: Source;
  display: Display;
  index: number;
  tone: Tone;
  history: number[];
  duckedByLabel?: string;
  onBypass: (value: boolean) => void;
  onFocus: () => void;
}

// keep clicks on the small buttons from picking the unit up
const keepOut = {
  onPointerDown: (e: React.PointerEvent) => e.stopPropagation(),
  onKeyDown: (e: React.KeyboardEvent) => e.stopPropagation(),
};

export function RackUnit({ source, display, index, tone, history, duckedByLabel, onBypass, onFocus }: Props) {
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: source.key });

  // the row dims in step with the fade itself
  const fading = source.ducked || source.gain < 0.999;
  const style: React.CSSProperties = {
    transform: CSS.Translate.toString(transform),
    transition: [transition, "opacity 220ms ease", "background-color 200ms ease", "box-shadow 200ms ease"].filter(Boolean).join(", "),
    opacity: fading && !isDragging ? 0.5 + 0.5 * source.gain : 1,
  };

  // faded = it was making sound and got turned down; held = it is quiet anyway, and stays down until the one above stops
  const faded = source.ducked && (source.active ?? true);
  const above = duckedByLabel ?? "the one above";
  let detail: React.ReactNode;
  if (faded) {
    detail = (
      <span className="flex min-w-0 items-center gap-1 text-duck">
        <VolumeX className="size-3 flex-none" />
        <span className="truncate">Faded for {above}</span>
      </span>
    );
  } else if (source.ducked) {
    detail = <span className="text-duck/90">Stays quiet while {above} plays</span>;
  } else if (display.detail) {
    detail = display.detail;
  } else if (source.type === "app" && source.browser) {
    detail = "All its tabs count as one";
  } else if (display.where) {
    detail = source.playing ? `Playing ${display.where}` : `Quiet ${display.where}`;
  } else {
    detail = source.playing ? "Playing" : "Quiet for now";
  }

  const label = `${index + 1}. ${display.name}${display.kind ? `, ${display.kind}` : ""}${source.ducked ? ", faded" : source.playing ? ", playing" : ""}`;

  return (
    <div
      ref={setNodeRef}
      style={style}
      data-key={source.key}
      data-tone={tone}
      data-dragging={isDragging}
      className="unit animate-in fade-in slide-in-from-top-1 duration-300"
      {...attributes}
      {...listeners}
      aria-label={label}
    >
      <span className="rank" aria-hidden="true">
        <span className="num">{String(index + 1).padStart(2, "0")}</span>
        <GripVertical className="grip size-3.5" />
      </span>

      <SourceIcon display={display} tone={tone} />

      <div className="min-w-0 flex-1">
        <div className="flex min-w-0 items-center gap-1.5">
          <span className="name truncate">{display.name}</span>
          {display.kind && <span className="kind">{display.kind}</span>}
          {display.extraTabs > 0 && <span className="flex-none text-[11px] font-semibold text-ink/40">+{display.extraTabs}</span>}
          {source.isNew && <span className="pill pill-new">New</span>}
          {source.exempt && <span className="pill pill-bypass">Bypass</span>}
        </div>
        <div className="detail mt-0.5 truncate">{detail}</div>
      </div>

      <div className="relative flex h-full w-[52px] flex-none items-center justify-end">
        <span className="meter-slot flex items-center transition-opacity duration-150">
          {faded ? <VolumeX className="size-4 text-duck/70" /> : <Meter values={history} tone={tone} />}
        </span>
        <span className="actions">
          <button className="mini-btn" {...keepOut} onClick={onFocus} title="Jump to it" aria-label={`Jump to ${display.name}`}>
            <ArrowUpRight className="size-3.5" />
          </button>
          <button
            className="mini-btn"
            {...keepOut}
            data-on={source.exempt}
            aria-pressed={source.exempt}
            aria-label="Bypass"
            title={
              source.exempt
                ? "Bypass is on: this never fades, and never fades anything else. Click to turn it off."
                : "Bypass: never fade this, and never let it fade anything else"
            }
            onClick={() => onBypass(!source.exempt)}
          >
            {source.exempt ? <ShieldCheck className="size-3.5" /> : <Shield className="size-3.5" />}
          </button>
        </span>
      </div>
    </div>
  );
}
