import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import type { ChatView } from "@/api/mail";
import { isMobileViewport } from "@/hooks/useIsMobile";
import { useChatContext } from "@/lib/chatContext";
import { useMailState } from "@/lib/mailContext";
import { NauContext, type NauPanel, type NauView } from "@/lib/nauContext";

const OPEN_KEY = "nau.panel.open";

function initiallyOpen(): boolean {
  if (isMobileViewport()) return false;
  const saved = window.localStorage.getItem(OPEN_KEY);
  return saved === null ? window.innerWidth >= 1400 : saved === "1";
}

/** Schnellchat: weiß, welche Seite offen ist, und bringt geänderte Entwürfe in den Mail-Editor. */
export function NauProvider({ children }: { children: ReactNode }) {
  const { getComposer } = useMailState();
  const { setDraftHandler } = useChatContext();
  const [open, setOpenState] = useState(initiallyOpen);
  const [view, setView] = useState<NauView | null>(null);
  const viewSource = useRef<() => ChatView | null>(() => null);

  const setOpen = useCallback((next: boolean) => {
    setOpenState(next);
    if (!isMobileViewport()) window.localStorage.setItem(OPEN_KEY, next ? "1" : "0");
  }, []);
  const register = useCallback<NauPanel["register"]>((next, source) => {
    setView(next);
    viewSource.current = source;
  }, []);
  const getView = useCallback((): ChatView | null => {
    const current = viewSource.current();
    return current && { ...current, draft: getComposer()?.read() };
  }, [getComposer]);

  useEffect(() => {
    setDraftHandler((draft) => getComposer()?.apply(draft.text, draft.subject));
    return () => setDraftHandler(null);
  }, [setDraftHandler, getComposer]);

  const value = useMemo<NauPanel>(() => ({ open, setOpen, view, getView, register }), [open, setOpen, view, getView, register]);
  return <NauContext.Provider value={value}>{children}</NauContext.Provider>;
}
