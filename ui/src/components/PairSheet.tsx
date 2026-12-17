import { Check, Copy, Link2, X } from "lucide-react";
import { memo, useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { Button } from "@/components/ui/button";
import { bridge } from "@/lib/bridge";
import { MAX_PAIRED, MAX_TRIES, ago, browserName, clock, codeGroups, secondsLeft, shortDate, spoken, useNow } from "@/lib/pairing";
import type { BrowserLink, PairedBrowser, PairingState, UnpairedKnock } from "@/lib/types";
import { clamp } from "@/lib/utils";
import { Fold } from "./Guide";

/** A line that needs saying. It leads with how urgent it is, in words. */
function Callout({ tone, lead, children, glyph }: { tone: "signal" | "live" | "quiet"; lead: React.ReactNode; children?: React.ReactNode; glyph?: React.ReactNode }) {
  return (
    <div className="callout mt-3.5 flex items-start" data-tone={tone} role="status">
      {glyph && <span className="lead mt-[1px]">{glyph}</span>}
      <div className="min-w-0 flex-1 text-sm leading-snug text-ink/75">
        <span className="font-semibold text-ink">{lead}</span> {children}
      </div>
    </div>
  );
}

const DANGER_BUTTON =
  "bg-danger/[0.14] text-[hsl(var(--danger-text))] shadow-[inset_0_0_0_1px_hsl(var(--danger-edge)/0.3)] hover:bg-danger/[0.24]";

// ---- the paired browsers --------------------------------------------------------------------------------------------

interface ListProps {
  paired: PairedBrowser[];
  browsers: BrowserLink[];
  now: number;
  confirm: string | null;
  onConfirm: (id: string | null) => void;
}

/** The paired browsers: a light and the name on the left, Forget on the right. Forget asks first, in the row itself. */
function PairedList({ paired, browsers, now, confirm, onConfirm }: ListProps) {
  const rows = useMemo(() => [...paired].sort((a, b) => Number(b.connected) - Number(a.connected) || b.lastSeen - a.lastSeen), [paired]);
  // two Braves (two profiles) look alike: tell them apart by the day they were paired
  const same = useMemo(() => {
    const n = new Map<string, number>();
    for (const b of paired) n.set(browserName(b.name), (n.get(browserName(b.name)) ?? 0) + 1);
    return n;
  }, [paired]);

  return (
    <ul className="mt-3 space-y-0.5" aria-label="Paired browsers">
      {rows.map((b) => {
        const name = browserName(b.name);
        if (confirm === b.id) {
          return (
            <li key={b.id} className="callout my-1" data-tone="danger">
              <div className="text-md font-semibold text-ink">Forget {name}?</div>
              <div className="mt-0.5 text-sm leading-snug text-ink/70">Its connector is ignored until you pair it again.</div>
              <div className="mt-2 flex flex-wrap gap-1.5">
                <Button
                  size="sm"
                  variant="secondary"
                  className={DANGER_BUTTON}
                  onClick={() => {
                    onConfirm(null);
                    bridge.send({ type: "forgetBrowser", id: b.id });
                  }}
                >
                  Forget
                </Button>
                <Button size="sm" variant="ghost" autoFocus onClick={() => onConfirm(null)}>
                  Cancel
                </Button>
              </div>
            </li>
          );
        }
        const links = browsers.filter((x) => x.name === b.name);
        const tabs = same.get(name) === 1 && links.length === 1 ? links[0].tabs : 0;
        const alike = (same.get(name) ?? 0) > 1;
        return (
          <li key={b.id} className="browser-row" title={`Paired ${new Date(b.pairedAt).toLocaleString()}`}>
            <span className="lead">
              <span className="lamp" data-tone={b.connected ? "live" : undefined} />
            </span>
            <div className="min-w-0 flex-1">
              <div className="truncate text-md font-semibold text-ink/90">{name}</div>
              <div className="truncate text-xs font-medium text-ink/55">
                {b.connected ? (
                  <>
                    <span className="font-semibold text-live">Connected</span>
                    {tabs > 0 && ` · ${tabs} ${tabs === 1 ? "tab" : "tabs"}`}
                  </>
                ) : (
                  `Last seen ${ago(b.lastSeen, now)}`
                )}
                {alike && ` · paired ${shortDate(b.pairedAt, now)}`}
              </div>
            </div>
            <Button size="sm" variant="ghost" className="flex-none" aria-label={`Forget ${name}`} onClick={() => onConfirm(b.id)}>
              Forget
            </Button>
          </li>
        );
      })}
    </ul>
  );
}

// ---- the code ------------------------------------------------------------------------------------------------------

interface CodeProps {
  pairing: PairingState;
  now: number;
  onNew: () => void;
  onCancel: () => void;
}

/** The code, large, with its minute running out. */
function CodePanel({ pairing, now, onNew, onCancel }: CodeProps) {
  const code = pairing.code ?? "";
  const life = pairing.lifetimeMs > 0 ? pairing.lifetimeMs : 60000;
  // how much of its minute was gone when it came: the bar drains on its own from there (a new code is a new panel)
  const [spent] = useState(() => clamp(life - (pairing.expiresAt - Date.now()), 0, life));
  const left = secondsLeft(pairing.expiresAt, now);
  const urgent = left <= 10;
  const [copied, setCopied] = useState(false);
  const timer = useRef<number | undefined>(undefined);
  useEffect(() => () => window.clearTimeout(timer.current), []);

  const copy = () => {
    bridge.send({ type: "copy", text: code });
    setCopied(true);
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => setCopied(false), 1500);
  };
  const tries = pairing.triesLeft;

  return (
    <>
      <div className="code-card mt-3.5" role="group" aria-label={`Pairing code: ${spoken(code)}`}>
        <div className="code" aria-hidden="true">
          {codeGroups(code).map((g, i) => (
            <span key={i}>{g}</span>
          ))}
        </div>
        <div className="mt-3 flex items-baseline justify-between gap-2">
          <span className="timer-text" data-urgent={urgent || undefined} role="timer">
            {urgent ? `Ending soon: ${clock(left)}` : `Ends in ${clock(left)}`}
          </span>
          <span className="text-xs font-medium text-ink/45">Case and spaces don't matter</span>
        </div>
        <div className="timer-track mt-1.5" aria-hidden="true">
          <i
            className="timer-fill"
            style={{ "--life": `${life}ms`, "--spent": `${spent}ms`, "--k": clamp((pairing.expiresAt - now) / life, 0, 1) } as React.CSSProperties}
          />
        </div>
      </div>

      {tries > 0 && tries < MAX_TRIES && (
        <Callout tone="signal" lead="Heads up: a wrong code was tried.">
          {tries} {tries === 1 ? "try" : "tries"} left on this one.
        </Callout>
      )}

      <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
        <Button size="sm" autoFocus onClick={copy}>
          {copied ? <Check /> : <Copy />}
          {copied ? "Copied" : "Copy code"}
        </Button>
        <Button size="sm" variant="ghost" onClick={onNew} title="The code on screen stops working">
          New code
        </Button>
        <Button size="sm" variant="ghost" onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </>
  );
}

