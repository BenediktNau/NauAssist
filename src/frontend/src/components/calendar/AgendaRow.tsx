import { format } from "date-fns";
import type { PopoverState } from "./EventPopover";
import { useEventColor } from "./eventColors";
import { EventLabel } from "./EventLabel";
import type { ParsedEvent } from "./utils";

interface AgendaRowProps {
  event: ParsedEvent;
  now: Date;
  onHoverEvent?: (state: PopoverState | null) => void;
  onClickEvent: (state: PopoverState) => void;
}

/** Eine Terminzeile der Liste: Zeit links, farbiger Block mit Titel/Ort/Kategorie rechts. */
export function AgendaRow({ event, now, onHoverEvent, onClickEvent }: AgendaRowProps) {
  const color = useEventColor()(event);
  const past = event.endDate <= now;
  const running = !event.isAllDay && event.startDate <= now && event.endDate > now;
  const time = event.isAllDay
    ? "ganztägig"
    : `${format(event.startDate, "HH:mm")}–${format(event.endDate, "HH:mm")}`;

  return (
    <button
      type="button"
      onMouseEnter={
        onHoverEvent
          ? (ev) => onHoverEvent({ event, anchor: ev.currentTarget.getBoundingClientRect(), pinned: false })
          : undefined
      }
      onMouseLeave={onHoverEvent ? () => onHoverEvent(null) : undefined}
      onClick={(ev) => onClickEvent({ event, anchor: ev.currentTarget.getBoundingClientRect(), pinned: true })}
      className={`grid w-full cursor-pointer grid-cols-[84px_1fr] items-stretch gap-3 border-none bg-transparent p-0 text-left ${
        past ? "opacity-45" : ""
      }`}
    >
      <span className="pt-2 font-mono text-[11px] tabular-nums text-nau-fg-dim">{time}</span>
      <span
        className="min-w-0 rounded-xl px-3 py-2 transition-[filter] hover:brightness-110"
        style={{ background: color.bg, color: color.fg }}
      >
        <span className={`block truncate font-sans text-[14px] leading-snug ${color.important ? "font-semibold" : "font-medium"}`}>
          <EventLabel event={event} />
        </span>
        {(event.location || event.category || running) && (
          <span className="mt-0.5 flex min-w-0 gap-2 font-sans text-[12px] opacity-80">
            {running && <span className="shrink-0 font-medium">läuft gerade</span>}
            {event.category && <span className="shrink-0">{event.category}</span>}
            {event.category && event.location && <span aria-hidden>·</span>}
            {event.location && <span className="truncate">{event.location}</span>}
          </span>
        )}
      </span>
    </button>
  );
}
