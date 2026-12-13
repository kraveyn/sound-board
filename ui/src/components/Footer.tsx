import { bridge } from "@/lib/bridge";
import { Fit } from "./Fit";
import { seconds, shortSeconds } from "@/lib/fades";
import type { BrowserLink, BrowserStatus } from "@/lib/types";

/** ‾\_/‾ : full, fade out, quiet, fade back in */
function FadeGlyph() {
  return (
    <svg viewBox="0 0 20 12" className="h-3 w-5 flex-none" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d="M1 2.5h3.5l3 7h4l4.5-7H19" />
    </svg>
  );
}

const names = (list: BrowserLink[]) => list.map((b) => b.name).join(" and ");
/** "Opera GX's connector", or "the connectors in Opera GX and Brave" */
const connectorOf = (list: BrowserLink[]) => (list.length === 1 ? `${list[0].name}'s connector` : `the connectors in ${names(list)}`);
const connectors = (list: BrowserLink[]) => (list.length === 1 ? "the connector" : "the connectors");
const withStatus = (browsers: BrowserLink[], status: BrowserStatus) => browsers.filter((b) => b.status === status);

// The words lead; a highlight reaches 8px past them on hover.
const LINK = "-ml-2 flex min-w-0 items-center rounded-sm px-2 py-1 transition-colors hover:bg-ink/[0.07] hover:text-ink/80";

/** What needs doing says so in words first: "Action needed" or "Needed once", then what to do. */
function urgent(label: string, what: string) {
  return (
    <>
      <span className="font-semibold text-signal">{label}</span> <span className="text-ink/75">{what}</span>
    </>
  );
}

interface Props {
  browsers: BrowserLink[];
  fadeOutMs: number;
  fadeInMs: number;
  onConnect: () => void;
  onFades: () => void;
}

export function Footer({ browsers, fadeOutMs, fadeInMs, onConnect, onFades }: Props) {
  const moved = withStatus(browsers, "moved");
  const reload = withStatus(browsers, "reload");
  const access = withStatus(browsers, "access");
  const updating = withStatus(browsers, "updating");
  // A step that's needed gets the room: the fade timing button keeps only its mark (its label and tooltip still give
  // the timings, and the menu opens it too), and the words pick the longest wording that fits
  const actionNeeded = moved.length > 0 || reload.length > 0 || access.length > 0;

  let left: React.ReactNode;
  if (moved.length > 0) {
    left = (
      <button
        onClick={onConnect}
        className={LINK}
        title={`Action needed: the connector in ${names(moved)} was loaded from another folder, so it can't update itself. Load it again from Sound Board's folder.`}
      >
        <Fit options={[urgent("Action needed:", `re-add ${connectorOf(moved)}`), urgent("Action needed:", `re-add ${connectors(moved)}`)]} />
      </button>
    );
  } else if (reload.length > 0) {
    left = (
      <button
        onClick={onConnect}
        className={LINK}
        title={`Action needed: the connector in ${names(reload)} is from an older Sound Board. Reload it once; from then on it updates itself.`}
      >
        <Fit options={[urgent("Action needed:", `reload ${connectorOf(reload)}`), urgent("Action needed:", `reload ${connectors(reload)}`)]} />
      </button>
    );
  } else if (access.length > 0) {
    left = (
      <button
        onClick={() => access.forEach((b) => bridge.send({ type: "askAccess", browser: b.id }))}
        className={LINK}
        title="Needed once: the connector asks to be let into pages, so it can pause tabs instead of muting them."
      >
        <Fit options={[urgent("Needed once:", `allow tabs in ${names(access)}`), urgent("Needed once:", "allow tabs")]} />
      </button>
    );
  } else if (updating.length > 0) {
    left = (
      <button onClick={onConnect} className={LINK} title="The connector is reloading itself with the new version. Nothing to do.">
        <Fit options={[`Updating ${connectorOf(updating)}…`, `Updating ${connectors(updating)}…`]} />
      </button>
    );
  } else if (browsers.length > 0) {
    left = (
      <button onClick={onConnect} className={LINK} title="Browser connector">
        <Fit
          options={
            browsers.length === 1
              ? [`Each ${browsers[0].name} tab gets its own slot`, `Tabs split in ${browsers[0].name}`]
              : [`Tabs split in ${names(browsers)}`, `Tabs split in ${browsers.length} browsers`]
          }
        />
      </button>
    );
  } else {
    left = (
      <button onClick={onConnect} className={LINK}>
        <Fit
          options={[
            <>
              Browser is one source. <span className="font-semibold text-signal">Split tabs</span>
            </>,
            <span className="font-semibold text-signal">Split browser tabs</span>,
          ]}
        />
      </button>
    );
  }

  return (
    <footer className="flex h-9 flex-none items-center gap-2 border-t border-ink/[0.06] px-4 text-xs font-medium text-ink/50">
      {left}
      <button
        onClick={onFades}
        className="-mr-2 ml-auto flex flex-none items-center gap-1.5 rounded-sm px-2 py-1 tabular-nums transition-colors hover:bg-ink/[0.07] hover:text-ink/85"
        title={`Fade timing: out ${seconds(fadeOutMs)}, in ${seconds(fadeInMs)}`}
        aria-label={`Fade timing: out ${seconds(fadeOutMs)}, in ${seconds(fadeInMs)}`}
      >
        <FadeGlyph />
        {!actionNeeded && `${shortSeconds(fadeOutMs)} · ${shortSeconds(fadeInMs)}`}
      </button>
    </footer>
  );
}
