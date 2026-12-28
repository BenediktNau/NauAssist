import { useState, type MouseEvent, type ReactNode } from "react";
import { useDroppable } from "@dnd-kit/core";
import {
  Archive, AtSign, ChevronRight, ChevronsUpDown, Ellipsis, FilePen, Folder, Inbox, ListFilter, Pencil, Plus, Send, ShieldAlert, Sparkles, SquarePen, Trash2, TriangleAlert,
} from "lucide-react";
import type { AccountFolders, FolderKind, MailAccount, MailFolder } from "@/api/mail";
import { Btn, IconButton, Menu, type IconType } from "@/components/nau/ui";
import { DeleteFolderDialog, NewFolderDialog, RenameFolderDialog, type FolderTarget } from "@/components/mail/FolderDialogs";
import { usePlusFolders } from "@/hooks/useMail";
import { folderTree, plusLabel } from "@/lib/mailFolders";
import { useMailState, type FolderSelection } from "@/lib/mailContext";
import { cn } from "@/lib/utils";

const SYSTEM: { path: FolderKind; label: string; icon: IconType }[] = [
  { path: "inbox", label: "Posteingang", icon: Inbox },
  { path: "drafts", label: "Entwürfe", icon: FilePen },
  { path: "sent", label: "Gesendet", icon: Send },
  { path: "archive", label: "Archiv", icon: Archive },
  { path: "junk", label: "Spam", icon: ShieldAlert },
  { path: "trash", label: "Papierkorb", icon: Trash2 },
];

interface FolderPaneProps {
  accounts: MailAccount[];
  folders: AccountFolders[];
  waitingCount: number;
  /** Nur mit laufendem Mail-Assistenten gibt es „Zu beantworten“. */
  assistant: boolean;
  localDrafts: number;
  mobile: boolean;
  onPicked: () => void;
  onCompose: () => void;
  onAddAccount: () => void;
}

