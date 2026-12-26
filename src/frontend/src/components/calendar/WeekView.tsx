import { useLayoutEffect, useMemo, useRef, useState } from "react";
import { useNow } from "@/hooks/useNow";
import {
  addDays,
  differenceInCalendarDays,
  differenceInMinutes,
  format,
  isSameDay,
  isToday,
  startOfDay,
} from "date-fns";
import { de } from "date-fns/locale";
import {
  computeGridRange,
  eventsForDay,
  formatTime,
  layoutDay,
  timedEventsForDay,
  type AllDayEvent,
  type ParsedEvent,
  type TimedEvent,
} from "./utils";
import { useEventColor } from "./eventColors";
import { useCreateDrag } from "./useCreateDrag";
import { EventLabel } from "./EventLabel";
import { EventDots } from "./EventDots";
import type { PopoverState } from "./EventPopover";
import type { SlotInfo } from "@/api/types";

export interface ParsedProposal {
  slot: SlotInfo;
  startDate: Date;
  endDate: Date;
}

interface WeekViewProps {
  weekStart: Date;
  events: ParsedEvent[];
  workingHoursStart: string;
  workingHoursEnd: string;
  rowHeight?: number;
  onHoverEvent: (state: PopoverState | null) => void;
  onClickEvent: (state: PopoverState) => void;
  proposals?: ParsedProposal[];
  onPickProposal?: (slot: SlotInfo) => void;
  /** Klick/Ziehen auf freie Fläche → neuer Termin in diesem Zeitraum. */
  onCreateAt?: (start: Date, end: Date) => void;
  /** Verfügbare Höhe in px: Stundenhöhe so wählen, dass das Raster sie ausfüllt. */
  fitHeight?: number;
  /**
   * Handy: nur so viele Tagesspalten gleichzeitig zeigen (breit genug zum Lesen);
   * der Rest der Woche ist seitlich wischbar, eine Wochenleiste gibt den Überblick.
   */
  visibleDays?: number;
  /** Handy: Woche am Sonntag statt am Montag aufschlagen (rückwärts hineingewischt). */
  startAtEnd?: boolean;
}

const DEFAULT_ROW_HEIGHT = 44;
const HOUR_LABEL_WIDTH = 40;
const ALL_DAY_LANE_HEIGHT = 22;
const ALL_DAY_PAD = 6;
const MIN_FIT_ROW = 30;

