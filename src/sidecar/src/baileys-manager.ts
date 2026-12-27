import makeWASocket, {
  DisconnectReason,
  downloadMediaMessage,
  fetchLatestBaileysVersion,
  jidNormalizedUser,
  normalizeMessageContent,
  proto,
  useMultiFileAuthState,
  type WAMessage,
} from "@whiskeysockets/baileys";
import { randomUUID } from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import QRCode from "qrcode";
import type { Logger } from "pino";
import type { BufferedMessage, IncomingMessage, MessageBuffer, SearchOptions, SearchResult } from "./buffer.js";

export type SessionState = "pairing" | "connected" | "loggedOut" | "disconnected";

type Socket = ReturnType<typeof makeWASocket>;

interface Session {
  id: string;
  sock?: Socket;
  /** Nummer↔LID-Zuordnung; bleibt nach einem Logout für die Suche verfügbar (sock ist dann weg). */
  lidMapping?: Socket["signalRepository"]["lidMapping"];
  state: SessionState;
  qr?: string; // Data-URL (PNG)
  /** Code zum Eintippen in WhatsApp (statt QR) und die Nummer, für die er gilt. */
  pairing?: { code: string; phone: string };
  /** Gekoppelt, WhatsApp verlangt aber erst einen Neuaufbau der Verbindung. */
  linking?: boolean;
  phone?: string;
  chats: Map<string, string>; // chatId (JID) -> Anzeigename
  starting: boolean;
}

/** Größere Fotos nimmt kein Sprachmodell an. */
const MAX_PHOTO_BYTES = 3_700_000;
const PHOTO_TIMEOUT_MS = 45_000;

export type PhotoResult = { data: Buffer } | { error: "not_found" | "too_large" | "unavailable" };

const RECONNECT_DELAY_MS = 2000;
/** So lange auf eine kopplungsbereite Verbindung warten, bevor ein Code angefordert wird. */
const PAIRING_READY_MS = 20_000;

/** Welche Chats durchsucht werden dürfen. Ausnahmen gehen immer vor. */
export interface ChatScope {
  chatIds: string[];
  /** Zusätzlich alle Einzelchats (nicht Gruppen, Kanäle, Status). */
  allDirect?: boolean;
  excludeIds?: string[];
}

function isDirectChat(chatId: string): boolean {
  return /@(s\.whatsapp\.net|c\.us|lid)$/.test(chatId);
}

function normalizeChatId(chatId: string): string {
  return jidNormalizedUser(chatId) || chatId;
}

export type PairingResult =
  | { code: string; phone: string }
  | { error: "invalid_phone" | "not_found" | "already_connected" | "not_ready" | "refused" };

/**
 * Nummer im internationalen Format ohne „+“, wie WhatsApp sie erwartet. Eine führende 0 gilt als
 * deutsche Nummer. `null`, wenn es keine Telefonnummer sein kann.
 */
