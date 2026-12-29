/** One lasting music helper instead of a new process for every check, with today's check as the safety net. */
import { EventEmitter } from "node:events";
import { spawn } from "node:child_process";
import { PassThrough } from "node:stream";
import { mock } from "node:test";
import { createChecker } from "./lib/assert.mjs";
import { createMediaWatch } from "../src/platform/media-watch.js";
import { createProvider } from "../src/platform/index.js";
import { createWindowsProvider } from "../src/platform/windows.js";

const t = createChecker("media-watch");
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));
const song = (title) => JSON.stringify({ title, artist: "Artist", playing: true });

/** A helper under test control: it answers nothing by itself. */
class FakeHelper extends EventEmitter {
  stdin = new PassThrough(); stdout = new PassThrough(); stderr = new PassThrough();
  killed = false; inputClosed = false;
  constructor({ obedient = true } = {}) {
    super();
    this.stdin.resume();
    this.stdin.on("end", () => { this.inputClosed = true; if (obedient) this.exit(0); });
  }
  say(text) { this.stdout.write(text); return sleep(5); }
  exit(code) { if (!this.gone) { this.gone = true; setImmediate(() => this.emit("close", code)); } }
  kill() { this.killed = true; this.exit(null); }
}
function setup({ helpers = () => new FakeHelper(), ...options } = {}) {
  const started = []; let checks = 0, clock = 0;
  const watch = createMediaWatch({
    start: () => { const helper = helpers(started.length); started.push(helper); return helper; },
    fallback: async () => { checks++; return song("from the old check"); },
    now: () => clock, idleMs: 60, firstMs: 60, silentMs: 80, stopMs: 40, retryMs: 60_000, ...options,
  });
  return { watch, started, get checks() { return checks; }, pass: (ms) => { clock += ms; } };
}

