// The words and small rules for Check for updates (the sheet is components/UpdateSheet.tsx).
import { useCallback, useState } from "react";
import { isHost } from "./bridge";
import type { UpdateState } from "./types";
import { clamp } from "./utils";

/** Whole percent, for the download. */
export const percent = (p: number) => Math.round(clamp(Number.isFinite(p) ? p : 0, 0, 1) * 100);

/** The menu's words: what a click opens. An update that is ready says so, with its version. */
export function menuLabel(u: UpdateState): string {
  switch (u.status) {
    case "checking":
      return "Checking for updates…";
    case "available":
      return u.latest ? `Update to ${u.latest}…` : "Update available…";
    case "downloading":
      return "Downloading update…";
    case "installing":
      return "Installing update…";
    default:
      return "Check for updates…";
  }
}

export type Tone = "signal" | "live" | "quiet" | "danger";

export interface Outcome {
  tone: Tone;
  /** what happened, in a few words: leads the line */
  lead: string;
  body: string;
  /** "Check again" makes sense: it may well work next time */
  again: boolean;
}

// Why a check or an install didn't finish, in the words the person needs: what happened to their copy, and whether
// to try again. Anything that says the update isn't the real one is red and says nothing was installed.
const UNSIGNED: Outcome = { tone: "danger", lead: "Nothing was installed.", body: "The update isn't signed by Sound Board.", again: true };
const MISMATCH: Outcome = { tone: "danger", lead: "Nothing was installed.", body: "The download didn't match the signed release.", again: true };
const NOT_IN_PLACE: Outcome = { tone: "signal", lead: "Nothing changed.", body: "The update couldn't be put in place.", again: true };

const OUTCOMES: Record<string, Outcome> = {
  notInstalled: {
    tone: "quiet",
    lead: "This copy doesn't update itself.",
    body: "Updates go to the installed copy of Sound Board. This one runs from a folder.",
    again: false,
  },
  missing: {
    tone: "quiet",
    lead: "No signed update yet.",
    body: "The newest release isn't set up for updating, so there is nothing to install. This copy is fine.",
    again: true,
  },
  network: { tone: "signal", lead: "Couldn't connect.", body: "Nothing changed. Check your connection and try again.", again: true },
  signature: UNSIGNED,
  manifest: UNSIGNED,
  key: UNSIGNED,
  address: UNSIGNED,
  size: MISMATCH,
  hash: MISMATCH,
  staging: NOT_IN_PLACE,
  swap: NOT_IN_PLACE,
  restart: { tone: "live", lead: "Installed.", body: "The new version starts the next time Sound Board opens.", again: false },
};

export const outcomeOf = (reason: string | null | undefined): Outcome =>
  (reason ? OUTCOMES[reason] : undefined) ?? { tone: "signal", lead: "Nothing changed.", body: "The update didn't go through.", again: true };

// The "this copy updates itself" line shows once: after it is dismissed, or Check for updates is pressed from it, it
// stays away. (The preview has no storage of its own to keep, so it shows again each time it loads.)
const NOTE_KEY = "soundboard.updateNoteSeen";

function readSeen() {
  if (!isHost) return false;
  try {
    return window.localStorage.getItem(NOTE_KEY) === "1";
  } catch {
    return false;
  }
}

export function useNoteSeen(): [boolean, () => void] {
  const [seen, setSeen] = useState(readSeen);
  const mark = useCallback(() => {
    setSeen(true);
    if (!isHost) return;
    try {
      window.localStorage.setItem(NOTE_KEY, "1");
    } catch {
      /* no storage: it shows again next time, which is harmless */
    }
  }, []);
  return [seen, mark];
}
