import { FloatingPortal, autoUpdate, flip, offset, shift, size, useFloating } from "@floating-ui/react";
import { useContext, useEffect, useMemo, useRef, useState, type ReactNode } from "react";
import { api } from "../api/client";
import type { CalcRow, CalcSkill, PlanGoal, PlanResult, PlanSource, PlanStep, PlanTrack, TrainSpot } from "../api/types";
import { CandidateGear } from "../components/combat/CandidateGear";
import { IconPicker, itemChoice } from "../components/IconPicker";
import { enemyPickerOptions } from "../components/combat/enemyOptions";
import { ItemIcon } from "../components/ItemIcon";
import { ObjectRefChip } from "../components/ObjectRefChip";
import { InGameNow } from "../components/InGameNow";
import { RunInGame } from "../components/RunInGame";
import { RunPlanInGame } from "../components/RunPlanInGame";
import { JobProgress } from "../components/combat/JobProgress";
import { useGameData } from "../data/GameDataContext";
import { useNavigation } from "../data/Navigation";
import { useFetch } from "../data/useFetch";
import {
  activeGoals,
  cancelPlan,
  checkSave,
  computePlan,
  duplicateTab,
  moveGoal,
  planKey,
  planTabs,
  removeGoal,
  removeTab,
  setGoalMeta,
  updateGoal,
  usePlan,
  withHighWater,
  bestLoadoutEnemies,
  setBestLoadout,
  setAlwaysBestLoadout,
  setFarming,
  ensureLists,
  resetLists,
  setLists,
  GOAL_COLORS,
  type PlanTab,
} from "../data/planStore";
import { formatHours, formatNumber } from "../lib/format";
import { rankItems } from "../lib/rankItems";
import { ProgressBar, Quantities } from "./PlannerCommon";
import { goalTitle, LiveContext, n, pathIndex, planHours, stepFraction, stepIsNow, tabName, tabStats, trackNodes, type LiveInfo, type TabStats } from "./plannerLogic";
import { GoalSearch, PlanIdeas, PlannerFront, stopOf, StopNote } from "./PlannerFront";
import { PlannerOverview } from "./PlannerOverview";
import { indexTab, tabRoots } from "./plannerFlat";
import { GoalSide, GoalSteps, PlanLedger, PlannerViewToggle, type OtherGoal } from "./PlannerSteps";
import { usePlannerLayout, usePlannerView } from "../data/plannerLayout";
import { GoalTree } from "./PlannerTree";
import { AddGoalMenu, GoalDot, GoalTabs, PlanOptions, Popover } from "./PlannerTabs";
import { Select } from "../components/Select";

const COMBAT_SKILLS: [string, string][] = [
  ["MelvorBase:Attack", "Attack"],
  ["MelvorBase:Strength", "Strength"],
  ["MelvorBase:Defence", "Defence"],
  ["MelvorBase:Hitpoints", "Hitpoints"],
  ["MelvorBase:Ranged", "Ranged"],
  ["MelvorBase:Magic", "Magic"],
  ["MelvorBase:Prayer", "Prayer"],
  ["MelvorBase:Slayer", "Slayer"],
];
const COMBAT_NAME = Object.fromEntries(COMBAT_SKILLS);

/** Calculator rows per skill (default options, the save's levels), fetched once per save version. */
const rowCache = new Map<string, Promise<CalcRow[]>>();
function calcRows(skill: string, version: string): Promise<CalcRow[]> {
  const key = `${version}|${skill}`;
  let p = rowCache.get(key);
  if (!p) {
    p = api.calc(skill, {}).then((t) => t.rows);
    p.catch(() => rowCache.delete(key));
    rowCache.set(key, p);
  }
  return p;
}

function useCalcRows(skill: string | undefined) {
  const { version } = useGameData();
  return useFetch(skill ? () => calcRows(skill, version) : null, `${version}|${skill ?? ""}`);
}

/**
 * Planner: goals in tabs (each a level, an action N times, items, combat training, checklist lines — or a Mastery
 * task's several targets), worked out on the host one after another (each starts from the levels and bank the previous
 * left). The Overview adds them all up; each goal's tab shows its steps, tree and materials. Goals come from here or
 * from "+ Plan" on other tabs (Mastery tasks, calculator rows, items, training spots).
 */
