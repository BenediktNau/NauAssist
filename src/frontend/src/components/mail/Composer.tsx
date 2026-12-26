import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent } from "react";
import { useQueryClient, type InfiniteData } from "@tanstack/react-query";
import {
  Bold, Clock, Italic, Link as LinkIcon, List, ListOrdered, Maximize2, Paperclip, Send, Trash2, Underline, Undo2, X,
} from "lucide-react";
import {
  deleteDraft, sendMail, unscheduleDraft, writeMail, type DraftContent, type FoundRecipient, type MailAccount, type MailRef,
  type MessagesPage, type NauDraft,
} from "@/api/mail";
import { Btn, Chip, ChipRow, Dialog, IconButton, inputClass, Menu, NauBadge } from "@/components/nau/ui";
import { mailKeys, useReplySuggestions } from "@/hooks/useMail";
import { useVisualViewport } from "@/hooks/useVisualViewport";
import { useBackLayer } from "@/lib/historyLayers";
import { useMailState, type ComposerInit, type LocalFile } from "@/lib/mailContext";
import { fileSize, joinQuote, textToHtml } from "@/lib/mailText";
import { useNau } from "@/lib/nauContext";
import { errorText, useToast } from "@/lib/toastContext";
import { cn } from "@/lib/utils";

const MAX_BYTES = 18_000_000;
const AUTOSAVE_MS = 1500;
const TONES: [string, string][] = [
  ["Kürzer", "Kürze den Text deutlich."],
  ["Förmlicher", "Formuliere den Text förmlicher."],
  ["Freundlicher", "Formuliere den Text freundlicher und wärmer."],
  ["Korrigieren", "Korrigiere nur Rechtschreibung, Grammatik und Zeichensetzung. Ändere sonst nichts."],
];

interface ComposerProps {
  init: ComposerInit;
  accounts: MailAccount[];
  mobile: boolean;
}

/**
 * Mail-Editor. Vorschläge von Nau stehen grau im leeren Feld und werden erst mit Tab bzw. „Übernehmen“
 * zu Text. Verschickt wird ausschließlich über den Senden-Knopf (mit ein paar Sekunden „Rückgängig“).
 */
