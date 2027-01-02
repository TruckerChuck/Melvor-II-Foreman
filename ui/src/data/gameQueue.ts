import type { FightKind, FightNeed, PlanGoal, PlanStep, QueueFight, QueueOutfit, QueueShort, QueueStep, QueueStock, QueueThen } from "../api/types";
import { flattenSteps, phases, sameFight, type FlatRow } from "../screens/plannerFlat";
import { needKey, needOf, type Geared } from "./fightGear";
import type { Dressed } from "./slayerSets";

/** Made or gathered for a later step: this much more, because the plan counts averages and a craft that is one bar short stops. */
const SPARE = 1.05;
/** From this many on, it is a material and not a tool. */
const MANY = 20;
/** How many to ask for: what a goal itself wants (own) as it is, and so a few of something; of what is made for a later step a bit more. */
const spared = (n: number, own: boolean) => (own || n < MANY ? n : n * SPARE);

/** What a goal's steps come to in the game: what the queue can do by itself, in order, and what is left to do by hand. */
export interface GameQueue {
  steps: QueueStep[];
  byHand: string[];
}

/** A step with what it uses, what a stretch that trains makes, the XP it brings, how often it is done, and the XP the plan starts it with. */
type Draft = QueueStep & { uses: Set<string>; product?: { item: string; quantity: number }; xp?: number; times?: number; start?: number };

/** What the game is sent of it. */
function bare(s: Draft): QueueStep {
  const step: Partial<Draft> = { ...s };
  for (const own of ["uses", "product", "xp", "times", "start"] as const) delete step[own];
  return step as QueueStep;
}

const count = (n: number) => Math.ceil(n - 1e-6).toLocaleString("en-US");

/**
 * A plan gets the food, arrows and runes for the gear it counted with. The queue can fight in something else, so what its fights use up is worked out
 * for the whole list, from that gear (POST /api/queue/stock).
 */
const unsupplied = (s: PlanStep): PlanStep => ({ ...s, children: s.enemy || s.combat ? [] : s.children.map(unsupplied) });

/** A computed goal, or steps of your own, as one part of a queue. */
export type QueuePart = { roots: PlanStep[]; goals: PlanGoal[] } | { steps: QueueStep[] };

/** One goal as a queue. gear: what its fights (see fightsIn) are fought in. */
export function gameQueue(roots: PlanStep[], goals: PlanGoal[], gear?: ReadonlyMap<string, Geared>): GameQueue {
  return gameQueues([{ roots, goals }], gear)[0];
}

/**
 * Parts to do one after the other as one queue, each with its own steps; needs counts through all of them, because a goal uses what the ones before
 * it make.
 */
export function gameQueues(all: QueuePart[], gear: ReadonlyMap<string, Geared> = new Map()): GameQueue[] {
  const parts = all.map((p) => ("roots" in p ? { ...p, roots: p.roots.map(unsupplied) } : p));
  // One fight can be for goals of several parts, and keeps to what each of them asks.
  const every = parts.flatMap((p) => ("goals" in p ? p.goals : []));
  // It is fought once, with the first of them.
  const fought: PlanStep[] = [];
  const own = parts.map((p) => {
    if ("steps" in p) return [];
    const flat = flattenSteps(p.roots).map((r) => (r.kind === "fight" ? { ...r, steps: r.steps.filter((s) => !fought.some((x) => sameFight(x, s))) } : r));
    fought.push(...flat.filter((r) => r.kind === "fight").flatMap((r) => r.steps));
    return flat;
  });
  const drafts = parts.map((p, k) => ("steps" in p ? p.steps.map((s): Draft => ({ ...s, uses: new Set() })) : draftsOf(p.roots, own[k], p.goals, every, gear)));
  const steps = drafts.flat();
  // What training makes on the way is counted on later: it goes on until there's enough of it, even when the XP is there sooner.
  steps.forEach((s, i) => {
    const later = s.stop === "xp" && s.product && steps.slice(i + 1).some((x) => x.uses.has(s.product!.item));
    if (later) Object.assign(s, { item: s.product!.item, makes: Math.ceil(s.product!.quantity - 1e-6) });
  });
  const can = (s: Draft) => s.skill !== "farming" && s.skill !== "ranching" && (s.amount > 0 || s.stop === "out");
  const real = steps.filter(can);
  let at = 0;
  return parts.map((p, k) => ({
    steps: drafts[k].filter(can).map((s) => {
      const before = real.slice(0, at++);
      return { ...bare(s), item: s.stop === "xp" && !s.product ? undefined : s.item, needs: before.flatMap((m, i) => (m.item && s.uses.has(m.item) ? [i] : [])) };
    }),
    byHand: "steps" in p ? [] : [...byHand(p.roots, own[k], every, gear), ...p.goals.flatMap((g) => (g.kind === "note" && g.text && !g.text.startsWith("Task already") ? [g.text] : []))],
  }));
}

