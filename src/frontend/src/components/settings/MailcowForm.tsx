import { useState } from "react";
import { SetupError, setupMailcow } from "@/api/setup";

interface MailcowFormProps {
  /** Vorbelegung, z. B. die gespeicherte CalDAV-Benutzer-Adresse. */
  initialEmail?: string;
  onDone: () => void;
}

const PART_LABEL = { mail: "MAIL", calendar: "KALENDER" } as const;

/**
 * Mailcow-Konto in einem Schritt: Server, E-Mail, Passwort → Backend prüft IMAP und CalDAV
 * und speichert beides oder nichts. Wird in den Einstellungen und im Einrichtungs-Assistenten genutzt.
 */
export function MailcowForm({ initialEmail = "", onDone }: MailcowFormProps) {
  const [server, setServer] = useState(() =>
    initialEmail.split("@")[1] ? `mail.${initialEmail.split("@")[1]}` : "",
  );
  const [email, setEmail] = useState(initialEmail);
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<{ message: string; part: "mail" | "calendar" | null } | null>(
    null,
  );
  const [done, setDone] = useState(false);

  const ready = server.trim() !== "" && email.includes("@") && password !== "";

  const connect = async () => {
    setBusy(true);
    setError(null);
    setDone(false);
    try {
      await setupMailcow(server.trim(), email.trim(), password);
      setPassword("");
      setDone(true);
      onDone();
    } catch (e) {
      setError(
        e instanceof SetupError
          ? { message: e.message, part: e.part }
          : { message: String((e as Error).message ?? e), part: null },
      );
    } finally {
      setBusy(false);
    }
  };

  const input =
    "min-h-11 w-full rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-3 font-sans text-sm text-nau-fg";
  const label = "mb-1.5 block font-mono text-[10px] tracking-mono-wide text-nau-fg-dim";

  return (
    <div className="nau-glass flex flex-col gap-3 rounded-xl border border-nau-line px-4 py-4">
      <div className="font-mono text-[10px] tracking-mono-xwide text-nau-fg-dim">
        // MAILCOW-KONTO — MAIL UND KALENDER MIT EINER ANMELDUNG
      </div>
      <div className="grid gap-3 lg:grid-cols-3">
        <label>
          <span className={label}>// SERVER</span>
          <input
            className={input}
            value={server}
            onChange={(e) => setServer(e.target.value)}
            placeholder="mail.example.org"
            autoComplete="off"
          />
        </label>
        <label>
          <span className={label}>// E-MAIL</span>
          <input
            className={input}
            type="email"
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            placeholder="du@example.org"
            autoComplete="username"
          />
        </label>
        <label>
          <span className={label}>// PASSWORT</span>
          <input
            className={input}
            type="password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            autoComplete="current-password"
          />
        </label>
      </div>
      <div className="flex flex-col gap-3 lg:flex-row lg:items-center">
        <button
          type="button"
          onClick={connect}
          disabled={!ready || busy}
          className="min-h-11 cursor-pointer rounded-xl border border-nau-accent bg-nau-accent/10 px-4 font-mono text-[11px] tracking-mono-wide text-nau-accent transition-colors hover:bg-nau-accent/20 disabled:cursor-not-allowed disabled:opacity-40"
        >
          {busy ? "PRÜFE MAIL UND KALENDER …" : "VERBINDEN →"}
        </button>
        {done && (
          <span className="font-mono text-[10px] tracking-mono-wide text-nau-accent">
            // MAIL UND KALENDER VERBUNDEN
          </span>
        )}
        {error && (
          <span className="font-mono text-[10px] tracking-mono-wide text-nau-danger">
            // {error.part ? `${PART_LABEL[error.part]}: ` : ""}
            {error.message}
          </span>
        )}
      </div>
    </div>
  );
}
