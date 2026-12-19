import type { ReactNode } from "react";

interface SectionHeadProps {
  /** Kurzer Bereichsname über der Überschrift, z. B. „Sprachmodell“. */
  label: string;
  title: ReactNode;
  kicker?: ReactNode;
}

/** Einheitlicher Kopf aller Einstellungs-Bereiche (auch im Einrichtungs-Assistenten). */
export function SectionHead({ label, title, kicker }: SectionHeadProps) {
  return (
    <div className="mb-6 pt-2">
      <div className="mb-2 font-sans text-xs font-medium text-nau-fg-dim">{label}</div>
      <h2 className="m-0 mb-2 font-sans text-3xl font-normal leading-tight tracking-tight text-nau-fg">
        {title}
      </h2>
      {kicker && (
        <p className="m-0 max-w-[640px] font-sans text-sm leading-relaxed text-nau-fg-dim">
          {kicker}
        </p>
      )}
    </div>
  );
}
