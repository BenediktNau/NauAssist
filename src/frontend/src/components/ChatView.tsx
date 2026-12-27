import { useEffect, useLayoutEffect, useRef, useState } from "react";
import type { SlotInfo } from "@/api/types";
import { useChatContext } from "@/lib/chatContext";
import { useSetupStatusQuery } from "@/hooks/queries";
import { ChatBubble } from "./ChatBubble";
import { ClearDivider } from "./ClearDivider";
import { MessageInput } from "./MessageInput";
import { formatSlot } from "./SlotCard";
import { CalendarBoard } from "./calendar/CalendarBoard";
import { DeleteEventsModal } from "./DeleteEventsModal";
import { FreeSlotsModal } from "./FreeSlotsModal";
import { MoveEventsModal } from "./MoveEventsModal";
import { NewEventModal } from "./NewEventModal";
import { RulesModal } from "./RulesModal";
import { WeekViewModal } from "./WeekViewModal";
import { WorkingStatus } from "./nau/WorkingStatus";
import { ChatSkeleton } from "./nau/Skeleton";
import { useReveal } from "@/hooks/useReveal";
import type { AppPage } from "@/App";

const CAL_PCT_KEY = "nauassist.calendarWidthPct";
const DEFAULT_CAL_PCT = 50;
const MIN_CAL_PCT = 30;
const MAX_CAL_PCT = 68;

function clampPct(p: number): number {
  return Math.min(MAX_CAL_PCT, Math.max(MIN_CAL_PCT, p));
}

function loadCalendarPct(): number {
  const raw = Number(window.localStorage.getItem(CAL_PCT_KEY));
  return Number.isFinite(raw) && raw > 0 ? clampPct(raw) : DEFAULT_CAL_PCT;
}

interface ChatViewProps {
  onNavigate: (page: AppPage) => void;
}

