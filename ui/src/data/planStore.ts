import { useSyncExternalStore } from "react";
import { api } from "../api/client";
import type { JobStatus, PlanGoal, PlanResult, PlanFarming, PlanLoadout, PlanStep, PlanTrack } from "../api/types";
import { NOT_ITEMS } from "./notItems";
import { plannerLayout } from "./plannerLayout";

/**
 * The Planner's plan, kept outside the screen so it survives switching screens (and is saved in localStorage):
 * the ordered goals, and the host job working them out. Any tab can add goals ("+ Plan").
 */
export interface PlanState {
  goals: PlanGoal[];
  /** The latest job status (progress while it runs). */
  status?: JobStatus<PlanResult>;
  /** The last finished result (kept while a recompute runs, so the page doesn't blink). */
  result?: PlanResult;
  error?: string;
  /** The goals the shown result was computed for; different goals need a recompute. */
  computedFor?: string;
  /** The save version the result was computed from. */
  computedVersion?: string;
  /** When the shown result was computed (ms): its live progress (high-water marks) belongs to it. */
  computedAt?: number;
  /** Every fight uses the best loadout you own (searched per enemy): slower. */
  alwaysBestLoadout: boolean;
  /** Overnight friendly (WIP): fewer, longer jobs over the fastest total. */
  overnight: boolean;
  /** Merged mode: items two or more goals make are planned first, sized for all of them. */
  mergeShared: boolean;
  /** Food, ammo, runes and potions fights use are made or bought as steps (off: the bank's, then the shopping list). */
  fightSupplies: boolean;
  /** Farming for the plan: compost (none unless chosen) and plots per category (missing: every unlocked one). */
  farming: PlanFarming;
  /** Settings of every loadout / training search the plan makes. */
  loadout: PlanLoadout;
  /** Item ids the planner takes as free and unlimited (default: empty; farming produce comes from the plots). */
  whitelist: string[];
  /** Item ids the planner treats as nonexistent (default: the pickaxes that come from geodes). */
  blacklist: string[];
  /** False until the lists are read from storage or seeded from the host's defaults. */
  listsReady: boolean;
  /** Per goal tab (tabId): name, colour, done. */
  meta: Record<string, GoalMeta>;
  /** The open tab: "overview" or a tabId. */
  tab: string;
}

/**
 * A goal tab's own settings. A tab is a run of goals sharing `group` (a Mastery task, or targets added to a goal), or
 * one ungrouped goal; its id is `group ?? id` (see tabId).
 */
export interface GoalMeta {
  name?: string;
  color: string;
  /** Marked done: listed under "Done", left out of the plan. */
  done?: boolean;
  /** This goal's own Overnight friendly / fight supplies (Goal settings); missing: the plan's. */
  overnight?: boolean;
  fightSupplies?: boolean;
}

const STORAGE_KEY = "planner.plan";

function load(): PlanGoal[] {
  try {
    const raw = localStorage.getItem(STORAGE_KEY);
    const parsed = raw ? (JSON.parse(raw) as unknown) : [];
    // "Get Fists" used to be added by the tree of no item at all, and could never be finished.
    return Array.isArray(parsed) ? (parsed as PlanGoal[]).filter((g) => !(g.kind === "item" && g.item && NOT_ITEMS.has(g.item))).map(fixTask) : [];
  } catch {
    return [];
  }
}

/**
 * Guild tasks added before 1.5.1. "Cook 104 pancakes" was planned as if the bank were empty, and with pancakes from anywhere: it's what
 * that skill makes, from what the bank holds. And "complete 600 steps" was planned as 600 crafts.
 */
function fixTask(g: PlanGoal): PlanGoal {
  const group = /^(?:mt|rank):MelvorBase:([A-Za-z]+?)(?:Task\d+)?$/.exec(g.group ?? "");
  if (!group) return g;
  if (g.kind === "item" && g.useBank === false && !g.from) {
    return { ...g, useBank: undefined, from: (/\(([A-Za-z]+)\)$/.exec(g.label ?? "")?.[1] ?? group[1]).toLowerCase() };
  }
  return g.kind === "action" && !g.steps && g.label?.startsWith("Complete steps") ? { ...g, steps: true } : g;
}

const ALWAYS_BEST_KEY = "planner.alwaysBestLoadout";