export function Composer({ init, accounts, mobile }: ComposerProps) {
  const queryClient = useQueryClient();
  const toast = useToast();
  const nau = useNau();
  const { closeComposer, openComposer, stashComposer, registerComposer } = useMailState();
  const viewport = useVisualViewport(mobile);

  const [fields, setFields] = useState(() => {
    const { accountId, to, cc, bcc, subject } = init.content;
    return { accountId, to, cc, bcc, subject };
  });
  const [files, setFiles] = useState<LocalFile[]>(init.files);
  const [storedFiles, setStoredFiles] = useState(init.storedFiles);
  const [quote, setQuote] = useState(init.content.quote);
  const [showQuote, setShowQuote] = useState(init.content.mode === "forward");
  const [forwardAttachments, setForwardAttachments] = useState(init.content.forwardAttachments ?? false);
  const [copies, setCopies] = useState(Boolean(init.content.cc || init.content.bcc));
  const [hasText, setHasText] = useState(init.content.body !== "");
  const [variant, setVariant] = useState(0);
  const [prompt, setPrompt] = useState("");
  const [writing, setWriting] = useState(false);
  const [found, setFound] = useState<FoundRecipient | null>(init.byNau?.recipient ?? null);
  /** Stand vor der letzten Änderung durch Nau. */
  const [before, setBefore] = useState<string | null>(null);
  const [menuAt, setMenuAt] = useState<DOMRect | null>(null);
  const [pickTime, setPickTime] = useState(false);
  const [sending, setSending] = useState(false);

  const editor = useRef<HTMLDivElement | null>(null);
  const fileInput = useRef<HTMLInputElement | null>(null);
  const root = useRef<HTMLDivElement | null>(null);

  const sameAccount = fields.accountId === init.content.accountId;
  const isReply = init.content.mode === "reply";
  const ref = useMemo<MailRef | null>(
    () =>
      init.content.refFolder && init.content.refUid
        ? { accountId: init.content.accountId, folder: init.content.refFolder, uid: init.content.refUid }
        : null,
    [init],
  );
  const replies = useReplySuggestions(isReply ? ref : null, isReply && !hasText);
  const options = replies.data ?? [];
  const ghost = isReply && !hasText ? (options[variant]?.text ?? "") : "";

  const patch = (change: Partial<typeof fields>) => setFields((f) => ({ ...f, ...change }));

  const bodyText = () => (editor.current?.innerText ?? "").replace(/\u00a0/g, " ").trim();
  const setBody = (html: string) => {
    if (editor.current) editor.current.innerHTML = html;
    setHasText(html !== "");
    setVersion((v) => v + 1);
  };

  // --- Autospeichern ---
  const [version, setVersion] = useState(0);
  const { session } = init;
  const lastSaved = useRef<string | null>(null);
  const closed = useRef(false);

  const content = (): DraftContent => {
    // Zitat und Bezug kommen aus dem Startinhalt, der Rest aus den Feldern.
    const { body: _body, quote: _quote, ...rest } = init.content;
    void _body;
    void _quote;
    return {
      ...rest,
      ...fields,
      // Antwortbezug (Ordner, UID) gilt nur im Postfach, in dem die Mail liegt.
      ...(sameAccount ? {} : { refFolder: null, refUid: null }),
      forwardAttachments: forwardAttachments && sameAccount,
      bodyHtml: joinQuote(editor.current?.innerHTML ?? "", quote),
    };
  };
  const contentRef = useRef(content);

  const save = useCallback(() => {
    if (closed.current || !editor.current) return;
    const snapshot = contentRef.current();
    const json = JSON.stringify(snapshot);
    if (json === lastSaved.current) return;
    lastSaved.current = json;
    session.save(snapshot).then(
      () => void queryClient.invalidateQueries({ queryKey: mailKeys.drafts }),
      () => {
        lastSaved.current = null; // Die nächste Änderung bzw. das Schließen versucht es erneut.
      },
    );
  }, [queryClient, session]);

  // Startinhalt einmal setzen; danach gehört das Feld dem Nutzer.
  const start = useRef(init.content.body);
  const unsaved = useRef(init.byNau !== undefined);
  const started = useRef(false);
  useLayoutEffect(() => {
    // Kommt die Seite aus dem Verborgenen zurück, steht der Text noch da.
    if (started.current) return;
    started.current = true;
    if (editor.current) editor.current.innerHTML = start.current;
    // Was Nau im Chat geschrieben hat, ist noch nirgends gespeichert.
    if (!unsaved.current) lastSaved.current = JSON.stringify(contentRef.current());
  }, []);
  useEffect(() => {
    contentRef.current = content;
  });
  const focusBody = isReply || init.content.to !== "";
  const { inline } = init;
  const focused = useRef(false);
  useEffect(() => {
    if (focused.current) return;
    focused.current = true;
    if (focusBody && editor.current) focusEnd(editor.current);
    else root.current?.querySelector<HTMLInputElement>("input[name=to]")?.focus();
    if (inline) root.current?.scrollIntoView({ block: "nearest", behavior: "smooth" });
  }, [focusBody, inline]);

  useEffect(() => {
    const id = window.setTimeout(save, AUTOSAVE_MS);
    return () => window.clearTimeout(id);
  }, [version, fields, quote, forwardAttachments, save]);

  useEffect(() => {
    const onHide = () => document.visibilityState === "hidden" && save();
    document.addEventListener("visibilitychange", onHide);
    return () => document.removeEventListener("visibilitychange", onHide);
  }, [save]);

  const current = () => ({
    content: {
      ...init.content,
      ...fields,
      ...(sameAccount ? {} : { refFolder: null, refUid: null }),
      body: editor.current?.innerHTML ?? "",
      quote,
      forwardAttachments: forwardAttachments && sameAccount,
    },
    files,
    storedFiles,
    // Ohne Bezug zur Mail gibt es keinen Platz mehr unter ihr.
    inline: inline && sameAccount,
  });
  const currentRef = useRef(current);
  useEffect(() => {
    currentRef.current = current;
  });
  // Verschwindet der Editor (andere Mail, anderer Tab), sichern, solange das Feld noch im Dokument steht.
  useLayoutEffect(
    () => () => {
      if (closed.current) return;
      save();
      stashComposer(init.key, currentRef.current());
    },
    [init.key, save, stashComposer],
  );

  const close = () => {
    const before = lastSaved.current;
    save();
    const kept = session.id !== null || before !== lastSaved.current;
    closed.current = true;
    closeComposer();
    if (kept) toast(files.length > 0 ? "Als Entwurf gespeichert (ohne Anhänge)" : "Als Entwurf gespeichert");
  };
  useBackLayer(mobile, close);

  const accept = () => {
    if (!ghost) return;
    setBody(textToHtml(ghost));
    if (editor.current) focusEnd(editor.current);
  };

  const applyDraft = useCallback(({ text, subject, recipient }: NauDraft) => {
    setBefore(editor.current?.innerHTML ?? "");
    setBody(textToHtml(text));
    // Einen eingetragenen Empfänger ersetzt Nau nie, es schlägt den gefundenen nur vor.
    setFields((f) => ({ ...f, subject: subject || f.subject, to: f.to.trim() ? f.to : (recipient?.address ?? "") }));
    if (recipient) setFound(recipient);
  }, []);

  useEffect(
    () => registerComposer({ read: () => ({ to: fields.to, subject: fields.subject, body: bodyText() || ghost }), apply: applyDraft }),
    [registerComposer, fields.to, fields.subject, ghost, applyDraft],
  );

  const askNau = async (instruction: string) => {
    if (!instruction.trim() || writing) return;
    setWriting(true);
    try {
      const text = bodyText();
      const result = await writeMail({
        accountId: init.content.accountId,
        instruction,
        text: text || undefined,
        to: fields.to || undefined,
        refFolder: ref?.folder,
        refUid: ref?.uid,
      });
      if (closed.current) return;
      applyDraft({ ...result, subject: fields.subject.trim() ? null : result.subject });
      setPrompt("");
    } catch (e) {
      toast(errorText(e));
    } finally {
      setWriting(false);
    }
  };

  const send = async (sendAt: Date | null) => {
    if (sending) return;
    if (!fields.to.trim() && !fields.cc.trim() && !fields.bcc.trim()) {
      toast("Bitte einen Empfänger eintragen");
      root.current?.querySelector<HTMLInputElement>("input[name=to]")?.focus();
      return;
    }
    if (!bodyText() && !quote && files.length + storedFiles.length === 0) {
      toast(ghost ? "Übernimm den Vorschlag oder schreib etwas" : "Die Mail ist noch leer");
      return;
    }
    if (!fields.subject.trim() && !confirm("Ohne Betreff senden?")) return;
    setSending(true);
    const id = await session.settled();
    const draft = content();
    const { content: undoContent } = current();
    try {
      const sent = await sendMail(
        id,
        { ...draft, attachments: files.map(({ fileName, contentType, base64 }) => ({ fileName, contentType, base64 })) },
        sendAt?.toISOString() ?? null,
        storedFiles.length > 0,
      );
      closed.current = true;
      closeComposer();
      void queryClient.invalidateQueries({ queryKey: mailKeys.drafts });
      const undo = async () => {
        try {
          await unscheduleDraft(sent.id);
          openComposer({
            id: sent.id,
            content: undoContent,
            storedFiles: sent.attachmentNames,
            inline,
          });
        } catch (e) {
          toast(errorText(e));
        }
      };
      toast(
        sendAt ? `Geplant für ${sendAt.toLocaleString("de-DE", { dateStyle: "medium", timeStyle: "short" })}` : `Wird an ${fields.to || "die Empfänger"} gesendet`,
        { label: "Rückgängig", run: () => void undo() },
        // Etwas kürzer als das Fenster am Server, damit der Klick noch rechtzeitig ankommt.
        6000,
      );
    } catch (e) {
      setSending(false);
      toast(errorText(e));
    }
  };

  const discard = async () => {
    if (hasText && !confirm("Entwurf wirklich löschen?")) return;
    closed.current = true;
    closeComposer();
    const id = await session.settled();
    if (id !== null) {
      try {
        await deleteDraft(id);
      } catch (e) {
        toast(errorText(e));
      }
      void queryClient.invalidateQueries({ queryKey: mailKeys.drafts });
    }
  };

  const addFiles = async (list: FileList | null) => {
    const added = await Promise.all([...(list ?? [])].map(readFile));
    setFiles((prev) => {
      const next = [...prev, ...added];
      if (next.reduce((n, f) => n + f.size, 0) <= MAX_BYTES) return next;
      toast("Anhänge dürfen zusammen höchstens 18 MB groß sein");
      return prev;
    });
  };

  const format = (command: string) => {
    editor.current?.focus();
    let value: string | undefined;
    if (command === "createLink") {
      const url = window.prompt("Adresse des Links", "https://");
      if (!url || !/^(https?:|mailto:)/i.test(url)) return;
      value = url;
    }
    document.execCommand(command, false, value);
    setVersion((v) => v + 1);
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if ((e.metaKey || e.ctrlKey) && e.key === "Enter") {
      e.preventDefault();
      void send(null);
    } else if (e.key === "Escape" && !mobile && !menuAt && !pickTime) {
      e.stopPropagation();
      close();
    }
  };

  const title = isReply ? "Antworten" : init.content.mode === "forward" ? "Weiterleiten" : "Neue Mail";
  const framed = mobile || !inline;
  const sendButtons = (
    <>
      <Btn variant="primary" icon={Send} disabled={sending || writing} onClick={() => void send(null)}>
        Senden
      </Btn>
      <IconButton icon={Clock} label="Später senden" disabled={sending || writing} onClick={(e) => setMenuAt(e.currentTarget.getBoundingClientRect())} />
    </>
  );

  return (
    <div
      ref={root}
      onKeyDown={onKeyDown}
      data-no-swipe
      role={framed ? "dialog" : undefined}
      aria-label={title}
      style={mobile ? { height: viewport.height } : undefined}
      className={cn(
        "flex flex-col overflow-hidden font-sans text-nau-fg",
        mobile
          ? "fixed inset-x-0 top-0 z-50 bg-nau-bg pt-[env(safe-area-inset-top)]"
          : cn("rounded-2xl border border-nau-line-strong bg-[#111112]", !inline && "h-full shadow-[0_24px_80px_#000]"),
      )}
    >
      {framed && (
        <div className="flex h-14 shrink-0 items-center gap-1 border-b border-nau-line pl-1 pr-2 lg:h-12 lg:pl-4 lg:pr-1.5">
          {mobile && <IconButton icon={X} size={22} label="Als Entwurf schließen" onClick={close} />}
          <span className="min-w-0 flex-1 truncate font-semibold lg:text-sm">{title}</span>
          {mobile ? sendButtons : <IconButton icon={X} label="Als Entwurf schließen" onClick={close} />}
        </div>
      )}

      <div className="flex min-h-0 flex-1 flex-col overflow-y-auto">
        {accounts.length > 1 && (
          <Field label="Von">
            <span className="h-2.5 w-2.5 shrink-0 rounded-full" style={{ background: accounts.find((a) => a.id === fields.accountId)?.color }} />
            <select
              value={fields.accountId}
              onChange={(e) => patch({ accountId: Number(e.target.value) })}
              aria-label="Absender"
              className="h-[42px] min-w-0 flex-1 cursor-pointer rounded-none bg-transparent text-base focus:outline-none lg:text-sm [&>option]:bg-[#1a1a1c]"
            >
              {accounts.map((a) => (
                <option key={a.id} value={a.id}>
                  {a.name} ({a.address})
                </option>
              ))}
            </select>
          </Field>
        )}
        <Field label="An">
          <AddressInput name="to" label="An" value={fields.to} onChange={(to) => patch({ to })} />
          {!copies && (
            <button type="button" onClick={() => setCopies(true)} className="min-h-10 shrink-0 cursor-pointer text-sm text-nau-fg-dim hover:text-nau-fg">
              Cc/Bcc
            </button>
          )}
          {!framed && <IconButton icon={X} size={17} label="Als Entwurf schließen" onClick={close} />}
        </Field>
        {found && (
          <RecipientHint
            found={found}
            to={fields.to}
            accounts={accounts}
            accountId={fields.accountId}
            onChange={(to) => patch({ to })}
          />
        )}
        {copies && (
          <>
            <Field label="Cc">
              <AddressInput name="cc" label="Cc" value={fields.cc} onChange={(cc) => patch({ cc })} />
            </Field>
            <Field label="Bcc">
              <AddressInput name="bcc" label="Bcc" value={fields.bcc} onChange={(bcc) => patch({ bcc })} />
            </Field>
          </>
        )}
        {!isReply && (
          <Field label="Betreff">
            <input
              value={fields.subject}
              onChange={(e) => patch({ subject: e.target.value })}
              aria-label="Betreff"
              className="h-[42px] min-w-0 flex-1 rounded-none bg-transparent text-base focus:outline-none lg:text-sm"
            />
          </Field>
        )}

        <div className="flex shrink-0 items-center gap-2 border-b border-nau-line bg-nau-accent/[0.05] px-3 py-2.5">
          <NauBadge />
          {writing ? (
            <span role="status" className="flex min-h-[34px] items-center gap-2.5 text-sm text-nau-fg-dim">
              <span className="nau-pulse-dot" /> Nau schreibt …
            </span>
          ) : hasText ? (
            <ChipRow className="flex-1">
              {before !== null && (
                <Chip
                  active
                  onClick={() => {
                    setBody(before);
                    setBefore(null);
                  }}
                >
                  <Undo2 size={14} /> Zurück
                </Chip>
              )}
              {TONES.map(([label, instruction]) => (
                <Chip key={label} onClick={() => void askNau(instruction)}>
                  {label}
                </Chip>
              ))}
            </ChipRow>
          ) : isReply && replies.isFetching ? (
            <span role="status" className="flex min-h-[34px] items-center gap-2.5 text-sm text-nau-fg-dim">
              <span className="nau-pulse-dot" /> Nau überlegt sich eine Antwort …
            </span>
          ) : ghost ? (
            <>
              <ChipRow className="flex-1">
                {options.map((o, i) => (
                  <Chip key={o.label + i} active={i === variant} onClick={() => setVariant(i)}>
                    {o.label}
                  </Chip>
                ))}
              </ChipRow>
              <Btn variant="primary" title="Tabulator-Taste" className="px-3 lg:min-h-[34px]" onClick={accept}>
                Übernehmen
              </Btn>
            </>
          ) : (
            <>
              <input
                value={prompt}
                onChange={(e) => setPrompt(e.target.value)}
                onKeyDown={(e) => {
                  if (e.key !== "Enter") return;
                  e.preventDefault();
                  void askNau(prompt);
                }}
                aria-label="Stichworte für Nau"
                placeholder={isReply ? "Was willst du antworten? Nau schreibt." : "Worum geht es? Nau schreibt."}
                className={cn(inputClass, "h-10 min-w-0 flex-1 lg:h-[38px]")}
              />
              <Btn disabled={!prompt.trim()} onClick={() => void askNau(prompt)}>
                Schreiben
              </Btn>
            </>
          )}
        </div>

        <div className={cn("relative flex-1", inline && !mobile && "min-h-[210px]")}>
          {ghost && (
            <div aria-hidden="true" className="pointer-events-none px-4 py-3.5 text-base leading-relaxed text-[#85857f] lg:text-[15px]">
              <span className="whitespace-pre-wrap">{ghost}</span>
              <span className="nau-cursor h-4! w-[7px]!" />
            </div>
          )}
          <div
            ref={editor}
            contentEditable={!writing}
            suppressContentEditableWarning
            role="textbox"
            aria-multiline="true"
            aria-label="Nachricht"
            onInput={() => {
              setHasText(bodyText() !== "" || !!editor.current?.querySelector("li"));
              setBefore(null);
              setVersion((v) => v + 1);
            }}
            onPaste={(e) => {
              // Fremde Formatierung bleibt draußen.
              e.preventDefault();
              document.execCommand("insertText", false, e.clipboardData.getData("text/plain"));
            }}
            onKeyDown={(e) => {
              if (e.key === "Tab" && !e.shiftKey && ghost) {
                e.preventDefault();
                accept();
              }
            }}
            className={cn(
              "nau-mail-editor px-4 py-3.5 text-base leading-relaxed outline-none [overflow-wrap:anywhere] lg:text-[15px]",
              ghost ? "absolute inset-0" : "min-h-full",
              writing && "opacity-50",
            )}
          />
        </div>

        {quote && (
          <div className="shrink-0 border-t border-nau-line px-4 py-2 text-sm text-nau-fg-dim">
            <div className="flex items-center gap-3">
              <button type="button" aria-expanded={showQuote} onClick={() => setShowQuote((v) => !v)} className="min-h-9 cursor-pointer hover:text-nau-fg">
                {showQuote ? "Original ausblenden" : "Original anzeigen"}
              </button>
              {isReply && (
                <button type="button" onClick={() => setQuote("")} className="min-h-9 cursor-pointer hover:text-nau-fg">
                  Nicht mitschicken
                </button>
              )}
            </div>
            {/* Aus reinem Text erzeugt (mailText.ts) bzw. vom Server bereinigt. */}
            {showQuote && <div className="nau-mail-quote max-h-64 overflow-y-auto pb-2" dangerouslySetInnerHTML={{ __html: quote }} />}
          </div>
        )}
        {(files.length + storedFiles.length > 0 || forwardAttachments) && (
          <div className="flex shrink-0 flex-wrap gap-2 px-3.5 py-2.5">
            {forwardAttachments && (
              <FileChip
                name={sameAccount ? "Anhänge der Original-Mail" : "Original-Anhänge gehen nur vom ursprünglichen Postfach mit"}
                onRemove={() => setForwardAttachments(false)}
              />
            )}
            {storedFiles.length > 0 && <FileChip name={storedFiles.join(", ")} onRemove={() => setStoredFiles([])} />}
            {files.map((f, i) => (
              <FileChip key={f.fileName + i} name={f.fileName} size={f.size} onRemove={() => setFiles((l) => l.filter((_, n) => n !== i))} />
            ))}
          </div>
        )}
      </div>

      {mobile && (
        <button
          type="button"
          onClick={() => nau.setOpen(true)}
          className="mx-3 my-2 flex min-h-12 shrink-0 cursor-pointer items-center gap-2.5 rounded-full border border-nau-accent/45 bg-[#1b190e] pl-4 pr-1.5 text-left text-[15px] text-[#e9dfb4]"
        >
          <span className="flex-1">Sag Nau, was sich ändern soll</span>
          <NauBadge className="h-9 w-9 rounded-full text-sm" />
        </button>
      )}
      <div
        className={cn(
          "nau-no-scrollbar flex shrink-0 items-center gap-0.5 overflow-x-auto border-t border-nau-line px-2 py-1 lg:flex-wrap lg:px-3 lg:py-2",
          mobile && viewport.bottom === 0 && "pb-[calc(0.25rem+env(safe-area-inset-bottom))]",
        )}
        // Auswahl im Text behalten, wenn ein Werkzeug angeklickt wird.
        onMouseDown={(e) => e.preventDefault()}
      >
        {!mobile && <span className="mr-2 flex gap-0.5">{sendButtons}</span>}
        <IconButton icon={Bold} size={17} label="Fett" onClick={() => format("bold")} />
        <IconButton icon={Italic} size={17} label="Kursiv" onClick={() => format("italic")} />
        <IconButton icon={Underline} size={17} label="Unterstrichen" onClick={() => format("underline")} />
        <IconButton icon={List} size={17} label="Liste" onClick={() => format("insertUnorderedList")} />
        <IconButton icon={ListOrdered} size={17} label="Nummerierte Liste" onClick={() => format("insertOrderedList")} />
        <IconButton icon={LinkIcon} size={17} label="Link" onClick={() => format("createLink")} />
        <IconButton icon={Paperclip} size={17} label="Anhang hinzufügen" onClick={() => fileInput.current?.click()} />
        <span className="flex-1" />
        {!mobile && inline && (
          <IconButton
            icon={Maximize2}
            size={16}
            label="In eigenem Fenster schreiben"
            onClick={() => {
              stashComposer(init.key, { ...current(), inline: false });
            }}
          />
        )}
        <IconButton icon={Trash2} size={17} label="Entwurf löschen" onClick={() => void discard()} />
      </div>
      <input
        ref={fileInput}
        type="file"
        multiple
        hidden
        onChange={(e) => {
          void addFiles(e.target.files).then(() => {
            if (fileInput.current) fileInput.current.value = "";
          });
        }}
      />

      {menuAt && (
        <Menu
          anchor={menuAt}
          onClose={() => setMenuAt(null)}
          items={[
            ...laterOptions().map((o) => ({ icon: Clock, label: o.label, onSelect: () => void send(o.at) })),
            { icon: Clock, label: "Zeitpunkt wählen …", onSelect: () => setPickTime(true) },
          ]}
        />
      )}
      {pickTime && <TimeDialog onClose={() => setPickTime(false)} onPick={(at) => { setPickTime(false); void send(at); }} />}
    </div>
  );
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="relative flex min-h-[42px] shrink-0 items-center gap-2.5 border-b border-nau-line px-4 text-sm">
      <span className="w-12 shrink-0 text-nau-fg-dim">{label}</span>
      {children}
    </div>
  );
}

