import { useState } from "react";
import { useDroppable } from "@dnd-kit/core";
import {
  Archive, ChevronsUpDown, FilePen, Folder, Inbox, ListFilter, Plus, Send, ShieldAlert, Sparkles, SquarePen, Trash2, TriangleAlert,
} from "lucide-react";
import { createMailFolder, type AccountFolders, type FolderKind, type MailAccount } from "@/api/mail";
import { useQueryClient } from "@tanstack/react-query";
import { Btn, Dialog, IconButton, inputClass, Menu, type IconType } from "@/components/nau/ui";
import { mailKeys } from "@/hooks/useMail";
import { useMailState, type FolderSelection } from "@/lib/mailContext";
import { errorText, useToast } from "@/lib/toastContext";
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
        if (!account || (own.length === 0 && !a.error && scope === null)) return null;
        return (
          <div key={a.accountId} className="mt-2 grid gap-0.5">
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
            {own.map((f) => {
              // Unterordner einrücken.
              const parent = own.find((o) => o !== f && f.path.startsWith(o.path) && f.path.endsWith(f.name) && f.path.length === o.path.length + 1 + f.name.length);
              return (
              <Row key={f.path} icon={Folder} label={f.name} title={f.path} indent={parent !== undefined} count={f.unread}
                active={folder.accountId === a.accountId && folder.path === f.path}
                drop={f.path} dropAccount={a.accountId}
                onClick={() => pick({ path: f.path, label: f.name, kind: null, accountId: a.accountId })} />
              );
            })}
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
  indent?: boolean;
  /** Ziel, wenn hier Mails abgelegt werden dürfen. */
  drop?: string;
  dropAccount?: number;
  onClick: () => void;
}

function Row({ icon: Icon, label, title, count = 0, active, accent, indent, drop, dropAccount, onClick }: RowProps) {
  const { setNodeRef, isOver } = useDroppable({
    id: `folder:${dropAccount ?? ""}:${drop ?? label}`,
    disabled: !drop,
    data: { target: drop, accountId: dropAccount ?? null, label },
  });
  return (
    <button
      ref={setNodeRef}
      type="button"
      onClick={onClick}
      title={title ?? label}
      aria-current={active ? "true" : undefined}
      aria-label={count > 0 ? `${label}, ${count}` : label}
      className={cn(
        "flex min-h-[46px] w-full shrink-0 cursor-pointer items-center gap-[11px] rounded-[9px] px-2.5 text-left text-base transition-colors lg:min-h-9 lg:text-sm",
        active ? "bg-white/[0.09] font-semibold text-nau-fg" : "text-[#cfcfcb] hover:bg-white/[0.05]",
        indent && "pl-7 lg:pl-7",
        isOver && "bg-nau-accent/[0.13] outline outline-2 outline-nau-accent",
      )}
    >
      <Icon size={18} strokeWidth={1.8} className={cn("shrink-0", accent && "text-nau-accent")} />
      <span className="min-w-0 flex-1 truncate">{label}</span>
      {count > 0 && <b className={cn("text-[13px] font-semibold", accent ? "text-nau-accent" : "text-nau-fg-dim")}>{count}</b>}
    </button>
  );
}

function NewFolderDialog({ accountId, onClose }: { accountId: number; onClose: () => void }) {
  const [name, setName] = useState("");
  const [busy, setBusy] = useState(false);
  const queryClient = useQueryClient();
  const toast = useToast();
  const create = async () => {
    if (!name.trim() || busy) return;
    setBusy(true);
    try {
      await createMailFolder(accountId, name.trim());
      await queryClient.invalidateQueries({ queryKey: mailKeys.folders });
      toast(`Ordner „${name.trim()}“ angelegt`);
      onClose();
    } catch (e) {
      toast(errorText(e));
      setBusy(false);
    }
  };
  return (
    <Dialog title="Ordner anlegen" onClose={onClose}>
      <input
        autoFocus
        value={name}
        maxLength={100}
        onChange={(e) => setName(e.target.value)}
        onKeyDown={(e) => e.key === "Enter" && void create()}
        aria-label="Name"
        placeholder="Name des Ordners"
        className={inputClass}
      />
      <div className="flex justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn variant="primary" disabled={!name.trim() || busy} onClick={() => void create()}>
          Anlegen
        </Btn>
      </div>
    </Dialog>
  );
}
