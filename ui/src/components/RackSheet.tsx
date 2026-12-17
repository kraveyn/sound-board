import { DndContext, KeyboardSensor, PointerSensor, closestCenter, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { restrictToParentElement, restrictToVerticalAxis } from "@dnd-kit/modifiers";
import { SortableContext, arrayMove, sortableKeyboardCoordinates, useSortable, verticalListSortingStrategy } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import { ChevronRight, GripVertical, LayoutTemplate, X } from "lucide-react";
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import { carryPointer } from "@/lib/pointer";
import { KINDS, RACKS, complete, orderOf } from "@/lib/racks";
import type { RackKind, RackName } from "@/lib/types";
import { pillClass } from "@/lib/utils";

const WHEEL_STEP = 50; // as in the rack: one place a notch
const WHEEL_REST = 450; // the wheel is put down after this long without a turn
const WHEEL_ROAM = 24; // or once the pointer moves this far
const SEND_AFTER = 450; // a new own order goes to the app once it rests

function KindRow({ kind, n, lifted }: { kind: RackKind; n: number; lifted: boolean }) {
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({ id: kind });
  const k = KINDS[kind];
  const Icon = k.icon;
  return (
    <li
      ref={setNodeRef}
      data-kind={kind}
      data-lifted={isDragging || lifted || undefined}
      className="kind-row"
      style={{ transform: CSS.Translate.toString(transform), transition }}
      {...attributes}
      {...listeners}
      aria-roledescription="kind you can move"
      aria-label={`${n}: ${k.label}`}
    >
      <span className="kind-num">{String(n).padStart(2, "0")}</span>
      <span className="kind-tile">
        <Icon className="size-4" />
      </span>
      <span className="min-w-0 flex-1">
        <span className="block truncate text-md font-semibold text-ink/90">{k.label}</span>
        <span className="block truncate text-xs font-medium text-ink/50">{k.hint}</span>
      </span>
      <GripVertical className="kind-grip size-4 flex-none" />
    </li>
  );
}

/** Under the volume bar: opens the templates (the one in use is named in its tooltip and label). */
export function TemplateButton({ rack, onOpen }: { rack: RackName; onOpen: () => void }) {
  const name = RACKS.find((r) => r.id === rack)?.name ?? "";
  return (
    <div className="flex-none px-4 pb-2.5">
      <button
        className="template-btn callout"
        aria-haspopup="dialog"
        aria-label={`Choose your template (now: ${name})`}
        title={`In use: ${name}`}
        onClick={onOpen}
      >
        <LayoutTemplate className="size-4 flex-none opacity-70" />
        <span className="min-w-0 flex-1 whitespace-nowrap text-md font-semibold text-ink/85">Choose your template</span>
        <ChevronRight className="size-4 flex-none opacity-55" />
      </button>
    </div>
  );
}

interface Props {
  open: boolean;
  rack: RackName;
  order: RackKind[]; // the person's own order
  onChange: (rack: RackName, order: RackKind[]) => void;
  onClose: () => void;
}

/** Rack templates: which kinds of deck go above which. A pick sorts the rack at once; moving a kind makes your own. */
export function RackSheet({ open, rack, order, onChange, onClose }: Props) {
  const [pick, setPick] = useState<RackName>(rack);
  const [own, setOwn] = useState<RackKind[]>(() => complete(order));
  const [lifted, setLifted] = useState<RackKind | null>(null);
  const listRef = useRef<HTMLUListElement>(null);
  const tops = useRef(new Map<string, number>());
  const timer = useRef<number | undefined>(undefined);
  const pending = useRef<RackKind[] | null>(null);
  const shown = orderOf(pick, own);
  const shownNow = useRef(shown);
  shownNow.current = shown;

  // start from the app's choice each time the sheet opens
  useEffect(() => {
    if (!open) return;
    setPick(rack);
    setOwn(complete(order));
  }, [open]); // eslint-disable-line react-hooks/exhaustive-deps

  const flush = useCallback(() => {
    window.clearTimeout(timer.current);
    if (!pending.current) return;
    onChange("own", pending.current);
    pending.current = null;
  }, [onChange]);

  const choose = (id: RackName) => {
    flush();
    setPick(id);
    onChange(id, own);
  };

  // a kind moved (dragged, or turned with the wheel): that is your own order now
  const move = useCallback(
    (from: number, to: number) => {
      const base = shownNow.current ?? own;
      if (from === to || from < 0 || to < 0 || to >= base.length) return;
      const next = arrayMove(base, from, to);
      setOwn(next);
      setPick("own");
      pending.current = next;
      window.clearTimeout(timer.current);
      timer.current = window.setTimeout(flush, SEND_AFTER);
    },
    [own, flush],
  );
  const moveNow = useRef(move);
  moveNow.current = move;

  // rows slide to their new places after a turn of the wheel (a drag slides them itself)
  useLayoutEffect(() => {
    const list = listRef.current;
    if (!list || tops.current.size === 0) return;
    const still = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    for (const el of list.querySelectorAll<HTMLElement>("[data-kind]")) {
      const was = tops.current.get(el.dataset.kind ?? "");
      if (was === undefined || still) continue;
      const dy = was - el.getBoundingClientRect().top;
      if (Math.abs(dy) > 0.5)
        el.animate([{ transform: `translateY(${dy}px)` }, { transform: "translateY(0)" }], { duration: 220, easing: "cubic-bezier(.2,.8,.2,1)" });
    }
    tops.current.clear();
  }, [shown?.join("|")]); // eslint-disable-line react-hooks/exhaustive-deps

  // the scroll wheel over a kind moves it one place a notch, as over a deck (Shift+wheel scrolls)
  useEffect(() => {
    const list = listRef.current;
    if (!open || !list) return;
    let held: { kind: RackKind; x: number; y: number } | null = null;
    let acc = 0;
    let rest = 0;
    const put = () => {
      window.clearTimeout(rest);
      held = null;
      acc = 0;
      setLifted(null);
    };
    const onWheel = (e: WheelEvent) => {
      if (e.shiftKey || e.ctrlKey) return;
      if (held && Math.hypot(e.clientX - held.x, e.clientY - held.y) > WHEEL_ROAM) put();
      const row = (e.target as Element | null)?.closest<HTMLElement>("[data-kind]");
      if (!held && !row) return;
      e.preventDefault();
      if (!held) held = { kind: row!.dataset.kind as RackKind, x: e.clientX, y: e.clientY };
      setLifted(held.kind);
      window.clearTimeout(rest);
      rest = window.setTimeout(put, WHEEL_REST);
      const dy = e.deltaMode === 1 ? e.deltaY * 40 : e.deltaMode === 2 ? e.deltaY * 400 : e.deltaY;
      if (acc !== 0 && Math.sign(dy) !== Math.sign(acc)) acc = 0;
      acc += dy;
      if (Math.abs(acc) < WHEEL_STEP) return;
      const step = acc > 0 ? 1 : -1;
      acc = 0;
      const base = shownNow.current;
      if (!base) return;
      const from = base.indexOf(held.kind);
      const to = Math.max(0, Math.min(base.length - 1, from + step));
      if (to === from) return;
      for (const el of list.querySelectorAll<HTMLElement>("[data-kind]")) tops.current.set(el.dataset.kind ?? "", el.getBoundingClientRect().top);
      const kind = held.kind;
      const find = () => list.querySelector<HTMLElement>(`[data-kind="${kind}"]`);
      const at = find()?.getBoundingClientRect().top;
      moveNow.current(from, to);
      if (at !== undefined)
        carryPointer(find, at, (d) => {
          if (held) held.y += d;
        });
    };
    list.addEventListener("wheel", onWheel, { passive: false });
    return () => {
      list.removeEventListener("wheel", onWheel);
      put();
    };
  }, [open, pick === "newest"]); // eslint-disable-line react-hooks/exhaustive-deps

  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 4 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates, keyboardCodes: { start: ["Space", "Enter"], cancel: ["Escape"], end: ["Space", "Enter"] } }),
  );
  const onDragEnd = (e: DragEndEvent) => {
    if (!shown || !e.over || e.active.id === e.over.id) return;
    move(shown.indexOf(e.active.id as RackKind), shown.indexOf(e.over.id as RackKind));
  };

  const close = useCallback(() => {
    flush();
    onClose();
  }, [flush, onClose]);

  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !e.defaultPrevented) close();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [open, close]);

  useEffect(() => () => flush(), [flush]);

  if (!open) return null;

  return (
    <div className="absolute inset-0 z-40 flex flex-col justify-end" role="dialog" aria-modal="true" aria-label="Choose your template">
      <button className="scrim absolute inset-0 animate-in fade-in duration-200" aria-label="Close" onClick={close} />
      <div className="sheet relative max-h-[94%] overflow-y-auto overflow-x-hidden rounded-t-xl pb-4 pl-4 pr-2 pt-2.5 [scrollbar-gutter:stable] animate-in fade-in slide-in-from-bottom-8 duration-300">
        <div className="mx-auto mb-3 h-1 w-9 rounded-full bg-ink/20" />
        <div className="flex items-start gap-2">
          <div className="min-w-0 flex-1">
            <h2 className="font-display text-xl font-semibold leading-tight tracking-[-0.015em]">Choose your template</h2>
            <p className="mt-1.5 text-sm leading-[1.45] text-ink/65">
              Which kinds of deck go above which. Picking one sorts the rack now, and new decks land by it. You can still drag decks after.
            </p>
          </div>
          <button className="icon-btn -mr-1.5 -mt-1 flex-none" aria-label="Close" onClick={close}>
            <X className="size-4" />
          </button>
        </div>

        <div className="mt-3.5 flex flex-wrap items-center gap-1.5" role="radiogroup" aria-label="Templates">
          {RACKS.map((r) => (
            <button key={r.id} role="radio" aria-checked={pick === r.id} onClick={() => choose(r.id)} className={pillClass(pick === r.id) + " whitespace-nowrap"}>
              {r.id === "own" && pick !== "own" ? "Create your own" : r.name}
            </button>
          ))}
        </div>

        {shown ? (
          <>
            <DndContext sensors={sensors} collisionDetection={closestCenter} modifiers={[restrictToVerticalAxis, restrictToParentElement]} onDragEnd={onDragEnd}>
              <SortableContext items={shown} strategy={verticalListSortingStrategy}>
                <ul ref={listRef} className="relative mt-3.5 space-y-1.5 pr-2" aria-label="Kinds, highest first">
                  {shown.map((k, i) => (
                    <KindRow key={k} kind={k} n={i + 1} lifted={lifted === k} />
                  ))}
                </ul>
              </SortableContext>
            </DndContext>
            <p className="mt-3 pr-2 text-sm leading-snug text-ink/50">Drag a kind, or turn the scroll wheel over it, to make your own order.</p>
          </>
        ) : (
          <p className="mt-3.5 pr-2 text-sm leading-[1.45] text-ink/65">
            New decks go on top and music goes to the bottom. Nothing is sorted: the rack stays the way you arrange it.
          </p>
        )}
      </div>
    </div>
  );
}
