import { useEffect, useMemo, useState } from "react";
import { createPortal } from "react-dom";
import { addDays, endOfDay, format, startOfDay } from "date-fns";
import { de } from "date-fns/locale";
import {
  createEvent,
  deleteEvent,
  NotConnectedError,
  updateEvent,
  type EventScope,
  type UpdateEventInput,
} from "@/api/calendar";
import { useCalendarRangeQuery, useCategoriesQuery } from "@/hooks/queries";
import { categoryColor, swatch } from "./eventColors";
import { formatTime, parseEvents, type ParsedEvent } from "./utils";

export type EditorState =
  | { mode: "create"; start: Date; end: Date; isAllDay?: boolean }
  | { mode: "edit"; event: ParsedEvent; confirmDelete?: boolean };

interface EventEditorProps {
  state: EditorState | null;
  onClose: () => void;
  /** Nach Speichern/Löschen; `autoCategorize` = KI ordnet gleich im Hintergrund ein. */
  onSaved: (autoCategorize: boolean) => void;
}

type Importance = "auto" | "important" | "normal";

const AUTO = "__auto__";

function pad(n: number): string {
  return String(n).padStart(2, "0");
}
function toDateTimeValue(d: Date): string {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
function toDateValue(d: Date): string {
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}
function parseDateTime(v: string): Date | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})$/.exec(v);
  return m ? new Date(+m[1], +m[2] - 1, +m[3], +m[4], +m[5]) : null;
}
function parseDate(v: string): Date | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(v);
  return m ? new Date(+m[1], +m[2] - 1, +m[3]) : null;
}

const inputClass =
  "w-full rounded-xl border border-nau-line bg-white/[0.02] px-3 py-2 font-sans text-base text-nau-fg placeholder:text-nau-fg-dim focus:border-nau-accent focus:outline-none";

export function EventEditor({ state, onClose, onSaved }: EventEditorProps) {
  if (!state) return null;
  // Key: frischer Formularzustand pro geöffnetem Termin.
  const key = state.mode === "create" ? `c-${state.start.getTime()}` : `e-${state.event.id}`;
  return createPortal(
    <EditorDialog key={key} state={state} onClose={onClose} onSaved={onSaved} />,
    document.body,
  );
}

