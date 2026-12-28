import { createContext } from "react";
import type { CalcSkill, ItemSummary, PlanGoal, PlanStep, PlanTrackNode, TrainSpot } from "../api/types";
import { newGoalId, type PlanTab } from "../data/planStore";
import { formatHours, formatNumber } from "../lib/format";

type Lookup = (id: string, type?: "Item" | "Pet") => ItemSummary | undefined;

/** Shared logic of the Planner screens (goal tabs, Overview, Steps/Tree views): naming, progress, live state. */

export function n(v: number): string {
  return formatNumber(Math.round(v));
}

export function qty(v: number): string {
  return formatNumber(Math.ceil(v - 1e-9));
}

/** What the save says now, for progress bars drawn over a computed plan without recomputing it. */
export interface LiveInfo {
  xp: Record<string, number>;
  bank: (itemId: string) => number;
  startBank: Record<string, number>;
  /** The save's current action name and skill name (header), e.g. "Ironsteel Bar" / "Smithing". */
  action?: string;
  skillName?: string;
  /** Tracked progress against the plan's baseline (host-side, high-water marked): share per step and per goal. */
  track?: { nodes: Record<string, number>; goals: Record<string, number>; pathOf: (s: PlanStep) => string | undefined };
}
export const LiveContext = createContext<LiveInfo | undefined>(undefined);

/** Every step's path in the result's step trees ("0/2/1"), as POST /api/plan/progress names them. */
const paths = new WeakMap<PlanStep[], Map<PlanStep, string>>();
export function pathIndex(steps: PlanStep[]): Map<PlanStep, string> {
  let m = paths.get(steps);
  if (!m) {
    const map = new Map<PlanStep, string>();
    const walk = (s: PlanStep, p: string) => {
      map.set(s, p);
      s.children.forEach((c, i) => walk(c, `${p}/${i}`));
    };
    steps.forEach((s, i) => walk(s, String(i)));
    paths.set(steps, (m = map));
  }
  return m;
}

/** The result's steps as tracking nodes (own hours, makes, spends, XP), for POST /api/plan/progress. */
export function trackNodes(steps: PlanStep[]): PlanTrackNode[] {
  const out: PlanTrackNode[] = [];
  const rec = (list: { item: { id: string }; quantity: number }[]) => Object.fromEntries(list.map((q) => [q.item.id, q.quantity]));
  for (const [s, path] of pathIndex(steps))
    out.push({
      path,
      goalId: s.goalId,
      item: s.item?.id,
      hours: s.hours,
      produced: rec(s.produced),
      consumed: rec(s.consumed),
      xp: s.skills.filter((k) => k.xpGained > 0).map((k) => ({ skill: k.skill.id, startXp: k.startXp, xpGained: k.xpGained })),
    });
  return out;
}

/**
 * Share done of a step (0–1) by what the save shows now. With tracking: the goal's share (a target's root step) or
 * the step's own; otherwise bank gained toward an item, else XP toward its levels.
 */
export function stepFraction(step: PlanStep, goal: PlanGoal | undefined, live: LiveInfo): number | undefined {
  if (live.track) {
    if (goal && live.track.goals[goal.id] !== undefined) return live.track.goals[goal.id];
    const p = live.track.pathOf(step);
    if (p !== undefined && live.track.nodes[p] !== undefined) return live.track.nodes[p];
    if (goal) return undefined;
  }
  if (step.item) {
    const now = live.bank(step.item.id);
    if (goal?.kind === "item" && goal.useBank !== false && !goal.from && goal.quantity) return Math.min(1, now / goal.quantity);
    const made = step.produced.find((p) => p.item.id === step.item!.id)?.quantity ?? 0;
    if (made <= 0) return step.reached ? 1 : undefined;
    return clamp01((now - (live.startBank[step.item.id] ?? 0)) / made);
  }
  const skills = goal?.kind === "combat" ? step.skills.filter((k) => goal.skills?.includes(k.skill.id)) : [...step.skills].sort((a, b) => b.xpGained - a.xpGained).slice(0, 1);
  const parts = skills.filter((k) => k.xpGained > 0).map((k) => clamp01(((live.xp[k.skill.id] ?? k.startXp) - k.startXp) / k.xpGained));
  return parts.length ? Math.min(...parts) : undefined;
}

export function clamp01(v: number): number {
  return Number.isFinite(v) ? Math.max(0, Math.min(1, v)) : 0;
}

/** The step is what the character is doing right now (an action of one of its segments, or its training enemy). */
export function stepIsNow(step: PlanStep, live: LiveInfo, spot?: TrainSpot): boolean {
  if (!live.action) return false;
  if ((step.combat ?? spot)?.enemy.name === live.action || step.enemy?.name === live.action) return true;
  return step.segments.some((s) => s.row.name === live.action) || step.children.some((c) => stepIsNow(c, live));
}



