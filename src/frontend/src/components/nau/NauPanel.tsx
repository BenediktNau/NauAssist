import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { ArrowUp, Eye, EyeOff, Square, X } from "lucide-react";
import type { SlotInfo } from "@/api/types";
import { ChatBubble } from "@/components/ChatBubble";
import { ClearDivider } from "@/components/ClearDivider";
import { formatSlot } from "@/components/SlotCard";
import { useSetupStatusQuery } from "@/hooks/queries";
import { useIsMobile } from "@/hooks/useIsMobile";
import { usePhotos } from "@/hooks/usePhotos";
import { useVisualViewport } from "@/hooks/useVisualViewport";
import { useChatContext } from "@/lib/chatContext";
import { useBackLayer } from "@/lib/historyLayers";
import { useNau } from "@/lib/nauContext";
import { cn } from "@/lib/utils";
import { Chip, ChipRow, IconButton, NauBadge } from "./ui";
import { PhotoButton, PhotoStrip } from "./PhotoAttach";
import { WorkingStatus } from "./WorkingStatus";

interface NauPanelProps {
  onSetup: () => void;
}

/**
 * Schnellchat: Seitenspalte am Desktop, Blatt von unten am Handy. Es ist derselbe Chat wie auf der
 * Chat-Seite, zeigt aber nur, was seit dem Öffnen dazukam.
 */
