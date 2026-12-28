import { useCallback, useEffect, useMemo, useState, type ReactNode } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { dismissWaiting, type MailDraft, type MailItem, type MailRule, type RuleProposal } from "@/api/mail";
import { listSuggestions, type SuggestionDto } from "@/api/suggestions";
import type { Notice } from "@/api/notifications";
import type { AppPage } from "@/App";
import { ConfirmForwardDialog } from "@/components/mail/RuleDialog";
import { queryKeys } from "@/hooks/queries";
import { mailKeys, useDrafts, useMailAccounts, useMailRules, useRuleProposals, useWaiting } from "@/hooks/useMail";
import { useIsMobile } from "@/hooks/useIsMobile";
import { useMailState } from "@/lib/mailContext";
import { mailKey } from "@/lib/mailText";
import { useNau } from "@/lib/nauContext";
import { NotificationContext, suggestionKey, type Notifications } from "@/lib/notificationContext";
import { useToast } from "@/lib/toastContext";
import { cn } from "@/lib/utils";
import { FailedCard, ForwardCard, NoticeCard, ProposalCard, SuggestionCard, WaitingCard } from "./cards";

type Item =
  | { key: string; kind: "suggestion"; suggestion: SuggestionDto }
  | { key: string; kind: "waiting"; mail: MailItem }
  | { key: string; kind: "forward"; rule: MailRule }
  | { key: string; kind: "proposal"; proposal: RuleProposal; rule?: MailRule }
  | { key: string; kind: "failed"; draft: MailDraft }
  | { key: string; kind: "notice"; notice: Notice };

const SEEN_KEY = "nau.notifications.seen";
const DESKTOP_STACK = 3;
/** Von selbst erschienene Karten verdecken am Handy sonst dauerhaft den Kopf der Seite. */
const MOBILE_AUTO_HIDE_MS = 12_000;

const NOTICE_PREFIX = "notice:";
const noticeKey = (n: Notice) => NOTICE_PREFIX + n.tag;

function loadSeen(): Set<string> {
  try {
    return new Set(JSON.parse(window.localStorage.getItem(SEEN_KEY) ?? "[]") as string[]);
  } catch {
    return new Set();
  }
}

/** Deep-Link aus einer Push-Nachricht: ?suggestion=42 (App.tsx räumt die Adresse danach auf). */
function readDeepLink(): string | null {
  const id = Number(new URLSearchParams(window.location.search).get("suggestion"));
  return Number.isInteger(id) && id > 0 ? suggestionKey(id) : null;
}

/**
 * Benachrichtigungen in der App: alles, wozu Nau eine Entscheidung braucht. Am Handy einzeln von oben,
 * am Desktop bis zu drei unten rechts. Erledigt eine, rückt die nächste nach.
 */
