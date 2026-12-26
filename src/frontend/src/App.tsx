import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { ChatView } from "@/components/ChatView";
import { SettingsPage } from "@/components/pages/SettingsPage";
import { SetupWizardPage } from "@/components/pages/SetupWizardPage";
import { CalendarPage } from "@/components/pages/CalendarPage";
import { MailPage } from "@/components/pages/MailPage";
import { WatchersPage } from "@/components/pages/WatchersPage";
import { Layout } from "@/components/nau/Layout";
import { MailProvider } from "@/components/mail/MailProvider";
import { RuleDialogHost } from "@/components/mail/RuleDialog";
import { NauProvider } from "@/components/nau/NauProvider";
import { ToastProvider } from "@/components/nau/ToastProvider";
import { NotificationProvider } from "@/components/notifications/NotificationProvider";
import { useChat } from "@/hooks/useChat";
import { ChatContext } from "@/lib/chatContext";
import { NavigationContext, type Navigation } from "@/lib/navigation";
import { useToast } from "@/lib/toastContext";
import { useProactiveEvents } from "@/hooks/useProactiveEvents";
import { queryKeys } from "@/hooks/queries";
import { getCapabilities } from "@/api/capabilities";

export type AppPage = "chat" | "calendar" | "mail" | "watchers" | "settings" | "setup";

// Chat ist die Heimat-Seite: Der Zurück-Knopf führt aus jeder anderen Seite zuerst
// hierhin zurück; erst von Chat aus verlässt man die App (bzw. schließt die PWA).
const HOME_PAGE: AppPage = "chat";

// Reihenfolge bestimmt die Richtung der Wechsel-Animation (Inhalt gleitet zur
// Seite, in die auch der gelbe Navbar-Indikator wandert).
const PAGE_ORDER: Record<AppPage, number> = {
  chat: 0,
  calendar: 1,
  mail: 2,
  watchers: 3,
  settings: 4,
  setup: 5,
};

interface NavState {
  nauPage?: AppPage;
}

/** Zustand, der über allen Seiten liegt: Chat, Mail-Bereich, Schnellchat und Meldungen. */
export default function App() {
  return (
    <ToastProvider>
      <ChatProvider>
        <MailProvider>
          <NauProvider>
            <Pages />
          </NauProvider>
        </MailProvider>
      </ChatProvider>
    </ToastProvider>
  );
}

function ChatProvider({ children }: { children: ReactNode }) {
  const chat = useChat();
  return <ChatContext.Provider value={chat}>{children}</ChatContext.Provider>;
}

function Pages() {
  const [page, setPage] = useState<AppPage>(HOME_PAGE);
  const [calendarFocus, setCalendarFocus] = useState<{ date: Date; seq: number } | null>(null);
  const toast = useToast();
  useProactiveEvents((subject, error) => toast(`„${subject || "Mail"}“ wurde nicht gesendet: ${error}`));

  const capsQuery = useQuery({ queryKey: queryKeys.capabilities, queryFn: getCapabilities });
  const watchersEnabled = capsQuery.data?.watchJobs ?? false;

  // Spiegelt die aktuelle Seite synchron — damit `navigate` ohne Seiteneffekt im
  // State-Updater entscheiden kann, ob ein neuer History-Eintrag nötig ist.
  const pageRef = useRef<AppPage>(page);

  // Richtung des letzten Wechsels (rechts/links). Wird zusammen mit `page` im
  // selben Event gesetzt — beide Updates landen gebatcht im selben Render, sodass
  // die neue Seite gleich die passende Wechsel-Animation trägt.
  const [dir, setDir] = useState<"l" | "r">("r");

  // Einmalig: URL säubern, Basis-History-Eintrag (aktuelle Seite) verankern und
  // Browser-Zurück/Vor an die In-App-Navigation koppeln.
  useEffect(() => {
    // URL bleibt überall "/", gesteuert wird nur über den History-State. Den
    // Deep-Link-Param entfernen, damit ein Reload nicht erneut dorthin springt.
    const params = new URLSearchParams(window.location.search);
    params.delete("suggestion");
    const search = params.toString();
    const cleanUrl =
      window.location.pathname + (search ? `?${search}` : "") + window.location.hash;
    const baseState: NavState = { nauPage: pageRef.current };
    window.history.replaceState(baseState, "", cleanUrl);

    const onPopState = (event: PopStateEvent) => {
      const next = (event.state as NavState | null)?.nauPage ?? HOME_PAGE;
      setDir(PAGE_ORDER[next] >= PAGE_ORDER[pageRef.current] ? "r" : "l");
      pageRef.current = next;
      setPage(next);
    };
    window.addEventListener("popstate", onPopState);
    return () => window.removeEventListener("popstate", onPopState);
  }, []);

  const navigate = useCallback((next: AppPage) => {
    if (pageRef.current === next) return;
    setDir(PAGE_ORDER[next] >= PAGE_ORDER[pageRef.current] ? "r" : "l");
    pageRef.current = next;
    // Neuer History-Eintrag bei gleichbleibender URL ("/") — nur der State trägt
    // die Seite. Browser-Zurück löst dann `popstate` aus und blättert zur
    // vorherigen Seite (letztlich Chat).
    const nextState: NavState = { nauPage: next };
    window.history.pushState(nextState, "", window.location.href);
    setPage(next);
  }, []);

  const navigation = useMemo<Navigation>(
    () => ({
      navigate,
      showDay: (date) => {
        setCalendarFocus((f) => ({ date, seq: (f?.seq ?? 0) + 1 }));
        navigate("calendar");
      },
    }),
    [navigate],
  );

  const animClass =
    dir === "l"
      ? "motion-safe:animate-page-switch-left"
      : "motion-safe:animate-page-switch-right";

  return (
    <NavigationContext.Provider value={navigation}>
      <NotificationProvider page={page}>
        {page === "settings" ? (
          // Einstellungen und Einrichtung: Vollbild mit eigener Navigation, ohne Kopf- und Tab-Leiste.
          <div key="settings" className={"h-full " + animClass}>
            <SettingsPage onNavigate={navigate} />
          </div>
        ) : page === "setup" ? (
          <div key="setup" className={"h-full " + animClass}>
            <SetupWizardPage onNavigate={navigate} />
          </div>
        ) : (
          // Tab-Seiten teilen sich die persistente Layout-Hülle (Header + MobileTabBar).
          // Nur der innere, per `key` neu gemountete Content animiert beim Wechsel.
          <Layout current={page} onNavigate={navigate} watchersEnabled={watchersEnabled}>
            <div key={page} className={"h-full min-h-0 " + animClass}>
              {page === "calendar" ? (
                <CalendarPage onNavigate={navigate} focus={calendarFocus} />
              ) : page === "mail" ? (
                <MailPage onOpenSettings={() => navigate("settings")} onShowInCalendar={(s) => navigation.showDay(new Date(s.slots[0].start))} />
              ) : page === "watchers" ? (
                <WatchersPage />
              ) : (
                <ChatView onNavigate={navigate} />
              )}
            </div>
          </Layout>
        )}
        <RuleDialogHost />
      </NotificationProvider>
    </NavigationContext.Provider>
  );
}
