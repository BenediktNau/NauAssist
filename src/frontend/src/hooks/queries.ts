import { useCallback } from "react";
import { endOfDay, format, parseISO, startOfDay } from "date-fns";
import { keepPreviousData, queryOptions, useQuery, useQueryClient } from "@tanstack/react-query";
import { getCalendarRange, getCategories, NotConnectedError } from "@/api/calendar";
import { getCalendarSettings } from "@/api/calendar-settings";
import { getSetupStatus } from "@/api/setup";
import type { SuggestionStatus } from "@/api/suggestions";

/** Zentrale Query-Keys — Prefixe für partielle Invalidierung. */
export const queryKeys = {
  calendarSettings: ["calendar-settings"] as const,
  calendarRangePrefix: ["calendar-range"] as const,
  calendarRange: (fromIso: string, toIso: string) =>
    ["calendar-range", fromIso, toIso] as const,
  calendarTodayPrefix: ["calendar-today"] as const,
  calendarToday: (day: string) => ["calendar-today", day] as const,
  calendarCategories: ["calendar-categories"] as const,
  suggestionsPrefix: ["suggestions"] as const,
  suggestions: (filter: SuggestionStatus | "all") => ["suggestions", filter] as const,
  llmSettings: ["llm-settings"] as const,
  ollamaSettings: ["ollama-settings"] as const,
  agentSettings: ["agent-settings"] as const,
  capabilities: ["capabilities"] as const,
  notificationPreferences: ["notification-preferences"] as const,
  pushoverSettings: ["pushover-settings"] as const,
  chatHistory: ["chat-history"] as const,
  watchJobs: ["watch-jobs"] as const,
  mailPrefix: ["mail"] as const,
  setupStatus: ["setup-status"] as const,
  microsoftMail: ["microsoft-mail"] as const,
};

/** Einrichtungsstand des Nutzers (z. B. ob ein eigenes Sprachmodell existiert). */
export function useSetupStatusQuery() {
  return useQuery({
    queryKey: queryKeys.setupStatus,
    queryFn: getSetupStatus,
    staleTime: 60_000,
  });
}

/**
 * NotConnected (409) ändert sich nicht von allein — kein Retry darauf.
 * `failureCount < 1` spiegelt bewusst das globale `retry: 1` aus main.tsx.
 */
function retryUnlessNotConnected(failureCount: number, error: Error): boolean {
  return !(error instanceof NotConnectedError) && failureCount < 1;
}

export const calendarSettingsOptions = queryOptions({
  queryKey: queryKeys.calendarSettings,
  queryFn: getCalendarSettings,
});

export const useCalendarSettingsQuery = () => useQuery(calendarSettingsOptions);

export function calendarRangeOptions(from: Date, to: Date) {
  const fromIso = from.toISOString();
  const toIso = to.toISOString();
  return queryOptions({
    queryKey: queryKeys.calendarRange(fromIso, toIso),
    // Bounds aus den Key-Strings ableiten — Key und Fetch bleiben garantiert synchron.
    queryFn: () => getCalendarRange(new Date(fromIso), new Date(toIso)),
    retry: retryUnlessNotConnected,
  });
}

export function useCalendarRangeQuery(from: Date, to: Date, enabled: boolean) {
  return useQuery({ ...calendarRangeOptions(from, to), enabled, placeholderData: keepPreviousData });
}

export function todayEventsOptions() {
  // Tagesgrenze rollt erst beim nächsten Render über Mitternacht — bewusst in
  // Kauf genommen; Key und Fetch-Bereich bleiben dafür immer konsistent.
  const day = format(new Date(), "yyyy-MM-dd");
  return queryOptions({
    queryKey: queryKeys.calendarToday(day),
    queryFn: () => {
      const anchor = parseISO(day);
      return getCalendarRange(startOfDay(anchor), endOfDay(anchor));
    },
    retry: retryUnlessNotConnected,
  });
}

export const useTodayEventsQuery = () => useQuery(todayEventsOptions());

/** Invalidiert Kalender-Raster + Heute-Sidebar — Ersatz für den alten reloadKey. */
export function useInvalidateCalendar() {
  const queryClient = useQueryClient();
  return useCallback(() => {
    void queryClient.invalidateQueries({ queryKey: queryKeys.calendarRangePrefix });
    void queryClient.invalidateQueries({ queryKey: queryKeys.calendarTodayPrefix });
  }, [queryClient]);
}

/** Kategorienliste des Nutzers (Farben im Kalender). */
export const categoriesOptions = queryOptions({
  queryKey: queryKeys.calendarCategories,
  queryFn: getCategories,
  staleTime: 5 * 60_000,
  retry: retryUnlessNotConnected,
});

export const useCategoriesQuery = () => useQuery(categoriesOptions);
