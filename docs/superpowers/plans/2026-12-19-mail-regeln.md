# Mail-Regeln Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Der Agent kann Mail-Regeln (Bedingungen → Verschieben/Gelesen/Wichtigkeit) anlegen, ändern und löschen; NauAssist führt sie im Mail-Abgleich vor der LLM-Einstufung aus.

**Architecture:** Reiner `MailRuleMatcher` (Bedingungen, Reihenfolge, Ergebnis je Mail), `MailRuleRepository` (Regeln, Protokoll, Vorschläge, Prüf-Markierung im Spiegel) und `MailRuleEngine` als neuer Schritt in `MailAssistant.RunAsync` zwischen Abgleich und Einstufung. Fünf Chat-Tools; Änderungen werden zu Vorschlägen, wenn im Zug Mailinhalte gesehen wurden (`ChatTurnContext.MailContentSeen`) oder kein User-Zug läuft.

**Tech Stack:** .NET 11, EF Core (SQLite + Postgres), xUnit + AwesomeAssertions.

**Spec:** `docs/superpowers/specs/2026-12-19-mail-regeln-design.md`

## Global Constraints

- Alles nur bei `AutonomousAgent:Mail:Enabled` (Tools registrieren wie die übrigen Mail-Tools in `Program.cs`).
- Nutzertrennung über `IUserContext` in jeder Query (Muster `MailRepository`).
- Verschieben nur via `IMailGateway.MoveAsync(..., createTargetIfMissing: true, allowTrashTarget: false, ct, expected: new MailIdentity(uidValidity, messageId))`.
- Regeln löschen/weiterleiten nie; Ziel-Ordner `trash` (logisch) sowie case-insensitiv `trash`, `papierkorb`, `deleted items`, `deleted messages`, `gelöschte elemente` → Tool-Fehler.
- Schema nur per EF-Migration für beide Provider (`README.md` → „Schema ändern“), Name `MailRules`. Keine `.sql`-Datei.
- Tool-Antworten im `{ ok, error }`-Muster von `MailToolBase`; Texte Deutsch.
- Vorschläge verfallen nach 24 h; Bestätigung nur wenn `turn.UserMessageAt > proposal.CreatedAt`.
- Commits: nur Subject-Line, keine Trailer (Nutzer-Vorgabe).

**Abweichungen vom Spec (Planungsentscheidung, Spec-Ziel bleibt):**
- Statt `status = pending` an der Regel: eine Tabelle `mail_rule_proposals` für create/update/delete-Vorschläge. Regeln existieren erst nach Freigabe.
- Statt „Erst-Abgleich markiert alles als geprüft“: Regel greift nur, wenn `received_at >= max(rule.EffectiveFrom, account.CreatedAt)`. Deckt neue Konten ab, ohne den Fehlfall „Posteingang war leer“.

## Review Focus

1. Mail kommt per `move_mail` zurück in den Posteingang (neue UID, gleiche Message-ID) → bleibt dort (Task 3: `Rule_DoesNotReapply_AfterUserMovedMailBack`).
2. Neues Konto mit 14 Tagen Bestand, Regel existiert schon → nichts wird verschoben (Task 3: `Rule_IgnoresMailsOlderThanAccount`).
3. `MoveAsync` wirft (UID weg/Identität passt nicht) → Mail bleibt ungeprüft, `Errors` zählt; nach 3 Ticks als geprüft markiert (Task 3: `Rule_GivesUpAfterThreeFailedAttempts`).
4. Regel `high` + LLM sagt `low` → gespeichert `high`, `needs_reply` vom LLM (Task 3: `RuleImportanceHigh_OverridesLlm_KeepsNeedsReply`).
5. Agent hat im Zug `search_mail` aufgerufen, legt Regel an, bestätigt sie im selben Zug selbst → abgelehnt (Task 4: `Confirm_IsRefused_InSameTurn`).

---

### Task 1: Regel-Modell und Matcher (rein, ohne DB)

