import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { restrictToParentElement, restrictToVerticalAxis } from "@dnd-kit/modifiers";
import { SortableContext, arrayMove, sortableKeyboardCoordinates, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { shortLabel, type Display } from "@/lib/naming";
import { carryPointer } from "@/lib/pointer";
import type { Source, TransportAction } from "@/lib/types";
import { DeckMenu } from "./DeckMenu";
import { RackUnit } from "./RackUnit";
import type { Tone } from "./SourceIcon";

interface Props {
  sources: Source[]; // top first
  displays: Map<string, Display>;
  history: Map<string, number[]>;
  empty: React.ReactNode;
  /** the decks in the spotlight (empty: none), and the spotlight's colour */
  spotlight: Set<string>;
  accent?: string;
  /** a new order; settled false: only shown for now (the wheel is still turning), not yet sent to the app */
  onReorder: (keys: string[], settled?: boolean) => void;
  onSpotlight: (key: string, value: boolean) => void;
  onBypass: (key: string, value: boolean) => void;
  onShortSounds: (key: string, value: boolean) => void;
  /** a music app Sound Board can pause: may it, for what is on screen */
  onStudioPause?: (key: string, value: boolean) => void;
  onTransport: (key: string, action: TransportAction) => void;
  onFocus: (key: string, tab?: string) => void;
  onVolume: (key: string, value: number) => void;
  top?: React.ReactNode; // shown above the units: the bar for all sound
}

interface MenuAt {
  key: string;
  x: number;
  y: number;
  keyboard: boolean;
}

const FLAT = [0, 0, 0, 0, 0];

// The scroll wheel over a deck moves it, a place for each notch (a touchpad: for each WHEEL_STEP px). The deck that was
// under the pointer stays the one that moves while the wheel keeps turning, though it slides out from under the
// pointer, until the wheel rests for WHEEL_REST ms or the pointer moves on. Then the new order goes to the app, once:
// a deck passing a playing one on the way doesn't pause and play it at every notch. Shift+wheel scrolls the list.
const WHEEL_STEP = 50;
const WHEEL_REST = 450;
const WHEEL_ROAM = 24;

// No source "wins" here: whatever plays is live, whatever waits for the one above is held.
function toneOf(s: Source): Tone {
  if (s.ducked) return "duck";
  if (s.playing) return "live";
  return "idle";
}

const reducedMotion = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;

export function Rack(props: Props) {
  const { sources, displays, history, empty, spotlight, accent, onReorder, onSpotlight, onBypass, onShortSounds, onStudioPause, onTransport, onFocus, onVolume, top } = props;
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 4 } }),
    // Space picks a deck up and puts it down; Enter is the deck's tap (the spotlight), and also puts a deck down
    useSensor(KeyboardSensor, {
      coordinateGetter: sortableKeyboardCoordinates,
      keyboardCodes: { start: ["Space"], cancel: ["Escape"], end: ["Space", "Enter"] },
    }),
  );
  const [dragging, setDragging] = useState(false);
  const [menu, setMenu] = useState<MenuAt | null>(null);
  const droppedAt = useRef(-1e9); // a drop ends in a click on the deck: that click is not a tap
  const menuNow = useRef(menu);
  menuNow.current = menu;
  const closeMenu = useCallback((refocus: boolean) => {
    const m = menuNow.current;
    setMenu(null);
    if (m && refocus) document.querySelector<HTMLElement>(`[data-key="${CSS.escape(m.key)}"]`)?.focus({ preventScroll: true });
  }, []);
  const keys = sources.map((s) => s.key);
  const signature = keys.join("|");
  const keysNow = useRef(keys);
  keysNow.current = keys;
  const draggingNow = useRef(dragging);
  draggingNow.current = dragging;

  // When the order changes by itself (a new source lands on top), slide the units to their new
  // places instead of jumping. A drop the user just made is already in place, so it is skipped.
  const listRef = useRef<HTMLDivElement>(null);
  const tops = useRef(new Map<string, number>());
  const skipNext = useRef(false);
  useLayoutEffect(() => {
    const list = listRef.current;
    if (!list) return;
    const nodes = Array.from(list.querySelectorAll<HTMLElement>("[data-key]"));
    const next = new Map<string, number>();
    for (const n of nodes) next.set(n.dataset.key ?? "", n.offsetTop);
    if (!skipNext.current && !dragging && !reducedMotion()) {
      for (const n of nodes) {
        const before = tops.current.get(n.dataset.key ?? "");
        const after = next.get(n.dataset.key ?? "");
        if (before === undefined || after === undefined || Math.abs(before - after) < 1) continue;
        // still sliding from the last notch: it goes on from where it is on screen, not from where it started
        for (const a of n.getAnimations()) if (!(a instanceof CSSAnimation) && !(a instanceof CSSTransition)) a.cancel();
        n.animate([{ transform: `translateY(${before - after}px)` }, { transform: "translateY(0)" }], {
          duration: 380,
          easing: "cubic-bezier(.2,.8,.2,1)",
        });
      }
    }
    skipNext.current = false;
    tops.current = next;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [signature]);

  // the wheel (see WHEEL_STEP)
  const [lifted, setLifted] = useState<string | null>(null);
  const wheel = useRef<{ key: string; order: string[]; start: string; acc: number; x: number; y: number } | null>(null);
  const rest = useRef<number | undefined>(undefined);
  // carry: the wheel came to rest with the pointer still on the deck, so it keeps riding along if sending the order
  // moves the deck again (the "new decks" note above the rack goes away once the rack is arranged)
  const settle = useCallback(
    (carry = false) => {
      window.clearTimeout(rest.current);
      rest.current = undefined;
      const w = wheel.current;
      wheel.current = null;
      setLifted(null);
      if (!w || w.order.join("|") === w.start) return;
      const find = () => listRef.current?.querySelector<HTMLElement>(`[data-key="${CSS.escape(w.key)}"]`) ?? null;
      const from = carry ? find()?.getBoundingClientRect().top : undefined;
      onReorder(w.order, true);
      if (from !== undefined) carryPointer(find, from, undefined, 700);   // the app's answer takes a moment
    },
    [onReorder],
  );
  useEffect(() => {
    const list = listRef.current;
    if (!list) return;
    const onWheel = (e: WheelEvent) => {
      if (e.shiftKey || e.ctrlKey || draggingNow.current) return;
      let w = wheel.current;
      if (w && Math.hypot(e.clientX - w.x, e.clientY - w.y) > WHEEL_ROAM) {
        settle();
        w = null;
      }
      if (!w) {
        const unit = (e.target as Element | null)?.closest<HTMLElement>(".unit[data-key]");
        const key = unit?.dataset.key;
        if (!key) return;
        w = wheel.current = { key, order: [...keysNow.current], start: keysNow.current.join("|"), acc: 0, x: e.clientX, y: e.clientY };
      }
      e.preventDefault();
      // a deck came or went meanwhile: go on from the rack as it is now
      const shown = keysNow.current;
      if (w.order.length !== shown.length || w.order.some((k) => !shown.includes(k))) w.order = [...shown];
      const i = w.order.indexOf(w.key);
      if (i < 0) {
        settle();
        return;
      }
      const dy = e.deltaMode === 1 ? e.deltaY * 40 : e.deltaMode === 2 ? e.deltaY * 400 : e.deltaY;
      if (Math.sign(dy) !== Math.sign(w.acc)) w.acc = 0;
      w.acc += dy;
      window.clearTimeout(rest.current);
      rest.current = window.setTimeout(() => settle(true), WHEEL_REST);
      setLifted(w.key);
      if (Math.abs(w.acc) < WHEEL_STEP) return;
      const j = i + Math.sign(w.acc);
      w.acc = 0;
      if (j < 0 || j >= w.order.length) return;
      // where each deck is on screen right now, mid-slide or not, so the next slide starts there
      const base = list.getBoundingClientRect().top;
      for (const n of list.querySelectorAll<HTMLElement>("[data-key]")) tops.current.set(n.dataset.key ?? "", n.getBoundingClientRect().top - base);
      const moved = w.key;
      const find = () => list.querySelector<HTMLElement>(`[data-key="${CSS.escape(moved)}"]`);
      const from = find()?.getBoundingClientRect().top;
      w.order.splice(i, 1);
      w.order.splice(j, 0, w.key);
      onReorder([...w.order], false);
      // the pointer rides along with the deck, so it is still on it at its new place
      if (from !== undefined)
        carryPointer(find, from, (dy) => {
          if (wheel.current) wheel.current.y += dy;
        });
      requestAnimationFrame(() =>
        list.querySelector<HTMLElement>(`[data-key="${CSS.escape(moved)}"]`)?.scrollIntoView({ block: "nearest", behavior: reducedMotion() ? "auto" : "smooth" }),
      );
    };
    list.addEventListener("wheel", onWheel, { passive: false });
    return () => list.removeEventListener("wheel", onWheel);
  }, [settle, sources.length === 0]);
  useEffect(() => () => window.clearTimeout(rest.current), []);

  const onDragEnd = (e: DragEndEvent) => {
    setDragging(false);
    droppedAt.current = performance.now();
    const { active, over } = e;
    if (!over || active.id === over.id) return;
    const from = keys.indexOf(String(active.id));
    const to = keys.indexOf(String(over.id));
    if (from < 0 || to < 0) return;
    skipNext.current = true;
    onReorder(arrayMove(keys, from, to));
  };

  return (
    <section className="flex min-h-0 flex-1 flex-col">
      {top}

      <div className="min-h-0 flex-1 overflow-y-auto overflow-x-hidden pb-3 pl-2 [scrollbar-gutter:stable]">
        {sources.length === 0 ? (
          empty
        ) : (
          <DndContext
            sensors={sensors}
            collisionDetection={closestCenter}
            modifiers={[restrictToVerticalAxis, restrictToParentElement]}
            onDragStart={() => {
              setDragging(true);
              setMenu(null);
            }}
            onDragCancel={() => {
              setDragging(false);
              droppedAt.current = performance.now();
            }}
            onDragEnd={onDragEnd}
          >
            <SortableContext items={keys} strategy={verticalListSortingStrategy}>
              <div ref={listRef} className="relative flex flex-col gap-1.5">
                {sources.map((s, i) => {
                  const display = displays.get(s.key);
                  if (!display) return null;
                  const by = s.duckedBy ? displays.get(s.duckedBy) : undefined;
                  // another tab of the same site: "the YouTube tab above", not just "YouTube"
                  const sameSite = !!by && s.type === "site" && by.name === display.name;
                  return (
                    <RackUnit
                      key={s.key}
                      source={s}
                      display={display}
                      index={i}
                      tone={toneOf(s)}
                      history={history.get(s.key) ?? FLAT}
                      duckedByLabel={by ? (sameSite ? `the ${by.name} tab above` : shortLabel(by)) : undefined}
                      duckedByName={by ? (sameSite ? "the tab above" : by.name) : undefined}
                      duckedByNumber={sameSite ? `deck ${String(sources.findIndex((x) => x.key === s.duckedBy) + 1).padStart(2, "0")}` : undefined}
                      duckedByHolds={!!s.duckedBy && !!sources.find((x) => x.key === s.duckedBy)?.output?.holding}
                      spot={spotlight.size === 0 ? undefined : spotlight.has(s.key) ? "on" : "off"}
                      accent={spotlight.has(s.key) ? accent : undefined}
                      lifted={lifted === s.key}
                      onTap={() => {
                        if (dragging || performance.now() - droppedAt.current < 350) return;
                        onSpotlight(s.key, !spotlight.has(s.key));
                      }}
                      onMenu={(x, y, keyboard) => setMenu({ key: s.key, x, y, keyboard })}
                      onTransport={(a) => onTransport(s.key, a)}
                      onFocus={() => onFocus(s.key, display.tab?.id)}
                      onVolume={(v) => onVolume(s.key, v)}
                    />
                  );
                })}
              </div>
            </SortableContext>
          </DndContext>
        )}
      </div>
      {menu && (() => {
        const s = sources.find((x) => x.key === menu.key);
        const d = s && displays.get(s.key);
        if (!s || !d) return null;
        const lit = spotlight.has(s.key);
        return (
          <DeckMenu
            key={`${menu.key}@${menu.x},${menu.y}`}
            x={menu.x}
            y={menu.y}
            keyboard={menu.keyboard}
            name={d.name}
            spotlit={lit}
            others={spotlight.size - (lit ? 1 : 0)}
            bypass={s.exempt}
            shortSounds={!!s.shortSounds}
            studioPause={s.output?.canPause && onStudioPause ? s.output.pauseAllowed : undefined}
            onSpotlight={() => onSpotlight(s.key, !lit)}
            onBypass={() => onBypass(s.key, !s.exempt)}
            onShortSounds={() => onShortSounds(s.key, !s.shortSounds)}
            onStudioPause={onStudioPause && s.output ? () => onStudioPause(s.key, !s.output!.pauseAllowed) : undefined}
            onJump={() => onFocus(s.key, d.tab?.id)}
            onClose={closeMenu}
          />
        );
      })()}
    </section>
  );
}
