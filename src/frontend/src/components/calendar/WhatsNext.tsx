import { useMemo } from "react";
import { format } from "date-fns";
import { de } from "date-fns/locale";
import { NotConnectedError } from "@/api/calendar";
import { useTodayEventsQuery } from "@/hooks/queries";
import { parseEvents, type ParsedEvent } from "./utils";
import type { PopoverState } from "./EventPopover";
import { AgendaRow } from "./AgendaRow";
import { Bone } from "@/components/nau/Skeleton";

interface WhatsNextProps {
  onHoverEvent: (state: PopoverState | null) => void;
  onClickEvent: (state: PopoverState) => void;
}

export function WhatsNext({ onHoverEvent, onClickEvent }: WhatsNextProps) {
  const query = useTodayEventsQuery();
  // Nicht verbunden → wie "keine Termine" behandeln (Board zeigt den Hinweis).
  const notConnected = query.error instanceof NotConnectedError;
  const raw = useMemo(
    () => (notConnected ? [] : (query.data ?? [])),
    [notConnected, query.data],
  );
  const errorMessage =
    query.error && !notConnected ? query.error.message : null;

  const items = useMemo(() => {
    const now = new Date();
    return parseEvents(raw)
      .filter((e) => e.endDate > now)
      .sort((a, b) => a.startDate.getTime() - b.startDate.getTime());
  }, [raw]);

  const dateLabel = format(new Date(), "EEEE, d. MMMM", { locale: de });

  return (
    <div className="rounded-2xl border border-nau-line bg-nau-bg-alt p-4">
      <div className="mb-3 flex items-center justify-between">
        <span className="font-sans text-[15px] font-semibold text-nau-fg">Heute</span>
        <span className="font-sans text-[12px] text-nau-fg-dim">{dateLabel}</span>
      </div>

      {query.isPending ? (
        <div role="status" aria-label="Lade Termine" className="nau-skeleton flex flex-col gap-1.5">
          <Bone className="h-12 rounded-xl" />
          <Bone className="h-12 rounded-xl" />
        </div>
      ) : errorMessage ? (
        <div className="font-mono text-[10px] tracking-mono text-nau-danger">
          // {errorMessage}
        </div>
      ) : items.length === 0 ? (
        <div className="font-sans text-sm text-nau-fg-dim">Heute steht nichts mehr an.</div>
      ) : (
        <ul className="flex flex-col gap-1.5">
          {items.map((e) => (
            <li key={e.id}>
              <WhatsNextItem
                event={e}
                onHoverEvent={onHoverEvent}
                onClickEvent={onClickEvent}
              />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

interface WhatsNextItemProps {
  event: ParsedEvent;
  onHoverEvent: (state: PopoverState | null) => void;
  onClickEvent: (state: PopoverState) => void;
}

function WhatsNextItem({ event, onHoverEvent, onClickEvent }: WhatsNextItemProps) {
  return <AgendaRow event={event} now={new Date()} onHoverEvent={onHoverEvent} onClickEvent={onClickEvent} />;
}
