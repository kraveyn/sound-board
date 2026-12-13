import { X } from "lucide-react";
import { useEffect, useRef } from "react";
import { bridge, isHost } from "@/lib/bridge";
import { Logo } from "./Logo";

const HOVER_MS = 260; // how long the pointer rests on the chip before it opens
const DRAG_PX = 4; // a press that moves this far drags the chip instead

interface Props {
  tone: "live" | "hold" | "idle" | "off" | "listen";
  off: boolean;
}

/**
 * What the widget shrinks to when another app is clicked: a small, faded "Sound Board" chip that stays on
 * screen. Resting the pointer on it opens the widget again; a click opens it and gives it focus; dragging
 * moves it; the ⓧ tucks it away into the tray (it keeps working there).
 */
export function Chip({ tone, off }: Props) {
  const timer = useRef<number | undefined>(undefined);
  const press = useRef<{ x: number; y: number } | null>(null);
  const moved = useRef(false); // dragged since the pointer came in: no opening on hover until it leaves

  useEffect(() => () => window.clearTimeout(timer.current), []);

  const cancel = () => {
    window.clearTimeout(timer.current);
    timer.current = undefined;
  };

  const arm = () => {
    if (moved.current || press.current || timer.current !== undefined) return;
    timer.current = window.setTimeout(() => {
      timer.current = undefined;
      bridge.send({ type: "expand", hover: true });
    }, HOVER_MS);
  };

  return (
    <div className="chip" data-off={off || undefined}>
      <div
        className="chip-body"
        onMouseEnter={arm}
        onMouseMove={(e) => {
          const p = press.current;
          if (p && (Math.abs(e.clientX - p.x) > DRAG_PX || Math.abs(e.clientY - p.y) > DRAG_PX)) {
            press.current = null;
            moved.current = true;
            cancel();
            if (isHost) bridge.send({ type: "drag" });
            return;
          }
          arm();
        }}
        onMouseLeave={() => {
          cancel();
          press.current = null;
          moved.current = false;
        }}
        onMouseDown={(e) => {
          if (e.button !== 0) return;
          e.preventDefault();
          cancel();
          press.current = { x: e.clientX, y: e.clientY };
        }}
        onMouseUp={(e) => {
          if (e.button !== 0 || !press.current) return;
          press.current = null;
          bridge.send({ type: "expand", hover: false });
        }}
        role="button"
        tabIndex={0}
        aria-label="Open Sound Board"
        title="Sound Board: rest the pointer here to open it"
        onKeyDown={(e) => {
          if (e.key === "Enter" || e.key === " ") {
            e.preventDefault();
            bridge.send({ type: "expand", hover: false });
          }
        }}
      >
        {/* the mark and its light overlap, so they fade as one when Sound Board is off */}
        <span className="chip-mark relative flex-none">
          <Logo className="size-[15px]" />
          <span className="chip-dot" data-tone={tone} />
        </span>
        <span className="chip-name">Sound Board</span>
      </div>
      <button
        className="chip-close"
        aria-label="Hide Sound Board (it keeps working in the tray)"
        title="Hide (it keeps working in the tray)"
        onMouseEnter={cancel}
        onClick={() => bridge.send({ type: "hide" })}
      >
        <X className="size-2.5" strokeWidth={3} />
      </button>
    </div>
  );
}
