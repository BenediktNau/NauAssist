import type { ParsedEvent } from "./utils";

/** Titel eines Termins mit Markern für „wichtig“ (!) und Serie (↻). */
export function EventLabel({ event }: { event: ParsedEvent }) {
  return (
    <>
      {event.isImportant && (
        <span className="mr-1 font-bold" aria-label="Wichtig">
          !
        </span>
      )}
      {event.isSeriesInstance && (
        <span className="mr-1 opacity-70" aria-label="Serie">
          ↻
        </span>
      )}
      {event.title}
    </>
  );
}
