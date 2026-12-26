import { useEffect, useRef, type RefObject } from "react";
import { useDraggable } from "@dnd-kit/core";
import {
  Archive, Check, ChevronDown, Clock, FilePen, FolderInput, Inbox, Mail, MailOpen, Paperclip, Reply, Search, Sparkles, Star, Trash2, TriangleAlert, X,
} from "lucide-react";
import type { MailAccount, MailDraft, MailItem } from "@/api/mail";
import { MailListSkeleton } from "@/components/nau/Skeleton";
import { Btn, Chip, ChipRow, IconButton } from "@/components/nau/ui";
import { useReveal } from "@/hooks/useReveal";
import type { FolderSelection } from "@/lib/mailContext";
import { initials, mailKey, senderName, shortDate } from "@/lib/mailText";
import { cn } from "@/lib/utils";

export type MailFilter = "all" | "unread" | "flagged";

const FILTERS: { id: MailFilter; label: string }[] = [
  { id: "all", label: "Alle" },
  { id: "unread", label: "Ungelesen" },
  { id: "flagged", label: "Markiert" },
];

interface MailListProps {
  folder: FolderSelection;
  items: MailItem[];
  drafts: MailDraft[];
  accounts: MailAccount[];
  showAccount: boolean;
  openKey: string | null;
  selected: Set<string>;
  search: string;
  searchRef: RefObject<HTMLInputElement | null>;
  filter: MailFilter;
  loading: boolean;
  hasMore: boolean;
  loadingMore: boolean;
  errors: string[];
  mobile: boolean;
  onOpenFolders: () => void;
  onSearch: (q: string) => void;
  onFilter: (f: MailFilter) => void;
  onOpen: (m: MailItem) => void;
  onOpenDraft: (d: MailDraft) => void;
  onToggle: (m: MailItem) => void;
  onClearSelection: () => void;
  onArchive: (items: MailItem[]) => void;
  onTrash: (items: MailItem[]) => void;
  onMove: (items: MailItem[], anchor: DOMRect) => void;
  onToggleRead: (items: MailItem[]) => void;
  onLoadMore: () => void;
  onRetry: () => void;
}

