import { EllipsisVertical, Minus, Pin, type LucideIcon } from "lucide-react";
import { Fragment, useEffect, useRef, useState } from "react";
import { useBarSize } from "@/lib/barSize";
import { bridge, isHost } from "@/lib/bridge";
import { cn } from "@/lib/utils";
import { Logo } from "./Logo";

export interface MenuItem {
  label: string;
  icon: LucideIcon;
  onSelect: () => void;
  tone?: "danger";
  divider?: boolean;
  /** a light after the label, and on the menu's button: something here needs a look. The words say what ("an update is ready"). */
  lamp?: string;
}

interface Props {
  pinned: boolean;
  onPin: () => void;
  onMinimize: () => void;
  menu: MenuItem[];
  note?: string; // a quiet line at the foot of the menu, such as the version
  spot?: React.ReactNode; // the logos of what is in the spotlight, after the name
}

export function TitleBar({ pinned, onPin, onMinimize, menu, note, spot }: Props) {
  const [open, setOpen] = useState(false);
  const menuRef = useRef<HTMLDivElement>(null);
  const title = useRef<HTMLSpanElement>(null);
  const flagged = menu.find((m) => m.lamp)?.lamp; // what the light on the button means, if there is one
  useBarSize(title); // the window folds up around this title, so it knows the bar's size before it ever folds

  useEffect(() => {
    if (!open) return;
    const onDown = (e: PointerEvent) => {
      if (!menuRef.current?.contains(e.target as Node)) setOpen(false);
    };
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") setOpen(false);
    };
    const onBlur = () => setOpen(false); // another app was clicked
    document.addEventListener("pointerdown", onDown);
    document.addEventListener("keydown", onKey);
    window.addEventListener("blur", onBlur);
    return () => {
      document.removeEventListener("pointerdown", onDown);
      document.removeEventListener("keydown", onKey);
      window.removeEventListener("blur", onBlur);
    };
  }, [open]);

  // The whole bar moves the window, except its buttons.
  const startDrag = (e: React.MouseEvent) => {
    if (e.button !== 0 || !isHost) return;
    if ((e.target as HTMLElement).closest("button,[data-no-drag]")) return;
    e.preventDefault();
    bridge.send({ type: "drag" });
  };

  return (
    <header onMouseDown={startDrag} className="relative z-30 flex h-10 flex-none items-center gap-1 pl-4 pr-2.5">
      {/* the bar the widget folds up into is this title: the same mark and name, in the same place (see Chip) */}
      <span ref={title} className="bar-title">
        <Logo className="dim-off size-4 flex-none" />
        <span className="bar-name dim-off">Sound Board</span>
        {spot}
      </span>

      <div className="title-tools ml-auto flex flex-none items-center gap-0.5">
        <button
          className="icon-btn"
          data-on={pinned}
          aria-pressed={pinned}
          aria-label="Keep open"
          title={
            pinned
              ? "Kept open: it stays open when you click another app. Click to let it fold into its bar again."
              : "Keep open: stay open when you click another app"
          }
          onClick={onPin}
        >
          <Pin className={cn("size-[15px] transition-transform", pinned && "-rotate-45 fill-current")} />
        </button>

        <div ref={menuRef} className="relative" data-no-drag>
          <button
            className="icon-btn relative"
            aria-haspopup="menu"
            aria-expanded={open}
            aria-label={flagged ? `More: ${flagged}` : "More"}
            title={flagged ? `More (${flagged})` : "More"}
            onClick={() => setOpen((o) => !o)}
          >
            <EllipsisVertical className="size-4" />
            {flagged && <span className="lamp absolute right-1 top-1 border border-[hsl(var(--rim))]" data-tone="signal" aria-hidden="true" />}
          </button>
          {open && (
            <MenuPanel
              menu={menu}
              note={note}
              onPick={(m) => {
                setOpen(false);
                m.onSelect();
              }}
            />
          )}
        </div>

        <button className="icon-btn" aria-label="Minimize" title="Minimize to its bar (it keeps working)" onClick={onMinimize}>
          <Minus className="size-4" />
        </button>
      </div>
    </header>
  );
}

/** The "more" menu. Also drawn once, unseen, while the widget warms up (see Warmup). */
export function MenuPanel({ menu, note, onPick }: { menu: MenuItem[]; note?: string; onPick: (m: MenuItem) => void }) {
  return (
    <div role="menu" className="menu absolute right-0 top-[34px] w-[212px] rounded-md p-1 animate-in fade-in zoom-in-95 slide-in-from-top-1 duration-150">
      {menu.map((m) => (
        <Fragment key={m.label}>
          {m.divider && <div className="my-1 h-px bg-ink/10" />}
          <button
            role="menuitem"
            onClick={() => onPick(m)}
            className={cn(
              "flex h-8 w-full items-center gap-2.5 rounded-sm px-2.5 text-left text-md text-ink/85 hover:bg-ink/[0.08] hover:text-ink",
              m.tone === "danger" && "hover:bg-danger/[0.14] hover:text-[hsl(var(--danger-text))]",
            )}
          >
            <m.icon className="size-[15px] flex-none opacity-75" />
            <span className="truncate">{m.label}</span>
            {m.lamp && <span className="lamp ml-auto flex-none" data-tone="signal" aria-hidden="true" />}
          </button>
        </Fragment>
      ))}
      {note && <div className="mt-1 border-t border-ink/10 px-2.5 pb-1 pt-2 text-xs font-medium tabular-nums text-ink/40">{note}</div>}
    </div>
  );
}