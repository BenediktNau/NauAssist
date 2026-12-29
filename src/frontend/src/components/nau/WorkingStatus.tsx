import { useEffect, useState } from "react";
import type { RunActivity } from "@/hooks/useChat";

/** Ab hier weist die Statuszeile darauf hin, dass es länger dauert als sonst. */
const SLOW_AFTER_S = 60;

const TOOL_LABEL: Record<string, string> = {
  lookup_free_slots: "Sucht freie Zeiten",
  get_calendar_range: "Liest den Kalender",
  create_event: "Legt einen Termin an",
  update_event: "Ändert einen Termin",
  delete_event: "Löscht einen Termin",
  add_rule: "Speichert eine Regel",
  delete_rule: "Löscht eine Regel",
  list_rules: "Lädt die Regeln",
  present_proposals: "Bereitet Vorschläge vor",
  get_current_time: "Prüft die Uhrzeit",
  web_search: "Sucht im Web",
  fetch_webpage: "Liest eine Webseite",
  create_watch_job: "Richtet eine Beobachtung ein",
  list_watch_jobs: "Lädt Beobachtungen",
  cancel_watch_job: "Beendet eine Beobachtung",
  list_unanswered_mails: "Sucht unbeantwortete Mails",
  search_mail: "Durchsucht Mails",
  search_chats: "Durchsucht Chats",
  view_chat_photo: "Sieht sich ein Foto an",
  read_mail: "Liest eine Mail",
  move_mail: "Verschiebt eine Mail",
  restore_mail: "Stellt eine Mail wieder her",
  list_mail_folders: "Lädt die Mail-Ordner",
  dismiss_mail_reminder: "Blendet eine Erinnerung aus",
  propose_mail_deletion: "Bereitet das Löschen vor",
  execute_mail_deletion: "Löscht Mails",
  show_newsletters: "Sucht Newsletter",
  set_mail_draft: "Schreibt am Entwurf",
  list_mail_rules: "Prüft Mail-Regeln",
  create_mail_rule: "Legt eine Mail-Regel an",
  update_mail_rule: "Ändert eine Mail-Regel",
  delete_mail_rule: "Löscht eine Mail-Regel",
  confirm_mail_rule_proposal: "Bestätigt eine Mail-Regel",
  pushover: "Sendet eine Benachrichtigung",
  webpush: "Sendet eine Benachrichtigung",
};

/** Kommt so lange kein Text mehr, denkt Nau wieder nach (z. B. vor einem Werkzeug). */
const WRITING_IDLE_MS = 1500;

function label(activity: RunActivity, now: number): string {
  if (activity.phase === "writing") {
    return now - activity.lastEventAt < WRITING_IDLE_MS ? "Schreibt" : "Denkt nach";
  }
  if (activity.phase === "tool" && activity.tool) {
    return TOOL_LABEL[activity.tool] ?? `Nutzt Werkzeug „${activity.tool}“`;
  }
  return "Denkt nach";
}

interface WorkingStatusProps {
  activity: RunActivity;
}

/**
 * Statuszeile, solange Nau arbeitet: pulsierender Punkt, aktueller Schritt, Laufzeit.
 * Kein Fortschrittsbalken — wie lange ein Lauf dauert, weiß vorher niemand.
 */
export function WorkingStatus({ activity }: WorkingStatusProps) {
  const [now, setNow] = useState(() => Date.now());

  useEffect(() => {
    const id = window.setInterval(() => setNow(Date.now()), 500);
    return () => window.clearInterval(id);
  }, []);

  const seconds = Math.max(0, Math.floor((now - activity.startedAt) / 1000));
  const slow = seconds >= SLOW_AFTER_S;

  return (
    <div className="mb-6 flex items-center gap-2.5" role="status" aria-live="polite">
      <span className="nau-pulse-dot shrink-0" aria-hidden="true" />
      <span className="min-w-0 font-sans text-sm text-nau-fg [overflow-wrap:anywhere]">
        {label(activity, now)}
      </span>
      <span className="font-mono text-xs tabular-nums text-nau-fg-dim">
        <span className="whitespace-nowrap">· {seconds} s</span>
        {slow ? " · dauert länger als üblich" : ""}
      </span>
    </div>
  );
}
