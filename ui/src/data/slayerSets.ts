import { useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { QueueFight, QueueOutfit, QueueSets } from "../api/types";
import { useFetch } from "./useFetch";

/** What each master's tasks are done in: the best single set you own, or what you have on. */
export type Wear = "best" | "worn";

const KEY = "melvor-calc.queueWear";

function load(): Record<string, Wear> {
  try {
    return (JSON.parse(localStorage.getItem(KEY) ?? "{}") as Record<string, Wear> | null) ?? {};
  } catch {
    return {};
  }
}

// One for the whole app: a master can be in the list and come after it too.
let picked = load();
const watching = new Set<() => void>();

function pick(master: string, to: Wear) {
  picked = { ...picked, [master]: to };
  try {
    localStorage.setItem(KEY, JSON.stringify(picked));
  } catch {
    /* storage unavailable: only for this time */
  }
  watching.forEach((f) => f());
}

const watch = (f: () => void) => {
  watching.add(f);
  return () => void watching.delete(f);
};

export interface MasterSets {
  /** By master; not there yet, or none for it: absent. */
  sets: ReadonlyMap<string, QueueSets>;
  /** Still looking for one of them. */
  looking: boolean;
  wear: (master: string) => Wear;
  setWear: (master: string, wear: Wear) => void;
}

/** The best set against what you wear, for these masters, worked out when the window opens. */
export function useMasterSets(masters: string[]): MasterSets {
  const ids = [...new Set(masters)].sort();
  const found = useFetch(
    ids.length
      ? () => Promise.all(ids.map((id) => api.queueSets(id).catch(() => undefined))).then((all) => new Map(all.flatMap((s, i) => (s ? [[ids[i], s] as const] : []))))
      : null,
    ids.join(","),
  );
  const wear = useSyncExternalStore(watch, () => picked);
  return {
    sets: found.value ?? new Map<string, QueueSets>(),
    looking: ids.length > 0 && found.loading,
    wear: (master) => wear[master] ?? "best",
    setWear: pick,
  };
}

/** A fight and what it is fought in. sets: for a master, by monster. first: the task there is now in a set of its own (set absent: what you wear). */
export interface Dressed {
  fight: QueueFight;
  set?: QueueOutfit;
  sets?: Record<string, QueueOutfit>;
  first?: { set?: QueueOutfit; killsPerHour: number };
}

const sameSet = (a?: QueueOutfit, b?: QueueOutfit) =>
  a === b || (!!a && !!b && a.stance === b.stance && a.spell === b.spell && a.gear.every((g) => g.id === b.gear.find((x) => x.slot === g.slot)?.id));

/**
 * A master's tasks as they will be fought. Best is each monster in what it is weak to when the queue in the game can change between two tasks (swap);
 * else the task there is now in its own set, and after it the best single one. Worn is what you wear.
 */
export function inSet(master: string, f: QueueFight, m: MasterSets, can: { dress: boolean; swap: boolean }): Dressed {
  const s = m.sets.get(master);
  if (!can.dress || !s || m.wear(master) !== "best") return { fight: f };
  if (can.swap && s.each && s.tasks) return { fight: s.each, sets: Object.fromEntries(s.tasks.flatMap((t) => (t.set ? [[t.enemy.id, t.set] as const] : []))) };
  const one: Dressed = s.best && s.bestSet ? { fight: s.best, set: s.bestSet } : { fight: f };
  const now = f.task && s.tasks?.find((t) => t.enemy.id === f.task?.id);
  return now && one.fight.ok && !sameSet(now.set, one.set) ? { ...one, first: { set: now.set, killsPerHour: now.killsPerHour } } : one;
}

/** What changes: what goes on, and what comes off for it. */
export function changes(from: QueueOutfit, to: QueueOutfit): { on: string[]; off: string[] } {
  const had = new Map(from.gear.map((g) => [g.slot, g]));
  const has = new Set(to.gear.map((g) => g.id));
  return {
    on: to.gear.filter((g) => g.id && g.id !== had.get(g.slot)?.id).map((g) => g.name),
    off: from.gear.filter((g) => g.id && !has.has(g.id)).map((g) => g.name),
  };
}
