import { useRef, useState, type ReactNode, type TouchEvent } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { parseISO } from "date-fns";
import { CalendarDays, CalendarPlus, Forward, ListFilter, Mail, Pencil, Send, TriangleAlert, X } from "lucide-react";
import { deleteMailRule, dismissRuleProposal, type MailDraft, type MailItem, type MailRule, type RuleProposal } from "@/api/mail";
import type { Notice } from "@/api/notifications";
import {
  addSuggestionToCalendar, dismissSuggestion, EVENT_CONFIRMATION, pickSuggestionSlot, sendSuggestion, type SuggestionDto,
} from "@/api/suggestions";
import { Btn, IconButton, inputClass, NauBadge, type IconType } from "@/components/nau/ui";
import { queryKeys, useInvalidateCalendar } from "@/hooks/queries";
import { useMailState } from "@/lib/mailContext";
import { applyProposal, describeActions, describeConditions, itemRef, senderName, splitQuote } from "@/lib/mailText";
import { useNavigation } from "@/lib/navigation";
import { formatSlotRange } from "@/lib/slotFormat";
import { errorText, useToast } from "@/lib/toastContext";
import { cn } from "@/lib/utils";

interface CardProps {
  /** „1 von 4“, wenn weitere warten. */
  position: string | null;
  mobile: boolean;
  /** Im Stapel hinter der ersten: nur Titel, ein Klick holt sie nach vorn. */
  compact: boolean;
  onExpand: () => void;
  /** Nur ausblenden; bleibt über das „N“ erreichbar. */
  onLater: () => void;
  /** Erledigt: verschwindet, die nächste rückt nach. */
  onDone: () => void;
  onHide: () => void;
}

const LEAVE_MS = 240;

/** Rahmen einer Karte: fährt am Handy von oben herein, erledigt sie sich, fährt sie wieder hinaus. */
function useCard({ mobile, position, compact, onExpand, onLater, onDone }: CardProps) {
  const toast = useToast();
  const [leaving, setLeaving] = useState(false);
  const [busy, setBusy] = useState(false);
  const [dy, setDy] = useState(0);
  const start = useRef<number | null>(null);

  const leave = (then: () => void) => {
    setLeaving(true);
    window.setTimeout(then, LEAVE_MS);
  };
  const run = async (work: () => Promise<unknown>, success?: string) => {
    if (busy) return;
    setBusy(true);
    try {
      await work();
      if (success) toast(success);
      leave(onDone);
    } catch (e) {
      toast(errorText(e));
      setBusy(false);
    }
  };

  const frame = (p: { icon?: IconType; title: string; meta?: string | null; children?: ReactNode; actions: ReactNode }) => compact && !leaving ? (
    <section className="flex items-center rounded-2xl border border-nau-line-strong bg-[#1a1a1c] pr-1.5 font-sans text-nau-fg shadow-[0_10px_30px_rgba(0,0,0,0.7)] motion-safe:animate-nau-mech-open">
      <button type="button" onClick={onExpand} className="flex min-w-0 flex-1 cursor-pointer items-center gap-3 rounded-2xl py-3 pl-4 text-left">
        <NauBadge />
        <span className="min-w-0">
          <span className="block truncate text-sm font-semibold">{p.title}</span>
          {p.meta && <span className="block truncate text-[13px] text-nau-fg-dim">{p.meta}</span>}
        </span>
      </button>
      <IconButton icon={X} label="Später" size={16} onClick={() => leave(onLater)} />
    </section>
  ) : (
    <section
      aria-label={p.title}
      onTouchStart={(e: TouchEvent) => {
        start.current = mobile && !(e.target as Element).closest("textarea, .overflow-y-auto") ? e.touches[0].clientY : null;
      }}
      onTouchMove={(e: TouchEvent) => start.current !== null && setDy(Math.min(0, e.touches[0].clientY - start.current))}
      onTouchEnd={() => {
        if (dy < -50) leave(onLater);
        setDy(0);
        start.current = null;
      }}
      style={dy !== 0 ? { transform: `translateY(${dy}px)` } : undefined}
      className={cn(
        "grid gap-3 rounded-[20px] border border-nau-line-strong bg-[#1a1a1c] p-4 font-sans text-nau-fg shadow-[0_20px_60px_#000]",
        dy === 0 && "transition-[transform,opacity] duration-[240ms] ease-in motion-reduce:transition-none",
        leaving && "-translate-y-[130%] opacity-0",
        !leaving && (mobile ? "motion-safe:animate-nau-drop" : "motion-safe:animate-nau-mech-open"),
      )}
    >
      <div className="flex items-start gap-3">
        <NauBadge className="mt-0.5" />
        <div className="min-w-0 flex-1">
          <h2 className="font-semibold leading-snug [overflow-wrap:anywhere]">{p.title}</h2>
          {(p.meta || position) && <p className="text-[13px] text-nau-fg-dim">{[p.meta, position].filter(Boolean).join(", ")}</p>}
        </div>
        <IconButton icon={X} label="Später" size={17} className="-mr-2 -mt-2" onClick={() => leave(onLater)} />
      </div>
      {p.children}
      <div className="flex flex-wrap gap-2">{p.actions}</div>
    </section>
  );
  return { frame, run, busy };
}

