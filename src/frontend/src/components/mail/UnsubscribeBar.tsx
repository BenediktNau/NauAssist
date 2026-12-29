import { useState } from "react";
import { ExternalLink, ListFilter, MailX, TriangleAlert } from "lucide-react";
import type { MailItem, Unsubscribe } from "@/api/mail";
import { Btn, Dialog, LinkBtn } from "@/components/nau/ui";
import { useNewsletterActions, useUnsubscribed, type OldMails } from "@/hooks/useNewsletters";
import { sameSender, senderName, dayDate } from "@/lib/mailText";
import { errorText } from "@/lib/toastContext";
import { OldMailsQuestion } from "./OldMailsQuestion";

type Step = { kind: "idle" | "busy" | "done" | "mailed" | "page" } | { kind: "failed"; text: string; url: string | null };

/** Zeile über einem Newsletter: abbestellen, danach die alten Mails, später der Hinweis, wenn trotzdem noch etwas kommt. */
export function UnsubscribeBar({ mail, info, onTrashed }: { mail: MailItem; info: Unsubscribe; onTrashed: () => void }) {
  const { unsubscribe, findOld, trashOld, sortAway } = useNewsletterActions();
  const unsubscribed = useUnsubscribed();
  const [step, setStep] = useState<Step>({ kind: "idle" });
  const [old, setOld] = useState<OldMails | null>(null);
  const [warn, setWarn] = useState(false);
  const sender = { accountId: mail.accountId, address: mail.fromAddress, name: senderName(mail) };
  const known = unsubscribed.data?.find((u) => sameSender(u, sender));
  const ignored = known !== undefined && step.kind === "idle" && new Date(mail.receivedAt) > new Date(known.ignoredFrom);

  const run = async (despiteWarning: boolean) => {
    setWarn(false);
    setStep({ kind: "busy" });
    try {
      const result = await unsubscribe(mail, despiteWarning);
      if (result.status === "failed") return setStep({ kind: "failed", text: "Der Absender hat das Abbestellen nicht angenommen.", url: result.url });
      setStep({ kind: result.status });
      setOld(await findOld([sender]));
    } catch (e) {
      setStep({ kind: "failed", text: errorText(e), url: null });
    }
  };

  const text =
    step.kind === "busy" ? "Bestellt ab …"
    : step.kind === "done" ? "Abbestellt. Es kann ein paar Tage dauern, bis nichts mehr kommt."
    : step.kind === "mailed" ? "Abbestell-Mail ist verschickt. Es kann ein paar Tage dauern, bis nichts mehr kommt."
    : step.kind === "page" ? "Bitte auf der geöffneten Seite noch bestätigen."
    : step.kind === "failed" ? step.text
    : ignored ? `Am ${dayDate(known.at)} abbestellt, kommt aber trotzdem noch.`
    : known ? `Abbestellt am ${dayDate(known.at)}`
    : info.suspicious ? "Newsletter, wirkt verdächtig"
    : "Newsletter";
  const warning = step.kind === "failed" || ignored || (info.suspicious && !known);
  const offer = !unsubscribed.isPending && ((step.kind === "idle" && (!known || ignored)) || (step.kind === "failed" && !step.url));
  // Ob der letzte Klick auf der Seite kam, weiß Nau nicht: Der Weg dorthin bleibt offen.
  const page = step.kind === "failed" ? step.url
    : info.method === "web" && !ignored && (step.kind === "page" || (step.kind === "idle" && known)) ? info.url
    : null;
  const label = ignored ? "Erneut abbestellen" : "Abbestellen";

  return (
    <section aria-label="Newsletter" className="grid gap-2.5 rounded-xl border border-nau-line px-3.5 py-2">
      <div className="flex min-h-11 flex-wrap items-center gap-x-3 gap-y-2 lg:min-h-[38px]">
        {warning ? <TriangleAlert size={17} className="shrink-0 text-nau-accent" /> : <MailX size={17} className="shrink-0 text-nau-fg-dim" />}
        <span role="status" className="min-w-0 flex-1 basis-40 text-sm text-[#c9c9c4]">{text}</span>
        <div className="ml-auto flex flex-wrap justify-end gap-2">
          {page && (
            <LinkBtn icon={ExternalLink} href={page}>
              Seite öffnen
            </LinkBtn>
          )}
          {ignored && (
            <Btn variant="primary" icon={ListFilter} onClick={() => sortAway(sender)}>
              Aussortieren
            </Btn>
          )}
          {offer &&
            (info.method === "web" && info.url && !info.suspicious ? (
              <LinkBtn icon={ExternalLink} href={info.url} onClick={() => void run(false)}>
                {label}
              </LinkBtn>
            ) : (
              <Btn onClick={() => (info.suspicious ? setWarn(true) : void run(false))}>{label}</Btn>
            ))}
        </div>
      </div>
      {old && <OldMailsQuestion old={old} onTrash={() => trashOld(old).then((ok) => ok && onTrashed())} onKeep={() => setOld(null)} />}

      {warn && (
        <Dialog title="Lieber nicht abbestellen" onClose={() => setWarn(false)}>
          <p className="text-[15px] leading-relaxed">
            Diese Mail wirkt verdächtig. Mit dem Abbestellen erfährt der Absender, dass deine Adresse aktiv ist, und schickt womöglich noch mehr. Besser ist es, seine Mails auszusortieren.
          </p>
          <div className="flex flex-wrap justify-end gap-2">
            {info.method === "web" && info.url ? (
              <LinkBtn variant="quiet" href={info.url} onClick={() => void run(true)}>
                Trotzdem abbestellen
              </LinkBtn>
            ) : (
              <Btn variant="quiet" onClick={() => void run(true)}>
                Trotzdem abbestellen
              </Btn>
            )}
            <Btn
              variant="primary"
              icon={ListFilter}
              onClick={() => {
                setWarn(false);
                sortAway(sender, true);
              }}
            >
              Aussortieren
            </Btn>
          </div>
        </Dialog>
      )}
    </section>
  );
}
