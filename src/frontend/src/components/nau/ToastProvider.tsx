import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { ToastContext, type ShowToast, type ToastAction } from "@/lib/toastContext";

export function ToastProvider({ children }: { children: ReactNode }) {
  const [toast, setToast] = useState<{ text: string; action?: ToastAction } | null>(null);
  const timer = useRef<number | null>(null);

  const show = useCallback<ShowToast>((text, action, ms = action ? 7000 : 4500) => {
    if (timer.current !== null) window.clearTimeout(timer.current);
    setToast({ text, action });
    timer.current = window.setTimeout(() => setToast(null), ms);
  }, []);
  useEffect(() => () => window.clearTimeout(timer.current ?? undefined), []);

  const value = useMemo(() => show, [show]);
  return (
    <ToastContext.Provider value={value}>
      {children}
      {toast && (
        <div
          role="status"
          className="fixed bottom-[calc(9.75rem+env(safe-area-inset-bottom))] left-1/2 z-[80] flex w-max max-w-[calc(100%-1.5rem)] -translate-x-1/2 items-center gap-4 rounded-[13px] bg-nau-fg px-4 py-3 font-sans text-sm font-medium text-nau-bg shadow-[0_10px_40px_#000] motion-safe:animate-nau-mech-fade lg:bottom-6 lg:left-6 lg:translate-x-0"
        >
          <span className="min-w-0 [overflow-wrap:anywhere]">{toast.text}</span>
          {toast.action && (
            <button
              type="button"
              onClick={() => {
                const run = toast.action!.run;
                setToast(null);
                run();
              }}
              className="shrink-0 cursor-pointer font-bold underline underline-offset-[3px]"
            >
              {toast.action.label}
            </button>
          )}
        </div>
      )}
    </ToastContext.Provider>
  );
}
