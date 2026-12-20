import { useRef, type ReactNode } from "react";
import { Header } from "@/components/nau/Header";
import { MobileTabBar } from "@/components/nau/MobileTabBar";
import type { AppPage } from "@/App";
import { navTabs, type TabKey } from "@/components/nau/tabs";
import { useSwipeNavigation } from "@/hooks/useSwipe";

interface LayoutProps {
  /** Aktive Tab-Seite — steuert den gleitenden Indikator der MobileTabBar. */
  current: TabKey;
  onNavigate: (page: AppPage) => void;
  /** Capabilities-gated: Watcher-Tab nur zeigen, wenn Watch-Jobs am Backend aktiv sind. */
  watchersEnabled?: boolean;
  /** Austauschbarer, animierter Seiten-Inhalt. */
  children: ReactNode;
}

/**
 * Persistente Hülle der Tab-Seiten (Chat / Kalender / Empfehlungen / Watcher):
 * schwebender Glas-Header oben, schwebende MobileTabBar unten, dahinter der
 * wechselnde Content über die volle Fläche.
 *
 * Header und Tab-Leiste bleiben über Seitenwechsel hinweg gemountet — nur
 * `children` (in App über `key` neu gemountet + animiert) tauscht aus.
 *
 * `main` füllt die ganze Hülle, damit Inhalt unter dem Glas durchscrollen kann;
 * den nötigen Abstand polstern die Seiten selbst (`.nau-page-scroll` bzw.
 * `--nau-header-h` / `--nau-tabbar-space`). `overflow-hidden` kappt den
 * horizontalen Überhang der Wechsel-Animation.
 *
 * Seitliches Wischen wechselt zum Nachbar-Tab — außer ein Bereich unter dem
 * Finger verarbeitet die Geste selbst (siehe `useSwipeNavigation`).
 */
export function Layout({ current, onNavigate, watchersEnabled, children }: LayoutProps) {
  const rootRef = useRef<HTMLDivElement | null>(null);
  useSwipeNavigation(rootRef, (dir) => {
    const tabs = navTabs(watchersEnabled ?? false);
    const idx = tabs.findIndex((t) => t.key === current);
    const next = tabs[idx + (dir === "next" ? 1 : -1)];
    if (idx >= 0 && next) onNavigate(next.key);
  });

  return (
    <div ref={rootRef} className="relative h-dvh overflow-hidden bg-nau-bg text-nau-fg">
      <main className="absolute inset-0 overflow-hidden">{children}</main>
      <Header
        current={current}
        onSelect={onNavigate}
        onOpenSettings={() => onNavigate("settings")}
        watchersEnabled={watchersEnabled}
      />
      <MobileTabBar current={current} onSelect={onNavigate} watchersEnabled={watchersEnabled} />
    </div>
  );
}
