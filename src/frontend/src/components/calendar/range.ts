import { addDays, endOfMonth, endOfWeek, endOfYear, parseISO, startOfMonth, startOfWeek, startOfYear } from "date-fns";
import { isMobileViewport } from "@/hooks/useIsMobile";

export type ViewMode = "agenda" | "day" | "week" | "month" | "year";

export interface Range { from: Date; to: Date }

export const AGENDA_STEP_DAYS = 30;

/** Handy: Liste „Demnächst“ als Einstieg; Desktop und neben dem Chat: Woche. */
export function defaultView(compact: boolean): ViewMode {
  return isMobileViewport() && !compact ? "agenda" : "week";
}

/** Angezeigter und damit geladener Zeitraum; `today` (yyyy-MM-dd) ist der Beginn von „Demnächst“. */
export function computeRange(view: ViewMode, anchor: Date, agendaDays: number, today: string): Range {
  if (view === "agenda") {
    // Ab heute – „Demnächst“ hängt nicht am Anker.
    const from = parseISO(today);
    return { from, to: addDays(from, agendaDays) };
  }
  // Tagesansicht lädt die ganze Woche, damit die Wochenleiste Marker zeigen
  // und der Tageswechsel ohne Nachladen funktioniert.
  if (view === "day" || view === "week") {
    return {
      from: startOfWeek(anchor, { weekStartsOn: 1 }),
      to: endOfWeek(anchor, { weekStartsOn: 1 }),
    };
  }
  if (view === "month") {
    return {
      from: startOfWeek(startOfMonth(anchor), { weekStartsOn: 1 }),
      to: endOfWeek(endOfMonth(anchor), { weekStartsOn: 1 }),
    };
  }
  return { from: startOfYear(anchor), to: endOfYear(anchor) };
}
