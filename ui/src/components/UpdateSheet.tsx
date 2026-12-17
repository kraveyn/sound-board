import { Check, Download, RefreshCw, X } from "lucide-react";
import { useCallback, useEffect } from "react";
import { Button } from "@/components/ui/button";
import { bridge } from "@/lib/bridge";
import type { UpdateState } from "@/lib/types";
import { outcomeOf, percent, useNoteSeen } from "@/lib/update";
import { Fold } from "./Guide";

const check = () => bridge.send({ type: "checkUpdate" });
const install = () => bridge.send({ type: "installUpdate" });

interface Line {
  /** the light or glyph on the edge */
  lead: React.ReactNode;
  title: string;
  /** what is below the title, in a sentence */
  sub: string;
  /** the download's percent, on the title's line */
  pct?: number;
}

/** What the card says for each step that isn't a failure. The version being installed is named wherever it can be. */
function lineOf(u: UpdateState): Line {
  const next = u.latest;
  switch (u.status) {
    case "checking":
      return { lead: <span className="beacon" data-tone="listen" />, title: "Checking for updates…", sub: `You have ${u.current}.` };
    case "latest":
      return {
        lead: <Check className="size-3.5 text-live" strokeWidth={3} />,
        title: "You're up to date",
        sub: `Sound Board ${u.current} is the newest.`,
      };
    case "available":
      return {
        lead: <span className="lamp" data-tone="signal" />,
        title: next ? `Update available: ${next}` : "Update available",
        sub: `You have ${u.current}. Installing restarts Sound Board once; your settings stay.`,
      };
    case "downloading":
      return {
        lead: <span className="beacon" data-tone="listen" />,
        title: next ? `Downloading ${next}` : "Downloading the update",
        sub: "Sound Board restarts when it's done.",
        pct: percent(u.progress),
      };
    case "installing":
      return {
        lead: <span className="beacon" data-tone="listen" />,
        title: next ? `Installing ${next}` : "Installing the update",
        sub: "Sound Board closes and opens again by itself.",
      };
    default:
      return { lead: <span className="lamp" />, title: `Sound Board ${u.current}`, sub: "Not checked yet." };
  }
}

interface Props {
  open: boolean;
  update: UpdateState | null;
  onClose: () => void;
}

/**
 * Updates. One card for where things stand, one line when it didn't work, and the one button that makes sense next.
 * Sound Board goes online only from Check for updates, and installs only what Sound Board signed: the sheet says so.
 */
export function UpdateSheet({ open, update, onClose }: Props) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  if (!open || !update) return null;

  const { status } = update;
  // a copy that isn't the installed one can't update: say so up front, with no button that can't work
  const outcome = !update.installed ? outcomeOf("notInstalled") : status === "failed" ? outcomeOf(update.error) : null;
  const line = outcome ? null : lineOf(update);
  const busy = status === "checking" || status === "downloading" || status === "installing";

  return (
    <div className="absolute inset-0 z-40 flex flex-col justify-end" role="dialog" aria-modal="true" aria-label="Updates">
      <button className="scrim absolute inset-0 animate-in fade-in duration-200" aria-label="Close" onClick={onClose} />
      <div className="sheet relative max-h-[94%] overflow-y-auto overflow-x-hidden rounded-t-xl pb-4 pl-4 pr-2 pt-2.5 [scrollbar-gutter:stable] animate-in fade-in slide-in-from-bottom-8 duration-300">
        <div className="mx-auto mb-3 h-1 w-9 rounded-full bg-ink/20" />
        <div className="flex items-start gap-2">
          <div className="min-w-0 flex-1">
            <h2 className="font-display text-xl font-semibold leading-tight tracking-[-0.015em]">Updates</h2>
            <p className="mt-1.5 text-sm leading-[1.45] text-ink/65">
              Sound Board goes online only when you ask. It installs an update only if Sound Board signed it.
            </p>
          </div>
          <button className="icon-btn -mr-1.5 -mt-1 flex-none" aria-label="Close" onClick={onClose}>
            <X className="size-4" />
          </button>
        </div>

        {outcome ? (
          <div className="callout mt-3.5 flex items-start" data-tone={outcome.tone} role={outcome.tone === "danger" ? "alert" : "status"}>
            {outcome.tone === "live" && (
              <span className="lead mt-[1px]">
                <Check className="size-3.5 text-live" strokeWidth={3} />
              </span>
            )}
            <div className="min-w-0 flex-1 text-sm leading-snug text-ink/75">
              <span className="font-semibold text-ink">{outcome.lead}</span> {outcome.body}
            </div>
          </div>
        ) : (
          line && (
            <div className="callout mt-3.5 py-2.5" data-tone="quiet" role="status" aria-busy={busy}>
              <div className="flex items-start">
                <span className="lead h-[1.4em] text-md">{line.lead}</span>
                <div className="min-w-0 flex-1">
                  <div className="flex items-baseline gap-2">
                    <span className="min-w-0 flex-1 text-md font-semibold leading-[1.4] text-ink/90">{line.title}</span>
                    {line.pct !== undefined && <span className="flex-none text-md font-semibold tabular-nums text-ink">{line.pct}%</span>}
                  </div>
                  <div className="mt-0.5 text-xs font-medium leading-snug text-ink/55">{line.sub}</div>
                  {status === "downloading" && (
                    <div className="update-track mt-2.5" role="progressbar" aria-label="Download" aria-valuemin={0} aria-valuemax={100} aria-valuenow={line.pct ?? 0}>
                      <i className="update-fill" style={{ "--k": Math.min(1, Math.max(0, update.progress || 0)) } as React.CSSProperties} />
                    </div>
                  )}
                </div>
              </div>
            </div>
          )
        )}

        <Actions update={update} outcomeAgain={outcome ? outcome.again : true} onClose={onClose} />
      </div>
    </div>
  );
}

