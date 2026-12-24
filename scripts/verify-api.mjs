/** G9: the HTTP API serves its documented routes under a live server. */
import { mkdtemp, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { request, Agent } from "node:http";
import { createChecker } from "./lib/assert.mjs";
import { createApp } from "../server.js";
import { createWindowsProvider } from "../src/platform/windows.js";
import { createConfigStore } from "../src/config.js";
import { createLockout } from "../src/auth.js";
import { hostIdentity } from "../src/host-identity.js";
import { openApp } from "../public/launcher.js";

const t = createChecker("api");
const PIN = "432187";

const INSTALLED = JSON.stringify([
  { name: "Firefox", target: "C:\\Apps\\firefox.exe", args: "", icon: "", source: "startmenu" },
  { name: "Notepad", target: "C:\\Windows\\notepad.exe", args: "", icon: "", source: "startmenu" },
]);
let heldCheck = null; // Holds back the answer of a check that already looked at the PC.
let RUNNING = JSON.stringify([
  { Id: 4812, ProcessName: "firefox", MainWindowTitle: "FF", Handle: 12, Path: "C:\\Apps\\firefox.exe" },
]);

const helperCalls = [];
const provider = createWindowsProvider({
  helperPath: "H.exe",
  exec: async (file, args) => {
    if (file === "H.exe") {
      if (args[0] === "running") {
        if (RUNNING === null) throw new Error("the helper did not answer");
        const seen = RUNNING;
        await heldCheck;
        return { stdout: seen };
      }
      helperCalls.push(args);
      if (args[0] === "control" && args[1] === "brightness-set") throw new Error("unsupported monitor; private native diagnostics");
      if (args[0] === "nowplaying") return { stdout: '{"title":"Track","artist":"Band","playing":true,"artwork":"data:image/jpeg;base64,/9j/2Q=="}' };
      if (args[0] === "volume") return { stdout: '{"volume":0.5}' };
      if (args[0] === "brightness") return { stdout: '{"displays":[{"percent":30}],"hdrActive":false}' };
      return { stdout: "" };
    }
    const script = args[args.length - 1];
    if (script.includes("WScript.Shell")) return { stdout: INSTALLED };
    return { stdout: '{"cpu":10,"memTotal":100,"memFree":40,"battery":null,"charging":null}' };
  },
});

const dir = await mkdtemp(join(tmpdir(), "windock-api-"));
const configStore = createConfigStore({ path: join(dir, "config.json") });
// Loopback trust would short-circuit every auth check, since these requests
// originate from 127.0.0.1. Disabling it makes the entire suite below exercise
// the real pairing + session path; loopback trust itself is verified separately
// at the end of this file.
const app = await createApp({ provider, configStore, pin: PIN, trustLoopback: false, hostName: "Test Desk PC" });
await new Promise((r) => app.server.listen(0, "127.0.0.1", r));
const port = app.server.address().port;
const base = `http://127.0.0.1:${port}`;

let cookie = "";
async function call(path, { method = "GET", body, origin = base, withCookie = true } = {}) {
  const headers = {};
  if (body) headers["content-type"] = "application/json";
  if (origin) headers.origin = origin;
  if (withCookie && cookie) headers.cookie = cookie;
  const res = await fetch(`${base}${path}`, {
    method,
    headers,
    body: body ? JSON.stringify(body) : undefined,
  });
  const setCookie = res.headers.get("set-cookie");
  if (setCookie) cookie = setCookie.split(";")[0];
  const text = await res.text();
  let json = null;
  try {
    json = JSON.parse(text);
  } catch {
    /* non-JSON response (static asset) */
  }
  return { status: res.status, json, text, headers: res.headers };
}

// ---- public routes ----
const health = await call("/health");
t.equal(health.status, 200, "GET /health is public and returns 200");
t.equal(health.json.ok, true, "health reports ok");
t.equal(health.json.app, "windock", "health identifies WinDock to discovery clients");
t.equal(health.json.hostName, "Test Desk PC", "public health exposes a friendly PC name before pairing");
t.equal(health.json.platform, "windows", "health names the active provider");
t.ok(/^[0-9a-f-]{36}$/.test(health.json.hostId), "health publishes a non-secret host identity");
t.equal(await hostIdentity(configStore.path), health.json.hostId, "identity survives host recreation");
await configStore.save({ tiles: [] });
t.equal(await hostIdentity(configStore.path), health.json.hostId, "dock edits do not replace the host identity");
const otherPath = join(dir, "other.json");
const parallelIds = await Promise.all(Array.from({ length: 5 }, () => hostIdentity(otherPath)));
t.ok(parallelIds.every(id => id === parallelIds[0]), "concurrent starts agree on one persistent identity");
t.ok(parallelIds[0] !== health.json.hostId, "different installations have different identities");
await writeFile(`${otherPath}.host-id`, "invalid\n");
t.ok(/^[0-9a-f-]{36}$/.test(await hostIdentity(otherPath)), "malformed identity file does not break host startup");
t.ok(/^[0-9a-f-]{36}$/.test(await hostIdentity(join(otherPath + '.host-id', 'not-a-directory'))), "unwritable identity storage falls back for this run");

// ---- static ----
const index = await call("/");
t.equal(index.status, 200, "GET / serves the PWA shell");
t.ok(index.text.includes("<title>WinDock</title>"), "the shell carries the app title");
t.equal(index.headers.get("x-content-type-options"), "nosniff", "static responses set nosniff");
const manifest = await call("/manifest.webmanifest");
t.equal(manifest.status, 200, "the manifest is served");
t.ok(manifest.headers.get("content-type").includes("manifest+json"), "manifest content type is correct");
t.equal((await call("/does-not-exist.js")).status, 404, "a missing asset returns 404");
const scene = await fetch(base + "/wallpapers/aurora.webp");
t.equal(scene.status, 200, "background art is served from its folder");
t.equal(scene.headers.get("content-type"), "image/webp", "background art has its type, since responses are nosniff");
t.equal((await call("/../server.js")).status, 404, "traversal above public is refused");

// ---- DNS rebinding: unknown Host names are refused outright ----
function rawStatus(path, host, headers = {}) {
  return new Promise((resolveStatus, reject) => {
    const req = request({ host: "127.0.0.1", port, path, method: "GET", headers: { host, ...headers } }, (res) => {
      res.resume();
      resolveStatus(res.statusCode);
    });
    req.on("error", reject);
    req.end();
  });
}
t.equal(await rawStatus("/api/state", `evil.example:${port}`), 421, "a foreign Host is refused before auth");
t.equal(await rawStatus("/", `evil.example:${port}`), 421, "a foreign Host can't even load the shell");
t.equal(await rawStatus("/health", `localhost:${port}`), 200, "localhost Host is accepted");

// ---- pairing ----
t.equal((await call("/api/auth", { method: "POST", body: { pin: "000000" } })).status, 401, "a wrong pin is refused");
t.equal((await call("/api/auth", { method: "POST", body: { pin: "12" } })).status, 400, "a malformed pin is refused");
t.equal(
  (await call("/api/auth", { method: "POST", body: { pin: PIN }, origin: "http://evil.test" })).status,
  403,
  "a cross-origin pairing attempt is refused",
);
const paired = await call("/api/auth", { method: "POST", body: { pin: PIN } });
t.equal(paired.status, 200, "the correct pin pairs successfully");
t.ok(cookie.startsWith("windock_session="), "pairing issues a session cookie");

// ---- authenticated routes ----
const state = await call("/api/state");
t.equal(state.status, 200, "GET /api/state succeeds when paired");
t.equal(state.json.platform, "windows", "state names the provider");
t.ok(Array.isArray(state.json.tiles), "state carries a tiles array");
t.ok(Array.isArray(state.json.running), "state carries a running array");
t.ok(Array.isArray(state.json.verbs), "state advertises the control verbs");

const installed = await call("/api/apps/installed");
t.equal(installed.status, 200, "GET /api/apps/installed succeeds");
t.equal(installed.json.apps.length, 2, "the installed inventory is returned");

// ---- tiles ----
const put = await call("/api/tiles", {
  method: "PUT",
  body: {
    tiles: [
      { kind: "app", id: "c:/apps/firefox.exe", target: "C:\\Apps\\firefox.exe", label: "Firefox" },
      { kind: "control", verb: "mute-toggle", label: "Mute" },
      { kind: "control", verb: "hack; rm -rf /", label: "Bad" },
    ],
  },
});
t.equal(put.status, 200, "PUT /api/tiles succeeds");
t.equal(put.json.tiles.length, 2, "the hostile tile is dropped on save");
t.ok(put.json.tiles.every((x) => x.verb !== "hack; rm -rf /"), "no hostile verb is persisted");

const after = await call("/api/state");
const ffTile = after.json.tiles.find((x) => x.kind === "app");
t.equal(ffTile.running, true, "a pinned app with a live process is marked running");

// ---- actions ----
const launch = await call("/api/apps/launch", { method: "POST", body: { id: "c:/windows/notepad.exe" } });
t.equal(launch.status, 200, "POST /api/apps/launch succeeds for a known app");
t.deepEqual(helperCalls.at(-1), ["launch", "C:\\Windows\\notepad.exe"], "launch reaches the helper with exact argv");
t.equal((await call("/api/apps/launch", { method: "POST", body: { id: "c:/nope.exe" } })).status, 404,
  "launching an unknown app returns 404");

const focus = await call("/api/apps/focus", { method: "POST", body: { pid: 4812 } });
t.equal(focus.status, 200, "POST /api/apps/focus succeeds for a live pid");
t.deepEqual(helperCalls.at(-1), ["focus", "4812"], "focus reaches the helper with exact argv");
t.equal((await call("/api/apps/focus", { method: "POST", body: { pid: 4812, id: "c:/apps/firefox.exe" } })).status, 200,
  "focus accepts the app id alongside its pid");
t.equal((await call("/api/apps/focus", { method: "POST", body: { pid: 4812, id: "c:/apps/other.exe" } })).status, 404,
  "an app id that does not own the pid is not substituted by another window");
t.equal((await call("/api/apps/focus", { method: "POST", body: { pid: 999999 } })).status, 404,
  "focusing a dead pid returns 404");
t.equal((await call("/api/apps/focus", { method: "POST", body: { pid: -1 } })).status, 400,
  "a negative pid is rejected");
t.equal((await call("/api/apps/focus", { method: "POST", body: { pid: "4812; id" } })).status, 400,
  "a non-numeric pid is rejected");

// ---- tapping a tile when the phone's list of running apps is out of date ----
// The client's own request helper reports failures as errors carrying the status.
const phoneApi = async (path, { method, body }) => {
  const res = await call(path, { method, body: JSON.parse(body) });
  if (res.status !== 200) throw Object.assign(new Error(res.json.error), { status: res.status });
  return res.json;
};
const firefox = { id: "c:/apps/firefox.exe", pid: 4812 };
t.equal(await openApp(firefox.id, firefox, phoneApi), "focused", "tapping an app that is still running brings it forward");
t.deepEqual(helperCalls.at(-1), ["focus", "4812"], "a running app is focused, not started twice");
// The app was restarted on the PC: same app, new pid. The phone still sends the old one.
const restarted = { ...firefox, pid: 1111 };
t.equal(await openApp(firefox.id, restarted, phoneApi), "focused", "tapping an app that was restarted on the PC brings it forward");
t.deepEqual(helperCalls.at(-1), ["focus", "4812"], "the restarted app is focused by its current pid, not opened a second time");
const beforeClose = helperCalls.filter((c) => c[0] === "close").length;
t.equal((await call("/api/apps/close", { method: "POST", body: { pid: 1111, id: firefox.id } })).status, 404,
  "close never picks another process than the one the phone asked for");
t.equal(helperCalls.filter((c) => c[0] === "close").length, beforeClose, "nothing is closed for an outdated pid");
const stillRunning = RUNNING;
RUNNING = "[]"; // Closed on the PC; this phone has not heard about it yet.
t.equal(await openApp(firefox.id, firefox, phoneApi), "opened", "tapping an app that was closed on the PC opens it again");
t.deepEqual(helperCalls.at(-1), ["launch", "C:\\Apps\\firefox.exe"], "the closed app is launched with its own target");
t.equal(await openApp(firefox.id, undefined, phoneApi), "opened", "tapping an app that is not running opens it");
RUNNING = stillRunning;
// The check itself fails. That says nothing about whether the app is running.
await call("/api/state"); // The last check that worked saw the app running.
RUNNING = null;
const beforeFailedCheck = helperCalls.length;
t.equal((await call("/api/state")).json.running.length, 1, "a failed check keeps the last known running apps");
await t.rejects(() => openApp(firefox.id, firefox, phoneApi), "a failed check is reported, not mistaken for a closed app");
t.equal(helperCalls.length, beforeFailedCheck, "a failed check never opens a second copy");

// Two checks overlap. The older one answers last and must not become the last known list.
let releaseCheck;
RUNNING = stillRunning;
heldCheck = new Promise((r) => { releaseCheck = r; });
const olderCheck = call("/api/state");
await new Promise((r) => setTimeout(r, 60));
heldCheck = null;
RUNNING = "[]";
await call("/api/state");
releaseCheck();
await olderCheck;
RUNNING = null;
t.deepEqual((await call("/api/state")).json.running, [], "an older check never replaces the last known list");

// A tap that finds the app counts as a check too.
RUNNING = JSON.stringify([{ ...JSON.parse(stillRunning)[0], Id: 5150 }]);
t.equal((await call("/api/apps/focus", { method: "POST", body: { pid: firefox.pid, id: firefox.id } })).json.pid, 5150, "a restarted app is focused");
RUNNING = null;
t.equal((await call("/api/state")).json.running[0]?.pid, 5150, "the list found by a tap is remembered");
RUNNING = stillRunning;
const refused = async (path, options) => {
  if (path === "/api/apps/focus") throw Object.assign(new Error("Windows refused"), { status: 500 });
  return phoneApi(path, options);
};
const beforeRefusal = helperCalls.length;
await t.rejects(() => openApp(firefox.id, firefox, refused), "any other focus failure is reported");
t.equal(helperCalls.length, beforeRefusal, "a failed focus never starts a second copy of a running app");

const control = await call("/api/control", { method: "POST", body: { verb: "volume-set", value: 30 } });
t.equal(control.status, 200, "POST /api/control succeeds for a valid verb");
t.deepEqual(helperCalls.at(-1), ["control", "volume-set", "30"], "control reaches the helper with exact argv");
const brightnessFailure = await call("/api/control", { method: "POST", body: { verb: "brightness-set", value: 50 } });
t.equal(brightnessFailure.status, 503, "unsupported brightness reaches the phone as an actionable failure");
t.ok(brightnessFailure.json.error.includes("DDC/CI"), "brightness API response explains the monitor setting");
t.ok(!brightnessFailure.json.error.includes("private native"), "brightness API response does not disclose native diagnostics");
const originalControl = provider.control;
provider.control = async () => ({ warning: "hdr-active", private: "must not escape" });
t.deepEqual((await call("/api/control", { method: "POST", body: { verb: "brightness-set", value: 50 } })).json,
  { ok: true, verb: "brightness-set", warning: "hdr-active" }, "API forwards only the recognized brightness warning");
t.deepEqual((await call("/api/control", { method: "POST", body: { verb: "volume-up" } })).json,
  { ok: true, verb: "volume-up" }, "other controls cannot carry the HDR warning");
provider.control = async () => ({ warning: "private diagnostics" });
t.deepEqual((await call("/api/control", { method: "POST", body: { verb: "brightness-set", value: 50 } })).json,
  { ok: true, verb: "brightness-set" }, "unknown warning text is not forwarded");
provider.control = originalControl;
t.equal((await call("/api/control", { method: "POST", body: { verb: "nope" } })).status, 400,
  "an unknown verb is rejected");
t.equal((await call("/api/control", { method: "POST", body: { verb: "volume-set", value: 500 } })).status, 400,
  "an out-of-range value is rejected");

const np = await call("/api/nowplaying");
t.equal(np.status, 200, "GET /api/nowplaying succeeds");
t.equal(np.json.nowPlaying.title, "Track", "now playing reports the current title");
t.equal(np.json.nowPlaying.artwork, "data:image/jpeg;base64,/9j/2Q==", "now playing carries artwork through the authenticated API");

const levels = await call("/api/levels");
t.equal(levels.status, 200, "GET /api/levels succeeds");
t.deepEqual(levels.json, { volume: 50, brightness: 30 }, "levels report volume and brightness as percentages");
t.equal((await call("/api/levels", { withCookie: false })).status, 401, "levels need a paired session");

t.equal((await call("/api/stats")).status, 200, "GET /api/stats succeeds");
t.equal((await call("/api/nope")).status, 404, "an unknown API route returns 404");

// ---- CSRF and body limits ----
t.equal(
  (await call("/api/control", { method: "POST", body: { verb: "lock" }, origin: "http://evil.test" })).status,
  403,
  "a cross-origin state change is refused even with a valid session",
);
const big = await fetch(`${base}/api/tiles`, {
  method: "PUT",
  headers: { "content-type": "application/json", cookie, origin: base },
  body: JSON.stringify({ tiles: Array.from({ length: 200000 }, () => ({ kind: "control", verb: "lock" })) }),
});
t.equal(big.status, 413, "an oversized body is refused");
t.equal((await big.json()).error, "body too large", "the entire 413 response arrives without a reset");

// Exercise an upload without Content-Length and reuse exactly one connection.
// The body limit must reject it before persistence and leave the socket usable.
const agent = new Agent({ keepAlive: true, maxSockets: 1 });
function rawCall(method, path, chunks = []) {
  return new Promise((resolve, reject) => {
    const req = request(`${base}${path}`, {
      method, agent, headers: { cookie, origin: base, "content-type": "application/json" },
    }, (res) => {
      const data = [];
      res.on("data", (chunk) => data.push(chunk));
      res.on("error", reject);
      res.on("end", () => resolve({ status: res.statusCode, body: Buffer.concat(data).toString(), reused: req.reusedSocket }));
    });
    req.on("error", reject);
    for (const chunk of chunks) req.write(chunk);
    req.end();
  });
}
try {
  const chunked = await rawCall("PUT", "/api/tiles", Array(20).fill("x".repeat(8192)));
  t.equal(chunked.status, 413, "an oversized chunked body is refused");
  t.equal(JSON.parse(chunked.body).error, "body too large", "chunked rejection has a complete response");
  const following = await rawCall("GET", "/api/tiles");
  t.equal(following.reused, true, "follow-up uses the same keep-alive socket");
  t.equal(following.status, 200, "the next request succeeds on that socket");
  t.equal(JSON.parse(following.body).tiles.length, 2, "rejected uploads do not overwrite tiles");
} finally {
  agent.destroy();
}

const badJson = await fetch(`${base}/api/tiles`, {
  method: "PUT",
  headers: { "content-type": "application/json", cookie, origin: base },
  body: "{not json",
});
t.equal(badJson.status, 400, "a malformed JSON body is refused");
await badJson.arrayBuffer();

// ---- unauthenticated access ----
const saved = cookie;
cookie = "";
const anon = await fetch(`${base}/api/state`, { headers: { origin: base, cookie: "windock_session=bogus" } });
t.equal(anon.status, 401, "an invalid session cannot read state");
await anon.arrayBuffer();
const anonAction = await fetch(`${base}/api/control`, {
  method: "POST",
  headers: { "content-type": "application/json", origin: base, cookie: "windock_session=bogus" },
  body: JSON.stringify({ verb: "shutdown" }),
});
t.equal(anonAction.status, 401, "an invalid session cannot trigger a power action");
await anonAction.arrayBuffer();
cookie = saved;

// ---- the pairing pause also stops requests that were already in flight ----
// A request passes the first lockout check as soon as its headers arrive, then
// waits for its body. If the pause starts in that gap, the PIN still must not
// be tried once the body lands.
const budget = createLockout({ maxFails: 100, globalMaxFails: 3 });
const paused = await createApp({ provider, configStore, pin: PIN, trustLoopback: false, lockout: budget });
await new Promise((r) => paused.server.listen(0, "127.0.0.1", r));
const pbase = `http://127.0.0.1:${paused.server.address().port}`;
const goodBody = JSON.stringify({ pin: PIN });
let slowFinish;
const requestStarted = new Promise((resolve) => paused.server.once("request", resolve));
const slow = new Promise((resolveSlow, reject) => {
  const req = request(`${pbase}/api/auth`, {
    method: "POST",
    headers: { "content-type": "application/json", origin: pbase, "content-length": Buffer.byteLength(goodBody) },
  }, (res) => {
    res.resume();
    res.on("end", () => resolveSlow({ status: res.statusCode, cookie: res.headers["set-cookie"] }));
  });
  req.on("error", reject);
  // Send the headers and half the body now, the rest after the pause starts.
  req.write(goodBody.slice(0, 5));
  slowFinish = () => req.end(goodBody.slice(5));
});
await requestStarted;
for (let i = 0; i < 3; i += 1) {
  const wrong = await fetch(`${pbase}/api/auth`, {
    method: "POST",
    headers: { "content-type": "application/json", origin: pbase },
    body: JSON.stringify({ pin: "000000" }),
  });
  await wrong.arrayBuffer();
}
t.ok(budget.status("10.9.9.9").global, "wrong PINs trip the host-wide pairing pause");
slowFinish();
const late = await slow;
t.equal(late.status, 429, "a correct PIN that was mid-upload when the pause started is refused");
t.ok(!late.cookie, "no session is issued to the in-flight request");
await paused.hub.close();
paused.server.closeAllConnections?.();
await new Promise((r) => paused.server.close(r));

// ---- loopback trust is a real feature: verify it works when enabled ----
const trusting = await createApp({ provider, configStore, pin: PIN, trustLoopback: true });
await new Promise((r) => trusting.server.listen(0, "127.0.0.1", r));
const tport = trusting.server.address().port;
const trusted = await fetch(`http://127.0.0.1:${tport}/api/state`);
t.equal(trusted.status, 200, "loopback is trusted when trustLoopback is enabled");
await trusted.arrayBuffer();
await trusting.hub.close();
trusting.server.closeAllConnections?.();
await new Promise((r) => trusting.server.close(r));

await app.hub.close();
// fetch keeps connections alive; close() alone would wait for them forever.
app.server.closeAllConnections?.();
await new Promise((r) => app.server.close(r));
await rm(dir, { recursive: true, force: true });

t.done("api verification passed");
