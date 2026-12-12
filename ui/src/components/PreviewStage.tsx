import { Bell, Clapperboard, Music2, Play, type LucideIcon } from "lucide-react";
import { useEffect, useReducer, useState } from "react";
import { Switch } from "@/components/ui/switch";
import { bridge } from "@/lib/bridge";
import { cn } from "@/lib/utils";
import { Logo } from "./Logo";

interface Control {
  key: string;
  label: string;
  icon: LucideIcon;
  momentary?: boolean;
}

const CONTROLS: Control[] = [
  { key: "site:instagram.com", label: "Instagram reel", icon: Clapperboard },
  { key: "site:youtube.com", label: "YouTube video", icon: Play },
  { key: "app:spotify.exe", label: "Spotify", icon: Music2 },
  { key: "app:discord.exe", label: "Discord ping", icon: Bell, momentary: true },
];

/**
 * Browser-only stand-in for the Windows desktop: a wallpaper, an app window behind the widget
 * (so the frosted glass has something to blur) and buttons that start and stop simulated sounds.
 */
export function PreviewStage({ children }: { children: React.ReactNode }) {
  const mock = bridge.mock();
  const [, refresh] = useReducer((x: number) => x + 1, 0);
  const [toast, setToast] = useState<{ id: number; text: string } | null>(null);
  const [collapsed, setCollapsed] = useState(false);

  useEffect(() => {
    if (!mock) return;
    const off = mock.onNotice((text) => setToast({ id: Date.now(), text }));
    const offView = bridge.subscribe((msg) => {
      if (msg.type === "view") setCollapsed(msg.collapsed);
    });
    const timer = window.setInterval(refresh, 250);
    return () => {
      off();
      offView();
      window.clearInterval(timer);
    };
  }, [mock]);

  // a click anywhere outside the widget stands in for clicking another app
  const clickAway = (e: React.MouseEvent) => {
    if ((e.target as HTMLElement).closest("[data-widget],aside,[role=status]")) return;
    if (mock?.collapse()) refresh();
  };

  useEffect(() => {
    if (!toast) return;
    const timer = window.setTimeout(() => setToast(null), 2600);
    return () => window.clearTimeout(timer);
  }, [toast]);

  return (
    <div className="relative min-h-screen w-full overflow-hidden bg-[#0b0d12] text-ink" onMouseDown={clickAway}>
      {/* wallpaper */}
      <div
        aria-hidden="true"
        className="pointer-events-none fixed inset-0"
        style={{
          background:
            "radial-gradient(55% 65% at 12% 18%, rgba(255,128,64,.55), transparent 62%)," +
            "radial-gradient(45% 55% at 88% 12%, rgba(64,118,255,.5), transparent 60%)," +
            "radial-gradient(60% 60% at 70% 95%, rgba(18,181,165,.42), transparent 62%)," +
            "radial-gradient(40% 40% at 35% 80%, rgba(220,60,140,.35), transparent 60%)," +
            "linear-gradient(160deg, #10131c, #07080c)",
        }}
      />

      <div className="relative z-10 mx-auto flex min-h-screen max-w-[1100px] flex-col items-center gap-8 px-5 py-8 md:flex-row md:items-end md:justify-between md:px-10 md:py-12">
        <aside className="w-full max-w-[340px] self-start rounded-[14px] bg-[rgb(18_19_24/0.55)] p-4 shadow-[0_20px_50px_-12px_rgb(0_0_0/0.5),inset_0_0_0_1px_rgb(255_255_255/0.08)] backdrop-blur-xl">
          <div className="flex items-center gap-2">
            <Logo className="size-4" />
            <span className="font-display text-[13px] font-semibold">Sound Board</span>
            <span className="eyebrow ml-1">Preview</span>
          </div>
          <p className="mt-2 text-[12.5px] leading-[1.5] text-ink/65">
            The sounds here are pretend. On Windows the widget listens to your real apps and browser tabs, pauses what's below
            the one playing, and plays it again after. Click anywhere outside the widget to see it shrink to its chip.
          </p>
          <div className="mt-3 grid grid-cols-2 gap-1.5">
            {CONTROLS.map((c) => {
              const on = !c.momentary && !!mock?.isOn(c.key);
              return (
                <button
                  key={c.key}
                  onClick={() => {
                    mock?.toggle(c.key);
                    refresh();
                  }}
                  className={cn(
                    "flex h-9 items-center gap-2 rounded-[9px] px-2.5 text-left text-[12px] font-medium transition-colors",
                    on
                      ? "bg-ink text-[rgb(20_21_25)]"
                      : "bg-ink/[0.07] text-ink/75 shadow-[inset_0_0_0_1px_rgb(var(--ink)/0.08)] hover:bg-ink/[0.12] hover:text-ink",
                  )}
                >
                  <c.icon className="size-3.5 flex-none" />
                  <span className="truncate">{c.label}</span>
                </button>
              );
            })}
          </div>
          <label className="mt-3 flex items-center justify-between gap-3 text-[12px] text-ink/70">
            Play the demo by itself
            <Switch
              checked={mock?.autoDemo ?? false}
              onCheckedChange={(v) => {
                mock?.setAutoDemo(v);
                refresh();
              }}
            />
          </label>
        </aside>

        <div className="relative flex-none">
          {/* an app window behind the widget, so there is something to see through the glass */}
          <div
            aria-hidden="true"
            className="absolute -left-[150px] -top-[70px] hidden h-[330px] w-[430px] overflow-hidden rounded-[10px] bg-[#16181f] shadow-[0_30px_60px_-20px_rgb(0_0_0/0.7),inset_0_0_0_1px_rgb(255_255_255/0.06)] sm:block"
          >
            <div className="flex h-8 items-center gap-1.5 bg-[#1d2029] px-3">
              <span className="size-2.5 rounded-full bg-white/15" />
              <span className="size-2.5 rounded-full bg-white/15" />
              <span className="ml-3 h-3.5 w-40 rounded bg-white/10" />
            </div>
            <div className="flex gap-3 p-3">
              <div
                className="h-[270px] w-[152px] rounded-[8px]"
                style={{ background: "linear-gradient(170deg,#ff7a45 0%,#e0457b 45%,#5b3cc4 100%)" }}
              />
              <div className="flex-1 space-y-2 pt-1">
                <div className="h-3 w-3/4 rounded bg-white/25" />
                <div className="h-3 w-1/2 rounded bg-white/15" />
                <div className="mt-4 h-20 rounded-[6px] bg-[#2a7fff]/40" />
                <div className="h-3 w-2/3 rounded bg-white/10" />
              </div>
            </div>
          </div>

          <div className="relative h-[560px] w-[352px]">
            <div
              data-widget
              className="absolute bottom-0 right-0 overflow-hidden rounded-[8px] bg-[rgb(36_37_42/0.42)] shadow-[0_30px_70px_-12px_rgb(0_0_0/0.65),0_0_0_1px_rgb(255_255_255/0.1)]"
              style={{
                width: collapsed ? 164 : 352,
                height: collapsed ? 40 : 560,
                // like the window: the content fades first, then it shrinks; growing back starts at once
                transition: `width 190ms cubic-bezier(.33,1,.68,1) ${collapsed ? 140 : 0}ms, height 190ms cubic-bezier(.33,1,.68,1) ${collapsed ? 140 : 0}ms`,
                backdropFilter: "blur(38px) saturate(1.7)",
                WebkitBackdropFilter: "blur(38px) saturate(1.7)",
              }}
            >
              {children}
            </div>
          </div>
        </div>
      </div>

      {toast && (
        <div
          key={toast.id}
          role="status"
          className="fixed bottom-6 left-1/2 z-50 max-w-[90vw] -translate-x-1/2 rounded-full bg-[rgb(24_25_30/0.9)] px-4 py-2 text-[12.5px] text-ink/90 shadow-[0_12px_30px_-8px_rgb(0_0_0/0.6),inset_0_0_0_1px_rgb(255_255_255/0.1)] backdrop-blur-xl animate-in fade-in slide-in-from-bottom-2 duration-200"
        >
          {toast.text}
        </div>
      )}
    </div>
  );
}
