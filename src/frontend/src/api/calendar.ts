export interface CalendarEvent {
  id: string;
  title: string;
  start: string;
  end: string;
  description: string | null;
  location: string | null;
  isAllDay: boolean;
  /** Instanz einer wiederkehrenden Serie (Google: recurringEventId gesetzt). */
  isSeriesInstance: boolean;
  /** Kategorie aus der Nutzerliste (nur CalDAV). */
  category?: string | null;
  categorySource?: TagSource;
  isImportant?: boolean;
  importanceSource?: TagSource;
}

/** Herkunft von Kategorie/Wichtigkeit: none = noch offen, ai = KI, user = selbst gesetzt. */
export type TagSource = "none" | "ai" | "user";

export interface EventCategory {
  name: string;
  colorIndex: number;
  hint?: string | null;
}

export interface CategoriesInfo {
  categories: EventCategory[];
  /** Kategorien gibt es nur bei CalDAV. */
  supported: boolean;
  llmConfigured: boolean;
}

export class NotConnectedError extends Error {
  constructor() {
    super("Dein Kalender ist nicht verbunden.");
    this.name = "NotConnectedError";
  }
}

async function handleError(res: Response, url: string): Promise<never> {
  const body = (await res.json().catch(() => ({}))) as { error?: string; code?: string };
  if (res.status === 409 && (body.code === undefined || body.code === "not_connected")) {
    throw new NotConnectedError();
  }
  throw new Error(body.error ?? `${url} failed: ${res.status}`);
}

export async function getCalendarRange(
  from: Date,
  to: Date,
): Promise<CalendarEvent[]> {
  const url = `/api/calendar/range?from=${encodeURIComponent(from.toISOString())}&to=${encodeURIComponent(to.toISOString())}`;
  const res = await fetch(url);
  if (!res.ok) await handleError(res, url);
  const body = (await res.json()) as { events: CalendarEvent[] };
  return body.events;
}

export interface CreateEventInput {
  title: string;
  start: Date;
  end: Date;
  description?: string | null;
  location?: string | null;
  isAllDay: boolean;
  /** null/undefined = automatisch (KI ordnet ein). */
  category?: string | null;
  /** null/undefined = automatisch. */
  isImportant?: boolean | null;
}

export async function createEvent(input: CreateEventInput): Promise<{ id: string }> {
  const res = await fetch("/api/calendar/events", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      title: input.title,
      start: input.start.toISOString(),
      end: input.end.toISOString(),
      description: input.description ?? null,
      location: input.location ?? null,
      isAllDay: input.isAllDay,
      category: input.category ?? null,
      isImportant: input.isImportant ?? null,
    }),
  });
  if (!res.ok) await handleError(res, "/api/calendar/events");
  return (await res.json()) as { id: string };
}

export interface FreeSlot {
  start: string;
  end: string;
  status: "passes" | "soft" | "hard";
  violatedBy: string | null;
}

export async function findFreeSlots(
  from: Date,
  to: Date,
  durationMinutes: number,
): Promise<FreeSlot[]> {
  const res = await fetch("/api/calendar/free-slots", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({
      from: from.toISOString(),
      to: to.toISOString(),
      durationMinutes,
    }),
  });
  if (!res.ok) await handleError(res, "/api/calendar/free-slots");
  const body = (await res.json()) as { slots: FreeSlot[] };
  return body.slots;
}

export type EventScope = "instance" | "series";

export async function deleteEvent(
  eventId: string,
  scope: EventScope = "instance",
): Promise<void> {
  const url = `/api/calendar/events/${encodeURIComponent(eventId)}?scope=${scope}`;
  const res = await fetch(url, { method: "DELETE" });
  if (!res.ok) await handleError(res, url);
}

export interface UpdateEventInput {
  title?: string;
  start?: Date;
  end?: Date;
  description?: string | null;
  location?: string | null;
  isAllDay?: boolean;
  /** "" = zurück auf automatisch. */
  category?: string;
  isImportant?: boolean;
  /** true = Wichtigkeit wieder der KI überlassen. */
  importanceAuto?: boolean;
}

export async function updateEvent(
  eventId: string,
  update: UpdateEventInput,
  scope: EventScope = "instance",
): Promise<void> {
  const url = `/api/calendar/events/${encodeURIComponent(eventId)}?scope=${scope}`;
  const body: Record<string, unknown> = {};
  if (update.title !== undefined) body.title = update.title;
  if (update.start !== undefined) body.start = update.start.toISOString();
  if (update.end !== undefined) body.end = update.end.toISOString();
  if (update.description !== undefined) body.description = update.description;
  if (update.location !== undefined) body.location = update.location;
  if (update.isAllDay !== undefined) body.isAllDay = update.isAllDay;
  if (update.category !== undefined) body.category = update.category;
  if (update.isImportant !== undefined) body.isImportant = update.isImportant;
  if (update.importanceAuto !== undefined) body.importanceAuto = update.importanceAuto;

  const res = await fetch(url, {
    method: "PATCH",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
  if (!res.ok) await handleError(res, url);
}

export async function getCategories(): Promise<CategoriesInfo> {
  const url = "/api/calendar/categories";
  const res = await fetch(url);
  if (!res.ok) await handleError(res, url);
  return (await res.json()) as CategoriesInfo;
}

export async function saveCategories(categories: EventCategory[]): Promise<EventCategory[]> {
  const url = "/api/calendar/categories";
  const res = await fetch(url, {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ categories }),
  });
  if (!res.ok) await handleError(res, url);
  return ((await res.json()) as { categories: EventCategory[] }).categories;
}

export async function suggestCategories(): Promise<EventCategory[]> {
  const url = "/api/calendar/categories/suggest";
  const res = await fetch(url, { method: "POST" });
  if (!res.ok) await handleError(res, url);
  return ((await res.json()) as { categories: EventCategory[] }).categories;
}

export interface CategorizeResult {
  checked: number;
  updated: number;
  errors: number;
}

export async function categorizeEvents(
  from: Date,
  to: Date,
  reevaluateAi: boolean,
): Promise<CategorizeResult> {
  const url = "/api/calendar/categorize";
  const res = await fetch(url, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ from: from.toISOString(), to: to.toISOString(), reevaluateAi }),
  });
  if (!res.ok) await handleError(res, url);
  return (await res.json()) as CategorizeResult;
}
