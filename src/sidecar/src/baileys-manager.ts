import makeWASocket, {
  DisconnectReason,
  fetchLatestBaileysVersion,
  jidNormalizedUser,
  normalizeMessageContent,
  useMultiFileAuthState,
  type WAMessage,
} from "@whiskeysockets/baileys";
import { randomUUID } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import QRCode from "qrcode";
import type { Logger } from "pino";
import type { IncomingMessage, MessageBuffer, SearchOptions, SearchResult } from "./buffer.js";

export type SessionState = "pairing" | "connected" | "loggedOut" | "disconnected";

type Socket = ReturnType<typeof makeWASocket>;

interface Session {
  id: string;
  sock?: Socket;
  /** Nummer↔LID-Zuordnung; bleibt nach einem Logout für die Suche verfügbar (sock ist dann weg). */
  lidMapping?: Socket["signalRepository"]["lidMapping"];
  state: SessionState;
  qr?: string; // Data-URL (PNG)
  phone?: string;
  chats: Map<string, string>; // chatId (JID) -> Anzeigename
  starting: boolean;
}

const RECONNECT_DELAY_MS = 2000;

/**
 * Session-IDs landen als Verzeichnisname unter <dataDir>/sessions — nur ein harmloses
 * Alphabet zulassen, damit `../` & Co. nie außerhalb davon lesen/schreiben/löschen können.
 */
const SESSION_ID_PATTERN = /^[A-Za-z0-9_-]{1,64}$/;

export function isValidSessionId(id: unknown): id is string {
  return typeof id === "string" && SESSION_ID_PATTERN.test(id);
}

/**
 * Verwaltet pro `sessionId` eine persistente WhatsApp-Web-Verbindung (Baileys).
 * Auth-State liegt je Session unter <dataDir>/sessions/<id> und überlebt Restarts.
 * Text-Nachrichten landen im MessageBuffer: live empfangene für den Agenten-Poll und die
 * Suche, Verlauf und Nachlieferungen nur für die Suche.
 */
export class BaileysManager {
  private sessions = new Map<string, Session>();

  constructor(
    private dataDir: string,
    private buffer: MessageBuffer,
    private logger: Logger,
  ) {}

  private sessionsDir(): string {
    return path.join(this.dataDir, "sessions");
  }

  private authDir(id: string): string {
    // Zweite Verteidigungslinie hinter der Validierung im HTTP-Layer.
    if (!isValidSessionId(id)) {
      throw new Error("invalid session id");
    }
    return path.join(this.sessionsDir(), id);
  }

  /** Beim Start: alle vorhandenen Session-Verzeichnisse reconnecten. */
  async restoreAll(): Promise<void> {
    const dir = this.sessionsDir();
    if (!fs.existsSync(dir)) return;
    for (const id of fs.readdirSync(dir)) {
      if (!isValidSessionId(id)) continue;
      if (!fs.statSync(path.join(dir, id)).isDirectory()) continue;
      this.logger.info({ id }, "restoring session");
      try {
        await this.startSession(id);
      } catch (e) {
        this.logger.error({ id, err: e }, "restore failed");
      }
    }
  }

  async createSession(id?: string): Promise<{ sessionId: string; state: SessionState }> {
    const sessionId = id ?? randomUUID();
    const existing = this.sessions.get(sessionId);
    if (existing) {
      return { sessionId, state: existing.state };
    }
    await this.startSession(sessionId);
    return { sessionId, state: this.sessions.get(sessionId)!.state };
  }

