import { useEffect, useRef } from "react";
import type { NauDraft } from "@/api/mail";
import type { AppPage } from "@/App";
import { isMobileViewport } from "@/hooks/useIsMobile";
import { useMailAccounts } from "@/hooks/useMail";
import { useChatContext } from "@/lib/chatContext";
import { useMailState } from "@/lib/mailContext";
import { emptyContent, textToHtml } from "@/lib/mailText";
import { useNau } from "@/lib/nauContext";
import { useToast } from "@/lib/toastContext";

/**
 * Bringt Mails, die Nau im Chat schreibt, in den Editor: in den offenen Entwurf oder — war beim
 * Fragen keiner offen — in einen neuen. Gesendet wird dabei nichts.
 */
export function useNauDrafts(navigate: (page: AppPage) => void) {
  const { setDraftTarget } = useChatContext();
  const { scope, composer, getComposer, openComposer, setOpenMail } = useMailState();
  const { accounts } = useMailAccounts();
  const nau = useNau();
  const toast = useToast();

  const accountId = accounts.find((a) => a.id === scope)?.id ?? accounts[0]?.id ?? null;

  const apply = (draft: NauDraft) => {
    const open = getComposer();
    if (open) return open.apply(draft);
    if (!draft.isNew || accountId === null) return;

    const { recipient } = draft;
    // Ohne gewähltes Postfach schreibt das, in dem die Person bekannt ist.
    const known = scope === null ? recipient?.matches.find((m) => m.address === recipient.address)?.accountId : undefined;
    if (composer?.session.id != null) toast("Dein anderer Entwurf liegt unter Entwürfe");
    openComposer({
      content: {
        ...emptyContent(accounts.find((a) => a.id === known)?.id ?? accountId),
        to: recipient?.address ?? "",
        subject: draft.subject ?? "",
        body: textToHtml(draft.text),
      },
      inline: false,
      byNau: { recipient },
    });
    if (isMobileViewport()) {
      // Das Blatt läge sonst über dem Editor.
      nau.setOpen(false);
      setOpenMail(null);
    }
    navigate("mail");
  };

  const latest = useRef({ accountId, apply });
  useEffect(() => {
    latest.current = { accountId, apply };
  });
  useEffect(() => {
    setDraftTarget({ accountId: () => latest.current.accountId, apply: (d) => latest.current.apply(d) });
    return () => setDraftTarget(null);
  }, [setDraftTarget]);
}
