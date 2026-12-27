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
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const busyRef = useRef(false);

  const add = async (files: Iterable<File>) => {
    const chosen = [...files];
    if (chosen.length === 0 || busyRef.current) return;
    const free = MAX_PHOTOS - photos.length;
    busyRef.current = true;
    setBusy(true);
    const results = await Promise.allSettled(chosen.slice(0, free).map(preparePhoto));
    const ready = results.flatMap((r) => (r.status === "fulfilled" ? [r.value] : []));
    setPhotos((prev) => [...prev, ...ready].slice(0, MAX_PHOTOS));
    setError(
      ready.length < results.length
        ? "Ein Foto ließ sich nicht öffnen. Versuch es als JPG oder PNG."
        : chosen.length > free
          ? `Höchstens ${MAX_PHOTOS} Fotos pro Nachricht.`
          : null,
    );
    busyRef.current = false;
    setBusy(false);
  };

  return {
    photos,
    busy,
    error,
    add: (files) => void add(files),
    remove: (index) => {
      setPhotos((prev) => prev.filter((_, i) => i !== index));
      setError(null);
    },
    clear: () => {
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
