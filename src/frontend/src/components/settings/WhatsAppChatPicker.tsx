import { useState } from "react";
import { X } from "lucide-react";
import { resolveWhatsAppChat, type WhatsAppChatDto, type WhatsAppChatScope } from "@/api/source-accounts";
import { isGroup } from "@/lib/whatsAppScope";

const idsOf = (c: WhatsAppChatDto) => c.aliases ?? [c.chatId];
const matches = (list: string[], c: WhatsAppChatDto) => idsOf(c).some((id) => list.includes(id));

/** Lesbarer Name; ohne Kontaktnamen die Nummer statt der technischen Kennung. */
function label(c: WhatsAppChatDto) {
  if (c.name && !c.name.includes("@")) return c.name;
  const [user, server] = c.chatId.split("@");
  return server === "s.whatsapp.net" ? `+${user}` : "Unbekannter Kontakt";
}

function toggled(list: string[], c: WhatsAppChatDto) {
  const ids = idsOf(c);
  return matches(list, c) ? list.filter((id) => !ids.includes(id)) : [...list, ...ids];
}

interface WhatsAppChatPickerProps {
  sessionId: string;
  /** null = noch nicht geladen. */
  chats: WhatsAppChatDto[] | null;
  scope: WhatsAppChatScope;
  onChange: (scope: WhatsAppChatScope) => void;
  onReload: () => Promise<void>;
}

