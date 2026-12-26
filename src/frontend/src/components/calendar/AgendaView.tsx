import { useEffect, useMemo, useState } from "react";
import { addDays, format, isSameDay, startOfDay } from "date-fns";
import { de } from "date-fns/locale";
import { AgendaRow } from "./AgendaRow";
import type { PopoverState } from "./EventPopover";
import type { ParsedProposal } from "./WeekView";
import { formatTime, type ParsedEvent } from "./utils";
import type { SlotInfo } from "@/api/types";

interface AgendaViewProps {
  /** Termine im geladenen Zeitraum (ab heute). */
  events: ParsedEvent[];
  /** Ende des geladenen Zeitraums (exklusiv). */
  until: Date;
  onHoverEvent?: (state: PopoverState | null) => void;
  onClickEvent: (state: PopoverState) => void;
  /** Offene Vorschläge von Nau — gestrichelt zwischen den Terminen. */
  proposals: ParsedProposal[];
  onPickProposal: (slot: SlotInfo) => void;
  onLoadMore: () => void;
  loadingMore: boolean;
}

interface DayGroup {
  day: Date;
  events: ParsedEvent[];
  proposals: ParsedProposal[];
}

/**
 * „Demnächst“: kommende Termine nach Tagen gruppiert, ohne leere Tage und Stunden.
 * Mehrtägige Ganztags-Termine erscheinen an jedem ihrer Tage.
 */
export function AgendaView({ events, until, onHoverEvent, onClickEvent, proposals, onPickProposal, onLoadMore, loadingMore }: AgendaViewProps) {
  const now = useNow();
  const today = startOfDay(now);

  const groups = useMemo<DayGroup[]>(() => {
    const byDay = new Map<number, ParsedEvent[]>();
    const add = (day: Date, e: ParsedEvent) => {
      const k = day.getTime();
      const list = byDay.get(k);
      if (list) list.push(e);
      else byDay.set(k, [e]);
    };
    for (const e of events) {
      if (e.endDate <= today) continue;
      if (e.isAllDay) {
        for (let d = startOfDay(e.startDate < today ? today : e.startDate); d < e.endDate && d < until; d = addDays(d, 1)) {
          add(d, e);
        }
      } else {
        add(startOfDay(e.startDate < today ? today : e.startDate), e);
      }
    }
    const proposalsOn = new Map<number, ParsedProposal[]>();
    for (const p of proposals) {
      if (p.startDate < today || p.startDate >= until) continue;
      const k = startOfDay(p.startDate).getTime();
      proposalsOn.set(k, [...(proposalsOn.get(k) ?? []), p]);
      if (!byDay.has(k)) byDay.set(k, []);
    }
    return [...byDay.entries()]
      .sort(([a], [b]) => a - b)
      .map(([k, list]) => ({
        day: new Date(k),
        proposals: proposalsOn.get(k) ?? [],
        events: list.sort((a, b) => {
          if (a.isAllDay !== b.isAllDay) return a.isAllDay ? -1 : 1;
          return a.startDate.getTime() - b.startDate.getTime();
        }),
      }));
  }, [events, proposals, today, until]);

  const hasToday = groups.length > 0 && isSameDay(groups[0].day, today);

  return (
    <div className="flex flex-col gap-5">
      {!hasToday && (
        <section>
          <DayHeading day={today} today={today} />
          <p className="font-sans text-sm text-nau-fg-dim">Heute steht nichts mehr an.</p>
        </section>
      )}

      {groups.map((g) => (
        <section key={g.day.getTime()}>
          <DayHeading day={g.day} today={today} />
          <ul className="flex flex-col gap-1.5">
            {g.events.map((e) => (
              <li key={`${e.id}-${g.day.getTime()}`}>
                <AgendaRow event={e} now={now} onHoverEvent={onHoverEvent} onClickEvent={onClickEvent} />
              </li>
            ))}
            {g.proposals.map((p) => (
              <li key={`p-${p.slot.start}-${p.slot.note}`}>
                <button
                  type="button"
                  onClick={() => onPickProposal(p.slot)}
                  className="flex min-h-12 w-full cursor-pointer items-center gap-3 rounded-xl border-2 border-dashed border-nau-accent/60 bg-nau-accent/[0.08] px-3 py-2 text-left font-sans"
                >
                  <span className="shrink-0 text-[13px] text-nau-accent">
                    {formatTime(p.startDate)} bis {formatTime(p.endDate)}
                  </span>
                  <span className="min-w-0 flex-1 truncate text-sm text-nau-fg">{p.slot.note}</span>
                  <span className="shrink-0 text-[13px] text-nau-accent">Vorschlag</span>
                </button>
              </li>
            ))}
          </ul>
        </section>
      ))}

      {groups.length === 0 && (
        <p className="font-sans text-sm text-nau-fg-dim">
          Bis {format(addDays(until, -1), "d. MMMM", { locale: de })} sind keine Termine eingetragen.
        </p>
      )}

      <button
        type="button"
        onClick={onLoadMore}
        disabled={loadingMore}
        className="self-center cursor-pointer rounded-xl border border-nau-line bg-transparent px-4 py-2 font-sans text-sm text-nau-fg-dim hover:text-nau-fg disabled:opacity-50"
      >
        {loadingMore ? "Lade …" : "Weitere 30 Tage"}
      </button>
    </div>
  );
}

function DayHeading({ day, today }: { day: Date; today: Date }) {
  const diff = Math.round((day.getTime() - today.getTime()) / 86_400_000);
  const label = diff === 0 ? "Heute" : diff === 1 ? "Morgen" : format(day, "EEEE", { locale: de });
  const isToday = diff === 0;
  return (
    <h3 className="mb-2 flex items-baseline gap-2 font-sans">
      <span className={`text-[15px] font-semibold ${isToday ? "text-nau-accent" : "text-nau-fg"}`}>{label}</span>
      <span className="text-[13px] text-nau-fg-dim">{format(day, "d. MMMM", { locale: de })}</span>
    </h3>
  );
}

function useNow(): Date {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const id = window.setInterval(() => setNow(new Date()), 60_000);
    return () => window.clearInterval(id);
  }, []);
  return now;
}