export function MailList({ searchRef, ...p }: MailListProps) {
  const selected = p.items.filter((m) => p.selected.has(mailKey(m)));
  const waiting = p.folder.kind === "waiting";
  const empty = p.items.length === 0 && p.drafts.length === 0;
  const reveal = useReveal(p.loading);

  // Weitere Mails laden, sobald das Listenende in Sicht kommt.
  const endRef = useRef<HTMLDivElement | null>(null);
  const loadMore = useRef(p.onLoadMore);
  useEffect(() => {
    loadMore.current = p.onLoadMore;
  });
  useEffect(() => {
    const el = endRef.current;
    if (!el || !p.hasMore) return;
    const io = new IntersectionObserver((e) => e[0].isIntersecting && loadMore.current(), { rootMargin: "400px" });
    io.observe(el);
    return () => io.disconnect();
  }, [p.hasMore, p.items.length]);

  const selectionBar = selected.length > 0 && (
    <div className={cn("flex items-center gap-0.5 bg-[#1d1a0c]", p.mobile ? "rounded-xl pl-1" : "border-b border-nau-line px-2 py-1.5")}>
      <b className="min-w-0 flex-1 truncate px-2 text-sm">{selected.length} ausgewählt</b>
      <IconButton icon={Archive} label="Archivieren" onClick={() => p.onArchive(selected)} />
      <IconButton icon={Trash2} label="Löschen" onClick={() => p.onTrash(selected)} />
      <IconButton icon={FolderInput} label="Verschieben" onClick={(e) => p.onMove(selected, e.currentTarget.getBoundingClientRect())} />
      <IconButton
        icon={selected.some((m) => !m.seen) ? MailOpen : Mail}
        label={selected.some((m) => !m.seen) ? "Als gelesen markieren" : "Als ungelesen markieren"}
        onClick={() => p.onToggleRead(selected)}
      />
      <IconButton icon={X} label="Auswahl aufheben" onClick={p.onClearSelection} />
    </div>
  );

  return (
    <div className="flex h-full min-h-0 flex-col font-sans">
      <div className="grid gap-2.5 border-b border-nau-line px-3.5 pb-2.5 pt-2.5 lg:pt-3.5">
        {/* Am Handy ersetzt die Auswahl den Titel: So springt die Liste nicht unter dem Finger. */}
        {p.mobile ? selectionBar || (
          <button
            type="button"
            onClick={p.onOpenFolders}
            aria-label={`Ordner wechseln, aktuell ${p.folder.label}`}
            className="flex min-h-11 cursor-pointer items-center gap-1.5 text-left"
          >
            <h1 className="truncate text-[19px] font-semibold">{p.search ? "Suche" : p.folder.label}</h1>
            <ChevronDown size={18} className="shrink-0 text-nau-fg-dim" />
          </button>
        ) : (
          <h1 className="truncate text-lg font-semibold">{p.search ? `Suche in ${p.folder.label}` : p.folder.label}</h1>
        )}
        {!waiting && (
          <>
            <label className="flex h-11 items-center gap-2 rounded-xl border border-transparent bg-white/[0.05] px-3 text-nau-fg-dim focus-within:border-nau-line-strong lg:h-10">
              <Search size={17} className="shrink-0" />
              <input
                ref={searchRef}
                type="search"
                value={p.search}
                onChange={(e) => p.onSearch(e.target.value)}
                placeholder="Mails durchsuchen"
                aria-label="Mails durchsuchen"
                className="min-w-0 flex-1 rounded-none bg-transparent text-base text-nau-fg placeholder:text-nau-fg-dim focus:outline-none lg:text-sm"
              />
            </label>
            <ChipRow>
              {FILTERS.map((f) => (
                <Chip key={f.id} active={p.filter === f.id} onClick={() => p.onFilter(f.id)}>
                  {f.label}
                </Chip>
              ))}
            </ChipRow>
          </>
        )}
      </div>

      {!p.mobile && selectionBar}

      <div
        className={cn(
          "min-h-0 flex-1 overflow-y-auto overscroll-contain pb-[calc(var(--nau-tabbar-space)+5rem)] lg:pb-0",
          reveal && "nau-reveal",
        )}
      >
        {p.errors.map((e) => (
          <div key={e} className="flex items-start gap-2.5 border-b border-nau-line px-4 py-3 text-[13px] text-nau-danger">
            <TriangleAlert size={16} className="mt-0.5 shrink-0" />
            <span className="min-w-0 flex-1 [overflow-wrap:anywhere]">{e}</span>
            <button type="button" onClick={p.onRetry} className="cursor-pointer underline underline-offset-[3px]">
              Erneut
            </button>
          </div>
        ))}
        {p.drafts.map((d) => (
          <DraftRow key={d.id} draft={d} account={p.showAccount ? p.accounts.find((a) => a.id === d.content.accountId) : undefined} onOpen={() => p.onOpenDraft(d)} />
        ))}
        {p.items.map((m) => (
          <MailRow
            key={mailKey(m)}
            mail={m}
            account={p.showAccount ? p.accounts.find((a) => a.id === m.accountId) : undefined}
            outgoing={p.folder.kind === "sent" || p.folder.kind === "drafts"}
            active={!p.mobile && p.openKey === mailKey(m)}
            checked={p.selected.has(mailKey(m))}
            mobile={p.mobile}
            selecting={p.mobile && selected.length > 0}
            onOpen={() => p.onOpen(m)}
            onToggle={() => p.onToggle(m)}
            onArchive={() => p.onArchive([m])}
            onTrash={() => p.onTrash([m])}
          />
        ))}
        {p.loading && empty && <MailListSkeleton />}
        {!p.loading && empty && p.errors.length === 0 && (
          <div className="px-6 py-14 text-center text-sm text-nau-fg-dim">
            {waiting ? <Sparkles size={30} className="mx-auto mb-3" /> : <Inbox size={30} className="mx-auto mb-3" />}
            {p.search
              ? "Keine Mail gefunden."
              : waiting
                ? "Alles beantwortet. Neue Vorschläge erscheinen hier."
                : p.filter !== "all"
                  ? "Keine passende Mail in diesem Ordner."
                  : "Hier liegt gerade nichts."}
          </div>
        )}
        {p.hasMore && (
          <div ref={endRef} className="flex justify-center py-5">
            <Btn variant="quiet" disabled={p.loadingMore} onClick={p.onLoadMore}>
              {p.loadingMore ? "Lade …" : "Ältere Mails"}
            </Btn>
          </div>
        )}
      </div>
    </div>
  );
}

