import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { clearSession, getHistory } from "@/api/client";
import { RateLimitedError, RunActiveError, cancelRun, openRun, type RunSource } from "@/api/chatStream";
import { LlmNotConfiguredError } from "@/api/setup";
import type { ChatView, NauDraft, NewsletterSender } from "@/api/mail";
import type { ClearMarkerDto, MessageDto, SlotInfo } from "@/api/types";
import { queryKeys, useInvalidateCalendar } from "@/hooks/queries";

export interface MessageBubble {
  kind: "message";
  /**
   * Server-ID, sobald bekannt (nach `done`). Bis dahin temporäre Negativ-IDs.
   */
  id: number;
  role: "user" | "assistant";
  content: string;
  /** Bildquellen der mitgeschickten Fotos. */
  photos: string[];
  proposals: SlotInfo[] | null;
  /** Newsletter zum Abbestellen. */
  newsletters: NewsletterSender[] | null;
  incomplete: boolean;
  /** true, solange die Antwort live reinkommt. */
  streaming: boolean;
  /** ISO-8601 Timestamp der Nachricht (server-seitig bei History, sonst Client-Zeit). */
  createdAt: string;
}

/** Fehler des letzten Laufs — steht unter der letzten Antwort, bis zur nächsten Nachricht. */
export interface RunFailure {
  kind:
    | "cancelled"
    | "rate_limited"
    | "connection"
    | "not_delivered"
    | "agent"
    | "internal"
    | "busy"
    | "restart";
  message: string;
  /** Nachricht, die „Erneut senden“ wiederholt (null, wenn es keine gibt). */
  retryText: string | null;
  /** Date.now() beim Start des betroffenen Laufs — nur eine spätere Antwort erledigt den Fehler. */
  since: number;
}

export interface ClearMarkerBubble {
  kind: "clear-marker";
  id: number;
  createdAt: string;
}

export type ChatBubble = MessageBubble | ClearMarkerBubble;

/** Verbindung zum Mail-Editor. */
export interface DraftTarget {
  /** Postfach für einen Entwurf von Nau; null = kein Postfach eingerichtet. */
  accountId: () => number | null;
  apply: (draft: NauDraft) => void;
}

export function isMessageBubble(b: ChatBubble): b is MessageBubble {
  return b.kind === "message";
}

/** Was Nau gerade tut — für die Statuszeile. */
export interface RunActivity {
  /** Date.now() beim Start (bzw. beim Wiederaufnehmen eines fremden Laufs). */
  startedAt: number;
  phase: "thinking" | "writing" | "tool";
  tool: string | null;
  /** Date.now() des letzten Ereignisses — „Schreibt“ gilt nur, solange Text fließt. */
  lastEventAt: number;
}

export interface ActiveProposals {
  /** ID der Assistant-Bubble, deren Proposals das sind — wechselt nur bei neuen Vorschlägen. */
  messageId: number;
  slots: SlotInfo[];
}

export interface ChatState {
  bubbles: ChatBubble[];
  activity: RunActivity | null;
  failure: RunFailure | null;
  error: string | null;
  sending: boolean;
  historyPending: boolean;
  activeProposals: ActiveProposals | null;
  rulesModalOpen: boolean;
  newEventModalOpen: boolean;
  weekViewModalOpen: boolean;
  freeSlotsModalOpen: boolean;
  deleteEventsModalOpen: boolean;
  moveEventsModalOpen: boolean;
}

function newAgentBubble(): MessageBubble {
  return {
    kind: "message",
    id: freshTempId(),
    role: "assistant",
    content: "",
    photos: [],
    proposals: null,
    newsletters: null,
    incomplete: false,
    streaming: true,
    createdAt: new Date().toISOString(),
  };
}

const TEMP_ID_OFFSET = -1; // temporäre IDs sind negativ, dann gibt es keine Kollision mit DB-IDs
let nextTempId = TEMP_ID_OFFSET;
const freshTempId = () => nextTempId--;

