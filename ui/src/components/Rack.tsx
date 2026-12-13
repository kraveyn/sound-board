import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { restrictToParentElement, restrictToVerticalAxis } from "@dnd-kit/modifiers";
import { SortableContext, arrayMove, sortableKeyboardCoordinates, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { useCallback, useLayoutEffect, useRef, useState } from "react";
import { shortLabel, type Display } from "@/lib/naming";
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
  onReorder: (keys: string[]) => void;
  onSpotlight: (key: string, value: boolean) => void;
  onBypass: (key: string, value: boolean) => void;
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

// No source "wins" here: whatever plays is live, whatever waits for the one above is held.
function toneOf(s: Source): Tone {
  if (s.ducked) return "duck";
  if (s.playing) return "live";
  return "idle";
}

const reducedMotion = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;

export function Rack(props: Props) {
  const { sources, displays, history, empty, spotlight, accent, onReorder, onSpotlight, onBypass, onTransport, onFocus, onVolume, top } = props;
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
                      spot={spotlight.size === 0 ? undefined : spotlight.has(s.key) ? "on" : "off"}
                      accent={spotlight.has(s.key) ? accent : undefined}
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
            onSpotlight={() => onSpotlight(s.key, !lit)}
            onBypass={() => onBypass(s.key, !s.exempt)}
            onJump={() => onFocus(s.key, d.tab?.id)}
            onClose={closeMenu}
          />
        );
      })()}
    </section>
  );
}
