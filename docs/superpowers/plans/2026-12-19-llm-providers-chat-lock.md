# LLM-Anbieter, Chat-Sperre, TrustedHosts (PR 1) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Jeder Nutzer wählt Ollama, ChatGPT oder Claude mit eigenem Key; ohne eigenes Modell ist alles LLM-Abhängige gesperrt, nie ein Rückgriff auf das Betreiber-Modell.

**Architecture:** Ein OpenAI-kompatibler Client bleibt; eine feste Vorlagen-Tabelle (`LlmProviderPresets`) bestimmt Basis-URL, Key-Pflicht und welche Felder gesendet werden. `AppSettingsRepository` liest LLM-Werte für echte Nutzer nur noch aus `user_settings`; `LlmClientFactory` wirft `LlmNotConfiguredException`, die HTTP-seitig auf 409 abgebildet und von den Schedulern übersprungen wird. Die Vertrauensregel „Betreiber-Host“ wird durch die Option `Network:TrustedHosts` ersetzt.

**Tech Stack:** .NET (Minimal APIs, Mediator, EF Core), xUnit + AwesomeAssertions, React + TypeScript + Tailwind.

**Spec:** `docs/superpowers/specs/2026-12-18-onboarding-providers-design.md` (Abschnitte 1, 2, 5, LLM-Teil von 7)

## Global Constraints

- Kein Pfad darf einem Nutzer Benedikts globalen API-Key oder globale LLM-Werte liefern, wenn Auth aktiv ist.
- Vorlagen: `ollama` (Host vom Nutzer + `/v1/`, Key optional, `num_ctx` ja, `temperature` ja, Modelle `GET {host}/api/tags`); `openai` (`https://api.openai.com/v1/`, Key Pflicht, kein `num_ctx`, keine `temperature`, Modelle `GET /v1/models`); `anthropic` (`https://api.anthropic.com/v1/`, Key Pflicht, kein `num_ctx`, keine `temperature`, Modelle `GET /v1/models`).
- Key als `Authorization: Bearer`. Für `anthropic`-Modellliste zusätzlich `x-api-key` und `anthropic-version: 2023-06-01`.
- Vom Nutzer eingetragene Hosts laufen über den SSRF-geschützten Client, außer der Hostname steht auf `Network:TrustedHosts` (Vergleich nur Hostname, case-insensitive). Ohne Auth: kein Filter (wie heute).
- `ollama` mit Host auf `TrustedHosts` und aktiver Auth verlangt einen nicht-leeren eigenen Key.
- Fehlercode für fehlendes Modell: HTTP 409, JSON `{ "code": "llm_not_configured" }`.
- Texte Deutsch, kurz. Frontend-Stil wie `main` nach PR #192: `rounded-xl`, `.nau-glass`, Mono-Labels in Großbuchstaben mit `//`, `nau-accent`, `SectionHead`.
- Commits: reine Subject-Line, keine Co-Author-Trailer.

## Rulings (vor Task 1 getroffen)

- **Single-User ohne Auth:** Ist der aktuelle Nutzer `DefaultUser.Id`, liest das Repository LLM-Werte wie bisher mit globalem Fallback und gilt als `ollama` eingerichtet. Begründung: ohne Auth gibt es keine fremden Nutzer; lokale Entwicklung und die bestehenden Integrationstests (laufen ohne Auth) bleiben unverändert. Kosten falls falsch: gering, betrifft nur den Betrieb ohne Keycloak.
- **`/api/setup/status`** entsteht schon in PR 1, zunächst nur mit `llmConfigured`; PR 2/3 ergänzen Felder.
- **DB-Keys** bleiben (`ollama.*`); neu nur `llm.provider`.
- Der Chat-Sperr-Knopf führt in PR 1 zur Einstellungsseite (LLM-Bereich); in PR 3 wird er auf `/einrichtung` umgestellt.

## Review Focus

1. Nutzer hat nur eine alte eigene `ollama.host`-Zeile, aber keine Modell-Zeile → gilt als **nicht** eingerichtet (kein globales Modell als Ersatz).
2. Nutzer wechselt von `openai` zu `ollama`: alter OpenAI-Key darf nicht an den neuen Ollama-Host gesendet werden, wenn der Nutzer das Key-Feld leer lässt.
3. Host mit Großbuchstaben/Port/Pfad (`HTTP://Ollama.LAN:11434/`) gegen `TrustedHosts` `ollama.lan` → vertraut.
4. Verbindungstest mit leerem Key-Feld bei gespeichertem eigenem Key → gespeicherter Key wird gesendet; bei Anbieterwechsel im Test (Request-Provider ≠ gespeicherter Provider) wird **kein** gespeicherter Key gesendet.
5. Chat ohne Modell: Antwort ist 409 mit JSON, **kein** begonnener SSE-Stream.

