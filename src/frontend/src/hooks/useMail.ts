import { useCallback, useMemo } from "react";
import { infiniteQueryOptions, queryOptions, useInfiniteQuery, useQuery, useQueryClient, type InfiniteData } from "@tanstack/react-query";
import {
  getMail,
  listDrafts,
  listMailAccounts,
  listMailFolders,
  listMailRules,
  listMessages,
  listPlusFolders,
  listRuleLog,
  listRuleProposals,
  listWaiting,
  moveMails,
  setMailFlags,
  suggestReplies,
  type MailAccount,
  type MailItem,
  type MailRef,
  type MessagesPage,
} from "@/api/mail";
import { getCapabilities } from "@/api/capabilities";
import { queryKeys } from "@/hooks/queries";
import { errorText, useToast } from "@/lib/toastContext";
import { itemRef, mailKey, sameMail } from "@/lib/mailText";

const REFRESH_MS = 60_000;
const NO_ACCOUNTS: MailAccount[] = [];

export const mailKeys = {
  accounts: ["mail", "accounts"] as const,
  folders: ["mail", "folders"] as const,
  messages: ["mail", "messages"] as const,
  message: ["mail", "message"] as const,
  waiting: ["mail", "waiting"] as const,
  drafts: ["mail", "drafts"] as const,
  rules: ["mail", "rules"] as const,
  ruleLog: ["mail", "rule-log"] as const,
  proposals: ["mail", "proposals"] as const,
  unsubscribed: ["mail", "unsubscribed"] as const,
  // Außerhalb von ["mail"]: Dafür öffnet der Server jeden Ordner, das muss nicht nach jeder Änderung sein.
  plusFolders: ["mail-plus-folders"] as const,
  // Außerhalb von ["mail"]: soll nicht bei jeder Änderung neu ans Sprachmodell gehen.
  replies: (r: MailRef | null) => ["mail-replies", r ? mailKey(r) : ""] as const,
};

export const mailAccountsOptions = queryOptions({ queryKey: mailKeys.accounts, queryFn: listMailAccounts, staleTime: 5 * 60_000 });
export const mailFoldersOptions = queryOptions({ queryKey: mailKeys.folders, queryFn: listMailFolders });
export const mailDraftsOptions = queryOptions({ queryKey: mailKeys.drafts, queryFn: listDrafts });

interface MessageList {
  accountId: number | null;
  folder: string;
  q: string;
  filter: string;
}

export const messagesOptions = (p: MessageList) =>
  infiniteQueryOptions({
    queryKey: [...mailKeys.messages, p.accountId, p.folder, p.q, p.filter],
    queryFn: ({ pageParam }) => listMessages({ ...p, cursor: pageParam }),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.nextCursor,
  });

export function useMailAccounts() {
  const query = useQuery(mailAccountsOptions);
  const all = query.data ?? NO_ACCOUNTS;
  const accounts = useMemo(() => all.filter((a) => a.enabled), [all]);
  return { accounts, all, isPending: query.isPending, error: query.error };
}

export function useMailFolders(enabled: boolean) {
  return useQuery({ ...mailFoldersOptions, enabled, refetchInterval: REFRESH_MS });
}

/** Postfach → Ordnerpfad → Plus-Adresse. */
export type PlusFolders = Record<number, Record<string, string>>;

const PLUS_KEY = "nau.mail.plusFolders";

function storedPlusFolders(): PlusFolders {
  try {
    return JSON.parse(window.localStorage.getItem(PLUS_KEY) ?? "{}") as PlusFolders;
  } catch {
    return {};
  }
}

async function fetchPlusFolders(): Promise<PlusFolders> {
  const before = storedPlusFolders();
  const next = Object.fromEntries((await listPlusFolders()).map((a) => [a.accountId, a.addresses ?? before[a.accountId] ?? {}]));
  window.localStorage.setItem(PLUS_KEY, JSON.stringify(next));
  return next;
}

