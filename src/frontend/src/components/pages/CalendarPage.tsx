import { CalendarBoard } from "@/components/calendar/CalendarBoard";
import { useNauView } from "@/lib/nauContext";
import type { AppPage } from "@/App";

interface CalendarPageProps {
  onNavigate: (page: AppPage) => void;
  focus: { date: Date; seq: number } | null;
}

export function CalendarPage({ onNavigate, focus }: CalendarPageProps) {
  useNauView(
    {
      label: "deinen Kalender",
      chips: ["Wann habe ich Zeit?", "Fass meine Woche zusammen", "Was kann ich verschieben?"],
      placeholder: "Frag etwas zu deinem Kalender",
    },
    () => ({ page: "kalender", selection: window.getSelection()?.toString().slice(0, 2000) || undefined }),
  );
  // Header + MobileTabBar liefert die Layout-Hülle; hier nur der scrollbare Inhalt.
  return (
    <div className="nau-page-scroll h-full overflow-y-auto">
      <div className="mx-auto w-full max-w-[1400px] px-4 py-6 lg:px-8 lg:py-8">
        <CalendarBoard variant="full" onNavigate={onNavigate} focus={focus} />
      </div>
    </div>
  );
}
