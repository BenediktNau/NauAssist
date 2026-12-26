import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import {
  addDays,
  addMonths,
  addWeeks,
  addYears,
  endOfMonth,
  endOfWeek,
  endOfYear,
  format,
  parseISO,
  startOfDay,
  startOfMonth,
  startOfWeek,
  startOfYear,
} from "date-fns";
import { de } from "date-fns/locale";
import { ChevronLeft, ChevronRight, Plus, Sparkles } from "lucide-react";
import { MonthView } from "./MonthView";
import { WeekView, type ParsedProposal } from "./WeekView";
import { DayView } from "./DayView";
import { DayStrip } from "./DayStrip";
import { YearView } from "./YearView";
import { WhatsNext } from "./WhatsNext";
import { AgendaView } from "./AgendaView";
import { NotConnected } from "./NotConnected";
import { EventPopover, type PopoverState } from "./EventPopover";
import { EventEditor, type EditorState } from "./EventEditor";
import { CategoryColors, type CategoryColorContext } from "./eventColors";
import { parseEvents, type ParsedEvent } from "./utils";
import { useQuery } from "@tanstack/react-query";
import { listSuggestions } from "@/api/suggestions";
import { suggestionKey, useNotifications } from "@/lib/notificationContext";
import { categorizeEvents, NotConnectedError } from "@/api/calendar";
import { useIsMobile, isMobileViewport } from "@/hooks/useIsMobile";
import { PageLoader } from "@/components/nau/PageLoader";
import { SwipeZone } from "@/components/nau/SwipeZone";
import type { SwipeDir } from "@/hooks/useSwipe";
import {
  queryKeys,
  useCalendarRangeQuery,
  useCalendarSettingsQuery,
  useCategoriesQuery,
  useInvalidateCalendar,
  useTodayEventsQuery,
} from "@/hooks/queries";
import type { AppPage } from "@/App";
import type { ActiveProposals } from "@/hooks/useChat";
import type { SlotInfo } from "@/api/types";

export type CalendarBoardVariant = "full" | "compact";
type ViewMode = "agenda" | "day" | "week" | "month" | "year";

interface CalendarBoardProps {
  variant: CalendarBoardVariant;
  onNavigate: (page: AppPage) => void;
  /** Aktive Vorschläge aus dem Chat — werden im WeekView als Ghost-Events angezeigt. */
  proposals?: ActiveProposals | null;
  /** Springt zu diesem Tag (aus einer Benachrichtigung); `seq` zählt je Sprung hoch. */
  focus?: { date: Date; seq: number } | null;
  /** Klick auf einen Vorschlags-Ghost akzeptiert den Slot. */
  onPickProposal?: (slot: SlotInfo) => void;
}

const HOVER_HIDE_DELAY_MS = 180;
const AGENDA_STEP_DAYS = 30;