// ---- the sheet -----------------------------------------------------------------------------------------------------

interface Props {
  open: boolean;
  /** opened to pair (from the notice or the connector steps): ask for a code at once, instead of showing the list */
  pairNow?: boolean;
  paired: PairedBrowser[];
  pairing: PairingState | null;
  browsers: BrowserLink[];
  onClose: () => void;
}

const keyOf = (p: PairingState | null) => (p ? `${p.status}|${p.code ?? ""}|${p.expiresAt}` : "");

/**
 * Pair browser. Two views in one sheet: the paired browsers (with Forget), and the code. The host decides when the
 * code view shows (its `pairing` is set while a code or a result is on), so the two never disagree; this only adds
 * the bits the host can't know: "back to the list", and a moment of "making a code" before the host answers.
 */
export const BrowsersSheet = memo(function BrowsersSheet({ open, pairNow, paired, pairing, browsers, onClose }: Props) {
  const now = useNow(open);
  const [left, setLeft] = useState(false); // went back to the list while the host still reports a result
  const [asking, setAsking] = useState<{ prev: string } | null>(null); // asked for a code; the host hasn't answered yet
  const [confirm, setConfirm] = useState<string | null>(null);
  const askTimer = useRef<number | undefined>(undefined);
  const pairingNow = useRef(pairing);
  pairingNow.current = pairing;

  const ask = useCallback(() => {
    setLeft(false);
    setAsking({ prev: keyOf(pairingNow.current) });
    window.clearTimeout(askTimer.current);
    askTimer.current = window.setTimeout(() => setAsking(null), 1500); // the host never answered: back to what it says
    bridge.send({ type: "pairStart" });
  }, []);

  // each time it opens: clean, and a code at once when it was opened to pair
  useLayoutEffect(() => {
    if (!open) return;
    setLeft(false);
    setConfirm(null);
    setAsking(null);
    if (pairNow) ask();
  }, [open]); // eslint-disable-line react-hooks/exhaustive-deps

  // the host answered, or ended it: stop waiting for it
  const answered = !!pairing && (!asking || keyOf(pairing) !== asking.prev);
  useEffect(() => {
    if (answered) setAsking(null);
    if (!pairing) setLeft(false);
  }, [answered, pairing]);
  useEffect(() => () => window.clearTimeout(askTimer.current), []);

  const toList = useCallback(() => {
    setLeft(true);
    setAsking(null);
    if (pairingNow.current) bridge.send({ type: "pairCancel" });
  }, []);

  const close = useCallback(() => {
    if (pairingNow.current) bridge.send({ type: "pairCancel" }); // a code nobody can see must not stay good
    onClose();
  }, [onClose]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Escape") return;
      if (confirm) setConfirm(null);
      else close();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open, close, confirm]);

  if (!open) return null;

  const live = answered ? pairing : null;
  const codeView = !left && (!!live || !!asking);
  // a minute that ran out before the host said so counts as over
  const status = !live ? "starting" : live.status === "waiting" && now >= live.expiresAt ? "expired" : live.status;
  const name = browserName(live?.browser);
  const full = paired.length >= MAX_PAIRED;

  return (
    <div className="absolute inset-0 z-40 flex flex-col justify-end" role="dialog" aria-modal="true" aria-label={codeView ? "Pair browser" : "Paired browsers"}>
      <button className="scrim absolute inset-0 animate-in fade-in duration-200" aria-label="Close" onClick={close} />
      <div className="sheet relative max-h-[94%] overflow-y-auto overflow-x-hidden rounded-t-xl pb-4 pl-4 pr-2 pt-2.5 [scrollbar-gutter:stable] animate-in fade-in slide-in-from-bottom-8 duration-300">
        <div className="mx-auto mb-3 h-1 w-9 rounded-full bg-ink/20" />
        <div key={codeView ? "code" : "list"} className="animate-in fade-in duration-200">
          <div className="flex items-start gap-2">
            <div className="min-w-0 flex-1">
              <h2 className="font-display text-xl font-semibold leading-tight tracking-[-0.015em]">{codeView ? "Pair browser" : "Paired browsers"}</h2>
              <p className="mt-1.5 text-sm leading-[1.45] text-ink/65">
                {!codeView
                  ? "Only browsers you pair can reach Sound Board. Forget one and its connector is ignored until you pair it again."
                  : status === "waiting" || status === "starting"
                    ? "In your browser, click the Sound Board Connector button and paste this code."
                    : status === "paired"
                      ? "That browser is paired now."
                      : status === "full"
                        ? `Sound Board pairs up to ${MAX_PAIRED} browsers.`
                        : "A code works once, for one minute."}
              </p>
            </div>
            <button className="icon-btn -mr-1.5 -mt-1 flex-none" aria-label="Close" onClick={close}>
              <X className="size-4" />
            </button>
          </div>

          {!codeView ? (
            <>
              {paired.length > 0 ? (
                <PairedList paired={paired} browsers={browsers} now={now} confirm={confirm} onConfirm={setConfirm} />
              ) : (
                <div className="callout mt-3.5 text-sm leading-snug text-ink/65" data-tone="quiet">
                  <span className="font-semibold text-ink">No browser is paired yet.</span> Pair one to split its tabs into decks.
                </div>
              )}
              <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
                <Button size="sm" autoFocus onClick={ask}>
                  <Link2 />
                  Pair browser
                </Button>
                {paired.length > 0 && (
                  <span className="text-xs font-medium tabular-nums text-ink/45">
                    {paired.length} of {MAX_PAIRED} paired
                  </span>
                )}
              </div>
            </>
          ) : (
            <>
              {status === "starting" && (
                <div className="code-card mt-3.5" aria-busy="true">
                  <div className="text-md font-medium text-ink/55" style={{ minHeight: 74 }}>
                    Making a code…
                  </div>
                </div>
              )}
              {status === "waiting" && live && <CodePanel key={live.code} pairing={live} now={now} onNew={ask} onCancel={toList} />}
              {status === "paired" && (
                <>
                  <Callout tone="live" glyph={<Check className="size-3.5 text-live" strokeWidth={3} />} lead={`Paired with ${name}.`}>
                    Its tabs can be split and paused now.
                  </Callout>
                  <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
                    <Button size="sm" autoFocus onClick={toList}>
                      Done
                    </Button>
                    <Button size="sm" variant="ghost" onClick={ask}>
                      Pair another
                    </Button>
                  </div>
                </>
              )}
              {(status === "expired" || status === "used") && (
                <>
                  <Callout tone="signal" lead="Action needed: make a new code.">
                    {status === "expired" ? "The last one ran out after a minute." : `Three wrong tries used up the last one.`}
                  </Callout>
                  <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
                    <Button size="sm" autoFocus onClick={ask}>
                      <Link2 />
                      New code
                    </Button>
                    <Button size="sm" variant="ghost" onClick={toList}>
                      Back
                    </Button>
                  </div>
                </>
              )}
              {status === "full" && (
                <>
                  <Callout tone="signal" lead={full ? "Action needed: forget a browser first." : "There's room again."}>
                    {full ? `All ${MAX_PAIRED} places are taken.` : "Make a new code."}
                  </Callout>
                  <PairedList paired={paired} browsers={browsers} now={now} confirm={confirm} onConfirm={setConfirm} />
                  <div className="mt-3.5 flex flex-wrap items-center gap-1.5">
                    <Button size="sm" autoFocus={!full} disabled={full} onClick={ask}>
                      <Link2 />
                      New code
                    </Button>
                    <Button size="sm" variant="ghost" onClick={toList}>
                      Back
                    </Button>
                  </div>
                </>
              )}
            </>
          )}
        </div>
      </div>
    </div>
  );
});

