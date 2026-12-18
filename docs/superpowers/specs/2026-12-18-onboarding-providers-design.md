# Einrichtung für neue Nutzer: LLM-Vorlagen, Mailcow-Konto (IMAP + CalDAV), Einrichtungs-Assistent

Stand: 2026-12-18 · Roadmap Schritt 2 + 3 · Vorgänger: `2026-12-18-per-user-llm-settings-design.md`

## Warum

NauAssist läuft intern auf NVEICDOC00. Freunde und Familie registrieren sich selbst in Keycloak. Sie sollen
den Agenten mit **ihrem eigenen** Modell, Kalender, Mail und WhatsApp nutzen, ohne dass Benedikt etwas für
sie einrichtet und ohne dass sie seine Tokens verbrauchen. Leitlinie von Benedikt: *einfach, aber effektiv,
nicht überkompliziert.*

## Ziele

1. **LLM-Vorlagen:** Pro Nutzer ist ein Anbieter wählbar: `ollama`, `openai` (ChatGPT) oder `anthropic` (Claude),
   jeweils mit eigener Adresse (nur Ollama), eigenem Key und Modell.
2. **Kein Rückgriff auf das Betreiber-Modell.** Wer kein eigenes Modell eingerichtet hat, hat keinen Chat. Das
   gilt für alle, auch für Benedikt; er richtet sich selbst einmal über den Assistenten ein.
3. **Chat-Sperre statt Zwangsumleitung:** Ohne Modell ist der Chat gesperrt (Hinweis + Knopf „Einrichtung
   starten“). Kalender-Ansicht, Einstellungen, Watcher-Seite usw. bleiben nutzbar.
4. **CalDAV-Kalender** als zweiter Kalender-Anbieter neben Google, pro Nutzer wählbar.
5. **Mailcow-Konto:** ein Formular (Server, E-Mail, Passwort) legt gleichzeitig das IMAP/SMTP-Konto (bestehende
   Anbindung) und den CalDAV-Kalender an.
6. **Einrichtungs-Assistent** `/einrichtung`: geführte Schritte Modell (Pflicht) → Kalender → Mail → WhatsApp
   (jeweils überspringbar), danach Chat.
7. **Vertrauenswürdige Hosts** per Konfiguration, damit Benedikts interner Ollama und Mailcow trotz SSRF-Schutz
   erreichbar sind.

## Nicht-Ziele

- Microsoft 365 / Exchange (Graph, EWS) und ActiveSync: Roadmap, nicht jetzt.
- Nativer Anthropic-Client (Messages API): erst wenn die OpenAI-Kompatibilitätsschicht Probleme macht.
- Mehrere Kalender pro Nutzer, Kalender-Auswahl aus einer Liste. Ein Kalender pro Nutzer reicht.
- Admin-Oberfläche für Nutzerverwaltung.
- Migration der bestehenden globalen LLM-Werte in Benedikts Nutzerkonto (er trägt sie im Assistenten ein).

## Anti-Ziele (wäre ein Fehlschlag, auch wenn es technisch läuft)

- Irgendein Pfad, über den ein Nutzer Benedikts API-Key oder Modell ohne eigene Zugangsdaten nutzt.
- Ein Nutzer kann über eine eingetragene Adresse (LLM, CalDAV) Dienste im Heimnetz ansprechen, die nicht auf
  der Vertrauensliste stehen.
- Zwei parallele Einstellungs-Oberflächen, die auseinanderlaufen (der Assistent verwendet die Bereiche der
  Einstellungsseite wieder).

## Ansätze (gewählt: jeweils der erste)

| Baustein | Gewählt | Verworfen und warum |
|---|---|---|
| LLM-Anbieter | Ein `OpenAICompatibleLlmClient`; die Vorlage bestimmt Basis-URL und welche Felder gesendet werden | Eigener Claude-Client: doppelter Streaming-/Tool-Code |
| CalDAV | Eigene schlanke HTTP-Aufrufe (PROPFIND/REPORT/PUT/DELETE) + **Ical.Net** zum Parsen und Auflösen von Serien | Fertige .NET-CalDAV-Libs: veraltet/ungepflegt. Server-seitiges `<C:expand>`: SOGo unzuverlässig |
| Einrichtung | Eigene Seite `/einrichtung` mit Schritten, bettet die Settings-Bereiche ein | Nur Banner + Einstellungsseite: keine echte Führung |

Benedikt hat alle drei Empfehlungen bestätigt.

## Entscheidungen im Detail

### 1. LLM-Anbieter und Vorlagen

Neue Nutzer-Einstellung `llm.provider` ∈ {`ollama`, `openai`, `anthropic`}. Die bestehenden Keys
(`ollama.host`, `ollama.api_key`, `ollama.num_ctx`, `ollama.temperature`, Modell, System-Prompt) bleiben und
werden für alle Anbieter genutzt. Ein Umbenennen der DB-Keys ist nicht nötig.

