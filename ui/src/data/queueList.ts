import { useSyncExternalStore } from "react";
import type { FightKind, GameQueueState, PlanGoal, QueueFight, QueueStep, QueueThen } from "../api/types";
import { formatHours } from "../lib/format";
import { fightSteps, rowKey } from "./gameQueue";
import type { Dressed } from "./slayerSets";

/**
 * Something put between the goals: a master's tasks, a dungeon, or something that makes money ("skill", with its calculator's key). stop: after amount
 * tasks or runs, at a Slayer level, after amount hours, or when food, ammo or materials are out. done: the game did it, so it isn't sent again.
 */
export interface Extra {
  key: string;
  kind: Exclude<FightKind, "enemy"> | "skill";
  id: string;
  skill?: string;
  name: string;
  stop: "actions" | "level" | "hours" | "out";
  amount: number;
  done?: boolean;
}

/** One line of the list: a goal of the Planner (its tab) or something between them. limit: the hours it gets at most, before the game moves on (absent: as long as it takes). */
export type ListEntry = ({ goal: string } | { extra: Extra }) & { limit?: number };

/** What a line goes by, here and in the game: the goal's tab, or the extra's own key. */
export const keyOf = (e: ListEntry) => ("goal" in e ? e.goal : e.extra.key);

const KEY = "melvor-calc.queueList";

function loadList(): ListEntry[] {
  try {
    const list = JSON.parse(localStorage.getItem(KEY) ?? "[]") as ListEntry[];
    return Array.isArray(list) ? list.filter((e) => ("goal" in e ? typeof e.goal === "string" : typeof e.extra?.id === "string" && Number.isFinite(e.extra.amount))) : [];
  } catch {
    return [];
  }
}

let list = loadList();
const watching = new Set<() => void>();

/** The list as it is kept: what is between the goals, and how long each line gets. The goals themselves are the Planner's (see arrange). */
export const keptList = () => list;

export function setList(next: ListEntry[]): void {
  list = next;
  try {
    localStorage.setItem(KEY, JSON.stringify(next));
  } catch {
    /* storage unavailable: only for this time */
  }
  watching.forEach((w) => w());
}

const watch = (w: () => void) => {
  watching.add(w);
  return () => void watching.delete(w);
};

/** The same, for a page that shows it. */
export const useKeptList = () => useSyncExternalStore(watch, keptList);

/** Puts something at the end of the list. */
export const addExtra = (extra: Extra) => setList([...list, { extra }]);

/**
 * The list with the goals there are now, in the Planner's order: each goal is worked out from what the one before leaves. What was put between them
 * stays behind the goal it was behind; a goal that's new comes last.
 */
export function arrange(kept: ListEntry[], goals: string[]): ListEntry[] {
  const behind = new Map<string | undefined, ListEntry[]>();
  const limits = new Map<string, number>();
  let last: string | undefined;
  for (const e of kept) {
    if ("goal" in e) {
      if (e.limit) limits.set(e.goal, e.limit);
      last = goals.includes(e.goal) ? e.goal : last;
    } else behind.set(last, [...(behind.get(last) ?? []), e]);
  }
  const extras = (goal?: string) => behind.get(goal) ?? [];
  return [...extras(), ...goals.flatMap((goal): ListEntry[] => [limits.has(goal) ? { goal, limit: limits.get(goal) } : { goal }, ...extras(goal)])];
}

/** Two neighbours swapped. */
export function moved(list: ListEntry[], index: number, by: -1 | 1): ListEntry[] {
  const to = index + by;
  if (to < 0 || to >= list.length) return list;
  const out = [...list];
  [out[index], out[to]] = [out[to], out[index]];
  return out;
}

/** Where in the list sent last each extra was, and how much of it; parts: how much each of its steps was for, when it had several. Goals are worked out again from your save; for these only the game knows. */
export type SentExtras = Record<string, { at: number; amount: number; parts?: number[] }>;

const SENT_KEY = "melvor-calc.queueListSent";

export function loadSent(): SentExtras {
  try {
    return (JSON.parse(localStorage.getItem(SENT_KEY) ?? "{}") as SentExtras | null) ?? {};
  } catch {
    return {};
  }
}

export function saveSent(sent: SentExtras): void {
  try {
    localStorage.setItem(SENT_KEY, JSON.stringify(sent));
  } catch {
    /* storage unavailable: only for this time */
  }
}

// ---- is the game's list still this one? ----

/** The lines as they were sent, in order: what each goes by, and all there is to change about it. then: what comes when it's done. */
export interface SentLines {
  lines: [key: string, what: string][];
  then?: string;
}

const LINES_KEY = "melvor-calc.queueLines";

export function loadLines(): SentLines | undefined {
  try {
    return (JSON.parse(localStorage.getItem(LINES_KEY) ?? "null") as SentLines | null) ?? undefined;
  } catch {
    return undefined;
  }
}

export function saveLines(sent: SentLines): void {
  try {
    localStorage.setItem(LINES_KEY, JSON.stringify(sent));
  } catch {
    /* storage unavailable: it says nothing about changes then */
  }
}