**Files:**
- Create: `src/Backend/Features/Mail/Rules/MailRule.cs`, `src/Backend/Features/Mail/Rules/MailRuleMatcher.cs`
- Test: `src/Backend.Tests/Features/Mail/Rules/MailRuleMatcherTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record MailRuleConditions(string? FromAddress, string? FromDomain, string? ToContains, string? SubjectContains)` mit `bool IsEmpty`.
  - `public sealed record MailRuleActions(string? MoveToFolder, bool MarkSeen, MailImportance? SetImportance)` mit `bool IsEmpty`.
  - `public sealed record MailRule(long Id, string Name, long? AccountId, int Priority, bool Enabled, MailRuleConditions Conditions, MailRuleActions Actions, DateTimeOffset EffectiveFrom, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)`.
  - `public sealed record MailRuleOutcome(MailRule? MoveRule, bool MarkSeen, MailImportance? Importance, IReadOnlyList<MailRule> Matched)` mit `bool IsEmpty => Matched.Count == 0`.
  - `public static class MailRuleMatcher`:
    - `static bool Matches(MailRuleConditions c, MailMessage mail)`
    - `static MailRuleOutcome Evaluate(IReadOnlyList<MailRule> rules, MailMessage mail, DateTimeOffset accountCreatedAt, bool ignoreEffectiveFrom = false)`. Filtert `Enabled`, `AccountId` (null = alle), Stichtag `max(EffectiveFrom, accountCreatedAt)` außer bei `ignoreEffectiveFrom`, sortiert `Priority` und dann `Id`.
    - `static string MailKey(MailMessage mail)` → `MessageId` oder `"{from}|{subject}|{receivedAt:O}"` (lowercase from).
    - `static string NormalizeDomain(string input)` → trimmt `*@`, `@`, lowercase.
    - `static MailRuleValidation Validate(MailRuleConditions c, MailRuleActions a)` → `record MailRuleValidation(bool Ok, string? Error)`. Prüft: mindestens eine Bedingung, mindestens eine Aktion, Papierkorb-Ziel verboten (Liste aus Global Constraints).

- [ ] **Step 1: Write the failing tests.** Testnamen und Kernaussagen:
  - `FromDomain_MatchesSubdomain_CaseInsensitive`: `linkedin.com` trifft `X@E.LinkedIn.com`, trifft nicht `x@notlinkedin.com`.
  - `FromAddress_IsExact`: `service@paypal.de` trifft nicht `service@paypal.de.evil.org`.
  - `Conditions_AreAnded`: Domain passt, `SubjectContains="Rechnung"` passt nicht → kein Treffer.
  - `FirstMoveRuleByPriority_Wins_OtherActionsAccumulate`: R1 (Prio 1, move A), R2 (Prio 2, move B + MarkSeen) → `MoveRule=R1`, `MarkSeen=true`, `Matched.Count=2`.
  - `Importance_FirstRuleWins`: R1 `low`, R2 `high` → `Low`.
  - `IgnoresDisabled_OtherAccount_AndMailsBeforeCutoff`: Mail `ReceivedAt` < `EffectiveFrom` → leer; mit `ignoreEffectiveFrom: true` → Treffer; Mail vor `accountCreatedAt` → leer, auch mit `ignoreEffectiveFrom`.
  - `Validate_RejectsTrash_EmptyConditions_EmptyActions`: `"Papierkorb"`, `"trash"` → `Ok=false`.
  - `NormalizeDomain_StripsWildcard`: `"*@LinkedIn.com"` → `"linkedin.com"`.
- [ ] **Step 2:** `dotnet test src/Backend.Tests --filter "FullyQualifiedName~MailRuleMatcher"`. Erwartet: Compile-Fehler.
- [ ] **Step 3:** Typen und Matcher implementieren. Bei `ignoreEffectiveFrom` gilt weiter der Stichtag `accountCreatedAt`.
- [ ] **Step 4:** Gleicher Befehl, erwartet: PASS.
- [ ] **Step 5:** Commit `feat(mail): Regel-Modell und Matcher`.

### Task 2: Schema und MailRuleRepository

**Files:**
- Modify: `src/Backend/Features/Infrastructure/Persistence/Entities.cs` (neue Rows; an `MailMessageRow` die Felder `DateTimeOffset? RulesCheckedAt`, `string? RuleImportance`, `int RuleAttempts`), `NauAssistDbContext.cs` (DbSets + Tabellen `mail_rules`, `mail_rule_log`, `mail_rule_proposals`; Index `ix_mail_rule_log_key` auf `(UserId, RuleId, MailKey)`; Index `ix_mail_messages_rules` auf `(UserId, Direction, RulesCheckedAt)`)
- Create: EF-Migration `MailRules` in `EfMigrations/Sqlite` und `EfMigrations/Postgres` (mit `dotnet ef`, siehe README). In beiden `Up` nach den Spalten: `migrationBuilder.Sql("UPDATE mail_messages SET rules_checked_at = <jetzt> WHERE rules_checked_at IS NULL")`. Den Zeitstempel im jeweiligen Speicherformat des Providers schreiben, wie es die Baseline für `DateTimeOffset` verwendet.
- Create: `src/Backend/Features/Mail/Rules/MailRuleRepository.cs`
- Test: `src/Backend.Tests/Features/Mail/Rules/MailRuleRepositoryTests.cs`

