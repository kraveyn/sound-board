import { clsx, type ClassValue } from "clsx";
import { twMerge } from "tailwind-merge";

export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs));
}

export function clamp(v: number, lo: number, hi: number) {
  return v < lo ? lo : v > hi ? hi : v;
}

/** "a", "a and b", "a, b +2" */
export function listNames(names: string[]) {
  if (names.length === 0) return "";
  if (names.length === 1) return names[0];
  if (names.length === 2) return `${names[0]} and ${names[1]}`;
  return `${names[0]}, ${names[1]} +${names.length - 2}`;
}

/** Choice pills (the browser picker, the fade presets) and the fade presets: short labels on pills that never wrap. */
export function pillClass(on: boolean) {
  return cn(
    "h-7 rounded-full px-3 text-sm font-medium transition-colors",
    on
      ? "bg-ink font-semibold text-on-ink"
      : "bg-ink/[0.07] text-ink/75 shadow-[inset_0_0_0_1px_hsl(var(--ink)/0.08)] hover:bg-ink/[0.12] hover:text-ink",
  );
}
