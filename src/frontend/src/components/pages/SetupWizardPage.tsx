import { useEffect, useRef, useState } from "react";
import type { ReactNode } from "react";
import { ArrowLeft, Check } from "lucide-react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { queryKeys, useCalendarSettingsQuery, useSetupStatusQuery } from "@/hooks/queries";
import { PageLoader } from "@/components/nau/PageLoader";
import type { AppPage } from "@/App";
import {
  getLlmSettings,
  getOllamaSettings,
  type LlmSettings,
  type OllamaSettings,
} from "@/api/settings";
import type { CalendarSettings } from "@/api/calendar-settings";
import { getCapabilities } from "@/api/capabilities";
import { CalendarSection, LlmSection } from "@/components/pages/SettingsPage";
import { microsoftReturn } from "@/lib/microsoftReturn";
import { ImapSection } from "@/components/settings/ImapSection";
import { WhatsAppSection } from "@/components/settings/WhatsAppSection";

type StepKey = "model" | "calendar" | "mail" | "whatsapp" | "done";

const STEPS: { key: StepKey; label: string }[] = [
  { key: "model", label: "MODELL" },
  { key: "calendar", label: "KALENDER" },
  { key: "mail", label: "MAIL" },
  { key: "whatsapp", label: "WHATSAPP" },
  { key: "done", label: "FERTIG" },
];

interface SetupWizardPageProps {
  onNavigate: (page: AppPage) => void;
}

/**
 * Einrichtungs-Assistent: führt durch Modell (Pflicht) → Kalender → Mail → WhatsApp.
 * Bettet die Bereiche der Einstellungen ein und hält keinen eigenen Zustand – was erledigt ist,
 * kommt aus `/api/setup/status` (bei jedem Schrittwechsel neu geladen).
 */
