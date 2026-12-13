import { Children, isValidElement, useLayoutEffect, useRef, useState } from "react";
import { cn } from "@/lib/utils";

/** The words of a piece of markup, to tell when the wordings changed */
function words(node: React.ReactNode): string {
  if (node == null || typeof node === "boolean") return "";
  if (typeof node === "string" || typeof node === "number") return String(node);
  if (Array.isArray(node)) return node.map(words).join("");
  if (isValidElement<{ children?: React.ReactNode }>(node)) return Children.toArray(node.props.children).map(words).join("");
  return "";
}

/**
 * One line that says as much as fits. Give it wordings from the longest to the shortest: it shows the first that fits
 * on one line, and only the last one is ever cut off with "…". Room changes with the window and with Windows' Text
 * size setting (at 120% the widget's page is 293 px wide instead of 352), so it measures again when its room or its
 * wordings change. Hidden copies of the wordings give their natural widths; screen readers get the one shown.
 */
export function Fit({ options, className, title }: { options: React.ReactNode[]; className?: string; title?: string }) {
  const box = useRef<HTMLSpanElement>(null);
  const probes = useRef<(HTMLSpanElement | null)[]>([]);
  const [shown, setShown] = useState(0);
  const key = options.map(words).join("\u0001");
  const count = options.length;

  useLayoutEffect(() => {
    const el = box.current;
    if (!el || count < 2) return;
    const pick = () => {
      const room = el.clientWidth;
      let i = count - 1;
      for (let k = 0; k < count; k++) {
        const w = probes.current[k]?.getBoundingClientRect().width ?? Infinity;
        if (w <= room + 0.5) { i = k; break; }
      }
      setShown((was) => (was === i ? was : i));
    };
    pick();
    const ro = new ResizeObserver(pick);
    ro.observe(el);
    return () => ro.disconnect();
  }, [key, count]);

  return (
    <span className={cn("relative block min-w-0", className)} title={title}>
      <span ref={box} className="block truncate">
        {options[Math.min(shown, count - 1)]}
      </span>
      {count > 1 && (
        // a zero-size holder, so the copies never make anything scroll
        <span aria-hidden="true" className="pointer-events-none invisible absolute left-0 top-0 h-0 w-0 overflow-clip">
          {options.map((o, k) => (
            <span key={k} ref={(n) => { probes.current[k] = n; }} className="absolute left-0 top-0 whitespace-nowrap">
              {o}
            </span>
          ))}
        </span>
      )}
    </span>
  );
}
