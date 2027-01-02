import type { PlanStep, SellGoal } from "../api/types";
import type { PlanTab } from "./planStore";

/**
 * What the Planner's goals take from the bank, so that Sell or keep holds on to it. Goals run in order, and use what the ones before them (shared: what is
 * made first for several) make: only the rest is from the bank. Of something a goal is for, what counts towards it is held too.
 */
export function goalNeeds(tabs: PlanTab[], steps: PlanStep[], name: (t: PlanTab) => string): SellGoal[] {
  const made = new Map<string, number>();
  const work = (roots: PlanStep[]) => {
    const takes = new Map<string, number>();
    const visit = (s: PlanStep) => {
      for (const q of s.produced) made.set(q.item.id, (made.get(q.item.id) ?? 0) + q.quantity);
      for (const q of s.consumed) takes.set(q.item.id, (takes.get(q.item.id) ?? 0) + q.quantity);
      s.children.forEach(visit);
    };
    roots.forEach(visit);
    return takes;
  };
  const ofGoal = new Map(steps.map((s) => [s.goalId, s]));
  const shared = steps.filter((s) => s.goalId.startsWith("shared:"));
  const out: SellGoal[] = [];
  const add = (label: string, guild: boolean, takes: Map<string, number>) => {
    const items = [...takes].flatMap(([item, n]) => {
      const fromMade = Math.min(made.get(item) ?? 0, n);
      made.set(item, (made.get(item) ?? 0) - fromMade);
      return n - fromMade > 1e-6 ? [{ item, quantity: n - fromMade }] : [];
    });
    if (items.length) out.push({ name: label, guild, items });
  };
  if (shared.length) add("several goals", false, work(shared));
  for (const t of tabs) {
    if (t.meta.done) continue;
    const takes = work(t.goals.flatMap((g) => ofGoal.get(g.id) ?? []));
    for (const g of t.goals) if (g.kind === "item" && g.item && g.quantity && g.useBank !== false && !g.task) takes.set(g.item, (takes.get(g.item) ?? 0) + g.quantity);
    add(name(t), t.goals.some((g) => !!g.task || /^(mt|rank):/.test(g.group ?? "")), takes);
  }
  return out;
}
