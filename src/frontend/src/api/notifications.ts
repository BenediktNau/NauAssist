export type MailNotifications = "off" | "personal" | "all";

export interface NotificationPreferences {
  mail: MailNotifications;
  /** Vorlauf der Terminerinnerung in Minuten; null = keine. */
  eventMinutes: number | null;
  allDayEvents: boolean;
  pushover: boolean;
}

/** Meldung, die der Server live an die offene App schickt. */
export interface Notice {
  kind: "mail" | "event";
  title: string;
  body: string;
  url: string;
  tag: string;
}

export async function getNotificationPreferences(): Promise<NotificationPreferences> {
  const res = await fetch("/api/settings/notifications");
  if (!res.ok) throw new Error(`GET /api/settings/notifications failed: ${res.status}`);
  return res.json();
}

export async function updateNotificationPreferences(value: NotificationPreferences): Promise<void> {
  const res = await fetch("/api/settings/notifications", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify(value),
  });
  if (!res.ok) {
    const body = (await res.json().catch(() => ({}))) as { error?: string };
    throw new Error(body.error ?? `PUT /api/settings/notifications failed: ${res.status}`);
  }
}