function DraftRow({ draft, account, onOpen }: { draft: MailDraft; account?: MailAccount; onOpen: () => void }) {
  const scheduled = draft.status === "scheduled" || draft.status === "sending";
  return (
    <button
      type="button"
      onClick={onOpen}
      disabled={draft.status === "sending"}
      className="grid w-full cursor-pointer grid-cols-[36px_minmax(0,1fr)] gap-3 rounded-none border-b border-white/[0.06] px-4 py-3 text-left hover:bg-[#121213] lg:px-3.5"
    >
      <span className="grid h-9 w-9 place-items-center rounded-[11px] bg-[#2a2a2d] text-nau-fg-dim">
        {scheduled ? <Clock size={17} /> : <FilePen size={17} />}
      </span>
      <span className="min-w-0">
        <span className="flex items-center gap-2">
          <span className="min-w-0 flex-1 truncate text-[15px] text-[#d6d6d2] lg:text-sm">An: {draft.content.to || "ohne Empfänger"}</span>
          {account && <span className="h-2 w-2 shrink-0 rounded-full" style={{ background: account.color }} title={account.name} />}
          <span className="shrink-0 text-[13px] text-nau-fg-dim">{shortDate(draft.updatedAt)}</span>
        </span>
        <span className="block truncate text-[15px] text-[#c4c4c0] lg:text-sm">{draft.content.subject || "(ohne Betreff)"}</span>
        <span className="block truncate text-[13px] text-nau-fg-dim">{draft.text || "Noch leer"}</span>
        {draft.status === "failed" && <span className="block truncate text-[13px] text-nau-danger">Nicht gesendet: {draft.error}</span>}
        {scheduled && draft.sendAt && (
          <span className="text-[13px] text-nau-accent">
            {draft.status === "sending" ? "Wird gesendet …" : `Geplant: ${new Date(draft.sendAt).toLocaleString("de-DE", { dateStyle: "medium", timeStyle: "short" })}`}
          </span>
        )}
      </span>
    </button>
  );
}

interface MailRowProps {
  mail: MailItem;
  account?: MailAccount;
  outgoing: boolean;
  active: boolean;
  checked: boolean;
  mobile: boolean;
  /** Handy, schon etwas ausgewählt: Antippen wählt weiter aus, statt zu öffnen. */
  selecting: boolean;
  onOpen: () => void;
  onToggle: () => void;
  onArchive: () => void;
  onTrash: () => void;
}

const LONG_PRESS_MS = 450;