**Interfaces:**
- Consumes: Task 1 Typen.
- Rows: `MailRuleRow` (Id, UserId, Name, AccountId?, Priority, Enabled, FromAddress?, FromDomain?, ToContains?, SubjectContains?, MoveToFolder?, MarkSeen, SetImportance? (Wire-String), EffectiveFrom, CreatedAt, UpdatedAt); `MailRuleLogRow` (Id, UserId, RuleId, RuleName, AccountId, MailKey, MessageId?, Subject, FromAddress, Actions, SourceFolder, TargetFolder?, AppliedAt); `MailRuleProposalRow` (Id, UserId, Kind `create|update|delete`, RuleId?, PayloadJson, Status `pending|executed`, CreatedAt, ExecutedAt?).
- Produces auf `MailRuleRepository(AppDb db, IUserContext user)`:
  - `Task<IReadOnlyList<MailRule>> ListAsync(CancellationToken)` (nach Priority, Id)
  - `Task<MailRule?> GetAsync(long id, CancellationToken)`
  - `Task<MailRule> CreateAsync(string name, long? accountId, int? priority, MailRuleConditions c, MailRuleActions a, DateTimeOffset now, CancellationToken)`. `priority` null → `max+10`; `EffectiveFrom = now`.
  - `Task<MailRule?> UpdateAsync(long id, MailRulePatch patch, DateTimeOffset now, CancellationToken)`. `public sealed record MailRulePatch(string? Name, long? AccountId, bool ClearAccount, int? Priority, bool? Enabled, MailRuleConditions? Conditions, MailRuleActions? Actions)`. Bei geänderten Conditions `EffectiveFrom = now`.
  - `Task<bool> DeleteAsync(long id, CancellationToken)`
  - `Task<IReadOnlyList<MailMessage>> ListUncheckedInboxAsync(int limit, CancellationToken)`
  - `Task<IReadOnlyList<MailMessage>> ListInboxAsync(CancellationToken)` (für apply_to_existing)
  - `Task MarkCheckedAsync(long mailId, DateTimeOffset now, CancellationToken)`
  - `Task<int> RecordFailureAsync(long mailId, DateTimeOffset now, CancellationToken)`. Erhöht `RuleAttempts`; ab 3 zusätzlich `RulesCheckedAt = now`; gibt den neuen Zähler zurück.
  - `Task SetRuleImportanceAsync(long mailId, MailImportance importance, CancellationToken)`
  - `Task<IReadOnlySet<(long RuleId, string MailKey)>> HandledKeysAsync(IReadOnlyCollection<string> mailKeys, CancellationToken)`
  - `Task AddLogAsync(MailRuleLogEntry entry, CancellationToken)`. `public sealed record MailRuleLogEntry(long RuleId, string RuleName, long AccountId, string MailKey, string? MessageId, string Subject, string FromAddress, string Actions, string SourceFolder, string? TargetFolder, DateTimeOffset AppliedAt)`.
  - `Task<IReadOnlyList<MailRuleLogEntry>> ListLogAsync(int limit, CancellationToken)` (neueste zuerst)
  - `Task<MailRuleProposal> AddProposalAsync(string kind, long? ruleId, string payloadJson, DateTimeOffset now, CancellationToken)`, `Task<MailRuleProposal?> GetPendingProposalAsync(long id, CancellationToken)`, `Task<IReadOnlyList<MailRuleProposal>> ListPendingProposalsAsync(DateTimeOffset notBefore, CancellationToken)`, `Task MarkProposalExecutedAsync(long id, DateTimeOffset now, CancellationToken)`. `public sealed record MailRuleProposal(long Id, string Kind, long? RuleId, string PayloadJson, DateTimeOffset CreatedAt)`.
