import { jidNormalizedUser } from "@whiskeysockets/baileys";
import Database from "better-sqlite3";
import fs from "node:fs";
import path from "node:path";

/** Eine im Sidecar gespeicherte WhatsApp-Nachricht. */
export interface BufferedMessage {
  seq: number;
  sessionId: string;
  msgId: string;
  chatId: string;
  chatName: string | null;
  sender: string | null;
  senderName: string | null;
  text: string;
  ts: number;
  fromMe: boolean;
  /** Enthält ein Foto, das sich über `getPhoto` abrufen lässt. */
  photo: boolean;
}

/** Ein gespeichertes Foto: nur der Verweis, das Bild selbst liegt bei WhatsApp. */
export interface StoredPhoto {
  chatId: string;
  msgId: string;
  sender: string | null;
  fromMe: boolean;
  /** Kodierte `ImageMessage`. */
  image: Buffer;
}

/** Was der Baileys-Manager beim Empfang einliefert. */
export interface IncomingMessage {
  sessionId: string;
  msgId: string;
  chatId: string;
  chatName?: string | null;
  sender?: string | null;
  senderName?: string | null;
  text: string;
  ts: number;
  fromMe: boolean;
  /**
   * Nur für die Suche speichern, nicht an den Agenten-Poll (`getSince`) liefern — z.B. Verlauf
   * vom Pairing. Sonst würde der Agent alte Nachrichten als neue Terminanfragen behandeln.
   */
  searchOnly?: boolean;
  /** Kodierte `ImageMessage`, wenn die Nachricht ein Foto ist. */
  image?: Uint8Array;
}

export interface SearchOptions {
  /** Freigegebene Chats; jede Gruppe enthält alle JIDs desselben Chats (Nummer + LID). */
  chats: string[][];
  /** Treffer, wenn mindestens ein Begriff vorkommt. Leer = alle Nachrichten. */
  terms?: string[];
  /** Nur Chats, deren Name (oder JID) diesen Text enthält. */
  chat?: string;
  /** Nur Nachrichten mit Foto. */
  photosOnly?: boolean;
  /** Zeitraum in Unix-ms, `from` inklusiv, `to` exklusiv. */
  from?: number;
  to?: number;
  limit: number;
}

export interface SearchResult {
  /** Neueste zuerst. */
  messages: BufferedMessage[];
  /** Es gäbe mehr Treffer als `limit`. */
  truncated: boolean;
  /** Namen der durchsuchten Chats (nach dem `chat`-Filter). */
  chats: string[];
  /** Zeitpunkt der ältesten gespeicherten Nachricht dieser Chats. */
  oldestTs: number | null;
}

interface MessageRow {
  seq: number;
  session_id: string;
  msg_id: string;
  chat_id: string;
  chat_name: string | null;
  sender: string | null;
  sender_name: string | null;
  text: string;
  ts: number;
  from_me: number;
  photo: number;
}

export const DEFAULT_MAX_ROWS = 50_000;
export const DEFAULT_RETENTION_DAYS = 90;

/**
 * SQLite-Speicher mit global monotoner `seq` als Cursor. Das .NET-Backend pollt
 * `getSince(sessionId, cursor)` im 20-min-Tick — analog zu Matrix-Sync-Token /
 * IMAP-UID. Zugleich Datenbasis der Chat-Suche (`search`); begrenzt durch Retention
 * nach Zeit + Zeilenkappung.
 */
export class MessageBuffer {
  private db: Database.Database;
  private maxRows: number;
  private retentionMs: number;

