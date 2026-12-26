import { useEffect, useState } from "react";
import { usePageActive } from "@/lib/pageActive";

/** Länger als die späteste Zeile in `.nau-reveal` braucht. */
const REVEAL_MS = 700;

/**
 * true für einen Moment, nachdem Inhalt vor den Augen des Nutzers nachladen musste — dann darf er weich erscheinen.
 * War er schon da, bleibt es false. Danach wieder false, damit weder neue Zeilen noch eine
 * wieder geöffnete Seite die Bewegung wiederholen.
 */
export function useReveal(loading: boolean): boolean {
  const active = usePageActive();
  const waiting = active && loading;
  const [before, setBefore] = useState(waiting);
  const [reveal, setReveal] = useState(false);
  if (waiting !== before) {
    setBefore(waiting);
    setReveal(before && active);
  } else if (reveal && !active) {
    setReveal(false);
  }
  useEffect(() => {
    if (!reveal) return;
    const id = window.setTimeout(() => setReveal(false), REVEAL_MS);
    return () => window.clearTimeout(id);
  }, [reveal]);
  return reveal;
}
