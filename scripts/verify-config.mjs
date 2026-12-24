/** The saved dock survives crashes, damaged files and simultaneous saves. */
import { mkdir, mkdtemp, readFile, rm, rmdir, truncate, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createChecker } from "./lib/assert.mjs";
import { createConfigStore } from "../src/config.js";

const t = createChecker("config");
const dir = await mkdtemp(join(tmpdir(), "windock-config-"));
const tiles = (count, prefix = "app") => Array.from({ length: count }, (_, i) =>
  ({ kind: "app", id: `${prefix}${i}`, target: `C:\\Apps\\${prefix}${i}.exe`, label: `${prefix} ${i}` }));
const ids = (config) => config.tiles.map((tile) => tile.id).join(",");
/** A new store reads the disk, like WinDock does after a restart. */
const restart = (path) => createConfigStore({ path });
const quietly = async (work) => {
  const write = process.stderr.write; let output = "";
  process.stderr.write = (text) => { output += text; return true; };
  try { return { result: await work(), output }; } finally { process.stderr.write = write; }
};

try {
  // ---- first run ----
  const path = join(dir, "config.json");
  t.equal((await restart(path).load()).tiles.length, 0, "a first run starts with an empty dock");

  // ---- two phones saving at the same moment ----
  const store = restart(path);
  let failures = 0;
  for (let round = 0; round < 40; round++) {
    const results = await Promise.allSettled([store.save({ tiles: tiles(3, "first") }), store.save({ tiles: tiles(3, "last") })]);
    failures += results.filter((result) => result.status === "rejected").length;
  }
  t.equal(failures, 0, "simultaneous saves all succeed");
  t.equal(ids(await store.load()), "last0,last1,last2", "the last save wins in memory");
  t.equal(ids(await restart(path).load()), "last0,last1,last2", "the last save wins on disk");

  // ---- a damaged file is not an empty dock ----
  await store.save({ tiles: tiles(20) });
  const complete = await readFile(path);
  for (const [name, damage] of [
    ["cut short", () => truncate(path, Math.floor(complete.length / 2))],
    ["filled with zeros by a power cut", () => writeFile(path, Buffer.alloc(complete.length))],
    ["emptied", () => truncate(path, 0)],
    ["missing its tile list", () => writeFile(path, '{"version":1}')],
  ]) {
    await damage();
    const damaged = await readFile(path);
    const { result, output } = await quietly(() => restart(path).load());
    t.equal(result.tiles.length, 20, `a config ${name} is restored from the backup`);
    t.ok(output.includes("damaged"), `a config ${name} is reported on the PC`);
    t.ok(damaged.equals(await readFile(`${path}.damaged`).catch(() => Buffer.from("missing"))), `a config ${name} is kept for recovery`);
    await writeFile(path, complete);
  }

  // Without a backup the dock starts empty, but the old file must stay recoverable.
  const alone = join(dir, "alone.json");
  await writeFile(alone, complete.subarray(0, complete.length - 10));
  const lone = restart(alone);
  t.equal((await quietly(() => lone.load())).result.tiles.length, 0, "a damaged config without a backup starts empty");
  await lone.save({ tiles: tiles(1) });
  t.ok((await readFile(`${alone}.damaged`, "utf8").catch(() => "")).includes("app19"), "the next save does not destroy the damaged dock");

  // ---- a file that cannot be read right now is not an empty dock either ----
  const busy = join(dir, "busy.json");
  await mkdir(busy); // Reading a directory fails like a file locked by another program.
  const blocked = restart(busy);
  await t.rejects(() => blocked.load(), "an unreadable config is an error, not an empty dock");
  await rmdir(busy);
  await writeFile(busy, complete);
  t.equal((await blocked.load()).tiles.length, 20, "the dock is back once the file can be read again");
} finally {
  await rm(dir, { recursive: true, force: true });
}

t.done("config verification passed");
