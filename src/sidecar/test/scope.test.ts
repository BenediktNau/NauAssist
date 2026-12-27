import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, test } from "node:test";
import pino from "pino";
import { BaileysManager } from "../src/baileys-manager.js";
import { MessageBuffer } from "../src/buffer.js";

const ANNA = "49111@s.whatsapp.net";
const ANNA_LID = "777@lid";
const BEN = "49222@s.whatsapp.net";
const GROUP = "123@g.us";

let dir: string;
let buffer: MessageBuffer;
let manager: BaileysManager;
let lookupFails: boolean;

beforeEach(async () => {
  dir = fs.mkdtempSync(path.join(os.tmpdir(), "wa-"));
  buffer = new MessageBuffer(dir);
  lookupFails = false;
  const pairs = [{ lid: ANNA_LID, pn: ANNA }];
  const lookup = (key: "lid" | "pn") => async (ids: string[]) => {
    if (lookupFails) throw new Error("kaputt");
    return pairs.filter((p) => ids.includes(p[key]));
  };
  const socket = {
    ev: new EventEmitter(),
    signalRepository: { lidMapping: { getLIDsForPNs: lookup("pn"), getPNsForLIDs: lookup("lid") } },
    groupFetchAllParticipating: async () => ({}),
  };
  manager = new BaileysManager(dir, buffer, pino({ level: "silent" }), (() => socket) as never);
  for (const [chatId, name] of [[ANNA, "Anna"], [ANNA_LID, ANNA_LID], [BEN, "Ben"], [GROUP, "Verein"], ["9@newsletter", "Kanal"]]) {
    buffer.upsertChat("s", chatId, name);
  }
  await manager.createSession("s");
  const ts = Date.now();
  buffer.insertMany(
    [ANNA, ANNA_LID, BEN, GROUP, "9@newsletter"].map((chatId, i) => ({
      sessionId: "s", msgId: `m${i}`, chatId, text: `Text ${chatId}`, ts: ts + i, fromMe: false,
    })),
  );
});
afterEach(() => {
  buffer.close();
  fs.rmSync(dir, { recursive: true, force: true });
});

const found = async (scope: Parameters<BaileysManager["search"]>[1]) =>
  (await manager.search("s", scope, { limit: 10 }))!.messages.map((m) => m.chatId).sort();

test("alle Einzelchats: ohne Gruppen und Kanäle, freigegebene Gruppen zusätzlich", async () => {
  assert.deepEqual(await found({ chatIds: [], allDirect: true }), [ANNA, BEN, ANNA_LID].sort());
  assert.deepEqual(await found({ chatIds: [GROUP], allDirect: true }), [ANNA, BEN, ANNA_LID, GROUP].sort());
  assert.deepEqual(await found({ chatIds: [BEN] }), [BEN]);
});

test("eine Ausnahme gilt für Nummer und LID, auch gegen eine Freigabe", async () => {
  assert.deepEqual(await found({ chatIds: [], allDirect: true, excludeIds: [ANNA] }), [BEN]);
  assert.deepEqual(await found({ chatIds: [ANNA], allDirect: true, excludeIds: [ANNA_LID] }), [BEN]);
});

test("ohne Zuordnung wird mit Ausnahmen nicht gesucht", async () => {
  lookupFails = true;
  await assert.rejects(found({ chatIds: [], allDirect: true, excludeIds: [ANNA] }));
  assert.equal((await found({ chatIds: [], allDirect: true })).length, 3);
});

test("neue Nachrichten nennen alle Kennungen ihres Chats", async () => {
  const { messages, cursor } = await manager.messagesSince("s", 0, 100);
  assert.deepEqual([...messages[1].chatAliases!].sort(), [ANNA, ANNA_LID].sort());
  assert.deepEqual(messages[3].chatAliases, [GROUP]);
  assert.equal(cursor, messages.at(-1)!.seq);

  lookupFails = true;
  assert.equal((await manager.messagesSince("s", 0, 100)).messages[0].chatAliases, undefined);
});

test("die Auswahl zeigt jeden Chat einmal, ohne Kanäle", async () => {
  const chats = (await manager.listChats("s"))!;
  assert.deepEqual(chats.map((c) => c.name).sort(), ["Anna", "Ben", "Verein"]);
  const anna = chats.find((c) => c.name === "Anna")!;
  assert.equal(anna.chatId, ANNA);
  assert.deepEqual([...anna.aliases].sort(), [ANNA, ANNA_LID].sort());
});