/** Vom Mailserver für Plus-Adressen angelegte Ordner. Beginnt mit dem letzten Stand, damit die Gruppen nicht springen. */
export function usePlusFolders(): PlusFolders {
  return useQuery({
    queryKey: mailKeys.plusFolders,
    queryFn: fetchPlusFolders,
    initialData: storedPlusFolders,
    initialDataUpdatedAt: 0,
    staleTime: 10 * 60_000,
  }).data;
}

export function useMessages({ enabled, ...p }: MessageList & { enabled: boolean }) {
  return useInfiniteQuery({
    ...messagesOptions(p),
    enabled,
    refetchInterval: p.q ? false : REFRESH_MS,
  });
}

/** Ob am Server Einstufung und Regeln laufen (MAIL_ASSISTANT_ENABLED). */
export function useMailAssistant(): boolean {
  return useQuery({ queryKey: queryKeys.capabilities, queryFn: getCapabilities }).data?.mail ?? false;
}

export function useWaiting() {
  const assistant = useMailAssistant();
  return useQuery({ queryKey: mailKeys.waiting, queryFn: listWaiting, enabled: assistant, refetchInterval: REFRESH_MS });
}

export function useFullMail(ref: MailRef | null) {
  return useQuery({
    queryKey: [...mailKeys.message, ref && mailKey(ref)],
    queryFn: () => getMail(ref!),
    enabled: ref !== null,
    staleTime: 5 * 60_000,
    gcTime: 30 * 60_000, // Mailinhalte sind groß; nicht den ganzen Tag im Speicher halten.
  });
}

export function useDrafts(enabled = true) {
  return useQuery({ ...mailDraftsOptions, enabled });
}

export function useMailRules(enabled = true) {
  return useQuery({ queryKey: mailKeys.rules, queryFn: listMailRules, enabled });
}

export const useRuleLog = () => useQuery({ queryKey: mailKeys.ruleLog, queryFn: listRuleLog });

export function useRuleProposals() {
  const assistant = useMailAssistant();
  return useQuery({ queryKey: mailKeys.proposals, queryFn: listRuleProposals, enabled: assistant, refetchInterval: REFRESH_MS });
}

/** Antwortvorschläge von Nau — ein Aufruf je Mail, danach aus dem Zwischenspeicher. */
export function useReplySuggestions(ref: MailRef | null, enabled: boolean) {
  return useQuery({
    queryKey: mailKeys.replies(ref),
    queryFn: async () => (await suggestReplies(ref!)).options,
    enabled: enabled && ref !== null,
    staleTime: Infinity,
    retry: false,
    refetchOnWindowFocus: false,
  });
}

type Lists = InfiniteData<MessagesPage>;