function loadAlwaysBest(): boolean {
  try {
    return localStorage.getItem(ALWAYS_BEST_KEY) === "1";
  } catch {
    return false;
  }
}

const MERGE_KEY = "planner.mergeShared";

function loadMerge(): boolean {
  try {
    return localStorage.getItem(MERGE_KEY) === "1";
  } catch {
    return false;
  }
}

/** Turns merged mode ("Run shared steps first") on or off (the plan recomputes: the key changes). */
export function setMergeShared(on: boolean) {
  try {
    localStorage.setItem(MERGE_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ mergeShared: on });
}

const OVERNIGHT_KEY = "planner.overnight";

function loadOvernight(): boolean {
  try {
    return localStorage.getItem(OVERNIGHT_KEY) === "1";
  } catch {
    return false;
  }
}

const FIGHT_SUPPLIES_KEY = "planner.fightSupplies";

function loadFightSupplies(): boolean {
  try {
    return localStorage.getItem(FIGHT_SUPPLIES_KEY) !== "0";
  } catch {
    return true;
  }
}

const LOADOUT_KEY = "planner.loadout";

export const DEFAULT_PLAN_LOADOUT: PlanLoadout = { prayers: "search", imbuement: "search", nonConsumableToolbelt: false };

function loadLoadout(): PlanLoadout {
  try {
    const raw = localStorage.getItem(LOADOUT_KEY);
    const v = raw ? (JSON.parse(raw) as Partial<PlanLoadout>) : {};
    return {
      prayers: v.prayers === "none" ? "none" : "search",
      imbuement: v.imbuement === "none" ? "none" : "search",
      nonConsumableToolbelt: v.nonConsumableToolbelt === true,
    };
  } catch {
    return DEFAULT_PLAN_LOADOUT;
  }
}

/** Changes the plan's loadout search settings (the plan recomputes: the key changes). */
export function setPlanLoadout(patch: Partial<PlanLoadout>) {
  const loadout = { ...state.loadout, ...patch };
  try {
    localStorage.setItem(LOADOUT_KEY, JSON.stringify(loadout));
  } catch {
    /* kept for this session */
  }
  set({ loadout });
}

const FARMING_KEY = "planner.farming";

function loadFarming(): PlanFarming {
  try {
    const raw = localStorage.getItem(FARMING_KEY);
    if (!raw) return {};
    const p = JSON.parse(raw) as PlanFarming;
    return { compost: typeof p.compost === "string" ? p.compost : undefined, plots: p.plots && typeof p.plots === "object" ? p.plots : undefined };
  } catch {
    return {};
  }
}

const LISTS_KEY = "planner.lists";
/** v2: logs left the whitelist (the old default, every Farming product, had the tree plots' logs). */
const LISTS_VERSION = 2;

function loadLists(): { whitelist: string[]; blacklist: string[] } | undefined {
  try {
    const raw = localStorage.getItem(LISTS_KEY);
    if (!raw) return undefined;
    const p = JSON.parse(raw) as { v?: unknown; whitelist?: unknown; blacklist?: unknown };
    const ids = (v: unknown) => (Array.isArray(v) ? v.filter((x): x is string => typeof x === "string") : []);
    let whitelist = ids(p.whitelist);
    // Lists saved before v2: take the logs off (they come from Woodcutting or the tree plots now).
    if (typeof p.v !== "number" || p.v < 2) whitelist = whitelist.filter((id) => !/^MelvorBase:\w*Log$/.test(id));
    return { whitelist, blacklist: ids(p.blacklist) };
  } catch {
    return undefined;
  }
}

const storedLists = loadLists();

const RESULT_KEY = "planner.result";

interface StoredResult {
  result: PlanResult;
  computedFor: string;
  computedVersion?: string;
  computedAt?: number;
}

/** The last computed plan, kept so it (and the baseline its progress is measured from) survives a restart. */
function loadResult(): Partial<StoredResult> {
  try {
    const raw = localStorage.getItem(RESULT_KEY);
    const p = raw ? (JSON.parse(raw) as StoredResult) : undefined;
    return p && p.result && Array.isArray(p.result.steps) && typeof p.computedFor === "string" ? p : {};
  } catch {
    return {};
  }
}