// ---- the notice ----------------------------------------------------------------------------------------------------

/** Above the rack, while a connector that isn't paired is knocking: it says so and offers the code. */
export function PairNote({ unpaired, onPair, onDismiss }: { unpaired: UnpairedKnock | null; onPair: () => void; onDismiss: () => void }) {
  return <Fold open={!!unpaired}>{unpaired && <PairNoteBody unpaired={unpaired} onPair={onPair} onDismiss={onDismiss} />}</Fold>;
}

function PairNoteBody({ unpaired, onPair, onDismiss }: { unpaired: UnpairedKnock; onPair: () => void; onDismiss: () => void }) {
  const who = unpaired.browser ? `${unpaired.browser}'s connector` : "A browser's connector";
  return (
    <div className="px-4 pb-3">
      <div className="callout" data-tone="signal">
        <div className="text-sm leading-[1.35] text-ink/75">
          <span className="font-semibold text-ink">Action needed: {who} needs pairing.</span> Until then its tabs stay in one deck.
        </div>
        <div className="mt-2 flex flex-wrap items-center gap-1.5">
          <Button size="sm" onClick={onPair}>
            <Link2 />
            Pair browser
          </Button>
          <Button size="sm" variant="ghost" onClick={onDismiss}>
            Not now
          </Button>
        </div>
      </div>
    </div>
  );
}
