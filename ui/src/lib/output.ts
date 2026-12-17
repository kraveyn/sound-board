// The words a music app's deck gets for how it uses the speakers (FL Studio on ASIO4ALL, a player in exclusive mode, a
// studio on its sound card's own driver). Each line is offered from the longest wording to the shortest, for Fit to
// pick the first that fits; only the last is ever cut off.
import type { Output, Source } from "./types";

export interface OutputWords {
  /** the deck's second line, longest first */
  lines: string[];
  /** the tooltip: what it means, in full */
  title: string;
}

/** True when the deck has the speakers to itself right now. */
export const holds = (s: Source) => !!s.output?.holding;

/** True when it has them while its window isn't the one in use. */
export const holdsBehind = (s: Source) => !!s.output?.holding && !s.output.front;

/** True when Sound Board may pause it (it can, and the person lets it). */
export const pausable = (o: Output) => o.canPause && o.pauseAllowed;

/**
 * What the second line says when nothing is being done to the deck (not paused, muted or waiting): the speakers, and
 * the driver after them while there is room for it. `name` is the deck's name, for the tooltip.
 */
export function outputWords(o: Output, name: string, playing: boolean): OutputWords {
  const driver = o.driver ? ` · ${o.driver}` : "";
  const unless = "Turn on “Let Sound Board pause it” in its menu to change that.";

  if (o.holding && o.front) {
    return {
      lines: [`Has the speakers${driver}`, "Has the speakers"],
      title: `${name} has the speakers to itself while its window is in front. Everything else waits, and plays again when you leave it.`,
    };
  }
  if (o.holding) {
    return {
      lines: ["Has the speakers in the background", "Still has the speakers", "In the background"],
      title: pausable(o)
        ? `${name} still has the speakers while you use other windows. Sound Board pauses it when something on screen starts to play, and plays it again when you go back to its window.`
        : o.canPause
          ? `${name} still has the speakers while you use other windows, so nothing else can be heard. ${unless}`
          : `${name} still has the speakers while you use other windows, so nothing else can be heard until it lets go.`,
    };
  }
  if (o.mode === "interface") {
    return {
      lines: o.driver ? [`Plays through ${o.driver}`, "Plays through its own driver"] : ["Plays through its own driver"],
      title: `${name} plays through its own sound card driver. Sound Board can't turn it down or pause it, and it doesn't stop anything else from playing.`,
    };
  }
  // loaded, but not using the speakers just now (or an ordinary shared one): the driver is what there is to say
  const first = playing ? "Playing" : "Quiet for now";
  return {
    lines: [`${first}${driver}`, first],
    title: o.mode === "shared" ? `${name} plays through Windows' mixer, like any other app.` : `${name} isn't using the speakers right now.`,
  };
}

export interface TipWords {
  /** says it needs doing, in words: the lead of the line */
  lead: string;
  text: string;
  title: string;
}

/** The one thing left to do, if any, for the deck's tip. */
export function tipWords(tip: Output["tip"]): TipWords | null {
  switch (tip) {
    case "autoClose":
      return {
        lead: "Needed once:",
        text: "turn on Auto close in its audio settings",
        title: "FL Studio: Options, Audio settings, Auto close. Then it lets go of the speakers when you leave its window, and everything else plays as usual.",
      };
    case "updateAsio4all":
      return {
        lead: "Needed once:",
        text: "update ASIO4ALL to 2.20 or newer so Sound Board can pause it",
        title: "From version 2.20 ASIO4ALL can be paused, which is how Sound Board hands the speakers to what is on screen.",
      };
    default:
      return null;
  }
}