const splitAddresses = (value: string) => value.split(/[,;]/).map((s) => s.trim()).filter(Boolean);
const addressOf = (entry: string) => (/<([^>]+)>/.exec(entry)?.[1] ?? entry).trim().toLowerCase();

/** Sagt, woher die Adresse im An-Feld kommt, und lässt bei mehreren Treffern wählen. */
function RecipientHint({ found, to, accounts, accountId, onChange }: {
  found: FoundRecipient;
  to: string;
  accounts: MailAccount[];
  accountId: number;
  onChange: (to: string) => void;
}) {
  const entries = splitAddresses(to);
  const inTo = new Set(entries.map(addressOf));
  const matches = found.matches;
  const chosen = matches.find((m) => inTo.has(m.address.toLowerCase()));
  const others = matches.filter((m) => m !== chosen);

  const pick = (address: string) => {
    // Eine andere Adresse derselben Suche tauschen, alles selbst Eingetragene stehen lassen.
    const known = new Set(matches.map((m) => m.address.toLowerCase()));
    onChange([...entries.filter((e) => !known.has(addressOf(e))), address].join(", "));
  };

  if (matches.length === 0) {
    if (found.address !== null || entries.length > 0) return null;
    return (
      <HintRow>
        {found.incomplete
          ? `Keine Adresse für „${found.name}“ gefunden. Nicht alle Mails ließen sich durchsuchen.`
          : `In deinen Mails steht keine Adresse für „${found.name}“.`}
      </HintRow>
    );
  }
  const elsewhere = chosen && chosen.accountId !== accountId ? accounts.find((a) => a.id === chosen.accountId)?.name : undefined;
  return (
    <HintRow>
      <span className="block">
        {chosen
          ? `${chosen.name || found.name}: Adresse aus deinen Mails${elsewhere ? ` im Postfach „${elsewhere}“` : ""}${others.length > 0 ? ". Auch bekannt:" : ""}`
          : matches.length === 1
            ? `Meinst du diese Adresse für „${found.name}“?`
            : `Welche Adresse für „${found.name}“?`}
      </span>
      {others.length > 0 && (
        <span className="mt-1.5 flex flex-wrap gap-1.5">
          {others.map((m) => (
            <Chip key={m.address} title={m.address} className="max-w-full" onClick={() => pick(m.address)}>
              <span className="truncate">{m.name ? `${m.name} · ${m.address}` : m.address}</span>
            </Chip>
          ))}
        </span>
      )}
    </HintRow>
  );
}

