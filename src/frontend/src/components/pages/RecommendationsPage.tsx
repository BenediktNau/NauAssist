import { useEffect, useMemo, useRef, useState } from "react";
import { keepPreviousData, useQuery, useQueryClient } from "@tanstack/react-query";
import { queryKeys, useInvalidateCalendar } from "@/hooks/queries";
import { RefreshCw } from "lucide-react";
import { PageLoader } from "@/components/nau/PageLoader";
import {
  addSuggestionToCalendar,
  dismissSuggestion,
  EVENT_CONFIRMATION,
  listSuggestions,
  pickSuggestionSlot,
  pollSuggestionsNow,
  sendSuggestion,
  updateSuggestionDraft,
  type SuggestionDto,
  type SuggestionStatus,
} from "@/api/suggestions";

interface RecommendationsPageProps {
  /** Wenn gesetzt, scrollt die Seite nach Laden zu dieser Suggestion-ID (Deep-Link). */
  focusSuggestionId?: number | null;
  /** Wird gerufen, sobald gescrollt wurde — Parent kann den Focus zurücksetzen. */
  onFocusHandled?: () => void;
}

const STATUS_TABS: { key: SuggestionStatus | "all"; label: string }[] = [
  { key: "pending", label: "Offen" },
  { key: "responded", label: "Erledigt" },
  { key: "dismissed", label: "Verworfen" },
  { key: "all", label: "Alle" },
];