{
  const s = setup();
  t.equal(s.started.length, 0, "no helper runs before the first dock asks");
  const both = Promise.all([s.watch.read(), s.watch.read()]);
  t.equal(s.started.length, 1, "two phones share one helper");
  await s.started[0].say(song("First") + "\n");
  t.deepEqual(await both, [song("First"), song("First")], "both get the first answer");
  await s.started[0].say(song("Second").slice(0, 10));
  t.equal(await s.watch.read(), song("First"), "half a line changes nothing");
  await s.started[0].say(song("Second").slice(10) + "\r\n\n");
  t.equal(await s.watch.read(), song("Second"), "a change is there at the next question");
  await s.started[0].say("\n{}\n");
  t.equal(await s.watch.read(), "{}", "music that ended");
  t.equal(s.started.length, 1, "still the same helper");
  t.equal(s.checks, 0, "the old check was never needed");

  await sleep(100);
  t.ok(s.started[0].inputClosed && !s.started[0].killed, "after the last dock closed, the helper is asked to end");
  const again = s.watch.read();
  t.equal(s.started.length, 2, "the next dock starts a new one at once");
  await s.started[1].say(song("Third") + "\n");
  t.equal(await again, song("Third"), "which answers");
  s.watch.dispose();
  await sleep(10);
  t.ok(s.started[1].inputClosed, "closing WinDock ends the helper");
  t.equal(await s.watch.read(), song("from the old check"), "a late question starts no new helper");
  t.equal(s.started.length, 2, "really none");
}
{
  const s = setup({ helpers: () => new FakeHelper({ obedient: false }) });
  const first = s.watch.read(); await s.started[0].say("{}\n"); await first;
  await sleep(160);
  t.ok(s.started[0].killed, "a helper that ignores the request to end is stopped");
}
{
  // Problems before the first answer: the old check answers, and no helper is started again right away.
  for (const [name, fail] of Object.entries({
    "ends at once (an old helper without this command)": (helper) => helper.exit(1),
    "cannot be started": (helper) => helper.emit("error", Object.assign(new Error("spawn"), { code: "ENOENT" })),
    "never answers": () => {},
    "floods its output": (helper) => helper.stdout.write("x".repeat(600 * 1024)),
    "sends a line that is too long": (helper) => helper.stdout.write(song("x".repeat(600 * 1024)) + "\n"),
  })) {
    const s = setup({ idleMs: 1000 });
    const answer = s.watch.read(); fail(s.started[0]);
    t.equal(await answer, song("from the old check"), `helper ${name}: the old check answers`);
    t.equal(await s.watch.read(), song("from the old check"), `helper ${name}: and keeps answering`);
    t.equal(s.started.length, 1, `helper ${name}: no rush of new helpers`);
    s.pass(60_001);
    const later = s.watch.read();
    t.equal(s.started.length, 2, `helper ${name}: tried again after a minute`);
    await s.started[1].say(song("Back") + "\n");
    t.equal(await later, song("Back"), `helper ${name}: and used again`);
    s.watch.dispose();
  }
  const s = setup({ helpers: () => { throw new Error("spawn refused"); } });
  t.equal(await s.watch.read(), song("from the old check"), "even a refused start only means the old check");
}
{
  // Right after a PC starts, the connection (5 s), the song (5 s) and its cover (3 s) can all be slow.
  mock.timers.enable({ apis: ["setTimeout"] });
  try {
    const soon = () => new Promise(setImmediate);
    const slow = setup({ firstMs: undefined, idleMs: undefined });
    const answer = slow.watch.read();
    mock.timers.tick(13_000); await soon();
    slow.started[0].stdout.write(song("Slow") + "\n");
    t.equal(await answer, song("Slow"), "a slow start is waited for");
    t.equal(slow.checks, 0, "without a second check");
    slow.watch.dispose();
    const hanging = setup({ firstMs: undefined, idleMs: undefined });
    const instead = hanging.watch.read();
    mock.timers.tick(15_000);
    t.equal(await instead, song("from the old check"), "but not for ever");
    t.ok(hanging.started[0].killed, "and the hanging helper is stopped");
  } finally { mock.timers.reset(); }
}
{
  // Windows' media service can hang. Then every check hangs, so there must never be more than one.
  let checks = 0, finish;
  const s = setup({ helpers: () => { throw new Error("spawn refused"); },
    fallback: () => { checks++; return new Promise((resolve, reject) => { finish = { resolve, reject }; }); } });
  const phones = [s.watch.read(), s.watch.read(), s.watch.read()];
  await sleep(5);
  t.equal(checks, 1, "three phones share one old check");
  finish.resolve("{}");
  t.deepEqual(await Promise.all(phones), ["{}", "{}", "{}"], "and its answer");
  const failing = [s.watch.read(), s.watch.read()].map((answer) => answer.catch((error) => error.message));
  await sleep(5);
  finish.reject(new Error("timed out"));
  t.deepEqual(await Promise.all(failing), ["timed out", "timed out"], "its failure reaches both, for the log");
  const after = s.watch.read();
  await sleep(5);
  t.equal(checks, 3, "the next question checks again");
  finish.resolve("{}"); await after;
}
{
  const s = setup();
  const first = s.watch.read(); await s.started[0].say(song("Old") + "\n"); await first;
  s.pass(1000); s.started[0].exit(2); await sleep(10);
  t.equal(await s.watch.read(), song("from the old check"), "a helper that died early: old check, not its last song");
  s.pass(60_001);
  const next = s.watch.read(); await s.started[1].say(song("New") + "\n"); await next;
  s.pass(120_000); s.started[1].exit(2); await sleep(10);
  const third = s.watch.read();
  t.equal(s.started.length, 3, "a helper that worked for a while is replaced at once");
  await s.started[2].say(song("Newer") + "\n");
  t.equal(await third, song("Newer"), "and the new one answers");
  s.watch.dispose();
}
{
  const s = setup({ idleMs: 1000 });
  const first = s.watch.read(); await s.started[0].say(song("Stuck") + "\n"); await first;
  for (let i = 0; i < 6; i++) { await sleep(30); await s.started[0].say("\n"); }
  t.equal(await s.watch.read(), song("Stuck"), "empty lines show that the helper is alive");
  await sleep(120);
  t.ok(s.started[0].killed, "a silent helper is stopped");
  t.equal(await s.watch.read(), song("from the old check"), "and its old song is not shown");
  s.watch.dispose();
}
{
  // Real processes and pipes, with Node.js in the helper's place.
  const source = `process.stdout.write('{"title":"R\\u00e9al","artist":"A","playing":true}\\n'); process.stdin.resume(); process.stdin.on("end", () => process.exit(0));`;
  let child, checks = 0;
  const provider = createWindowsProvider({ helperPath: "helper",
    exec: async () => { checks++; return { stdout: "{}" }; },
    mediaSpawn: (file, args, options) => {
      t.deepEqual([file, ...args], ["helper", "media-watch"], "the provider starts the lasting helper");
      t.ok(options.shell === false && options.windowsHide === true, "without a shell or a window");
      return child = spawn(process.execPath, ["-e", source], options);
    } });
  t.deepEqual(await provider.nowPlaying(), { title: "R\u00e9al", artist: "A", playing: true }, "a real helper answers");
  t.deepEqual(await provider.nowPlaying(), { title: "R\u00e9al", artist: "A", playing: true }, "and again from the same process");
  t.equal(checks, 0, "without the old check");
  const closed = new Promise((resolve) => child.once("close", resolve));
  child.ref(); // Only this test waits for the end; WinDock itself is not kept open by its helper.
  provider.media.dispose();
  t.equal(await closed, 0, "and ends cleanly");
}
t.equal(createWindowsProvider({ helperPath: "helper", exec: async () => ({ stdout: "{}" }) }).media, undefined, "a provider for tests starts nothing");
t.equal(createProvider({ os: "win32", exec: async () => ({ stdout: "{}" }) }).media, undefined, "nor one with its own exec");
t.equal(typeof createProvider({ os: "win32" }).media?.read, "function", "the real Windows host uses the lasting helper");
t.done("media-watch verification passed");
