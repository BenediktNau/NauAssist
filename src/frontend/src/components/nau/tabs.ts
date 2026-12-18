import { MessageSquare, CalendarDays, Sparkles, Radar } from "lucide-react";
import type { ComponentType } from "react";

export type TabKey = "chat" | "calendar" | "recommendations" | "watchers";

export interface TabDef {
  key: TabKey;
  /** Kurzlabel für die mobile Leiste. */
  label: string;
  /** Ausgeschriebener Name (Desktop-Navigation, aria-label). */
  name: string;
  Icon: ComponentType<{ size?: number; strokeWidth?: number }>;
}

const BASE_TABS: TabDef[] = [
  { key: "chat", label: "CHAT", name: "Chat", Icon: MessageSquare },
  { key: "calendar", label: "KALENDER", name: "Kalender", Icon: CalendarDays },
  { key: "recommendations", label: "EMPF.", name: "Empfehlungen", Icon: Sparkles },
];

const WATCHERS_TAB: TabDef = { key: "watchers", label: "WATCH", name: "Watcher", Icon: Radar };

/** Tabs der Hauptnavigation — Watcher nur, wenn Watch-Jobs am Backend aktiv sind. */
export function navTabs(watchersEnabled: boolean): TabDef[] {
  return watchersEnabled ? [...BASE_TABS, WATCHERS_TAB] : BASE_TABS;
}
