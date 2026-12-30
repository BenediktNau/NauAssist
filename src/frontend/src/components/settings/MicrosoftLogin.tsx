import { useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { getMicrosoftMail, saveMicrosoftClientId, startMicrosoftLogin } from "@/api/microsoft-mail";
import { queryKeys } from "@/hooks/queries";
import { useAuth } from "@/lib/authContext";
import { microsoftReturn } from "@/lib/microsoftReturn";
import { FormRow, Input } from "@/components/settings/formFields";

const PRIMARY =
  "min-h-11 cursor-pointer rounded-xl border-none bg-nau-accent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-bg disabled:opacity-40";
const SECONDARY =
  "min-h-11 cursor-pointer rounded-xl border border-nau-line bg-transparent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim transition-colors hover:text-nau-fg";

const message = (e: unknown) => (e instanceof Error ? e.message : String(e));

/** Neues Outlook-Postfach: nur die Adresse, angemeldet wird bei Microsoft. */
export function MicrosoftLogin({ inSetup, onCancel }: { inSetup: boolean; onCancel: () => void }) {
  const { isAdmin } = useAuth();
  const settings = useQuery({ queryKey: queryKeys.microsoftMail, queryFn: getMicrosoftMail });
  const [editing, setEditing] = useState(false);
  const [email, setEmail] = useState("");
  const [displayName, setDisplayName] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  if (settings.isPending) return <p className="text-sm text-nau-fg-dim">Lade …</p>;
  if (settings.error) return <p className="text-sm text-nau-danger">{settings.error.message}</p>;

  const { clientId, redirectUri } = settings.data;
  if (isAdmin && (!clientId || editing)) {
    return (
      <MicrosoftAppSetup
        clientId={clientId}
        redirectUri={redirectUri}
        onDone={() => setEditing(false)}
        onCancel={clientId ? () => setEditing(false) : onCancel}
      />
    );
  }
  if (!clientId) {
    return (
      <>
        <p className="text-sm leading-relaxed text-nau-fg">
          Die Anmeldung mit Microsoft ist hier noch nicht eingerichtet. Das macht einmalig der Admin von NauAssist an
          dieser Stelle; danach reicht deine Adresse.
        </p>
        <button type="button" onClick={onCancel} className={`mt-4 ${SECONDARY}`}>
          ABBRECHEN
        </button>
      </>
    );
  }

  const start = async () => {
    setBusy(true);
    setError(null);
    try {
      microsoftReturn.leave(inSetup);
      await startMicrosoftLogin(email.trim(), displayName.trim());
    } catch (e) {
      setError(message(e));
      setBusy(false);
    }
  };

  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        void start();
      }}
    >
      <div className="grid grid-cols-1 gap-3 lg:grid-cols-2">
        <FormRow label="E-Mail-Adresse">
          <Input value={email} onChange={setEmail} type="email" placeholder="du@firma.de" />
        </FormRow>
        <FormRow label="Anzeigename (optional)">
          <Input value={displayName} onChange={setDisplayName} placeholder="z.B. Verein" />
        </FormRow>
      </div>
      <p className="mt-3 text-sm leading-relaxed text-nau-fg-dim">
        Du meldest dich gleich auf der Seite von Microsoft an. Dein Passwort sieht NauAssist dabei nicht.
      </p>
      <div className="mt-4 flex flex-wrap gap-2">
        <button type="submit" disabled={busy || !email.includes("@")} className={PRIMARY}>
          {busy ? "ÖFFNE MICROSOFT …" : "MIT MICROSOFT ANMELDEN"}
        </button>
        <button type="button" onClick={onCancel} className={SECONDARY}>
          ABBRECHEN
        </button>
        {isAdmin && (
          <button type="button" onClick={() => setEditing(true)} className={SECONDARY}>
            APP-REGISTRIERUNG
          </button>
        )}
      </div>
      {error && <p className="mt-3 text-sm text-nau-danger">{error}</p>}
    </form>
  );
}