export function PlannerScreen({
  hostConnected,
  onOpenCalc,
}: {
  hostConnected: boolean;
  onOpenCalc: (skill: string, row: string) => void;
}) {
  const plan = usePlan();
  const { version, lookup, status } = useGameData();
  // Live progress: measured on the host against the plan's baseline (no planning) on every save read.
  const result = plan.result;
  const nodes = useMemo(() => (result?.baseline ? trackNodes(result.steps) : undefined), [result]);
  const progress = useFetch(
    hostConnected && result
      ? () =>
          nodes && result.baseline
            ? api.planTrack(nodes, result.baseline, activeGoals(plan.goals, plan.meta)).then((t): Partial<PlanTrack> & { xp: Record<string, number> } => withHighWater(t, plan.computedAt))
            : api.planProgress().then((p): Partial<PlanTrack> & { xp: Record<string, number> } => ({ xp: p.xp }))
      : null,
    `progress|${version}|${plan.computedAt ?? plan.computedVersion ?? ""}`,
  );
  const live: LiveInfo | undefined =
    result && progress.value
      ? {
          xp: progress.value.xp,
          bank: (id) => lookup(id, "Item")?.owned ?? 0,
          startBank: result.startBank ?? {},
          action: status.activeAction,
          skillName: status.activeSkill,
          track:
            progress.value.nodes && progress.value.goals
              ? { nodes: progress.value.nodes, goals: progress.value.goals, pathOf: (st) => pathIndex(result.steps).get(st) }
              : undefined,
        }
      : undefined;
  const skills = useFetch(hostConnected ? () => api.calcSkills() : null, `skills|${version}`);
  const goals = activeGoals(plan.goals, plan.meta);
  const key = planKey(goals, plan.alwaysBestLoadout, plan.whitelist, plan.blacklist, plan.overnight, plan.fightSupplies, plan.farming, plan.mergeShared, plan.loadout);
  const [confirmBest, setConfirmBest] = useState(false);
  /** The goals whose plan you cancelled. */
  const [cancelled, setCancelled] = useState<string>();
  const [listsOpen, setListsOpen] = useState(false);
  const [farmOpen, setFarmOpen] = useState(false);
  useEffect(() => {
    if (hostConnected) void ensureLists();
  }, [hostConnected]);
  const stale = plan.computedFor !== key;
  const running = !!plan.status && !plan.status.finished;
  const drift = !stale && result && live ? planDrift(result, live.xp) : [];

  // Recompute shortly after the goals change (a running job is replaced). The latest version is read when it fires.
  const versionRef = useRef(version);
  versionRef.current = version;
  useEffect(() => {
    if (!hostConnected || !stale) return;
    const t = window.setTimeout(() => void computePlan(versionRef.current), 350);
    return () => window.clearTimeout(t);
  }, [hostConnected, stale, key]);

  // A new save read: recompute only if it changed what the plan used (levels, combat setup), not for bank changes.
  useEffect(() => {
    if (hostConnected && !stale) void checkSave(version);
  }, [hostConnected, stale, version]);

  const tabs = useMemo(() => planTabs(plan.goals, plan.meta), [plan.goals, plan.meta]);
  const steps = useMemo(() => new Map((plan.result?.steps ?? []).map((s) => [s.goalId, s])), [plan.result]);
  const shownLive = stale ? undefined : live;
  const stats = new Map<string, TabStats>(tabs.map((t) => [t.id, tabStats(t, steps, shownLive)]));

  if (!hostConnected) {
    return (
      <div className="screen">
        <div className="empty-state">
          <div className="empty-state-title">The Planner needs the tool running</div>
          <div className="empty-state-text">It works plans out with the calculators and your save.</div>
        </div>
      </div>
    );
  }

  const current = tabs.find((t) => t.id === plan.tab);

  return (
    <div className="screen planner-screen">
      {confirmBest ? (
        <ConfirmDialog
          title="Always use the best loadout?"
          confirm="Enable"
          onConfirm={() => {
            setConfirmBest(false);
            setAlwaysBestLoadout(true);
          }}
          onCancel={() => setConfirmBest(false)}
        >
          <p>
            Every fight in the plan will use the best loadout you own, searched automatically for each enemy that drops an item a goal
            needs (up to 4 enemies per item). Each search takes several seconds, so this can slow the Planner down significantly — the
            first time, and again whenever your combat levels or gear change.
          </p>
          <p className="sim-hint">Without it, a fight uses what you wear when that wins it, and “Find best loadout” searches only the enemies you pick.</p>
        </ConfirmDialog>
      ) : null}
      {listsOpen ? <ListsDialog onClose={() => setListsOpen(false)} /> : null}
      {farmOpen ? <FarmingDialog onClose={() => setFarmOpen(false)} /> : null}
      <header className="screen-header planner-head">
        <div>
          <h1 className="screen-title">Planner</h1>
          <p className="screen-subtitle">
            Say what you want. It works out the steps from your save and follows along as you play.
          </p>
        </div>
        <div className="planner-header-actions">
          <RunPlanInGame tabs={tabs} steps={steps} name={(t) => tabName(t, skills.value ?? [], lookup)} stale={stale} />
          <PlanOptions onBest={() => setConfirmBest(true)} onLists={() => setListsOpen(true)} onFarming={() => setFarmOpen(true)} />
          <AddGoalMenu skills={skills.value ?? []} label="More kinds of goals ▾" className="btn" data-help="planner.add" />
        </div>
      </header>
      <div className="plan-search-wrap">
        <GoalSearch skills={skills.value ?? []} />
      </div>
      {tabs.length ? <GoalTabs tabs={tabs} stats={stats} skills={skills.value ?? []} /> : null}
      <div className="planner-scroll" key={plan.tab}>
        {drift.length && !running ? (
          <div className="planner-savechanged" data-help="planner.refresh">
            Your progress differs from the plan: {drift.join("; ")}.
            <button type="button" className="btn btn--ghost btn--small" onClick={() => void computePlan(version)}>
              Re-plan from here
            </button>
          </div>
        ) : null}
        {running ? (
          <div className="planner-progress">
            <JobProgress fraction={plan.status!.fraction}>
              {plan.status!.phase === "training"
                ? `Finding where to train… ${plan.status!.done} / ${plan.status!.total}`
                : plan.status!.phase === "fighting"
                  ? `Fighting every enemy for drops… ${plan.status!.done} / ${plan.status!.total}`
                  : plan.status!.phase === "optimizing"
                    ? `Finding the best loadout… ${plan.status!.done} / ${plan.status!.total}`
                    : `Planning… ${plan.status!.done} / ${plan.status!.total} goals`}{" "}
              <button type="button" className="btn btn--ghost btn--small" onClick={() => (setCancelled(key), cancelPlan())}>
                Cancel
              </button>
            </JobProgress>
          </div>
        ) : null}
        {plan.error ? <p className="planner-error">{plan.error}</p> : null}
        {stale && !running && tabs.length > 0 && (plan.error || cancelled === key) ? (
          <div className="planner-savechanged" data-help="planner.recompute">
            These goals aren't worked out yet.
            <button type="button" className="btn btn--ghost btn--small" onClick={() => void computePlan(version)}>
              Work it out
            </button>
          </div>
        ) : null}
        {current ? null : <InGameNow />}
        {tabs.length === 0 ? (
          <div className="planner-start">
            <p className="plan-start-text">
              No goals yet. Type one above, like a level you want, an item to make or a monster to farm. “+ Plan” on the other pages adds one too.
            </p>
            <PlanIdeas />
          </div>
        ) : (
          <LiveContext.Provider value={shownLive}>
            {current ? (
              <GoalTabView
                key={current.id}
                tab={current}
                tabs={tabs}
                stats={stats.get(current.id)}
                steps={steps}
                result={stale ? undefined : plan.result}
                skills={skills.value ?? []}
                onOpenCalc={onOpenCalc}
              />
            ) : (
              <PlannerFront tabs={tabs} stats={stats} skills={skills.value ?? []} steps={steps} live={shownLive} stale={stale}>
                <PlannerOverview tabs={tabs} stats={stats} skills={skills.value ?? []} result={plan.result} />
              </PlannerFront>
            )}
          </LiveContext.Provider>
        )}
      </div>
    </div>
  );
}

/**
 * Ways the save has moved off the plan that may matter (shown with "Re-plan from here", never acted on alone): a skill
 * the plan levels already past the XP the plan ends it at (levelled elsewhere, or more than planned).
 */
function planDrift(result: PlanResult, xp: Record<string, number>): string[] {
  const out: string[] = [];
  for (const k of result.skills) {
    if (k.xpGained <= 0) continue;
    const end = k.startXp + k.xpGained;
    if ((xp[k.skill.id] ?? 0) > end + Math.max(1, end * 0.002)) out.push(`${k.skill.name} is past where the plan ends it (level ${k.toLevel})`);
  }
  return out;
}

// ---- goal tab -----------------------------------------------------------------------------------------------------

/** Item → count left in the bank after each tab (plan start + made − spent by it and every earlier goal). */
function leftAfter(tabs: PlanTab[], steps: Map<string, PlanStep>, startBank: Record<string, number>): Map<string, Map<string, number>> {
  const bank = new Map<string, number>(Object.entries(startBank));
  const out = new Map<string, Map<string, number>>();
  const walk = (s: PlanStep) => {
    for (const q of s.produced) bank.set(q.item.id, (bank.get(q.item.id) ?? 0) + q.quantity);
    for (const q of s.consumed) bank.set(q.item.id, (bank.get(q.item.id) ?? 0) - q.quantity);
    s.children.forEach(walk);
  };
  for (const t of tabs) {
    if (t.meta.done) continue;
    tabRoots(t, steps).forEach(walk);
    out.set(t.id, new Map(bank));
  }
  return out;
}