function saveResult() {
  try {
    if (state.result && state.computedFor)
      localStorage.setItem(
        RESULT_KEY,
        JSON.stringify({ result: state.result, computedFor: state.computedFor, computedVersion: state.computedVersion, computedAt: state.computedAt }),
      );
    else localStorage.removeItem(RESULT_KEY);
  } catch {
    // Too big for storage: kept for this session only.
    try {
      localStorage.removeItem(RESULT_KEY);
    } catch {
      /* storage unavailable */
    }
  }
}

const HW_KEY = "planner.highWater";

/**
 * Live progress with high-water marks: a step's or goal's share never goes down while the same plan is shown (items
 * made and then sold or spent elsewhere stay counted). Kept per computed plan (`at`); a new plan starts afresh.
 */
export function withHighWater(track: PlanTrack, at: number | undefined): PlanTrack {
  let stored: { at?: number; nodes: Record<string, number>; goals: Record<string, number> } = { nodes: {}, goals: {} };
  try {
    const raw = localStorage.getItem(HW_KEY);
    const p = raw ? (JSON.parse(raw) as typeof stored) : undefined;
    if (p && p.at === at && p.nodes && p.goals) stored = p;
  } catch {
    /* start afresh */
  }
  const merge = (now: Record<string, number>, old: Record<string, number>) => {
    const out: Record<string, number> = { ...old };
    for (const [k, v] of Object.entries(now)) out[k] = Math.max(v, old[k] ?? 0);
    return out;
  };
  const nodes = merge(track.nodes, stored.nodes);
  const goals = merge(track.goals, stored.goals);
  try {
    localStorage.setItem(HW_KEY, JSON.stringify({ at, nodes, goals }));
  } catch {
    /* kept for this read only */
  }
  return { ...track, nodes, goals };
}

const META_KEY = "planner.goalMeta";
const TAB_KEY = "planner.tab";

function loadMeta(): Record<string, GoalMeta> {
  try {
    const raw = localStorage.getItem(META_KEY);
    const p = raw ? (JSON.parse(raw) as unknown) : {};
    return p && typeof p === "object" && !Array.isArray(p) ? (p as Record<string, GoalMeta>) : {};
  } catch {
    return {};
  }
}

/** The tab the Planner opens on: the goal viewed last, or the Overview when the layout says so. */
function loadTab(): string {
  try {
    if (plannerLayout().openOn === "overview") return "overview";
    return localStorage.getItem(TAB_KEY) ?? "overview";
  } catch {
    return "overview";
  }
}

/** Goal colours, assigned in this order to new tabs (the first one no other tab has). */
export const GOAL_COLORS = ["#7cc4ff", "#ffd166", "#a6e36d", "#ff7eb6", "#c3a6ff", "#ffab70", "#5fd4c4", "#f7768e", "#e0e0e0", "#d4b483"];

const storedResult = loadResult();

let state: PlanState = {
  ...storedResult,
  goals: load(),
  alwaysBestLoadout: loadAlwaysBest(),
  overnight: loadOvernight(),
  mergeShared: loadMerge(),
  fightSupplies: loadFightSupplies(),
  farming: loadFarming(),
  loadout: loadLoadout(),
  whitelist: storedLists?.whitelist ?? [],
  blacklist: storedLists?.blacklist ?? [],
  listsReady: !!storedLists,
  meta: loadMeta(),
  tab: loadTab(),
};
state = { ...state, meta: withMeta(state.goals, state.meta) };

function saveLists() {
  try {
    localStorage.setItem(LISTS_KEY, JSON.stringify({ v: LISTS_VERSION, whitelist: state.whitelist, blacklist: state.blacklist }));
  } catch {
    /* kept for this session */
  }
}
// Writes the lists back at once, so a migration (logs off the whitelist) sticks.
if (storedLists) saveLists();

/** Replaces the whitelist and/or blacklist (an item is on at most one: adding it to one takes it off the other). */
export function setLists(patch: { whitelist?: string[]; blacklist?: string[] }) {
  let whitelist = patch.whitelist ?? state.whitelist;
  let blacklist = patch.blacklist ?? state.blacklist;
  if (patch.whitelist) blacklist = blacklist.filter((id) => !whitelist.includes(id));
  else if (patch.blacklist) whitelist = whitelist.filter((id) => !blacklist.includes(id));
  set({ whitelist, blacklist, listsReady: true });
  saveLists();
}

