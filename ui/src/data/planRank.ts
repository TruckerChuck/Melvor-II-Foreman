import { api } from "../api/client";
import type { NextRank, PlanGoal } from "../api/types";
import { addGoalTab, newGoalId } from "./planStore";

/**
 * A guild rank as one goal: the level to train to first, if any, then the tasks What next picked, in its order. Tasks the others
 * already do on the way, and what the Planner can't plan (ingredients kept, gold's worth), are left out.
 */
export async function planRank(r: NextRank, stay = false): Promise<void> {
  const tasks = await Promise.all(r.tasks.filter((t) => !t.along).map((t) => api.planMasteryTask(t.id)));
  const group = `rank:${r.skill}`;
  const label = `${r.skillRef.name} guild: ${r.rank}`;
  const goals: PlanGoal[] = tasks.flatMap((t) => t.goals).filter((g) => g.kind !== "note");
  // A skill's calculator goes by its name: "MelvorBase:Herblore" is "herblore".
  if (r.trainTo) goals.unshift({ id: newGoalId(), kind: "level", skill: r.skill.slice(r.skill.indexOf(":") + 1).toLowerCase(), target: r.trainTo, method: "selfsufficient" });
  if (goals.length === 0) throw new Error("None of these tasks can be planned.");
  addGoalTab(
    goals.map((g) => ({ ...g, group, groupLabel: label })),
    label,
    stay,
  );
}
