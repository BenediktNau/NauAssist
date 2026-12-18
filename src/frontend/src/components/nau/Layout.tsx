import type { ReactNode } from "react";
import { Header } from "@/components/nau/Header";
import { MobileTabBar } from "@/components/nau/MobileTabBar";
import type { AppPage } from "@/App";
import type { TabKey } from "@/components/nau/tabs";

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
 */
export function Layout({ current, onNavigate, watchersEnabled, children }: LayoutProps) {
  return (
    <div className="relative h-dvh overflow-hidden bg-nau-bg text-nau-fg">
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
