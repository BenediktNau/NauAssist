import { useLayoutEffect, useRef, useState } from "react";
import { MessageSquareText, Settings } from "lucide-react";
import { useNotifications } from "@/lib/notificationContext";
import type { AppPage } from "@/App";
import { navTabs, type TabKey } from "@/components/nau/tabs";

interface HeaderProps {
  current: TabKey;
  onSelect: (page: AppPage) => void;
  onOpenSettings: () => void;
  watchersEnabled?: boolean;
  /** Schnellchat auf dieser Seite; fehlt er, gibt es keinen Knopf. */
  onToggleNau?: () => void;
  nauOpen: boolean;
}

/**
 * Schwebender Glas-Header: liegt über dem Inhalt, der darunter durchscrollt
 * (Scroll-Container polstern mit `--nau-header-h`, siehe index.css).
 *
 * Mobile: nur Brand + Settings — navigiert wird über <MobileTabBar /> unten.
 * Desktop (lg+): zusätzlich die Hauptnavigation als Pille in der Mitte.
 */
export function Header({
  current,
  onSelect,
  onOpenSettings,
  watchersEnabled = false,
  onToggleNau,
  nauOpen,
}: HeaderProps) {
  const tabs = navTabs(watchersEnabled);
  const notifications = useNotifications();

  // Gleitende Pille wie in der MobileTabBar. Die Desktop-Tabs sind unterschiedlich breit,
  // daher werden Position und Breite des aktiven Knopfs gemessen.
  const navRef = useRef<HTMLElement>(null);
  const buttonRefs = useRef(new Map<string, HTMLButtonElement>());
  const [pill, setPill] = useState<{ left: number; width: number } | null>(null);

  useLayoutEffect(() => {
    const measure = () => {
      const el = buttonRefs.current.get(current);
      setPill(el ? { left: el.offsetLeft, width: el.offsetWidth } : null);
    };
    measure();
    const nav = navRef.current;
    if (!nav) return;
    const ro = new ResizeObserver(measure);
    ro.observe(nav);
    return () => ro.disconnect();
  }, [current, tabs.length]);

  return (
    <header className="absolute inset-x-0 top-0 z-30 flex h-[var(--nau-header-h)] items-center justify-between border-b border-white/[0.07] bg-nau-bg/60 pl-4 pr-1.5 backdrop-blur-xl backdrop-saturate-150 lg:px-10">
      <div className="flex items-center gap-3">
        <button
          type="button"
          onClick={() => (notifications.visible ? notifications.hide() : notifications.show())}
          aria-label={notifications.count === 1 ? "1 offene Empfehlung zeigen" : `${notifications.count} offene Empfehlungen zeigen`}
          title="Offene Empfehlungen"
          className="relative -m-1.5 inline-flex h-11 w-11 cursor-pointer items-center justify-center"
        >
          <span className="inline-flex h-8 w-8 items-center justify-center rounded-[9px] bg-nau-accent font-mono text-[14px] font-bold text-nau-bg">
            N
          </span>
          {notifications.count > 0 && (
            <span
              aria-hidden="true"
              className="absolute right-0 top-0 grid h-5 min-w-5 place-items-center rounded-full border-2 border-nau-bg bg-nau-danger px-1 font-sans text-[11px] font-bold leading-none text-nau-bg"
            >
              {notifications.count > 99 ? "99" : notifications.count}
            </span>
          )}
        </button>
        <span className="font-sans text-lg font-semibold text-nau-fg">NauAssist</span>
      </div>

      <nav
        ref={navRef}
        aria-label="Hauptnavigation"
        className="absolute left-1/2 hidden -translate-x-1/2 gap-0.5 rounded-full border border-white/[0.08] bg-white/[0.04] p-1 lg:flex"
      >
        <span
          aria-hidden="true"
          className="pointer-events-none absolute inset-y-1 left-0 rounded-full bg-nau-accent/[0.14] transition-[transform,width,opacity] duration-[380ms] ease-[cubic-bezier(0.22,1,0.36,1)] motion-reduce:transition-none"
          style={{
            width: pill?.width ?? 0,
            transform: `translateX(${pill?.left ?? 0}px)`,
            opacity: pill ? 1 : 0,
          }}
        />
        {tabs.map(({ key, name, Icon }) => {
          const active = current === key;
          return (
            <button
              key={key}
              ref={(el) => {
                if (el) buttonRefs.current.set(key, el);
                else buttonRefs.current.delete(key);
              }}
              type="button"
              aria-current={active ? "page" : undefined}
              onClick={() => onSelect(key)}
              className={
                "relative z-10 inline-flex cursor-pointer items-center gap-2 rounded-full bg-transparent px-4 py-2 font-sans text-sm font-medium transition-colors duration-300 " +
                (active ? "text-nau-accent" : "text-nau-fg-dim hover:text-nau-fg")
              }
            >
              <Icon size={17} strokeWidth={1.8} />
              {name}
            </button>
          );
        })}
      </nav>

      <div className="flex items-center gap-1 lg:gap-2">
        {onToggleNau && (
          <button
            type="button"
            onClick={onToggleNau}
            aria-pressed={nauOpen}
            aria-label="Nau fragen"
            className={
              "inline-flex h-11 min-w-11 cursor-pointer items-center justify-center gap-2 rounded-full font-sans text-sm transition-colors hover:text-nau-accent lg:h-10 lg:border lg:px-4 " +
              (nauOpen ? "text-nau-accent lg:border-nau-accent/50 lg:bg-nau-accent/[0.13]" : "text-nau-fg-dim lg:border-white/[0.08] lg:bg-white/[0.04]")
            }
          >
            <MessageSquareText size={20} strokeWidth={1.6} />
            <span className="hidden xl:inline">Nau fragen</span>
          </button>
        )}
      <button
        type="button"
        onClick={onOpenSettings}
        aria-label="Einstellungen öffnen"
        className="inline-flex h-11 w-11 cursor-pointer items-center justify-center rounded-full text-nau-fg-dim transition-colors hover:text-nau-accent lg:h-10 lg:w-10 lg:border lg:border-white/[0.08] lg:bg-white/[0.04]"
      >
        <Settings size={20} strokeWidth={1.5} />
      </button>
      </div>
    </header>
  );
}
