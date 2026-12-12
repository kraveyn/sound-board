import { Volume, Volume1, Volume2, VolumeX } from "lucide-react";
import type { MasterVolume } from "@/lib/types";
import { VolumeSlider } from "./VolumeSlider";

interface Props {
  master: MasterVolume | null | undefined;
  onVolume: (value: number) => void;
  onMute: (muted: boolean) => void;
}

function Icon({ volume, muted }: { volume: number; muted: boolean }) {
  const cls = "size-[15px]";
  if (muted) return <VolumeX className={cls} />;
  if (volume <= 0.005) return <Volume className={cls} />;
  if (volume < 0.5) return <Volume1 className={cls} />;
  return <Volume2 className={cls} />;
}

/** One bar for everything: Windows' own output volume, the same one as the taskbar's speaker. */
export function MasterBar({ master, onVolume, onMute }: Props) {
  const available = !!master;
  const volume = master?.volume ?? 0;
  const muted = master?.muted ?? false;
  const pct = Math.round(volume * 100);
  return (
    <div className="master flex flex-none items-center gap-2.5 px-4 pb-3" data-muted={muted || undefined}>
      <button
        className="icon-btn -ml-1.5 flex-none"
        disabled={!available}
        aria-pressed={muted}
        aria-label={muted ? "Unmute all sound" : "Mute all sound"}
        title={available ? (muted ? "All sound is muted. Click to unmute." : "Mute all sound") : "No speakers or headphones found"}
        onClick={() => onMute(!muted)}
      >
        <Icon volume={volume} muted={muted} />
      </button>
      <VolumeSlider
        value={volume}
        onChange={onVolume}
        label="All sound"
        title={available ? `All sound (Windows volume): ${pct}%` : "No speakers or headphones found"}
        disabled={!available}
        readout
        className="flex-1"
      />
    </div>
  );
}