Jeder Punkt ist unten einem Task-Test zugeordnet.

---

### Task 1: TrustedHosts statt Betreiber-Host

**Files:**
- Create: `src/Backend/Features/Infrastructure/Llm/NetworkOptions.cs`
- Modify: `src/Backend/Features/Infrastructure/Llm/LlmHttp.cs`, `src/Backend/Program.cs` (Configure `Network`)
- Test: `src/Backend.Tests/Features/Infrastructure/Llm/LlmHttpTests.cs`

**Interfaces:**
- Produces: `public sealed class NetworkOptions { public string[] TrustedHosts { get; set; } = []; public bool IsTrusted(string? url); }` (Section `"Network"`); `LlmHttp.ClientNameFor(string url, NetworkOptions network, bool authEnabled) : string`. `LlmHttp.SameHost` entfällt, sobald keine Aufrufer mehr existieren (Task 3).

- [ ] **Step 1: Tests schreiben**
  - `IsTrusted_VergleichtNurHostname`: `TrustedHosts=["ollama.lan"]`; `IsTrusted("HTTP://Ollama.LAN:11434/v1/")` → true; `IsTrusted("http://evil.lan")` → false; `IsTrusted("kein url")` → false; `IsTrusted(null)` → false. *(Review Focus 3)*
  - `ClientNameFor_TrustedHost_Trusted`, `ClientNameFor_FremderHost_Guarded`, `ClientNameFor_OhneAuth_ImmerTrusted` (erwartete Namen `LlmHttp.TrustedClientName` / `GuardedClientName`).
  - Bestehende `ClientNameFor`-/`SameHost`-Tests auf die neue Signatur umstellen bzw. entfernen.
- [ ] **Step 2:** `dotnet test src/Backend.Tests --filter "FullyQualifiedName~LlmHttpTests"` → Expected: FAIL (Compile-Fehler `NetworkOptions`).
- [ ] **Step 3:** Implementieren; `IsTrusted` über `Uri.TryCreate(...).Host`, `StringComparer.OrdinalIgnoreCase`. In `Program.cs` `builder.Services.Configure<NetworkOptions>(builder.Configuration.GetSection("Network"))`.
- [ ] **Step 4:** Filter erneut → Expected: PASS. (Andere Aufrufer kompilieren evtl. noch nicht — dann Task 1 und 3 zusammen bauen; Commit erst, wenn `dotnet build` grün ist.)
- [ ] **Step 5:** Commit `feat(llm): vertrauenswürdige Hosts per Konfiguration`

### Task 2: Anbieter-Vorlagen und Payload pro Anbieter

**Files:**
- Create: `src/Backend/Features/Infrastructure/Llm/LlmProviderPresets.cs`
- Modify: `src/Backend/Features/Infrastructure/Llm/LlmClientFactory.cs`
- Test: `src/Backend.Tests/Features/Infrastructure/Llm/LlmProviderPresetsTests.cs`, `LlmClientFactoryTests.cs`

**Interfaces:**
- Produces: `public enum LlmProvider { Ollama, OpenAI, Anthropic }`; `public sealed record LlmProviderPreset(LlmProvider Provider, string? FixedBaseUrl, bool KeyRequired, bool SendNumCtx, bool SendTemperature)`; `public static class LlmProviderPresets { LlmProviderPreset For(LlmProvider p); bool TryParse(string? value, out LlmProvider p); string ToKey(LlmProvider p); string BaseUrlFor(LlmProvider p, string? userHost); }` — Schlüssel `"ollama" | "openai" | "anthropic"`; `BaseUrlFor` liefert `{host}/v1/` bzw. die feste URL.
- Consumes (Task 3): `OllamaUserSettings.Provider`.

- [ ] **Step 1: Tests**
  - `LlmProviderPresetsTests`: Tabelle aus Global Constraints exakt prüfen (`FixedBaseUrl`, `KeyRequired`, `SendNumCtx`, `SendTemperature` für alle drei); `TryParse("OpenAI")` → true/`OpenAI`; `TryParse("gemini")` → false; `BaseUrlFor(Ollama, "http://h:11434/")` → `"http://h:11434/v1/"`; `BaseUrlFor(Anthropic, "http://egal")` → `"https://api.anthropic.com/v1/"`.
  - `LlmClientFactoryTests`: `OpenAI_OptionsOhneNumCtxUndTemperature` (`GetOptionsForTestAsync` → `NumCtx` null, `Temperature` null, BaseAddress `https://api.openai.com/v1/`), `Anthropic_OptionsOhneNumCtxUndTemperature`, `Ollama_OptionsMitNumCtxUndTemperature`.
