/** The Sound Board mark: three stacked bars. The lit top one wins; the ones below step back.
 *  The view starts where the bars do, so the mark sits right on the edge it is placed at. */
export function Logo({ className }: { className?: string }) {
  return (
    <svg viewBox="1.5 0 16 16" className={className} aria-hidden="true">
      <rect x="1.5" y="3.1" width="9" height="2.1" rx="1.05" style={{ fill: "hsl(var(--signal))" }} />
      <rect x="1.5" y="6.95" width="6.4" height="2.1" rx="1.05" style={{ fill: "hsl(var(--ink))" }} fillOpacity="0.8" />
      <rect x="1.5" y="10.8" width="4.2" height="2.1" rx="1.05" style={{ fill: "hsl(var(--ink))" }} fillOpacity="0.4" />
    </svg>
  );
}
