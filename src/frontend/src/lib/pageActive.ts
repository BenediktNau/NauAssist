import { createContext, useContext } from "react";

/** false, sobald die umgebende Seite hinausgleitet oder verborgen ist. Außerhalb von Seiten immer true. */
export const PageActiveContext = createContext(true);

export const usePageActive = () => useContext(PageActiveContext);

/** Ist ein Dialog sichtbar? Verborgene Seiten behalten ihre Dialoge im Dokument, die zählen nicht. */
export function dialogVisible(selector = '[role="dialog"]'): boolean {
  return [...document.querySelectorAll(selector)].some((el) => el.getClientRects().length > 0);
}
