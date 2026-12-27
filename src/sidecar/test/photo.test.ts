import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, test } from "node:test";
import type { WAMessage } from "@whiskeysockets/baileys";
import pino from "pino";
import { BaileysManager } from "../src/baileys-manager.js";
import { MessageBuffer } from "../src/buffer.js";

const ANNA = "49111@s.whatsapp.net";
const GROUP = "123@g.us";
const ALL = { chatIds: [ANNA, GROUP] };

let dir: string;
let buffer: MessageBuffer;
let manager: BaileysManager;
let ev: EventEmitter;
let downloaded: WAMessage[];
let download: () => Promise<Buffer>;

beforeEach(async () => {
  dir = fs.mkdtempSync(path.join(os.tmpdir(), "wa-"));
  buffer = new MessageBuffer(dir);
  ev = new EventEmitter();
  downloaded = [];
  download = async () => Buffer.from("bild");
  const socket = {
    ev,
    signalRepository: { lidMapping: { getLIDsForPNs: async () => [], getPNsForLIDs: async () => [] } },
    groupFetchAllParticipating: async () => ({}),
  };
  manager = new BaileysManager(
    dir, buffer, pino({ level: "silent" }), (() => socket) as never, 100,
    ((m: WAMessage) => (downloaded.push(m), download())) as never,
  );
  await manager.createSession("s");
});
afterEach(() => {
  buffer.close();
  fs.rmSync(dir, { recursive: true, force: true });
});

const image = (extra = {}) => ({
  url: "https://mmg.whatsapp.net/x", directPath: "/x", mediaKey: new Uint8Array([1, 2, 3]),
  mimetype: "image/jpeg", fileLength: 1000, jpegThumbnail: new Uint8Array(500), ...extra,
});
let nextId = 0;
function receive(message: object, chatId = ANNA) {
  const participant = chatId === GROUP ? ANNA : undefined;
  ev.emit("messages.upsert", {
    type: "notify",
    messages: [{ key: { remoteJid: chatId, id: `p${nextId++}`, participant }, message, messageTimestamp: Math.floor(Date.now() / 1000) }],
  });
}
const photos = async () => (await manager.search("s", ALL, { limit: 10, photosOnly: true }))!.messages;

test("Foto ohne Text: auffindbar und abrufbar, aber kein Signal für den Agenten", async () => {
  receive({ conversation: "Hallo" }, GROUP);
  receive({ imageMessage: image() }, GROUP);

  const [photo, ...rest] = await photos();
  assert.equal(rest.length, 0);
  assert.equal(photo.photo, true);
  assert.equal(photo.text, "");
  assert.deepEqual(buffer.getSince("s", 0, 10).messages.map((m) => m.text), ["Hallo"]);
  assert.equal(downloaded.length, 0);

  assert.deepEqual(await manager.photo("s", ALL, photo.seq), { data: Buffer.from("bild") });
  const sent = downloaded[0];
  assert.equal(sent.key.participant, ANNA);
  assert.deepEqual([...sent.message!.imageMessage!.mediaKey!], [1, 2, 3]);
  assert.equal(sent.message!.imageMessage!.jpegThumbnail?.length ?? 0, 0);
});

test("Fotos aus nicht freigegebenen oder ausgenommenen Chats werden nicht geladen", async () => {
  receive({ imageMessage: image() });
  const { seq } = (await photos())[0];
  assert.deepEqual(await manager.photo("s", { chatIds: [GROUP] }, seq), { error: "not_found" });
  assert.deepEqual(await manager.photo("s", { chatIds: [], allDirect: true, excludeIds: [ANNA] }, seq), { error: "not_found" });
  assert.deepEqual(await manager.photo("s", ALL, seq + 1), { error: "not_found" });
  assert.equal(downloaded.length, 0);
});

test("Fotos zum einmaligen Ansehen werden nicht gemerkt, eine Bildunterschrift schon", async () => {
  receive({ viewOnceMessageV2: { message: { imageMessage: image() } } });
  receive({ imageMessage: image({ viewOnce: true, caption: "geheim" }) });
  receive({ ephemeralMessage: { message: { viewOnceMessage: { message: { imageMessage: image() } } } } });
  assert.deepEqual(await photos(), []);
  assert.equal((await manager.search("s", ALL, { limit: 10 }))!.messages.length, 1);
});

test("Zu große und nicht ladbare Fotos melden den Grund", async () => {
  receive({ imageMessage: image({ fileLength: 9_000_000 }) });
  assert.deepEqual(await manager.photo("s", ALL, (await photos())[0].seq), { error: "too_large" });
  receive({ imageMessage: image({ caption: "Liste" }) });
  download = async () => { throw new Error("weg"); };
  const listed = (await photos()).find((m) => m.text === "Liste")!;
  assert.deepEqual(await manager.photo("s", ALL, listed.seq), { error: "unavailable" });
});
