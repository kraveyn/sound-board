import { useSortable } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { ArrowUpRight, GripVertical, Pause, Play, SkipBack, SkipForward, Volume2, VolumeX } from "lucide-react";
import { useEffect, useState } from "react";
import type { Display } from "@/lib/naming";
import { outputWords, tipWords } from "@/lib/output";
import type { Source, TransportAction } from "@/lib/types";
import { cn } from "@/lib/utils";
import { Fit } from "./Fit";
import { Hang, opensWithQuote } from "./Hang";
import { Meter } from "./Meter";
import { SourceIcon, type Tone } from "./SourceIcon";
import { holdOf } from "./StatusStrip";
import { VolumeSlider } from "./VolumeSlider";

interface Props {
  source: Source;
  display: Display;
  index: number;
  tone: Tone;
  history: number[];
  duckedByLabel?: string;
  /** just the name of what it waits for ("Instagram"), when "Instagram reel" doesn't fit */
  duckedByName?: string;
  /** the shortest way to name it, by its number in the rack ("deck 01"), for when nothing else fits */
  duckedByNumber?: string;
  /** the deck it waits for is a music app that has the speakers to itself: it waits while that one is in use, not while it plays */
  duckedByHolds?: boolean;
  /** a spotlight is on: this deck is in it, or waits in the shade */
  spot?: "on" | "off";
  /** the spotlight's colour, for a deck in it */
  accent?: string;
  /** being moved with the scroll wheel: it looks picked up, as when dragged */
  lifted?: boolean;
  /** a tap on the deck: into the spotlight, or out again */
  onTap: () => void;
  /** a right click, or the keyboard's menu key: the deck's menu, at that point */
  onMenu: (x: number, y: number, keyboard: boolean) => void;
  onTransport: (action: TransportAction) => void;
  onFocus: () => void;
  onVolume: (value: number) => void;
}

// keep clicks on the small buttons from picking the deck up
const keepOut = {
  onPointerDown: (e: React.PointerEvent) => e.stopPropagation(),
  onKeyDown: (e: React.KeyboardEvent) => e.stopPropagation(),
};