  private async startSession(id: string): Promise<void> {
    let session = this.sessions.get(id);
    if (!session) {
      session = { id, state: "disconnected", chats: new Map(), starting: false };
      this.sessions.set(id, session);
    }
    for (const c of this.buffer.listChats(id)) {
      if (!session.chats.has(c.chatId)) session.chats.set(c.chatId, c.name);
    }
    if (session.starting) return;
    session.starting = true;

    fs.mkdirSync(this.authDir(id), { recursive: true });
    const { state, saveCreds } = await useMultiFileAuthState(this.authDir(id));
    const { version } = await fetchLatestBaileysVersion();

    const sock = makeWASocket({
      version,
      auth: state,
      printQRInTerminal: false,
      logger: this.logger.child({ session: id }) as never,
      browser: ["NauAssist", "Chrome", "1.0.0"],
      syncFullHistory: false,
      markOnlineOnConnect: false,
    });
    session.sock = sock;
    session.lidMapping = sock.signalRepository?.lidMapping;
    session.starting = false;

    sock.ev.on("creds.update", saveCreds);

    sock.ev.on("connection.update", async (update) => {
      const { connection, lastDisconnect, qr } = update;
      const s = this.sessions.get(id);
      if (!s) return;

      if (qr) {
        s.state = "pairing";
        try {
          s.qr = await QRCode.toDataURL(qr);
        } catch (e) {
          this.logger.warn({ id, err: e }, "qr encode failed");
        }
      }

      if (connection === "open") {
        s.state = "connected";
        s.qr = undefined;
        s.phone = sock.user?.id;
        this.logger.info({ id, phone: s.phone }, "session connected");
        void this.refreshGroups(id);
      } else if (connection === "close") {
        const code = (lastDisconnect?.error as { output?: { statusCode?: number } } | undefined)
          ?.output?.statusCode;
        if (code === DisconnectReason.loggedOut) {
          s.state = "loggedOut";
          s.sock = undefined;
          this.logger.warn({ id }, "logged out — QR re-pairing required");
        } else {
          s.state = "disconnected";
          this.logger.info({ id, code }, "connection closed, reconnecting");
          setTimeout(() => {
            this.startSession(id).catch((e) =>
              this.logger.error({ id, err: e }, "reconnect failed"),
            );
          }, RECONNECT_DELAY_MS);
        }
      }
    });

    // Chat-Namen aus diversen Quellen sammeln (für die Allowlist-Auswahl im UI).
    const rememberChats = (chats: Array<{ id?: string | null; name?: string | null }>) => {
      const s = this.sessions.get(id);
      if (!s) return;
      for (const c of chats) {
        if (c.id) {
          const name = c.name ?? s.chats.get(c.id) ?? c.id;
          s.chats.set(c.id, name);
          this.buffer.upsertChat(id, c.id, name);
        }
      }
    };
    sock.ev.on("chats.upsert", rememberChats as never);
    // Verlauf, den das Handy nach dem Pairing schickt: Chat-Namen + Nachrichten für die Suche.
    sock.ev.on("messaging-history.set", ({ chats, messages }) => {
      rememberChats(chats ?? []);
      const s = this.sessions.get(id);
      if (!s) return;
      const history = (messages ?? [])
        .map((m) => toIncoming(id, m, s.chats, true))
        .filter((m): m is IncomingMessage => m !== null);
      this.buffer.insertMany(history);
      this.logger.info({ id, count: history.length }, "history stored for search");
    });
    sock.ev.on("contacts.upsert", ((contacts: Array<{ id?: string | null; name?: string | null; notify?: string | null }>) => {
      const s = this.sessions.get(id);
      if (!s) return;
      for (const c of contacts) {
        if (c.id) {
          const name = c.name ?? c.notify ?? c.id;
          s.chats.set(c.id, name);
          this.buffer.upsertChat(id, c.id, name);
        }
      }
    }) as never);

    sock.ev.on("messages.upsert", (payload) => {
      const s = this.sessions.get(id);
      if (!s) return;
      // "append" = nachgelieferte Nachrichten (z.B. vom Handy gesendet, Sidecar offline).
      const live = payload.type === "notify";

      for (const m of payload.messages) {
        const chatId = m.key.remoteJid ?? "";
        // pushName direkter 1:1-Chats als Anzeigename merken (bei eigenen Nachrichten wäre es der eigene).
        if (live && m.pushName && !m.key.fromMe && chatId.endsWith("@s.whatsapp.net")) {
          s.chats.set(chatId, m.pushName);
          this.buffer.upsertChat(id, chatId, m.pushName);
        }

        const incoming = toIncoming(id, m, s.chats, !live);
        if (incoming) this.buffer.insert(incoming);
      }
    });
  }