export function ChatView({ onNavigate }: ChatViewProps) {
  const {
    bubbles,
    activity,
    failure,
    error,
    sending,
    historyPending,
    send,
    stop,
    retry,
    activeProposals,
    rulesModalOpen,
    closeRulesModal,
    newEventModalOpen,
    closeNewEventModal,
    weekViewModalOpen,
    closeWeekViewModal,
    freeSlotsModalOpen,
    closeFreeSlotsModal,
    deleteEventsModalOpen,
    closeDeleteEventsModal,
    moveEventsModalOpen,
    closeMoveEventsModal,
    bumpCalendarReload,
  } = useChatContext();
  const reveal = useReveal(historyPending);
  const setupStatus = useSetupStatusQuery();
  const llmMissing = setupStatus.data?.llmConfigured === false;
  const scrollRef = useRef<HTMLDivElement | null>(null);
  const contentRef = useRef<HTMLDivElement | null>(null);
  /** Steht der Nutzer unten? Nur dann folgt der Verlauf neuem Text. */
  const pinned = useRef(true);
  const composerRef = useRef<HTMLDivElement | null>(null);
  // Die Eingabe schwebt als Glas-Fläche über dem Verlauf. Der Scroller polstert
  // unten um ihre gemessene Höhe (inkl. Abstand zur Tab-Leiste), damit die
  // letzte Nachricht nicht dahinter hängen bleibt.
  const [composerSpace, setComposerSpace] = useState(180);

  useLayoutEffect(() => {
    const el = composerRef.current;
    const parent = el?.offsetParent as HTMLElement | null;
    if (!el || !parent) return;
    const measure = () => setComposerSpace(parent.clientHeight - el.offsetTop + 16);
    measure();
    const ro = new ResizeObserver(measure);
    ro.observe(el);
    ro.observe(parent);
    return () => ro.disconnect();
  }, [historyPending]);

  // Der Chat steht einfach unten: vor dem ersten Bild gesetzt, ohne sichtbares Scrollen.
  // Danach hält der Beobachter ihn dort (neuer Text, Bilder, Tastatur) — außer der
  // Nutzer liest gerade weiter oben.
  const empty = bubbles.length === 0;
  const ownMessages = bubbles.filter((b) => b.kind === "message" && b.role === "user").length;
  useLayoutEffect(() => {
    pinned.current = true; // Eigene Nachricht gesendet: wieder ans Ende.
  }, [ownMessages]);
  useLayoutEffect(() => {
    const scroller = scrollRef.current;
    const content = contentRef.current;
    // Leerer Verlauf: Begrüßung von oben zeigen statt ans Ende zu springen.
    if (!scroller || !content || empty) return;
    const stick = () => {
      if (pinned.current) scroller.scrollTop = scroller.scrollHeight;
    };
    stick();
    const ro = new ResizeObserver(stick);
    ro.observe(content);
    ro.observe(scroller);
    return () => ro.disconnect();
  }, [historyPending, empty, composerSpace, ownMessages]);

  const splitRef = useRef<HTMLDivElement | null>(null);
  const [calendarPct, setCalendarPct] = useState(loadCalendarPct);
  useEffect(() => {
    window.localStorage.setItem(CAL_PCT_KEY, String(Math.round(calendarPct)));
  }, [calendarPct]);

  const startResize = (e: React.PointerEvent<HTMLDivElement>) => {
    const container = splitRef.current;
    if (!container || e.button !== 0) return;
    e.preventDefault();
    const rect = container.getBoundingClientRect();
    const target = e.currentTarget;
    target.setPointerCapture(e.pointerId);
    const onMove = (ev: PointerEvent) => {
      setCalendarPct(clampPct(((rect.right - ev.clientX) / rect.width) * 100));
    };
    const onUp = () => {
      target.removeEventListener("pointermove", onMove);
      target.removeEventListener("pointerup", onUp);
      target.removeEventListener("pointercancel", onUp);
    };
    target.addEventListener("pointermove", onMove);
    target.addEventListener("pointerup", onUp);
    target.addEventListener("pointercancel", onUp);
  };

  const onPickSlot = (slot: SlotInfo) => {
    send(`Ich nehme den Slot ${formatSlot(slot)}.`);
  };

  const lastIndex = bubbles.length - 1;

  return (
    <>
      <main className="h-full min-h-0 lg:px-10 lg:pb-7 lg:pt-[calc(var(--nau-header-h)+1.5rem)]">
        <div ref={splitRef} className="mx-auto flex h-full w-full max-w-[1920px]">
          {/* ── Chat card ───────────────────────────────────── */}
          <section className="relative flex min-w-0 flex-1 flex-col overflow-hidden bg-nau-bg-alt lg:rounded-[20px] lg:border lg:border-white/[0.07]">
            <div
              ref={scrollRef}
              onScroll={(e) => {
                const el = e.currentTarget;
                pinned.current = el.scrollHeight - el.scrollTop - el.clientHeight < 60;
              }}
              className="flex-1 overflow-y-auto overflow-x-hidden px-[18px] pt-[calc(var(--nau-header-h)+1.5rem)] lg:px-9 lg:pt-8"
              style={{ paddingBottom: composerSpace }}
            >
              <div ref={contentRef} className={reveal ? "motion-safe:animate-nau-mech-fade" : undefined}>
                {historyPending && <ChatSkeleton />}
                {bubbles.length === 0 && !historyPending && (
                  <WelcomeBlock onPickPrompt={(text) => send(text)} />
                )}
                {bubbles.map((b, i) =>
                  b.kind === "clear-marker" ? (
                    <ClearDivider key={b.id} createdAt={b.createdAt} />
                  ) : (
                    <ChatBubble
                      key={b.id}
                      bubble={b}
                      onPickSlot={onPickSlot}
                      pickDisabled={sending}
                      // Die Fehlerzeile darunter sagt schon, was passiert ist.
                      showIncomplete={!(failure && i === lastIndex)}
                    />
                  ),
                )}
                {sending && activity && <WorkingStatus activity={activity} />}
                {failure && !sending && (
                  <RunFailureNotice message={failure.message} onRetry={failure.retryText !== null ? retry : null} />
                )}
                {error && (
                  <div className="mt-4 rounded-xl border border-nau-danger bg-white/[0.02] p-4 font-mono text-sm leading-relaxed text-nau-danger">
                    [ ! ] {error}
                  </div>
                )}
              </div>
            </div>

            <div
              ref={composerRef}
              className="nau-glass absolute inset-x-3 bottom-[calc(var(--nau-tabbar-space)+0.5rem)] rounded-[26px] p-2.5 shadow-[0_10px_36px_rgba(0,0,0,0.5)] lg:inset-x-5 lg:bottom-5 lg:p-3"
            >
              {llmMissing ? (
                <LlmMissingNotice onSetup={() => onNavigate("setup")} />
              ) : (
                <MessageInput
                  onSend={(text, photos) => send(text, null, photos)}
                  running={sending && activity !== null}
                  // z. B. /clear läuft: Senden gesperrt, damit der Entwurf nicht verloren geht.
                  blocked={historyPending || (sending && activity === null)}
                  onStop={stop}
                />
              )}
            </div>
          </section>

          {/* ── Trenner: Breite der Kalenderspalte ziehen ─── */}
          <div
            role="separator"
            aria-orientation="vertical"
            aria-label="Breite von Chat und Kalender ändern"
            aria-valuenow={Math.round(calendarPct)}
            aria-valuemin={MIN_CAL_PCT}
            aria-valuemax={MAX_CAL_PCT}
            tabIndex={0}
            onPointerDown={startResize}
            onDoubleClick={() => setCalendarPct(DEFAULT_CAL_PCT)}
            onKeyDown={(e) => {
              if (e.key === "ArrowLeft") setCalendarPct((p) => clampPct(p + 2));
              if (e.key === "ArrowRight") setCalendarPct((p) => clampPct(p - 2));
            }}
            className="group hidden w-6 shrink-0 cursor-col-resize touch-none items-center justify-center focus:outline-none lg:flex"
          >
            <div className="h-14 w-[3px] rounded-full bg-white/[0.08] transition-colors group-hover:bg-white/[0.25] group-focus-visible:bg-nau-accent" />
          </div>

          {/* ── Calendar column ─────────────────────────── */}
          <aside
            className="hidden h-full min-h-0 shrink-0 flex-col lg:flex"
            style={{ width: `${calendarPct}%` }}
          >
            <CalendarBoard
              variant="compact"
              onNavigate={onNavigate}
              proposals={activeProposals}
              onPickProposal={onPickSlot}
            />
          </aside>
        </div>
      </main>

      <RulesModal open={rulesModalOpen} onClose={closeRulesModal} />
      <NewEventModal
        open={newEventModalOpen}
        onClose={closeNewEventModal}
        onCreated={bumpCalendarReload}
      />
      <WeekViewModal
        open={weekViewModalOpen}
        onClose={closeWeekViewModal}
        onNavigate={onNavigate}
      />
      <FreeSlotsModal open={freeSlotsModalOpen} onClose={closeFreeSlotsModal} />
      <DeleteEventsModal
        open={deleteEventsModalOpen}
        onClose={closeDeleteEventsModal}
        onMutated={bumpCalendarReload}
      />
      <MoveEventsModal
        open={moveEventsModalOpen}
        onClose={closeMoveEventsModal}
        onMutated={bumpCalendarReload}
      />
    </>
  );
}