export function FolderPane(p: FolderPaneProps) {
  const { scope, setScope, folder, setFolder, setOpenMail } = useMailState();
  const [menuAt, setMenuAt] = useState<DOMRect | null>(null);
  const [newFolder, setNewFolder] = useState(false);
  const [folderMenu, setFolderMenu] = useState<{ anchor: DOMRect; target: FolderTarget } | null>(null);
  const [edit, setEdit] = useState<{ action: "rename" | "delete"; target: FolderTarget } | null>(null);
  const plus = usePlusFolders();
  const current = p.accounts.find((a) => a.id === scope) ?? null;
  const visible = p.folders.filter((f) => scope === null || f.accountId === scope);
  const unread = (kind: FolderKind) =>
    visible.reduce((n, a) => n + a.folders.filter((f) => f.kind === kind).reduce((m, f) => m + f.unread, 0), 0);

  const pick = (f: FolderSelection) => {
    setFolder(f);
    setOpenMail(null);
    p.onPicked();
  };
  const pickScope = (id: number | null) => {
    setScope(id);
    // Eigene Ordner gibt es nur in ihrem Postfach.
    if (folder.accountId !== null && folder.accountId !== id && id !== null) pick({ ...INBOX_SELECTION });
    else setOpenMail(null);
  };

  /** Der offene Ordner oder einer darunter ist weg bzw. heißt anders. */
  const follow = (target: FolderTarget, to: FolderSelection) => {
    const path = target.folder.path;
    const inside = folder.path === path || (folder.path.startsWith(path) && /[/.]/.test(folder.path[path.length]));
    if (folder.accountId === target.accountId && inside) pick(to);
  };
  const rows = (accountId: number, list: MailFolder[]) =>
    folderTree(list).map(({ folder: f, depth }) => {
      const target = { accountId, folder: f, plusAddress: plus[accountId]?.[f.path] ?? null };
      return (
        <Row key={f.path} icon={Folder} label={f.name} title={target.plusAddress ?? f.path} depth={depth} count={f.unread}
          active={folder.accountId === accountId && folder.path === f.path}
          drop={f.path} dropAccount={accountId}
          onMenu={(anchor) => setFolderMenu({ anchor, target })}
          onClick={() => pick({ path: f.path, label: f.name, kind: null, accountId })} />
      );
    });

  return (
    <div className="flex h-full flex-col gap-0.5 overflow-y-auto px-2.5 py-3.5 font-sans">
      {(p.accounts.length > 1 || p.mobile) && (
        <button
          type="button"
          onClick={(e) => setMenuAt(e.currentTarget.getBoundingClientRect())}
          title={current ? current.address : "Alle Postfächer"}
          aria-label={`Postfach wechseln, aktuell ${current?.name ?? "Alle Postfächer"}`}
          className="mb-3 flex min-h-12 w-full shrink-0 cursor-pointer items-center gap-2.5 rounded-xl border border-nau-line px-3 text-left hover:border-nau-line-strong"
        >
          <AccountDots accounts={current ? [current] : p.accounts} />
          <span className="min-w-0 flex-1">
            <span className="block truncate text-sm font-semibold">{current?.name ?? "Alle Postfächer"}</span>
            <span className="block truncate text-[12px] text-nau-fg-dim">
              {current ? current.address : p.accounts.length === 1 ? p.accounts[0].address : `${p.accounts.length} Postfächer`}
            </span>
          </span>
          <ChevronsUpDown size={15} className="shrink-0 text-nau-fg-dim" />
        </button>
      )}

      {!p.mobile && (
        <Btn variant="primary" icon={SquarePen} onClick={p.onCompose} title="Neue Mail (C)" className="mb-3 min-h-[42px]">
          Neue Mail
        </Btn>
      )}

      <Row icon={Inbox} label="Posteingang" count={unread("inbox")} active={folder.kind === "inbox"} drop="inbox"
        onClick={() => pick({ ...INBOX_SELECTION })} />
      {p.assistant && (
        <Row icon={Sparkles} label="Zu beantworten" count={p.waitingCount} accent active={folder.kind === "waiting"}
          onClick={() => pick({ path: "waiting", label: "Zu beantworten", kind: "waiting", accountId: null })} />
      )}
      {SYSTEM.slice(1).map((s) => (
        <Row key={s.path} icon={s.icon} label={s.label} active={folder.kind === s.path}
          count={s.path === "drafts" ? p.localDrafts : s.path === "junk" ? unread("junk") : 0}
          drop={s.path === "drafts" || s.path === "sent" ? undefined : s.path}
          onClick={() => pick({ path: s.path, label: s.label, kind: s.path, accountId: null })} />
      ))}

      {visible.map((a) => {
        const account = p.accounts.find((x) => x.id === a.accountId);
        const own = a.folders.filter((f) => f.kind === null);
        const byPlus = own.filter((f) => plus[a.accountId]?.[f.path]);
        const byHand = own.filter((f) => !byPlus.includes(f));
        if (!account || (own.length === 0 && !a.error && scope === null)) return null;
        return (
          <div key={a.accountId} className="mt-2 grid grid-cols-1 gap-0.5">
            <div className="flex items-center gap-2 pb-1 pl-2.5 pt-2 text-[13px] text-nau-fg-dim">
                {scope === null && p.accounts.length > 1 && <span className="h-2 w-2 shrink-0 rounded-full" style={{ background: account.color }} />}
                <span className="min-w-0 flex-1 truncate">{scope === null && p.accounts.length > 1 ? account.name : "Eigene Ordner"}</span>
                {scope !== null || p.accounts.length === 1 ? (
                  <IconButton icon={Plus} size={16} label="Ordner anlegen" className="h-8 w-8 lg:h-7 lg:w-7" onClick={() => setNewFolder(true)} />
                ) : null}
            </div>
            {a.error && (
              <p className="flex gap-2 px-2.5 pb-1 text-[13px] text-nau-danger">
                <TriangleAlert size={15} className="mt-0.5 shrink-0" />
                {a.error}
              </p>
            )}
            {byPlus.length === 0 ? (
              rows(a.accountId, own)
            ) : (
              <>
                <Group id={`own:${a.accountId}`} icon={Folder} label="Selbst angelegt" folders={byHand}>{rows(a.accountId, byHand)}</Group>
                <Group id={`plus:${a.accountId}`} icon={AtSign} label={plusLabel(byPlus.map((f) => plus[a.accountId][f.path]))} folders={byPlus}>
                  {rows(a.accountId, byPlus)}
                </Group>
              </>
            )}
          </div>
        );
      })}

      <div className="h-3 shrink-0" />
      <Row icon={ListFilter} label="Regeln" active={folder.kind === "rules"}
        onClick={() => pick({ path: "rules", label: "Regeln", kind: "rules", accountId: null })} />

      {menuAt && (
        <Menu
          anchor={menuAt}
          onClose={() => setMenuAt(null)}
          items={[
            { icon: Inbox, label: "Alle Postfächer", hint: "Alles in einer Liste", active: scope === null, onSelect: () => pickScope(null) },
            ...p.accounts.map((a) => ({
              dot: a.color, label: a.name, hint: a.address, active: scope === a.id, onSelect: () => pickScope(a.id),
            })),
            { icon: Plus, label: "Postfach hinzufügen", onSelect: p.onAddAccount },
          ]}
        />
      )}
      {folderMenu && (
        <Menu
          anchor={folderMenu.anchor}
          onClose={() => setFolderMenu(null)}
          items={[
            { icon: Pencil, label: "Umbenennen", onSelect: () => setEdit({ action: "rename", target: folderMenu.target }) },
            { icon: Trash2, label: "Löschen", onSelect: () => setEdit({ action: "delete", target: folderMenu.target }) },
          ]}
        />
      )}
      {edit?.action === "rename" && (
        <RenameFolderDialog
          {...edit.target}
          onClose={() => setEdit(null)}
          onRenamed={(to) =>
            follow(edit.target, folder.path === edit.target.folder.path
              ? { path: to.path, label: to.name, kind: null, accountId: edit.target.accountId }
              : { ...folder, path: to.path + folder.path.slice(edit.target.folder.path.length) })
          }
        />
      )}
      {edit?.action === "delete" && (
        <DeleteFolderDialog {...edit.target} onClose={() => setEdit(null)} onDeleted={() => follow(edit.target, { ...INBOX_SELECTION })} />
      )}
      {newFolder && (scope ?? p.accounts[0]?.id) && (
        <NewFolderDialog accountId={scope ?? p.accounts[0].id} onClose={() => setNewFolder(false)} />
      )}
    </div>
  );
}

