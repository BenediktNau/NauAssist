export interface MicrosoftMailSettings {
  /** Anwendungs-ID aus dem Microsoft-Portal; null = noch nicht eingerichtet. */
  clientId: string | null;
  redirectUri: string;
}

async function check(res: Response): Promise<Response> {
  if (res.ok) return res;
  const body = (await res.json().catch(() => ({}))) as { error?: string };
  throw new Error(body.error ?? `Anfrage fehlgeschlagen: HTTP ${res.status}`);
}

const send = (url: string, method: "PUT" | "POST", body: unknown) =>
  fetch(url, { method, headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) }).then(check);

export const getMicrosoftMail = async () =>
  (await (await check(await fetch("/api/mail/microsoft"))).json()) as MicrosoftMailSettings;

export const saveMicrosoftClientId = (clientId: string) => send("/api/mail/microsoft", "PUT", { clientId });

/** Verlässt die App zur Anmeldeseite von Microsoft; zurück geht es über `?microsoft=…`. */
export async function startMicrosoftLogin(email: string, displayName?: string): Promise<void> {
  const res = await send("/api/mail/microsoft/start", "POST", { email, displayName });
  window.location.assign(((await res.json()) as { url: string }).url);
}