/** Damit gibt der Admin NauAssist für seine Organisation frei, egal wo die App registriert ist. */
export function AdminConsentLink() {
  const { data } = useQuery({ queryKey: queryKeys.microsoftMail, queryFn: getMicrosoftMail });
  if (!data?.clientId) return null;
  return (
    <CopyText text={`https://login.microsoftonline.com/organizations/adminconsent?client_id=${data.clientId}`} />
  );
}

function CopyText({ text }: { text: string }) {
  const [state, setState] = useState<"KOPIEREN" | "KOPIERT" | "BITTE MARKIEREN">("KOPIEREN");
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setState("KOPIERT");
    } catch {
      setState("BITTE MARKIEREN");
    }
  };
  return (
    <span className="mt-1.5 flex flex-wrap items-center gap-2 text-nau-fg">
      <code className="min-w-0 select-all break-all rounded-lg bg-white/[0.05] px-2.5 py-1.5 font-mono text-[12px]">
        {text}
      </code>
      <button type="button" onClick={() => void copy()} className={SECONDARY}>
        {state}
      </button>
    </span>
  );
}

interface AppSetupProps {
  clientId: string | null;
  redirectUri: string;
  onDone: () => void;
  onCancel: () => void;
}

/** Einmalige Registrierung von NauAssist bei Microsoft, gilt für alle Nutzer. */
function MicrosoftAppSetup({ clientId, redirectUri, onDone, onCancel }: AppSetupProps) {
  const queryClient = useQueryClient();
  const [draft, setDraft] = useState(clientId ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const save = async () => {
    setBusy(true);
    setError(null);
    try {
      await saveMicrosoftClientId(draft.trim());
      await queryClient.invalidateQueries({ queryKey: queryKeys.microsoftMail });
      onDone();
    } catch (e) {
      setError(message(e));
      setBusy(false);
    }
  };

  return (
    <>
      <p className="text-sm leading-relaxed text-nau-fg">
        Einmal nötig: NauAssist bei Microsoft eintragen. Das gilt dann für alle Outlook-Postfächer hier.
      </p>
      <ol className="mt-3 flex list-decimal flex-col gap-2.5 pl-5 text-sm leading-relaxed text-nau-fg">
        <li>
          Auf{" "}
          <a href="https://entra.microsoft.com" target="_blank" rel="noreferrer" className="text-nau-accent underline">
            entra.microsoft.com
          </a>{" "}
          „App-Registrierungen“ öffnen und „Neue Registrierung“ wählen. Bei den Kontotypen „beliebige Organisation und
          persönliche Microsoft-Konten“ nehmen.
        </li>
        <li>
          Unter „Authentifizierung“ die Plattform „Mobilgerät- und Desktopanwendungen“ hinzufügen, mit dieser
          Umleitungs-Adresse:
          <CopyText text={redirectUri} />
        </li>
        <li>
          Unter „API-Berechtigungen“ bei Microsoft Graph als delegierte Berechtigungen hinzufügen:
          IMAP.AccessAsUser.All, SMTP.Send, Mail.Send und offline_access. Danach „Administratorzustimmung erteilen“.
        </li>
        <li>Aus der „Übersicht“ die „Anwendungs-ID (Client)“ hier eintragen.</li>
      </ol>
      <div className="mt-4 lg:max-w-md">
        <FormRow label="Anwendungs-ID (Client)">
          <Input value={draft} onChange={setDraft} placeholder="1a2b3c4d-1234-5678-9abc-1a2b3c4d5e6f" />
        </FormRow>
      </div>
      <div className="mt-4 flex flex-wrap gap-2">
        <button type="button" onClick={() => void save()} disabled={busy || !draft.trim()} className={PRIMARY}>
          {busy ? "SPEICHERE …" : "SPEICHERN"}
        </button>
        <button type="button" onClick={onCancel} className={SECONDARY}>
          ABBRECHEN
        </button>
      </div>
      {error && <p className="mt-3 text-sm text-nau-danger">{error}</p>}
    </>
  );
}