export function CalendarBoard({
  variant,
  onNavigate,
  proposals,
  onPickProposal,
  focus,
}: CalendarBoardProps) {
  const isMobile = useIsMobile();
  const compact = variant === "compact";
  // Handy: Liste „Demnächst“ als Einstieg; Desktop: Woche.
  const [view, setView] = useState<ViewMode>(() =>
    isMobileViewport() && !compact ? "agenda" : "week",
  );
  const [anchor, setAnchor] = useState<Date>(() => new Date());
  /** Handy-Layout der Kalenderseite (nicht die schmale Spalte neben dem Chat). */
  const mobileFull = isMobile && !compact;
  const [agendaDays, setAgendaDays] = useState(AGENDA_STEP_DAYS);
  // Wischen im Raster blättert den Zeitraum. `seq` mountet das Raster neu, damit
  // die Gleit-Animation in Wischrichtung läuft; `anchor`/`view` merken sich das
  // Ziel (Objekt-Identität: jede andere Navigation setzt ein neues Datum).
  const [swipe, setSwipe] = useState<{
    seq: number;
    delta: 1 | -1;
    anchor: Date | null;
    view: ViewMode;
  } | null>(null);

  const [popover, setPopover] = useState<PopoverState | null>(null);
  const [editor, setEditor] = useState<EditorState | null>(null);
  const hideTimer = useRef<number | null>(null);
  const invalidate = useInvalidateCalendar();

  const cancelHide = () => {
    if (hideTimer.current !== null) {
      window.clearTimeout(hideTimer.current);
      hideTimer.current = null;
    }
  };

  const scheduleHide = () => {
    cancelHide();
    hideTimer.current = window.setTimeout(() => {
      setPopover((p) => (p?.pinned ? p : null));
      hideTimer.current = null;
    }, HOVER_HIDE_DELAY_MS);
  };

  const handleHoverEvent = (next: PopoverState | null) => {
    if (popover?.pinned) return;
    // Auf Touch-Geräten kein Hover-Popover – Tippen öffnet direkt.
    if (isMobile) return;
    if (next === null) {
      scheduleHide();
    } else {
      cancelHide();
      setPopover(next);
    }
  };

  const handleClickEvent = (next: PopoverState) => {
    cancelHide();
    // Handy: direkt in den Editor – ein Popover über dem Finger hilft dort nicht.
    if (isMobile) {
      setPopover(null);
      setEditor({ mode: "edit", event: next.event });
      return;
    }
    setPopover(next);
  };

  const closePopover = () => {
    cancelHide();
    setPopover(null);
  };

  const openCreate = useCallback((start: Date, end: Date, isAllDay = false) => {
    setPopover(null);
    setEditor({ mode: "create", start, end, isAllDay });
  }, []);

  const openCreateNow = () => {
    // Tagesansicht und mobile Monatsansicht haben einen gewählten Tag.
    const base = view === "day" || (view === "month" && mobileFull) ? anchor : new Date();
    const start = new Date(base);
    const now = new Date();
    start.setHours(now.getHours(), Math.ceil(now.getMinutes() / 15) * 15, 0, 0);
    openCreate(start, new Date(start.getTime() + 60 * 60_000));
  };

  const timers = useRef<number[]>([]);
  useEffect(() => () => timers.current.forEach((t) => window.clearTimeout(t)), []);

  const handleSaved = (autoCategorize: boolean) => {
    invalidate();
    // Die KI ordnet neue Termine im Hintergrund ein – kurz danach nachladen.
    if (autoCategorize) {
      timers.current.push(window.setTimeout(invalidate, 6_000), window.setTimeout(invalidate, 20_000));
    }
  };

  const range = useMemo(() => computeRange(view, anchor, agendaDays), [view, anchor, agendaDays]);

  const settingsQuery = useCalendarSettingsQuery();
  const settings = settingsQuery.data ?? null;
  const connected = settings?.isConnected === true;

  const eventsQuery = useCalendarRangeQuery(range.from, range.to, connected);
  const todayQuery = useTodayEventsQuery();
  const categoriesQuery = useCategoriesQuery();

  const colorCtx = useMemo<CategoryColorContext>(
    () => ({
      categories: categoriesQuery.data?.categories ?? [],
      supported: categoriesQuery.data?.supported === true && (categoriesQuery.data?.categories.length ?? 0) > 0,
    }),
    [categoriesQuery.data],
  );
  const canColorize =
    colorCtx.supported && categoriesQuery.data?.llmConfigured === true;

  const rawEvents = useMemo(() => eventsQuery.data ?? [], [eventsQuery.data]);
  const notConnected =
    (settings !== null && !settings.isConnected) ||
    eventsQuery.error instanceof NotConnectedError;
  const initialPending =
    settingsQuery.isPending ||
    (connected && (eventsQuery.isPending || todayQuery.isPending));
  const errorMessage = settingsQuery.error
    ? settingsQuery.error.message
    : eventsQuery.error && !(eventsQuery.error instanceof NotConnectedError)
      ? eventsQuery.error.message
      : null;

  const events = useMemo(() => parseEvents(rawEvents), [rawEvents]);
  const titleLabel = useMemo(() => formatTitle(view, anchor), [view, anchor]);
  const subtitle = useMemo(() => formatSubtitle(view, range), [view, range]);

  // Offene Terminvorschläge aus Nachrichten stehen gestrichelt im Kalender; ein Klick fragt nach.
  const notifications = useNotifications();
  const suggestionsQuery = useQuery({
    queryKey: queryKeys.suggestions("pending"),
    queryFn: () => listSuggestions("pending"),
  });
  const suggested = useMemo(() => {
    const now = new Date();
    return (suggestionsQuery.data ?? []).flatMap((s) =>
      s.slots.flatMap((slot) => {
        const parsed = toProposal({ start: slot.start, end: slot.end, note: s.topic ?? "Vorschlag von Nau" });
        return parsed && parsed.endDate > now ? [{ ...parsed, suggestionId: s.id }] : [];
      }),
    );
  }, [suggestionsQuery.data]);
  const suggestionCount = new Set(suggested.map((s) => s.suggestionId)).size;

  const chatProposals = useMemo<ParsedProposal[]>(() => {
    if (!proposals) return [];
    return proposals.slots.map(toProposal).filter((p): p is ParsedProposal => p !== null);
  }, [proposals]);
  const parsedProposals = useMemo(() => [...chatProposals, ...suggested], [chatProposals, suggested]);

  const pickProposal = (slot: SlotInfo) => {
    const hit = suggested.find((s) => s.slot === slot);
    if (hit) notifications.show(suggestionKey(hit.suggestionId));
    else onPickProposal?.(slot);
  };

  const [focusSeq, setFocusSeq] = useState(0);
  if (focus && focus.seq !== focusSeq) {
    setFocusSeq(focus.seq);
    setAnchor(focus.date);
    setView(isMobile ? "day" : "week");
  }

  // Auto-Jump: bei neuen Proposals (messageId-Wechsel) Anchor auf ersten Slot setzen
  // und in die Woche-Ansicht wechseln, damit der Nutzer sie sofort einschätzen kann.
  const lastProposalsIdRef = useRef<number | null>(null);
  useEffect(() => {
    const id = proposals?.messageId ?? null;
    if (id === null) {
      lastProposalsIdRef.current = null;
      return;
    }
    if (id === lastProposalsIdRef.current) return;
    lastProposalsIdRef.current = id;
    if (chatProposals.length === 0) return;
    setAnchor(chatProposals[0].startDate);
    // Auf dem Handy in die Tagesansicht des Vorschlags springen, sonst Woche.
    setView(isMobileViewport() ? "day" : "week");
  }, [proposals?.messageId, chatProposals]);

  const swipeSeq = swipe?.seq ?? 0;

  // Neben dem Chat füllt das Raster die verfügbare Höhe.
  const fitRef = useRef<HTMLDivElement | null>(null);
  const [fitHeight, setFitHeight] = useState<number | undefined>(undefined);
  useLayoutEffect(() => {
    if (!compact) return;
    const el = fitRef.current;
    if (!el) return;
    const update = () => setFitHeight(Math.floor(el.getBoundingClientRect().height));
    update();
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => ro.disconnect();
    // `swipeSeq`: Wischen mountet das Raster neu — dann den neuen Knoten messen.
  }, [compact, view, initialPending, notConnected, swipeSeq]);

  const [colorizeState, setColorizeState] = useState<
    { busy: true } | { busy: false; message: string } | null
  >(null);
  const colorize = async (reevaluateAi: boolean) => {
    setColorizeState({ busy: true });
    try {
      const r = await categorizeEvents(range.from, range.to, reevaluateAi);
      invalidate();
      setColorizeState({
        busy: false,
        message:
          r.checked === 0
            ? "Alles ist schon eingeordnet."
            : `${r.updated} von ${r.checked} Terminen eingeordnet${r.errors > 0 ? `, ${r.errors} Fehler` : ""}.`,
      });
    } catch (e) {
      setColorizeState({ busy: false, message: e instanceof Error ? e.message : "Einfärben fehlgeschlagen." });
    }
  };

  const shiftAnchor = (d: Date, delta: number) => {
    if (view === "day") return addDays(d, delta);
    if (view === "week") return addWeeks(d, delta);
    if (view === "month") return addMonths(d, delta);
    return addYears(d, delta);
  };
  const navigate = (delta: number) => setAnchor((d) => shiftAnchor(d, delta));

  const handleSwipe = (dir: SwipeDir) => {
    const delta = dir === "next" ? 1 : -1;
    const next = shiftAnchor(anchor, delta);
    setAnchor(next);
    setSwipe((s) => ({ seq: (s?.seq ?? 0) + 1, delta, anchor: next, view }));
  };
  const changeView = (v: ViewMode) => {
    setView(v);
    setSwipe((s) => (s && s.anchor ? { ...s, anchor: null } : s));
  };
  // Nur solange der Anker noch das Wischziel ist (nicht nach „Heute“, Pfeilen …).
  const lastSwipe = swipe && swipe.anchor === anchor && swipe.view === view ? swipe : null;
  const swipeAnim =
    lastSwipe === null
      ? ""
      : lastSwipe.delta === 1
        ? " motion-safe:animate-page-switch-right"
        : " motion-safe:animate-page-switch-left";

  if (initialPending) {
    if (compact) {
      return (
        <div className="rounded-2xl border border-nau-line bg-nau-bg-alt p-10 text-center font-sans text-sm text-nau-fg-dim">
          Lade Kalender …
        </div>
      );
    }
    return <PageLoader label="LADE KALENDER" />;
  }

  if (notConnected) {
    return <NotConnected onNavigate={onNavigate} />;
  }

  const editEvent = (event: ParsedEvent) => {
    setPopover(null);
    setEditor({ mode: "edit", event });
  };
  const deleteEventFromPopover = (event: ParsedEvent) => {
    setPopover(null);
    setEditor({ mode: "edit", event, confirmDelete: true });
  };

  const header = (
    <div className="flex flex-col gap-2.5">
      <div className="flex items-start justify-between gap-3">
        <div className="min-w-0">
          <div className="font-sans text-lg font-semibold leading-tight text-nau-fg">{titleLabel}</div>
          {subtitle && <div className="mt-0.5 font-sans text-[13px] text-nau-fg-dim">{subtitle}</div>}
        </div>
        <div className="flex shrink-0 items-center gap-2">
          {canColorize && (
            <button
              type="button"
              onClick={() => void colorize(false)}
              disabled={colorizeState?.busy === true}
              title="Termine im angezeigten Zeitraum von der KI einordnen lassen"
              className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl border border-nau-line bg-transparent px-3 py-1.5 font-sans text-[13px] text-nau-fg-dim hover:text-nau-fg disabled:opacity-50"
            >
              <Sparkles size={14} strokeWidth={1.6} />
              <span className={compact ? "hidden xl:inline" : "hidden sm:inline"}>
                {colorizeState?.busy ? "Ordne ein …" : "Einfärben"}
              </span>
            </button>
          )}
          <button
            type="button"
            onClick={openCreateNow}
            className="inline-flex cursor-pointer items-center gap-1.5 rounded-xl border-none bg-nau-accent px-3 py-1.5 font-sans text-[13px] font-medium text-nau-bg hover:bg-yellow-300"
          >
            <Plus size={15} strokeWidth={2} />
            Termin
          </button>
        </div>
      </div>
      <div className="flex flex-wrap items-center gap-2">
        <ViewSwitcher value={view} onChange={changeView} compact={compact || isMobile} />
        {view !== "agenda" && (
          <Nav
            onPrev={() => navigate(-1)}
            onToday={() => setAnchor(new Date())}
            onNext={() => navigate(1)}
          />
        )}
      </div>
      {suggestionCount > 0 && (
        <button
          type="button"
          onClick={() => notifications.show(suggestionKey(suggested[0].suggestionId))}
          className="inline-flex min-h-10 cursor-pointer items-center gap-2 self-start rounded-xl border border-dashed border-nau-accent/60 bg-nau-accent/[0.08] px-3 font-sans text-[13px] text-nau-accent"
        >
          <Sparkles size={14} strokeWidth={1.8} />
          {suggestionCount === 1 ? "1 Vorschlag von Nau" : `${suggestionCount} Vorschläge von Nau`}
        </button>
      )}
      {colorizeState && !colorizeState.busy && (
        <div className="flex flex-wrap items-center gap-3 font-sans text-[13px] text-nau-fg-dim">
          <span>{colorizeState.message}</span>
          <button
            type="button"
            onClick={() => void colorize(true)}
            className="cursor-pointer border-none bg-transparent p-0 font-sans text-[13px] text-nau-fg underline-offset-2 hover:underline"
          >
            KI-Einordnungen neu bewerten
          </button>
          <button
            type="button"
            onClick={() => setColorizeState(null)}
            className="cursor-pointer border-none bg-transparent p-0 font-sans text-[13px] text-nau-fg-dim hover:text-nau-fg"
          >
            Ausblenden
          </button>
        </div>
      )}
    </div>
  );

  const workingStart = settings?.workingHoursStart ?? "09:00";
  const workingEnd = settings?.workingHoursEnd ?? "18:00";

  const grid = errorMessage ? (
    <div className="rounded-xl border border-nau-danger bg-white/[0.015] px-4 py-3 font-sans text-sm text-nau-danger">
      {errorMessage}
    </div>
  ) : view === "agenda" ? (
    <AgendaView
      events={events}
      until={range.to}
      onHoverEvent={handleHoverEvent}
      onClickEvent={handleClickEvent}
      proposals={suggested}
      onPickProposal={pickProposal}
      onLoadMore={() => setAgendaDays((d) => d + AGENDA_STEP_DAYS)}
      loadingMore={eventsQuery.isFetching}
    />
  ) : view === "day" ? (
    <div className={compact ? "flex min-h-0 flex-1 flex-col gap-2" : "flex flex-col gap-2"}>
      <DayStrip
        weekStart={startOfWeek(anchor, { weekStartsOn: 1 })}
        selected={anchor}
        events={events}
        onSelect={setAnchor}
      />
      <FitBox compact={compact} fitRef={fitRef}>
        <DayView
          day={anchor}
          events={events}
          workingHoursStart={workingStart}
          workingHoursEnd={workingEnd}
          rowHeight={56}
          fitHeight={compact ? fitHeight : undefined}
          onHoverEvent={handleHoverEvent}
          onClickEvent={handleClickEvent}
          proposals={parsedProposals}
          onPickProposal={pickProposal}
          onCreateAt={openCreate}
        />
      </FitBox>
    </div>
  ) : view === "week" ? (
    <FitBox compact={compact} fitRef={fitRef}>
      <WeekView
        weekStart={range.from}
        events={events}
        workingHoursStart={workingStart}
        workingHoursEnd={workingEnd}
        rowHeight={48}
        fitHeight={compact ? fitHeight : undefined}
        visibleDays={mobileFull ? 3 : undefined}
        startAtEnd={lastSwipe?.delta === -1}
        onHoverEvent={handleHoverEvent}
        onClickEvent={handleClickEvent}
        proposals={parsedProposals}
        onPickProposal={pickProposal}
        onCreateAt={openCreate}
      />
    </FitBox>
  ) : view === "month" ? (
    <MonthView
      monthAnchor={anchor}
      events={events}
      onPickWeek={(ws) => { setAnchor(ws); setView("week"); }}
      minCellHeight={compact ? 80 : 110}
      mobile={mobileFull}
      selectedDay={anchor}
      onSelectDay={setAnchor}
      onHoverEvent={handleHoverEvent}
      onClickEvent={handleClickEvent}
    />
  ) : (
    <YearView
      yearAnchor={anchor}
      events={events}
      onPickMonth={(m) => { setAnchor(m); setView("month"); }}
      columns={compact ? 2 : 4}
    />
  );

  const body = compact ? (
    <div className="flex h-full min-h-0 flex-col gap-3">
      {header}
      <SwipeZone
        key={swipeSeq}
        onSwipe={view === "agenda" ? undefined : handleSwipe}
        className={`flex min-h-0 flex-1 flex-col ${view === "week" || view === "day" ? "" : "overflow-y-auto"}${swipeAnim}`}
      >
        {grid}
      </SwipeZone>
    </div>
  ) : (
    <div className="flex flex-col gap-4">
      {header}
      {view === "agenda" ? (
        <div className="mx-auto w-full max-w-[760px]">{grid}</div>
      ) : (
        <div className="grid gap-5 lg:grid-cols-[1fr_320px]">
          <SwipeZone key={swipeSeq} onSwipe={handleSwipe} className={`min-w-0${swipeAnim}`}>
            {grid}
          </SwipeZone>
          <aside className="hidden min-w-0 lg:block">
            <WhatsNext onHoverEvent={handleHoverEvent} onClickEvent={handleClickEvent} />
          </aside>
        </div>
      )}
    </div>
  );

  return (
    <CategoryColors.Provider value={colorCtx}>
      {body}
      {popover && (
        <EventPopover
          state={popover}
          onClose={closePopover}
          onMouseEnter={cancelHide}
          onMouseLeave={scheduleHide}
          onEdit={editEvent}
          onDelete={deleteEventFromPopover}
        />
      )}
      <EventEditor state={editor} onClose={() => setEditor(null)} onSaved={handleSaved} />
    </CategoryColors.Provider>
  );
}

