import assert from "node:assert/strict";
import { EventEmitter } from "node:events";
import fs from "node:fs";
import os from "node:os";
import path from "node:path";
import { afterEach, beforeEach, test } from "node:test";
import pino from "pino";
import { BaileysManager, normalizePhone } from "../src/baileys-manager.js";
import { MessageBuffer } from "../src/buffer.js";

let dir: string;
let buffer: MessageBuffer;
let ev: EventEmitter;
let requested: string[];
let refuse: boolean;
let manager: BaileysManager;

beforeEach(() => {
  dir = fs.mkdtempSync(path.join(os.tmpdir(), "wa-"));
  buffer = new MessageBuffer(dir);
  ev = new EventEmitter();
  requested = [];
  refuse = false;
  const socket = {
    ev,
    user: { id: "4915123456789:1@s.whatsapp.net" },
    groupFetchAllParticipating: async () => ({}),
    requestPairingCode: async (phone: string) => {
      requested.push(phone);
      if (refuse) throw new Error("bad-request");
      return "ABCD1234";
    },
  };
  manager = new BaileysManager(dir, buffer, pino({ level: "silent" }), (() => socket) as never, 300);
});
afterEach(() => {
  buffer.close();
  fs.rmSync(dir, { recursive: true, force: true });
});

const update = async (u: object) => {
  ev.emit("connection.update", u);
  await new Promise((r) => setTimeout(r, 50));
};

test("normalisiert Nummern ins internationale Format", () => {
  for (const input of ["+49 151 23456789", "0151 23456789", "0049 151/23456789", "+49 (0)151 23456789", "4915123456789"]) {
    assert.equal(normalizePhone(input), "4915123456789", input);
  }
  assert.equal(normalizePhone("+43 660 1234567"), "436601234567");
  for (const input of ["", "abc", "123", "+49 1512345678901234"]) assert.equal(normalizePhone(input), null, input);
});

test("wartet auf die Verbindung, liefert den Code und meldet die Kopplung", async () => {
  await manager.createSession("s");
  const pending = manager.requestPairingCode("s", "0151 23456789");
  assert.deepEqual(requested, []);
  await update({ qr: "qr" });

  assert.deepEqual(await pending, { code: "ABCD1234", phone: "4915123456789" });
  assert.equal(manager.getStatus("s")!.pairingCode, "ABCD1234");

  await update({ isNewLogin: true });
  assert.equal(manager.getStatus("s")!.linking, true);
  assert.equal(manager.getStatus("s")!.pairingCode, undefined);
  assert.deepEqual(await manager.requestPairingCode("s", "0151 23456789"), { error: "already_connected" });

  await update({ connection: "open" });
  assert.equal(manager.getStatus("s")!.state, "connected");
  assert.equal(manager.getStatus("s")!.linking, false);
});

test("nennt den Grund, wenn es keinen Code gibt", async () => {
  assert.deepEqual(await manager.requestPairingCode("s", "0151 23456789"), { error: "not_found" });
  await manager.createSession("s");
  assert.deepEqual(await manager.requestPairingCode("s", "12"), { error: "invalid_phone" });
  assert.deepEqual(await manager.requestPairingCode("s", "0151 23456789"), { error: "not_ready" });
  await update({ qr: "qr" });
  refuse = true;
  assert.deepEqual(await manager.requestPairingCode("s", "0151 23456789"), { error: "refused" });
});

test("ein Code verfällt mit seiner Verbindung", async () => {
  await manager.createSession("s");
  await update({ qr: "qr" });
  await manager.requestPairingCode("s", "0151 23456789");
  await update({ connection: "close", lastDisconnect: { error: { output: { statusCode: 401 } } } });
  assert.equal(manager.getStatus("s")!.pairingCode, undefined);
  assert.equal(manager.getStatus("s")!.qr, undefined);
});
