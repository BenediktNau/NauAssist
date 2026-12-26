import { useEffect, useRef, useState } from "react";
import { format } from "date-fns";
import { useQueryClient, type QueryClient } from "@tanstack/react-query";
import { listWatchJobs } from "@/api/watch-jobs";
import { AGENDA_STEP_DAYS, computeRange, defaultView } from "@/components/calendar/range";
import { calendarRangeOptions, calendarSettingsOptions, categoriesOptions, queryKeys, todayEventsOptions } from "@/hooks/queries";
import { mailAccountsOptions, mailDraftsOptions, mailFoldersOptions, messagesOptions } from "@/hooks/useMail";
import { INBOX } from "@/lib/mailContext";

/** Erst nach dem Start laden, damit der Chat Vorrang hat. */
const START_DELAY_MS = 400;

async function loadCalendar(client: QueryClient) {
  const settings = await client.fetchQuery(calendarSettingsOptions);
  if (!settings.isConnected) return;
  const now = new Date();
  const range = computeRange(defaultView(false), now, AGENDA_STEP_DAYS, format(now, "yyyy-MM-dd"));
  await Promise.all([
    client.prefetchQuery(calendarRangeOptions(range.from, range.to)),
    client.prefetchQuery(todayEventsOptions()),
    client.prefetchQuery(categoriesOptions),
  ]);
}

async function loadMail(client: QueryClient, scope: number | null) {
  const accounts = (await client.fetchQuery(mailAccountsOptions)).filter((a) => a.enabled);
  if (accounts.length === 0) return;
  const accountId = accounts.some((a) => a.id === scope) ? scope : null;
  await Promise.all([
    client.prefetchInfiniteQuery(messagesOptions({ accountId, folder: INBOX.path, q: "", filter: "all" })),
    client.prefetchQuery(mailFoldersOptions),
    client.prefetchQuery(mailDraftsOptions),
  ]);
}

/**
 * Holt nach dem Start im Hintergrund, was die anderen Bereiche beim Öffnen zeigen: den ersten
 * Kalenderzeitraum und die erste Seite des Posteingangs — unabhängig davon, wie groß Postfach und
 * Kalender sind. Liefert true, sobald die Seiten damit im Verborgenen aufgebaut werden können.
 */
export function usePreload(start: boolean, scope: number | null, watchers: boolean): boolean {
  const client = useQueryClient();
  const [ready, setReady] = useState(false);
  const input = useRef({ scope, watchers });
  useEffect(() => {
    input.current = { scope, watchers };
  });

  useEffect(() => {
    // Datensparmodus: nichts laden, was niemand geöffnet hat.
    const { connection } = navigator as Navigator & { connection?: { saveData?: boolean } };
    if (!start || connection?.saveData) return;
    let stopped = false;
    const id = window.setTimeout(() => {
      const { scope, watchers } = input.current;
      // Schlägt etwas fehl, zeigt die Seite es beim Öffnen selbst an.
      void Promise.allSettled([
        loadCalendar(client),
        loadMail(client, scope),
        ...(watchers ? [client.prefetchQuery({ queryKey: queryKeys.watchJobs, queryFn: listWatchJobs })] : []),
      ]).then(() => {
        if (!stopped) setReady(true);
      });
    }, START_DELAY_MS);
    return () => {
      stopped = true;
      window.clearTimeout(id);
    };
  }, [start, client]);

  return ready;
}
