import { useCallback, useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { DndContext, DragOverlay, PointerSensor, pointerWithin, useSensor, useSensors, type DragEndEvent } from "@dnd-kit/core";
import { useQuery } from "@tanstack/react-query";
import { Archive, Folder, Inbox, Mail, ShieldAlert, SquarePen, Trash2 } from "lucide-react";
import { getMail, unscheduleDraft, type ChatView, type MailDraft, type MailItem } from "@/api/mail";
import { listSuggestions, type SuggestionDto } from "@/api/suggestions";
import { FolderPane } from "@/components/mail/FolderPane";
import { MailList, type MailFilter } from "@/components/mail/MailList";
import { MailReader } from "@/components/mail/MailReader";
import { RulesView } from "@/components/mail/RulesView";
import { MailSkeleton } from "@/components/nau/Skeleton";
import { Btn, Menu } from "@/components/nau/ui";
import { queryKeys } from "@/hooks/queries";
import {
  neighbour, useDrafts, useFullMail, useMailAccounts, useMailActions, useMailAssistant, useMailFolders, useMessages, useWaiting,
} from "@/hooks/useMail";
import { useIsMobile } from "@/hooks/useIsMobile";
import { useBackLayer } from "@/lib/historyLayers";
import { useMailState } from "@/lib/mailContext";
import { emptyContent, itemRef, mailKey, sameMail, senderName, splitQuote, textToHtml } from "@/lib/mailText";
import { useNau, useNauView } from "@/lib/nauContext";
import { dialogVisible, usePageActive } from "@/lib/pageActive";
import { errorText, useToast } from "@/lib/toastContext";
import { cn } from "@/lib/utils";

interface MailPageProps {
  onOpenSettings: () => void;
  onShowInCalendar: (s: SuggestionDto) => void;
}

export function MailPage({ onOpenSettings, onShowInCalendar }: MailPageProps) {
  const mobile = useIsMobile();
  const { accounts, isPending, error } = useMailAccounts();
  if (isPending) return <MailSkeleton mobile={mobile} />;
  if (error || accounts.length === 0) {
    return (
      <div className="grid h-full place-content-center justify-items-center gap-4 px-8 text-center font-sans">
        <Mail size={36} className="text-nau-fg-dim" />
        <h1 className="text-lg font-semibold">{error ? "Postfächer nicht erreichbar" : "Noch kein Postfach"}</h1>
        <p className="max-w-[340px] text-sm text-nau-fg-dim">
          {error ? error.message : "Füg dein Mail-Konto hinzu, dann liest, schreibst und sortierst du deine Mails hier."}
        </p>
        {!error && (
          <Btn variant="primary" onClick={onOpenSettings}>
            Postfach hinzufügen
          </Btn>
        )}
      </div>
    );
  }
  return <MailClient onOpenSettings={onOpenSettings} onShowInCalendar={onShowInCalendar} />;
}

const NO_ITEMS: MailItem[] = [];

function MailClient({ onOpenSettings, onShowInCalendar }: MailPageProps) {
  const mobile = useIsMobile();
  const toast = useToast();
  const nau = useNau();
  const active = usePageActive();
  const state = useMailState();
  const { folder, openMail, setOpenMail, composer, openComposer } = state;
  const { accounts } = useMailAccounts();
  // Ein gelöschtes oder abgeschaltetes Postfach darf die Ansicht nicht leer lassen.
  const scope = accounts.some((a) => a.id === state.scope) ? state.scope : null;
  const assistant = useMailAssistant();
  const actions = useMailActions();

  const [filter, setFilter] = useState<MailFilter>("all");
  const [search, setSearch] = useState("");
  const [query, setQuery] = useState("");
  const [selected, setSelected] = useState<Set<string>>(() => new Set());
  /** Auswahl über „Auswählen“ begonnen: bleibt an, auch wenn gerade nichts angehakt ist. */
  const [picking, setPicking] = useState(false);
  const [foldersOpen, setFoldersOpen] = useState(false);
  const [moveMenu, setMoveMenu] = useState<{ items: MailItem[]; anchor: DOMRect } | null>(null);
  const [dragging, setDragging] = useState<MailItem[] | null>(null);
  const searchRef = useRef<HTMLInputElement | null>(null);

  useEffect(() => {
    const id = window.setTimeout(() => setQuery(search.trim()), 350);
    return () => window.clearTimeout(id);
  }, [search]);

  // Neuer Ordner oder anderes Postfach: Auswahl und Filter gehören zur alten Liste.
  const place = `${scope}|${folder.accountId}|${folder.path}`;
  const [lastPlace, setLastPlace] = useState(place);
  if (place !== lastPlace) {
    setLastPlace(place);
    setSelected(new Set());
    setPicking(false);
    setFilter("all");
  }

  const waitingView = folder.kind === "waiting";
  const rulesView = folder.kind === "rules";
  const folders = useMailFolders(true);
  const waiting = useWaiting();
  const drafts = useDrafts();
  const messages = useMessages({
    accountId: folder.accountId ?? scope,
    folder: folder.path,
    q: query,
    filter,
    enabled: !waitingView && !rulesView,
  });
  const suggestions = useQuery({ queryKey: queryKeys.suggestions("pending"), queryFn: () => listSuggestions("pending") });

  const inScope = (m: MailItem) => scope === null || m.accountId === scope;
  const waitingItems = (waiting.data ?? NO_ITEMS).filter(inScope);
  const items = waitingView ? waitingItems : (messages.data?.pages.flatMap((p) => p.items) ?? NO_ITEMS);
  const localDrafts = (drafts.data ?? []).filter((d) => scope === null || d.content.accountId === scope);
  // Fortgesetzte Server-Entwürfe stehen schon als lokaler Entwurf oben.
  const continued = new Set(localDrafts.map((d) => `${d.content.accountId}|${d.content.originFolder}|${d.content.originUid}`));
  const list = folder.kind === "drafts" ? items.filter((m) => !continued.has(mailKey(m))) : items;

  const errors = [
    ...new Set([
      ...(messages.data?.pages.flatMap((p) => p.errors) ?? []).map(
        (e) => `${accounts.find((a) => a.id === e.accountId)?.name ?? "Postfach"}: ${e.error}`,
      ),
      ...(messages.error && !waitingView ? [messages.error.message] : []),
      ...(waitingView && waiting.error ? [waiting.error.message] : []),
    ]),
  ];

  const full = useFullMail(openMail);
  const openLayer = mobile && openMail !== null;
  useBackLayer(openLayer, () => setOpenMail(null));
  useBackLayer(mobile && foldersOpen, () => setFoldersOpen(false));
  const clearSelection = () => {
    setSelected(new Set());
    setPicking(false);
  };
  useBackLayer(mobile && (picking || selected.size > 0), clearSelection);

  // Geöffnete Mails gelten als gelesen, egal wie sie geöffnet wurden.
  const { setFlags } = actions;
  const readKey = useRef<string | null>(null);
  useEffect(() => {
    const m = full.data?.message;
    if (!openMail || !m || !sameMail(m, openMail) || readKey.current === mailKey(m)) return;
    readKey.current = mailKey(m);
    if (!m.seen) void setFlags([m], { seen: true });
  }, [full.data, openMail, setFlags]);
  useEffect(() => {
    if (!openMail) readKey.current = null;
  }, [openMail]);

  const compose = useCallback(() => {
    openComposer({ content: emptyContent(scope ?? accounts[0].id), inline: false });
  }, [openComposer, scope, accounts]);

  const openDraft = async (d: MailDraft) => {
    let draft = d;
    if (d.status === "scheduled") {
      try {
        draft = await unscheduleDraft(d.id);
        toast("Versand angehalten");
        void drafts.refetch();
      } catch (e) {
        toast(errorText(e));
        return;
      }
    }
    const { bodyHtml, attachments, ...content } = draft.content;
    void attachments;
    openComposer({
      id: draft.id,
      content: { ...content, ...splitQuote(bodyHtml) },
      storedFiles: draft.attachmentNames,
      inline: false,
    });
  };

  const open = async (m: MailItem) => {
    if (folder.kind !== "drafts") {
      setOpenMail(itemRef(m));
      return;
    }
    // Entwurf vom Mail-Server hier weiterschreiben.
    try {
      const mail = await getMail(m);
      if (mail.attachments.length > 0) toast("Die Anhänge dieses Entwurfs bitte neu anfügen");
      const addresses = (l: { address: string }[]) => l.map((p) => p.address).join(", ");
      openComposer({
        content: {
          ...emptyContent(m.accountId),
          to: addresses(mail.to),
          cc: addresses(mail.cc),
          subject: m.subject,
          body: textToHtml(mail.text.trim()),
          originFolder: m.folder,
          originUid: m.uid,
        },
        inline: false,
      });
    } catch (e) {
      toast(errorText(e));
    }
  };

  const toggle = (m: MailItem) =>
    setSelected((prev) => {
      const next = new Set(prev);
      if (!next.delete(mailKey(m))) next.add(mailKey(m));
      return next;
    });

  /** Verlässt die offene Mail die Liste, geht es am Desktop mit der nächsten weiter. */
  const leave = (gone: MailItem[]) => {
    const keys = new Set(gone.map(mailKey));
    if (!openMail || !keys.has(mailKey(openMail))) return;
    if (mobile) return setOpenMail(null);
    const at = list.findIndex((m) => sameMail(m, openMail));
    const next = list.slice(at + 1).find((m) => !keys.has(mailKey(m))) ?? list.slice(0, Math.max(at, 0)).findLast((m) => !keys.has(mailKey(m)));
    setOpenMail(at >= 0 && next ? itemRef(next) : null);
  };
  const removeItems = (run: (items: MailItem[]) => Promise<void>) => (gone: MailItem[]) => {
    leave(gone);
    clearSelection();
    void run(gone);
  };
  const archive = removeItems(actions.archive);
  const trash = removeItems(actions.trash);
  const moveTo = (gone: MailItem[], target: string, label: string) =>
    removeItems((i) => actions.move(i, target, `nach „${label}“ verschoben`))(gone);

  const toggleRead = (list: MailItem[]) => {
    void actions.setFlags(list, { seen: list.some((m) => !m.seen) });
    clearSelection();
  };

  // --- Ziehen in Ordner ---
  const sensors = useSensors(useSensor(PointerSensor, { activationConstraint: { distance: 8 } }));
  const onDragEnd = (e: DragEndEvent) => {
    const moving = dragging;
    setDragging(null);
    const to = e.over?.data.current as { target: string; accountId: number | null; label: string } | undefined;
    if (!moving || !to) return;
    if (to.accountId !== null && moving.some((m) => m.accountId !== to.accountId)) {
      toast("Dieser Ordner gehört zu einem anderen Postfach");
      return;
    }
    moveTo(moving, to.target, to.label);
  };

  // --- Tastatur ---
  const keys = useRef<(e: KeyboardEvent) => void>(() => {});
  useEffect(() => {
    keys.current = (e) => {
      if (!active || mobile || rulesView || e.ctrlKey || e.metaKey || e.altKey) return;
      const t = e.target as HTMLElement;
      if (t.closest("input, textarea, select, [contenteditable=true]") || dialogVisible('[aria-modal="true"]')) return;
      const go = (delta: 1 | -1) => {
        const next = openMail ? neighbour(list, openMail, delta) : list[0] ? itemRef(list[0]) : null;
        if (next) setOpenMail(next);
      };
      const key = e.key.toLowerCase();
      if (key === "j") go(1);
      else if (key === "k") go(-1);
      else if (key === "c") compose();
      else if (key === "/") searchRef.current?.focus();
      else if (key === "e" && full.data) archive([full.data.message]);
      else if (key === "r" && full.data) document.querySelector<HTMLButtonElement>('[title="Antworten (R)"]')?.click();
      else return;
      e.preventDefault();
    };
  });
  useEffect(() => {
    const on = (e: KeyboardEvent) => keys.current(e);
    window.addEventListener("keydown", on);
    return () => window.removeEventListener("keydown", on);
  }, []);

  // --- Was der Schnellchat sieht ---
  const mail = full.data?.message;
  const accountName = scope === null ? "alle Postfächer" : (accounts.find((a) => a.id === scope)?.name ?? "");
  const writing = composer !== null;
  useNauView(
    writing
      ? {
          label: `deinen Entwurf${mail && composer.inline ? ` an ${senderName(mail)}` : ""}`,
          chips: ["Mach es kürzer", "Schreib es freundlicher", "Schlag passende Termine vor"],
          placeholder: "Was soll sich ändern?",
        }
      : mail
        ? {
            label: `„${mail.subject || "ohne Betreff"}“ von ${senderName(mail)}`,
            chips: ["Fass die Mail zusammen", "Was muss ich tun?", "Passt das in meinen Kalender?", "Regel dafür anlegen"],
            placeholder: "Frag etwas zu dieser Mail",
          }
        : rulesView
          ? { label: "deine Mail-Regeln", chips: ["Welche Regel fehlt mir?", "Räum meine Regeln auf"], placeholder: "Frag etwas zu deinen Regeln" }
          : {
              label: `${folder.label}, ${accountName}`,
              chips: ["Was ist wichtig?", "Fass die ungelesenen zusammen", "Was kann weg?"],
              placeholder: "Frag etwas zu diesen Mails",
            },
    (): ChatView => ({
      page: rulesView ? "mail-regeln" : "mail",
      location: `${folder.label}, ${accountName}${query ? `, Suche nach „${query}“` : ""}`,
      mail: openMail ?? undefined,
      list: rulesView
        ? undefined
        : list.slice(0, 20).map((m) => ({ ...itemRef(m), from: senderName(m), subject: m.subject, date: m.receivedAt, unread: !m.seen })),
      selection: window.getSelection()?.toString().slice(0, 2000) || undefined,
    }),
  );

  const loadMore = () => {
    if (messages.hasNextPage && !messages.isFetchingNextPage) void messages.fetchNextPage();
  };

  const pane = (
    <FolderPane
      accounts={accounts}
      folders={folders.data ?? []}
      waitingCount={waitingItems.length}
      assistant={assistant}
      localDrafts={localDrafts.length}
      mobile={mobile}
      onPicked={() => setFoldersOpen(false)}
      onCompose={compose}
      onAddAccount={onOpenSettings}
    />
  );
  const mailList = (
    <MailList
      folder={folder}
      items={list}
      drafts={folder.kind === "drafts" && !query ? localDrafts : []}
      accounts={accounts}
      showAccount={scope === null && accounts.length > 1}
      openKey={openMail && mailKey(openMail)}
      selected={selected}
      selecting={picking || selected.size > 0}
      search={search}
      searchRef={searchRef}
      filter={filter}
      loading={waitingView ? waiting.isPending && assistant : messages.isPending}
      hasMore={!waitingView && messages.hasNextPage}
      loadingMore={messages.isFetchingNextPage}
      errors={errors}
      mobile={mobile}
      onOpenFolders={() => setFoldersOpen(true)}
      onSearch={setSearch}
      onFilter={setFilter}
      onOpen={(m) => void open(m)}
      onOpenDraft={(d) => void openDraft(d)}
      onToggle={toggle}
      onStartSelection={() => setPicking(true)}
      onSelectAll={() => setSelected(new Set(list.map(mailKey)))}
      onClearSelection={clearSelection}
      onArchive={archive}
      onTrash={trash}
      onMove={(i, anchor) => setMoveMenu({ items: i, anchor })}
      onToggleRead={toggleRead}
      onLoadMore={loadMore}
      onRetry={() => void messages.refetch()}
    />
  );
  const reader = (
    <MailReader
      mailRef={openMail}
      accounts={accounts}
      suggestions={suggestions.data ?? []}
      mobile={mobile}
      onBack={() => setOpenMail(null)}
      onMove={(i, anchor) => setMoveMenu({ items: i, anchor })}
      onLeave={(m) => leave([m])}
      onShowInCalendar={onShowInCalendar}
    />
  );
  const rules = <RulesView accounts={accounts} mobile={mobile} onOpenFolders={() => setFoldersOpen(true)} />;

  return (
    <>
      {mobile ? (
        <div className="h-full pt-[var(--nau-header-h)]">
          {rulesView ? rules : mailList}
          {!rulesView && (
            <button
              type="button"
              onClick={compose}
              aria-label="Neue Mail"
              className="fixed bottom-[calc(var(--nau-tabbar-space)+0.75rem)] right-4 z-20 inline-flex min-h-14 cursor-pointer items-center gap-2 rounded-full bg-nau-accent px-5 font-sans font-semibold text-nau-bg shadow-[0_10px_30px_rgba(0,0,0,0.5)]"
            >
              <SquarePen size={20} />
              Schreiben
            </button>
          )}
          {openMail &&
            createPortal(
              <div
                role="dialog"
                aria-label="Mail"
                className={cn(
                  "fixed inset-0 z-[45] bg-nau-bg pt-[env(safe-area-inset-top)] text-nau-fg",
                  // Geht es von hier in einen anderen Bereich, gleitet die Mail mit hinaus.
                  active
                    ? "motion-safe:animate-page-switch-right"
                    : "pointer-events-none opacity-0 transition duration-[380ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-safe:-translate-x-[28%]",
                )}
              >
                {reader}
              </div>,
              document.body,
            )}
          {foldersOpen &&
            createPortal(
              <div className="fixed inset-0 z-[60] bg-black/60" onClick={() => setFoldersOpen(false)}>
                <div
                  role="dialog"
                  aria-label="Ordner"
                  onClick={(e) => e.stopPropagation()}
                  className="h-full w-[min(20rem,86%)] border-r border-nau-line-strong bg-[#101011] pb-[env(safe-area-inset-bottom)] pt-[env(safe-area-inset-top)] text-nau-fg motion-safe:animate-page-switch-left"
                >
                  <DndContext>{pane}</DndContext>
                </div>
              </div>,
              document.body,
            )}
        </div>
      ) : (
        <DndContext
          sensors={sensors}
          collisionDetection={pointerWithin}
          onDragStart={(e) => {
            const m = (e.active.data.current as { mail: MailItem }).mail;
            setDragging(selected.has(mailKey(m)) ? list.filter((x) => selected.has(mailKey(x))) : [m]);
          }}
          onDragCancel={() => setDragging(null)}
          onDragEnd={onDragEnd}
        >
          <div
            className={cn(
              "grid h-full pt-[var(--nau-header-h)]",
              rulesView
                ? "grid-cols-[224px_minmax(0,1fr)]"
                : nau.open
                  ? "grid-cols-[216px_minmax(260px,310px)_minmax(0,1fr)]"
                  : "grid-cols-[224px_minmax(300px,380px)_minmax(0,1fr)]",
            )}
          >
            <div className="min-h-0 border-r border-nau-line">{pane}</div>
            {rulesView ? (
              rules
            ) : (
              <>
                <div className="min-h-0 border-r border-nau-line">{mailList}</div>
                <div className="relative min-h-0 min-w-0">{reader}</div>
              </>
            )}
          </div>
          <DragOverlay dropAnimation={null}>
            {dragging && (
              <div className="w-64 truncate rounded-xl border border-nau-line-strong bg-[#1c1c1e] px-3.5 py-2.5 font-sans text-sm text-nau-fg shadow-[0_18px_50px_#000]">
                {dragging.length === 1 ? dragging[0].subject || "(ohne Betreff)" : `${dragging.length} Mails`}
              </div>
            )}
          </DragOverlay>
        </DndContext>
      )}
      {moveMenu && (
        <Menu
          anchor={moveMenu.anchor}
          onClose={() => setMoveMenu(null)}
          items={[
            { icon: Inbox, label: "Posteingang", onSelect: () => moveTo(moveMenu.items, "inbox", "Posteingang") },
            { icon: Archive, label: "Archiv", onSelect: () => archive(moveMenu.items) },
            { icon: ShieldAlert, label: "Spam", onSelect: () => moveTo(moveMenu.items, "junk", "Spam") },
            { icon: Trash2, label: "Papierkorb", onSelect: () => trash(moveMenu.items) },
            // Eigene Ordner nur, wenn alle Mails aus demselben Postfach kommen.
            ...(moveMenu.items.every((m) => m.accountId === moveMenu.items[0].accountId)
              ? (folders.data?.find((f) => f.accountId === moveMenu.items[0].accountId)?.folders ?? [])
                  .filter((f) => f.kind === null)
                  .map((f) => ({ icon: Folder, label: f.name, onSelect: () => moveTo(moveMenu.items, f.path, f.name) }))
              : []),
          ]}
        />
      )}
    </>
  );
}