const COMBAT_SHORT: Record<string, string> = {
  "MelvorBase:Attack": "Attack",
  "MelvorBase:Strength": "Strength",
  "MelvorBase:Defence": "Defence",
  "MelvorBase:Hitpoints": "Hitpoints",
  "MelvorBase:Ranged": "Ranged",
  "MelvorBase:Magic": "Magic",
  "MelvorBase:Prayer": "Prayer",
  "MelvorBase:Slayer": "Slayer",
};

function idName(id: string): string {
  return id.slice(id.indexOf(":") + 1).replace(/_/g, " ");
}

/** A short name for a goal, from what it asks for ("Smithing 50", "Iron Bar ×100"). */
export function goalTitle(g: PlanGoal, skills: CalcSkill[], lookup: Lookup): string {
  if (g.label && g.kind !== "note" && (g.kind !== "kill" || g.group)) return g.label;
  const skill = () => skills.find((s) => s.key === g.skill)?.name ?? g.skill ?? "Skill";
  switch (g.kind) {
    case "level":
      return `${skill()} ${g.target ?? ""}`.trim();
    case "action":
      return `${g.rowName ?? skill()} ×${formatNumber(g.count ?? 0)}`;
    case "item":
      return g.item ? `${lookup(g.item, "Item")?.name ?? idName(g.item)} ×${formatNumber(g.quantity ?? 0)}` : "Get an item";
    case "combat":
      return `${(g.skills ?? []).map((s) => COMBAT_SHORT[s] ?? idName(s)).join(" / ") || "Combat"} ${g.target ?? ""}`.trim();
    case "kill":
      return g.label ? `${g.label} ×${formatNumber(g.count ?? 0)}` : `Fight ×${formatNumber(g.count ?? 0)}`;
    case "technique":
      return `${g.technique ? idName(g.technique) : "Technique"} ${g.target ?? ""}`.trim();
    case "note":
      return g.text?.trim() || "Checklist";
  }
}

/** A tab's name: its own, else the Mastery task's, else its first goal's. */
export function tabName(t: PlanTab, skills: CalcSkill[], lookup: Lookup): string {
  return t.meta.name?.trim() || t.goals[0].groupLabel || goalTitle(t.goals[0], skills, lookup);
}

export interface TabStats {
  /** Some goal of it is in the computed plan (else hours means nothing yet). */
  planned: boolean;
  hours: number;
  /** Share done by the save (time-weighted over its goals), when the plan and save say. */
  fraction?: number;
  now: boolean;
  /** Some goal of it isn't reached by the plan. */
  stuck: boolean;
}

/** Everything planned for it is there, or the game calls it done. */
export function goalDone(s: TabStats): boolean {
  return !s.stuck && (s.fraction ?? 0) >= 0.999;
}

/** Time, progress and "doing it now" of one tab from the computed steps and the save. */
export function tabStats(t: PlanTab, steps: Map<string, PlanStep>, live: LiveInfo | undefined): TabStats {
  let hours = 0;
  let doneHours = 0;
  let weighed = false;
  let now = false;
  let stuck = false;
  let planned = false;
  for (const g of t.goals) {
    const s = steps.get(g.id);
    if (!s) continue;
    planned = true;
    hours += s.totalHours;
    if (!s.reached && g.kind !== "note") stuck = true;
    if (!live) continue;
    const f = stepFraction(s, g, live);
    if (f !== undefined) weighed = true;
    doneHours += s.totalHours * (f ?? 0);
    if (stepIsNow(s, live, g.spot)) now = true;
  }
  return { planned, hours, fraction: weighed && hours > 0 ? doneHours / hours : undefined, now, stuck };
}

export const GOAL_KINDS: [PlanGoal["kind"], string][] = [
  ["level", "Reach a skill level"],
  ["action", "Do an action N times"],
  ["item", "Get an item"],
  ["combat", "Train combat skills"],
  ["kill", "Kill an enemy N times"],
  ["technique", "Agility technique level"],
  ["note", "Checklist line"],
];

/** A new goal of this kind with sensible defaults. */
export function newGoal(kind: PlanGoal["kind"], skills: CalcSkill[]): PlanGoal {
  const first = skills[0];
  switch (kind) {
    case "level":
      return { id: newGoalId(), kind, skill: first?.key, target: Math.min(120, (first?.level ?? 1) + 1), method: "fastest" };
    case "action":
      return { id: newGoalId(), kind, skill: first?.key, count: 100 };
    case "item":
      return { id: newGoalId(), kind, quantity: 1, useBank: true };
    case "combat":
      return { id: newGoalId(), kind, skills: ["MelvorBase:Attack"], target: 50 };
    case "kill":
      return { id: newGoalId(), kind, enemies: [], count: 100 };
    case "technique":
      return { id: newGoalId(), kind, target: 10, useBank: true };
    default:
      return { id: newGoalId(), kind: "note", text: "" };
  }
}

/** A goal's time; exactly none (its fights are counted on another goal) reads "0 min", not formatHours' 1 min floor. */
export function planHours(h: number): string {
  return h <= 1e-9 ? "0 min" : formatHours(h);
}
