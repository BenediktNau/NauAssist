# Chat-Laufstatus Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Chat-Läufe überleben Verbindungsabbrüche, der Status ist immer sichtbar, Fehler stehen verständlich an der Antwort.

**Architecture:** Eine Singleton-`ChatRunRegistry` startet den Agenten-Lauf je Nutzer in einem eigenen DI-Scope, losgelöst vom Request. Sie puffert die SSE-Ereignisse und verteilt sie an beliebig viele Abonnenten (erst Wiederholung, dann live). Die Endpunkte streamen nur noch aus der Registry und schicken bei Stille ein Ping. Das Frontend erkennt hängende Verbindungen per Wachhund, verbindet sich neu und zeigt eine Statuszeile statt des Ladebalkens.

**Tech Stack:** .NET 11, ASP.NET Minimal API, System.Threading.Channels, xUnit + AwesomeAssertions; React + TanStack Query, `@microsoft/fetch-event-source`.

**Spec:** `docs/superpowers/specs/2026-12-19-chat-laufstatus-design.md`

## Global Constraints

- Ping alle 15 s Stille (`event: ping`, `data: {}`); Wachhund 45 s; App wird sichtbar nach >15 s Stille → sofort neu verbinden; Hinweis ab 60 s „dauert länger als üblich“.
- Beendeter Lauf bleibt 2 min abrufbar.
- Fehlercodes in `error`: `cancelled`, `agent`, `internal`; 409 `run_active` beim Start, wenn ein Lauf läuft.
- Texte: „Abgebrochen.“, „Zu viele Anfragen – bitte kurz warten.“, „Verbindung verloren – die Antwort erscheint, sobald sie fertig ist.“, Agent-Meldung, „Interner Fehler.“; Knopf „Erneut senden“; Verlaufsmarkierung „Abgebrochen“.
- Design-Stil: keine Nummer-Strich-Eyebrows, keine Randleisten, Animationen im `nau-`-Stil.
- Commits: nur Subject-Line.

## Review Focus

1. Client trennt mitten im Werkzeug-Aufruf → Lauf läuft weiter, Antwort wird vollständig gespeichert.
2. Zwei Abonnenten gleichzeitig (Handy + neu geladener Tab) → beide bekommen alle Ereignisse in Reihenfolge, keine Doppelung.
3. Ausnahme im Lauf (z. B. LLM wirft) → `error/internal`, Teiltext gespeichert, Registry gibt den Nutzer wieder frei.
4. Stopp während das LLM rechnet → Teiltext als unvollständig gespeichert trotz abgebrochenem Token.
5. Nutzer-Trennung: Lauf von Nutzer A ist für Nutzer B weder sichtbar noch abbrechbar.

---

### Task 1: Handler – Fehlercode, Speichern trotz Abbruch

**Files:**
- Modify: `src/Backend/Features/Chat/SseEvent.cs` (`SseError(string Message, string? CorrelationId = null, string Code = "agent")`, neu `SsePing`)
- Modify: `src/Backend/Features/Chat/SseWriter.cs` (Code serialisieren, `SsePing` → `{}`)
- Modify: `src/Backend/Features/Chat/SendMessage/SendMessageHandler.cs`
- Test: `src/Backend.Tests/Features/Chat/SendMessageHandlerTests.cs`, `SseWriterTests` falls vorhanden

**Interfaces:**
- Produces: `SseError.Code`, `SsePing`; der Handler speichert beim Abbruch den Teiltext mit `CancellationToken.None` als unvollständig und wirft danach die `OperationCanceledException` weiter.

- [ ] Test `Handle_Cancelled_PersistsPartialAsIncomplete`: Token nach dem ersten Token abbrechen → Assistant-Nachricht mit Teiltext, `Incomplete == true`.
- [ ] Rot sehen, umsetzen (try/finally um die Schleife, Speichern im `!terminated`-Pfad mit `CancellationToken.None`), grün.
- [ ] Writer-Test: `SseError` mit Code → JSON enthält `"code":"cancelled"`; `SsePing` → `event: ping`.
- [ ] Commit `feat(chat): Fehlercode im SSE-Fehler, Teiltext bei Abbruch speichern`

### Task 2: ChatRunRegistry und Endpunkte

