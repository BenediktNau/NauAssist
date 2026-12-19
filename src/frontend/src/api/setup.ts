export interface SetupStatus {
  llmConfigured: boolean;
}

export async function getSetupStatus(): Promise<SetupStatus> {
  const res = await fetch("/api/setup/status");
  if (!res.ok) throw new Error(`GET /api/setup/status failed: ${res.status}`);
  return res.json();
}

/** Backend-Antwort 409 `{ code: "llm_not_configured" }`: Nutzer hat kein eigenes Sprachmodell. */
export class LlmNotConfiguredError extends Error {
  constructor() {
    super("Kein Sprachmodell eingerichtet.");
    this.name = "LlmNotConfiguredError";
  }
}
