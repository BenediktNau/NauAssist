import { format, isSameDay, parseISO } from "date-fns";
import { de } from "date-fns/locale";

/** „Dienstag, 14. Januar, 10:00 bis 11:00 Uhr“ */
export function formatSlotRange(slot: { start: string; end: string }): string {
  const start = parseISO(slot.start);
  const end = parseISO(slot.end);
  const day = format(start, "EEEE, d. MMMM, HH:mm", { locale: de });
  return isSameDay(start, end) ? `${day} bis ${format(end, "HH:mm")} Uhr` : `${day} Uhr bis ${format(end, "d. MMMM, HH:mm", { locale: de })} Uhr`;
}