const INBOX_SELECTION: FolderSelection = { path: "inbox", label: "Posteingang", kind: "inbox", accountId: null };

function AccountDots({ accounts }: { accounts: MailAccount[] }) {
  return (
    <span className="flex shrink-0 -space-x-1">
      {accounts.slice(0, 3).map((a) => (
        <span key={a.id} className="h-3 w-3 rounded-full ring-2 ring-nau-bg" style={{ background: a.color }} />
      ))}
    </span>
  );
}

interface RowProps {
  icon: IconType;
  label: string;
  title?: string;
  count?: number;
  active: boolean;
  accent?: boolean;
  depth?: number;
  /** Ziel, wenn hier Mails abgelegt werden dürfen. */
  drop?: string;
  dropAccount?: number;
  /** Umbenennen und Löschen: „…“-Knopf, am PC auch Rechtsklick. */
  onMenu?: (anchor: DOMRect) => void;
  onClick: () => void;
}

function Row({ icon: Icon, label, title, count = 0, active, accent, depth = 0, drop, dropAccount, onMenu, onClick }: RowProps) {
  const { setNodeRef, isOver } = useDroppable({
    id: `folder:${dropAccount ?? ""}:${drop ?? label}`,
    disabled: !drop,
    data: { target: drop, accountId: dropAccount ?? null, label },
  });
  const row = (
    <button
      ref={setNodeRef}
      type="button"
      onClick={onClick}
      title={title ?? label}
      aria-current={active ? "true" : undefined}
      aria-label={count > 0 ? `${label}, ${count}` : label}
      style={depth > 0 ? { paddingLeft: 10 + depth * 18 } : undefined}
      className={cn(
        "flex min-h-[46px] w-full shrink-0 cursor-pointer items-center gap-[11px] rounded-[9px] px-2.5 text-left text-base transition-colors lg:min-h-9 lg:text-sm",
        active ? "bg-white/[0.09] font-semibold text-nau-fg" : "text-[#cfcfcb] hover:bg-white/[0.05]",
        onMenu && "pr-12 lg:pr-2.5",
        isOver && "bg-nau-accent/[0.13] outline outline-2 outline-nau-accent",
      )}
    >
      <Icon size={18} strokeWidth={1.8} className={cn("shrink-0", accent && "text-nau-accent")} />
      <span className="min-w-0 flex-1 truncate">{label}</span>
      {count > 0 && <b className={cn("text-[13px] font-semibold", onMenu && "lg:group-focus-within:invisible lg:group-hover:invisible", accent ? "text-nau-accent" : "text-nau-fg-dim")}>{count}</b>}
    </button>
  );
  if (!onMenu) return row;
  const openAt = (e: MouseEvent<HTMLElement>) => {
    e.preventDefault();
    onMenu(e.currentTarget.getBoundingClientRect());
  };
  return (
    <div className="group relative shrink-0" onContextMenu={openAt}>
      {row}
      <IconButton
        icon={Ellipsis}
        size={17}
        label={`Ordner „${label}“ bearbeiten`}
        onClick={openAt}
        className="absolute right-0.5 top-1/2 h-11 w-11 -translate-y-1/2 lg:h-8 lg:w-8 lg:opacity-0 lg:focus-visible:opacity-100 lg:group-hover:opacity-100"
      />
    </div>
  );
}

