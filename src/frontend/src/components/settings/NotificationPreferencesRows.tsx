import { useId } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { getNotificationPreferences, updateNotificationPreferences, type NotificationPreferences } from "@/api/notifications";
import { getPushoverSettings } from "@/api/pushover";
import { queryKeys } from "@/hooks/queries";
import { errorText, useToast } from "@/lib/toastContext";

const LEADS = [5, 10, 15, 30, 60, 120];
const leadLabel = (m: number) => (m < 60 ? `${m} Minuten vorher` : m === 60 ? "1 Stunde vorher" : `${m / 60} Stunden vorher`);

const selectClass =
  "min-h-11 w-full cursor-pointer rounded-xl border border-nau-line bg-nau-bg px-3 text-[15px] text-nau-fg focus:border-nau-accent focus:outline-none sm:w-[340px]";

/** Worüber Nau benachrichtigt. Gilt für alle Geräte und speichert sofort. */
export function NotificationPreferencesRows() {
  const id = useId();
  const toast = useToast();
  const queryClient = useQueryClient();
  const key = queryKeys.notificationPreferences;
  const query = useQuery({ queryKey: key, queryFn: getNotificationPreferences });
  const pushover = useQuery({ queryKey: queryKeys.pushoverSettings, queryFn: getPushoverSettings });

  const save = useMutation({
    mutationFn: updateNotificationPreferences,
    scope: { id: "notification-preferences" },
    mutationKey: key,
    onError: (e) => toast(`Nicht gespeichert: ${errorText(e)}`),
    // Erst nach der letzten Änderung nachladen, sonst überschreibt der alte Stand die neuere Auswahl.
    onSettled: () => {
      if (queryClient.isMutating({ mutationKey: key }) === 1) void queryClient.invalidateQueries({ queryKey: key });
    },
  });
  const value = query.data;
  const set = (change: Partial<NotificationPreferences>) => {
    const next = { ...queryClient.getQueryData<NotificationPreferences>(key)!, ...change };
    void queryClient.cancelQueries({ queryKey: key });
    queryClient.setQueryData(key, next);
    save.mutate(next);
  };

  if (query.error) return <p className="font-sans text-sm text-nau-danger">{errorText(query.error)}</p>;
  const hasPushover = (pushover.data?.hasToken && pushover.data.hasUserKey) || value?.pushover;

  return (
    <fieldset disabled={!value} className="mb-6 grid gap-5 font-sans text-nau-fg disabled:opacity-50">
      <legend className="sr-only">Worüber Nau dich benachrichtigt</legend>
      <div className="grid gap-1.5">
        <label htmlFor={`${id}-mail`} className="text-sm font-semibold">Neue Mails</label>
        <select
          id={`${id}-mail`}
          className={selectClass}
          value={value?.mail ?? "personal"}
          onChange={(e) => set({ mail: e.target.value as NotificationPreferences["mail"] })}
        >
          <option value="personal">Ohne Newsletter und Automatisches</option>
          <option value="all">Alle im Posteingang</option>
          <option value="off">Aus</option>
        </select>
        <p className="text-[13px] text-nau-fg-dim">
          Nur für den Posteingang. Was eine Regel wegsortiert oder ein mail+name-Ordner auffängt, bleibt still.
        </p>
      </div>
      <div className="grid gap-1.5">
        <label htmlFor={`${id}-event`} className="text-sm font-semibold">Termine</label>
        <select
          id={`${id}-event`}
          className={selectClass}
          value={value ? (value.eventMinutes ?? "off") : 15}
          onChange={(e) => set({ eventMinutes: e.target.value === "off" ? null : Number(e.target.value) })}
        >
          {LEADS.map((m) => (
            <option key={m} value={m}>{leadLabel(m)}</option>
          ))}
          <option value="off">Aus</option>
        </select>
      </div>
      <Check
        label="Ganztägige Termine am Vorabend um 18 Uhr"
        checked={value?.allDayEvents ?? true}
        onChange={(allDayEvents) => set({ allDayEvents })}
      />
      {hasPushover && (
        <Check
          label="Mails und Termine auch über Pushover"
          hint="Absender, Betreff und Termin gehen dann an den Dienst Pushover."
          checked={value?.pushover ?? false}
          onChange={(on) => set({ pushover: on })}
        />
      )}
    </fieldset>
  );
}

function Check(p: { label: string; hint?: string; checked: boolean; onChange: (on: boolean) => void }) {
  return (
    <label className="flex min-h-11 cursor-pointer items-center gap-3">
      <input
        type="checkbox"
        checked={p.checked}
        onChange={(e) => p.onChange(e.target.checked)}
        className="size-5 shrink-0 cursor-pointer accent-nau-accent [color-scheme:dark]"
      />
      <span>
        <span className="block text-[15px]">{p.label}</span>
        {p.hint && <span className="block text-[13px] text-nau-fg-dim">{p.hint}</span>}
      </span>
    </label>
  );
}