function HintRow({ children }: { children: React.ReactNode }) {
  return (
    <div role="status" className="shrink-0 border-b border-nau-line bg-nau-accent/[0.05] px-4 py-2 text-[13px] text-nau-fg-dim">
      {children}
    </div>
  );
}

function FileChip({ name, size, onRemove }: { name: string; size?: number; onRemove: () => void }) {
  return (
    <span className="inline-flex max-w-full items-center gap-2 rounded-[11px] border border-nau-line py-1 pl-3 pr-1 text-[13px]">
      <Paperclip size={15} className="shrink-0" />
      <span className="min-w-0 truncate">{name}</span>
      {size !== undefined && <span className="shrink-0 text-nau-fg-dim">{fileSize(size)}</span>}
      <IconButton icon={X} size={15} label={`${name} entfernen`} className="h-8 w-8 lg:h-7 lg:w-7" onClick={onRemove} />
    </span>
  );
}

/** Empfängerfeld mit Vorschlägen aus den schon geladenen Mails. */
function AddressInput({ name, label, value, onChange }: { name: string; label: string; value: string; onChange: (v: string) => void }) {
  const queryClient = useQueryClient();
  const [focused, setFocused] = useState(false);
  const typed = value.split(/[,;]/).at(-1)!.trim().toLowerCase();

  const hits = useMemo(() => {
    if (!focused || typed.length < 2) return [];
    const people = new Map<string, string>();
    for (const [, data] of queryClient.getQueriesData<InfiniteData<MessagesPage>>({ queryKey: mailKeys.messages })) {
      for (const m of data?.pages.flatMap((p) => p.items) ?? []) {
        if (m.fromAddress && !people.get(m.fromAddress)) people.set(m.fromAddress, m.fromName);
      }
    }
    return [...people].filter(([a, n]) => `${n} ${a}`.toLowerCase().includes(typed) && !value.includes(a)).slice(0, 5);
  }, [focused, typed, value, queryClient]);

  const pick = (address: string) => {
    const kept = value.split(/[,;]/).slice(0, -1).map((s) => s.trim()).filter(Boolean);
    onChange([...kept, address].join(", ") + ", ");
  };

  return (
    <>
      <input
        name={name}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        onFocus={() => setFocused(true)}
        onBlur={() => setFocused(false)}
        onKeyDown={(e) => {
          if (e.key === "Enter" && hits.length > 0) {
            e.preventDefault();
            pick(hits[0][0]);
          }
        }}
        aria-label={label}
        placeholder={name === "to" ? "name@beispiel.de" : undefined}
        inputMode="email"
        autoCapitalize="off"
        autoCorrect="off"
        autoComplete="off"
        className="h-[42px] min-w-0 flex-1 rounded-none bg-transparent text-base placeholder:text-nau-fg-dim focus:outline-none lg:text-sm"
      />
      {hits.length > 0 && (
        <div className="absolute left-14 right-4 top-full z-20 rounded-xl border border-nau-line-strong bg-[#1a1a1c] p-1 shadow-[0_18px_50px_#000]">
          {hits.map(([address, person]) => (
            <button
              key={address}
              type="button"
              // Vor dem Blur des Feldes reagieren.
              onMouseDown={(e) => {
                e.preventDefault();
                pick(address);
              }}
              className="block min-h-11 w-full cursor-pointer px-3 py-1 text-left hover:bg-white/[0.08] lg:min-h-0"
            >
              <span className="block truncate text-sm">{person || address}</span>
              {person && <span className="block truncate text-[13px] text-nau-fg-dim">{address}</span>}
            </button>
          ))}
        </div>
      )}
    </>
  );
}

