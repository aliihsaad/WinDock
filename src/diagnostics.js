/**
 * Safe lines for the PC's log file.
 *
 * The Windows tray writes this process's stderr to a small log that users paste into
 * bug reports. A line may name the action, the kind of error and an exit code, but never
 * what somebody typed, opened, copied or played. When in doubt, text is removed.
 */

import { writeSync } from "node:fs";
import { dirname } from "node:path";
import { pathToFileURL } from "node:url";

const REPEAT_MS = 10 * 60_000;
const MAX_RECENT = 100;
const APP_ROOT = dirname(import.meta.dirname);

/** Remove links, quoted text, pairing codes and everything after the start of a path. */
function scrub(text) {
  return String(text)
    .replace(/\b[a-z][a-z0-9+.-]*:\/\/\S+/gi, "<link>")
    .replace(/"[^"]*"|\u201c[^\u201d]*\u201d|(?<!\w)'[^']*'(?!\w)/g, "<text>")
    // A path can contain spaces, so nobody can tell where it ends: drop the rest of the line.
    .replace(/(?:\b[a-z]:[\\/]|\\\\|(?<![\w:/.<])\/[\w.-]+\/).*$/gim, "<path>")
    .replace(/(?<![\w.])\d{6}(?!\w)/g, "<number>");
}

const firstLine = (text) => String(text ?? "").split(/\r?\n/).map((line) => line.trim()).find(Boolean) || "";

function describe(error, depth) {
  if (!(error instanceof Error)) return "unknown error";
  let text;
  if (typeof error.cmd === "string") {
    // A failed helper: its message repeats the command line, so only the result is used.
    const result = error.killed ? "timed out" : Number.isInteger(error.code) ? `exit ${error.code}` : scrub(error.code || error.signal || "failed");
    const output = scrub(firstLine(error.stderr)).slice(0, 200);
    text = output ? `${result}: ${output}` : result;
  } else {
    const label = `${error.name}${typeof error.code === "string" ? ` ${error.code}` : ""}`;
    // JSON errors quote a piece of the data, cut off anywhere, so it can't be removed reliably.
    text = `${label}: ${error instanceof SyntaxError ? "unreadable data" : scrub(firstLine(error.message)).slice(0, 200)}`;
  }
  return error.cause instanceof Error && depth < 2 ? `${text} (${describe(error.cause, depth + 1)})` : text;
}

export function describeError(error) {
  return describe(error, 0).slice(0, 400);
}

/**
 * Log for failed actions. The default writes nothing, so only a host started by the
 * tray produces extra output.
 */
export function createDiagnostics({ write = () => {}, now = Date.now } = {}) {
  const recent = new Map();
  return {
    /** The dock asks again every few seconds, so the same line is written once in ten minutes. */
    failure(where, error) {
      const line = `log: ${where} failed: ${describeError(error)}`;
      for (const [text, time] of recent) if (now() - time > REPEAT_MS) recent.delete(text);
      if (recent.has(line) || recent.size >= MAX_RECENT) return;
      recent.set(line, now());
      write(line);
    },
  };
}

/** Name the reason and the place of a crash, then end the process as Node.js would. */
export function installCrashLog({ target = process } = {}) {
  const root = pathToFileURL(APP_ROOT).href;
  target.on("uncaughtException", (error) => {
    const places = String(error?.stack || "").split("\n").filter((line) => /^\s+at /.test(line)).slice(0, 6)
      .map((line) => line.trim().replaceAll(`${root}/`, "").replaceAll(`${APP_ROOT}\\`, "").replaceAll(`${APP_ROOT}/`, ""))
      .map((line) => line.replace(/\(?(?:file:\/\/|[A-Za-z]:[\\/]|\/).*$/, "(<path>)"));
    // Pipes are asynchronous on Windows; a normal write could be lost at the exit.
    try { writeSync(2, [describeError(error), ...places].map((line) => `log: crash: ${line}\n`).join("")); } catch { /* nobody listens */ }
    target.exit(1);
  });
}
