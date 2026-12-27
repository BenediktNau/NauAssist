import { describeApiError } from "@/lib/utils";
export interface LlmSettings {
  ollamaModel: string;
  systemPrompt: string | null;
  defaultSystemPrompt: string;
}

export interface UpdateLlmSettingsPayload {
  ollamaModel: string;
  systemPrompt: string | null;
}

export const OLLAMA_MODELS = [
  "gemma4:26b",
  "gemma4:e2b",
  "qwen3.5:4b",
  "qwen2.5:7b-instruct",
  "llama3.2:3b",
] as const;

export async function getLlmSettings(): Promise<LlmSettings> {
  const res = await fetch("/api/settings/llm");
  if (!res.ok) throw new Error(`GET /api/settings/llm failed: ${res.status}`);
  return res.json();
}

export async function updateLlmSettings(
  payload: UpdateLlmSettingsPayload,
): Promise<void> {
  const res = await fetch("/api/settings/llm", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload),
  });
  if (!res.ok) {
    const body = await res.json().catch(() => ({ error: "Unbekannter Fehler" }));
    throw new Error(describeApiError(body.error, `PUT /api/settings/llm failed: ${res.status}`));
  }
}

export type LlmProvider = "ollama" | "openai" | "anthropic";

export interface OllamaSettings {
  provider: LlmProvider;
  /** true, wenn der Nutzer ein vollständiges eigenes Modell eingerichtet hat. */
  configured: boolean;
  host: string;
  hasApiKey: boolean;
  numCtx: number;
  temperature: number;
}

export interface UpdateOllamaSettingsPayload {
  provider: LlmProvider;
  host: string;
  apiKey: string | null;
  numCtx: number;
  temperature: number;
}

export async function getOllamaSettings(): Promise<OllamaSettings> {
  const res = await fetch("/api/settings/ollama");
  if (!res.ok) throw new Error(`GET /api/settings/ollama failed: ${res.status}`);
  return res.json();
}

export async function updateOllamaSettings(
  payload: UpdateOllamaSettingsPayload,
): Promise<void> {
  const res = await fetch("/api/settings/ollama", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload),
  });
  if (!res.ok) {
    const body = await res.json().catch(() => ({ error: "Unbekannter Fehler" }));
    throw new Error(describeApiError(body.error, `PUT /api/settings/ollama failed: ${res.status}`));
  }
}

export interface OllamaTestResult {
  ok: boolean;
  models?: string[] | null;
  error?: string | null;
}

export async function testLlmConnection(
  provider: LlmProvider,
  host: string,
  apiKey: string | null,
): Promise<OllamaTestResult> {
  const res = await fetch("/api/settings/llm/test", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ provider, host, apiKey }),
  });
  if (!res.ok) {
    return { ok: false, error: `HTTP ${res.status}` };
  }
  return res.json();
}

export interface PersonaDto {
  text: string;
  maxLength: number;
}

export async function getPersona(): Promise<PersonaDto> {
  const res = await fetch("/api/settings/persona");
  if (!res.ok) throw new Error(`GET /api/settings/persona failed: ${res.status}`);
  return res.json();
}

export async function resetPersona(): Promise<void> {
  const res = await fetch("/api/settings/persona", { method: "DELETE" });
  if (!res.ok) throw new Error(`DELETE /api/settings/persona failed: ${res.status}`);
}

export interface AgentSettingsDto {
  /** Eigener Wert; null = Vorgabe des Servers. */
  maxToolIterations: number | null;
  default: number;
  min: number;
  max: number;
}

export async function getAgentSettings(): Promise<AgentSettingsDto> {
  const res = await fetch("/api/settings/agent");
  if (!res.ok) throw new Error(`GET /api/settings/agent failed: ${res.status}`);
  return res.json();
}

export async function updateAgentSettings(maxToolIterations: number | null): Promise<void> {
  const res = await fetch("/api/settings/agent", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ maxToolIterations }),
  });
  if (!res.ok) {
    const body = (await res.json().catch(() => ({}))) as { error?: string };
    throw new Error(body.error ?? "Das ließ sich nicht speichern. Bitte versuche es noch einmal.");
  }
}
