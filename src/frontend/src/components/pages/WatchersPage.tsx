import { useMemo, useState } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { queryKeys } from "@/hooks/queries";
import { CardsSkeleton } from "@/components/nau/Skeleton";
import { useReveal } from "@/hooks/useReveal";
import {
  cancelWatchJob,
  listWatchJobs,
  pauseWatchJob,
  resumeWatchJob,
  type WatchJobDto,
  type WatchJobStatus,
} from "@/api/watch-jobs";

type Filter = "running" | "ended" | "all";

const FILTER_TABS: { key: Filter; label: string }[] = [
  { key: "running", label: "Laufend" },
  { key: "ended", label: "Beendet" },
  { key: "all", label: "Alle" },
];

const STATUS_LABEL: Record<WatchJobStatus, string> = {
  active: "Aktiv",
  paused: "Pausiert",
  fired: "Gemeldet",
  completed: "Erledigt",
  failed: "Fehler",
  expired: "Abgelaufen",
};

const isRunning = (status: WatchJobStatus) => status === "active" || status === "paused";

function statusClasses(status: WatchJobStatus): string {
  switch (status) {
    case "active":
      return "bg-nau-accent/15 text-nau-accent";
    case "paused":
    case "completed":
    case "fired":
      return "bg-white/[0.07] text-nau-fg-dim";
    default:
      return "bg-nau-danger/15 text-nau-danger";
  }
}

function kindLabel(kind: string): string {
  return kind === "briefing" ? "Briefing" : "Beobachtung";
}

function formatDateTime(iso: string | null): string {
  if (!iso) return "noch nie";
  const d = new Date(iso);
  const time = d.toLocaleTimeString("de-DE", { hour: "2-digit", minute: "2-digit" });
  const startOfDay = (x: Date) => new Date(x.getFullYear(), x.getMonth(), x.getDate()).getTime();
  const dayDiff = Math.round((startOfDay(d) - startOfDay(new Date())) / 86_400_000);
  if (dayDiff === 0) return `heute, ${time}`;
  if (dayDiff === 1) return `morgen, ${time}`;
  if (dayDiff === -1) return `gestern, ${time}`;
  return `${d.toLocaleDateString("de-DE", { day: "2-digit", month: "2-digit" })}, ${time}`;
}

function formatSchedule(job: WatchJobDto): string {
  if (job.dailyAt) return `täglich um ${job.dailyAt} Uhr`;
  const s = job.intervalSeconds;
  if (s % 86_400 === 0) return s === 86_400 ? "täglich" : `alle ${s / 86_400} Tage`;
  if (s % 3_600 === 0) return s === 3_600 ? "stündlich" : `alle ${s / 3_600} Stunden`;
  if (s >= 60) return `alle ${Math.round(s / 60)} Minuten`;
  return `alle ${s} Sekunden`;
}

/**
 * Watcher-Übersicht: laufende und beendete Hintergrund-Aufträge mit Zeitplan und letztem
 * Ergebnis. Angelegt wird per Chat; hier gibt es Pausieren, Fortsetzen und Beenden.
 */
export function WatchersPage() {
  const [filter, setFilter] = useState<Filter>("running");
  const [error, setError] = useState<string | null>(null);
  const [busyId, setBusyId] = useState<number | null>(null);
  const queryClient = useQueryClient();

  const jobsQuery = useQuery({
    queryKey: queryKeys.watchJobs,
    queryFn: listWatchJobs,
    // Fallback-Polling, falls der /api/events-Stream mal nicht verbunden ist.
    refetchInterval: 60_000,
  });

  const reveal = useReveal(jobsQuery.isPending);

  const jobs = useMemo(() => jobsQuery.data ?? [], [jobsQuery.data]);
  const visible = useMemo(
    () =>
      jobs.filter((j) =>
        filter === "all" ? true : filter === "running" ? isRunning(j.status) : !isRunning(j.status),
      ),
    [jobs, filter],
  );

  const run = async (action: (id: number) => Promise<void>, id: number) => {
    setError(null);
    setBusyId(id);
    try {
      await action(id);
      await queryClient.invalidateQueries({ queryKey: queryKeys.watchJobs });
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusyId(null);
    }
  };

  const loadError = jobsQuery.isError
    ? jobsQuery.error instanceof Error
      ? jobsQuery.error.message
      : "Laden fehlgeschlagen"
    : null;
  const displayError = error ?? loadError;

  return (
    <div className="nau-page-scroll h-full overflow-y-auto">
      <div className="mx-auto w-full max-w-[1100px] px-4 py-6 lg:px-8 lg:py-10">
          <>
            <div className="mb-4">
              <h1 className="m-0 font-sans text-lg font-semibold leading-tight text-nau-fg">
                Watcher
              </h1>
              <p className="m-0 mt-1 font-sans text-[13px] text-nau-fg-dim">
                Aufträge, die im Hintergrund laufen. Neue legst du im Chat an, zum Beispiel
                „Sag mir, wenn …“ oder „Informiere mich jeden Morgen um 7 über …“.
              </p>
            </div>

            <div
              role="tablist"
              aria-label="Status-Filter"
              className="mb-5 inline-flex rounded-xl border border-nau-line p-0.5"
            >
              {FILTER_TABS.map((t) => {
                const active = filter === t.key;
                return (
                  <button
                    key={t.key}
                    type="button"
                    role="tab"
                    aria-selected={active}
                    onClick={() => setFilter(t.key)}
                    className="cursor-pointer rounded-[10px] border-none px-2.5 py-1 font-sans text-[13px]"
                    style={{
                      background: active ? "#facc15" : "transparent",
                      color: active ? "#0a0a0a" : "#f5f5f4",
                    }}
                  >
                    {t.label}
                  </button>
                );
              })}
            </div>

            {displayError && (
              <div className="mb-4 rounded-xl border border-nau-danger bg-white/[0.02] px-4 py-3 font-sans text-sm text-nau-danger">
                {displayError}
              </div>
            )}

            {jobsQuery.isPending ? (
              <CardsSkeleton />
            ) : visible.length === 0 ? (
              <div className="rounded-2xl border border-nau-line bg-nau-bg-alt px-6 py-10 text-center font-sans text-sm text-nau-fg-dim">
                {filter === "running"
                  ? "Keine laufenden Watcher. Leg einen im Chat an."
                  : "Nichts gefunden."}
              </div>
            ) : (
              <ul className={"m-0 flex list-none flex-col gap-3 p-0" + (reveal ? " nau-reveal" : "")}>
                {visible.map((job) => (
                  <WatcherCard
                    key={job.id}
                    job={job}
                    busy={busyId === job.id}
                    onPause={() => run(pauseWatchJob, job.id)}
                    onResume={() => run(resumeWatchJob, job.id)}
                    onCancel={() => run(cancelWatchJob, job.id)}
                  />
                ))}
              </ul>
            )}
          </>
      </div>
    </div>
  );
}

