import { Check, Copy, ExternalLink, FolderOpen, Link2, ShieldCheck, X } from "lucide-react";
import { useEffect, useState } from "react";
import { Button } from "@/components/ui/button";
import { bridge } from "@/lib/bridge";
import type { BrowserLink, HostEnv, InstalledBrowser } from "@/lib/types";
import { pillClass } from "@/lib/utils";

const FALLBACK: InstalledBrowser[] = [
  { name: "Google Chrome", exe: "chrome.exe", extensionsUrl: "chrome://extensions" },
  { name: "Microsoft Edge", exe: "msedge.exe", extensionsUrl: "edge://extensions" },
];

/** "C:\Users\me\Desktop\sound board\dist\browser-extension" -> "C:\…\sound board\dist\browser-extension" */
function shortPath(p: string) {
  const parts = p.split("\\");
  if (p.length <= 42 || parts.length <= 4) return p;
  return `${parts[0]}\\…\\${parts.slice(-3).join("\\")}`;
}

// The number sits on the content edge; the title and everything under it start at the text column.
function Step({ n, title, children }: { n: number; title: React.ReactNode; children?: React.ReactNode }) {
  return (
    <li className="flex gap-1">
      <span className="mt-[2px] grid size-4 flex-none place-items-center rounded-full bg-ink/[0.09] text-2xs font-semibold tabular-nums text-ink/75">
        {n}
      </span>
      <div className="min-w-0 flex-1">
        <div className="text-md font-semibold leading-5 text-ink/90">{title}</div>
        {children && <div className="mt-1.5 flex flex-wrap items-center gap-1.5">{children}</div>}
      </div>
    </li>
  );
}

/** A line that needs saying. It leads with how urgent it is, in words. */
function Notice({ tone = "signal", lead, children }: { tone?: "signal" | "quiet"; lead: React.ReactNode; children?: React.ReactNode }) {
  return (
    <div className="callout mt-3 text-sm leading-snug text-ink/75" data-tone={tone}>
      <span className="font-semibold text-ink">{lead}</span> {children}
    </div>
  );
}


interface Props {
  open: boolean;
  env: HostEnv | null;
  browsers: BrowserLink[];
  /** how many browsers are paired */
  paired?: number;
  /** the last step: a code to paste into the connector (opens Pair browser), and the list of paired browsers */
  onPair?: () => void;
  onPaired?: () => void;
  onClose: () => void;
}

