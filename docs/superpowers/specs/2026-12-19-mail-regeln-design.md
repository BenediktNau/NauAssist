# Mail-Regeln — der Agent sortiert dauerhaft ein

> Status: Design, freigegeben zur Planung nach Review.
> Branch: `feat/mail-rules` (Worktree `NauAssist-wt-mailrules`).

## Intent / Warum

NauAssist soll Benedikts gemeinsamer Kalender- und Mail-Arbeitsplatz werden. Heute kann der
Agent Mails nur auf Zuruf verschieben (`move_mail`); bittet man ihn um dauerhafte Regeln
("LinkedIn-Mails immer nach LinkedIn"), muss er auf Roundcube/Thunderbird/Sieve verweisen.

Ziel: Der Agent kann im Chat **Mail-Regeln anlegen, ändern und löschen**, und NauAssist
führt sie bei jedem Mail-Abgleich selbst aus — unabhängig vom Mailserver.

## Goals

- Regeln strukturiert in der DB, pro Nutzer getrennt.
- Agent-Tools: `list_mail_rules`, `create_mail_rule`, `update_mail_rule`, `delete_mail_rule`.
- Ausführung im bestehenden Mail-Abgleich, **vor** der LLM-Einstufung (Newsletter kosten
  danach keinen LLM-Aufruf mehr).
- Protokoll: welche Regel hat bei welcher Mail was getan — für "warum liegt die Mail in X?"
  und zum Rückgängigmachen per `move_mail`.
- Optional: eine neue/geänderte Regel sofort auf den bereits gespiegelten Posteingang anwenden.

## Non-Goals (bewusst später)

- Kein Sieve / ManageSieve, keine Server-Filter. (Entschieden: NauAssist läuft 24/7, eigene
  Regeln greifen auch ohne Sieve; Sieve brächte nur den Konflikt "ein aktives Skript" mit SOGo.)
- Keine LLM-Bedingungen ("alles, was eine Rechnung ist").
- Keine Aktionen über Mail hinaus (Termin anlegen, Erinnerung, Push).
- Kein IMAP IDLE / schnellerer Takt — Regeln laufen im bestehenden 20-Minuten-Takt
  (`AutonomousAgent:PollIntervalMinutes`).
- ~~Keine Regel-Oberfläche im Frontend; Verwaltung nur über den Chat.~~ Überholt: Regeln stehen im Mail-Tab.

## Anti-Goals

- Eine Regel darf **nie** Mails löschen oder in den Papierkorb legen.
- Weiterleiten (nachträglich erlaubt) darf eine Regel nur, wenn der Nutzer genau diese Fassung in der
  Oberfläche bestätigt hat. Das LLM kann sie vorschlagen, aber nicht aktivieren; jede Änderung an
  Bedingung oder Adresse setzt die Bestätigung zurück. Vorhandene Mails werden nie weitergeleitet.
- Das LLM schreibt keinen Regel-Code/Ausdrücke — nur feste Felder, die NauAssist validiert.
- Eine neu angelegte Regel räumt nicht ungefragt den Bestand um.

## Constraints

- Feature hängt am bestehenden Schalter `AutonomousAgent:Mail:Enabled` (Tools + Ausführung
  nur, wenn aktiv) — wie alle Mail-Tools.
- Strikte Nutzertrennung über `IUserContext` wie in `MailRepository`.
- Verschieben ausschließlich über `IMailGateway.MoveAsync(... allowTrashTarget: false, expected: MailIdentity)`.
- Schema-Änderungen als **EF-Core-Migration** für beide Provider (`EfMigrations/Sqlite` und
  `EfMigrations/Postgres`), neue Entities in `NauAssistDbContext`. Keine neue SQL-Datei —
  `0019_ef_baseline.sql` war die letzte. *(Builder-Check, Entscheidung Claude.)*
- Texte Deutsch, Commits nur Subject-Line (keine Co-Author-Trailer).

## Approaches (entschieden: 1)

1. **Schritt im bestehenden Mail-Abgleich** *(gewählt)* — `MailAssistant.RunAsync`:
   Abgleich → **Regeln** → Einstufung → Hinweise. Nutzt den Spiegel `mail_messages`
   (Absender, Empfänger, Betreff liegen schon vor). Wenig neuer Code, spart LLM-Aufrufe.
   Nachteil: 20-Minuten-Takt; lässt sich später unabhängig verkürzen.
2. Eigener Regel-Dienst mit eigener UID-Watermark und eigenem Takt — schneller, aber zweiter
   IMAP-Abruf, doppelter Zustand, mehr Code. Verworfen.
3. Regeln als Watch-Job-Typ — Watch-Jobs überwachen Einzeldinge und melden; Regeln brauchen
   eine gemeinsame Reihenfolge über jede Mail. Passt konzeptionell nicht. Verworfen.

## Design

### Datenmodell (EF-Migration `MailRules`)