export function WeekView({
  weekStart,
  events,
  workingHoursStart,
  workingHoursEnd,
  rowHeight: rowHeightProp = DEFAULT_ROW_HEIGHT,
  onHoverEvent,
  onClickEvent,
  proposals,
  onPickProposal,
  onCreateAt,
  fitHeight,
  visibleDays,
  startAtEnd = false,
}: WeekViewProps) {
  const eventColor = useEventColor();
  const days = useMemo(
    () => Array.from({ length: 7 }, (_, i) => addDays(weekStart, i)),
    [weekStart],
  );

  const weekEnd = useMemo(() => addDays(weekStart, 7), [weekStart]);

  const timedEvents = useMemo(
    () => events.filter((e): e is TimedEvent => !e.isAllDay),
    [events],
  );

  const allDayInWeek = useMemo(
    () =>
      events.filter(
        (e): e is AllDayEvent =>
          e.isAllDay && e.startDate < weekEnd && e.endDate > weekStart,
      ),
    [events, weekStart, weekEnd],
  );

  const allDayLayout = useMemo(
    () => layoutAllDay(allDayInWeek, weekStart, weekEnd),
    [allDayInWeek, weekStart, weekEnd],
  );

  // Proposals werden in die Grid-Range einbezogen, damit der Sichtbereich sie umfasst
  // auch wenn sie außerhalb der Working-Hours liegen.
  const eventsForRange = useMemo(() => {
    if (!proposals || proposals.length === 0) return timedEvents;
    const synthetic: TimedEvent[] = proposals.map((p, i) => ({
      id: `__proposal_${i}`,
      title: "",
      start: p.slot.start,
      end: p.slot.end,
      description: null,
      location: null,
      isAllDay: false,
      isSeriesInstance: false,
      startDate: p.startDate,
      endDate: p.endDate,
    }));
    return [...timedEvents, ...synthetic];
  }, [timedEvents, proposals]);

  const range = useMemo(
    () => computeGridRange(workingHoursStart, workingHoursEnd, eventsForRange),
    [workingHoursStart, workingHoursEnd, eventsForRange],
  );

  const hours = useMemo(
    () => Array.from({ length: range.endHour - range.startHour }, (_, i) => range.startHour + i),
    [range],
  );

  // Kopfzeile + Ganztagsbereich gehen von der verfügbaren Höhe ab.
  const chrome = 56 + (allDayLayout.lanes > 0 ? allDayLayout.lanes * ALL_DAY_LANE_HEIGHT + ALL_DAY_PAD * 2 + 1 : 0);
  const rowHeight = fitHeight
    ? Math.max(MIN_FIT_ROW, Math.floor((fitHeight - chrome) / Math.max(1, hours.length)))
    : rowHeightProp;
  const minutesInGrid = (range.endHour - range.startHour) * 60;
  const gridHeight = hours.length * rowHeight;
  const minuteToY = (m: number) => ((m - range.startHour * 60) / minutesInGrid) * gridHeight;
  const yToMinute = (y: number) =>
    Math.max(0, Math.min(24 * 60, range.startHour * 60 + (y / gridHeight) * minutesInGrid));

  const todayInWeek = days.some((d) => isToday(d));
  const nowY = useNowY(todayInWeek, minuteToY, range);

  // Handy: seitlich wischbares Raster mit `visibleDays` sichtbaren Spalten.
  const paged = visibleDays !== undefined && visibleDays < 7;
  const scrollerRef = useRef<HTMLDivElement | null>(null);
  const [firstVisible, setFirstVisible] = useState(0);
  const maxFirst = paged ? 7 - visibleDays : 0;
  const columnWidth = (el: HTMLElement) =>
    (el.clientWidth - HOUR_LABEL_WIDTH) / (visibleDays ?? 7);

  // Beim Wochenwechsel: heute nach vorn holen, sonst am Montag beginnen — bzw.
  // am Wochenende, wenn man rückwärts aus der Folgewoche hereinwischt.
  const weekStartMs = weekStart.getTime();
  const placedWeek = useRef<number | null>(null);
  useLayoutEffect(() => {
    const el = scrollerRef.current;
    if (!el || !paged || placedWeek.current === weekStartMs) return;
    placedWeek.current = weekStartMs; // Beim Zurückkehren auf die Seite bleibt der Stand.
    const todayIdx = Array.from({ length: 7 }, (_, i) => addDays(new Date(weekStartMs), i)).findIndex(
      (d) => isToday(d),
    );
    const idx = startAtEnd ? maxFirst : Math.min(Math.max(todayIdx, 0), maxFirst);
    el.scrollLeft = idx * columnWidth(el);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [weekStartMs, paged, maxFirst]);

  const handleScroll = paged
    ? (ev: React.UIEvent<HTMLDivElement>) => {
        const el = ev.currentTarget;
        const idx = Math.min(maxFirst, Math.max(0, Math.round(el.scrollLeft / columnWidth(el))));
        setFirstVisible((prev) => (prev === idx ? prev : idx));
      }
    : undefined;

  const scrollToDay = (i: number) => {
    const el = scrollerRef.current;
    if (!el) return;
    // Getippten Tag möglichst in die Mitte der sichtbaren Spalten holen.
    const idx = Math.min(maxFirst, Math.max(0, i - Math.floor((visibleDays ?? 7) / 2)));
    el.scrollTo({ left: idx * columnWidth(el), behavior: "smooth" });
  };

  return (
    <div className={`rounded-2xl border border-nau-line bg-nau-bg-alt ${paged ? "overflow-hidden" : ""}`}>
      {paged && (
        <div className="grid grid-cols-7 gap-0.5 border-b border-nau-line px-1 py-1">
          {days.map((d, i) => {
            const today = isToday(d);
            const visible = i >= firstVisible && i < firstVisible + visibleDays;
            const dayEvents = eventsForDay(events, d);
            return (
              <button
                key={d.toISOString()}
                type="button"
                onClick={() => scrollToDay(i)}
                aria-label={`${format(d, "EEEE, d. MMMM", { locale: de })}, ${
                  dayEvents.length === 1 ? "1 Termin" : `${dayEvents.length} Termine`
                }`}
                className="flex cursor-pointer flex-col items-center gap-0.5 rounded-lg border-none pb-1.5 pt-1 transition-colors"
                style={{ background: visible ? "rgba(255,255,255,0.07)" : "transparent" }}
              >
                <span
                  className="font-sans text-[11px]"
                  style={{ color: today ? "#facc15" : "#888885" }}
                >
                  {format(d, "EEEEEE", { locale: de })}
                </span>
                <span
                  className="flex h-6 w-6 items-center justify-center rounded-full font-sans text-[13px] tabular-nums"
                  style={{
                    background: today ? "#facc15" : "transparent",
                    color: today ? "#0a0a0a" : "#f5f5f4",
                    fontWeight: today ? 600 : 400,
                  }}
                >
                  {format(d, "d")}
                </span>
                <EventDots events={dayEvents} />
              </button>
            );
          })}
        </div>
      )}
      <div
        ref={scrollerRef}
        onScroll={handleScroll}
        className={paged ? "nau-no-scrollbar snap-x snap-mandatory overflow-x-auto overscroll-x-contain" : ""}
        style={paged ? { scrollPaddingLeft: HOUR_LABEL_WIDTH } : undefined}
      >
      <div
        style={
          paged
            ? { width: `calc(${HOUR_LABEL_WIDTH}px + (100% - ${HOUR_LABEL_WIDTH}px) * ${7 / visibleDays})` }
            : undefined
        }
      >
      <div
        className="grid border-b border-nau-line"
        style={{ gridTemplateColumns: `${HOUR_LABEL_WIDTH}px repeat(7, minmax(0, 1fr))` }}
      >
        <span className="sticky left-0 z-30 bg-nau-bg-alt" />
        {days.map((d) => {
          const today = isToday(d);
          if (paged) {
            return (
              <div
                key={d.toISOString()}
                className="snap-start border-l border-nau-line py-1.5 text-center font-sans text-[12px]"
                style={{ color: today ? "#facc15" : "#c9c9c6", fontWeight: today ? 600 : 400 }}
              >
                {format(d, "EEEEEE d.M.", { locale: de })}
              </div>
            );
          }
          return (
            <div
              key={d.toISOString()}
              className="flex flex-col items-center gap-0.5 border-l border-nau-line py-1.5"
            >
              <span
                className="font-mono text-[9px] tracking-mono"
                style={{ color: today ? "#facc15" : "#888885" }}
              >
                {format(d, "EEEEEE", { locale: de }).toUpperCase()}
              </span>
              <span
                className="flex h-6 w-6 items-center justify-center rounded-full font-mono text-[12px] tabular-nums"
                style={{
                  background: today ? "#facc15" : "transparent",
                  color: today ? "#0a0a0a" : "#f5f5f4",
                  fontWeight: today ? 600 : 400,
                }}
              >
                {format(d, "d")}
              </span>
            </div>
          );
        })}
      </div>

      {allDayLayout.lanes > 0 && (
        <div
          className="relative grid border-b border-nau-line"
          style={{
            gridTemplateColumns: `${HOUR_LABEL_WIDTH}px repeat(7, minmax(0, 1fr))`,
            gridTemplateRows: `repeat(${allDayLayout.lanes}, ${ALL_DAY_LANE_HEIGHT}px)`,
            paddingTop: ALL_DAY_PAD,
            paddingBottom: ALL_DAY_PAD,
          }}
        >
          <div
            className="sticky left-0 z-30 self-stretch bg-nau-bg-alt px-2 pt-0.5 font-mono text-[9px] tracking-mono text-nau-fg-dim"
            style={{
              gridColumn: "1 / 2",
              gridRow: `1 / span ${allDayLayout.lanes}`,
            }}
          >
            ALL-DAY
          </div>

          {/* day-column dividers so the borders run through the all-day area */}
          {days.map((_d, di) => (
            <div
              key={`div-${di}`}
              className="border-l border-nau-line"
              style={{
                gridColumn: `${di + 2} / span 1`,
                gridRow: `1 / span ${allDayLayout.lanes}`,
              }}
            />
          ))}

          {allDayLayout.items.map((it) => (
            <button
              key={it.event.id}
              type="button"
              onMouseEnter={(ev) =>
                onHoverEvent({
                  event: it.event,
                  anchor: ev.currentTarget.getBoundingClientRect(),
                  pinned: false,
                })
              }
              onMouseLeave={() => onHoverEvent(null)}
              onClick={(ev) =>
                onClickEvent({
                  event: it.event,
                  anchor: ev.currentTarget.getBoundingClientRect(),
                  pinned: true,
                })
              }
              className="mx-0.5 cursor-pointer truncate rounded-md border-none px-1.5 py-0 text-left font-sans text-[11px] leading-[20px]"
              style={{
                gridColumn: `${it.colStart} / ${it.colEnd}`,
                gridRow: it.lane + 1,
                background: eventColor(it.event).bg,
                color: eventColor(it.event).fg,
              }}
              title={it.event.isSeriesInstance ? `${it.event.title} (Serie)` : it.event.title}
            >
              <EventLabel event={it.event} />
            </button>
          ))}
        </div>
      )}

      <div className="relative">
        <div
          className="relative grid"
          style={{
            gridTemplateColumns: `${HOUR_LABEL_WIDTH}px repeat(7, minmax(0, 1fr))`,
            height: gridHeight,
          }}
        >
          <div className="sticky left-0 z-30 bg-nau-bg-alt">
            {hours.map((h, i) => (
              <div
                key={h}
                className="absolute right-2 -translate-y-1/2 font-mono text-[9px] text-nau-fg-dim"
                style={{ top: i * rowHeight }}
              >
                {String(h).padStart(2, "0")}:00
              </div>
            ))}
          </div>

          {days.map((day, dayIdx) => (
            <DayColumn
              key={dayIdx}
              day={day}
              events={events}
              hours={hours}
              minuteToY={minuteToY}
              rowHeight={rowHeight}
              onHoverEvent={onHoverEvent}
              onClickEvent={onClickEvent}
              proposals={proposals}
              onPickProposal={onPickProposal}
              yToMinute={yToMinute}
              onCreateAt={onCreateAt}
            />
          ))}

          {nowY !== null && (
            <div
              className="pointer-events-none absolute z-20"
              style={{ top: nowY, left: HOUR_LABEL_WIDTH, right: 0 }}
            >
              <div className="h-[2px] w-full bg-nau-accent/80" />
            </div>
          )}
        </div>
      </div>
      </div>
      </div>
    </div>
  );
}

interface DayColumnProps {
  day: Date;
  events: ParsedEvent[];
  hours: number[];
  minuteToY: (m: number) => number;
  rowHeight: number;
  onHoverEvent: (state: PopoverState | null) => void;
  onClickEvent: (state: PopoverState) => void;
  proposals?: ParsedProposal[];
  onPickProposal?: (slot: SlotInfo) => void;
  yToMinute: (y: number) => number;
  onCreateAt?: (start: Date, end: Date) => void;
}

function DayColumn({
  day,
  events,
  hours,
  minuteToY,
  rowHeight,
  onHoverEvent,
  onClickEvent,
  proposals,
  onPickProposal,
  yToMinute,
  onCreateAt,
}: DayColumnProps) {
  const eventColor = useEventColor();
  const { preview, handlers } = useCreateDrag(
    yToMinute,
    onCreateAt
      ? (s, e) => onCreateAt(minutesToDate(day, s), minutesToDate(day, e))
      : undefined,
  );
  const timed = timedEventsForDay(events, day);
  const positioned = useMemo(() => layoutDay(timed), [timed]);
  const proposalsForDay = useMemo(
    () => (proposals ?? []).filter((p) => isSameDay(p.startDate, day)),
    [proposals, day],
  );
  const today = isToday(day);

  return (
    <div
      className={`relative select-none border-l border-nau-line ${onCreateAt ? "cursor-cell" : ""}`}
      style={{ background: today ? "rgba(250,204,21,0.04)" : "transparent" }}
      {...handlers}
    >
      {hours.map((_h, i) => (
        <div
          key={i}
          className="pointer-events-none border-b"
          style={{ height: rowHeight, borderColor: "rgba(255,255,255,0.06)" }}
        />
      ))}

      {preview && (
        <div
          className="pointer-events-none absolute inset-x-[2px] z-10 rounded-lg border border-nau-accent bg-nau-accent/15"
          style={{
            top: minuteToY(preview.startMin),
            height: minuteToY(preview.endMin) - minuteToY(preview.startMin),
          }}
        />
      )}

      {positioned.map((p) => {
        const top = minuteToY(p.topMinutes);
        const height = Math.max(
          18,
          minuteToY(p.topMinutes + p.durationMinutes) - top - 2,
        );
        const c = eventColor(p.event);
        return (
          <button
            key={p.event.id}
            type="button"
            onMouseEnter={(ev) =>
              onHoverEvent({
                event: p.event,
                anchor: ev.currentTarget.getBoundingClientRect(),
                pinned: false,
              })
            }
            onMouseLeave={() => onHoverEvent(null)}
            onClick={(ev) =>
              onClickEvent({
                event: p.event,
                anchor: ev.currentTarget.getBoundingClientRect(),
                pinned: true,
              })
            }
            className="absolute flex cursor-pointer flex-col justify-start overflow-hidden rounded-lg border-none text-left"
            style={{
              top,
              left: `calc(${p.left * 100}% + 2px)`,
              width: `calc(${p.width * 100}% - 4px)`,
              height,
              background: c.bg,
              color: c.fg,
              outline: p.hasConflict ? "1.5px solid #f472b6" : "none",
              padding: "2px 5px",
            }}
            title={p.event.isSeriesInstance ? `${p.event.title} (Serie)` : p.event.title}
          >
            <div
              className={`font-sans text-[11px] leading-tight ${c.important ? "font-semibold" : "font-medium"} ${
                height > 44 ? "line-clamp-3" : height > 30 ? "line-clamp-2" : "line-clamp-1"
              }`}
            >
              <EventLabel event={p.event} />
            </div>
            {height > 34 && (
              <div className="mt-0.5 font-mono text-[9px] opacity-80">
                {formatTime(p.event.startDate)}–{formatTime(p.event.endDate)}
              </div>
            )}
            {p.hasConflict && (
              <div
                className="absolute right-0.5 top-0.5 font-mono text-[8px] tracking-mono"
                style={{ color: "#f472b6" }}
              >
                ⚠
              </div>
            )}
          </button>
        );
      })}

      {proposalsForDay.map((p, i) => {
        const dayStart = startOfDay(p.startDate);
        const topMin = differenceInMinutes(p.startDate, dayStart);
        const durationMin = Math.max(15, differenceInMinutes(p.endDate, p.startDate));
        const top = minuteToY(topMin);
        const height = Math.max(20, minuteToY(topMin + durationMin) - top - 2);
        const label = p.slot.note ?? "VORSCHLAG";
        const titleText = `Vorschlag · ${formatTime(p.startDate)}–${formatTime(p.endDate)}${
          p.slot.note ? ` · ${p.slot.note}` : ""
        }${onPickProposal ? "\n(Klicken zum Annehmen)" : ""}`;
        return (
          <button
            key={`proposal-${i}`}
            type="button"
            onClick={() => onPickProposal?.(p.slot)}
            disabled={!onPickProposal}
            className="absolute z-10 cursor-pointer overflow-hidden rounded-lg border-2 border-dashed p-0 text-left font-mono text-[9px] disabled:cursor-default"
            style={{
              top,
              left: "3px",
              right: "3px",
              height,
              background: "rgba(250,204,21,0.10)",
              borderColor: "#facc15",
              color: "#facc15",
              padding: "2px 5px",
            }}
            title={titleText}
          >
            <div className="truncate font-bold tracking-mono">▸ {label}</div>
            <div className="truncate text-[8px] opacity-80">
              {formatTime(p.startDate)}–{formatTime(p.endDate)}
            </div>
          </button>
        );
      })}
    </div>
  );
}

/** Y-Position der Jetzt-Linie — nur wenn heute in der Woche und im Sichtbereich liegt. */
function useNowY(
  active: boolean,
  minuteToY: (m: number) => number,
  range: { startHour: number; endHour: number },
): number | null {
  const now = useNow();

  if (!active) return null;
  const minutes = now.getHours() * 60 + now.getMinutes();
  if (minutes < range.startHour * 60 || minutes > range.endHour * 60) return null;
  return minuteToY(minutes);
}

interface AllDayPositioned {
  event: AllDayEvent;
  lane: number;
  /** CSS grid column-start (1-indexed; col 1 = label, col 2 = Mo) */
  colStart: number;
  /** CSS grid column-end (exclusive) */
  colEnd: number;
}

interface AllDayLayout {
  lanes: number;
  items: AllDayPositioned[];
}

function layoutAllDay(
  events: AllDayEvent[],
  weekStart: Date,
  weekEnd: Date,
): AllDayLayout {
  if (events.length === 0) return { lanes: 0, items: [] };

  const sorted = [...events].sort(
    (a, b) => a.startDate.getTime() - b.startDate.getTime(),
  );
  const laneEnds: number[] = [];
  const items: AllDayPositioned[] = [];

  for (const e of sorted) {
    const start = e.startDate.getTime();
    const end = e.endDate.getTime();
    let lane = laneEnds.findIndex((t) => t <= start);
    if (lane === -1) {
      lane = laneEnds.length;
      laneEnds.push(end);
    } else {
      laneEnds[lane] = end;
    }
    const { colStart, colEnd } = spanColumns(e, weekStart, weekEnd);
    items.push({ event: e, lane, colStart, colEnd });
  }
  return { lanes: laneEnds.length, items };
}

/**
 * CSS-Grid-Spalten: 1 = ALL-DAY-Label, 2..8 = Mo..So.
 */
function spanColumns(
  event: AllDayEvent,
  weekStart: Date,
  weekEnd: Date,
): { colStart: number; colEnd: number } {
  const inclusiveEnd = addDays(event.endDate, -1);
  const startDayIdx =
    event.startDate < weekStart
      ? 0
      : differenceInCalendarDays(startOfDay(event.startDate), weekStart);
  const endDayIdx =
    inclusiveEnd >= weekEnd
      ? 6
      : differenceInCalendarDays(startOfDay(inclusiveEnd), weekStart);

  return {
    colStart: Math.max(0, startDayIdx) + 2,
    colEnd: Math.min(6, endDayIdx) + 3,
  };
}

function minutesToDate(day: Date, minutes: number): Date {
  const d = startOfDay(day);
  d.setMinutes(minutes);
  return d;
}
