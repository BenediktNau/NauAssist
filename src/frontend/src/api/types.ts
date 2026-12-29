import type { NauDraft, NewsletterSender } from "./mail";
// Spiegelt die Backend-DTOs aus ChatEndpoints.cs und RulesEndpoints.cs.

export interface SlotInfo {
  start: string; // ISO-8601 mit Offset
  end: string;
  note: string | null;
}

export type MessageRole = "user" | "assistant";

export interface MessageDto {
  id: number;
  sessionId: string;
  role: MessageRole;
  content: string;
  /** Karte unter der Antwort: `SlotInfo[]` oder `{ newsletters: NewsletterSender[], proposals: SlotInfo[] | null }`. */
  proposalsJson: string | null;
  incomplete: boolean;
  createdAt: string;
  /** Fotos der Nachricht: `/api/chat/images/{id}`. */
  imageIds?: number[];
}

export interface ClearMarkerDto {
  id: number;
  createdAt: string;
}

export interface ChatHistoryDto {
  messages: MessageDto[];
  markers: ClearMarkerDto[];
}

export interface RuleDto {
  id: number;
  text: string;
  daysOfWeek: number;
  timeRangeStart: string | null;
  timeRangeEnd: string | null;
  hardness: "hard" | "soft";
  createdAt: string;
}

// SSE-Event-Union (Wire-Format laut SseWriter.cs)

export type SseEventName =
  | "token"
  | "tool_started"
  | "tool_finished"
  | "proposals"
  | "newsletters"
  | "draft"
  | "done"
  | "error"
  | "ping";

export type SseEventData =
  | { event: "token"; data: { text: string } }
  | { event: "tool_started"; data: { name: string } }
  | { event: "tool_finished"; data: { name: string; ok: boolean } }
  | { event: "proposals"; data: SlotInfo[] }
  | { event: "newsletters"; data: NewsletterSender[] }
  | { event: "draft"; data: NauDraft }
  | { event: "done"; data: { messageId: number } }
  | {
      event: "error";
      data: {
        message: string;
        correlationId: string | null;
        /** agent = Meldung des Agenten, cancelled = gestoppt, restart = Server-Neustart, internal = unerwarteter Serverfehler. */
        code?: "agent" | "cancelled" | "restart" | "internal";
      };
    }
  | { event: "ping"; data: Record<string, never> };