`mail_rules`
- `id`, `user_id`, `name` (Kurzname, vom Agent vergeben, z.B. "LinkedIn")
- `status` — `active | pending` (pending = Vorschlag, wartet auf Freigabe, siehe "Absicherung")
- `account_id` NULL = alle Postfächer, sonst nur dieses
- `priority` INTEGER (kleiner = früher), `enabled` INTEGER
- Bedingungen (alle optional, mind. eine gesetzt; gesetzte werden UND-verknüpft):
  - `from_address` — exakte Adresse, case-insensitive
  - `from_domain` — Domain; trifft auch Subdomains (`linkedin.com` trifft `e.linkedin.com`)
  - `to_contains` — Teilstring in `to_addresses`, case-insensitive
  - `subject_contains` — Teilstring im Betreff, case-insensitive
- Aktionen (mind. eine gesetzt):
  - `move_to_folder` — logischer (`archive`) oder echter Ordnername; Papierkorb verboten
  - `mark_seen` INTEGER
  - `set_importance` — `high | normal | low` (Semantik siehe Ausführung, Schritt 4)
- `created_at`, `updated_at`

`mail_rule_log`
- `id`, `user_id`, `rule_id`, `rule_name` (Kopie, überlebt Löschen der Regel),
  `account_id`, `message_id`, `subject`, `from_address`,
  `actions` (Text, z.B. "verschoben nach LinkedIn; gelesen"), `source_folder`, `target_folder`,
  `applied_at`

`mail_messages`: neue Spalte `rules_checked_at` (nullable) und `rule_importance` (nullable).
Die Migration setzt `rules_checked_at` für alle bestehenden Zeilen auf den Migrationszeitpunkt
(`migrationBuilder.Sql`).

Index auf `mail_rule_log(user_id, rule_id, message_id)`.

### Welche Mails gelten für eine Regel als "neu" *(Builder-Check, Entscheidung Claude)*

Der Spiegel identifiziert Zeilen über die UID; kommt eine Mail zurück in den Posteingang
(Rückgängig per `move_mail`, neues Konto, UIDVALIDITY-Reset), entsteht eine neue Zeile.
Damit eine Regel weder Rückgängig-Machen aushebelt noch ungefragt Bestand umräumt, greift
eine Regel im Takt nur, wenn **alle** gelten:

- `received_at >= rule.created_at` (bei `update` mit geänderten Bedingungen: `updated_at`),
- kein `mail_rule_log`-Eintrag derselben Regel mit derselben `message_id` (eine Mail wird von
  einer Regel höchstens einmal bearbeitet — zurückgeholte Mails bleiben, wo der User sie
  hinlegt; Mails ohne Message-ID: Fallback auf Absender+Betreff+`received_at`),
- Erst-Abgleich eines Kontos (vorher keine Spiegelzeilen für das Konto) markiert alle
  gespiegelten Zeilen als geprüft, ohne Regeln anzuwenden.

`apply_to_existing` hebt nur die erste Bedingung auf (die Log-Sperre gilt weiter).

### Ausführung (`MailRuleEngine`, aufgerufen aus `MailAssistant.RunAsync`)

Nach dem Abgleich aller Konten, vor `TriageAsync`:

1. Lade aktive Regeln des Nutzers, sortiert nach `priority`, dann `id`.
2. Lade Posteingangs-Zeilen (`direction = 'in'`) mit `rules_checked_at IS NULL`.
3. Pro Mail: alle passenden Regeln in Reihenfolge sammeln.
   - **Verschieben:** nur die erste passende Regel mit `move_to_folder` zählt.
   - `mark_seen` / `set_importance`: von allen passenden Regeln angewendet; bei
     widersprüchlicher Wichtigkeit gewinnt die frühere Regel.
4. Anwenden: erst `SetSeenAsync`, dann `MoveAsync` (mit `createTargetIfMissing: true`,
   `expected: MailIdentity(uid_validity, message_id)`). Verschobene Zeile wird aus dem
   Spiegel entfernt (wie `MoveMailTool`). Für nicht verschobene Zeilen mit `set_importance`
   *(Builder-Check, Entscheidung Claude)*:
   - `low` → Triage direkt gesetzt (`importance = low`, `needs_reply = false`,
     `triage_reason = "Regel: <name>"`), kein LLM-Aufruf.
   - `high` / `normal` → `rule_importance` gesetzt; die LLM-Einstufung läuft weiter und
     entscheidet `needs_reply`, ihre Wichtigkeit wird aber durch `rule_importance` überschrieben.
     So bleibt "Mails vom Chef → hoch" erinnerungsfähig.
5. Pro getroffener Mail ein `mail_rule_log`-Eintrag; `rules_checked_at` setzen (auch bei
   keinem Treffer).
6. Fehler bei einer Mail (z.B. IMAP, `MailPolicyException`): loggen, `rules_checked_at`
   **nicht** setzen → nächster Tick versucht es erneut. Fehler zählen in
   `MailAssistantResult.Errors`. Obergrenze Versuche: nach 3 fehlgeschlagenen Ticks wird die
   Mail als geprüft markiert (Builder: Zähler-Spalte oder in-memory, siehe unten).

