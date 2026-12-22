import assert from "node:assert/strict";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, test } from "node:test";
import Database from "better-sqlite3";
import { toIncoming } from "../src/baileys-manager.js";
import { MessageBuffer, type IncomingMessage } from "../src/buffer.js";

const DOC = "49111@s.whatsapp.net";
const DOC_LID = "999@lid";
const GROUP = "123-456@g.us";
const now = Date.now();
const MIN = 60_000;

let dir: string;
let buffer: MessageBuffer;

beforeEach(() => {
  dir = fs.mkdtempSync(path.join(os.tmpdir(), "wa-"));
  buffer = new MessageBuffer(dir);
});
afterEach(() => {
  buffer.close();
  fs.rmSync(dir, { recursive: true, force: true });
});

let n = 0;
function msg(text: string, over: Partial<IncomingMessage> = {}): IncomingMessage {
  n++;
  return { sessionId: "s", msgId: `m${n}`, chatId: DOC, chatName: "Praxis", text, ts: now - MIN, fromMe: false, ...over };
}
const texts = (r: { messages: Array<{ text: string }> }) => r.messages.map((m) => m.text);

test("findet jeden der Begriffe, unabhängig von Groß/Klein und Umlauten, neueste zuerst", () => {
  buffer.insertMany([
    msg("Sportattest in HÜNFELD", { ts: now - 3 * MIN }),
    msg("Passt 18:30?", { ts: now - 2 * MIN }),
    msg("egal", { ts: now - MIN }),
  ]);
  const r = buffer.search("s", { chats: [[DOC]], terms: ["hünfeld", "18:30"], limit: 10 });
  assert.deepEqual(texts(r), ["Passt 18:30?", "Sportattest in HÜNFELD"]);
  assert.equal(r.oldestTs, now - 3 * MIN);
});

test("liefert nur freigegebene Chats der eigenen Session", () => {
  buffer.insertMany([
    msg("Termin A"),
    msg("Termin B", { chatId: GROUP, chatName: "Familie" }),
    msg("Termin C", { sessionId: "other" }),
  ]);
  assert.deepEqual(texts(buffer.search("s", { chats: [[DOC]], terms: ["termin"], limit: 10 })), ["Termin A"]);
  assert.deepEqual(texts(buffer.search("s", { chats: [], terms: ["termin"], limit: 10 })), []);
});

test("Chat-Name filtert über Nummer und LID hinweg", () => {
  buffer.upsertChat("s", DOC, "Dr. Müller");
  buffer.insertMany([
    msg("per LID", { chatId: DOC_LID, chatName: null }),
    msg("Gruppe", { chatId: GROUP, chatName: "Familie" }),
  ]);
  const chats = [[DOC, DOC_LID], [GROUP]];
  const r = buffer.search("s", { chats, chat: "müller", limit: 10 });
  assert.deepEqual(texts(r), ["per LID"]);
  assert.equal(r.messages[0].chatName, "Dr. Müller");
  assert.deepEqual(r.chats, ["Dr. Müller"]);
  assert.deepEqual(buffer.search("s", { chats, chat: "gibtsnicht", limit: 10 }).chats, []);
});

test("Zeitraum und Limit", () => {
  buffer.insertMany([1, 2, 3, 4].map((i) => msg(`n${i}`, { ts: now - i * MIN })));
  const r = buffer.search("s", { chats: [[DOC]], from: now - 3 * MIN, to: now - MIN, limit: 1 });
  assert.deepEqual(texts(r), ["n2"]);
  assert.equal(r.truncated, true);
});

test("Verlauf ist durchsuchbar, geht aber nicht an den Agenten-Poll", () => {
  buffer.insertMany([msg("alt", { msgId: "h1", searchOnly: true }), msg("neu")]);
  assert.deepEqual(texts(buffer.getSince("s", 0, 10)), ["neu"]);
  assert.equal(buffer.search("s", { chats: [[DOC]], limit: 10 }).messages.length, 2);

  // dieselbe Nachricht doch noch live → genau einmal gespeichert, jetzt mit frischer seq
  const { cursor } = buffer.getSince("s", 0, 10);
  buffer.insert(msg("alt", { msgId: "h1" }));
  buffer.insert(msg("alt", { msgId: "h1", searchOnly: true }));
  assert.deepEqual(texts(buffer.getSince("s", cursor, 10)), ["alt"]);
  assert.equal(buffer.search("s", { chats: [[DOC]], limit: 10 }).messages.length, 2);
});