**Files:**
- Create: `src/Backend/Features/Chat/Runs/ChatRun.cs`, `ChatRunRegistry.cs`
- Modify: `src/Backend/Endpoints/ChatEndpoints.cs`, `src/Backend/Program.cs`
- Modify: `src/Backend.Tests/Helpers/FakeLlmClient.cs` (`HoldNext(TaskCompletionSource)`: nächste Antwort wartet auf die Quelle)
- Test: `src/Backend.Tests/Features/Chat/ChatRunRegistryTests.cs`, `src/Backend.Tests/Endpoints/ChatEndpointTests.cs`

**Interfaces:**
- `ChatRunRegistry(IServiceScopeFactory, IHostApplicationLifetime, TimeProvider, ILogger)`; `ChatRun? TryStart(string userId, string message)` (null = läuft schon); `ChatRun? Get(string userId)` (aktiv oder ≤2 min beendet); `bool Cancel(string userId)`.
- `ChatRun`: `IAsyncEnumerable<SseEvent> SubscribeAsync(CancellationToken)` (Wiederholung + live, endet nach dem letzten Ereignis), `bool Completed`, `DateTimeOffset? CompletedAt`.
- Lauf: neuer Scope, `IUserContextSetter.Set(userId)`, `IMediator.CreateStream(new SendMessageRequest(ChatSessions.Default, message), runCts.Token)`; `runCts` verknüpft mit `ApplicationStopping`. `OperationCanceledException` → `SseError("Abgebrochen.", Code: "cancelled")`; andere Ausnahme → Log + `SseError("Interner Fehler.", Code: "internal")`.
- Endpunkte: `POST /api/chat` (409 `{code:"run_active"}`), `GET /api/chat/stream` (204 ohne Lauf), `POST /api/chat/cancel` (204/404). Streaming-Helfer schreibt Ereignisse und nach `ChatStreamOptions.Heartbeat` (Default 15 s, in Tests kurz) Stille ein `SsePing`. Client-Trennung beendet nur das Abo.

- [ ] Registry-Tests: `Run_ContinuesAfterSubscriberLeaves_AndPersists`, `Subscribe_ReplaysThenStreamsLive`, `TwoSubscribers_GetSameEventsInOrder`, `TryStart_WhileActive_ReturnsNull`, `Cancel_PersistsPartial_AndEmitsCancelled`, `Exception_EmitsInternal_AndFreesUser`, `Get_OtherUser_ReturnsNull`, `Get_AfterTwoMinutes_ReturnsNull` (über `FakeTimeProvider`).
- [ ] Rot sehen, umsetzen, grün.
- [ ] Endpunkt-Tests: bestehende grün; `GetStream_NoRun_Returns204`; `PostChat_WhileActive_Returns409RunActive`; `GetStream_DuringRun_ReplaysTokens`; `Stream_SendsPingDuringSilence`; `PostCancel_StopsRun`.
- [ ] Ganze Suite grün; Commit `feat(chat): Läufe überleben Verbindungsabbrüche, Wiederverbinden, Stopp, Lebenszeichen`

### Task 3: Frontend – Statuszeile, Wachhund, Fehler an der Antwort

**Files:**
- Modify: `src/frontend/src/api/chatStream.ts` (`openRun({kind:"send",message}|{kind:"resume"})`, `cancelRun()`, `onActivity`, Fehlerklassen `RateLimitedError`, `RunActiveError`, Ergebnis `"none"` bei 204)
- Modify: `src/frontend/src/api/types.ts` (`error` mit `code`, Event `ping`)
- Modify: `src/frontend/src/hooks/useChat.ts` (Wachhund, Sichtbarkeit, Wiederaufnahme beim Start, `failure` je Bubble, `retry`, `stop`, Phase `thinking|writing|tool` + `startedAt`)
- Create: `src/frontend/src/components/nau/WorkingStatus.tsx` (ersetzt `ThinkingTerminal`)
- Modify: `ChatView.tsx`, `ChatBubble.tsx`, `MessageInput.tsx` (Stopp-Knopf), `index.css` (Puls-Animation)

- [ ] Ruling: Das Frontend hat keinen Test-Runner; Prüfung über `npm run typecheck`, `npm run lint`, `npm run build` und einen Browser-Durchlauf gegen die lokale Dev-Instanz (Senden, Werkzeug nach Text, Neuladen mitten im Lauf, Stopp).
- [ ] Umsetzen; Werkzeug-Beschriftungen um alle Mail-Werkzeuge ergänzen.
- [ ] Prüfen wie oben; Commit `feat(frontend): Statuszeile statt Ladebalken, Wiederverbinden, Stopp, Fehler an der Antwort`