/** Welche Chats der Agent liest: alle Einzelchats mit Ausnahmen, dazu einzelne Gruppen. */
export function WhatsAppChatPicker({ sessionId, chats, scope, onChange, onReload }: WhatsAppChatPickerProps) {
  const [reloading, setReloading] = useState(false);
  // Nummern, die WhatsApp kennt, die aber noch in keinem Chat vorkamen.
  const [added, setAdded] = useState<WhatsAppChatDto[]>([]);
  // Bereits Ausgewähltes steht oben; die Reihenfolge springt beim Antippen nicht um.
  const [initial] = useState(scope.allowlist);

  const all = [...(chats ?? []), ...added.filter((a) => !(chats ?? []).some((c) => idsOf(c).includes(a.chatId)))];
  const sorted = [...all].sort(
    (a, b) => Number(matches(initial, b)) - Number(matches(initial, a)) || label(a).localeCompare(label(b), "de"),
  );
  const groups = sorted.filter((c) => isGroup(c.chatId));
  const people = sorted.filter((c) => !isGroup(c.chatId));

  // Ausnahmen, deren Chat gerade nicht in der Liste steht, bleiben sichtbar und aufhebbar.
  const known = new Set(people.flatMap(idsOf));
  const excluded = [
    ...people.filter((c) => matches(scope.blocklist, c)),
    ...scope.blocklist.filter((id) => !known.has(id)).map((id) => ({ chatId: id, name: "" })),
  ];

  const allow = (c: WhatsAppChatDto) => onChange({ ...scope, allowlist: toggled(scope.allowlist, c) });
  const block = (c: WhatsAppChatDto) => onChange({ ...scope, blocklist: toggled(scope.blocklist, c) });

  const findNumber = async (number: string) => {
    const r = await resolveWhatsAppChat(sessionId, number);
    if (!r.exists) throw new Error("Diese Nummer hat kein WhatsApp.");
    const aliases = [r.chatId, r.lid].filter((x): x is string => !!x);
    const chat = people.find((c) => idsOf(c).some((id) => aliases.includes(id))) ?? { chatId: r.chatId, name: "", aliases };
    if (!people.includes(chat)) setAdded((prev) => [...prev, chat]);
    return chat;
  };

  const reload = async () => {
    setReloading(true);
    await onReload();
    setReloading(false);
  };

  return (
    <div className="flex flex-col gap-6 font-sans text-sm text-nau-fg">
      <button
        type="button"
        role="switch"
        aria-checked={scope.allDirectChats}
        onClick={() => onChange({ ...scope, allDirectChats: !scope.allDirectChats })}
        className="flex min-h-11 w-full cursor-pointer items-center gap-4 text-left"
      >
        <span className="flex flex-1 flex-col gap-0.5">
          <span className="text-base font-medium">Alle Einzelchats</span>
          <span className="text-nau-fg-dim">Auch neue Kontakte sind automatisch dabei.</span>
        </span>
        <span
          className={
            "flex h-7 w-12 shrink-0 items-center rounded-full p-1 transition-colors " +
            (scope.allDirectChats ? "bg-nau-accent" : "bg-white/15")
          }
        >
          <span
            className={
              "h-5 w-5 rounded-full transition-transform " +
              (scope.allDirectChats ? "translate-x-5 bg-nau-bg" : "bg-nau-fg-dim")
            }
          />
        </span>
      </button>

      {scope.allDirectChats ? (
        <Section title="Ausnahmen" hint="Diese Chats liest der Agent nie.">
          {excluded.length > 0 && (
            <ul className="flex flex-wrap gap-2">
              {excluded.map((c) => (
                <li key={c.chatId}>
                  <button
                    type="button"
                    onClick={() => block(c)}
                    aria-label={`Ausnahme ${label(c)} aufheben`}
                    className="flex min-h-11 cursor-pointer items-center gap-2 rounded-xl border border-nau-line px-3.5 hover:border-nau-accent"
                  >
                    {label(c)} <X size={16} aria-hidden />
                  </button>
                </li>
              ))}
            </ul>
          )}
          <Search
            placeholder="Name oder Nummer ausnehmen"
            chats={people.filter((c) => !matches(scope.blocklist, c))}
            onPick={block}
            onNumber={async (n) => {
              const chat = await findNumber(n);
              if (!matches(scope.blocklist, chat)) block(chat);
            }}
          />
        </Section>
      ) : (
        <Section title="Einzelchats" hint="Wähle, welche der Agent lesen darf.">
          <Search
            placeholder="Name oder Nummer hinzufügen"
            chats={people.filter((c) => !matches(scope.allowlist, c))}
            onPick={allow}
            onNumber={async (n) => {
              const chat = await findNumber(n);
              if (!matches(scope.allowlist, chat)) allow(chat);
            }}
          />
          <CheckList chats={people.filter((c) => matches(scope.allowlist, c) || matches(initial, c))} selected={scope.allowlist} onToggle={allow} />
        </Section>
      )}

      <Section title="Gruppen" hint="Schalte nur die ein, in denen der Agent mitlesen soll.">
        {chats === null ? (
          <p className="text-nau-fg-dim">Gruppen werden geladen …</p>
        ) : groups.length === 0 ? (
          <p className="text-nau-fg-dim">Noch keine Gruppen gefunden. Nach dem Koppeln kann das etwas dauern.</p>
        ) : (
          <FilteredCheckList chats={groups} selected={scope.allowlist} onToggle={allow} />
        )}
        <button
          type="button"
          onClick={() => void reload()}
          disabled={reloading}
          className="min-h-11 cursor-pointer self-start text-nau-fg-dim underline underline-offset-4 hover:text-nau-fg disabled:opacity-40"
        >
          {reloading ? "Wird geladen …" : "Liste aktualisieren"}
        </button>
      </Section>
    </div>
  );
}

function Section({ title, hint, children }: { title: string; hint: string; children: React.ReactNode }) {
  return (
    <section aria-label={title} className="flex flex-col gap-3 border-t border-nau-line pt-5">
      <div>
        <h4 className="text-base font-medium">{title}</h4>
        <p className="text-nau-fg-dim">{hint}</p>
      </div>
      {children}
    </section>
  );
}

const INPUT =
  "min-h-11 w-full rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-2.5 text-base text-nau-fg lg:max-w-[360px]";
const MAX_RESULTS = 6;

interface SearchProps {
  placeholder: string;
  chats: WhatsAppChatDto[];
  onPick: (c: WhatsAppChatDto) => void;
  onNumber: (number: string) => Promise<void>;
}