  /**
   * Durchsucht die gespeicherten Nachrichten der freigegebenen Chats. Geht auch ohne
   * bestehende WhatsApp-Verbindung. `null` = Session unbekannt.
   */
  async search(
    id: string,
    chatIds: string[],
    opts: Omit<SearchOptions, "chats">,
  ): Promise<SearchResult | null> {
    const s = this.sessions.get(id);
    if (!s) return null;
    return this.buffer.search(id, { ...opts, chats: await this.groupAliases(s, chatIds) });
  }

  /**
   * WhatsApp führt denselben 1:1-Chat mal unter der Nummer, mal unter einer LID. Fasst beide
   * zusammen, soweit die Zuordnung lokal bekannt ist (keine Anfrage an WhatsApp).
   */
  private async groupAliases(s: Session, chatIds: string[]): Promise<string[][]> {
    const ids = [...new Set(chatIds.map((c) => jidNormalizedUser(c) || c))];
    const pnByLid = new Map<string, string>();
    try {
      const mapping = s.lidMapping;
      const pairs = [
        ...((await mapping?.getLIDsForPNs(
          ids.filter((c) => c.endsWith("@s.whatsapp.net")),
          { useUSync: false },
        )) ?? []),
        ...((await mapping?.getPNsForLIDs(ids.filter((c) => c.endsWith("@lid")))) ?? []),
      ];
      for (const { lid, pn } of pairs) pnByLid.set(jidNormalizedUser(lid), jidNormalizedUser(pn));
    } catch (e) {
      this.logger.warn({ id: s.id, err: e }, "LID lookup for search failed");
    }

    const groups = new Map<string, Set<string>>();
    const add = (key: string, jid: string) =>
      groups.set(key, (groups.get(key) ?? new Set<string>()).add(jid));
    for (const c of ids) add(pnByLid.get(c) ?? c, c);
    for (const [lid, pn] of pnByLid) add(pn, pn).get(pn)!.add(lid);
    return [...groups.values()].map((g) => [...g]);
  }

  getStatus(id: string): { state: SessionState; qr?: string; phone?: string } | null {
    const s = this.sessions.get(id);
    if (!s) return null;
    return { state: s.state, qr: s.qr, phone: s.phone };
  }

  /** Lädt alle teilnehmenden Gruppen aktiv (ohne auf Live-Events zu warten). */
  private async refreshGroups(id: string): Promise<void> {
    const s = this.sessions.get(id);
    if (!s?.sock || s.state !== "connected") return;
    try {
      const groups = await s.sock.groupFetchAllParticipating();
      for (const [jid, meta] of Object.entries(groups)) {
        const name = meta.subject || jid;
        s.chats.set(jid, name);
        this.buffer.upsertChat(id, jid, name);
      }
      this.logger.info({ id, count: Object.keys(groups).length }, "groups refreshed");
    } catch (e) {
      this.logger.warn({ id, err: e }, "group refresh failed");
    }
  }

  async listChats(id: string): Promise<Array<{ chatId: string; name: string }> | null> {
    const s = this.sessions.get(id);
    if (!s) return null;
    await this.refreshGroups(id);
    return [...s.chats.entries()]
      .filter(([chatId]) => chatId !== "status@broadcast")
      .map(([chatId, name]) => ({ chatId, name }));
  }

  async sendMessage(id: string, chatId: string, text: string): Promise<boolean> {
    const s = this.sessions.get(id);
    if (!s?.sock || s.state !== "connected") return false;
    await s.sock.sendMessage(chatId, { text });
    return true;
  }

