// What a plan's fights become in the game: run as a check of the build, on made-up plans.
import assert from "node:assert/strict";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { build } from "esbuild";

const dir = mkdtempSync(join(tmpdir(), "check-queue-"));
try {
  const out = join(dir, "queue.mjs");
  await build({
    stdin: { contents: 'export * from "./src/data/gameQueue"; export * from "./src/data/fightGear"; export * from "./src/screens/plannerFlat";', resolveDir: process.cwd(), loader: "ts" },
    bundle: true, format: "esm", platform: "node", outfile: out, logLevel: "error", jsx: "automatic",
    banner: { js: 'import { createRequire } from "node:module"; const require = createRequire(import.meta.url);' },
  });
  const { gameQueue, gameQueues, fightsIn, geared, needKey, dressing, flattenSteps } = await import(pathToFileURL(out).href);

  const step = (x) => ({ title: "", hours: 1, totalHours: 1, reached: true, kills: 0, droppedBy: [], sources: [], segments: [], skills: [], consumed: [], produced: [], missing: [], fromBank: [], notes: [], children: [], ...x });
  const outfit = (weapon, stance) => ({ gear: [{ slot: "Weapon", id: weapon, name: weapon, stack: false }], stance, stanceName: stance });
  const fight = (id, killsPerHour, ok = true, why) => ({ kind: "enemy", id, name: id, ok, why, killsPerHour });
  const answer = (id, x) => ({ id, worn: fight(id, 100), fits: true, wornRate: 100, wornNet: 100, bestRate: 0, bestNet: 0, ...x });
  const plan = (roots, goals, answers, canDress = true) => {
    const gear = new Map(fightsIn(roots, goals).map((n) => [needKey(n), geared(answers(n), n, canDress)]));
    return { ...gameQueue(roots, goals, gear), needs: fightsIn(roots, goals) };
  };

  // A guild's kill task: the plan searched a loadout for it, and the queue puts on the best it can.
  {
    const roots = [step({ goalId: "mt:a#0", enemy: { id: "Wasp", name: "Angry Wasp" }, kills: 60, loadout: { equipment: {} } })];
    const goals = [{ id: "mt:a#0", kind: "kill", count: 60, task: "a", stance: "MelvorBase:Block" }];
    const q = plan(roots, goals, (n) => answer(n.id, { best: fight(n.id, 120), bestSet: outfit("Sword", "Block"), bestRate: 120 }));
    assert.deepEqual(q.byHand, []);
    assert.equal(q.steps.length, 1);
    assert.equal(q.needs[0].stance, "MelvorBase:Block");
    assert.equal(q.steps[0].set.gear[0].id, "Sword");
    assert.equal(q.steps[0].amount, 60);
    assert.equal(q.steps[0].hours, 0.5);
    assert.deepEqual(q.steps[0].tasks, ["a"]);
    // A queue that can't change gear yet: said why, and not fought in the wrong thing.
    const old = plan(roots, goals, (n) => answer(n.id, { fits: false, best: fight(n.id, 120), bestSet: outfit("Sword", "Block"), bestRate: 120 }), false);
    assert.equal(old.steps.length, 0);
    assert.match(old.byHand[0], /^Fight 60 Angry Wasp \(update the queue/);
    // Nothing safe.
    const no = plan(roots, goals, (n) => answer(n.id, { worn: fight(n.id, 5, false, "It can kill you") }));
    assert.deepEqual(no.byHand, ["Fight 60 Angry Wasp (it can kill you)"]);
  }

  // The same monster for two tasks that ask for something else: one stretch each.
  {
    const roots = [step({ goalId: "1", enemy: { id: "Wolf", name: "Wolf" }, kills: 50 }), step({ goalId: "2", enemy: { id: "Wolf", name: "Wolf" }, kills: 30 }), step({ goalId: "3", enemy: { id: "Wolf", name: "Wolf" }, kills: 20 })];
    const goals = [{ id: "1", kind: "kill", stance: "Stab" }, { id: "2", kind: "kill", stance: "Crush" }, { id: "3", kind: "kill", stance: "Stab" }];
    const q = plan(roots, goals, (n) => answer(n.id, { best: fight(n.id, 100), bestSet: outfit(n.stance, n.stance), bestRate: 100 }));
    assert.deepEqual(q.steps.map((s) => [s.set.stance, s.amount]), [["Stab", 70], ["Crush", 30]]);
  }

  // One fight that several goals share is fought once.
  {
    const both = { a: 500, b: 80000 };
    const roots = [step({ goalId: "a", enemy: { id: "Slime", name: "Slime" }, kills: 500, advances: both }), step({ goalId: "b", hours: 0, totalHours: 0, enemy: { id: "Slime", name: "Slime" }, kills: 500, advances: both })];
    const goals = [{ id: "a", kind: "kill", count: 500 }, { id: "b", kind: "kill", count: 80000, measure: "damage", style: "Melee" }];
    assert.equal(flattenSteps(roots)[0].kills, 500);
    const q = plan(roots, goals, (n) => answer(n.id));
    assert.deepEqual(q.steps.map((s) => s.amount), [500]);
    assert.equal(q.needs[0].style, "Melee");
    // Also when they are different goals of the whole plan.
    const parts = roots.map((r, i) => ({ roots: [r], goals: [goals[i]] }));
    const gear = new Map(fightsIn(roots, goals).map((n) => [needKey(n), geared(answer(n.id), n, true)]));
    const each = gameQueues(parts, gear);
    assert.deepEqual(each.map((p) => p.steps.map((s) => s.amount)), [[500], []]);
    assert.deepEqual(each.map((p) => p.byHand), [[], []]);
  }

  // A combat level: fought for the XP, one skill at a time, up to the level.
  {
    const spot = { enemy: { id: "Wolf", name: "Wolf" } };
    const change = (id, fromLevel, toLevel) => ({ skill: { id, name: id }, fromLevel, toLevel, xpGained: 1000, startXp: 0 });
    const roots = [step({ goalId: "1", combat: spot, skills: [change("Attack", 55, 60), change("Defence", 50, 60), change("Hitpoints", 59, 61)] })];
    const goals = [{ id: "1", kind: "combat", skills: ["Attack", "Defence"], target: 60 }];
    const q = plan(roots, goals, (n) => answer(n.id, { best: fight(n.id, 90), bestSet: outfit("Sword", n.trains), bestRate: 500 }));
    assert.deepEqual(q.steps.map((s) => [s.stop, s.trains, s.amount, s.set.stance, s.hours]), [["level", "Defence", 60, "Defence", 2], ["level", "Attack", 60, "Attack", 2]]);
    assert.deepEqual(q.byHand, []);
  }

  // What is said about the gear: only what changes, and going back.
  {
    const worn = outfit("Scimitar", "Slash");
    const s = (set) => ({ skill: "combat", fight: "enemy", row: "x", name: "x", stop: "actions", amount: 1, hours: 0, set });
    assert.deepEqual(dressing([s(), s(outfit("Sword", "Stab")), s(outfit("Sword", "Stab")), s()], worn), [undefined, "puts on Sword, style Stab", undefined, "back in what you're wearing now"]);
  }
  console.log("check-queue: ok");
} finally {
  rmSync(dir, { recursive: true, force: true });
}
