import { Check, Copy, ExternalLink, FolderOpen, X } from "lucide-react";
import { useEffect, useState } from "react";
import { Button } from "@/components/ui/button";
import { bridge } from "@/lib/bridge";
import type { BrowserLink, HostEnv, InstalledBrowser } from "@/lib/types";
import { cn } from "@/lib/utils";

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

function Step({ n, title, children }: { n: number; title: React.ReactNode; children?: React.ReactNode }) {
  return (
    <li className="flex gap-3">
      <span className="mt-[1px] grid size-5 flex-none place-items-center rounded-full bg-ink/[0.08] text-[10.5px] font-semibold tabular-nums text-ink/70">
        {n}
      </span>
      <div className="min-w-0 flex-1">
        <div className="text-[12.5px] font-semibold leading-5 text-ink/90">{title}</div>
        {children && <div className="mt-1.5 flex flex-wrap items-center gap-1.5">{children}</div>}
      </div>
    </li>
  );
}

interface Props {
  open: boolean;
  env: HostEnv | null;
  browsers: BrowserLink[];
  onClose: () => void;
}

/** How to add the browser connector, so each tab becomes its own source. */
export function ConnectSheet({ open, env, browsers, onClose }: Props) {
  const installed = env?.installedBrowsers?.length ? env.installedBrowsers : FALLBACK;
  const [pick, setPick] = useState<string | null>(null);
  const [copied, setCopied] = useState<string | null>(null);
  const chosen = installed.find((b) => b.name === pick) ?? installed.find((b) => b.name === env?.defaultBrowser) ?? installed[0];
  const path = env?.extensionPath ?? "";
  const connected = browsers.length > 0;
  const tabs = browsers.reduce((n, b) => n + b.tabs, 0);
  const outdated = browsers.filter((b) => b.outdated);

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
      <button className="absolute inset-0 bg-black/35 animate-in fade-in duration-200" aria-label="Close" onClick={onClose} />
      <div className="sheet relative max-h-[94%] overflow-y-auto rounded-t-[14px] px-4 pb-4 pt-2.5 animate-in fade-in slide-in-from-bottom-8 duration-300">
        <div className="mx-auto mb-3 h-1 w-9 rounded-full bg-ink/20" />
        <div className="flex items-start gap-2">
          <div className="min-w-0 flex-1">
            <h2 className="font-display text-[17px] font-semibold leading-tight tracking-[-0.015em]">Give every tab its own slot</h2>
            <p className="mt-1.5 text-[12px] leading-[1.45] text-ink/60">
              Right now your browser counts as one source. With the connector, each tab that plays sound gets its own place in the
              rack, named after what's playing, and only that tab is paused.
            </p>
          </div>
          <button className="icon-btn -mr-1.5 -mt-1 flex-none" aria-label="Close" onClick={onClose}>
            <X className="size-4" />
          </button>
        </div>

        {outdated.length > 0 && (
          <div className="mt-3 rounded-[10px] bg-signal/[0.09] px-3 py-2 text-[12px] leading-snug text-ink/75 shadow-[inset_0_0_0_1px_rgb(var(--signal)/0.22)]">
            <span className="font-semibold text-ink">The connector in {outdated.map((b) => b.name).join(" and ")} is out of date.</span> It
            can only mute tabs. Open the extensions page below and press the reload arrow on Sound Board Connector, so it can pause
            them instead.
          </div>
        )}

        <div className="mt-3.5 flex flex-wrap gap-1.5" role="radiogroup" aria-label="Browser">
          {installed.map((b) => (
            <button
              key={b.name}
              role="radio"
              aria-checked={b.name === chosen.name}
              onClick={() => setPick(b.name)}
              className={cn(
                "h-7 rounded-full px-3 text-[12px] font-medium transition-colors",
                b.name === chosen.name
                  ? "bg-ink font-semibold text-[rgb(20_21_25)]"
                  : "bg-ink/[0.07] text-ink/70 shadow-[inset_0_0_0_1px_rgb(var(--ink)/0.08)] hover:bg-ink/[0.12] hover:text-ink",
              )}
            >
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
          <Step n={2} title="Turn on Developer mode">
            <span className="text-[11.5px] leading-snug text-ink/50">It's a switch on that page, usually in a corner at the top.</span>
          </Step>
          <Step
            n={3}
            title={
              <>
                Click <span className="text-ink">Load unpacked</span> and pick this folder
              </>
            }
          >
            <span className="kbd block w-full truncate" title={path}>
              {shortPath(path)}
            </span>
            <Button size="sm" variant="secondary" onClick={() => bridge.send({ type: "showExtensionFolder" })}>
              <FolderOpen />
              Show folder
            </Button>
            <Button size="sm" variant="ghost" onClick={() => copy("path", path)}>
              {copied === "path" ? <Check /> : <Copy />}
              {copied === "path" ? "Copied" : "Copy path"}
            </Button>
          </Step>
        </ol>

        <div
          className={cn(
            "mt-4 flex items-center gap-2.5 rounded-[10px] py-2 pl-3 pr-2",
            connected ? "bg-live/[0.1] shadow-[inset_0_0_0_1px_rgb(var(--live)/0.25)]" : "bg-ink/[0.05] shadow-[inset_0_0_0_1px_rgb(var(--ink)/0.08)]",
          )}
        >
          <span className="beacon" data-tone={connected ? "live" : "listen"} />
          <span className="min-w-0 flex-1 text-[12px] leading-snug text-ink/80">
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
            <Button size="sm" onClick={onClose}>
              Done
            </Button>
          )}
        </div>
      </div>
    </div>
  );
}