Vorlagen (fest im Code, `LlmProviderPresets`):

| Anbieter | Basis-URL | Key | `num_ctx` senden | `temperature` senden | Modell-Liste für den Test |
|---|---|---|---|---|---|
| `ollama` | vom Nutzer (`host` + `/v1/`) | optional | ja | ja | `GET {host}/api/tags` (wie heute) |
| `openai` | `https://api.openai.com/v1/` (fest) | Pflicht | nein | **nein** (GPT-5-/Reasoning-Modelle lehnen abweichende Werte ab) | `GET /v1/models` |
| `anthropic` | `https://api.anthropic.com/v1/` (fest) | Pflicht | nein | **nein** (neuere Claude-Modelle lehnen < 1 ab) | `GET /v1/models` |

- Bei `openai`/`anthropic` ist die Adresse nicht editierbar; gespeichert wird die feste URL.
- Der Key geht als `Authorization: Bearer` (Anthropic akzeptiert das in der Kompatibilitätsschicht).
  Für die Modell-Liste bei Anthropic zusätzlich `x-api-key` + `anthropic-version: 2023-06-01` senden, falls
  Bearer dort nicht reicht. Das prüft der Builder einmal gegen die echte API.
- **„Eingerichtet“** heißt: `llm.provider` ist in `user_settings` des Nutzers gesetzt **und** Modell gesetzt
  (bei `openai`/`anthropic` zusätzlich Key). *Bestand (Entscheid):* Hat ein Nutzer noch kein `llm.provider`, aber
  eine eigene `ollama.host`-Zeile **und** eine eigene Modell-Zeile in `user_settings`, gilt er als `ollama`
  eingerichtet (beim Lesen abgeleitet, keine Migration nötig). Kein globaler Fallback mehr für diese Werte. Ist der Nutzer
  nicht eingerichtet, liefert `GetOllamaAsync`/`GetLlmAsync` das am Nutzer erkennbar (z. B.
  `LlmSettings.IsConfigured = false`), und `LlmClientFactory.CreateAsync` wirft `LlmNotConfiguredException`.
- **Betreiber-Key-Logik entfällt:** `OperatorHost`, das Einsetzen des globalen Keys bei gleichem Host und
  `GetOwnOllamaApiKeyAsync` als Sonderfall werden entfernt. Es gibt nur noch den eigenen Key des Nutzers.
  Globale `ollama.*`-Zeilen in `app_settings` werden für LLM nicht mehr gelesen (dürfen in der DB bleiben).
- **Verbindungstest** (`POST /api/settings/ollama/test`, sinnvollerweise umbenannt zu `/api/settings/llm/test`,
  alter Pfad darf entfallen, das Frontend ist im selben Repo): nimmt Anbieter, Adresse und Key aus dem
  Request; ist der Key im Request leer, wird der **gespeicherte eigene** Key verwendet (behebt den offenen Punkt
  „Test sendet nie den gespeicherten Key“). Liefert die Modell-Liste.
- `ThoughtTagStripper` und Streaming bleiben unverändert.

### 2. Vertrauenswürdige Hosts (SSRF)

- Neue Option `Network:TrustedHosts` (Liste von Hostnamen, env `Network__TrustedHosts__0=…`). Ersetzt die
  bisherige Regel „Host der globalen Vorgabe ist vertrauenswürdig“.
- Ausgehende Verbindungen zu einer vom Nutzer eingetragenen Adresse (LLM, CalDAV) gehen über den geschützten
  `HttpClient` (`SsrfGuard`), **außer** der Hostname steht auf der Liste. Vergleich: Hostname, Groß-/Kleinschreibung
  egal, ohne Port/Pfad.
- Bei ausgeschalteter Auth (lokale Entwicklung) bleibt der Filter wie heute aus.
- **Key-Pflicht für vertrauenswürdige LLM-Hosts (Entscheid):** Ob Benedikts Ollama selbst einen Key verlangt, ist
  offen. Damit niemand über die Vertrauensliste an ein offenes Modell im Heimnetz kommt, verlangt NauAssist für
  `ollama` mit einem Host auf `TrustedHosts` einen nicht-leeren eigenen Key (Speichern und Test lehnen sonst ab).
- IMAP/SMTP (MailKit, direkte TCP-Verbindungen) bekommen in diesem Schritt **keinen** neuen Filter; das ist
  heute schon so und bleibt als bekannte Lücke im Roadmap-Eintrag vermerkt. *(Builder-Entscheid möglich:
  falls billig, dieselbe Adressprüfung vor `Connect` anwenden.)*