let seeding: Promise<void> | undefined;

/** Seeds the lists from the host's defaults the first time (nothing stored yet); no-op afterwards. */
export function ensureLists(): Promise<void> {
  if (state.listsReady) return Promise.resolve();
  seeding ??= api
    .planListDefaults()
    .then((d) => {
      if (!state.listsReady) setLists({ whitelist: d.whitelist.map((r) => r.id), blacklist: d.blacklist.map((r) => r.id) });
    })
    .catch(() => {
      seeding = undefined;
    });
  return seeding;
}

/** Puts both lists back to the host's defaults. */
export async function resetLists() {
  const d = await api.planListDefaults();
  setLists({ whitelist: d.whitelist.map((r) => r.id), blacklist: d.blacklist.map((r) => r.id) });
}

/** Turns "always use the best loadout" on or off (the plan recomputes: the key changes). */
export function setAlwaysBestLoadout(on: boolean) {
  try {
    localStorage.setItem(ALWAYS_BEST_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ alwaysBestLoadout: on });
}

/** Turns overnight friendly mode on or off (the plan recomputes: the key changes). */
export function setOvernight(on: boolean) {
  try {
    localStorage.setItem(OVERNIGHT_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ overnight: on });
}

/** Sets the plan's farming (compost, plots per category); the plan recomputes. */
export function setFarming(farming: PlanFarming) {
  try {
    localStorage.setItem(FARMING_KEY, JSON.stringify(farming));
  } catch {
    /* kept for this session */
  }
  set({ farming });
}

/** Turns fight supplies as steps on or off (the plan recomputes: the key changes). */
export function setFightSupplies(on: boolean) {
  try {
    localStorage.setItem(FIGHT_SUPPLIES_KEY, on ? "1" : "0");
  } catch {
    /* kept for this session */
  }
  set({ fightSupplies: on });
}
const listeners = new Set<() => void>();

function set(patch: Partial<PlanState>) {
  const goalsChanged = patch.goals !== undefined && patch.goals !== state.goals;
  const prev = state;
  state = { ...state, ...patch };
  if (goalsChanged) state = { ...state, meta: withMeta(state.goals, state.meta) };
  if (state.result !== prev.result || state.computedFor !== prev.computedFor || state.computedAt !== prev.computedAt) saveResult();
  const metaChanged = goalsChanged || patch.meta !== undefined;
  try {
    if (goalsChanged) localStorage.setItem(STORAGE_KEY, JSON.stringify(state.goals));
    if (metaChanged) localStorage.setItem(META_KEY, JSON.stringify(state.meta));
    if (patch.tab !== undefined) localStorage.setItem(TAB_KEY, state.tab);
  } catch {
    /* storage unavailable: kept for this session */
  }
  for (const l of listeners) l();
}

/** Meta for every tab of these goals: existing kept, new tabs get the first free colour, gone tabs dropped. */
function withMeta(goals: PlanGoal[], meta: Record<string, GoalMeta>): Record<string, GoalMeta> {
  const ids = [...new Set(goals.map(tabId))];
  const next: Record<string, GoalMeta> = {};
  for (const id of ids) if (meta[id]) next[id] = meta[id];
  for (const id of ids) {
    if (next[id]) continue;
    const used = new Set(Object.values(next).map((m) => m.color));
    const color = GOAL_COLORS.find((c) => !used.has(c)) ?? GOAL_COLORS[Object.keys(next).length % GOAL_COLORS.length];
    next[id] = { color };
  }
  const same = ids.length === Object.keys(meta).length && ids.every((id) => meta[id] === next[id]);
  return same ? meta : next;
}

export function usePlan(): PlanState {
  return useSyncExternalStore(
    (l) => {
      listeners.add(l);
      return () => listeners.delete(l);
    },
    () => state,
  );
}

export function newGoalId(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto
    ? crypto.randomUUID()
    : `${Date.now().toString(36)}-${Math.random().toString(36).slice(2)}`;
}

/** Adds goals at the end (a goal already in the plan with the same id is replaced in place; a re-added Mastery task replaces its group). */
export function addGoals(goals: PlanGoal[]) {
  const groups = new Set(goals.map((g) => g.group).filter((g): g is string => !!g));
  const ids = new Set(goals.map((g) => g.id));
  const kept = state.goals.filter((g) => !(g.group && groups.has(g.group)) && !ids.has(g.id));
  set({ goals: [...kept, ...goals] });
}