/**
 * The rows of a goal's Steps page, in that order. A stretch that trains ends at its XP, one that gets an item when the bank has gained that many,
 * anything else after its number of actions. Farming and shopping stay with the player, and so does a fight that nothing in the bank is safe for.
 */
function draftsOf(roots: PlanStep[], rows: FlatRow[], goals: PlanGoal[], every: PlanGoal[], gear: ReadonlyMap<string, Geared>): Draft[] {
  const kinds = new Map(goals.map((g) => [g.id, g.kind]));
  const byId = new Map(goals.map((g) => [g.id, g]));
  const asks = new Map(every.map((g) => [g.id, g]));
  const steps: Draft[] = [];
  /** The XP each skill starts this goal with. */
  const from = new Map<string, number>();
  const top = new Set(roots);
  for (const phase of phases(rows))
    for (const r of phase.rows) {
      for (const f of fightsOf(r, asks)) {
        const g = gear.get(needKey(f.need));
        if (!g || g.why) continue;
        const base = { skill: "combat", fight: "enemy" as const, row: f.need.id, name: f.name, set: g.set, uses: new Set<string>() };
        if (f.trains) {
          steps.push({ ...base, stop: "level", trains: f.trains.skill, amount: f.trains.level, hours: g.rate > 0 ? f.trains.xp / g.rate : 0, until: `until ${f.trains.name} level ${f.trains.level}` });
          continue;
        }
        // In the gear it is really fought in, which isn't always the one the plan counted with.
        const hours = f.need.minHit === undefined && g.fight.killsPerHour > 0 ? f.kills / g.fight.killsPerHour : f.hours;
        if (f.item) {
          const n = spared(f.item.quantity, f.steps.some((s) => top.has(s)));
          steps.push({ ...base, hours: (hours * n) / f.item.quantity, stop: "gain", item: f.item.id, amount: Math.ceil(n - 1e-6), until: `get ${count(n)} ${f.item.name}` });
        } else steps.push({ ...base, hours, stop: "actions", amount: Math.ceil(f.kills - 1e-6), until: `${count(f.kills)} kills`, ...forTasks({ ...r, steps: f.steps }, top, byId, f.kills) });
      }
      if (r.kind !== "action") continue;
      const own = r.steps.some((s) => top.has(s));
      const items = [...r.mains.values()];
      const trains = items.length === 0 && r.steps.every((s) => kinds.get(s.goalId) === "level");
      // The same action twice in a row (with and without a potion) is one stretch: the toolbelt is the player's.
      const legs: { seg: (typeof r.segs)[number]; actions: number; hours: number; xp: number; start?: number; makes: number; uses: string[]; product: Draft["product"] }[] = [];
      for (const seg of r.segs) {
        const makes = items.length === 1 ? (seg.makes ?? []).filter((q) => q.item.id === items[0].id).reduce((n, q) => n + q.quantity, 0) : 0;
        const uses = (seg.uses ?? []).map((q) => q.item.id);
        const top = trains ? seg.makes?.reduce((a, q) => (q.quantity > a.quantity ? q : a)) : undefined;
        const product = top && { item: top.item.id, quantity: top.quantity };
        const xp = seg.xpPerHour * seg.hours;
        const start = seg.toXp === undefined ? undefined : seg.toXp - xp;
        if (start !== undefined) from.set(seg.skill, Math.min(from.get(seg.skill) ?? Infinity, start));
        const last = legs[legs.length - 1];
        if (last?.seg.row.id === seg.row.id && last.seg.skill === seg.skill)
          legs[legs.length - 1] = { seg, start: last.start, actions: last.actions + seg.actions, hours: last.hours + seg.hours, xp: last.xp + xp, makes: last.makes + makes, uses: [...last.uses, ...uses], product: both(last.product, product) };
        else legs.push({ seg, actions: seg.actions, hours: seg.hours, xp, start, makes, uses, product });
      }
      const all = legs.reduce((n, l) => n + l.actions, 0);
      legs.forEach(({ seg, actions, hours, xp, start, makes, uses, product }) => {
        const name = (seg.row.name ?? r.title).replace(" (no consumables)", "");
        const base = { skill: seg.skill, row: seg.row.id, name: r.bait ? `${name} (with bait)` : name, hours, xp, times: actions, start, uses: new Set(uses), bait: r.bait || undefined, trap: seg.trap };
        const tasks = trains ? {} : forTasks(r, top, byId, all);
        const last = steps[steps.length - 1];
        const on = trains && last?.stop === "xp" && last.row === base.row && last.skill === base.skill;
        if (on) steps.splice(-1, 1, { ...last, amount: seg.toXp ?? last.amount, hours: last.hours + hours, xp: (last.xp ?? 0) + xp, times: (last.times ?? 0) + actions, uses: new Set([...last.uses, ...uses]), product: both(last.product, product), until: `until level ${seg.toLevel}` });
        else if (trains && seg.toXp) steps.push({ ...base, product, stop: "xp", amount: seg.toXp, until: seg.toLevel > seg.fromLevel ? `until level ${seg.toLevel}` : `about ${count(actions)} times` });
        else if (makes > 0) steps.push({ ...base, stop: "gain", item: items[0].id, amount: Math.ceil(spared(makes, own) - 1e-6), until: base.name === items[0].name ? `make ${count(spared(makes, own))}` : `get ${count(spared(makes, own))} ${items[0].name}`, ...tasks });
        else steps.push({ ...base, stop: "actions", amount: Math.ceil(spared(actions, own) - 1e-6), until: `${count(spared(actions, own))} times`, ...tasks });
      });
    }
  return marks(lastForTask(byXp(steps)), from);
}

