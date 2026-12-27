import { useRef, useState, type ClipboardEvent } from "react";
import { MAX_PHOTOS, preparePhoto } from "@/lib/photos";

export interface PhotoDraft {
  /** Data-URLs der angehängten Fotos. */
  photos: string[];
  /** Fotos werden gerade vorbereitet. */
  busy: boolean;
  error: string | null;
  add: (files: Iterable<File>) => void;
  remove: (index: number) => void;
  clear: () => void;
  onPaste: (e: ClipboardEvent) => void;
}

/** Fotos, die mit der nächsten Nachricht an Nau gehen. */
export function usePhotos(): PhotoDraft {
  const [photos, setPhotos] = useState<string[]>([]);
  const [pending, setPending] = useState(0);
  const [error, setError] = useState<string | null>(null);
  /** Vergebene Plätze, auch für Fotos, die noch vorbereitet werden. */
  const takenRef = useRef(0);

  const add = async (files: Iterable<File>) => {
    const chosen = [...files];
    if (chosen.length === 0) return;
    const accepted = chosen.slice(0, MAX_PHOTOS - takenRef.current);
    takenRef.current += accepted.length;
    setPending((n) => n + 1);
    setError(null);
    const results = await Promise.allSettled(accepted.map(preparePhoto));
    const ready = results.flatMap((r) => (r.status === "fulfilled" ? [r.value] : []));
    takenRef.current -= results.length - ready.length;
    setPhotos((prev) => [...prev, ...ready]);
    if (ready.length < results.length) setError("Ein Foto ließ sich nicht öffnen. Versuch es als JPG oder PNG.");
    else if (chosen.length > accepted.length) setError(`Höchstens ${MAX_PHOTOS} Fotos pro Nachricht.`);
    setPending((n) => n - 1);
  };

  return {
    photos,
    busy: pending > 0,
    error,
    add: (files) => void add(files),
    remove: (index) => {
      takenRef.current -= 1;
      setPhotos((prev) => prev.filter((_, i) => i !== index));
      setError(null);
    },
    clear: () => {
      takenRef.current = 0;
      setPhotos([]);
      setError(null);
    },
    onPaste: (e) => {
      const files = [...e.clipboardData.files].filter((f) => f.type.startsWith("image/"));
      if (files.length === 0) return;
      e.preventDefault();
      void add(files);
    },
  };
}