/** One goal's tab: its name and progress, targets, view switch (Steps / Tree / Materials) and the view. */
function GoalTabView({
  tab,
  tabs,
  stats,
  steps,
  result,
  skills,
  onOpenCalc,
}: {
  tab: PlanTab;
  /** Every tab, in plan order. */
  tabs: PlanTab[];
  stats?: TabStats;
  steps: Map<string, PlanStep>;
  result?: PlanResult;
  skills: CalcSkill[];
  onOpenCalc: (skill: string, row: string) => void;
}) {
  const { lookup } = useGameData();
  const live = useContext(LiveContext);
  const [view, setView] = usePlannerView(tab.id);
  const layout = usePlannerLayout();
  const [renaming, setRenaming] = useState(false);
  const name = tabName(tab, skills, lookup);
  const done = !!tab.meta.done;
  const active = tabs.filter((t) => !t.meta.done);
  const index = active.indexOf(tab);
  const indexes = useMemo(() => new Map(tabs.map((t) => [t.id, indexTab(t, steps)])), [tabs, steps]);
  const others: OtherGoal[] = active.filter((t) => t !== tab).map((t) => ({ tab: t, name: tabName(t, skills, lookup), index: indexes.get(t.id)! }));
  const nextTab = index >= 0 ? active[index + 1] : undefined;
  const next = nextTab ? others.find((o) => o.tab === nextTab) : undefined;
  const left = useMemo(() => leftAfter(tabs, steps, result?.stock ?? result?.startBank ?? {}), [tabs, steps, result]);
  const roots = done ? [] : tabRoots(tab, steps);
  const stop = stopOf(roots);
  const mine = indexes.get(tab.id)!;
  return (
    <div className="planner-goaltab">
      <div className="planner-pane-head">
        <div className="planner-goaltab-title">
          <h2 className="planner-pane-title">
            <GoalDot color={tab.meta.color} size={12} />
            {renaming ? (
              <input
                className="planner-rename"
                autoFocus
                defaultValue={name}
                onBlur={(e) => {
                  setGoalMeta(tab.id, { name: e.target.value.trim() || undefined });
                  setRenaming(false);
                }}
                onKeyDown={(e) => {
                  if (e.key === "Enter") (e.target as HTMLInputElement).blur();
                  if (e.key === "Escape") setRenaming(false);
                }}
              />
            ) : (
              <button type="button" className="planner-name-btn" title="Rename" data-help="planner.rename" onClick={() => setRenaming(true)}>
                {name}
              </button>
            )}
          </h2>
          <p className="screen-subtitle">
            {done ? "Marked done — not in the plan" : `Goal ${index + 1} of ${active.length}`}
            {stats?.planned && !done ? (
              <>
                {" · "}
                <b>{planHours(stats.hours)}</b>
                {stats.fraction !== undefined ? ` · ${Math.round(stats.fraction * 100)} % done by your save` : ""}
              </>
            ) : null}
          </p>
        </div>
        <div className="planner-header-actions">
          {!done ? <RunInGame title={name} roots={roots} goals={tab.goals} /> : null}
          {!done ? <PlannerViewToggle value={view} onChange={setView} /> : null}
          <Popover label="⋯" className="btn" data-help="planner.goalMenu" title="Goal actions">
            {(close) => (
              <>
                <button type="button" className="planner-pop-item" onClick={() => (close(), setRenaming(true))}>
                  Rename
                </button>
                <div className="planner-pop-colors" role="group" aria-label="Colour">
                  {GOAL_COLORS.map((c) => (
                    <button
                      key={c}
                      type="button"
                      className={`planner-swatch${c === tab.meta.color ? " is-active" : ""}`}
                      style={{ background: c }}
                      title="Goal colour"
                      onClick={() => setGoalMeta(tab.id, { color: c })}
                    />
                  ))}
                </div>
                <button type="button" className="planner-pop-item" onClick={() => (close(), duplicateTab(tab.id))}>
                  Duplicate
                </button>
                <button type="button" className="planner-pop-item" onClick={() => (close(), setGoalMeta(tab.id, { done: !done }))}>
                  {done ? "Back into the plan" : "Mark done"}
                </button>
                <button
                  type="button"
                  className="planner-pop-item planner-pop-item--bad"
                  onClick={() => {
                    close();
                    removeTab(tab.id);
                  }}
                >
                  Remove goal
                </button>
              </>
            )}
          </Popover>
        </div>
      </div>

      {stop ? (
        <div className="planner-savechanged">
          <StopNote stop={stop} tab={tab} />
        </div>
      ) : null}
      <TargetStrip tab={tab} steps={steps} skills={skills} live={live} done={done} />
      {done ? null : (
        <details className="plan-settings">
          <summary>Settings for this goal</summary>
          <GoalSettings tab={tab} />
        </details>
      )}

      {done ? null : view === "materials" ? (
        roots.length ? (
          <PlanLedger steps={roots} startBank={result?.stock ?? result?.startBank} />
        ) : (
          <p className="planner-hint">Nothing to list yet.</p>
        )
      ) : view === "tree" ? (
        <GoalTree
          tab={tab}
          roots={roots}
          index={mine}
          others={others}
          onOpenCalc={onOpenCalc}
          renderDetail={(s) => <StepView step={s} onOpenCalc={onOpenCalc} spot={tab.goals.find((g) => g.id === s.goalId)?.spot} flat />}
        />
      ) : (
        <div className={`planner-steps-wrap${layout.side ? "" : " is-single"}`}>
          <GoalSteps tab={tab} index={mine} others={others} live={live} onOpenCalc={onOpenCalc} renderSettings={(s) => <StepSettings step={s} />} />
          {layout.side ? <GoalSide roots={roots} index={mine} next={next} left={left.get(tab.id) ?? new Map()} /> : null}
        </div>
      )}
    </div>
  );
}

/** Goal kinds whose "Count bank" can be set. */
const BANK_KINDS = new Set(["item", "level", "action", "technique"]);

/**
 * Goal settings: Count bank for the goal's targets, and Overnight friendly / fight supplies for this goal, each
 * following the Plan options until set here (a click cycles plan → on → off → plan).
 */
function GoalSettings({ tab }: { tab: PlanTab }) {
  const plan = usePlan();
  const banked = tab.goals.filter((g) => BANK_KINDS.has(g.kind));
  const on = banked.filter((g) => g.useBank !== false).length;
  const cycle = (v: boolean | undefined): boolean | undefined => (v === undefined ? true : v ? false : undefined);
  const chip = (label: string, own: boolean | undefined, planValue: boolean, key: "overnight" | "fightSupplies") => (
    <button
      type="button"
      className={`planner-chip${own === undefined ? " is-inherited" : own ? " is-on" : " is-off"}`}
      title={own === undefined ? `As the Plan options (${planValue ? "on" : "off"}); click to set it for this goal` : "Set for this goal; click to change"}
      onClick={() => setGoalMeta(tab.id, { [key]: cycle(own) })}
    >
      {label}: {own === undefined ? `plan (${planValue ? "on" : "off"})` : own ? "on" : "off"}
    </button>
  );
  return (
    <div className="planner-goal-settings">
      {banked.length ? (
        <button
          type="button"
          className={`planner-chip${on === banked.length ? " is-on" : on === 0 ? " is-off" : ""}`}
          data-help="planner.goalBank"
          title="Use what the bank holds for this goal's targets (click to switch every target)"
          onClick={() => {
            const next = on !== banked.length;
            for (const g of banked) updateGoal(g.id, { useBank: next });
          }}
        >
          Count bank: {on === banked.length ? "on" : on === 0 ? "off" : `${on} of ${banked.length}`}
        </button>
      ) : null}
      <span className="planner-chip-wrap" data-help="planner.goalOvernight">
        {chip("Overnight", tab.meta.overnight, plan.overnight, "overnight")}
      </span>
      <span className="planner-chip-wrap" data-help="planner.goalSupplies">
        {chip("Fight supplies", tab.meta.fightSupplies, plan.fightSupplies, "fightSupplies")}
      </span>
    </div>
  );
}

