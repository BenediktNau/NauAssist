import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import {
  Archive, ArrowLeft, CalendarDays, Code, Download, Ellipsis, FolderInput, Forward, ListFilter, Mail, MailQuestionMark, Paperclip,
  Reply, ReplyAll, ShieldAlert, Star, Trash2,
} from "lucide-react";
import { attachmentUrl, dismissWaiting, sendMail, unscheduleDraft, type FullMail, type MailAccount, type MailItem, type MailRef } from "@/api/mail";
import { addSuggestionToCalendar, type SuggestionDto } from "@/api/suggestions";
import { Btn, IconButton, Menu, NauBadge } from "@/components/nau/ui";
import { mailKeys, useFullMail, useMailActions, useReplySuggestions } from "@/hooks/useMail";
import { useInvalidateCalendar, queryKeys } from "@/hooks/queries";
import { useMailState } from "@/lib/mailContext";
import {
  emptyRule, fileSize, forwardContent, initials, joinQuote, longDate, needsLayout, personName, replyContent, senderName, shortDate, textToHtml,
} from "@/lib/mailText";
import { cn } from "@/lib/utils";
import { useNau } from "@/lib/nauContext";
import { errorText, useToast } from "@/lib/toastContext";
import { formatSlotRange } from "@/lib/slotFormat";
import { Composer } from "./Composer";
import { MailBody } from "./MailBody";
import { ReplyCard } from "./ReplyCard";
import { UnsubscribeBar } from "./UnsubscribeBar";

interface MailReaderProps {
  mailRef: MailRef | null;
  accounts: MailAccount[];
  /** Offene Terminvorschläge — die zu dieser Mail stehen darunter. */
  suggestions: SuggestionDto[];
  mobile: boolean;
  onBack: () => void;
  onMove: (items: MailItem[], anchor: DOMRect) => void;
  /** Mail verlässt den Ordner: weiter zur nächsten. */
  onLeave: (m: MailItem) => void;
  onShowInCalendar: (s: SuggestionDto) => void;
}

export function MailReader({ mailRef, accounts, suggestions, mobile, onBack, onMove, onLeave, onShowInCalendar }: MailReaderProps) {
  const mail = useFullMail(mailRef);
  if (!mailRef) {
    return (
      <div className="grid h-full place-content-center gap-3 text-center text-sm text-nau-fg-dim">
        <Mail size={34} className="mx-auto" />
        Wähl eine Mail aus der Liste.
      </div>
    );
  }
  if (!mail.data) {
    return (
      <div className="flex h-full flex-col font-sans">
        <div className="flex h-[54px] shrink-0 items-center border-b border-nau-line px-1 lg:px-3">
          {mobile && <IconButton icon={ArrowLeft} size={22} label="Zurück" onClick={onBack} />}
        </div>
        {mail.error ? (
          <div className="m-auto grid justify-items-center gap-4 px-8 text-center text-sm text-nau-fg-dim">
            {mail.error.message}
            <Btn onClick={() => void mail.refetch()}>Erneut laden</Btn>
          </div>
        ) : (
          <div role="status" aria-label="Lade Mail" className="mx-auto grid w-full max-w-[740px] gap-4 p-6 motion-safe:animate-nau-pulse">
            <div className="h-6 w-3/5 rounded bg-white/[0.07]" />
            <div className="h-4 w-2/5 rounded bg-white/[0.05]" />
            <div className="mt-4 h-40 rounded-xl bg-white/[0.04]" />
          </div>
        )}
      </div>
    );
  }
  return (
    <Loaded
      key={`${mailRef.accountId}|${mailRef.folder}|${mailRef.uid}`}
      mail={mail.data}
      {...{ accounts, suggestions, mobile, onBack, onMove, onLeave, onShowInCalendar }}
    />
  );
}

type LoadedProps = Omit<MailReaderProps, "mailRef"> & { mail: FullMail };

