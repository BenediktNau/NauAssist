import { fetchEventSource } from "@microsoft/fetch-event-source";
import type { SseEventData, SseEventName } from "./types";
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
    super("Nau arbeitet gerade noch an einer anderen Nachricht.");
  }
}

/** Intern: GET /api/chat/stream lieferte 204 (kein Lauf). */
class NoRunSignal extends Error {}

export type RunSource =
  | { kind: "send"; message: string }
  /** activeOnly: nur einen noch laufenden Lauf (beim Öffnen der App), sonst auch einen gerade beendeten. */
  | { kind: "resume"; activeOnly: boolean };

export interface OpenRunOptions {
  source: RunSource;
  signal: AbortSignal;
  /** Stream ist offen; ab jetzt kommen (ggf. wiederholte) Ereignisse des Laufs. */
  onOpen?: () => void;
  onEvent: (ev: ChatStreamEvent) => void;
  /** Jedes empfangene Ereignis, auch Pings — für den Wachhund. */
  onActivity?: () => void;
}

const KNOWN_EVENTS: ReadonlySet<SseEventName> = new Set([
  "token",
  "tool_started",
  "tool_finished",
  "proposals",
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
  const url =
    source.kind === "send"
      ? "/api/chat"
      : `/api/chat/stream${source.activeOnly ? "?activeOnly=true" : ""}`;

  try {
    await fetchEventSource(url, {
      method: source.kind === "send" ? "POST" : "GET",
      headers: source.kind === "send" ? { "Content-Type": "application/json" } : undefined,
      body: source.kind === "send" ? JSON.stringify({ message: source.message }) : undefined,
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
        onOpen?.();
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

/** Bricht den laufenden Chat-Lauf auf dem Server ab. false: es lief keiner. */
export async function cancelRun(): Promise<boolean> {
  const res = await fetch("/api/chat/cancel", { method: "POST" });
  return res.status === 204;
}
