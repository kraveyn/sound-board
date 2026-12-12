import { EllipsisVertical, Pin, X, type LucideIcon } from "lucide-react";
import { Fragment, useEffect, useRef, useState } from "react";
import { bridge, isHost } from "@/lib/bridge";
import { cn } from "@/lib/utils";
import { Logo } from "./Logo";

export interface MenuItem {
  label: string;
  icon: LucideIcon;
  onSelect: () => void;
  tone?: "danger";
  divider?: boolean;
}

interface Props {
  pinned: boolean;
  onPin: () => void;
  onHide: () => void;
  menu: MenuItem[];
  note?: string; // a quiet line at the foot of the menu, such as the version
}

export function TitleBar({ pinned, onPin, onHide, menu, note }: Props) {
  const [open, setOpen] = useState(false);
  const menuRef = useRef<HTMLDivElement>(null);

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
    <header onMouseDown={startDrag} className="relative z-30 flex h-10 flex-none items-center gap-2 pl-3.5 pr-1.5">
      <Logo className="dim-off size-4 flex-none" />
      <span className="dim-off font-display text-[12.5px] font-semibold tracking-[-0.005em] text-ink/90">Sound Board</span>

      <div className="ml-auto flex items-center gap-0.5">
        <button
          className="icon-btn"
          data-on={pinned}
          aria-pressed={pinned}
          aria-label="Keep open"
          title={
            pinned
              ? "Kept open: it stays full size when you click another app. Click to let it shrink to its chip again."
              : "Keep open: stay full size when you click another app"
          }
          onClick={onPin}
        >
          <Pin className={cn("size-[15px] transition-transform", pinned && "-rotate-45 fill-current")} />
        </button>

        <div ref={menuRef} className="relative" data-no-drag>
          <button className="icon-btn" aria-haspopup="menu" aria-expanded={open} aria-label="More" title="More" onClick={() => setOpen((o) => !o)}>
            <EllipsisVertical className="size-4" />
          </button>
          {open && (
            <div role="menu" className="menu absolute right-0 top-[34px] w-[212px] rounded-[10px] p-1 animate-in fade-in zoom-in-95 slide-in-from-top-1 duration-150">
              {menu.map((m) => (
                <Fragment key={m.label}>
                  {m.divider && <div className="mx-2 my-1 h-px bg-ink/10" />}
                  <button
                    role="menuitem"
                    onClick={() => {
                      setOpen(false);
                      m.onSelect();
                    }}
                    className={cn(
                      "flex h-8 w-full items-center gap-2.5 rounded-[7px] px-2.5 text-left text-[12.5px] text-ink/85 hover:bg-ink/[0.08] hover:text-ink",
                      m.tone === "danger" && "hover:bg-[rgb(255_99_88/0.14)] hover:text-[rgb(255_160_150)]",
                    )}
                  >
                    <m.icon className="size-[15px] opacity-75" />
                    {m.label}
                  </button>
                </Fragment>
              ))}
              {note && <div className="mt-1 border-t border-ink/10 px-2.5 pb-1 pt-2 text-[11px] tabular-nums text-ink/35">{note}</div>}
            </div>
          )}
        </div>

        <button className="icon-btn" aria-label="Hide to tray" title="Hide to tray (it keeps working)" onClick={onHide}>
          <X className="size-4" />
        </button>
      </div>
    </header>
  );
}
