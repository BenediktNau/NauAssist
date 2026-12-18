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
- **Host und API-Key sind eine Einheit:** Hat der User eine eigene `ollama.host`-Zeile, gilt nur
  sein eigener Key (auch leer). Der globale Key geht nie an einen fremden Host.
- Modell, System-Prompt, num_ctx, Temperatur fallen einzeln zurück.
- API, DTOs, UI unverändert (Keys bleiben maskiert: `HasApiKey`).

## Nicht-Ziele
LLM-Presets, CalDAV, Wizard (Schritte 2/3). Rechte auf globale Google-App/VAPID (offener Punkt).

## Ansätze
A (gewählt, Roadmap): Fallback-Muster wie Kalender. Verworfen: Werte beim ersten Login in
`user_settings` kopieren (Vorgabe-Änderungen erreichen bestehende User nicht mehr).