/** The guild task a goal is for: its id has it too, for those the plan kept from before 1.9.4. */
const taskOf = (g: PlanGoal | undefined) => g?.task ?? /^mt:(.+)#\d+$/.exec(g?.id ?? "")?.[1];

/**
 * What a row does for guild tasks. The game says when those are done; `tries` is how many in a row can do nothing for them before something must be
 * wrong: "without failing" counts some catches and not others, so more of those than of what always counts.
 */
function forTasks(r: FlatRow, top: ReadonlySet<PlanStep>, goals: ReadonlyMap<string, PlanGoal>, times: number): Partial<Draft> {
  const tasks = new Set<string>();
  let counts = 0;
  let only = true;
  for (const s of r.steps) {
    const g = top.has(s) ? goals.get(s.goalId) : undefined;
    const task = g && ["action", "item", "kill"].includes(g.kind) ? (s.task ?? taskOf(g)) : undefined;
    if (!g || !task) only = false;
    else {
      tasks.add(task);
      counts += s.left ?? g.counts ?? g.count ?? g.quantity ?? times;
    }
  }
  if (tasks.size === 0) return {};
  const some = only && r.steps.length === 1 && counts > 0 && times > counts * 1.02 && goals.get(r.steps[0].goalId)?.kind === "action" && !goals.get(r.steps[0].goalId)?.outputs;
  return { tasks: [...tasks], onlyTasks: only, tries: Math.max(8, Math.ceil((8 * times) / Math.max(counts, 1e-6))), ...(some ? { until: `until ${count(counts)} count (about ${count(times)})` } : {}) };
}