/** The goal's targets as cards (what each asks for, how far the save is); a card opens its editor. */
function TargetStrip({
  tab,
  steps,
  skills,
  live,
  done,
}: {
  tab: PlanTab;
  steps: Map<string, PlanStep>;
  skills: CalcSkill[];
  live?: LiveInfo;
  done: boolean;
}) {
  const { lookup } = useGameData();
  return (
    <div className="planner-targets" data-help="planner.targets">
      {tab.goals.map((g, gi) => {
        const step = steps.get(g.id);
        const fraction = step && live ? stepFraction(step, g, live) : undefined;
        const now = !!step && !!live && stepIsNow(step, live, g.spot);
        const item = g.kind === "item" && g.item ? lookup(g.item, "Item") : undefined;
        const have = item && !g.from ? (live?.bank(item.id) ?? item.owned ?? 0) : undefined;
        const level = g.kind === "level" ? skills.find((s) => s.key === g.skill)?.level : undefined;
        const sub =
          g.kind === "note"
            ? "checklist"
            : have !== undefined && g.quantity
              ? `have ${formatNumber(Math.min(have, g.quantity))} of ${formatNumber(g.quantity)}`
              : level !== undefined
                ? `level ${level} of ${g.target ?? "?"}`
                : fraction !== undefined
                  ? `${Math.round(fraction * 100)} % done`
                  : step && !done
                    ? formatHours(step.totalHours)
                    : "";
        const stuck = !!step && !step.reached && g.kind !== "note";
        return (
          <Popover
            key={g.id}
            className={`planner-target${stuck ? " is-stuck" : ""}${now ? " is-now" : ""}`}
            align="left"
            panelClass="planner-target-edit"
            title="Edit this target"
            label={
              <>
                <span className="planner-step-icon" aria-hidden="true">
                  <ItemIcon icon={item?.icon ?? step?.segments[0]?.row.icon ?? step?.combat?.enemy.icon ?? step?.enemy?.icon ?? step?.unlock?.icon ?? skills.find((s) => s.key === g.skill)?.icon} name={goalTitle(g, skills, lookup)} size={22} />
                </span>
                <span className="planner-target-text">
                  <span className="planner-target-title">{goalTitle(g, skills, lookup)}</span>
                  <span className="planner-target-sub">
                    {now ? "▶ now · " : ""}
                    {stuck ? "not reachable · " : ""}
                    {sub}
                  </span>
                </span>
                {fraction !== undefined ? (
                  <span className="planner-target-track" aria-hidden="true">
                    <span style={{ width: `${(fraction * 100).toFixed(1)}%`, background: tab.meta.color }} />
                  </span>
                ) : null}
              </>
            }
          >
            {(close) => (
              <div className="planner-target-editor">
                <div className="planner-goal-head">
                  <span className="planner-kind">{KIND_LABEL[g.kind]}</span>
                  <div className="planner-goal-edit">
                    <GoalEditor goal={g} skills={skills} />
                  </div>
                </div>
                {g.label && g.kind !== "note" ? <div className="planner-goal-label">{g.label}</div> : null}
                {g.kind === "combat" && (step?.combat ?? g.spot) ? <CombatSpotView spot={(step?.combat ?? g.spot)!} searched={!!step?.combat} /> : null}
                <div className="planner-target-actions">
                  {tab.goals.length > 1 ? (
                    <span className="planner-move" data-help="planner.move">
                      <button type="button" className="btn btn--ghost btn--small" disabled={gi === 0} title="Earlier in this goal" onClick={() => moveGoal(g.id, -1)}>
                        ↑ Earlier
                      </button>
                      <button type="button" className="btn btn--ghost btn--small" disabled={gi === tab.goals.length - 1} title="Later in this goal" onClick={() => moveGoal(g.id, 1)}>
                        ↓ Later
                      </button>
                    </span>
                  ) : null}
                  <button
                    type="button"
                    className="btn btn--ghost btn--small planner-pop-item--bad"
                    onClick={() => {
                      close();
                      removeGoal(g.id);
                    }}
                  >
                    Remove target
                  </button>
                  <button type="button" className="btn btn--small" onClick={close}>
                    Done
                  </button>
                </div>
              </div>
            )}
          </Popover>
        );
      })}
      {!done ? <AddGoalMenu skills={skills} tab={tab.id} label="+ Add target" className="planner-target planner-target--add" align="left" data-help="planner.addTarget" /> : null}
    </div>
  );
}

const KIND_LABEL: Record<PlanGoal["kind"], string> = {
  level: "Level",
  action: "Action",
  item: "Get item",
  combat: "Combat",
  kill: "Fight",
  technique: "Technique",
  note: "Checklist",
};

function SkillSelect({ skills, value, onChange }: { skills: CalcSkill[]; value?: string; onChange: (key: string) => void }) {
  return (
    <Select value={value ?? ""} onChange={(v) => onChange(v)}>
      {value ? null : <option value="">Skill…</option>}
      {skills.map((s) => (
        <option key={s.key} value={s.key}>
          {s.name} ({s.level})
        </option>
      ))}
    </Select>
  );
}

/** Delay before a typed number applies (each change re-plans, so not on every keystroke). */
const NUMBER_APPLY_MS = 700;

/**
 * A whole-number field that applies itself: a valid number shortly after typing stops, on Enter or leaving the field,
 * and when its editor closes; an invalid one goes back to the value on leaving.
 */
