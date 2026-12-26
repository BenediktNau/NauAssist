import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { ChevronDown, ListFilter, Pencil, Plus, Trash2, Undo2 } from "lucide-react";
import { deleteMailRule, setMailRuleEnabled, undoRuleLog, type MailAccount, type MailRule } from "@/api/mail";
import { Btn, Chip, ChipRow, IconButton } from "@/components/nau/ui";
import { mailKeys, useMailRules, useRuleLog } from "@/hooks/useMail";
import { useMailState } from "@/lib/mailContext";
import { describeActions, describeConditions, emptyRule, folderName, shortDate } from "@/lib/mailText";
import { errorText, useToast } from "@/lib/toastContext";
import { ConfirmForwardDialog } from "./RuleDialog";

interface RulesViewProps {
  accounts: MailAccount[];
  mobile: boolean;
  onOpenFolders: () => void;
}

export function RulesView({ accounts, mobile, onOpenFolders }: RulesViewProps) {
  const { scope, editRule } = useMailState();
  const queryClient = useQueryClient();
  const toast = useToast();
  const query = useMailRules();
  const [tab, setTab] = useState<"rules" | "log">("rules");
  const [confirm, setConfirm] = useState<MailRule | null>(null);
  const rules = (query.data?.rules ?? []).filter((r) => scope === null || r.accountId === null || r.accountId === scope);

  const run = async (work: () => Promise<unknown>) => {
    try {
      await work();
    } catch (e) {
      toast(errorText(e));
    }
    void queryClient.invalidateQueries({ queryKey: mailKeys.rules });
  };

  return (
    <div className="h-full overflow-y-auto pb-[calc(var(--nau-tabbar-space)+1.5rem)] font-sans" data-no-swipe>
      <div className="mx-auto grid max-w-[820px] gap-4 px-4 py-3 lg:px-8 lg:py-7">
        <div className="flex items-center gap-3">
          {mobile ? (
            <button type="button" onClick={onOpenFolders} className="flex min-h-11 flex-1 cursor-pointer items-center gap-1.5 text-left">
              <h1 className="text-[19px] font-semibold">Regeln</h1>
              <ChevronDown size={18} className="text-nau-fg-dim" />
            </button>
          ) : (
            <h1 className="flex-1 text-[22px] font-semibold">Regeln</h1>
          )}
          <Btn variant="primary" icon={Plus} onClick={() => editRule({ id: null, fields: emptyRule(scope) })}>
            Neue Regel
          </Btn>
        </div>
        <ChipRow>
          <Chip active={tab === "rules"} onClick={() => setTab("rules")}>
            Regeln
          </Chip>
          <Chip active={tab === "log"} onClick={() => setTab("log")}>
            Protokoll
          </Chip>
        </ChipRow>
        {query.data && !query.data.running && (
          <p className="rounded-xl border border-nau-line px-4 py-3 text-sm text-nau-fg-dim">
            Regeln werden gerade nicht ausgeführt, weil der Mail-Assistent am Server aus ist. Er startet mit{" "}
            <code className="text-nau-fg">MAIL_ASSISTANT_ENABLED=true</code>.
          </p>
        )}
        {query.error && <p className="text-sm text-nau-danger">{query.error.message}</p>}

        {tab === "log" ? (
          <RuleLog accounts={accounts} />
        ) : (
          <>
            {query.isPending && <p className="text-sm text-nau-fg-dim">Lädt …</p>}
            {query.data && rules.length === 0 && (
              <div className="grid justify-items-center gap-3 px-6 py-14 text-center text-sm text-nau-fg-dim">
                <ListFilter size={30} />
                <span>Noch keine Regeln. Leg eine an oder sag Nau im Chat, was mit bestimmten Mails passieren soll.</span>
              </div>
            )}
            <ul>
              {rules.map((r) => (
                <li key={r.id} className="grid grid-cols-[auto_minmax(0,1fr)_auto] items-center gap-3.5 border-b border-nau-line py-3.5">
                  <Switch on={r.enabled} label={`${r.name} ${r.enabled ? "ausschalten" : "einschalten"}`} onChange={(on) => void run(() => setMailRuleEnabled(r.id, on))} />
                  <div className="min-w-0 [overflow-wrap:anywhere]">
                    <div className="font-semibold">{r.name}</div>
                    <div className="text-sm text-nau-fg-dim">
                      {describeConditions(r)}: {describeActions(r)}
                      {accounts.length > 1 && r.accountId !== null && `. Nur ${accounts.find((a) => a.id === r.accountId)?.name ?? "ein Postfach"}`}
                    </div>
                    {r.forwardPending && (
                      <button type="button" onClick={() => setConfirm(r)} className="mt-1 min-h-9 cursor-pointer text-left text-sm font-semibold text-nau-accent underline underline-offset-[3px]">
                        Weiterleitung ruht noch. Jetzt bestätigen
                      </button>
                    )}
                  </div>
                  <div className="flex">
                    <IconButton icon={Pencil} label="Bearbeiten" size={17} onClick={() => editRule({ id: r.id, fields: r })} />
                    <IconButton
                      icon={Trash2}
                      label="Löschen"
                      size={17}
                      onClick={() => window.confirm(`Regel „${r.name}“ löschen?`) && void run(() => deleteMailRule(r.id))}
                    />
                  </div>
                </li>
              ))}
            </ul>
          </>
        )}
      </div>
      {confirm && <ConfirmForwardDialog rule={confirm} onClose={() => setConfirm(null)} />}
    </div>
  );
}

