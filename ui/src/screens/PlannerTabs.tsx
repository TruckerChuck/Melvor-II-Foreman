import { useEffect, useLayoutEffect, useRef, useState, type ReactNode } from "react";
import type { CalcSkill } from "../api/types";
import { useGameData } from "../data/GameDataContext";
import {
  addGoalTab,
  addTargets,
  clearPlan,
  moveTab,
  selectTab,
  setAlwaysBestLoadout,
  setFightSupplies,
  setGoalMeta,
  setMergeShared,
  setPlanLoadout,
  setOvernight,
  usePlan,
  type PlanTab,
} from "../data/planStore";
import { setPlannerLayout, usePlannerLayout, type PlannerView } from "../data/plannerLayout";
import { goalDone, GOAL_KINDS, newGoal, planHours, tabName, type TabStats } from "./plannerLogic";
import { Select } from "../components/Select";

// ---- popover ------------------------------------------------------------------------------------------------------

/**
 * A button with a panel under it; a click outside or Escape closes it. `children` gets `close` for items that act.
 */
export function Popover({
  label,
  className = "btn",
  align = "right",
  "data-help": help,
  title,
  panelClass,
  children,
}: {
  label: ReactNode;
  className?: string;
  align?: "left" | "right";
  "data-help"?: string;
  title?: string;
  panelClass?: string;
  children: (close: () => void) => ReactNode;
}) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLSpanElement>(null);
  useEffect(() => {
    if (!open) return;
    // Floating lists rendered elsewhere (an item picker's results) mark themselves data-popover-keep: still "inside".
    const down = (e: MouseEvent) =>
      ref.current && !ref.current.contains(e.target as Node) && !(e.target as Element).closest?.("[data-popover-keep]") && setOpen(false);
    const key = (e: KeyboardEvent) => e.key === "Escape" && setOpen(false);
    document.addEventListener("mousedown", down);
    window.addEventListener("keydown", key);
    return () => {
      document.removeEventListener("mousedown", down);
      window.removeEventListener("keydown", key);
    };
  }, [open]);
  return (
    <span className="planner-pop" ref={ref}>
      <button type="button" className={className} data-help={help} title={title} aria-expanded={open} onClick={() => setOpen((o) => !o)}>
        {label}
      </button>
      {open ? (
        <div className={`planner-pop-panel planner-pop-panel--${align}${panelClass ? ` ${panelClass}` : ""}`} role="menu">
          {children(() => setOpen(false))}
        </div>
      ) : null}
    </span>
  );
}

// ---- plan options -------------------------------------------------------------------------------------------------

export function PlanOptions({
  onBest,
  onLists,
  onFarming,
}: {
  /** Turning "always best loadout" on asks first. */
  onBest: () => void;
  onLists: () => void;
  onFarming: () => void;
}) {
  const plan = usePlan();
  return (
    <Popover label="Plan options ▾" data-help="planner.options" panelClass="planner-options">
      {(close) => (
        <>
          <p className="planner-pop-hint">Defaults for every goal in the plan.</p>
          <label className="planner-pop-check" data-help="planner.alwaysBest">
            <input type="checkbox" checked={plan.alwaysBestLoadout} onChange={(e) => (e.target.checked ? (close(), onBest()) : setAlwaysBestLoadout(false))} />
            Always use best loadout
          </label>
          <label className="planner-pop-check" data-help="planner.overnight" title="Fewer, longer jobs: may take a little longer in total">
            <input type="checkbox" checked={plan.overnight} onChange={(e) => setOvernight(e.target.checked)} />
            Overnight friendly (WIP)
          </label>
          <label className="planner-pop-check" data-help="planner.fightSupplies" title="Food, ammo, runes and potions a fight uses: made or bought as steps">
            <input type="checkbox" checked={plan.fightSupplies} onChange={(e) => setFightSupplies(e.target.checked)} />
            Plan fight supplies
          </label>
          <label className="planner-pop-check" data-help="planner.mergeShared" title="Items several goals make: planned once, up front, for all of them">
            <input type="checkbox" checked={plan.mergeShared} onChange={(e) => setMergeShared(e.target.checked)} />
            Run shared steps first
          </label>
          <div className="planner-pop-sep" />
          <p className="planner-pop-hint" data-help="planner.loadout">Loadout searches (items you own)</p>
          <label className="planner-pop-check" data-help="planner.loadoutNonConsumable" title="Only toolbelt items with no use-up trigger (e.g. Bruiser Belt): no potions, butterflies or charges">
            <input type="checkbox" checked={plan.loadout.nonConsumableToolbelt} onChange={(e) => setPlanLoadout({ nonConsumableToolbelt: e.target.checked })} />
            Non-consumable toolbelt items only
          </label>
          <label className="planner-pop-check" data-help="planner.loadoutPrayers" title="Off: loadouts without prayers (no prayer points to restore)">
            <input type="checkbox" checked={plan.loadout.prayers === "search"} onChange={(e) => setPlanLoadout({ prayers: e.target.checked ? "search" : "none" })} />
            Use prayers
          </label>
          <label className="planner-pop-check" data-help="planner.loadoutImbuement" title="Off: loadouts without an imbuement">
            <input type="checkbox" checked={plan.loadout.imbuement === "search"} onChange={(e) => setPlanLoadout({ imbuement: e.target.checked ? "search" : "none" })} />
            Use an imbuement
          </label>
          <div className="planner-pop-sep" />
          <LayoutOptions />
          <div className="planner-pop-sep" />
          <button type="button" className="planner-pop-item" data-help="planner.lists" onClick={() => (close(), onLists())}>
            Item lists
            <span className="planner-hint">
              {plan.whitelist.length} free · {plan.blacklist.length} ignored
            </span>
          </button>
          <button type="button" className="planner-pop-item" data-help="planner.farming" onClick={() => (close(), onFarming())}>
            Farming &amp; ranching
          </button>
          {plan.goals.length ? (
            <button
              type="button"
              className="planner-pop-item planner-pop-item--bad"
              data-help="planner.clear"
              onClick={() => {
                close();
                if (window.confirm("Remove every goal from the plan?")) clearPlan();
              }}
            >
              Clear all goals
            </button>
          ) : null}
        </>
      )}
    </Popover>
  );
}

