import { Activity, useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode } from "react";
import { PageActiveContext, usePageActive } from "@/lib/pageActive";

const SLIDE_MS = 380;
const FADE_MS = 160;
const EASING = "cubic-bezier(0.22, 1, 0.36, 1)";
/** So weit weicht die alte Seite zurück, während die neue über sie gleitet. */
const PARALLAX = 0.28;

export interface StackPage<K extends string> {
  key: K;
  content: ReactNode;
  /** Bleibt nach dem Verlassen bestehen (Scrollstand, Eingaben) statt neu aufgebaut zu werden. */
  keep?: boolean;
  style?: CSSProperties;
}

interface PageStackProps<K extends string> {
  /** Die Reihenfolge bestimmt die Richtung, in die geschoben wird. */
  pages: StackPage<K>[];
  current: K;
  /** Den nächsten Wechsel zeigen; sonst wird sofort getauscht. */
  animate: boolean;
  /** Bleibende Seiten schon im Verborgenen aufbauen, bevor sie jemand öffnet. */
  preload?: boolean;
}

/**
 * Seiten nebeneinander: Beim Wechsel schieben sich alte und neue gemeinsam in Richtung des Tabs.
 * Verlassene Seiten bleiben verborgen bestehen; ihre Effekte (Abfragen, Tastatur, Zurück-Ebenen)
 * ruhen so lange. Ein neuer Wechsel darf den laufenden jederzeit ablösen.
 */
export function PageStack<K extends string>({ pages, current, animate, preload = false }: PageStackProps<K>) {
  const parentActive = usePageActive();
  const [shown, setShown] = useState(current);
  const [leaving, setLeaving] = useState<K | null>(null);
  const [visited, setVisited] = useState<K[]>([current]);
  if (current !== shown) {
    setShown(current);
    setLeaving(animate ? shown : null);
    if (!visited.includes(current)) setVisited([...visited, current]);
  }

  const root = useRef<HTMLDivElement | null>(null);
  const slots = useRef(new Map<K, HTMLDivElement>());
  const running = useRef(new Map<HTMLElement, Animation>());
  const last = useRef(current);
  const order = pages.map((p) => p.key).join("|");

  useLayoutEffect(() => {
    const from = last.current;
    if (from === current) return;
    last.current = current;

    const incoming = slots.current.get(current);
    const outgoing = slots.current.get(from);
    // Steckt eine Seite noch im letzten Wechsel, geht es von dort weiter, wo sie gerade steht.
    const pose = (el: HTMLElement | undefined): Keyframe | null => {
      if (!el || !running.current.has(el)) return null;
      const { transform, opacity } = getComputedStyle(el);
      return { transform, opacity };
    };
    const inNow = pose(incoming);
    const outNow = pose(outgoing);
    running.current.forEach((a) => a.cancel());
    running.current.clear();
    if (!animate || !incoming || !outgoing) return;

    const keys = order.split("|");
    const dir = keys.indexOf(current) > keys.indexOf(from) ? 1 : -1;
    const width = root.current?.clientWidth ?? window.innerWidth;
    const calm = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
    const rest: Keyframe = { transform: "none", opacity: 1 };
    const timing: KeyframeAnimationOptions = { duration: calm ? FADE_MS : SLIDE_MS, easing: calm ? "ease-out" : EASING, fill: "both" };
    const enter = incoming.animate(
      [inNow ?? (calm ? { opacity: 0 } : { transform: `translateX(${dir * width}px)`, opacity: 1 }), calm ? { opacity: 1 } : rest],
      timing,
    );
    const exit = outgoing.animate(
      calm ? [{ opacity: 1 }, { opacity: 1 }] : [outNow ?? rest, { transform: `translateX(${-dir * PARALLAX * width}px)`, opacity: 0.3 }],
      timing,
    );
    running.current.set(incoming, enter).set(outgoing, exit);
    enter.finished.then(
      () => setLeaving((l) => (l === from ? null : l)),
      () => undefined, // Abgelöst: Der nächste Wechsel räumt auf.
    );
  }, [current, animate, order]);

  // Erst wenn die alte Seite verborgen ist, ihre Endstellung lösen — sonst blitzt sie noch einmal auf.
  useLayoutEffect(() => {
    if (leaving !== null) return;
    running.current.forEach((a) => a.cancel());
    running.current.clear();
  }, [leaving]);

  return (
    <div ref={root} className="nau-page-stack absolute inset-0">
      {pages.map(({ key, content, keep, style }) => {
        const visible = key === current || key === leaving;
        if (!visible && !(keep && (preload || visited.includes(key)))) return null;
        return (
          <Activity key={key} mode={visible ? "visible" : "hidden"}>
            <div
              ref={(el) => {
                if (el) slots.current.set(key, el);
                else slots.current.delete(key);
              }}
              inert={key !== current}
              className="absolute inset-0 bg-nau-bg"
              // Nur während des Wechsels: In Ruhe darf die Seite keine eigene Ebene bilden, sonst läge
              // z. B. der Mail-Editor unter der offenen Mail, die direkt am Dokument hängt.
              style={leaving === null ? style : { ...style, zIndex: key === current ? 1 : 0 }}
            >
              <PageActiveContext.Provider value={parentActive && key === current}>{content}</PageActiveContext.Provider>
            </div>
          </Activity>
        );
      })}
    </div>
  );
}
