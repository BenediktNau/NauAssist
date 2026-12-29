import ReactMarkdown, { type Components } from "react-markdown";
import remarkGfm from "remark-gfm";
import type { SlotInfo } from "@/api/types";
import type { MessageBubble } from "@/hooks/useChat";
import { NewsletterCard } from "@/components/mail/NewsletterCard";
import { cn } from "@/lib/utils";
import { SlotSuggestions, formatSlot } from "./SlotCard";

interface ChatBubbleProps {
  bubble: MessageBubble;
  onPickSlot: (slot: SlotInfo) => void;
  pickDisabled: boolean;
  /** Markierung „Abgebrochen“ zeigen (aus, wenn darunter schon eine Fehlerzeile steht). */
  showIncomplete?: boolean;
}

const MARKDOWN_COMPONENTS: Components = {
  p: ({ children }) => <p className="m-0 whitespace-pre-wrap">{children}</p>,
  strong: ({ children }) => <strong className="font-semibold text-nau-fg">{children}</strong>,
  em: ({ children }) => <em className="italic">{children}</em>,
  code: ({ children }) => (
    <code className="rounded-sm bg-white/10 px-1 py-0.5 font-mono text-[0.9em]">{children}</code>
  ),
  pre: ({ children }) => (
    <pre className="my-2 overflow-x-auto rounded-lg border border-nau-line bg-white/[0.03] p-3 text-sm">
      {children}
    </pre>
  ),
  ul: ({ children }) => <ul className="my-1 list-disc pl-5">{children}</ul>,
  ol: ({ children }) => <ol className="my-1 list-decimal pl-5">{children}</ol>,
  li: ({ children }) => <li>{children}</li>,
  a: ({ children, href }) => (
    <a href={href} target="_blank" rel="noreferrer" className="text-nau-accent underline">
      {children}
    </a>
  ),
  h1: ({ children }) => <h1 className="text-lg font-semibold text-nau-fg">{children}</h1>,
  h2: ({ children }) => <h2 className="text-base font-semibold text-nau-fg">{children}</h2>,
  h3: ({ children }) => <h3 className="text-sm font-semibold text-nau-fg">{children}</h3>,
  blockquote: ({ children }) => (
    <blockquote className="border-l-2 border-white/20 pl-2 italic opacity-90">
      {children}
    </blockquote>
  ),
  hr: () => <hr className="my-2 border-nau-line" />,
  // Breite Tabellen scrollen in sich, statt den ganzen Verlauf zu verbreitern.
  table: ({ children }) => (
    <div className="my-2 overflow-x-auto [overflow-wrap:normal]">
      <table className="border-collapse text-sm">{children}</table>
    </div>
  ),
  // `style` trägt die Spaltenausrichtung aus dem Markdown (`---:`).
  th: ({ children, style }) => (
    <th style={style} className="border border-nau-line px-2 py-1 text-left font-semibold">
      {children}
    </th>
  ),
  td: ({ children, style }) => (
    <td style={style} className="border border-nau-line px-2 py-1 align-top">
      {children}
    </td>
  ),
  img: ({ src, alt, title }) => <img src={src} alt={alt} title={title} className="max-w-full" />,
};

function formatStamp(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return "--:--";
  return `${String(d.getHours()).padStart(2, "0")}:${String(d.getMinutes()).padStart(2, "0")}`;
}

export function ChatBubble({ bubble, onPickSlot, pickDisabled, showIncomplete = true }: ChatBubbleProps) {
  const isUser = bubble.role === "user";
  const stamp = formatStamp(bubble.createdAt);

  if (!isUser && bubble.streaming && bubble.content.length === 0) {
    return null;
  }

  // Leere Antwort (z. B. sofort gestoppt): nichts zeigen, wenn darunter schon die Fehlerzeile steht.
  const empty = !bubble.content && !bubble.proposals?.length && !bubble.newsletters?.length;
  if (!isUser && empty && !(bubble.incomplete && showIncomplete)) {
    return null;
  }

  if (isUser) {
    return (
      <div className="mb-6 flex justify-end">
        <div
          title={stamp}
          className="max-w-[78%] whitespace-pre-wrap [overflow-wrap:anywhere] rounded-[18px] rounded-br-md bg-white/[0.07] px-4 py-3 font-sans text-base leading-normal text-nau-fg"
        >
          {bubble.photos.length > 0 && (
            <div className={cn("flex flex-wrap gap-2", bubble.content && "mb-2.5")}>
              {bubble.photos.map((src, i) => (
                <img
                  key={i}
                  src={src}
                  alt={`Foto ${i + 1}`}
                  className={cn("rounded-xl object-cover", bubble.photos.length === 1 ? "max-h-72 max-w-full" : "h-28 w-28")}
                />
              ))}
            </div>
          )}
          {bubble.content}
        </div>
      </div>
    );
  }

  return (
    <div className={cn("mb-6", !bubble.newsletters?.length && "max-w-[88%]")}>
      <div className="mb-2 flex items-center gap-2">
        <span className="font-mono text-[11px] tracking-mono text-nau-accent">
          NAU · {stamp}
        </span>
      </div>
      <div className="font-sans text-base leading-relaxed text-nau-fg [overflow-wrap:anywhere]">
        {bubble.content ? (
          <ReactMarkdown remarkPlugins={[remarkGfm]} components={MARKDOWN_COMPONENTS}>
            {bubble.content}
          </ReactMarkdown>
        ) : null}
        {bubble.incomplete && showIncomplete && (
          <div className="mt-2 inline-block rounded-md border border-nau-danger px-2 py-0.5 font-sans text-xs text-nau-danger">
            Abgebrochen
          </div>
        )}
      </div>
      {bubble.proposals && bubble.proposals.length > 0 && (
        <div className="mt-4">
          <SlotSuggestions
            slots={bubble.proposals}
            onPick={onPickSlot}
            disabled={pickDisabled}
          />
        </div>
      )}
      {bubble.newsletters && bubble.newsletters.length > 0 && (
        <div className="mt-4">
          {/* Mit dem Ende des Laufs bekommt die Nachricht ihre Nummer und wird neu aufgebaut: erst dann auswählen. */}
          <NewsletterCard senders={bubble.newsletters} shownAt={bubble.createdAt} disabled={bubble.streaming} />
        </div>
      )}
    </div>
  );
}

// eslint-disable-next-line react-refresh/only-export-components
export { formatSlot };
