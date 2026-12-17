import { ArrowUpRight, Bell, Check, CirclePause, ShieldCheck, Spotlight } from "lucide-react";
import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { cn } from "@/lib/utils";

export interface DeckMenuProps {
  name: string;
  /** this deck is in the spotlight; others: how many more are */
  spotlit: boolean;
  others: number;
  bypass: boolean;
  /** only short sounds (chess moves, pings): they dip what is below instead of pausing it, for its whole site or app */
  shortSounds: boolean;
  /** a music app Sound Board can pause (only then is this shown): whether it may, for what is on screen */
  studioPause?: boolean;
  onSpotlight: () => void;
  onBypass: () => void;
  onShortSounds: () => void;
  onStudioPause?: () => void;
  onJump: () => void;
}

/** A deck's menu: the spotlight, Bypass, short sounds, pausing a music app, and jumping to it. Also drawn once, unseen, while the widget warms up. */
export function DeckMenuPanel(props: DeckMenuProps & { className?: string; style?: React.CSSProperties }) {
  const { name, spotlit, others, bypass, shortSounds, studioPause, onSpotlight, onBypass, onShortSounds, onStudioPause, onJump, className, style } = props;
  const item = "deck-item flex w-full items-center gap-2.5 rounded-sm px-2.5 text-left text-md text-ink/85 hover:bg-ink/[0.08] hover:text-ink focus-visible:bg-ink/[0.08]";
  return (
    <div role="menu" aria-label={name} tabIndex={-1} style={style} className={cn("menu deck-menu w-[236px] rounded-md p-1 outline-none", className)}>
      <button role="menuitemcheckbox" aria-checked={spotlit} className={cn(item, "h-[42px]")} onClick={onSpotlight}>
        <Spotlight className="size-[15px] flex-none opacity-75" />
        <span className="min-w-0 flex-1">
          <span className="block truncate">{spotlit ? (others > 0 ? "Out of the spotlight" : "End the spotlight") : "Spotlight"}</span>
          <span className="block truncate text-xs font-medium text-ink/45">
            {spotlit ? (others > 0 ? "The others stay in it" : "Everything plays as usual") : "Only this plays, the rest waits"}
          </span>
        </span>
        {spotlit && <Check className="size-[15px] flex-none text-ink/70" />}
      </button>
      <button role="menuitemcheckbox" aria-checked={bypass} className={cn(item, "h-[42px]")} onClick={onBypass}>
        <ShieldCheck className="size-[15px] flex-none opacity-75" />
        <span className="min-w-0 flex-1">
          <span className="block truncate">Bypass</span>
          <span className="block truncate text-xs font-medium text-ink/45">Plays along, never paused</span>
        </span>
        {bypass && <Check className="size-[15px] flex-none text-ink/70" />}
      </button>
      <button role="menuitemcheckbox" aria-checked={shortSounds} className={cn(item, "h-[42px]")} onClick={onShortSounds}>
        <Bell className="size-[15px] flex-none opacity-75" />
        <span className="min-w-0 flex-1">
          <span className="block truncate">Short sounds</span>
          <span className="block truncate text-xs font-medium text-ink/45">Chess moves, pings</span>
        </span>
        {shortSounds && <Check className="size-[15px] flex-none text-ink/70" />}
      </button>
      {studioPause !== undefined && (
        <button role="menuitemcheckbox" aria-checked={studioPause} className={cn(item, "h-[42px]")} onClick={onStudioPause}>
          <CirclePause className="size-[15px] flex-none opacity-75" />
          <span className="min-w-0 flex-1">
            <span className="block truncate">Let Sound Board pause it</span>
            <span className="block truncate text-xs font-medium text-ink/45">{studioPause ? "For what is on screen" : "It keeps the speakers"}</span>
          </span>
          {studioPause && <Check className="size-[15px] flex-none text-ink/70" />}
        </button>
      )}
      <div className="my-1 h-px bg-ink/10" />
      <button role="menuitem" className={cn(item, "h-8")} onClick={onJump}>
        <ArrowUpRight className="size-[15px] flex-none opacity-75" />
        <span className="truncate">Jump to it</span>
      </button>
    </div>
  );
}

