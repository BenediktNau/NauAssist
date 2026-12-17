-- Letzte handgeschriebene SQL-Migration. Sie bringt bestehende SQLite-Datenbanken auf genau den
-- Stand, den die erste EF-Core-Migration ("Baseline") beschreibt. Ab hier übernimmt EF Core
-- (Features/Infrastructure/Persistence/EfMigrations). Neue Schema-Änderungen NICHT mehr hier ablegen.

-- source_cursors: account_id war Teil des Primärschlüssels, aber nullable. Neu: NOT NULL, 0 = ohne Account.
CREATE TABLE source_cursors_new (
    user_id     TEXT    NOT NULL,
    source      TEXT    NOT NULL,
    account_id  INTEGER NOT NULL,
    cursor      TEXT    NOT NULL,
    updated_at  TEXT    NOT NULL,
    PRIMARY KEY (user_id, source, account_id)
);
INSERT OR REPLACE INTO source_cursors_new(user_id, source, account_id, cursor, updated_at)
    SELECT user_id, source, COALESCE(account_id, 0), cursor, updated_at FROM source_cursors;
DROP TABLE source_cursors;
ALTER TABLE source_cursors_new RENAME TO source_cursors;

-- Eindeutigkeit lag bisher in namenlosen Tabellen-Constraints; EF kennt sie als benannte Indizes.
CREATE UNIQUE INDEX IF NOT EXISTS ux_web_push_endpoint ON web_push_subscriptions(endpoint);
CREATE UNIQUE INDEX IF NOT EXISTS ux_mail_messages_key
    ON mail_messages(user_id, account_id, folder, uid_validity, uid);

-- Index auf den Fremdschlüssel audit_log -> messages (EF legt ihn für Beziehungen an).
CREATE INDEX IF NOT EXISTS ix_audit_log_message ON audit_log(triggering_message_id);

-- Leere Zeichenketten in optionalen Zeitstempeln sind ab jetzt NULL.
UPDATE web_push_subscriptions SET last_used = NULL WHERE last_used = '';
UPDATE suggestions SET responded_at = NULL WHERE responded_at = '';
UPDATE watch_jobs SET last_checked_at = NULL WHERE last_checked_at = '';
UPDATE users SET last_seen_at = NULL WHERE last_seen_at = '';
