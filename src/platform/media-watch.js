/**
 * Keeps one music helper running while a dock is open.
 *
 * An open dock asks for the current song every two seconds. Starting a program for each
 * question kept the PC busy all the time, so the helper stays and prints a line whenever
 * the music changes. If it can't be used, the old check answers instead: the dock must
 * never lose its music card because of an optimization.
 */

const MAX_LINE = 512 * 1024; // A song with its cover needs less than 130 KB.

/**
 * @param {object} opts
 * @param {() => import("node:child_process").ChildProcess} opts.start starts the helper
 * @param {() => Promise<string>} opts.fallback one check with a separate process
 * @param {number} [opts.idleMs] stop the helper this long after the last question
 * @param {number} [opts.firstMs] longest wait for the first line; Windows may need 13 seconds for connection, song and cover
 * @param {number} [opts.silentMs] the helper prints an empty line every ten seconds; longer silence means it hangs
 * @param {number} [opts.stopMs] time to end by itself before it is stopped
 * @param {number} [opts.retryMs] pause before a helper that failed is tried again
 */
export function createMediaWatch({ start, fallback, idleMs = 30_000, firstMs = 15_000, silentMs = 30_000, stopMs = 2000, retryMs = 60_000, now = Date.now }) {
  let worker = null, retryAt = 0, idleTimer = null, disposed = false, checking = null;

  // Windows' media service can hang, and each check with it: never have more than one waiting.
  const checkOnce = () => checking ??= fallback().finally(() => { checking = null; });

  function launch() {
    const child = start();
    const startedAt = now();
    const self = { latest: null, stop };
    let buffer = "", ended = false, aliveTimer = null, resolveFirst, rejectFirst;
    self.first = new Promise((resolve, reject) => { resolveFirst = resolve; rejectFirst = reject; });
    self.first.catch(() => {}); // Nobody may be waiting any more.

    function end() {
      if (ended) return false;
      ended = true;
      clearTimeout(aliveTimer);
      if (worker === self) worker = null;
      rejectFirst(new Error("Music helper ended"));
      return true;
    }
    function fail() {
      if (!end()) return;
      // One that worked for a while may be replaced at once; a broken one must not be started again and again.
      if (self.latest === null || now() - startedAt < retryMs) retryAt = now() + retryMs;
      child.kill();
    }
    function stop() {
      if (!end()) return;
      child.stdin.end();
      const timer = setTimeout(() => child.kill(), stopMs);
      timer.unref();
      child.once("close", () => clearTimeout(timer));
    }

    child.once("error", fail);
    child.once("close", fail);
    child.stdin.on("error", () => {});
    child.stderr.resume();
    child.stdout.setEncoding("utf8");
    child.stdout.on("data", (text) => {
      if (ended) return;
      const lines = (buffer + text).split("\n");
      buffer = lines.pop();
      if ([...lines, buffer].some((entry) => entry.length > MAX_LINE)) return fail();
      if (!lines.length) return;
      clearTimeout(aliveTimer);
      aliveTimer = setTimeout(fail, silentMs);
      aliveTimer.unref();
      const line = lines.map((entry) => entry.trim()).findLast(Boolean);
      if (!line) return;
      if (self.latest === null) {
        // A running helper alone must not keep the process open.
        for (const handle of [child, child.stdin, child.stdout, child.stderr]) handle.unref?.();
      }
      self.latest = line;
      resolveFirst(line);
    });
    aliveTimer = setTimeout(fail, firstMs);
    return self;
  }

  return {
    /** The newest line of the helper, or the answer of the old check. */
    async read() {
      if (!disposed) {
        clearTimeout(idleTimer);
        idleTimer = setTimeout(() => worker?.stop(), idleMs);
        idleTimer.unref();
        if (!worker && now() >= retryAt) {
          try { worker = launch(); } catch { retryAt = now() + retryMs; }
        }
        try { if (worker) return worker.latest ?? await worker.first; } catch { /* use the old check */ }
      }
      return checkOnce();
    },
    dispose() {
      disposed = true;
      clearTimeout(idleTimer);
      worker?.stop();
    },
  };
}
