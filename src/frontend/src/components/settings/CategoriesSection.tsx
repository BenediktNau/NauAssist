import { useState } from "react";
import { useQueryClient } from "@tanstack/react-query";
import { SectionHead } from "@/components/settings/SectionHead";
import { saveCategories, suggestCategories, type EventCategory } from "@/api/calendar";
import { queryKeys, useCategoriesQuery, useInvalidateCalendar } from "@/hooks/queries";
import { PALETTE, swatch } from "@/components/calendar/eventColors";

const MAX = 12;

/**
 * Kategorien für die KI-Einfärbung: Name, feste Farbe und ein Hinweis, was dazugehört.
 * Nur bei CalDAV – dort steht die Kategorie im Termin selbst.
 */
export function CategoriesSection() {
  const query = useCategoriesQuery();
  const queryClient = useQueryClient();
  const invalidateCalendar = useInvalidateCalendar();
  // Bearbeiteter Stand; null = unverändert (dann gilt die Serverliste).
  const [edited, setDraft] = useState<EventCategory[] | null>(null);
  const [busy, setBusy] = useState<"save" | "suggest" | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [info, setInfo] = useState<string | null>(null);

  const info0 = query.data;
  const draft = edited ?? info0?.categories ?? null;
  if (!info0 || draft === null) {
    return (
      <section className="mt-10 flex flex-col gap-4">
        <SectionHead label="Kategorien" title="Termine einfärben." kicker="Lade …" />
      </section>
    );
  }

  const dirty = JSON.stringify(draft) !== JSON.stringify(info0.categories);

  const update = (i: number, patch: Partial<EventCategory>) =>
    setDraft(draft.map((c, j) => (j === i ? { ...c, ...patch } : c)));

  const nextColor = () => {
    const used = new Set(draft.map((c) => c.colorIndex));
    for (let i = 0; i < PALETTE.length; i++) if (!used.has(i)) return i;
    return draft.length % PALETTE.length;
  };

  const save = async () => {
    setBusy("save");
    setError(null);
    setInfo(null);
    try {
      const clean = draft.map((c) => ({ ...c, name: c.name.trim(), hint: c.hint?.trim() || null }));
      const saved = await saveCategories(clean);
      setDraft(null);
      queryClient.setQueryData(queryKeys.calendarCategories, { ...info0, categories: saved });
      invalidateCalendar();
      setInfo("Gespeichert. Die KI ordnet deine kommenden Termine jetzt im Hintergrund ein.");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(null);
    }
  };

  const suggest = async () => {
    setBusy("suggest");
    setError(null);
    setInfo(null);
    try {
      const proposal = await suggestCategories();
      if (proposal.length === 0) {
        setInfo("Die KI hat keine Vorschläge gefunden – leg die Kategorien selbst an.");
      } else {
        setDraft(proposal);
        setInfo("Vorschlag übernommen. Passe ihn an und speichere.");
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(null);
    }
  };

  const inputClass =
    "w-full rounded-xl border border-nau-line bg-nau-bg px-3 py-2 font-sans text-sm text-nau-fg " +
    "placeholder:text-nau-fg-dim focus:border-nau-accent focus:outline-none";

  return (
    <section className="mt-10 flex flex-col gap-4">
      <SectionHead
        label="Kategorien"
        title="Termine einfärben."
        kicker="Jede Kategorie hat eine feste Farbe. Die KI ordnet deine Termine diesen Kategorien zu und markiert die seltenen wichtigen. Was du selbst festlegst, überschreibt sie nie."
      />

      {!info0.supported ? (
        <p className="font-sans text-sm text-nau-fg-dim">
          Kategorien gibt es nur für CalDAV-Kalender (z. B. Mailcow), weil sie direkt im Termin gespeichert werden.
        </p>
      ) : (
        <>
          {!info0.llmConfigured && (
            <p className="font-sans text-sm text-nau-fg-dim">
              Für das automatische Einordnen brauchst du ein eingerichtetes Sprachmodell.
            </p>
          )}

          {draft.length === 0 && (
            <p className="font-sans text-sm text-nau-fg-dim">
              Noch keine Kategorien. Lass dir welche aus deinen Terminen vorschlagen oder leg sie selbst an.
            </p>
          )}

          <ul className="flex flex-col gap-3">
            {draft.map((c, i) => (
              <li key={i} className="flex flex-col gap-2 rounded-2xl border border-nau-line bg-white/[0.02] p-3">
                <div className="flex items-center gap-2">
                  <span
                    className="inline-flex h-8 shrink-0 items-center rounded-lg px-3 font-sans text-sm"
                    style={{ background: swatch(c.colorIndex).bg, color: swatch(c.colorIndex).fg }}
                  >
                    {c.name.trim() || "Neu"}
                  </span>
                  <input
                    value={c.name}
                    onChange={(e) => update(i, { name: e.target.value })}
                    placeholder="Name, z. B. Sport"
                    maxLength={40}
                    className={inputClass}
                  />
                  <button
                    type="button"
                    onClick={() => setDraft(draft.filter((_, j) => j !== i))}
                    className="shrink-0 cursor-pointer rounded-lg border-none bg-transparent px-2 py-1 font-sans text-sm text-nau-fg-dim hover:text-nau-danger"
                    aria-label={`${c.name || "Kategorie"} entfernen`}
                  >
                    Entfernen
                  </button>
                </div>
                <div className="flex flex-wrap gap-1.5" role="radiogroup" aria-label="Farbe">
                  {PALETTE.map((p, idx) => (
                    <button
                      key={p.name}
                      type="button"
                      role="radio"
                      aria-checked={c.colorIndex === idx}
                      aria-label={p.name}
                      title={p.name}
                      onClick={() => update(i, { colorIndex: idx })}
                      className="h-6 w-8 cursor-pointer rounded-md border-2 p-0"
                      style={{
                        background: p.strongBg,
                        borderColor: c.colorIndex === idx ? "#f5f5f4" : "transparent",
                      }}
                    />
                  ))}
                </div>
                <input
                  value={c.hint ?? ""}
                  onChange={(e) => update(i, { hint: e.target.value })}
                  placeholder="Was gehört dazu? z. B. Training, Wettkämpfe, Fitnessstudio"
                  maxLength={200}
                  className={inputClass}
                />
              </li>
            ))}
          </ul>

          <div className="flex flex-wrap gap-2">
            <button
              type="button"
              onClick={() => setDraft([...draft, { name: "", colorIndex: nextColor(), hint: null }])}
              disabled={draft.length >= MAX || busy !== null}
              className="cursor-pointer rounded-xl border border-nau-line bg-transparent px-3.5 py-2 font-sans text-sm text-nau-fg hover:bg-white/[0.05] disabled:opacity-50"
            >
              Kategorie hinzufügen
            </button>
            {info0.llmConfigured && (
              <button
                type="button"
                onClick={() => void suggest()}
                disabled={busy !== null}
                className="cursor-pointer rounded-xl border border-nau-line bg-transparent px-3.5 py-2 font-sans text-sm text-nau-fg hover:bg-white/[0.05] disabled:opacity-50"
              >
                {busy === "suggest" ? "Die KI liest deine Termine …" : "Kategorien vorschlagen"}
              </button>
            )}
            <button
              type="button"
              onClick={() => void save()}
              disabled={!dirty || busy !== null || draft.some((c) => !c.name.trim())}
              className="ml-auto cursor-pointer rounded-xl border-none bg-nau-accent px-4 py-2 font-sans text-sm font-medium text-nau-bg hover:bg-yellow-300 disabled:cursor-not-allowed disabled:bg-white/[0.06] disabled:text-nau-fg-dim"
            >
              {busy === "save" ? "Speichere …" : "Speichern"}
            </button>
          </div>

          {error && <p className="font-sans text-sm text-nau-danger">{error}</p>}
          {info && <p className="font-sans text-sm text-nau-fg-dim">{info}</p>}
        </>
      )}
    </section>
  );
}