interface Props extends DeckMenuProps {
  x: number;
  y: number;
  keyboard: boolean; // opened from the keyboard: the first item takes the focus
  onClose: (refocus: boolean) => void;
}

/** The deck's menu where it was asked for, kept inside the widget. Closes on a click elsewhere, Escape, or a pick. */
export function DeckMenu({ x, y, keyboard, onClose, ...panel }: Props) {
  const box = useRef<HTMLDivElement>(null);
  const [at, setAt] = useState<{ left: number; top: number; origin: string } | null>(null);

  useLayoutEffect(() => {
    const el = box.current;
    if (!el) return;
    const r = el.getBoundingClientRect();
    // inside the widget (the window, on Windows; its frame, in the preview)
    const w = (document.querySelector("[data-widget]") ?? document.querySelector(".shell"))?.getBoundingClientRect() ?? new DOMRect(0, 0, window.innerWidth, window.innerHeight);
    const pad = 6;
    const right = x + r.width > w.right - pad;
    const below = y + r.height <= w.bottom - pad;
    setAt({
      left: Math.max(w.left + pad, right ? w.right - pad - r.width : x),
      top: below ? y : Math.max(w.top + pad, y - r.height),
      origin: `${right ? "right" : "left"} ${below ? "top" : "bottom"}`,
    });
  }, [x, y]);

  const ready = at !== null;
  useEffect(() => {
    if (!ready) return;
    if (keyboard) box.current?.querySelector<HTMLElement>("[role^=menuitem]")?.focus();
    else box.current?.querySelector<HTMLElement>("[role=menu]")?.focus({ preventScroll: true });
  }, [ready, keyboard]);

  useEffect(() => {
    const items = () => [...(box.current?.querySelectorAll<HTMLElement>("[role^=menuitem]") ?? [])];
    const onDown = (e: PointerEvent) => {
      if (!box.current?.contains(e.target as Node)) onClose(false);
    };
    const onKey = (e: KeyboardEvent) => {
      const list = items();
      const i = list.indexOf(document.activeElement as HTMLElement);
      if (e.key === "Escape" || e.key === "Tab") {
        e.preventDefault();
        onClose(true);
      } else if (e.key === "ArrowDown" || e.key === "ArrowUp") {
        e.preventDefault();
        const step = e.key === "ArrowDown" ? 1 : -1;
        list[(i < 0 ? (step > 0 ? 0 : list.length - 1) : i + step + list.length) % list.length]?.focus();
      } else if (e.key === "Home" || e.key === "End") {
        e.preventDefault();
        list[e.key === "Home" ? 0 : list.length - 1]?.focus();
      }
    };
    const away = () => onClose(false);
    document.addEventListener("pointerdown", onDown, true);
    document.addEventListener("keydown", onKey, true);
    document.addEventListener("scroll", away, true);
    window.addEventListener("blur", away);
    window.addEventListener("resize", away);
    return () => {
      document.removeEventListener("pointerdown", onDown, true);
      document.removeEventListener("keydown", onKey, true);
      document.removeEventListener("scroll", away, true);
      window.removeEventListener("blur", away);
      window.removeEventListener("resize", away);
    };
  }, [onClose]);

  const pick = (fn: () => void) => () => {
    fn();
    onClose(true);
  };

  return createPortal(
    <div
      ref={box}
      className="fixed z-[60]"
      style={at ? { left: at.left, top: at.top } : { left: x, top: y, visibility: "hidden" }}
      onContextMenu={(e) => e.preventDefault()}
    >
      {at && (
        <DeckMenuPanel
          {...panel}
          onSpotlight={pick(panel.onSpotlight)}
          onBypass={pick(panel.onBypass)}
          onShortSounds={pick(panel.onShortSounds)}
          onStudioPause={panel.onStudioPause && pick(panel.onStudioPause)}
          onJump={pick(panel.onJump)}
          className="animate-in fade-in zoom-in-95 duration-150"
          style={{ transformOrigin: at.origin }}
        />
      )}
      {!at && <DeckMenuPanel {...panel} />}
    </div>,
    document.body,
  );
}