const CLOSED_KEY = "nau.mail.closedGroups";
const closedGroups = () => (window.localStorage.getItem(CLOSED_KEY) ?? "").split("|").filter(Boolean);

interface GroupProps {
  id: string;
  icon: IconType;
  label: string;
  folders: MailFolder[];
  children: ReactNode;
}

/** Zuklappbare Ordnergruppe; merkt sich, ob sie zu ist. Zugeklappt zeigt sie, wie viel darin ungelesen ist. */
function Group({ id, icon: Icon, label, folders, children }: GroupProps) {
  const [open, setOpen] = useState(() => !closedGroups().includes(id));
  if (folders.length === 0) return null;
  const unread = folders.reduce((n, f) => n + f.unread, 0);
  const toggle = () => {
    const others = closedGroups().filter((g) => g !== id);
    window.localStorage.setItem(CLOSED_KEY, (open ? [...others, id] : others).join("|"));
    setOpen(!open);
  };
  return (
    <div className="grid grid-cols-1 gap-0.5">
      <button
        type="button"
        aria-expanded={open}
        onClick={toggle}
        className="flex min-h-11 cursor-pointer items-center gap-2 rounded-[9px] px-2.5 text-left text-[13px] font-semibold text-nau-fg-dim transition-colors hover:text-nau-fg lg:min-h-9"
      >
        <ChevronRight size={15} className={cn("shrink-0 transition-transform motion-reduce:transition-none", open && "rotate-90")} />
        <Icon size={15} className="shrink-0" />
        <span className="min-w-0 truncate">{label}</span>
        {!open && unread > 0 && <b className="ml-auto font-semibold">{unread.toLocaleString("de")}</b>}
      </button>
      {open && children}
    </div>
  );
}