function parseCard(json: string | null): Pick<MessageBubble, "proposals" | "newsletters"> {
  try {
    const card = json ? (JSON.parse(json) as SlotInfo[] | { newsletters?: NewsletterSender[]; proposals?: SlotInfo[] | null }) : null;
    if (Array.isArray(card)) return { proposals: card, newsletters: null };
    return { proposals: card?.proposals ?? null, newsletters: card?.newsletters ?? null };
  } catch {
    return { proposals: null, newsletters: null };
  }
}

const DAY_START_HOUR = 5;

/** Ohne jedes Lebenszeichen so lange → Verbindung gilt als tot, neu verbinden. */
const WATCHDOG_MS = 45_000;
/** App wieder sichtbar nach so viel Stille → sofort neu verbinden (über dem 15-s-Ping-Takt). */
const VISIBLE_STALE_MS = 20_000;
/** Nachschau beim Öffnen: ohne Antwort in dieser Zeit aufgeben, damit spätere Nachschauen nicht blockieren. */
const PROBE_TIMEOUT_MS = 15_000;
/** Nach „Verbindung verloren“: so oft nachsehen, ob die Antwort inzwischen da ist. */
const LOST_POLL_MS = 10_000;
const MAX_RECONNECTS = 2;

const CONNECTION_LOST = "Verbindung verloren – die Antwort erscheint, sobald sie fertig ist.";

type FailureInfo = Omit<RunFailure, "retryText" | "since">;

function failureFromServer(data: { message: string; code?: string }): FailureInfo {
  if (data.code === "cancelled") return { kind: "cancelled", message: "Abgebrochen." };
  if (data.code === "internal") return { kind: "internal", message: "Interner Fehler." };
  if (data.code === "restart") return { kind: "restart", message: data.message };
  return { kind: "agent", message: data.message };
}

/**
 * Jüngste vergangene 5-Uhr-Marke in der Browser-Lokalzeit.
 * Vor 5 Uhr morgens zählt der Vortag noch zum aktuellen "Chat-Tag".
 */
function currentDayStart(now: Date): Date {
  const cutoff = new Date(now);
  cutoff.setHours(DAY_START_HOUR, 0, 0, 0);
  if (now.getTime() < cutoff.getTime()) {
    cutoff.setDate(cutoff.getDate() - 1);
  }
  return cutoff;
}

const CLEAR_MARKER_ID_BIAS = 1_000_000; // Marker-IDs werden offset, um Kollision mit message.id zu vermeiden

function mapHistory(msgs: MessageDto[], markers: ClearMarkerDto[]): ChatBubble[] {
  const cutoff = currentDayStart(new Date()).getTime();

  const messageBubbles: ChatBubble[] = msgs
    .filter((m) => new Date(m.createdAt).getTime() >= cutoff)
    .map((m): MessageBubble => ({
      kind: "message",
      id: m.id,
      role: m.role,
      content: m.content,
      photos: (m.imageIds ?? []).map((id) => `/api/chat/images/${id}`),
      ...parseCard(m.proposalsJson),
      incomplete: m.incomplete,
      streaming: false,
      createdAt: m.createdAt,
    }));

  const markerBubbles: ChatBubble[] = markers
    .filter((m) => new Date(m.createdAt).getTime() >= cutoff)
    .map((m): ClearMarkerBubble => ({
      kind: "clear-marker",
      id: m.id + CLEAR_MARKER_ID_BIAS,
      createdAt: m.createdAt,
    }));

  return [...messageBubbles, ...markerBubbles].sort(
    (a, b) => new Date(a.createdAt).getTime() - new Date(b.createdAt).getTime(),
  );
}

