# LLM-/Ollama-Einstellungen pro User

Status: freigegeben 2026-12-18 · Größe: kleine Änderung · Roadmap-Schritt 1 von 3
(Multi-User-Onboarding: 1. Settings pro User → 2. LLM-Presets + CalDAV → 3. Ersteinrichtung)

## Ziel / Warum
Freunde/Familie nutzen NauAssist per Keycloak. Jeder soll eigene KI-Einstellungen haben;
wer nichts einträgt, nutzt automatisch die Vorgabe des Betreibers (sein Ollama).
Leitlinie: einfach, aber effektiv.

## Entscheidungen
- `GetLlmAsync` / `GetOllamaAsync` lesen `user_settings` des aktuellen Users mit Fallback auf
  die globalen `app_settings` (Muster wie `GetCalendarAsync`). `SetLlmAsync` / `SetOllamaAsync`
  schreiben nur noch `user_settings`.
- Keine Datenmigration: bisherige globale Werte bleiben als Vorgabe für alle stehen.
- **Betreiber-Key ist an den Betreiber-Host gebunden:** Eigener Key des Users hat Vorrang. Sonst
  gilt der globale Key nur, wenn der effektive Host gleich dem globalen Host ist. Er wird nie in
  `user_settings` kopiert: `apiKey = null` („unverändert“) im Update behält nur den eigenen Key
  (`GetOwnOllamaApiKeyAsync`). (Nachgeschärft nach Review: der Handler hatte den Betreiber-Key
  sonst beim Speichern in die User-Zeilen kopiert.)
- **Kein Admin für LLM-Settings** (Entscheidung Benedikt: „jeder nutzt den Agent mit den Tokens,
  die er braucht“): `RequireAdmin` entfällt für PUT `/api/settings/llm`, `/ollama` und
  `/ollama/test`; der „Nur für Admins“-Hinweis in der LLM-Sektion entfällt. Der Verbindungstest
  ruft nur die URL ab, die der User ohnehin als Host für seinen Chat setzen kann.
- **SSRF-Schutz für User-Hosts** (Wunsch Benedikt): Chat und Verbindungstest nutzen für jeden
  Host außer dem Betreiber-Host (globale Vorgabe) den gehärteten Client `LlmGuarded`
  (`SsrfGuard.CreateGuardedHandler`, Prüfung beim Connect). Ohne Auth (Single-User) kein Filter.
  Auswahl: `LlmHttp.ClientNameFor(host, operatorHost, authEnabled)`. Folge: Ein User kann kein
  eigenes Ollama im LAN eintragen, nur öffentlich erreichbare Hosts.
  Admin-Rolle (`nauassist-admin`) bleibt für wirklich instanzweite Werte (Google-OAuth-App).
- Modell, System-Prompt, num_ctx, Temperatur fallen einzeln zurück.
- DTOs unverändert (Keys bleiben maskiert: `HasApiKey`).

## Nicht-Ziele
LLM-Presets, CalDAV, Wizard (Schritte 2/3). Die globale Vorgabe ist nicht per UI änderbar
(bisherige Werte bleiben; Änderung per DB) – bewusst, weil es keinen LLM-Admin mehr gibt.

## Ansätze
A (gewählt, Roadmap): Fallback-Muster wie Kalender. Verworfen: Werte beim ersten Login in
`user_settings` kopieren (Vorgabe-Änderungen erreichen bestehende User nicht mehr).
