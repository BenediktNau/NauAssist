import { useLayoutEffect, useRef, useState, type KeyboardEvent } from "react";
import { ArrowUp, Square } from "lucide-react";
import { PhotoButton, PhotoStrip } from "@/components/nau/PhotoAttach";
import { usePhotos } from "@/hooks/usePhotos";

interface MessageInputProps {
  onSend: (text: string, photos?: string[]) => void;
  /** Nau arbeitet: Tippen bleibt möglich, Senden wird zum Stopp-Knopf. */
  running: boolean;
  /** Etwas anderes läuft (z. B. /clear): Senden gesperrt, ohne Stopp-Knopf. */
  blocked?: boolean;
  onStop: () => void;
}

// Quick-Buttons für deterministische No-AI-Slash-Commands. Jeder Eintrag
// öffnet ein Modal im useChat-Dispatcher. /clear bleibt nur per Eingabe.
const SLASH_HINTS = ["/termin", "/verschieben", "/loeschen", "/woche", "/frei", "/regeln"];

export function MessageInput({ onSend, running, blocked = false, onStop }: MessageInputProps) {
  const disabled = running || blocked;
  const [value, setValue] = useState("");
  const photos = usePhotos();
  const textareaRef = useRef<HTMLTextAreaElement>(null);

  // Das Feld wächst mit dem Text. Die Obergrenze setzt CSS (mobil ~5, Desktop ~10 Zeilen);
  // darüber scrollt es intern.
  useLayoutEffect(() => {
    const el = textareaRef.current;
    if (!el) return;
    el.style.height = "auto";
    el.style.height = `${el.scrollHeight}px`;
  }, [value]);

  const hasContent = !photos.busy && (value.trim().length > 0 || photos.photos.length > 0);

  const submit = () => {
    const trimmed = value.trim();
    if (!hasContent || disabled) return;
    onSend(trimmed, photos.photos);
    setValue("");
    photos.clear();
  };

  const onKeyDown = (e: KeyboardEvent<HTMLTextAreaElement>) => {
    if (e.key === "Enter" && !e.shiftKey) {
      e.preventDefault();
      submit();
    }
  };

  return (
    <div>
      {/* Mobil eine wischbare Zeile, ab lg umbrechend */}
      <div className="nau-no-scrollbar -mx-1 mb-2.5 flex gap-1.5 overflow-x-auto px-1 lg:flex-wrap">
        {SLASH_HINTS.map((cmd) => (
          <button
            type="button"
            key={cmd}
            onClick={() => onSend(cmd)}
            disabled={disabled}
            className="shrink-0 cursor-pointer rounded-full border border-nau-line bg-white/[0.03] px-3 py-1.5 font-mono text-[11px] tracking-[0.06em] text-nau-fg-dim transition-colors hover:border-nau-accent hover:text-nau-accent disabled:cursor-not-allowed disabled:opacity-50"
          >
            {cmd}
          </button>
        ))}
      </div>

      <PhotoStrip draft={photos} className="mb-2.5 px-1 pt-1.5" />
      <div className="flex items-end gap-1.5 rounded-[26px] border border-nau-line bg-white/[0.04] p-1.5 transition-colors focus-within:border-nau-line-strong">
        <PhotoButton draft={photos} />
        <textarea
          ref={textareaRef}
          value={value}
          onChange={(e) => setValue(e.target.value)}
          onKeyDown={onKeyDown}
          onPaste={photos.onPaste}
          rows={1}
          aria-label="Nachricht"
          placeholder="Sag mir, was du planen willst …"
          className="max-h-[128px] min-h-[28px] flex-1 resize-none self-center overflow-y-auto lg:max-h-[248px] rounded-none bg-transparent py-1 font-sans text-base leading-snug text-nau-fg placeholder:text-nau-fg-dim focus:outline-none disabled:opacity-50"
        />
        {running ? (
          <button
            type="button"
            onClick={onStop}
            aria-label="Stoppen"
            title="Stoppen"
            className="inline-flex h-10 w-10 shrink-0 cursor-pointer items-center justify-center rounded-full border border-nau-line bg-white/[0.07] text-nau-fg transition-colors hover:border-nau-accent hover:text-nau-accent"
          >
            <Square size={14} strokeWidth={2.2} fill="currentColor" />
          </button>
        ) : (
          <button
            type="button"
            onClick={submit}
            disabled={!hasContent || blocked}
            aria-label="Senden"
            className={[
              "inline-flex h-10 w-10 shrink-0 cursor-pointer items-center justify-center rounded-full border-none transition-colors",
              hasContent && !blocked
                ? "bg-nau-accent text-nau-bg hover:bg-yellow-300"
                : "cursor-not-allowed bg-white/[0.07] text-nau-fg-dim opacity-50",
            ].join(" ")}
          >
            <ArrowUp size={18} strokeWidth={2.2} />
          </button>
        )}
      </div>
      <div className="mt-2 hidden px-2 font-mono text-[10px] tracking-mono text-nau-fg-dim lg:block">
        ↵ SENDEN · ⇧↵ ZEILENUMBRUCH · / COMMANDS
      </div>
    </div>
  );
}