const SOURCES: Record<string, string> = { imap: "aus einer Mail", whatsapp: "aus WhatsApp", matrix: "aus Matrix" };
const CHANNELS: Record<string, string> = { imap: "per Mail", whatsapp: "per WhatsApp", matrix: "per Matrix" };

export function SuggestionCard({ suggestion, ...base }: CardProps & { suggestion: SuggestionDto }) {
  const { frame, run, busy } = useCard(base);
  const { showDay } = useNavigation();
  const queryClient = useQueryClient();
  const invalidateCalendar = useInvalidateCalendar();
  const toast = useToast();
  const [picked, setPicked] = useState(suggestion.pickedSlot);
  const [draft, setDraft] = useState(suggestion.draftReply);
  const [picking, setPicking] = useState(false);
  const isEvent = suggestion.intent === EVENT_CONFIRMATION;
  const source = SOURCES[suggestion.source] ?? suggestion.source;
  const slot = suggestion.slots[picked ?? 0];

  const pick = async (index: number) => {
    setPicking(true);
    try {
      const updated = await pickSuggestionSlot(suggestion.id, index);
      setPicked(updated.pickedSlot);
      setDraft(updated.draftReply);
    } catch (e) {
      toast(errorText(e));
    } finally {
      setPicking(false);
    }
  };
  const day = slot?.start ?? suggestion.relatedEvent?.start;
  const inCalendar = day && (
    <Btn
      icon={CalendarDays}
      onClick={() => {
        base.onHide();
        showDay(parseISO(day));
      }}
    >
      Im Kalender
    </Btn>
  );
  const reject = (
    <Btn variant="quiet" disabled={busy} onClick={() => void run(() => dismissSuggestion(suggestion.id))}>
      Ablehnen
    </Btn>
  );

  if (isEvent) {
    return frame({
      title: suggestion.topic ?? "Termin erkannt",
      meta: [suggestion.requester, source].filter(Boolean).join(", "),
      children: slot && (
        <p className="text-[15px]">
          {formatSlotRange(slot)}
          {suggestion.eventLocation && <span className="block text-sm text-nau-fg-dim">{suggestion.eventLocation}</span>}
        </p>
      ),
      actions: (
        <>
          <Btn
            variant="primary"
            icon={CalendarPlus}
            disabled={busy}
            onClick={() =>
              void run(async () => {
                await addSuggestionToCalendar(suggestion.id);
                invalidateCalendar();
              }, "Termin eingetragen")
            }
          >
            Eintragen
          </Btn>
          {inCalendar}
          {reject}
        </>
      ),
    });
  }

  return frame({
    title: suggestion.topic ?? "Terminanfrage",
    meta: [suggestion.requester, source].filter(Boolean).join(", "),
    children: (
      <>
        {suggestion.quotedText && <p className="line-clamp-3 text-sm text-nau-fg-dim">{suggestion.quotedText.replace(/^Subject: ([^\n]*)\n+/, "„$1“ ").replace(/^Subject: /, "")}</p>}
        {suggestion.relatedEvent && (
          <p className="text-[15px]">
            {suggestion.relatedEvent.title}
            <span className="block text-sm text-nau-fg-dim">{suggestion.relatedEvent.when}</span>
          </p>
        )}
        {suggestion.contextNote && <p className="text-sm">{suggestion.contextNote}</p>}
        {suggestion.slots.length > 0 && (
          <div className="grid gap-1.5" role="group" aria-label="Zeit wählen">
            {suggestion.slots.map((s, i) => (
              <button
                key={s.start}
                type="button"
                aria-pressed={picked === i}
                disabled={picking || busy}
                onClick={() => void pick(i)}
                className={cn(
                  "min-h-11 cursor-pointer rounded-[11px] border px-3 py-1.5 text-left text-sm transition-colors lg:min-h-10",
                  picked === i ? "border-nau-accent bg-nau-accent/[0.13] text-nau-accent" : "border-nau-line hover:border-nau-line-strong",
                )}
              >
                {formatSlotRange(s)}
                {s.note && <span className="block text-[13px] text-nau-fg-dim">{s.note}</span>}
              </button>
            ))}
          </div>
        )}
        {(picked !== null || suggestion.slots.length === 0) && (
          <textarea
            value={draft}
            onChange={(e) => setDraft(e.target.value)}
            rows={4}
            aria-label="Antwort"
            className={cn(inputClass, "h-auto resize-none py-2.5 leading-relaxed")}
          />
        )}
      </>
    ),
    actions: (
      <>
        {(picked !== null || suggestion.slots.length === 0) && (
          <Btn
            variant="primary"
            icon={Send}
            disabled={busy || picking || !draft.trim()}
            onClick={() =>
              void run(async () => {
                await sendSuggestion(suggestion.id, draft);
                void queryClient.invalidateQueries({ queryKey: queryKeys.mailPrefix });
              }, `Antwort ${CHANNELS[suggestion.source] ?? ""} gesendet`)
            }
          >
            Senden
          </Btn>
        )}
        {inCalendar}
        {reject}
      </>
    ),
  });
}