### Tools (registriert nur bei `MailOptions.Enabled`)

- `list_mail_rules` — alle Regeln mit ID, Bedingungen, Aktionen, aktiv/inaktiv; optional
  `include_log` mit den letzten N Protokolleinträgen (für "warum liegt die Mail in X?").
- `create_mail_rule` — Felder wie oben + `apply_to_existing` (bool, Default false).
  Validiert: mind. eine Bedingung, mind. eine Aktion, Papierkorb als Ziel verboten,
  `account_id` gehört dem Nutzer. Ohne `priority` → ans Ende.
- `update_mail_rule` — `rule_id` + zu ändernde Felder (inkl. `enabled`,
  `apply_to_existing`).
- `delete_mail_rule` — `rule_id`. Bereits verschobene Mails bleiben, wo sie sind.

`apply_to_existing`: führt **nur diese Regel** sofort über alle Posteingangs-Zeilen im
Spiegel aus (Lookback `MailOptions.LookbackDays`, Default 14 Tage) und gibt Anzahl + Beispiele
zurück. Ältere Mails erreicht sie nicht — dafür bleibt `search_mail` + `move_mail`.

### Absicherung gegen untergeschobene Regeln (entschieden: Variante A)

Grundsatz: Der Agent legt Regeln **direkt** an, ändert und löscht sie direkt und fasst danach
zusammen, was er getan hat — Fehler sind per Protokoll auffindbar.

Ausnahme, im Code erzwungen: Hat der Agent **im selben Zug Mailinhalte gesehen**, wird jede
Regeländerung (create/update/delete, inkl. `apply_to_existing`) nur als **Vorschlag**
gespeichert. Grund: Eine präparierte Mail könnte per Prompt-Injection eine Regel anlegen
lassen, die z.B. Sicherheitsmails still wegsortiert.

- `ChatTurnContext` bekommt ein Flag `MailContentSeen`, gesetzt von allen Tools, die
  Mailtext/Snippets/Betreffe liefern (`read_mail`, `search_mail`, `list_unanswered_mails`).
- Ohne User-Nachricht im Zug (`UserMessageAt == null`, z.B. autonomer Agent) → ebenfalls
  nur Vorschlag.
- Vorschlag = Regel mit `status = pending` (bei create) bzw. gespeicherte Änderung (bei
  update/delete; Speicherform dem Builder überlassen). Tool-Antwort sagt dem Agenten:
  "Dem User die Regel nennen und um Freigabe bitten."
- Neues Tool `confirm_mail_rule_proposal(proposal_id)`: führt aus, **nur wenn**
  `UserMessageAt > proposal.created_at` (gleiches Muster wie `ExecuteMailDeletionTool`).
  Vorschläge verfallen nach 24 h.
- Pending-Regeln werden im Takt nie ausgeführt; `list_mail_rules` zeigt sie gesondert.

### System-Prompt (Fortsetzung)

Die Mail-Hinweise im Agent-Prompt um einen Satz ergänzen: Für dauerhafte Sortierwünsche
Regeln anlegen statt auf externe Clients zu verweisen; vor einer Regel mit
`apply_to_existing` nachfragen, ob der Bestand mit aufgeräumt werden soll.

## Review Focus

1. Regel `from_domain = linkedin.com` → Mail von `x@e.linkedin.com` landet in "LinkedIn",
   Ordner wird angelegt, Protokolleintrag vorhanden, keine LLM-Einstufung dafür.
2. Zwei passende Regeln mit unterschiedlichem Zielordner → nur die mit kleinerer Priorität
   verschiebt.
3. Neue Regel ohne `apply_to_existing` → bereits gespiegelte Mails bleiben unangetastet.
4. `move_to_folder = trash` (oder echter Papierkorb-Name) → Tool lehnt ab.
5. Mail wurde zwischen Abgleich und Regel verschoben (UID passt nicht mehr) → kein falsches
   Verschieben, Fehler geloggt, nächster Tick ok.
6. Nutzer A sieht/ändert keine Regeln von Nutzer B.
7. Rule-sortierte Mail per `move_mail` zurück in den Posteingang → nächster Tick lässt sie dort.
8. Neues Konto hinzugefügt → 14 Tage Bestand werden nicht umsortiert.
9. `read_mail` im Zug, danach `create_mail_rule` → nur Vorschlag; `confirm_mail_rule_proposal`
   im selben Zug scheitert, im nächsten Zug klappt es.
10. Regel `set_importance = high` → Mail bleibt erinnerungsfähig (`needs_reply` vom LLM).

## Dem Builder überlassen

- Genaue Klassen-/Dateiaufteilung unter `src/Backend/Features/Mail/Rules/`.
- EF-Entity vs. Raw-SQL (dem bestehenden `MailRepository`-Stil folgen).
- Umsetzung der Fehler-Obergrenze (Zähler-Spalte bevorzugt).
- Format der Tool-Antworten (bestehendes `{ ok, error }`-Muster von `MailToolBase`).