/** Fehler des letzten Laufs, direkt unter der Antwort, mit „Erneut senden“. */
function RunFailureNotice({ message, onRetry }: { message: string; onRetry: (() => void) | null }) {
  return (
    <div className="mb-6 flex flex-wrap items-center gap-3" role="alert">
      <span className="font-sans text-sm text-nau-danger">{message}</span>
      {onRetry && (
        <button
          type="button"
          onClick={onRetry}
          className="min-h-9 cursor-pointer rounded-full border border-nau-line bg-white/[0.03] px-3.5 py-1.5 font-sans text-sm text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent"
        >
          Erneut senden
        </button>
      )}
    </div>
  );
}

interface WelcomeBlockProps {
  onPickPrompt: (text: string) => void;
}

function WelcomeBlock({ onPickPrompt }: WelcomeBlockProps) {
  const prompts = [
    { cmd: "/frei", text: "Wann hab ich Zeit für einen Friseur diese Woche?" },
    { cmd: "/verschieben", text: "Verschiebe das 1:1 mit Lina auf morgen" },
    { cmd: "/termin", text: "Plane mir 2h Deep Work für die Spec" },
  ];

  return (
    <div className="flex flex-col justify-center py-6 lg:py-10">
      <div className="mb-6 font-sans text-sm font-medium text-nau-fg-dim lg:mb-10">{greeting()}</div>

      <h1 className="m-0 mb-5 font-sans text-[34px] font-normal leading-[1.05] tracking-tight text-nau-fg lg:text-6xl">
        Was steht heute
        <br />
        auf{" "}
        <span className="font-mono font-bold text-nau-accent">deinem Plan</span>?
      </h1>
      <p className="m-0 mb-8 max-w-[560px] font-sans text-base lg:mb-10 lg:text-lg leading-relaxed text-nau-fg-dim">
        Ich lese deine Kalender, finde freie Slots, mache dir Vorschläge — und verschiebe
        Termine, bevor sie kollidieren.
      </p>

      <div className="flex flex-col gap-3">
        <span className="mb-1 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim">
          // SCHNELLSTART
        </span>
        {prompts.map((p) => (
          <button
            key={p.text}
            type="button"
            onClick={() => onPickPrompt(p.text)}
            className="flex cursor-pointer items-center gap-4 rounded-2xl border border-nau-line bg-white/[0.03] px-5 py-4 text-left font-sans text-base text-nau-fg transition-colors hover:border-nau-accent hover:bg-white/[0.04]"
          >
            <span className="w-[92px] shrink-0 font-mono text-[11px] tracking-mono text-nau-accent">
              {p.cmd}
            </span>
            <span className="flex-1">{p.text}</span>
            <span className="text-lg text-nau-fg-dim">→</span>
          </button>
        ))}
      </div>
    </div>
  );
}

/** Ersetzt die Eingabe, solange der Nutzer kein eigenes Sprachmodell hat. */
function LlmMissingNotice({ onSetup }: { onSetup: () => void }) {
  return (
    <div className="flex flex-col gap-3 px-3 py-2 lg:flex-row lg:items-center lg:justify-between">
      <div className="min-w-0">
        <div className="font-mono text-[10px] tracking-mono-wide text-nau-accent">// SPRACHMODELL FEHLT</div>
        <p className="m-0 mt-1 font-sans text-sm leading-relaxed text-nau-fg">
          Bevor Nau antworten kann, brauchst du ein eigenes Sprachmodell.
        </p>
      </div>
      <button
        type="button"
        onClick={onSetup}
        className="min-h-11 shrink-0 cursor-pointer rounded-xl border border-nau-accent bg-nau-accent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-bg transition-opacity hover:opacity-90"
      >
        MODELL EINRICHTEN →
      </button>
    </div>
  );
}

/** Begrüßung nach Tageszeit statt immer „Guten Morgen“. */
function greeting(now = new Date()): string {
  const h = now.getHours();
  if (h < 11) return "Guten Morgen";
  if (h < 18) return "Guten Tag";
  return "Guten Abend";
}
