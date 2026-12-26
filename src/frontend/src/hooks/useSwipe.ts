import { useEffect, useRef, type RefObject } from "react";
import { dialogVisible } from "@/lib/pageActive";

/** `next` = Finger wandert nach links (weiter), `prev` = nach rechts (zurück). */
export type SwipeDir = "next" | "prev";

export const SWIPE_EVENT = "nau:swipe";

const MIN_DISTANCE = 56;
/** Waagerecht muss klar überwiegen, sonst ist es Scrollen. */
const AXIS_RATIO = 1.5;
const AXIS_LOCK_DISTANCE = 10;
const MAX_DURATION_MS = 700;
/** Am Bildschirmrand gehört die Geste dem Browser (Zurück/Vor). */
const EDGE_GUARD = 24;

const IGNORED_TARGETS =
  'input, textarea, select, [contenteditable="true"], [role="separator"], [data-no-swipe]';

interface Scroller {
  left: number;
  max: number;
}

interface Start {
  x: number;
  y: number;
  time: number;
  target: Element;
  scrollers: Scroller[];
  /** Achse steht fest (waagerecht) — senkrechte Gesten brechen vorher ab. */
  locked: boolean;
}

/** Seitlich scrollbare Vorfahren mit ihrem Stand zu Beginn der Geste. */
function collectScrollers(target: Element, root: Element): Scroller[] {
  const found: Scroller[] = [];
  for (let el: Element | null = target; el && el !== root; el = el.parentElement) {
    const max = el.scrollWidth - el.clientWidth;
    if (max <= 1) continue;
    const overflowX = getComputedStyle(el).overflowX;
    if (overflowX === "auto" || overflowX === "scroll") {
      found.push({ left: el.scrollLeft, max });
    }
  }
  return found;
}

/**
 * Erkennt waagerechte Wischgesten innerhalb von `ref` und verteilt sie von innen
 * nach außen — wer zuerst etwas damit anfangen kann, bekommt die Geste:
 *
 * 1. Ein seitlich scrollbarer Bereich, der in diese Richtung noch Weg hat,
 *    scrollt einfach (nichts passiert hier).
 * 2. Eine {@link SwipeZone} unter dem Finger (z. B. das Kalenderraster) blättert.
 * 3. Sonst greift `onSwipe` — der Seitenwechsel.
 */
export function useSwipeNavigation(
  ref: RefObject<HTMLElement | null>,
  onSwipe: (dir: SwipeDir) => void,
) {
  const handler = useRef(onSwipe);
  useEffect(() => {
    handler.current = onSwipe;
  });

  useEffect(() => {
    const root = ref.current;
    if (!root) return;
    let start: Start | null = null;

    const onStart = (e: TouchEvent) => {
      start = null;
      if (e.touches.length !== 1) return;
      const t = e.touches[0];
      const target = e.target;
      if (!(target instanceof Element)) return;
      if (t.clientX < EDGE_GUARD || t.clientX > window.innerWidth - EDGE_GUARD) return;
      if (target.closest(IGNORED_TARGETS)) return;
      // Offene Dialoge (Editor, Modals) sollen nicht die Seite darunter blättern.
      if (dialogVisible()) return;
      start = {
        x: t.clientX,
        y: t.clientY,
        time: e.timeStamp,
        target,
        scrollers: collectScrollers(target, root),
        locked: false,
      };
    };

    const onMove = (e: TouchEvent) => {
      if (!start || start.locked) return;
      if (e.touches.length !== 1) {
        start = null;
        return;
      }
      const dx = Math.abs(e.touches[0].clientX - start.x);
      const dy = Math.abs(e.touches[0].clientY - start.y);
      if (dx < AXIS_LOCK_DISTANCE && dy < AXIS_LOCK_DISTANCE) return;
      if (dy > dx) start = null;
      else start.locked = true;
    };

    const onEnd = (e: TouchEvent) => {
      const s = start;
      start = null;
      if (!s || e.touches.length > 0) return;
      const t = e.changedTouches[0];
      const dx = t.clientX - s.x;
      const dy = t.clientY - s.y;
      if (Math.abs(dx) < MIN_DISTANCE || Math.abs(dx) < AXIS_RATIO * Math.abs(dy)) return;
      if (e.timeStamp - s.time > MAX_DURATION_MS) return;

      const dir: SwipeDir = dx < 0 ? "next" : "prev";
      const scrolledNatively = s.scrollers.some((sc) =>
        dir === "next" ? sc.left < sc.max - 1 : sc.left > 1,
      );
      if (scrolledNatively) return;

      const unclaimed = s.target.dispatchEvent(
        new CustomEvent<SwipeDir>(SWIPE_EVENT, { detail: dir, bubbles: true, cancelable: true }),
      );
      if (unclaimed) handler.current(dir);
    };

    const onCancel = () => {
      start = null;
    };

    root.addEventListener("touchstart", onStart, { passive: true });
    root.addEventListener("touchmove", onMove, { passive: true });
    root.addEventListener("touchend", onEnd);
    root.addEventListener("touchcancel", onCancel);
    return () => {
      root.removeEventListener("touchstart", onStart);
      root.removeEventListener("touchmove", onMove);
      root.removeEventListener("touchend", onEnd);
      root.removeEventListener("touchcancel", onCancel);
    };
  }, [ref]);
}
