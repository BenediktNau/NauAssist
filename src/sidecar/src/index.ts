import Fastify from "fastify";
import { createHash, timingSafeEqual } from "node:crypto";
import pino from "pino";
import { BaileysManager, isValidSessionId, type ChatScope } from "./baileys-manager.js";
import { DEFAULT_MAX_ROWS, DEFAULT_RETENTION_DAYS, MessageBuffer } from "./buffer.js";

const PORT = Number(process.env.PORT ?? 3000);
const DATA_DIR = process.env.DATA_DIR ?? "/data";
const TOKEN = process.env.SIDECAR_TOKEN ?? "";
const MAX_ROWS = Number(process.env.MAX_BUFFER_ROWS || DEFAULT_MAX_ROWS);
const RETENTION_DAYS = Number(process.env.RETENTION_DAYS || DEFAULT_RETENTION_DAYS);
const MESSAGE_LIMIT_CAP = 1000;
const SEARCH_LIMIT_CAP = 200;
// Nur für lokale Entwicklung: Start ohne Token ausdrücklich erlauben.
const ALLOW_NO_AUTH = process.env.ALLOW_INSECURE_NO_AUTH === "true";

const logger = pino({ level: process.env.LOG_LEVEL ?? "info" });
const buffer = new MessageBuffer(DATA_DIR, {
  maxRows: MAX_ROWS,
  retentionDays: RETENTION_DAYS,
});
const manager = new BaileysManager(DATA_DIR, buffer, logger);

const app = Fastify({ logger: false, bodyLimit: 64 * 1024 });

// Zeitkonstanter Vergleich über SHA-256-Digests (gleiche Länge, kein Timing-Leck).
function tokenMatches(header: string | undefined): boolean {
  if (!header) return false;
  const expected = createHash("sha256").update(`Bearer ${TOKEN}`).digest();
  const actual = createHash("sha256").update(header).digest();
  return timingSafeEqual(expected, actual);
}

// Bearer-Auth (außer /health). Ohne Token startet der Sidecar gar nicht erst
// (siehe main) — außer ALLOW_INSECURE_NO_AUTH=true für lokale Entwicklung.
app.addHook("onRequest", async (req, reply) => {
  if (req.url === "/health") return;
  if (!TOKEN) return;
  if (!tokenMatches(req.headers["authorization"])) {
    await reply.code(401).send({ error: "unauthorized" });
  }
});

// Session-IDs werden als Verzeichnisname benutzt ⇒ strikt validieren (kein Path-Traversal).
app.addHook("preHandler", async (req, reply) => {
  const id = (req.params as { id?: string } | undefined)?.id;
  if (id !== undefined && !isValidSessionId(id)) {
    await reply.code(400).send({ error: "invalid_session_id" });
  }
});

app.get("/health", async () => "ok");

app.post("/sessions", async (req, reply) => {
  const body = (req.body ?? {}) as { sessionId?: unknown };
  const requested = body.sessionId ?? undefined;
  if (requested !== undefined && !isValidSessionId(requested)) {
    return reply.code(400).send({ error: "invalid_session_id" });
  }
  return manager.createSession(requested);
});

app.get("/sessions/:id", async (req, reply) => {
  const { id } = req.params as { id: string };
  const status = manager.getStatus(id);
  if (!status) return reply.code(404).send({ error: "not_found" });
  return status;
});

const PAIRING_STATUS = {
  invalid_phone: 400,
  not_found: 404,
  already_connected: 409,
  refused: 422,
  not_ready: 503,
} as const;

app.post("/sessions/:id/pairing-code", async (req, reply) => {
  const { id } = req.params as { id: string };
  const { phone } = (req.body ?? {}) as { phone?: unknown };
  const result = await manager.requestPairingCode(id, typeof phone === "string" ? phone : "");
  if ("error" in result) return reply.code(PAIRING_STATUS[result.error]).send(result);
  return result;
});

app.get("/sessions/:id/chats", async (req, reply) => {
  const { id } = req.params as { id: string };
  const chats = await manager.listChats(id);
  if (!chats) return reply.code(404).send({ error: "not_found" });
  return chats;
});

app.get("/sessions/:id/messages", async (req) => {
  const { id } = req.params as { id: string };
  const q = req.query as { since?: string; limit?: string };
  const since = Number(q.since ?? 0) || 0;
  const limit = Math.min(Number(q.limit ?? 200) || 200, MESSAGE_LIMIT_CAP);
  return manager.messagesSince(id, since, limit);
});

const isStrings = (v: unknown): v is string[] => Array.isArray(v) && v.every((x) => typeof x === "string");