export function useChat(): ChatState & {
  /** view: was der Nutzer gerade vor sich hat (Schnellchat). */
  send: (text: string, view?: ChatView | null, photos?: string[]) => void;
  /** Empfänger für neuen Entwurfstext von Nau; null = kein Entwurf offen. */
  setDraftTarget: (target: DraftTarget | null) => void;
  stop: () => void;
  retry: () => void;
  closeRulesModal: () => void;
  closeNewEventModal: () => void;
  closeWeekViewModal: () => void;
  closeFreeSlotsModal: () => void;
  closeDeleteEventsModal: () => void;
  closeMoveEventsModal: () => void;
  bumpCalendarReload: () => void;
} {
  const [bubbles, setBubbles] = useState<ChatBubble[]>([]);
  const [activity, setActivity] = useState<RunActivity | null>(null);
  const [failure, setFailure] = useState<RunFailure | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [sending, setSendingState] = useState(false);
  const [rulesModalOpen, setRulesModalOpen] = useState(false);
  const [newEventModalOpen, setNewEventModalOpen] = useState(false);
  const [weekViewModalOpen, setWeekViewModalOpen] = useState(false);
  const [freeSlotsModalOpen, setFreeSlotsModalOpen] = useState(false);
  const [deleteEventsModalOpen, setDeleteEventsModalOpen] = useState(false);
  const [moveEventsModalOpen, setMoveEventsModalOpen] = useState(false);

  // Lauf-Zustand in Refs: Stream-Callbacks und Wachhund brauchen den aktuellen Stand.
  const sendingRef = useRef(false);
  const abortRef = useRef<AbortController | null>(null);
  /** Abbruch durch Wachhund/Sichtbarkeit → neu verbinden (sonst: Unmount/Stopp, nichts tun). */
  const staleAbortRef = useRef(false);
  const lastActivityRef = useRef(0);
  /** Temp-ID der Antwort-Bubble des aktuellen Laufs. */
  const agentIdRef = useRef<number | null>(null);
  const retryTextRef = useRef<string | null>(null);
  const photosRef = useRef<string[]>([]);
  const viewRef = useRef<ChatView | null>(null);
  const draftTargetRef = useRef<DraftTarget | null>(null);
  /**
   * Entwurfs-Ereignisse des Laufs: angewendet bzw. in dieser Verbindung gesehen. Beim Wiederverbinden
   * wiederholt der Server alles — ein Entwurf darf dann nicht erneut überschrieben werden.
   */
  const draftsAppliedRef = useRef(0);
  const draftsSeenRef = useRef(0);
  const reconnectsRef = useRef(0);
  const openedRef = useRef(false);
  /** Date.now() beim Start des aktuellen Laufs (Senden oder Anhängen). */
  const runStartedAtRef = useRef(0);
  /** Lauf-ID des aktuellen Laufs — Wiederverbinden trifft nur ihn. */
  const runIdRef = useRef<string | null>(null);
  /** Geplantes Wiederverbinden — genau einer, wird bei jedem Lauf-Wechsel verworfen. */
  const reconnectTimerRef = useRef<number | null>(null);
  /** Beim Anhängen an einen fremden Lauf die Fehlerzeile stehen lassen (409 run_active). */
  const keepFailureRef = useRef(false);
  const failureRef = useRef<RunFailure | null>(null);
  useEffect(() => {
    failureRef.current = failure;
  }, [failure]);

  const clearReconnectTimer = useCallback(() => {
    if (reconnectTimerRef.current !== null) {
      window.clearTimeout(reconnectTimerRef.current);
      reconnectTimerRef.current = null;
    }
  }, []);

  const setSending = useCallback((v: boolean) => {
    sendingRef.current = v;
    setSendingState(v);
  }, []);

  const queryClient = useQueryClient();
  const invalidateCalendar = useInvalidateCalendar();
  const historyQuery = useQuery({
    queryKey: queryKeys.chatHistory,
    queryFn: getHistory,
  });

  // Bubbles aus dem Cache übernehmen — aber nie während eines laufenden
  // Streams (sonst würde die live wachsende Antwort überschrieben).
  // dataUpdatedAt-Guard: nach Stream-Ende nicht mit altem Cache-Stand
  // zurückspringen, sondern erst beim nächsten frischen Fetch syncen.
  const lastSyncedAtRef = useRef(0);
  useEffect(() => {
    if (sending) return;
    if (!historyQuery.data) return;
    if (historyQuery.dataUpdatedAt === lastSyncedAtRef.current) return;
    lastSyncedAtRef.current = historyQuery.dataUpdatedAt;
    const mapped = mapHistory(historyQuery.data.messages, historyQuery.data.markers);
    setBubbles(mapped);
    // „Verbindung verloren“ ist erledigt, sobald die fertige Antwort im Verlauf steht.
    const lost = failureRef.current;
    const last = mapped[mapped.length - 1];
    if (
      lost?.kind === "connection" &&
      last &&
      isMessageBubble(last) &&
      last.role === "assistant" &&
      !last.incomplete &&
      new Date(last.createdAt).getTime() >= lost.since
    ) {
      setFailure(null);
    }
  }, [sending, historyQuery.data, historyQuery.dataUpdatedAt]);

  const reloadHistory = useCallback(async () => {
    await queryClient.invalidateQueries({ queryKey: queryKeys.chatHistory });
  }, [queryClient]);

  const patchAgent = useCallback((patch: (b: MessageBubble) => MessageBubble) => {
    const id = agentIdRef.current;
    if (id === null) return;
    setBubbles((prev) => prev.map((b) => (isMessageBubble(b) && b.id === id ? patch(b) : b)));
  }, []);

  /** Lauf ist vorbei (egal wie): Eingabe frei, Verlauf und Kalender neu laden. */
  const finishRun = useCallback(() => {
    patchAgent((b) => ({ ...b, streaming: false }));
    // Snapshots, die vor/während des Streams gefetcht wurden, beim Sync
    // überspringen — sonst blitzt kurz eine History ohne die eben
    // gestreamten Nachrichten auf, bis der frische Refetch landet.
    lastSyncedAtRef.current = queryClient.getQueryState(queryKeys.chatHistory)?.dataUpdatedAt ?? 0;
    clearReconnectTimer();
    abortRef.current = null;
    agentIdRef.current = null;
    runIdRef.current = null;
    reconnectsRef.current = 0;
    setSending(false);
    setActivity(null);
    invalidateCalendar();
    void queryClient.invalidateQueries({ queryKey: queryKeys.chatHistory });
    // Nau kann Mails verschoben oder Regeln angelegt haben.
    void queryClient.invalidateQueries({ queryKey: queryKeys.mailPrefix });
  }, [patchAgent, queryClient, invalidateCalendar, setSending, clearReconnectTimer]);

  const failRun = useCallback(
    (info: FailureInfo) => {
      patchAgent((b) => ({ ...b, incomplete: true }));
      setFailure({ ...info, retryText: retryTextRef.current, since: runStartedAtRef.current });
      finishRun();
    },
    [patchAgent, finishRun],
  );

  const startRunRef = useRef<(source: RunSource) => void>(() => {});
  const resumeIfIdleRef = useRef<(keepFailure?: boolean) => void>(() => {});

  const startRun = useCallback(
    (source: RunSource): AbortController => {
      clearReconnectTimer();
      const ctrl = new AbortController();
      abortRef.current = ctrl;
      staleAbortRef.current = false;
      lastActivityRef.current = Date.now();
      let finished = false;

      const reconnect = () => {
        if (agentIdRef.current === null) {
          abortRef.current = null; // Nachschau beim Öffnen fehlgeschlagen: still aufgeben.
          return;
        }
        if (reconnectsRef.current >= MAX_RECONNECTS) {
          failRun({ kind: "connection", message: CONNECTION_LOST });
          return;
        }
        reconnectsRef.current += 1;
        clearReconnectTimer();
        reconnectTimerRef.current = window.setTimeout(() => {
          reconnectTimerRef.current = null;
          startRunRef.current({ kind: "resume", activeOnly: false, runId: runIdRef.current });
        }, 1000 * reconnectsRef.current);
      };

      const ignored = () => finished || (ctrl.signal.aborted && !staleAbortRef.current);

      openRun({
        source,
        signal: ctrl.signal,
        onActivity: () => {
          lastActivityRef.current = Date.now();
        },
        onOpen: (serverRunId) => {
          draftsSeenRef.current = 0;
          openedRef.current = true;
          reconnectsRef.current = 0; // Verbindung steht wieder: Fehlversuche zählen neu.
          if (serverRunId) runIdRef.current = serverRunId;
          if (source.kind !== "resume") return;
          if (agentIdRef.current === null) {
            // Beim Öffnen der App läuft noch ein Lauf (z. B. Handy war gesperrt): sichtbar machen.
            const bubble = newAgentBubble();
            agentIdRef.current = bubble.id;
            runStartedAtRef.current = Date.now();
            if (!keepFailureRef.current) {
              retryTextRef.current = null;
              setFailure(null);
            }
            keepFailureRef.current = false;
            setBubbles((prev) => [...prev, bubble]);
            setSending(true);
            setActivity({ startedAt: Date.now(), phase: "thinking", tool: null, lastEventAt: Date.now() });
          } else {
            // Der Server wiederholt alle Ereignisse des Laufs — Antwort neu aufbauen.
            patchAgent((b) => ({ ...b, content: "", proposals: null, newsletters: null }));
          }
        },
        onEvent: (ev) => {
          switch (ev.event) {
            case "token":
              patchAgent((b) => ({ ...b, content: b.content + ev.data.text }));
              setActivity((a) => a && { ...a, phase: "writing", tool: null, lastEventAt: Date.now() });
              break;
            case "tool_started":
              setActivity((a) => a && { ...a, phase: "tool", tool: ev.data.name, lastEventAt: Date.now() });
              break;
            case "tool_finished":
              setActivity((a) => a && { ...a, phase: "thinking", tool: null, lastEventAt: Date.now() });
              break;
            case "proposals":
              patchAgent((b) => ({ ...b, proposals: ev.data }));
              break;
            case "newsletters":
              patchAgent((b) => ({ ...b, newsletters: ev.data }));
              break;
            case "draft":
              draftsSeenRef.current += 1;
              if (draftsSeenRef.current > draftsAppliedRef.current) {
                draftsAppliedRef.current = draftsSeenRef.current;
                draftTargetRef.current?.apply(ev.data);
              }
              break;
            case "done":
              finished = true;
              patchAgent((b) => ({ ...b, id: ev.data.messageId, streaming: false }));
              finishRun();
              break;
            case "error":
              finished = true;
              failRun(failureFromServer(ev.data));
              break;
          }
        },
      })
        .then((result) => {
          if (ignored()) return;
          if (result === "none") {
            if (agentIdRef.current === null) {
              abortRef.current = null; // Beim Öffnen: kein Lauf aktiv.
              // Ein Lauf kann gerade erst fertig geworden sein: frischen Verlauf holen.
              void queryClient.invalidateQueries({ queryKey: queryKeys.chatHistory });
            } else if (!openedRef.current) {
              // Die Nachricht ist nie beim Server angekommen.
              // Eigene Art: eine ältere Antwort im Verlauf darf diesen Fehler nicht wegräumen.
              failRun({ kind: "not_delivered", message: "Nachricht nicht angekommen – bitte erneut senden." });
            } else {
              finishRun(); // Lauf schon vorbei — die Antwort steht im Verlauf.
            }
            return;
          }
          reconnect(); // Stream endete ohne done/error.
        })
        .catch((e: unknown) => {
          if (ignored()) return;
          if (agentIdRef.current === null) {
            abortRef.current = null; // Nachschau im Hintergrund: Fehler still schlucken.
            return;
          }
          if (e instanceof LlmNotConfiguredError) {
            // Chat-Sperre übernimmt die Anzeige (Status neu laden statt Fehlertext).
            void queryClient.invalidateQueries({ queryKey: queryKeys.setupStatus });
            finishRun();
          } else if (e instanceof RateLimitedError) {
            failRun({ kind: "rate_limited", message: e.message });
          } else if (e instanceof RunActiveError) {
            // Ein anderer Lauf ist noch aktiv (z. B. vom anderen Gerät): Nachricht bleibt zum
            // erneuten Senden stehen, und die App hängt sich an den laufenden Lauf an.
            failRun({ kind: "busy", message: e.message });
            window.setTimeout(() => resumeIfIdleRef.current(true), 0);
          } else {
            reconnect();
          }
        });
      return ctrl;
    },
    [failRun, finishRun, patchAgent, queryClient, setSending, clearReconnectTimer],
  );
  useEffect(() => {
    startRunRef.current = startRun;
  }, [startRun]);

  // Wachhund: ohne Lebenszeichen gilt die Verbindung als tot → neu verbinden.
  // Wird die App wieder sichtbar (Handy entsperrt), schon nach kürzerer Stille.
  useEffect(() => {
    if (!sending) return;
    const check = (thresholdMs: number) => {
      const ctrl = abortRef.current;
      if (!ctrl || Date.now() - lastActivityRef.current <= thresholdMs) return;
      staleAbortRef.current = true;
      ctrl.abort();
    };
    const interval = window.setInterval(() => check(WATCHDOG_MS), 5_000);
    const onVisible = () => {
      if (document.visibilityState === "visible") check(VISIBLE_STALE_MS);
    };
    document.addEventListener("visibilitychange", onVisible);
    return () => {
      window.clearInterval(interval);
      document.removeEventListener("visibilitychange", onVisible);
    };
  }, [sending]);

  // Beim Öffnen und beim Zurückkehren in die App: läuft auf dem Server noch ein Lauf?
  const resumeIfIdle = useCallback(
    (keepFailure = false) => {
      if (sendingRef.current || abortRef.current) return;
      openedRef.current = false;
      keepFailureRef.current = keepFailure;
      const ctrl = startRun({ kind: "resume", activeOnly: true, runId: null });
      window.setTimeout(() => {
        // Hängt die Nachschau, ohne dass der Stream aufgeht: aufgeben (sonst blockiert sie alle weiteren).
        if (abortRef.current === ctrl && agentIdRef.current === null) {
          staleAbortRef.current = false;
          ctrl.abort();
          abortRef.current = null;
        }
      }, PROBE_TIMEOUT_MS);
    },
    [startRun],
  );
  useEffect(() => {
    resumeIfIdleRef.current = resumeIfIdle;
  }, [resumeIfIdle]);

  // Nach „Verbindung verloren“ weiter nachsehen, bis die Antwort da ist (auch ohne App-Wechsel).
  const connectionLost = failure?.kind === "connection";
  useEffect(() => {
    if (!connectionLost) return;
    const id = window.setInterval(() => {
      void queryClient.invalidateQueries({ queryKey: queryKeys.chatHistory });
      resumeIfIdle();
    }, LOST_POLL_MS);
    return () => window.clearInterval(id);
  }, [connectionLost, queryClient, resumeIfIdle]);

  const historyLoaded = historyQuery.isSuccess;
  const probedOnStartRef = useRef(false);
  useEffect(() => {
    if (!historyLoaded || probedOnStartRef.current) return;
    probedOnStartRef.current = true;
    resumeIfIdle();
  }, [historyLoaded, resumeIfIdle]);

  useEffect(() => {
    const onVisible = () => {
      if (document.visibilityState === "visible") resumeIfIdle();
    };
    document.addEventListener("visibilitychange", onVisible);
    return () => document.removeEventListener("visibilitychange", onVisible);
  }, [resumeIfIdle]);

  useEffect(() => {
    return () => {
      clearReconnectTimer();
      staleAbortRef.current = false;
      abortRef.current?.abort();
    };
  }, [clearReconnectTimer]);

  const send = useCallback(
    (text: string, view: ChatView | null = null, photos: string[] = []) => {
      if (sendingRef.current || (!text.trim() && photos.length === 0)) return;

      // Mit Foto ist auch „/woche“ eine Nachricht an Nau, kein Befehl.
      const trimmed = photos.length > 0 ? "" : text.trim();

      if (trimmed === "/clear") {
        setError(null);
        setFailure(null);
        setSending(true);
        clearSession()
          .then(() => reloadHistory())
          .catch((e: unknown) => {
            setError(e instanceof Error ? e.message : "Clear fehlgeschlagen");
          })
          .finally(() => setSending(false));
        return;
      }

      if (trimmed === "/regeln") {
        setRulesModalOpen(true);
        return;
      }

      if (trimmed === "/termin") {
        setNewEventModalOpen(true);
        return;
      }

      if (trimmed === "/woche") {
        setWeekViewModalOpen(true);
        return;
      }

      if (trimmed === "/frei") {
        setFreeSlotsModalOpen(true);
        return;
      }

      if (trimmed === "/loeschen") {
        setDeleteEventsModalOpen(true);
        return;
      }

      if (trimmed === "/verschieben") {
        setMoveEventsModalOpen(true);
        return;
      }

      // Eine laufende Nachschau (beim Öffnen) verwerfen — jetzt startet ein eigener Lauf.
      clearReconnectTimer();
      if (abortRef.current) {
        staleAbortRef.current = false;
        abortRef.current.abort();
        abortRef.current = null;
      }

      const userBubble: MessageBubble = {
        kind: "message",
        id: freshTempId(),
        role: "user",
        content: text,
        photos,
        proposals: null,
        newsletters: null,
        incomplete: false,
        streaming: false,
        createdAt: new Date().toISOString(),
      };
      const agentBubble = newAgentBubble();

      setBubbles((prev) => [...prev, userBubble, agentBubble]);
      setError(null);
      setFailure(null);
      agentIdRef.current = agentBubble.id;
      retryTextRef.current = text;
      viewRef.current = view;
      photosRef.current = photos;
      draftsAppliedRef.current = 0;
      reconnectsRef.current = 0;
      openedRef.current = false;
      const runId = crypto.randomUUID();
      runIdRef.current = runId;
      runStartedAtRef.current = Date.now();
      setSending(true);
      setActivity({ startedAt: Date.now(), phase: "thinking", tool: null, lastEventAt: Date.now() });

      startRun({ kind: "send", message: text, photos, runId, view, draftAccountId: draftTargetRef.current?.accountId() ?? null });
    },
    [reloadHistory, setSending, startRun, clearReconnectTimer],
  );

  /** Stopp-Knopf: Lauf auf dem Server abbrechen. Ist der nicht erreichbar, lokal beenden. */
  const stop = useCallback(() => {
    if (!sendingRef.current || agentIdRef.current === null) return;
    // Beide Rückmeldungen gelten nur für den Lauf, der gestoppt werden sollte.
    const agentId = agentIdRef.current;
    const stillThisRun = () => sendingRef.current && agentIdRef.current === agentId;
    const stopLocally = () => {
      if (!stillThisRun()) return;
      staleAbortRef.current = false;
      abortRef.current?.abort();
      failRun({ kind: "cancelled", message: "Abgebrochen." });
    };
    cancelRun(runIdRef.current)
      .then(() => {
        // Gestoppt (oder schon fertig): sofort neu verbinden, statt auf einen evtl. toten Stream
        // zu warten. Die Wiederholung endet mit error/cancelled bzw. done — oder „kein Lauf“.
        if (!stillThisRun()) return;
        staleAbortRef.current = true;
        abortRef.current?.abort();
      })
      .catch(stopLocally);
  }, [failRun]);

  const retry = useCallback(() => {
    if (failure && failure.retryText !== null) send(failure.retryText, viewRef.current, photosRef.current);
  }, [failure, send]);

  const setDraftTarget = useCallback((target: DraftTarget | null) => {
    draftTargetRef.current = target;
  }, []);

  const activeProposals = useMemo<ActiveProposals | null>(() => {
    for (let i = bubbles.length - 1; i >= 0; i--) {
      const b = bubbles[i];
      if (b.kind === "clear-marker") return null;
      if (!isMessageBubble(b)) continue;
      if (b.role === "assistant" && b.proposals && b.proposals.length > 0) {
        return { messageId: b.id, slots: b.proposals };
      }
    }
    return null;
  }, [bubbles]);

  const closeRulesModal = useCallback(() => setRulesModalOpen(false), []);
  const closeNewEventModal = useCallback(() => setNewEventModalOpen(false), []);
  const closeWeekViewModal = useCallback(() => setWeekViewModalOpen(false), []);
  const closeFreeSlotsModal = useCallback(() => setFreeSlotsModalOpen(false), []);
  const closeDeleteEventsModal = useCallback(() => setDeleteEventsModalOpen(false), []);
  const closeMoveEventsModal = useCallback(() => setMoveEventsModalOpen(false), []);
  const bumpCalendarReload = invalidateCalendar;

  return {
    bubbles,
    activity,
    failure,
    error: error ?? (historyQuery.error ? (historyQuery.error as Error).message : null),
    sending,
    historyPending: historyQuery.isPending,
    send,
    setDraftTarget,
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
  };
}
