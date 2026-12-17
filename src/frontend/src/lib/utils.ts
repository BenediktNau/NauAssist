import { clsx, type ClassValue } from "clsx";
import { twMerge } from "tailwind-merge";

export function cn(...inputs: ClassValue[]) {
  return twMerge(clsx(inputs));
}

/**
 * Übersetzt Fehlercodes der API in lesbare Meldungen. Unbekannte Codes werden
 * unverändert durchgereicht.
 */
export function describeApiError(code: string | undefined | null, fallback: string): string {
  if (!code) return fallback;
  if (code === "admin_required") {
    return "Nur für Admins — diese Einstellung gilt für alle Nutzer (Keycloak-Rolle nauassist-admin).";
  }
  return code;
}