function RuleLog({ accounts }: { accounts: MailAccount[] }) {
  const queryClient = useQueryClient();
  const toast = useToast();
  const log = useRuleLog();
  const undo = async (id: number) => {
    try {
      await undoRuleLog(id);
      toast("Mail zurückgeholt");
      void queryClient.invalidateQueries({ queryKey: ["mail"] });
    } catch (e) {
      toast(errorText(e));
    }
  };
  if (log.isPending) return <p className="text-sm text-nau-fg-dim">Lädt …</p>;
  if (log.error) return <p className="text-sm text-nau-danger">{log.error.message}</p>;
  if (log.data.length === 0) return <p className="py-6 text-sm text-nau-fg-dim">Noch hat keine Regel eine Mail bearbeitet.</p>;
  return (
    <ul>
      {log.data.map((l) => (
        <li key={l.id} className="flex items-center gap-3 border-b border-nau-line py-3 text-sm">
          <span className="h-2 w-2 shrink-0 rounded-full" style={{ background: accounts.find((a) => a.id === l.accountId)?.color }} />
          <div className="min-w-0 flex-1">
            <div className="truncate">{l.subject || "(ohne Betreff)"}</div>
            <div className="truncate text-[13px] text-nau-fg-dim">
              {l.from}. Regel „{l.rule}“{l.targetFolder && `, nach ${folderName(l.targetFolder)}`}, {shortDate(l.appliedAt)}
            </div>
          </div>
          {l.targetFolder && <IconButton icon={Undo2} label="Zurückholen" size={17} onClick={() => void undo(l.id)} />}
        </li>
      ))}
    </ul>
  );
}

function Switch({ on, label, onChange }: { on: boolean; label: string; onChange: (on: boolean) => void }) {
  return (
    <button type="button" role="switch" aria-checked={on} aria-label={label} onClick={() => onChange(!on)} className="grid h-11 w-11 cursor-pointer place-items-center">
      <span className={`flex h-6 w-10 items-center rounded-full px-0.5 transition-colors ${on ? "bg-nau-accent" : "bg-[#333]"}`}>
        <span className={`h-5 w-5 rounded-full transition-transform ${on ? "translate-x-4 bg-nau-bg" : "bg-nau-fg-dim"}`} />
      </span>
    </button>
  );
}
