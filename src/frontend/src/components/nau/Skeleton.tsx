import { cn } from "@/lib/utils";

/** Grauer Platzhalter in der Form des späteren Inhalts. */
export function Bone({ className }: { className?: string }) {
  return <div className={cn("rounded bg-white/[0.06]", className)} />;
}

/** Kommende Termine: Tagesüberschrift, darunter Zeilen wie in der Liste „Demnächst“. */
export function AgendaSkeleton() {
  return (
    <div role="status" aria-label="Lade Termine" className="nau-skeleton flex flex-col gap-5">
      {[3, 2, 3].map((rows, i) => (
        <div key={i}>
          <Bone className="mb-3 h-4 w-32" />
          <div className="flex flex-col gap-1.5">
            {Array.from({ length: rows }, (_, j) => (
              <Bone key={j} className="h-14 rounded-xl" />
            ))}
          </div>
        </div>
      ))}
    </div>
  );
}

/** Kalenderraster: Kopfzeile und Spalten mit ein paar angedeuteten Terminen. */
export function GridSkeleton({ columns, fill }: { columns: number; fill: boolean }) {
  const blocks = ["mt-10 h-16", "mt-28 h-24", "mt-16 h-12", "mt-40 h-20", "mt-6 h-28", "mt-32 h-14", "mt-20 h-16"];
  return (
    <div
      role="status"
      aria-label="Lade Termine"
      className={cn("overflow-hidden rounded-2xl border border-nau-line bg-nau-bg-alt", fill ? "h-full" : "h-[560px]")}
    >
      <div
        className="nau-skeleton grid h-full grid-rows-[56px_1fr] pl-12"
        style={{ gridTemplateColumns: `repeat(${columns}, minmax(0, 1fr))` }}
      >
        {Array.from({ length: columns }, (_, i) => (
          <div key={`h${i}`} className="grid place-items-center border-b border-l border-nau-line">
            <Bone className="h-6 w-6 rounded-full" />
          </div>
        ))}
        {Array.from({ length: columns }, (_, i) => (
          <div key={i} className="border-l border-nau-line px-1">
            <Bone className={cn("rounded-lg", blocks[i % blocks.length])} />
          </div>
        ))}
      </div>
    </div>
  );
}

export function ChatSkeleton() {
  return (
    <div role="status" aria-label="Lade Chat" className="nau-skeleton flex flex-col gap-6">
      <Bone className="h-12 w-3/5 self-end rounded-2xl" />
      <div className="grid gap-2.5">
        <Bone className="h-4 w-11/12" />
        <Bone className="h-4 w-4/5" />
        <Bone className="h-4 w-1/2" />
      </div>
      <Bone className="h-12 w-2/5 self-end rounded-2xl" />
      <div className="grid gap-2.5">
        <Bone className="h-4 w-4/5" />
        <Bone className="h-4 w-3/5" />
      </div>
    </div>
  );
}

export function MailListSkeleton() {
  return (
    <div role="status" aria-label="Lade Mails" className="nau-skeleton">
      {Array.from({ length: 8 }, (_, i) => (
        <div key={i} className="grid grid-cols-[36px_1fr] gap-3 border-b border-white/[0.06] px-4 py-[13px] lg:px-3.5 lg:py-3">
          <Bone className="h-9 w-9 rounded-[11px]" />
          <div className="grid h-16 content-center gap-2.5">
            <Bone className="h-3 w-2/5" />
            <Bone className="h-3 w-4/5" />
            <Bone className="h-3 w-3/5" />
          </div>
        </div>
      ))}
    </div>
  );
}

/** Mail-Bereich, solange die Postfächer noch nicht bekannt sind: gleiche Spalten wie später. */
export function MailSkeleton({ mobile }: { mobile: boolean }) {
  const list = (
    <div className="min-h-0 overflow-hidden border-nau-line lg:border-r">
      <div className="nau-skeleton grid gap-2.5 border-b border-nau-line px-3.5 pb-2.5 pt-2.5 lg:pt-3.5">
        <div className="flex min-h-11 items-center lg:min-h-7">
          <Bone className="h-5 w-32" />
        </div>
        <Bone className="h-11 rounded-xl lg:h-10" />
        <Bone className="h-9 w-3/5 rounded-full" />
      </div>
      <MailListSkeleton />
    </div>
  );
  if (mobile) return <div className="h-full overflow-hidden pt-[var(--nau-header-h)]">{list}</div>;
  return (
    <div className="grid h-full grid-cols-[224px_minmax(300px,380px)_minmax(0,1fr)] pt-[var(--nau-header-h)]">
      <div className="nau-skeleton grid content-start gap-3 border-r border-nau-line p-3.5">
        <Bone className="mb-2 h-10 rounded-xl" />
        {Array.from({ length: 6 }, (_, i) => (
          <Bone key={i} className="h-7 rounded-lg" />
        ))}
      </div>
      {list}
      <div />
    </div>
  );
}

export function CardsSkeleton() {
  return (
    <div role="status" aria-label="Lade" className="nau-skeleton flex flex-col gap-3">
      {Array.from({ length: 3 }, (_, i) => (
        <Bone key={i} className="h-36 rounded-2xl" />
      ))}
    </div>
  );
}