/** The next step: one main button, and "Not now" beside Install. While it works there is nothing to press. */
function Actions({ update, outcomeAgain, onClose }: { update: UpdateState; outcomeAgain: boolean; onClose: () => void }) {
  const { status } = update;
  if (!update.installed || status === "downloading" || status === "installing") return null;
  // each button is its own element for each step, so keyboard focus lands on the one that is new
  if (status === "available") {
    return (
      <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
        <Button key="install" size="sm" autoFocus onClick={install}>
          <Download />
          {update.latest ? `Install ${update.latest}` : "Install update"}
        </Button>
        <Button key="later" size="sm" variant="ghost" onClick={onClose}>
          Not now
        </Button>
      </div>
    );
  }
  if (status === "checking") {
    return (
      <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
        <Button key="checking" size="sm" disabled>
          <RefreshCw />
          Checking…
        </Button>
      </div>
    );
  }
  if (status === "failed" && !outcomeAgain) return null;
  const again = status === "latest" || status === "failed";
  return (
    <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
      <Button key={again ? "again" : "check"} size="sm" variant={again ? "secondary" : "default"} autoFocus onClick={check}>
        <RefreshCw />
        {again ? "Check again" : "Check for updates"}
      </Button>
    </div>
  );
}

// ---- the one-time line ---------------------------------------------------------------------------------------------

interface NoteProps {
  /** a downloaded exe was opened and this installed copy opened instead */
  fromDownload: boolean;
  /** "Check for updates" on the line: opens the sheet and starts the check at once */
  onCheck: () => void;
}

/**
 * Above the rack, once: the person opened a downloaded exe and this installed copy opened instead. It says that this copy
 * updates itself and how. "Got it", or pressing Check for updates, ends it for good.
 */
export function UpdateNote({ fromDownload, onCheck }: NoteProps) {
  const [seen, markSeen] = useNoteSeen();
  const run = useCallback(() => {
    markSeen();
    onCheck();
  }, [markSeen, onCheck]);
  const open = fromDownload && !seen;
  return <Fold open={open}>{open && <UpdateNoteBody onCheck={run} onDismiss={markSeen} />}</Fold>;
}

function UpdateNoteBody({ onCheck, onDismiss }: { onCheck: () => void; onDismiss: () => void }) {
  return (
    <div className="px-4 pb-3">
      <div className="callout" data-tone="quiet">
        <div className="text-sm leading-[1.35] text-ink/75">
          <span className="font-semibold text-ink">Good to know:</span> this copy updates itself. Use <span className="whitespace-nowrap">Check for updates.</span>
        </div>
        <div className="mt-2 flex flex-wrap items-center gap-1.5">
          <Button size="sm" variant="secondary" onClick={onCheck}>
            <RefreshCw />
            Check for updates
          </Button>
          <Button size="sm" variant="ghost" onClick={onDismiss}>
            Got it
          </Button>
        </div>
      </div>
    </div>
  );
}