export function normalizePhone(input: string): string | null {
  const international = /^\s*(\+|00)/.test(input);
  let digits = input.replace(/\(0\)/, "").replace(/\D/g, "");
  if (international) digits = digits.replace(/^00/, "");
  else if (digits.startsWith("0")) digits = `49${digits.slice(1)}`;
  digits = digits.replace(/^490+/, "49");
  return /^[1-9]\d{7,14}$/.test(digits) ? digits : null;
}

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
    private createSocket: typeof makeWASocket = makeWASocket,
    private pairingReadyMs = PAIRING_READY_MS,
    private download: typeof downloadMediaMessage = downloadMediaMessage,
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

    const sock = this.createSocket({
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
      const { connection, lastDisconnect, qr, isNewLogin } = update;
      const s = this.sessions.get(id);
      if (!s) return;

      if (isNewLogin) {
        s.linking = true;
        s.qr = undefined;
        s.pairing = undefined;
      }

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
        s.linking = false;
        s.qr = undefined;
        s.pairing = undefined;
        s.phone = sock.user?.id;
        this.logger.info({ id, phone: s.phone }, "session connected");
        void this.refreshGroups(id);
      } else if (connection === "close") {
        // QR und Code gelten nur für die Verbindung, in der sie entstanden sind.
        s.qr = undefined;
        s.pairing = undefined;
        const code = (lastDisconnect?.error as { output?: { statusCode?: number } } | undefined)
          ?.output?.statusCode;
        if (code === DisconnectReason.loggedOut) {
          s.state = "loggedOut";
          s.linking = false;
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
    scope: ChatScope,
    opts: Omit<SearchOptions, "chats">,
  ): Promise<SearchResult | null> {
    const s = this.sessions.get(id);
    if (!s) return null;
    return this.buffer.search(id, { ...opts, chats: await this.chatsInScope(s, scope) });
  }

  /** Lädt ein gespeichertes Foto von WhatsApp — nur aus freigegebenen Chats. */
  async photo(id: string, scope: ChatScope, seq: number): Promise<PhotoResult> {
    const s = this.sessions.get(id);
    const stored = s && this.buffer.getPhoto(id, seq);
    if (!s || !stored) return { error: "not_found" };
    const chatId = normalizeChatId(stored.chatId);
    if (!(await this.chatsInScope(s, scope)).some((g) => g.includes(chatId))) return { error: "not_found" };

    const image = proto.Message.ImageMessage.decode(stored.image);
    if (Number(image.fileLength ?? 0) > MAX_PHOTO_BYTES) return { error: "too_large" };
    const message = {
      key: {
        remoteJid: stored.chatId,
        id: stored.msgId,
        fromMe: stored.fromMe,
        participant: stored.chatId.endsWith("@g.us") ? stored.sender : undefined,
      },
      message: { imageMessage: image },
    } as WAMessage;

    let timer: NodeJS.Timeout | undefined;
    try {
      const data = await Promise.race([
        this.download(message, "buffer", {}, {
          logger: this.logger as never,
          // Ältere Fotos hält WhatsApp nicht mehr vor: Dann muss das Handy sie noch einmal hochladen.
          reuploadRequest: async (m) => {
            if (!s.sock || s.state !== "connected") throw new Error("not connected");
            return s.sock.updateMediaMessage(m);
          },
        }),
        new Promise<never>((_, reject) => {
          timer = setTimeout(() => reject(new Error("timeout")), PHOTO_TIMEOUT_MS);
        }),
      ]);
      return data.length > MAX_PHOTO_BYTES ? { error: "too_large" } : { data };
    } catch (e) {
      this.logger.warn({ id, seq, err: (e as Error).message }, "photo download failed");
      return { error: "unavailable" };
    } finally {
      clearTimeout(timer);
    }
  }

  /** Freigegebene Chats, je mit allen Kennungen, ohne die ausgenommenen. */
  private async chatsInScope(s: Session, scope: ChatScope): Promise<string[][]> {
    const id = s.id;
    const direct = scope.allDirect ? this.buffer.storedChatIds(id).filter(isDirectChat) : [];
    const exclude = scope.excludeIds ?? [];
    const groups = await this.groupAliases(s, [...scope.chatIds, ...direct, ...exclude]);
    if (!groups.complete && exclude.length > 0) {
      // Lieber keine Treffer als welche aus einem Chat, der ausgenommen ist.
      throw new Error("LID mapping unavailable, exclusions cannot be applied");
    }
    const excluded = new Set(exclude.map(normalizeChatId));
    return groups.chats.filter((g) => !g.some((c) => excluded.has(c)));
  }

  /**
   * Neue Nachrichten samt allen Kennungen ihres Chats (Nummer + LID). `chatAliases` fehlt, wenn
   * die Zuordnung gerade nicht verfügbar ist.
   */
  async messagesSince(
    id: string,
    since: number,
    limit: number,
  ): Promise<{ messages: Array<BufferedMessage & { chatAliases?: string[] }>; cursor: number }> {
    const page = this.buffer.getSince(id, since, limit);
    const s = this.sessions.get(id);
    if (!s || page.messages.length === 0) return page;
    const groups = await this.groupAliases(s, page.messages.map((m) => m.chatId));
    if (!groups.complete) return page;
    const byId = new Map(groups.chats.flatMap((g) => g.map((c) => [c, g] as const)));
    return {
      ...page,
      messages: page.messages.map((m) => ({ ...m, chatAliases: byId.get(normalizeChatId(m.chatId)) })),
    };
  }

  /**
   * WhatsApp führt denselben 1:1-Chat mal unter der Nummer, mal unter einer LID. Fasst beide
   * zusammen, soweit die Zuordnung lokal bekannt ist (keine Anfrage an WhatsApp).
   * `complete` = false: Die Zuordnung ließ sich nicht nachschlagen.
   */
  private async groupAliases(
    s: Session,
    chatIds: string[],
  ): Promise<{ chats: string[][]; complete: boolean }> {
    const ids = [...new Set(chatIds.map(normalizeChatId))];
    const pnByLid = new Map<string, string>();
    let complete = s.lidMapping !== undefined;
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
      complete = false;
      this.logger.warn({ id: s.id, err: e }, "LID lookup failed");
    }

    const groups = new Map<string, Set<string>>();
    const add = (key: string, jid: string) =>
      groups.set(key, (groups.get(key) ?? new Set<string>()).add(jid));
    for (const c of ids) add(pnByLid.get(c) ?? c, c);
    for (const [lid, pn] of pnByLid) add(pn, pn).get(pn)!.add(lid);
    return { chats: [...groups.values()].map((g) => [...g]), complete };
  }

  getStatus(id: string): {
    state: SessionState;
    qr?: string;
    phone?: string;
    pairingCode?: string;
    pairingPhone?: string;
    linking: boolean;
  } | null {
    const s = this.sessions.get(id);
    if (!s) return null;
    return {
      state: s.state,
      qr: s.qr,
      phone: s.phone,
      pairingCode: s.pairing?.code,
      pairingPhone: s.pairing?.phone,
      linking: s.linking ?? false,
    };
  }

  /**
   * Fordert einen Kopplungscode für die Nummer an — die Alternative zum QR-Code, wenn WhatsApp auf
   * demselben Gerät läuft wie NauAssist.
   */
  async requestPairingCode(id: string, input: string): Promise<PairingResult> {
    const phone = normalizePhone(input);
    if (!phone) return { error: "invalid_phone" };

    // Der erste QR-Code zeigt an, dass WhatsApp auf die Kopplung wartet.
    const deadline = Date.now() + this.pairingReadyMs;
    let sock: Socket | undefined;
    for (;;) {
      const s = this.sessions.get(id);
      if (!s) return { error: "not_found" };
      if (s.state === "connected" || s.linking) return { error: "already_connected" };
      if (s.qr && s.sock) {
        sock = s.sock;
        break;
      }
      if (Date.now() >= deadline) return { error: "not_ready" };
      await new Promise((resolve) => setTimeout(resolve, 100));
    }

    try {
      const code = await sock.requestPairingCode(phone);
      const s = this.sessions.get(id);
      // Inzwischen getrennt: Der Code gehört zur alten Verbindung und ist wertlos.
      if (!s || s.sock !== sock || !s.qr) return { error: "not_ready" };
      s.pairing = { code, phone };
      return s.pairing;
    } catch (e) {
      this.logger.warn({ id, err: e }, "pairing code refused");
      return { error: "refused" };
    }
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

  /** Jeder Chat einmal, mit allen Kennungen, unter denen WhatsApp ihn führt. */
  async listChats(id: string): Promise<Array<{ chatId: string; name: string; aliases: string[] }> | null> {
    const s = this.sessions.get(id);
    if (!s) return null;
    await this.refreshGroups(id);
    const names = new Map(
      [...s.chats.entries()]
        .filter(([chatId]) => isDirectChat(chatId) || chatId.endsWith("@g.us"))
        .map(([chatId, name]) => [normalizeChatId(chatId), name]),
    );
    const { chats } = await this.groupAliases(s, [...names.keys()]);
    return chats.map((aliases) => {
      const known = aliases.map((c) => names.get(c)).filter((n): n is string => !!n);
      return {
        // Die Nummer ist die verständlichere Kennung als die LID.
        chatId: aliases.find((c) => !c.endsWith("@lid")) ?? aliases[0],
        name: known.find((n) => !n.includes("@")) ?? known[0] ?? aliases[0],
        aliases,
      };
    });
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

/**
 * Verweis auf ein Foto zum späteren Abruf (ohne Vorschaubild). Fotos zum einmaligen Ansehen
 * bleiben außen vor.
 */
function photoReference(m: WAMessage): Uint8Array | undefined {
  const image = normalizeMessageContent(m.message)?.imageMessage;
  const wrapper = m.message?.ephemeralMessage?.message ?? m.message;
  const viewOnce =
    image?.viewOnce || wrapper?.viewOnceMessage || wrapper?.viewOnceMessageV2 || wrapper?.viewOnceMessageV2Extension;
  if (!image?.mediaKey || !(image.url || image.directPath) || viewOnce) return undefined;
  const { url, directPath, mediaKey, mediaKeyTimestamp, mimetype, fileLength, fileSha256, fileEncSha256 } = image;
  return proto.Message.ImageMessage.encode({
    url, directPath, mediaKey, mediaKeyTimestamp, mimetype, fileLength, fileSha256, fileEncSha256,
  }).finish();
}

/** Text- oder Foto-Nachricht in die Puffer-Form bringen; `null`, wenn es nichts zu speichern gibt. */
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
  const image = photoReference(m);
  if (!text && !image) return null;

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
    image,
  };
}

function toMillis(ts: number | { toNumber?: () => number } | null | undefined): number {
  if (ts == null) return Date.now();
  if (typeof ts === "number") return ts * 1000;
  if (typeof ts.toNumber === "function") return ts.toNumber() * 1000;
  return Date.now();
}