/** How to add the browser connector, so each tab becomes its own source. */
export function ConnectSheet({ open, env, browsers, paired = 0, onPair, onPaired, onClose }: Props) {
  const installed = env?.installedBrowsers?.length ? env.installedBrowsers : FALLBACK;
  const [pick, setPick] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const chosen = installed.find((b) => b.name === pick) ?? installed.find((b) => b.name === env?.defaultBrowser) ?? installed[0];
  const firefox = chosen.kind === "firefox";
  const path = (firefox ? env?.firefoxExtensionPath : env?.extensionPath) ?? "";
  const connected = browsers.length > 0;
  const tabs = browsers.reduce((n, b) => n + b.tabs, 0);
  const of = (status: BrowserLink["status"]) => browsers.filter((b) => b.status === status);
  const names = (list: BrowserLink[]) => list.map((b) => b.name).join(" and ");
  const reload = of("reload");
  const moved = of("moved");
  const access = of("access");
  const updating = of("updating");

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape") onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open, onClose]);

  if (!open) return null;

  const copy = (what: string, text: string) => {
    bridge.send({ type: "copy", text });
    setCopied(what);
    window.setTimeout(() => setCopied((c) => (c === what ? null : c)), 1500);
  };

  return (
    <div className="absolute inset-0 z-40 flex flex-col justify-end" role="dialog" aria-modal="true" aria-label="Split browser tabs">
      <button className="scrim absolute inset-0 animate-in fade-in duration-200" aria-label="Close" onClick={onClose} />
      <div className="sheet relative max-h-[94%] overflow-y-auto overflow-x-hidden rounded-t-xl pb-4 pl-4 pr-2 pt-2.5 [scrollbar-gutter:stable] animate-in fade-in slide-in-from-bottom-8 duration-300">
        <div className="mx-auto mb-3 h-1 w-9 rounded-full bg-ink/20" />
        <div className="flex items-start gap-2">
          <div className="min-w-0 flex-1">
            <h2 className="font-display text-xl font-semibold leading-tight tracking-[-0.015em]">Give every tab its own deck</h2>
            <p className="mt-1.5 text-sm leading-[1.45] text-ink/65">
              Right now your browser counts as one deck. With the connector, each tab that plays sound gets a deck of its own in
              the rack, named after what's playing, and only that tab is paused.
            </p>
          </div>
          <button className="icon-btn -mr-1.5 -mt-1 flex-none" aria-label="Close" onClick={onClose}>
            <X className="size-4" />
          </button>
        </div>

        {reload.length > 0 && (
          <Notice lead={`Action needed: reload the connector in ${names(reload)}.`}>
            It's from an older Sound Board. Open the extensions page below and press the reload arrow on Sound Board Connector, or
            restart {names(reload)}. This is the last time: from now on it updates itself whenever Sound Board does.
          </Notice>
        )}
        {moved.length > 0 && (
          <Notice lead={`Action needed: load the connector again in ${names(moved)}.`}>
            It was loaded from another folder, so it can't update itself. Remove it on the extensions page, then load the folder in
            step 3 instead.
          </Notice>
        )}
        {access.length > 0 && (
          <Notice lead={`Needed once: allow tabs in ${names(access)}.`}>
            Until then its tabs are muted instead of paused.
            <span className="mt-2 flex flex-wrap gap-1.5">
              {access.map((b) => (
                <Button key={b.id} size="sm" onClick={() => bridge.send({ type: "askAccess", browser: b.id })}>
                  <ShieldCheck />
                  Allow in {b.name.replace(/^(Google|Microsoft) /, "")}
                </Button>
              ))}
            </span>
          </Notice>
        )}
        {updating.length > 0 && (
          <Notice tone="quiet" lead="No action needed.">
            The connector in {names(updating)} is updating itself to match this Sound Board…
          </Notice>
        )}

        <div className="mt-3.5 flex flex-wrap gap-1.5" role="radiogroup" aria-label="Browser">
          {installed.map((b) => (
            <button key={b.name} role="radio" aria-checked={b.name === chosen.name} onClick={() => setPick(b.name)} className={pillClass(b.name === chosen.name)}>
              {b.name}
            </button>
          ))}
        </div>

        <ol className="mt-4 space-y-3.5">
          <Step
            n={1}
            title={
              <>
                Open <span className="kbd">{chosen.extensionsUrl}</span>
              </>
            }
          >
            <Button size="sm" variant="secondary" onClick={() => bridge.send({ type: "openExtensions", browser: chosen.name })}>
              <ExternalLink />
              Open in {chosen.name.replace(/^(Google|Microsoft) /, "")}
            </Button>
            <Button size="sm" variant="ghost" onClick={() => copy("url", chosen.extensionsUrl)}>
              {copied === "url" ? <Check /> : <Copy />}
              {copied === "url" ? "Copied" : "Copy address"}
            </Button>
          </Step>
          {firefox ? (
            <Step n={2} title="Click This Firefox, if it isn't open already">
              <span className="text-sm leading-snug text-ink/55">It's in the list on the left of that page.</span>
            </Step>
          ) : (
            <Step n={2} title="Turn on Developer mode">
              <span className="text-sm leading-snug text-ink/55">It's a switch on that page, usually in a corner at the top.</span>
            </Step>
          )}
          <Step
            n={3}
            title={
              firefox ? (
                <>
                  Click <span className="text-ink">Load Temporary Add-on</span> and pick <span className="text-ink">manifest.json</span> in
                  this folder
                </>
              ) : (
                <>
                  Click <span className="text-ink">Load unpacked</span> and pick this folder
                </>
              )
            }
          >
            <span className="kbd kbd-block" title={path}>
              {shortPath(path)}
            </span>
            <Button size="sm" variant="secondary" onClick={() => bridge.send({ type: "showExtensionFolder", firefox })}>
              <FolderOpen />
              Show folder
            </Button>
            <Button size="sm" variant="ghost" onClick={() => copy("path", path)}>
              {copied === "path" ? <Check /> : <Copy />}
              {copied === "path" ? "Copied" : "Copy path"}
            </Button>
          </Step>
          <Step n={4} title="Press Allow when it asks">
            <span className="text-sm leading-snug text-ink/55">
              A small window asks once to let the connector into pages, so it can pause tabs. After that, updates to Sound Board update
              the connector by themselves.
              {firefox && " Firefox forgets add-ons loaded this way when it closes, until the connector is on Firefox Add-ons."}
            </span>
          </Step>
          {onPair && (
            <Step n={5} title="Pair it with a code">
              <span className="basis-full text-sm leading-snug text-ink/55">
                Sound Board shows a code for one minute. Click the Sound Board Connector button in the browser and paste it. Only paired
                browsers can reach Sound Board.
              </span>
              <Button size="sm" variant="secondary" onClick={onPair}>
                <Link2 />
                Pair browser
              </Button>
              {paired > 0 && onPaired && (
                <Button size="sm" variant="ghost" onClick={onPaired}>
                  Paired browsers ({paired})
                </Button>
              )}
            </Step>
          )}
        </ol>

        <div className="callout mt-4 flex items-center" data-tone={connected ? "live" : "quiet"}>
          <span className="lead">
            <span className="beacon" data-tone={connected ? "live" : "listen"} />
          </span>
          <span className="min-w-0 flex-1 text-sm leading-snug text-ink/80">
            {connected ? (
              <>
                <span className="font-semibold text-ink">Connected to {browsers.map((b) => b.name).join(" and ")}.</span>{" "}
                {tabs === 0 ? "Tabs show up when they play." : `${tabs} ${tabs === 1 ? "tab" : "tabs"} heard.`}
              </>
            ) : (
              "Waiting for the connector…"
            )}
          </span>
          {connected && (
            <Button size="sm" className="ml-2" onClick={onClose}>
              Done
            </Button>
          )}
        </div>
      </div>
    </div>
  );
}