function EditorDialog({ state, onClose, onSaved }: { state: EditorState } & Omit<EventEditorProps, "state">) {
  const editing = state.mode === "edit" ? state.event : null;
  const categoriesQuery = useCategoriesQuery();
  const catInfo = categoriesQuery.data;
  const supported = catInfo?.supported === true;
  const categories = catInfo?.categories ?? [];
  const ctx = { categories, supported };

  const initial = useMemo(() => {
    if (editing) {
      const inclusiveEnd = editing.isAllDay ? addDays(editing.endDate, -1) : editing.endDate;
      return {
        title: editing.title,
        isAllDay: editing.isAllDay,
        start: editing.startDate,
        end: inclusiveEnd,
        location: editing.location ?? "",
        description: editing.description ?? "",
        category: editing.categorySource === "user" && editing.category ? editing.category : AUTO,
        importance: (editing.importanceSource === "user"
          ? editing.isImportant
            ? "important"
            : "normal"
          : "auto") as Importance,
      };
    }
    const s = state.mode === "create" ? state.start : new Date();
    const e = state.mode === "create" ? state.end : new Date();
    return {
      title: "",
      isAllDay: state.mode === "create" && state.isAllDay === true,
      start: s,
      end: e,
      location: "",
      description: "",
      category: AUTO,
      importance: "auto" as Importance,
    };
  }, [editing, state]);

  const [title, setTitle] = useState(initial.title);
  const [isAllDay, setIsAllDay] = useState(initial.isAllDay);
  const [startValue, setStartValue] = useState(toDateTimeValue(initial.start));
  const [endValue, setEndValue] = useState(toDateTimeValue(initial.end));
  const [startDate, setStartDate] = useState(toDateValue(initial.start));
  const [endDate, setEndDate] = useState(toDateValue(initial.end));
  const [location, setLocation] = useState(initial.location);
  const [description, setDescription] = useState(initial.description);
  const [category, setCategory] = useState(initial.category);
  const [importance, setImportance] = useState<Importance>(initial.importance);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  /** Bei Serien: welche Aktion wartet auf die Wahl „nur dieser / ganze Serie“. */
  const [scopeFor, setScopeFor] = useState<"save" | "delete" | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(state.mode === "edit" && state.confirmDelete === true);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === "Escape" && !busy) onClose();
    };
    document.addEventListener("keydown", onKey);
    return () => document.removeEventListener("keydown", onKey);
  }, [onClose, busy]);

  const parsed = useMemo(() => {
    if (isAllDay) {
      const s = parseDate(startDate);
      const e = parseDate(endDate);
      if (!s || !e) return { error: "Ungültiges Datum." } as const;
      if (e < s) return { error: "Ende muss am Startdatum oder später liegen." } as const;
      return { start: s, end: addDays(e, 1) } as const;
    }
    const s = parseDateTime(startValue);
    const e = parseDateTime(endValue);
    if (!s || !e) return { error: "Ungültige Zeitangabe." } as const;
    if (e <= s) return { error: "Ende muss nach Start liegen." } as const;
    return { start: s, end: e } as const;
  }, [isAllDay, startDate, endDate, startValue, endValue]);

  const previewDay = "start" in parsed ? parsed.start : initial.start;
  const dayQuery = useCalendarRangeQuery(startOfDay(previewDay), endOfDay(previewDay), true);
  const dayEvents = useMemo(
    () =>
      parseEvents(dayQuery.data ?? [])
        .filter((e) => !editing || e.id !== editing.id)
        .sort((a, b) => a.startDate.getTime() - b.startDate.getTime()),
    [dayQuery.data, editing],
  );

  const trimmedTitle = title.trim();
  const valid = trimmedTitle.length > 0 && "start" in parsed;

  const timesChanged =
    editing !== null &&
    "start" in parsed &&
    (parsed.start.getTime() !== editing.startDate.getTime() ||
      parsed.end.getTime() !== editing.endDate.getTime() ||
      isAllDay !== editing.isAllDay);

  const fail = (e: unknown, fallback: string) => {
    if (e instanceof NotConnectedError) setError("Dein Kalender ist nicht verbunden.");
    else setError(e instanceof Error ? e.message : fallback);
  };

  const save = async (scope: EventScope) => {
    if (!valid || busy || !("start" in parsed)) return;
    setBusy(true);
    setError(null);
    const autoCategory = category === AUTO;
    const autoImportance = importance === "auto";
    try {
      if (!editing) {
        await createEvent({
          title: trimmedTitle,
          start: parsed.start,
          end: parsed.end,
          isAllDay,
          location: location.trim() || null,
          description: description.trim() || null,
          category: supported && !autoCategory ? category : null,
          isImportant: supported && !autoImportance ? importance === "important" : null,
        });
        onSaved(supported && (autoCategory || autoImportance));
      } else {
        const update: UpdateEventInput = {};
        if (trimmedTitle !== editing.title) update.title = trimmedTitle;
        if ((location.trim() || null) !== (editing.location || null)) update.location = location.trim();
        if ((description.trim() || null) !== (editing.description || null)) update.description = description.trim();
        if (timesChanged) {
          update.start = parsed.start;
          update.end = parsed.end;
          update.isAllDay = isAllDay;
        }
        if (supported && category !== initial.category) update.category = autoCategory ? "" : category;
        if (supported && importance !== initial.importance) {
          if (autoImportance) update.importanceAuto = true;
          else update.isImportant = importance === "important";
        }
        if (Object.keys(update).length > 0) {
          await updateEvent(editing.id, update, scope);
        }
        onSaved(false);
      }
      onClose();
    } catch (e) {
      fail(e, "Speichern fehlgeschlagen.");
      setScopeFor(null);
    } finally {
      setBusy(false);
    }
  };

  const remove = async (scope: EventScope) => {
    if (!editing || busy) return;
    setBusy(true);
    setError(null);
    try {
      await deleteEvent(editing.id, scope);
      onSaved(false);
      onClose();
    } catch (e) {
      fail(e, "Löschen fehlgeschlagen.");
      setScopeFor(null);
    } finally {
      setBusy(false);
    }
  };

  const requestSave = () => {
    if (!valid) return;
    // Zeitänderung an einer Serien-Instanz gilt nur für diesen Termin (sonst würde die Serie verschoben).
    if (editing?.isSeriesInstance && !timesChanged) setScopeFor("save");
    else void save("instance");
  };

  const requestDelete = () => {
    if (editing?.isSeriesInstance) setScopeFor("delete");
    else void remove("instance");
  };

  const runScoped = (scope: EventScope) => {
    if (scopeFor === "save") void save(scope);
    else if (scopeFor === "delete") void remove(scope);
  };

  return (
    <div
      className="fixed inset-0 z-[90] flex items-stretch justify-center bg-black/50 backdrop-blur-md motion-safe:animate-nau-mech-fade sm:items-center sm:p-4"
      onMouseDown={(e) => {
        if (e.target === e.currentTarget && !busy) onClose();
      }}
    >
      <div
        role="dialog"
        aria-modal="true"
        aria-label={editing ? "Termin bearbeiten" : "Neuer Termin"}
        className="flex h-full w-full flex-col overflow-hidden nau-glass shadow-[0_16px_48px_rgba(0,0,0,0.55)] animate-nau-mech-open sm:h-auto sm:max-h-[90vh] sm:max-w-[560px] sm:rounded-2xl"
      >
        <header className="flex items-center justify-between border-b border-nau-line px-5 py-3 pt-[calc(env(safe-area-inset-top)+0.75rem)] sm:pt-3">
          <span className="font-sans text-base font-medium text-nau-fg">
            {editing ? "Termin bearbeiten" : "Neuer Termin"}
          </span>
          <button
            type="button"
            onClick={onClose}
            disabled={busy}
            className="cursor-pointer rounded-xl border border-nau-line bg-transparent px-2.5 py-1 font-mono text-[10px] tracking-mono-wide text-nau-fg-dim hover:border-nau-accent hover:text-nau-accent"
          >
            SCHLIESSEN
          </button>
        </header>

        <form
          className="flex flex-1 flex-col gap-4 overflow-y-auto px-5 py-4"
          onSubmit={(e) => {
            e.preventDefault();
            requestSave();
          }}
        >
          <Field label="Titel">
            <input
              type="text"
              autoFocus={!editing}
              value={title}
              onChange={(e) => setTitle(e.target.value)}
              placeholder="z. B. Zahnarzt"
              className={inputClass}
            />
          </Field>

          <label className="flex cursor-pointer items-center gap-2.5 font-sans text-sm text-nau-fg-dim">
            <input
              type="checkbox"
              checked={isAllDay}
              onChange={(e) => setIsAllDay(e.target.checked)}
              className="h-4 w-4 accent-nau-accent"
            />
            Ganztägig
          </label>

          {isAllDay ? (
            <div className="grid grid-cols-2 gap-3">
              <Field label="Von">
                <input
                  type="date"
                  value={startDate}
                  onChange={(e) => {
                    setStartDate(e.target.value);
                    if (e.target.value > endDate) setEndDate(e.target.value);
                  }}
                  className={inputClass}
                />
              </Field>
              <Field label="Bis">
                <input
                  type="date"
                  value={endDate}
                  min={startDate}
                  onChange={(e) => setEndDate(e.target.value)}
                  className={inputClass}
                />
              </Field>
            </div>
          ) : (
            <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
              <Field label="Beginn">
                <input
                  type="datetime-local"
                  value={startValue}
                  onChange={(e) => {
                    const prevStart = parseDateTime(startValue);
                    const prevEnd = parseDateTime(endValue);
                    const next = parseDateTime(e.target.value);
                    setStartValue(e.target.value);
                    // Dauer beibehalten, wenn der Beginn verschoben wird.
                    if (next && prevStart && prevEnd) {
                      setEndValue(toDateTimeValue(new Date(next.getTime() + (prevEnd.getTime() - prevStart.getTime()))));
                    }
                  }}
                  className={inputClass}
                />
              </Field>
              <Field label="Ende">
                <input
                  type="datetime-local"
                  value={endValue}
                  onChange={(e) => setEndValue(e.target.value)}
                  className={inputClass}
                />
              </Field>
            </div>
          )}

          <DayPreview day={previewDay} events={dayEvents} loading={dayQuery.isPending} />

          {supported && (
            <>
              <Field label="Kategorie">
                <div className="flex flex-wrap gap-1.5">
                  <Chip active={category === AUTO} onClick={() => setCategory(AUTO)}>
                    Automatisch
                  </Chip>
                  {categories.map((c) => (
                    <Chip
                      key={c.name}
                      active={category === c.name}
                      onClick={() => setCategory(c.name)}
                      color={swatch(c.colorIndex).accent}
                    >
                      {c.name}
                    </Chip>
                  ))}
                </div>
                {categories.length === 0 && (
                  <span className="font-sans text-xs text-nau-fg-dim">
                    Noch keine Kategorien – leg sie in den Einstellungen an.
                  </span>
                )}
              </Field>

              <Field label="Wichtig">
                <div className="flex flex-wrap gap-1.5">
                  <Chip active={importance === "auto"} onClick={() => setImportance("auto")}>
                    Automatisch
                  </Chip>
                  <Chip active={importance === "important"} onClick={() => setImportance("important")}>
                    Wichtig
                  </Chip>
                  <Chip active={importance === "normal"} onClick={() => setImportance("normal")}>
                    Nicht wichtig
                  </Chip>
                </div>
                {editing && importance === "auto" && editing.importanceSource === "ai" && (
                  <span className="font-sans text-xs text-nau-fg-dim">
                    Die KI hält diesen Termin für {editing.isImportant ? "wichtig" : "nicht wichtig"}.
                  </span>
                )}
                {editing && category === AUTO && editing.categorySource === "ai" && editing.category && (
                  <span className="font-sans text-xs text-nau-fg-dim">
                    Die KI hat ihn als{" "}
                    <span style={{ color: categoryColor(editing.category, ctx) }}>{editing.category}</span>{" "}
                    eingeordnet.
                  </span>
                )}
              </Field>
            </>
          )}

          <Field label="Ort">
            <input
              type="text"
              value={location}
              onChange={(e) => setLocation(e.target.value)}
              placeholder="optional"
              className={inputClass}
            />
          </Field>

          <Field label="Notiz">
            <textarea
              value={description}
              onChange={(e) => setDescription(e.target.value)}
              rows={3}
              placeholder="optional"
              className={`${inputClass} resize-none`}
            />
          </Field>

          {editing?.isSeriesInstance && timesChanged && (
            <div className="font-sans text-xs text-nau-fg-dim">
              Zeitänderungen gelten nur für diesen Termin der Serie.
            </div>
          )}

          {(error || ("error" in parsed && trimmedTitle.length > 0)) && (
            <div className="font-sans text-sm text-nau-danger">{error ?? ("error" in parsed ? parsed.error : "")}</div>
          )}

          {scopeFor ? (
            <div className="flex flex-col gap-2 rounded-xl border border-nau-line bg-white/[0.03] p-3">
              <span className="font-sans text-sm text-nau-fg">
                {scopeFor === "delete" ? "Diesen Serientermin löschen:" : "Änderung übernehmen für:"}
              </span>
              <div className="flex flex-wrap gap-2">
                <ActionButton onClick={() => runScoped("instance")} disabled={busy}>
                  Nur diesen Termin
                </ActionButton>
                <ActionButton onClick={() => runScoped("series")} disabled={busy} danger={scopeFor === "delete"}>
                  Ganze Serie
                </ActionButton>
                <ActionButton onClick={() => setScopeFor(null)} disabled={busy} subtle>
                  Abbrechen
                </ActionButton>
              </div>
            </div>
          ) : confirmDelete && editing ? (
            <div className="flex flex-col gap-2 rounded-xl border border-nau-danger/60 bg-white/[0.03] p-3">
              <span className="font-sans text-sm text-nau-fg">„{editing.title}“ wirklich löschen?</span>
              <div className="flex flex-wrap gap-2">
                <ActionButton onClick={requestDelete} disabled={busy} danger>
                  {busy ? "Lösche …" : "Löschen"}
                </ActionButton>
                <ActionButton onClick={() => setConfirmDelete(false)} disabled={busy} subtle>
                  Abbrechen
                </ActionButton>
              </div>
            </div>
          ) : (
            <div className="mt-auto flex items-center gap-2 border-t border-nau-line pt-4 pb-[env(safe-area-inset-bottom)]">
              {editing && (
                <ActionButton onClick={() => setConfirmDelete(true)} disabled={busy} danger subtle>
                  Löschen
                </ActionButton>
              )}
              <div className="ml-auto flex gap-2">
                <ActionButton onClick={onClose} disabled={busy} subtle>
                  Abbrechen
                </ActionButton>
                <button
                  type="submit"
                  disabled={!valid || busy}
                  className={
                    "cursor-pointer rounded-xl border-none px-4 py-2 font-sans text-sm font-medium transition-colors " +
                    (valid && !busy
                      ? "bg-nau-accent text-nau-bg hover:bg-yellow-300"
                      : "cursor-not-allowed bg-white/[0.06] text-nau-fg-dim")
                  }
                >
                  {busy ? "Speichere …" : editing ? "Speichern" : "Anlegen"}
                </button>
              </div>
            </div>
          )}
        </form>
      </div>
    </div>
  );
}