- [ ] **Step 2:** Filter `~LlmProviderPresets|~LlmClientFactoryTests` → FAIL.
- [ ] **Step 3:** Vorlagen implementieren; Factory nutzt `BaseUrlFor` und setzt `NumCtx`/`Temperature` nur, wenn die Vorlage sie sendet. Client-Name über `LlmHttp.ClientNameFor(baseUrl, network, authEnabled)` (`IOptions<NetworkOptions>` injizieren).
- [ ] **Step 4:** Filter → PASS.
- [ ] **Step 5:** Commit `feat(llm): Vorlagen für Ollama, ChatGPT und Claude`

### Task 3: Nutzer-eigene LLM-Einstellungen ohne globalen Fallback

**Files:**
- Modify: `src/Backend/Features/Settings/AppSettingsRepository.cs`, `IAppSettingsRepository.cs`, `OllamaUserSettings.cs`, `LlmSettings.cs`, `src/Backend.Tests/Helpers/FakeSettingsRepo.cs` (+ weitere Fakes, die das Interface implementieren)
- Create: `src/Backend/Features/Infrastructure/Llm/LlmNotConfiguredException.cs`
- Test: `src/Backend.Tests/Features/Settings/AppSettingsRepository.OllamaTests.cs`, `src/Backend.Tests/Features/Infrastructure/Auth/GlobalDataIsolationTests.cs`, `LlmClientFactoryTests.cs`

**Interfaces:**
- Produces: `OllamaUserSettings(string Host, string? ApiKey, int NumCtx, double Temperature, LlmProvider Provider = LlmProvider.Ollama)` (Feld `OperatorHost` entfällt); `Task<bool> IsLlmConfiguredAsync(CancellationToken ct)` auf `IAppSettingsRepository`; `public sealed class LlmNotConfiguredException : Exception`; `LlmClientFactory.CreateAsync` wirft sie, wenn `IsLlmConfiguredAsync` false ist. Neuer DB-Key `llm.provider`.
- Regel „eingerichtet“ (nicht `DefaultUser`): eigene `llm.provider`-Zeile gültig **und** eigene Modell-Zeile nicht leer **und** (Vorlage ohne Key-Pflicht **oder** eigener Key vorhanden). Bestand: fehlt `llm.provider`, aber es gibt eigene `ollama.host`- **und** Modell-Zeile → `ollama`, eingerichtet.
- Für echte Nutzer: `GetOllamaAsync`/`GetLlmAsync` lesen nur `user_settings` (Defaults: Host `""`, Modell `""`, `NumCtx` 16384, `Temperature` 0.3); kein globaler Key mehr, nirgends. `DefaultUser`: Verhalten wie bisher (globaler Fallback, inkl. globalem Key), Provider `Ollama`.

- [ ] **Step 1: Tests**
  - `RealUser_OhneEigeneWerte_NichtEingerichtet_UndKeineGlobalenWerte`: global Host/Key/Modell gesetzt; User `"u1"` → `IsLlmConfiguredAsync` false; `GetOllamaAsync().ApiKey` null; `Host` ≠ globaler Host; `GetLlmAsync().OllamaModel` ≠ globales Modell.
  - `RealUser_NurHostOhneModell_NichtEingerichtet` *(Review Focus 1)*.
  - `RealUser_BestandHostUndModell_GiltAlsOllama`.
  - `RealUser_OpenAIOhneKey_NichtEingerichtet`, `RealUser_OpenAIMitKey_Eingerichtet`.
  - `RealUser_GleicherHostWieBetreiber_BekommtKeinenBetreiberKey` (ersetzt den bisherigen Host-Bindungs-Test in `GlobalDataIsolationTests`).
  - `DefaultUser_NutztGlobaleWerte_UndGiltAlsEingerichtet`.
  - `LlmClientFactoryTests.NichtEingerichtet_WirftLlmNotConfigured`.
- [ ] **Step 2:** Filter `~AppSettingsRepository|~GlobalDataIsolation|~LlmClientFactory` → FAIL.
- [ ] **Step 3:** Implementieren. `OperatorHost`, das Einsetzen des globalen Keys und `LlmHttp.SameHost` entfernen; alle Fakes um `IsLlmConfiguredAsync` ergänzen (Default `true`, damit bestehende Tests unverändert laufen).
- [ ] **Step 4:** `dotnet test src/Backend.Tests` (ganze Suite) → PASS.
- [ ] **Step 5:** Commit `feat(settings): LLM nur noch aus eigenen Nutzereinstellungen`

