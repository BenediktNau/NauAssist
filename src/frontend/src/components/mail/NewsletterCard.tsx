import { useState } from "react";
import { Check, ExternalLink, ListFilter, TriangleAlert } from "lucide-react";
import type { NewsletterSender } from "@/api/mail";
import { Btn, LinkBtn } from "@/components/nau/ui";
import { useNewsletterActions, useUnsubscribed, type OldMails } from "@/hooks/useNewsletters";
import { sameSender } from "@/lib/mailText";
import { errorText } from "@/lib/toastContext";
import { cn } from "@/lib/utils";
import { OldMailsQuestion } from "./OldMailsQuestion";

const FEW = 8;
const keyOf = (s: NewsletterSender) => `${s.accountId}|${s.address.toLowerCase()}`;
const selectable = (s: NewsletterSender) => !s.suspicious && (s.method === "oneclick" || s.method === "mail");

function reading(s: NewsletterSender): string {
  const mails = s.count === 1 ? "1 Mail" : `${s.count} Mails`;
  return `${mails}, ${s.read === 0 ? "nie gelesen" : s.read === s.count ? "alle gelesen" : `${s.read} gelesen`}`;
}

/** Newsletter-Auswahl unter Naus Antwort. Abbestellt wird erst mit dem Klick hier. */
export function NewsletterCard({ senders, shownAt, disabled }: { senders: NewsletterSender[]; shownAt: string; disabled: boolean }) {
  const { unsubscribe, findOld, trashOld, sortAway } = useNewsletterActions();
  const unsubscribed = useUnsubscribed();
  const [picked, setPicked] = useState(() => new Set(senders.filter((s) => s.selected && selectable(s)).map(keyOf)));
  const [failed, setFailed] = useState<Record<string, { text: string; url: string | null }>>({});
  const [running, setRunning] = useState<string | null>(null);
  const [old, setOld] = useState<OldMails | null>(null);
  // Was angehakt ist, muss auch zu sehen sein.
  const [all, setAll] = useState(() => senders.slice(FEW).some((s) => s.selected));

  const isDone = (s: NewsletterSender) => {
    const u = unsubscribed.data?.find((x) => sameSender(x, s));
    // Eine frühere Abmeldung, an die sich der Absender nicht hielt, zählt nicht.
    return u !== undefined && (new Date(u.at) >= new Date(shownAt) || new Date(s.lastAt) <= new Date(u.ignoredFrom));
  };
  const open = senders.filter((s) => selectable(s) && !isDone(s));
  const chosen = open.filter((s) => picked.has(keyOf(s)));
  const locked = disabled || running !== null || unsubscribed.isPending;
  const shown = all ? senders : senders.slice(0, FEW);

  const toggle = (s: NewsletterSender) =>
    setPicked((before) => {
      const next = new Set(before);
      if (!next.delete(keyOf(s))) next.add(keyOf(s));
      return next;
    });

  const run = async (list: NewsletterSender[]) => {
    if (locked) return;
    setOld(null);
    const done: NewsletterSender[] = [];
    for (const s of list) {
      const key = keyOf(s);
      setRunning(key);
      let problem: { text: string; url: string | null } | null = null;
      try {
        const result = await unsubscribe(s);
        if (result.status === "failed") problem = { text: "Hat nicht geklappt", url: result.url };
        else done.push(s);
      } catch (e) {
        problem = { text: errorText(e), url: null };
      }
      setFailed((f) => {
        const next = { ...f };
        if (problem) next[key] = problem;
        else delete next[key];
        return next;
      });
    }
    setPicked((before) => new Set([...before].filter((k) => !done.some((s) => keyOf(s) === k))));
    setRunning(null);
    if (done.length > 0) setOld(await findOld(done));
  };

  return (
    <section aria-label="Newsletter abbestellen" className="grid grid-cols-[minmax(0,1fr)] rounded-2xl border border-nau-line bg-white/[0.02] px-4 py-2 font-sans">
      <ul className="m-0 list-none p-0">
        {shown.map((s) => {
          const key = keyOf(s);
          const done = isDone(s);
          const problem = failed[key];
          const canPick = selectable(s) && !done;
          return (
            <li key={key} className="flex min-h-[58px] flex-wrap items-center justify-end gap-x-3 gap-y-1 border-b border-nau-line py-2 last:border-b-0">
              <label className={cn("flex min-w-0 flex-1 basis-44 items-center gap-3", canPick && !locked && "cursor-pointer")}>
                <span className="grid h-5 w-5 shrink-0 place-items-center">
                  {done ? (
                    <Check size={18} className="text-nau-accent" />
                  ) : canPick ? (
                    <input
                      type="checkbox"
                      checked={picked.has(key)}
                      disabled={locked}
                      onChange={() => toggle(s)}
                      aria-label={`${s.name} abbestellen`}
                      className="h-5 w-5 cursor-pointer accent-[#facc15] [color-scheme:dark] disabled:cursor-default"
                    />
                  ) : s.suspicious ? (
                    <TriangleAlert size={17} className="text-nau-accent" />
                  ) : null}
                </span>
                <span className="min-w-0 flex-1">
                  <span className="block truncate text-[15px] font-semibold" title={s.address}>{s.name}</span>
                  <span className="block text-[13px] leading-snug text-nau-fg-dim">
                    {running === key ? "Bestellt ab …"
                      : done ? (s.method === "web" ? "Auf der Seite noch bestätigen" : "Abbestellt")
                      : problem ? problem.text
                      : s.suspicious ? "Verdächtig, besser nicht abbestellen"
                      : s.method === "none" ? "Bietet kein Abbestellen an"
                      : reading(s)}
                  </span>
                </span>
              </label>
              {problem?.url && !done && (
                <LinkBtn icon={ExternalLink} href={problem.url}>
                  Seite öffnen
                </LinkBtn>
              )}
              {!done && !s.suspicious && s.method === "web" && s.url && (
                <LinkBtn
                  icon={ExternalLink}
                  href={s.url}
                  aria-disabled={locked}
                  className={cn(locked && "cursor-default opacity-40")}
                  onClick={(e) => (locked ? e.preventDefault() : void run([s]))}
                >
                  Abbestellen
                </LinkBtn>
              )}
              {done && s.method === "web" && s.url && (
                <LinkBtn icon={ExternalLink} href={s.url}>
                  Seite öffnen
                </LinkBtn>
              )}
              {!done && (s.suspicious || s.method === "none") && (
                <Btn icon={ListFilter} onClick={() => sortAway(s, s.suspicious)}>
                  Aussortieren
                </Btn>
              )}
            </li>
          );
        })}
      </ul>
      {senders.length > FEW && (
        <button
          type="button"
          aria-expanded={all}
          onClick={() => setAll((v) => !v)}
          className="min-h-11 cursor-pointer rounded-none border-t border-nau-line text-left text-sm text-nau-fg-dim hover:text-nau-fg"
        >
          {all ? "Weniger zeigen" : `${senders.length - FEW} weitere zeigen`}
        </button>
      )}
      {open.length > 0 && (
        <div className="flex flex-wrap items-center gap-2 border-t border-nau-line py-2.5">
          <Btn variant="primary" disabled={locked || chosen.length === 0} onClick={() => void run(chosen)}>
            {running !== null ? "Bestellt ab …" : chosen.length > 0 ? `${chosen.length} abbestellen` : "Abbestellen"}
          </Btn>
          {open.length > 1 && (
            <Btn variant="quiet" disabled={locked} onClick={() => {
                setPicked(new Set(chosen.length === open.length ? [] : open.map(keyOf)));
                setAll(true);
              }}>
              {chosen.length === open.length ? "Keinen auswählen" : `Alle ${open.length} auswählen`}
            </Btn>
          )}
        </div>
      )}
      {old && <OldMailsQuestion old={old} onTrash={() => trashOld(old).then((ok) => ok && setOld(null))} onKeep={() => setOld(null)} />}
    </section>
  );
}
