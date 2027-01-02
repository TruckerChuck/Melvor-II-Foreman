// What a plan's fights become in the game: run as a check of the build, on made-up plans.
import assert from "node:assert/strict";
import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";
import { build } from "esbuild";

const dir = mkdtempSync(join(tmpdir(), "check-queue-"));
globalThis.localStorage ??= { getItem: () => null, setItem: () => {} };
try {
  const out = join(dir, "queue.mjs");
  await build({
    stdin: { contents: 'export * from "./src/data/gameQueue"; export * from "./src/data/fightGear"; export * from "./src/screens/plannerFlat"; export * from "./src/data/slayerSets"; export * from "./src/data/queueList"; export * from "./src/data/inGame"; export * from "./src/lib/goalText"; export * from "./src/data/fillNight"; export * from "./src/data/luck"; export * from "./src/data/useTools";', resolveDir: process.cwd(), loader: "ts" },
    bundle: true, format: "esm", platform: "node", outfile: out, logLevel: "error", jsx: "automatic",
    banner: { js: 'import { createRequire } from "node:module"; const require = createRequire(import.meta.url);' },
  });
  const { gameQueue, gameQueues, fightsIn, geared, needKey, dressing, flattenSteps, stocked, fightSteps, inSet, leftOf, firstThen, thenSteps, rowsOf, goalText, arrange, lineOf, changedSince, fillNight, unlucky, putsOn } = await import(pathToFileURL(out).href);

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
  // What the plan got for its own loadout isn't made: the queue fights in something else, and that is stocked up for. Before everything, and counted on.
  {
    const cook = (goalId, n) => step({ goalId, title: "Fish", item: { id: "Fish", name: "Fish" }, quantity: n, source: "row:cooking/Fish", segments: [{ skill: "cooking", row: { id: "Fish", name: "Fish" }, fromLevel: 50, toLevel: 50, hours: 1, actions: n, makes: [{ item: { id: "Fish", name: "Fish" }, quantity: n }], uses: [] }], produced: [{ item: { id: "Fish", name: "Fish" }, quantity: n }] });
    const roots = [step({ goalId: "1", enemy: { id: "Wolf", name: "Wolf" }, kills: 50, children: [cook("1", 5000)], missing: [{ item: { id: "Potion", name: "Potion" }, quantity: 5 }] })];
    const q = plan(roots, [{ id: "1", kind: "kill" }], (n) => answer(n.id));
    assert.deepEqual(q.steps.map((s) => s.row), ["Wolf"]);
    assert.deepEqual(q.byHand, []);
    const short = (id, x) => ({ item: { id, name: id }, food: true, have: 0, need: 100, make: 800, lasts: 8, for: ["Wolf"], worn: false, ...x });
    const stock = { short: [short("Fish"), short("Arrow", { worn: true })], goals: [{ id: "stock:Fish", kind: "item", item: "Fish", quantity: 800 }, { id: "stock:Arrow", kind: "item", item: "Arrow", quantity: 800 }], steps: [cook("stock:Fish", 800), cook("stock:Arrow", 800)], noFood: false };
    const all = stocked([...q.steps, { ...q.steps[0], needs: [0] }], stock, (s) => !s.worn);
    assert.equal(all.first, 1);
    assert.deepEqual(all.steps.map((s) => [s.row, s.stop, s.amount]), [["Fish", "gain", 800], ["Wolf", "actions", 50], ["Wolf", "actions", 50]]);
    assert.deepEqual(all.steps[2].needs, [1]);
    // And back to it for more, where the game can.
    assert.deepEqual(stocked(q.steps, stock, (s) => !s.worn, true).steps[1].needs, [0]);
    // But not a fight that goes on until the food is gone: it would never be done.
    assert.deepEqual(stocked([{ ...q.steps[0], stop: "out", amount: 0 }], stock, (s) => !s.worn, true).steps[1].needs ?? [], []);
  }

  // What a goal asks for is what the game is asked for: one item is one, from a fight as from a skill. So is a tool made for a later step; only of a pile of
  // materials is a bit more made, because the plan counts averages.
  {
    const made = (id, n) => ({ item: { id, name: id }, quantity: n });
    const drop = (goalId, id, n) => step({ goalId, item: { id, name: id }, quantity: n, source: "enemy:Slime", enemy: { id: "Slime", name: "Slime" }, kills: 35 * n, produced: [made(id, n), made("Goo", 20 * n)] });
    const craft = (goalId, id, n, children = []) => step({ goalId, title: id, item: { id, name: id }, quantity: n, source: `row:crafting/${id}`, segments: [{ skill: "crafting", row: { id, name: id }, fromLevel: 50, toLevel: 50, hours: 1, actions: n, makes: [made(id, n)], uses: children.flatMap((c) => (c.item ? [made(c.item.id, c.quantity)] : [])) }], produced: [made(id, n)], children });
    const asks = (root) => plan([root], [{ id: "1", kind: "item", item: root.item.id, quantity: root.quantity }], (n) => answer(n.id)).steps.map((s) => [s.item, s.amount, s.until, s.hours]);
    assert.deepEqual(asks(drop("1", "Gel", 1)), [["Gel", 1, "get 1 Gel", 0.35]]);
    assert.deepEqual(asks(drop("1", "Gel", 3)), [["Gel", 3, "get 3 Gel", 1.05]]);
    // A goal's own target is as it is, however many: it isn't what a later step counts on.
    assert.deepEqual(asks(drop("1", "Gel", 200)), [["Gel", 200, "get 200 Gel", 70]]);
    assert.deepEqual(asks(craft("1", "Ring", 200)).map((s) => s[1]), [200]);
    // For a later step: two are two, a tool is one, and of a hundred there are five more.
    assert.deepEqual(asks(craft("1", "Staff", 1, [drop("1", "Gel", 2)])).map((s) => s[1]), [2, 1]);
    assert.deepEqual(asks(craft("1", "Staff", 1, [craft("1", "Chisel", 1)])).map((s) => s.slice(0, 3)), [["Chisel", 1, "make 1"], ["Staff", 1, "make 1"]]);
    assert.deepEqual(asks(craft("1", "Staff", 1, [drop("1", "Gel", 100)])), [["Gel", 105, "get 105 Gel", 36.75], ["Staff", 1, "make 1", 1]]);
    assert.deepEqual(asks(craft("1", "Staff", 1, [craft("1", "Bar", 100)])).map((s) => s[1]), [105, 1]);
  }

  // A Slayer master: each monster in its own set where the game can change between tasks; else the task there is now, and then the best single set.
  {
    const base = { kind: "slayer", id: "Ann", name: "Ann", ok: true, killsPerHour: 100, runsPerHour: 0, task: { id: "Shell", name: "Shell" }, taskLeft: 30 };
    const found = { worn: base, wornSet: outfit("Sword", "Stab"), best: { ...base, killsPerHour: 110 }, bestSet: outfit("Axe", "Slash"), each: { ...base, killsPerHour: 150 }, tasks: [{ enemy: { id: "Shell", name: "Shell" }, set: outfit("Mallet", "Crush"), killsPerHour: 120, wornKillsPerHour: 40 }, { enemy: { id: "Cloth", name: "Cloth" }, killsPerHour: 200, wornKillsPerHour: 200 }] };
    const m = (wear) => ({ sets: new Map([["Ann", found]]), looking: false, wear: () => wear, setWear: () => {} });
    const swap = fightSteps(inSet("Ann", base, m("best"), { dress: true, swap: true }), "Ann", "actions", 5);
    assert.deepEqual(swap.map((s) => [s.amount, Object.keys(s.sets)]), [[5, ["Shell"]]]);
    const one = fightSteps(inSet("Ann", base, m("best"), { dress: true, swap: false }), "Ann", "actions", 5);
    assert.deepEqual(one.map((s) => [s.amount, s.set.gear[0].id, s.hours]), [[1, "Mallet", 0.25], [4, "Axe", 0]]);
    assert.deepEqual(fightSteps(inSet("Ann", base, m("worn"), { dress: true, swap: true }), "Ann", "out", 0).map((s) => [s.stop, s.set, s.sets]), [["out", undefined, undefined]]);
    // Two steps for one line of the list: done when both are.
    const x = { key: "k", kind: "slayer", id: "Ann", name: "Ann", stop: "actions", amount: 5 };
    const sent = { k: { at: 2, amount: 5, parts: [1, 4] } };
    const at = (n, share) => leftOf(x, sent, { taken: true, state: "running", at: n, share });
    assert.deepEqual([at(1, 0.9), at(2, 0.5), at(3, 0), at(3, 0.5), at(4, 0)].map((l) => (l.done ? "done" : l.amount)), [5, 5, 4, 2, "done"]);
  }
  // What comes when it's done: a goal that ends with a fight for a drop doesn't go on with that fight, also not because that was picked some other time.
  {
    const goal = (stop, fighting) => [{ skill: fighting ? "combat" : "mining", row: "Tree", name: "Tree", stop, amount: 1, hours: 1, fight: fighting ? "enemy" : undefined }];
    assert.equal(firstThen(goal("gain", true), false, undefined), "money");
    assert.equal(firstThen(goal("gain", true), false, "keep"), "money");
    assert.equal(firstThen(goal("gain", true), false, "slayer:Ann"), "slayer:Ann");
    // One crossbow is one: it doesn't go on making them out of your bars, also not because you once picked that for a level.
    assert.equal(firstThen(goal("gain", false), false, undefined), "money");
    assert.equal(firstThen(goal("gain", false), false, "keep"), "money");
    assert.equal(firstThen(goal("actions", false), false, "keep"), "money");
    // Training goes on, and so does a fight you started yourself when you said so.
    assert.equal(firstThen(goal("xp", false), false, undefined), "keep");
    assert.equal(firstThen(goal("actions", true), true, "keep"), "keep");
    const options = { hours: 8, money: [{ id: "Gem", name: "Gem", skillKey: "mining", skill: { name: "Mining" }, gp: 800, hours: 8, runsOut: false }], slayer: [], dungeons: [] };
    const after = (then) => thenSteps(then, goal("gain", true), options, (f) => ({ fight: f })).map((s) => s.name);
    assert.deepEqual(after(firstThen(goal("gain", true), false, "keep")), ["Gem"]);
    assert.deepEqual(after("keep"), ["Tree", "Gem"]);
  }

  // What was left out of a goal is said, also when its last step was done.
  {
    const s = (name, x) => ({ name, hours: 1, goal: "Costume", then: false, ...x });
    const steps = [s("Arrow", { goal: undefined }), s("Jack"), s("Slime"), s("Wisp"), s("Tree"), s("Log", { goal: undefined })];
    const rows = (at, ended) => rowsOf(steps, at, 0, ended, {}, 0).map((r) => [r.name, r.state, r.sub]);
    const out = "out of Stinger Arrow";
    assert.deepEqual(rows(5, [null, null, out, out, null])[1], ["Costume", "short", `Slime, Wisp (${out})`]);
    assert.match(rows(4, [null, null, out, out])[1][2], /^Tree, .* \(step 4 of 4\)\. Not finished: Slime, Wisp \(out of Stinger Arrow\)$/);
    assert.deepEqual(rows(5, [null, null, null, null, null])[1], ["Costume", "done", ""]);
    // One that was made for a later step is as good as that step says.
    steps[1].feeds = true;
    assert.deepEqual(rows(5, [null, "out of materials", null, null, null])[1], ["Costume", "done", ""]);
  }
  // What you type for a goal. "slow potion p2" became two of a P1, and "2h sword" two of an "h sword" nobody knows.
  {
    const of = (text) => Object.values(goalText(text));
    for (const text of ["runite bar 200", "200 runite bar", "200x Runite bar", "200 x runite bar", "x200 runite bar", "runite bar x200", "runite bar x 200", "runite bar×200"]) assert.deepEqual(of(text), ["runite bar", 200], text);
    for (const text of ["herblore 45", "herblore to 45", "herblore level 45", "Herblore to level 45"]) assert.deepEqual(of(text), ["herblore", 45], text);
    assert.deepEqual(of("coal 1,500"), ["coal", 1500]);
    for (const text of ["slow potion p2", "2h sword", "adamant 2h sword", "runite bar"]) assert.deepEqual(of(text), [text, undefined], text);
    assert.deepEqual(of("slow potion p2 50"), ["slow potion p2", 50]);
    assert.deepEqual(of("3 adamant 2h sword"), ["adamant 2h sword", 3]);
    // Still typing.
    for (const text of ["herblore to", "herblore to ", "herblore level"]) assert.deepEqual(of(text), ["herblore", undefined], text);
    assert.deepEqual([of("45")[0], of("")[0]], ["", ""]);
  }
  // The list: a line keeps its hours and its place, and the game's list is only another one when something that's still to come changed.
  {
    const slayer = { extra: { key: "k", kind: "slayer", id: "Ann", name: "Ann", stop: "actions", amount: 5 }, limit: 3 };
    const kept = [{ goal: "a", limit: 2 }, slayer, { goal: "gone" }, { goal: "b" }];
    const list = arrange(kept, ["b", "a", "new"]);
    assert.deepEqual(list, [{ goal: "b" }, { goal: "a", limit: 2 }, slayer, { goal: "new" }]);
    const goals = { a: [{ id: "a", kind: "item", item: "Gel", quantity: 5, label: "Five" }], b: [{ id: "b", kind: "level", skill: "mining", target: 40 }] };
    const lines = (l, then = "money", g = goals) => ({ lines: l.map((e) => lineOf(e, (t) => g[t] ?? [])), then });
    const sent = lines(list);
    const never = () => false;
    assert.equal(changedSince(sent, lines(list), never), false);
    assert.equal(changedSince(undefined, lines(list), never), false);
    // Another name for it is the same goal; another number isn't.
    assert.equal(changedSince(sent, lines(list, "money", { ...goals, a: [{ ...goals.a[0], label: "Gels" }] }), never), false);
    assert.equal(changedSince(sent, lines(list, "money", { ...goals, a: [{ ...goals.a[0], quantity: 6 }] }), never), true);
    assert.equal(changedSince(sent, lines(list, "keep"), never), true);
    assert.equal(changedSince(sent, lines(list.map((e) => ({ ...e, limit: undefined }))), never), true);
    // Taken out after it was done.
    assert.equal(changedSince(sent, lines(list.slice(1)), (k) => k === "b"), false);
    assert.equal(changedSince(sent, lines(list.slice(1)), never), true);
  }
  // Left for want of arrows isn't done, and out of its hours is all it gets.
  {
    const x = { key: "k", kind: "slayer", id: "Ann", name: "Ann", stop: "actions", amount: 5 };
    const after = (why) => leftOf(x, { k: { at: 0, amount: 5 } }, { taken: true, state: "running", at: 1, share: 0, ended: [why] });
    assert.deepEqual([after(null).done, after("out of Arrow").done, after("moved on after 4 h").done], [true, undefined, true]);
  }
  // A line is known in the game by what it goes by here, and says when it was done.
  {
    const s = (name, x) => ({ name, hours: 1, then: false, ...x });
    const steps = [s("Slayer: Ann", { group: "k" }), s("Slayer: Ann", { group: "k" }), s("Log", { goal: "Logs", group: "a" }), s("Log", { then: true })];
    const rows = rowsOf(steps, 2, 0.5, [null, null], {}, 0, ["2027-01-02T01:00:00Z", "2027-01-02T02:00:00Z"]);
    assert.deepEqual(rows.map((r) => [r.group, r.state, r.at]), [["k", "done", Date.parse("2027-01-02T02:00:00Z")], ["a", "now", undefined], [undefined, "later", undefined]]);
    assert.equal(rows[2].then, true);
  }
  // A night: quickest first, one of each skill, and the last may go past the end.
  {
    const rank = (skill, hours) => ({ skill: `MelvorBase:${skill}`, hours, tasks: [{}] });
    const next = { ranks: [rank("Mining", 2), rank("Fishing", 3), rank("Cooking", undefined), rank("Smithing", 9)], levels: [{ skill: "mining", hours: 1 }, { skill: "thieving", hours: 4 }, { skill: "fletching", hours: 0.5 }] };
    const picked = (hours, taken = []) => fillNight(next, hours, new Set(taken)).map((p) => [p.skill, p.hours]);
    assert.deepEqual(picked(8), [["fletching", 0.5], ["mining", 1], ["fishing", 3], ["thieving", 4]]);
    assert.deepEqual(picked(2, ["fletching"]), [["mining", 1], ["fishing", 3]]);
    assert.deepEqual(picked(0.2), []);
  }
  // Bad luck: one rare drop more than doubles its time; several aren't all late at once; and a little of it isn't said.
  {
    assert.equal(unlucky([step({ goalId: "1", unlucky: 2.6 })], 2), 2.6);
    assert.equal(unlucky([step({ goalId: "1", unlucky: 3, children: [step({ goalId: "1", unlucky: 4 })] })], 10), 5);
    assert.equal(unlucky([step({ goalId: "1", unlucky: 0.5 })], 10), undefined);
  }
  // What goes on is said once, until something else takes its place.
  {
    const potion = { item: { id: "P", name: "Mining Potion" }, count: 308.4 };
    const tools = (index, id, fresh) => ({ index, tools: [{ slot: "Potion", id, name: id, stack: true }], new: fresh, hours: 1 });
    const steps = ["mining", "mining", "fishing", "mining"].map((skill) => ({ skill }));
    assert.deepEqual(putsOn(steps, [tools(0, "P", [potion]), tools(1, "P", [potion]), tools(3, "P", [potion])]), ["Mining Potion (308)", undefined, undefined, undefined]);
  }
  console.log("check-queue: ok");
} finally {
  rmSync(dir, { recursive: true, force: true });
}
