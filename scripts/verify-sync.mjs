/** G10: WebSocket clients receive dock state and live updates after pairing. */
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { WebSocket } from "ws";
import { createChecker } from "./lib/assert.mjs";
import { createApp } from "../server.js";
import { createWindowsProvider } from "../src/platform/windows.js";
import { createConfigStore } from "../src/config.js";
import { createServer } from "node:http";
import { createSyncHub, originAllowed, snapshotMessage } from "../src/sync.js";

const t = createChecker("sync");
const PIN = "888888";

// ---- pure origin guard ----
t.ok(originAllowed({ headers: {}, socket: {} }), "a native client with no Origin is allowed");
t.ok(
  originAllowed({ headers: { origin: "http://box:8620", host: "box:8620" }, socket: {} }),
  "a same-origin browser is allowed",
);
t.ok(
  !originAllowed({ headers: { origin: "http://evil.test", host: "box:8620" }, socket: {} }),
  "a cross-origin browser is refused",
);
t.ok(!originAllowed({ headers: { origin: "http://box:8620" }, socket: {} }), "a missing Host is refused");
t.ok(!originAllowed({ headers: { origin: "::::" }, socket: {} }), "a malformed Origin is refused");

const snap = JSON.parse(snapshotMessage({ tiles: [], running: [] }));
t.equal(snap.type, "snapshot", "a snapshot message is typed");
t.ok(Array.isArray(snap.tiles), "a snapshot carries tiles");

// ---- live socket ----
let RUNNING = JSON.stringify([
  { Id: 4812, ProcessName: "firefox", MainWindowTitle: "FF", Handle: 12, Path: "C:\\Apps\\firefox.exe" },
]);
let stuckCheck = null; // Holds back the check for running apps.
const provider = createWindowsProvider({
  helperPath: "H.exe",
  exec: async (file, args) => {
    if (file === "H.exe" && args[0] === "running") {
      await stuckCheck;
      return { stdout: RUNNING };
    }
    if (file === "H.exe") return { stdout: "" };
    const script = args[args.length - 1];
    if (script.includes("WScript.Shell")) return { stdout: "[]" };
    return { stdout: "{}" };
  },
});

const dir = await mkdtemp(join(tmpdir(), "windock-sync-"));
const configStore = createConfigStore({ path: join(dir, "config.json") });
const app = await createApp({ provider, configStore, pin: PIN, trustLoopback: false });
await new Promise((r) => app.server.listen(0, "127.0.0.1", r));
const port = app.server.address().port;
const base = `http://127.0.0.1:${port}`;

/** Open a socket and resolve with its first message, or null on failure. */
function firstMessage(headers, timeoutMs = 2500) {
  return new Promise((resolve) => {
    const ws = new WebSocket(`ws://127.0.0.1:${port}`, { headers });
    let settled = false;
    const finish = (value) => {
      if (settled) return;
      settled = true;
      clearTimeout(timer);
      try {
        ws.close();
      } catch {
        /* already closing */
      }
      resolve(value);
    };
    const timer = setTimeout(() => finish(null), timeoutMs);
    ws.on("message", (data) => finish(String(data)));
    ws.on("error", () => finish(null));
    ws.on("unexpected-response", () => finish(null));
  });
}

// An unpaired socket must be refused.
t.equal(await firstMessage({}), null, "an unpaired client receives no snapshot");
t.equal(await firstMessage({ cookie: "windock_session=bogus" }), null, "an invalid session is refused");

// Pair, then connect for real.
const auth = await fetch(`${base}/api/auth`, {
  method: "POST",
  headers: { "content-type": "application/json", origin: base },
  body: JSON.stringify({ pin: PIN }),
});
t.equal(auth.status, 200, "pairing succeeds");
const cookie = auth.headers.get("set-cookie").split(";")[0];

const raw = await firstMessage({ cookie, origin: base });
t.ok(raw !== null, "a paired client receives a snapshot on connect");
const message = JSON.parse(raw);
t.equal(message.type, "snapshot", "the first frame is a snapshot");
t.equal(message.platform, "windows", "the snapshot names the provider");
t.equal(message.running.length, 1, "the snapshot carries the running app");

// A cross-origin upgrade with a valid cookie must still be refused.
t.equal(
  await firstMessage({ cookie, origin: "http://evil.test" }),
  null,
  "a cross-origin upgrade is refused even with a valid session",
);

// ---- broadcast on change ----
const live = new WebSocket(`ws://127.0.0.1:${port}`, { headers: { cookie, origin: base } });
const frames = [];
await new Promise((resolve, reject) => {
  const timer = setTimeout(() => reject(new Error("socket did not open")), 3000);
  live.on("message", (d) => frames.push(JSON.parse(String(d))));
  live.on("open", () => {
    clearTimeout(timer);
    resolve();
  });
  live.on("error", (e) => {
    clearTimeout(timer);
    reject(e);
  });
});
await new Promise((r) => setTimeout(r, 120));
t.equal(frames.length, 1, "the client got exactly one snapshot on connect");
t.equal(app.hub.clientCount, 1, "the hub counts the connected client");

const put = await fetch(`${base}/api/tiles`, {
  method: "PUT",
  headers: { "content-type": "application/json", cookie, origin: base },
  body: JSON.stringify({ tiles: [{ kind: "control", verb: "mute-toggle", label: "Mute" }] }),
});
t.equal(put.status, 200, "a tile change is accepted");
await new Promise((r) => setTimeout(r, 250));

t.ok(frames.length >= 2, `a change broadcasts a new snapshot (frames: ${frames.length})`);
const latest = frames.at(-1);
t.equal(latest.tiles.length, 1, "the broadcast snapshot carries the new tile");
t.equal(latest.tiles[0].verb, "mute-toggle", "the broadcast snapshot carries the correct tile");

