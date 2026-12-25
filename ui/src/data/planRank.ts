import { api } from "../api/client";
import type { NextRank, NextTask, PlanGoal } from "../api/types";
import { addGoalTab, newGoalId } from "./planStore";

/**
 * A guild rank as one goal: the level to train to first, if any, then the tasks What next picked, in its order. Tasks the others
 * already do on the way are left out. Planned again, it replaces the old one.
 */
export async function planRank(r: NextRank, stay = false): Promise<void> {
  // A skill's calculator goes by its name: "MelvorBase:Herblore" is "herblore".
  const skill = r.skill.slice(r.skill.indexOf(":") + 1).toLowerCase();
  const tasks = r.tasks.filter((t) => !t.along);
  const planned = await Promise.all(tasks.map((t) => api.planMasteryTask(t.id)));
  const goals = tasks.flatMap((t, i) => rankGoals(skill, t, planned[i].goals));
  if (r.trainTo) goals.unshift({ id: newGoalId(), kind: "level", skill, target: r.trainTo, method: "selfsufficient" });
  if (goals.length === 0) throw new Error("None of these tasks can be planned.");
  const label = `${r.skillRef.name} guild: ${r.rank}`;
  addGoalTab(
    goals.map((g) => ({ ...g, group: `rank:${r.skill}`, groupLabel: label })),
    label,
    stay,
  );
}

/** A task's goals as part of a rank: only what the tasks before it leave of it, done the way What next timed it. */
function rankGoals(skill: string, t: NextTask, goals: PlanGoal[]): PlanGoal[] {
  const real = goals.filter((g) => g.kind !== "note");
  if (!t.row || !t.left) return real;
  // Counted by something no goal stands for (gold's worth of items, ingredients kept): the action that does it, as often as it takes.
  if (real.length === 0)
    return t.times ? [{ id: newGoalId(), kind: "action", skill, rowId: t.row, rowName: t.how, count: Math.ceil(t.times - 1e-6), label: t.name }] : [];
  const [g] = real;
  const left = Math.ceil(t.left - 1e-6);
  if (real.length > 1) return real;
  if (g.kind === "action" && g.skill === skill) return [{ ...g, count: left, rows: g.rows?.includes(t.row) ? [t.row] : g.rows }];
  if (g.kind === "item" && g.from === skill) return [{ ...g, quantity: left }];
  return real;
}
