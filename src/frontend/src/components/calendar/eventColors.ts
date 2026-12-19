import { createContext, useCallback, useContext } from "react";
import type { EventCategory } from "@/api/calendar";
import type { ParsedEvent } from "./utils";

export interface EventColor {
  /** Gefüllter Block-Hintergrund. */
  bg: string;
  /** Lesbare Vordergrundfarbe auf `bg`. */
  fg: string;
  /** Kräftiger Akzent (Punkt in Listen, Marker). */
  accent: string;
  /** Wichtiger Termin: kräftiger, fett, mit „!“. */
  important: boolean;
}

interface Swatch {
  name: string;
  /** Normaler Block: gedämpft. */
  bg: string;
  fg: string;
  accent: string;
  /** Wichtiger Block: voll gesättigt. */
  strongBg: string;
  strongFg: string;
}

/**
 * Zehn klar unterscheidbare Farben für das dunkle Theme. Die Reihenfolge ist
 * gleichzeitig die Vergabe-Reihenfolge für neue Kategorien – benachbarte
 * Einträge liegen bewusst weit auseinander im Farbkreis.
 */
export const PALETTE: Swatch[] = [
  { name: "Blau", bg: "#1f3a63", fg: "#d6e4ff", accent: "#5b9bff", strongBg: "#3b82f6", strongFg: "#ffffff" },
  { name: "Grün", bg: "#1d4a35", fg: "#d3f5e2", accent: "#34d399", strongBg: "#10b981", strongFg: "#04120b" },
  { name: "Orange", bg: "#5a3415", fg: "#ffe3c7", accent: "#fb923c", strongBg: "#f97316", strongFg: "#1a0b00" },
  { name: "Violett", bg: "#3d2c6b", fg: "#e7defe", accent: "#a78bfa", strongBg: "#8b5cf6", strongFg: "#ffffff" },
  { name: "Rot", bg: "#5c2026", fg: "#ffd9dc", accent: "#f87171", strongBg: "#ef4444", strongFg: "#ffffff" },
  { name: "Türkis", bg: "#164a4f", fg: "#cff7f7", accent: "#2dd4bf", strongBg: "#14b8a6", strongFg: "#021412" },
  { name: "Pink", bg: "#5a2148", fg: "#ffd9f1", accent: "#f472b6", strongBg: "#ec4899", strongFg: "#ffffff" },
  { name: "Gelb", bg: "#4d4214", fg: "#fbf0c2", accent: "#eab308", strongBg: "#eab308", strongFg: "#141000" },
  { name: "Limette", bg: "#334a16", fg: "#e6f8cc", accent: "#a3e635", strongBg: "#84cc16", strongFg: "#0c1400" },
  { name: "Indigo", bg: "#272f66", fg: "#dde0ff", accent: "#818cf8", strongBg: "#6366f1", strongFg: "#ffffff" },
];

/** Termine ohne Kategorie: neutrales Grau – macht sichtbar, was noch nicht eingeordnet ist. */
const NEUTRAL: Swatch = {
  name: "Grau",
  bg: "#2a2a2c",
  fg: "#d4d4d2",
  accent: "#8a8a88",
  strongBg: "#e5e5e3",
  strongFg: "#0a0a0a",
};

export function swatch(colorIndex: number): Swatch {
  return PALETTE[((colorIndex % PALETTE.length) + PALETTE.length) % PALETTE.length];
}

function hashString(value: string): number {
  let h = 0;
  for (let i = 0; i < value.length; i++) {
    h = (Math.imul(h, 31) + value.charCodeAt(i)) | 0;
  }
  return Math.abs(h);
}

export interface CategoryColorContext {
  /** Kategorien des Nutzers; leer = keine Kategorien (z. B. Google). */
  categories: EventCategory[];
  /** true = Kategorien werden unterstützt (CalDAV) → Termine ohne Kategorie sind grau. */
  supported: boolean;
}

export const CategoryColors = createContext<CategoryColorContext>({ categories: [], supported: false });

function toColor(s: Swatch, important: boolean): EventColor {
  return important
    ? { bg: s.strongBg, fg: s.strongFg, accent: s.accent, important: true }
    : { bg: s.bg, fg: s.fg, accent: s.accent, important: false };
}

/** Farbe eines Termins: nach Kategorie (CalDAV) bzw. nach Titel (andere Anbieter). */
export function colorFor(event: ParsedEvent, ctx: CategoryColorContext): EventColor {
  const important = event.isImportant === true;
  if (ctx.supported) {
    const cat = event.category
      ? ctx.categories.find((c) => c.name.toLowerCase() === event.category!.toLowerCase())
      : undefined;
    return toColor(cat ? swatch(cat.colorIndex) : NEUTRAL, important);
  }
  const key = event.title?.trim() || event.id;
  return toColor(PALETTE[hashString(key) % PALETTE.length], important);
}

export function categoryColor(name: string | null | undefined, ctx: CategoryColorContext): string {
  const cat = name ? ctx.categories.find((c) => c.name.toLowerCase() === name.toLowerCase()) : undefined;
  return cat ? swatch(cat.colorIndex).accent : NEUTRAL.accent;
}

export function useEventColor(): (event: ParsedEvent) => EventColor {
  const ctx = useContext(CategoryColors);
  return useCallback((event: ParsedEvent) => colorFor(event, ctx), [ctx]);
}

export function useCategoryContext(): CategoryColorContext {
  return useContext(CategoryColors);
}
