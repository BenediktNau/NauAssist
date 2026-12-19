import { useRef, useState } from "react";

const SNAP_MIN = 15;

export interface DragRange {
  startMin: number;
  endMin: number;
}

/**
 * Klick oder Ziehen auf freier Fläche einer Tagesspalte → Zeitbereich für „Neuer Termin“.
 * Klick = 1 h ab der angeklickten Viertelstunde; Ziehen = gezogener Bereich (auf 15 min gerastert).
 */
export function useCreateDrag(
  yToMinute: (y: number) => number,
  onCreate: ((startMin: number, endMin: number) => void) | undefined,
) {
  const [preview, setPreview] = useState<DragRange | null>(null);
  const origin = useRef<{ min: number; pointerId: number; moved: boolean } | null>(null);

  const snap = (m: number) => Math.round(m / SNAP_MIN) * SNAP_MIN;
  const minuteAt = (e: React.PointerEvent<HTMLElement>) => {
    const rect = e.currentTarget.getBoundingClientRect();
    return yToMinute(e.clientY - rect.top);
  };

  if (!onCreate) return { preview: null, handlers: {} };

  const handlers = {
    onPointerDown: (e: React.PointerEvent<HTMLElement>) => {
      // Nur direkte Klicks auf die Fläche (nicht auf Termine) und nur linke Maustaste/Touch.
      if (e.target !== e.currentTarget || e.button !== 0) return;
      const min = Math.floor(minuteAt(e) / SNAP_MIN) * SNAP_MIN;
      origin.current = { min, pointerId: e.pointerId, moved: false };
      // Touch: kein Ziehen (sonst blockiert es das Scrollen) – nur Tippen.
      if (e.pointerType === "mouse") e.currentTarget.setPointerCapture(e.pointerId);
    },
    onPointerMove: (e: React.PointerEvent<HTMLElement>) => {
      const o = origin.current;
      if (!o || e.pointerType !== "mouse" || o.pointerId !== e.pointerId) return;
      const cur = snap(minuteAt(e));
      if (Math.abs(cur - o.min) < SNAP_MIN && !o.moved) return;
      o.moved = true;
      const start = Math.min(o.min, cur);
      const end = Math.max(o.min + (cur >= o.min ? 0 : SNAP_MIN), cur, start + SNAP_MIN);
      setPreview({ startMin: start, endMin: end });
    },
    onPointerUp: (e: React.PointerEvent<HTMLElement>) => {
      const o = origin.current;
      origin.current = null;
      if (!o) return;
      if (o.moved && preview) {
        onCreate(preview.startMin, preview.endMin);
      } else if (!o.moved) {
        onCreate(o.min, o.min + 60);
      }
      setPreview(null);
      void e;
    },
    onPointerCancel: () => {
      origin.current = null;
      setPreview(null);
    },
  };

  return { preview, handlers };
}
