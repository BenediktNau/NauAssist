import { useEffect, useLayoutEffect, useRef, useState } from "react";
import type { SlotInfo } from "@/api/types";
import { useChat } from "@/hooks/useChat";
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
import { ThinkingTerminal } from "./nau/ThinkingTerminal";
import { PageLoader } from "./nau/PageLoader";
import type { AppPage } from "@/App";

const TOOL_STATUS_LABEL: Record<string, string> = {
  lookup_free_slots: "SUCHE FREIE SLOTS",
  get_calendar_range: "LESE KALENDER",
  create_event: "LEGE TERMIN AN",
  add_rule: "SPEICHERE REGEL",
  delete_rule: "LÖSCHE REGEL",
  list_rules: "LADE REGELN",
  present_proposals: "BEREITE VORSCHLÄGE VOR",
  web_search: "SUCHE IM WEB",
  fetch_webpage: "LESE WEBSEITE",
};

interface ChatViewProps {
  onNavigate: (page: AppPage) => void;
}

export function ChatView({ onNavigate }: ChatViewProps) {
  const {
    bubbles,
    toolStatus,
    error,
    sending,
    historyPending,
    send,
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
  } = useChat();
  const setupStatus = useSetupStatusQuery();
  const llmMissing = setupStatus.data?.llmConfigured === false;
  const scrollRef = useRef<HTMLDivElement | null>(null);
  const bottomRef = useRef<HTMLDivElement | null>(null);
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

  useEffect(() => {
    // Leerer Verlauf: Begrüßung von oben zeigen statt ans Ende zu springen.
    if (bubbles.length === 0) return;
    bottomRef.current?.scrollIntoView({ behavior: "smooth" });
  }, [bubbles, toolStatus, composerSpace]);

  const onPickSlot = (slot: SlotInfo) => {
    send(`Ich nehme den Slot ${formatSlot(slot)}.`);
  };

  if (historyPending) {
    return (
      <main className="nau-page-scroll flex h-full min-h-0 flex-col">
        <PageLoader />
      </main>
    );
  }

  const lastBubble = bubbles[bubbles.length - 1];
  const nauIsWriting =
    lastBubble?.kind === "message" &&
    lastBubble.role === "assistant" &&
    lastBubble.streaming &&
    lastBubble.content.length > 0;

  const liveLabel =
    sending && !nauIsWriting
      ? toolStatus && toolStatus.state === "started"
        ? (TOOL_STATUS_LABEL[toolStatus.name] ?? `WERKZEUG: ${toolStatus.name.toUpperCase()}`)
        : "DENKE NACH"
      : null;

  return (
    <>
      <main className="h-full min-h-0 lg:px-10 lg:pb-7 lg:pt-[calc(var(--nau-header-h)+1.5rem)]">
        <div className="mx-auto flex h-full w-full max-w-[1480px] gap-6">
          {/* ── Chat card ───────────────────────────────────── */}
          <section className="relative flex min-w-0 flex-1 flex-col overflow-hidden bg-nau-bg-alt lg:rounded-[20px] lg:border lg:border-white/[0.07]">
            <div
              ref={scrollRef}
              className="flex-1 overflow-y-auto px-[18px] pt-[calc(var(--nau-header-h)+1.5rem)] lg:px-9 lg:pt-8"
              style={{ paddingBottom: composerSpace }}
            >
              {bubbles.length === 0 && (
                <WelcomeBlock onPickPrompt={(text) => send(text)} />
              )}
              {bubbles.map((b) =>
                b.kind === "clear-marker" ? (
                  <ClearDivider key={b.id} createdAt={b.createdAt} />
                ) : (
                  <ChatBubble
                    key={b.id}
                    bubble={b}
                    onPickSlot={onPickSlot}
                    pickDisabled={sending}
                  />
                ),
              )}
              {liveLabel && <ThinkingTerminal label={liveLabel} />}
              {error && (
                <div className="mt-4 rounded-xl border border-nau-danger bg-white/[0.02] p-4 font-mono text-sm leading-relaxed text-nau-danger">
                  [ ! ] {error}
                </div>
              )}
              <div ref={bottomRef} />
            </div>

            <div
              ref={composerRef}
              className="nau-glass absolute inset-x-3 bottom-[calc(var(--nau-tabbar-space)+0.5rem)] rounded-[26px] p-2.5 shadow-[0_10px_36px_rgba(0,0,0,0.5)] lg:inset-x-5 lg:bottom-5 lg:p-3"
            >
              {llmMissing ? (
                <LlmMissingNotice onSetup={() => onNavigate("settings")} />
              ) : (
                <MessageInput onSend={send} disabled={sending} />
              )}
            </div>
          </section>

          {/* ── Calendar column ─────────────────────────── */}
          <aside className="hidden w-[560px] shrink-0 flex-col gap-5 overflow-y-auto pr-1 lg:flex xl:w-[620px]">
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
      <div className="mb-6 flex items-center gap-3.5 lg:mb-10">
        <span className="font-mono text-[15px] font-bold text-nau-accent">01</span>
        <span className="h-px w-10 bg-nau-line" />
        <span className="font-mono text-[12px] tracking-mono-wide text-nau-fg-dim">
          GUTEN MORGEN, NAU
        </span>
      </div>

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
