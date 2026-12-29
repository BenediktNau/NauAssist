// Spiegelt MailEndpoints.cs und MailRulesEndpoints.cs.

export interface MailAccount {
  id: number;
  name: string;
  address: string;
  color: string;
  enabled: boolean;
}

export type FolderKind = "inbox" | "drafts" | "sent" | "archive" | "junk" | "trash" | "all" | "flagged";

export interface MailFolder {
  path: string;
  name: string;
  kind: FolderKind | null;
  unread: number;
  total: number;
}

export interface AccountFolders {
  accountId: number;
  folders: MailFolder[];
  error: string | null;
}

export interface MailRef {
  accountId: number;
  folder: string;
  uid: number;
}

export interface MailItem extends MailRef {
  uidValidity: number;
  messageId: string | null;
  fromAddress: string;
  fromName: string;
  toAddresses: string;
  subject: string;
  snippet: string;
  receivedAt: string;
  seen: boolean;
  flagged: boolean;
  answered: boolean;
  hasAttachments: boolean;
  importance: "high" | "normal" | "low" | null;
  needsReply: boolean;
  reason: string | null;
}

export interface MessagesPage {
  items: MailItem[];
  nextCursor: string | null;
  errors: { accountId: number; error: string }[];
}

export interface MailPerson {
  name: string;
  address: string;
}

export interface MailAttachment {
  partId: string;
  fileName: string;
  contentType: string;
  size: number;
}

export interface FullMail {
  message: MailItem;
  to: MailPerson[];
  cc: MailPerson[];
  replyTo: MailPerson[];
  references: string[];
  text: string;
  html: string | null;
  attachments: MailAttachment[];
  /** Nur bei Newslettern, die sich abbestellen lassen. */
  unsubscribe: Unsubscribe | null;
}

/** oneclick/mail erledigt Nau nach dem Klick, bei web bestätigt der Nutzer auf der Seite des Absenders. */
export type UnsubscribeMethod = "oneclick" | "mail" | "web" | "none";

export interface Unsubscribe {
  method: UnsubscribeMethod;
  url: string | null;
  suspicious: boolean;
}

/** Ein Absender auf der Karte im Chat; folder/uid zeigen auf seine neueste Mail. */
export interface NewsletterSender extends MailRef, Unsubscribe {
  uidValidity: number;
  address: string;
  name: string;
  count: number;
  read: number;
  lastAt: string;
  selected: boolean;
}

export interface UnsubscribedSender {
  accountId: number;
  address: string;
  method: UnsubscribeMethod;
  at: string;
  /** Was danach noch kommt, kommt trotz Abbestellen. */
  ignoredFrom: string;
}

export interface UnsubscribeResult {
  status: "done" | "mailed" | "page" | "failed";
  url: string | null;
}

export interface DraftAttachment {
  fileName: string;
  contentType: string;
  base64: string;
}

export type DraftMode = "new" | "reply" | "forward";

export interface DraftContent {
  accountId: number;
  to: string;
  cc: string;
  bcc: string;
  subject: string;
  bodyHtml: string;
  mode: DraftMode;
  refFolder?: string | null;
  refUid?: number | null;
  refMessageId?: string | null;
  refReferences?: string[] | null;
  forwardAttachments?: boolean;
  originFolder?: string | null;
  originUid?: number | null;
  attachments?: DraftAttachment[] | null;
}

export interface MailDraft {
  id: number;
  status: "draft" | "scheduled" | "sending" | "failed";
  content: DraftContent;
  attachmentNames: string[];
  text: string;
  sendAt: string | null;
  error: string | null;
  updatedAt: string;
}

export interface ReplyOption {
  label: string;
  text: string;
}

export interface RuleFields {
  name: string;
  accountId: number | null;
  fromAddress: string | null;
  fromDomain: string | null;
  toContains: string | null;
  subjectContains: string | null;
  moveToFolder: string | null;
  markSeen: boolean;
  setImportance: "high" | "normal" | "low" | null;
  forwardTo: string | null;
}

export interface MailRule extends RuleFields {
  id: number;
  enabled: boolean;
  /** Weiterleitung eingetragen, aber noch nicht vom Nutzer bestätigt — sie ruht. */
  forwardPending: boolean;
  version: string;
}

