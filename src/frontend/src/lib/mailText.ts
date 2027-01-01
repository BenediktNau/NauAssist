import { differenceInCalendarDays, format, parseISO } from "date-fns";
import { de } from "date-fns/locale";
import type { DraftContent, FullMail, MailItem, MailPerson, MailRef, MailRule, RuleFields } from "@/api/mail";

export const mailKey = (r: MailRef) => `${r.accountId}|${r.folder}|${r.uid}`;
export const sameMail = (a: MailRef | null, b: MailRef | null) => !!a && !!b && mailKey(a) === mailKey(b);

export function initials(name: string): string {
  const words = name.replace(/["'<>()]/g, "").split(/[\s@._-]+/).filter(Boolean);
  return (words.slice(0, 2).map((w) => w[0]).join("") || "?").toUpperCase();
}

export const senderName = (m: { fromName: string; fromAddress: string }) => m.fromName || m.fromAddress || "(unbekannt)";
export const personName = (p: MailPerson) => p.name || p.address;

/** Kurz für die Liste: Uhrzeit, „Gestern“, Wochentag, sonst Datum. */
export function shortDate(iso: string, now = new Date()): string {
  const d = parseISO(iso);
  const days = differenceInCalendarDays(now, d);
  if (days <= 0) return format(d, "HH:mm");
  if (days === 1) return "Gestern";
  if (days < 7) return format(d, "EEE", { locale: de });
  return format(d, d.getFullYear() === now.getFullYear() ? "d.M." : "d.M.yy");
}

export const dayDate = (iso: string) => format(parseISO(iso), "d. MMMM", { locale: de });

export const longDate = (iso: string) => format(parseISO(iso), "EEEE, d. MMMM yyyy, HH:mm", { locale: de });

export function fileSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${(bytes / 1024 / 1024).toFixed(1).replace(".", ",")} MB`;
}

export const escapeHtml = (s: string) =>
  s.replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]!);

export const textToHtml = (text: string) =>
  text
    .split("\n")
    .map((l) => `<div>${l ? escapeHtml(l) : "<br>"}</div>`)
    .join("");

const QUOTE_HEAD = /^(Am .+ schrieb .+:|-{5,} Weitergeleitete Nachricht)/;

/** Trennt eigenen Text und Zitat (Kopfzeile + blockquote am Ende), damit Nau das Zitat nicht umschreibt. */
export function splitQuote(html: string): { body: string; quote: string } {
  const root = new DOMParser().parseFromString(`<div>${html}</div>`, "text/html").body.firstElementChild!;
  const quote = root.lastElementChild;
  const head = quote?.previousElementSibling;
  if (quote?.tagName !== "BLOCKQUOTE" || !head || !QUOTE_HEAD.test(head.textContent ?? "")) return { body: html, quote: "" };
  const quoteHtml = head.outerHTML + quote.outerHTML;
  head.remove();
  quote.remove();
  while (root.lastElementChild && !root.lastElementChild.textContent) root.lastElementChild.remove();
  return { body: root.innerHTML, quote: quoteHtml };
}

export const joinQuote = (body: string, quote: string) => (quote ? `${body}<div><br></div>${quote}` : body);

const withPrefix = (prefix: string, subject: string) =>
  new RegExp(`^\\s*(${prefix === "Re" ? "re|aw" : "fwd?|wg"})\\s*:`, "i").test(subject) ? subject : `${prefix}: ${subject}`;

const asRecipient = (p: MailPerson) => (p.name && !/[,;<>"]/.test(p.name) ? `${p.name} <${p.address}>` : p.address);

export type ComposerContent = Omit<DraftContent, "bodyHtml" | "attachments"> & {
  body: string;
  quote: string;
};

export const emptyContent = (accountId: number): ComposerContent => ({
  accountId,
  to: "",
  cc: "",
  bcc: "",
  subject: "",
  body: "",
  quote: "",
  mode: "new",
});

export function replyContent(mail: FullMail, all: boolean, own: string[]): ComposerContent {
  const m = mail.message;
  const mine = new Set(own.map((a) => a.toLowerCase()));
  const isMine = (p: MailPerson) => mine.has(p.address.toLowerCase());
  const from = { name: m.fromName, address: m.fromAddress };
  // Antwort auf eine selbst verschickte Mail geht wieder an deren Empfänger.
  const to = isMine(from) ? mail.to : mail.replyTo.length > 0 ? mail.replyTo : [from];
  const used = new Set(to.map((p) => p.address.toLowerCase()));
  const cc = all ? [...mail.to, ...mail.cc].filter((p) => !isMine(p) && !used.has(p.address.toLowerCase())) : [];
  return {
    accountId: m.accountId,
    to: to.map(asRecipient).join(", "),
    cc: cc.map(asRecipient).join(", "),
    bcc: "",
    subject: withPrefix("Re", m.subject),
    body: "",
    quote:
      `<div>Am ${escapeHtml(format(parseISO(m.receivedAt), "d. MMMM yyyy, HH:mm", { locale: de }))} schrieb ${escapeHtml(senderName(m))}:</div>` +
      `<blockquote>${textToHtml(mail.text)}</blockquote>`,
    mode: "reply",
    refFolder: m.folder,
    refUid: m.uid,
    refMessageId: m.messageId,
    refReferences: mail.references,
  };
}

export function forwardContent(mail: FullMail): ComposerContent {
  const m = mail.message;
  const head = [
    "---------- Weitergeleitete Nachricht ----------",
    `Von: ${m.fromName} <${m.fromAddress}>`,
    `Datum: ${longDate(m.receivedAt)}`,
    `Betreff: ${m.subject}`,
    `An: ${mail.to.map(personName).join(", ")}`,
  ];
  return {
    ...emptyContent(m.accountId),
    subject: withPrefix("Fwd", m.subject),
    quote: `<div>${head.map(escapeHtml).join("<br>")}</div><blockquote>${textToHtml(mail.text)}</blockquote>`,
    mode: "forward",
    refFolder: m.folder,
    refUid: m.uid,
    refMessageId: m.messageId,
    forwardAttachments: mail.attachments.length > 0,
  };
}

export const sameSender = (a: { accountId: number; address: string }, b: { accountId: number; address: string }) =>
  a.accountId === b.accountId && a.address.toLowerCase() === b.address.toLowerCase();

export const emptyRule = (accountId: number | null = null): RuleFields => ({
  name: "",
  accountId,
  fromAddress: null,
  fromDomain: null,
  toContains: null,
  subjectContains: null,
  moveToFolder: null,
  markSeen: false,
  setImportance: null,
  forwardTo: null,
});

export const describeConditions = (r: RuleFields) =>
  [
    r.fromAddress && `Absender ist ${r.fromAddress}`,
    r.fromDomain && `Absender von ${r.fromDomain}`,
    r.toContains && `Empfänger enthält „${r.toContains}“`,
    r.subjectContains && `Betreff enthält „${r.subjectContains}“`,
  ]
    .filter(Boolean)
    .join(" und ");

const IMPORTANCE = { high: "wichtig", normal: "normal", low: "unwichtig" } as const;
const FOLDER_NAMES: Record<string, string> = { archive: "Archiv", trash: "Papierkorb", inbox: "Posteingang", junk: "Spam" };
export const folderName = (path: string) => FOLDER_NAMES[path.toLowerCase()] ?? path;

export const describeActions = (r: RuleFields) =>
  [
    r.moveToFolder && `nach „${folderName(r.moveToFolder)}“ verschieben`,
    r.forwardTo && `weiterleiten an ${r.forwardTo}`,
    r.markSeen && "als gelesen markieren",
    r.setImportance && `als ${IMPORTANCE[r.setImportance]} einstufen`,
  ]
    .filter(Boolean)
    .join(", ");

/** Überträgt die Argumente eines Regel-Vorschlags von Nau auf die Felder des Editors. */
export function applyProposal(change: Record<string, unknown>, existing: MailRule | undefined): RuleFields {
  const base: RuleFields = existing ?? emptyRule();
  const has = (k: string) => k in change;
  const str = (k: string) => (typeof change[k] === "string" && change[k] ? (change[k] as string) : null);
  // Wie im Backend: nennt der Vorschlag eine Bedingung, ersetzt er alle.
  const conditions = ["from_address", "from_domain", "to_contains", "subject_contains"].some(has);
  const actions = ["move_to_folder", "mark_seen", "set_importance"].some(has);
  return {
    name: str("name") ?? base.name,
    accountId: typeof change.account_id === "number" ? change.account_id : base.accountId,
    fromAddress: conditions ? str("from_address") : base.fromAddress,
    fromDomain: conditions ? str("from_domain") : base.fromDomain,
    toContains: conditions ? str("to_contains") : base.toContains,
    subjectContains: conditions ? str("subject_contains") : base.subjectContains,
    moveToFolder: actions ? str("move_to_folder") : base.moveToFolder,
    markSeen: actions ? change.mark_seen === true : base.markSeen,
    setImportance: actions ? (str("set_importance") as RuleFields["setImportance"]) : base.setImportance,
    forwardTo: has("forward_to") ? str("forward_to") : base.forwardTo,
  };
}

/** Öffnet die Mail an der Stelle, die der Server gerade kennt, auch wenn sie nur im Spiegel stand. */
export const itemRef = (m: MailItem): MailRef => ({ accountId: m.accountId, folder: m.folder, uid: m.uid });

/** Aufwendig gestaltete Mails brauchen ihr eigenes Layout; einfache lesen sich als Text besser. */
export const needsLayout = (html: string) => /<(table|img|style|h[1-6]|hr)\b|background|bgcolor/i.test(html);