export function NauPanel({ onSetup }: NauPanelProps) {
  const isMobile = useIsMobile();
  const { view, getView, setOpen } = useNau();
  const { bubbles, activity, failure, error, sending, send, stop, retry } = useChatContext();
  const llmMissing = useSetupStatusQuery().data?.llmConfigured === false;
  const [text, setText] = useState("");
  const photos = usePhotos();
  const [sees, setSees] = useState(true);
  const [big, setBig] = useState(false);
  const [from, setFrom] = useState(bubbles.length);
  const viewport = useVisualViewport(isMobile);
  const talkRef = useRef<HTMLDivElement | null>(null);
  const inputRef = useRef<HTMLTextAreaElement | null>(null);

  useBackLayer(isMobile, () => setOpen(false));

  // Nach /clear oder dem Tageswechsel ist der Verlauf kürzer als beim Öffnen.
  const shown = bubbles.slice(Math.min(from, bubbles.length));

  useEffect(() => {
    talkRef.current?.scrollTo({ top: talkRef.current.scrollHeight });
  }, [bubbles, activity?.phase, failure]);

  useLayoutEffect(() => {
    const el = inputRef.current;
    if (!el) return;
    el.style.height = "auto";
    el.style.height = `${el.scrollHeight}px`;
  }, [text]);

  const ask = (message: string, attached: string[] = []) => {
    const t = message.trim();
    if ((!t && attached.length === 0) || sending) return;
    send(t, sees ? getView() : null, attached);
    setText("");
  };
  const canSubmit = !photos.busy && (text.trim().length > 0 || photos.photos.length > 0);
  const submit = () => {
    if (!canSubmit || sending) return;
    ask(text, photos.photos);
    photos.clear();
  };

  const active = sees && view !== null;
  const chips = active ? view.chips : ["Was ist heute wichtig?", "Was wartet auf Antwort?"];

  return (
    <aside
      aria-label="Schnellchat"
      data-no-swipe
      style={
        isMobile
          ? { bottom: viewport.bottom, height: big || viewport.bottom > 0 ? viewport.height * 0.92 : viewport.height * 0.58 }
          : undefined
      }
      className={cn(
        "flex flex-col bg-nau-bg-alt font-sans text-nau-fg",
        isMobile
          ? "fixed inset-x-0 z-[55] rounded-t-3xl border-t border-nau-line-strong shadow-[0_-20px_60px_#000] transition-[height] duration-200 motion-safe:animate-nau-mech-open"
          : "h-full w-[352px] shrink-0 border-l border-nau-line pt-[var(--nau-header-h)]",
      )}
    >
      {isMobile && (
        <button type="button" aria-label="Größe ändern" onClick={() => setBig((b) => !b)} className="h-6 w-full shrink-0">
          <span className="mx-auto block h-1 w-10 rounded-full bg-white/20" />
        </button>
      )}
      <div className="flex items-center gap-2 pb-2.5 pl-3.5 pr-2 lg:pt-3">
        <NauBadge />
        <b className="flex-1 font-semibold">Nau</b>
        {shown.length > 0 && !sending && (
          <button
            type="button"
            onClick={() => setFrom(bubbles.length)}
            className="min-h-9 cursor-pointer px-2 text-[13px] text-nau-fg-dim hover:text-nau-fg"
          >
            Ausblenden
          </button>
        )}
        <IconButton icon={X} label="Schnellchat schließen" onClick={() => setOpen(false)} />
      </div>

      <div
        className={cn(
          "mx-3.5 flex items-center gap-2.5 rounded-xl px-3 py-2 text-[13px]",
          active ? "bg-nau-accent/[0.13] text-[#f0e2a0]" : "bg-white/[0.05] text-nau-fg-dim",
        )}
      >
        {active ? <Eye size={17} className="shrink-0 text-nau-accent" /> : <EyeOff size={17} className="shrink-0" />}
        <span className="min-w-0 flex-1 truncate" title={active ? view.label : undefined}>
          {active ? `Sieht ${view.label}` : "Sieht gerade nichts"}
        </span>
        <button type="button" onClick={() => setSees((s) => !s)} className="min-h-7 cursor-pointer font-semibold">
          {sees ? "Aus" : "An"}
        </button>
      </div>

      <div ref={talkRef} className="min-h-0 flex-1 overflow-y-auto overscroll-contain px-3.5 py-4 [&_.mb-6]:mb-4 [&_.text-base]:text-[15px]">
        {shown.length === 0 && !sending && (
          <p className="text-sm text-nau-fg-dim">
            Frag etwas zu dem, was du gerade offen hast. Nau kennt die Mail, deinen Entwurf und deinen Kalender.
          </p>
        )}
        {shown.map((b, i) =>
          b.kind === "clear-marker" ? (
            <ClearDivider key={b.id} createdAt={b.createdAt} />
          ) : (
            <ChatBubble
              key={b.id}
              bubble={b}
              pickDisabled={sending}
              onPickSlot={(slot: SlotInfo) => ask(`Ich nehme den Slot ${formatSlot(slot)}.`)}
              showIncomplete={!(failure && i === shown.length - 1)}
            />
          ),
        )}
        {sending && activity && <WorkingStatus activity={activity} />}
        {!sending && failure && (shown.length > 0 || failure.kind === "not_delivered") && (
          <div role="alert" className="flex flex-wrap items-center gap-3 text-sm text-nau-danger">
            {failure.message}
            {failure.retryText !== null && <Chip onClick={retry}>Erneut senden</Chip>}
          </div>
        )}
        {error && <p className="text-sm text-nau-danger">{error}</p>}
      </div>

      {llmMissing ? (
        <div className="flex items-center gap-3 px-3.5 pb-4 text-sm">
          <span className="flex-1">Nau braucht zuerst ein Sprachmodell.</span>
          <Chip active onClick={onSetup}>
            Einrichten
          </Chip>
        </div>
      ) : (
        <>
          <ChipRow className="px-3.5">
            {chips.map((c) => (
              <Chip key={c} disabled={sending} onClick={() => ask(c)}>
                {c}
              </Chip>
            ))}
          </ChipRow>
          <PhotoStrip draft={photos} className="mx-3.5 mt-3" />
          <div
            className={cn(
              "mx-3.5 mt-2 flex items-end gap-1.5 rounded-[26px] border border-nau-line bg-white/[0.04] p-[5px] focus-within:border-nau-line-strong lg:mb-3.5",
              viewport.bottom > 0 ? "mb-2" : "mb-[calc(0.875rem+env(safe-area-inset-bottom))]",
            )}
          >
            <PhotoButton draft={photos} className="h-[38px] w-[38px]" />
            <textarea
              ref={inputRef}
              rows={1}
              value={text}
              autoFocus={!isMobile}
              onChange={(e) => setText(e.target.value)}
              onKeyDown={(e) => {
                if (e.key !== "Enter" || e.shiftKey) return;
                e.preventDefault();
                submit();
              }}
              onPaste={photos.onPaste}
              aria-label="Frage an Nau"
              placeholder={active ? view.placeholder : "Frag Nau"}
              className="max-h-32 min-h-9 min-w-0 flex-1 resize-none rounded-none bg-transparent py-2 text-base leading-5 placeholder:text-nau-fg-dim focus:outline-none lg:text-sm"
            />
            {sending ? (
              <button
                type="button"
                onClick={stop}
                aria-label="Stoppen"
                className="grid h-[38px] w-[38px] shrink-0 cursor-pointer place-items-center rounded-full border border-nau-line bg-white/[0.07]"
              >
                <Square size={13} fill="currentColor" />
              </button>
            ) : (
              <button
                type="button"
                onClick={submit}
                disabled={!canSubmit}
                aria-label="Senden"
                className="grid h-[38px] w-[38px] shrink-0 cursor-pointer place-items-center rounded-full bg-nau-accent text-nau-bg disabled:cursor-default disabled:opacity-40"
              >
                <ArrowUp size={18} strokeWidth={2.2} />
              </button>
            )}
          </div>
        </>
      )}
    </aside>
  );
}