export function SetupWizardPage({ onNavigate }: SetupWizardPageProps) {
  const rootRef = useRef<HTMLDivElement | null>(null);
  const queryClient = useQueryClient();
  const status = useSetupStatusQuery();
  const llmQuery = useQuery({ queryKey: queryKeys.llmSettings, queryFn: getLlmSettings });
  const ollamaQuery = useQuery({ queryKey: queryKeys.ollamaSettings, queryFn: getOllamaSettings });
  const calendarQuery = useCalendarSettingsQuery();
  const capsQuery = useQuery({ queryKey: queryKeys.capabilities, queryFn: getCapabilities });

  // Start beim ersten offenen Pflichtschritt: ohne Modell immer ①.
  const [step, setStep] = useState<StepKey>(() => (microsoftReturn.get() ? "mail" : "model"));

  const refetchStatus = status.refetch;
  useEffect(() => {
    void refetchStatus();
  }, [step, refetchStatus]);

  const s = status.data;
  const doneByStep: Record<StepKey, boolean> = {
    model: s?.llmConfigured ?? false,
    calendar: s?.calendarConnected ?? false,
    mail: s?.mailConfigured ?? false,
    whatsapp: s?.whatsAppConnected ?? false,
    done: false,
  };

  const index = STEPS.findIndex((x) => x.key === step);
  const go = (next: StepKey) => {
    setStep(next);
    rootRef.current?.closest("[data-page-scroll]")?.scrollTo({ top: 0 });
  };
  const next = () => {
    const target = STEPS[Math.min(index + 1, STEPS.length - 1)].key;
    // „Fertig“ gibt es erst mit Modell (Pflicht) – sonst zurück zu ①.
    go(target === "done" && !doneByStep.model ? "model" : target);
  };
  const back = () => go(STEPS[Math.max(index - 1, 0)].key);

  const setLlm = (l: LlmSettings) => queryClient.setQueryData(queryKeys.llmSettings, l);
  const setOllama = (o: OllamaSettings) => {
    queryClient.setQueryData(queryKeys.ollamaSettings, o);
    void refetchStatus();
  };
  const setCalendar = (c: CalendarSettings) => {
    queryClient.setQueryData(queryKeys.calendarSettings, c);
    void refetchStatus();
  };

  const pending =
    status.isPending ||
    llmQuery.isPending ||
    ollamaQuery.isPending ||
    calendarQuery.isPending ||
    capsQuery.isPending;
  const modelReady = doneByStep.model;
  const loadError =
    status.error?.message ??
    llmQuery.error?.message ??
    ollamaQuery.error?.message ??
    calendarQuery.error?.message ??
    null;

  let content: ReactNode;
  switch (step) {
    case "model":
      content =
        llmQuery.data && ollamaQuery.data ? (
          <LlmSection
            llm={llmQuery.data}
            setLlm={setLlm}
            ollama={ollamaQuery.data}
            setOllama={setOllama}
          />
        ) : null;
      break;
    case "calendar":
      content = calendarQuery.data ? (
        <CalendarSection calendar={calendarQuery.data} setCalendar={setCalendar} />
      ) : null;
      break;
    case "mail":
      content = (
        <div className="flex flex-col gap-5">
          {doneByStep.mail && (
            <div className="nau-glass rounded-xl border border-nau-accent px-4 py-3 font-mono text-[11px] tracking-mono text-nau-accent">
              // MAIL IST EINGERICHTET — Z. B. ÜBER DEIN MAILCOW-KONTO. WEITERE KONTEN KANNST DU
              HIER ERGÄNZEN.
            </div>
          )}
          <ImapSection anchor="setup-imap" inSetup />
        </div>
      );
      break;
    case "whatsapp":
      content = capsQuery.data?.whatsApp ? (
        <WhatsAppSection anchor="setup-whatsapp" />
      ) : (
        <div className="nau-glass rounded-xl border border-nau-line px-4 py-4 font-mono text-[11px] tracking-mono text-nau-fg-dim">
          // WHATSAPP IST AUF DIESER INSTANZ NICHT AKTIVIERT — EINFACH WEITER.
        </div>
      );
      break;
    case "done":
      content = (
        <div className="flex flex-col gap-5">
          <h2 className="m-0 font-sans text-3xl font-normal leading-tight tracking-tight text-nau-fg">
            Fertig eingerichtet.
          </h2>
          <ul className="m-0 flex list-none flex-col gap-2 p-0">
            {STEPS.filter((x) => x.key !== "done").map((x) => (
              <li
                key={x.key}
                className="flex items-center gap-3 font-mono text-[11px] tracking-mono-wide"
              >
                <span className={doneByStep[x.key] ? "text-nau-accent" : "text-nau-fg-dim"}>
                  {doneByStep[x.key] ? "✓" : "–"}
                </span>
                <span className={doneByStep[x.key] ? "text-nau-fg" : "text-nau-fg-dim"}>
                  {x.label} {doneByStep[x.key] ? "" : "— ÜBERSPRUNGEN"}
                </span>
              </li>
            ))}
          </ul>
          <p className="m-0 max-w-[600px] font-sans text-sm leading-relaxed text-nau-fg-dim">
            Alles lässt sich später in den Einstellungen ändern; den Assistenten findest du dort
            wieder.
          </p>
          <div>
            <button
              type="button"
              onClick={() => onNavigate("chat")}
              disabled={!modelReady}
              className="min-h-11 cursor-pointer rounded-xl border border-nau-accent bg-nau-accent px-5 py-2.5 font-mono text-[11px] tracking-mono-wide text-nau-bg transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
            >
              ZUM CHAT →
            </button>
          </div>
        </div>
      );
      break;
  }

  return (
    <div ref={rootRef} className="min-h-screen bg-nau-bg text-nau-fg">
      <header className="sticky top-0 z-10 border-b border-nau-line bg-nau-bg/90 backdrop-blur">
        <div className="mx-auto flex max-w-[860px] items-center gap-3 px-4 py-3 lg:px-14">
          <button
            type="button"
            onClick={() => onNavigate("chat")}
            aria-label="Zurück zum Chat"
            className="inline-flex h-11 w-11 shrink-0 items-center justify-center text-nau-fg-dim transition-colors hover:text-nau-accent"
          >
            <ArrowLeft size={20} strokeWidth={1.5} />
          </button>
          <span className="font-mono text-[11px] tracking-mono-xwide text-nau-fg-dim">
            // EINRICHTUNG
          </span>
        </div>
        <nav
          aria-label="Schritte"
          className="nau-no-scrollbar mx-auto flex max-w-[860px] gap-2 overflow-x-auto px-4 pb-3 lg:px-14"
        >
          {STEPS.map((x, i) => {
            const active = x.key === step;
            const done = doneByStep[x.key];
            // Ohne Modell sind die übrigen Schritte erreichbar, nur „Fertig“ nicht.
            const locked = x.key === "done" && !modelReady;
            return (
              <button
                key={x.key}
                type="button"
                onClick={() => go(x.key)}
                disabled={locked}
                aria-current={active ? "step" : undefined}
                className={
                  "flex min-h-11 shrink-0 cursor-pointer items-center gap-2 rounded-xl border px-3 py-2 font-mono text-[10px] tracking-mono-wide transition-colors disabled:cursor-not-allowed disabled:opacity-40 " +
                  (active
                    ? "border-nau-accent bg-nau-accent/10 text-nau-accent"
                    : "border-nau-line bg-white/[0.02] text-nau-fg-dim hover:border-nau-accent hover:text-nau-accent")
                }
              >
                <span
                  className={
                    "inline-flex h-5 w-5 items-center justify-center rounded-full border text-[10px] " +
                    (done ? "border-nau-accent bg-nau-accent text-nau-bg" : "border-current")
                  }
                >
                  {done ? <Check size={12} strokeWidth={2.5} /> : i + 1}
                </span>
                {x.label}
                {x.key === "model" && !done && <span className="text-nau-danger">· PFLICHT</span>}
              </button>
            );
          })}
        </nav>
      </header>

      {pending ? (
        <PageLoader label="Lade Einrichtung" />
      ) : (
        <main className="mx-auto max-w-[860px] px-4 pb-16 pt-6 lg:px-14 lg:pb-20 lg:pt-10">
          {loadError && (
            <div className="mb-6 rounded-xl border border-nau-danger px-4 py-3 font-mono text-[11px] tracking-mono text-nau-danger">
              // EINRICHTUNG NICHT LADBAR — {loadError}
            </div>
          )}
          {content}

          {step !== "done" && (
            <div className="mt-8 flex flex-col gap-3 border-t border-nau-line pt-5 lg:flex-row lg:items-center lg:justify-between">
              <button
                type="button"
                onClick={back}
                disabled={index === 0}
                hidden={index === 0}
                className="min-h-11 cursor-pointer rounded-xl border border-nau-line px-4 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim transition-colors hover:text-nau-accent disabled:invisible"
              >
                ← ZURÜCK
              </button>
              <div className="flex flex-col gap-2 lg:flex-row lg:items-center">
                {step === "model" && !modelReady && (
                  <span className="font-mono text-[10px] tracking-mono-wide text-nau-fg-dim">
                    // ERST VERBINDUNG SPEICHERN UND MODELL WÄHLEN
                  </span>
                )}
                {step === "whatsapp" && !modelReady && (
                  <span className="font-mono text-[10px] tracking-mono-wide text-nau-danger">
                    // MODELL FEHLT NOCH — WEITER FÜHRT ZU ①
                  </span>
                )}
                {step !== "model" && !doneByStep[step] && (
                  <button
                    type="button"
                    onClick={next}
                    className="min-h-11 cursor-pointer rounded-xl border border-nau-line px-4 font-mono text-[11px] tracking-mono-wide text-nau-fg-dim transition-colors hover:text-nau-accent"
                  >
                    ÜBERSPRINGEN
                  </button>
                )}
                <button
                  type="button"
                  onClick={next}
                  disabled={step === "model" && !modelReady}
                  className="min-h-11 cursor-pointer rounded-xl border border-nau-accent bg-nau-accent px-5 font-mono text-[11px] tracking-mono-wide text-nau-bg transition-opacity hover:opacity-90 disabled:cursor-not-allowed disabled:opacity-40"
                >
                  WEITER →
                </button>
              </div>
            </div>
          )}
        </main>
      )}
    </div>
  );
}
