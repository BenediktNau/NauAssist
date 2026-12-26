import { useCallback, useMemo, useRef, useState, type ReactNode } from "react";
import type { MailRef } from "@/api/mail";
import {
  DraftSession,
  INBOX,
  MailContext,
  type ComposerHandle,
  type ComposerInit,
  type FolderSelection,
  type MailState,
  type RuleEdit,
} from "@/lib/mailContext";

const SCOPE_KEY = "nau.mail.scope";

function loadScope(): number | null {
  const id = Number(window.localStorage.getItem(SCOPE_KEY));
  return Number.isInteger(id) && id > 0 ? id : null;
}

let nextKey = 1;

/** Zustand des Mail-Bereichs — liegt über den Seiten, damit Ordner und Entwurf einen Tab-Wechsel überleben. */
export function MailProvider({ children }: { children: ReactNode }) {
  const [scope, setScopeState] = useState(loadScope);
  const [folder, setFolder] = useState<FolderSelection>(INBOX);
  const [openMail, setOpenMail] = useState<MailRef | null>(null);
  const [composer, setComposer] = useState<ComposerInit | null>(null);
  const [ruleEdit, editRule] = useState<RuleEdit | null>(null);
  const handle = useRef<ComposerHandle | null>(null);

  const setScope = useCallback((id: number | null) => {
    setScopeState(id);
    if (id === null) window.localStorage.removeItem(SCOPE_KEY);
    else window.localStorage.setItem(SCOPE_KEY, String(id));
  }, []);
  const openComposer = useCallback<MailState["openComposer"]>((init) => {
    const { id = null, files = [], storedFiles = [], content, inline, byNau } = init;
    setComposer({ key: nextKey++, session: new DraftSession(id), files, storedFiles, content, inline, byNau });
  }, []);
  const stashComposer = useCallback<MailState["stashComposer"]>((key, change) => {
    setComposer((c) => (c?.key === key ? { ...c, ...change } : c));
  }, []);
  const closeComposer = useCallback(() => setComposer(null), []);

  const getComposer = useCallback(() => handle.current, []);
  const registerComposer = useCallback((next: ComposerHandle) => {
    handle.current = next;
    return () => {
      if (handle.current === next) handle.current = null;
    };
  }, []);

  const value = useMemo<MailState>(
    () => ({
      scope, setScope, folder, setFolder, openMail, setOpenMail,
      composer, openComposer, stashComposer, closeComposer, getComposer, registerComposer, ruleEdit, editRule,
    }),
    [scope, setScope, folder, openMail, composer, openComposer, stashComposer, closeComposer, getComposer, registerComposer, ruleEdit],
  );
  return <MailContext.Provider value={value}>{children}</MailContext.Provider>;
}
