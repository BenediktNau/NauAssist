import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { useQuery } from "@tanstack/react-query";
import { ChatView } from "@/components/ChatView";
import { SettingsPage } from "@/components/pages/SettingsPage";
import { SetupWizardPage } from "@/components/pages/SetupWizardPage";
import { CalendarPage } from "@/components/pages/CalendarPage";
import { MailPage } from "@/components/pages/MailPage";
import { WatchersPage } from "@/components/pages/WatchersPage";
import { Layout } from "@/components/nau/Layout";
import { PageStack, type StackPage } from "@/components/nau/PageStack";
import { MailProvider } from "@/components/mail/MailProvider";
import { RuleDialogHost } from "@/components/mail/RuleDialog";
import { NauProvider } from "@/components/nau/NauProvider";
import { ToastProvider } from "@/components/nau/ToastProvider";
import { NotificationProvider } from "@/components/notifications/NotificationProvider";
import { useChat } from "@/hooks/useChat";
import { useNauDrafts } from "@/hooks/useNauDrafts";
import { usePreload } from "@/hooks/usePreload";
import { ChatContext, useChatContext } from "@/lib/chatContext";
import type { Notice } from "@/api/notifications";
import { parseDeepLink } from "@/lib/deepLink";
import { INBOX, useMailState } from "@/lib/mailContext";
import { NavigationContext, type Navigation } from "@/lib/navigation";
import { microsoftReturn } from "@/lib/microsoftReturn";
import { pendingPairing } from "@/lib/pendingPairing";
import { useToast } from "@/lib/toastContext";
import { useProactiveEvents } from "@/hooks/useProactiveEvents";
import { queryKeys } from "@/hooks/queries";
import { getCapabilities } from "@/api/capabilities";

export type AppPage = "chat" | "calendar" | "mail" | "watchers" | "settings" | "setup";

// Chat ist die Heimat-Seite: Der Zurück-Knopf führt aus jeder anderen Seite zuerst
// hierhin zurück; erst von Chat aus verlässt man die App (bzw. schließt die PWA).
const HOME_PAGE: AppPage = "chat";

type TabPage = Exclude<AppPage, "settings" | "setup">;
const isTab = (page: AppPage): page is TabPage => page !== "settings" && page !== "setup";