export function updateGoal(id: string, patch: Partial<PlanGoal>) {
  set({ goals: state.goals.map((g) => (g.id === id ? { ...g, ...patch } : g)) });
}

/** Every enemy some goal asked the best loadout for (fights there use it, plan-wide). */
export function bestLoadoutEnemies(goals: PlanGoal[]): Set<string> {
  return new Set(goals.flatMap((g) => g.bestLoadout ?? []));
}

/** Ask (on: on the goal) or stop asking (off: on every goal) for the best loadout at an enemy. */
export function setBestLoadout(goalId: string, enemyId: string, on: boolean) {
  set({
    goals: state.goals.map((g) => {
      const list = (g.bestLoadout ?? []).filter((e) => e !== enemyId);
      if (on && g.id === goalId) list.push(enemyId);
      return list.length === (g.bestLoadout?.length ?? 0) && !(on && g.id === goalId) ? g : { ...g, bestLoadout: list.length ? list : undefined };
    }),
  });
}

export function removeGoal(id: string) {
  const goals = state.goals.filter((g) => g.id !== id);
  set({ goals, tab: state.tab === "overview" || goals.some((g) => tabId(g) === state.tab) ? state.tab : "overview" });
}

export function removeGroup(group: string) {
  set({ goals: state.goals.filter((g) => g.group !== group) });
}

export function clearPlan() {
  set({ goals: [], tab: "overview", status: undefined, result: undefined, error: undefined, computedFor: undefined, computedVersion: undefined, computedAt: undefined });
}

/** Blocks of the plan: an ungrouped goal alone, or the consecutive goals of one Mastery task. */
export function planBlocks(goals: PlanGoal[]): PlanGoal[][] {
  const blocks: PlanGoal[][] = [];
  for (const g of goals) {
    const last = blocks[blocks.length - 1];
    if (g.group && last && last[0].group === g.group) last.push(g);
    else blocks.push([g]);
  }
  return blocks;
}

/** Moves the block holding this goal one block up (-1) or down (+1). */
export function moveBlock(goalId: string, dir: -1 | 1) {
  const blocks = planBlocks(state.goals);
  const i = blocks.findIndex((b) => b.some((g) => g.id === goalId));
  const j = i + dir;
  if (i < 0 || j < 0 || j >= blocks.length) return;
  [blocks[i], blocks[j]] = [blocks[j], blocks[i]];
  set({ goals: blocks.flat() });
}

/** Moves one goal inside its block (a Mastery task's goals can be reordered among themselves). */
export function moveGoal(goalId: string, dir: -1 | 1) {
  const i = state.goals.findIndex((g) => g.id === goalId);
  const j = i + dir;
  if (i < 0 || j < 0 || j >= state.goals.length || state.goals[j].group !== state.goals[i].group) return;
  const next = [...state.goals];
  [next[i], next[j]] = [next[j], next[i]];
  set({ goals: next });
}

// ---- goal tabs ----------------------------------------------------------------------------------------------------

/** The tab a goal belongs to: its group (a Mastery task, or targets of one goal), else the goal itself. */
export function tabId(g: PlanGoal): string {
  return g.group ?? g.id;
}

export interface PlanTab {
  id: string;
  /** Its goals ("targets"), in plan order. */
  goals: PlanGoal[];
  meta: GoalMeta;
}

/** The plan's tabs in order: runs of consecutive goals with the same tabId. */
export function planTabs(goals: PlanGoal[], meta: Record<string, GoalMeta>): PlanTab[] {
  const tabs: PlanTab[] = [];
  for (const g of goals) {
    const id = tabId(g);
    const last = tabs[tabs.length - 1];
    if (last && last.id === id) last.goals.push(g);
    else tabs.push({ id, goals: [g], meta: meta[id] ?? { color: GOAL_COLORS[0] } });
  }
  return tabs;
}

