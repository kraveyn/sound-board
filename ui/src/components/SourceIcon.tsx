import {
  AppWindow,
  Clapperboard,
  Gamepad2,
  Globe,
  MessageCircle,
  Mic,
  Music2,
  Phone,
  Play,
  Podcast,
  Radio,
  SlidersVertical,
  Tv,
  type LucideIcon,
} from "lucide-react";
import { useState } from "react";
import type { Display } from "@/lib/naming";

export type Tone = "lead" | "live" | "duck" | "idle";

export function glyphFor(d: Display): LucideIcon {
  switch (d.kind) {
    case "Reel":
    case "Short":
    case "Story":
      return Clapperboard;
    case "Video":
      return Play;
    case "Show":
      return Tv;
    case "Live":
      return Radio;
    case "Call":
      return Phone;
    case "Voice":
      return Mic;
    case "Podcast":
      return Podcast;
    case "Music":
      return Music2;
    default:
      break;
  }
  switch (d.family) {
    case "music":
      return Music2;
    case "video":
      return Play;
    case "social":
      return Clapperboard;
    case "call":
      return Phone;
    case "chat":
      return MessageCircle;
    case "game":
      return Gamepad2;
    case "studio":
      return SlidersVertical;
    case "web":
      return Globe;
    default:
      return AppWindow;
  }
}

/** The app icon or site favicon, with a small status light in the corner. */
export function SourceIcon({ display, tone }: { display: Display; tone: Tone }) {
  const [failed, setFailed] = useState<string | null>(null);
  const Glyph = glyphFor(display);
  const src = display.icon && display.icon !== failed ? display.icon : null;
  return (
    <span className="tile" data-family={src ? undefined : display.family}>
      {src ? (
        <img src={src} alt="" draggable={false} referrerPolicy="no-referrer" onError={() => setFailed(src)} />
      ) : (
        <Glyph className="size-4" strokeWidth={1.8} />
      )}
      <span className="dot" data-tone={tone} />
    </span>
  );
}