/** Aktionen auf Mails: wirken sofort in der Liste, der Server zieht nach; Verschieben lässt sich zurücknehmen. */
export function useMailActions() {
  const queryClient = useQueryClient();
  const toast = useToast();

  const patch = useCallback(
    (items: MailItem[], change: (m: MailItem) => MailItem | null) => {
      const keys = new Set(items.map(mailKey));
      const apply = (list: MailItem[]) => list.flatMap((m) => (keys.has(mailKey(m)) ? (change(m) ?? []) : m));
      queryClient.setQueriesData<Lists>({ queryKey: mailKeys.messages }, (data) =>
        data && { ...data, pages: data.pages.map((p) => ({ ...p, items: apply(p.items) })) });
      queryClient.setQueryData<MailItem[]>(mailKeys.waiting, (data) => data && apply(data));
    },
    [queryClient],
  );

  const refresh = useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: mailKeys.messages });
    void queryClient.invalidateQueries({ queryKey: mailKeys.folders });
    void queryClient.invalidateQueries({ queryKey: mailKeys.waiting });
  }, [queryClient]);

  const setFlags = useCallback(
    async (items: MailItem[], flags: { seen?: boolean; flagged?: boolean }) => {
      patch(items, (m) => ({ ...m, ...flags }));
      for (const m of items) {
        queryClient.setQueryData<{ message: MailItem }>([...mailKeys.message, mailKey(m)], (d) =>
          d && { ...d, message: { ...d.message, ...flags } });
      }
      try {
        await Promise.all(group(items).map((g) => setMailFlags(g, flags)));
        void queryClient.invalidateQueries({ queryKey: mailKeys.folders });
      } catch (e) {
        toast(errorText(e));
        refresh();
      }
    },
    [patch, queryClient, refresh, toast],
  );

  const move = useCallback(
    async (items: MailItem[], target: string, label: string) => {
      if (items.length === 0) return;
      // Ein Abgleich, der gerade läuft, brächte die Mails sonst kurz zurück.
      await queryClient.cancelQueries({ queryKey: mailKeys.messages });
      patch(items, () => null);
      const groups = group(items);
      try {
        const { done: moved, error } = await settle(groups.map(async (g) => ({ from: g, to: await moveMails(g, target) })));
        const undo = async () => {
          try {
            await Promise.all(moved.map(({ from, to }) =>
              moveMails({ accountId: from.accountId, folder: to.targetFolder, uids: to.uids }, from.folder)));
          } catch (e) {
            toast(errorText(e));
          }
          refresh();
        };
        const count = moved.reduce((sum, m) => sum + m.from.uids.length, 0);
        const what = count === 1 ? "Mail" : `${count} Mails`;
        // Ohne neue UIDs (Server ohne UIDPLUS) wäre nicht klar, welche Mail zurück soll.
        const undoable = moved.every(({ from, to }) => to.uids.length === from.uids.length);
        toast(`${what} ${label}${error ? PARTLY : ""}`, undoable ? { label: "Rückgängig", run: () => void undo() } : undefined);
      } catch (e) {
        toast(errorText(e));
      }
      refresh();
    },
    [patch, queryClient, refresh, toast],
  );

  const archive = useCallback((items: MailItem[]) => move(items, "archive", "archiviert"), [move]);
  const trash = useCallback((items: MailItem[]) => move(items, "trash", "in den Papierkorb gelegt"), [move]);

  return { setFlags, move, archive, trash, refresh };
}

/** Zusatz zur Meldung, wenn nur ein Teil geklappt hat. */
export const PARTLY = ", beim Rest hat es nicht geklappt";

/** Wartet auf alle. Was geklappt hat, bleibt erhalten, damit es sich zurücknehmen lässt; klappt nichts, fliegt der Fehler. */
export async function settle<T>(tasks: Promise<T>[]): Promise<{ done: T[]; error: unknown }> {
  const results = await Promise.allSettled(tasks);
  const done = results.flatMap((r) => (r.status === "fulfilled" ? [r.value] : []));
  const error: unknown = results.find((r) => r.status === "rejected")?.reason;
  if (error && done.length === 0) throw error;
  return { done, error };
}

/** So viele Mails nimmt der Server je Anfrage an. */
const MAX_BATCH = 500;

function group(items: MailItem[]) {
  const groups = new Map<string, { accountId: number; folder: string; uids: number[]; uidValidity?: number }>();
  for (const m of items) {
    const key = `${m.accountId}|${m.folder}`;
    const g = groups.get(key);
    if (g) g.uids.push(m.uid);
    else groups.set(key, { accountId: m.accountId, folder: m.folder, uids: [m.uid], uidValidity: m.uidValidity || undefined });
  }
  return [...groups.values()].flatMap((g) =>
    Array.from({ length: Math.ceil(g.uids.length / MAX_BATCH) }, (_, i) => ({ ...g, uids: g.uids.slice(i * MAX_BATCH, (i + 1) * MAX_BATCH) })));
}

/** Nachbar in der Liste (nach dem Archivieren weiterlesen, J/K). */
export function neighbour(list: MailItem[], current: MailRef | null, delta: 1 | -1): MailRef | null {
  const at = list.findIndex((m) => sameMail(m, current));
  const next = at < 0 ? undefined : list[at + delta];
  return next ? itemRef(next) : null;
}
