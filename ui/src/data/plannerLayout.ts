import { useCallback, useSyncExternalStore } from "react";

/**
 * How the Planner is laid out (per user, localStorage): the view a goal opens in (each goal remembers its own), which
 * tab opens first, phase grouping, the Steps view's side column and compact rows.
 */

export type PlannerView = "tree" | "steps" | "materials";

export interface PlannerLayout {
  /** The view a goal opens in until one is picked for it. */
  defaultView: PlannerView;
  /** The tab the Planner opens on: Overview, or the goal viewed last. */
  openOn: "overview" | "last";
  /** Steps grouped in phases (Gather, Prepare, Make, Fight, Buy); off: one list. */
  phases: boolean;
  /** The Steps view's side column (materials, levels, what the goal leaves). */
  side: boolean;
  /** Tighter step rows. */
  compact: boolean;
}

const LAYOUT_KEY = "planner.layout";
const VIEWS_KEY = "planner.viewByGoal";
/** The view every goal shared before views were per goal: now the default view. */
const OLD_VIEW_KEY = "planner.view";

const DEFAULTS: PlannerLayout = { defaultView: "steps", openOn: "last", phases: true, side: true, compact: false };

function isView(v: unknown): v is PlannerView {
  return v === "tree" || v === "steps" || v === "materials";
}

function read<T>(key: string): T | undefined {
  try {
    const raw = localStorage.getItem(key);
    return raw ? (JSON.parse(raw) as T) : undefined;
  } catch {
    return undefined;
  }
}

function write(key: string, value: unknown) {
  try {
    localStorage.setItem(key, JSON.stringify(value));
  } catch {
    /* kept for this session */
  }
}

function loadLayout(): PlannerLayout {
  const p = read<Partial<PlannerLayout>>(LAYOUT_KEY) ?? {};
  const old = read<string>(OLD_VIEW_KEY);
  return {
    defaultView: isView(p.defaultView) ? p.defaultView : isView(old) ? old : DEFAULTS.defaultView,
    openOn: p.openOn === "overview" ? "overview" : "last",
    phases: p.phases !== false,
    side: p.side !== false,
    compact: p.compact === true,
  };
}

let layout = loadLayout();
let views: Record<string, PlannerView> = read<Record<string, PlannerView>>(VIEWS_KEY) ?? {};
const listeners = new Set<() => void>();

function emit() {
  for (const l of listeners) l();
}

function subscribe(l: () => void) {
  listeners.add(l);
  return () => listeners.delete(l);
}

export function usePlannerLayout(): PlannerLayout {
  return useSyncExternalStore(subscribe, () => layout);
}

/** The layout now (outside React: the tab the Planner opens on). */
export function plannerLayout(): PlannerLayout {
  return layout;
}

export function setPlannerLayout(patch: Partial<PlannerLayout>) {
  layout = { ...layout, ...patch };
  write(LAYOUT_KEY, layout);
  emit();
}

/** A goal tab's view (its own, else the default view) and a setter that remembers it for that goal. */
export function usePlannerView(tabId: string): [PlannerView, (v: PlannerView) => void] {
  const l = usePlannerLayout();
  const own = useSyncExternalStore(subscribe, () => views[tabId]);
  const set = useCallback(
    (v: PlannerView) => {
      views = { ...views, [tabId]: v };
      write(VIEWS_KEY, views);
      emit();
    },
    [tabId],
  );
  return [own ?? l.defaultView, set];
}
