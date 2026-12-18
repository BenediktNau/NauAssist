-- Security-Härtung Multi-User:
--  * rules, Persona-Memory und Pushover-Zugangsdaten waren global → jetzt pro User.
--  * WhatsApp-Sidecar-Sessions bekommen einen Besitzer (Schutz vor Fremdzugriff per Session-ID).
-- Bestandsdaten bleiben für JEDEN bereits bekannten User sichtbar (bisher teilten sich alle
-- dieselben Werte) — ab hier entwickeln sie sich pro User getrennt.

-- ── rules: user_id ──────────────────────────────────────────────
ALTER TABLE rules ADD COLUMN user_id TEXT NOT NULL DEFAULT 'nauassist-default';

INSERT INTO rules(text, days_of_week, time_range_start, time_range_end, hardness, created_at, user_id)
SELECT r.text, r.days_of_week, r.time_range_start, r.time_range_end, r.hardness, r.created_at, u.id
FROM rules r
CROSS JOIN users u
WHERE u.id <> 'nauassist-default';

CREATE INDEX idx_rules_user_created ON rules(user_id, created_at);

-- ── Persona + Pushover: app_settings → user_settings ────────────
INSERT OR IGNORE INTO user_settings(user_id, key, value)
SELECT u.id, s.key, s.value
FROM app_settings s
CROSS JOIN users u
WHERE s.key IN ('agent.user_persona', 'push.pushover_token', 'push.pushover_user_key')
  AND s.value <> '';

DELETE FROM app_settings
WHERE key IN ('agent.user_persona', 'push.pushover_token', 'push.pushover_user_key');

-- ── WhatsApp-Sessions: Besitzer ─────────────────────────────────
CREATE TABLE whatsapp_sessions (
    session_id  TEXT PRIMARY KEY,
    user_id     TEXT NOT NULL,
    created_at  TEXT NOT NULL
);

CREATE INDEX idx_whatsapp_sessions_user ON whatsapp_sessions(user_id);

-- Bestehende Accounts: Session-ID aus den Credentials übernehmen.
INSERT OR IGNORE INTO whatsapp_sessions(session_id, user_id, created_at)
SELECT COALESCE(json_extract(credentials_json, '$.sessionId'), json_extract(credentials_json, '$.SessionId')),
       user_id,
       created_at
FROM source_accounts
WHERE kind = 'whatsapp'
  AND json_valid(credentials_json)
  AND COALESCE(json_extract(credentials_json, '$.sessionId'), json_extract(credentials_json, '$.SessionId')) IS NOT NULL;
