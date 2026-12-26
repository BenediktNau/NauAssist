import { useRef, type ReactNode } from "react";
import { Header } from "@/components/nau/Header";
import { MobileTabBar } from "@/components/nau/MobileTabBar";
import type { AppPage } from "@/App";
import { navTabs, type TabKey } from "@/components/nau/tabs";
import { Composer } from "@/components/mail/Composer";
import { NauPanel } from "@/components/nau/NauPanel";
import { useMailAccounts } from "@/hooks/useMail";
import { useIsMobile } from "@/hooks/useIsMobile";
import { useMailState } from "@/lib/mailContext";
import { useNau } from "@/lib/nauContext";
import { cn } from "@/lib/utils";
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
 * Persistente Hülle der Tab-Seiten (Chat / Kalender / Mail / Watcher):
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
/** Seiten mit Schnellchat — auf der Chat-Seite steht der Chat selbst. */
const WITH_NAU: TabKey[] = ["calendar", "mail"];

export function Layout({ current, onNavigate, watchersEnabled, children }: LayoutProps) {
  const mobile = useIsMobile();
  const nau = useNau();
  const hasNau = WITH_NAU.includes(current);
  const panelOpen = hasNau && nau.open;
  const { composer, openMail } = useMailState();
  const { accounts } = useMailAccounts();
  // Offene Mail bzw. Editor füllen am Handy den Bildschirm und haben unten eigene Knöpfe.
  const fullScreen = mobile && current === "mail" && (composer !== null || openMail !== null);
  const rootRef = useRef<HTMLDivElement | null>(null);
  useSwipeNavigation(rootRef, (dir) => {
    const tabs = navTabs(watchersEnabled ?? false);
    const idx = tabs.findIndex((t) => t.key === current);
    const next = tabs[idx + (dir === "next" ? 1 : -1)];
    if (idx >= 0 && next) onNavigate(next.key);
  });

  return (
    <div ref={rootRef} className="relative h-dvh overflow-hidden bg-nau-bg text-nau-fg">
      <main className={cn("absolute inset-0 overflow-hidden", panelOpen && !mobile && "right-[352px]")}>{children}</main>
      <Header
        current={current}
        onSelect={onNavigate}
        onOpenSettings={() => onNavigate("settings")}
        watchersEnabled={watchersEnabled}
        onToggleNau={hasNau ? () => nau.setOpen(!nau.open) : undefined}
        nauOpen={nau.open}
      />
      {!fullScreen && <MobileTabBar current={current} onSelect={onNavigate} watchersEnabled={watchersEnabled} />}
      {composer && current === "mail" && (mobile || !composer.inline) && (
        <div
          className={mobile ? undefined : "absolute bottom-0 z-50 h-[min(720px,calc(100%-5rem))] w-[min(620px,calc(100%-3rem))] pb-4"}
          style={mobile ? undefined : { right: panelOpen ? 352 + 24 : 24 }}
        >
          <Composer key={composer.key} init={composer} accounts={accounts} mobile={mobile} />
        </div>
      )}
      {panelOpen && (
        <div className={mobile ? undefined : "absolute inset-y-0 right-0 z-20"}>
          <NauPanel onSetup={() => onNavigate("setup")} />
        </div>
      )}
    </div>
  );
}