### Task 4: Speichern und Verbindungstest pro Anbieter

**Files:**
- Modify: `src/Backend/Features/Settings/UpdateOllamaSettings/*`, `GetOllamaSettings/*`, `src/Backend/Endpoints/SettingsEndpoints.cs`, `src/Backend/Features/Infrastructure/Llm/LlmHttp.cs`
- Test: `src/Backend.Tests/Features/Settings/UpdateOllamaSettingsHandlerTests.cs`, `src/Backend.Tests/Features/Infrastructure/Llm/LlmHttpTests.cs`, Endpoint-Test für den Verbindungstest (Muster der bestehenden Settings-Endpoint-Tests)

**Interfaces:**
- Produces: `UpdateOllamaSettingsRequest(string Provider, string Host, string? ApiKey, int NumCtx, double Temperature)`; `GetOllamaSettingsResult` + `string Provider`, `bool Configured`; DTO für `GET /api/settings/ollama` liefert `provider`, `configured` zusätzlich. Endpoint `POST /api/settings/llm/test` mit Payload `{ provider, host, apiKey }` → `{ ok, models, error }` (alter Pfad `/api/settings/ollama/test` entfällt). `LlmHttp.ReadModelNamesAsync` versteht beide Formen: `{"models":[{"name":…}]}` und `{"data":[{"id":…}]}`.
- Validierung im Handler: unbekannter Provider → Fehler „Unbekannter Anbieter.“; bei `openai`/`anthropic` wird `Host` ignoriert und die feste URL gespeichert; Key-Pflicht nach Vorlage; `ollama` + Host auf `TrustedHosts` + Auth aktiv → Key Pflicht („Für diesen Server ist ein API-Key nötig.“). `ApiKey` null = eigenen Key behalten **nur wenn der gespeicherte Provider gleich dem neuen ist**, sonst kein Key.
- Test-Endpoint: leerer `apiKey` → gespeicherter eigener Key, **nur** wenn Request-Provider == gespeicherter Provider (und bei `ollama` gleicher Host). Client-Name über `LlmHttp.ClientNameFor`.

- [ ] **Step 1: Tests**
  - Handler: `OpenAI_HostWirdIgnoriert_FesteUrlGespeichert`, `OpenAI_OhneKey_Fehler`, `Anthropic_MitKey_Ok`, `Ollama_TrustedHostOhneKey_Fehler` (Auth an), `Ollama_FremderHostOhneKey_Ok`, `ProviderWechsel_KeyNull_AlterKeyWirdNichtUebernommen` *(Review Focus 2)*, `UnbekannterProvider_Fehler`.
  - `LlmHttpTests.ReadModelNames_OpenAiFormat` (`{"data":[{"id":"gpt-5"}]}` → `["gpt-5"]`).
  - Endpoint: `LlmTest_LeererKey_SendetGespeichertenKey`, `LlmTest_AndererProvider_SendetKeinenGespeichertenKey` *(Review Focus 4)* — per Fake-`HttpMessageHandler`, der den `Authorization`-Header aufzeichnet.
- [ ] **Step 2:** Filter → FAIL.
- [ ] **Step 3:** Implementieren.
- [ ] **Step 4:** Filter → PASS, dann ganze Suite → PASS.
- [ ] **Step 5:** Commit `feat(settings): Anbieter speichern und testen`

### Task 5: Sperre ohne Modell (HTTP 409, Scheduler überspringen, Setup-Status)

**Files:**
- Create: `src/Backend/Endpoints/SetupEndpoints.cs`
- Modify: `src/Backend/Program.cs` (Exception-Handler-Middleware vor den Endpoints, `MapSetupEndpoints`), `src/Backend/Endpoints/ChatEndpoints.cs`, `src/Backend/Features/WatchJobs/WatchJobScheduler.cs`, `src/Backend/Features/AutonomousAgent/AutonomousAgentScheduler.cs`
- Test: `src/Backend.Tests/Endpoints/LlmNotConfiguredTests.cs`, `src/Backend.Tests/Features/WatchJobs/WatchJobSchedulerTests.cs`

