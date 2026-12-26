import { useEffect, useState } from "react";

interface Viewport {
  height: number;
  /** Abstand der sichtbaren Fläche vom unteren Rand — auf dem Handy die Höhe der Tastatur. */
  bottom: number;
}

function read(): Viewport {
  const vv = window.visualViewport;
  if (!vv) return { height: window.innerHeight, bottom: 0 };
  return { height: vv.height, bottom: Math.max(0, Math.round(window.innerHeight - vv.height - vv.offsetTop)) };
}

/** Sichtbare Fläche ohne Bildschirmtastatur (iOS verkleinert die Seite dafür nicht). */
export function useVisualViewport(enabled: boolean): Viewport {
  const [viewport, setViewport] = useState(read);
  useEffect(() => {
    if (!enabled) return;
    const update = () => setViewport(read());
    const vv = window.visualViewport;
    vv?.addEventListener("resize", update);
    vv?.addEventListener("scroll", update);
    window.addEventListener("resize", update);
    return () => {
      vv?.removeEventListener("resize", update);
      vv?.removeEventListener("scroll", update);
      window.removeEventListener("resize", update);
    };
  }, [enabled]);
  return viewport;
}