function toProposal(slot: SlotInfo): ParsedProposal | null {
  const startDate = parseISO(slot.start);
  const endDate = parseISO(slot.end);
  if (Number.isNaN(startDate.getTime()) || Number.isNaN(endDate.getTime())) return null;
  return { slot, startDate, endDate };
}

/** Neben dem Chat: misst die freie Höhe, damit das Raster sie ausfüllt. */
function FitBox({
  compact,
  fitRef,
  children,
}: {
  compact: boolean;
  fitRef: React.RefObject<HTMLDivElement | null>;
  children: React.ReactNode;
}) {
  if (!compact) return <>{children}</>;
  return (
    <div ref={fitRef} className="relative min-h-0 flex-1">
      {/* Absolut, damit die gemessene Höhe nicht vom Inhalt abhängt. */}
      <div className="absolute inset-0 overflow-y-auto">{children}</div>
    </div>
  );
}

interface ViewSwitcherProps {
  value: ViewMode;
  onChange: (v: ViewMode) => void;
  compact: boolean;
}

function ViewSwitcher({ value, onChange, compact }: ViewSwitcherProps) {
  const opts: { v: ViewMode; label: string }[] = compact
    ? [
        { v: "agenda", label: "Liste" },
        { v: "day", label: "Tag" },
        { v: "week", label: "Woche" },
        { v: "month", label: "Monat" },
      ]
    : [
        { v: "agenda", label: "Demnächst" },
        { v: "day", label: "Tag" },
        { v: "week", label: "Woche" },
        { v: "month", label: "Monat" },
        { v: "year", label: "Jahr" },
      ];

  return (
    <div className="inline-flex rounded-xl border border-nau-line p-0.5">
      {opts.map((o) => {
        const active = value === o.v;
        return (
          <button
            key={o.v}
            type="button"
            onClick={() => onChange(o.v)}
            className="cursor-pointer rounded-[10px] border-none px-2.5 py-1 font-sans text-[13px]"
            style={{
              background: active ? "#facc15" : "transparent",
              color: active ? "#0a0a0a" : "#f5f5f4",
            }}
          >
            {o.label}
          </button>
        );
      })}
    </div>
  );
}

