-- Hinweis: Diese Migration trug kurzzeitig die Nummer 0017 (Kollision mit 0017_security_hardening).
-- Deshalb IF NOT EXISTS: auf einer DB, die sie schon unter 0017 angewendet hat, läuft sie folgenlos durch.
-- Mail-Assistent (Phase 1): Spiegel der jüngsten Mails (Posteingang + Gesendet) je IMAP-Account
-- als Grundlage für Triage ("wichtig? braucht Antwort?") und proaktive Hinweise auf
-- unbeantwortete Mails. Der Spiegel hält nur Metadaten + Snippet, nie den vollen Body.
CREATE TABLE IF NOT EXISTS mail_messages (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    user_id         TEXT    NOT NULL,
    account_id      INTEGER NOT NULL,
    folder          TEXT    NOT NULL,
    uid_validity    INTEGER NOT NULL,
    uid             INTEGER NOT NULL,
    direction       TEXT    NOT NULL,              -- 'in' (Posteingang) | 'out' (Gesendet)
    message_id      TEXT,                          -- RFC-Message-ID ohne <>
    in_reply_to     TEXT,
    references_json TEXT    NOT NULL DEFAULT '[]',
    from_address    TEXT    NOT NULL DEFAULT '',
    from_name       TEXT    NOT NULL DEFAULT '',
    to_addresses    TEXT    NOT NULL DEFAULT '',
    subject         TEXT    NOT NULL DEFAULT '',
    snippet         TEXT    NOT NULL DEFAULT '',
    received_at     TEXT    NOT NULL,
    seen            INTEGER NOT NULL DEFAULT 0,
    answered        INTEGER NOT NULL DEFAULT 0,    -- IMAP-Flag \Answered
    automated       INTEGER NOT NULL DEFAULT 0,    -- Newsletter/No-Reply laut Headern
    triaged_at      TEXT,                          -- NULL = noch nicht eingestuft
    importance      TEXT,                          -- high | normal | low
    needs_reply     INTEGER NOT NULL DEFAULT 0,
    triage_reason   TEXT,
    replied_at      TEXT,                          -- Antwort erkannt (Flag oder Mail in Gesendet)
    nudged_at       TEXT,                          -- Hinweis wurde verschickt
    dismissed_at    TEXT,                          -- User: "brauche ich nicht beantworten"
    created_at      TEXT    NOT NULL,
    UNIQUE(user_id, account_id, folder, uid_validity, uid)
);

CREATE INDEX IF NOT EXISTS ix_mail_messages_open ON mail_messages(user_id, direction, needs_reply, replied_at);
CREATE INDEX IF NOT EXISTS ix_mail_messages_msgid ON mail_messages(user_id, message_id);

-- Lösch-Freigaben: Der Agent darf nie in einem Zug löschen. Er legt einen Antrag an;
-- ausgeführt wird erst, wenn der User danach eine neue Chat-Nachricht geschickt hat.
CREATE TABLE IF NOT EXISTS mail_deletion_requests (
    id          INTEGER PRIMARY KEY AUTOINCREMENT,
    user_id     TEXT    NOT NULL,
    items_json  TEXT    NOT NULL,                  -- [{accountId, folder, uid, subject, from}]
    reason      TEXT    NOT NULL DEFAULT '',
    status      TEXT    NOT NULL DEFAULT 'pending', -- pending | executed
    created_at  TEXT    NOT NULL,
    executed_at TEXT
);

-- Papierkorb-Protokoll: merkt sich den Ursprungsordner, damit eine Mail gezielt
-- wiederhergestellt werden kann.
CREATE TABLE IF NOT EXISTS mail_trash_log (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    user_id         TEXT    NOT NULL,
    account_id      INTEGER NOT NULL,
    message_id      TEXT,
    subject         TEXT    NOT NULL DEFAULT '',
    from_address    TEXT    NOT NULL DEFAULT '',
    original_folder TEXT    NOT NULL,
    trashed_at      TEXT    NOT NULL,
    restored_at     TEXT
);

CREATE INDEX IF NOT EXISTS ix_mail_trash_log_msgid ON mail_trash_log(user_id, account_id, message_id);
