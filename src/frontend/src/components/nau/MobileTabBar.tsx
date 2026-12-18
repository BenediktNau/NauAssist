import type { AppPage } from "@/App";
import { navTabs, type TabKey } from "@/components/nau/tabs";

interface MobileTabBarProps {
  /** Aktiver Tab — steuert Hervorhebung. */
  current: TabKey;
  /** Wechselt die Seite. Reicht direkt das `onNavigate`/`setPage` aus App durch. */
  onSelect: (page: AppPage) => void;
  /** Capabilities-gated: Tab nur zeigen, wenn Watch-Jobs am Backend aktiv sind. */
  watchersEnabled?: boolean;
}

/**
 * Schwebende Tab-Leiste für Mobile (< lg): eine Glas-Pille mit Abstand zum
 * Rand, über dem Inhalt. Auf Desktop (lg+) ausgeblendet — dort navigiert die
 * Pille im Header.
 *
 * Der aktive Tab trägt eine gelbe Pille, die beim Wechsel zum neuen Tab gleitet.
 * Respektiert die iOS-Safe-Area unten. Seiten lassen unten Platz über
 * `--nau-tabbar-space` (siehe index.css), damit der letzte Inhalt erreichbar bleibt.
 */
export function MobileTabBar({ current, onSelect, watchersEnabled = false }: MobileTabBarProps) {
  const tabs = navTabs(watchersEnabled);
  const activeIndex = tabs.findIndex((t) => t.key === current);

  return (
    <nav
      role="tablist"
      aria-label="Hauptnavigation"
      className="nau-glass fixed inset-x-0 bottom-[calc(0.75rem+env(safe-area-inset-bottom))] z-40 mx-auto w-[min(21rem,calc(100%-1.5rem))] rounded-full p-1.5 shadow-[0_10px_36px_rgba(0,0,0,0.55)] lg:hidden"
    >
      <div className="relative flex">
        {/* Gleitende Pille hinter dem aktiven Tab */}
        <span
          aria-hidden="true"
          className="pointer-events-none absolute inset-y-0 left-0 rounded-full bg-nau-accent/[0.14] transition-[transform,opacity] duration-[380ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none"
          style={{
            width: `${100 / tabs.length}%`,
            transform: `translateX(${Math.max(activeIndex, 0) * 100}%)`,
            opacity: activeIndex < 0 ? 0 : 1,
          }}
        />
        {tabs.map(({ key, label, name, Icon }) => {
          const active = current === key;
          return (
            <button
              key={key}
              type="button"
              role="tab"
              aria-selected={active}
              aria-label={name}
              onClick={() => onSelect(key)}
              className={
                "relative z-10 flex h-[52px] flex-1 cursor-pointer flex-col items-center justify-center gap-[3px] rounded-full bg-transparent font-mono text-[9px] tracking-mono transition-colors duration-300 " +
                (active ? "text-nau-accent" : "text-nau-fg-dim hover:text-nau-fg")
              }
            >
              <Icon size={20} strokeWidth={active ? 2 : 1.7} />
              <span>{label}</span>
            </button>
          );
        })}
      </div>
    </nav>
  );
}
