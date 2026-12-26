import { useEffect, useRef } from "react";
import { usePageActive } from "@/lib/pageActive";

/**
 * Zurück-Geste für Ebenen über einer Seite (offene Mail, Editor, Schnellchat): Zurück schließt erst
 * die oberste Ebene, statt die Seite zu verlassen. Je Ebene liegt ein Verlaufseintrag; `reconcile`
 * gleicht Stapel und Verlauf verzögert ab, damit Schließen und Öffnen im selben Moment
 * (Mail zu → Editor auf) nicht durcheinandergeraten.
 */
type Layer = { close: () => void };

const stack: Layer[] = [];
let timer: number | null = null;

const depth = () => (window.history.state as { nauLayers?: number } | null)?.nauLayers ?? 0;

function reconcile() {
  timer = null;
  const have = depth();
  const want = stack.length;
  if (want < have) window.history.go(want - have);
  for (let i = have + 1; i <= want; i++) {
    window.history.pushState({ ...window.history.state, nauLayers: i }, "", window.location.href);
  }
}

function schedule() {
  if (timer === null) timer = window.setTimeout(reconcile, 0);
}

window.addEventListener("popstate", () => {
  const have = depth();
  while (stack.length > have) stack.pop()?.close();
  if (stack.length < have) schedule();
});

/** Solange `open` und die Seite im Bild ist, schließt die Zurück-Geste des Geräts über `onClose`. */
export function useBackLayer(open: boolean, onClose: () => void) {
  const active = usePageActive() && open;
  const handler = useRef(onClose);
  useEffect(() => {
    handler.current = onClose;
  });
  useEffect(() => {
    if (!active) return;
    const layer: Layer = { close: () => handler.current() };
    stack.push(layer);
    schedule();
    return () => {
      const at = stack.indexOf(layer);
      if (at >= 0) stack.splice(at, 1);
      schedule();
    };
  }, [active]);
}
