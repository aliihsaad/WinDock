/** Safe log lines: enough to find a problem, never what the user typed, opened or played. */
import { mkdtemp, readFile, rm } from "node:fs/promises";
import { spawnSync } from "node:child_process";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { createChecker } from "./lib/assert.mjs";
import { createDiagnostics, describeError } from "../src/diagnostics.js";
import { createApp } from "../server.js";
import { createConfigStore } from "../src/config.js";
import { createWindowsProvider } from "../src/platform/windows.js";

const t = createChecker("diagnostics");

// A failed helper call as createExec reports it: message and cmd hold the whole command line.
const helperError = (extra) => Object.assign(new Error("Command failed: C:\\Users\\Jane\\WinDockHelper.exe launch C:\\Users\\Jane\\Private.lnk"),
  { cmd: "C:\\Users\\Jane\\WinDockHelper.exe launch C:\\Users\\Jane\\Private.lnk", ...extra });
t.equal(describeError(helperError({ code: 2, stderr: "focus: Windows refused to bring the window forward\r\nmore" })),
  "exit 2: focus: Windows refused to bring the window forward", "exit code and the helper's first line");
t.equal(describeError(helperError({ code: 2, stderr: "" })), "exit 2", "no output from the helper");
t.equal(describeError(helperError({ code: null, killed: true, signal: "SIGTERM", stderr: "" })), "timed out", "a killed helper timed out");
t.equal(describeError(helperError({ code: "ENOENT", stderr: "" })), "ENOENT", "a missing helper");
t.equal(describeError(new Error("invalid folder result")), "Error: invalid folder result", "a plain error");
t.equal(describeError(Object.assign(new Error("EBUSY: resource busy, open 'C:\\Users\\Jane\\config.json'"), { code: "EBUSY" })),
  "Error EBUSY: EBUSY: resource busy, open <text>", "quoted file names are removed");
t.equal(describeError(new Error("outer", { cause: helperError({ code: 5, stderr: "denied" }) })), "Error: outer (exit 5: denied)", "the cause is included");
t.equal(describeError("text"), "unknown error", "thrown values that are no errors are never printed");
t.equal(describeError(undefined), "unknown error", "missing error");
const loop = new Error("loop"); loop.cause = loop;
t.ok(describeError(loop).length < 400, "a cause that points to itself ends");

const secret = "My Secret Song";
let parseError;
try { JSON.parse(`{"title":"${secret}","artist":"x}`); } catch (error) { parseError = error; }
for (const [name, error] of Object.entries({
  "unreadable JSON": parseError,
  "Windows path": new Error(`could not open C:\\Users\\Jane\\${secret}.mp3 now`),
  "network path": new Error(`could not open \\\\nas\\music\\${secret}.mp3`),
  "Linux path": new Error(`could not open /home/jane/${secret}.mp3`),
  "double quotes": new Error(`window "${secret}" is gone`),
  "single quotes": new Error(`window '${secret}' is gone`),
  "curly quotes": new Error(`window \u201c${secret}\u201d is gone`),
  "link": new Error(`cannot reach https://example.com/${secret.replaceAll(" ", "-")}`),
  "helper output": helperError({ code: 2, stderr: `cannot find "C:\\Users\\Jane\\${secret}.mp3"` }),
})) {
  const text = describeError(error);
  t.ok(!/Secret|Song|Jane|jane|nas/.test(text), `${name} stays private: ${text}`);
  t.ok(text.length > 4 && text.length <= 400, `${name} still says something: ${text}`);
}
t.ok(!describeError(new Error("code 482913 is wrong")).includes("482913"), "pairing codes are removed");
t.ok(describeError(new Error("listen EADDRINUSE: address already in use :::8620")).includes("8620"), "ports stay readable");

