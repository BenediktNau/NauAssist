import { parseISO } from "date-fns";
import type { MailRef } from "@/api/mail";

export type DeepLink = { page: "mail"; mail: MailRef | null } | { page: "calendar"; day: Date };

/** Ziel einer Benachrichtigung: ?mail, ?mail=Postfach|Ordner|UID oder ?day=2026-12-31. */
export function parseDeepLink(search: string): DeepLink | null {
  const params = new URLSearchParams(search);
  const day = params.get("day");
  if (day && /^\d{4}-\d{2}-\d{2}$/.test(day)) {
    const date = parseISO(day);
    if (!Number.isNaN(date.getTime())) return { page: "calendar", day: date };
  }
  const mail = params.get("mail");
  if (mail === null) return null;
  const match = /^(\d+)\|(.+)\|(\d+)$/.exec(mail);
  return { page: "mail", mail: match ? { accountId: Number(match[1]), folder: match[2], uid: Number(match[3]) } : null };
}