/** A task done in several steps (first what the bank covers, or another recipe from some level on) is only waited for in the last of them. */
function lastForTask(steps: Draft[]): Draft[] {
  const last = new Map(steps.flatMap((s, i) => (s.tasks ?? []).map((t) => [t, i] as const)));
  return steps.map((s, i) => {
    if (!s.tasks) return s;
    const mine = s.tasks.filter((t) => last.get(t) === i);
    return mine.length ? { ...s, tasks: mine, onlyTasks: s.onlyTasks && mine.length === s.tasks.length } : { ...s, tasks: undefined, onlyTasks: undefined, tries: undefined };
  });
}

/**
 * What trains a skill in the order the plan does it, because each stretch can need the level the one before gets; the Steps page has those that use your
 * bank first. What was listed before a stretch, like the bars for it, still comes before it.
 */
function byXp(steps: Draft[]): Draft[] {
  const at = new Map(steps.map((s, i) => [s, i]));
  const waiting = new Map<string, Draft[]>();
  for (const s of steps) if (s.stop === "xp") waiting.set(s.skill, [...(waiting.get(s.skill) ?? []), s]);
  for (const list of waiting.values()) list.sort((a, b) => a.amount - b.amount);
  const out = new Set<Draft>();
  for (const s of steps) {
    const next = s.stop === "xp" ? waiting.get(s.skill)!.shift()! : s;
    for (const x of steps.slice(0, at.get(next))) if (x.stop !== "xp") out.add(x);
    out.add(next);
  }
  return [...out];
}

/**
 * The plan's XP marks are those of its own order (smelt a little, forge a little). Here all the bars come first and bring their XP early, so with those
 * marks the swords would end before they're made, and the last step would be short of materials. So each stretch that trains ends where it does when
 * everything before it here is done, or a little sooner, because the materials are averages and none are worth getting more of just for the mark; but
 * not before the XP the plan starts the next one with, which can need the level. The last one ends at the goal.
 */
function marks(steps: Draft[], from: ReadonlyMap<string, number>): Draft[] {
  for (const [skill, start] of from) {
    const mine = steps.filter((s) => s.skill === skill);
    const trains = mine.filter((s) => s.stop === "xp");
    const goal = Math.max(...trains.map((s) => s.amount));
    let xp = start;
    for (const [i, s] of mine.entries()) {
      xp += s.xp ?? 0;
      if (s.stop !== "xp") continue;
      const sooner = Math.max(xp - (s.xp ?? 0) * (SPARE - 1), Math.min(xp, mine[i + 1]?.start ?? 0));
      const at = s === trains[trains.length - 1] ? goal : Math.min(sooner, goal);
      if (Math.abs(at - s.amount) > s.amount * 0.001 && at !== goal) s.until = `about ${count(s.times ?? 0)} times`;
      s.amount = at;
    }
  }
  return steps;
}

/** Fights of a row that can be done in one go, dressed for the same thing: for kills, for an item, or for a skill's XP. */
interface PlanFight {
  need: FightNeed;
  name: string;
  steps: PlanStep[];
  kills: number;
  hours: number;
  item?: { id: string; name?: string; quantity: number };
  trains?: { skill: string; name: string; level: number; xp: number };
}