export function NotificationProvider({ page, notices, onCloseNotice, onOpenNotice, children }: {
  page: AppPage;
  /** Neue Mails und Termine: erscheinen von selbst, zählen aber nicht am „N“. */
  notices: Notice[];
  onCloseNotice: (tag: string) => void;
  onOpenNotice: (search: string) => void;
  children: ReactNode;
}) {
  const active = page !== "settings" && page !== "setup";
  const panelBeside = page === "mail" || page === "calendar";
  const mobile = useIsMobile();
  const queryClient = useQueryClient();
  const toast = useToast();
  const nau = useNau();
  const { composer, ruleEdit } = useMailState();
  const hasMail = useMailAccounts().accounts.length > 0;

  const suggestions = useQuery({
    queryKey: queryKeys.suggestions("pending"),
    queryFn: () => listSuggestions("pending"),
    refetchInterval: 60_000,
  });
  const waiting = useWaiting();
  const rules = useMailRules(hasMail);
  const proposals = useRuleProposals();
  const drafts = useDrafts(hasMail);

  const [done, setDone] = useState<Set<string>>(() => new Set());
  const [queue, setQueue] = useState<string[]>([]);
  const [auto, setAuto] = useState(false);
  /** Karte, die gerade bedient wird. */
  const [engaged, setEngaged] = useState<string | null>(null);
  const [confirming, setConfirming] = useState<MailRule | null>(null);
  const [wanted, setWanted] = useState(readDeepLink);

  const items = useMemo<Item[]>(() => {
    const ruleList = rules.data?.rules ?? [];
    const all: Item[] = [
      ...(drafts.data ?? []).filter((d) => d.status === "failed").map((d): Item => ({ key: `f${d.id}|${d.updatedAt}`, kind: "failed", draft: d })),
      ...(suggestions.data ?? []).map((s): Item => ({ key: suggestionKey(s.id), kind: "suggestion", suggestion: s })),
      ...ruleList.filter((r) => r.forwardPending && r.enabled).map((r): Item => ({ key: `r${r.id}`, kind: "forward", rule: r })),
      ...(proposals.data ?? []).map((p): Item => ({ key: `p${p.id}`, kind: "proposal", proposal: p, rule: ruleList.find((r) => r.id === p.ruleId) })),
      ...(waiting.data ?? []).map((m): Item => ({ key: `w${mailKey(m)}`, kind: "waiting", mail: m })),
    ];
    return all.filter((i) => !done.has(i.key));
  }, [drafts.data, suggestions.data, rules.data, proposals.data, waiting.data, done]);

  // Neue Meldungen sofort nach vorn.
  const [shownNotices, setShownNotices] = useState(notices);
  if (notices !== shownNotices) {
    const arrived = notices.filter((n) => !shownNotices.includes(n)).map(noticeKey);
    setShownNotices(notices);
    if (arrived.length > 0) {
      if (queue.length === 0) setAuto(true);
      // Eine angefasste Karte bleibt vorn: Am Handy ginge sonst ein angefangener Text verloren.
      // Ein Termin drängt mehr als eine Mail und darf nicht hinter ihr verschwinden.
      const events = new Set(notices.filter((n) => n.kind === "event").map(noticeKey));
      setQueue((q) => {
        const all = [...arrived, ...q.filter((k) => !arrived.includes(k))];
        const rank = (k: string) => (k === engaged ? 0 : events.has(k) ? 1 : 2);
        return all.sort((a, b) => rank(a) - rank(b));
      });
    }
  }

  const show = useCallback(
    (first?: string) => {
      setAuto(false);
      const keys = items.map((i) => i.key);
      setQueue(first ? [first, ...keys.filter((k) => k !== first)] : keys);
      if (keys.length === 0 && !first) toast("Keine offenen Empfehlungen");
    },
    [items, toast],
  );
  const hide = useCallback(() => setQueue([]), []);

  // Aus einer Push-Nachricht geöffnet: genau diese zuerst.
  useEffect(() => {
    if (!wanted || !suggestions.data) return;
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setWanted(null);
    if (items.some((i) => i.key === wanted)) show(wanted);
    else toast("Dieser Vorschlag ist schon erledigt");
  }, [wanted, suggestions.data, items, show, toast]);

  // Neue Terminvorschläge melden sich von selbst — je Gerät einmal. Wartende Mails zählen nur am „N“.
  useEffect(() => {
    if (wanted || !suggestions.data) return;
    const seen = loadSeen();
    const fresh = suggestions.data.map((s) => suggestionKey(s.id)).filter((k) => !seen.has(k));
    if (fresh.length === 0) return;
    window.localStorage.setItem(SEEN_KEY, JSON.stringify([...seen, ...fresh].slice(-300)));
    // eslint-disable-next-line react-hooks/set-state-in-effect
    setAuto(true);
    setQueue((q) => [...q, ...fresh.filter((k) => !q.includes(k))]);
  }, [wanted, suggestions.data]);

  const byKey = new Map([...notices.map((n): Item => ({ key: noticeKey(n), kind: "notice", notice: n })), ...items].map((i) => [i.key, i]));
  const open = queue.flatMap((k) => byKey.get(k) ?? []);
  // Beim Schreiben stört nichts; danach geht es an derselben Stelle weiter.
  const suspended = !active || ruleEdit !== null || confirming !== null || (page === "mail" && composer !== null);
  const shown = suspended ? [] : open.slice(0, mobile ? 1 : DESKTOP_STACK);
  const topKey = shown[0]?.key;

  useEffect(() => {
    if (!mobile || !auto || !topKey || engaged === topKey) return;
    // Mails und Termine stehen nicht am „N“: Jede bekommt ihre eigene Zeit, bevor sie verschwindet.
    const isNotice = (k: string) => k.startsWith(NOTICE_PREFIX);
    const id = window.setTimeout(
      () => setQueue((q) => q.filter((k) => k !== topKey && (isNotice(topKey) || isNotice(k)))),
      MOBILE_AUTO_HIDE_MS,
    );
    return () => window.clearTimeout(id);
  }, [mobile, auto, topKey, engaged]);

  const later = (key: string) => setQueue((q) => q.filter((k) => k !== key));
  const finish = (key: string) => {
    setDone((d) => new Set(d).add(key));
    void queryClient.invalidateQueries({ queryKey: queryKeys.suggestionsPrefix });
    void queryClient.invalidateQueries({ queryKey: queryKeys.mailPrefix });
  };

  const count = items.length;
  const visible = shown.length > 0;
  const value = useMemo<Notifications>(() => ({ count, visible, show, hide }), [count, visible, show, hide]);

  const render = (item: Item) => {
    const base = {
      position: open.length > 1 && item.key === topKey ? `1 von ${open.length}` : null,
      mobile,
      compact: item.key !== topKey,
      onExpand: () => setQueue((q) => [item.key, ...q.filter((k) => k !== item.key)]),
      onLater: () => later(item.key),
      onDone: () => finish(item.key),
      onHide: hide,
    };
    switch (item.kind) {
      case "suggestion":
        return <SuggestionCard {...base} suggestion={item.suggestion} />;
      case "waiting":
        return (
          <WaitingCard
            {...base}
            mail={item.mail}
            dismiss={async () => {
              await dismissWaiting(item.mail);
              void queryClient.invalidateQueries({ queryKey: mailKeys.waiting });
            }}
          />
        );
      case "forward":
        return <ForwardCard {...base} rule={item.rule} onConfirm={() => setConfirming(item.rule)} />;
      case "proposal":
        return <ProposalCard {...base} proposal={item.proposal} rule={item.rule} />;
      case "failed":
        return <FailedCard {...base} draft={item.draft} />;
      case "notice": {
        const close = () => {
          later(item.key);
          onCloseNotice(item.notice.tag);
        };
        return (
          <NoticeCard
            {...base}
            position={null}
            notice={item.notice}
            onLater={close}
            onDone={close}
            onOpen={() => onOpenNotice(item.notice.url.replace(/^\//, ""))}
          />
        );
      }
    }
  };

  return (
    <NotificationContext.Provider value={value}>
      {children}
      {visible && (
        <div
          aria-live="polite"
          className={cn(
            "pointer-events-none fixed z-[60] grid gap-2.5",
            mobile ? "inset-x-2 top-[calc(0.5rem+env(safe-area-inset-top))]" : "bottom-6 w-[400px]",
          )}
          style={mobile ? undefined : { right: nau.open && panelBeside ? 352 + 24 : 24 }}
        >
          {[...shown].reverse().map((i) => (
            <div
              key={i.key}
              onPointerDown={() => setEngaged(i.key)}
              onFocus={() => setEngaged(i.key)}
              className="pointer-events-auto"
            >
              {render(i)}
            </div>
          ))}
        </div>
      )}
      {confirming && <ConfirmForwardDialog rule={confirming} onClose={() => setConfirming(null)} />}
    </NotificationContext.Provider>
  );
}