export function WaitingCard({ mail, dismiss, ...base }: CardProps & { mail: MailItem; dismiss: () => Promise<void> }) {
  const { frame, run, busy } = useCard(base);
  const { navigate } = useNavigation();
  const { setOpenMail } = useMailState();
  return frame({
    title: `Antwort an ${senderName(mail)}`,
    meta: mail.subject,
    children: <p className="line-clamp-3 text-sm text-[#c9c9c4]">{mail.reason ?? mail.snippet}</p>,
    actions: (
      <>
        <Btn
          variant="primary"
          icon={Pencil}
          onClick={() => {
            base.onHide();
            navigate("mail");
            setOpenMail(itemRef(mail));
          }}
        >
          Entwurf ansehen
        </Btn>
        <Btn variant="quiet" disabled={busy} onClick={() => void run(dismiss)}>
          Keine Antwort nötig
        </Btn>
      </>
    ),
  });
}

export function ForwardCard({ rule, onConfirm, ...base }: CardProps & { rule: MailRule; onConfirm: () => void }) {
  const { frame } = useCard(base);
  return frame({
    title: `Automatisch an ${rule.forwardTo} weiterleiten?`,
    meta: `Regel „${rule.name}“`,
    children: <p className="text-sm text-[#c9c9c4]">Wenn {describeConditions(rule)}. Bis du bestätigst, wird nichts weitergeleitet.</p>,
    actions: (
      <Btn variant="primary" icon={Forward} onClick={onConfirm}>
        Prüfen und bestätigen
      </Btn>
    ),
  });
}

export function ProposalCard({ proposal, rule, ...base }: CardProps & { proposal: RuleProposal; rule?: MailRule }) {
  const { frame, run, busy } = useCard(base);
  const { editRule } = useMailState();
  const { change } = proposal;
  const deletes = proposal.kind === "delete";
  const fields = applyProposal(change, rule);
  const enabled = typeof change.enabled === "boolean" ? change.enabled : undefined;
  return frame({
    title: deletes ? `Regel „${rule?.name ?? "unbekannt"}“ löschen?` : proposal.kind === "update" ? `Regel „${fields.name}“ ändern?` : `Neue Regel „${fields.name}“?`,
    meta: "Vorschlag aus dem Chat",
    children: !deletes && (
      <p className="text-sm text-[#c9c9c4]">
        {describeConditions(fields)}: {describeActions(fields)}
        {enabled !== undefined && enabled !== rule?.enabled && (enabled ? ". Wird eingeschaltet" : ". Wird ausgeschaltet")}
      </p>
    ),
    actions: (
      <>
        {deletes ? (
          <Btn
            variant="primary"
            disabled={busy || !rule}
            onClick={() =>
              void run(async () => {
                await deleteMailRule(rule!.id);
                await dismissRuleProposal(proposal.id);
              }, "Regel gelöscht")
            }
          >
            Löschen
          </Btn>
        ) : (
          <Btn
            variant="primary"
            icon={ListFilter}
            onClick={() =>
              editRule({
                id: rule?.id ?? null,
                fields,
                proposalId: proposal.id,
                byNau: true,
                enabled,
                applyToExisting: change.apply_to_existing === true,
              })
            }
          >
            Ansehen
          </Btn>
        )}
        <Btn variant="quiet" disabled={busy} onClick={() => void run(() => dismissRuleProposal(proposal.id))}>
          Ablehnen
        </Btn>
      </>
    ),
  });
}

export function FailedCard({ draft, ...base }: CardProps & { draft: MailDraft }) {
  const { frame } = useCard(base);
  const { navigate } = useNavigation();
  const { openComposer } = useMailState();
  return frame({
    title: "Mail wurde nicht gesendet",
    meta: draft.content.subject || "ohne Betreff",
    children: (
      <p className="flex gap-2 text-sm text-nau-danger">
        <TriangleAlert size={16} className="mt-0.5 shrink-0" />
        <span className="min-w-0 [overflow-wrap:anywhere]">{draft.error}</span>
      </p>
    ),
    actions: (
      <Btn
        variant="primary"
        icon={Pencil}
        onClick={() => {
          base.onHide();
          navigate("mail");
          const { bodyHtml, attachments, ...content } = draft.content;
          void attachments;
          openComposer({ id: draft.id, content: { ...content, ...splitQuote(bodyHtml) }, storedFiles: draft.attachmentNames, inline: false });
        }}
      >
        Entwurf öffnen
      </Btn>
    ),
  });
}

/** Neue Mail oder anstehender Termin. */
export function NoticeCard({ notice, onOpen, ...base }: CardProps & { notice: Notice; onOpen: () => void }) {
  const { frame, run, busy } = useCard(base);
  const mail = notice.kind === "mail";
  return frame({
    title: notice.title,
    meta: notice.body,
    actions: (
      <Btn variant="primary" icon={mail ? Mail : CalendarDays} disabled={busy} onClick={() => void run(async () => onOpen())}>
        {mail ? "Öffnen" : "Im Kalender zeigen"}
      </Btn>
    ),
  });
}