/** The goals the host plans: every goal of a tab not marked done. */
/** The goals the host plans: those of tabs not marked done, each with its tab's Goal settings overrides. */
export function activeGoals(goals: PlanGoal[], meta: Record<string, GoalMeta>): PlanGoal[] {
  return goals
    .filter((g) => !meta[tabId(g)]?.done)
    .map((g) => {
      const m = meta[tabId(g)];
      if (m?.overnight === undefined && m?.fightSupplies === undefined) return g;
      return { ...g, overnight: m.overnight, fightSupplies: m.fightSupplies };
    });
}

export function selectTab(tab: string) {
  if (tab !== state.tab) set({ tab });
}

export function setGoalMeta(tab: string, patch: Partial<GoalMeta>) {
  const cur = state.meta[tab];
  if (!cur) return;
  set({ meta: { ...state.meta, [tab]: { ...cur, ...patch } } });
}

/** Puts a goal in the plan right before a tab, as its own tab. The open tab stays open. */
export function addGoalBefore(tab: string, goal: PlanGoal) {
  const at = state.goals.findIndex((g) => tabId(g) === tab);
  if (at < 0) return addGoals([goal]);
  set({ goals: [...state.goals.slice(0, at), goal, ...state.goals.slice(at)] });
}

/** The plan as it is now, to put back after a removal. */
export function planSnapshot(): { goals: PlanGoal[]; meta: Record<string, GoalMeta> } {
  return { goals: state.goals, meta: state.meta };
}

export function restorePlan(s: { goals: PlanGoal[]; meta: Record<string, GoalMeta> }) {
  set({ goals: s.goals, meta: s.meta });
}

/** Adds goals as a new tab at the end (several goals: one tab, named `name`) and opens it (stay: leaves the open tab as it is). */
export function addGoalTab(goals: PlanGoal[], name?: string, stay = false) {
  if (!goals.length) return;
  const group = goals.length > 1 ? (goals[0].group ?? newGoalId()) : goals[0].group;
  const list = group ? goals.map((g) => ({ ...g, group, groupLabel: g.groupLabel ?? name })) : goals;
  addGoals(list);
  if (!stay) selectTab(tabId(list[0]));
}

/** Adds targets to an existing tab (after its last goal); a one-goal tab becomes a group under the same id. */
export function addTargets(tab: string, goals: PlanGoal[]) {
  const tabs = planTabs(state.goals, state.meta);
  const t = tabs.find((x) => x.id === tab);
  if (!t) return addGoalTab(goals);
  const label = t.goals[0].groupLabel ?? state.meta[tab]?.name;
  const mine = t.goals.map((g) => ({ ...g, group: tab, groupLabel: label }));
  const added = goals.map((g) => ({ ...g, group: tab, groupLabel: label }));
  set({ goals: tabs.flatMap((x) => (x.id === tab ? [...mine, ...added] : x.goals)) });
}

/** Moves the tab at index `from` to index `to` (indices over all tabs). */
export function moveTab(from: number, to: number) {
  const tabs = planTabs(state.goals, state.meta);
  if (from === to || from < 0 || to < 0 || from >= tabs.length || to >= tabs.length) return;
  const [t] = tabs.splice(from, 1);
  tabs.splice(to, 0, t);
  set({ goals: tabs.flatMap((x) => x.goals) });
}

export function removeTab(tab: string) {
  set({ goals: state.goals.filter((g) => tabId(g) !== tab), tab: state.tab === tab ? "overview" : state.tab });
}

/** A copy of a tab (new ids) right after it. */
export function duplicateTab(tab: string) {
  const tabs = planTabs(state.goals, state.meta);
  const i = tabs.findIndex((x) => x.id === tab);
  if (i < 0) return;
  const group = newGoalId();
  const copy = tabs[i].goals.map((g) => ({ ...g, id: newGoalId(), group }));
  const name = (state.meta[tab]?.name ?? tabs[i].goals[0].groupLabel ?? "") || undefined;
  const goals = [...tabs.slice(0, i + 1).flatMap((x) => x.goals), ...copy, ...tabs.slice(i + 1).flatMap((x) => x.goals)];
  set({ goals });
  if (name) setGoalMeta(group, { name: `${name} (copy)` });
  selectTab(group);
}

// ---- the host job (lives here, not in the screen, so it keeps going while you look at another tab) ----

let jobId: string | undefined;
let timer: number | undefined;
/** Counts the plans asked for: an answer to an earlier one that comes in late is about goals that changed since. */
let asked = 0;