  constructor(dataDir: string, opts?: { maxRows?: number; retentionDays?: number }) {
    fs.mkdirSync(dataDir, { recursive: true });
    this.db = new Database(path.join(dataDir, "buffer.db"));
    this.db.pragma("journal_mode = WAL");
    this.db.exec(`
      CREATE TABLE IF NOT EXISTS messages (
        seq         INTEGER PRIMARY KEY AUTOINCREMENT,
        session_id  TEXT NOT NULL,
        msg_id      TEXT NOT NULL,
        chat_id     TEXT NOT NULL,
        chat_name   TEXT,
        sender      TEXT,
        sender_name TEXT,
        text        TEXT NOT NULL,
        ts          INTEGER NOT NULL,
        from_me     INTEGER NOT NULL DEFAULT 0,
        search_only INTEGER NOT NULL DEFAULT 0,
        image       BLOB
      );
      CREATE INDEX IF NOT EXISTS idx_messages_session_seq ON messages(session_id, seq);
      CREATE TABLE IF NOT EXISTS chats (
        session_id  TEXT NOT NULL,
        chat_id     TEXT NOT NULL,
        name        TEXT NOT NULL,
        PRIMARY KEY (session_id, chat_id)
      );
    `);
    // Bestehende Datenbanken kennen die Spalten noch nicht.
    const columns = this.db.pragma("table_info(messages)") as Array<{ name: string }>;
    if (!columns.some((c) => c.name === "search_only")) {
      this.db.exec(`ALTER TABLE messages ADD COLUMN search_only INTEGER NOT NULL DEFAULT 0`);
    }
    if (!columns.some((c) => c.name === "image")) {
      this.db.exec(`ALTER TABLE messages ADD COLUMN image BLOB`);
    }
    this.db.exec(`
      CREATE INDEX IF NOT EXISTS idx_messages_ts ON messages(ts);
      CREATE INDEX IF NOT EXISTS idx_messages_session_chat_ts ON messages(session_id, chat_id, ts);
      CREATE INDEX IF NOT EXISTS idx_messages_session_msg ON messages(session_id, msg_id);
    `);
    this.maxRows = opts?.maxRows ?? DEFAULT_MAX_ROWS;
    this.retentionMs = (opts?.retentionDays ?? DEFAULT_RETENTION_DAYS) * 24 * 60 * 60 * 1000;
  }

  insert(m: IncomingMessage): void {
    this.insertMany([m]);
  }

  insertMany(messages: IncomingMessage[]): void {
    if (messages.length === 0) return;
    this.db.transaction(() => {
      for (const m of messages) this.insertOne(m);
      this.trim();
    })();
  }

  private insertOne(m: IncomingMessage): void {
    if (m.msgId) {
      // WhatsApp liefert Nachrichten mehrfach (Verlauf, Nachlieferung, live) — nur einmal speichern.
      const existing = this.db
        .prepare(
          `SELECT seq, search_only FROM messages WHERE session_id = ? AND msg_id = ? AND chat_id = ?`,
        )
        .get(m.sessionId, m.msgId, m.chatId) as { seq: number; search_only: number } | undefined;
      if (existing) {
        if (m.image) {
          this.db.prepare(`UPDATE messages SET image = ? WHERE seq = ? AND image IS NULL`).run(m.image, existing.seq);
        }
        if (m.searchOnly || existing.search_only === 0) return;
        // Kommt sie doch noch live, braucht der Agent-Poll eine frische seq.
        this.db.prepare(`DELETE FROM messages WHERE seq = ?`).run(existing.seq);
      }
    }
    this.db
      .prepare(
        `INSERT INTO messages
           (session_id, msg_id, chat_id, chat_name, sender, sender_name, text, ts, from_me, search_only, image)
         VALUES
           (@sessionId, @msgId, @chatId, @chatName, @sender, @senderName, @text, @ts, @fromMe, @searchOnly, @image)`,
      )
      .run({
        sessionId: m.sessionId,
        msgId: m.msgId,
        chatId: m.chatId,
        chatName: m.chatName ?? null,
        sender: m.sender ?? null,
        senderName: m.senderName ?? null,
        text: m.text,
        ts: m.ts,
        fromMe: m.fromMe ? 1 : 0,
        searchOnly: m.searchOnly ? 1 : 0,
        image: m.image ?? null,
      });
  }