interface View {
  page: AppPage;
  /** Zuletzt offener Tab — bleibt hinter Einstellungen und Einrichtung stehen. */
  tab: TabPage;
  /** Wechsel zwischen zwei Tabs: nur der Inhalt schiebt sich, Kopf- und Tab-Leiste stehen. */
  betweenTabs: boolean;
}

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
  const [{ page, tab, betweenTabs }, setView] = useState<View>({ page: HOME_PAGE, tab: "chat", betweenTabs: false });
  const showPage = useCallback(
    (next: AppPage) =>
      setView((v) => ({ page: next, tab: isTab(next) ? next : v.tab, betweenTabs: isTab(next) && isTab(v.page) })),
    [],
  );
  const [calendarFocus, setCalendarFocus] = useState<{ date: Date; seq: number } | null>(null);
  const toast = useToast();
  const [notices, setNotices] = useState<Notice[]>([]);
  useProactiveEvents(
    (subject, error) => toast(`„${subject || "Mail"}“ wurde nicht gesendet: ${error}`),
    (notice) => setNotices((all) => [...all.filter((n) => n.tag !== notice.tag), notice]),
  );
  const closeNotice = useCallback((tag: string) => setNotices((all) => all.filter((n) => n.tag !== tag)), []);

  const capsQuery = useQuery({ queryKey: queryKeys.capabilities, queryFn: getCapabilities });
  const watchersEnabled = capsQuery.data?.watchJobs ?? false;

  // Spiegelt die aktuelle Seite synchron — damit `navigate` ohne Seiteneffekt im
  // State-Updater entscheiden kann, ob ein neuer History-Eintrag nötig ist.
  const pageRef = useRef<AppPage>(page);

  // Einmalig: URL säubern, Basis-History-Eintrag (aktuelle Seite) verankern und
  // Browser-Zurück/Vor an die In-App-Navigation koppeln.
  useEffect(() => {
    // URL bleibt überall "/", gesteuert wird nur über den History-State. Den
    // Deep-Link-Param entfernen, damit ein Reload nicht erneut dorthin springt.
    const params = new URLSearchParams(window.location.search);
    for (const name of ["suggestion", "mail", "day", "microsoft"]) params.delete(name);
    const search = params.toString();
    const cleanUrl =
      window.location.pathname + (search ? `?${search}` : "") + window.location.hash;
    const baseState: NavState = { nauPage: pageRef.current };
    window.history.replaceState(baseState, "", cleanUrl);

    const onPopState = (event: PopStateEvent) => {
      const next = (event.state as NavState | null)?.nauPage ?? HOME_PAGE;
      pageRef.current = next;
      showPage(next);
    };
    window.addEventListener("popstate", onPopState);
    return () => window.removeEventListener("popstate", onPopState);
  }, [showPage]);

  const navigate = useCallback((next: AppPage) => {
    if (pageRef.current === next) return;
    pageRef.current = next;
    // Neuer History-Eintrag bei gleichbleibender URL ("/") — nur der State trägt
    // die Seite. Browser-Zurück löst dann `popstate` aus und blättert zur
    // vorherigen Seite (letztlich Chat).
    const nextState: NavState = { nauPage: next };
    window.history.pushState(nextState, "", window.location.href);
    showPage(next);
  }, [showPage]);

  // Mitten in der WhatsApp-Kopplung neu geladen oder von der Microsoft-Anmeldung zurück: dorthin.
  useEffect(() => {
    const microsoft = microsoftReturn.get();
    if (microsoft?.inSetup) navigate("setup");
    else if (microsoft || pendingPairing.get()) navigate("settings");
  }, [navigate]);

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

  // Ziel einer Benachrichtigung, beim Start aus der Adresse oder aus einer Karte in der App.
  const { setFolder, setOpenMail, setScope } = useMailState();
  const openLink = useCallback(
    (search: string) => {
      const link = parseDeepLink(search);
      if (link?.page === "calendar") navigation.showDay(link.day);
      if (link?.page !== "mail") return;
      // Sammelmeldung: Sie kann ein anderes Postfach betreffen als das gerade gewählte.
      if (!link.mail) setScope(null);
      setFolder(INBOX);
      setOpenMail(link.mail);
      navigate("mail");
    },
    [navigation, navigate, setFolder, setOpenMail, setScope],
  );
  const [startSearch] = useState(() => window.location.search);
  const started = useRef(false);
  useEffect(() => {
    if (started.current) return;
    started.current = true;
    openLink(startSearch);
  }, [openLink, startSearch]);

  useNauDrafts(navigate);
  const preload = usePreload(!useChatContext().historyPending, useMailState().scope, watchersEnabled);

  // Gleiche Elemente über den Wechsel hinweg: Dabei muss keine Seite neu gerechnet werden.
  const tabs = useMemo<StackPage<TabPage>[]>(
    () => [
      { key: "chat", keep: true, content: <ChatView onNavigate={navigate} /> },
      { key: "calendar", keep: true, content: <CalendarPage onNavigate={navigate} focus={calendarFocus} /> },
      {
        key: "mail",
        keep: true,
        content: (
          <MailPage
            onOpenSettings={() => navigate("settings")}
            onShowInCalendar={(s) => navigation.showDay(new Date(s.slots[0].start))}
          />
        ),
      },
      { key: "watchers", keep: watchersEnabled, content: <WatchersPage /> },
    ],
    [navigate, navigation, calendarFocus, watchersEnabled],
  );

  return (
    <NavigationContext.Provider value={navigation}>
      <NotificationProvider page={page} notices={notices} onCloseNotice={closeNotice} onOpenNotice={openLink}>
        <div className="relative h-dvh bg-nau-bg">
          <PageStack
            current={isTab(page) ? "tabs" : page}
            animate
            pages={[
              {
                key: "tabs",
                keep: true,
                content: (
                  <Layout
                    current={tab}
                    onNavigate={navigate}
                    watchersEnabled={watchersEnabled}
                    pages={tabs}
                    animate={betweenTabs}
                    preload={preload}
                  />
                ),
              },
              // Einstellungen und Einrichtung: Vollbild mit eigener Navigation, ohne Kopf- und Tab-Leiste.
              { key: "settings", content: <FullPage><SettingsPage onNavigate={navigate} /></FullPage> },
              { key: "setup", content: <FullPage><SetupWizardPage onNavigate={navigate} /></FullPage> },
            ]}
          />
        </div>
        <RuleDialogHost />
      </NotificationProvider>
    </NavigationContext.Provider>
  );
}

function FullPage({ children }: { children: ReactNode }) {
  return (
    <div data-page-scroll className="h-full overflow-y-auto">
      {children}
    </div>
  );
}