function stop() {
  if (timer !== undefined) window.clearTimeout(timer);
  timer = undefined;
}

function poll(id: string, key: string, version: string, delay: number) {
  timer = window.setTimeout(async () => {
    if (jobId !== id) return;
    try {
      const s = await api.planStatus(id);
      if (jobId !== id) return;
      apply(s, key, version);
      if (!s.finished) poll(id, key, version, 250);
    } catch (e) {
      // It isn't running any more, as far as anyone can tell: no bar that never ends.
      if (jobId === id) {
        jobId = undefined;
        set({ status: undefined, error: e instanceof Error ? e.message : "Lost the plan job" });
      }
    }
  }, delay);
}

function apply(s: JobStatus<PlanResult>, key: string, version: string) {
  const done = s.finished && !s.error && !!s.result;
  set({
    status: s,
    error: s.error,
    result: done ? s.result : state.result,
    computedFor: done ? key : state.computedFor,
    computedVersion: done ? version : state.computedVersion,
    computedAt: done ? Date.now() : state.computedAt,
  });
}

/** The key a result is computed for: the goals and the plan options (lists included). */
export function planKey(
  goals: PlanGoal[],
  alwaysBestLoadout: boolean,
  whitelist: string[] = [],
  blacklist: string[] = [],
  overnight = false,
  fightSupplies = true,
  farming: PlanFarming = {},
  mergeShared = false,
  loadout: PlanLoadout = DEFAULT_PLAN_LOADOUT,
): string {
  return JSON.stringify({ goals, alwaysBestLoadout, whitelist, blacklist, overnight, fightSupplies, farming, mergeShared, loadout });
}

let checking: string | undefined;

/** From before 1.10.1: it took what you wore then for all you could fight in, and doesn't say why a fight is out. */
const ruledOut = (s: PlanStep): boolean => s.sources.some((o) => o.kind === "enemy" && !o.available && !o.note) || s.children.some(ruledOut);

/**
 * A new save was read: recompute only when it changed what the plan used but doesn't level itself (levels of the
 * skills it depends on, the combat setup; for a fight that no gear you own wins, the gear you own). Levels the plan's own steps gain, and bank changes, never recompute: they
 * are progress, measured live against the plan's baseline. "Re-plan from here" recomputes on demand.
 */
export async function checkSave(version: string) {
  const r = state.result;
  if (!r || state.computedVersion === version || checking === version || (state.status && !state.status.finished)) return;
  checking = version;
  try {
    const { signature } = await api.planInputs(r.inputSkills, r.usesCombat);
    if (signature !== r.inputSignature || r.steps.some(ruledOut)) await computePlan(version);
  } catch {
    /* keep the result; Refresh still works */
  } finally {
    if (checking === version) checking = undefined;
  }
}

/** Works the plan out on the host (cancelling a run in progress). */
export async function computePlan(version: string) {
  const mine = ++asked;
  await ensureLists();
  if (mine !== asked) return;
  const goals = activeGoals(state.goals, state.meta);
  const always = state.alwaysBestLoadout;
  const { whitelist, blacklist, overnight, fightSupplies, farming, mergeShared, loadout } = state;
  const key = planKey(goals, always, whitelist, blacklist, overnight, fightSupplies, farming, mergeShared, loadout);
  stop();
  const old = jobId;
  jobId = undefined;
  if (old) void api.planCancel(old).catch(() => undefined);
  if (goals.length === 0) {
    set({ status: undefined, error: undefined, result: undefined, computedFor: key, computedVersion: version, computedAt: undefined });
    return;
  }
  set({ error: undefined });
  try {
    const s = await api.planStart(goals, always, whitelist, blacklist, overnight, fightSupplies, farming, mergeShared, loadout);
    if (mine !== asked) {
      void api.planCancel(s.jobId).catch(() => undefined);
      return;
    }
    jobId = s.jobId;
    apply(s, key, version);
    if (!s.finished) poll(s.jobId, key, version, 60);
  } catch (e) {
    if (mine === asked) set({ status: undefined, error: e instanceof Error ? e.message : "Failed" });
  }
}

export function cancelPlan() {
  asked++;
  stop();
  if (jobId) void api.planCancel(jobId).catch(() => undefined);
  jobId = undefined;
  set({ status: state.status?.finished ? state.status : undefined });
}