{
  const lines = []; let now = 0;
  const log = createDiagnostics({ write: (line) => lines.push(line), now: () => now });
  log.failure("POST /api/apps/focus", new Error("refused"));
  log.failure("POST /api/apps/focus", new Error("refused"));
  t.deepEqual(lines, ["log: POST /api/apps/focus failed: Error: refused"], "a repeated failure is written once");
  log.failure("POST /api/apps/focus", new Error("other"));
  t.equal(lines.length, 2, "a different reason is written");
  now = 10 * 60_000 + 1;
  log.failure("POST /api/apps/focus", new Error("refused"));
  t.equal(lines.length, 3, "after ten minutes it is written again");
  for (let i = 0; i < 1000; i++) log.failure("GET /api/state", new Error(`n${"x".repeat(i % 300)}${i}`));
  t.ok(lines.length < 200, `changing messages cannot flood the log (${lines.length})`);
}

// The routes: what a phone sees stays the same, the PC's log gets the reason.
const directory = await mkdtemp(join(tmpdir(), "windock-diagnostics-"));
try {
  const lines = [];
  const provider = createWindowsProvider({ helperPath: "helper", exec: async (file, args) => {
    if (args[0] === "running") return { stdout: JSON.stringify([{ Id: 7, Handle: 9, ProcessName: "notepad", MainWindowTitle: secret, Path: "C:\\Windows\\notepad.exe" }]) };
    throw helperError({ code: 2, stderr: "focus: Windows refused to bring the window forward" });
  } });
  const host = await createApp({ provider, configStore: createConfigStore({ path: join(directory, "config.json") }),
    diagnostics: createDiagnostics({ write: (line) => lines.push(line) }) });
  await new Promise((resolve) => host.server.listen(0, "127.0.0.1", resolve));
  const call = async (path, body) => {
    const response = await fetch(`http://127.0.0.1:${host.server.address().port}${path}`, body === undefined ? {} :
      { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(body) });
    return { status: response.status, json: await response.json() };
  };
  t.ok(/^[0-9a-f-]{36}\s*$/.test(await readFile(join(directory, "config.json.host-id"), "utf8").catch(() => "")), "the test keeps its state in its own folder");
  const failed = await call("/api/apps/focus", { pid: 7 });
  t.equal(failed.status, 500, "the phone still gets a server error");
  t.deepEqual(failed.json, { error: "internal error" }, "and no details");
  t.ok(lines.includes("log: POST /api/apps/focus failed: exit 2: focus: Windows refused to bring the window forward"), `the log has the reason: ${lines}`);
  await call("/api/nowplaying");
  t.ok(lines.some((line) => line.startsWith("log: music check failed: exit 2")), "a swallowed music error is logged");
  const before = lines.length;
  await call("/api/apps/focus", { pid: "x" });
  await call("/api/unknown/My-Secret-Song");
  t.equal(lines.length, before, "wrong requests from a phone are no failures");
  t.ok(!lines.join().includes("Secret"), "no window title in the log");
  await Promise.all([host.hub.close(), host.inputHub.close()]);
  await new Promise((resolve) => host.server.close(resolve));

  // A real crash in a real process: reason and place, but no private text, and exit code 1.
  const moduleUrl = pathToFileURL(join(import.meta.dirname, "..", "src", "diagnostics.js")).href;
  for (const [kind, code] of [["exception", `setTimeout(() => { throw new TypeError("cannot open 'C:/Users/Jane/${secret}.mp3'"); }, 5)`],
    ["rejection", `Promise.reject(new TypeError("cannot open 'C:/Users/Jane/${secret}.mp3'"))`]]) {
    const result = spawnSync(process.execPath, ["--input-type=module", "-e",
      `import { installCrashLog } from ${JSON.stringify(moduleUrl)}; installCrashLog(); ${code}; setInterval(() => {}, 1000);`], { encoding: "utf8", timeout: 10_000 });
    t.equal(result.status, 1, `${kind}: the process ends with an error`);
    t.ok(result.stderr.startsWith("log: crash: TypeError: cannot open <text>"), `${kind}: the reason is named: ${result.stderr}`);
    t.ok(/log: crash: at /.test(result.stderr), `${kind}: the place is named`);
    t.ok(!/Jane|Secret/.test(result.stderr), `${kind}: nothing private: ${result.stderr}`);
  }
} finally { await rm(directory, { recursive: true, force: true }); }

t.done("diagnostics verification passed");
