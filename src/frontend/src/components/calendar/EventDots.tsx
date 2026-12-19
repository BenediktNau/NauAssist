import { useEventColor } from "./eventColors";
import type { ParsedEvent } from "./utils";

interface EventDotsProps {
  events: ParsedEvent[];
  /** Höchstens so viele Punkte; weitere Termine zeigt ein „+“. */
  max?: number;
}

/**
 * Farbige Punkte für die Termine eines Tages – zeigt auf engem Raum,
 * ob und womit (Kategorie-Farbe) ein Tag belegt ist.
 */
export function EventDots({ events, max = 3 }: EventDotsProps) {
  const eventColor = useEventColor();
  const shown = events.slice(0, max);
  const more = events.length - shown.length;
  return (
    <span className="flex h-[7px] items-center justify-center gap-[3px]" aria-hidden>
      {shown.map((e) => {
        const c = eventColor(e);
        return (
          <span
            key={e.id}
            className="h-[6px] w-[6px] rounded-full"
            style={{ background: c.important ? c.bg : c.accent }}
          />
        );
      })}
      {more > 0 && (
        <span className="font-sans text-[9px] font-semibold leading-none text-nau-fg-dim">+</span>
      )}
    </span>
  );
}
