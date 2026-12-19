export interface SetupStatus {
  llmConfigured: boolean;
  calendarProvider: "google" | "caldav";
  calendarConnected: boolean;
  mailConfigured: boolean;
  whatsAppConnected: boolean;
}

/** Fehler eines Einrichtungs-Schritts; `part` sagt, welcher Teil scheiterte. */
export class SetupError extends Error {
  readonly part: "mail" | "calendar" | null;
  constructor(message: string, part: "mail" | "calendar" | null) {
    super(message);
    this.name = "SetupError";
    this.part = part;
  }
}

async function throwSetupError(res: Response): Promise<never> {
  const body = await res.json().catch(() => ({}));
  throw new SetupError(body.error ?? `Fehler ${res.status}`, body.part ?? null);
}

/** Mailcow-Konto: richtet Mail (IMAP) und Kalender (CalDAV) mit denselben Zugangsdaten ein. */
export async function setupMailcow(server: string, email: string, password: string): Promise<void> {
  const res = await fetch("/api/setup/mailcow", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ server, email, password }),
  });
  if (!res.ok) await throwSetupError(res);
}

/** Kalender-Anbieter wechseln; bei CalDAV prüft das Backend die Adresse vor dem Speichern. */
export async function setCalendarProvider(
  payload:
    | { provider: "google" }
    | { provider: "caldav"; url: string; username: string; password: string | null },
): Promise<void> {
  const res = await fetch("/api/settings/calendar/provider", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(payload),
  });
  if (!res.ok) await throwSetupError(res);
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
