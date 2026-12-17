import { CircleX } from "lucide-react";
import { useEffect, useRef } from "react";
import { useBarSize } from "@/lib/barSize";
import { bridge, isHost } from "@/lib/bridge";
import { Logo } from "./Logo";

const HOVER_MS = 260; // how long the pointer rests on the bar before it opens
const DRAG_PX = 4; // a press that moves this far drags the bar instead

interface Props {
  tone: "live" | "hold" | "idle" | "off" | "listen" | "spot";
  /** the logos of what is in the spotlight, after the name, in place of the light; and who they are, for the label */
  spot?: React.ReactNode;
  spotLabel?: string;
}

/**
 * What the widget folds up into when another app is clicked: its own title, "Sound Board", drawn exactly as the
 * title bar draws it and left where it was, as a small bar in front of every app. Resting the pointer on it opens
 * the widget from there; a click opens it and gives it the focus; dragging moves it, and where the widget opens.
 */
export function Chip({ tone, spot, spotLabel }: Props) {
  const title = useRef<HTMLSpanElement>(null);
  const timer = useRef<number | undefined>(undefined);
  const press = useRef<{ x: number; y: number } | null>(null);
  const moved = useRef(false); // dragged since the pointer came in: no opening on hover until it leaves
  useBarSize(title);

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
    <div className="chip">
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
        aria-label={spotLabel ? `Open Sound Board. ${spotLabel}` : "Open Sound Board"}
        onKeyDown={(e) => {
          if (e.key === "Enter" || e.key === " ") {
            e.preventDefault();
            bridge.send({ type: "expand", hover: false });
          }
        }}
      >
        {/* the same title as the title bar's, to the pixel: when the widget opens, the title stays where it is */}
        <span ref={title} className="bar-title">
          <span className="chip-mark dim-off relative flex-none">
            <Logo className="size-4" />
            {!spot && <span className="chip-dot" data-tone={tone} />}
          </span>
          <span className="bar-name dim-off">Sound Board</span>
          {spot}
        </span>
      </div>
      {/* off the screen, into the tray: it keeps working, and its tray icon brings it back. Resting on it doesn't open
          the widget (leaving the bar's body stops its timer). */}
      <button
        className="bar-close"
        aria-label="Hide to the tray"
        title="Hide to the tray. It keeps working, and its tray icon brings it back."
        onMouseDown={(e) => e.stopPropagation()}
        onClick={() => bridge.send({ type: "hide" })}
      >
        <CircleX className="size-[14px]" strokeWidth={1.9} />
      </button>
    </div>
  );
}