- Modify: `MailRepository.SetTriageAsync` speichert `Importance = RuleImportance ?? <übergebener Wert>` (im `ExecuteUpdate` per `SetProperty(m => m.Importance, m => m.RuleImportance ?? wire)`).

- [ ] **Step 1: Failing tests** (Kit: `MailTestKit` + `new MailRuleRepository(kit.Db.AppDb, kit.User)`):
  - `Create_List_Update_Delete_Roundtrip`: Patch mit Conditions setzt `EffectiveFrom` neu, Patch nur `Enabled` nicht.
  - `Rules_AreIsolatedPerUser`: User B sieht die Regel von A nicht, `GetAsync`/`DeleteAsync` von B auf A-ID → null/false.
  - `RecordFailure_MarksCheckedAfterThree`.
  - `HandledKeys_FindsLoggedRuleAndKey`.
  - `SetTriage_KeepsRuleImportance`: `SetRuleImportanceAsync(High)`, dann `SetTriageAsync(Low, needsReply: true)` → Importance `High`, NeedsReply `true`.
  - `NewMirrorRows_AreUnchecked`: nach `kit.Assistant`-freiem `kit.Mails.SyncAsync(...)` liefert `ListUncheckedInboxAsync` die Zeile.
- [ ] **Step 2:** `dotnet test src/Backend.Tests --filter "FullyQualifiedName~MailRuleRepository"`. Erwartet: Compile-Fehler.
- [ ] **Step 3:** Rows, DbContext, Migrationen (beide `dotnet ef migrations add MailRules …`) und Repository umsetzen.
- [ ] **Step 4:** Gefilterte Tests: PASS. Danach die ganze Suite `dotnet test src/Backend.Tests`: PASS (u. a. die DbInitializer- und Migrations-Tests). Ist `NAUASSIST_TEST_POSTGRES` gesetzt, die Suite zusätzlich gegen Postgres laufen lassen.
- [ ] **Step 5:** Commit `feat(mail): Schema und Repository für Mail-Regeln`.

### Task 3: MailRuleEngine im Mail-Abgleich

**Files:**
- Create: `src/Backend/Features/Mail/Rules/MailRuleEngine.cs`
- Modify: `src/Backend/Features/Mail/MailAssistant.cs` (Konstruktor + Schritt nach dem Konten-Loop, vor `TriageAsync`; `MailAssistantResult` bekommt am Ende `int RulesApplied`), `src/Backend.Tests/Features/Mail/MailTestKit.cs` (`Rules`, `RuleEngine` verdrahten), `src/Backend/Program.cs` (`AddScoped<MailRuleRepository>()`, `AddScoped<MailRuleEngine>()` immer registriert)
- Test: `src/Backend.Tests/Features/Mail/Rules/MailRuleEngineTests.cs`

**Interfaces:**
- Consumes: Task 1 `MailRuleMatcher.Evaluate/MailKey`, Task 2 Repository-Methoden, `SourceAccountRepository.ListEnabledAsync(ImapObserver.SourceKey)`, `IMailGateway.SetSeenAsync/MoveAsync`, `MailRepository.RemoveAsync/SetTriageAsync`.
- Produces: `public sealed record MailRuleRunResult(int Applied, int Errors, IReadOnlyList<string> Examples)`, Examples höchstens 5, Format `"<Betreff> → <Ordner>"`. Auf `MailRuleEngine`:
  - `Task<MailRuleRunResult> RunAsync(DateTimeOffset now, CancellationToken)`. Für den Tick: ungeprüfte Inbox-Zeilen (Limit 500), alle Regeln.
  - `Task<MailRuleRunResult> ApplyToExistingAsync(long ruleId, DateTimeOffset now, CancellationToken)`. Nur diese Regel, alle Inbox-Zeilen, `ignoreEffectiveFrom: true`, `RulesCheckedAt` bleibt unverändert.
- Ablauf je Mail: Konto aus aktivierten Konten auflösen; Mails deaktivierter Konten überspringen, ohne sie zu markieren. Danach `Evaluate`. Regeln, deren `(RuleId, MailKey)` schon in `HandledKeysAsync` steht, vorher herausfiltern. Gibt es keinen Treffer → `MarkCheckedAsync`. Sonst in dieser Reihenfolge: `SetSeenAsync` (bei MarkSeen) → `MoveAsync` (bei MoveRule) + `MailRepository.RemoveAsync`. Ohne Move: `Low` → `SetTriageAsync(id, Low, false, "Regel: <name>")`; `High`/`Normal` → `SetRuleImportanceAsync`. Danach je Regel in `Matched` ein Log-Eintrag, Aktionen als Text z. B. `"verschoben nach LinkedIn; gelesen"`, dann `MarkCheckedAsync`. Ausnahme (nicht Abbruch) → `RecordFailureAsync`, `Errors++`, Warn-Log.