function NumberInput({ value, min = 1, max, onChange, width = 70 }: { value?: number; min?: number; max?: number; onChange: (v: number) => void; width?: number }) {
  const [text, setText] = useState(String(value ?? ""));
  useEffect(() => setText(String(value ?? "")), [value]);
  const parse = (t: string) => {
    const v = Math.round(Number(t));
    return t.trim() !== "" && Number.isFinite(v) && v >= min && (max === undefined || v <= max) ? v : undefined;
  };
  // The latest text and callback, for the apply on unmount.
  const latest = useRef({ text, value, onChange, parse });
  latest.current = { text, value, onChange, parse };
  useEffect(() => {
    const v = parse(text);
    if (v === undefined || v === value) return;
    const t = window.setTimeout(() => onChange(v), NUMBER_APPLY_MS);
    return () => window.clearTimeout(t);
    // Re-armed by typing only; value / onChange changes come with a re-render that re-reads them.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [text]);
  useEffect(
    () => () => {
      const { text: t, value: cur, onChange: apply, parse: p } = latest.current;
      const v = p(t);
      if (v !== undefined && v !== cur) apply(v);
    },
    [],
  );
  const commit = () => {
    const v = parse(text);
    if (v !== undefined) {
      if (v !== value) onChange(v);
    } else setText(String(value ?? ""));
  };
  return (
    <input
      className="planner-num"
      style={{ width }}
      inputMode="numeric"
      value={text}
      onChange={(e) => setText(e.target.value)}
      onBlur={commit}
      onKeyDown={(e) => e.key === "Enter" && commit()}
    />
  );
}

/** "Count bank" for item, level and action goals (on by default). */
function CountBank({ goal, set, title }: { goal: PlanGoal; set: (patch: Partial<PlanGoal>) => void; title: string }) {
  return (
    <label className="toggle planner-toggle" data-help="planner.useBank" title={title}>
      <input type="checkbox" checked={goal.useBank ?? true} onChange={(e) => set({ useBank: e.target.checked })} />
      count bank
    </label>
  );
}

function GoalEditor({ goal, skills }: { goal: PlanGoal; skills: CalcSkill[] }) {
  const set = (patch: Partial<PlanGoal>) => updateGoal(goal.id, patch);
  switch (goal.kind) {
    case "level":
      return (
        <>
          <SkillSelect skills={skills} value={goal.skill} onChange={(skill) => set({ skill, rows: [] })} />
          <span>to level</span>
          <NumberInput value={goal.target} max={120} onChange={(target) => set({ target })} width={52} />
          <Select value={goal.method && goal.method !== "selfsufficient" ? goal.method : "fastest"} data-help="planner.method" onChange={(v) => set({ method: v as PlanGoal["method"] })}>
            <option value="fastest">fastest, like the calculator</option>
            <option value="xprate">most XP/h (materials not counted)</option>
            <option value="chosen">with chosen actions</option>
          </Select>
          {goal.method === "chosen" && goal.skill ? <RowPicker skill={goal.skill} selected={goal.rows ?? []} onChange={(rows) => set({ rows })} /> : null}
          <CountBank goal={goal} set={set} title="Off: from scratch, every input made (your bank is ignored). On: inputs the bank holds are used first and cost nothing when actions are compared" />
        </>
      );
    case "action":
      return (
        <>
          <SkillSelect skills={skills} value={goal.skill} onChange={(skill) => set({ skill, rowId: undefined, rowName: undefined, rows: undefined })} />
          {goal.skill && !goal.rowId && goal.rows?.length ? (
            <>
              <span>any of</span>
              <RowPicker skill={goal.skill} selected={goal.rows} onChange={(rows) => set({ rows })} />
            </>
          ) : goal.skill ? (
            <RowSelect skill={goal.skill} value={goal.rowId} onChange={(r) => set({ rowId: r.id, rowName: r.name, rows: undefined })} />
          ) : null}
          <span>×</span>
          <NumberInput value={goal.count} onChange={(count) => set({ count })} />
          <CountBank goal={goal} set={set} title="Off: from scratch, every input made (your bank is ignored). On: inputs the bank holds are used first" />
        </>
      );
    case "item":
      return (
        <>
          <ItemPicker value={goal.item} onChange={(item) => set({ item })} />
          <span>×</span>
          <NumberInput value={goal.quantity} onChange={(quantity) => set({ quantity })} />
          <CountBank goal={goal} set={set} title="Off: from scratch, the item and its inputs all made (your bank is ignored)" />
        </>
      );
    case "combat":
      return (
        <>
          <span className="planner-combat-skills">
            {COMBAT_SKILLS.map(([id, name]) => (
              <label key={id} className="toggle planner-toggle">
                <input
                  type="checkbox"
                  checked={(goal.skills ?? []).includes(id)}
                  onChange={(e) =>
                    set({
                      skills: e.target.checked ? [...(goal.skills ?? []), id] : (goal.skills ?? []).filter((s) => s !== id),
                      xpPerHour: undefined,
                      spot: undefined,
                      label: undefined,
                    })
                  }
                />
                {name}
              </label>
            ))}
          </span>
          <span>to level</span>
          <NumberInput value={goal.target} max={120} onChange={(target) => set({ target })} width={52} />
          {goal.xpPerHour ? (
            <span className="planner-combat-rate" title="XP per hour from the training spot it was added from">
              at {goal.label ?? "a training spot"}{" "}
              <button type="button" className="btn btn--ghost btn--small" title="Forget the spot: let the planner search one" onClick={() => set({ xpPerHour: undefined, label: undefined, spot: undefined })}>
                ✕
              </button>
            </span>
          ) : (
            <span className="planner-hint">best spot with items you have</span>
          )}
        </>
      );
    case "kill":
      // Added by hand (not from a Mastery task): pick the enemy and, optionally, the style.
      if (!goal.group && (goal.enemies?.length ?? 0) <= 1)
        return (
          <>
            <span>Kill</span>
            <EnemySelect value={goal.enemies?.[0]} onChange={(id, name) => set({ enemies: [id], label: name })} />
            <span>×</span>
            <NumberInput value={goal.count} onChange={(count) => set({ count })} width={72} />
            <Select value={goal.style ?? ""} data-help="planner.killStyle" onChange={(v) => set({ style: v || undefined, stance: undefined })}>
              {KILL_STYLES.map(([id, name]) => (
                <option key={id} value={id}>
                  {name}
                </option>
              ))}
            </Select>
          </>
        );
      return (
        <>
          <span>Fight:</span>
          <NumberInput value={goal.count} onChange={(count) => set({ count })} width={72} />
          <span data-help="planner.killGoal" title={goal.enemies?.length ? `${goal.enemies.length} eligible enemies` : undefined}>
            {goal.measure === "damage" ? "damage" : goal.measure === "hits" ? `hits of ≥ ${goal.minHit ?? 0} damage` : goal.measure === "evades" ? "enemy attacks evaded" : "kills"} on {goal.enemies?.length === 1 ? "its enemy" : `any of ${goal.enemies?.length ?? 0} eligible enemies`}
            {goal.style || goal.stance ? ` (${[goal.style, goal.stance].filter(Boolean).map((id) => id!.slice(id!.indexOf(":") + 1)).join(", ")} only)` : ""}
          </span>
        </>
      );
    case "technique":
      return (
        <>
          <TechniqueSelect value={goal.technique} onChange={(technique) => set({ technique })} />
          <span>technique to level</span>
          <NumberInput value={goal.target} max={40} onChange={(target) => set({ target })} width={52} />
          <CountBank goal={goal} set={set} title="Off: from scratch, course inputs (entry tickets…) all made (your bank is ignored). On: inputs the bank holds are used first" />
        </>
      );
    case "note":
      return <input className="planner-note-input" value={goal.text ?? ""} placeholder="Something to do…" onChange={(e) => set({ text: e.target.value })} />;
  }
}

const KILL_STYLES: [string, string][] = [
  ["", "any style"],
  ["MelvorBase:Melee", "Melee only"],
  ["MelvorBase:Ranged", "Ranged only"],
  ["MelvorBase:Magic", "Magic only"],
];

/** The enemies you can fight outside a dungeon: the Combat sim's picker, by area. */
function EnemySelect({ value, onChange }: { value?: string; onChange: (id: string, name: string) => void }) {
  const setup = useFetch(() => api.simSetup("combat"), "combat-enemies");
  const options = useMemo(() => enemyPickerOptions(setup.value?.actions ?? [], { dungeons: false }), [setup.value]);
  return (
    <span data-help="planner.killEnemy">
      <IconPicker
        value={value}
        options={options}
        placeholder={setup.loading ? "Loading…" : "Enemy…"}
        title="Pick an enemy (by area)"
        portal
        onChange={(id) => {
          const e = id ? options.find((o) => o.id === id) : undefined;
          if (e) onChange(e.id, e.name);
        }}
      />
    </span>
  );
}

/** The Agility techniques (those the courses give XP to), with their current level. */
function TechniqueSelect({ value, onChange }: { value?: string; onChange: (id: string) => void }) {
  const rows = useCalcRows("agility");
  const list = useMemo(() => {
    const seen = new Map<string, { id: string; name: string; level: number; cap: number }>();
    for (const r of rows.value ?? []) for (const p of r.progress ?? []) if (p.target.type === "AgilityTechnique") seen.set(p.target.id, { id: p.target.id, name: p.target.name, level: p.level, cap: p.cap });
    return [...seen.values()].sort((a, b) => a.name.localeCompare(b.name));
  }, [rows.value]);
  return (
    <Select value={value ?? ""} data-help="planner.technique" onChange={(v) => v && onChange(v)}>
      {value ? null : <option value="">{rows.loading ? "Loading…" : "Technique…"}</option>}
      {value && !list.some((t) => t.id === value) ? <option value={value}>{value.slice(value.indexOf(":") + 1)}</option> : null}
      {list.map((t) => (
        <option key={t.id} value={t.id}>
          {t.name} ({t.level} / {t.cap})
        </option>
      ))}
    </Select>
  );
}

function RowSelect({ skill, value, onChange }: { skill: string; value?: string; onChange: (row: CalcRow) => void }) {
  const rows = useCalcRows(skill);
  const list = rows.value ?? [];
  return (
    <Select value={value ?? ""} onChange={(v) => list.find((r) => r.id === v) && onChange(list.find((r) => r.id === v)!)}>
      {value ? null : <option value="">{rows.loading ? "Loading…" : "Action…"}</option>}
      {value && !list.some((r) => r.id === value) ? <option value={value}>{value}</option> : null}
      {list.map((r) => (
        <option key={r.id} value={r.id}>
          {r.name} (lv {r.levelRequired}){r.unlocked ? "" : " — locked"}
        </option>
      ))}
    </Select>
  );
}

function RowPicker({ skill, selected, onChange }: { skill: string; selected: string[]; onChange: (rows: string[]) => void }) {
  const rows = useCalcRows(skill);
  const [open, setOpen] = useState(false);
  const [q, setQ] = useState("");
  const list = (rows.value ?? []).filter((r) => r.name.toLowerCase().includes(q.toLowerCase()));
  const names = (rows.value ?? []).filter((r) => selected.includes(r.id)).map((r) => r.name);
  // The list floats above everything (a portal), so the goal-settings popover around the picker doesn't clip it into
  // a tiny scrolling box; it takes the height the window has, up to a limit.
  const { refs, floatingStyles } = useFloating({
    placement: "bottom-start",
    strategy: "fixed",
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(4),
      flip({ padding: 8 }),
      shift({ padding: 8 }),
      size({
        padding: 8,
        apply({ availableHeight, elements }) {
          elements.floating.style.maxHeight = `${Math.max(200, Math.min(480, availableHeight))}px`;
        },
      }),
    ],
  });
  return (
    <span className="planner-rowpicker">
      <button type="button" className="btn btn--small" data-help="planner.rows" ref={refs.setReference} onClick={() => setOpen((o) => !o)}>
        {selected.length ? `${selected.length} chosen: ${names.slice(0, 2).join(", ")}${names.length > 2 ? "…" : ""}` : "Choose actions…"}
      </button>
      {open ? (
        <FloatingPortal>
        <div
          className="planner-rowpicker-pop planner-rowpicker-pop--floating"
          ref={refs.setFloating}
          style={floatingStyles}
          data-popover-keep
          onKeyDown={(e) => e.key === "Escape" && setOpen(false)}
        >
          <input autoFocus placeholder="Filter…" value={q} onChange={(e) => setQ(e.target.value)} />
          <div className="planner-rowpicker-list">
            {list.map((r) => (
              <label key={r.id} className="planner-rowpicker-row">
                <input
                  type="checkbox"
                  checked={selected.includes(r.id)}
                  onChange={(e) => onChange(e.target.checked ? [...selected, r.id] : selected.filter((x) => x !== r.id))}
                />
                <ItemIcon icon={r.icon} name={r.name} size={16} />
                {r.name} <span className="planner-hint">lv {r.levelRequired}</span>
              </label>
            ))}
          </div>
          <button type="button" className="btn btn--small" onClick={() => setOpen(false)}>
            Done
          </button>
        </div>
        </FloatingPortal>
      ) : null}
    </span>
  );
}

function ItemPicker({ value, onChange }: { value?: string; onChange: (id: string) => void }) {
  const { items, lookup } = useGameData();
  const current = value ? lookup(value, "Item") : undefined;
  const [q, setQ] = useState("");
  const [open, setOpen] = useState(!value);
  const matches = useMemo(() => rankItems(items, q), [items, q]);
  // The results float above everything (a portal), so a popover or panel around the picker doesn't clip them.
  const { refs, floatingStyles } = useFloating({
    placement: "bottom-start",
    strategy: "fixed",
    whileElementsMounted: autoUpdate,
    middleware: [
      offset(4),
      flip({ padding: 8 }),
      shift({ padding: 8 }),
      size({
        padding: 8,
        apply({ availableHeight, elements }) {
          elements.floating.style.maxHeight = `${Math.max(160, Math.min(320, availableHeight))}px`;
        },
      }),
    ],
  });
  if (!open && current)
    return (
      <button type="button" className="btn btn--small planner-item-current" title="Change the item" onClick={() => setOpen(true)}>
        <ItemIcon icon={current.icon} name={current.name} size={16} />
        {current.name}
      </button>
    );
  return (
    <span className="planner-itempicker">
      <input
        ref={refs.setReference}
        autoFocus
        placeholder="Item…"
        value={q}
        onChange={(e) => setQ(e.target.value)}
        onBlur={() => window.setTimeout(() => current && setOpen(false), 150)}
      />
      {matches.list.length ? (
        <FloatingPortal>
          <div className="planner-itempicker-pop planner-itempicker-pop--floating" ref={refs.setFloating} style={floatingStyles} data-popover-keep>
            {matches.list.map((i) => (
              <button
                key={i.id}
                type="button"
                className="planner-itempicker-row"
                onMouseDown={(e) => e.preventDefault()}
                onClick={() => {
                  onChange(i.id);
                  setQ("");
                  setOpen(false);
                }}
              >
                <ItemIcon icon={i.icon} name={i.name} size={16} />
                {i.name}
                {i.owned ? <span className="planner-hint">{formatNumber(i.owned)} owned</span> : null}
              </button>
            ))}
            {matches.more > 0 ? <div className="planner-hint planner-itempicker-more">{matches.more} more — keep typing</div> : null}
          </div>
        </FloatingPortal>
      ) : null}
    </span>
  );
}

// ---- step results -----------------------------------------------------------------------------------------------

function StepView({
  step,
  onOpenCalc,
  child,
  spot,
  flat,
}: {
  step: PlanStep;
  onOpenCalc: (skill: string, row: string) => void;
  child?: boolean;
  /** A combat goal's training spot it was added from (else the one the planner found). */
  spot?: TrainSpot;
  /** Only this step (the Tree's detail panel): no children, no source picker (the panel has its own). */
  flat?: boolean;
}) {
  const nav = useNavigation();
  const live = useContext(LiveContext);
  const combat = step.combat ?? spot;
  const childFraction = child && live ? stepFraction(step, undefined, live) : undefined;
  return (
    <div className={child ? "planner-step planner-step--child" : "planner-step"}>
      {combat ? <CombatSpotView spot={combat} searched={!!step.combat} /> : null}
      {child ? (
        <div className="planner-step-title">
          {step.item ? <ObjectRefChip objectRef={step.item} /> : null}
          <span>{step.title}</span>
          {childFraction !== undefined && live ? <ProgressBar fraction={childFraction} now={stepIsNow(step, live)} /> : null}
          {step.wait ? <WaitTag hours={step.wait} /> : null}
          <span className="planner-goal-time">{formatHours(step.totalHours)}</span>
        </div>
      ) : step.wait ? (
        <div className="planner-step-title">
          <WaitTag hours={step.wait} />
        </div>
      ) : null}
      {!flat && step.item && (step.sources?.length || step.source) ? <SourcePicker step={step} /> : null}
      <FightView step={step} />
      {step.options?.length ? <SetupView step={step} skill="hunting" /> : null}
      {!flat && step.children.length ? (
        <div className="planner-children">
          {step.children.map((c, i) => (
            <StepView key={i} step={c} onOpenCalc={onOpenCalc} child />
          ))}
        </div>
      ) : null}
      {step.segments.length ? (
        <table className="planner-table planner-segments">
          <tbody>
            {step.segments.map((s, i) => (
              <tr key={i} className={live?.action === s.row.name ? "planner-seg--now" : undefined} title={live?.action === s.row.name ? "Doing this now" : undefined}>
                <td className="planner-seg-lv">
                  {s.fromLevel === s.toLevel ? `Lv ${s.fromLevel}` : `Lv ${s.fromLevel}→${s.toLevel}`}
                </td>
                <td>
                  <button type="button" className="planner-link" title="Open in Calculators" onClick={() => onOpenCalc(s.skill, s.row.id)}>
                    <ItemIcon icon={s.row.icon} name={s.row.name} size={16} />
                    {s.row.name}
                  </button>
                  {s.bankInputs !== undefined && s.bankInputs !== null ? (
                    <span
                      className={`planner-seg-tag${s.bankInputs ? " planner-seg-tag--bank" : ""}`}
                      data-help="planner.segmentInputs"
                      title={s.bankInputs ? "Runs on what the bank already holds" : "Runs on inputs the sub-steps below get for it"}
                    >
                      {s.bankInputs ? "bank inputs" : "inputs made"}
                    </span>
                  ) : null}
                  {s.reason ? <div className="planner-stretch-why">{s.reason}</div> : null}
                </td>
                <td className="num">{n(s.actions)} actions</td>
                <td className="num">{n(s.xpPerHour)} XP/h</td>
                <td className="num">{formatHours(s.hours)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : null}
      {step.fromBank.length ? (
        <div className="planner-line">
          <span className="planner-line-k">From bank</span>
          <Quantities list={step.fromBank} />
        </div>
      ) : null}
      {step.consumed.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Spends</span>
          <Quantities list={step.consumed} />
        </div>
      ) : null}
      {step.free?.length ? (
        <div className="planner-line planner-line--free" title="Whitelisted: taken as free">
          <span className="planner-line-k">Free</span>
          <Quantities list={step.free} />
        </div>
      ) : null}
      {step.currencies?.length ? (
        <div className="planner-line" data-help="planner.currencies" title="Shop purchases: GP is taken as free">
          <span className="planner-line-k">Costs</span>
          <Quantities list={step.currencies} />
        </div>
      ) : null}
      {step.produced.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Makes</span>
          <Quantities list={step.produced} />
        </div>
      ) : null}
      {step.missing.length ? (
        <div className="planner-line planner-line--missing">
          <span className="planner-line-k">Missing</span>
          <Quantities list={step.missing} />
          {step.item && step.missing.some((m) => m.item.id === step.item!.id) ? (
            <button type="button" className="btn btn--ghost btn--small" title="See every way to get it" onClick={() => nav.openItem(step.item!.id)}>
              Ways to get it
            </button>
          ) : null}
        </div>
      ) : null}
      {!child && step.skills.length ? (
        <div className="planner-line">
          <span className="planner-line-k">Levels</span>
          {step.skills.map((s) => (
            <span key={s.skill.id} className="planner-level-chip" title={`${n(s.xpGained)} XP`}>
              <ItemIcon icon={s.skill.icon} name={s.skill.name} size={14} />
              {COMBAT_NAME[s.skill.id] ?? s.skill.name} {s.fromLevel}→{s.toLevel}
            </span>
          ))}
        </div>
      ) : null}
      {step.notes.length ? (
        <ul className="planner-step-notes">
          {step.notes.map((t, i) => (
            <li key={i}>{t}</li>
          ))}
        </ul>
      ) : null}
    </div>
  );
}

/** A step's own controls (source, fight, setup), for the Steps view's gear button. */
function StepSettings({ step }: { step: PlanStep }) {
  return (
    <>
      {step.item && (step.sources?.length || step.source) ? <SourcePicker step={step} /> : null}
      <FightView step={step} />
      {step.options?.length ? <SetupView step={step} skill="hunting" /> : null}
    </>
  );
}

/**
 * The whitelist (free, unlimited: empty by default) and blacklist (ignored: geode pickaxes by default). An
 * item is on one list at most; the plan recomputes when either changes.
 */
/** "waits X": hours a step waits on plots or pastures to finish what it takes. */
function WaitTag({ hours }: { hours: number }) {
  return (
    <span className="planner-seg-tag" data-help="planner.wait" title="Waiting on plots or pastures (they grow alongside the plan from its start)">
      waits {formatHours(hours)}
    </span>
  );
}

/** The plan's farming (compost, plots per category) and the save's pastures, which the plan uses as they are. */
function FarmingDialog({ onClose }: { onClose: () => void }) {
  const { farming } = usePlan();
  const { version } = useGameData();
  const setup = useFetch(() => api.planPassiveSetup(), `passive|${version}`);
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  const s = setup.value;
  const plots = (id: string, unlocked: number) => Math.min(unlocked, farming.plots?.[id] ?? unlocked);
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal planner-lists" role="dialog" aria-modal="true" aria-labelledby="planner-farm-title" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="planner-farm-title">
            Farming &amp; ranching
          </h2>
        </header>
        <div className="modal-body planner-lists-body">
          {!s ? (
            <p className="sim-hint">{setup.loading ? "Loading…" : "Needs a save."}</p>
          ) : (
            <>
              <section className="planner-list" data-help="planner.farmPlots">
                <h3>Farming</h3>
                <p className="sim-hint">
                  Plots grow alongside the plan from its start; a step only waits when they haven&apos;t grown enough yet. Seeds are inputs (got first);
                  compost only when you pick one.
                </p>
                <label className="planner-line">
                  Compost{" "}
                  <Select className="select" value={farming.compost ?? ""} onChange={(v) => setFarming({ ...farming, compost: v || undefined })}>
                    <option value="">No compost</option>
                    {s.composts.map((c) => (
                      <option key={c.item.id} value={c.item.id}>
                        {c.item.name} ({formatNumber(c.quantity)} in bank)
                      </option>
                    ))}
                  </Select>
                </label>
                <table className="planner-table">
                  <tbody>
                    {s.categories.map((c) => (
                      <tr key={c.id}>
                        <td>
                          <ItemIcon icon={c.icon} name={c.name} size={16} /> {c.name}
                        </td>
                        <td className="num">
                          {c.unlocked ? (
                            <NumberInput
                              value={plots(c.id, c.unlocked)}
                              min={0}
                              max={c.unlocked}
                              width={48}
                              onChange={(v) => setFarming({ ...farming, plots: { ...farming.plots, [c.id]: v } })}
                            />
                          ) : (
                            "0"
                          )}{" "}
                          / {c.unlocked} unlocked ({c.total} in all)
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </section>
              <section className="planner-list" data-help="planner.pastures">
                <h3>Ranching — your pastures as they are</h3>
                <p className="sim-hint">
                  The plan uses only these animals; it never assumes a pasture built or an animal bought (a source may hint at one change). Their food,
                  treats and maintenance are listed under the plan, not in its steps.
                </p>
                {s.pastures.length === 0 ? <p className="sim-hint">No pasture bought.</p> : null}
                {s.pastures.map((p) => (
                  <div key={p.land} className="planner-line">
                    <b>{p.name}</b> <span className="planner-hint">{p.enclosure ?? "no enclosure"}</span>{" "}
                    {p.animals.length ? <Quantities list={p.animals} /> : <span className="planner-hint">empty</span>}
                    {p.capacity ? <span className="planner-hint"> (holds {p.capacity})</span> : null}
                  </div>
                ))}
              </section>
            </>
          )}
        </div>
        <footer className="update-modal-actions">
          <button type="button" className="btn btn--ghost" onClick={() => setFarming({})}>
            Every unlocked plot, no compost
          </button>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Done
          </button>
        </footer>
      </div>
    </div>
  );
}

function ListsDialog({ onClose }: { onClose: () => void }) {
  const { whitelist, blacklist } = usePlan();
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onClose();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onClose]);
  return (
    <div className="modal-backdrop" onMouseDown={onClose}>
      <div className="modal planner-lists" role="dialog" aria-modal="true" aria-labelledby="planner-lists-title" onMouseDown={(e) => e.stopPropagation()}>
        <header className="modal-head">
          <h2 className="panel-title" id="planner-lists-title">
            Item lists
          </h2>
        </header>
        <div className="modal-body planner-lists-body">
          <div data-help="planner.whitelist">
          <ItemList
            title="Whitelist — free"
            hint="Always available, as many as needed: never made, bought or taken from your bank. Default: empty (Farming produce comes from your plots, alongside the plan)."
            ids={whitelist}
            onChange={(ids) => setLists({ whitelist: ids })}
          />
          </div>
          <div data-help="planner.blacklist">
          <ItemList
            title="Blacklist — ignored"
            hint="The planner acts as if these don't exist: actions that spend one, or make one as their main product, are never used. Default: the pickaxes that come from geodes."
            ids={blacklist}
            onChange={(ids) => setLists({ blacklist: ids })}
          />
          </div>
        </div>
        <footer className="update-modal-actions">
          <button type="button" className="btn btn--ghost" data-help="planner.listsReset" onClick={() => void resetLists()}>
            Reset to defaults
          </button>
          <button type="button" className="btn btn--primary" onClick={onClose} autoFocus>
            Done
          </button>
        </footer>
      </div>
    </div>
  );
}

function ItemList({ title, hint, ids, onChange }: { title: string; hint: string; ids: string[]; onChange: (ids: string[]) => void }) {
  const { lookup } = useGameData();
  const [adding, setAdding] = useState(0);
  const sorted = useMemo(
    () => [...ids].sort((a, b) => (lookup(a, "Item")?.name ?? a).localeCompare(lookup(b, "Item")?.name ?? b)),
    [ids, lookup],
  );
  return (
    <section className="planner-list">
      <h3>
        {title} <span className="planner-hint">{ids.length}</span>
      </h3>
      <p className="sim-hint">{hint}</p>
      <ItemPicker key={adding} onChange={(id) => (ids.includes(id) ? undefined : onChange([...ids, id]), setAdding((n) => n + 1))} />
      <div className="planner-list-items">
        {sorted.map((id) => {
          const it = lookup(id, "Item");
          return (
            <span key={id} className="planner-list-item">
              <ItemIcon icon={it?.icon} name={it?.name ?? id} size={16} />
              {it?.name ?? id}
              <button type="button" className="btn btn--ghost btn--small" title="Remove from the list" onClick={() => onChange(ids.filter((x) => x !== id))}>
                ✕
              </button>
            </span>
          );
        })}
      </div>
    </section>
  );
}

/** A small yes/no modal (backdrop click or Escape cancels). */
function ConfirmDialog({
  title,
  confirm,
  onConfirm,
  onCancel,
  children,
}: {
  title: string;
  confirm: string;
  onConfirm: () => void;
  onCancel: () => void;
  children: ReactNode;
}) {
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => e.key === "Escape" && onCancel();
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [onCancel]);
  return (
    <div className="modal-backdrop" onMouseDown={onCancel}>
      <div
        className="modal planner-confirm"
        role="dialog"
        aria-modal="true"
        aria-labelledby="planner-confirm-title"
        onMouseDown={(e) => e.stopPropagation()}
      >
        <header className="modal-head">
          <h2 className="panel-title" id="planner-confirm-title">
            {title}
          </h2>
        </header>
        <div className="modal-body">{children}</div>
        <footer className="update-modal-actions">
          <button type="button" className="btn btn--ghost" onClick={onCancel}>
            Cancel
          </button>
          <button type="button" className="btn btn--primary" onClick={onConfirm} autoFocus>
            {confirm}
          </button>
        </footer>
      </div>
    </div>
  );
}

/**
 * How the step gets its item: the fastest by default, or your choice of any calculator row or enemy that gives it, or
 * "outside the plan" (shopping list). Saved on the goal, for this item wherever the goal needs it.
 */
function SourcePicker({ step }: { step: PlanStep }) {
  const { goals } = usePlan();
  const goal = goals.find((g) => g.id === step.goalId);
  const itemId = step.item!.id;
  const chosen = goal?.sources?.[itemId];
  const set = (key: string) => {
    if (!goal) return;
    const next = { ...(goal.sources ?? {}) };
    if (key) next[itemId] = key;
    else delete next[itemId];
    updateGoal(goal.id, { sources: Object.keys(next).length ? next : undefined });
  };
  const rate = (v: number) => (v >= 10 ? n(v) : v.toFixed(2));
  const kind = (o: PlanSource) => o.kind ?? (o.key.startsWith("enemy:") ? "enemy" : "row");
  const prefix = (o: PlanSource) => (o.skill ? `${o.skill.name}: ` : kind(o) === "enemy" ? "Fight: " : "");
  // Shop, openables and upgrades take no time of their own: their cost is their inputs' time.
  const takes = (o: PlanSource) =>
    o.takes?.length && kind(o) !== "open" ? ` (${o.takes.map((q) => `${formatNumber(Math.round(q.quantity * 100) / 100)} ${q.item.name}`).join(" + ")} each)` : "";
  const what = (o: PlanSource) => {
    const k = kind(o);
    if (!o.available) return o.note ?? "locked";
    const per = o.hoursPerUnit !== undefined && o.hoursPerUnit !== null ? ` · ${formatHours(o.hoursPerUnit)} per item with inputs` : "";
    const base = k === "row" || k === "enemy" ? `${rate(o.perHour)}/h` : "instant";
    return base + per + (o.note ? ` · ${o.note}` : "");
  };
  return (
    <div className="planner-line" data-help="planner.source">
      <span className="planner-line-k">Via</span>
      <Select className="select planner-source" value={chosen ?? ""} onChange={(v) => set(v)} disabled={!goal}>
        <option value="">Fastest{step.source && !chosen ? ` (${sourceName(step)})` : ""}</option>
        {step.sources.map((o) => (
          <option key={o.key} value={o.key} disabled={!o.available && !o.untried && o.key !== chosen}>
            {prefix(o)}
            {o.name}
            {takes(o)} — {what(o)}
          </option>
        ))}
        <option value="buy">Outside the plan (buy / by hand)</option>
      </Select>
    </div>
  );
}

function sourceName(step: PlanStep): string {
  if (step.source === "buy") return "outside the plan";
  return step.sources.find((o) => o.key === step.source)?.name ?? "";
}

/** An item step's enemy: the fight (kills, gear) or, when it doesn't fight, who drops the item; best-loadout toggles. */
function FightView({ step }: { step: PlanStep }) {
  const { goals, alwaysBestLoadout } = usePlan();
  const best = bestLoadoutEnemies(goals);
  const toggle = (enemyId: string) =>
    alwaysBestLoadout ? null : (
      <button
        type="button"
        className="btn btn--ghost btn--small"
        data-help="planner.bestLoadout"
        onClick={() => setBestLoadout(step.goalId, enemyId, !best.has(enemyId))}
      >
        {best.has(enemyId) ? "Use current gear" : "Find best loadout"}
      </button>
    );
  if (step.enemy)
    return (
      <div className="planner-combat" data-help="planner.fight">
        <div className="planner-line">
          <span className="planner-line-k">Fight</span>
          <ObjectRefChip objectRef={step.enemy} />
          <span>{n(step.kills)} kills</span>
          <span className="planner-hint">
            {step.hours > 0 ? `${n(step.kills / step.hours)} kills/h · ` : ""}
            {step.loadout ? `best loadout you own · ${step.loadout.stance.name}${step.loadout.spell ? ` · ${step.loadout.spell.name}` : ""}` : "current gear"}
          </span>
          {step.loadout && !best.has(step.enemy.id) ? null : toggle(step.enemy.id)}
        </div>
        {step.loadout ? <CandidateGear c={step.loadout} /> : null}
      </div>
    );
  // Not fighting: the droppers are named only when no source gets the item (the Via list has them otherwise).
  if (!step.droppedBy?.length || step.source) return null;
  return (
    <>
      {step.droppedBy.map((e) => {
        const option = step.sources?.find((o) => o.key === `enemy:${e.id}`);
        const why = option?.available
          ? `drops ${option.perHour >= 10 ? n(option.perHour) : option.perHour.toFixed(2)}/h`
          : option?.untried
            ? "you can't kill it with your current loadout"
            : "even the best loadout you own can't kill it";
        return (
          <div key={e.id} className={option?.available ? "planner-line" : "planner-line planner-line--missing"} data-help="planner.droppedBy">
            <span className="planner-line-k">Fight</span>
            <ObjectRefChip objectRef={e} />
            <span className="planner-hint">{why}</span>
            {option?.untried || best.has(e.id) ? toggle(e.id) : null}
          </div>
        );
      })}
    </>
  );
}

/**
 * A step's calculator setup (hunting: trap per trap type, trapless, bait), saved on the goal for every step of that
 * skill in it; defaults as in the calculator (trapless where it's unlocked, else the best trap in the bank; no bait). A task that wants bait always has it.
 */
function SetupView({ step, skill }: { step: PlanStep; skill: string }) {
  const { goals } = usePlan();
  const goal = goals.find((g) => g.id === step.goalId);
  const chosen = goal?.options?.[skill] ?? {};
  const set = (key: string, value: string | undefined) => {
    if (!goal) return;
    const mine = { ...chosen };
    if (value) mine[key] = value;
    else delete mine[key];
    const all = { ...(goal.options ?? {}) };
    if (Object.keys(mine).length) all[skill] = mine;
    else delete all[skill];
    updateGoal(goal.id, { options: Object.keys(all).length ? all : undefined });
  };
  return (
    <div className="planner-line planner-setup" data-help="planner.setup">
      <span className="planner-line-k">Setup</span>
      {step.options!.map((o) =>
        o.toggle ? (
          <label key={o.key} className="toggle" title={o.hint}>
            <input type="checkbox" checked={(chosen[o.key] ?? o.selected) === "on"} disabled={!goal} onChange={(e) => set(o.key, e.target.checked ? "on" : undefined)} />
            {o.label}
          </label>
        ) : (
          <span key={o.key} className="planner-setup-pick">
            <span className="planner-hint">{o.label}</span>
            <IconPicker
              value={chosen[o.key]}
              options={o.choices.map(itemChoice)}
              noneLabel={o.noneLabel ?? "None"}
              disabled={!goal}
              portal
              onChange={(id) => set(o.key, id)}
            />
          </span>
        ),
      )}
    </div>
  );
}

/** Where a combat goal trains: the enemy (Ctrl+click: Enemies), area, XP and kill rates, and the loadout. */
function CombatSpotView({ spot, searched }: { spot: TrainSpot; searched: boolean }) {
  const c = spot.best;
  return (
    <div className="planner-combat" data-help="planner.combat">
      <div className="planner-line">
        <span className="planner-line-k">{searched ? "Train at" : "Spot"}</span>
        <ObjectRefChip objectRef={spot.enemy} />
        <span className="planner-hint">
          lvl {spot.combatLevel}
          {spot.area ? ` · ${spot.area}` : ""}
        </span>
        <span>{n(spot.xpPerHour)} XP/h</span>
        <span className="planner-hint">
          {c.killsPerHour.toFixed(c.killsPerHour >= 100 ? 0 : 1)} kills/h · {c.stance.name}
          {c.spell ? ` · ${c.spell.name}` : ""}
          {c.deathsPerHour > 0 ? ` · dies ${c.deathsPerHour.toFixed(2)}/h` : ""}
        </span>
        {spot.masters.length ? <span className="planner-hint">Slayer task from {spot.masters.map((m) => m.name).join(", ")}</span> : null}
      </div>
      <CandidateGear c={c} />
    </div>
  );
}
