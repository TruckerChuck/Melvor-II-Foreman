import type { PlanGoal, PlanStep, QueueStep } from "../api/types";
import { flattenSteps, phases } from "../screens/plannerFlat";

/** Made or gathered for a later step: this much more, because the plan counts averages and a craft that is one bar short stops. */
const SPARE = 1.05;

/** What a goal's steps come to in the game: what the queue can do by itself, in order, and what is left to do by hand. */
export interface GameQueue {
  steps: QueueStep[];
  byHand: string[];
}

/** A step with what it uses, and what a stretch that trains makes. */
type Draft = QueueStep & { uses: Set<string>; product?: { item: string; quantity: number } };

const count = (n: number) => Math.ceil(n - 1e-6).toLocaleString("en-US");

/**
 * A computed goal as a queue: the rows of its Steps page, in that order. A stretch that trains ends at its XP, one that gets an item
 * when the bank has gained that many, anything else after its number of actions. Fights, farming and shopping stay with the player.
 */
export function gameQueue(roots: PlanStep[], goals: PlanGoal[]): GameQueue {
  const kinds = new Map(goals.map((g) => [g.id, g.kind]));
  const steps: Draft[] = [];
  const top = new Set(roots);
  for (const phase of phases(flattenSteps(roots)))
    for (const r of phase.rows) {
      if (r.kind !== "action") continue;
      const own = r.steps.some((s) => top.has(s));
      const spare = own ? 1 : SPARE;
      const items = [...r.mains.values()];
      const trains = items.length === 0 && r.steps.every((s) => kinds.get(s.goalId) === "level");
      // The same action twice in a row (with and without a potion) is one stretch: the toolbelt is the player's.
      const legs: { seg: (typeof r.segs)[number]; actions: number; hours: number; makes: number; uses: string[]; product: Draft["product"] }[] = [];
      for (const seg of r.segs) {
        const makes = items.length === 1 ? (seg.makes ?? []).filter((q) => q.item.id === items[0].id).reduce((n, q) => n + q.quantity, 0) : 0;
        const uses = (seg.uses ?? []).map((q) => q.item.id);
        const top = trains ? seg.makes?.reduce((a, q) => (q.quantity > a.quantity ? q : a)) : undefined;
        const product = top && { item: top.item.id, quantity: top.quantity };
        const last = legs[legs.length - 1];
        if (last?.seg.row.id === seg.row.id && last.seg.skill === seg.skill)
          legs[legs.length - 1] = { seg, actions: last.actions + seg.actions, hours: last.hours + seg.hours, makes: last.makes + makes, uses: [...last.uses, ...uses], product: both(last.product, product) };
        else legs.push({ seg, actions: seg.actions, hours: seg.hours, makes, uses, product });
      }
      legs.forEach(({ seg, actions, hours, makes, uses, product }) => {
        const base = { skill: seg.skill, row: seg.row.id, name: (seg.row.name ?? r.title).replace(" (no consumables)", ""), hours, uses: new Set(uses) };
        const last = steps[steps.length - 1];
        const on = trains && last?.stop === "xp" && last.row === base.row && last.skill === base.skill;
        if (on) steps.splice(-1, 1, { ...last, amount: seg.toXp ?? last.amount, hours: last.hours + hours, uses: new Set([...last.uses, ...uses]), product: both(last.product, product), until: `until level ${seg.toLevel}` });
        else if (trains && seg.toXp) steps.push({ ...base, product, stop: "xp", amount: seg.toXp, until: seg.toLevel > seg.fromLevel ? `until level ${seg.toLevel}` : `about ${count(actions)} times` });
        else if (makes > 0) steps.push({ ...base, stop: "gain", item: items[0].id, amount: Math.ceil(makes * spare - 1e-6), until: base.name === items[0].name ? `make ${count(makes * spare)}` : `get ${count(makes * spare)} ${items[0].name}` });
        else steps.push({ ...base, stop: "actions", amount: Math.ceil(actions * spare - 1e-6), until: `${count(actions * spare)} times` });
      });
    }
  // What training makes on the way is counted on later: it goes on until there's enough of it, even when the XP is there sooner.
  steps.forEach((s, i) => {
    const later = s.stop === "xp" && s.product && steps.slice(i + 1).some((x) => x.uses.has(s.product!.item));
    if (later) Object.assign(s, { item: s.product!.item, makes: Math.ceil(s.product!.quantity - 1e-6) });
  });
  const real = steps.filter((s) => s.skill !== "farming" && s.skill !== "ranching" && s.amount > 0);
  return {
    steps: real.map(({ uses, product, ...s }, i) => ({ ...s, item: s.stop === "xp" && !product ? undefined : s.item, needs: real.flatMap((m, k) => (k < i && m.item && uses.has(m.item) ? [k] : [])) })),
    byHand: byHand(roots),
  };
}

function both(a: Draft["product"], b: Draft["product"]): Draft["product"] {
  return a && b && a.item === b.item ? { item: a.item, quantity: a.quantity + b.quantity } : (a ?? b);
}

/** What the plan counts on that isn't an action the queue can start. */
function byHand(roots: PlanStep[]): string[] {
  const out = new Map<string, { verb: string; name: string; quantity: number }>();
  const add = (verb: string, name: string, quantity: number) => {
    const key = `${verb} ${name}`;
    out.set(key, { verb, name, quantity: (out.get(key)?.quantity ?? 0) + quantity });
  };
  const visit = (s: PlanStep) => {
    s.children.forEach(visit);
    const name = s.item?.name ?? s.title;
    const from = s.source?.slice(0, s.source.indexOf(":"));
    const n = s.quantity ?? 0;
    if (s.enemy) add("Fight for", s.enemy.name ?? name, s.kills);
    else if (s.combat) add("Train on", s.combat.enemy.name ?? name, 0);
    else if (s.segments.some((g) => g.skill === "farming" || g.skill === "ranching")) add("Farm", name, n);
    else if (s.segments.length === 0 && s.item && n > 0 && from && from !== "row") add(from === "shop" ? "Buy" : from === "passive" ? "Harvest" : "Get", name, n);
    for (const m of s.missing) add("Get", m.item.name ?? m.item.id, m.quantity);
  };
  roots.forEach(visit);
  return [...out.values()].map((x) => (x.quantity >= 1 ? `${x.verb} ${count(x.quantity)} ${x.name}` : `${x.verb} ${x.name}`));
}