/** All of a line that the game would do otherwise when it changes. A goal's name and colour aren't. */
export function lineOf(e: ListEntry, goals: (tab: string) => PlanGoal[]): [string, string] {
  if ("extra" in e) {
    const { kind, id, skill, stop, amount } = e.extra;
    return [keyOf(e), JSON.stringify([kind, id, skill, stop, stop === "out" ? 0 : amount, e.limit ?? 0])];
  }
  return [keyOf(e), JSON.stringify([goals(e.goal).map((g) => ({ ...g, label: undefined, groupLabel: undefined, rowName: undefined, spot: undefined })), e.limit ?? 0])];
}

/** Whether the list is another one than the game has. over: lines there's nothing left to do of, which make no difference any more. */
export function changedSince(sent: SentLines | undefined, now: SentLines, over: (key: string) => boolean): boolean {
  if (!sent) return false;
  const left = (l: SentLines) => l.lines.filter(([key]) => !over(key));
  return sent.then !== now.then || JSON.stringify(left(sent)) !== JSON.stringify(left(now));
}

/** The game left it because it had all the hours it gets. */
export const timeUp = (why: string | null | undefined) => !!why?.startsWith("moved on after");

/** An extra as it is now: done, or what's left of it, after what the game did of the list sent last. */
export function leftOf(x: Extra, sent: SentExtras, doing: GameQueueState["doing"]): Extra {
  const was = sent[x.key];
  if (x.done || !was || !doing?.taken) return x;
  const parts = was.parts ?? [was.amount];
  const on = doing.at - was.at;
  // Left before it was there (out of arrows): that isn't done. How far it got isn't known, so all of it counts. Out of the time it got: that's what it got.
  if (on >= parts.length && parts.some((_, i) => doing.ended?.[was.at + i] && !timeUp(doing.ended[was.at + i]))) return x;
  if (on >= parts.length || doing.then || doing.state === "done") return { ...x, done: true };
  const through = on < 0 ? 0 : parts.slice(0, on).reduce((n, p) => n + p, 0) + doing.share * parts[on];
  if (through <= 0 || (x.stop !== "actions" && x.stop !== "hours")) return x;
  const left = x.amount - through;
  if (left <= 0.01) return { ...x, done: true };
  return { ...x, amount: x.stop === "hours" ? Math.max(0.1, Math.round(left * 10) / 10) : Math.max(1, Math.ceil(left - 1e-6)) };
}

let made = 0;
export const newKey = () => `${Date.now().toString(36)}-${made++}`;

/** The same once more. */
export const again = (x: Extra): Extra => ({ ...x, key: newKey(), done: undefined });

/** What can go between the goals, with a first guess at how much of it. */
export function extrasOf(options: QueueThen): { value: string; label: string; make: () => Extra }[] {
  const fight = (f: QueueFight, kind: "slayer" | "dungeon", amount: number) => ({
    value: `${kind}:${f.id}`,
    label: `${kind === "slayer" ? "Slayer" : "Dungeon"}: ${f.name}`,
    make: (): Extra => ({ key: newKey(), kind, id: f.id, name: f.name, stop: "actions", amount }),
  });
  return [
    ...options.slayer.filter((f) => f.ok).map((f) => fight(f, "slayer", 5)),
    ...options.dungeons.map((f) => fight(f, "dungeon", 20)),
    ...options.money.map((m) => ({
      value: rowKey(m),
      label: `Make money: ${m.name} (${m.skill.name})`,
      make: (): Extra => ({ key: newKey(), kind: "skill", id: m.id, skill: m.skillKey, name: m.name, stop: "hours", amount: Math.max(1, Math.min(3, Math.floor(m.hours))) }),
    })),
  ];
}

/** An extra as its steps, with what the game says about it now; or why it can't be done. */
export function extraStep(x: Extra, options: QueueThen, wearing: (f: QueueFight) => Dressed): { steps: QueueStep[]; why?: string; note?: string } {
  const steps: QueueStep[] = [];
  if (x.done) return { steps };
  if (x.kind === "skill") {
    const row = options.money.find((m) => m.id === x.id && m.skillKey === x.skill);
    if (!row) return { steps, why: "You can't do this one now, or it isn't among the best for money any more" };
    if (!(x.amount > 0) || !(row.actionsPerHour > 0)) return { steps, why: "Say for how long" };
    const hours = row.runsOut ? Math.min(x.amount, row.hours) : x.amount;
    return {
      steps: [{ skill: row.skillKey, row: row.id, name: row.name, stop: "actions", amount: Math.max(1, Math.round(hours * row.actionsPerHour)), hours, until: `about ${formatHours(hours)}` }],
      note: row.runsOut && x.amount > row.hours ? `You have materials for ${formatHours(row.hours)}` : undefined,
    };
  }
  const there = (x.kind === "slayer" ? options.slayer : options.dungeons).find((o) => o.id === x.id);
  const dressed = there && wearing(there);
  const f = dressed?.fight;
  if (!f) return { steps, why: x.kind === "dungeon" ? "It isn't safe with what you're wearing now" : "This master isn't open to you now" };
  if (!f.ok) return { steps, why: f.why ?? "It could kill you" };
  if (x.stop !== "out" && !(x.amount >= 1)) return { steps, why: x.stop === "level" ? "Say which Slayer level" : "Say how many" };
  const stop = x.stop === "hours" ? "actions" : x.stop;
  return {
    steps: fightSteps(dressed, f.name, stop, Math.floor(x.amount)),
    note: f.lastsHours !== undefined ? `You have ${f.outOf?.name ?? "food and ammo"} for about ${formatHours(f.lastsHours)}` : undefined,
  };
}