  /** Validiert eine Telefonnummer per onWhatsApp und liefert kanonische JID + LID. */
  async resolveChat(
    id: string,
    phone: string,
  ): Promise<{ chatId: string; lid: string | null; exists: boolean } | null> {
    const s = this.sessions.get(id);
    if (!s?.sock || s.state !== "connected") return null;
    const digits = phone.replace(/\D/g, "");
    if (!digits) return { chatId: "", lid: null, exists: false };

    const res = await s.sock.onWhatsApp(digits);
    const hit = res?.[0];
    if (!hit?.exists) return { chatId: "", lid: null, exists: false };

    const chatId = hit.jid;
    // Baileys 7.0: onWhatsApp liefert kein `lid` mehr — die LID↔PN-Zuordnung lebt im
    // internen LIDMappingStore. Von dort holen (kann null sein, solange noch unbekannt).
    // Optional-Chaining schützt vor noch nicht initialisiertem signalRepository/lidMapping
    // (interne Struktur, kein stabiler Vertrag): kein synchroner Throw, sondern null.
    const lid =
      (await s.sock.signalRepository?.lidMapping
        ?.getLIDForPN(chatId)
        .catch((e) => {
          this.logger.warn({ id, chatId, err: e }, "LID lookup failed");
          return null;
        })) ?? null;
    // Sofort in der Auswahlliste sichtbar machen (Name = Nummer als Fallback).
    if (!s.chats.has(chatId)) {
      s.chats.set(chatId, digits);
      this.buffer.upsertChat(id, chatId, digits);
    }
    return { chatId, lid, exists: true };
  }

  async deleteSession(id: string): Promise<boolean> {
    const s = this.sessions.get(id);
    if (s?.sock) {
      try {
        await s.sock.logout();
      } catch {
        /* schon getrennt — egal */
      }
      try {
        s.sock.end(undefined);
      } catch {
        /* egal */
      }
    }
    this.sessions.delete(id);
    fs.rmSync(this.authDir(id), { recursive: true, force: true });
    this.buffer.deleteSession(id);
    return true;
  }
}

/** Text-Nachricht in die Puffer-Form bringen; `null`, wenn es nichts zu speichern gibt. */
export function toIncoming(
  sessionId: string,
  m: WAMessage,
  chatNames: ReadonlyMap<string, string>,
  searchOnly: boolean,
): IncomingMessage | null {
  const chatId = m.key.remoteJid ?? "";
  if (!chatId || chatId === "status@broadcast") return null;

  let text = m.message?.conversation || m.message?.extendedTextMessage?.text || "";
  if (!text) {
    // Selbstlöschende Nachrichten und Bildunterschriften: durchsuchbar, aber wie bisher
    // kein Signal für den autonomen Agenten.
    const content = normalizeMessageContent(m.message);
    text =
      content?.conversation ||
      content?.extendedTextMessage?.text ||
      content?.imageMessage?.caption ||
      content?.videoMessage?.caption ||
      content?.documentMessage?.caption ||
      "";
    searchOnly = true;
  }
  if (!text) return null;

  const fromMe = !!m.key.fromMe;
  // Für namenlose Chats merkt sich der Manager die JID als Platzhalter — das ist kein Name.
  const known = chatNames.get(chatId);
  const knownName = known?.includes("@") ? undefined : known;
  return {
    sessionId,
    msgId: m.key.id ?? "",
    chatId,
    chatName: knownName ?? (fromMe || chatId.endsWith("@g.us") ? null : m.pushName) ?? null,
    sender: m.key.participant ?? m.key.remoteJid ?? null,
    senderName: m.pushName ?? null,
    text,
    ts: toMillis(m.messageTimestamp),
    fromMe,
    searchOnly,
  };
}

function toMillis(ts: number | { toNumber?: () => number } | null | undefined): number {
  if (ts == null) return Date.now();
  if (typeof ts === "number") return ts * 1000;
  if (typeof ts.toNumber === "function") return ts.toNumber() * 1000;
  return Date.now();
}
