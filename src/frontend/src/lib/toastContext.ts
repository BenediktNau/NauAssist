import { createContext, useContext } from "react";

export interface ToastAction {
  label: string;
  run: () => void;
}

export type ShowToast = (text: string, action?: ToastAction, ms?: number) => void;

export const ToastContext = createContext<ShowToast>(() => {});

/** Kurze Meldung am Rand, optional mit „Rückgängig“. Es steht immer nur eine. */
export const useToast = () => useContext(ToastContext);

export const errorText = (e: unknown) => (e instanceof Error ? e.message : String(e));
