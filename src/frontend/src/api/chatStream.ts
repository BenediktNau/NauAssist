import { fetchEventSource } from "@microsoft/fetch-event-source";
import type { SseEventData, SseEventName } from "./types";
import type { ChatView } from "./mail";
import { LlmNotConfiguredError } from "./setup";

export type ChatStreamEvent = SseEventData;

/** Server hat mit 429 geantwortet. */
export class RateLimitedError extends Error {
  constructor() {
    super("Zu viele Anfragen – bitte kurz warten.");
  }
}

/** Für diesen Nutzer läuft schon ein Lauf (409 run_active). */
export class RunActiveError extends Error {
  constructor() {
    super("Nau arbeitete gerade noch an einer anderen Nachricht – deine wurde nicht gesendet.");
  }
}

/** Intern: GET /api/chat/stream lieferte 204 (kein Lauf). */
class NoRunSignal extends Error {}

export type RunSource =
  /**
   * runId: vom Client vergeben, damit ein Wiederverbinden genau diesen Lauf trifft.
   * draftAccountId: Postfach, in dem Nau eine Mail entwerfen kann.
   */
  | { kind: "send"; message: string; /** Data-URLs */ photos: string[]; runId: string; view: ChatView | null; draftAccountId: number | null }
  /**
   * activeOnly: nur einen noch laufenden Lauf (beim Öffnen der App), sonst auch einen gerade beendeten.
   * runId: nur genau diesen Lauf (nach einem Abbruch) — kam die Nachricht nie an, gibt es keinen.
   */
  | { kind: "resume"; activeOnly: boolean; runId: string | null };

export interface OpenRunOptions {
  source: RunSource;
  signal: AbortSignal;
  /** Stream ist offen; ab jetzt kommen (ggf. wiederholte) Ereignisse des Laufs. runId aus dem Server-Header. */
  onOpen?: (runId: string | null) => void;
  onEvent: (ev: ChatStreamEvent) => void;
  /** Jedes empfangene Ereignis, auch Pings — für den Wachhund. */
  onActivity?: () => void;
}

const KNOWN_EVENTS: ReadonlySet<SseEventName> = new Set([
  "token",
  "tool_started",
  "tool_finished",
  "proposals",
  "newsletters",
  "draft",
  "done",
  "error",
  "ping",
]);

function isKnownEvent(name: string): name is SseEventName {
  return KNOWN_EVENTS.has(name as SseEventName);
}

/**
 * Öffnet den Stream eines Chat-Laufs: neu starten (POST) oder wiederverbinden (GET).
 * Ergebnis "none": es gibt keinen Lauf zum Wiederverbinden.
 */
export async function openRun({
  source,
  signal,
  onOpen,
  onEvent,
  onActivity,
}: OpenRunOptions): Promise<"streamed" | "none"> {
  const query = new URLSearchParams();
  if (source.kind === "resume") {
    if (source.activeOnly) query.set("activeOnly", "true");
    if (source.runId) query.set("runId", source.runId);
  }
  const qs = query.toString();
  const url = source.kind === "send" ? "/api/chat" : `/api/chat/stream${qs ? `?${qs}` : ""}`;

  try {
    await fetchEventSource(url, {
      method: source.kind === "send" ? "POST" : "GET",
      headers: source.kind === "send" ? { "Content-Type": "application/json" } : undefined,
      body: source.kind === "send" ? JSON.stringify({ message: source.message, images: source.photos.map((p) => p.slice(p.indexOf(",") + 1)), runId: source.runId, view: source.view ?? undefined, draftAccountId: source.draftAccountId }) : undefined,
      signal,
      openWhenHidden: true, // kein Auto-Pause im Hintergrund-Tab
      async onopen(response) {
        if (response.status === 204) throw new NoRunSignal();
        if (response.status === 429) throw new RateLimitedError();
        if (response.status === 409) {
          const body = await response.json().catch(() => null);
          if (body?.code === "llm_not_configured") throw new LlmNotConfiguredError();
          if (body?.code === "run_active") throw new RunActiveError();
        }
        if (!response.ok || !response.headers.get("content-type")?.includes("text/event-stream")) {
          throw new Error(`HTTP ${response.status}`);
        }
        onActivity?.();
        onOpen?.(response.headers.get("X-Chat-Run"));
      },
      onmessage(msg) {
        onActivity?.();
        if (!isKnownEvent(msg.event) || msg.event === "ping") return;
        let parsed: unknown;
        try {
          parsed = JSON.parse(msg.data);
        } catch {
          return;
        }
        onEvent({ event: msg.event, data: parsed } as ChatStreamEvent);
      },
      onerror(err) {
        // Werfen → fetch-event-source versucht es nicht selbst erneut; das übernimmt useChat.
        throw err;
      },
    });
  } catch (e) {
    if (e instanceof NoRunSignal) return "none";
    throw e;
  }
  return "streamed";
}

/**
 * Bricht genau diesen Chat-Lauf auf dem Server ab. false: er läuft nicht (mehr).
 * Andere Antworten (z. B. 429) werfen — der Stopp ist dann nicht angekommen.
 */
export async function cancelRun(runId: string | null): Promise<boolean> {
  const qs = runId ? `?runId=${encodeURIComponent(runId)}` : "";
  const res = await fetch(`/api/chat/cancel${qs}`, { method: "POST" });
  if (res.status === 204) return true;
  if (res.status === 404) return false;
  throw new Error(`HTTP ${res.status}`);
}