export interface RuleLogEntry {
  id: number;
  ruleId: number | null;
  rule: string;
  accountId: number;
  subject: string;
  from: string;
  actions: string;
  sourceFolder: string;
  targetFolder: string | null;
  appliedAt: string;
}

export interface RuleProposal {
  id: number;
  kind: "create" | "update" | "delete";
  ruleId: number | null;
  /** Argumente des Agent-Tools (snake_case). */
  change: Record<string, unknown>;
  createdAt: string;
}

/** Was der Nutzer beim Schnellchat vor sich sieht (siehe ChatViewContext.cs). */
export interface ChatView {
  page: string;
  location?: string;
  mail?: MailRef;
  draft?: { to: string; subject: string; body: string };
  list?: (MailRef & { from: string; subject: string; date: string; unread: boolean })[];
  selection?: string;
}

export class ApiError extends Error {
  readonly status: number;
  readonly code: string | null;

  constructor(message: string, status: number, code: string | null) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

async function request<T>(url: string, init?: { method: string; body?: unknown }): Promise<T> {
  const res = await fetch(`/api/mail${url}`, {
    method: init?.method,
    headers: init?.body === undefined ? undefined : { "Content-Type": "application/json" },
    body: init?.body === undefined ? undefined : JSON.stringify(init.body),
  });
  if (!res.ok) {
    const body = (await res.json().catch(() => ({}))) as { error?: string; code?: string };
    const message =
      body.code === "llm_not_configured"
        ? "Richte zuerst in den Einstellungen ein Sprachmodell ein."
        : res.status === 429
          ? "Zu viele Anfragen – bitte kurz warten."
          : (body.error ?? `Mail-Anfrage fehlgeschlagen: HTTP ${res.status}`);
    throw new ApiError(message, res.status, body.code ?? null);
  }
  return (res.status === 204 ? undefined : await res.json()) as T;
}

const post = <T>(url: string, body?: unknown) => request<T>(url, { method: "POST", body: body ?? {} });
const refQuery = (r: MailRef) =>
  new URLSearchParams({ accountId: String(r.accountId), folder: r.folder, uid: String(r.uid) }).toString();

export const listMailAccounts = () => request<MailAccount[]>("/accounts");
export const updateMailAccount = (id: number, body: { name?: string; color?: string }) =>
  request<void>(`/accounts/${id}`, { method: "PUT", body });
export const listMailFolders = () => request<AccountFolders[]>("/folders");
export const createMailFolder = (accountId: number, name: string) => post<MailFolder>("/folders", { accountId, name });
export const renameMailFolder = (accountId: number, path: string, name: string) =>
  post<MailFolder>("/folders/rename", { accountId, path, name });
export const deleteMailFolder = (accountId: number, path: string) => post<void>("/folders/delete", { accountId, path });
/** Ordner, die der Mailserver für Plus-Adressen (mail+name@…) angelegt hat; null = gerade nicht abrufbar. */
export const listPlusFolders = () => request<{ accountId: number; addresses: Record<string, string> | null }[]>("/folders/plus");

export function listMessages(p: {
  accountId: number | null;
  folder: string;
  q: string;
  filter: string;
  cursor: string | null;
}): Promise<MessagesPage> {
  const qs = new URLSearchParams({ folder: p.folder });
  if (p.accountId !== null) qs.set("accountId", String(p.accountId));
  if (p.q) qs.set("q", p.q);
  if (p.filter !== "all") qs.set("filter", p.filter);
  if (p.cursor) qs.set("cursor", p.cursor);
  return request<MessagesPage>(`/messages?${qs}`);
}

export const listWaiting = () => request<MailItem[]>("/waiting");
export const dismissWaiting = (r: MailRef) =>
  post<void>("/waiting/dismiss", { accountId: r.accountId, folder: r.folder, uid: r.uid });
export const getMail = (r: MailRef) => request<FullMail>(`/message?${refQuery(r)}`);
export const locateMail = (messageId: string) =>
  request<MailRef>(`/locate?${new URLSearchParams({ messageId })}`);
export const attachmentUrl = (r: MailRef, partId: string) =>
  `/api/mail/attachment?${refQuery(r)}&part=${encodeURIComponent(partId)}`;
export const imageUrl = (url: string) => `/api/mail/image?url=${encodeURIComponent(url)}`;

interface Batch {
  accountId: number;
  folder: string;
  uids: number[];
  uidValidity?: number;
}
export const setMailFlags = (b: Batch, flags: { seen?: boolean; flagged?: boolean }) =>
  post<void>("/flags", { ...b, ...flags });
export const moveMails = (b: Batch, target: string) =>
  post<{ targetFolder: string; uids: number[] }>("/move", { ...b, target });

export const listUnsubscribed = () => request<UnsubscribedSender[]>("/unsubscribed");
export const unsubscribeNewsletter = (m: MailRef & { uidValidity: number }, despiteWarning: boolean) =>
  post<UnsubscribeResult>("/unsubscribe", { accountId: m.accountId, folder: m.folder, uid: m.uid, uidValidity: m.uidValidity, despiteWarning });
export const countOldNewsletters = (accountId: number, addresses: string[]) =>
  post<{ count: number }>("/newsletters/old", { accountId, addresses });
export const trashOldNewsletters = (accountId: number, addresses: string[]) =>
  post<{ moved: { folder: string; targetFolder: string; from: number[]; to: number[] }[]; complete: boolean }>("/newsletters/trash", { accountId, addresses });

export const listDrafts = () => request<MailDraft[]>("/drafts");
export const saveDraft = (id: number | null, content: DraftContent) => post<MailDraft>("/drafts", { id, content });
export const deleteDraft = (id: number) => request<void>(`/drafts/${id}`, { method: "DELETE" });
export const sendMail = (id: number | null, content: DraftContent, sendAt: string | null, keepAttachments = false) =>
  post<MailDraft>("/send", { id, content, sendAt, keepAttachments });
export const unscheduleDraft = (id: number) => post<MailDraft>(`/drafts/${id}/unschedule`);

export const suggestReplies = (r: MailRef, fresh = false) =>
  post<{ options: ReplyOption[] }>("/ai/replies", { accountId: r.accountId, folder: r.folder, uid: r.uid, fresh });

/** Von Nau gefundener Empfänger (siehe MailAddressBook.cs): `address` nur, wenn klar ist, wer gemeint ist. */
export interface FoundRecipient {
  name: string;
  address: string | null;
  matches: { name: string; address: string; accountId: number }[];
  /** Nicht alle Mails konnten durchsucht werden. */
  incomplete: boolean;
}

/** Text von Nau für den offenen oder (isNew) einen neuen Entwurf. */
export interface NauDraft {
  text: string;
  subject: string | null;
  recipient: FoundRecipient | null;
  isNew?: boolean;
}

export const writeMail = (p: {
  accountId: number;
  instruction: string;
  text?: string;
  to?: string;
  refFolder?: string | null;
  refUid?: number | null;
}) => post<NauDraft>("/ai/write", p);

export const listMailRules = () => request<{ running: boolean; rules: MailRule[] }>("/rules/");
export const saveMailRule = (id: number | null, fields: RuleFields, confirmForwardTo: string | null) =>
  request<MailRule>(id === null ? "/rules/" : `/rules/${id}`, {
    method: id === null ? "POST" : "PUT",
    body: { ...fields, confirmForwardTo },
  });
export const setMailRuleEnabled = (id: number, enabled: boolean) => post<MailRule>(`/rules/${id}/enabled`, { enabled });
export const confirmRuleForward = (rule: MailRule) =>
  post<MailRule>(`/rules/${rule.id}/confirm-forward`, { address: rule.forwardTo, version: rule.version });
export const deleteMailRule = (id: number) => request<void>(`/rules/${id}`, { method: "DELETE" });
export const applyMailRule = (id: number) => post<{ applied: number; errors: number }>(`/rules/${id}/apply`);
export const previewMailRule = (fields: RuleFields) =>
  post<{ count: number; examples: { from: string; subject: string }[] }>("/rules/preview", fields);
export const parseMailRule = (text: string, accountId: number | null) =>
  post<RuleFields>("/rules/parse", { text, accountId });
export const listRuleLog = () => request<RuleLogEntry[]>("/rules/log");
export const undoRuleLog = (id: number) => post<void>(`/rules/log/${id}/undo`);
export const listRuleProposals = () => request<RuleProposal[]>("/rules/proposals");
export const dismissRuleProposal = (id: number) => post<void>(`/rules/proposals/${id}/dismiss`);
