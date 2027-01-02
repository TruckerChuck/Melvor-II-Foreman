import type { PlanStep, PlanUnlock } from "../api/types";
import { addGoalBefore, newGoalId, type PlanTab } from "../data/planStore";
import { qty } from "./plannerLogic";

/** What stops a goal, in plain words, and the level that would open it. */
export interface Stop {
  text: string;
  unlock?: PlanUnlock;
}

function find(steps: PlanStep[], test: (s: PlanStep) => boolean): PlanStep | undefined {
  for (const s of steps) {
    if (test(s)) return s;
    const deeper = find(s.children, test);
    if (deeper) return deeper;
  }
  return undefined;
}

export function stopOf(roots: PlanStep[]): Stop | undefined {
  const locked = find(roots, (s) => !s.reached && !!s.unlock);
  if (locked?.unlock) {
    const u = locked.unlock;
    const what = `${u.skillRef.name} ${u.level}. You're ${u.now}.`;
    return { text: locked === roots[0] ? `Needs ${what}` : `${u.action} needs ${what}`, unlock: u };
  }
  const stuck = find(roots, (s) => !s.reached);
  if (!stuck) return undefined;
  const fights = stuck.sources.filter((s) => s.kind === "enemy");
  const why = stuck.sources.find((s) => !s.available && s.note && s.kind !== "enemy")?.note;
  if (why) return { text: `${why[0].toUpperCase()}${why.slice(1)}.` };
  // Not a level or a place that's missing: it drops where you can go, and the fight is too hard.
  if (fights.length) return { text: `${stuck.item?.name ?? "This"} drops from ${fights[0].name}${fights.length > 1 ? " and others" : ""}, and the gear you own can't win that fight yet.` };
  const short = stuck.missing[0];
  if (short) return { text: `Nothing you can do yet gives ${short.item.name ?? "this"} (${qty(short.quantity)} needed).` };
  if (stuck.enemy || /kills?/.test(stuck.title)) return { text: "The gear you own can't win this fight yet." };
  return { text: stuck.notes[0] ?? "Something this needs isn't open yet." };
}

/** Says why a goal is stuck, with a button that puts the missing level in front of it. */
export function StopNote({ stop, tab }: { stop: Stop; tab: PlanTab }) {
  const u = stop.unlock;
  return (
    <span className="plan-stop" data-help="planner.stuck">
      <span>{stop.text}</span>
      {u ? (
        <button
          type="button"
          className="btn btn--small"
          onClick={(e) => {
            e.stopPropagation();
            addGoalBefore(tab.id, { id: newGoalId(), kind: "level", skill: u.skill, target: u.level, method: "fastest" });
          }}
        >
          Add {u.skillRef.name} {u.level} first
        </button>
      ) : null}
    </span>
  );
}