- [ ] **Step 1: Failing tests** (Fake-Gateway; Regel vor den Mails anlegen, Mails mit `ReceivedAt` nach `EffectiveFrom`):
  - `Rule_MovesMatchingMail_BeforeTriage_WithoutLlm`: Spec-Fokus 1, `x@e.linkedin.com` → Ordner `LinkedIn` existiert im Fake, `kit.Llm.CapturedCalls` leer, `ListLogAsync` hat einen Eintrag, `result.RulesApplied == 1`.
  - `Rule_PriorityDecidesTarget` (Spec-Fokus 2).
  - `NewRule_DoesNotTouchOlderMirroredMails` (Spec-Fokus 3).
  - `Rule_DoesNotReapply_AfterUserMovedMailBack`: Mail verschoben, im Fake mit neuer UID und gleicher Message-ID zurück in INBOX gelegt, nächster `RunAsync` → bleibt in INBOX.
  - `Rule_IgnoresMailsOlderThanAccount`: Regel existiert, Konto danach angelegt, Bestand mit `ReceivedAt` vor Konto-Erstellung → unverändert.
  - `Rule_GivesUpAfterThreeFailedAttempts`: Fake-Gateway wirft beim Move (Schalter `FailMove` am `FakeMailGateway` ergänzen). Drei Ticks → `Errors` je 1, danach keine weiteren Versuche.
  - `RuleImportanceLow_SkipsLlm_AndNeedsNoReply`.
  - `RuleImportanceHigh_OverridesLlm_KeepsNeedsReply`: LLM antwortet `low, needsReply: true` → gespeichert `High`, `NeedsReply` true (Spec-Fokus 10).
  - `ApplyToExisting_MovesOlderInboxMails_AndReportsExamples`.
- [ ] **Step 2:** `dotnet test src/Backend.Tests --filter "FullyQualifiedName~MailRuleEngine"`. Erwartet: Compile-Fehler.
- [ ] **Step 3:** Engine implementieren und in `MailAssistant.RunAsync` einhängen. Ein Engine-Fehler insgesamt zählt als `errors++`, der Tick läuft weiter.
- [ ] **Step 4:** Gefilterte Tests und dann die ganze Suite: PASS (bestehende `MailAssistantTests` unverändert grün).
- [ ] **Step 5:** Commit `feat(mail): Regeln im Mail-Abgleich ausführen`.

### Task 4: Regel-Tools mit Vorschlags-Absicherung

**Files:**
- Modify: `src/Backend/Features/Chat/ChatTurnContext.cs`. Neu: `public bool MailContentSeen { get; private set; }` und `public void MarkMailContentSeen()`. `Begin` setzt das Flag zurück.
- Modify: `src/Backend/Features/Mail/Tools/MailReadTools.cs`. `ListUnansweredMailsTool`, `SearchMailTool` und `ReadMailTool` bekommen `ChatTurnContext` injiziert und rufen bei Erfolg `MarkMailContentSeen()` auf. Konstruktoraufrufe in den bestehenden Tests anpassen.
- Create: `src/Backend/Features/Mail/Rules/Tools/MailRuleTools.cs` mit `ListMailRulesTool`, `CreateMailRuleTool`, `UpdateMailRuleTool`, `DeleteMailRuleTool` und `ConfirmMailRuleProposalTool`; gemeinsame Basis `MailRuleToolBase : MailToolBase`.
- Modify: `src/Backend/Program.cs`: die fünf Tools im `if (mailOptions.Enabled)`-Block registrieren. `src/Backend/Features/Agent/AgentOperatingRules.cs`: `MailRules` um die Regel-Hinweise ergänzen (Text unten).
- Test: `src/Backend.Tests/Features/Mail/Rules/MailRuleToolsTests.cs`

