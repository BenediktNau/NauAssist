import { useCallback } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import {
  countOldNewsletters, listUnsubscribed, moveMails, trashOldNewsletters, unsubscribeNewsletter, type UnsubscribeResult,
} from "@/api/mail";
import { mailKeys, PARTLY, settle, useMailFolders } from "@/hooks/useMail";
import { useMailState } from "@/lib/mailContext";
import { emptyRule } from "@/lib/mailText";
import { errorText, useToast } from "@/lib/toastContext";

export const useUnsubscribed = () => useQuery({ queryKey: mailKeys.unsubscribed, queryFn: listUnsubscribed });

/** Alte Mails abbestellter Absender, zu denen Nau noch fragt. */
export interface OldMails {
  count: number;
  groups: { accountId: number; addresses: string[] }[];
}

/** So viele Absender nimmt der Server je Anfrage an. */
const MAX_SENDERS = 50;

export function useNewsletterActions() {
  const queryClient = useQueryClient();
  const toast = useToast();
  const { editRule } = useMailState();
  const folders = useMailFolders(false);

  const unsubscribe = useCallback(
    async (target: Parameters<typeof unsubscribeNewsletter>[0], despiteWarning = false): Promise<UnsubscribeResult> => {
      const result = await unsubscribeNewsletter(target, despiteWarning);
      await queryClient.invalidateQueries({ queryKey: mailKeys.unsubscribed });
      return result;
    },
    [queryClient],
  );

  /** null, wenn nichts da ist oder sich nicht zählen lässt: Dann gibt es auch nichts zu fragen. */
  const findOld = useCallback(async (senders: { accountId: number; address: string }[]): Promise<OldMails | null> => {
    const groups = [...new Set(senders.map((s) => s.accountId))].flatMap((accountId) => {
      const addresses = senders.filter((s) => s.accountId === accountId).map((s) => s.address);
      return Array.from({ length: Math.ceil(addresses.length / MAX_SENDERS) }, (_, i) => (
        { accountId, addresses: addresses.slice(i * MAX_SENDERS, (i + 1) * MAX_SENDERS) }));
    });
    try {
      const counts = await Promise.all(groups.map((g) => countOldNewsletters(g.accountId, g.addresses)));
      const count = counts.reduce((sum, c) => sum + c.count, 0);
      return count > 0 ? { count, groups } : null;
    } catch {
      return null;
    }
  }, []);

  const trashOld = useCallback(
    async (old: OldMails): Promise<boolean> => {
      const refresh = () => void queryClient.invalidateQueries({ queryKey: ["mail"] });
      try {
        const { done, error } = await settle(old.groups.map(async (g) => ({ ...(await trashOldNewsletters(g.accountId, g.addresses)), accountId: g.accountId })));
        const complete = !error && done.every((d) => d.complete);
        const moves = done.flatMap((d) => d.moved.map((m) => ({ ...m, accountId: d.accountId })));
        const undo = async () => {
          try {
            for (const m of moves) await moveMails({ accountId: m.accountId, folder: m.targetFolder, uids: m.to }, m.folder);
          } catch (e) {
            toast(errorText(e));
          }
          refresh();
        };
        const count = moves.reduce((sum, m) => sum + m.from.length, 0);
        const undoable = count > 0 && moves.every((m) => m.to.length === m.from.length);
        toast(`${count === 1 ? "1 Mail" : `${count} Mails`} in den Papierkorb gelegt${complete ? "" : PARTLY}`, undoable ? { label: "Rückgängig", run: () => void undo() } : undefined);
        refresh();
        return complete;
      } catch (e) {
        toast(errorText(e));
        refresh();
        return false;
      }
    },
    [queryClient, toast],
  );

  /** Regel vorschlagen, die den Absender wegsortiert; sie gilt erst, wenn der Nutzer speichert. */
  const sortAway = useCallback(
    (sender: { accountId: number; address: string; name: string }, suspicious = false) => {
      const junk = folders.data?.find((a) => a.accountId === sender.accountId)?.folders.find((f) => f.kind === "junk")?.path;
      editRule({
        id: null,
        byNau: true,
        applyToExisting: true,
        fields: {
          ...emptyRule(sender.accountId),
          name: `${sender.name} aussortieren`,
          fromAddress: sender.address,
          moveToFolder: (suspicious && junk) || "Newsletter",
        },
      });
    },
    [editRule, folders.data],
  );

  return { unsubscribe, findOld, trashOld, sortAway };
}
