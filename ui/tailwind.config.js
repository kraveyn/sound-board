import animate from "tailwindcss-animate";

// The design system lives in src/index.css as CSS variables; this maps Tailwind's names onto it.
const color = (name) => `hsl(var(--${name}) / <alpha-value>)`;

/** @type {import('tailwindcss').Config} */
export default {
  darkMode: ["class"],
  content: ["./index.html", "./src/**/*.{ts,tsx}"],
  theme: {
    // only the sizes of the design system, so nothing else can creep in
    fontSize: {
      "2xs": "var(--text-2xs)",
      xs: "var(--text-xs)",
      sm: "var(--text-sm)",
      md: "var(--text-md)",
      base: "var(--text-base)",
      lg: "var(--text-lg)",
      xl: "var(--text-xl)",
      "2xl": "var(--text-2xl)",
    },
    extend: {
      colors: {
        ink: color("ink"),
        signal: color("signal"),
        live: color("live"),
        duck: color("duck"),
        shade: color("shade"),
        danger: color("danger"),
        "on-ink": color("on-ink"),
        // shadcn/ui tokens, mapped onto the smoked-glass palette
        border: "hsl(var(--ink) / 0.08)",
        input: "hsl(var(--ink) / 0.16)",
        ring: "hsl(var(--signal) / 0.85)",
        background: color("bg"),
        foreground: color("ink"),
        primary: { DEFAULT: color("signal"), foreground: color("on-signal"), hover: color("signal-hover") },
        secondary: { DEFAULT: "hsl(var(--ink) / 0.08)", foreground: color("ink") },
        muted: { DEFAULT: "hsl(var(--ink) / 0.06)", foreground: "hsl(var(--ink) / 0.55)" },
        accent: { DEFAULT: "hsl(var(--ink) / 0.08)", foreground: color("ink") },
      },
      fontFamily: {
        sans: ["var(--font-text)"],
        display: ["var(--font-display)"],
        code: ["var(--font-code)"],
      },
      borderRadius: { xs: "var(--r-xs)", sm: "var(--r-sm)", md: "var(--r-md)", lg: "var(--r-lg)", xl: "var(--r-xl)" },
      boxShadow: {
        pop: "var(--shadow-pop)",
        sheet: "var(--shadow-sheet)",
        lift: "var(--shadow-lift)",
      },
    },
  },
  plugins: [animate],
};
