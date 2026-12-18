# CalDAV-Kalender + Mailcow-Konto (PR 2) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Nutzer können statt Google einen CalDAV-Kalender (Mailcow/SOGo) nutzen und über ein Formular (Server, E-Mail, Passwort) Mail und Kalender in einem Schritt einrichten.

**Architecture:** `CalDavCalendarProvider` implementiert `ICalendarProvider` über einen schlanken `CalDavClient` (PROPFIND/REPORT/GET/PUT/DELETE) und Ical.Net für Parsen, Serienauflösung und Schreiben. Ein scoped Resolver wählt je Nutzer Google oder CalDAV. `POST /api/setup/mailcow` prüft IMAP-Login und CalDAV-Discovery und speichert erst, wenn beides klappt.

**Tech Stack:** .NET, Ical.Net 5.2.4, MailKit, xUnit + AwesomeAssertions, React/TS.

**Spec:** `docs/superpowers/specs/2026-12-18-onboarding-providers-design.md` (Abschnitte 3, 4, Kalender-Teil von 7). Baut auf PR 1 (`feat/onboarding`, #193) auf: `NetworkOptions`, `LlmHttp`-Clients, `/api/setup/status`.

## Global Constraints

- Nutzer-Einstellungen: `calendar.provider` ∈ {`google`,`caldav`} (fehlt = `google`), `caldav.url`, `caldav.username`, `caldav.password` (über `ISecretProtector`). Nur `user_settings`, kein globaler Fallback.
- CalDAV-Requests über den SSRF-geschützten Client `LlmHttp.GuardedClientName`, außer Host auf `NetworkOptions.TrustedHosts` (dann `TrustedClientName`); ohne Auth kein Filter (`LlmHttp.ClientNameFor`).
- Nicht konfiguriert oder HTTP 401/403 → `NotAuthenticatedException` (Endpoints machen daraus 409 `not_connected`, wie bei Google).
- Event-ID: Einzeltermin = Ressourcen-Href (absoluter Pfad); Serien-Instanz = `href#<RECURRENCE-ID als UTC yyyyMMddTHHmmssZ>` bzw. `href#<yyyyMMdd>` bei ganztägig; `SeriesId` = Href.
- Anlegen: `PUT {collection}/{guid}.ics` mit `If-None-Match: *`. Ändern: `GET` (ETag) → ändern → `PUT` mit `If-Match`. Löschen: `DELETE` (mit `If-Match`, falls ETag bekannt).
- Mailcow-Ableitung: IMAP `server:993` SSL, SMTP `server:587` STARTTLS, Benutzer = E-Mail, IMAP-Allowlist `["INBOX"]`, Discovery `PROPFIND https://{server}/SOGo/dav/{email}/Calendar/` (Depth 1) → erste Collection mit `VEVENT` (bevorzugt `…/personal/`).
- Neue Termine mit `TZID` der konfigurierten App-Zeitzone (`TimeZoneInfo` aus DI), ganztägige als `VALUE=DATE`.
- Texte Deutsch; Frontend-Stil wie PR #192 (`rounded-xl`, Mono-Labels `//`, `nau-accent`).
- Commits: nur Subject-Line.

## Review Focus

1. Serie mit EXDATE und einer verschobenen Ausnahme (RECURRENCE-ID) im Zeitraum → Ausnahme erscheint am neuen Termin, gestrichene Instanz fehlt, kein Doppel.
2. Ganztägiger Termin (`VALUE=DATE`) → `IsAllDay=true`, Start/Ende lokale Mitternacht wie bei Google.
3. Server antwortet 401 → `NotAuthenticatedException`, nicht 500.
4. Mailcow-Formular mit falschem Passwort → nichts gespeichert (kein IMAP-Konto, Provider bleibt), Fehler nennt den Teil.
5. Einzelne Instanz einer Serie löschen → `EXDATE` am Master, Serie bleibt.

---

### Task 1: CalDAV-Einstellungen im Repository

**Files:** Modify `src/Backend/Features/Settings/IAppSettingsRepository.cs`, `AppSettingsRepository.cs`, alle Test-Fakes; Create `src/Backend/Features/Settings/CalDavSettings.cs`; Test `src/Backend.Tests/Features/Settings/AppSettingsRepository.CalDavTests.cs`.

**Interfaces:**
- Produces: `public enum CalendarProviderKind { Google, CalDav }`; `public sealed record CalDavSettings(string Url, string Username, string Password)`; auf `IAppSettingsRepository`: `Task<CalendarProviderKind> GetCalendarProviderAsync(CancellationToken)`, `Task<CalDavSettings?> GetCalDavAsync(CancellationToken)` (null, wenn Url leer), `Task SetCalDavAsync(CalDavSettings settings, CancellationToken)` (setzt zugleich `calendar.provider=caldav`), `Task SetCalendarProviderAsync(CalendarProviderKind kind, CancellationToken)`.

- [ ] Tests: `Default_IstGoogle`, `SetCalDav_Roundtrip_UndProviderCalDav`, `CalDavPasswort_WirdVerschluesseltGespeichert` (mit echtem `SecretProtector` wie in `SecretProtectionTests`), `CalDav_IstProNutzerGetrennt`.
- [ ] RED (`dotnet test src/Backend.Tests --filter "FullyQualifiedName~CalDav"` → Compile-Fehler), implementieren, GREEN, ganze Suite, Commit `feat(settings): CalDAV-Zugangsdaten pro Nutzer`.

### Task 2: CalDavClient (HTTP)

**Files:** Create `src/Backend/Features/Calendar/CalDav/CalDavClient.cs`; Test `src/Backend.Tests/Features/Calendar/CalDav/CalDavClientTests.cs` (+ `FakeCalDavServer` als `HttpMessageHandler` in `src/Backend.Tests/Helpers/`).

**Interfaces:**
- Produces: `public sealed class CalDavClient(HttpClient http, CalDavSettings settings)` mit
  `Task<IReadOnlyList<CalDavResource>> QueryAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken)` (REPORT `calendar-query`, `time-range` in UTC `yyyyMMddTHHmmssZ`, liefert Href + ETag + `calendar-data`),
  `Task<CalDavResource?> GetAsync(string href, CancellationToken)`,
  `Task<string> CreateAsync(string ics, CancellationToken)` (gibt Href zurück),
  `Task PutAsync(string href, string ics, string? etag, CancellationToken)`, `Task DeleteAsync(string href, string? etag, CancellationToken)`,
  `static Task<string?> DiscoverCalendarAsync(HttpClient http, Uri principalCalendars, string username, string password, CancellationToken)` (PROPFIND Depth 1, erste Collection mit `supported-calendar-component-set` ⊇ VEVENT, `personal` bevorzugt; absolute URL oder null).
  `public sealed record CalDavResource(string Href, string? ETag, string CalendarData)`.
- Basic-Auth-Header aus Username/Password. 401/403 → `NotAuthenticatedException("CalDAV-Zugangsdaten falsch.")`. Andere Fehler → `HttpRequestException`. Antwortgröße begrenzen (5 MB).

- [ ] Tests (Fake-Server mit SOGo-ähnlichem Multistatus-XML): `Query_SendetReportMitTimeRange_UndParstHrefEtagDaten`, `Query_401_WirftNotAuthenticated` *(Focus 3)*, `Create_PutMitIfNoneMatch_LiefertHref`, `Put_SendetIfMatch`, `Discover_FindetPersonal`, `Discover_KeinKalender_Null`.
- [ ] RED, implementieren (`System.Xml.Linq`, Namespaces `DAV:` und `urn:ietf:params:xml:ns:caldav`), GREEN, Commit `feat(calendar): CalDAV-Client`.

### Task 3: CalDavCalendarProvider + Resolver

**Files:** Create `src/Backend/Features/Calendar/CalDav/CalDavCalendarProvider.cs`, `CalDavEventMapper.cs`, `src/Backend/Features/Calendar/CalendarProviderResolver.cs`; Modify `src/Backend/Program.cs` (Ical.Net-Paket in `Backend.csproj`, `ICalendarProvider` über Resolver), `GetCalendarSettings` (+ `Provider`, `IsConnected` für CalDAV = Zugangsdaten vorhanden); Test `src/Backend.Tests/Features/Calendar/CalDav/CalDavCalendarProviderTests.cs`, `CalendarProviderResolverTests.cs`.

**Interfaces:**
- Consumes: Task 1/2.
- Produces: `CalDavCalendarProvider : ICalendarProvider` (ctor: `IAppSettingsRepository`, `IHttpClientFactory`, `IOptions<AuthOptions>`, `IOptions<NetworkOptions>`, `TimeZoneInfo`, `ILogger`). Registrierung: `GoogleCalendarProvider` und `CalDavCalendarProvider` als konkrete scoped Typen; `ICalendarProvider` scoped = `CalendarProviderResolver.Resolve(sp)` (liest `GetCalendarProviderAsync` synchron wie die `ILlmClient`-Registrierung).
- `GetCalendarSettingsResult` + `string Provider` (`"google"|"caldav"`), `string? CalDavUrl`, `string? CalDavUsername`.

- [ ] Tests: `GetEvents_Einzeltermin_Gemappt`, `GetEvents_SerieMitExdateUndAusnahme` *(Focus 1)*, `GetEvents_Ganztaegig_LokaleMitternacht` *(Focus 2)*, `GetEvents_SortiertNachStart`, `Create_SchreibtVeventMitTzid`, `Update_Titel_PutMitIfMatch`, `Update_SerieScope_AendertMaster`, `Delete_Einzeltermin_Delete`, `Delete_InstanzEinerSerie_SetztExdate` *(Focus 5)*, `Delete_SerieScope_LoeschtRessource`, `NichtKonfiguriert_WirftNotAuthenticated`; Resolver: `Google_Default`, `CalDav_WennGesetzt`.
- [ ] RED, implementieren, GREEN, ganze Suite, Commit `feat(calendar): CalDAV als Kalender-Anbieter`.

### Task 4: Mailcow-Konto + erweiterter Setup-Status + Kalender-Einstellungen

**Files:** Modify `src/Backend/Endpoints/SetupEndpoints.cs`, `SettingsEndpoints.cs` (PUT calendar: optional `provider`, `calDavUrl`, `calDavUsername`, `calDavPassword` — Passwort null = unverändert), `ImapClient.cs` (Interface `IImapProbe` mit `ListFoldersAsync`, DI); Test `src/Backend.Tests/Endpoints/MailcowSetupTests.cs`.

**Interfaces:**
- Produces: `POST /api/setup/mailcow` `{ server, email, password }` → 200 `{ ok: true }` oder 400 `{ error, part: "mail"|"calendar" }`. Ablauf: Server/E-Mail validieren → IMAP-Probe → CalDAV-Discovery → erst dann IMAP-`SourceAccount` (Kind `imap`, DisplayName = E-Mail; vorhandenes IMAP-Konto mit gleichem Username wird aktualisiert statt doppelt) + `SetCalDavAsync`.
- `GET /api/setup/status` → `{ llmConfigured, calendarProvider, calendarConnected, mailConfigured }` (`mailConfigured` = mind. ein aktives IMAP-Konto).

- [ ] Tests (Fake-`IImapProbe`, Fake-CalDAV-Server über `ConfigureTestServices`): `Mailcow_Erfolg_LegtImapUndCalDavAn`, `Mailcow_ImapFalsch_NichtsGespeichert_PartMail` *(Focus 4)*, `Mailcow_KalenderNichtGefunden_NichtsGespeichert_PartCalendar`, `Mailcow_Zweimal_KeinDoppeltesImapKonto`, `SetupStatus_EnthaeltKalenderUndMail`, `CalendarSettings_CalDavPasswortNull_BleibtErhalten`.
- [ ] RED, implementieren, GREEN, ganze Suite, Commit `feat(setup): Mailcow-Konto richtet Mail und Kalender ein`.

### Task 5: Frontend – Kalender-Anbieter + Mailcow-Formular

**Files:** Modify `src/frontend/src/api/calendar-settings.ts`, `src/frontend/src/api/setup.ts`, `src/frontend/src/components/pages/SettingsPage.tsx` (`CalendarSection`); Create `src/frontend/src/components/settings/MailcowForm.tsx` (wird in PR 3 im Assistenten wiederverwendet).

- Kalender-Bereich: Kacheln „GOOGLE“ / „MAILCOW / CALDAV“. Google wie bisher. CalDAV: oben `MailcowForm` (Server, E-Mail, Passwort, Knopf „VERBINDEN“, Fehler mit Teil), darunter einklappbar „Andere CalDAV-Adresse“ mit URL/Benutzer/Passwort → PUT calendar. Status „// VERBUNDEN“ wenn `isConnected`.
- Nach Erfolg: Queries `calendarSettings`, `setupStatus`, Kalender-Range invalidieren.
- [ ] `npm run build` grün, `npm run lint` ≤ 17 (Baseline), Commit `feat(frontend): Kalender-Anbieter und Mailcow-Formular`.

### Task 6: Doku

- [ ] README: Abschnitt Kalender (Google oder Mailcow/CalDAV), Hinweis TrustedHosts falls Mailcow intern auflöst. Ganze Suite + Build grün. Commit `docs: CalDAV und Mailcow-Konto`.
