import { useEffect, useRef, useState } from "react";
import { Camera, Image as ImageIcon, ImagePlus, X } from "lucide-react";
import { useIsMobile } from "@/hooks/useIsMobile";
import type { PhotoDraft } from "@/hooks/usePhotos";
import { MAX_PHOTOS } from "@/lib/photos";
import { cn } from "@/lib/utils";

/** Knopf neben dem Textfeld: am Handy mit Auswahl Kamera/Mediathek, am PC direkt die Dateiauswahl. */
export function PhotoButton({ draft, className }: { draft: PhotoDraft; className?: string }) {
  const isMobile = useIsMobile();
  const [open, setOpen] = useState(false);
  const rootRef = useRef<HTMLDivElement | null>(null);
  const galleryRef = useRef<HTMLInputElement | null>(null);
  const cameraRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    if (!open) return;
    const close = (e: Event) => {
      if (e instanceof KeyboardEvent ? e.key === "Escape" : !rootRef.current?.contains(e.target as Node)) setOpen(false);
    };
    document.addEventListener("pointerdown", close);
    document.addEventListener("keydown", close);
    return () => {
      document.removeEventListener("pointerdown", close);
      document.removeEventListener("keydown", close);
    };
  }, [open]);

  const pick = (input: HTMLInputElement | null) => {
    setOpen(false);
    input?.click();
  };
  const input = (ref: typeof galleryRef, camera: boolean) => (
    <input
      ref={ref}
      type="file"
      accept="image/*"
      multiple={!camera}
      capture={camera ? "environment" : undefined}
      hidden
      onChange={(e) => {
        draft.add([...(e.target.files ?? [])]);
        e.target.value = ""; // Dasselbe Foto soll sich erneut wählen lassen.
      }}
    />
  );
  const item =
    "flex min-h-12 w-full cursor-pointer items-center gap-3 rounded-xl px-3.5 text-left font-sans text-[15px] text-nau-fg hover:bg-white/[0.06]";

  return (
    <div ref={rootRef} className="relative shrink-0">
      <button
        type="button"
        onClick={() => (isMobile ? setOpen((o) => !o) : pick(galleryRef.current))}
        disabled={draft.busy || draft.photos.length >= MAX_PHOTOS}
        aria-label="Foto anhängen"
        title="Foto anhängen"
        aria-expanded={isMobile ? open : undefined}
        className={cn(
          "grid h-10 w-10 cursor-pointer place-items-center rounded-full text-nau-fg-dim transition-colors hover:text-nau-accent disabled:cursor-default disabled:opacity-40",
          className,
        )}
      >
        <ImagePlus size={20} strokeWidth={1.8} />
      </button>
      {open && (
        <div className="absolute bottom-full left-0 z-10 mb-2 w-52 rounded-2xl border border-nau-line-strong bg-nau-bg-alt p-1.5 shadow-[0_10px_36px_rgba(0,0,0,0.6)]">
          <button type="button" className={item} onClick={() => pick(cameraRef.current)}>
            <Camera size={18} className="text-nau-accent" /> Foto aufnehmen
          </button>
          <button type="button" className={item} onClick={() => pick(galleryRef.current)}>
            <ImageIcon size={18} className="text-nau-accent" /> Foto auswählen
          </button>
        </div>
      )}
      {input(galleryRef, false)}
      {input(cameraRef, true)}
    </div>
  );
}

/** Vorschau der angehängten Fotos über dem Textfeld. */
export function PhotoStrip({ draft, className }: { draft: PhotoDraft; className?: string }) {
  if (draft.photos.length === 0 && !draft.busy && !draft.error) return null;
  return (
    <div className={className}>
      <div className="flex flex-wrap items-center gap-2.5">
        {draft.photos.map((src, i) => (
          <div key={src.slice(-40) + i} className="relative">
            <img src={src} alt={`Foto ${i + 1}`} className="h-16 w-16 rounded-xl border border-nau-line object-cover" />
            <button
              type="button"
              onClick={() => draft.remove(i)}
              aria-label={`Foto ${i + 1} entfernen`}
              className="absolute -right-2.5 -top-2.5 grid h-9 w-9 cursor-pointer place-items-center"
            >
              <span className="grid h-6 w-6 place-items-center rounded-full border border-nau-line-strong bg-nau-bg text-nau-fg">
                <X size={13} />
              </span>
            </button>
          </div>
        ))}
        {draft.busy && <span className="font-sans text-sm text-nau-fg-dim">Foto wird vorbereitet …</span>}
      </div>
      {draft.error && (
        <p role="alert" className="mt-1.5 font-sans text-sm text-nau-danger">
          {draft.error}
        </p>
      )}
    </div>
  );
}