function TimeDialog({ onClose, onPick }: { onClose: () => void; onPick: (at: Date) => void }) {
  const [value, setValue] = useState("");
  const at = value ? new Date(value) : null;
  return (
    <Dialog title="Später senden" onClose={onClose}>
      <input type="datetime-local" autoFocus value={value} onChange={(e) => setValue(e.target.value)} aria-label="Zeitpunkt" className={cn(inputClass, "[color-scheme:dark]")} />
      <div className="flex justify-end gap-2">
        <Btn onClick={onClose}>Abbrechen</Btn>
        <Btn variant="primary" disabled={!at} onClick={() => at && at > new Date() && onPick(at)}>
          Planen
        </Btn>
      </div>
    </Dialog>
  );
}

function laterOptions(now = new Date()): { label: string; at: Date }[] {
  const at = (days: number, hour: number) => {
    const d = new Date(now);
    d.setDate(d.getDate() + days);
    d.setHours(hour, 0, 0, 0);
    return d;
  };
  const toMonday = (8 - now.getDay()) % 7 || 7;
  return [
    ...(now.getHours() < 17 ? [{ label: "Heute Abend, 18:00 Uhr", at: at(0, 18) }] : []),
    { label: "Morgen, 8:00 Uhr", at: at(1, 8) },
    ...(toMonday > 1 ? [{ label: "Montag, 8:00 Uhr", at: at(toMonday, 8) }] : []),
  ];
}

function focusEnd(el: HTMLElement) {
  el.focus({ preventScroll: true });
  const selection = window.getSelection();
  selection?.selectAllChildren(el);
  selection?.collapseToEnd();
}

function readFile(file: File): Promise<LocalFile> {
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onerror = () => reject(reader.error ?? new Error("Datei nicht lesbar"));
    reader.onload = () =>
      resolve({
        fileName: file.name,
        contentType: file.type || "application/octet-stream",
        base64: String(reader.result).split(",")[1] ?? "",
        size: file.size,
      });
    reader.readAsDataURL(file);
  });
}
