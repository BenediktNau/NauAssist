import type { AppPage } from "@/App";

interface NotConnectedProps {
  onNavigate: (page: AppPage) => void;
}

/** Hinweis, solange der Nutzer keinen Kalender verbunden hat – unabhängig vom Anbieter. */
export function NotConnected({ onNavigate }: NotConnectedProps) {
  return (
    <div className="rounded-xl border border-nau-line bg-nau-bg-alt p-8 text-center">
      <div className="mb-3 font-sans text-xs font-medium text-nau-fg-dim">Keine Verbindung</div>
      <h2 className="m-0 mb-2 font-sans text-2xl font-normal text-nau-fg">
        Dein Kalender ist nicht verbunden.
      </h2>
      <p className="mx-auto mb-6 max-w-[480px] font-sans text-sm leading-relaxed text-nau-fg-dim">
        Verbinde in den Einstellungen deinen Kalender – Google oder dein Mailcow-Konto.
      </p>
      <button
        type="button"
        onClick={() => onNavigate("settings")}
        className="min-h-11 cursor-pointer rounded-xl border-none bg-nau-accent px-4 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-bg transition-opacity hover:opacity-90"
      >
        ZU DEN EINSTELLUNGEN →
      </button>
    </div>
  );
}
