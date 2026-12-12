import animate from "tailwindcss-animate";

/** @type {import('tailwindcss').Config} */
export default {
  darkMode: ["class"],
  content: ["./index.html", "./src/**/*.{ts,tsx}"],
  theme: {
    extend: {
      colors: {
        ink: "rgb(var(--ink) / <alpha-value>)",
        signal: "rgb(var(--signal) / <alpha-value>)",
        live: "rgb(var(--live) / <alpha-value>)",
        duck: "rgb(var(--duck) / <alpha-value>)",
        // shadcn/ui tokens, mapped onto the smoked-glass palette
        border: "rgb(var(--ink) / 0.08)",
        input: "rgb(var(--ink) / 0.16)",
        ring: "rgb(var(--signal) / 0.6)",
        background: "rgb(var(--bg) / <alpha-value>)",
        foreground: "rgb(var(--ink) / <alpha-value>)",
        primary: { DEFAULT: "rgb(var(--signal) / <alpha-value>)", foreground: "rgb(var(--on-signal) / <alpha-value>)" },
        secondary: { DEFAULT: "rgb(var(--ink) / 0.08)", foreground: "rgb(var(--ink) / <alpha-value>)" },
        muted: { DEFAULT: "rgb(var(--ink) / 0.06)", foreground: "rgb(var(--ink) / 0.55)" },
        accent: { DEFAULT: "rgb(var(--ink) / 0.08)", foreground: "rgb(var(--ink) / <alpha-value>)" },
      },
      fontFamily: {
        sans: ['"Segoe UI Variable Text"', '"Segoe UI"', "system-ui", "sans-serif"],
        display: ['"Segoe UI Variable Display"', '"Segoe UI"', "system-ui", "sans-serif"],
      },
      borderRadius: { lg: "11px", md: "9px", sm: "7px" },
    },
  },
  plugins: [animate],
};