/** Suchfeld statt langer Liste: Treffer erscheinen erst beim Tippen. */
function Search({ placeholder, chats, onPick, onNumber }: SearchProps) {
  const [query, setQuery] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const text = query.trim().toLowerCase();
  // „0151 …“ und „+49 151 …“ meinen dieselbe Nummer.
  const digits = query.replace(/\D/g, "").replace(/^0+/, "");
  const isNumber = /^[\d\s+()/-]+$/.test(query) && digits.length >= 4;
  const hits = text
    ? chats.filter((c) => label(c).toLowerCase().includes(text) || (isNumber && c.chatId.split("@")[0].includes(digits)))
    : [];

  const addNumber = async () => {
    setBusy(true);
    setError(null);
    try {
      // Der Dienst erwartet die Nummer international.
      const national = /^\s*0[1-9]/.test(query);
      await onNumber(national ? `49${digits}` : digits);
      setQuery("");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="flex flex-col gap-2">
      <input
        type="search"
        aria-label={placeholder}
        placeholder={placeholder}
        value={query}
        onChange={(e) => {
          setQuery(e.target.value);
          setError(null);
        }}
        className={INPUT}
      />
      {hits.length > 0 && (
        <ul className="flex flex-col lg:max-w-[360px]">
          {hits.slice(0, MAX_RESULTS).map((c) => (
            <li key={c.chatId}>
              <button
                type="button"
                onClick={() => {
                  onPick(c);
                  setQuery("");
                }}
                className="min-h-11 w-full cursor-pointer truncate rounded-xl px-3.5 text-left hover:bg-white/[0.05]"
              >
                {label(c)}
              </button>
            </li>
          ))}
          {hits.length > MAX_RESULTS && (
            <li className="px-3.5 py-2 text-nau-fg-dim">{hits.length - MAX_RESULTS} weitere. Tippe mehr vom Namen.</li>
          )}
        </ul>
      )}
      {text && hits.length === 0 && !isNumber && <p className="text-nau-fg-dim">Kein Chat mit diesem Namen.</p>}
      {hits.length === 0 && isNumber && digits.length >= 7 && (
        <button
          type="button"
          onClick={() => void addNumber()}
          disabled={busy}
          className="min-h-11 cursor-pointer self-start rounded-xl border border-nau-line px-4 hover:border-nau-accent disabled:opacity-40"
        >
          {busy ? "Wird geprüft …" : `Nummer ${query.trim()} übernehmen`}
        </button>
      )}
      {error && <p role="alert" className="text-nau-danger">{error}</p>}
    </div>
  );
}

interface CheckListProps {
  chats: WhatsAppChatDto[];
  selected: string[];
  onToggle: (c: WhatsAppChatDto) => void;
}

function FilteredCheckList(props: CheckListProps) {
  const [query, setQuery] = useState("");
  const text = query.trim().toLowerCase();
  const visible = text ? props.chats.filter((c) => label(c).toLowerCase().includes(text)) : props.chats;
  return (
    <>
      {props.chats.length > 8 && (
        <input
          type="search"
          aria-label="Gruppe suchen"
          placeholder="Gruppe suchen"
          value={query}
          onChange={(e) => setQuery(e.target.value)}
          className={INPUT}
        />
      )}
      <div className="max-h-[340px] overflow-y-auto">
        <CheckList {...props} chats={visible} />
      </div>
      {visible.length === 0 && <p className="text-nau-fg-dim">Keine Gruppe mit diesem Namen.</p>}
    </>
  );
}

function CheckList({ chats, selected, onToggle }: CheckListProps) {
  if (chats.length === 0) return null;
  return (
    <ul className="flex flex-col">
      {chats.map((c) => (
        <li key={c.chatId}>
          <label className="flex min-h-11 cursor-pointer items-center gap-3">
            <input
              type="checkbox"
              checked={matches(selected, c)}
              onChange={() => onToggle(c)}
              className="h-5 w-5 shrink-0 cursor-pointer accent-nau-accent [color-scheme:dark]"
            />
            <span className="min-w-0 truncate">{label(c)}</span>
          </label>
        </li>
      ))}
    </ul>
  );
}
