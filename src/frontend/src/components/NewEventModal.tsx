import { useMemo } from "react";
import { EventEditor } from "./calendar/EventEditor";

interface NewEventModalProps {
  open: boolean;
  onClose: () => void;
  /** Wird nach erfolgreichem Anlegen aufgerufen (z.B. um Kalender-Reload zu triggern). */
  onCreated: () => void;
}

function nowRoundedToQuarter(): Date {
  const d = new Date();
  d.setSeconds(0, 0);
  d.setMinutes(Math.ceil(d.getMinutes() / 15) * 15);
  return d;
}

/** `/termin`-Command: öffnet den gemeinsamen Termin-Editor ab der nächsten Viertelstunde. */
export function NewEventModal({ open, onClose, onCreated }: NewEventModalProps) {
  const state = useMemo(() => {
    if (!open) return null;
    const start = nowRoundedToQuarter();
    return { mode: "create" as const, start, end: new Date(start.getTime() + 60 * 60_000) };
  }, [open]);

  return <EventEditor state={state} onClose={onClose} onSaved={() => onCreated()} />;
}