export function RecommendationsPage({
  focusSuggestionId,
  onFocusHandled,
}: RecommendationsPageProps) {
  const [filter, setFilter] = useState<SuggestionStatus | "all">("pending");
  const [polling, setPolling] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [pollMessage, setPollMessage] = useState<string | null>(null);

  const queryClient = useQueryClient();
  const invalidateCalendar = useInvalidateCalendar();
  const suggestionsQuery = useQuery({
    queryKey: queryKeys.suggestions(filter),
    queryFn: () => listSuggestions(filter === "all" ? undefined : filter),
    placeholderData: keepPreviousData,
  });
  const items = useMemo(() => suggestionsQuery.data ?? [], [suggestionsQuery.data]);
  const reloadSuggestions = () =>
    queryClient.invalidateQueries({ queryKey: queryKeys.suggestionsPrefix });

  // Wenn ein Deep-Link-Ziel auch in "responded"/"dismissed" liegt, müssen wir den
  // Status-Filter ggf. lockern, damit der Eintrag in der Liste ist.
  useEffect(() => {
    if (focusSuggestionId && filter === "pending") {
      const inList = items.some((s) => s.id === focusSuggestionId);
      if (!inList && items.length > 0) setFilter("all");
    }
  }, [focusSuggestionId, items, filter]);

  const onPollNow = async () => {
    setPolling(true);
    setPollMessage(null);
    setError(null);
    try {
      const r = await pollSuggestionsNow();
      setPollMessage(
        r.skipped
          ? "Eine Prüfung läuft bereits."
          : `Geprüft: ${r.signalCount === 1 ? "1 neue Nachricht" : `${r.signalCount} neue Nachrichten`}${
              r.errorCount > 0 ? `, ${r.errorCount} Fehler` : ""
            }.`,
      );
      await reloadSuggestions();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setPolling(false);
    }
  };

  const replaceItem = (updated: SuggestionDto) =>
    queryClient.setQueryData<SuggestionDto[]>(queryKeys.suggestions(filter), (prev) =>
      prev?.map((s) => (s.id === updated.id ? updated : s)),
    );

  const onPick = async (id: number, slotIndex: number) => {
    setError(null);
    try {
      const updated = await pickSuggestionSlot(id, slotIndex);
      replaceItem(updated);
      void reloadSuggestions();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const onDismiss = async (id: number) => {
    setError(null);
    try {
      await dismissSuggestion(id);
      await reloadSuggestions();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const onSaveDraft = async (id: number, text: string) => {
    setError(null);
    try {
      const updated = await updateSuggestionDraft(id, text);
      replaceItem(updated);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const onSend = async (id: number, text: string) => {
    setError(null);
    try {
      const updated = await sendSuggestion(id, text);
      replaceItem(updated);
      void reloadSuggestions();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const onAddToCalendar = async (id: number) => {
    setError(null);
    try {
      const updated = await addSuggestionToCalendar(id);
      replaceItem(updated);
      void reloadSuggestions();
      // Kalender-Ansichten sollen den neuen Termin sofort zeigen.
      invalidateCalendar();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  const displayError =
    error ?? (suggestionsQuery.error ? suggestionsQuery.error.message : null);

  return (
    // Header + MobileTabBar liefert die Layout-Hülle; hier nur der scrollbare Inhalt.
    <div className="nau-page-scroll h-full overflow-y-auto">
      <div className="mx-auto w-full max-w-[1100px] px-4 py-6 lg:px-8 lg:py-10">
        {suggestionsQuery.isPending ? (
          <PageLoader label="LADE EMPFEHLUNGEN" />
        ) : (
          <>
            <div className="mb-4 flex items-center justify-between gap-3">
              <div className="min-w-0">
                <h1 className="m-0 font-sans text-lg font-semibold leading-tight text-nau-fg">
                  Empfehlungen
                </h1>
              </div>
              <button
                type="button"
                onClick={onPollNow}
                disabled={polling}
                className="inline-flex shrink-0 cursor-pointer items-center gap-1.5 rounded-xl border border-nau-line bg-transparent px-3 py-1.5 font-sans text-[13px] text-nau-fg-dim hover:text-nau-fg disabled:opacity-50"
              >
                <RefreshCw size={14} strokeWidth={1.6} className={polling ? "animate-spin" : ""} />
                {polling ? "Prüfe …" : "Jetzt prüfen"}
              </button>
            </div>

            <div
              role="tablist"
              aria-label="Status-Filter"
              className="mb-5 inline-flex rounded-xl border border-nau-line p-0.5"
            >
              {STATUS_TABS.map((t) => {
                const active = filter === t.key;
                return (
                  <button
                    key={t.key}
                    type="button"
                    role="tab"
                    aria-selected={active}
                    onClick={() => setFilter(t.key)}
                    className="cursor-pointer rounded-[10px] border-none px-2.5 py-1 font-sans text-[13px]"
                    style={{
                      background: active ? "#facc15" : "transparent",
                      color: active ? "#0a0a0a" : "#f5f5f4",
                    }}
                  >
                    {t.label}
                  </button>
                );
              })}
            </div>

            {pollMessage && (
              <div className="mb-4 rounded-xl border border-nau-line bg-white/[0.02] px-4 py-2.5 font-sans text-[13px] text-nau-fg-dim">
                {pollMessage}
              </div>
            )}
            {displayError && (
              <div className="mb-4 rounded-xl border border-nau-danger bg-white/[0.02] px-4 py-3 font-sans text-sm text-nau-danger">
                {displayError}
              </div>
            )}

            {items.length === 0 ? (
              <EmptyState
                text={
                  filter === "pending"
                    ? "Keine offenen Empfehlungen."
                    : "Nichts gefunden."
                }
              />
            ) : (
              <ul className="flex flex-col gap-3">
                {items.map((s) => (
                  <SuggestionCard
                    key={s.id}
                    suggestion={s}
                    onPick={onPick}
                    onDismiss={onDismiss}
                    onSaveDraft={onSaveDraft}
                    onSend={onSend}
                    onAddToCalendar={onAddToCalendar}
                    focused={focusSuggestionId === s.id}
                    onFocusHandled={onFocusHandled}
                  />
                ))}
              </ul>
            )}
          </>
        )}
      </div>
    </div>
  );
}

interface SuggestionCardProps {
  suggestion: SuggestionDto;
  onPick: (id: number, slotIndex: number) => void;
  onDismiss: (id: number) => void;
  onSaveDraft: (id: number, text: string) => Promise<void> | void;
  onSend: (id: number, text: string) => Promise<void> | void;
  onAddToCalendar: (id: number) => Promise<void> | void;
  focused?: boolean;
  onFocusHandled?: () => void;
}

function SuggestionCard({
  suggestion,
  onPick,
  onDismiss,
  onSaveDraft,
  onSend,
  onAddToCalendar,
  focused,
  onFocusHandled,
}: SuggestionCardProps) {
  const isPending = suggestion.status === "pending";
  const isEvent = suggestion.intent === EVENT_CONFIRMATION;
  const [adding, setAdding] = useState(false);
  const hasPick = suggestion.pickedSlot !== null && suggestion.pickedSlot !== undefined;

  const [draft, setDraft] = useState(suggestion.draftReply);
  const [serverDraft, setServerDraft] = useState(suggestion.draftReply);
  const [saving, setSaving] = useState(false);
  const [sending, setSending] = useState(false);
  const [copied, setCopied] = useState(false);
  const debounceRef = useRef<number | null>(null);
  const liRef = useRef<HTMLLIElement | null>(null);

  useEffect(() => {
    if (focused && liRef.current) {
      liRef.current.scrollIntoView({ behavior: "smooth", block: "center" });
      onFocusHandled?.();
    }
  }, [focused, onFocusHandled]);

  useEffect(() => {
    // Backend hat den Draft aktualisiert (z.B. nach Slot-Pick) — übernehmen,
    // aber nur wenn der User nicht gerade selbst editiert.
    if (serverDraft !== suggestion.draftReply && draft === serverDraft) {
      setDraft(suggestion.draftReply);
    }
    setServerDraft(suggestion.draftReply);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [suggestion.draftReply]);

  const scheduleSave = (text: string) => {
    setDraft(text);
    if (debounceRef.current !== null) {
      window.clearTimeout(debounceRef.current);
    }
    debounceRef.current = window.setTimeout(async () => {
      if (text === serverDraft) return;
      setSaving(true);
      try {
        await onSaveDraft(suggestion.id, text);
      } finally {
        setSaving(false);
      }
    }, 600);
  };

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(draft);
      setCopied(true);
      window.setTimeout(() => setCopied(false), 1500);
    } catch {
      // Clipboard kann ohne https blockt sein — fallback ohne UI-Hint
    }
  };

  const send = async () => {
    const requester = suggestion.requester ? ` an ${suggestion.requester}` : "";
    if (!confirm(`Antwort jetzt per ${sourceLabel(suggestion.source)}${requester} senden?`)) return;
    setSending(true);
    try {
      await onSend(suggestion.id, draft);
    } finally {
      setSending(false);
    }
  };

  const addToCalendar = async () => {
    setAdding(true);
    try {
      await onAddToCalendar(suggestion.id);
    } finally {
      setAdding(false);
    }
  };

  return (
    <li
      ref={liRef}
      className={
        "rounded-2xl border bg-white/[0.03] p-4 lg:p-5 transition-colors " +
        (focused ? "border-nau-accent" : "border-nau-line")
      }
    >
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
        <span className="rounded-md bg-white/[0.07] px-1.5 py-0.5 font-sans text-[11px] text-nau-fg-dim">
          {sourceLabel(suggestion.source)}
        </span>
        {suggestion.requester && (
          <span className="font-sans text-sm font-medium text-nau-fg">
            {suggestion.requester}
          </span>
        )}
        <span className="font-sans text-[12px] text-nau-fg-dim">
          {formatRelative(suggestion.createdAt)}
        </span>
        <span
          className={
            "ml-auto font-sans text-[12px] " +
            (suggestion.status === "responded" ? "text-nau-accent" : "text-nau-fg-dim")
          }
        >
          {isEvent && suggestion.status === "responded"
            ? "Eingetragen"
            : STATUS_LABELS[suggestion.status]}
        </span>
      </div>

      {suggestion.topic && (
        <div className="mt-2 font-sans text-base text-nau-fg">{suggestion.topic}</div>
      )}
      {suggestion.quotedText && (
        <blockquote className="mt-2 border-l-2 border-nau-line pl-3 font-sans text-sm italic leading-relaxed text-nau-fg-dim">
          {suggestion.quotedText}
        </blockquote>
      )}

      {isEvent && suggestion.slots.length > 0 && (
        <div className="mt-3 rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-2.5">
          <div className="font-sans text-[15px] font-medium text-nau-fg">
            {formatSlotRange(suggestion.slots[0].start, suggestion.slots[0].end)}
          </div>
          {suggestion.eventLocation && (
            <div className="mt-0.5 font-sans text-sm text-nau-fg-dim">
              {suggestion.eventLocation}
            </div>
          )}
        </div>
      )}

      {!isEvent && suggestion.slots.length > 0 && (
        <div className="mt-3 flex flex-wrap gap-2">
          {suggestion.slots.map((slot, idx) => (
            <button
              key={`${suggestion.id}-${idx}`}
              type="button"
              disabled={!isPending}
              onClick={() => onPick(suggestion.id, idx)}
              className={
                "flex cursor-pointer flex-col items-start rounded-xl border bg-transparent px-3 py-2 text-left font-sans text-[13px] transition-colors " +
                (suggestion.pickedSlot === idx
                  ? "border-nau-accent bg-nau-accent/10 text-nau-accent"
                  : "border-nau-line text-nau-fg-dim hover:border-nau-accent hover:text-nau-fg") +
                (isPending ? "" : " opacity-60")
              }
            >
              <span>{formatSlotRange(slot.start, slot.end)}</span>
              {slot.note && <span className="mt-0.5 text-[12px] text-nau-fg-dim">{slot.note}</span>}
            </button>
          ))}
        </div>
      )}

      {(hasPick || draft) && (
        <div className="mt-4">
          <div className="mb-1.5 flex items-center gap-3 font-sans text-[12px] text-nau-fg-dim">
            <span>Antwort-Entwurf</span>
            {saving && <span className="text-nau-accent">Speichere …</span>}
          </div>
          <textarea
            value={draft}
            onChange={(e) => scheduleSave(e.target.value)}
            disabled={!isPending}
            rows={3}
            className="w-full resize-y rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-2.5 font-sans text-sm leading-relaxed text-nau-fg disabled:opacity-60"
          />
        </div>
      )}

      <div className="mt-4 flex flex-wrap gap-2">
        {isEvent && isPending && (
          <button
            type="button"
            onClick={addToCalendar}
            disabled={adding}
            className="inline-flex cursor-pointer items-center rounded-xl border-none bg-nau-accent px-3 py-1.5 font-sans text-[13px] font-medium text-nau-bg hover:bg-yellow-300 disabled:opacity-40"
          >
            {adding ? "Trage ein …" : "In Kalender eintragen"}
          </button>
        )}
        {(hasPick || draft) && (
          <button
            type="button"
            onClick={copy}
            disabled={!draft}
            className="inline-flex cursor-pointer items-center rounded-xl border border-nau-line bg-transparent px-3 py-1.5 font-sans text-[13px] text-nau-fg-dim hover:text-nau-fg disabled:opacity-40"
          >
            {copied ? "Kopiert" : "Kopieren"}
          </button>
        )}
        {isPending && hasPick && (
          <button
            type="button"
            onClick={send}
            disabled={sending || !draft}
            className="inline-flex cursor-pointer items-center rounded-xl border-none bg-nau-accent px-3 py-1.5 font-sans text-[13px] font-medium text-nau-bg hover:bg-yellow-300 disabled:opacity-40"
          >
            {sending ? "Sende …" : `Per ${sourceLabel(suggestion.source)} senden`}
          </button>
        )}
        {isPending && (
          <button
            type="button"
            onClick={() => onDismiss(suggestion.id)}
            className="inline-flex cursor-pointer items-center rounded-xl border border-nau-line bg-transparent px-3 py-1.5 font-sans text-[13px] text-nau-fg-dim hover:text-nau-fg disabled:opacity-40 hover:!text-nau-danger"
          >
            Verwerfen
          </button>
        )}
      </div>
    </li>
  );
}

const STATUS_LABELS: Record<SuggestionStatus, string> = {
  pending: "Offen",
  responded: "Erledigt",
  dismissed: "Verworfen",
};

function sourceLabel(source: string): string {
  if (source === "imap") return "E-Mail";
  if (source === "whatsapp") return "WhatsApp";
  if (source === "matrix") return "Matrix";
  return source;
}

function EmptyState({ text }: { text: string }) {
  return (
    <div className="rounded-2xl border border-nau-line bg-nau-bg-alt px-6 py-10 text-center font-sans text-sm text-nau-fg-dim">
      {text}
    </div>
  );
}

function formatSlotRange(startIso: string, endIso: string): string {
  const start = new Date(startIso);
  const end = new Date(endIso);
  const day = start.toLocaleDateString("de-DE", {
    weekday: "short",
    day: "2-digit",
    month: "2-digit",
  });
  const t = (d: Date) =>
    d.toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" });
  return `${day} ${t(start)}–${t(end)}`;
}

function formatRelative(iso: string): string {
  const then = new Date(iso).getTime();
  const diffSec = Math.max(0, (Date.now() - then) / 1000);
  if (diffSec < 60) return "gerade eben";
  if (diffSec < 3600) return `vor ${Math.floor(diffSec / 60)} min`;
  if (diffSec < 86400) return `vor ${Math.floor(diffSec / 3600)} h`;
  return new Date(iso).toLocaleDateString("de-DE");
}
