import { createContext, useContext, useEffect, useRef } from "react";
import type { ChatView } from "@/api/mail";
import { usePageActive } from "@/lib/pageActive";

/** Was der Schnellchat gerade „sieht“. */
export interface NauView {
  /** Steht in der gelben Zeile: „Sieht …“. */
  label: string;
  chips: string[];
  placeholder: string;
}

export interface NauPanel {
  open: boolean;
  setOpen: (open: boolean) => void;
  view: NauView | null;
  /** Holt die Ansicht erst beim Senden, damit der Entwurf auf dem letzten Stand ist. */
  getView: () => ChatView | null;
  register: (view: NauView | null, getView: () => ChatView | null) => void;
}

export const NauContext = createContext<NauPanel | null>(null);

export function useNau(): NauPanel {
  const nau = useContext(NauContext);
  if (!nau) throw new Error("NauContext fehlt");
  return nau;
}

/** Meldet dem Schnellchat, was auf dieser Seite zu sehen ist. */
export function useNauView(view: NauView, getView: () => ChatView) {
  const { register } = useNau();
  const latest = useRef(getView);
  useEffect(() => {
    latest.current = getView;
  });
  const { label, placeholder } = view;
  const chips = view.chips.join("\n");
  // Nur die Seite im Bild meldet sich — die hinausgleitende darf die neue nicht abmelden.
  const active = usePageActive();
  useEffect(() => {
    if (!active) return;
    register({ label, placeholder, chips: chips.split("\n") }, () => latest.current());
  }, [active, register, label, placeholder, chips]);
  useEffect(() => {
    if (active) return () => register(null, () => null);
  }, [active, register]);
}