**Interfaces:**
- Consumes: `IsLlmConfiguredAsync`, `LlmNotConfiguredException` (Task 3).
- Produces: `GET /api/setup/status` → `{ "llmConfigured": bool }`. Middleware: fängt `LlmNotConfiguredException` (auch als `InnerException`) → 409 `{ "code": "llm_not_configured" }`, sofern die Antwort noch nicht begonnen hat.
- `POST /api/chat` prüft `IsLlmConfiguredAsync` **vor** dem Setzen der SSE-Header → 409. Scheduler: pro Nutzer vor der Arbeit `IsLlmConfiguredAsync`; false → `LogDebug`, Nutzer überspringen (WatchJobs bleiben fällig, AutonomousAgent macht für diesen Nutzer keinen Tick).

- [ ] **Step 1: Tests**
  - `Chat_OhneModell_409OhneStream` *(Review Focus 5)*: TestAppFactory mit Fake-`IAppSettingsRepository`/Override, der `IsLlmConfiguredAsync=false` liefert; `POST /api/chat` → 409, `Content-Type` JSON, Body `code == "llm_not_configured"`.
  - `AndererEndpoint_LlmNotConfiguredException_Wird409`: Fake-`ILlmClientFactory`, der wirft; ein Endpoint, der `ILlmClient` braucht (z. B. Vorschlag auswählen), → 409.
  - `SetupStatus_LiefertLlmConfigured` (true/false).
  - `WatchJobScheduler_NutzerOhneModell_JobBleibtFaellig` nach Muster der bestehenden Scheduler-Tests.
- [ ] **Step 2:** Filter → FAIL.
- [ ] **Step 3:** Implementieren.
- [ ] **Step 4:** Ganze Suite → PASS.
- [ ] **Step 5:** Commit `feat(chat): Sperre ohne eigenes Sprachmodell`

### Task 6: Frontend – Anbieter-Auswahl und Chat-Sperre

**Files:**
- Modify: `src/frontend/src/api/settings.ts`, `src/frontend/src/components/pages/SettingsPage.tsx` (`LlmSection`), `src/frontend/src/api/chatStream.ts`, `src/frontend/src/hooks/useChat.ts`, `src/frontend/src/components/ChatView.tsx`
- Create: `src/frontend/src/api/setup.ts` (`getSetupStatus(): Promise<{ llmConfigured: boolean }>` + Query-Hook in `hooks/queries.ts`)

**Interfaces:**
- Consumes: Endpoints aus Task 4/5.
- LLM-Bereich: drei Kacheln „OLLAMA“ / „CHATGPT“ / „CLAUDE“ (Stil wie bestehende Auswahl-Buttons, aktiv = `nau-accent`); Host-Feld und `num_ctx` nur bei Ollama; Temperatur nur bei Ollama; Key-Feld immer (Platzhalter „unverändert“, wenn ein Key gespeichert ist); Modellfeld mit Vorschlägen aus dem Verbindungstest; Test-Knopf ruft `/api/settings/llm/test`.
- Chat: Ist `llmConfigured` false (oder liefert `/api/chat` 409 mit `llm_not_configured`), ersetzt eine `.nau-glass`-Karte das Eingabefeld: Label `// SPRACHMODELL FEHLT`, Text „Bevor Nau antworten kann, brauchst du ein eigenes Sprachmodell.“, Knopf „MODELL EINRICHTEN“ → Einstellungsseite, LLM-Bereich. Nach Speichern im LLM-Bereich wird der Status-Query invalidiert.

- [ ] **Step 1:** Umsetzen.
- [ ] **Step 2:** `cd src/frontend && npm run build` → Expected: ohne Fehler. `npm run lint` → Expected: nicht mehr als die 17 bekannten Probleme von `main`, keins in geänderten Zeilen.
- [ ] **Step 3:** Manuell prüfen (Dev-Server mit Auth aus ist immer eingerichtet ⇒ Sperre per Status-Mock bzw. Query-Override sichtbar machen) oder per Skill `run`.
- [ ] **Step 4:** Commit `feat(frontend): Anbieter-Auswahl und Chat-Sperre`

### Task 7: Doku und Abschluss

- [ ] `README.md`/`docs`: Abschnitt „Sprachmodell pro Nutzer“ (drei Anbieter, keine Betreiber-Tokens, `Network__TrustedHosts__0`).
- [ ] PR-Beschreibung enthält den Hinweis: Nach dem Deploy muss jeder (auch Benedikt) in den Einstellungen sein Modell eintragen; Infra-`.env` braucht `Network__TrustedHosts__*` für den internen Ollama.
- [ ] Ganze Suite + Frontend-Build grün; Commit `docs: Sprachmodell pro Nutzer`.