function Loaded({ mail, accounts, suggestions, mobile, onBack, onMove, onLeave, onShowInCalendar }: LoadedProps) {
  const m = mail.message;
  const queryClient = useQueryClient();
  const toast = useToast();
  const actions = useMailActions();
  const { composer, openComposer, editRule } = useMailState();
  const nau = useNau();
  const [menuAt, setMenuAt] = useState<DOMRect | null>(null);
  const [plain, setPlain] = useState(false);
  const [people, setPeople] = useState(false);
  const designed = !plain && !!mail.html && needsLayout(mail.html);
  const account = accounts.find((a) => a.id === m.accountId);
  const own = accounts.map((a) => a.address);
  const outgoing = own.includes(m.fromAddress);
  const inline = !mobile && composer?.inline && composer.content.refUid === m.uid && composer.content.refFolder === m.folder;
  const replies = useReplySuggestions(m, m.needsReply && !outgoing);
  const event = suggestions.find((s) => s.mailMessageId && s.mailMessageId.replace(/[<>]/g, "") === m.messageId);

  const reply = (text = "", all = false) => {
    const content = replyContent(mail, all, own);
    openComposer({ content: { ...content, body: text ? textToHtml(text) : "" }, inline: true });
    if (mobile) nau.setOpen(false);
  };
  const forward = () => openComposer({ content: forwardContent(mail), inline: false });

  const sendNow = async (text: string) => {
    const { body, quote, ...content } = replyContent(mail, false, own);
    void body;
    try {
      const sent = await sendMail(null, { ...content, bodyHtml: joinQuote(textToHtml(text), quote) }, null);
      markAnswered();
      toast(`Wird an ${content.to} gesendet`, {
        label: "Rückgängig",
        run: () =>
          void unscheduleDraft(sent.id)
            .then(() => openComposer({ id: sent.id, content: { ...content, body: textToHtml(text), quote }, inline: true }))
            .catch((e: unknown) => toast(errorText(e))),
      });
    } catch (e) {
      toast(errorText(e));
    }
  };
  const markAnswered = () => {
    queryClient.setQueryData<FullMail>([...mailKeys.message, `${m.accountId}|${m.folder}|${m.uid}`], (d) =>
      d && { ...d, message: { ...d.message, answered: true, needsReply: false } });
  };

  const dismissReply = async () => {
    try {
      await dismissWaiting(m);
      void queryClient.invalidateQueries({ queryKey: queryKeys.mailPrefix });
    } catch (e) {
      toast(errorText(e));
    }
  };

  const leave = (run: (items: MailItem[]) => Promise<void>) => {
    onLeave(m);
    void run([m]);
  };
  const unread = () => {
    void actions.setFlags([m], { seen: false });
    if (mobile) onBack();
    toast("Als ungelesen markiert");
  };

  return (
    <div className="flex h-full min-h-0 flex-col font-sans" data-no-swipe>
      <div className="flex h-[54px] shrink-0 items-center gap-0.5 border-b border-nau-line px-1 lg:px-3">
        {mobile ? (
          <IconButton icon={ArrowLeft} size={22} label="Zurück" onClick={onBack} />
        ) : (
          <>
            <IconButton icon={Archive} label="Archivieren (E)" onClick={() => leave(actions.archive)} />
            <IconButton icon={Trash2} label="Löschen" onClick={() => leave(actions.trash)} />
            <IconButton icon={FolderInput} label="Verschieben" onClick={(e) => onMove([m], e.currentTarget.getBoundingClientRect())} />
            <IconButton icon={Mail} label="Als ungelesen markieren" onClick={unread} />
          </>
        )}
        <span className="flex-1" />
        <IconButton icon={Star} active={m.flagged} label={m.flagged ? "Markierung entfernen" : "Markieren"} onClick={() => void actions.setFlags([m], { flagged: !m.flagged })} />
        {!mobile && <IconButton icon={Forward} label="Weiterleiten" onClick={forward} />}
        <IconButton icon={Ellipsis} label="Mehr" onClick={(e) => setMenuAt(e.currentTarget.getBoundingClientRect())} />
        {!mobile && (
          <Btn variant="primary" icon={Reply} className="ml-2" title="Antworten (R)" onClick={() => reply()}>
            Antworten
          </Btn>
        )}
      </div>

      <div className="min-h-0 flex-1 overflow-y-auto overscroll-contain px-4 pb-[170px] pt-[18px] lg:px-10 lg:pb-10 lg:pt-6">
        {/* Gestaltete Mails brauchen Platz, Text liest sich in kurzen Zeilen besser. */}
        <div className={cn("mx-auto grid grid-cols-[minmax(0,1fr)] gap-[18px]", designed ? "max-w-[1040px]" : "max-w-[740px]")}>
          <h1 className="text-[23px] font-semibold leading-tight tracking-tight [overflow-wrap:anywhere] [text-wrap:balance]">{m.subject || "(ohne Betreff)"}</h1>

          <div className="flex items-start gap-3">
            <span className="grid h-9 w-9 shrink-0 place-items-center rounded-[11px] bg-[#2a2a2d] text-[13px] font-semibold">{initials(senderName(m))}</span>
            <button type="button" onClick={() => setPeople((v) => !v)} aria-expanded={people} className="min-w-0 flex-1 cursor-pointer rounded-none text-left">
              <span className="block truncate font-semibold">{senderName(m)}</span>
              {people ? (
                <span className="grid gap-0.5 text-[13px] text-nau-fg-dim [overflow-wrap:anywhere]">
                  <span>Von {m.fromAddress}</span>
                  {mail.to.length > 0 && <span>An {mail.to.map((p) => (p.name ? `${p.name} <${p.address}>` : p.address)).join(", ")}</span>}
                  {mail.cc.length > 0 && <span>Cc {mail.cc.map((p) => (p.name ? `${p.name} <${p.address}>` : p.address)).join(", ")}</span>}
                  <span>{longDate(m.receivedAt)} Uhr</span>
                </span>
              ) : (
                <span className="flex items-center gap-1.5 text-[13px] text-nau-fg-dim">
                  {accounts.length > 1 && account && <span className="h-2 w-2 shrink-0 rounded-full" style={{ background: account.color }} />}
                  <span className="truncate">
                    an {mail.to.slice(0, 2).map(personName).join(", ") || account?.address}
                    {mail.to.length + mail.cc.length > 2 && ` und ${mail.to.length + mail.cc.length - 2} weitere`}
                  </span>
                </span>
              )}
            </button>
            <time title={longDate(m.receivedAt)} className="shrink-0 text-[13px] text-nau-fg-dim">{shortDate(m.receivedAt)}</time>
          </div>

          {mail.unsubscribe && !outgoing && <UnsubscribeBar mail={m} info={mail.unsubscribe} onTrashed={() => onLeave(m)} />}

          <MailBody text={mail.text} html={mail.html} subject={m.subject} plain={plain} />

          {mail.attachments.length > 0 && (
            <div className="flex flex-wrap gap-2">
              {mail.attachments.map((a) => (
                <a
                  key={a.partId}
                  href={attachmentUrl(m, a.partId)}
                  download={a.fileName}
                  className="inline-flex min-h-11 max-w-full items-center gap-2.5 rounded-[11px] border border-nau-line px-3.5 text-[13px] hover:border-nau-line-strong lg:min-h-10"
                >
                  <Paperclip size={16} className="shrink-0" />
                  <span className="min-w-0 truncate">{a.fileName}</span>
                  <span className="shrink-0 text-nau-fg-dim">{fileSize(a.size)}</span>
                  <Download size={15} className="shrink-0 text-nau-fg-dim" />
                </a>
              ))}
            </div>
          )}

          {event && <EventRow suggestion={event} onShow={() => onShowInCalendar(event)} />}

          {inline && composer ? (
            <Composer key={composer.key} init={composer} accounts={accounts} mobile={false} />
          ) : (
            m.needsReply && !outgoing && (
              <ReplyCard
                reason={m.reason}
                options={replies.data}
                loading={replies.isFetching}
                error={replies.error ? replies.error.message : replies.data?.length === 0 ? "Nau hat keinen Vorschlag." : null}
                onEdit={(text) => reply(text)}
                onSend={(text) => void sendNow(text)}
                onRetry={() => void replies.refetch()}
                onDismiss={() => void dismissReply()}
              />
            )
          )}
          {!inline && !mobile && !m.needsReply && (
            <div className="flex flex-wrap gap-2">
              <Btn icon={Reply} onClick={() => reply()}>Antworten</Btn>
              {mail.to.length + mail.cc.length > 1 && <Btn icon={ReplyAll} onClick={() => reply("", true)}>Allen antworten</Btn>}
              <Btn icon={Forward} onClick={forward}>Weiterleiten</Btn>
            </div>
          )}
        </div>
      </div>

      {mobile && (
        <div className="absolute inset-x-3 bottom-[calc(0.75rem+env(safe-area-inset-bottom))] grid gap-2.5">
          <button
            type="button"
            onClick={() => nau.setOpen(true)}
            className="flex min-h-12 w-full cursor-pointer items-center gap-2.5 rounded-full border border-nau-accent/45 bg-[#1b190e] pl-4 pr-1.5 text-left text-[15px] text-[#e9dfb4] shadow-[0_8px_28px_rgba(0,0,0,0.6)]"
          >
            <span className="flex-1">Frag Nau zu dieser Mail</span>
            <NauBadge className="h-9 w-9 rounded-full text-sm" />
          </button>
          <div className="nau-glass flex items-center gap-0.5 rounded-full p-1.5 shadow-[0_10px_36px_rgba(0,0,0,0.55)]">
            <IconButton icon={Archive} size={21} label="Archivieren" onClick={() => leave(actions.archive)} />
            <IconButton icon={Trash2} size={21} label="Löschen" onClick={() => leave(actions.trash)} />
            <IconButton icon={FolderInput} size={21} label="Verschieben" onClick={(e) => onMove([m], e.currentTarget.getBoundingClientRect())} />
            <Btn variant="primary" icon={Reply} className="ml-auto rounded-full" onClick={() => reply()}>
              Antworten
            </Btn>
          </div>
        </div>
      )}

      {menuAt && (
        <Menu
          anchor={menuAt}
          onClose={() => setMenuAt(null)}
          items={[
            { icon: Reply, label: "Antworten", onSelect: () => reply() },
            { icon: ReplyAll, label: "Allen antworten", onSelect: () => reply("", true) },
            { icon: Forward, label: "Weiterleiten", onSelect: forward },
            { icon: Mail, label: "Als ungelesen markieren", onSelect: unread },
            {
              icon: ListFilter,
              label: "Regel für diesen Absender",
              onSelect: () => editRule({ id: null, fields: { ...emptyRule(m.accountId), name: senderName(m), fromAddress: m.fromAddress } }),
            },
            {
              icon: Forward,
              label: "Absender immer weiterleiten",
              onSelect: () =>
                editRule({ id: null, fields: { ...emptyRule(m.accountId), name: `${senderName(m)} weiterleiten`, fromAddress: m.fromAddress, forwardTo: "" } }),
            },
            ...(m.needsReply ? [{ icon: MailQuestionMark, label: "Braucht keine Antwort", onSelect: () => void dismissReply() }] : []),
            ...(mail.html ? [{ icon: Code, label: plain ? "Original anzeigen" : "Nur Text anzeigen", onSelect: () => setPlain((v) => !v) }] : []),
            { icon: ShieldAlert, label: "Als Spam melden", onSelect: () => leave((i) => actions.move(i, "junk", "als Spam verschoben")) },
          ]}
        />
      )}
    </div>
  );
}