test("Zeilenkappung verdrängt die ältesten, nicht die neuesten Nachrichten", () => {
  buffer.close();
  buffer = new MessageBuffer(dir, { maxRows: 2 });
  buffer.insertMany([msg("neu"), msg("mittel", { ts: now - 5 * MIN })]);
  buffer.insert(msg("alt", { ts: now - 9 * MIN, searchOnly: true }));
  assert.deepEqual(texts(buffer.search("s", { chats: [[DOC]], limit: 10 })), ["neu", "mittel"]);
});

test("abgelaufene Nachrichten sind auch ohne neue Eingänge nicht mehr auffindbar", () => {
  buffer.insertMany([msg("alt", { ts: now - 5 * 24 * 60 * MIN }), msg("neu")]);
  buffer.close();
  buffer = new MessageBuffer(dir, { retentionDays: 3 });
  const r = buffer.search("s", { chats: [[DOC]], from: 1, limit: 10 });
  assert.deepEqual(texts(r), ["neu"]);
  assert.equal(r.oldestTs, now - MIN);
});

test("deleteSession entfernt nur Daten dieser Session", () => {
  buffer.insertMany([msg("weg"), msg("bleibt", { sessionId: "other" })]);
  buffer.deleteSession("s");
  assert.equal(buffer.search("s", { chats: [[DOC]], limit: 10 }).messages.length, 0);
  assert.equal(buffer.search("other", { chats: [[DOC]], limit: 10 }).messages.length, 1);
});

test("öffnet eine Datenbank im alten Schema und behält die Nachrichten", () => {
  buffer.close();
  fs.rmSync(dir, { recursive: true, force: true });
  fs.mkdirSync(dir);
  const old = new Database(path.join(dir, "buffer.db"));
  old.exec(`CREATE TABLE messages (seq INTEGER PRIMARY KEY AUTOINCREMENT, session_id TEXT NOT NULL,
    msg_id TEXT NOT NULL, chat_id TEXT NOT NULL, chat_name TEXT, sender TEXT, sender_name TEXT,
    text TEXT NOT NULL, ts INTEGER NOT NULL, from_me INTEGER NOT NULL DEFAULT 0)`);
  old.prepare(`INSERT INTO messages (session_id,msg_id,chat_id,text,ts) VALUES ('s','x',?,'Bestand',?)`).run(DOC, now);
  old.close();
  buffer = new MessageBuffer(dir);
  assert.deepEqual(texts(buffer.search("s", { chats: [[DOC]], limit: 10 })), ["Bestand"]);
  assert.deepEqual(texts(buffer.getSince("s", 0, 10)), ["Bestand"]);
});

test("toIncoming: Klartext live, Bildunterschrift und selbstlöschende Nachrichten nur für die Suche", () => {
  const wa = (message: object, fromMe = false) =>
    ({ key: { remoteJid: DOC, id: "1", fromMe }, message, messageTimestamp: 1000, pushName: "Ich" }) as never;
  const none = new Map<string, string>();
  assert.equal(toIncoming("s", wa({ conversation: "hi" }), none, false)?.searchOnly, false);
  assert.equal(toIncoming("s", wa({ conversation: "hi" }, true), none, false)?.chatName, null);
  assert.equal(toIncoming("s", wa({ conversation: "hi" }), new Map([[DOC, DOC]]), true)?.chatName, "Ich");
  const caption = toIncoming("s", wa({ imageMessage: { caption: "Rezept" } }), none, false);
  assert.equal(caption?.text, "Rezept");
  assert.equal(caption?.searchOnly, true);
  const ephemeral = { ephemeralMessage: { message: { extendedTextMessage: { text: "18:30" } } } };
  assert.equal(toIncoming("s", wa(ephemeral), none, false)?.text, "18:30");
  assert.equal(toIncoming("s", wa({ audioMessage: {} }), none, false), null);
});