  /** Nachrichten mit seq > since, aufsteigend, gedeckelt. Cursor = letzte gelieferte seq. */
  getSince(
    sessionId: string,
    since: number,
    limit: number,
  ): { messages: BufferedMessage[]; cursor: number } {
    const rows = this.db
      .prepare(
        `SELECT seq, session_id, msg_id, chat_id, chat_name, sender, sender_name, text, ts, from_me,
                image IS NOT NULL AS photo
           FROM messages
          WHERE session_id = ? AND seq > ? AND search_only = 0
          ORDER BY seq ASC
          LIMIT ?`,
      )
      .all(sessionId, since, limit) as MessageRow[];

    const messages = rows.map(mapRow);
    const cursor = messages.length > 0 ? messages[messages.length - 1].seq : since;
    return { messages, cursor };
  }

  /** Aktueller Höchst-Cursor einer Session (für Initial-Sync-Baseline). */
  maxSeq(sessionId: string): number {
    const row = this.db
      .prepare(`SELECT MAX(seq) AS m FROM messages WHERE session_id = ?`)
      .get(sessionId) as { m: number | null } | undefined;
    return row?.m ?? 0;
  }

  upsertChat(sessionId: string, chatId: string, name: string): void {
    this.db
      .prepare(
        `INSERT INTO chats (session_id, chat_id, name) VALUES (?, ?, ?)
         ON CONFLICT(session_id, chat_id) DO UPDATE SET name = excluded.name`,
      )
      .run(sessionId, chatId, name);
  }

  listChats(sessionId: string): Array<{ chatId: string; name: string }> {
    const rows = this.db
      .prepare(`SELECT chat_id AS chatId, name FROM chats WHERE session_id = ?`)
      .all(sessionId) as Array<{ chatId: string; name: string }>;
    return rows;
  }

  /** Alle Chats, aus denen Nachrichten gespeichert sind. */
  storedChatIds(sessionId: string): string[] {
    return this.db
      .prepare(`SELECT DISTINCT chat_id FROM messages WHERE session_id = ?`)
      .pluck()
      .all(sessionId) as string[];
  }

  /** Durchsucht die gespeicherten Nachrichten — ausschließlich in den übergebenen Chats. */
  search(sessionId: string, opts: SearchOptions): SearchResult {
    // Ohne neue Nachrichten liefe die Retention sonst nie.
    this.trim();

    const names = new Map<string, string>(); // gespeicherte chat_id -> Anzeigename
    const stored = this.db
      .prepare(`SELECT chat_id AS chatId, MAX(chat_name) AS name FROM messages WHERE session_id = ? GROUP BY chat_id`)
      .all(sessionId) as Array<{ chatId: string; name: string | null }>;
    const known = new Map(this.listChats(sessionId).map((c) => [normalizeJid(c.chatId), c.name]));

    const chatFilter = opts.chat ? fold(opts.chat) : "";
    const chatNames: string[] = [];
    const chatIds: string[] = [];
    for (const group of opts.chats) {
      const ids = new Set(group.map(normalizeJid));
      const storedIds = stored.filter((c) => ids.has(normalizeJid(c.chatId)));
      const candidates = [
        ...[...ids].map((id) => known.get(id)),
        ...storedIds.map((c) => c.name),
      ].filter((n): n is string => !!n);
      // Als Name taugt nur, was keine JID ist (Baileys kennt den Namen oft erst später).
      const name = candidates.find((n) => !n.includes("@")) ?? group[0];
      if (chatFilter && ![...candidates, ...ids].some((n) => fold(n).includes(chatFilter))) continue;
      chatNames.push(name);
      for (const c of storedIds) {
        chatIds.push(c.chatId);
        names.set(c.chatId, name);
      }
    }
    if (chatIds.length === 0) return { messages: [], truncated: false, chats: chatNames, oldestTs: null };

    const inChats = `session_id = ? AND chat_id IN (${chatIds.map(() => "?").join(",")})`;
    const { oldest } = this.db
      .prepare(`SELECT MIN(ts) AS oldest FROM messages WHERE ${inChats}`)
      .get(sessionId, ...chatIds) as { oldest: number | null };

    // Vergleich in JS statt per LIKE: SQLite kennt Groß/Klein nur für ASCII (Ä ≠ ä).
    const terms = (opts.terms ?? []).map(fold).filter((t) => t !== "");
    const rows = this.db
      .prepare(
        `SELECT seq, session_id, msg_id, chat_id, chat_name, sender, sender_name, text, ts, from_me,
                image IS NOT NULL AS photo
           FROM messages
          WHERE ${inChats} AND ts >= ? AND ts < ?${opts.photosOnly ? " AND image IS NOT NULL" : ""}
          ORDER BY ts DESC, seq DESC`,
      )
      .iterate(
        sessionId,
        ...chatIds,
        opts.from ?? 0,
        opts.to ?? Number.MAX_SAFE_INTEGER,
      ) as IterableIterator<MessageRow>;

    const messages: BufferedMessage[] = [];
    let truncated = false;
    for (const row of rows) {
      if (terms.length > 0) {
        const text = fold(row.text);
        if (!terms.some((t) => text.includes(t))) continue;
      }
      if (messages.length === opts.limit) {
        truncated = true;
        break;
      }
      messages.push({ ...mapRow(row), chatName: names.get(row.chat_id) ?? row.chat_name });
    }
    return { messages, truncated, chats: chatNames, oldestTs: oldest };
  }

