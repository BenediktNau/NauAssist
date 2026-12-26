import { useState } from "react";
import { Pencil, RotateCw, Send, X } from "lucide-react";
import type { ReplyOption } from "@/api/mail";
import { Btn, Chip, ChipRow, IconButton, NauBadge } from "@/components/nau/ui";

interface ReplyCardProps {
  reason: string | null;
  options: ReplyOption[] | undefined;
  loading: boolean;
  error: string | null;
  onEdit: (text: string) => void;
  onSend: (text: string) => void;
  onRetry: () => void;
  onDismiss: () => void;
}

/** Vorbereitete Antwort unter der Mail — ein Entwurf, der erst auf Klick des Nutzers rausgeht. */
export function ReplyCard({ reason, options, loading, error, onEdit, onSend, onRetry, onDismiss }: ReplyCardProps) {
  const [index, setIndex] = useState(0);
  const option = options?.[index] ?? options?.[0];
  return (
    <section aria-label="Vorgeschlagene Antwort" className="grid grid-cols-[minmax(0,1fr)] gap-3 rounded-2xl border border-dashed border-nau-accent/45 bg-nau-accent/[0.05] p-4">
      <div className="flex items-center gap-2.5">
        <NauBadge />
        <h2 className="min-w-0 flex-1 text-[15px] font-semibold">Vorgeschlagene Antwort</h2>
        <IconButton icon={X} size={17} label="Braucht keine Antwort" className="-my-1 lg:h-[34px] lg:w-[34px]" onClick={onDismiss} />
      </div>
      {reason && <p className="text-sm text-[#c9c9c4]">{reason}</p>}
      {loading && (
        <p role="status" className="flex items-center gap-2.5 text-sm text-nau-fg-dim">
          <span className="nau-pulse-dot" /> Nau schreibt einen Vorschlag …
        </p>
      )}
      {error && !loading && (
        <div className="flex flex-wrap items-center gap-3 text-sm text-nau-fg-dim">
          <span className="min-w-0">{error}</span>
          <Chip onClick={onRetry}>
            <RotateCw size={14} /> Erneut versuchen
          </Chip>
        </div>
      )}
      {option && (
        <>
          {options!.length > 1 && (
            <ChipRow>
              {options!.map((o, i) => (
                <Chip key={o.label + i} active={o === option} onClick={() => setIndex(i)}>
                  {o.label}
                </Chip>
              ))}
            </ChipRow>
          )}
          <button
            type="button"
            title="Zum Bearbeiten anklicken"
            onClick={() => window.getSelection()?.toString() === "" && onEdit(option.text)}
            className="cursor-text select-text whitespace-pre-wrap rounded-none text-left text-[15px] leading-relaxed text-[#bdbdb8] hover:text-nau-fg"
          >
            {option.text}
          </button>
          <div className="flex flex-wrap gap-2">
            <Btn variant="primary" icon={Pencil} onClick={() => onEdit(option.text)}>
              Bearbeiten
            </Btn>
            <Btn icon={Send} onClick={() => onSend(option.text)}>
              Direkt senden
            </Btn>
          </div>
        </>
      )}
    </section>
  );
}