/** Freigabe aus dem Request-Body; `null`, wenn sie ungültig ist. */
function parseScope(body: Record<string, unknown>): ChatScope | null {
  const { chatIds, allDirect, excludeIds } = body;
  if (!isStrings(chatIds)) return null;
  if (allDirect != null && typeof allDirect !== "boolean") return null;
  if (excludeIds != null && !isStrings(excludeIds)) return null;
  return { chatIds, allDirect: allDirect === true, excludeIds: excludeIds ?? [] };
}

const PHOTO_STATUS = { not_found: 404, too_large: 413, unavailable: 502 } as const;

app.post("/sessions/:id/photos/:seq", async (req, reply) => {
  const { id, seq } = req.params as { id: string; seq: string };
  const scope = parseScope((req.body ?? {}) as Record<string, unknown>);
  if (!scope || !/^\d{1,15}$/.test(seq)) return reply.code(400).send({ error: "invalid_photo_request" });
  const result = await manager.photo(id, scope, Number(seq));
  if ("error" in result) return reply.code(PHOTO_STATUS[result.error]).send(result);
  return reply.type("application/octet-stream").send(result.data);
});

// POST statt GET: Suchbegriffe und Chat-IDs gehören nicht in URLs (Logs), die Allowlist kann lang sein.
app.post("/sessions/:id/search", async (req, reply) => {
  const { id } = req.params as { id: string };
  const body = (req.body ?? {}) as Record<string, unknown>;
  const isOptional = (v: unknown, type: "string" | "number") => v == null || typeof v === type;
  const scope = parseScope(body);
  if (
    !scope ||
    !(body.photosOnly == null || typeof body.photosOnly === "boolean") ||
    !(body.terms == null || isStrings(body.terms)) ||
    !isOptional(body.chat, "string") ||
    !isOptional(body.from, "number") ||
    !isOptional(body.to, "number") ||
    !isOptional(body.limit, "number")
  ) {
    return reply.code(400).send({ error: "invalid_search" });
  }
  const result = await manager.search(id, scope, {
    terms: body.terms ?? undefined,
    chat: (body.chat as string | null) ?? undefined,
    photosOnly: body.photosOnly === true,
    from: (body.from as number | null) ?? undefined,
    to: (body.to as number | null) ?? undefined,
    limit: Math.min(Math.max(Math.trunc((body.limit as number | null) ?? 20), 1), SEARCH_LIMIT_CAP),
  });
  if (!result) return reply.code(404).send({ error: "not_found" });
  return result;
});

app.post("/sessions/:id/send", async (req, reply) => {
  const { id } = req.params as { id: string };
  const body = (req.body ?? {}) as { chatId?: unknown; text?: unknown };
  if (typeof body.chatId !== "string" || typeof body.text !== "string" || !body.chatId || !body.text) {
    return reply.code(400).send({ error: "chatId_and_text_required" });
  }
  const ok = await manager.sendMessage(id, body.chatId, body.text);
  if (!ok) return reply.code(409).send({ error: "session_not_connected" });
  return { ok: true };
});

app.post("/sessions/:id/resolve", async (req, reply) => {
  const { id } = req.params as { id: string };
  const body = (req.body ?? {}) as { phone?: unknown };
  if (typeof body.phone !== "string" || !body.phone) {
    return reply.code(400).send({ error: "phone_required" });
  }
  const result = await manager.resolveChat(id, body.phone);
  if (!result) return reply.code(409).send({ error: "session_not_connected" });
  return result;
});

app.delete("/sessions/:id", async (req) => {
  const { id } = req.params as { id: string };
  await manager.deleteSession(id);
  return { ok: true };
});

async function main(): Promise<void> {
  if (!TOKEN && !ALLOW_NO_AUTH) {
    throw new Error(
      "SIDECAR_TOKEN fehlt: der Sidecar hält die komplette WhatsApp-Session und startet nicht ohne Auth. " +
        "Token setzen (WHATSAPP_SHARED_SECRET) oder — nur lokal — ALLOW_INSECURE_NO_AUTH=true.",
    );
  }
  if (!TOKEN) {
    logger.warn("SIDECAR_TOKEN ist leer — Auth ist DEAKTIVIERT (ALLOW_INSECURE_NO_AUTH=true). Nur für lokale Entwicklung!");
  }
  await manager.restoreAll();
  await app.listen({ port: PORT, host: "0.0.0.0" });
  logger.info({ port: PORT, authEnabled: TOKEN !== "" }, "nauassist-wa sidecar listening");
}

main().catch((e) => {
  logger.error(e, "fatal startup error");
  process.exit(1);
});