/** Termin, den Nau in dieser Mail erkannt hat. */
function EventRow({ suggestion, onShow }: { suggestion: SuggestionDto; onShow: () => void }) {
  const queryClient = useQueryClient();
  const invalidateCalendar = useInvalidateCalendar();
  const toast = useToast();
  const [busy, setBusy] = useState(false);
  const isEvent = suggestion.intent === "event_confirmation";
  if (suggestion.slots.length === 0) return null;
  const add = async () => {
    setBusy(true);
    try {
      await addSuggestionToCalendar(suggestion.id);
      toast("Termin eingetragen");
      invalidateCalendar();
      void queryClient.invalidateQueries({ queryKey: queryKeys.suggestionsPrefix });
    } catch (e) {
      toast(errorText(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className="flex flex-wrap items-center gap-2.5 text-sm">
      <CalendarDays size={18} className="shrink-0 text-nau-accent" />
      <span className="min-w-0 flex-1 basis-52">
        {suggestion.topic ?? "Termin"}, {isEvent ? formatSlotRange(suggestion.slots[0]) : `${suggestion.slots.length} mögliche Zeiten`}
      </span>
      {isEvent && (
        <Btn disabled={busy} onClick={() => void add()}>
          Eintragen
        </Btn>
      )}
      <Btn variant="quiet" onClick={onShow}>
        Im Kalender zeigen
      </Btn>
    </div>
  );
}
