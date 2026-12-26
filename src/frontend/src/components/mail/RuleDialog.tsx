import { useEffect, useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { Forward, TriangleAlert } from "lucide-react";
import {
  ApiError, applyMailRule, confirmRuleForward, dismissRuleProposal, parseMailRule, previewMailRule, saveMailRule, setMailRuleEnabled,
  type MailAccount, type MailRule, type RuleFields,
} from "@/api/mail";
import { Btn, Dialog, inputClass, NauBadge } from "@/components/nau/ui";
import { mailKeys, useMailAccounts, useMailAssistant, useMailFolders, useMailRules } from "@/hooks/useMail";
import { useMailState, type RuleEdit } from "@/lib/mailContext";
import { describeActions, describeConditions } from "@/lib/mailText";
import { errorText, useToast } from "@/lib/toastContext";
import { cn } from "@/lib/utils";

/** Regel-Editor, von überall über `editRule` geöffnet. */
export function RuleDialogHost() {
  const { ruleEdit, editRule } = useMailState();
  const { accounts } = useMailAccounts();
  if (!ruleEdit) return null;
  return <RuleDialog key={`${ruleEdit.id}|${ruleEdit.proposalId}`} edit={ruleEdit} accounts={accounts} onClose={() => editRule(null)} />;
}

const trimmed = (f: RuleFields): RuleFields => {
  const t = (s: string | null) => s?.trim() || null;
  return {
    ...f,
    name: f.name.trim(),
    fromAddress: t(f.fromAddress),
    fromDomain: t(f.fromDomain),
    toContains: t(f.toContains),
    subjectContains: t(f.subjectContains),
    forwardTo: t(f.forwardTo),
  };
};

const sameTrigger = (a: RuleFields, b: RuleFields) =>
  a.accountId === b.accountId &&
  a.fromAddress === b.fromAddress &&
  a.fromDomain === b.fromDomain &&
  a.toContains === b.toContains &&
  a.subjectContains === b.subjectContains &&
  a.forwardTo?.toLowerCase() === b.forwardTo?.toLowerCase();

function RuleDialog({ edit, accounts, onClose }: { edit: RuleEdit; accounts: MailAccount[]; onClose: () => void }) {
  const queryClient = useQueryClient();
  const toast = useToast();
  const assistant = useMailAssistant();
  const folders = useMailFolders(true);
  const existing = useMailRules().data?.rules.find((r) => r.id === edit.id);
  const [fields, setFields] = useState<RuleFields>(edit.fields);
  const [forward, setForward] = useState(edit.fields.forwardTo !== null);
  const [describe, setDescribe] = useState("");
  const [reading, setReading] = useState(false);
  const [applyNow, setApplyNow] = useState(edit.applyToExisting ?? false);
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const patch = (change: Partial<RuleFields>) => {
    setFields((f) => ({ ...f, ...change }));
    setError(null);
  };
  const clean = useMemo(() => ({ ...trimmed(fields), forwardTo: forward ? trimmed(fields).forwardTo : null }), [fields, forward]);

  const paths = useMemo(() => {
    const list = new Set<string>();
    for (const a of folders.data ?? []) {
      if (fields.accountId !== null && a.accountId !== fields.accountId) continue;
      for (const f of a.folders) if (f.kind !== "all" && f.kind !== "flagged" && f.kind !== "drafts" && f.kind !== "sent") list.add(f.path);
    }
    if (fields.moveToFolder) list.add(fields.moveToFolder);
    return [...list];
  }, [folders.data, fields.accountId, fields.moveToFolder]);

  const conditions = describeConditions(clean);
  const actions = describeActions(clean);
  const preview = useDebounced(clean, 500);
  const hits = useQuery({
    queryKey: [...mailKeys.rules, "preview", preview],
    queryFn: () => previewMailRule(preview),
    enabled: assistant && describeConditions(preview) !== "",
  });

  const read = async () => {
    if (!describe.trim() || reading) return;
    setReading(true);
    setError(null);
    try {
      const parsed = await parseMailRule(describe.trim(), fields.accountId);
      setFields(parsed);
      setForward(parsed.forwardTo !== null);
    } catch (e) {
      setError(errorText(e));
    } finally {
      setReading(false);
    }
  };

  const save = async (confirmed: boolean) => {
    if (busy) return;
    const rule = { ...clean, name: clean.name || conditions };
    if (!conditions) return setError("Bitte mindestens eine Bedingung angeben.");
    if (forward && !clean.forwardTo) return setError("Bitte die Adresse für die Weiterleitung eintragen.");
    if (!actions) return setError("Bitte angeben, was mit der Mail passieren soll.");
    const alreadyConfirmed = existing !== undefined && !existing.forwardPending && sameTrigger(existing, rule);
    if (rule.forwardTo && !confirmed && !alreadyConfirmed) return setConfirming(true);

    setBusy(true);
    try {
      const saved = await saveMailRule(edit.id, rule, confirmed ? rule.forwardTo : null);
      if (edit.enabled !== undefined && edit.enabled !== saved.enabled) await setMailRuleEnabled(saved.id, edit.enabled);
      if (edit.proposalId !== undefined) await dismissRuleProposal(edit.proposalId);
      let text = edit.id === null ? "Regel angelegt" : "Regel gespeichert";
      if (applyNow) {
        const run = await applyMailRule(saved.id);
        text += `, ${run.applied === 1 ? "1 vorhandene Mail" : `${run.applied} vorhandene Mails`} bearbeitet${run.errors > 0 ? `, ${run.errors} Fehler` : ""}`;
      }
      toast(text);
      void queryClient.invalidateQueries({ queryKey: ["mail"] });
      onClose();
    } catch (e) {
      if (e instanceof ApiError && e.code === "forward_confirmation_required") setConfirming(true);
      else {
        setConfirming(false);
        setError(errorText(e));
      }
      setBusy(false);
    }
  };

  if (confirming && clean.forwardTo) {
    return (
      <Dialog title="Weiterleitung bestätigen" onClose={() => setConfirming(false)}>
        <ForwardWarning rule={clean} accounts={accounts} />
        <div className="flex flex-wrap justify-end gap-2">
          <Btn onClick={() => setConfirming(false)}>Zurück</Btn>
          <Btn variant="primary" icon={Forward} disabled={busy} onClick={() => void save(true)}>
            Ja, immer weiterleiten
          </Btn>
        </div>
      </Dialog>
    );
  }

  return (
    <Dialog title={edit.id === null ? "Neue Regel" : "Regel bearbeiten"} onClose={onClose}>
      {edit.byNau && (
        <p className="flex items-center gap-2.5 text-sm text-nau-fg-dim">
          <NauBadge /> Vorschlag von Nau. Gilt erst, wenn du speicherst.
        </p>
      )}
      {edit.id === null && !edit.byNau && (
        <div className="flex gap-2">
          <input
            value={describe}
            onChange={(e) => setDescribe(e.target.value)}
            onKeyDown={(e) => e.key === "Enter" && void read()}
            aria-label="Regel in eigenen Worten"
            placeholder="In eigenen Worten: Rechnungen in den Ordner Belege"
            className={inputClass}
          />
          <Btn disabled={!describe.trim() || reading} onClick={() => void read()}>
            {reading ? "Liest …" : "Ausfüllen"}
          </Btn>
        </div>
      )}

      <Labeled label="Name">
        <input value={fields.name} maxLength={120} onChange={(e) => patch({ name: e.target.value })} placeholder={conditions || "Zum Beispiel: Rechnungen"} className={inputClass} />
      </Labeled>
      {accounts.length > 1 && (
        <Labeled label="Postfach">
          <Select value={fields.accountId ?? ""} onChange={(v) => patch({ accountId: v ? Number(v) : null })}>
            <option value="">Alle Postfächer</option>
            {accounts.map((a) => (
              <option key={a.id} value={a.id}>
                {a.name} ({a.address})
              </option>
            ))}
          </Select>
        </Labeled>
      )}

      <fieldset className="grid gap-3">
        <legend className="mb-2 font-semibold">Wenn alles davon zutrifft</legend>
        <div className="grid gap-3 lg:grid-cols-2">
          <Labeled label="Absender-Adresse">
            <input value={fields.fromAddress ?? ""} inputMode="email" autoCapitalize="off" onChange={(e) => patch({ fromAddress: e.target.value })} className={inputClass} />
          </Labeled>
          <Labeled label="Absender-Domain">
            <input value={fields.fromDomain ?? ""} autoCapitalize="off" placeholder="beispiel.de" onChange={(e) => patch({ fromDomain: e.target.value })} className={inputClass} />
          </Labeled>
          <Labeled label="Betreff enthält">
            <input value={fields.subjectContains ?? ""} onChange={(e) => patch({ subjectContains: e.target.value })} className={inputClass} />
          </Labeled>
          <Labeled label="Empfänger enthält">
            <input value={fields.toContains ?? ""} autoCapitalize="off" onChange={(e) => patch({ toContains: e.target.value })} className={inputClass} />
          </Labeled>
        </div>
      </fieldset>

      <fieldset className="grid gap-3">
        <legend className="mb-2 font-semibold">Dann</legend>
        <div className="grid gap-3 lg:grid-cols-2">
          <Labeled label="Verschieben nach">
            <Select value={fields.moveToFolder ?? ""} onChange={(v) => patch({ moveToFolder: v || null })}>
              <option value="">Nicht verschieben</option>
              {paths.map((p) => (
                <option key={p} value={p}>
                  {p === "INBOX" ? "Posteingang" : p}
                </option>
              ))}
            </Select>
          </Labeled>
          <Labeled label="Einstufen als">
            <Select value={fields.setImportance ?? ""} onChange={(v) => patch({ setImportance: (v || null) as RuleFields["setImportance"] })}>
              <option value="">Nau entscheidet</option>
              <option value="high">Wichtig</option>
              <option value="normal">Normal</option>
              <option value="low">Unwichtig</option>
            </Select>
          </Labeled>
        </div>
        <Check checked={fields.markSeen} onChange={(markSeen) => patch({ markSeen })}>
          Als gelesen markieren
        </Check>
        <Check checked={forward} onChange={setForward}>
          Weiterleiten
        </Check>
        {forward && (
          <Labeled label="Weiterleiten an">
            <input value={fields.forwardTo ?? ""} type="email" autoCapitalize="off" placeholder="name@beispiel.de" onChange={(e) => patch({ forwardTo: e.target.value })} className={inputClass} />
          </Labeled>
        )}
      </fieldset>

      {conditions && hits.data && (
        <p className="text-sm text-nau-fg-dim" role="status">
          {hits.data.count === 0
            ? "Im Posteingang trifft das gerade auf keine Mail zu."
            : `Trifft gerade auf ${hits.data.count === 1 ? "1 Mail" : `${hits.data.count} Mails`} im Posteingang zu, zum Beispiel „${hits.data.examples[0]?.subject}“ von ${hits.data.examples[0]?.from}.`}
        </p>
      )}
      {assistant && (
        <Check checked={applyNow} onChange={setApplyNow}>
          Auch auf vorhandene Mails anwenden{forward ? " (ohne Weiterleitung)" : ""}
        </Check>
      )}
      {error && (
        <p role="alert" className="text-sm text-nau-danger">
          {error}
        </p>
      )}
      <div className="flex justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn variant="primary" disabled={busy} onClick={() => void save(false)}>
          {busy ? "Speichert …" : forward ? "Weiter" : "Speichern"}
        </Btn>
      </div>
    </Dialog>
  );
}

/** Bestätigung für eine Regel, deren Weiterleitung noch ruht (z. B. von Nau im Chat angelegt). */
export function ConfirmForwardDialog({ rule, onClose, onDone }: { rule: MailRule; onClose: () => void; onDone?: () => void }) {
  const queryClient = useQueryClient();
  const toast = useToast();
  const { accounts } = useMailAccounts();
  const [busy, setBusy] = useState(false);
  const confirm = async () => {
    setBusy(true);
    try {
      await confirmRuleForward(rule);
      toast("Weiterleitung ist aktiv");
      onDone?.();
      onClose();
    } catch (e) {
      toast(errorText(e));
      setBusy(false);
    }
    void queryClient.invalidateQueries({ queryKey: mailKeys.rules });
  };
  return (
    <Dialog title="Weiterleitung bestätigen" onClose={onClose}>
      <ForwardWarning rule={rule} accounts={accounts} />
      <div className="flex flex-wrap justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn variant="primary" icon={Forward} disabled={busy} onClick={() => void confirm()}>
          Ja, immer weiterleiten
        </Btn>
      </div>
    </Dialog>
  );
}

function ForwardWarning({ rule, accounts }: { rule: RuleFields; accounts: MailAccount[] }) {
  const account = accounts.find((a) => a.id === rule.accountId);
  return (
    <div className="grid gap-3 text-[15px] leading-relaxed">
      <p>
        Neue Mails, bei denen gilt: <b>{describeConditions(rule)}</b>
        {account && <> (Postfach {account.name})</>}, gehen künftig automatisch und ohne Rückfrage an
      </p>
      <p className="rounded-xl border border-nau-accent/45 bg-nau-accent/[0.08] px-4 py-3 text-lg font-semibold [overflow-wrap:anywhere]">{rule.forwardTo}</p>
      <p className="flex gap-2.5 text-sm text-nau-fg-dim">
        <TriangleAlert size={17} className="mt-0.5 shrink-0" />
        Mit Text und Anhängen. Prüf die Adresse genau. Schon vorhandene Mails werden nicht weitergeleitet.
      </p>
    </div>
  );
}

function Labeled({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <label className="grid min-w-0 gap-1.5 text-[13px] text-nau-fg-dim">
      {label}
      {children}
    </label>
  );
}

function Select({ value, onChange, children }: { value: string | number; onChange: (v: string) => void; children: React.ReactNode }) {
  return (
    <select value={value} onChange={(e) => onChange(e.target.value)} className={cn(inputClass, "cursor-pointer [&>option]:bg-[#1a1a1c]")}>
      {children}
    </select>
  );
}

function Check({ checked, onChange, children }: { checked: boolean; onChange: (v: boolean) => void; children: React.ReactNode }) {
  return (
    <label className="flex min-h-9 cursor-pointer items-center gap-3 text-[15px]">
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} className="h-5 w-5 cursor-pointer accent-[#facc15]" />
      <span>{children}</span>
    </label>
  );
}

function useDebounced<T>(value: T, ms: number): T {
  const [settled, setSettled] = useState(value);
  useEffect(() => {
    const id = window.setTimeout(() => setSettled(value), ms);
    return () => window.clearTimeout(id);
  }, [value, ms]);
  return settled;
}