**Interfaces:**
- Consumes: Task 1 `Validate`, Task 2 Repository, Task 3 `ApplyToExistingAsync`, `ChatTurnContext`, `Func<DateTimeOffset>`.
- Tool-Namen und Parameter:
  - `list_mail_rules { include_log?: int (0–50, Default 0) }` liefert `rules[]`, `pending_proposals[]` (nicht verfallen) und `log[]`.
  - `create_mail_rule { name, account_id?, from_address?, from_domain?, to_contains?, subject_contains?, move_to_folder?, mark_seen?, set_importance? ("high"|"normal"|"low"), priority?, apply_to_existing? }`
  - `update_mail_rule { rule_id, …dieselben Felder optional…, enabled?, apply_to_existing? }`. Werden Conditions oder Actions übergeben, ersetzen sie den bisherigen Stand vollständig, der Agent schickt also alle gewünschten Felder mit. Gegen das Ergebnis validieren.
  - `delete_mail_rule { rule_id }`
  - `confirm_mail_rule_proposal { proposal_id }`
- Absicherung in `MailRuleToolBase`: `bool MustPropose => turn.UserMessageAt is null || turn.MailContentSeen`. Dann wird der Vorschlag nur gespeichert: Payload = Tool-Argumente als JSON (validiert), Antwort `{ ok: true, proposal_id, needs_confirmation: true, message: "Nur vorgeschlagen, weil in diesem Zug Mailinhalte gelesen wurden. Nenne dem User die Regel und bitte um Freigabe; nach seiner Zustimmung confirm_mail_rule_proposal aufrufen." }`. Sonst direkt ausführen: Antwort `{ ok: true, rule, applied? }`. `applied` ist das `MailRuleRunResult` bei `apply_to_existing`.
- `confirm_mail_rule_proposal`: nicht gefunden, schon ausgeführt oder älter als 24 h → Fehler. Ist `UserMessageAt` null oder `<= CreatedAt` → Fehler `"Freigabe fehlt: Der User hat seit dem Vorschlag noch nicht geantwortet."`. Sonst Payload über denselben Ausführungspfad wie die direkten Tools anwenden und als ausgeführt markieren.
- Prompt-Ergänzung (wörtlich, an `MailRules` anhängen):
  `"- Dauerhafte Sortierwünsche ('X immer nach Y') → Mail-Regel per create_mail_rule statt Verweis auf Mailprogramme; Regeln können nur verschieben, als gelesen markieren und Wichtigkeit setzen. Sage danach kurz, welche Regel du angelegt/geändert/gelöscht hast. Frage vor apply_to_existing, ob auch der bestehende Posteingang aufgeräumt werden soll. Liefert ein Regel-Tool needs_confirmation, nenne die Regel und warte auf die Zustimmung des Users, dann confirm_mail_rule_proposal.\n"`

- [ ] **Step 1: Failing tests** (Muster `MailToolsTests`: `kit.UserSaysAsync`, `Call(tool, args)`):
  - `Create_WithoutMailContent_CreatesDirectly`.
  - `Create_AfterSearchMail_OnlyProposes`: im selben Zug zuerst `SearchMailTool`, dann `create` → `needs_confirmation`, `ListAsync` leer.
  - `Confirm_IsRefused_InSameTurn`, danach `Confirm_Succeeds_AfterNewUserMessage` (neuer `UserSaysAsync`, Regel existiert).
  - `Confirm_IsRefused_WhenExpired` (Now + 25 h).
  - `Create_WithoutUserTurn_OnlyProposes` (`new ChatTurnContext()` ohne `Begin`).
  - `Create_RejectsTrashTarget_AndEmptyConditions` (Spec-Fokus 4).
  - `Update_ReplacesConditions_AndDelete_RemovesRule`; `Delete_AfterReadMail_OnlyProposes`.
  - `Create_WithApplyToExisting_ReturnsAppliedCount`.
  - `List_IncludesLog_AndPendingProposals`.
  - `Begin_ResetsMailContentSeen`.
- [ ] **Step 2:** `dotnet test src/Backend.Tests --filter "FullyQualifiedName~MailRuleTools"`. Erwartet: Compile-Fehler.
- [ ] **Step 3:** Tools, Flag, Read-Tool-Markierung, Registrierung und Prompt umsetzen.
- [ ] **Step 4:** Gefilterte Tests und dann die ganze Suite: PASS. `dotnet build src/Backend`: keine neuen Warnungen.
- [ ] **Step 5:** Commit `feat(mail): Chat-Tools für Mail-Regeln mit Freigabe nach gelesenen Mails`.