// The check for running apps hangs. The Android app gives up on an answer after 8 seconds.
let releaseCheck;
stuckCheck = new Promise((r) => { releaseCheck = r; });
const beforeSave = app.hub.broadcast(); // This update started before the save.
await new Promise((r) => setTimeout(r, 60));
const savedWhileStuck = await Promise.race([
  fetch(`${base}/api/tiles`, {
    method: "PUT",
    headers: { "content-type": "application/json", cookie, origin: base },
    body: JSON.stringify({ tiles: [{ kind: "control", verb: "volume-up", label: "Louder" }] }),
  }).then((r) => r.status),
  new Promise((r) => setTimeout(r, 5000, "no answer")),
]);
t.equal(savedWhileStuck, 200, "a finished save is answered although the update for the phones hangs");
const framesAtAnswer = frames.length;
stuckCheck = null;
releaseCheck();
await beforeSave;
await new Promise((r) => setTimeout(r, 250));
t.ok(frames.length > framesAtAnswer, "the phones still get that update afterwards");
t.ok(frames.slice(framesAtAnswer).every((f) => f.tiles[0].verb === "volume-up"), "an update that started before the save never brings the old layout back");

// The app was closed on the PC, so a phone acting on its old list is told, and
// every phone gets the current one.
RUNNING = "[]";
const framesBeforeStale = frames.length;
const stale = await fetch(`${base}/api/apps/focus`, {
  method: "POST",
  headers: { "content-type": "application/json", cookie, origin: base },
  body: JSON.stringify({ pid: 4812 }),
});
t.equal(stale.status, 404, "focusing an app that was closed on the PC is refused");
await new Promise((r) => setTimeout(r, 250));
t.equal(frames.length, framesBeforeStale + 1, "a phone with an outdated list triggers one fresh snapshot");
t.equal(frames.at(-1).running.length, 0, "the fresh snapshot no longer lists the closed app");


live.close();
await new Promise((r) => setTimeout(r, 100));

await app.hub.close();
app.server.closeAllConnections?.();
await new Promise((r) => app.server.close(r));
await rm(dir, { recursive: true, force: true });

// ---- overlapping updates: every phone must end up with the current state ----
// Reading the state takes time, and it can look at the PC early or late in that time.
let paired = true, current = 0, gate = null, looksLate = false, reads = 0, active = 0, overlapped = false, unreadable = false;
const pause = (ms = 60) => new Promise((r) => setTimeout(r, ms));
const raceServer = createServer();
const hub = createSyncHub({ server: raceServer, isAuthorized: () => paired, getState: async () => {
  reads += 1;
  if (active) overlapped = true;
  active += 1;
  try {
    const early = current;
    await gate;
    if (unreadable) throw new Error("state cannot be read");
    return { value: looksLate ? current : early };
  } finally { active -= 1; }
} });
await new Promise((r) => raceServer.listen(0, "127.0.0.1", r));
async function phone() {
  const ws = new WebSocket(`ws://127.0.0.1:${raceServer.address().port}`), seen = [];
  ws.on("message", (d) => seen.push(JSON.parse(String(d)).value));
  await new Promise((resolve, reject) => { ws.on("open", resolve); ws.on("error", reject); });
  return { ws, seen };
}
/** Hold back the reads that start now; later ones run freely. */
function hold() {
  let release;
  gate = new Promise((r) => { release = r; });
  return { laterReadsRunFreely() { gate = null; }, release };
}
const first = await phone();
await pause();

let held = hold();
const slow = hub.broadcast();
await pause();
held.laterReadsRunFreely();
current = 1;
const quick = hub.broadcast();
await pause();
held.release();
await Promise.all([slow, quick]);
await pause();
t.equal(first.seen.at(-1), 1, "an older snapshot never replaces a newer one on the phone");

// The held read looks at the PC last, so it carries the newest state although it started first.
looksLate = true;
held = hold();
const lateLook = hub.broadcast();
await pause();
held.laterReadsRunFreely();
current = 2;
const between = hub.broadcast();
await pause();
current = 3;
held.release();
await Promise.all([lateLook, between]);
await pause();
t.equal(first.seen.at(-1), 3, "a snapshot that was read last is not thrown away");
looksLate = false;

// A phone connects while something changes on the PC.
held = hold();
const second = await phone();
await pause();
held.laterReadsRunFreely();
current = 4;
const change = hub.broadcast();
await pause();
held.release();
await change;
await pause();
t.equal(second.seen.at(-1), 4, "the first snapshot of a new connection never replaces a newer one");
t.equal(first.seen.at(-1), 4, "phones that were already connected get the change too");
t.ok(!overlapped, "the state is read by one update at a time");

// The pairing ends while a new connection waits for its first snapshot.
held = hold();
const expired = await phone();
await pause();
paired = false;
held.laterReadsRunFreely();
held.release();
await pause();
t.deepEqual(expired.seen, [], "a phone whose pairing ended gets no first snapshot");
expired.ws.terminate();
paired = true;

held = hold();
const busy = hub.broadcast();
await pause();
const before = reads;
held.laterReadsRunFreely();
const waiting = Array.from({ length: 5 }, () => hub.broadcast());
held.release();
await Promise.all([busy, ...waiting]);
t.equal(reads - before, 1, "updates that wait share one fresh read");

unreadable = true;
t.equal(await hub.broadcast().catch(() => "failed"), 0, "a failed read never turns a finished action into an error");
unreadable = false;
current = 5;
await hub.broadcast();
await pause();
t.equal(first.seen.at(-1), 5, "updates continue after a failed read");
first.ws.close(); second.ws.close();
await hub.close();
await new Promise((r) => raceServer.close(r));

t.done("sync verification passed");
