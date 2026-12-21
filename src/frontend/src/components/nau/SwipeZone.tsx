import { useEffect, useRef, type ReactNode } from "react";
import { SWIPE_EVENT, type SwipeDir } from "@/hooks/useSwipe";

interface SwipeZoneProps {
  /** Ohne Handler ist die Zone durchlässig — die Geste wandert weiter nach außen. */
  onSwipe?: (dir: SwipeDir) => void;
  className?: string;
  children: ReactNode;
}

/** Bereich, der Wischgesten selbst verarbeitet, statt die Seite zu wechseln. */
export function SwipeZone({ onSwipe, className, children }: SwipeZoneProps) {
  const ref = useRef<HTMLDivElement | null>(null);
  const handler = useRef(onSwipe);
  useEffect(() => {
    handler.current = onSwipe;
  });

  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const onEvent = (e: Event) => {
      if (!handler.current) return;
      e.preventDefault();
      e.stopPropagation();
      handler.current((e as CustomEvent<SwipeDir>).detail);
    };
    el.addEventListener(SWIPE_EVENT, onEvent);
    return () => el.removeEventListener(SWIPE_EVENT, onEvent);
  }, []);

  return (
    <div ref={ref} className={className}>
      {children}
    </div>
  );
}
