/** A colour theme from themes.css (applied as <html data-theme="…">); "blue" is the base look with no attribute. */
export interface ThemeInfo {
  id: string;
  name: string;
  /** Background and accent, for the picker's swatch. */
  bg: string;
  accent: string;
}

export const THEMES: ThemeInfo[] = [
  { id: "foreman", name: "Foreman", bg: "#1a0a11", accent: "#ffd447" },
  { id: "ember", name: "Ember forge", bg: "#120c0a", accent: "#ff7a45" },
  { id: "grove", name: "Mossy grove", bg: "#0e1410", accent: "#e0bc5e" },
  { id: "astral", name: "Astral", bg: "#0d0b1a", accent: "#c08bff" },
  { id: "royal", name: "Royal velvet", bg: "#160b10", accent: "#e6c068" },
  { id: "runic", name: "Runic abyss", bg: "#071214", accent: "#3ee6e0" },
  { id: "terminal", name: "Terminal", bg: "#050a06", accent: "#39ff6a" },
  { id: "heavens", name: "Heavenly flame", bg: "#060e0d", accent: "#3fe0b0" },
  { id: "frost", name: "Frostbite", bg: "#eef4f8", accent: "#0e7490" },
  { id: "sakura", name: "Sakura", bg: "#fdf6f7", accent: "#be185d" },
  { id: "blue", name: "Borring blue", bg: "#0f1319", accent: "#7aa2f7" },
];

const KEY = "melvor-calc.theme";
const BASE = "blue";
const DEFAULT = "foreman";

/** The saved theme (Foreman when none or unknown). */
export function loadTheme(): string {
  try {
    const id = localStorage.getItem(KEY);
    return id && THEMES.some((t) => t.id === id) ? id : DEFAULT;
  } catch {
    return DEFAULT;
  }
}

/** Applies a theme to the document and remembers it. */
export function applyTheme(id: string): void {
  const root = document.documentElement;
  if (id === BASE) root.removeAttribute("data-theme");
  else root.setAttribute("data-theme", id);
  try {
    localStorage.setItem(KEY, id);
  } catch {
    /* storage unavailable: the theme still applies for this session */
  }
}
