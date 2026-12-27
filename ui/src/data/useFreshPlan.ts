import { useEffect, useState } from "react";
import { useGameData } from "./GameDataContext";
import { computePlan, usePlan } from "./planStore";

/** How old a plan can be, with a newer save there, before it is worked out again. */
const REPLAN_MS = 30_000;

/**
 * The plan worked out again from the save as it is when the window opens, and every so often while it stays open. The Planner keeps the plan you
 * began with, to measure your progress against it, and the queue does whatever it is sent: with that one it would make again what you made since.
 */
export function useFreshPlan(): { fresh: boolean; error?: string } {
  const { version } = useGameData();
  const plan = usePlan();
  const [opened] = useState(() => ({ at: Date.now(), version, upToDate: plan.computedVersion === version && (!plan.status || plan.status.finished) }));
  useEffect(() => {
    if (!opened.upToDate) void computePlan(opened.version);
  }, [opened]);
  const { computedAt, computedVersion, status } = plan;
  useEffect(() => {
    if (computedVersion !== version && status?.finished && Date.now() - (computedAt ?? 0) > REPLAN_MS) void computePlan(version);
  }, [version, computedAt, computedVersion, status]);
  const fresh = opened.upToDate || (plan.computedAt ?? 0) >= opened.at;
  return { fresh, error: fresh ? undefined : plan.error };
}