/** Belegte Zeiten am gewählten Tag – damit man beim Planen freie Lücken sieht. */
function DayPreview({ day, events, loading }: { day: Date; events: ParsedEvent[]; loading: boolean }) {
  return (
    <div className="rounded-xl border border-nau-line bg-white/[0.02] px-3 py-2">
      <div className="mb-1 font-sans text-xs text-nau-fg-dim">
        {format(day, "EEEE, d. MMMM", { locale: de })}
      </div>
      {loading ? (
        <div className="font-sans text-sm text-nau-fg-dim">Lade …</div>
      ) : events.length === 0 ? (
        <div className="font-sans text-sm text-nau-fg-dim">Noch nichts eingetragen.</div>
      ) : (
        <ul className="flex flex-col gap-0.5">
          {events.map((e) => (
            <li key={e.id} className="flex gap-3 font-sans text-sm text-nau-fg">
              <span className="w-[92px] shrink-0 font-mono text-xs leading-5 text-nau-fg-dim">
                {e.isAllDay ? "ganztägig" : `${formatTime(e.startDate)}–${formatTime(e.endDate)}`}
              </span>
              <span className="truncate">{e.title}</span>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

function Field({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div className="flex flex-col gap-1.5">
      <span className="font-sans text-xs text-nau-fg-dim">{label}</span>
      {children}
    </div>
  );
}

function Chip({
  active,
  onClick,
  color,
  children,
}: {
  active: boolean;
  onClick: () => void;
  color?: string;
  children: React.ReactNode;
}) {
  return (
    <button
      type="button"
      onClick={onClick}
      className={
        "inline-flex cursor-pointer items-center gap-1.5 rounded-full border px-3 py-1 font-sans text-sm transition-colors " +
        (active ? "border-transparent bg-white/[0.14] text-nau-fg" : "border-nau-line bg-transparent text-nau-fg-dim hover:text-nau-fg")
      }
    >
      {color && <span className="h-2.5 w-2.5 rounded-[3px]" style={{ background: color }} />}
      {children}
    </button>
  );
}

function ActionButton({
  onClick,
  disabled,
  danger,
  subtle,
  children,
}: {
  onClick: () => void;
  disabled?: boolean;
  danger?: boolean;
  subtle?: boolean;
  children: React.ReactNode;
}) {
  const tone = danger
    ? subtle
      ? "border-transparent bg-transparent text-nau-danger hover:bg-white/[0.05]"
      : "border-transparent bg-nau-danger text-white"
    : subtle
      ? "border-nau-line bg-transparent text-nau-fg-dim hover:text-nau-fg"
      : "border-nau-line bg-white/[0.06] text-nau-fg hover:bg-white/[0.1]";
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      className={`cursor-pointer rounded-xl border px-3.5 py-2 font-sans text-sm disabled:cursor-not-allowed disabled:opacity-50 ${tone}`}
    >
      {children}
    </button>
  );
}