function fightsOf(r: FlatRow, goals: ReadonlyMap<string, PlanGoal>): PlanFight[] {
  if (r.kind === "train")
    return r.steps.flatMap((s) => {
      const g = goals.get(s.goalId);
      const spot = s.combat?.enemy;
      const wanted = new Set(g?.skills ?? []);
      if (!spot || !g?.target) return [];
      // One skill at a time, the lowest first: a style trains one, or shares between them.
      return s.skills
        .filter((k) => wanted.has(k.skill.id) && k.toLevel > k.fromLevel)
        .sort((a, b) => a.fromLevel - b.fromLevel)
        .map((k) => ({ need: { id: spot.id, trains: k.skill.id }, name: spot.name ?? r.title, steps: [s], kills: 0, hours: 0, trains: { skill: k.skill.id, name: k.skill.name ?? "", level: g.target!, xp: k.xpGained } }));
    });
  if (r.kind !== "fight" || !r.enemy) return [];
  const out = new Map<string, PlanFight>();
  for (const s of r.steps) {
    const need = needOf(s, goals);
    const key = needKey(need);
    const f = out.get(key) ?? { need, name: r.enemy.name ?? r.title, steps: [], kills: 0, hours: 0 };
    out.set(key, f);
    if (!f.steps.some((x) => sameFight(x, s))) f.kills += s.kills || 0;
    f.steps.push(s);
    f.hours += Math.max(0, s.totalHours - s.children.reduce((h, c) => h + c.totalHours, 0));
  }
  for (const f of out.values()) {
    const items = new Map(f.steps.flatMap((s) => (s.item ? [[s.item.id, s.item] as const] : [])));
    const [item] = items.values();
    const n = item && items.size === 1 ? f.steps.reduce((q, s) => q + (s.produced.find((p) => p.item.id === item.id)?.quantity ?? 0), 0) : 0;
    if (n > 0) f.item = { id: item.id, name: item.name, quantity: n };
    f.need.kills = f.kills;
  }
  return [...out.values()];
}

/**
 * What a list's fights need made first, as steps in front of it. can: the ones that are any use there. back: a fight that runs out all the same goes
 * back to them for more (the queue in the game has to know how).
 */
export function stocked(own: QueueStep[], stock: QueueStock | undefined, can: (s: QueueShort) => boolean, back = false): { steps: QueueStep[]; first: number; byHand: string[] } {
  const ids = new Set((stock?.short ?? []).filter((s) => !s.cannot && can(s)).map((s) => `stock:${s.item.id}`));
  if (!stock || ids.size === 0) return { steps: own, first: 0, byHand: [] };
  const made = gameQueue(stock.steps.filter((s) => ids.has(s.goalId)), stock.goals.filter((g) => ids.has(g.id)));
  const first = made.steps.length;
  // One that goes on until they're gone ends there: with more made each time it never would, and nothing after it came up.
  const more = (s: QueueStep) => (back && s.fight && s.stop !== "out" ? made.steps.flatMap((m, i) => (m.item && ids.has(`stock:${m.item}`) && stock.short.some((x) => x.item.id === m.item && x.for.includes(s.name)) ? [i] : [])) : []);
  const after = own.map((s) => {
    const needs = [...more(s), ...(s.needs ?? []).map((n) => n + first)];
    return needs.length ? { ...s, needs } : s;
  });
  return { steps: [...made.steps, ...after], first, byHand: made.byHand };
}

const HOURS = "melvor-calc.queueStock";

/** Hours of fighting that what runs out is made for (0: only this list, -1: nothing is made). */
export function loadStockHours(): number {
  const kept = Number(localStorage.getItem(HOURS) ?? NaN);
  return [-1, 0, 4, 8, 12, 24].includes(kept) ? kept : 8;
}

export function saveStockHours(hours: number): void {
  try {
    localStorage.setItem(HOURS, String(hours));
  } catch {
    /* storage unavailable: only for this time */
  }
}

/** The fights of some goals, to be dressed for before they can be left to the queue. */
export function fightsIn(roots: PlanStep[], goals: PlanGoal[]): FightNeed[] {
  const byId = new Map(goals.map((g) => [g.id, g]));
  const needs = new Map<string, FightNeed>();
  for (const r of flattenSteps(roots))
    for (const { need } of fightsOf(r, byId)) {
      const same = needs.get(needKey(need));
      needs.set(needKey(need), same ? { ...same, kills: (same.kills ?? 0) + (need.kills ?? 0) } : need);
    }
  return [...needs.values()];
}