function Nav({
  onPrev, onToday, onNext,
}: { onPrev: () => void; onToday: () => void; onNext: () => void }) {
  return (
    <div className="inline-flex rounded-xl border border-nau-line">
      <button type="button" onClick={onPrev} aria-label="Zurück"
        className="cursor-pointer border-none bg-transparent px-2 py-1.5 text-nau-fg">
        <ChevronLeft size={14} strokeWidth={1.5} />
      </button>
      <button type="button" onClick={onToday}
        className="cursor-pointer border-none border-l border-r border-nau-line bg-transparent px-3 py-1.5 font-sans text-[13px] text-nau-fg">
        Heute
      </button>
      <button type="button" onClick={onNext} aria-label="Vor"
        className="cursor-pointer border-none bg-transparent px-2 py-1.5 text-nau-fg">
        <ChevronRight size={14} strokeWidth={1.5} />
      </button>
    </div>
  );
}

interface Range { from: Date; to: Date }

function computeRange(view: ViewMode, anchor: Date, agendaDays: number): Range {
  if (view === "agenda") {
    // Ab heute – „Demnächst“ hängt nicht am Anker.
    const from = startOfDay(new Date());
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

function formatTitle(view: ViewMode, anchor: Date): string {
  if (view === "agenda") return "Demnächst";
  if (view === "day") {
    return format(anchor, "EEEE, d. MMMM", { locale: de });
  }
  if (view === "week") {
    const ws = startOfWeek(anchor, { weekStartsOn: 1 });
    const we = endOfWeek(anchor, { weekStartsOn: 1 });
    return `${format(ws, "d. MMM", { locale: de })} – ${format(we, "d. MMM yyyy", { locale: de })}`;
  }
  if (view === "month") return format(anchor, "MMMM yyyy", { locale: de });
  return format(anchor, "yyyy");
}

function formatSubtitle(view: ViewMode, range: Range): string {
  if (view === "agenda") return "";
  if (view === "week") return `Kalenderwoche ${format(range.from, "I", { locale: de })}`;
  if (view === "day") {
    return `KW ${format(range.from, "I", { locale: de })} · ${format(range.from, "yyyy")}`;
  }
  if (view === "month") {
    return `${format(range.from, "d.M.")} – ${format(range.to, "d.M.yyyy")}`;
  }
  return `${format(range.from, "d. MMM")} – ${format(range.to, "d. MMM yyyy")}`;
}
