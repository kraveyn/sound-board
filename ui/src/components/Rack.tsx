import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { restrictToParentElement, restrictToVerticalAxis } from "@dnd-kit/modifiers";
import { SortableContext, arrayMove, sortableKeyboardCoordinates, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { useLayoutEffect, useRef, useState } from "react";
import { shortLabel, type Display } from "@/lib/naming";
import type { Source } from "@/lib/types";
import { RackUnit } from "./RackUnit";
import type { Tone } from "./SourceIcon";

interface Props {
  sources: Source[]; // top first
  displays: Map<string, Display>;
  history: Map<string, number[]>;
  empty: React.ReactNode;
  onReorder: (keys: string[]) => void;
  onBypass: (key: string, value: boolean) => void;
  onFocus: (key: string, tab?: string) => void;
  onVolume: (key: string, value: number) => void;
  top?: React.ReactNode; // shown above the units: the bar for all sound
}

const FLAT = [0, 0, 0, 0, 0];

// No source "wins" here: whatever plays is live, whatever waits for the one above is held.
function toneOf(s: Source): Tone {
  if (s.ducked) return "duck";
  if (s.playing) return "live";
  return "idle";
}

const reducedMotion = () => window.matchMedia?.("(prefers-reduced-motion: reduce)").matches ?? false;

export function Rack({ sources, displays, history, empty, onReorder, onBypass, onFocus, onVolume, top }: Props) {
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 4 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );
  const [dragging, setDragging] = useState(false);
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
            onDragStart={() => setDragging(true)}
            onDragCancel={() => setDragging(false)}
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
                      onBypass={(v) => onBypass(s.key, v)}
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
    </section>
  );
}