interface WatcherCardProps {
  job: WatchJobDto;
  busy: boolean;
  onPause: () => void;
  onResume: () => void;
  onCancel: () => void;
}

function WatcherCard({ job, busy, onPause, onResume, onCancel }: WatcherCardProps) {
  const running = isRunning(job.status);

  return (
    <li className="rounded-2xl border border-nau-line bg-white/[0.03] p-4 lg:p-5">
      {/* Desktop: Inhalt links, Zeitplan und Aktionen rechts. Mobil untereinander. */}
      <div className="flex flex-col gap-4 lg:flex-row lg:gap-8">
        <div className="min-w-0 flex-1">
          <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
            <span className="rounded-md bg-white/[0.07] px-1.5 py-0.5 font-sans text-[11px] text-nau-fg-dim">
              {kindLabel(job.kind)}
            </span>
            <span
              className={"rounded-md px-1.5 py-0.5 font-sans text-[11px] " + statusClasses(job.status)}
            >
              {STATUS_LABEL[job.status]}
            </span>
          </div>

          <h2 className="m-0 mt-2 font-sans text-base font-medium text-nau-fg">{job.title}</h2>
          <p className="m-0 mt-1 font-sans text-sm leading-relaxed text-nau-fg-dim">{job.goal}</p>

          {job.lastSummary && (
            <div className="mt-3 rounded-xl border border-nau-line bg-white/[0.03] px-3.5 py-2.5">
              <div className="font-sans text-[12px] text-nau-fg-dim">Letztes Ergebnis</div>
              <p className="m-0 mt-0.5 font-sans text-sm leading-relaxed text-nau-fg">
                {job.lastSummary}
              </p>
            </div>
          )}
        </div>

        <div className="flex shrink-0 flex-col gap-4 lg:w-[250px] lg:border-l lg:border-nau-line lg:pl-8">
          <dl className="m-0 grid grid-cols-2 gap-x-4 gap-y-3 lg:grid-cols-1">
            <Fact label="Zeitplan" value={formatSchedule(job)} />
            {job.status === "active" && (
              <Fact label="Nächster Lauf" value={formatDateTime(job.nextDueAt)} />
            )}
            <Fact label="Zuletzt geprüft" value={formatDateTime(job.lastCheckedAt)} />
            <Fact
              label="Läufe · Quellen"
              value={`${job.checkCount} · ${job.sourceCount}`}
            />
          </dl>

          {running && (
            <div className="flex flex-wrap gap-2">
              {job.status === "active" ? (
                <ActionButton label="Pausieren" onClick={onPause} disabled={busy} />
              ) : (
                <ActionButton label="Fortsetzen" onClick={onResume} disabled={busy} primary />
              )}
              <ActionButton label="Beenden" onClick={onCancel} disabled={busy} danger />
            </div>
          )}
        </div>
      </div>
    </li>
  );
}

function Fact({ label, value }: { label: string; value: string }) {
  return (
    <div className="min-w-0">
      <dt className="font-sans text-[12px] text-nau-fg-dim">{label}</dt>
      <dd className="m-0 mt-0.5 font-sans text-sm text-nau-fg">{value}</dd>
    </div>
  );
}

interface ActionButtonProps {
  label: string;
  onClick: () => void;
  disabled?: boolean;
  primary?: boolean;
  danger?: boolean;
}

function ActionButton({ label, onClick, disabled, primary, danger }: ActionButtonProps) {
  const base =
    "inline-flex cursor-pointer items-center rounded-xl px-3 py-1.5 font-sans text-[13px] disabled:opacity-40 ";
  const look = primary
    ? "border-none bg-nau-accent font-medium text-nau-bg hover:bg-yellow-300"
    : "border border-nau-line bg-transparent text-nau-fg-dim hover:text-nau-fg" +
      (danger ? " hover:!text-nau-danger" : "");
  return (
    <button type="button" onClick={onClick} disabled={disabled} className={base + look}>
      {label}
    </button>
  );
}