// ---------- fights ----------

/** What a fight is counted in. */
export const COUNTED: Record<FightKind, { many: string; one: string }> = {
  slayer: { many: "tasks", one: "task" },
  dungeon: { many: "runs", one: "run" },
  enemy: { many: "kills", one: "kill" },
};

/** A fight as a step: a number of tasks, runs or kills, until a Slayer level, or as long as food and ammo last. Tasks differ in length, so their hours aren't known. */
export function fightStep(f: QueueFight, name: string, stop: "actions" | "level" | "out", amount: number, set?: QueueOutfit): QueueStep {
  const what = COUNTED[f.kind];
  const rate = f.kind === "dungeon" ? f.runsPerHour : f.kind === "enemy" ? f.killsPerHour : 0;
  return {
    skill: "combat",
    fight: f.kind,
    row: f.id,
    name: f.kind === "slayer" ? `Slayer: ${name}` : name,
    stop,
    amount: stop === "out" ? 0 : amount,
    trains: stop === "level" ? "MelvorBase:Slayer" : undefined,
    set,
    hours: stop === "out" ? (f.lastsHours ?? 0) : stop === "actions" && rate > 0 ? amount / rate : 0,
    until: stop === "out" ? "until food or ammo runs out" : stop === "level" ? `until Slayer level ${amount}` : `${count(amount)} ${amount === 1 ? what.one : what.many}`,
  };
}

/** A fight as steps: the Slayer task there is now can have a set of its own, before the rest. */
export function fightSteps(d: Dressed, name: string, stop: "actions" | "level" | "out", amount: number): QueueStep[] {
  const rest = { ...fightStep(d.fight, name, stop, amount, d.set), sets: d.sets };
  const task = d.fight.task;
  if (!d.first || !task) return [rest];
  const left = Math.max(1, d.fight.taskLeft);
  const now: QueueStep = { ...fightStep(d.fight, name, "actions", 1, d.first.set), hours: d.first.killsPerHour > 0 ? left / d.first.killsPerHour : 0, until: `the task you have, ${count(left)} more ${task.name}` };
  if (stop !== "actions") return [now, rest];
  return amount > 1 ? [now, fightStep(d.fight, name, stop, amount - 1, d.set)] : [now];
}

// ---------- when it's done ----------

/** What to do when a plan is done: go on with the last thing, what makes the most gold, one of those rows, or a fight. */
export type Then = "keep" | "money" | `row:${string}` | `slayer:${string}` | `dungeon:${string}`;

const THEN_KEY = "melvor-calc.queueThen";

/** What you picked last time. */
export function loadThen(): Then | undefined {
  try {
    return (localStorage.getItem(THEN_KEY) as Then | null) ?? undefined;
  } catch {
    return undefined;
  }
}

export function saveThen(then: Then): void {
  try {
    localStorage.setItem(THEN_KEY, then);
  } catch {
    /* storage unavailable: only for this time */
  }
}

/**
 * What comes when it's done, until you pick something for this list. Only training a skill goes on with the same thing. A goal's last item or fight doesn't,
 * also not because you picked that some other time: it would use up your bars, or your food and arrows, for more of what you have by then. fight: the list
 * is a fight of your own, and not a goal's steps.
 */
export function firstThen(steps: QueueStep[], fight: boolean, kept = loadThen()): Then {
  const last = steps[steps.length - 1];
  const trains = !fight && !last?.fight && (last?.stop === "xp" || last?.stop === "level");
  if (kept && !(kept === "keep" && !trains && !fight)) return kept;
  return trains || !last ? "keep" : "money";
}

/** Something in the list, as a value of it. */
export const rowKey = (m: { skillKey: string; id: string }): Then => `row:${m.skillKey}|${m.id}`;