  getPhoto(sessionId: string, seq: number): StoredPhoto | null {
    this.trim();
    const row = this.db
      .prepare(
        `SELECT chat_id AS chatId, msg_id AS msgId, sender, from_me AS fromMe, image
           FROM messages WHERE session_id = ? AND seq = ? AND image IS NOT NULL`,
      )
      .get(sessionId, seq) as (Omit<StoredPhoto, "fromMe"> & { fromMe: number }) | undefined;
    return row ? { ...row, fromMe: row.fromMe !== 0 } : null;
  }

  /** Löscht alles, was zu einer Session gespeichert ist. */
  deleteSession(sessionId: string): void {
    this.db.transaction(() => {
      this.db.prepare(`DELETE FROM messages WHERE session_id = ?`).run(sessionId);
      this.db.prepare(`DELETE FROM chats WHERE session_id = ?`).run(sessionId);
    })();
  }

  close(): void {
    this.db.close();
  }

  private trim(): void {
    const cutoff = Date.now() - this.retentionMs;
    this.db.prepare(`DELETE FROM messages WHERE ts < ?`).run(cutoff);
    // Nur die neuesten maxRows behalten — nach Zeit, nicht nach seq: nachgeladener Verlauf
    // hat hohe seqs, soll aber keine neueren Nachrichten verdrängen.
    this.db
      .prepare(
        `DELETE FROM messages
          WHERE seq IN (SELECT seq FROM messages ORDER BY ts DESC, seq DESC LIMIT -1 OFFSET ?)`,
      )
      .run(this.maxRows);
  }
}

/** Vergleichsform: Kleinschreibung, ohne Akzente/Umlautpunkte, ß = ss. */
function fold(s: string): string {
  return s.normalize("NFKD").replace(/\p{M}/gu, "").toLowerCase().replace(/ß/g, "ss").trim();
}

function normalizeJid(jid: string): string {
  return jidNormalizedUser(jid) || jid;
}

function mapRow(r: MessageRow): BufferedMessage {
  return {
    seq: r.seq,
    sessionId: r.session_id,
    msgId: r.msg_id,
    chatId: r.chat_id,
    chatName: r.chat_name,
    sender: r.sender,
    senderName: r.sender_name,
    text: r.text,
    ts: r.ts,
    fromMe: r.from_me !== 0,
    photo: r.photo !== 0,
  };
}