function MailRow({ mail: m, account, outgoing, active, checked, mobile, selecting, onOpen, onToggle, onArchive, onTrash }: MailRowProps) {
  const { setNodeRef, listeners, isDragging } = useDraggable({ id: mailKey(m), data: { mail: m }, disabled: mobile });
  const row = useRef<HTMLDivElement | null>(null);
  useLongPress(row, mobile, onToggle);
  const name = outgoing ? `An: ${m.toAddresses || "ohne Empfänger"}` : senderName(m);

  return (
    <div ref={row} className={cn("group relative overflow-hidden border-b border-white/[0.06]", isDragging && "opacity-40")}>
      <div
        ref={setNodeRef}
        {...(mobile ? {} : listeners)}
        role="button"
        tabIndex={0}
        aria-label={`${m.seen ? "" : "Ungelesen: "}${name}, ${m.subject || "ohne Betreff"}`}
        aria-current={active ? "true" : undefined}
        onClick={selecting ? onToggle : onOpen}
        onKeyDown={(e) => e.key === "Enter" && e.target === e.currentTarget && onOpen()}
        className={cn(
          "relative grid cursor-pointer touch-pan-y select-none [-webkit-touch-callout:none] grid-cols-[36px_minmax(0,1fr)] gap-3 bg-nau-bg px-4 py-[13px] outline-none focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-nau-accent lg:px-3.5 lg:py-3",
          checked ? "bg-[#1d1a0c]" : active ? "bg-[#1c1c1e]" : "lg:hover:bg-[#121213]",
        )}
      >
        <button
          type="button"
          onClick={(e) => {
            e.stopPropagation();
            onToggle();
          }}
          aria-label={checked ? "Auswahl aufheben" : `${name} auswählen`}
          aria-pressed={checked}
          className={cn(
            "grid h-9 w-9 cursor-pointer place-items-center rounded-[11px] text-[13px] font-semibold",
            checked ? "bg-nau-accent text-nau-bg" : "bg-[#2a2a2d] text-[#e6e6e2] hover:bg-white/20",
          )}
        >
          {checked ? <Check size={18} /> : initials(outgoing ? m.toAddresses : senderName(m))}
        </button>
        <div className="min-w-0">
          <div className="flex items-center gap-2">
            <span className={cn("min-w-0 flex-1 truncate text-[15px] lg:text-sm", m.seen ? "text-[#d6d6d2]" : "font-semibold text-nau-fg")}>{name}</span>
            {m.hasAttachments && <Paperclip size={14} className="shrink-0 text-nau-fg-dim" aria-label="Mit Anhang" />}
            {m.flagged && <Star size={14} fill="currentColor" className="shrink-0 text-nau-accent" aria-label="Markiert" />}
            {account && <span className="h-2 w-2 shrink-0 rounded-full" style={{ background: account.color }} title={account.name} />}
            <time className={cn("shrink-0 text-[13px]", m.seen ? "text-nau-fg-dim" : "text-nau-accent")}>{shortDate(m.receivedAt)}</time>
          </div>
          <div className={cn("truncate text-[15px] lg:text-sm", m.seen ? "text-[#c4c4c0]" : "font-semibold text-nau-fg")}>{m.subject || "(ohne Betreff)"}</div>
          <div className="truncate text-[13px] text-nau-fg-dim">{m.snippet || "\u00a0"}</div>
          {m.needsReply ? (
            <span className="mt-0.5 inline-flex items-center gap-1.5 text-[13px] text-nau-accent">
              <Sparkles size={14} /> Wartet auf Antwort
            </span>
          ) : m.answered ? (
            <span className="mt-0.5 inline-flex items-center gap-1.5 text-[13px] text-nau-fg-dim">
              <Reply size={14} /> Beantwortet
            </span>
          ) : null}
        </div>
        {!mobile && (
          <div className="absolute right-2 top-1.5 hidden rounded-[10px] border border-nau-line bg-[#1c1c1e] group-hover:flex">
            <IconButton icon={Archive} size={16} label="Archivieren" className="lg:h-8 lg:w-[34px]" onClick={(e) => { e.stopPropagation(); onArchive(); }} />
            <IconButton icon={Trash2} size={16} label="Löschen" className="lg:h-8 lg:w-[34px]" onClick={(e) => { e.stopPropagation(); onTrash(); }} />
          </div>
        )}
      </div>
    </div>
  );
}

/** Langes Drücken wählt aus; Bewegen (Scrollen, Bereich wechseln) bricht ab. Der Klick danach zählt nicht. */
function useLongPress(row: RefObject<HTMLElement | null>, enabled: boolean, onPress: () => void) {
  const action = useRef(onPress);
  useEffect(() => {
    action.current = onPress;
  });

  useEffect(() => {
    const el = row.current;
    if (!el || !enabled) return;
    let timer = 0;
    let start = { x: 0, y: 0 };
    let pressed = false;
    const ctrl = new AbortController();
    const { signal } = ctrl;
    const cancel = () => window.clearTimeout(timer);

    el.addEventListener("touchstart", (e) => {
      cancel();
      pressed = false;
      if (e.touches.length !== 1) return;
      start = { x: e.touches[0].clientX, y: e.touches[0].clientY };
      timer = window.setTimeout(() => {
        pressed = true;
        navigator.vibrate?.(10);
        action.current();
      }, LONG_PRESS_MS);
    }, { signal, passive: true });
    el.addEventListener("touchmove", (e) => {
      const t = e.touches[0];
      if (Math.hypot(t.clientX - start.x, t.clientY - start.y) > 10) cancel();
    }, { signal, passive: true });
    el.addEventListener("touchend", (e) => {
      cancel();
      if (pressed) e.preventDefault(); // Sonst öffnet das Loslassen die Mail.
    }, { signal });
    el.addEventListener("touchcancel", cancel, { signal });
    // Android meldet langes Drücken auch als Kontextmenü.
    el.addEventListener("contextmenu", (e) => e.preventDefault(), { signal });
    return () => {
      cancel();
      ctrl.abort();
    };
  }, [row, enabled]);
}