export function RackUnit(props: Props) {
  const { source, display, index, tone, history, duckedByLabel, duckedByName, duckedByNumber, duckedByHolds, spot, accent, lifted } = props;
  const { onTap, onMenu, onTransport, onFocus, onVolume } = props;
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: source.key });

  const hold = holdOf(source);
  const held = hold === "paused" || hold === "muted";
  // the row dims in step with the fade, and stays dim while it is paused or muted (a deck in the spotlight never is)
  const fading = spot !== "on" && (source.ducked || (source.gain < 0.999 && !source.dipped));
  const style = {
    transform: CSS.Translate.toString(transform),
    transition: [transition, "opacity 240ms ease", "scale 280ms cubic-bezier(.2,.8,.2,1)", "background-color 200ms ease", "box-shadow 200ms ease", "--accent 320ms ease"]
      .filter(Boolean)
      .join(", "),
    "--fade": isDragging || lifted ? 1 : held && spot !== "on" ? 0.55 : fading ? 0.55 + 0.45 * source.gain : 1,
    ...(accent ? { "--accent": accent } : {}),
  } as React.CSSProperties;

  // the play button shows what pressing it will do; after a press it shows the new state at once, until the deck
  // reports it (or a moment passes)
  const [wanted, setWanted] = useState<boolean | null>(null);
  const sounding = !source.ducked && source.playing;
  useEffect(() => {
    if (wanted !== null && sounding === wanted) setWanted(null);
  }, [sounding, wanted]);
  useEffect(() => {
    if (wanted === null) return;
    const t = window.setTimeout(() => setWanted(null), 2500);
    return () => window.clearTimeout(t);
  }, [wanted]);
  const showPause = wanted ?? sounding;
  const controls = source.controls;
  const transport = !!controls && (controls.play || controls.next || controls.prev);

  const above = duckedByLabel ?? "the deck above";
  const aboveShort = duckedByName ?? above;
  // each wording from the longest to the shortest; Fit shows the first that fits
  const say = (f: (who: string) => string) => [f(above), f(aboveShort), ...(duckedByNumber ? [f(duckedByNumber)] : [])];
  // a music app that uses the speakers its own way (FL Studio on ASIO4ALL, a player in exclusive mode)
  const out = source.output ?? null;
  const unmetered = !!out && !out.metered; // Windows can't see what it plays: no meter, no volume bar
  const words = out ? outputWords(out, display.name, source.playing) : null;
  const tip = out ? tipWords(out.tip) : null;
  let detail: React.ReactNode;
  let detailTitle: string | undefined;
  if (hold === "paused") {
    detail = (
      <span className="flex min-w-0 items-center gap-1 text-duck">
        <Pause className="size-3 flex-none fill-current" />
        <Fit options={say((w) => `Paused for ${w}`)} />
      </span>
    );
    detailTitle = duckedByHolds
      ? `Paused while ${above} has the speakers. It plays again when you leave ${above}'s window.`
      : out
        ? `Paused while ${above} plays, so the speakers are free for it. It plays again when you go back to its window.`
        : `Paused while ${above} plays. It plays again, fading back in, when that stops.`;
  } else if (hold === "muted") {
    detail = (
      <span className="flex min-w-0 items-center gap-1 text-duck">
        <VolumeX className="size-3 flex-none" />
        <Fit options={say((w) => `Muted for ${w}`)} />
      </span>
    );
    detailTitle = duckedByHolds
      ? `This one can't be paused, so it is muted while ${above} has the speakers, and comes back when you leave ${above}'s window.`
      : "This one can't be paused, so it is muted instead, and comes back when the deck above stops.";
  } else if (hold === "fading") {
    detail = <Fit className="text-duck" options={say((w) => `Pausing for ${w}…`)} />;
  } else if (source.ducked) {
    detail = <Fit className="text-duck/90" options={[`Waits while ${above} plays`, ...say((w) => `Waits for ${w}`).slice(1)]} />;
  } else if (words) {
    detail = <Fit options={words.lines} />;
    detailTitle = words.title;
  } else if (display.detail) {
    detail = <Hang text={display.detail} />;
  } else if (source.type === "app" && source.browser) {
    detail = "All its tabs share this deck";
  } else if (display.where) {
    detail = source.playing ? `Playing ${display.where}` : `Quiet ${display.where}`;
  } else {
    detail = source.playing ? "Playing" : "Quiet for now";
  }

  const status =
    hold === "paused"
      ? ", paused"
      : hold === "muted"
        ? ", muted"
        : out?.holding
          ? out.front
            ? ", has the speakers"
            : ", has the speakers in the background"
          : source.playing
            ? ", playing"
            : "";
  const label = `Deck ${index + 1}: ${display.name}${display.kind ? `, ${display.kind}` : ""}${status}${spot === "on" ? ", in the spotlight" : ""}`;

  // a tap anywhere on the deck but its buttons and its volume bar
  const onClick = (e: React.MouseEvent) => {
    if (e.button !== 0 || (e.target as Element).closest("button, input, a, .vol-num")) return;
    onTap();
  };
  const onKeyDown = (e: React.KeyboardEvent<HTMLDivElement>) => {
    if (e.key === "Enter" && !isDragging && e.target === e.currentTarget && !e.repeat) {
      e.preventDefault();
      onTap();
      return;
    }
    listeners?.onKeyDown?.(e); // Space picks the deck up, as before
  };
  const onContextMenu = (e: React.MouseEvent<HTMLDivElement>) => {
    if ((e.target as Element).closest("input")) return; // the volume bar keeps its own
    e.preventDefault();
    const r = e.currentTarget.getBoundingClientRect();
    const inside = e.clientX > r.left && e.clientX < r.right && e.clientY > r.top && e.clientY < r.bottom;
    // the keyboard's menu key: the menu opens on the deck, by its name
    if (inside && e.clientX + e.clientY > 0) onMenu(e.clientX, e.clientY, false);
    else onMenu(r.left + 62, r.top + 26, true);
  };
  const press = (action: TransportAction) => {
    if (action === "play") setWanted(true);
    else if (action === "pause") setWanted(false);
    onTransport(action);
  };

  const canLevel = source.type === "app" || source.levelSupported !== false;
  const volume = source.volume ?? 1;
  // a tab's own volume; new tabs of its site start at the last one set
  const volumeName = source.type === "site" ? `${display.name} tab volume` : `${display.name} volume`;
  const volumeTitle = canLevel ? `${volumeName}: ${Math.round(volume * 100)}%` : "Update the browser connector to set a volume for each tab";

  return (
    <div
      ref={setNodeRef}
      style={style}
      data-key={source.key}
      data-tone={tone}
      data-dragging={isDragging}
      data-lifted={lifted || undefined}
      data-spot={spot}
      data-transport={transport || undefined}
      className="unit animate-in fade-in slide-in-from-top-1 duration-300"
      {...attributes}
      {...listeners}
      onKeyDown={onKeyDown}
      onClick={onClick}
      onContextMenu={onContextMenu}
      aria-pressed={spot === "on"}
      aria-label={label}
    >
      <div className="flex min-w-0 items-center gap-[10px]">
        {/* the number sits on the edge and the tile on the text column: 16 + 14 - 4 + 10 = 36 */}
        <span className="rank -mr-1" aria-hidden="true">
          <span className="num">{String(index + 1).padStart(2, "0")}</span>
          <GripVertical className="grip size-3.5" />
        </span>

        <SourceIcon display={display} tone={tone} />

        <div className="relative min-w-0 flex-1">
          <div className="name-line flex min-w-0 items-center">
            {/* the name comes first; badges that don't fit beside it step aside whole */}
            <span className={cn("name max-w-full flex-none truncate", opensWithQuote(display.name) && "has-hang")}>
              <Hang text={display.name} />
            </span>
            <span className="tags">
              {display.kind && <span className="kind">{display.kind}</span>}
              {display.extraTabs > 0 && <span className="flex-none text-xs font-semibold text-ink/45">+{display.extraTabs}</span>}
              {source.isNew && <span className="pill pill-new">New</span>}
              {source.exempt && <span className="pill pill-bypass">Bypass</span>}
              {source.shortSounds && !source.exempt && (
                <span className="pill pill-bypass" title="Only short sounds, like chess moves or pings: what plays below gets quieter while one sounds, and is never paused for it. Right-click to change.">
                  Short sounds
                </span>
              )}
            </span>
          </div>
          <div className={cn("detail mt-0.5 truncate", opensWithQuote(display.detail) && !source.ducked && !hold && !out && "has-hang")} title={detailTitle}>
            {detail}
          </div>
          {/* the player's own buttons, over the end of the name line while the deck is hovered */}
          {transport && controls && (
            <span className="transport" {...keepOut}>
              <button className="tp-btn" disabled={!controls.prev} onClick={() => press("prev")} aria-label={`Previous, in ${display.name}`}>
                <SkipBack className="size-3 fill-current" strokeWidth={2.4} />
              </button>
              <button
                className="tp-btn tp-main"
                disabled={!controls.play}
                onClick={() => press(showPause ? "pause" : "play")}
                aria-label={showPause ? `Pause ${display.name}` : `Play ${display.name}`}
              >
                <Play className="tp-ico size-3.5 fill-current" data-on={!showPause} strokeWidth={2.4} />
                <Pause className="tp-ico size-3.5 fill-current" data-on={showPause} strokeWidth={2.4} />
              </button>
              <button className="tp-btn" disabled={!controls.next} onClick={() => press("next")} aria-label={`Next, in ${display.name}`}>
                <SkipForward className="size-3 fill-current" strokeWidth={2.4} />
              </button>
            </span>
          )}
        </div>

        {/* no meter where Windows can't see the sound: the slot is just wide enough for the jump button, and the name gets the rest */}
        <div className={cn("relative flex h-9 flex-none items-center justify-end", unmetered ? "w-6" : "w-[52px]")}>
          <span className="meter-slot flex items-center transition-opacity duration-150">
            {hold === "paused" ? (
              <Pause className="size-4 fill-current text-duck/70" />
            ) : hold === "muted" ? (
              <VolumeX className="size-4 text-duck/70" />
            ) : unmetered ? (
              out?.holding && <Volume2 className="holding size-4" data-front={out.front} />
            ) : (
              <Meter values={history} tone={tone} />
            )}
          </span>
          <span className="actions">
            <button className="mini-btn" {...keepOut} onClick={onFocus} title="Jump to it" aria-label={`Jump to ${display.name}`}>
              <ArrowUpRight className="size-3.5" />
            </button>
          </span>
        </div>
      </div>

      {/* a music app can't be turned down (Windows can't see its sound): no volume bar */}
      {!unmetered && (
        <VolumeSlider
          value={volume}
          onChange={onVolume}
          label={volumeName}
          title={volumeTitle}
          disabled={!canLevel}
          size="sm"
          readout
          className="unit-vol"
        />
      )}
      {/* the one thing left to do, in words first, on the name's column */}
      {tip && (
        <p className="unit-tip" title={tip.title}>
          <span className="tip-lead">{tip.lead}</span> {tip.text}
        </p>
      )}
    </div>
  );
}
