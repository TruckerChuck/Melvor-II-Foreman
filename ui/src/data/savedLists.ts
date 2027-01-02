import type { PlanGoal } from "../api/types";
import { loadThen, saveThen, type Then } from "./gameQueue";
import { planSnapshot, restorePlan, tabId, type GoalMeta } from "./planStore";
import { again, keptList, setList, type ListEntry } from "./queueList";

/** Everything the list is: the goals, what is between them and how long each gets, and what comes when it's done. */
export interface WholeList {
  goals: PlanGoal[];
  meta: Record<string, GoalMeta>;
  list: ListEntry[];
  then?: Then;
}

/** One you kept under a name, to do again some other night. */
export interface SavedList extends WholeList {
  name: string;
  at: number;
}

export const wholeList = (): WholeList => ({ ...planSnapshot(), list: keptList(), then: loadThen() });

/** Puts a list in place of the one there is. */
export function putList(w: WholeList): void {
  restorePlan(w);
  setList(w.list);
  if (w.then) saveThen(w.then);
}

const KEY = "melvor-calc.savedLists";

export function savedLists(): SavedList[] {
  try {
    const kept = JSON.parse(localStorage.getItem(KEY) ?? "[]") as SavedList[];
    return Array.isArray(kept) ? kept.filter((l) => typeof l?.name === "string" && Array.isArray(l.goals) && Array.isArray(l.list)) : [];
  } catch {
    return [];
  }
}

function keep(lists: SavedList[]): boolean {
  try {
    localStorage.setItem(KEY, JSON.stringify(lists));
    return true;
  } catch {
    return false;
  }
}

/** Keeps the list as it is, without what's done in it. The same name again takes its place. False: there's no room for it. */
export function saveAs(name: string): boolean {
  const { goals, meta, list, then } = wholeList();
  const open = goals.filter((g) => !meta[tabId(g)]?.done);
  const tabs = new Set(open.map(tabId));
  const own = Object.fromEntries(Object.entries(meta).filter(([tab]) => tabs.has(tab)));
  return keep([{ name, at: Date.now(), goals: open, meta: own, list, then }, ...savedLists().filter((l) => l.name !== name)]);
}

export const forget = (name: string) => keep(savedLists().filter((l) => l.name !== name));

/** As it was saved, to do all over: what's between the goals is new again. */
export const openSaved = (l: SavedList) => putList({ ...l, list: l.list.map((e) => ("extra" in e ? { ...e, extra: again(e.extra) } : e)) });