/**
 * The steps for when the plan is done: the choice, and after it something that never runs out of materials, so you're never left standing. A choice
 * that isn't there any more (a dungeon that got too hard) is the best gold.
 */
export function thenSteps(then: Then, steps: QueueStep[], options: QueueThen | undefined, wearing: (f: QueueFight) => Dressed): QueueStep[] {
  if (!options) return [];
  const row = (m: QueueThen["money"][number]): QueueStep => ({ skill: m.skillKey, row: m.id, name: m.name, stop: "out", amount: 0, hours: 0, then: true });
  const best = options.money[0];
  const pick = (): QueueStep | undefined => {
    const last = steps[steps.length - 1];
    if (then === "keep" && last) return { skill: last.skill, fight: last.fight, set: last.set, sets: last.sets, row: last.row, name: last.name, stop: "out", amount: 0, hours: 0, then: true };
    for (const kind of ["slayer", "dungeon"] as const) {
      const there = then.startsWith(`${kind}:`) && (kind === "slayer" ? options.slayer : options.dungeons).find((x) => x.ok && x.id === then.slice(kind.length + 1));
      const { fight: f, set, sets } = there ? wearing(there) : {};
      if (f) return { skill: "combat", fight: kind, set, sets, row: f.id, name: kind === "slayer" ? `Slayer: ${f.name}` : f.name, stop: "out", amount: 0, hours: 0, then: true };
    }
    const m = options.money.find((x) => rowKey(x) === then) ?? best;
    return m && row(m);
  };
  const first = pick();
  if (!first) return [];
  const goesOn = !first.fight && options.money.some((m) => !m.runsOut && m.id === first.row);
  const endless = goesOn ? undefined : options.money.find((m) => !m.runsOut);
  return [{ ...first, until: "when it's done" }, ...(endless ? [{ ...row(endless), until: "when that runs out" }] : [])];
}

function both(a: Draft["product"], b: Draft["product"]): Draft["product"] {
  return a && b && a.item === b.item ? { item: a.item, quantity: a.quantity + b.quantity } : (a ?? b);
}

/** What the plan counts on that isn't an action the queue can start. */
function byHand(roots: PlanStep[], rows: FlatRow[], goals: PlanGoal[], gear: ReadonlyMap<string, Geared>): string[] {
  const out = new Map<string, { verb: string; name: string; quantity: number; why?: string }>();
  const add = (verb: string, name: string, quantity: number, why?: string) => {
    const key = `${verb} ${name}`;
    out.set(key, { verb, name, quantity: (out.get(key)?.quantity ?? 0) + quantity, why });
  };
  const byId = new Map(goals.map((g) => [g.id, g]));
  for (const r of rows)
    for (const f of fightsOf(r, byId)) {
      const g = gear.get(needKey(f.need));
      if (g && !g.why) continue;
      if (f.trains) add(`Train ${f.trains.name} on`, f.name, 0, g?.why);
      else add("Fight", f.name, f.kills, g?.why);
    }
  const visit = (s: PlanStep) => {
    s.children.forEach(visit);
    const name = s.item?.name ?? s.title;
    const from = s.source?.slice(0, s.source.indexOf(":"));
    const n = s.quantity ?? 0;
    if (s.enemy || s.combat) {
      // With the fights above.
    } else if (s.segments.some((g) => g.skill === "farming" || g.skill === "ranching")) add("Farm", name, n);
    else if (s.segments.length === 0 && s.item && n > 0 && from && from !== "row") add(from === "shop" ? "Buy" : from === "passive" ? "Harvest" : "Get", name, spared(n, roots.includes(s)));
    if (!s.enemy && !s.combat) for (const m of s.missing) add("Get", m.item.name ?? m.item.id, spared(m.quantity, false));
  };
  roots.forEach(visit);
  return [...out.values()].map((x) => `${x.verb} ${x.quantity >= 1 ? `${count(x.quantity)} ` : ""}${x.name}${x.why ? ` (${x.why.charAt(0).toLowerCase()}${x.why.slice(1)})` : ""}`);
}
