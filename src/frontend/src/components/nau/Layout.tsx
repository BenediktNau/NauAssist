import { useEffect, useRef, useState } from "react";
import { Header } from "@/components/nau/Header";
import { MobileTabBar } from "@/components/nau/MobileTabBar";
import type { AppPage } from "@/App";
import { navTabs, type TabKey } from "@/components/nau/tabs";
import { Composer } from "@/components/mail/Composer";
import { NauPanel } from "@/components/nau/NauPanel";
import { PageStack, type StackPage } from "@/components/nau/PageStack";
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
  pages: StackPage<TabKey>[];
  /** Den nächsten Tab-Wechsel zeigen (nicht, wenn die ganze Hülle hereingleitet). */
  animate: boolean;
  preload: boolean;
}

/**
 * Persistente Hülle der Tab-Seiten (Chat / Kalender / Mail / Watcher):
 * schwebender Glas-Header oben, schwebende MobileTabBar unten, dahinter der
 * wechselnde Content über die volle Fläche.
 *
 * Header und Tab-Leiste stehen beim Wechsel still, die Seiten dahinter schieben sich
 * (siehe `PageStack`) und bleiben danach verborgen bestehen.
 *
 * `main` füllt die ganze Hülle, damit Inhalt unter dem Glas durchscrollen kann;
 * den nötigen Abstand polstern die Seiten selbst (`.nau-page-scroll` bzw.
 * `--nau-header-h` / `--nau-tabbar-space`).
 *
 * Seitliches Wischen wechselt zum Nachbar-Tab — außer ein Bereich unter dem
 * Finger verarbeitet die Geste selbst (siehe `useSwipeNavigation`).
 */
/** Seiten mit Schnellchat — auf der Chat-Seite steht der Chat selbst. */
const WITH_NAU: TabKey[] = ["calendar", "mail"];
const PANEL_WIDTH = 352;
const PANEL_EXIT_MS = 380;

/** Bleibt nach `on` noch kurz true, damit etwas hinausgleiten kann. */
function useLinger(on: boolean, ms: number): boolean {
  const [kept, setKept] = useState(on);
  if (on && !kept) setKept(true);
  useEffect(() => {
    if (on || !kept) return;
    const id = window.setTimeout(() => setKept(false), ms);
    return () => window.clearTimeout(id);
  }, [on, kept, ms]);
  return kept;
}

export function Layout({ current, onNavigate, watchersEnabled, pages, animate, preload }: LayoutProps) {
  const mobile = useIsMobile();
  const nau = useNau();
  const hasNau = WITH_NAU.includes(current);
  const panelOpen = hasNau && nau.open;
  const panelShown = useLinger(panelOpen && !mobile, PANEL_EXIT_MS) || panelOpen;
  // Je Seite statt für alle: So bricht der Chat beim Hinausgleiten nicht um.
  const inset = nau.open && !mobile ? PANEL_WIDTH : 0;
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
    // `clip` statt `hidden`: Bekommt der Schnellchat beim Hereingleiten den Fokus, würde der Browser
    // sonst die ganze Hülle samt Kopfleiste zu ihm hin scrollen.
    <div ref={rootRef} className="relative h-dvh overflow-clip bg-nau-bg text-nau-fg">
      <main className="absolute inset-0">
        <PageStack
          current={current}
          animate={animate}
          preload={preload}
          pages={pages.map((p) => (WITH_NAU.includes(p.key) ? { ...p, style: { right: inset } } : p))}
        />
      </main>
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
          className={mobile ? undefined : "absolute bottom-0 z-50 motion-safe:animate-nau-mech-open h-[min(720px,calc(100%-5rem))] w-[min(620px,calc(100%-3rem))] pb-4"}
          style={mobile ? undefined : { right: panelOpen ? PANEL_WIDTH + 24 : 24 }}
        >
          <Composer key={composer.key} init={composer} accounts={accounts} mobile={mobile} />
        </div>
      )}
      {panelShown && (
        <div
          inert={!panelOpen}
          className={
            mobile
              ? undefined
              : cn(
                  "absolute inset-y-0 right-0 z-20",
                  panelOpen
                    ? "motion-safe:animate-nau-panel-in"
                    : "translate-x-full transition-transform duration-[380ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none",
                )
          }
        >
          <NauPanel onSetup={() => onNavigate("setup")} />
        </div>
      )}
    </div>
  );
}