/** How the Planner looks (saved for you): default view, the tab it opens on, phases, side column, compact rows. */
function LayoutOptions() {
  const l = usePlannerLayout();
  return (
    <div className="planner-layout-opts" data-help="planner.layout">
      <p className="planner-pop-hint">Layout</p>
      <label className="planner-pop-row">
        New goals open in
        <Select className="select" value={l.defaultView} onChange={(v) => setPlannerLayout({ defaultView: v as PlannerView })}>
          <option value="steps">Steps</option>
          <option value="tree">Tree</option>
          <option value="materials">Materials</option>
        </Select>
      </label>
      <label className="planner-pop-row">
        Open the Planner on
        <Select className="select" value={l.openOn} onChange={(v) => setPlannerLayout({ openOn: v === "overview" ? "overview" : "last" })}>
          <option value="last">the goal viewed last</option>
          <option value="overview">the Overview</option>
        </Select>
      </label>
      <label className="planner-pop-check">
        <input type="checkbox" checked={l.phases} onChange={(e) => setPlannerLayout({ phases: e.target.checked })} />
        Group steps in phases
      </label>
      <label className="planner-pop-check">
        <input type="checkbox" checked={l.side} onChange={(e) => setPlannerLayout({ side: e.target.checked })} />
        Side column in Steps
      </label>
      <label className="planner-pop-check">
        <input type="checkbox" checked={l.compact} onChange={(e) => setPlannerLayout({ compact: e.target.checked })} />
        Compact rows
      </label>
    </div>
  );
}

// ---- add a goal ---------------------------------------------------------------------------------------------------

/** "+ Add goal ▾": a new tab with one goal of the kind picked; with `tab`, a new target in that tab instead. */
export function AddGoalMenu({
  skills,
  label = "+ Add goal ▾",
  className = "btn btn--primary",
  tab,
  align = "right",
  "data-help": help,
}: {
  skills: CalcSkill[];
  label?: ReactNode;
  className?: string;
  tab?: string;
  align?: "left" | "right";
  "data-help": string;
}) {
  return (
    <Popover label={label} className={className} align={align} data-help={help}>
      {(close) =>
        GOAL_KINDS.map(([kind, text]) => (
          <button
            key={kind}
            type="button"
            className="planner-pop-item"
            onClick={() => {
              close();
              const g = newGoal(kind, skills);
              if (tab) addTargets(tab, [g]);
              else addGoalTab([g]);
            }}
          >
            {text}
          </button>
        ))
      }
    </Popover>
  );
}

// ---- tab row ------------------------------------------------------------------------------------------------------

export function GoalDot({ color, size = 9 }: { color: string; size?: number }) {
  return <span className="planner-dot" style={{ background: color, width: size, height: size }} aria-hidden="true" />;
}

/** The goals marked done, to look at or take back. Nothing when there are none. */
export function DoneGoals({ tabs, name }: { tabs: PlanTab[]; name: (t: PlanTab) => string }) {
  const done = tabs.filter((t) => t.meta.done);
  if (!done.length) return null;
  return (
    <Popover label={`Done (${done.length}) ▾`} className="btn btn--ghost btn--small" align="right" data-help="planner.done">
      {(close) =>
        done.map((t) => (
          <div key={t.id} className="planner-pop-row">
            <button
              type="button"
              className="planner-pop-item"
              onClick={() => {
                close();
                selectTab(t.id);
              }}
            >
              <GoalDot color={t.meta.color} /> {name(t)}
            </button>
            <button type="button" className="btn btn--ghost btn--small" title="Back into the plan" onClick={() => setGoalMeta(t.id, { done: false })}>
              Undo
            </button>
          </div>
        ))
      }
    </Popover>
  );
}

