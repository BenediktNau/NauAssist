const MESSAGES: Record<string, string> = {
  ok: "Dein Microsoft-Postfach ist verbunden. Unter „Ordner verwalten“ wählst du, was der Agent beobachten darf.",
  cancelled: "Die Anmeldung bei Microsoft wurde abgebrochen.",
  consent:
    "Deine Organisation muss NauAssist erst freigeben. Schick diesen Link eurem Microsoft-365-Admin; nach der Freigabe kann er das Fenster schließen und du meldest dich hier noch einmal an.",
  setup: "Die App ist bei Microsoft nicht richtig eingetragen. Bitte Anwendungs-ID, Umleitungs-Adresse und Plattform prüfen.",
  mailbox:
    "Die Anmeldung hat geklappt, aber Microsoft gibt dieses Postfach nicht frei. Warst du mit der richtigen Adresse angemeldet, muss der Admin IMAP dafür erlauben.",
  unreachable: "Microsoft war gerade nicht erreichbar. Bitte gleich noch einmal versuchen.",
  expired: "Die Anmeldung war nicht mehr gültig. Bitte noch einmal starten.",
  failed: "Microsoft hat die Anmeldung abgelehnt. Bitte noch einmal versuchen.",
};

const SETUP_KEY = "nau.microsoft.setup";

export interface MicrosoftReturn {
  ok: boolean;
  /** Der Admin der Organisation muss erst zustimmen. */
  needsConsent: boolean;
  text: string;
  /** Die Anmeldung begann im Einrichtungs-Assistenten. */
  inSetup: boolean;
}

function read(): MicrosoftReturn | null {
  // Beim Laden gelesen, weil die App die Adresse gleich danach säubert.
  const result = new URLSearchParams(window.location.search).get("microsoft");
  if (result === null) return null;
  const inSetup = window.sessionStorage.getItem(SETUP_KEY) !== null;
  window.sessionStorage.removeItem(SETUP_KEY);
  return { ok: result === "ok", needsConsent: result === "consent", text: MESSAGES[result] ?? MESSAGES.failed, inSetup };
}

let current = read();

/** Ausgang der Anmeldung bei Microsoft, von der die App gerade zurückkommt. */
export const microsoftReturn = {
  get: () => current,
  clear: () => {
    current = null;
  },
  /** Vor dem Verlassen der App: merkt sich, wohin es zurückgeht. */
  leave: (inSetup: boolean) => {
    if (inSetup) window.sessionStorage.setItem(SETUP_KEY, "1");
    else window.sessionStorage.removeItem(SETUP_KEY);
  },
};