- Infra-Repo: `NVEICDOC00.env` bekommt die Liste (Benedikts Ollama- und Mailcow-Host); Benedikt trägt die
  Hostnamen ein bzw. bestätigt sie.

### 3. CalDAV-Anbieter

Neue Nutzer-Einstellung `calendar.provider` ∈ {`google`, `caldav`}, Standard `google` (Bestandsverhalten).
CalDAV-Zugangsdaten pro Nutzer in `user_settings`: `caldav.url` (Kalender-Collection-URL), `caldav.username`,
`caldav.password` (verschlüsselt über `ISecretProtector`).

- `ICalendarProvider` bleibt die Schnittstelle. Registrierung: ein scoped `CalendarProviderResolver` bzw. eine
  Fabrik liefert je nach `calendar.provider` `GoogleCalendarProvider` oder `CalDavCalendarProvider`. Alle
  bisherigen Konsumenten (Agent-Tools, Kalender-Seite, freie Slots) bleiben unverändert.
- **Lesen:** `REPORT` `calendar-query` mit `time-range` auf `VEVENT`; Antwort mit Ical.Net parsen; Serien
  (RRULE, EXDATE, RECURRENCE-ID-Ausnahmen) mit Ical.Net im Zeitraum auflösen; Ergebnis auf `CalendarEvent`
  abbilden, sortiert nach Start. Ganztägige Termine wie bei Google behandeln.
- **Event-ID:** für Einzeltermine der Ressourcen-Href; für Serien-Instanzen `href#RECURRENCE-ID` (UTC, ISO).
  Format intern, nur der Provider muss es verstehen.
- **Anlegen:** `PUT {collection}/{uuid}.ics` mit `If-None-Match: *`; Rückgabe = Href.
- **Ändern:** `GET` der Ressource (inkl. ETag) → in Ical.Net ändern → `PUT` mit `If-Match`. Scope `Series` ändert
  den Master; Scope `Single` bei einer Serien-Instanz legt eine Ausnahme (`RECURRENCE-ID`) in derselben Ressource an.
- **Löschen:** Einzeltermin/Serie `DELETE` der Ressource; einzelne Instanz einer Serie → `EXDATE` am Master
  ergänzen + `PUT`.
- **Kalender finden:** Das Mailcow-Formular kennt nur Server + E-Mail. Discovery: `PROPFIND` auf
  `https://{server}/SOGo/dav/{email}/Calendar/` (Depth 1), erster Kalender mit `VEVENT`-Unterstützung, bei
  SOGo üblicherweise `personal/`. Gelingt das nicht, Fehlermeldung mit Feld für die URL (manueller Fallback im
  Kalender-Bereich der Einstellungen).
- Zeitzonen: Ical.Net-`VTIMEZONE` beachten; neue Termine in UTC oder mit TZID `Europe/Berlin` schreiben
  (Builder-Entscheid, konsistent mit `GoogleEventMapper`).
- Fehler 401 → klare Meldung „Zugangsdaten falsch“ (analog `NotAuthenticatedException`).
- HTTP-Client: geschützter Client (SSRF), außer Host auf `TrustedHosts`.
- **Anbieterwechsel (Entscheid):** Beim Wechsel Google ↔ CalDAV wird nichts migriert oder gelöscht. Gespeicherte
  Verweise auf Termine des alten Anbieters (z. B. in offenen Vorschlägen) laufen beim Ausführen auf „Termin nicht
  gefunden“ und werden dem Nutzer als Fehler gezeigt. Der Kalender selbst ist die Quelle der Wahrheit.

### 4. Mailcow-Konto

- Endpoint `POST /api/setup/mailcow` mit `{ server, email, password }`.
- Ableitung: IMAP `server:993` SSL, SMTP `server:587` STARTTLS, Benutzer = E-Mail, CalDAV-Discovery wie oben.
- Ablauf: CalDAV-Discovery + IMAP-Login testen → erst wenn beides klappt, speichern: IMAP-`SourceAccount`
  anlegen (oder vorhandenes IMAP-Konto des Nutzers mit gleichem Benutzernamen aktualisieren) und
  `calendar.provider=caldav` + CalDAV-Zugangsdaten setzen. Schlägt ein Teil fehl, wird nichts gespeichert und die
  Antwort sagt, welcher Teil (Mail oder Kalender) scheiterte.
- Kein neues Datenmodell: das Passwort liegt danach zweimal verschlüsselt vor (IMAP-Credentials, CalDAV). Akzeptiert.

### 5. Chat-Sperre

- `GET /api/setup/status` liefert pro Nutzer `{ llmConfigured, calendarProvider, calendarConnected,
  mailConfigured, whatsAppConnected }`. Das Frontend nutzt das für Sperre und Assistent.