/** Overview, one tab per goal (drag to reorder), "+ Goal", and the goals marked done. */
export function GoalTabs({
  tabs,
  stats,
  skills,
}: {
  /** Every tab, in plan order (done ones included: they keep their place). */
  tabs: PlanTab[];
  stats: Map<string, TabStats>;
  skills: CalcSkill[];
}) {
  const { tab } = usePlan();
  const { lookup } = useGameData();
  const [drag, setDrag] = useState<number | undefined>();
  const [over, setOver] = useState<number | undefined>();
  const active = tabs.filter((t) => !t.meta.done);

  // Tabs that don't fit the strip go into "More ▾": widths are measured while a tab is shown and remembered.
  const strip = useRef<HTMLDivElement>(null);
  const widths = useRef(new Map<string, number>());
  const [room, setRoom] = useState(0);
  const [fit, setFit] = useState(active.length);
  useLayoutEffect(() => {
    const el = strip.current;
    if (!el) return;
    const ro = new ResizeObserver(() => setRoom(el.clientWidth));
    ro.observe(el);
    setRoom(el.clientWidth);
    return () => ro.disconnect();
  }, []);
  useLayoutEffect(() => {
    const el = strip.current;
    if (!el) return;
    for (const b of el.querySelectorAll<HTMLElement>("[data-tab]")) widths.current.set(b.dataset.tab!, b.offsetWidth + 4);
    const w = (t: PlanTab) => widths.current.get(t.id) ?? 170;
    const list = tabs.filter((t) => !t.meta.done);
    const activeTab = list.find((t) => t.id === tab);
    let used = activeTab ? w(activeTab) : 0;
    let n = 0;
    for (const t of list) {
      if (t === activeTab) {
        n++;
        continue;
      }
      if (used + w(t) > room) break;
      used += w(t);
      n++;
    }
    if (n !== fit) setFit(n);
  }, [room, tab, tabs, stats, fit]);
  // The first tabs that fit; the open goal is always shown (in the last place, when it would be hidden).
  let shown = active.slice(0, fit);
  const open = active.find((t) => t.id === tab);
  if (open && !shown.includes(open)) shown = [...shown.slice(0, Math.max(0, fit - 1)), open];
  const hidden = active.filter((t) => !shown.includes(t));

  return (
    <nav className="planner-tabs" data-help="planner.tabs">
      <button
        type="button"
        className={`planner-tab planner-tab--overview${tab === "overview" ? " is-active" : ""}`}
        onClick={() => selectTab("overview")}
      >
        <span className="planner-tab-name">☰ My list</span>
      </button>
      <div className="planner-tabs-strip" ref={strip}>
        {shown.map((t) => {
          const i = tabs.indexOf(t);
          const s = stats.get(t.id);
          const name = tabName(t, skills, lookup);
          return (
            <button
              key={t.id}
              type="button"
              draggable
              data-tab={t.id}
              className={`planner-tab${tab === t.id ? " is-active" : ""}${over === i && drag !== undefined && drag !== i ? (drag < i ? " is-drop-after" : " is-drop-before") : ""}${s?.stuck ? " is-stuck" : ""}`}
              title={`${name} — drag to reorder`}
              onClick={() => selectTab(t.id)}
              onDragStart={(e) => {
                setDrag(i);
                e.dataTransfer.effectAllowed = "move";
                e.dataTransfer.setData("text/plain", t.id);
              }}
              onDragOver={(e) => {
                if (drag === undefined) return;
                e.preventDefault();
                setOver(i);
              }}
              onDrop={(e) => {
                e.preventDefault();
                if (drag !== undefined) moveTab(drag, i);
                setDrag(undefined);
                setOver(undefined);
              }}
              onDragEnd={() => {
                setDrag(undefined);
                setOver(undefined);
              }}
            >
              <span className="planner-tab-name">
                <GoalDot color={t.meta.color} />
                <span className="planner-tab-label">{name}</span>
                {s?.now ? <span className="planner-tab-now" title="You're doing this now">▶</span> : null}
                {s?.planned ? <span className="planner-tab-time">{s.stuck ? "stuck" : goalDone(s) ? "done" : planHours(s.hours)}</span> : null}
              </span>
              <span className="planner-tab-track" aria-hidden="true">
                <span style={{ width: `${((s?.fraction ?? 0) * 100).toFixed(1)}%`, background: t.meta.color }} />
              </span>
            </button>
          );
        })}
      </div>
      <div className="planner-tabs-end">
        {hidden.length ? (
          <Popover label={`More (${hidden.length}) ▾`} className="btn btn--ghost btn--small" align="right" data-help="planner.moreTabs">
            {(close) =>
              hidden.map((t) => {
                const s = stats.get(t.id);
                return (
                  <button
                    key={t.id}
                    type="button"
                    className="planner-pop-item"
                    onClick={() => {
                      close();
                      selectTab(t.id);
                    }}
                  >
                    <span className="planner-more-name">
                      <GoalDot color={t.meta.color} /> {active.indexOf(t) + 1}. {tabName(t, skills, lookup)}
                    </span>
                    {s?.planned ? <span className="planner-hint">{planHours(s.hours)}</span> : null}
                  </button>
                );
              })
            }
          </Popover>
        ) : null}
        <DoneGoals tabs={tabs} name={(t) => tabName(t, skills, lookup)} />
      </div>
    </nav>
  );
}
