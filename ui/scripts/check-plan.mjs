// The Planner's job on the host: goals that change while a plan is being asked for. Run as a check of the build, on a made-up host.
import assert from "node:assert/strict";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { build } from "esbuild";

const dir = mkdtempSync(join(tmpdir(), "check-plan-"));
try {
  const out = join(dir, "plan.mjs");
  // The store is read without a page around it.
  writeFileSync(join(dir, "react.mjs"), "export const useSyncExternalStore = (_, get) => get(); export const useCallback = (f) => f;");
  await build({
    stdin: { contents: 'export * from "./src/data/planStore";', resolveDir: process.cwd(), loader: "ts" },
    bundle: true, format: "esm", platform: "node", outfile: out, logLevel: "error", alias: { react: join(dir, "react.mjs") },
  });
  const kept = new Map();
  globalThis.localStorage = { getItem: (k) => kept.get(k) ?? null, setItem: (k, v) => void kept.set(k, String(v)), removeItem: (k) => void kept.delete(k) };
  globalThis.window = globalThis;
  // One job at a time, like the real one: a new one ends the one before, and nobody knows that one any more.
  let current, count = 0;
  const waiting = [];
  const answer = (body, status = 200) => ({ ok: status < 300, status, json: async () => body });
  const job = (id, finished) => ({ jobId: id, phase: finished ? "done" : "planning", done: 0, total: 1, fraction: finished ? 1 : 0, elapsedMs: 0, finished, result: finished ? { steps: [], totalHours: 1, job: id } : undefined });
  globalThis.fetch = async (path, init) => {
    if (path.endsWith("/lists/defaults")) return answer({ whitelist: [], blacklist: [] });
    if (init?.method === "POST") {
      const id = (current = `job${++count}`);
      await new Promise((go) => waiting.push(go));
      return answer(job(id, false));
    }
    if (init?.method === "DELETE") return answer(undefined, 204);
    return path.endsWith(current) ? answer(job(current, true)) : answer({ error: "gone" }, 404);
  };
  const { addGoalTab, computePlan, cancelPlan, usePlan } = await import(pathToFileURL(out).href);
  const soon = (ms = 20) => new Promise((r) => setTimeout(r, ms));

  // Two goals typed one right after the other, and the first plan's answer comes in last. It left the bar running for good, and no plan.
  addGoalTab([{ id: "a", kind: "level", skill: "mining", target: 40 }]);
  const first = computePlan("1");
  await soon();
  addGoalTab([{ id: "b", kind: "level", skill: "fishing", target: 40 }]);
  const second = computePlan("1");
  await soon();
  waiting[1]();
  await second;
  waiting[0]();
  await first;
  await soon(200);
  assert.equal(usePlan().result?.job, "job2");
  assert.equal(usePlan().status.finished, true);
  assert.equal(usePlan().error, undefined);

  // A job nobody knows of any more says so, without a bar that goes on.
  const third = computePlan("2");
  await soon();
  waiting[2]();
  await third;
  current = "another";
  await soon(200);
  assert.deepEqual([usePlan().status, usePlan().error], [undefined, "gone"]);

  // Cancelled before the host had answered: it stays cancelled.
  const fourth = computePlan("3");
  await soon();
  cancelPlan();
  waiting[3]();
  await fourth;
  await soon(200);
  assert.equal(usePlan().status, undefined);
  console.log("check-plan: ok");
} finally {
  rmSync(dir, { recursive: true, force: true });
}