- Backend: `LlmClientFactory` wirft `LlmNotConfiguredException`; ein zentraler Exception-Handler bildet sie für
  **alle** HTTP-Endpoints auf `409` + Problem-Details (`code: "llm_not_configured"`) ab (Chat,
  Vorschlag auswählen, `poll-now` usw.). Das Frontend zeigt bei diesem Code den Hinweis aus diesem Abschnitt. Hintergrunddienste (Watch-Jobs, Autonomous-Agent-Auswertung, Draft-Antworten)
  fangen `LlmNotConfiguredException` und überspringen den Nutzer still (Log auf Debug, kein Fehler, kein Rückgriff).
- Frontend: Chat-Ansicht zeigt statt Eingabefeld einen Hinweis „Bevor Nau antworten kann, brauchst du ein
  Sprachmodell“ + Knopf zu `/einrichtung`. Alles andere bleibt bedienbar.

### 6. Einrichtungs-Assistent `/einrichtung`

```
 ① Modell        ② Kalender            ③ Mail            ④ WhatsApp        ✓ Fertig
 [Pflicht]       [Google | Mailcow |   [Mailcow erledigt  [QR-Code]         → Chat
                  überspringen]         | IMAP | überspr.] [überspringen]
```

- Schritt ① nutzt den LLM-Bereich der Einstellungen (mit Anbieter-Wahl). „Weiter“ erst nach erfolgreichem
  Verbindungstest **und** Speichern.
- Schritt ② bietet Google (bestehender OAuth-Ablauf; braucht die globale Google-App, die Benedikt als Admin
  hinterlegt; ist keine hinterlegt, ist Google ausgegraut) oder „Mailcow-Konto“ (Formular aus Abschnitt 4).
- Schritt ③ ist erledigt, wenn ② Mailcow war; sonst bestehender IMAP-Bereich oder überspringen.
- Schritt ④ bettet den bestehenden WhatsApp-Bereich (QR) ein; überspringbar.
- Der Assistent ist jederzeit erneut aufrufbar (Link in den Einstellungen). Er speichert keinen eigenen Zustand;
  welcher Schritt erledigt ist, kommt aus `/api/setup/status`.
- Nach dem Login: Ist das Modell nicht eingerichtet, zeigt die Startseite (Chat) die Sperre aus Abschnitt 5;
  es gibt keine automatische Umleitung.

### 7. Einstellungsseite

Gestaltung nach dem aktuellen Design auf `main` (PR #192, „weicheres Design mit Glas-Flächen“): `rounded-xl`-Flächen,
`.nau-glass` für schwebende Elemente, `.nau-page-scroll` für Seiten-Scroller, Mono-Labels in Großbuchstaben mit
`//`-Präfix, Akzentfarbe `nau-accent` für Hover/Aktiv, vorhandene `SectionHead`-Komponente. Neue Oberflächen
(Anbieter-Kacheln, Assistent, Chat-Sperre) übernehmen diese Muster, keine eigenen Stile.


- LLM-Bereich: Anbieter-Auswahl (drei Kacheln), Adresse nur bei Ollama, `num_ctx` nur bei Ollama, Temperatur
  nicht bei Claude.
- Kalender-Bereich: Anbieter-Auswahl Google / CalDAV; bei CalDAV Felder URL, Benutzer, Passwort (Passwort leer
  lassen = unverändert, wie beim API-Key).

## Auslieferung

Drei PRs nacheinander, jeder für sich lauffähig und getestet:

1. **LLM-Anbieter + Chat-Sperre + TrustedHosts** (Abschnitte 1, 2, 5, LLM-Teil von 7).
2. **CalDAV-Anbieter + Mailcow-Konto** (3, 4, Kalender-Teil von 7).
3. **Einrichtungs-Assistent** (6).

Nach PR 1 muss Benedikt sich in den Einstellungen sein Modell eintragen, sonst ist sein Chat gesperrt. Das steht
in der PR-Beschreibung und im Release-Hinweis. Infra-Änderung (TrustedHosts in `NVEICDOC00.env`) vor oder mit dem
Deploy von PR 1.

## Was dem Builder überlassen ist

- Namen von Klassen/Endpoints außer den hier genannten, Aufteilung in Dateien (Vertical-Slice-Muster des Repos).
- Exakte Fehlertexte (Deutsch, kurz, im Ton der App).
- Wie der Provider-Resolver technisch registriert wird.
- Ob die IMAP-Verbindung die Host-Prüfung bekommt (siehe 2).
- Tests: Für CalDAV ein Fake-Server per `HttpMessageHandler` mit echten SOGo-ähnlichen Antworten (Einzeltermin,
  Serie mit Ausnahme, ganztägig, 401). Für LLM: Payload pro Anbieter (kein `options` bei OpenAI/Anthropic,
  keine `temperature` bei Anthropic), Sperre ohne Konfiguration, kein Zugriff auf globale Werte.
